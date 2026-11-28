using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Wry.NET.Bridge;

/// <summary>
/// Transport-agnostic core of the bridge: reflection-based dispatch of frontend calls to registered
/// service instances, cancellation, .NET-to-frontend events and calls, and shutdown.
/// <see cref="WryBridge"/> feeds it the raw IPC messages and delivers what it sends through <see cref="IEventSink"/>.
/// </summary>
/// <remarks>
/// The window a call came from (or a message goes to) is an opaque <c>object</c> here, compared with
/// <see cref="object.Equals(object?, object?)"/>: a <see cref="WryWindow"/> in an app, anything in tests.
/// </remarks>
internal sealed partial class BridgeDispatcher
{
    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new TupleJsonConverterFactory() }
    };

    private readonly Dictionary<string, RegisteredService> _services = new();
    private readonly ILogger _logger;

    /// <summary>Tracks in-flight calls, and the window each came from, so they can be cancelled. Key = callId.</summary>
    private readonly ConcurrentDictionary<string, InFlightCall> _inFlightCalls = new();

    private sealed record InFlightCall(CancellationTokenSource Cts, object? Caller);

    /// <param name="eventSink">Where events are delivered. Can also be assigned later via <see cref="EventSink"/>.</param>
    /// <param name="logger">Optional logger. Pass <c>null</c> to disable logging.</param>
    public BridgeDispatcher(IEventSink? eventSink = null, ILogger? logger = null)
    {
        EventSink = eventSink;
        _logger = logger ?? NullLogger.Instance;
        RegisterFrontendReplies();
    }

    /// <summary>
    /// Where <see cref="Emit(string)"/> and <see cref="EmitTo(object, string)"/> deliver events. Events emitted while
    /// this is null are dropped.
    /// </summary>
    public IEventSink? EventSink { get; set; }

    /// <summary>
    /// Register a service instance. All public instance methods declared on T
    /// become callable from JS as "ServiceName.MethodName". Register all services
    /// before the window starts sending calls.
    /// </summary>
    public BridgeDispatcher RegisterService<T>(T instance) where T : class
    {
        var type = typeof(T);
        var attr = type.GetCustomAttribute<BridgeServiceAttribute>();
        var serviceName = attr?.Name ?? type.Name;

        var exposed = new List<MethodInfo>();
        foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
        {
            if (method.IsSpecialName) continue; // skip property accessors, event accessors
            if (method.GetCustomAttribute<BridgeIgnoreAttribute>() != null) continue;
            exposed.Add(method);
        }

        // A call names its method, and a name can only be one method. Two methods with the same name (overloads, or names
        // that differ only in case, which the lookup ignores) would silently leave only the last reachable, so refuse them.
        // Must match ServiceDiscovery.RequireUniqueNames in the generator.
        var shared = exposed
            .GroupBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => $"{string.Join("/", g.Select(m => m.Name).Distinct())} ({g.Count()} methods)")
            .ToList();
        if (shared.Count > 0)
            throw new InvalidOperationException(
                $"Service '{serviceName}' ({type.Name}) has methods that share a name: {string.Join("; ", shared)}. " +
                "The bridge routes calls by method name (ignoring case), so each method needs its own name; rename all but one, or mark them [BridgeIgnore].");

        var methods = new Dictionary<string, MethodInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var method in exposed)
            methods[method.Name] = method;

        _services[serviceName] = new RegisteredService(instance, methods);
        lock (_serviceInstances)
            _serviceInstances.Add(instance);
        _logger.LogInformation("Registered service '{ServiceName}' with {MethodCount} method(s)", serviceName, methods.Count);
        return this;
    }

    /// <summary>
    /// Handles one raw IPC message from a window: a cancel request (<c>{ cancel: callId }</c>) or a call.
    /// Never throws.
    /// </summary>
    /// <returns>The serialized response to send back to <paramref name="caller"/>, or null when there is nothing to send (a cancel request).</returns>
    public async Task<string?> HandleMessageAsync(string rawMessage, object? caller)
    {
        if (TryReadCancel(rawMessage, out var cancelId))
        {
            if (!string.IsNullOrEmpty(cancelId))
                Cancel(cancelId);
            return null;
        }

        return await InvokeJsonAsync(rawMessage, caller).ConfigureAwait(false);
    }

    /// <summary>Is this a cancel message, <c>{ "cancel": "callId" }</c>?</summary>
    private static bool TryReadCancel(string rawMessage, out string? callId)
    {
        callId = null;
        try
        {
            using var doc = JsonDocument.Parse(rawMessage);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("cancel", out var cancel))
            {
                callId = cancel.ValueKind == JsonValueKind.String ? cancel.GetString() : null;
                return true;
            }
        }
        catch (JsonException)
        {
            // Not JSON: InvokeJsonAsync reports it as a malformed request
        }
        return false;
    }

    /// <summary>
    /// Handles a serialized <see cref="BridgeRequest"/> and returns a serialized <see cref="BridgeResponse"/>.
    /// Never throws: malformed requests and failing calls come back as an error response.
    /// </summary>
    /// <param name="requestJson">The request JSON.</param>
    /// <param name="caller">The calling window, surfaced to services as <see cref="CallContext.Window"/>.</param>
    public async Task<string> InvokeJsonAsync(string requestJson, object? caller = null)
    {
        BridgeRequest? request;
        try
        {
            request = JsonSerializer.Deserialize<BridgeRequest>(requestJson, JsonOptions);
        }
        catch (JsonException ex)
        {
            return SerializeResponse(ErrorResponse("", $"Malformed request: {ex.Message}", nameof(JsonException)));
        }

        if (request == null)
            return SerializeResponse(ErrorResponse("", "Request is empty.", nameof(ArgumentException)));

        var response = await InvokeAsync(request, caller).ConfigureAwait(false);
        return SerializeResponse(response);
    }

    /// <summary>
    /// Dispatches a call to the registered service and awaits its result.
    /// Never throws: failures (including cancellation) are reported in <see cref="BridgeResponse.Error"/>.
    /// </summary>
    public async Task<BridgeResponse> InvokeAsync(BridgeRequest request, object? caller = null)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (_shuttingDown)
            return StoppedResponse(request.CallId);

        try
        {
            if (string.IsNullOrEmpty(request.CallId))
                throw new ArgumentException("Request is missing 'callId'.");

            var (service, method) = Resolve(request.Method);

            using var cts = new CancellationTokenSource();
            if (!_inFlightCalls.TryAdd(request.CallId, new InFlightCall(cts, caller)))
                throw new InvalidOperationException($"Call id '{request.CallId}' is already in flight.");

            try
            {
                // Shutdown cancels the calls it sees in flight. A call that registered just after it looked must not run,
                // and one that registered before is seen: the flag is set first, then the calls are listed.
                if (_shuttingDown)
                    return StoppedResponse(request.CallId);

                var args = BindArguments(request, method, new CallContext(caller), cts.Token);
                var rawResult = method.Invoke(service.Instance, args);
                var result = await UnwrapAsyncResult(rawResult, method.ReturnType).ConfigureAwait(false);

                return new BridgeResponse { CallId = request.CallId, Result = result };
            }
            finally
            {
                _inFlightCalls.TryRemove(request.CallId, out _);
            }
        }
        catch (Exception ex)
        {
            return ToErrorResponse(request, ex);
        }
    }

    /// <summary>
    /// Cancels an in-flight call, triggering the <see cref="CancellationToken"/> injected into the service method.
    /// </summary>
    /// <returns>true if the call was in flight; false if it was unknown or already completed.</returns>
    public bool Cancel(string callId)
    {
        if (!_inFlightCalls.TryGetValue(callId, out var call))
            return false;

        _logger.LogDebug("Received cancel request for callId '{CallId}'", callId);
        return TryCancel(call);
    }

    /// <summary>
    /// Cancels every in-flight call that <paramref name="caller"/> made, for example because its window closed and
    /// nobody is left to receive the results. Cancellation is cooperative: a method that ignores its token runs on,
    /// and its result is dropped as before.
    /// </summary>
    /// <returns>The number of calls that were cancelled.</returns>
    internal int CancelCallsFrom(object caller)
    {
        var cancelled = 0;
        foreach (var call in _inFlightCalls.Values)
        {
            if (Equals(call.Caller, caller) && TryCancel(call))
                cancelled++;
        }

        if (cancelled > 0)
            _logger.LogDebug("Cancelled {Count} call(s) whose window closed", cancelled);
        return cancelled;
    }

    private static bool TryCancel(InFlightCall call)
    {
        try
        {
            call.Cts.Cancel();
            return true;
        }
        catch (ObjectDisposedException)
        {
            return false; // the call completed between lookup and cancel
        }
    }

    // The by-name overloads below are separate methods, not one with an optional `data`
    // parameter: with a default argument, Emit("name") would bind to the generic Emit<string>
    // overload (an exact generic match beats a method that needs a default), and a name would be
    // taken for a typed payload.

    /// <summary>Emit an event with no payload, by name, to all windows.</summary>
    public void Emit(string eventName) => SendEvent(null, eventName, null);

    /// <summary>Emit an event by name, with a payload, to all windows.</summary>
    public void Emit(string eventName, object? data) => SendEvent(null, eventName, data);

    /// <summary>Emit an event with no payload, by name, to a single window.</summary>
    public void EmitTo(object target, string eventName)
    {
        ArgumentNullException.ThrowIfNull(target);
        SendEvent(target, eventName, null);
    }

    /// <summary>Emit an event by name, with a payload, to a single window.</summary>
    public void EmitTo(object target, string eventName, object? data)
    {
        ArgumentNullException.ThrowIfNull(target);
        SendEvent(target, eventName, data);
    }

    /// <summary>
    /// Emit a typed event to all windows. The event name comes from the <see cref="BridgeEventAttribute"/>
    /// on <typeparamref name="TEvent"/>, so the name is written once, on the payload class.
    /// </summary>
    /// <exception cref="InvalidOperationException"><typeparamref name="TEvent"/> is not marked <see cref="BridgeEventAttribute"/>.</exception>
    public void Emit<TEvent>(TEvent payload) where TEvent : class =>
        SendEvent(null, EventNameOf(typeof(TEvent)), payload);

    /// <summary>Emit a typed event to a single window (see <see cref="Emit{TEvent}"/>).</summary>
    public void EmitTo<TEvent>(object target, TEvent payload) where TEvent : class
    {
        ArgumentNullException.ThrowIfNull(target);
        SendEvent(target, EventNameOf(typeof(TEvent)), payload);
    }

    private static readonly ConcurrentDictionary<Type, string> EventNames = new();

    private static string EventNameOf(Type type) =>
        EventNames.GetOrAdd(type, static t =>
            t.GetCustomAttribute<BridgeEventAttribute>()?.Name
            ?? throw new InvalidOperationException(
                $"'{t.Name}' is not marked [BridgeEvent(\"name\")], so its event name is unknown. " +
                "Mark the class, or emit it by name with Emit(string, object?)."));

    /// <returns>false if there is no sink or the target window can no longer receive messages.</returns>
    private bool SendEvent(object? target, string eventName, object? data)
    {
        var sink = EventSink;
        if (sink == null)
        {
            _logger.LogDebug("Dropping event '{EventName}': no event sink is attached", eventName);
            return false;
        }

        var json = JsonSerializer.Serialize(new BridgeEventMessage { Event = eventName, Data = data }, JsonOptions);
        return sink.Send(target, json);
    }

    /// <summary>Parses "ServiceName.MethodName" and looks both up.</summary>
    private (RegisteredService Service, MethodInfo Method) Resolve(string fullName)
    {
        var dotIndex = fullName.IndexOf('.');
        if (dotIndex < 0)
            throw new ArgumentException($"Invalid method format: '{fullName}'. Expected 'ServiceName.MethodName'.");

        var serviceName = fullName[..dotIndex];
        var methodName = fullName[(dotIndex + 1)..];

        if (!_services.TryGetValue(serviceName, out var service))
            throw new InvalidOperationException($"Service '{serviceName}' not found. Registered services: {string.Join(", ", _services.Keys.Where(k => k != FrontendReplyService))}");

        if (!service.Methods.TryGetValue(methodName, out var method))
            throw new InvalidOperationException($"Method '{methodName}' not found on service '{serviceName}'.");

        return (service, method);
    }

    /// <summary>
    /// Builds the argument array from the JSON args, injecting <see cref="CallContext"/> and
    /// <see cref="CancellationToken"/> where declared (they are never supplied from JS).
    /// </summary>
    private static object?[] BindArguments(BridgeRequest request, MethodInfo method, CallContext callContext, CancellationToken cancellationToken)
    {
        var parameters = method.GetParameters();
        var args = new object?[parameters.Length];
        var jsonArgIndex = 0;

        for (var i = 0; i < parameters.Length; i++)
        {
            var paramType = parameters[i].ParameterType;
            if (paramType == typeof(CallContext))
            {
                args[i] = callContext;
            }
            else if (paramType == typeof(CancellationToken))
            {
                args[i] = cancellationToken;
            }
            else if (request.Args != null && jsonArgIndex < request.Args.Length)
            {
                args[i] = request.Args[jsonArgIndex].Deserialize(paramType, JsonOptions);
                jsonArgIndex++;
            }
            else if (parameters[i].HasDefaultValue)
            {
                args[i] = parameters[i].DefaultValue;
            }
            else
            {
                throw new ArgumentException(
                    $"Missing required argument '{parameters[i].Name}' (index {i}) for method '{request.Method}'.");
            }
        }

        return args;
    }

    /// <summary>
    /// Awaits Task, Task&lt;T&gt;, ValueTask and ValueTask&lt;T&gt; return values and extracts the result.
    /// Synchronous return values pass through unchanged. The declared return type decides whether
    /// there is a result, because the runtime type of an <c>async Task</c> result is a
    /// <c>Task&lt;VoidTaskResult&gt;</c> subclass that would otherwise leak a bogus value.
    /// </summary>
    private static async Task<object?> UnwrapAsyncResult(object? rawResult, Type declaredReturnType)
    {
        switch (rawResult)
        {
            case null:
                return null;

            case Task task:
                await task.ConfigureAwait(false);
                return IsGenericOf(declaredReturnType, typeof(Task<>))
                    ? declaredReturnType.GetProperty(nameof(Task<int>.Result))!.GetValue(task)
                    : null;

            case ValueTask valueTask:
                await valueTask.ConfigureAwait(false);
                return null;
        }

        // ValueTask<T> is a struct with no shared base type, so go through AsTask().
        if (IsGenericOf(declaredReturnType, typeof(ValueTask<>)))
        {
            var task = (Task)declaredReturnType.GetMethod(nameof(ValueTask<int>.AsTask))!.Invoke(rawResult, null)!;
            await task.ConfigureAwait(false);
            return task.GetType().GetProperty(nameof(Task<int>.Result))!.GetValue(task);
        }

        return rawResult;
    }

    private static bool IsGenericOf(Type type, Type genericTypeDefinition) =>
        type.IsGenericType && type.GetGenericTypeDefinition() == genericTypeDefinition;

    private BridgeResponse ToErrorResponse(BridgeRequest request, Exception ex)
    {
        // Reflection wraps exceptions thrown by the service method
        var error = ex is TargetInvocationException { InnerException: { } inner } ? inner : ex;

        if (error is OperationCanceledException)
        {
            _logger.LogDebug("Call '{Method}' ({CallId}) was cancelled", request.Method, request.CallId);
            return ErrorResponse(request.CallId, $"Call '{request.Method}' was cancelled.", nameof(OperationCanceledException));
        }

        _logger.LogError(error, "Error handling '{Method}'", request.Method);
        return ErrorResponse(request.CallId, error.Message, error.GetType().Name);
    }

    private static BridgeResponse ErrorResponse(string callId, string message, string type) => new()
    {
        CallId = callId,
        Error = new BridgeError { Message = message, Type = type }
    };

    private string SerializeResponse(BridgeResponse response)
    {
        try
        {
            return JsonSerializer.Serialize(response, JsonOptions);
        }
        catch (Exception ex)
        {
            // e.g. the result graph is not serializable; still answer the call
            _logger.LogError(ex, "Failed to serialize the response for call '{CallId}'", response.CallId);
            return JsonSerializer.Serialize(ErrorResponse(response.CallId, $"Failed to serialize the result: {ex.Message}", ex.GetType().Name), JsonOptions);
        }
    }

    private sealed record RegisteredService(object Instance, Dictionary<string, MethodInfo> Methods);
}
