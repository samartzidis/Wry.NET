using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Wry.NET;

namespace Wry.NET.Bridge;

/// <summary>
/// Connects wry's IPC message channel in each attached <see cref="WryWindow"/> to the bridge: typed calls from JS to
/// registered .NET services, events and typed calls from .NET to JS, cancellation, and an orderly shutdown.
/// </summary>
/// <remarks>
/// Dispose the bridge after <c>app.Run()</c> returns (for example <c>using var bridge = new WryBridge(app)</c>) so that
/// calls still in flight are cancelled and the registered services are disposed; see <see cref="ShutdownAsync"/>.
/// </remarks>
public class WryBridge : IDisposable, IAsyncDisposable
{
    private readonly BridgeDispatcher _dispatcher;
    private readonly ILogger _logger;
    private readonly List<WryWindow> _attachedWindows = [];

    /// <summary>
    /// Creates a new WryBridge instance. No services are registered by default;
    /// use <see cref="RegisterService{T}"/> to add your own.
    /// </summary>
    /// <param name="app">The WryApp instance.</param>
    /// <param name="logger">Optional logger. Pass <c>null</c> to disable logging.</param>
    public WryBridge(WryApp app, ILogger<WryBridge>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        _logger = logger ?? (ILogger)NullLogger.Instance;
        _dispatcher = new BridgeDispatcher(new WindowSink(this), _logger);
    }

    /// <summary>
    /// How long <see cref="Dispose"/> and <see cref="DisposeAsync"/> wait for <see cref="ShutdownAsync"/> before giving up.
    /// </summary>
    public TimeSpan ShutdownTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Register a service instance. All public instance methods declared on T
    /// become callable from JS as "ServiceName.MethodName".
    /// </summary>
    /// <exception cref="InvalidOperationException">Two exposed methods of <typeparamref name="T"/> share a name (overloads, or names
    /// that differ only in case); calls are routed by name, so each needs its own. Rename them or mark all but one <see cref="BridgeIgnoreAttribute"/>.</exception>
    public WryBridge RegisterService<T>(T instance) where T : class
    {
        _dispatcher.RegisterService(instance);
        return this;
    }

    private const string BridgeInitScript = """
        (function() {
            const listeners = [];
            window.__bridge_receive = function(raw) {
                for (const cb of listeners) cb(raw);
            };
            window.external = window.external || {};
            window.external.receiveMessage = function(cb) {
                listeners.push(cb);
            };
            window.external.sendMessage = function(msg) {
                window.ipc.postMessage(msg);
            };
        })();
        """;

    internal static string GetBridgeInitScript() => BridgeInitScript;

    /// <summary>
    /// Attach this bridge to a WryWindow. Registers the IPC message handler.
    /// Call <see cref="WryWindowExtensions.AddBridge"/> on the window's create options first.
    /// Responses are routed back to the window that sent the request, and
    /// <see cref="Emit(string, object?)"/> broadcasts to all attached windows.
    /// </summary>
    public void Attach(WryWindow window)
    {
        lock (_attachedWindows)
        {
            if (_attachedWindows.Contains(window))
                return;
            _attachedWindows.Add(window);
        }

        window.IpcMessageReceived += (sender, e) => HandleMessage(sender, e.Message);
        window.WindowDestroyed += OnAttachedWindowDestroyed;
    }

    private void OnAttachedWindowDestroyed(object? sender, EventArgs _)
    {
        if (sender is WryWindow w)
        {
            w.WindowDestroyed -= OnAttachedWindowDestroyed;
            lock (_attachedWindows)
            {
                _attachedWindows.Remove(w);
            }

            // Nobody is left to receive the results of its calls, or to answer the calls made to it
            _dispatcher.CancelCallsFrom(w);
            _dispatcher.AbandonFrontendCalls(w, $"window {w.Id} was closed.");
        }
    }

    /// <summary>
    /// Handles one IPC message from a window: a call or a cancel request. The response is sent back to the
    /// window that sent the message. Returns at once; the call completes in the background.
    /// </summary>
    public void HandleMessage(object? sender, string rawMessage) =>
        _ = HandleMessageAsync(sender as WryWindow, rawMessage);

    private async Task HandleMessageAsync(WryWindow? sourceWindow, string rawMessage)
    {
        try
        {
            var response = await _dispatcher.HandleMessageAsync(rawMessage, sourceWindow).ConfigureAwait(false);
            if (response != null)
                SendToJs(sourceWindow, response);
        }
        catch (Exception ex)
        {
            // The dispatcher answers every failure itself; this only guards the fire-and-forget task
            _logger.LogError(ex, "Unexpected error handling a bridge message");
        }
    }

    // The by-name overloads are separate methods, not one with an optional `data` parameter: with a default
    // argument, Emit("name") would bind to the generic Emit<string> overload and the name would become a payload.

    /// <summary>
    /// Emit an event with no payload, by name, to the JS frontend in all attached windows. Fire-and-forget;
    /// safe to call from any thread. Prefer the typed <see cref="Emit{TEvent}"/>.
    /// </summary>
    /// <param name="eventName">The event name (matches the JS <c>events.on(name, cb)</c> subscription).</param>
    public void Emit(string eventName) => _dispatcher.Emit(eventName);

    /// <summary>
    /// Emit an event by name, with a payload, to the JS frontend in all attached windows. Fire-and-forget;
    /// safe to call from any thread. Prefer the typed <see cref="Emit{TEvent}"/>.
    /// </summary>
    /// <param name="eventName">The event name (matches the JS <c>events.on(name, cb)</c> subscription).</param>
    /// <param name="data">Payload, serialized to JSON with camelCase naming.</param>
    public void Emit(string eventName, object? data) => _dispatcher.Emit(eventName, data);

    /// <summary>
    /// Emit a typed event to all attached windows. The event name comes from the <see cref="BridgeEventAttribute"/>
    /// on <typeparamref name="TEvent"/>, so the name is written once, on the payload class, and the generated
    /// TypeScript <c>on…</c> helper is the same event.
    /// </summary>
    /// <exception cref="InvalidOperationException"><typeparamref name="TEvent"/> is not marked <see cref="BridgeEventAttribute"/>.</exception>
    public void Emit<TEvent>(TEvent payload) where TEvent : class => _dispatcher.Emit(payload);

    /// <summary>
    /// Emit an event with no payload, by name, only to the specified window. Use for window-scoped events
    /// (e.g. focus, resize, close requested) so only that window receives them. A null window is a no-op.
    /// </summary>
    public void EmitToWindow(WryWindow? window, string eventName)
    {
        if (window is not null) _dispatcher.EmitTo(window, eventName);
    }

    /// <summary>
    /// Emit an event by name, with a payload, only to the specified window. A null window is a no-op.
    /// Prefer the typed <see cref="EmitToWindow{TEvent}"/>.
    /// </summary>
    public void EmitToWindow(WryWindow? window, string eventName, object? data)
    {
        if (window is not null) _dispatcher.EmitTo(window, eventName, data);
    }

    /// <summary>
    /// Emit a typed event only to the specified window (see <see cref="Emit{TEvent}"/>). A null window is a no-op.
    /// </summary>
    public void EmitToWindow<TEvent>(WryWindow? window, TEvent payload) where TEvent : class
    {
        if (window is not null) _dispatcher.EmitTo(window, payload);
    }

    /// <summary>
    /// Returns a typed proxy for <typeparamref name="T"/>, a public interface marked <see cref="BridgeFrontendAttribute"/>,
    /// whose methods run in <paramref name="window"/>'s frontend. The frontend registers its implementation with the
    /// generated <c>implement…</c> function; awaiting a proxy method gives what that implementation returned.
    /// </summary>
    /// <remarks>
    /// A failure in the frontend throws <see cref="FrontendException"/>. If the frontend does not answer within
    /// <paramref name="timeout"/> (two minutes by default) a <see cref="TimeoutException"/> is thrown; pass
    /// <see cref="Timeout.InfiniteTimeSpan"/> to wait forever. A <see cref="CancellationToken"/> parameter on an
    /// interface method cancels the wait and is not sent. A call to a window that has closed, or that closes before
    /// answering, throws <see cref="InvalidOperationException"/>. The frontend must have registered its implementation
    /// before the call: a request that arrives earlier is not replayed.
    /// </remarks>
    public T GetFrontend<T>(WryWindow window, TimeSpan? timeout = null) where T : class =>
        _dispatcher.GetFrontend<T>(window, timeout);

    /// <summary>
    /// Stops the bridge for the end of the app: new calls are rejected (error type <c>HostStopped</c>), calls in flight
    /// are cancelled through their <see cref="CancellationToken"/> and given a moment to finish, pending frontend calls
    /// are abandoned, and then the registered services are disposed in the reverse of the order they were registered
    /// (<see cref="IAsyncDisposable"/> when a service has it, otherwise <see cref="IDisposable"/>). A service that throws
    /// while being disposed is logged and does not stop the others. Calling it again returns the first call's task.
    /// </summary>
    /// <param name="cancellationToken">Ends the wait. If it fires before shutdown is done, the task is cancelled and the services not yet disposed stay as they are.</param>
    public Task ShutdownAsync(CancellationToken cancellationToken = default) => _dispatcher.ShutdownAsync(cancellationToken);

    /// <summary>
    /// Runs <see cref="ShutdownAsync"/> and waits at most <see cref="ShutdownTimeout"/> (plus a short grace), even when a
    /// service's <c>Dispose</c> blocks: shutdown runs on the thread pool, so a stuck disposal is logged and left behind
    /// instead of hanging the app's exit.
    /// </summary>
    public void Dispose()
    {
        // The wait is on the thread pool and no SynchronizationContext is installed on the main thread, so blocking here cannot deadlock
        _dispatcher.ShutdownWithinAsync(ShutdownTimeout).GetAwaiter().GetResult();
        GC.SuppressFinalize(this);
    }

    /// <summary>The asynchronous form of <see cref="Dispose"/>, with the same bounded wait.</summary>
    public async ValueTask DisposeAsync()
    {
        await _dispatcher.ShutdownWithinAsync(ShutdownTimeout).ConfigureAwait(false);
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Sends a raw JSON string to a specific window's JS via EvalJs.
    /// Defers the actual eval to the next event-loop iteration to avoid re-entrancy
    /// when called from native callbacks.
    /// </summary>
    /// <returns>false if the window is null or no longer live.</returns>
    private bool SendToJs(WryWindow? window, string json)
    {
        if (window is not { } win || !win.IsLive) return false;

        var escaped = json.Replace("\\", "\\\\").Replace("'", "\\'").Replace("\n", "\\n").Replace("\r", "\\r");

        win.Dispatch(_ =>
        {
            if (!win.IsLive) return;
            try
            {
                win.EvalJs($"window.__bridge_receive('{escaped}')");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to send message via EvalJs");
            }
        });
        return true;
    }

    /// <summary>Delivers the dispatcher's events: to one window, or to every attached window for a broadcast.</summary>
    private sealed class WindowSink(WryBridge bridge) : IEventSink
    {
        public bool Send(object? target, string eventJson)
        {
            if (target is not null)
                return bridge.SendToJs(target as WryWindow, eventJson);

            lock (bridge._attachedWindows)
            {
                foreach (var w in bridge._attachedWindows)
                    bridge.SendToJs(w, eventJson);
            }
            return true;
        }
    }
}
