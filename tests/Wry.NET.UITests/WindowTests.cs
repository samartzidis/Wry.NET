using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Wry.NET;
using static Wry.NET.UITests.Harness;

namespace Wry.NET.UITests;

/// <summary>
/// Window lifetime: windows keep working while more are created, WindowDestroyed fires once, on
/// the main thread, however a window closes (Close() from any thread, the title-bar close button;
/// not a cancelled close), a closed window leaves app.Windows, and a closed window's members and
/// Dispatch are harmless afterwards.
/// </summary>
internal static partial class WindowTests
{
    /// <summary>What one test window has seen.</summary>
    private sealed class Probe(string title)
    {
        public readonly string Title = title;
        public WryWindow Window = null!;
        public int Destroyed, AppDestroyed, CloseRequests;
        /// <summary>Set if app.Windows still listed the window during its WindowDestroyed.</summary>
        public volatile bool ListedWhenDestroyed;
        /// <summary>Set if an event came off the main thread, or with args naming another window.</summary>
        public volatile bool BadEvent;
        public volatile bool CancelClose;
        public readonly ManualResetEventSlim Gone = new();
    }

    private static readonly ConcurrentDictionary<WryWindow, Probe> Probes = new();
    private static int _mainThread;

    /// <summary>Test thread, while Run() runs. Leaves only <paramref name="main"/> open.</summary>
    public static void WhileRunning(WryApp app, WryWindow main)
    {
        _mainThread = OnMain(main, _ => Environment.CurrentManagedThreadId);
        Check(app.Windows.SequenceEqual([main]), $"app.Windows lists only the open window ({app.Windows.Count}; the menu tests closed one)");
        app.WindowDestroyed += (_, e) =>
        {
            if (e.Window is not { } w || !Probes.TryGetValue(w, out var p)) return;
            Interlocked.Increment(ref p.AppDestroyed);
            if (e.WindowId != w.Id || Environment.CurrentManagedThreadId != _mainThread) p.BadEvent = true;
        };

        // ---- Many windows: each one still reaches its own native window ----
        // The native side keeps its windows in a map that grows when the 4th and 8th are added (the
        // main window is the 1st). Before the fix that moved the earlier ones in memory, and their
        // C# pointers then read freed memory: wrong values, or a crash.
        var probes = new List<Probe>();
        for (var i = 1; i <= 7; i++)
        {
            var p = Create(app, $"WT {i}");
            if (p is null) { Check(false, $"window WT {i} created"); return; }
            probes.Add(p);
        }
        var titles = OnMain(main, _ => probes.Select(p => p.Window.Title).Prepend(main.Title).ToArray());
        var expected = probes.Select(p => p.Title).Prepend(WindowTitle).ToArray();
        Check(titles.SequenceEqual(expected),
            $"every window reads its own title after 7 more were created ({string.Join(", ", titles)})");
        Check(app.Windows.SequenceEqual(probes.Select(p => p.Window).Prepend(main)), "app.Windows lists them in creation order");

        // ---- Every way to close raises WindowDestroyed once, on the main thread ----
        var (fromWorker, fromMain, fromOwnDispatch, closeButton, cancelled) =
            (probes[0], probes[1], probes[2], probes[3], probes[4]);

        fromWorker.Window.Close();
        ExpectDestroyed(fromWorker, "Close() from a background thread");
        Check(fromWorker.CloseRequests == 0, "Close() does not raise CloseRequested");

        OnMain(main, _ => { fromMain.Window.Close(); return 0; });
        ExpectDestroyed(fromMain, "Close() on the main thread");

        OnMain(fromOwnDispatch.Window, w => { w.Close(); return 0; });
        ExpectDestroyed(fromOwnDispatch, "Close() in the window's own Dispatch");

        PressCloseButton(main, closeButton.Window);
        ExpectDestroyed(closeButton, "title-bar close button");
        Check(closeButton.CloseRequests == 1, "the close button raises CloseRequested");

        cancelled.CancelClose = true;
        PressCloseButton(main, cancelled.Window);
        Thread.Sleep(1000);
        Check(cancelled.CloseRequests == 1 && cancelled.Destroyed == 0 && cancelled.AppDestroyed == 0
              && OnMain(cancelled.Window, w => w.Title) == cancelled.Title,
            "a close cancelled in CloseRequested keeps the window (no WindowDestroyed)");
        cancelled.Window.Close();
        ExpectDestroyed(cancelled, "Close() while CloseRequested cancels (Close cannot be cancelled)");

        Check(!probes.Take(5).Any(p => p.ListedWhenDestroyed || app.Windows.Contains(p.Window)),
            "a closed window is off app.Windows (already during its WindowDestroyed)");

        // ---- A closed window is harmless ----
        var (title, size) = OnMain(main, _ => (fromWorker.Window.Title, fromWorker.Window.Size));
        Check(string.IsNullOrEmpty(title) && size == (0, 0), $"a closed window's members return defaults (\"{title}\", {size})");
        // Before the fix the native side dropped it: the action never ran (and leaked its handle)
        string? dispatched;
        try { dispatched = OnMain(fromWorker.Window, w => w.Title ?? ""); }
        catch (TimeoutException) { dispatched = null; }
        Check(dispatched == "", "Dispatch on a closed window still runs the action, on an inert window");
        // Before the fix this re-attached the menu to the closed windows too, through freed memory
        var menu = app.Menu;
        app.Menu = null;
        Thread.Sleep(300);
        app.Menu = menu;
        Thread.Sleep(300);
        Check(Bar(main) != 0 && Bar(probes[5].Window) != 0, "changing the app menu after windows closed");

        // ---- Close the rest; the main window keeps the app running ----
        foreach (var p in probes.Skip(5))
        {
            p.Window.Close();
            ExpectDestroyed(p, $"Close() of {p.Title}");
        }
        Thread.Sleep(500);
        Check(probes.All(p => p.Destroyed == 1 && p.AppDestroyed == 1 && !p.BadEvent),
            "no window raised WindowDestroyed twice (checked again later)");
        Check(OnMain(main, w => w.Title) == WindowTitle && app.Windows.SequenceEqual([main]), "the main window is still open, and the only one listed");
    }

    /// <summary>Main thread, after Run() returned.</summary>
    public static void AfterRun(WryWindow main)
    {
        var ran = false;
        try
        {
            main.Dispatch(_ => ran = true);
            Thread.Sleep(200);
            Check(!ran, "Dispatch after Run() returned is dropped (no error)");
        }
        catch (Exception e) { Check(false, "Dispatch after Run() returned: " + e.Message); }
    }

    /// <summary>Create a window and wait for it, or null after 15 s.</summary>
    private static Probe? Create(WryApp app, string title)
    {
        var p = new Probe(title);
        var created = new ManualResetEventSlim();
        app.CreateWindow(new WryWindowCreateOptions { Title = title, Html = $"<html><body>{title}</body></html>", Width = 320, Height = 220 },
            w =>
            {
                p.Window = w;
                Probes[w] = p;
                w.WindowDestroyed += (_, _) =>
                {
                    if (app.Windows.Contains(w)) p.ListedWhenDestroyed = true;
                    Interlocked.Increment(ref p.Destroyed);
                    if (Environment.CurrentManagedThreadId != _mainThread) p.BadEvent = true;
                    p.Gone.Set();
                };
                w.CloseRequested += (_, e) =>
                {
                    Interlocked.Increment(ref p.CloseRequests);
                    e.Cancel = p.CancelClose;
                };
                created.Set();
            },
            err => { Console.WriteLine($"create error ({title}): {err}"); });
        return created.Wait(15000) ? p : null;
    }

    private static void ExpectDestroyed(Probe p, string how)
    {
        p.Gone.Wait(3000);
        Thread.Sleep(300); // time for a duplicate, e.g. from the platform's own Destroyed event
        Check(p.Destroyed == 1 && p.AppDestroyed == 1 && !p.BadEvent,
            $"{how}: WindowDestroyed raised once on the main thread (window {p.Destroyed}, app {p.AppDestroyed})");
    }

    /// <summary>What the title-bar close button does: Windows WM_CLOSE, GTK a delete event.</summary>
    private static void PressCloseButton(WryWindow main, WryWindow w)
    {
        if (OperatingSystem.IsWindows())
            PostMessageW(OnMain(main, _ => w.Hwnd), WM_CLOSE, 0, 0);
        else
            OnMain(main, _ => { gtk_window_close(w.GtkWindow); return 0; });
    }

    private const uint WM_CLOSE = 0x0010;

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessageW(nint hwnd, uint msg, nint wParam, nint lParam);

    /// <summary>Asks the window to close as its close button would (delete event, asynchronously).</summary>
    [LibraryImport("libgtk-3.so.0")]
    private static partial void gtk_window_close(nint window);
}
