using System.Runtime.InteropServices;

namespace Wry.NET;

/// <summary>
/// Raw P/Invoke bindings to the wry_native shared library.
/// All functions map 1:1 to the exported C API.
/// </summary>
internal static partial class NativeMethods
{
    private const string LibName = "wry_native";

    // -----------------------------------------------------------------------
    // App lifecycle
    // -----------------------------------------------------------------------

    [LibraryImport(LibName)]
    internal static partial nint wry_app_new();

    [LibraryImport(LibName)]
    internal static partial void wry_app_run(nint app);

    [LibraryImport(LibName)]
    internal static partial void wry_app_on_exit_requested(nint app, nint callback, nint ctx);

    [LibraryImport(LibName)]
    internal static partial void wry_app_on_exiting(nint app, nint callback, nint ctx);

    [LibraryImport(LibName)]
    internal static partial void wry_app_on_window_created(nint app, nint callback, nint ctx);

    [LibraryImport(LibName)]
    internal static partial void wry_app_on_window_creation_error(nint app, nint callback, nint ctx);

    [LibraryImport(LibName)]
    internal static partial void wry_app_on_window_destroyed(nint app, nint callback, nint ctx);

    [LibraryImport(LibName)]
    internal static partial void wry_app_exit(nint app, int code);

    [LibraryImport(LibName)]
    internal static partial void wry_app_destroy(nint app);

    // -----------------------------------------------------------------------
    // Window creation
    // -----------------------------------------------------------------------

    /// <summary>
    /// One protocol handler entry for WryWindowConfig. Layout must match Rust WryProtocolEntry.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct WryProtocolEntryNative
    {
        internal nint Scheme;   // UTF-8, must stay valid for duration of wry_window_create
        internal nint Callback; // ProtocolHandlerCallback function pointer
        internal nint Context;
    }

    /// <summary>
    /// Native config struct for wry_window_create. Layout must match Rust WryWindowConfig (repr C).
    /// String fields are UTF-8 pointers; null = not set. Caller must pin/allocate string memory for the duration of the call.
    /// Protocols: pointer to array of WryProtocolEntryNative; use null if ProtocolCount is 0.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct WryWindowConfigNative
    {
        internal nint Title;
        internal nint Url;
        internal nint Html;
        internal int Width;
        internal int Height;
        internal nint DataDirectory;
        internal int ProtocolCount;
        internal nint Protocols;
        internal int DefaultContextMenus;
        internal nint IconData;
        internal int IconDataLen;
        internal int InitScriptCount;
        internal nint InitScripts;

        // Window properties
        internal int MinWidth;
        internal int MinHeight;
        internal int MaxWidth;
        internal int MaxHeight;
        internal int HasPosition;
        internal int X;
        internal int Y;
        internal int Resizable;
        internal int Fullscreen;
        internal int Maximized;
        internal int Minimized;
        internal int Topmost;
        internal int Visible;
        internal int Devtools;
        internal int Transparent;
        internal int Decorations;
        internal nint UserAgent;
        internal double Zoom;
        internal int BackForwardGestures;
        internal int Autoplay;
        internal int HotkeysZoom;
        internal int Clipboard;
        internal int AcceptFirstMouse;
        internal int Incognito;
        internal int Focused;
        internal int JavascriptDisabled;
        internal int HasBackgroundColor;
        internal byte BgR;
        internal byte BgG;
        internal byte BgB;
        internal byte BgA;
        internal int HasBackgroundThrottling;
        internal int BackgroundThrottling;
        internal int Theme;
        internal int HttpsScheme;
        internal int BrowserAcceleratorKeys;
        internal int ScrollBarStyle;
        internal int SkipTaskbar;
        internal int VisibleOnAllWorkspaces;
        internal int ContentProtected;
        internal int Shadow;
        internal int AlwaysOnBottom;
        internal int Maximizable;
        internal int Minimizable;
        internal int Closable;
        internal int Focusable;
        internal nint WindowClassname;
        internal nuint OwnerWindowId;
        internal nuint ParentWindowId;

        // Event callbacks: function pointer + opaque context. 0 = not set.
        internal nint IpcHandler;
        internal nint IpcHandlerCtx;
        internal nint CloseHandler;
        internal nint CloseHandlerCtx;
        internal nint ResizeHandler;
        internal nint ResizeHandlerCtx;
        internal nint MoveHandler;
        internal nint MoveHandlerCtx;
        internal nint FocusHandler;
        internal nint FocusHandlerCtx;
        internal nint ThemeChangedHandler;
        internal nint ThemeChangedHandlerCtx;
        internal nint DecorationsClickHandler;
        internal nint DecorationsClickHandlerCtx;
        internal nint ScaleFactorHandler;
        internal nint ScaleFactorHandlerCtx;
        internal nint ModifiersHandler;
        internal nint ModifiersHandlerCtx;
        internal nint CursorMovedHandler;
        internal nint CursorMovedHandlerCtx;
        internal nint CursorEnteredHandler;
        internal nint CursorEnteredHandlerCtx;
        internal nint CursorLeftHandler;
        internal nint CursorLeftHandlerCtx;
        internal nint MouseWheelHandler;
        internal nint MouseWheelHandlerCtx;
        internal nint MouseInputHandler;
        internal nint MouseInputHandlerCtx;
        internal nint KeyboardHandler;
        internal nint KeyboardHandlerCtx;
        internal nint NavigationHandler;
        internal nint NavigationHandlerCtx;
        internal nint PageLoadHandler;
        internal nint PageLoadHandlerCtx;
        internal nint DragDropHandler;
        internal nint DragDropHandlerCtx;

        // Menu bar handle (wry_menu_new), 0 = none. Ignored on macOS.
        internal ulong Menu;
    }

    /// <summary>
    /// Create a window with optional config. config=null uses defaults.
    /// ownerWindowId and parentWindowId: pass 0 for none; owner takes precedence if both set.
    /// </summary>
    [LibraryImport(LibName)]
    internal static partial nuint wry_window_create(nint app, nuint ownerWindowId, nuint parentWindowId, nint config);

    // -----------------------------------------------------------------------
    // Navigation & JS interop (post-run: use *mut WryWindow)
    // -----------------------------------------------------------------------

    [LibraryImport(LibName, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial void wry_window_eval_js(nint win, string js);

    // -----------------------------------------------------------------------
    // Protocol response (post-run)
    // -----------------------------------------------------------------------

    [LibraryImport(LibName)]
    internal static partial void wry_protocol_respond(nint responder, nint data, int dataLen,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string contentType, int statusCode,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string? extraHeaders);

    // -----------------------------------------------------------------------
    // Evaluate JS with callback (post-run, via WryWindow pointer)
    // -----------------------------------------------------------------------

    [LibraryImport(LibName, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial void wry_window_eval_js_callback(nint win, string js, nint callback, nint ctx);

    [LibraryImport(LibName)]
    internal static partial void wry_window_set_icon(nint win, nint rgba, int rgbaLen, int width, int height);

    [LibraryImport(LibName)]
    internal static partial void wry_window_set_icon_from_bytes(nint win, nint data, int dataLen);

    // -----------------------------------------------------------------------
    // Window close (post-run, via WryWindow pointer)
    // -----------------------------------------------------------------------

    [LibraryImport(LibName)]
    internal static partial void wry_window_close(nint win);

    // -----------------------------------------------------------------------
    // Window queries (post-run, via WryWindow pointer)
    // -----------------------------------------------------------------------

    [LibraryImport(LibName)]
    internal static partial void wry_window_get_size(nint win, out int width, out int height);

    [LibraryImport(LibName)]
    internal static partial void wry_window_get_position(nint win, out int x, out int y);

    [LibraryImport(LibName)]
    internal static partial nint wry_window_get_title(nint win);

    [LibraryImport(LibName)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool wry_window_get_resizable(nint win);

    [LibraryImport(LibName)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool wry_window_get_fullscreen(nint win);

    [LibraryImport(LibName)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool wry_window_get_maximized(nint win);

    [LibraryImport(LibName)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool wry_window_get_minimized(nint win);

    [LibraryImport(LibName)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool wry_window_get_visible(nint win);

    [LibraryImport(LibName)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool wry_window_get_decorated(nint win);

    [LibraryImport(LibName)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool wry_window_get_focused(nint win);

    [LibraryImport(LibName)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool wry_window_get_topmost(nint win);

    [LibraryImport(LibName)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool wry_window_get_maximizable(nint win);

    [LibraryImport(LibName)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool wry_window_get_minimizable(nint win);

    [LibraryImport(LibName)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool wry_window_get_closable(nint win);

    [LibraryImport(LibName)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool wry_window_get_inner_position(nint win, out int x, out int y);

    [LibraryImport(LibName)]
    internal static partial void wry_window_get_outer_size(nint win, out int width, out int height);

    // -----------------------------------------------------------------------
    // Cursor control
    // -----------------------------------------------------------------------

    [LibraryImport(LibName)]
    internal static partial void wry_window_set_cursor_icon(nint win, int icon);

    [LibraryImport(LibName)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool wry_window_set_cursor_position(nint win, int x, int y);

    [LibraryImport(LibName)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool wry_window_set_cursor_grab(nint win, [MarshalAs(UnmanagedType.U1)] bool grab);

    [LibraryImport(LibName)]
    internal static partial void wry_window_set_cursor_visible(nint win, [MarshalAs(UnmanagedType.U1)] bool visible);

    [LibraryImport(LibName)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool wry_window_set_ignore_cursor_events(nint win, [MarshalAs(UnmanagedType.U1)] bool ignore);

    [LibraryImport(LibName)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool wry_window_get_cursor_position(nint win, out int x, out int y);

    // -----------------------------------------------------------------------
    // Attention / taskbar / IME position
    // -----------------------------------------------------------------------

    [LibraryImport(LibName)]
    internal static partial void wry_window_request_user_attention(nint win, int kind);

    [LibraryImport(LibName)]
    internal static partial void wry_window_set_progress_bar(nint win, int hasState, int state, int hasProgress, ulong progress);

    [LibraryImport(LibName)]
    internal static partial void wry_window_set_ime_position(nint win, int x, int y);

    // -----------------------------------------------------------------------
    // Drag operations / workspace visibility
    // -----------------------------------------------------------------------

    [LibraryImport(LibName)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool wry_window_drag_window(nint win);

    [LibraryImport(LibName)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool wry_window_drag_resize_window(nint win, int direction);

    [LibraryImport(LibName)]
    internal static partial void wry_window_set_visible_on_all_workspaces(nint win, [MarshalAs(UnmanagedType.U1)] bool visible);

    [LibraryImport(LibName)]
    internal static partial int wry_window_get_theme(nint win);

    [LibraryImport(LibName)]
    internal static partial double wry_window_get_screen_dpi(nint win);

    [LibraryImport(LibName)]
    internal static partial nint wry_window_get_url(nint win);

    // -----------------------------------------------------------------------
    // Post-run direct setters (via WryWindow pointer from callbacks/dispatch)
    // -----------------------------------------------------------------------

    [LibraryImport(LibName, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial void wry_window_set_title(nint win, string title);

    [LibraryImport(LibName, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial void wry_window_load_url(nint win, string url);

    [LibraryImport(LibName, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial void wry_window_load_html(nint win, string html);

    [LibraryImport(LibName)]
    internal static partial void wry_window_set_size(nint win, int width, int height);

    [LibraryImport(LibName)]
    internal static partial void wry_window_set_position(nint win, int x, int y);

    [LibraryImport(LibName)]
    internal static partial void wry_window_set_min_size(nint win, int width, int height);

    [LibraryImport(LibName)]
    internal static partial void wry_window_set_max_size(nint win, int width, int height);

    [LibraryImport(LibName)]
    internal static partial void wry_window_set_theme(nint win, int theme);

    [LibraryImport(LibName)]
    internal static partial void wry_window_set_decorations(nint win, [MarshalAs(UnmanagedType.U1)] bool decorations);

    [LibraryImport(LibName)]
    internal static partial void wry_window_set_skip_taskbar(nint win, [MarshalAs(UnmanagedType.U1)] bool skip);

    [LibraryImport(LibName)]
    internal static partial void wry_window_set_content_protected(nint win, [MarshalAs(UnmanagedType.U1)] bool contentProtected);

    [LibraryImport(LibName)]
    internal static partial void wry_window_set_shadow(nint win, [MarshalAs(UnmanagedType.U1)] bool shadow);

    [LibraryImport(LibName)]
    internal static partial void wry_window_set_always_on_bottom(nint win, [MarshalAs(UnmanagedType.U1)] bool alwaysOnBottom);

    [LibraryImport(LibName)]
    internal static partial void wry_window_set_maximizable(nint win, [MarshalAs(UnmanagedType.U1)] bool maximizable);

    [LibraryImport(LibName)]
    internal static partial void wry_window_set_minimizable(nint win, [MarshalAs(UnmanagedType.U1)] bool minimizable);

    [LibraryImport(LibName)]
    internal static partial void wry_window_set_closable(nint win, [MarshalAs(UnmanagedType.U1)] bool closable);

    [LibraryImport(LibName)]
    internal static partial void wry_window_set_focusable(nint win, [MarshalAs(UnmanagedType.U1)] bool focusable);

    [LibraryImport(LibName)]
    internal static partial void wry_window_set_enabled(nint win, [MarshalAs(UnmanagedType.U1)] bool enabled);

    [LibraryImport(LibName)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool wry_window_is_enabled(nint win);

    [LibraryImport(LibName)]
    internal static partial void wry_window_set_zoom(nint win, double zoom);

    [LibraryImport(LibName)]
    internal static partial void wry_window_restore(nint win);

    [LibraryImport(LibName)]
    internal static partial void wry_window_set_fullscreen(nint win, [MarshalAs(UnmanagedType.U1)] bool fullscreen);

    [LibraryImport(LibName)]
    internal static partial void wry_window_set_maximized(nint win, [MarshalAs(UnmanagedType.U1)] bool maximized);

    [LibraryImport(LibName)]
    internal static partial void wry_window_set_minimized(nint win, [MarshalAs(UnmanagedType.U1)] bool minimized);

    [LibraryImport(LibName)]
    internal static partial void wry_window_set_topmost(nint win, [MarshalAs(UnmanagedType.U1)] bool topmost);

    [LibraryImport(LibName)]
    internal static partial void wry_window_set_visible(nint win, [MarshalAs(UnmanagedType.U1)] bool visible);

    [LibraryImport(LibName)]
    internal static partial void wry_window_set_resizable(nint win, [MarshalAs(UnmanagedType.U1)] bool resizable);

    [LibraryImport(LibName)]
    internal static partial void wry_window_center(nint win);

    [LibraryImport(LibName)]
    internal static partial void wry_window_get_all_monitors(nint win, nint callback, nint ctx);

    // -----------------------------------------------------------------------
    // WebView runtime methods (post-run, via WryWindow pointer)
    // -----------------------------------------------------------------------

    [LibraryImport(LibName)]
    internal static partial void wry_window_print(nint win);

    [LibraryImport(LibName)]
    internal static partial void wry_window_reload(nint win);

    [LibraryImport(LibName)]
    internal static partial void wry_window_focus(nint win);

    [LibraryImport(LibName)]
    internal static partial void wry_window_focus_parent(nint win);

    [LibraryImport(LibName)]
    internal static partial void wry_window_clear_all_browsing_data(nint win);

    [LibraryImport(LibName)]
    internal static partial void wry_window_set_background_color(nint win, byte r, byte g, byte b, byte a);

    [LibraryImport(LibName)]
    internal static partial void wry_window_open_devtools(nint win);

    [LibraryImport(LibName)]
    internal static partial void wry_window_close_devtools(nint win);

    [LibraryImport(LibName)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool wry_window_is_devtools_open(nint win);

    [LibraryImport(LibName)]
    internal static partial nint wry_webview_version();

    // -----------------------------------------------------------------------
    // Windows native window handles (HWND, HINSTANCE)
    // -----------------------------------------------------------------------

    [LibraryImport(LibName)]
    internal static partial nint wry_window_get_hwnd(nint win);

    [LibraryImport(LibName)]
    internal static partial nint wry_window_get_hinstance(nint win);

    // -----------------------------------------------------------------------
    // Linux native window handles (GTK)
    // -----------------------------------------------------------------------

    [LibraryImport(LibName)]
    internal static partial nint wry_window_get_gtk_window(nint win);

    [LibraryImport(LibName)]
    internal static partial nint wry_window_get_gtk_box(nint win);

    // -----------------------------------------------------------------------
    // WebView2 native handles (Windows only)
    // -----------------------------------------------------------------------

    [LibraryImport(LibName)]
    internal static partial nint wry_window_get_webview2_controller(nint win);

    [LibraryImport(LibName)]
    internal static partial nint wry_window_get_webview2_environment(nint win);

    [LibraryImport(LibName)]
    internal static partial nint wry_window_get_webview2_webview(nint win);

    // -----------------------------------------------------------------------
    // Cross-thread dispatch
    // -----------------------------------------------------------------------

    [LibraryImport(LibName)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool wry_window_dispatch(nint app, nuint windowId, nint callback, nint ctx);

    // -----------------------------------------------------------------------
    // Cookies
    // -----------------------------------------------------------------------

    [LibraryImport(LibName, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint wry_window_get_cookies_for_url(nint win, string url);

    [LibraryImport(LibName)]
    internal static partial nint wry_window_get_cookies(nint win);

    [LibraryImport(LibName, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial void wry_window_set_cookie(nint win,
        string name, string value, string? domain, string? path,
        [MarshalAs(UnmanagedType.U1)] bool secure,
        [MarshalAs(UnmanagedType.U1)] bool httpOnly,
        double expires);

    [LibraryImport(LibName, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial void wry_window_delete_cookie(nint win,
        string name, string value, string? domain, string? path);

    // -----------------------------------------------------------------------
    // String utility
    // -----------------------------------------------------------------------

    [LibraryImport(LibName)]
    internal static partial void wry_string_free(nint s);

    // -----------------------------------------------------------------------
    // Helpers for reading native strings
    // -----------------------------------------------------------------------

    /// <summary>
    /// Read a native UTF-8 string returned by wry_window_get_title / get_url,
    /// free it with wry_string_free, and return a managed string.
    /// </summary>
    internal static string? ReadAndFreeNativeString(nint ptr)
    {
        if (ptr == 0) return null;
        try
        {
            return Marshal.PtrToStringUTF8(ptr);
        }
        finally
        {
            wry_string_free(ptr);
        }
    }
}
