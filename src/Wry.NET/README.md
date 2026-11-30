# Wry.NET

Managed .NET 10 wrapper for the **wry-native** C API: cross-platform webview windows using [wry](https://github.com/tauri-apps/wry) (WebView2 on Windows, WebKit on macOS/Linux) and [tao](https://github.com/tauri-apps/tao) (windowing).

## Main types

- **`WryApp`** — App lifecycle: create windows, then `Run()` to enter the event loop. Fires `ExitRequested` when all windows close or on `Exit()` (cancellable), and `Exiting` once when the event loop ends however it ends.
- **`WryWindow`** — Configure (title, size, URL, etc.) before run; after run, use properties, methods, events, and `Dispatch()` for cross-thread calls.
- **`WryMenu`**, **`WrySubmenu`**, **`WryMenuItem`**, **`WryCheckMenuItem`**, **`WryIconMenuItem`**, **`WryPredefinedMenuItem`** — Native menus: set `WryApp.Menu` (all windows; the app menu bar on macOS) or `WryWindow.Menu` (one window, Windows/Linux), or show one with `WryWindow.ShowContextMenu`. Clicks raise `Clicked` on the item and `WryApp.MenuItemClicked`.

## Getting started

See the [root README](https://github.com/samartzidis/Wry.NET#readme) for setup, Quick Start, and samples.

## Requirements

- .NET 10+
- **Windows:** the Microsoft Edge WebView2 Runtime (pre-installed on Windows 11 and up-to-date Windows 10; often missing on Windows Server, LTSC/IoT and stripped-down images). If it is missing, `WryApp.CreateWindow` throws `WebView2NotFoundException`, whose message links to the installer (`WebView2NotFoundException.DownloadUrl`). Catch it to show your own message.
- **macOS:** WebKit (built-in)
- **Linux (x64):** WebKitGTK 4.1 (`libwebkit2gtk-4.1-0` on Debian and Ubuntu) and glibc 2.34 or later (Ubuntu 22.04, Debian 12 or newer)
- Native libraries are included for `win-x64`, `linux-x64`, `osx-x64` and `osx-arm64`. macOS is not yet tested.

## Native handles

For platform-specific needs beyond what Wry.NET wraps, `WryWindow` exposes native handles. On Windows: `Hwnd`, `HInstance` and the raw WebView2 COM pointers (`WebView2WebView`, `WebView2Controller`, `WebView2Environment`); with Microsoft's WebView2 SDK, `CoreWebView2.CreateFromComICoreWebView2(window.WebView2WebView)` gives the full `CoreWebView2` API. On Linux: `GtkWindow` and `GtkBox` (the layout box that holds the webview). All of them are borrowed (never `Release`/unref them) and main-thread only; see the property docs for details.

## API coverage

For the mapping from wry’s Rust API to the native C API wrapped here, see [wry-native api-coverage.md](https://github.com/samartzidis/Wry.NET/blob/main/src/wry-native/api-coverage.md).
