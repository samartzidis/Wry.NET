<p align="center">
  <img src="docs/app.png" alt="Wry.NET" width="128" />
</p>

<p align="center">
  <a href="https://github.com/samartzidis/Wry.NET/actions/workflows/build.yml"><img src="https://github.com/samartzidis/Wry.NET/actions/workflows/build.yml/badge.svg" alt="Build, Test &amp; Release" /></a>
</p>

---

**Wry.NET** is a lightweight, managed .NET wrapper around [wry](https://github.com/tauri-apps/wry), the Rust native library of [Tauri](https://tauri.app) that provides cross-platform webview windows. It then goes further by offering syntactic-sugar improvements via **Wry.NET.Bridge**. A typed RPC bridge that auto-generates comprehensive and developer-friendly TypeScript bindings for C#.

You can build desktop applications for Windows, macOS and Linux in .NET, with your favourite web technology for the UI.

Wry.NET draws inspiration from cross-platform desktop application frameworks such as [Tauri](https://tauri.app) and [Wails](https://wails.io) but differentiates itself from them by focusing on .NET and by remaining a small, unopinionated library rather than an application framework. In that respect it is closer to [Photino.NET](https://github.com/tryphotino/photino.NET) than to Wails or Tauri. However, it goes beyond Photino.NET by offering automatic .NET-to-TypeScript/JavaScript bindings and by building on the battle-tested wry library maintained and used by the Tauri project.

Its portability comes from wry and from .NET. Your .NET code is the same on every platform and there is nothing to cross-compile: the `Wry.NET` NuGet package already contains the native library for each [supported platform](#supported-platforms). Because apps use the webview built into the operating system instead of bundling a browser, they stay small.

## Features

- **Cross-platform webview** — WebView2 (Windows), WebKit (macOS), WebKitGTK (Linux)
- **Typed RPC** — call .NET methods from TypeScript with compile-time type safety
- **Auto-generated bindings** — services, models, enums, and events are generated as `.ts` files on build
- **Async/Await** — `Task<T>` / `ValueTask<T>` unwrap to `Promise<T>` in TypeScript
- **Cancellation** — cancel long-running .NET calls from JavaScript with `CancellationToken` auto-injection
- **Call context** — declare `CallContext` to receive the calling window in service methods (multi-window, parenting)
- **Events** — push typed events from .NET to JavaScript via `bridge.Emit()`
- **.NET → JS calls** — await typed calls into the frontend through a `[BridgeFrontend]` interface
- **Clean shutdown** — disposing the bridge cancels calls in flight and disposes your services
- **Single-file publishing** — embed frontend assets into the executable and serve via custom URI scheme
- **Cookie management** — get, set, and delete cookies via `WryWindow` (maps to `System.Net.Cookie`)
- **Native menus** — menu bars, context menus and keyboard shortcuts, using the OS's own menus
- **Zero-config build** — MSBuild `.targets` auto-imported via NuGet; `dotnet build` does everything
- **Framework agnostic** — works with React, Vue, Svelte, Angular, or plain TypeScript

## Repository Structure


|Project|What it does|
|:---|:---|
|**wry-native**|Rust cdylib exposing a C API for wry (webview) \+ tao (windowing). Consumed by Wry.NET via P/Invoke. For a detailed mapping of the wry 0.58 API to the wry-native C API, see [src/wry-native/api-coverage.md](src/wry-native/api-coverage.md).|
|[**Wry.NET**](src/Wry.NET/README.md)|Managed .NET 10 wrapper: P/Invoke bindings, events, and window lifecycle. NuGet: `Wry.NET`.|
|[**Wry.NET.Bridge**](src/Wry.NET.Bridge/README.md)|Typed RPC bridge: C# services callable from TypeScript with auto-generated bindings. NuGet: `Wry.NET.Bridge`. Depends on Wry.NET.|
|**Wry.NET.Bridge.Generator**|CLI that generates TypeScript from `[BridgeService]` assemblies. Used at build time by Wry.NET.Bridge.|

## Quick Start

This walkthrough uses **Vite \+ React \+ TypeScript**. Other frameworks (Vue, Svelte, Angular, plain TS) work too — just adjust the scaffold command.

### 1\. Create a new project

```shell
dotnet new console --use-program-main -n MyWryApp
cd MyWryApp
```

### 2\. Install the NuGet packages

```shell
dotnet add package Wry.NET
dotnet add package Wry.NET.Bridge
```

### 3\. Scaffold a Vite \+ React \+ TypeScript frontend

From your .NET project root (where the `.csproj` lives):

```shell
npx create-vite@latest frontend --template react-ts
```

At the question "Install with npm and start now?" choose No.

```shell
cd frontend
npm install
cd ..
```

### 4\. Configure Vite

Edit `frontend/vite.config.ts` so Vite outputs to `wwwroot/` and uses relative paths (required for the `app://` custom scheme):

```typescript
import { defineConfig } from "vite";
import react from "@vitejs/plugin-react";

export default defineConfig({
  plugins: [react()],
  base: "./",
  build: {
    outDir: "../wwwroot",
    emptyOutDir: true,
  },
});
```

### 5\. Replace `Program.cs`

```csharp
using System.Reflection;
using Wry.NET.Bridge;
using Wry.NET;

namespace MyWryApp;

class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        using var app = new WryApp();

        using var bridge = new WryBridge(app);
        bridge.RegisterService(new GreetService());

        var devUrl = args.FirstOrDefault(a => a.StartsWith("--dev-url="))?.Split('=', 2)[1];

        var options = new WryWindowCreateOptions
        {
            Title = "My Wry App",
            Width = 1024,
            Height = 768,
        };
        options.SetFrontend(devUrl: devUrl, assembly: Assembly.GetExecutingAssembly());
        options.AddBridge(bridge);

        app.CreateWindow(options: options, onCreated: window =>
        {
            window.Center();
        });

        app.Run();
    }
}

[BridgeService]
public class GreetService
{
    public string Greet(string name) => $"Hello, {name}!";
}
```

> **Important:** The `[STAThread]` attribute is required on Windows. Without it, the WebView2 control will fail to initialize.

### 6\. Call from TypeScript

Replace the contents of `frontend/src/App.tsx`:

```typescript
import { useState } from "react";
import { GreetService } from "./bindings";

function App() {
  const [message, setMessage] = useState("");

  const handleGreet = async () => {
    const result = await GreetService.Greet("World");
    setMessage(result);
  };

  return (
    <div>
      <h1>Wry.NET + React</h1>
      <button onClick={handleGreet}>Greet</button>
      {message && <p>{message}</p>}
    </div>
  );
}

export default App;
```

### 7\. Build and run

```shell
dotnet build
dotnet run
```

`dotnet build` compiles the .NET project, generates TypeScript bindings in `frontend/src/bindings/`, builds the Vite frontend, and copies the output to the build directory. Click the **Greet** button to see the response from .NET.

## Publishing

### Single executable

A single executable is built for one platform, so publish once per platform, passing its runtime identifier (`win-x64`, `linux-x64`, `osx-x64` or `osx-arm64`):

```shell
dotnet build
dotnet publish -c Release -r win-x64 --no-self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:WryBridgeEmbedFrontend=true
```

The first `dotnet build` generates TypeScript bindings and builds the frontend (output goes to `wwwroot/` by default). Then `dotnet publish`:

- `IncludeNativeLibrariesForSelfExtract=true` puts the native Wry.NET library inside the executable. Without it, the library is left next to the executable as a separate file. .NET extracts it to a temporary folder when the app first runs.
- `WryBridgeEmbedFrontend=true` embeds all files from `wwwroot/` as .NET resources in the executable.
- `--no-self-contained` leaves the .NET runtime out, so the user's machine needs .NET 10 installed. Leave the option out to include the runtime, at the cost of a much larger file.

At runtime, `SetFrontend` detects the embedded assets and serves them via a custom `app://` scheme, without extracting them to disk. If no embedded assets are found (e.g. during normal development), it falls back to loading from `wwwroot/index.html` on disk.

> **Note:** `WryBridgeEmbedFrontend` can also be used without `PublishSingleFile`. This produces a multi-file output where frontend assets are baked into the assembly rather than loose on disk.

### One build for every platform

Publishing without `-r` produces a folder instead of a single file, but that folder contains the native library for every supported platform. Run it on any of them that has .NET 10 installed:

```shell
dotnet publish -c Release -p:WryBridgeEmbedFrontend=true
dotnet MyWryApp.dll
```

## Live UI Development

For hot-reload during frontend development, pass a dev server URL via `SetFrontend`:

```csharp
var devUrl = args.FirstOrDefault(a => a.StartsWith("--dev-url="))?.Split('=', 2)[1];

options.SetFrontend(devUrl: devUrl, assembly: Assembly.GetExecutingAssembly());
```

Then run the Vite dev server and the .NET app side by side:

```shell
# Terminal 1 — frontend with Vite HMR (watch for frontend changes)
cd frontend && npm run dev

# Terminal 2 — .NET app (run once)
dotnet run -- --dev-url=http://localhost:5173

# Terminal 2 — .NET app (watch for backend changes)
dotnet watch -- --dev-url=http://localhost:5173
```

Changes to React/Vue/Svelte components appear instantly in the window. The bridge RPC still works since the IPC shim is injected regardless of the loaded URL.

## Window Icon

Set the window icon at creation time or change it at runtime. Supports PNG, ICO, JPEG, BMP, and GIF - decoded natively, no image libraries needed on the .NET side:

```csharp
// At creation time
var options = new WryWindowCreateOptions { IconPath = "icon.png" };

// At runtime
window.SetIconFromFile("icon.png");
```

Platform support: **Windows** (title bar \+ taskbar) and **Linux** (title bar). macOS uses the `.app` bundle icon.

## Menus

Build a menu from submenus and items, then set it as the application menu. Clicks are raised on the main thread:

```csharp
var menu = new WryMenu
{
    new WrySubmenu("&File")
    {
        new WryMenuItem("&Open…", "CmdOrCtrl+O", onClick: () => Console.WriteLine("Open")),
        new WryCheckMenuItem("&Word wrap", isChecked: true),
        WryPredefinedMenuItem.Separator(),
        new WryMenuItem("E&xit", onClick: () => app.Exit()),
    },
    new WrySubmenu("&Edit")
    {
        WryPredefinedMenuItem.Cut(), WryPredefinedMenuItem.Copy(), WryPredefinedMenuItem.Paste(),
    },
};
app.Menu = menu;                                                     // before or after Run()
app.MenuItemClicked += (_, e) => Console.WriteLine($"Clicked {e.Id}");
window.ShowContextMenu(contextMenu, x, y);                           // e.g. from a page's contextmenu event
```

On Windows and Linux, `app.Menu` is the menu bar of every window, and `WryWindow.Menu` (or `WryWindowCreateOptions.Menu`) gives a window its own. On macOS there is one menu bar for the whole app: `app.Menu`, whose first submenu becomes the application menu. macOS routes Cmd+C / Cmd+V through the menu bar, so include an Edit submenu with the predefined clipboard items. Shortcuts use `CmdOrCtrl` for Cmd on macOS and Ctrl elsewhere. Predefined items are implemented by the OS and vary by platform; on Linux only the edit items, Quit and About work. The predefined Quit raises `ExitRequested` like `app.Exit()` on Windows and Linux; on macOS it is the system Quit, which cannot be cancelled and ends the process right after `app.Exiting`, so `Run()` does not return there. Put cleanup that must always run in `app.Exiting`.

The predefined window items (Minimize, Maximize, Fullscreen, Hide, CloseWindow) do nothing on Linux, and Fullscreen works only on macOS. Where they don't work, use your own items that call the window directly. This also lets you choose the behaviour, such as whether Maximize toggles:

```csharp
new WrySubmenu("&Window")
{
    new WryMenuItem("Mi&nimize", "CmdOrCtrl+M", onClick: () => window.Minimized = true),
    new WryMenuItem("&Maximize", onClick: () => window.Maximized = !window.Maximized),
    new WryMenuItem("&Full screen", "F11", onClick: () => window.Fullscreen = !window.Fullscreen),
    new WryMenuItem("&Close window", onClick: () => window.Close()),
}
```

## Configuration

Set these MSBuild properties in your `.csproj`:


|Property|Default|Description|
|:---|:---|:---|
|`WryBridgeOutputDir`|`frontend\src\bindings`|Where `runtime.ts` and generated bindings go|
|`WryBridgeSkipTypescriptRuntimeCopy`|`false`|Skip copying `runtime.ts` (otherwise it is copied again whenever the package's copy changes)|
|`WryBridgeSkipBindingGeneration`|`false`|Skip binding generation|
|`WryBridgeGeneratorCommand`|`dotnet "<package>/tools/net10.0/Wry.NET.Bridge.Generator.dll"`|Command that runs the generator; set it to run the generator from source|
|`WryBridgeSkipFrontendBuild`|`false`|Skip `npm install` / `npm run build`|
|`WryBridgePackageManager`|`npm`|Package manager command (`npm`, `pnpm`, `yarn`, etc.)|
|`WryBridgeFrontendProjectDir`|`frontend`|Frontend project directory (must contain `package.json`)|
|`WryBridgeEmbedFrontend`|`false`|Embed frontend assets for single-file publish|
|`WryBridgeFrontendDir`|`wwwroot`|Directory containing built frontend assets|

## Building from Source

```shell
# Build everything (library + generator + sample app + frontend)
dotnet build samples/BridgeApp/BridgeApp.csproj

# Build just the native library
cd src/wry-native && cargo build --release

# Run tests
dotnet test tests/Wry.NET.Bridge.Generator.Tests/Wry.NET.Bridge.Generator.Tests.csproj

# Pack NuGet packages
dotnet pack src/Wry.NET/Wry.NET.csproj -c Release -o nupkg
dotnet pack src/Wry.NET.Bridge/Wry.NET.Bridge.csproj -c Release -o nupkg
```

To build the native library on Linux you also need the GTK and WebKitGTK development packages: `libgtk-3-dev` and `libwebkit2gtk-4.1-dev` on Debian and Ubuntu.

## Requirements

- .NET 10\+
- Rust toolchain (only for building the native library from source)
- A TypeScript frontend (any framework)

### Supported Platforms

The `Wry.NET` package contains the native library for these platforms:

|Platform|Runtime identifier|WebView engine|Needed on the user's machine|
|:---|:---|:---|:---|
|Windows 10\+ (x64)|`win-x64`|WebView2|The WebView2 Runtime: pre-installed on Windows 11 and up-to-date Windows 10, often missing on Windows Server and LTSC. If it is missing, `CreateWindow` throws `WebView2NotFoundException`.|
|macOS (Intel)|`osx-x64`|WebKit|Nothing, it is built in|
|macOS (Apple Silicon)|`osx-arm64`|WebKit|Nothing, it is built in|
|Linux (x64)|`linux-x64`|WebKitGTK 4.1|WebKitGTK 4.1 (`libwebkit2gtk-4.1-0` on Debian and Ubuntu) and glibc 2.34 or later: Ubuntu 22.04, Debian 12, Fedora 35, RHEL 9 or newer|



## License

MIT