# NetVueApp

A Photino.NET + Vue 3 desktop shell with a runtime plugin system: drop a built
plugin folder into `plugins/`, restart the app, and its C# services, routes
and UI show up — no changes to this solution required.

## Projects

- **NetVueApp.App** — the Photino host. `Program.cs` is a one-liner calling
  `NetVueHost.Run(...)` (from the `NetVue.Host` NuGet package), which scans
  `plugins/`, loads each plugin's C# module in its own
  `AssemblyLoadContext`, publishes each plugin's built Vue bundle under
  `wwwroot/plugins/<name>/`, and writes `wwwroot/manifest.json` describing
  what was found.
- **NetVueApp.Client** — the Vue shell. `main.ts` is a short call to
  `createNetVueClient(...)` (from the `@gaetanvigner/client` npm package), which
  shows a startup overlay (polling `/startup-status`) until the App reports
  it's done, then fetches `manifest.json` and dynamically `import()`s each
  plugin's entry script, handing it a small `PluginHost` (`addRoute`,
  `registerExtension`, `overrideComponent`, `getExtensions`) so the plugin
  can wire itself into the router and UI.

The plugin contracts (`IAppModule`, `ModuleRoute`, ...) and everything else
described above live in the `NetVue.Core`/`NetVue.Host` NuGet packages and
`@gaetanvigner/client`/`@gaetanvigner/plugin-sdk` npm packages — this project just
references them. See `packages/dotnet/README.md` and `packages/js/README.md`
in the NetVueTemplate repo for the one-time local NuGet feed / npm registry
setup that makes those resolve.

## Running it

```bash
dotnet run --project NetVueApp.App
```

`NetVueApp.App.csproj` has a `ProjectReference` to `NetVueApp.Client.esproj`
with `ReferenceOutputAssembly="false"` — there's no C# assembly to link
against, this only tells MSBuild "build the Client first". That's what makes
a single build/run of just `NetVueApp.App` (or hitting F5 on it in Visual
Studio) always produce a fresh `wwwroot`, instead of needing to build the
Client by hand first or landing on the placeholder `index.html`.

For frontend hot-reload during development: set `IsDebugMode = true` on the
`NetVueHostOptions` passed to `NetVueHost.Run` in `NetVueApp.App/Program.cs`,
then run `npm run dev` inside `NetVueApp.Client` alongside
`dotnet run --project NetVueApp.App`. (This part isn't automated —
auto-detecting Debug config and expecting a Vite dev server to already be
running would break plain `dotnet run` if you hadn't separately started one.)

## Lifecycle: hot reload, safe mode, server events

The host composes the application once at boot — the app's own services
(`ConfigureServices`), every active plugin, the manifest — and can do it
again without the process, the window or the HTTP server closing:

- **`IAppLifecycle`** (NetVue.Core) is registered in the container. An app
  endpoint resolves it and calls `ReloadAsync(reason)`; the shell can call
  `POST /lifecycle/reload` directly (`requestReload()` in
  `@gaetanvigner/client`). `GET /lifecycle` reports state, generation and
  the last reload's reason.
- **What a reload does, in order:** stops every background service,
  disposes each plugin module (`IAsyncDisposable`/`IDisposable` if
  implemented), empties the provider registries and the event bus, drops
  the service container, unloads every plugin's `AssemblyLoadContext`, then
  runs the whole composition again and rewrites `manifest.json`. The shell
  reloads its page when `lifecycle.reloading` arrives (`watchLifecycle`),
  waits on the startup overlay, and comes back on the new composition.
- **`ConfigureServices` runs once per composition**, against a fresh
  collection. It must not capture process state; what has to survive a
  reload is created before `NetVueHost.Run` and registered as an instance.
  Background services built from the container go in
  `BackgroundServicesFactory`, called per composition.
- **`ReloadGuard`** is the app's veto (`() => "A payment is in progress."`
  or null) — the host knows nothing about transactions.
- **Safe mode** (`--safe-mode`, `NETVUE_SAFE_MODE=1`, or
  `NetVueHostOptions.SafeMode = true`) composes without initialising any
  plugin, so an operator can fix a configuration from the app's own
  settings screen, then reload. The host also falls back to it on its own
  when a composition throws.
- **Server events:** `GET /events` is a Server-Sent Events stream of every
  `AppEventBus` publish (filterable with `ForwardEventToClient`). In the
  shell: `onServerEvent(name, handler)` / `useServerEvents(...)`; in a
  plugin bundle: `host.onServerEvent(...)`. No polling needed for anything
  the server learns on its own.
- **Headless:** `NetVueHost.StartHeadlessAsync(options)` is the same host
  without a window, for integration tests — `PluginsRoot` and `WebRoot`
  point it at temporary folders.

## Window configuration

`Window.json` (next to `Program.cs`, copied to the output directory
alongside the `.exe`) is plain JSON, read with .NET's ordinary JSON config
provider. (This was originally named `Window.config` — worked fine at the
code level, since the JSON provider doesn't care about extension, but
Visual Studio hard-associates `.config` with XML and flags JSON content in
one as an actual error, not just lost syntax highlighting. `.json` avoids
that.)

```json
{
  "title": "NetVueApp",
  "width": 1024,
  "height": 720,
  "fullscreen": false,
  "chromeless": false,
  "resizable": true,
  "topmost": false,
  "centered": true,
  "iconPath": "app.ico"
}
```

Missing file, or a field left out: falls back to that field's default (shown
above). `iconPath` is relative to the app's own output directory. For
anything Window.json can't express — a value only known at runtime, or
conditional logic — set `ConfigureWindow` on `NetVueHostOptions`, which runs
*after* the file is bound and always wins for whatever it touches:

```csharp
NetVueHost.Run(new NetVueHostOptions
{
    Args = args,
    ConfigureWindow = window => window.Fullscreen = ShouldRunKiosk(),
});
```

Window creation itself is behind an internal `IWindowRuntime` seam
(`PhotinoWindowRuntime` is the only implementation today) — neither
`WindowSpec` (what both of the above ultimately populate) nor
`Window.json`'s format reference Photino at all, so swapping the
underlying windowing library later wouldn't change either.

## Adding a plugin

It **must** end up directly under `plugins/<name>/` — that's the one hard
requirement, since that's exactly what `PluginPathResolver`/`PluginLoader`
scan at runtime. From the CLI, from this solution's root:

```bash
dotnet new install ../NetVueTemplate/templates/Plugin   # once, if not already installed
dotnet new netvue-plugin -n Billing -o plugins/Billing
dotnet build plugins/Billing/Billing.csproj
```

No parameters needed — the plugin's `.csproj` references `NetVue.Core` by
NuGet package id, the same way regardless of this app's name or exactly how
deep the plugin sits, so there's nothing to keep in sync by hand. The
template also has a post action that runs `dotnet sln add` for you, dropping
the new project into a `plugins` solution folder — no separate step needed
from the CLI.

From **Visual Studio**: right-click the `plugins` folder specifically in
Solution Explorer (not the solution node) → **Add → New Project** → search
"NetVue Plugin". Right-clicking `plugins` is what makes VS default the new
project's location to that folder — adding it from the solution root instead
will place it next to `NetVueApp.App`/`NetVueApp.Client`, where the host
won't find it. If that happens, just move the project folder under `plugins/`
and re-add it to the solution.

Building the plugin project also builds its `client/` Vue bundle (via an
MSBuild target that runs `npm install`/`npm run build`). The next time
`NetVueApp.App` starts, `Billing` shows up automatically.

See `plugins/Billing/README.md` (generated with the plugin) for the expected
`plugins/<name>/bin/*.dll` + `plugins/<name>/client/dist/` layout the loader
looks for, and for how the plugin's `client/src/index.ts` registers itself
with the shell.

## Extension points

Standard screens can expose named slots for plugins without knowing about
them in advance:

```vue
<script setup lang="ts">
import { ExtensionPoint } from '@gaetanvigner/client'
</script>

<template>
  <ExtensionPoint name="home-bottom" />
</template>
```

Any plugin can call `host.registerExtension('home-bottom', MyWidget)` to
render there. Plugins can also override a whole shell component via
`host.overrideComponent('HeaderBar', MyHeader)`, resolved through
`resolveComponent()` (also exported by `@gaetanvigner/client`) — and
`host.getExtensions(name)` gives read access to the same registry
`registerExtension` writes to, for a plugin that overrides a whole page but
still wants to render what other plugins put into an extension point that
lived inside it.

## Startup progress

Plugin discovery runs on a background thread while the window is already
open, showing a default loading screen (a message + progress bar) built into
`@gaetanvigner/client` — pass a `loadingComponent` to `createNetVueClient` in
`main.ts` to replace it with your own. It polls the App's `/startup-status`
endpoint, backed by `StartupProgress` in `NetVue.Core`.

Adding a step to the overlay is a one-liner, wherever you're doing startup
work — inside `NetVue.Host`'s plugin discovery, or your own code if you add
more to `Program.cs`:

```csharp
progress.Report("Checking configuration");
```

For a plugin, override `IAppModule.InitializeAsync` for any slow
initialization (an async license check, warming a cache, opening a
connection) — `PluginLoader` awaits it before considering the plugin loaded,
and reports "Loaded &lt;Name&gt;" on success:

```csharp
public async Task InitializeAsync()
{
    await SomeSlowAsyncSetup();
}
```

Use a real `await`, not blocking work like `Thread.Sleep` — that ties up a
thread pool thread for no reason, since discovery is already running off the
main thread specifically so slow steps don't block the window from opening.

## Plugin backend APIs

A plugin can handle its own backend requests by overriding
`IAppModule.MapApi`, one handler per endpoint — the same `MapGet(...)` shape
`NetVue.Host` itself uses for its own routes, so there's no manual
`if`/`switch` on a sub-path string to write:

```csharp
public void MapApi(IPluginApiBuilder api)
{
    api.MapGet("current", query => new { message = "hello" }); // serialized as JSON
    api.MapGet("history", async query => await LoadHistoryAsync(query)); // async handlers work too
}
```

Its client bundle just calls `fetch('/api/<name>/current?...')` like any
other endpoint — each mapped sub-path becomes `/api/<plugin folder
name>/<subPath>`. An unmapped sub-path 404s automatically; nothing to do for
that case.

Prefer one method per endpoint instead? `[PluginApi("subPath")]` on a public
method shaped like `object? MethodName(IReadOnlyDictionary<string, string> query)`
does the same thing, reflection-based:

```csharp
[PluginApi("current")]
public object Current(IReadOnlyDictionary<string, string> query) => new { message = "hello" };
```

Both populate the same registry — mix and match within a plugin. `MapApi` is
the better fit when a handler needs to close over something built inline
(see `Calculate(...)` in the sample app's `Weather`/`Calculator` plugins);
`[PluginApi]` reads more like a list of controller actions when each
endpoint is naturally its own method.

Under the hood, `MapApi` is the friendly face of a single catch-all route
`NetVue.Host` registers before the server starts, dispatching through a
dictionary that discovery populates as each plugin loads — plugins can't
each register their own ASP.NET Core route because it doesn't observe routes
added to a `WebApplication` after `RunAsync()` has started (confirmed by
testing), and routes can only be registered once plugins are known, which
happens after the server is already serving the startup overlay. `MapApi`'s
default plumbing (in `IAppModule.HandleApiRequestAsync`'s default
implementation) builds a small in-memory `PluginApiBuilder`, calls `MapApi`
on it once per request, and dispatches by sub-path — you don't need any of
that to use `MapApi`, it's just context for why the mechanism looks the way
it does if you're extending it. Override `HandleApiRequestAsync` directly
instead of `MapApi` only if you need something `MapGet` can't express.

## Routing

`router/index.ts` uses `createWebHashHistory()`, not `createWebHistory()`,
deliberately: `NetVue.Host` loads `"{baseUrl}/index.html"`, not `"/"`, and
PhotinoServer's static file server has no SPA-fallback middleware — with
path-based history, `location.pathname` is `/index.html`, which doesn't
match any `path: '/'`-style route, so `<RouterView>` silently renders
nothing (no error at all; this shipped broken until caught by actually
loading the app in a browser instead of just checking HTTP responses). Hash
history sidesteps needing server-side rewrite support entirely, and there's
no URL bar in the Photino window for a user to notice the `#` anyway.

## Sharing vue/vue-router with plugins

A plugin's `client/vite.config.ts` (via `@gaetanvigner/plugin-sdk`'s
`netVuePlugin()`) marks `vue` and `vue-router` `external` so it runs on the
shell's exact same instance instead of a second copy (needed for
reactivity/`provide`/`inject` to work across the shell/plugin boundary).
That leaves a bare `import ... from "vue"` in the plugin's built output,
which a browser's native module loader can't resolve on its own — Rollup's
`output.globals` (the usual UMD/IIFE trick for this) is a no-op for the ES
module format `formats: ['es']` produces, so it doesn't help here.

What actually resolves it: `@gaetanvigner/client`'s `netVue()` Vite plugin (added
in `vite.config.ts`) injects an import map into `index.html` mapping
`"vue"`/`"vue-router"` to `/shims/vue.js`/`/shims/vue-router.js`, and emits
those two files as part of the build — each just re-exporting every named
export from `window.Vue`/`window.VueRouter` (set by `createNetVueClient`).
Nothing to hand-maintain here; if a plugin needs a UI library beyond
vue/vue-router shared the same way, see `extraGlobals`/`extraImports` on
`createNetVueClient`/`netVue()` (and the matching `extraExternal` on the
plugin's `netVuePlugin()`) — `packages/js/README.md` has the full shape.

## Plugin stylesheets

Vite's library-mode build (what `netVuePlugin()` configures) extracts a
plugin's Vue SFC `<style>` blocks — and anything else it imports as CSS —
into a separate `style.css` next to `index.js`. Importing the JS module does
**not** load that CSS automatically the way a normal app build's HTML
`<link>` tag would. `NetVue.Host` checks for `client/dist/style.css` and
includes it in the manifest when present; `@gaetanvigner/client`'s loader injects
a `<link>` for it before importing the plugin's JS. Nothing to do on your end
unless you're touching the loader itself — this is just why a plugin's
styles show up without an explicit CSS import anywhere in the shell.

## Compile-time modules

`NetVueHostOptions.Modules` takes `IAppModule` instances linked into the
host. They run through the same composition as the plugins found in
`plugins/` (order, activation, settings, health, dispatch, background
services, dispose) and compose first, so a plugin may require one. They
have no load context and no bundle of their own — their screens are part
of the shell's build — and they may map minimal-API endpoints by also
implementing `IEndpointModule` (mapped once, 404 while switched off). A
module whose loop needs its own services returns a
`DeferredBackgroundService`, built against the final container when it
starts. Use them for what defines a product edition; keep `plugins/` for
what varies by site.
