# Wry.NET.Bridge

A typed RPC bridge with auto-generated TypeScript bindings for [Wry.NET](https://github.com/samartzidis/Wry.NET)-based webview desktop applications.

Mark your C# services with `[BridgeService]`, run `dotnet build`, and get fully typed TypeScript functions with IntelliSense — no manual binding code, no code generators to run separately.

For full documentation, source code, and samples, see the [GitHub repository](https://github.com/samartzidis/Wry.NET).

## Binding Capabilities

| Capability | Description |
|---|---|
| Typed RPC | C# service methods marked with `[BridgeService]` are auto-generated as fully typed TypeScript functions. Call .NET methods from the frontend with full IntelliSense and compile-time type checking. |
| Async/Await | `Task<T>` and `ValueTask<T>` return types are unwrapped to `Promise<T>` in TypeScript. Synchronous methods become regular async calls. |
| Cancellation | Long-running .NET calls can be cancelled from JavaScript. `CancellationToken` parameters are auto-injected on the C# side and stripped from the generated TypeScript signature. Timeouts (default 30s) also trigger cancellation. |
| Call context | Declare `CallContext` as a parameter to receive the window that sent the current call (e.g. for window-specific logic). Injected when declared, not supplied from JS. |
| Events | .NET services push data to JavaScript via `bridge.Emit(payload)`; the event name comes from the payload's `[BridgeEvent]`. The generator produces typed subscription helpers (`on`, `once`, `off`) for each `[BridgeEvent]` class. |
| .NET → JS calls | Mark an interface `[BridgeFrontend]` and the frontend implements it with the generated `implement…()` function; .NET awaits its methods through a typed proxy from `bridge.GetFrontend<T>(window)`. Timeouts, cancellation and JS errors (`FrontendException`) are supported. |
| Shutdown | Disposing the bridge after `app.Run()` returns rejects new calls, cancels calls in flight, and disposes registered services (`IAsyncDisposable` / `IDisposable`) in reverse registration order. |
| Model Generation | C# classes and structs used in service signatures are generated as TypeScript interfaces with accurate property types. User-defined generics (`Page<T>`) become generic interfaces. |
| Inheritance | C# class inheritance hierarchies are preserved using TypeScript `extends`. Only declared properties are emitted per level (no duplication). |
| Enum Generation | C# enums are generated as TypeScript enums with matching member names and values. Enums with `JsonStringEnumConverter` become unions of their names. |
| Nullable Types | `Nullable<T>` maps to `T \| null`. C# nullable reference types (NRT) are detected: optional properties (`prop?: type`), and `\| null` on nullable parameters and return values. |
| Collections & Dictionaries | `List<T>`, `T[]`, `IEnumerable<T>` and sets map to `T[]`. `Dictionary<K,V>` maps to `Record<K, V>`. Tuples map to TypeScript tuples (`[number, string]`) and travel as JSON arrays. |
| Binary Data | `byte[]` parameters and return types map to `string` (base64-encoded). |
| JSON Attribute Support | `[JsonPropertyName("x")]` overrides the generated property name. `[JsonIgnore]` excludes properties from generated interfaces. `[JsonNumberHandling(WriteAsString)]` makes numbers `string`. A custom `[JsonConverter]` makes the type `unknown`, with a build warning. |
| Method Exclusion | `[BridgeIgnore]` hides individual methods from both the runtime dispatcher and the generated TypeScript. |
| Unique Method Names | Calls are routed by method name, so overloads (or names differing only in case) are rejected at build time and at registration instead of silently shadowing each other. |
| Custom Service Names | `[BridgeService(Name = "CustomName")]` overrides the default class-name-based service identifier. |
| Stale File Cleanup | The generator tracks which files it produces and automatically deletes stale bindings that no longer correspond to a service, model, or event. |
| Index/Barrel Exports | An `index.ts` barrel file is generated, re-exporting all services, models, and event helpers for convenient single-point imports. |
| Zero-Config Build | MSBuild `.targets` auto-imported via NuGet — `dotnet build` runs the generator and copies the TypeScript runtime with no manual setup. |
| Framework Agnostic | The TypeScript runtime has no framework dependencies. Works with React, Vue, Svelte, Angular, or any TypeScript-capable setup. |

## Attributes

| Attribute | Target | Description |
|---|---|---|
| `[BridgeService]` | Class | Exposes the class as a callable service from JS |
| `[BridgeIgnore]` | Method | Hides a method from the JS boundary |
| `[BridgeEvent("name")]` | Class | Declares a typed event payload pushed from .NET to JS |
| `[BridgeFrontend]` | Interface | Declares calls .NET makes to the frontend (the reverse of a service) |

Standard `System.Text.Json` attributes (`[JsonPropertyName]`, `[JsonIgnore]`) are also respected in generated models.

## Call context

For multi-window apps, methods can receive the calling window by declaring `CallContext` as a parameter (Wails-style "inject when declared"). It is not supplied from JavaScript and does not appear in generated TypeScript.

```csharp
public string GetTitle(CallContext ctx)
{
    return ctx.Window?.Title ?? "";
}
```

Use this to implement window-specific behaviour.

## Cancellation

```typescript
import { cancellableCall } from "./bindings/runtime";

const p = cancellableCall<string>("GreetService.SlowMethod", 30);
// Cancel after 2 seconds:
setTimeout(() => p.cancel(), 2000);
```

On the C# side, add a `CancellationToken` parameter — it's automatically injected and invisible to JS:

```csharp
public async Task<string> SlowMethod(int steps, CancellationToken ct)
{
    for (int i = 0; i < steps; i++)
    {
        ct.ThrowIfCancellationRequested();
        await Task.Delay(1000, ct);
    }
    return "Done";
}
```

The token fires when the JS side cancels the call, when the call times out on the JS side (30 s by default), when the window that made the call closes, and when the bridge shuts down. Cancellation is cooperative: a method that never checks its token, or never passes it on, simply runs to the end, and a result for a closed window is dropped.

So pass the token only into work that is pointless once nobody is waiting for it (searching, loading, progress). Do not pass it into work the user asked to have done, such as writing a file, or closing the window could stop it half-way. To keep a window open until such work finishes, set `Cancel` in `WryWindow.CloseRequested`.

## Events

Declare a typed event in C#:

```csharp
[BridgeEvent("progress")]
public class ProgressEvent
{
    public int Percent { get; set; }
    public string Message { get; set; } = "";
}
```

Emit from a service (the name comes from the attribute; use `EmitToWindow(window, payload)` for one window):

```csharp
bridge.Emit(new ProgressEvent { Percent = 50, Message = "Halfway" });
```

Subscribe in TypeScript (auto-generated typed helpers):

```typescript
import { onProgress } from "./bindings";

const unsub = onProgress((data) => {
    console.log(`${data.percent}% — ${data.message}`);
});
```

## .NET → JS calls

Declare what .NET can ask the frontend to do:

```csharp
[BridgeFrontend]
public interface IFrontend
{
    Task<string?> PickColor(string title);
}
```

Implement it in the frontend at startup (requests sent before registration are not replayed):

```typescript
import { implementFrontend } from "./bindings";

implementFrontend({
    PickColor: async (title) => prompt(title),
});
```

Call it from .NET, for example back into the window that made the current call:

```csharp
public async Task<string> Paint(CallContext ctx)
{
    var color = await bridge.GetFrontend<IFrontend>(ctx.Window!).PickColor("Pick a colour");
    return color ?? "none";
}
```

An interface method can take one `CancellationToken`, which cancels the wait and is not sent to JS. More than one is refused (by the build, error `WRYBRIDGE012`, and by `GetFrontend`), because only one could be used; to stop on any of several, combine them with `CancellationTokenSource.CreateLinkedTokenSource` and pass that.

A JS error comes back as `FrontendException` (with the JS error name in `ErrorType`), no answer within the timeout (2 minutes by default) as `TimeoutException`, and a window that is closed, or closes before answering, as `InvalidOperationException`.

## Shutdown

Declare the bridge with `using` after the app, so it is disposed when `app.Run()` returns:

```csharp
using var app = new WryApp();
using var bridge = new WryBridge(app);
```

Disposing rejects new calls, cancels calls in flight (through their `CancellationToken`) and gives them a moment to finish, and then disposes registered services that implement `IAsyncDisposable` or `IDisposable`, in reverse registration order. It waits at most `bridge.ShutdownTimeout` (5 s by default). This is the place for services to flush databases or files.

## Requirements

- .NET 10+
- Wry.NET
- A TypeScript frontend (any framework)

## License

MIT
