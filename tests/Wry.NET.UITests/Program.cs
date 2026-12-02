using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Wry.NET;

namespace Wry.NET.UITests;

/// <summary>
/// Runs the UI tests: one real app and window, driven from a background thread with real key
/// presses while <see cref="WryApp.Run"/> runs on the main thread. Prints PASS/FAIL per check and
/// exits with 0 only if every check passed. See README.md.
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main()
    {
        using var app = new WryApp();
        app.MenuItemClicked += (_, e) => Harness.Clicks.Add(e.Id);

        MenuTests.BeforeRun(app);

        WryWindow? window = null;
        var created = new ManualResetEventSlim();
        app.CreateWindow(new WryWindowCreateOptions { Title = Harness.WindowTitle, Html = Harness.Page, Width = 700, Height = 500 },
            w => { window = w; w.IpcMessageReceived += (_, e) => Harness.Ipc.Add(e.Message); created.Set(); },
            err => { Console.WriteLine("create error: " + err); created.Set(); });

        var worker = new Thread(() =>
        {
            try
            {
                if (!created.Wait(15000) || window is null)
                {
                    Harness.Check(false, "window created");
                    return;
                }
                MenuTests.WhileRunning(app, window);
                WindowTests.WhileRunning(app, window);
                MenuTests.EndWithQuit(window);
            }
            catch (Exception e) { Harness.Check(false, "exception: " + e); }
            // Ends the app if the tests did not (a no-op, with a native log line, once it has ended)
            finally { app.Exit(Harness.Failures == 0 ? 0 : 1); }
        }) { IsBackground = true };
        worker.Start();

        app.Run();
        Harness.RunReturned.Set();
        if (!worker.Join(10000)) Harness.Check(false, "test thread finished");

        MenuTests.AfterRun();
        if (window is not null) WindowTests.AfterRun(window);
        Console.WriteLine(Harness.Failures == 0 ? "ALL PASSED" : $"{Harness.Failures} FAILURE(S)");
        return Harness.Failures == 0 ? 0 : 1;
    }
}

/// <summary>Shared helpers: checks, real key presses, focus, main-thread calls, page messages.</summary>
internal static partial class Harness
{
    public const string WindowTitle = "WryUITests";

    /// <summary>Test page: reports its size and the keys it receives over IPC.</summary>
    public const string Page = """
        <html><body style="margin:0">Wry.NET UI tests
        <script>
          const send = m => window.ipc.postMessage(m);
          addEventListener('load', () => send(`loaded ${innerWidth}x${innerHeight}`));
          addEventListener('resize', () => send(`resized ${innerWidth}x${innerHeight}`));
          addEventListener('keydown', e => send(`key ${e.ctrlKey ? 'Ctrl+' : ''}${e.key}`));
        </script></body></html>
        """;

    /// <summary>Ids of clicked menu items, from <see cref="WryApp.MenuItemClicked"/>.</summary>
    public static readonly BlockingCollection<string> Clicks = new();
    /// <summary>IPC messages from the test pages.</summary>
    public static readonly BlockingCollection<string> Ipc = new();
    /// <summary>Set by the runner once <see cref="WryApp.Run"/> has returned.</summary>
    public static readonly ManualResetEventSlim RunReturned = new();
    /// <summary>Windows the tests closed; never focused or dispatched to again.</summary>
    public static readonly HashSet<WryWindow> Closed = [];

    private static int _failures;
    public static int Failures => Volatile.Read(ref _failures);

    public static void Check(bool ok, string what)
    {
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {what}");
        if (!ok) Interlocked.Increment(ref _failures);
    }

    // Virtual-key codes used by the tests, with their xdotool names for Linux
    public const byte Ctrl = 0x11, Shift = 0x10, Down = 0x28, Enter = 0x0D, F6 = 0x75, F7 = 0x76;
    public const byte J = 0x4A, K = 0x4B, O = 0x4F, W = 0x57;
    private static readonly Dictionary<byte, string> XKeys = new()
    {
        [Ctrl] = "ctrl", [Shift] = "shift", [O] = "o", [W] = "w", [K] = "k", [J] = "j",
        [F6] = "F6", [F7] = "F7", [Down] = "Down", [Enter] = "Return",
    };

    /// <summary>Press the keys together, then release them (real OS input).</summary>
    public static void Keys(params byte[] vks)
    {
        if (OperatingSystem.IsWindows())
        {
            // Never type into another app: only send keys while one of our windows is in front
            GetWindowThreadProcessId(GetForegroundWindow(), out var pid);
            if (pid != (uint)Environment.ProcessId)
            {
                Check(false, "a test window is in front (keys not sent)");
                return;
            }
            foreach (var vk in vks) keybd_event(vk, 0, 0, 0);
            foreach (var vk in vks.Reverse()) keybd_event(vk, 0, KEYEVENTF_KEYUP, 0);
        }
        else
        {
            // xdotool types into the focused X window, which Front() made ours
            Exec("xdotool", "key " + string.Join('+', vks.Select(v => XKeys[v])));
        }
    }

    /// <summary>Bring the window to the front and give it keyboard focus.</summary>
    public static void Front(WryWindow w)
    {
        if (OperatingSystem.IsWindows())
        {
            OnMain(w, x => SetForegroundWindow(x.Hwnd));
            return;
        }
        var title = OnMain(w, x => x.Title);
        var ids = Exec("xdotool", $"search --onlyvisible --pid {Environment.ProcessId} --name \"^{title}$\"")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries);
        foreach (var id in ids) Exec("xdotool", $"windowraise {id} windowfocus --sync {id}");
        Thread.Sleep(300);
    }

    /// <summary>Windows: the window's HMENU (0 = no menu bar). Linux: 1 if a menu bar is shown, else 0.</summary>
    public static nint Bar(WryWindow w) =>
        OnMain(w, x => OperatingSystem.IsWindows() ? GetMenu(x.Hwnd) : (x.IsMenuVisible ? 1 : 0));

    /// <summary>Run <paramref name="f"/> on the main thread and wait for its result (5 s timeout).</summary>
    public static T OnMain<T>(WryWindow w, Func<WryWindow, T> f)
    {
        var tcs = new TaskCompletionSource<T>();
        w.Dispatch(x => { try { tcs.SetResult(f(x)); } catch (Exception e) { tcs.SetException(e); } });
        return tcs.Task.Wait(5000) ? tcs.Task.Result : throw new TimeoutException();
    }

    public static string? NextClick(int ms = 3000) => Clicks.TryTake(out var id, ms) ? id : null;
    public static void DrainClicks() { while (Clicks.TryTake(out _)) { } }
    public static void DrainIpc() { while (Ipc.TryTake(out _)) { } }

    /// <summary>The next IPC message starting with <paramref name="prefix"/>, or "" on timeout.</summary>
    public static string NextIpc(string prefix, int ms = 5000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < deadline)
            if (Ipc.TryTake(out var m, 200) && m.StartsWith(prefix)) return m;
        return "";
    }

    /// <summary>Page height from a "loaded WxH" / "resized WxH" message, or -1.</summary>
    public static int Height(string sizeMsg) => sizeMsg == "" ? -1 : int.Parse(sizeMsg.Split(' ')[1].Split('x')[1]);

    private static string Exec(string file, string args)
    {
        using var p = Process.Start(new ProcessStartInfo(file, args) { RedirectStandardOutput = true })!;
        var output = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return output.Trim();
    }

    private const uint KEYEVENTF_KEYUP = 2;

    [LibraryImport("user32.dll")]
    private static partial void keybd_event(byte vk, byte scan, uint flags, nint extra);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint hwnd);

    [LibraryImport("user32.dll")]
    private static partial nint GetMenu(nint hwnd);

    [LibraryImport("user32.dll")]
    private static partial nint GetForegroundWindow();

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint hwnd, out uint pid);
}
