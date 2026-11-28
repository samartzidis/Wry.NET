namespace Wry.NET.Bridge;

/// <summary>
/// Call-scoped context passed to bridge service methods when declared as a parameter.
/// Use this to access the window that sent the current IPC message (e.g. for window-specific logic).
/// </summary>
/// <example>
/// <code>
/// public string GetTitle(CallContext ctx)
/// {
///     return ctx.Window?.Title ?? "";
/// }
/// </code>
/// </example>
public sealed class CallContext
{
    /// <summary>
    /// The window that sent the current bridge call, or null if unknown.
    /// Pass it to <see cref="WryBridge.EmitToWindow(WryWindow?, string)"/> to reply to that window only.
    /// </summary>
    public WryWindow? Window => Caller as WryWindow;

    /// <summary>
    /// Whatever identifies the caller to the dispatcher. In an app this is the <see cref="WryWindow"/>;
    /// the dispatcher itself only compares it, so tests can pass any object.
    /// </summary>
    internal object? Caller { get; }

    internal CallContext(object? caller)
    {
        Caller = caller;
    }
}
