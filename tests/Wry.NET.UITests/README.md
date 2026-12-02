# Wry.NET UI tests

End-to-end tests of the native parts of Wry.NET. They start a real app and window, then drive them like a user would. A background thread sends real key presses, opens context menus and chooses items, and checks what happened. It reads the results back from the app and from the test page, which reports its size and the keys it receives.

Each check prints `PASS` or `FAIL`, and the run ends with `ALL PASSED` or a failure count. The exit code is 0 only if every check passed.

They cover native menus: the menu bar, and accelerators, both with the webview focused and with the bar hidden. They also cover check and disabled items, menus changed from a background thread, context menus, per-window menus, and the predefined Quit item with `ExitRequested` and `Exiting`.

They also cover window lifetime. Each window must keep working while more windows are created. `WindowDestroyed` must fire once for every way a window closes: `Close()` from any thread, or the title-bar close button. It must not fire for a close that `CloseRequested` cancels. A closed window must leave `app.Windows`, and after that, using it must do nothing. `Dispatch` on a closed window must still run its action, and `Dispatch` after `Run()` has returned must be dropped without an error.

## Not part of `dotnet test`

This is a console app, not a test-framework project. `WryApp.Run()` must own the process's main thread, and test frameworks run tests on worker threads. The tests also take over the keyboard, which `dotnet test` must never do. CI does not run them. Run them by hand before a release, and after changing native code.

## Running

The tests need a desktop session and take about 45 seconds. **Don't touch the keyboard or mouse while they run.** A test window must stay in front: on Windows, keys are only sent while it is, and a check fails if it isn't.

**Windows**

```
dotnet run --project tests/Wry.NET.UITests
```

**Linux** (X11, XWayland, or WSLg)

```
bash tests/Wry.NET.UITests/run-linux.sh
```

The script needs `xdotool` to send key presses. It forces `GDK_BACKEND=x11`, so the window can receive them. Under WSL, with the repo on a Windows drive, it builds from a copy in `~/.cache/wry-net-uitests`.

**macOS** is not supported yet: there is no key-sending code for it.

## Notes

- The checks use short waits for menus and focus to settle. A slow or busy machine can cause a false failure, so rerun before investigating.
- On Linux, removing a menu prints harmless `Gtk-WARNING ... no accelerator installed` lines (from muda).
- A final `request exit failed: Tried to wake up a closed EventLoop` line is expected. The test thread asks the app to exit as a fallback after it has already ended.
