namespace Wry.NET;

// ---------------------------------------------------------------------------
// Enums
// ---------------------------------------------------------------------------

/// <summary>
/// WebView theme. Windows only.
/// </summary>
public enum WryTheme
{
    /// <summary>Follow system preference.</summary>
    Auto = 0,
    /// <summary>Dark theme.</summary>
    Dark = 1,
    /// <summary>Light theme.</summary>
    Light = 2,
}

/// <summary>
/// Scrollbar style. Windows only.
/// </summary>
public enum WryScrollBarStyle
{
    /// <summary>Browser default scrollbar style.</summary>
    Default = 0,
    /// <summary>Fluent UI style overlay scrollbars.</summary>
    FluentOverlay = 1,
}

/// <summary>
/// Mouse cursor icon shown while hovering over the window.
/// </summary>
public enum WryCursorIcon
{
    Default = 0,
    Crosshair = 1,
    Hand = 2,
    Arrow = 3,
    Move = 4,
    Text = 5,
    Wait = 6,
    Help = 7,
    Progress = 8,
    NotAllowed = 9,
    ContextMenu = 10,
    Cell = 11,
    VerticalText = 12,
    Alias = 13,
    Copy = 14,
    NoDrop = 15,
    Grab = 16,
    Grabbing = 17,
    AllScroll = 18,
    ZoomIn = 19,
    ZoomOut = 20,
    EResize = 21,
    NResize = 22,
    NeResize = 23,
    NwResize = 24,
    SResize = 25,
    SeResize = 26,
    SwResize = 27,
    WResize = 28,
    EwResize = 29,
    NsResize = 30,
    NeswResize = 31,
    NwseResize = 32,
    ColResize = 33,
    RowResize = 34,
}

/// <summary>
/// Requested user attention level (e.g. taskbar flash / dock bounce).
/// </summary>
public enum WryUserAttentionType
{
    /// <summary>Clear any pending attention request.</summary>
    None = 0,
    /// <summary>Attracts attention until the application is in focus.</summary>
    Critical = 1,
    /// <summary>A less intense attention request (default on most platforms).</summary>
    Informational = 2,
}

/// <summary>
/// Taskbar progress indicator state.
/// </summary>
public enum WryProgressState
{
    None = 0,
    Normal = 1,
    Indeterminate = 2,
    Paused = 3,
    Error = 4,
}

/// <summary>
/// Direction to drag-resize the window from, for a custom resize edge/corner.
/// </summary>
public enum WryResizeDirection
{
    East = 0,
    North = 1,
    NorthEast = 2,
    NorthWest = 3,
    South = 4,
    SouthEast = 5,
    SouthWest = 6,
    West = 7,
}

/// <summary>
/// Keyboard modifier keys held during a mouse or keyboard event.
/// </summary>
[Flags]
public enum WryModifiers
{
    None = 0,
    Shift = 1,
    Control = 2,
    Alt = 4,
    /// <summary>The "Windows" key on PC, "Command" key on Mac.</summary>
    Super = 8,
}

/// <summary>
/// Mouse button involved in a <see cref="WryWindow.MouseInput"/> event.
/// </summary>
public enum WryMouseButton
{
    Left = 0,
    Right = 1,
    Middle = 2,
    /// <summary>A button not covered by Left/Right/Middle; see the event's OtherCode.</summary>
    Other = 3,
}

/// <summary>
/// Phase of a mouse wheel / touchpad scroll gesture.
/// </summary>
public enum WryTouchPhase
{
    Started = 0,
    Moved = 1,
    Ended = 2,
    Cancelled = 3,
}

/// <summary>
/// Whether a key was pressed or released.
/// </summary>
public enum WryKeyState
{
    Pressed = 0,
    Released = 1,
}

/// <summary>
/// Background throttling policy for when the webview is not visible.
/// macOS 14+ / iOS 17+ only.
/// </summary>
public enum WryBackgroundThrottlingPolicy
{
    /// <summary>Background throttling is disabled.</summary>
    Disabled = 0,
    /// <summary>Fully suspend tasks when not in a window (default browser behavior).</summary>
    Suspend = 1,
    /// <summary>Limit processing but don't fully suspend tasks.</summary>
    Throttle = 2,
}

/// <summary>
/// Drag-drop event type, indicating which phase of a drag-drop operation occurred.
/// </summary>
public enum DragDropEventType
{
    /// <summary>A drag operation has entered the webview.</summary>
    Enter = 0,
    /// <summary>A drag operation is moving over the webview.</summary>
    Over = 1,
    /// <summary>File(s) have been dropped onto the webview.</summary>
    Drop = 2,
    /// <summary>The drag operation was cancelled or left the webview.</summary>
    Leave = 3,
}

/// <summary>
/// Page load event type, indicating whether a page load started or finished.
/// </summary>
public enum WryPageLoadEvent
{
    /// <summary>The page has started loading.</summary>
    Started = 0,
    /// <summary>The page has finished loading.</summary>
    Finished = 1,
}

// ---------------------------------------------------------------------------
// Structs
// ---------------------------------------------------------------------------

/// <summary>
/// RGBA color with 8-bit channels.
/// </summary>
public readonly record struct WryColor(byte R, byte G, byte B, byte A = 255)
{
    public static WryColor White => new(255, 255, 255);
    public static WryColor Black => new(0, 0, 0);
    public static WryColor Transparent => new(0, 0, 0, 0);
}

/// <summary>
/// Information about a display monitor.
/// </summary>
public readonly record struct MonitorInfo(
    int X,
    int Y,
    int Width,
    int Height,
    double ScaleFactor
);

// ---------------------------------------------------------------------------
// Event args
// ---------------------------------------------------------------------------

/// <summary>
/// Event args for IPC messages received from the webview.
/// </summary>
public sealed class IpcMessageEventArgs : EventArgs
{
    /// <summary>The message body sent from JavaScript.</summary>
    public string Message { get; }

    /// <summary>The origin URL of the page that sent the message.</summary>
    public string Url { get; }

    public IpcMessageEventArgs(string message, string url)
    {
        Message = message;
        Url = url;
    }
}

/// <summary>
/// Event args for the close-requested event. Set <see cref="Cancel"/> to
/// true to prevent the window from closing.
/// </summary>
public sealed class CloseRequestedEventArgs : EventArgs
{
    /// <summary>Set to true to prevent the window from closing.</summary>
    public bool Cancel { get; set; }
}

/// <summary>
/// Event args raised when all windows have closed or when
/// <see cref="WryApp.Exit"/> is called. Set <see cref="Cancel"/> to true to
/// keep the event loop running. If no handler cancels, the application exits.
/// </summary>
public sealed class ExitRequestedEventArgs : EventArgs
{
    /// <summary>
    /// The exit code if this was a programmatic exit via <see cref="WryApp.Exit"/>,
    /// or null if the last window was closed by the user.
    /// </summary>
    public int? ExitCode { get; }

    /// <summary>Set to true to prevent the application from exiting.</summary>
    public bool Cancel { get; set; }

    internal ExitRequestedEventArgs(int? exitCode) => ExitCode = exitCode;
}

/// <summary>
/// Event args raised when a window has closed (see <see cref="WryWindow.WindowDestroyed"/>).
/// </summary>
public sealed class WindowDestroyedEventArgs : EventArgs
{
    /// <summary>Window id that was destroyed.</summary>
    public nuint WindowId { get; }
    /// <summary>The window that closed (no longer in <see cref="WryApp.Windows"/>).</summary>
    public WryWindow? Window { get; }

    internal WindowDestroyedEventArgs(nuint windowId, WryWindow? window)
    {
        WindowId = windowId;
        Window = window;
    }
}

/// <summary>
/// Event args for window resize events.
/// </summary>
public sealed class SizeChangedEventArgs : EventArgs
{
    /// <summary>New width in physical pixels.</summary>
    public int Width { get; }
    /// <summary>New height in physical pixels.</summary>
    public int Height { get; }

    public SizeChangedEventArgs(int width, int height)
    {
        Width = width;
        Height = height;
    }
}

/// <summary>
/// Event args for window move events.
/// </summary>
public sealed class PositionChangedEventArgs : EventArgs
{
    /// <summary>New X position.</summary>
    public int X { get; }
    /// <summary>New Y position.</summary>
    public int Y { get; }

    public PositionChangedEventArgs(int x, int y)
    {
        X = x;
        Y = y;
    }
}

/// <summary>
/// Event args for window focus change events.
/// </summary>
public sealed class FocusChangedEventArgs : EventArgs
{
    /// <summary>True if the window gained focus, false if lost.</summary>
    public bool Focused { get; }

    public FocusChangedEventArgs(bool focused) => Focused = focused;
}

/// <summary>
/// Event args raised when the OS theme (light/dark) changes.
/// </summary>
public sealed class ThemeChangedEventArgs : EventArgs
{
    /// <summary>The new theme.</summary>
    public WryTheme Theme { get; }

    public ThemeChangedEventArgs(WryTheme theme) => Theme = theme;
}

/// <summary>
/// Event args raised when the window's DPI scale factor changes. The suggested
/// size is informational only - it cannot be overridden through this event.
/// </summary>
public sealed class ScaleFactorChangedEventArgs : EventArgs
{
    /// <summary>The new DPI scale factor.</summary>
    public double ScaleFactor { get; }

    /// <summary>The OS-suggested new inner width, in physical pixels.</summary>
    public int SuggestedWidth { get; }

    /// <summary>The OS-suggested new inner height, in physical pixels.</summary>
    public int SuggestedHeight { get; }

    public ScaleFactorChangedEventArgs(double scaleFactor, int suggestedWidth, int suggestedHeight)
    {
        ScaleFactor = scaleFactor;
        SuggestedWidth = suggestedWidth;
        SuggestedHeight = suggestedHeight;
    }
}

/// <summary>
/// Event args raised when the keyboard modifier keys change.
/// </summary>
public sealed class ModifiersChangedEventArgs : EventArgs
{
    /// <summary>The current modifier keys held.</summary>
    public WryModifiers Modifiers { get; }

    public ModifiersChangedEventArgs(WryModifiers modifiers) => Modifiers = modifiers;
}

/// <summary>
/// Event args raised when the cursor moves over the window.
/// </summary>
public sealed class CursorMovedEventArgs : EventArgs
{
    /// <summary>Cursor X position in physical pixels, relative to the top-left of the window.</summary>
    public int X { get; }

    /// <summary>Cursor Y position in physical pixels, relative to the top-left of the window.</summary>
    public int Y { get; }

    /// <summary>Modifier keys held at the time of the event.</summary>
    public WryModifiers Modifiers { get; }

    public CursorMovedEventArgs(int x, int y, WryModifiers modifiers)
    {
        X = x;
        Y = y;
        Modifiers = modifiers;
    }
}

/// <summary>
/// Event args raised for a mouse wheel or touchpad scroll gesture.
/// </summary>
public sealed class MouseWheelEventArgs : EventArgs
{
    /// <summary>Horizontal scroll delta. Line count if <see cref="IsPixelDelta"/> is false, physical pixels otherwise.</summary>
    public double DeltaX { get; }

    /// <summary>Vertical scroll delta. Line count if <see cref="IsPixelDelta"/> is false, physical pixels otherwise.</summary>
    public double DeltaY { get; }

    /// <summary>True if DeltaX/DeltaY are physical pixels (e.g. touchpad); false if line/row counts (e.g. mouse wheel).</summary>
    public bool IsPixelDelta { get; }

    /// <summary>Phase of the scroll gesture.</summary>
    public WryTouchPhase Phase { get; }

    /// <summary>Modifier keys held at the time of the event.</summary>
    public WryModifiers Modifiers { get; }

    public MouseWheelEventArgs(double deltaX, double deltaY, bool isPixelDelta, WryTouchPhase phase, WryModifiers modifiers)
    {
        DeltaX = deltaX;
        DeltaY = deltaY;
        IsPixelDelta = isPixelDelta;
        Phase = phase;
        Modifiers = modifiers;
    }
}

/// <summary>
/// Event args raised for a mouse button press or release.
/// </summary>
public sealed class MouseInputEventArgs : EventArgs
{
    /// <summary>True if the button was pressed, false if released.</summary>
    public bool Pressed { get; }

    /// <summary>Which button was involved.</summary>
    public WryMouseButton Button { get; }

    /// <summary>The raw platform button code when <see cref="Button"/> is <see cref="WryMouseButton.Other"/>; 0 otherwise.</summary>
    public int OtherCode { get; }

    /// <summary>Modifier keys held at the time of the event.</summary>
    public WryModifiers Modifiers { get; }

    public MouseInputEventArgs(bool pressed, WryMouseButton button, int otherCode, WryModifiers modifiers)
    {
        Pressed = pressed;
        Button = button;
        OtherCode = otherCode;
        Modifiers = modifiers;
    }
}

/// <summary>
/// Event args raised for a raw keyboard key press or release. A text-input app should read
/// typed text from the webview's own DOM/JS input events instead; this event is for apps that
/// want raw key state outside the webview (global shortcuts, WASD-style movement, etc).
/// </summary>
public sealed class KeyEventArgs : EventArgs
{
    /// <summary>Whether the key was pressed or released.</summary>
    public WryKeyState State { get; }

    /// <summary>The layout-independent key position, e.g. "KeyA", "ArrowUp", "Enter".</summary>
    public string PhysicalKey { get; }

    /// <summary>The character/key produced under the active layout, e.g. "a", "A", "Enter", "Shift".</summary>
    public string LogicalKey { get; }

    /// <summary>Typed text for this keypress (may include dead-key composition), or null if none.</summary>
    public string? Text { get; }

    /// <summary>True if this is an auto-repeat from a held key.</summary>
    public bool Repeat { get; }

    /// <summary>True if this event was synthesized (e.g. to report keys already held when the window gained focus).</summary>
    public bool IsSynthetic { get; }

    /// <summary>Modifier keys held at the time of the event.</summary>
    public WryModifiers Modifiers { get; }

    public KeyEventArgs(WryKeyState state, string physicalKey, string logicalKey, string? text, bool repeat, bool isSynthetic, WryModifiers modifiers)
    {
        State = state;
        PhysicalKey = physicalKey;
        LogicalKey = logicalKey;
        Text = text;
        Repeat = repeat;
        IsSynthetic = isSynthetic;
        Modifiers = modifiers;
    }
}

/// <summary>
/// Event args for navigation requests. Set <see cref="Cancel"/> to true
/// to block the navigation.
/// </summary>
public sealed class NavigatingEventArgs : EventArgs
{
    /// <summary>The URL the webview is about to navigate to.</summary>
    public string Url { get; }

    /// <summary>Set to true to block this navigation.</summary>
    public bool Cancel { get; set; }

    public NavigatingEventArgs(string url) => Url = url;
}

/// <summary>
/// Event args for drag-drop events on the webview.
/// Set <see cref="BlockDefault"/> to true to suppress the OS default behavior
/// (which would otherwise allow native file drop on &lt;input type="file"&gt;).
/// </summary>
public sealed class DragDropEventArgs : EventArgs
{
    /// <summary>The drag-drop event phase.</summary>
    public DragDropEventType Type { get; }

    /// <summary>
    /// File paths being dragged or dropped. Non-null for
    /// <see cref="DragDropEventType.Enter"/> and <see cref="DragDropEventType.Drop"/>.
    /// </summary>
    public string[]? Paths { get; }

    /// <summary>Cursor X position relative to the webview.</summary>
    public int X { get; }

    /// <summary>Cursor Y position relative to the webview.</summary>
    public int Y { get; }

    /// <summary>Set to true to block the OS default drag-drop behavior.</summary>
    public bool BlockDefault { get; set; }

    public DragDropEventArgs(DragDropEventType type, string[]? paths, int x, int y)
    {
        Type = type;
        Paths = paths;
        X = x;
        Y = y;
    }
}

/// <summary>
/// Event args for page load events (started/finished).
/// </summary>
public sealed class PageLoadEventArgs : EventArgs
{
    /// <summary>Whether the page started or finished loading.</summary>
    public WryPageLoadEvent Event { get; }

    /// <summary>The URL that is loading or has loaded.</summary>
    public string Url { get; }

    public PageLoadEventArgs(WryPageLoadEvent @event, string url)
    {
        Event = @event;
        Url = url;
    }
}

/// <summary>
/// Represents an incoming custom protocol request.
/// </summary>
public sealed class ProtocolRequest
{
    /// <summary>Full request URI (e.g. "app://localhost/index.html").</summary>
    public string Url { get; }

    /// <summary>HTTP method (e.g. "GET", "POST").</summary>
    public string Method { get; }

    /// <summary>Request headers.</summary>
    public IReadOnlyDictionary<string, string> Headers { get; }

    /// <summary>Request body bytes (empty for GET requests).</summary>
    public byte[] Body { get; }

    public ProtocolRequest(string url, string method, IReadOnlyDictionary<string, string> headers, byte[] body)
    {
        Url = url;
        Method = method;
        Headers = headers;
        Body = body;
    }
}

/// <summary>
/// Response for a custom protocol request.
/// </summary>
public sealed class ProtocolResponse
{
    /// <summary>Response body bytes.</summary>
    public byte[] Data { get; set; } = [];

    /// <summary>MIME content type (e.g. "text/html").</summary>
    public string ContentType { get; set; } = "application/octet-stream";

    /// <summary>HTTP status code.</summary>
    public int StatusCode { get; set; } = 200;

    /// <summary>
    /// Additional response headers. Content-Type is set automatically from
    /// <see cref="ContentType"/>; use this for headers like Cache-Control,
    /// Access-Control-Allow-Origin, etc.
    /// </summary>
    public Dictionary<string, string>? Headers { get; set; }
}
