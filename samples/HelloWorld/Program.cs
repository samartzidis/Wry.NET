using System.Text.Json;
using Wry.NET;

class Program
{
    [STAThread]
    static void Main()
    {
        // Print the WebView engine version
        var version = WryApp.GetWebViewVersion();
        Console.WriteLine($"WebView version: {version}");

        // Create app and window with options
        using var app = new WryApp();
        var iconPath = Path.Combine(AppContext.BaseDirectory, "app.ico");
        var appIcon = File.Exists(iconPath) ? File.ReadAllBytes(iconPath) : null;

        // --- Native menus ---
        // app.Menu is the menu bar of every window on Windows/Linux, and the app menu bar on macOS.
        // Clicks arrive on the main thread via each item's Clicked event and app.MenuItemClicked.
        WryWindow? mainWindow = null;
        var alwaysOnTop = new WryCheckMenuItem("Always on &top", accelerator: "CmdOrCtrl+Shift+T",
            onClick: () => mainWindow?.Topmost = !mainWindow.Topmost);
        var about = WryPredefinedMenuItem.About(null, new WryAboutMetadata
        {
            Name = "Wry.NET Sample",
            Version = "1.0",
            Comments = "Native API manual test harness",
            Icon = appIcon,
        });
        // Icon items: an image of your own (any size; drawn at menu-icon size), or an OS icon
        var windowInfo = new WryIconMenuItem("Window &info", onClick: () =>
        {
            if (mainWindow is null) return;
            var (width, height) = mainWindow.Size;
            mainWindow.EvalJs($"appendMessage('Window size: {width}x{height}')");
        });
        windowInfo.SetNativeIcon(WryNativeIcon.Info);
        var menu = new WryMenu();
        if (OperatingSystem.IsMacOS())
        {
            // macOS names the first submenu after the app
            menu.Add(new WrySubmenu("Wry.NET")
            {
                about,
                WryPredefinedMenuItem.Separator(),
                WryPredefinedMenuItem.Hide(), WryPredefinedMenuItem.HideOthers(), WryPredefinedMenuItem.ShowAll(),
                WryPredefinedMenuItem.Separator(),
                WryPredefinedMenuItem.Quit(),
            });
        }
        var file = new WrySubmenu("&File")
        {
            new WryIconMenuItem("Say &hello", appIcon, "CmdOrCtrl+Shift+H",
                onClick: () => mainWindow?.EvalJs("appendMessage('Hello from the native menu!')")),
            WryPredefinedMenuItem.Separator(),
        };
        if (OperatingSystem.IsMacOS())
        {
            file.Add(WryPredefinedMenuItem.CloseWindow());
        }
        else
        {
            // Own item rather than the predefined CloseWindow, which does nothing on Linux.
            // The predefined Quit works like app.Exit() here (raises ExitRequested).
            file.Add(new WryMenuItem("&Close window", onClick: () => mainWindow?.Close()));
            file.Add(WryPredefinedMenuItem.Quit());
        }
        menu.Add(file);
        menu.Add(new WrySubmenu("&Edit")
        {
            WryPredefinedMenuItem.Undo(), WryPredefinedMenuItem.Redo(),
            WryPredefinedMenuItem.Separator(),
            WryPredefinedMenuItem.Cut(), WryPredefinedMenuItem.Copy(), WryPredefinedMenuItem.Paste(),
            WryPredefinedMenuItem.SelectAll(),
        });
        menu.Add(new WrySubmenu("&View") { alwaysOnTop, windowInfo });
        if (!OperatingSystem.IsMacOS())
            menu.Add(new WrySubmenu("&Help") { about });
        app.Menu = menu;

        var contextMenu = new WryMenu
        {
            new WryMenuItem("Context &action", id: "context-action"),
            new WryCheckMenuItem("&Checkable", id: "context-check"),
            WryPredefinedMenuItem.Separator(),
            WryPredefinedMenuItem.Copy(), WryPredefinedMenuItem.Paste(),
        };
        var options = new WryWindowCreateOptions
        {
            Title = "Wry.NET Sample",
            Width = 1100,
            Height = 850,
            DefaultContextMenus = false,
            IconPath = File.Exists(iconPath) ? iconPath : null,
            // Exercises the create-time WryWindowConfig.visible_on_all_workspaces path (Chunk 4).
            // No-op on Windows; the checkbox below reflects this initial state and lets you also
            // exercise the runtime setter (wry_window_set_visible_on_all_workspaces) separately.
            VisibleOnAllWorkspaces = true,
            Html = """
                <!DOCTYPE html>
                <html>
                <head>
                    <style>
                        * { margin: 0; padding: 0; box-sizing: border-box; }
                        body {
                            font-family: -apple-system, BlinkMacSystemFont, 'Segoe UI', sans-serif;
                            background: #1a1a2e;
                            color: #e0e0e0;
                            padding: 1.5rem;
                        }
                        h1 {
                            font-size: 2rem;
                            background: linear-gradient(135deg, #667eea 0%, #764ba2 100%);
                            -webkit-background-clip: text;
                            -webkit-text-fill-color: transparent;
                            margin-bottom: 0.25rem;
                        }
                        .subtitle { color: #888; margin-bottom: 1.5rem; }
                        .grid {
                            display: grid;
                            grid-template-columns: 1fr 1fr;
                            gap: 1rem;
                        }
                        .card {
                            background: #16213e;
                            border-radius: 12px;
                            padding: 1rem 1.25rem;
                            border: 1px solid #2a2a4a;
                        }
                        .card h2 { font-size: 0.95rem; color: #a0a0ff; margin-bottom: 0.75rem; text-transform: uppercase; letter-spacing: 0.05em; }
                        .row { display: flex; align-items: center; gap: 0.5rem; flex-wrap: wrap; margin-bottom: 0.5rem; }
                        button {
                            background: linear-gradient(135deg, #667eea 0%, #764ba2 100%);
                            color: white;
                            border: none;
                            padding: 0.5rem 0.9rem;
                            border-radius: 6px;
                            font-size: 0.85rem;
                            cursor: pointer;
                            transition: opacity 0.2s;
                        }
                        button:hover { opacity: 0.85; }
                        select, input[type=number] {
                            background: #0f1626; color: #e0e0e0; border: 1px solid #2a2a4a;
                            border-radius: 6px; padding: 0.4rem 0.5rem; font-size: 0.85rem;
                        }
                        label { font-size: 0.85rem; display: flex; align-items: center; gap: 0.35rem; }
                        #dragHandle {
                            background: #0f1626; border: 1px dashed #667eea; border-radius: 6px;
                            padding: 0.6rem; text-align: center; cursor: move; user-select: none; font-size: 0.85rem;
                        }
                        .resizeHandle {
                            background: #0f1626; border: 1px dashed #764ba2; border-radius: 6px;
                            padding: 0.4rem; text-align: center; cursor: nwse-resize; user-select: none; font-size: 0.75rem;
                            display: inline-block; margin: 2px;
                        }
                        pre {
                            font-family: 'Cascadia Code', 'Fira Code', monospace;
                            font-size: 0.78rem;
                            color: #a0e0a0;
                            white-space: pre-wrap;
                            word-break: break-all;
                        }
                        #eventlog { max-height: 220px; overflow-y: auto; }
                        #info { max-height: 220px; overflow-y: auto; color: #e0c0a0; }
                        .readout { color: #80c0ff; font-size: 0.8rem; }
                    </style>
                </head>
                <body>
                    <h1>Wry.NET</h1>
                    <p class="subtitle">Native API manual test harness</p>

                    <div class="grid">
                        <div class="card">
                            <h2>IPC demo</h2>
                            <div class="row">
                                <button onclick="sendMessage('Hello from JavaScript!')">Say Hello</button>
                                <button onclick="sendMessage(JSON.stringify({action:'ping', time: Date.now()}))">Send Ping</button>
                            </div>
                        </div>

                        <div class="card">
                            <h2>Window info (Chunk 1 getters)</h2>
                            <div class="row"><button onclick="sendCmd({cmd:'refreshInfo'})">Refresh Info</button></div>
                            <pre id="info">Click Refresh Info...</pre>
                        </div>

                        <div class="card">
                            <h2>Cursor control (Chunk 2)</h2>
                            <div class="row">
                                <select id="cursorIconSelect" onchange="sendCmd({cmd:'setCursorIcon', icon: parseInt(this.value)})">
                                    <option value="3">Arrow</option>
                                    <option value="2">Hand</option>
                                    <option value="16">Grab</option>
                                    <option value="17">Grabbing</option>
                                    <option value="19">ZoomIn</option>
                                    <option value="6">Wait</option>
                                    <option value="9">NotAllowed</option>
                                    <option value="0">Default</option>
                                </select>
                            </div>
                            <div class="row">
                                <label><input type="checkbox" id="cursorVisibleChk" checked onchange="sendCmd({cmd:'setCursorVisible', value: this.checked})"> Cursor visible</label>
                                <label><input type="checkbox" id="cursorGrabChk" onchange="sendCmd({cmd:'setCursorGrab', value: this.checked})"> Cursor grabbed</label>
                            </div>
                            <div class="row">
                                <button onclick="sendCmd({cmd:'getCursorPosition'})">Get Cursor Pos</button>
                                <button onclick="sendCmd({cmd:'centerCursor'})">Center Cursor</button>
                                <button onclick="sendCmd({cmd:'ignoreCursorEvents2s'})">Ignore Events 2s (click-through)</button>
                            </div>
                            <div class="readout" id="cursorPosReadout">cursor: -</div>
                        </div>

                        <div class="card">
                            <h2>Attention / taskbar / IME (Chunk 3)</h2>
                            <div class="row">
                                <button onclick="sendCmd({cmd:'requestAttention', kind:'critical'})">Attention: Critical</button>
                                <button onclick="sendCmd({cmd:'requestAttention', kind:'informational'})">Attention: Informational</button>
                            </div>
                            <div class="row">
                                Progress:
                                <input type="number" id="progressValue" value="50" min="0" max="100" style="width:4rem">
                                <button onclick="sendCmd({cmd:'setProgressBar', state:'normal', progress: intVal('progressValue')})">Normal</button>
                                <button onclick="sendCmd({cmd:'setProgressBar', state:'indeterminate'})">Indeterminate</button>
                                <button onclick="sendCmd({cmd:'setProgressBar', state:'paused', progress: intVal('progressValue')})">Paused</button>
                                <button onclick="sendCmd({cmd:'setProgressBar', state:'error', progress: intVal('progressValue')})">Error</button>
                                <button onclick="sendCmd({cmd:'setProgressBar', state:'none'})">Clear</button>
                            </div>
                            <div class="row">
                                <button onclick="sendCmd({cmd:'setImePosition'})">Set IME Position (100,100)</button>
                            </div>
                        </div>

                        <div class="card">
                            <h2>Drag ops / workspaces (Chunk 4)</h2>
                            <div class="row">
                                <div id="dragHandle" onmousedown="sendCmd({cmd:'dragWindow'})" style="flex:1">&#9776; Drag me to move the window</div>
                            </div>
                            <div class="row">
                                <span class="resizeHandle" onmousedown="sendCmd({cmd:'dragResizeWindow', direction:'North'})">N</span>
                                <span class="resizeHandle" onmousedown="sendCmd({cmd:'dragResizeWindow', direction:'NorthEast'})">NE</span>
                                <span class="resizeHandle" onmousedown="sendCmd({cmd:'dragResizeWindow', direction:'East'})">E</span>
                                <span class="resizeHandle" onmousedown="sendCmd({cmd:'dragResizeWindow', direction:'SouthEast'})">SE</span>
                                <span class="resizeHandle" onmousedown="sendCmd({cmd:'dragResizeWindow', direction:'South'})">S</span>
                                <span class="resizeHandle" onmousedown="sendCmd({cmd:'dragResizeWindow', direction:'SouthWest'})">SW</span>
                                <span class="resizeHandle" onmousedown="sendCmd({cmd:'dragResizeWindow', direction:'West'})">W</span>
                                <span class="resizeHandle" onmousedown="sendCmd({cmd:'dragResizeWindow', direction:'NorthWest'})">NW</span>
                            </div>
                            <div class="row">
                                <label><input type="checkbox" id="workspacesChk" checked onchange="sendCmd({cmd:'setWorkspaces', value: this.checked})"> Visible on all workspaces (macOS/Linux only; starts true via create-time option)</label>
                            </div>
                        </div>

                        <div class="card">
                            <h2>Native menus</h2>
                            <div class="row">
                                <div id="contextArea" style="flex:1; padding:1rem; border:1px dashed #555; border-radius:4px;"
                                     oncontextmenu="event.preventDefault(); sendCmd({cmd:'contextMenu', x: event.clientX, y: event.clientY})">
                                    Right-click here for a native context menu
                                </div>
                            </div>
                            <div class="row">
                                <button onclick="sendCmd({cmd:'toggleMenuBar'})">Hide/show menu bar (Windows/Linux)</button>
                            </div>
                        </div>

                        <div class="card" style="grid-column: 1 / -1;">
                            <h2>Live event readouts (Chunks 5-7)</h2>
                            <div class="row">
                                <span class="readout" id="modifiersReadout">modifiers: -</span>
                                <span class="readout" id="wheelReadout">wheel: -</span>
                            </div>
                            <h2 style="margin-top:0.5rem;">Event log (theme / decorations / scale factor / mouse click / keyboard)</h2>
                            <pre id="eventlog">Waiting for events... (try: double-click titlebar, scroll, click in window, press keys, toggle Windows dark/light mode, drag window to another monitor)</pre>
                        </div>
                    </div>

                    <script>
                        function sendMessage(msg) {
                            window.ipc.postMessage(msg);
                        }
                        function sendCmd(obj) {
                            window.ipc.postMessage(JSON.stringify(obj));
                        }
                        function intVal(id) {
                            return parseInt(document.getElementById(id).value) || 0;
                        }
                        function appendMessage(text) {
                            logEvent('IPC demo: ' + text);
                        }
                        function logEvent(text) {
                            const el = document.getElementById('eventlog');
                            const lines = (el.textContent + '\n' + text).split('\n');
                            el.textContent = lines.slice(-60).join('\n');
                            el.scrollTop = el.scrollHeight;
                        }
                        function showInfo(data) {
                            document.getElementById('info').textContent = JSON.stringify(data, null, 2);
                        }
                        function showCursorPos(x, y) {
                            document.getElementById('cursorPosReadout').textContent = 'cursor: ' + x + ', ' + y;
                        }
                        function showModifiers(mods) {
                            document.getElementById('modifiersReadout').textContent = 'modifiers: ' + mods;
                        }
                        function showWheel(text) {
                            document.getElementById('wheelReadout').textContent = 'wheel: ' + text;
                        }
                    </script>
                </body>
                </html>
                """,
        };

        app.CreateWindow(options: options, onCreated: window =>
        {
            mainWindow = window;
            window.Center();

            var cursorGrabbed = false;

            void Log(string text) => window.EvalJs($"logEvent({JsonSerializer.Serialize(text)})");
            void ShowInfo(object data) => window.EvalJs($"showInfo({JsonSerializer.Serialize(data)})");

            bool TryHandleCommand(string msg)
            {
                using var doc = JsonDocument.Parse(msg);
                if (!doc.RootElement.TryGetProperty("cmd", out var cmdProp))
                    return false;
                var root = doc.RootElement;

                switch (cmdProp.GetString())
                {
                    case "refreshInfo":
                        var innerPos = window.InnerPosition;
                        ShowInfo(new
                        {
                            isFocused = window.IsFocused,
                            topmost = window.Topmost,
                            maximizable = window.Maximizable,
                            minimizable = window.Minimizable,
                            closable = window.Closable,
                            resizable = window.Resizable,
                            fullscreen = window.Fullscreen,
                            maximized = window.Maximized,
                            minimized = window.Minimized,
                            visible = window.Visible,
                            decorations = window.Decorations,
                            size = new { window.Size.Width, window.Size.Height },
                            position = new { window.Position.X, window.Position.Y },
                            innerPosition = innerPos.HasValue ? new { innerPos.Value.X, innerPos.Value.Y } : null,
                            outerSize = new { window.OuterSize.Width, window.OuterSize.Height },
                        });
                        break;

                    case "setCursorIcon":
                        window.CursorIcon = (WryCursorIcon)root.GetProperty("icon").GetInt32();
                        break;

                    case "setCursorVisible":
                        window.CursorVisible = root.GetProperty("value").GetBoolean();
                        break;

                    case "setCursorGrab":
                        cursorGrabbed = root.GetProperty("value").GetBoolean();
                        var grabOk = window.SetCursorGrab(cursorGrabbed);
                        Log($"SetCursorGrab({cursorGrabbed}) -> {grabOk}");
                        break;

                    case "getCursorPosition":
                        var pos = window.CursorPosition;
                        if (pos.HasValue)
                            window.EvalJs($"showCursorPos({pos.Value.X}, {pos.Value.Y})");
                        else
                            Log("CursorPosition: unsupported on this platform");
                        break;

                    case "centerCursor":
                        var (w, h) = window.Size;
                        var moveOk = window.SetCursorPosition(w / 2, h / 2);
                        Log($"SetCursorPosition(center) -> {moveOk}");
                        break;

                    case "ignoreCursorEvents2s":
                        window.SetIgnoreCursorEvents(true);
                        Log("SetIgnoreCursorEvents(true) - clicks pass through for 2s...");
                        _ = Task.Delay(2000).ContinueWith(_ =>
                        {
                            window.Dispatch(w =>
                            {
                                w.SetIgnoreCursorEvents(false);
                                Log("SetIgnoreCursorEvents(false) - restored");
                            });
                        });
                        break;

                    case "requestAttention":
                        var kind = root.GetProperty("kind").GetString() == "critical"
                            ? WryUserAttentionType.Critical
                            : WryUserAttentionType.Informational;
                        window.RequestUserAttention(kind);
                        Log($"RequestUserAttention({kind}) - check the taskbar");
                        break;

                    case "setProgressBar":
                        var stateStr = root.GetProperty("state").GetString();
                        WryProgressState? state = stateStr switch
                        {
                            "normal" => WryProgressState.Normal,
                            "indeterminate" => WryProgressState.Indeterminate,
                            "paused" => WryProgressState.Paused,
                            "error" => WryProgressState.Error,
                            "none" => WryProgressState.None,
                            _ => null,
                        };
                        ulong? progress = root.TryGetProperty("progress", out var pEl) ? (ulong)pEl.GetInt32() : null;
                        window.SetProgressBar(state, progress);
                        Log($"SetProgressBar({stateStr}, {progress}) - check the taskbar button");
                        break;

                    case "setImePosition":
                        window.SetImePosition(100, 100);
                        Log("SetImePosition(100, 100)");
                        break;

                    case "dragWindow":
                        var dragOk = window.DragWindow();
                        Log($"DragWindow() -> {dragOk}");
                        break;

                    case "dragResizeWindow":
                        var direction = Enum.Parse<WryResizeDirection>(root.GetProperty("direction").GetString()!);
                        var resizeOk = window.DragResizeWindow(direction);
                        Log($"DragResizeWindow({direction}) -> {resizeOk}");
                        break;

                    case "setWorkspaces":
                        window.VisibleOnAllWorkspaces = root.GetProperty("value").GetBoolean();
                        Log($"VisibleOnAllWorkspaces = {root.GetProperty("value").GetBoolean()} (no-op on Windows)");
                        break;

                    case "contextMenu":
                        // clientX/clientY are relative to the webview, which starts at the window's content origin
                        window.ShowContextMenu(contextMenu, root.GetProperty("x").GetDouble(), root.GetProperty("y").GetDouble());
                        break;

                    case "toggleMenuBar":
                        window.IsMenuVisible = !window.IsMenuVisible;
                        Log($"IsMenuVisible = {window.IsMenuVisible}");
                        break;

                    default:
                        return false;
                }
                return true;
            }

            window.IpcMessageReceived += (sender, e) =>
            {
                if (e.Message.StartsWith('{') && TryHandleCommand(e.Message))
                    return;

                Console.WriteLine($"[IPC] {e.Message}");
                window.EvalJs($"appendMessage('C# received: {e.Message.Replace("'", "\\'")}')");
            };

            window.CloseRequested += (sender, e) =>
            {
                Console.WriteLine("[Event] Close requested");
                // e.Cancel = true; // uncomment to prevent closing
            };

            window.Resized += (sender, e) =>
            {
                Console.WriteLine($"[Event] Resized to {e.Width}x{e.Height}");
            };

            window.FocusChanged += (sender, e) =>
            {
                Console.WriteLine($"[Event] Focus: {e.Focused}");
            };

            app.MenuItemClicked += (_, e) =>
                Log($"MenuItemClicked: id={e.Id} text={e.Item?.Text}" +
                    (e.Item is WryCheckMenuItem check ? $" checked={check.IsChecked}" : ""));

            // --- New window events (Chunk 5) ---
            window.ThemeChanged += (_, e) => Log($"ThemeChanged: {e.Theme}");
            window.DecorationsClicked += (_, _) => Log("DecorationsClicked (double-click titlebar; Windows only)");
            window.ScaleFactorChanged += (_, e) => Log($"ScaleFactorChanged: factor={e.ScaleFactor}, suggested={e.SuggestedWidth}x{e.SuggestedHeight}");

            // --- Mouse events (Chunk 6) ---
            window.ModifiersChanged += (_, e) => window.EvalJs($"showModifiers({JsonSerializer.Serialize(e.Modifiers.ToString())})");
            window.CursorMoved += (_, e) => window.EvalJs($"showCursorPos({e.X}, {e.Y})");
            window.CursorEntered += (_, _) => Log("CursorEntered");
            window.CursorLeft += (_, _) => Log("CursorLeft");
            window.MouseWheel += (_, e) => window.EvalJs($"showWheel({JsonSerializer.Serialize($"dx={e.DeltaX:F1} dy={e.DeltaY:F1} pixel={e.IsPixelDelta} phase={e.Phase}")})");
            window.MouseInput += (_, e) =>
            {
                var btn = e.Button == WryMouseButton.Other ? $"Other({e.OtherCode})" : e.Button.ToString();
                Log($"MouseInput: {(e.Pressed ? "Pressed" : "Released")} {btn} mods={e.Modifiers}");
            };

            // --- Keyboard events (Chunk 7) ---
            window.KeyboardInput += (_, e) =>
            {
                Log($"KeyboardInput: {e.State} physical={e.PhysicalKey} logical={e.LogicalKey} " +
                    $"text={e.Text ?? "null"} repeat={e.Repeat} synthetic={e.IsSynthetic} mods={e.Modifiers}");
            };
        });

        Console.WriteLine("Starting app... close the window to exit.");

        // Run the event loop (blocks until all windows close)
        app.Run();

        Console.WriteLine("App finished.");
    }
}
