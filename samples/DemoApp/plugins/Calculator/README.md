# Calculator

A plugin for a NetVue-style modular app: a C# module (`PluginModule.cs`,
implementing `IAppModule`) paired with a standalone Vue bundle (`client/`).

## Expected layout

The host's `PluginLoader` scans `plugins/` for folders shaped like this —
that's the entire contract, no registration file needed:

```
plugins/Calculator/
  bin/Calculator.dll        <- from `dotnet build` (OutputPath is flattened to bin\)
  client/dist/index.js        <- from `npm run build` in client/
```

## Building

```bash
dotnet build Calculator.csproj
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
  `PluginHost` (from `@GaetanVigner/plugin-sdk`) and is where routes/extensions
  are registered for real, via `host.addRoute(...)` and
  `host.registerExtension(...)`.
- **client/vite.config.ts** uses `netVuePlugin()` from
  `@GaetanVigner/plugin-sdk/vite-plugin`, which builds in library mode and marks
  `vue`/`vue-router` external, resolved at runtime against the host's own
  instance (see `NetVueTemplate.Demo.Client/src/main.ts`). This plugin also
  passes `extraExternal` for the specific `primevue/*` components it uses
  (`Card`, `InputNumber`, `SelectButton`, `Button`) — demo-local, not part
  of the base `netvue-plugin` template; must match the `extraImports` the
  host declares in its own `vite.config.ts`. Keeping the plugin on the
  host's exact same module instances (not a second copy) is required for
  `provide`/`inject`, shared reactivity, and PrimeVue's own theming context
  to work across the boundary.

## Finding NetVue.Core: no parameters needed

This project's `.csproj` references `IAppModule`/`ModuleRoute`/etc. via a
normal `<PackageReference Include="NetVue.Core" .../>`, resolved by a
machine-registered local NuGet source (see `packages/dotnet/README.md` in
the NetVueTemplate repo for the one-time setup) — nothing project-local to
keep in sync, and it works regardless of the host app's actual name or
exactly where this plugin sits on disk. The client side works the same way,
resolving `@GaetanVigner/plugin-sdk` through the local npm registry (see
`packages/js/README.md`).

The one thing that does matter: this project must physically live directly
under `plugins/<name>/` for `PluginLoader`'s *runtime* scan to find it — that
requirement is unrelated to package resolution above and nothing can check
it for you at build time.
