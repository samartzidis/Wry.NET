using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Wry.NET;

/// <summary>
/// Top-level application object. Owns the event loop and all windows.
/// Must be created and run on the main thread.
/// </summary>
public sealed class WryApp : IDisposable
{
    internal nint Handle { get; private set; }
    private bool _disposed;
    private readonly List<WryWindow> _windows = [];
    private GCHandle _gcHandle;
    private readonly Dictionary<nuint, Action<WryWindow>?> _onCreatedCallbacks = [];
    private readonly Dictionary<nuint, Action<string>?> _onErrorCallbacks = [];
    internal int MainThreadId { get; } = Environment.CurrentManagedThreadId;
    private WryMenu? _menu;

    /// <summary>The most recently created, not yet disposed app (menus use it to reach the main thread).</summary>
    internal static WryApp? Current { get; private set; }

    internal bool IsOnMainThread => Environment.CurrentManagedThreadId == MainThreadId;

    /// <summary>True while <see cref="Run"/> is executing the event loop.</summary>
    internal bool IsRunning { get; private set; }

    /// <summary>
    /// This app's windows, in creation order: a snapshot, safe to use from any thread. A window is
    /// listed from <see cref="CreateWindow(WryWindowCreateOptions?, Action{WryWindow}?, Action{string}?)"/>
    /// until it closes (it is gone before <see cref="WindowDestroyed"/> is raised) or fails to be created.
    /// </summary>
    public IReadOnlyList<WryWindow> Windows
    {
        get { lock (_windows) return _windows.ToArray(); }
    }

    /// <summary>Take a window that closed or failed to be created off the list, and stop its callbacks.</summary>
    private void ForgetWindow(WryWindow window)
    {
        lock (_windows) _windows.Remove(window);
        window.Unregister();
    }

    /// <summary>The listed window with this native id, or null.</summary>
    private WryWindow? FindWindow(nuint windowId)
    {
        lock (_windows) return _windows.Find(w => w.Id == windowId);
    }

    /// <summary>
    /// The application menu. On macOS this is the menu bar shared by all windows; its first submenu
    /// becomes the application menu (named after the app by macOS). On Windows and Linux it is the
    /// default menu bar of every window whose <see cref="WryWindow.Menu"/> is null, including
    /// windows created later. Null removes it.
    /// </summary>
    /// <remarks>
    /// macOS routes the clipboard shortcuts (Cmd+C, Cmd+V, ...) through the menu bar, so include an
    /// Edit submenu with <see cref="WryPredefinedMenuItem.Copy"/>, <see cref="WryPredefinedMenuItem.Paste"/>
    /// and the other predefined editing items.
    /// </remarks>
    public WryMenu? Menu
    {
        get => _menu;
        set
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _menu = value;
            if (OperatingSystem.IsMacOS())
            {
                var handle = value?.Handle ?? 0;
                // Install once the event loop runs, after AppKit has finished launching
                if (IsRunning && IsOnMainThread)
                    NativeMethods.wry_app_set_menu(handle);
                else
                    PostToMainThread(() => NativeMethods.wry_app_set_menu(handle));
            }
            else
            {
                MenuThread.Post(() =>
                {
                    foreach (var window in Windows)
                        window.ApplyMenu();
                });
            }
        }
    }

    /// <summary>
    /// Raised on the main thread when any menu item is clicked or its accelerator pressed, after
    /// the item's own <see cref="WryMenuItemBase.Clicked"/> event.
    /// </summary>
    public event EventHandler<MenuItemClickedEventArgs>? MenuItemClicked;

    /// <summary>
    /// Raised when all windows have closed, when <see cref="Exit"/> is called, and (on Windows
    /// and Linux) when the predefined Quit menu item is chosen. Set
    /// <see cref="ExitRequestedEventArgs.Cancel"/> to true to keep the event
    /// loop running. If no handler cancels, the application exits.
    /// </summary>
    public event EventHandler<ExitRequestedEventArgs>? ExitRequested;

    /// <summary>
    /// Raised once on the main thread when the event loop ends, however it ends: all windows
    /// closed, <see cref="Exit"/>, the predefined Quit menu item, or the operating system quitting
    /// the app. It cannot be cancelled; use <see cref="ExitRequested"/> for that.
    /// <para>
    /// On macOS, quitting through the system (Cmd+Q or the predefined Quit item, the Dock's Quit,
    /// logging out) ends the process right after this event, so <see cref="Run"/> does not return
    /// and code after it never runs. Put cleanup that must always happen here.
    /// </para>
    /// </summary>
    public event EventHandler? Exiting;

    /// <summary>
    /// Raised once, on the main thread, when any window has closed, however it closed (see
    /// <see cref="WryWindow.WindowDestroyed"/>, raised just before this). For per-window subscription, use <see cref="WryWindow.WindowDestroyed"/> instead.
    /// </summary>
    public event EventHandler<WindowDestroyedEventArgs>? WindowDestroyed;

    /// <summary>
    /// Initializes a new instance of the <see cref="WryApp"/> class.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown if the native handle creation fails.</exception>
    public WryApp()
    {
        Handle = NativeMethods.wry_app_new();
        if (Handle == 0)
            throw new InvalidOperationException("Failed to create WryApp native handle.");
        _gcHandle = GCHandle.Alloc(this);
        Current = this;
    }

    /// <summary>
    /// Queue an action for the main thread. Safe from any thread; actions queued before
    /// <see cref="Run"/> run once the event loop starts.
    /// </summary>
    internal unsafe void PostToMainThread(Action action)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var handle = GCHandle.Alloc(action);
        delegate* unmanaged[Cdecl]<nint, void> fp = &AppDispatchBridge;
        NativeMethods.wry_app_dispatch(Handle, (nint)fp, GCHandle.ToIntPtr(handle));
    }

    /// <summary>
    /// Create a new window. The window is materialized asynchronously; use <paramref name="onCreated"/>
    /// to receive the live <see cref="WryWindow"/> when it is ready.
    /// </summary>
    /// <param name="options">Creation options. Null uses defaults.</param>
    /// <param name="onCreated">Called with the live window when materialization succeeds.</param>
    /// <param name="onError">Called with an error message if creation fails.</param>
    public void CreateWindow(
        WryWindowCreateOptions? options = null,
        Action<WryWindow>? onCreated = null,
        Action<string>? onError = null)
    {
        CreateWindow(owner: null, options, onCreated, onError);
    }

    /// <summary>
    /// Create a new window owned by <paramref name="owner"/>. The window is materialized asynchronously;
    /// use <paramref name="onCreated"/> to receive the live <see cref="WryWindow"/> when it is ready.
    /// </summary>
    /// <param name="owner">Owner window (stays on top of owner, closes with it). Null for top-level.</param>
    /// <param name="options">Creation options. Null uses defaults.</param>
    /// <param name="onCreated">Called with the live window when materialization succeeds.</param>
    /// <param name="onError">Called with an error message if creation fails.</param>
    /// <exception cref="WebView2NotFoundException">On Windows, the WebView2 Runtime is not installed.</exception>
    public unsafe void CreateWindow(
        WryWindow? owner,
        WryWindowCreateOptions? options = null,
        Action<WryWindow>? onCreated = null,
        Action<string>? onError = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        EnsureWebView2Available();

        if (options is null)
        {
            options = new WryWindowCreateOptions { DataDirectory = GetDefaultDataDirectory() };
        }

        var window = new WryWindow(this, options.Menu);
        // Listed before the native window exists: its window_created callback looks it up
        lock (_windows) _windows.Add(window);
        // Window menus exist on Windows and Linux only; macOS uses the app menu
        var initialMenu = OperatingSystem.IsMacOS() ? 0 : (options.Menu ?? _menu)?.Handle ?? 0;

        List<GCHandle>? pinnedProtocolHandles = null;
        byte[]? iconBytes = null;
        GCHandle iconHandle = default;
        nuint id;
        {
            var dataDir = options.DataDirectory ?? GetDefaultDataDirectory();
            nint titlePtr = 0, urlPtr = 0, htmlPtr = 0, dataDirPtr = 0;
            nint userAgentPtr = 0, windowClassnamePtr = 0;
            nint protocolsPtr = 0;
            int protocolCount = 0;
            var schemePtrsToFree = new List<nint>();
            nint initScriptsArrayPtr = 0;
            var initScriptPtrs = new List<nint>();

            if (!string.IsNullOrEmpty(options.IconPath) && File.Exists(options.IconPath))
            {
                iconBytes = File.ReadAllBytes(options.IconPath);
                if (iconBytes.Length > 0)
                    iconHandle = GCHandle.Alloc(iconBytes, GCHandleType.Pinned);
            }

            try
            {
                if (!string.IsNullOrEmpty(options.Title)) titlePtr = Marshal.StringToCoTaskMemUTF8(options.Title);
                if (!string.IsNullOrEmpty(options.Url)) urlPtr = Marshal.StringToCoTaskMemUTF8(options.Url);
                if (!string.IsNullOrEmpty(options.Html)) htmlPtr = Marshal.StringToCoTaskMemUTF8(options.Html);
                if (!string.IsNullOrEmpty(dataDir)) dataDirPtr = Marshal.StringToCoTaskMemUTF8(dataDir);
                if (!string.IsNullOrEmpty(options.UserAgent)) userAgentPtr = Marshal.StringToCoTaskMemUTF8(options.UserAgent);
                if (!string.IsNullOrEmpty(options.WindowClassname)) windowClassnamePtr = Marshal.StringToCoTaskMemUTF8(options.WindowClassname);

                if (options.Protocols is { Count: > 0 } protocols)
                {
                    pinnedProtocolHandles = [];
                    var entries = new List<NativeMethods.WryProtocolEntryNative>();
                    foreach (var (scheme, handler) in protocols)
                    {
                        if (string.IsNullOrEmpty(scheme)) continue;
                        var h = GCHandle.Alloc(handler);
                        pinnedProtocolHandles.Add(h);
                        var schemePtr = Marshal.StringToCoTaskMemUTF8(scheme);
                        schemePtrsToFree.Add(schemePtr);
                        entries.Add(new NativeMethods.WryProtocolEntryNative
                        {
                            Scheme = schemePtr,
                            Callback = WryWindow.GetProtocolBridgePointer(),
                            Context = GCHandle.ToIntPtr(h),
                        });
                    }
                    protocolCount = entries.Count;
                    if (protocolCount > 0)
                    {
                        var stride = Marshal.SizeOf<NativeMethods.WryProtocolEntryNative>();
                        protocolsPtr = Marshal.AllocHGlobal(protocolCount * stride);
                        for (var i = 0; i < protocolCount; i++)
                            Marshal.StructureToPtr(entries[i], protocolsPtr + i * stride, false);
                    }
                }

                int initScriptCount = 0;
                if (options.InitScripts is { Count: > 0 } scripts)
                {
                    foreach (var script in scripts)
                    {
                        if (string.IsNullOrEmpty(script)) continue;
                        initScriptPtrs.Add(Marshal.StringToCoTaskMemUTF8(script));
                    }
                    initScriptCount = initScriptPtrs.Count;
                    if (initScriptCount > 0)
                    {
                        initScriptsArrayPtr = Marshal.AllocHGlobal(initScriptCount * nint.Size);
                        for (var i = 0; i < initScriptCount; i++)
                            Marshal.WriteIntPtr(initScriptsArrayPtr, i * nint.Size, initScriptPtrs[i]);
                    }
                }

                var config = new NativeMethods.WryWindowConfigNative
                {
                    Title = titlePtr,
                    Url = urlPtr,
                    Html = htmlPtr,
                    Width = options.Width > 0 ? options.Width : 0,
                    Height = options.Height > 0 ? options.Height : 0,
                    DataDirectory = dataDirPtr,
                    ProtocolCount = protocolCount,
                    Protocols = protocolsPtr,
                    DefaultContextMenus = options.DefaultContextMenus ? 1 : 0,
                    IconData = iconHandle.IsAllocated ? iconHandle.AddrOfPinnedObject() : 0,
                    IconDataLen = iconBytes?.Length ?? 0,
                    InitScriptCount = initScriptCount,
                    InitScripts = initScriptsArrayPtr,
                    MinWidth = options.MinSize?.Width ?? 0,
                    MinHeight = options.MinSize?.Height ?? 0,
                    MaxWidth = options.MaxSize?.Width ?? 0,
                    MaxHeight = options.MaxSize?.Height ?? 0,
                    HasPosition = options.Position.HasValue ? 1 : 0,
                    X = options.Position?.X ?? 0,
                    Y = options.Position?.Y ?? 0,
                    Resizable = options.Resizable ? 1 : 0,
                    Fullscreen = options.Fullscreen ? 1 : 0,
                    Maximized = options.Maximized ? 1 : 0,
                    Minimized = options.Minimized ? 1 : 0,
                    Topmost = options.Topmost ? 1 : 0,
                    Visible = options.Visible ? 1 : 0,
                    Devtools = options.Devtools ? 1 : 0,
                    Transparent = options.Transparent ? 1 : 0,
                    Decorations = options.Decorations ? 1 : 0,
                    UserAgent = userAgentPtr,
                    Zoom = options.Zoom,
                    BackForwardGestures = options.BackForwardGestures ? 1 : 0,
                    Autoplay = options.Autoplay ? 1 : 0,
                    HotkeysZoom = options.HotkeysZoom ? 1 : 0,
                    Clipboard = options.Clipboard ? 1 : 0,
                    AcceptFirstMouse = options.AcceptFirstMouse ? 1 : 0,
                    Incognito = options.Incognito ? 1 : 0,
                    Focused = options.Focused ? 1 : 0,
                    JavascriptDisabled = options.JavascriptDisabled ? 1 : 0,
                    HasBackgroundColor = options.BackgroundColor.HasValue ? 1 : 0,
                    BgR = options.BackgroundColor?.R ?? 0,
                    BgG = options.BackgroundColor?.G ?? 0,
                    BgB = options.BackgroundColor?.B ?? 0,
                    BgA = options.BackgroundColor?.A ?? 0,
                    HasBackgroundThrottling = options.BackgroundThrottling.HasValue ? 1 : 0,
                    BackgroundThrottling = options.BackgroundThrottling ?? 0,
                    Theme = options.Theme,
                    HttpsScheme = options.HttpsScheme ? 1 : 0,
                    BrowserAcceleratorKeys = options.BrowserAcceleratorKeys ? 1 : 0,
                    ScrollBarStyle = options.ScrollBarStyle,
                    SkipTaskbar = options.SkipTaskbar ? 1 : 0,
                    VisibleOnAllWorkspaces = options.VisibleOnAllWorkspaces ? 1 : 0,
                    ContentProtected = options.ContentProtected ? 1 : 0,
                    Shadow = options.Shadow ? 1 : 0,
                    AlwaysOnBottom = options.AlwaysOnBottom ? 1 : 0,
                    Maximizable = options.Maximizable ? 1 : 0,
                    Minimizable = options.Minimizable ? 1 : 0,
                    Closable = options.Closable ? 1 : 0,
                    Focusable = options.Focusable ? 1 : 0,
                    WindowClassname = windowClassnamePtr,
                    OwnerWindowId = owner?.Id ?? 0u,
                    ParentWindowId = 0,
                    Menu = initialMenu,
                };
                WryWindow.PopulateCallbacks(ref config, window.CallbackContext);
                id = NativeMethods.wry_window_create(Handle, 0, 0, (nint)(&config));
            }
            finally
            {
                if (titlePtr != 0) Marshal.FreeCoTaskMem(titlePtr);
                if (urlPtr != 0) Marshal.FreeCoTaskMem(urlPtr);
                if (htmlPtr != 0) Marshal.FreeCoTaskMem(htmlPtr);
                if (dataDirPtr != 0) Marshal.FreeCoTaskMem(dataDirPtr);
                if (userAgentPtr != 0) Marshal.FreeCoTaskMem(userAgentPtr);
                if (windowClassnamePtr != 0) Marshal.FreeCoTaskMem(windowClassnamePtr);
                foreach (var p in schemePtrsToFree)
                    if (p != 0) Marshal.FreeCoTaskMem(p);
                if (protocolsPtr != 0) Marshal.FreeHGlobal(protocolsPtr);
                if (iconHandle.IsAllocated) iconHandle.Free();
                foreach (var p in initScriptPtrs)
                    if (p != 0) Marshal.FreeCoTaskMem(p);
                if (initScriptsArrayPtr != 0) Marshal.FreeHGlobal(initScriptsArrayPtr);
            }
        }

        if (id == 0)
        {
            ForgetWindow(window);
            throw new InvalidOperationException("Failed to create native window.");
        }

        window.SetWindowId(id);
        window.SetInitialMenu(initialMenu);
        if (pinnedProtocolHandles != null)
            window.AddPinnedProtocolHandles(pinnedProtocolHandles);

        if (options.WindowCreatedActions is { Count: > 0 } hooks)
        {
            var userCallback = onCreated;
            var capturedHooks = hooks.ToArray();
            onCreated = w =>
            {
                foreach (var hook in capturedHooks)
                    hook(w);
                userCallback?.Invoke(w);
            };
        }

        _onCreatedCallbacks[id] = onCreated;
        _onErrorCallbacks[id] = onError;
    }

    private static string GetDefaultDataDirectory()
    {
        var appName = System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name ?? "WryApp";
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            appName);
    }

    /// <summary>
    /// On Windows, the thread must be STA for COM/OLE (required by the native layer).
    /// Throws a clear exception before entering the native event loop so the user gets a helpful message.
    /// </summary>
    private static void EnsureStaThreadForRun()
    {
        if (!OperatingSystem.IsWindows())
            return;
        var apt = Thread.CurrentThread.GetApartmentState();
        if (apt == ApartmentState.STA)
            return;
        throw new InvalidOperationException(
            "On Windows, the thread that calls WryApp.Run() must be STA (single-threaded apartment). " +
            "Add [STAThread] to your Main method, e.g.: [STAThread] static void Main(string[] args) { ... }.");
    }

    /// <summary>
    /// Run the application event loop. Blocks the calling thread until the
    /// application exits. Must be called on the main thread.
    /// <para>
    /// By default, the application exits when all windows close. To keep the
    /// event loop running after all windows close, handle the
    /// <see cref="ExitRequested"/> event and set Cancel to true.
    /// </para>
    /// </summary>
    public unsafe void Run()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        EnsureStaThreadForRun();

        // Register the exit-requested callback.
        delegate* unmanaged[Cdecl]<byte, int, nint, byte> fp = &ExitRequestedBridge;
        NativeMethods.wry_app_on_exit_requested(Handle, (nint)fp, GCHandle.ToIntPtr(_gcHandle));
        delegate* unmanaged[Cdecl]<nint, void> onExiting = &ExitingBridge;
        NativeMethods.wry_app_on_exiting(Handle, (nint)onExiting, GCHandle.ToIntPtr(_gcHandle));

        // Register window-created and creation-error callbacks (for initial and dynamic windows).
        delegate* unmanaged[Cdecl]<nint, nuint, nint, void> onCreated = &WindowCreatedBridge;
        NativeMethods.wry_app_on_window_created(Handle, (nint)onCreated, GCHandle.ToIntPtr(_gcHandle));
        delegate* unmanaged[Cdecl]<nint, nuint, nint, void> onError = &WindowCreationErrorBridge;
        NativeMethods.wry_app_on_window_creation_error(Handle, (nint)onError, GCHandle.ToIntPtr(_gcHandle));
        delegate* unmanaged[Cdecl]<nint, nuint, void> onDestroyed = &WindowDestroyedBridge;
        NativeMethods.wry_app_on_window_destroyed(Handle, (nint)onDestroyed, GCHandle.ToIntPtr(_gcHandle));
        delegate* unmanaged[Cdecl]<nint, nint, void> onMenu = &MenuEventBridge;
        NativeMethods.wry_app_on_menu_event(Handle, (nint)onMenu, GCHandle.ToIntPtr(_gcHandle));

        // This blocks until the application exits.
        IsRunning = true;
        try
        {
            NativeMethods.wry_app_run(Handle);
        }
        finally
        {
            IsRunning = false;
        }

        // After run returns, clear native pointers.
        foreach (var window in Windows)
            window.OnAppRunCompleted();
    }

    /// <summary>
    /// Request the application to exit with the given exit code. This fires
    /// the <see cref="ExitRequested"/> event with <see cref="ExitRequestedEventArgs.ExitCode"/>
    /// set to <paramref name="exitCode"/>. If no handler cancels, the event
    /// loop exits. Safe to call from any thread.
    /// </summary>
    /// <param name="exitCode">The exit code (default 0).</param>
    public void Exit(int exitCode = 0)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        NativeMethods.wry_app_exit(Handle, exitCode);
    }

    /// <summary>
    /// Get the WebView engine version string (e.g. Chromium/WebKit version).
    /// </summary>
    public static string? GetWebViewVersion()
    {
        return NativeMethods.ReadAndFreeNativeString(NativeMethods.wry_webview_version());
    }

    // Looked up once per process: whether the runtime is installed does not change while the app runs
    private static readonly Lazy<bool> s_webView2Available = new(() => !string.IsNullOrEmpty(GetWebViewVersion()));

    /// <summary>
    /// On Windows, throws <see cref="WebView2NotFoundException"/> if the WebView2 Runtime is not installed. Without this,
    /// the webview would only fail later inside <see cref="Run"/>, where the window silently never appears.
    /// The lookup honours <c>WEBVIEW2_BROWSER_EXECUTABLE_FOLDER</c>, so apps that ship a Fixed Version runtime pass.
    /// Other platforms need no check: WebKitGTK is a load-time dependency of the native library, and macOS always has WebKit.
    /// </summary>
    private static void EnsureWebView2Available()
    {
        if (OperatingSystem.IsWindows() && !s_webView2Available.Value)
            throw new WebView2NotFoundException();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        lock (_windows)
        {
            foreach (var window in _windows)
                window.Unregister();
            _windows.Clear();
        }

        if (_gcHandle.IsAllocated)
            _gcHandle.Free();

        if (Handle != 0)
        {
            NativeMethods.wry_app_destroy(Handle);
            Handle = 0;
        }

        if (ReferenceEquals(Current, this))
            Current = null;
    }

    // =======================================================================
    // Static unmanaged callback bridge
    // =======================================================================

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte ExitRequestedBridge(byte hasCode, int code, nint ctx)
    {
        if (ctx == 0) return 1; // allow exit by default
        var handle = GCHandle.FromIntPtr(ctx);
        if (handle.Target is WryApp app)
        {
            int? exitCode = hasCode != 0 ? code : null;
            var args = new ExitRequestedEventArgs(exitCode);
            app.ExitRequested?.Invoke(app, args);
            return (byte)(args.Cancel ? 0 : 1); // 1 = allow exit, 0 = prevent
        }
        return 1; // allow exit by default
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void ExitingBridge(nint ctx)
    {
        if (ctx == 0) return;
        if (GCHandle.FromIntPtr(ctx).Target is WryApp app)
            app.Exiting?.Invoke(app, EventArgs.Empty);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void WindowCreatedBridge(nint ctx, nuint windowId, nint windowPtr)
    {
        if (ctx == 0 || windowPtr == 0) return;
        var handle = GCHandle.FromIntPtr(ctx);
        if (handle.Target is WryApp app)
        {
            if (app.FindWindow(windowId) is { } window)
            {
                window.SetNativePtr(windowPtr);
                // Catch up with menu changes made between CreateWindow and now
                window.ApplyMenu();

                if (app._onCreatedCallbacks.Remove(windowId, out var cb) && cb is not null)
                    cb(window);
                app._onErrorCallbacks.Remove(windowId);
            }
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void WindowCreationErrorBridge(nint ctx, nuint windowId, nint errorMessagePtr)
    {
        if (ctx == 0) return;
        var handle = GCHandle.FromIntPtr(ctx);
        if (handle.Target is WryApp app)
        {
            var message = errorMessagePtr != 0 ? Marshal.PtrToStringUTF8(errorMessagePtr) ?? "" : "";
            if (app.FindWindow(windowId) is { } window)
                app.ForgetWindow(window);

            if (app._onErrorCallbacks.Remove(windowId, out var cb) && cb is not null)
                cb(message);
            app._onCreatedCallbacks.Remove(windowId);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void WindowDestroyedBridge(nint ctx, nuint windowId)
    {
        if (ctx == 0) return;
        var handle = GCHandle.FromIntPtr(ctx);
        if (handle.Target is not WryApp app) return;

        // Off the list first, so handlers see app.Windows without it
        var window = app.FindWindow(windowId);
        if (window is not null)
            app.ForgetWindow(window);
        window?.OnWindowDestroyed();
        app.WindowDestroyed?.Invoke(app, new WindowDestroyedEventArgs(windowId, window));
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void MenuEventBridge(nint idPtr, nint ctx)
    {
        if (ctx == 0 || idPtr == 0) return;
        if (GCHandle.FromIntPtr(ctx).Target is not WryApp app) return;
        var id = Marshal.PtrToStringUTF8(idPtr) ?? "";
        var item = WryMenuItemBase.FindById(id);
        item?.RaiseClicked();
        app.MenuItemClicked?.Invoke(app, new MenuItemClickedEventArgs(id, item));
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void AppDispatchBridge(nint ctx)
    {
        if (ctx == 0) return;
        var handle = GCHandle.FromIntPtr(ctx);
        try
        {
            (handle.Target as Action)?.Invoke();
        }
        finally
        {
            handle.Free();
        }
    }
}
