namespace Wry.NET.Bridge;

/// <summary>
/// Delivers .NET-to-frontend messages for the <see cref="BridgeDispatcher"/>. <see cref="WryBridge"/>
/// implements it over <c>EvalJs</c>; tests implement it to observe what the dispatcher sends.
/// </summary>
internal interface IEventSink
{
    /// <summary>
    /// Sends one event message to the frontend.
    /// </summary>
    /// <param name="target">The window to send to (as passed to the dispatcher), or null to broadcast to all windows.</param>
    /// <param name="eventJson">The serialized <c>{ "event": name, "data": payload }</c> message.</param>
    /// <returns>false if <paramref name="target"/> can no longer receive messages (for example its window was closed).</returns>
    bool Send(object? target, string eventJson);
}
