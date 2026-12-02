using System.Collections.Concurrent;
using Wry.NET;
using static Wry.NET.UITests.Harness;

namespace Wry.NET.UITests;

/// <summary>
/// Native menus: construction, the menu bar, accelerators (also with the webview focused and with
/// the bar hidden), check and disabled items, changes from a background thread, context menus,
/// per-window menus, and the predefined Quit item with ExitRequested / Exiting.
/// </summary>
internal static class MenuTests
{
    private static WryMenu _menu = null!;
    private static WrySubmenu _file = null!;
    private static WryMenuItem _open = null!;
    private static WryCheckMenuItem _wrap = null!;
    private static int _openClicks;

    private static volatile bool _cancelNextExit;
    private static readonly BlockingCollection<int?> ExitCodes = new();
    private static int _exitingCount, _exitingThread;
    private static bool _exitingBeforeReturn;
    private static readonly int MainThread = Environment.CurrentManagedThreadId;

    /// <summary>Main thread, before Run(): build the menu, check the managed model and argument validation.</summary>
    public static void BeforeRun(WryApp app)
    {
        _open = new WryMenuItem("&Open...", "CmdOrCtrl+O", onClick: () => _openClicks++, id: "open");
        _wrap = new WryCheckMenuItem("Word &wrap", accelerator: "Ctrl+Shift+W", id: "wrap");
        var quit = WryPredefinedMenuItem.Quit();
        _file = new WrySubmenu("&File") { _open, _wrap, WryPredefinedMenuItem.Separator(), quit };
        var copy = WryPredefinedMenuItem.Copy();
        var edit = new WrySubmenu("&Edit")
        {
            WryPredefinedMenuItem.Undo(), WryPredefinedMenuItem.Redo(), WryPredefinedMenuItem.Separator(),
            WryPredefinedMenuItem.Cut(), copy, WryPredefinedMenuItem.Paste(), WryPredefinedMenuItem.SelectAll(),
        };
        var icon = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "app.ico"));
        var help = new WrySubmenu("&Help")
        {
            new WryIconMenuItem("Icon item", icon, id: "iconitem"),
            WryPredefinedMenuItem.About(null, new WryAboutMetadata { Name = "UI tests", Version = "1.0", Authors = ["a", "b"] }),
        };
        _menu = new WryMenu { _file, edit, help };

        Check(_menu.Count == 3 && _file.Count == 4 && edit.Count == 7, "item counts (managed)");
        Check(_open.Id == "open" && _open.Text == "&Open..." && _open.Accelerator == "CmdOrCtrl+O", "custom id, text, accelerator");
        Check(!string.IsNullOrEmpty(copy.Text), $"predefined label read back: \"{copy.Text}\"");
        Check(!string.IsNullOrEmpty(quit.Id) && quit.Id != _open.Id, $"generated id: \"{quit.Id}\"");
        try { _ = new WryMenuItem("bad", "Ctrl+Nope"); Check(false, "invalid accelerator throws"); }
        catch (ArgumentException) { Check(true, "invalid accelerator throws"); }
        try { copy.IsEnabled = false; Check(false, "predefined IsEnabled set throws"); }
        catch (NotSupportedException) { Check(true, "predefined IsEnabled set throws"); }
        try { _file.Add(_open); Check(false, "duplicate add throws"); }
        catch (InvalidOperationException) { Check(true, "duplicate add throws"); }
        try { new WrySubmenu("x").SetIcon([1, 2, 3]); Check(false, "bad icon bytes throw"); }
        catch (ArgumentException) { Check(true, "bad icon bytes throw (main thread)"); }

        app.Menu = _menu;

        app.ExitRequested += (_, e) =>
        {
            ExitCodes.Add(e.ExitCode);
            if (_cancelNextExit) { _cancelNextExit = false; e.Cancel = true; }
        };
        app.Exiting += (_, _) =>
        {
            _exitingCount++;
            _exitingThread = Environment.CurrentManagedThreadId;
            _exitingBeforeReturn = !RunReturned.IsSet;
        };
    }

    /// <summary>Test thread, while Run() runs: everything but Quit (see <see cref="EndWithQuit"/>).</summary>
    public static void WhileRunning(WryApp app, WryWindow window)
    {
        var loaded = NextIpc("loaded", 15000);
        Check(loaded != "", $"page loaded ({loaded})");
        Check(Bar(window) != 0, "the window has a menu bar (created with the window)");
        Check(OnMain(window, w => w.IsMenuVisible), "IsMenuVisible true");
        var h1 = Height(loaded);

        // ---- Hide / show ----
        window.IsMenuVisible = false;
        var h2 = Height(NextIpc("resized"));
        Check(h2 > h1, $"hiding the menu grows the content ({h1} -> {h2})");
        Check(!OnMain(window, w => w.IsMenuVisible), "IsMenuVisible false after hide");
        Front(window);
        Thread.Sleep(300);
        DrainClicks();
        Keys(Ctrl, O);
        Check(NextClick() == "open", "Ctrl+O accelerator works while the menu bar is hidden");
        // A disabled item must stay inert while hidden
        OnMain(window, _ => { _open.IsEnabled = false; return 0; });
        DrainClicks();
        Keys(Ctrl, O);
        Check(NextClick(1000) == null, "disabled item's accelerator stays inert while hidden");
        OnMain(window, _ => { _open.IsEnabled = true; return 0; });
        window.IsMenuVisible = true;
        var h3 = Height(NextIpc("resized"));
        Check(h3 == h1, $"showing it restores the content height ({h3})");

        // ---- Accelerators with the webview focused ----
        Front(window);
        Thread.Sleep(500);
        DrainClicks();
        Keys(Ctrl, O);
        Check(NextClick() == "open", "Ctrl+O accelerator -> open");
        Keys(Ctrl, Shift, W);
        Check(NextClick() == "wrap", "Ctrl+Shift+W accelerator -> wrap");
        Thread.Sleep(100);
        Check(_wrap.IsChecked, "check item toggled by click, IsChecked synced");
        _wrap.IsChecked = false;
        Check(!OnMain(window, _ => _wrap.IsChecked), "IsChecked set back to false");

        // ---- Created from a background thread while running ----
        var late = new WryMenuItem("Late", "F6", id: "late");
        _file.Insert(0, late);
        Thread.Sleep(200);
        Keys(F6);
        Check(NextClick() == "late", "item created + inserted from a worker thread, F6 works");

        // ---- Changing an accelerator ----
        _open.Accelerator = "Ctrl+K";
        Thread.Sleep(200);
        Keys(Ctrl, K);
        Check(NextClick() == "open", "changed accelerator Ctrl+K -> open");
        Keys(Ctrl, O);
        var stale = NextClick(1000);
        Check(stale is null, $"old accelerator Ctrl+O no longer fires ({stale ?? "nothing"})");

        // ---- Disabled item ----
        _open.IsEnabled = false;
        Thread.Sleep(200);
        Keys(Ctrl, K);
        var disabled = NextClick(1000);
        Check(disabled == null, $"disabled item's accelerator is inert (bar shown) -> {disabled ?? "nothing"}");
        _open.IsEnabled = true;

        // ---- Removing ----
        Check(_file.Remove(late), "Remove returns true");
        Thread.Sleep(200);
        Keys(F6);
        Check(NextClick(1000) is null, "removed item's accelerator no longer fires");
        late.Dispose();

        // ---- Text change (read back natively) ----
        _open.Text = "&Open file...";
        Check(OnMain(window, _ => _open.Text) == "&Open file...", "Text set");

        // ---- Context menu, chosen with the keyboard ----
        var ctx = new WryMenu { new WryMenuItem("Context A", id: "ctxA"), new WryMenuItem("Context B", id: "ctxB") };
        window.ShowContextMenu(ctx, 40, 40);
        Thread.Sleep(600);
        Keys(Down); Thread.Sleep(100); Keys(Enter);
        Check(NextClick() == "ctxA", "context menu item chosen -> ctxA");

        // ---- Removing the app menu ----
        Front(window);
        Thread.Sleep(300);
        DrainIpc();
        app.Menu = null;
        var h4 = Height(NextIpc("resized"));
        Check(h4 > h1 && Bar(window) == 0, $"app.Menu = null removes the bar ({h4})");
        Keys(Ctrl, K);
        Check(NextClick(1000) is null, "no accelerator without a menu");
        app.Menu = _menu;
        var h5 = Height(NextIpc("resized"));
        Check(h5 == h1 && Bar(window) != 0, $"app.Menu = menu re-attaches ({h5})");
        DrainIpc();
        Keys(Ctrl, K);
        Check(NextClick() == "open", "accelerator after re-attach");
        Check(NextIpc("key Ctrl+k", 700) == "", "a key that fired a menu item does not also reach the page");

        // Keys that are not accelerators still reach the webview
        DrainIpc();
        Keys(Ctrl, J);
        Check(NextIpc("key Ctrl+j", 2000) != "", "non-accelerator keys still reach the page");

        // ---- Per-window override ----
        var second = new WryMenu { new WrySubmenu("Second") { new WryMenuItem("Second item", "F7", id: "second") } };
        WryWindow? w2 = null;
        var created2 = new ManualResetEventSlim();
        app.CreateWindow(new WryWindowCreateOptions { Title = "Second", Html = Page, Width = 400, Height = 300, Menu = second },
            w =>
            {
                w2 = w;
                w.WindowDestroyed += (_, _) => { lock (Closed) Closed.Add(w); };
                w.IpcMessageReceived += (_, e) => Ipc.Add("w2:" + e.Message);
                created2.Set();
            });
        Check(created2.Wait(10000), "second window created");
        NextIpc("w2:loaded", 10000);
        Check(!OperatingSystem.IsWindows() || Bar(w2!) != Bar(window), "second window has its own menu bar");
        Front(w2!);
        Thread.Sleep(400);
        DrainClicks();
        Keys(F7);
        Check(NextClick() == "second", "F7 in the second window -> its own menu");
        Keys(Ctrl, K);
        Check(NextClick(1000) is null, "first window's Ctrl+K does nothing in the second window");
        w2!.Menu = null; // falls back to the app menu
        Thread.Sleep(300);
        Check(Bar(w2) == Bar(window), "Menu = null falls back to the app menu");
        Keys(Ctrl, K);
        Check(NextClick() == "open", "app menu accelerator works in the second window");
        lock (Closed) Closed.Add(w2);
        w2.Close();
        Thread.Sleep(500);
    }

    /// <summary>Test thread, last: ends the app through the predefined Quit item.</summary>
    public static void EndWithQuit(WryWindow window)
    {
        // ---- Predefined Quit: raises ExitRequested (cancellable), then exits ----
        while (ExitCodes.TryTake(out _)) { }
        DrainClicks();
        _cancelNextExit = true;
        ChooseQuit(window);
        Check(ExitCodes.TryTake(out var code1, 3000) && code1 == 0, "Quit raises ExitRequested with ExitCode 0");
        // If that Quit never arrived (e.g. keys not sent), the flag must not cancel the runner's fallback exit
        _cancelNextExit = false;
        Thread.Sleep(300);
        bool alive;
        try { alive = OnMain(window, _ => true); } catch (TimeoutException) { alive = false; }
        Check(alive, "cancelling ExitRequested keeps the app running");
        Check(NextClick(300) is null, "Quit reports no MenuItemClicked");
        ChooseQuit(window);
        Check(ExitCodes.TryTake(out var code2, 3000) && code2 == 0, "second Quit raises ExitRequested again");
        if (!RunReturned.Wait(5000))
        {
            Check(false, "uncancelled Quit ends Run()");
            window.Close();
        }
    }

    /// <summary>Main thread, after Run() returned.</summary>
    public static void AfterRun()
    {
        Check(_exitingCount == 1 && _exitingThread == MainThread && _exitingBeforeReturn,
            $"Exiting raised once, on the main thread, before Run() returned (count {_exitingCount})");
        Check(_openClicks >= 1, $"onClick constructor handler ran ({_openClicks}x)");
    }

    private static void ChooseQuit(WryWindow window)
    {
        Front(window);
        Thread.Sleep(300);
        window.ShowContextMenu(new WryMenu { WryPredefinedMenuItem.Quit() }, 40, 40);
        Thread.Sleep(600);
        Keys(Down); Thread.Sleep(100); Keys(Enter);
    }
}
