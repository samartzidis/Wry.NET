# Wry.NET

Managed .NET 10 wrapper for the **wry-native** C API: cross-platform webview windows using [wry](https://github.com/tauri-apps/wry) (WebView2 on Windows, WebKit on macOS/Linux) and [tao](https://github.com/tauri-apps/tao) (windowing).

## Main types

- **`WryApp`** — App lifecycle: create windows, then `Run()` to enter the event loop. Fires `ExitRequested` when all windows close.
- **`WryWindow`** — Configure (title, size, URL, etc.) before run; after run, use properties, methods, events, and `Dispatch()` for cross-thread calls.

## Getting started

See the [root README](https://github.com/samartzidis/Wry.NET#readme) for setup, Quick Start, and samples.

## Requirements

- .NET 10+
- **Windows:** the Microsoft Edge WebView2 Runtime (pre-installed on Windows 11 and up-to-date Windows 10; often missing on Windows Server, LTSC/IoT and stripped-down images). If it is missing, `WryApp.CreateWindow` throws `WebView2NotFoundException`, whose message links to the installer (`WebView2NotFoundException.DownloadUrl`). Catch it to show your own message.
- **macOS:** WebKit (built-in)
- **Linux:** WebKitGTK (`libgtk-3-dev`, `libwebkit2gtk-4.1-dev`)

## Native handles

For platform-specific needs beyond what Wry.NET wraps, `WryWindow` exposes native handles. On Windows: `Hwnd`, `HInstance` and the raw WebView2 COM pointers (`WebView2WebView`, `WebView2Controller`, `WebView2Environment`); with Microsoft's WebView2 SDK, `CoreWebView2.CreateFromComICoreWebView2(window.WebView2WebView)` gives the full `CoreWebView2` API. On Linux: `GtkWindow` and `GtkBox` (the layout box that holds the webview). All of them are borrowed (never `Release`/unref them) and main-thread only; see the property docs for details.

## API coverage

For the mapping from wry’s Rust API to the native C API wrapped here, see [wry-native api-coverage.md](https://github.com/samartzidis/Wry.NET/blob/main/src/wry-native/api-coverage.md).
