# Spike — hot-loaded WASI plugins for a NativeAOT NetVue

**Question.** A NativeAOT host (NetVue.Host.Tauri) cannot load plugin
assemblies at run time, so plugins are compiled in. Can a C# NetVue plugin
instead be compiled to WebAssembly and loaded from a folder at run time —
on desktop, and on iOS where JIT is forbidden?

**Verdict: yes, technically sound, with numbers good enough for production;
the tooling is still preview.** An unmodified `IAppModule` (MapApi,
`[PluginApi]`, `ReadJson<T>` into a private record with a `List<double>`) runs
inside a WebAssembly component and answers in a few microseconds.

## What was built

| Piece | What it is |
| --- | --- |
| [`wit/plugin.wit`](wit/plugin.wit) | The plugin ABI as a WIT world: `describe() -> string` and `handle(request) -> option<list<u8>>` — the two things the engine asks of any `IAppModule`. |
| [`WeatherComponent/`](WeatherComponent) | A NetVue plugin (Weather + Calculator endpoints) compiled by **componentize-dotnet** (NativeAOT-LLVM) to a `wasm32-wasip2` component. `HandlerExportsImpl.cs` is the plugin-agnostic glue from the WIT export to `IAppModule`; JSON goes through `NetVueJson`, the AOT path built for NetVue.Host.Tauri. |
| [`host/`](host) | A Rust host on **wasmtime 50** (component model + WASI p2) that loads the component and measures it, with Cranelift (JIT) and Pulley (interpreter). |

```bash
cd WeatherComponent && dotnet build -c Release          # -> bin/Release/net10.0/wasi-wasm/publish/WeatherComponent.wasm
cd ../host && cargo build --release
target/release/wasi-plugin-host ../WeatherComponent/bin/Release/net10.0/wasi-wasm/publish/WeatherComponent.wasm cranelift
target/release/wasi-plugin-host <same> pulley
```

## Measurements (Windows x64, Release)

| | Cranelift (JIT) | Pulley (interpreter — iOS) |
| --- | --- | --- |
| Component size | 8.0 MB (7.5 MB optimised for size) | same file |
| First load: compile | ~320 ms | ~300 ms |
| Cached load (precompiled `.cwasm`) | **1.7 ms** (10.6 MB on disk) | 1.3 ms (7.7 MB) |
| Instantiate | 0.46 ms | 0.36 ms |
| First call | 4 ms | 8 ms |
| `GET current` | **2.4 µs/call** | 47 µs/call |
| `POST sum` (JSON body → private record) | **3.9 µs/call** | 124 µs/call |

For scale: the Photino host's loopback HTTP round trip was measured at
224–294 µs per request (NetVueStaticFileServer). Even interpreted, a WASM
plugin call costs less than one HTTP request did.

Correctness: every response matched the native plugin's, including malformed
JSON (→ the handler's own error) and an unknown sub-path (→ 404).

## What did not work, and why

- **The `wasi-experimental` workload (Mono in WASM) is a dead end here.** In
  .NET 10 it targets WASI preview 2 components and links against a fixed
  `WasiHttpWorld`: a custom host import (`[WasmImportLinkage]`) is rejected at
  link time ("module requires an import interface named `netvue`"), so a
  plugin cannot talk to its host except through stdio. It also ships a 12.4 MB
  interpreted runtime per plugin. NativeAOT-LLVM (componentize-dotnet) is the
  right guest toolchain.
- **No .NET host for components.** wasmtime-dotnet only runs *core* modules,
  and both .NET toolchains now emit *components*. The host therefore has to be
  Rust (wasmtime's component model) — which fits: netvue-shell is already Rust.

## How it would plug into NetVue (not built)

1. netvue-shell (Rust) scans a `plugins-wasm/` folder, loads each component
   (caching the compiled `.cwasm` next to it), and calls `describe()`.
2. `netvue_start` gains a callback table: `wasm_plugins() -> json` and
   `wasm_handle(name, request) -> response`.
3. NetVue.Host.Tauri wraps each descriptor in a `WasmPluginModule : IAppModule`
   whose `HandleApiRequestAsync` calls back into Rust, and adds them to the
   engine's `StaticPlugins`. Activation, manifest and routing then treat them
   like any other plugin; their Vue bundle sits next to the `.wasm`.
4. `HandlerExportsImpl` becomes generated (NetVue.Core's generator already
   knows the module type).

Rough size: ~150 lines of Rust and ~100 of C#, no public API change.

## Risks and limits

- **Preview toolchain**: componentize-dotnet 0.8.0-preview, NativeAOT-LLVM
  10.0.0-rc from the dotnet-experimental feed (see `nuget.config`). Breaking
  changes between versions are likely.
- **What a plugin can do** is what the WIT world grants: no direct file,
  network or service access unless the host exposes it (wasi:filesystem with a
  preopened folder, wasi:http, or NetVue-specific imports). That is the
  sandbox — a feature for third-party plugins, a cost for first-party ones.
  `ConfigureServices`/DI, background services and `InitializeAsync` with real
  async I/O have no equivalent yet across the boundary.
- **Single-threaded guest**: async handlers must complete synchronously, or
  the world must adopt WASI p3 async when it stabilises.
- **iOS**: Pulley works (numbers above) but is 20–30× slower than Cranelift;
  fine for API-style calls, not for heavy compute. App Store rules on
  downloading executable code apply to WASM plugins too — bundle them, or
  limit hot-loading to desktop/Android.
- **Size**: ~8 MB per plugin, mostly the runtime; N plugins = N runtimes.
  Acceptable for a handful of plugins, not for dozens.

**Recommendation**: keep static composition as the default; offer WASM
plugins as an opt-in for third-party / hot-updatable plugins once
componentize-dotnet leaves preview. The integration above is small enough to
do then.
