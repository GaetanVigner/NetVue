# NetVuePlugin

A plugin for a NetVue-style modular app: a C# module (`PluginModule.cs`,
implementing `IAppModule`) paired with a standalone Vue bundle (`client/`).

## Expected layout

The host's `PluginLoader` scans `plugins/` for folders shaped like this —
that's the entire contract, no registration file needed:

```
plugins/NetVuePlugin/
  bin/NetVuePlugin.dll        <- from `dotnet build` (OutputPath is flattened to bin\)
  client/dist/index.js        <- from `npm run build` in client/
```

## Building

```bash
dotnet build NetVuePlugin.csproj
```

This also builds `client/` (via an MSBuild target that runs `npm install` /
`npm run build`), so a single `dotnet build` produces both halves. Restart
the host app afterwards to pick it up — it (re)scans `plugins/` on every
startup.

## How it's wired up

- **PluginModule.cs** implements `IAppModule` (from the `NetVue.Core`
  NuGet package). `ConfigureServices` registers any backend services this
  plugin needs into the host's DI container. `GetRoutes()` is descriptive
  metadata included in `manifest.json` — it does not by itself register
  anything with Vue Router.
- **client/src/index.ts** is the actual entry point the host app
  `import()`s at startup (must build to `client/dist/index.js` — see
  `ClientEntryScript` in PluginModule.cs). Its default export receives a
  `PluginHost` (from `@gaetanvigner/plugin-sdk`) and is where routes/extensions
  are registered for real, via `host.addRoute(...)` and
  `host.registerExtension(...)`.
- **client/vite.config.ts** uses `netVuePlugin()` from
  `@gaetanvigner/plugin-sdk/vite-plugin`, which builds this project in library
  mode and marks `vue`/`vue-router` external — kept out of this plugin's
  own bundle so it runs on the host's exact same instance instead of a
  second copy, required for `provide`/`inject`/reactivity to work across
  the boundary. The bare `import ... from "vue"` this leaves in the built
  output resolves at runtime via an import map the host app's own
  `@gaetanvigner/client` vite plugin injects (see "Sharing vue/vue-router with
  plugins" in the host app's README) — not via Rollup's `output.globals`,
  which only works for UMD/IIFE output, not the ES format used here.
- Vue SFC `<style>` blocks (and any imported CSS) build to a separate
  `client/dist/style.css`. The host detects it and its loader injects a
  `<link>` for it automatically — no action needed here, but it's why
  styling doesn't need an explicit import anywhere in the host.
- Override `IAppModule.MapApi` for backend endpoints this plugin's client can
  call at `/api/NetVuePlugin/{subPath}` — one `api.MapGet("subPath", ...)`
  call per endpoint, no manual `if`/`switch` needed. See the commented
  example in `PluginModule.cs` and "Plugin backend APIs" in the host app's
  README for how it's dispatched.

## Finding NetVue.Core: no parameters needed

This project's `.csproj` references `IAppModule`/`ModuleRoute`/etc. via a
normal `<PackageReference Include="NetVue.Core" .../>`, resolved by a
machine-registered local NuGet source (see `packages/dotnet/README.md` in
the NetVueTemplate repo for the one-time setup) — nothing project-local to
keep in sync, and it works regardless of the host app's actual name or
exactly where this plugin sits on disk. The client side works the same way,
resolving `@gaetanvigner/plugin-sdk` through the local npm registry (see
`packages/js/README.md`).

The one thing that does matter: this project must physically live directly
under `plugins/<name>/` for `PluginLoader`'s *runtime* scan to find it — that
requirement is unrelated to package resolution above and nothing can check
it for you at build time. If Visual Studio's Add New Project dialog put it
somewhere else (e.g. next to `NetVueApp.App`), move the folder under
`plugins/` and re-add it to the solution.
