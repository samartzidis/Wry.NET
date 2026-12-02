using System.Collections.Concurrent;
using System.Net;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Wry.NET;

/// <summary>
/// A native webview window. Configure properties before calling
/// <see cref="WryApp.Run"/>. Post-run operations (from events or dispatch)
/// are available after the event loop starts.
/// </summary>
public sealed class WryWindow
{
    private readonly WryApp _app;
    private nuint _windowId;
    private nint _nativePtr; // set once the window is materialized in the event loop
    private readonly nint _callbackContext;
    private List<GCHandle>? _pinnedProtocolHandles; // keeps protocol handler delegates alive when set at create time
    private bool _preventOverflow;
    private (int Left, int Top, int Right, int Bottom) _preventOverflowMargin;

    /// <summary>Function pointer to ProtocolBridge for use when passing protocols in WryWindowCreateOptions.</summary>
    internal static unsafe nint GetProtocolBridgePointer()
    {
        delegate* unmanaged[Cdecl]<nint, nint, nint, nint, int, nint, nint, void> fp = &ProtocolBridge;
        return (nint)fp;
    }

    /// <summary>Stores GCHandles for protocol handlers passed at create time so delegates stay pinned.</summary>
    internal void AddPinnedProtocolHandles(List<GCHandle> handles)
    {
        _pinnedProtocolHandles ??= [];
        _pinnedProtocolHandles.AddRange(handles);
    }

    /// <summary>
    /// Windows that native callbacks can reach, by their callback context. The context is a key into
    /// this map, not a GCHandle: a callback that arrives after its window was unregistered (it has
    /// closed) finds nothing and does nothing, instead of reading a freed handle.
    /// </summary>
    private static readonly ConcurrentDictionary<nint, WryWindow> s_registered = new();
    private static long s_lastCallbackContext;

    internal WryWindow(WryApp app, WryMenu? menu = null)
    {
        _app = app;
        _ownMenu = menu;
        _callbackContext = (nint)Interlocked.Increment(ref s_lastCallbackContext);
        s_registered[_callbackContext] = this;
    }

    internal void SetWindowId(nuint id) => _windowId = id;

    // =======================================================================
    // Menus
    // =======================================================================

    private WryMenu? _ownMenu;
    private ulong _appliedMenu; // native handle attached to this window (main thread)

    internal void SetInitialMenu(ulong handle) => _appliedMenu = handle;

    /// <summary>
    /// This window's own menu bar (Windows and Linux). Null means the window shows
    /// <see cref="WryApp.Menu"/>, if any. Has no effect on macOS, where the menu bar belongs to the
    /// app: use <see cref="WryApp.Menu"/> there. Set it at creation with <see cref="WryWindowCreateOptions.Menu"/>
    /// to avoid the content area shrinking after the window appears.
    /// </summary>
    public WryMenu? Menu
    {
        get => _ownMenu;
        set
        {
            _ownMenu = value;
            RunOnMainThread(w => w.ApplyMenu());
        }
    }

    /// <summary>Attach the menu this window should show (own menu, else the app menu). Main thread.</summary>
    internal void ApplyMenu()
    {
        if (OperatingSystem.IsMacOS() || _nativePtr == 0) return;
        var target = (_ownMenu ?? _app.Menu)?.Handle ?? 0;
        if (target == _appliedMenu) return;
        if (NativeMethods.wry_window_set_menu(_nativePtr, target))
            _appliedMenu = target;
    }

    /// <summary>
    /// Whether the window's menu bar is shown (Windows and Linux). Hiding keeps the menu attached.
    /// Its accelerators keep working while it is hidden. False when the window
    /// has no menu bar.
    /// </summary>
    public bool IsMenuVisible
    {
        get => NativeMethods.wry_window_is_menu_visible(_nativePtr);
        set => RunOnMainThread(w => NativeMethods.wry_window_set_menu_visible(w._nativePtr, value));
    }

    /// <summary>Windows: set the menu bar's theme. Call it after a menu is attached. No effect on other platforms.</summary>
    public void SetMenuTheme(WryMenuTheme theme)
        => RunOnMainThread(w => NativeMethods.wry_window_set_menu_theme(w._nativePtr, (int)theme));

    /// <summary>
    /// Show <paramref name="menu"/> as a context menu at the mouse cursor. Clicks arrive through the
    /// items' <see cref="WryMenuItemBase.Clicked"/> events and <see cref="WryApp.MenuItemClicked"/>.
    /// </summary>
    public void ShowContextMenu(WryMenu menu) => ShowContextMenuCore(menu, null);

    /// <summary>
    /// Show <paramref name="menu"/> as a context menu at (<paramref name="x"/>, <paramref name="y"/>),
    /// in logical pixels from the top-left of the window's content area: the values of a page's
    /// <c>contextmenu</c> event <c>clientX</c>/<c>clientY</c> (on Linux, offset by the height of a menu bar above the webview).
    /// </summary>
    public void ShowContextMenu(WryMenu menu, double x, double y) => ShowContextMenuCore(menu, (x, y));

    /// <inheritdoc cref="ShowContextMenu(WryMenu)"/>
    public void ShowContextMenu(WrySubmenu menu) => ShowContextMenuCore(menu, null);

    /// <inheritdoc cref="ShowContextMenu(WryMenu, double, double)"/>
    public void ShowContextMenu(WrySubmenu menu, double x, double y) => ShowContextMenuCore(menu, (x, y));

    private void ShowContextMenuCore(WryMenuElement menu, (double X, double Y)? position)
    {
        ArgumentNullException.ThrowIfNull(menu);
        var handle = menu.Handle;
        ObjectDisposedException.ThrowIf(handle == 0, menu);
        // Queued even on the main thread: the menu runs a nested message loop until it closes,
        // which must not happen inside the caller's (possibly native) callback
        Dispatch(w => NativeMethods.wry_window_show_context_menu(
            w._nativePtr, handle, position.HasValue, position?.X ?? 0, position?.Y ?? 0));
    }

    /// <summary>Populate callback function pointers and context on a config struct.</summary>
    internal static unsafe void PopulateCallbacks(ref NativeMethods.WryWindowConfigNative config, nint ctx)
    {
        delegate* unmanaged[Cdecl]<nint, nint, nint, void> ipcFp = &IpcBridge;
        delegate* unmanaged[Cdecl]<nint, byte> closeFp = &CloseBridge;
        delegate* unmanaged[Cdecl]<int, int, nint, void> resizeFp = &ResizeBridge;
        delegate* unmanaged[Cdecl]<int, int, nint, void> moveFp = &MoveBridge;
        delegate* unmanaged[Cdecl]<byte, nint, void> focusFp = &FocusBridge;
        delegate* unmanaged[Cdecl]<int, nint, void> themeChangedFp = &ThemeChangedBridge;
        delegate* unmanaged[Cdecl]<nint, void> decorationsClickFp = &DecorationsClickBridge;
        delegate* unmanaged[Cdecl]<double, int, int, nint, void> scaleFactorFp = &ScaleFactorChangedBridge;
        delegate* unmanaged[Cdecl]<int, nint, void> modifiersFp = &ModifiersChangedBridge;
        delegate* unmanaged[Cdecl]<int, int, int, nint, void> cursorMovedFp = &CursorMovedBridge;
        delegate* unmanaged[Cdecl]<nint, void> cursorEnteredFp = &CursorEnteredBridge;
        delegate* unmanaged[Cdecl]<nint, void> cursorLeftFp = &CursorLeftBridge;
        delegate* unmanaged[Cdecl]<double, double, int, int, int, nint, void> mouseWheelFp = &MouseWheelBridge;
        delegate* unmanaged[Cdecl]<int, int, int, int, nint, void> mouseInputFp = &MouseInputBridge;
        delegate* unmanaged[Cdecl]<int, nint, nint, nint, byte, byte, int, nint, void> keyboardFp = &KeyboardBridge;
        delegate* unmanaged[Cdecl]<nint, nint, byte> navFp = &NavigationBridge;
        delegate* unmanaged[Cdecl]<int, nint, nint, void> plFp = &PageLoadBridge;
        delegate* unmanaged[Cdecl]<int, nint, int, int, int, nint, byte> ddFp = &DragDropBridge;

        config.IpcHandler = (nint)ipcFp;
        config.IpcHandlerCtx = ctx;
        config.CloseHandler = (nint)closeFp;
        config.CloseHandlerCtx = ctx;
        config.ResizeHandler = (nint)resizeFp;
        config.ResizeHandlerCtx = ctx;
        config.MoveHandler = (nint)moveFp;
        config.MoveHandlerCtx = ctx;
        config.FocusHandler = (nint)focusFp;
        config.FocusHandlerCtx = ctx;
        config.ThemeChangedHandler = (nint)themeChangedFp;
        config.ThemeChangedHandlerCtx = ctx;
        config.DecorationsClickHandler = (nint)decorationsClickFp;
        config.DecorationsClickHandlerCtx = ctx;
        config.ScaleFactorHandler = (nint)scaleFactorFp;
        config.ScaleFactorHandlerCtx = ctx;
        config.ModifiersHandler = (nint)modifiersFp;
        config.ModifiersHandlerCtx = ctx;
        config.CursorMovedHandler = (nint)cursorMovedFp;
        config.CursorMovedHandlerCtx = ctx;
        config.CursorEnteredHandler = (nint)cursorEnteredFp;
        config.CursorEnteredHandlerCtx = ctx;
        config.CursorLeftHandler = (nint)cursorLeftFp;
        config.CursorLeftHandlerCtx = ctx;
        config.MouseWheelHandler = (nint)mouseWheelFp;
        config.MouseWheelHandlerCtx = ctx;
        config.MouseInputHandler = (nint)mouseInputFp;
        config.MouseInputHandlerCtx = ctx;
        config.KeyboardHandler = (nint)keyboardFp;
        config.KeyboardHandlerCtx = ctx;
        config.NavigationHandler = (nint)navFp;
        config.NavigationHandlerCtx = ctx;
        config.PageLoadHandler = (nint)plFp;
        config.PageLoadHandlerCtx = ctx;
        config.DragDropHandler = (nint)ddFp;
        config.DragDropHandlerCtx = ctx;
    }

    /// <summary>The ctx native callbacks pass back for this window (see <see cref="Recover"/>).</summary>
    internal nint CallbackContext => _callbackContext;

    /// <summary>The native WryWindow pointer (valid when live, 0 otherwise).</summary>
    internal nint NativePtr => _nativePtr;

    /// <summary>Whether the native window has been materialized (post-run).</summary>
    public bool IsLive => _nativePtr != 0;

    /// <summary>Window id (assigned at creation). Use for OwnerWindowId / ParentWindowId on another window.</summary>
    public nuint Id => _windowId;

    // =======================================================================
    // Events
    // =======================================================================

    /// <summary>Raised when an IPC message is received from JavaScript.</summary>
    public event EventHandler<IpcMessageEventArgs>? IpcMessageReceived;

    /// <summary>Raised when the window close is requested. Set Cancel=true to prevent.</summary>
    public event EventHandler<CloseRequestedEventArgs>? CloseRequested;

    /// <summary>Raised when the window is resized.</summary>
    public event EventHandler<SizeChangedEventArgs>? Resized;

    /// <summary>Raised when the window is moved.</summary>
    public event EventHandler<PositionChangedEventArgs>? Moved;

    /// <summary>Raised when the window gains or loses focus.</summary>
    public event EventHandler<FocusChangedEventArgs>? FocusChanged;

    /// <summary>Raised when the OS theme (light/dark) changes.</summary>
    public event EventHandler<ThemeChangedEventArgs>? ThemeChanged;

    /// <summary>Raised when the user double-clicks the titlebar/decorations. Windows only.</summary>
    public event EventHandler? DecorationsClicked;

    /// <summary>Raised when the window's DPI scale factor changes (e.g. moved to a different monitor).</summary>
    public event EventHandler<ScaleFactorChangedEventArgs>? ScaleFactorChanged;

    /// <summary>Raised when the keyboard modifier keys change.</summary>
    public event EventHandler<ModifiersChangedEventArgs>? ModifiersChanged;

    /// <summary>Raised when the cursor moves over the window.</summary>
    public event EventHandler<CursorMovedEventArgs>? CursorMoved;

    /// <summary>Raised when the cursor enters the window.</summary>
    public event EventHandler? CursorEntered;

    /// <summary>Raised when the cursor leaves the window.</summary>
    public event EventHandler? CursorLeft;

    /// <summary>Raised for a mouse wheel or touchpad scroll gesture.</summary>
    public event EventHandler<MouseWheelEventArgs>? MouseWheel;

    /// <summary>Raised for a mouse button press or release.</summary>
    public event EventHandler<MouseInputEventArgs>? MouseInput;

    /// <summary>
    /// Raised for a raw keyboard key press or release. A text-input app should read typed text
    /// from the webview's own DOM/JS input events instead; this event is for apps that want raw
    /// key state outside the webview (global shortcuts, WASD-style movement, etc).
    /// </summary>
    public event EventHandler<KeyEventArgs>? KeyboardInput;

    /// <summary>
    /// Raised before the webview navigates to a new URL. Set Cancel=true to block.
    /// </summary>
    public event EventHandler<NavigatingEventArgs>? Navigating;

    /// <summary>
    /// Raised when a page starts or finishes loading.
    /// </summary>
    public event EventHandler<PageLoadEventArgs>? PageLoad;

    /// <summary>
    /// Raised when files are dragged over, dropped onto, or leave the webview.
    /// Set <see cref="DragDropEventArgs.BlockDefault"/> to true to suppress
    /// the OS default behavior.
    /// </summary>
    public event EventHandler<DragDropEventArgs>? DragDrop;

    /// <summary>
    /// Raised once, on the main thread, when this window has closed, however it closed: the title-bar
    /// close button (when <see cref="CloseRequested"/> allows it), <see cref="Close"/> from any thread,
    /// or the OS destroying it (e.g. with its owner). After this, the window's methods and properties
    /// do nothing and return defaults.
    /// </summary>
    public event EventHandler<EventArgs>? WindowDestroyed;

    // =======================================================================
    // Properties (set before app.Run() to configure; getters available post-run)
    // =======================================================================

    /// <summary>Get or set the window title.</summary>
    public string? Title
    {
        get => NativeMethods.ReadAndFreeNativeString(NativeMethods.wry_window_get_title(_nativePtr));
        set { if (value is not null) RunOnMainThread(w => NativeMethods.wry_window_set_title(w._nativePtr, value)); }
    }

    /// <summary>Get the current URL, or set a URL to navigate to.</summary>
    public string? Url
    {
        get => NativeMethods.ReadAndFreeNativeString(NativeMethods.wry_window_get_url(_nativePtr));
        set { if (value is not null) RunOnMainThread(w => NativeMethods.wry_window_load_url(w._nativePtr, value)); }
    }

    /// <summary>Set HTML content to load.</summary>
    public string? Html
    {
        set { if (value is not null) RunOnMainThread(w => NativeMethods.wry_window_load_html(w._nativePtr, value)); }
    }

    /// <summary>Get or set window size in logical pixels.</summary>
    public (int Width, int Height) Size
    {
        get { NativeMethods.wry_window_get_size(_nativePtr, out var w, out var h); return (w, h); }
        set => RunOnMainThread(w => NativeMethods.wry_window_set_size(w._nativePtr, value.Width, value.Height));
    }

    /// <summary>Get or set window position in logical pixels.</summary>
    public (int X, int Y) Position
    {
        get { NativeMethods.wry_window_get_position(_nativePtr, out var x, out var y); return (x, y); }
        set => RunOnMainThread(w => NativeMethods.wry_window_set_position(w._nativePtr, value.X, value.Y));
    }

    /// <summary>
    /// Get the window's content-area position in logical pixels, excluding decorations
    /// (title bar, borders). Returns null if unsupported on this platform.
    /// </summary>
    public (int X, int Y)? InnerPosition
    {
        get
        {
            if (!NativeMethods.wry_window_get_inner_position(_nativePtr, out var x, out var y))
                return null;
            return (x, y);
        }
    }

    /// <summary>Get the window size in logical pixels, including decorations (title bar, borders).</summary>
    public (int Width, int Height) OuterSize
    {
        get { NativeMethods.wry_window_get_outer_size(_nativePtr, out var w, out var h); return (w, h); }
    }

    // =======================================================================
    // Cursor control
    // =======================================================================

    /// <summary>Set the cursor icon shown while hovering over the window.</summary>
    public WryCursorIcon CursorIcon
    {
        set => RunOnMainThread(w => NativeMethods.wry_window_set_cursor_icon(w._nativePtr, (int)value));
    }

    /// <summary>
    /// Set the cursor position in logical pixels, relative to the top-left of the window's
    /// content area (not the screen). Returns false if unsupported on this platform.
    /// Must be called from the main thread (event callback or dispatch).
    /// </summary>
    public bool SetCursorPosition(int x, int y)
        => NativeMethods.wry_window_set_cursor_position(_nativePtr, x, y);

    /// <summary>
    /// Grab or release the cursor, confining it to the window and hiding the OS cursor while grabbed.
    /// Returns false if unsupported on this platform.
    /// Note (macOS): grabbing locks the cursor at a fixed location rather than confining it to the
    /// window, which can look visually awkward.
    /// Must be called from the main thread (event callback or dispatch).
    /// </summary>
    public bool SetCursorGrab(bool grab)
        => NativeMethods.wry_window_set_cursor_grab(_nativePtr, grab);

    /// <summary>Show or hide the OS cursor while it is over the window.</summary>
    public bool CursorVisible
    {
        set => RunOnMainThread(w => NativeMethods.wry_window_set_cursor_visible(w._nativePtr, value));
    }

    /// <summary>
    /// When true, the window ignores all mouse events, letting them pass through to whatever is
    /// behind it. Returns false if unsupported on this platform.
    /// Must be called from the main thread (event callback or dispatch).
    /// </summary>
    public bool SetIgnoreCursorEvents(bool ignore)
        => NativeMethods.wry_window_set_ignore_cursor_events(_nativePtr, ignore);

    /// <summary>
    /// Get the current cursor position in logical pixels, relative to the top-left of the screen
    /// (not the window - note the asymmetry with <see cref="SetCursorPosition"/>, inherited from tao).
    /// Returns null if unsupported on this platform.
    /// </summary>
    public (int X, int Y)? CursorPosition
    {
        get
        {
            if (!NativeMethods.wry_window_get_cursor_position(_nativePtr, out var x, out var y))
                return null;
            return (x, y);
        }
    }

    // =======================================================================
    // Attention / taskbar / IME position
    // =======================================================================

    /// <summary>Request user attention (e.g. taskbar flash / dock bounce).</summary>
    public void RequestUserAttention(WryUserAttentionType kind)
        => RunOnMainThread(w => NativeMethods.wry_window_request_user_attention(w._nativePtr, (int)kind));

    /// <summary>
    /// Set the taskbar progress indicator. Pass null for <paramref name="state"/> or
    /// <paramref name="progress"/> to leave that part unchanged.
    /// </summary>
    public void SetProgressBar(WryProgressState? state, ulong? progress)
        => RunOnMainThread(w => NativeMethods.wry_window_set_progress_bar(
            w._nativePtr,
            state.HasValue ? 1 : 0, (int)(state ?? 0),
            progress.HasValue ? 1 : 0, progress ?? 0));

    /// <summary>Set the position of the IME candidate window, in logical pixels relative to the window's content area.</summary>
    public void SetImePosition(int x, int y)
        => RunOnMainThread(w => NativeMethods.wry_window_set_ime_position(w._nativePtr, x, y));

    // =======================================================================
    // Drag operations / workspace visibility
    // =======================================================================

    /// <summary>
    /// Begin dragging the window from its current cursor position (e.g. for a custom titlebar).
    /// Call from a mouse-down handler. Returns false on failure.
    /// Must be called from the main thread (event callback or dispatch).
    /// </summary>
    public bool DragWindow() => NativeMethods.wry_window_drag_window(_nativePtr);

    /// <summary>
    /// Begin resizing the window from its current cursor position in the given direction
    /// (e.g. for a custom resize edge/corner). Call from a mouse-down handler. Returns false on failure.
    /// Must be called from the main thread (event callback or dispatch).
    /// </summary>
    public bool DragResizeWindow(WryResizeDirection direction)
        => NativeMethods.wry_window_drag_resize_window(_nativePtr, (int)direction);

    /// <summary>Set whether the window is visible on all workspaces/spaces. macOS/Linux only; no-op on Windows.</summary>
    public bool VisibleOnAllWorkspaces
    {
        set => RunOnMainThread(w => NativeMethods.wry_window_set_visible_on_all_workspaces(w._nativePtr, value));
    }

    /// <summary>Set minimum window inner size in logical pixels. Use (0, 0) to clear the constraint.</summary>
    public (int Width, int Height) MinSize
    {
        set => RunOnMainThread(w => NativeMethods.wry_window_set_min_size(w._nativePtr, value.Width, value.Height));
    }

    /// <summary>Set maximum window inner size in logical pixels. Use (0, 0) to clear the constraint.</summary>
    public (int Width, int Height) MaxSize
    {
        set => RunOnMainThread(w => NativeMethods.wry_window_set_max_size(w._nativePtr, value.Width, value.Height));
    }

    /// <summary>Get or set window theme. Auto = follow system; Dark/Light force a theme.</summary>
    public WryTheme Theme
    {
        get => (WryTheme)NativeMethods.wry_window_get_theme(_nativePtr);
        set => RunOnMainThread(w => NativeMethods.wry_window_set_theme(w._nativePtr, (int)value));
    }

    /// <summary>Get or set whether the window is resizable.</summary>
    public bool Resizable
    {
        get => NativeMethods.wry_window_get_resizable(_nativePtr);
        set => RunOnMainThread(w => NativeMethods.wry_window_set_resizable(w._nativePtr, value));
    }

    /// <summary>Get or set fullscreen state.</summary>
    public bool Fullscreen
    {
        get => NativeMethods.wry_window_get_fullscreen(_nativePtr);
        set => RunOnMainThread(w => NativeMethods.wry_window_set_fullscreen(w._nativePtr, value));
    }

    /// <summary>Get or set maximized state.</summary>
    public bool Maximized
    {
        get => NativeMethods.wry_window_get_maximized(_nativePtr);
        set => RunOnMainThread(w => NativeMethods.wry_window_set_maximized(w._nativePtr, value));
    }

    /// <summary>Get or set minimized state.</summary>
    public bool Minimized
    {
        get => NativeMethods.wry_window_get_minimized(_nativePtr);
        set => RunOnMainThread(w => NativeMethods.wry_window_set_minimized(w._nativePtr, value));
    }

    /// <summary>Get or set always-on-top state.</summary>
    public bool Topmost
    {
        get => NativeMethods.wry_window_get_topmost(_nativePtr);
        set => RunOnMainThread(w => NativeMethods.wry_window_set_topmost(w._nativePtr, value));
    }

    /// <summary>Get whether the window currently has input focus.</summary>
    public bool IsFocused => NativeMethods.wry_window_get_focused(_nativePtr);

    /// <summary>Get or set window visibility.</summary>
    public bool Visible
    {
        get => NativeMethods.wry_window_get_visible(_nativePtr);
        set => RunOnMainThread(w => NativeMethods.wry_window_set_visible(w._nativePtr, value));
    }

    /// <summary>Get or set whether the window has title bar and borders.</summary>
    public bool Decorations
    {
        get => NativeMethods.wry_window_get_decorated(_nativePtr);
        set => RunOnMainThread(w => NativeMethods.wry_window_set_decorations(w._nativePtr, value));
    }

    /// <summary>Hide or show the window in the taskbar. Windows, Linux.</summary>
    public bool SkipTaskbar
    {
        set => RunOnMainThread(w => NativeMethods.wry_window_set_skip_taskbar(w._nativePtr, value));
    }

    /// <summary>Prevent window content from being captured (e.g. screen capture). Windows, macOS.</summary>
    public bool ContentProtected
    {
        set => RunOnMainThread(w => NativeMethods.wry_window_set_content_protected(w._nativePtr, value));
    }

    /// <summary>Show or hide drop shadow for undecorated windows. Windows.</summary>
    public bool Shadow
    {
        set => RunOnMainThread(w => NativeMethods.wry_window_set_shadow(w._nativePtr, value));
    }

    /// <summary>Keep the window below other windows.</summary>
    public bool AlwaysOnBottom
    {
        set => RunOnMainThread(w => NativeMethods.wry_window_set_always_on_bottom(w._nativePtr, value));
    }

    /// <summary>Get or set whether the window can be maximized.</summary>
    public bool Maximizable
    {
        get => NativeMethods.wry_window_get_maximizable(_nativePtr);
        set => RunOnMainThread(w => NativeMethods.wry_window_set_maximizable(w._nativePtr, value));
    }

    /// <summary>Get or set whether the window can be minimized.</summary>
    public bool Minimizable
    {
        get => NativeMethods.wry_window_get_minimizable(_nativePtr);
        set => RunOnMainThread(w => NativeMethods.wry_window_set_minimizable(w._nativePtr, value));
    }

    /// <summary>Get or set whether the window can be closed (e.g. close button).</summary>
    public bool Closable
    {
        get => NativeMethods.wry_window_get_closable(_nativePtr);
        set => RunOnMainThread(w => NativeMethods.wry_window_set_closable(w._nativePtr, value));
    }

    /// <summary>Allow or prevent the window from receiving keyboard focus.</summary>
    public bool Focusable
    {
        set => RunOnMainThread(w => NativeMethods.wry_window_set_focusable(w._nativePtr, value));
    }

    /// <summary>
    /// Get or set whether the window can receive mouse and keyboard input.
    /// Set to false on the owner window while a modal dialog is open; set back to true before closing the dialog.
    /// </summary>
    /// <exception cref="PlatformNotSupportedException">Not supported on this platform; only Windows is supported.</exception>
    public bool Enabled
    {
        get
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                throw new PlatformNotSupportedException("Window enable/disable is supported only on Windows.");
            return NativeMethods.wry_window_is_enabled(_nativePtr);
        }
        set
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                throw new PlatformNotSupportedException("Window enable/disable is supported only on Windows.");
            RunOnMainThread(w => NativeMethods.wry_window_set_enabled(w._nativePtr, value));
        }
    }

    /// <summary>Keep window within current monitor bounds when moved or resized.</summary>
    public bool PreventOverflow
    {
        get => _preventOverflow;
        set => _preventOverflow = value;
    }

    /// <summary>Set prevent-overflow margin in physical pixels (left, top, right, bottom). Use (0,0,0,0) for no margin.</summary>
    public void SetPreventOverflowMargin(int left, int top, int right, int bottom)
    {
        _preventOverflowMargin = (left, top, right, bottom);
    }

    /// <summary>Set the webview zoom level (1.0 = 100%).</summary>
    public double Zoom
    {
        set => RunOnMainThread(w => NativeMethods.wry_window_set_zoom(w._nativePtr, value));
    }

    /// <summary>Enable/disable devtools.</summary>
    public bool DevTools
    {
        set => RunOnMainThread(w =>
        {
            if (value) NativeMethods.wry_window_open_devtools(w._nativePtr);
            else NativeMethods.wry_window_close_devtools(w._nativePtr);
        });
    }

    /// <summary>Set background color. Ignored if Transparent is true.</summary>
    public WryColor BackgroundColor
    {
        set => RunOnMainThread(w => NativeMethods.wry_window_set_background_color(w._nativePtr, value.R, value.G, value.B, value.A));
    }

    /// <summary>
    /// Set the window icon from raw RGBA pixel data (4 bytes per pixel, row-major).
    /// Pass null or empty to clear. Windows and Linux only; macOS uses the .app bundle icon.
    /// </summary>
    public unsafe void SetIcon(byte[]? rgbaData, int width, int height)
    {
        RunOnMainThread(w =>
        {
            if (rgbaData is null || rgbaData.Length == 0)
            {
                NativeMethods.wry_window_set_icon(w._nativePtr, 0, 0, 0, 0);
                return;
            }
            fixed (byte* ptr = rgbaData)
            {
                NativeMethods.wry_window_set_icon(w._nativePtr, (nint)ptr, rgbaData.Length, width, height);
            }
        });
    }

    /// <summary>
    /// Set the window icon from encoded image file bytes (PNG, ICO, JPEG, BMP, GIF).
    /// Pass null or empty to clear. Windows and Linux only; macOS uses the .app bundle icon.
    /// </summary>
    public unsafe void SetIcon(byte[]? imageData)
    {
        RunOnMainThread(w =>
        {
            if (imageData is null || imageData.Length == 0)
            {
                NativeMethods.wry_window_set_icon_from_bytes(w._nativePtr, 0, 0);
                return;
            }
            fixed (byte* ptr = imageData)
            {
                NativeMethods.wry_window_set_icon_from_bytes(w._nativePtr, (nint)ptr, imageData.Length);
            }
        });
    }

    /// <summary>
    /// Set the window icon from an image file on disk (PNG, ICO, JPEG, BMP, GIF).
    /// Windows and Linux only; macOS uses the .app bundle icon.
    /// </summary>
    public void SetIconFromFile(string filePath)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        var bytes = File.ReadAllBytes(filePath);
        SetIcon(bytes);
    }

    /// <summary>Center the window on the primary monitor.</summary>
    public void Center()
    {
        RunOnMainThread(w => NativeMethods.wry_window_center(w._nativePtr));
    }

    // =======================================================================
    // Post-run methods (call from events or dispatch)
    // =======================================================================

    /// <summary>Evaluate JavaScript in the webview (fire-and-forget).</summary>
    public void EvalJs(string js)
    {
        RunOnMainThread(w => NativeMethods.wry_window_eval_js(w._nativePtr, js));
    }

    /// <summary>
    /// Evaluate JavaScript in the webview and return the result.
    /// The result is the JSON-encoded value returned by the script.
    /// Must be called from the main thread (event callback or dispatch).
    /// </summary>
    public unsafe Task<string> EvalJsAsync(string js)
    {
        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var handle = GCHandle.Alloc(tcs);
        delegate* unmanaged[Cdecl]<nint, nint, void> fp = &EvalResultBridge;
        NativeMethods.wry_window_eval_js_callback(_nativePtr, js, (nint)fp, GCHandle.ToIntPtr(handle));
        return tcs.Task;
    }

    /// <summary>Navigate to a URL.</summary>
    public void LoadUrl(string url)
    {
        RunOnMainThread(w => NativeMethods.wry_window_load_url(w._nativePtr, url));
    }

    /// <summary>Load HTML content.</summary>
    public void LoadHtml(string html)
    {
        RunOnMainThread(w => NativeMethods.wry_window_load_html(w._nativePtr, html));
    }

    /// <summary>Open the print dialog.</summary>
    public void Print()
    {
        RunOnMainThread(w => NativeMethods.wry_window_print(w._nativePtr));
    }

    /// <summary>Reload the current page.</summary>
    public void Reload()
    {
        RunOnMainThread(w => NativeMethods.wry_window_reload(w._nativePtr));
    }

    /// <summary>Move focus to the webview.</summary>
    public void FocusWebView()
    {
        RunOnMainThread(w => NativeMethods.wry_window_focus(w._nativePtr));
    }

    /// <summary>Move focus from the webview back to the parent window.</summary>
    public void FocusParent()
    {
        RunOnMainThread(w => NativeMethods.wry_window_focus_parent(w._nativePtr));
    }

    /// <summary>Clear all browsing data.</summary>
    public void ClearAllBrowsingData()
    {
        RunOnMainThread(w => NativeMethods.wry_window_clear_all_browsing_data(w._nativePtr));
    }

    // =======================================================================
    // Cookies
    // =======================================================================

    /// <summary>
    /// Get all cookies that match the given URL.
    /// Must be called on the main thread (event callback or dispatch).
    /// </summary>
    public Cookie[] GetCookiesForUrl(string url)
    {
        ArgumentNullException.ThrowIfNull(url);
        var ptr = NativeMethods.wry_window_get_cookies_for_url(_nativePtr, url);
        return ParseCookieJson(ptr);
    }

    /// <summary>
    /// Get all cookies from the webview's cookie store.
    /// <para><b>Windows note:</b> this can deadlock when called from a synchronous event handler.
    /// Use from an async context or background thread.</para>
    /// </summary>
    public Cookie[] GetCookies()
    {
        var ptr = NativeMethods.wry_window_get_cookies(_nativePtr);
        return ParseCookieJson(ptr);
    }

    /// <summary>Add or update a cookie in the webview's cookie store.</summary>
    public void SetCookie(Cookie cookie)
    {
        ArgumentNullException.ThrowIfNull(cookie);
        double expires = cookie.Expires != DateTime.MinValue
            ? new DateTimeOffset(cookie.Expires.ToUniversalTime()).ToUnixTimeSeconds()
            : -1.0;
        RunOnMainThread(w => NativeMethods.wry_window_set_cookie(
            w._nativePtr,
            cookie.Name, cookie.Value,
            string.IsNullOrEmpty(cookie.Domain) ? null : cookie.Domain,
            string.IsNullOrEmpty(cookie.Path) ? null : cookie.Path,
            cookie.Secure, cookie.HttpOnly, expires));
    }

    /// <summary>Delete a cookie from the webview's cookie store.</summary>
    public void DeleteCookie(Cookie cookie)
    {
        ArgumentNullException.ThrowIfNull(cookie);
        RunOnMainThread(w => NativeMethods.wry_window_delete_cookie(
            w._nativePtr,
            cookie.Name, cookie.Value,
            string.IsNullOrEmpty(cookie.Domain) ? null : cookie.Domain,
            string.IsNullOrEmpty(cookie.Path) ? null : cookie.Path));
    }

    private static Cookie[] ParseCookieJson(nint ptr)
    {
        var json = NativeMethods.ReadAndFreeNativeString(ptr);
        if (string.IsNullOrEmpty(json))
            return [];

        using var doc = JsonDocument.Parse(json);
        var arr = doc.RootElement;
        var cookies = new Cookie[arr.GetArrayLength()];
        for (int i = 0; i < cookies.Length; i++)
        {
            var el = arr[i];
            var c = new Cookie(
                el.GetProperty("name").GetString() ?? "",
                el.GetProperty("value").GetString() ?? "");
            if (el.TryGetProperty("domain", out var d) && d.ValueKind == JsonValueKind.String)
                c.Domain = d.GetString() ?? "";
            if (el.TryGetProperty("path", out var p) && p.ValueKind == JsonValueKind.String)
                c.Path = p.GetString() ?? "";
            c.Secure = el.TryGetProperty("secure", out var s) && s.GetBoolean();
            c.HttpOnly = el.TryGetProperty("http_only", out var h) && h.GetBoolean();
            if (el.TryGetProperty("expires", out var exp) && exp.ValueKind == JsonValueKind.Number)
                c.Expires = DateTimeOffset.FromUnixTimeSeconds((long)exp.GetDouble()).DateTime;
            cookies[i] = c;
        }
        return cookies;
    }

    /// <summary>
    /// Close the window now. Does not raise <see cref="CloseRequested"/> (that is for the user's close
    /// button), so it cannot be cancelled; raises <see cref="WindowDestroyed"/>.
    /// </summary>
    public void Close()
    {
        RunOnMainThread(w => NativeMethods.wry_window_close(w._nativePtr));
    }

    /// <summary>Restore the window from minimized or maximized state.</summary>
    public void Restore()
    {
        RunOnMainThread(w => NativeMethods.wry_window_restore(w._nativePtr));
    }

    /// <summary>Whether the dev tools panel is currently open.</summary>
    public bool IsDevToolsOpen => NativeMethods.wry_window_is_devtools_open(_nativePtr);

    // =======================================================================
    // WebView2 native handles (Windows only)
    // =======================================================================

    /// <summary>
    /// Gets the native window handle (HWND on Windows). Returns <c>nint.Zero</c> on macOS and Linux.
    /// Valid until the window is destroyed.
    /// </summary>
    public nint Hwnd
    {
        get => RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            ? NativeMethods.wry_window_get_hwnd(_nativePtr)
            : nint.Zero;
    }

    /// <summary>
    /// Gets the module instance handle (HINSTANCE on Windows). Returns <c>nint.Zero</c> on macOS and Linux.
    /// Valid until the window is destroyed.
    /// </summary>
    public nint HInstance
    {
        get => RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            ? NativeMethods.wry_window_get_hinstance(_nativePtr)
            : nint.Zero;
    }

    /// <summary>
    /// Gets the window's GTK window (<c>GtkApplicationWindow*</c>) on Linux. Returns <c>nint.Zero</c> on Windows and macOS.
    /// </summary>
    /// <remarks>
    /// A borrowed pointer: the window owns it and it is valid until the window is destroyed; do not unref it.
    /// GTK is single-threaded, so use it only on the main thread (<see cref="Dispatch"/> from others).
    /// </remarks>
    public nint GtkWindow
    {
        get => RuntimeInformation.IsOSPlatform(OSPlatform.Linux)
            ? NativeMethods.wry_window_get_gtk_window(_nativePtr)
            : nint.Zero;
    }

    /// <summary>
    /// Gets the window's vertical layout box (<c>GtkBox*</c>) on Linux: the window's only child, which holds the webview.
    /// Native widgets such as a menu bar or toolbar can be packed into it alongside the webview.
    /// Returns <c>nint.Zero</c> on Windows and macOS.
    /// </summary>
    /// <remarks>Same rules as <see cref="GtkWindow"/>: borrowed, valid until the window is destroyed, main thread only.</remarks>
    public nint GtkBox
    {
        get => RuntimeInformation.IsOSPlatform(OSPlatform.Linux)
            ? NativeMethods.wry_window_get_gtk_box(_nativePtr)
            : nint.Zero;
    }

    /// <summary>
    /// Gets the raw WebView2 controller (<c>ICoreWebView2Controller</c>) COM pointer, for WebView2 features Wry.NET does
    /// not wrap. Use it through COM interop, for example with the raw interfaces in the Microsoft.Web.WebView2 package
    /// (<c>Microsoft.Web.WebView2.Core.Raw.ICoreWebView2Controller</c> via <see cref="Marshal.GetObjectForIUnknown"/>).
    /// </summary>
    /// <remarks>
    /// <para><b>Borrowed pointer.</b> The window holds the reference: the pointer is valid until the window is destroyed,
    /// and reading the property does not add a reference. Do not <c>Release</c> it. To keep it longer, <c>AddRef</c> it
    /// (wrapping it in a runtime callable wrapper, as <see cref="Marshal.GetObjectForIUnknown"/> does, takes care of that).</para>
    /// <para><b>Main thread only.</b> WebView2 objects work only on the thread that created them, the thread running
    /// <see cref="WryApp.Run"/>. From any other thread, go through <see cref="Dispatch"/>.</para>
    /// <para>Zero before the window is created and after it is destroyed.</para>
    /// </remarks>
    /// <exception cref="PlatformNotSupportedException">Not supported on this platform; only Windows is supported.</exception>
    public nint WebView2Controller
    {
        get
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                throw new PlatformNotSupportedException("WebView2 handles are supported only on Windows.");
            return NativeMethods.wry_window_get_webview2_controller(_nativePtr);
        }
    }

    /// <summary>
    /// Gets the raw WebView2 environment (<c>ICoreWebView2Environment</c>) COM pointer, for WebView2 features Wry.NET
    /// does not wrap. Use it through COM interop, for example with
    /// <c>Microsoft.Web.WebView2.Core.Raw.ICoreWebView2Environment</c> from the Microsoft.Web.WebView2 package.
    /// </summary>
    /// <remarks>
    /// Same rules as <see cref="WebView2Controller"/>: a borrowed pointer, valid until the window is destroyed (do not
    /// <c>Release</c> it); use it only on the main thread (<see cref="Dispatch"/> from others); zero when the window is not live.
    /// </remarks>
    /// <exception cref="PlatformNotSupportedException">Not supported on this platform; only Windows is supported.</exception>
    public nint WebView2Environment
    {
        get
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                throw new PlatformNotSupportedException("WebView2 handles are supported only on Windows.");
            return NativeMethods.wry_window_get_webview2_environment(_nativePtr);
        }
    }

    /// <summary>
    /// Gets the raw WebView2 webview (<c>ICoreWebView2</c>) COM pointer, for WebView2 features Wry.NET does not wrap
    /// (settings, DevTools protocol, <c>CapturePreview</c> screenshots and more). The easiest way to use it is the
    /// Microsoft.Web.WebView2 package: <c>CoreWebView2.CreateFromComICoreWebView2(window.WebView2WebView)</c> gives the
    /// SDK's full managed <c>CoreWebView2</c> object for this webview.
    /// </summary>
    /// <remarks>
    /// Same rules as <see cref="WebView2Controller"/>: a borrowed pointer, valid until the window is destroyed (do not
    /// <c>Release</c> it); use it, and any SDK object made from it, only on the main thread (<see cref="Dispatch"/> from
    /// others); zero when the window is not live.
    /// </remarks>
    /// <exception cref="PlatformNotSupportedException">Not supported on this platform; only Windows is supported.</exception>
    public nint WebView2WebView
    {
        get
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                throw new PlatformNotSupportedException("WebView2 handles are supported only on Windows.");
            return NativeMethods.wry_window_get_webview2_webview(_nativePtr);
        }
    }

    // =======================================================================
    // Post-run read-only properties
    // =======================================================================

    /// <summary>Get the DPI scale factor for the window's monitor.</summary>
    public double ScreenDpi
    {
        get
        {
            return NativeMethods.wry_window_get_screen_dpi(_nativePtr);
        }
    }

    /// <summary>Enumerate all available monitors.</summary>
    public unsafe List<MonitorInfo> GetAllMonitors()
    {
        var monitors = new List<MonitorInfo>();
        var handle = GCHandle.Alloc(monitors);
        try
        {
            delegate* unmanaged[Cdecl]<int, int, int, int, double, nint, void> fp = &MonitorBridge;
            NativeMethods.wry_window_get_all_monitors(_nativePtr, (nint)fp, GCHandle.ToIntPtr(handle));
        }
        finally
        {
            handle.Free();
        }
        return monitors;
    }

    // =======================================================================
    // Prevent overflow (clamp window to current monitor)
    // =======================================================================

    private MonitorInfo? FindCurrentMonitor(int pointX, int pointY)
    {
        var monitors = GetAllMonitors();
        foreach (var m in monitors)
        {
            if (pointX >= m.X && pointX < m.X + m.Width &&
                pointY >= m.Y && pointY < m.Y + m.Height)
                return m;
        }
        return monitors.Count > 0 ? monitors[0] : null;
    }

    private void ApplyPreventOverflow()
    {
        if (!_preventOverflow) return;
        NativeMethods.wry_window_get_size(_nativePtr, out var winW, out var winH);
        NativeMethods.wry_window_get_position(_nativePtr, out var winX, out var winY);
        var monitor = FindCurrentMonitor(winX + winW / 2, winY + winH / 2);
        if (monitor is not { } m) return;
        var (ml, mt, mr, mb) = _preventOverflowMargin;
        int left = m.X + ml;
        int top = m.Y + mt;
        int right = m.X + m.Width - mr;
        int bottom = m.Y + m.Height - mb;
        int maxX = Math.Max(right - winW, left);
        int maxY = Math.Max(bottom - winH, top);
        int newX = Math.Clamp(winX, left, maxX);
        int newY = Math.Clamp(winY, top, maxY);
        if (newX != winX || newY != winY)
            NativeMethods.wry_window_set_position(_nativePtr, newX, newY);
    }

    // =======================================================================
    // Cross-thread dispatch
    // =======================================================================

    private bool IsOnMainThread => Environment.CurrentManagedThreadId == _app.MainThreadId;

    /// <summary>
    /// Run an action on the event loop (main) thread. If already on the main thread,
    /// the action runs synchronously; otherwise it is dispatched asynchronously.
    /// </summary>
    private void RunOnMainThread(Action<WryWindow> action)
    {
        if (IsOnMainThread)
            action(this);
        else
            Dispatch(action);
    }

    /// <summary>
    /// Dispatch an action to run on the event loop (main) thread.
    /// Safe to call from any thread. Use this to avoid re-entrancy when calling from
    /// within a native callback.
    /// </summary>
    /// <remarks>
    /// If the window has closed by the time the action runs, it still runs (so code waiting on it
    /// is not left hanging), and the window's members do nothing. If the event loop has ended
    /// (<see cref="WryApp.Run"/> has returned), the action is dropped.
    /// </remarks>
    public unsafe void Dispatch(Action<WryWindow> action)
    {
        var captured = (Window: this, Action: action);
        var handle = GCHandle.Alloc(captured);
        delegate* unmanaged[Cdecl]<nint, nint, void> fp = &DispatchBridge;
        // Not queued: DispatchBridge will never run to free the handle
        if (!NativeMethods.wry_window_dispatch(_app.Handle, _windowId, (nint)fp, GCHandle.ToIntPtr(handle)))
            handle.Free();
    }

    // =======================================================================
    // Internal: lifetime
    // =======================================================================

    /// <summary>Called when the window is materialized (by the native window_created callback).</summary>
    internal void SetNativePtr(nint ptr)
    {
        _nativePtr = ptr;
    }

    /// <summary>Called by WryApp after Run() returns.</summary>
    internal void OnAppRunCompleted()
    {
        _nativePtr = 0;
    }

    /// <summary>Raise <see cref="WindowDestroyed"/>. WryApp has already called <see cref="Unregister"/>.</summary>
    internal void OnWindowDestroyed() => WindowDestroyed?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// Stop native callbacks from reaching this window. Called by WryApp once the window has closed
    /// or failed to be created, and on Dispose().
    /// </summary>
    internal void Unregister()
    {
        // The native window is freed right after it closes: forget the pointer, so later calls on
        // this object do nothing instead of touching freed memory
        _nativePtr = 0;
        s_registered.TryRemove(_callbackContext, out _);
    }

    // =======================================================================
    // Static unmanaged callback bridges
    // =======================================================================

    /// <summary>The window a native callback is for, or null if it has been unregistered.</summary>
    private static WryWindow? Recover(nint ctx) => s_registered.TryGetValue(ctx, out var window) ? window : null;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void IpcBridge(nint message, nint url, nint ctx)
    {
        if (Recover(ctx) is { } win)
        {
            var msg = Marshal.PtrToStringUTF8(message) ?? "";
            var originUrl = Marshal.PtrToStringUTF8(url) ?? "";
            win.IpcMessageReceived?.Invoke(win, new IpcMessageEventArgs(msg, originUrl));
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte CloseBridge(nint ctx)
    {
        if (Recover(ctx) is { } win)
        {
            var args = new CloseRequestedEventArgs();
            win.CloseRequested?.Invoke(win, args);
            return (byte)(args.Cancel ? 0 : 1); // return 1 (true) to allow close
        }
        return 1; // allow close by default
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void ResizeBridge(int width, int height, nint ctx)
    {
        if (Recover(ctx) is { } win)
        {
            win.ApplyPreventOverflow();
            win.Resized?.Invoke(win, new SizeChangedEventArgs(width, height));
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void MoveBridge(int x, int y, nint ctx)
    {
        if (Recover(ctx) is { } win)
        {
            win.ApplyPreventOverflow();
            win.Moved?.Invoke(win, new PositionChangedEventArgs(x, y));
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void FocusBridge(byte focused, nint ctx)
    {
        if (Recover(ctx) is { } win)
            win.FocusChanged?.Invoke(win, new FocusChangedEventArgs(focused != 0));
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void ThemeChangedBridge(int theme, nint ctx)
    {
        if (Recover(ctx) is { } win)
            win.ThemeChanged?.Invoke(win, new ThemeChangedEventArgs((WryTheme)theme));
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void DecorationsClickBridge(nint ctx)
    {
        if (Recover(ctx) is { } win)
            win.DecorationsClicked?.Invoke(win, EventArgs.Empty);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void ScaleFactorChangedBridge(double scaleFactor, int suggestedWidth, int suggestedHeight, nint ctx)
    {
        if (Recover(ctx) is { } win)
            win.ScaleFactorChanged?.Invoke(win, new ScaleFactorChangedEventArgs(scaleFactor, suggestedWidth, suggestedHeight));
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void ModifiersChangedBridge(int modifiers, nint ctx)
    {
        if (Recover(ctx) is { } win)
            win.ModifiersChanged?.Invoke(win, new ModifiersChangedEventArgs((WryModifiers)modifiers));
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void CursorMovedBridge(int x, int y, int modifiers, nint ctx)
    {
        if (Recover(ctx) is { } win)
            win.CursorMoved?.Invoke(win, new CursorMovedEventArgs(x, y, (WryModifiers)modifiers));
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void CursorEnteredBridge(nint ctx)
    {
        if (Recover(ctx) is { } win)
            win.CursorEntered?.Invoke(win, EventArgs.Empty);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void CursorLeftBridge(nint ctx)
    {
        if (Recover(ctx) is { } win)
            win.CursorLeft?.Invoke(win, EventArgs.Empty);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void MouseWheelBridge(double dx, double dy, int isPixelDelta, int phase, int modifiers, nint ctx)
    {
        if (Recover(ctx) is { } win)
            win.MouseWheel?.Invoke(win, new MouseWheelEventArgs(dx, dy, isPixelDelta != 0, (WryTouchPhase)phase, (WryModifiers)modifiers));
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void MouseInputBridge(int state, int button, int otherCode, int modifiers, nint ctx)
    {
        if (Recover(ctx) is { } win)
            win.MouseInput?.Invoke(win, new MouseInputEventArgs(state == 0, (WryMouseButton)button, otherCode, (WryModifiers)modifiers));
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void KeyboardBridge(int state, nint physicalKey, nint logicalKey, nint text, byte repeat, byte isSynthetic, int modifiers, nint ctx)
    {
        if (Recover(ctx) is { } win)
        {
            var physical = Marshal.PtrToStringUTF8(physicalKey) ?? "";
            var logical = Marshal.PtrToStringUTF8(logicalKey) ?? "";
            var textStr = text == 0 ? null : Marshal.PtrToStringUTF8(text);
            win.KeyboardInput?.Invoke(win, new KeyEventArgs(
                (WryKeyState)state, physical, logical, textStr, repeat != 0, isSynthetic != 0, (WryModifiers)modifiers));
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void DispatchBridge(nint winPtr, nint ctx)
    {
        if (ctx == 0) return;
        var handle = GCHandle.FromIntPtr(ctx);
        try
        {
            if (handle.Target is (WryWindow window, Action<WryWindow> action))
            {
                // Ensure the native pointer is set (it should be, from window_created). Null once the
                // window has closed: the action still runs, on an inert window.
                if (window._nativePtr == 0)
                    window._nativePtr = winPtr;
                action.Invoke(window);
            }
        }
        finally
        {
            handle.Free();
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void MonitorBridge(int x, int y, int width, int height, double scale, nint ctx)
    {
        if (ctx == 0) return;
        var handle = GCHandle.FromIntPtr(ctx);
        if (handle.Target is List<MonitorInfo> list)
            list.Add(new MonitorInfo(x, y, width, height, scale));
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte NavigationBridge(nint url, nint ctx)
    {
        if (Recover(ctx) is { } win)
        {
            var urlStr = Marshal.PtrToStringUTF8(url) ?? "";
            var args = new NavigatingEventArgs(urlStr);
            win.Navigating?.Invoke(win, args);
            return (byte)(args.Cancel ? 0 : 1); // 1 = allow, 0 = block
        }
        return 1; // allow by default
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void PageLoadBridge(int eventCode, nint url, nint ctx)
    {
        if (Recover(ctx) is { } win)
        {
            var urlStr = Marshal.PtrToStringUTF8(url) ?? "";
            var loadEvent = (WryPageLoadEvent)eventCode;
            win.PageLoad?.Invoke(win, new PageLoadEventArgs(loadEvent, urlStr));
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte DragDropBridge(int eventType, nint paths, int pathCount, int x, int y, nint ctx)
    {
        if (Recover(ctx) is { } win)
        {
            string[]? managedPaths = pathCount > 0 ? MarshalPathArray(paths, pathCount) : null;
            var args = new DragDropEventArgs((DragDropEventType)eventType, managedPaths, x, y);
            win.DragDrop?.Invoke(win, args);
            return (byte)(args.BlockDefault ? 1 : 0);
        }
        return 0; // don't block by default
    }

    /// <summary>Marshal an array of native UTF-8 string pointers into a managed string array.</summary>
    private static unsafe string[] MarshalPathArray(nint paths, int count)
    {
        var result = new string[count];
        var ptrs = (nint*)paths;
        for (int i = 0; i < count; i++)
        {
            result[i] = Marshal.PtrToStringUTF8(ptrs[i]) ?? "";
        }
        return result;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void EvalResultBridge(nint result, nint ctx)
    {
        if (ctx == 0) return;
        var handle = GCHandle.FromIntPtr(ctx);
        try
        {
            if (handle.Target is TaskCompletionSource<string> tcs)
            {
                var resultStr = Marshal.PtrToStringUTF8(result) ?? "";
                tcs.TrySetResult(resultStr);
            }
        }
        finally
        {
            handle.Free();
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void ProtocolBridge(nint url, nint method, nint headers, nint body, int bodyLen, nint ctx, nint responder)
    {
        if (ctx == 0) return;
        var handle = GCHandle.FromIntPtr(ctx);
        if (handle.Target is Func<ProtocolRequest, ProtocolResponse> handler)
        {
            var uri = Marshal.PtrToStringUTF8(url) ?? "";
            var httpMethod = Marshal.PtrToStringUTF8(method) ?? "GET";
            var headersStr = Marshal.PtrToStringUTF8(headers) ?? "";

            // Parse headers from "Key: Value\r\n" pairs
            var headerDict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in headersStr.Split("\r\n", StringSplitOptions.RemoveEmptyEntries))
            {
                var sep = line.IndexOf(": ", StringComparison.Ordinal);
                if (sep > 0)
                    headerDict[line[..sep]] = line[(sep + 2)..];
            }

            // Copy body bytes
            byte[] bodyBytes;
            if (body != 0 && bodyLen > 0)
            {
                bodyBytes = new byte[bodyLen];
                unsafe { Marshal.Copy(body, bodyBytes, 0, bodyLen); }
            }
            else
            {
                bodyBytes = [];
            }

            var request = new ProtocolRequest(uri, httpMethod, headerDict, bodyBytes);
            ProtocolResponse response;
            try
            {
                response = handler(request);
            }
            catch
            {
                response = new ProtocolResponse
                {
                    StatusCode = 500,
                    ContentType = "text/plain",
                    Data = "Internal Error"u8.ToArray()
                };
            }

            // Serialize response headers to "Key: Value\r\n" format
            string? extraHeaders = null;
            if (response.Headers is { Count: > 0 })
            {
                var sb = new System.Text.StringBuilder();
                foreach (var (key, value) in response.Headers)
                {
                    sb.Append(key).Append(": ").Append(value).Append("\r\n");
                }
                extraHeaders = sb.ToString();
            }

            unsafe
            {
                fixed (byte* dataPtr = response.Data)
                {
                    NativeMethods.wry_protocol_respond(
                        responder,
                        (nint)dataPtr,
                        response.Data.Length,
                        response.ContentType,
                        response.StatusCode,
                        extraHeaders);
                }
            }
        }
    }
}
