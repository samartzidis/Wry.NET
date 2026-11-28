using System.Text.Json;

namespace Wry.NET.Bridge.Tests;

/// <summary>
/// What the dispatcher does for the Wry transport specifically: one IPC channel carries both calls and
/// <c>{ cancel }</c> messages, windows can close while .NET waits for them, and a response must always be sent.
/// </summary>
public class WryTransportTests
{
    public class Cyclic
    {
        public Cyclic? Self { get; set; }
    }

    [BridgeService]
    public class CyclicService
    {
        public Cyclic Make()
        {
            var c = new Cyclic();
            c.Self = c;
            return c;
        }
    }

    /// <summary>Long-running calls whose progress the tests can observe.</summary>
    [BridgeService]
    public class WindowWork
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, TaskCompletionSource> _started = new();

        public Task WhenStarted(string name) =>
            _started.GetOrAdd(name, _ => new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;

        /// <summary>Released by the test, for the call that ignores its token.</summary>
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Uses its token: runs until cancelled.</summary>
        public async Task<string> Watch(string name, CancellationToken ct)
        {
            _ = WhenStarted(name);
            _started[name].TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return "unreachable";
        }

        /// <summary>Declares a token but never looks at it: cancellation cannot stop it.</summary>
        public async Task<string> IgnoresToken(CancellationToken ct)
        {
            _ = WhenStarted("ignores");
            _started["ignores"].TrySetResult();
            await Release.Task;
            return "done";
        }
    }

    private sealed class Sink : IEventSink
    {
        public bool Send(object? target, string eventJson) => !Equals(target, "closed");
    }

    // --- one channel for calls and cancels --------------------------------

    [Fact]
    public async Task A_call_message_is_answered_with_its_response()
    {
        var dispatcher = new BridgeDispatcher().RegisterService(new TestService());

        var response = await dispatcher.HandleMessageAsync("""{"callId":"c1","method":"TestService.Greet","args":["Wry"]}""", null);

        Assert.Equal("""{"callId":"c1","result":"Hello, Wry!"}""", response);
    }

    [Fact]
    public async Task A_cancel_message_cancels_the_call_and_gets_no_response_of_its_own()
    {
        var service = new TestService();
        var dispatcher = new BridgeDispatcher().RegisterService(service);

        var call = dispatcher.HandleMessageAsync("""{"callId":"slow-1","method":"TestService.Slow","args":[]}""", null);
        await service.SlowStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Null(await dispatcher.HandleMessageAsync("""{"cancel":"slow-1"}""", null));

        using var response = JsonDocument.Parse((await call.WaitAsync(TimeSpan.FromSeconds(5)))!);
        Assert.Equal("OperationCanceledException", response.RootElement.GetProperty("error").GetProperty("type").GetString());
    }

    [Theory]
    [InlineData("""{"cancel":"unknown"}""")]
    [InlineData("""{"cancel":null}""")]
    [InlineData("""{"cancel":42}""")]
    public async Task A_cancel_for_nothing_in_flight_is_ignored(string message)
    {
        var dispatcher = new BridgeDispatcher();

        Assert.Null(await dispatcher.HandleMessageAsync(message, null));
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("[1,2]")]
    [InlineData("\"text\"")]
    public async Task Anything_else_gets_an_error_response(string message)
    {
        var response = await new BridgeDispatcher().HandleMessageAsync(message, null);

        Assert.Contains("\"error\"", response);
    }

    [Fact]
    public async Task A_result_that_cannot_be_serialized_still_gets_an_error_response()
    {
        var dispatcher = new BridgeDispatcher().RegisterService(new CyclicService());

        var response = await dispatcher.HandleMessageAsync("""{"callId":"c1","method":"CyclicService.Make","args":[]}""", null);

        using var doc = JsonDocument.Parse(response!);
        Assert.Equal("c1", doc.RootElement.GetProperty("callId").GetString());
        Assert.Contains("Failed to serialize", doc.RootElement.GetProperty("error").GetProperty("message").GetString());
    }

    [Fact]
    public async Task The_reserved_reply_service_is_not_listed_as_a_registered_service()
    {
        var dispatcher = new BridgeDispatcher().RegisterService(new TestService());

        var response = await dispatcher.HandleMessageAsync("""{"callId":"c1","method":"Nope.X","args":[]}""", null);

        Assert.Contains("Registered services: TestService", response);
        Assert.DoesNotContain("$frontend", response);
    }

    // --- windows that close ------------------------------------------------

    private static string Call(string method, string callId, params object[] args) =>
        JsonSerializer.Serialize(new { callId, method, args });

    [Fact]
    public async Task Closing_a_window_cancels_only_the_calls_that_window_made()
    {
        var work = new WindowWork();
        var dispatcher = new BridgeDispatcher().RegisterService(work);
        var fromMain = dispatcher.HandleMessageAsync(Call("WindowWork.Watch", "m1", "main"), "main");
        var fromOther = dispatcher.HandleMessageAsync(Call("WindowWork.Watch", "o1", "other"), "other");
        await work.WhenStarted("main").WaitAsync(TimeSpan.FromSeconds(5));
        await work.WhenStarted("other").WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(1, dispatcher.CancelCallsFrom("main"));

        using var response = JsonDocument.Parse((await fromMain.WaitAsync(TimeSpan.FromSeconds(5)))!);
        Assert.Equal("OperationCanceledException", response.RootElement.GetProperty("error").GetProperty("type").GetString());
        Assert.False(fromOther.IsCompleted); // the other window's call is still running

        Assert.True(dispatcher.Cancel("o1"));
        await fromOther.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task A_call_that_ignores_its_token_runs_to_the_end_when_its_window_closes()
    {
        var work = new WindowWork();
        var dispatcher = new BridgeDispatcher().RegisterService(work);
        var call = dispatcher.HandleMessageAsync(Call("WindowWork.IgnoresToken", "c1"), "main");
        await work.WhenStarted("ignores").WaitAsync(TimeSpan.FromSeconds(5));

        dispatcher.CancelCallsFrom("main"); // fires the token, which the method never checks
        Assert.False(call.IsCompleted);
        work.Release.SetResult();

        Assert.Equal("""{"callId":"c1","result":"done"}""", await call.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void Closing_a_window_with_no_calls_cancels_nothing()
    {
        Assert.Equal(0, new BridgeDispatcher().CancelCallsFrom("main"));
    }

    [Fact]
    public async Task A_frontend_call_to_a_closed_window_fails_at_once_instead_of_timing_out()
    {
        var dispatcher = new BridgeDispatcher(new Sink());

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => dispatcher.GetFrontend<IFrontend>("closed").Notify("x").WaitAsync(TimeSpan.FromSeconds(5)));

        Assert.Contains("no longer open", ex.Message);
    }

    [Fact]
    public async Task Closing_a_window_abandons_only_the_frontend_calls_waiting_for_it()
    {
        var dispatcher = new BridgeDispatcher(new Sink());
        var toMain = dispatcher.GetFrontend<IFrontend>("main").Notify("x");
        var toOther = dispatcher.GetFrontend<IFrontend>("other", TimeSpan.FromMilliseconds(300)).Notify("x");

        dispatcher.AbandonFrontendCalls("main", "window main was closed.");

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => toMain.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Contains("window main was closed", ex.Message);
        // The other window's call is still waiting, so it ends by its own timeout
        await Assert.ThrowsAsync<TimeoutException>(() => toOther.WaitAsync(TimeSpan.FromSeconds(5)));
    }
}
