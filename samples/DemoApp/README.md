# NetVueTemplate.Demo

> **This is the template repo's sample / smoke test** — a concrete, checked-in
> instance of the `netvue-app` + `netvue-plugin` templates with five sample
> plugins (`Weather`, `Calculator`, `GifViewer`, `VideoPlayer`, `Showcase`),
> kept here to manually verify the plugin system works and to see its
> features without scaffolding anything yourself. There's no automated
> sync with the templates — after changing `templates/App` or
> `templates/Plugin`, reinstall and either re-apply the demo-specific edits
> below to a fresh scaffold or diff this folder against one to see what
> changed.
>
> **What to look at:**
> - **A card per plugin** — the landing page (`HomeView.vue`) renders
>   `<CardList name="landing-cards">` in a Tailwind grid; `Weather`,
>   `Calculator`, `GifViewer` and `VideoPlayer` each register their own
>   `PrimeVue`-styled `Card` there via `host.registerCard({ id, listName:
>   'landing-cards', component })` — `id`-addressable (another plugin could
>   replace one by targeting the same id at a higher priority), unlike the
>   simpler `registerExtension`/`ExtensionPoint` pair (still used elsewhere —
>   see "Extension points" below). This `landing-cards` list (and the
>   Tailwind grid, and PrimeVue itself) is demo-local — the base `netvue-app`
>   template doesn't predefine either.
> - **Two purely front-end cards** — `GifViewer` and `VideoPlayer` have no
>   `MapApi`, no `InitializeAsync` override, no backend at all — just a card
>   showing a static (freely-licensed, Wikimedia-hosted) GIF and an embedded
>   YouTube video, respectively. Next to `Weather`/`Calculator`'s real
>   front+backend split, they show that neither `IAppModule` member beyond
>   `Name`/`ClientEntryScript`/`GetRoutes`/`ConfigureServices` is required.
> - **A sidebar menu, a modal, and live event hooks — all from one dedicated
>   plugin** — `Showcase` is the only plugin here that calls
>   `host.registerMenuEntry(...)`, `host.openModal(...)`, or
>   `host.registerEventHook(...)`/`runEvent(...)`, deliberately kept separate
>   from the card plugins. `App.vue`'s left sidebar renders
>   `getMenu()` — a live category → entries dictionary — and its three pages
>   (reachable only through the sidebar, not the landing grid) demo a modal
>   opened with no route at all, and two handlers on the same event running
>   in priority order live in the browser. See "Menu, cards, modals, and
>   event hooks" below.
> - **Real front + server logic per module** — `WeatherCard.vue` /
>   `CalculatorCard.vue` are ordinary front-end forms (PrimeVue `InputText`,
>   `InputNumber`, `SelectButton`); both call their own plugin's backend via
>   `fetch('/api/<plugin>/...')`. Both `PluginModule.cs` files implement
>   `IAppModule.MapApi` — one `api.MapGet("subPath", ...)` per endpoint
>   instead of a manual `if`/`switch`. `Weather` maps a single `current`
>   endpoint returning a deterministic fake reading per city (no external
>   API/key); `Calculator` maps one small endpoint per operator
>   (`add`/`subtract`/`multiply`/`divide`) that does the actual arithmetic
>   server-side — the card just displays whatever comes back. See "Plugin
>   backend APIs" in the host app's README.
> - **Startup progress bar** — `Weather` and `Calculator` each override
>   `IAppModule.InitializeAsync` with an `await Task.Delay(...)` (2.5s and
>   1.2s), standing in for whatever a real plugin might actually be slow at.
>   The window opens immediately showing `@GaetanVigner/client`'s default
>   loading screen, which visibly stalls while each plugin loads.
> - **PrimeVue is pinned to the 4.x / `@primevue/themes` line deliberately** —
>   PrimeVue 5 + `@primeuix/themes` requires registering for their new
>   "PrimeUI" license (a Community tier exists, but it's an external signup a
>   template shouldn't force on whoever scaffolds this). 4.x is the last
>   MIT-licensed, no-signup line — verified the actual ESM modules imported
>   here (`primevue/config`, `primevue/button`, ...) contain no license-check
>   code at all.
> - **Sharing PrimeVue components with plugins is demo-local, layered on top
>   of the base framework mechanism** — `main.ts` passes `extraGlobals` to
>   `createNetVueClient` and `vite.config.ts` passes `extraImports` to
>   `netVue()`; each plugin's `vite.config.ts` passes a matching
>   `extraExternal` to `netVuePlugin()`. Neither `extraGlobals`/`extraImports`
>   nor `extraExternal` are PrimeVue-specific — they're the general
>   extension points `@GaetanVigner/client`/`@GaetanVigner/plugin-sdk` expose for sharing
>   *anything* beyond vue/vue-router across the shell/plugin boundary.
>
> To run: `dotnet build` the Client, then the App, then every plugin project
> under `plugins/` (in that order — see "Running it" for why; the local npm
> registry needs to be running first — see "Local development" in
> `packages/js/README.md`), then
> `dotnet run --project NetVueTemplate.Demo.App --no-build`.

A Photino.NET + Vue 3 desktop shell with a runtime plugin system: drop a built
plugin folder into `plugins/`, restart the app, and its C# services, routes
and UI show up — no changes to this solution required.

## Projects

- **NetVueTemplate.Demo.App** — the Photino host. `Program.cs` is a
  one-liner calling `NetVueHost.Run(...)` (from the `NetVue.Host` NuGet
  package), which scans `plugins/`, loads each plugin's C# module in its
  own `AssemblyLoadContext`, publishes each plugin's built Vue bundle
  under `wwwroot/plugins/<name>/`, and writes `wwwroot/manifest.json`
  describing what was found.
- **NetVueTemplate.Demo.Client** — the Vue shell. `main.ts` calls
  `createNetVueClient(...)` (from the `@GaetanVigner/client` npm package), which
  fetches `manifest.json` and dynamically `import()`s each plugin's entry
  script, handing it a small `PluginHost` (`addRoute`, `registerExtension`,
  `overrideComponent`, `getExtensions`) so the plugin can wire itself into
  the router and UI.

The plugin contracts (`IAppModule`, `ModuleRoute`, ...) and the framework
plumbing above live in the `NetVue.Core`/`NetVue.Host` NuGet packages and
`@GaetanVigner/client`/`@GaetanVigner/plugin-sdk` npm packages — this demo just
references them, the same way a real `netvue-app` scaffold does. See
`packages/dotnet/README.md` and `packages/js/README.md` in the
NetVueTemplate repo for the one-time local NuGet feed / npm registry setup.

## Running it

```bash
dotnet run --project NetVueTemplate.Demo.App
```

`NetVueTemplate.Demo.App.csproj` has a `ProjectReference` to `NetVueTemplate.Demo.Client.esproj`
with `ReferenceOutputAssembly="false"` — there's no C# assembly to link
against, this only tells MSBuild "build the Client first". That's what makes
a single build/run of just `NetVueTemplate.Demo.App` (or hitting F5 on it in Visual
Studio) always produce a fresh `wwwroot`, instead of needing to build the
Client by hand first or landing on the placeholder `index.html`.

For frontend hot-reload during development: set `IsDebugMode = true` on the
`NetVueHostOptions` passed to `NetVueHost.Run` in
`NetVueTemplate.Demo.App/Program.cs`, then run `npm run dev` inside
`NetVueTemplate.Demo.Client` alongside `dotnet run --project
NetVueTemplate.Demo.App`. (This part isn't automated — auto-detecting Debug
config and expecting a Vite dev server to already be running would break
plain `dotnet run` if you hadn't separately started one.)

## Running it in Tauri (NativeAOT)

The same app also runs on [Tauri](https://tauri.app) instead of Photino +
Kestrel, with **no change to any plugin**:

- **NetVueTemplate.Demo.App.Tauri** — the app as a NativeAOT shared library.
  Plugins are listed with `<NetVuePlugin Include="…" />` (the build-time
  version of dropping a folder into `plugins/`); `TauriApp.cs` is the
  `[NetVueTauriApp]` method standing in for `Program.Main`.
- **NetVueTemplate.Demo.Tauri** — the Tauri project: `src/main.rs` is one
  call to the generic `netvue_shell::run`, `tauri.conf.json` names the app
  and its icons. Nothing app-specific in Rust.

Needs the Rust toolchain (`rustup`) and, on Windows, the MSVC build tools
NativeAOT already requires.

```bash
# 1. The app + plugins + NetVue, as one NativeAOT library (+ wwwroot, Window.json)
dotnet publish NetVueTemplate.Demo.App.Tauri -c Release -r win-x64 -o publish/tauri-app

# 2. The shell
cargo build --release --manifest-path NetVueTemplate.Demo.Tauri/Cargo.toml

# 3. Run it from the published folder (NETVUE_LOG=1 prints every request)
cp NetVueTemplate.Demo.Tauri/target/release/netvue-demo.exe publish/tauri-app/
publish/tauri-app/netvue-demo.exe
```

For an installer, after step 1:

```bash
cd NetVueTemplate.Demo.Tauri
npx @tauri-apps/cli build --config tauri.bundle.conf.json
```

That makes an NSIS setup bundling `publish/tauri-app`, which installs WebView2
on a machine that lacks it (`webviewInstallMode`). The bundle resources live
in `tauri.bundle.conf.json` rather than `tauri.conf.json` so that a plain
`cargo build` still works before the .NET side has been published.

**Developing the Vue shell** with hot reload: run `npm run dev` in
`NetVueTemplate.Demo.Client`, then start the shell with
`NETVUE_DEV_SERVER=http://localhost:5173`. The window still loads
`netvue://`; the engine answers its routes and plugin bundles, and the shell
relays everything else (index.html, `/src/…`, `/@vite/…`) from Vite.

What differs from the Photino host, and why:

- **No server.** The window loads `netvue://localhost/index.html`
  (`http://netvue.localhost/` on Windows/Android) and every request goes
  in-process to the same `NetVueEngine` the Photino host uses. Same routes,
  same JSON, same manifest — the Vue shell cannot tell the difference.
- **Plugins are compiled in**, not loaded from `plugins/` at run time:
  NativeAOT cannot load an assembly from disk. Activation, `RequiredPlugins`,
  `InitializeAsync`, settings and health behave exactly as before.
- **Nothing is written next to the app** — `manifest.json` is served from
  memory, so the app can live in a read-only install folder.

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
template also has a post-action that runs `dotnet sln add` for you, dropping
the new project into a `plugins` solution folder — you'll see it prompt for
that automatically.

From **Visual Studio**: right-click the `plugins` folder specifically in
Solution Explorer (not the solution node) → **Add → New Project** → search
"NetVue Plugin". Right-clicking `plugins` is what makes VS default the new
project's location to that folder — adding it from the solution root instead
will place it next to `NetVueTemplate.Demo.App`/`NetVueTemplate.Demo.Client`, where the host
won't find it. If that happens, just move the project folder under `plugins/`
and re-add it to the solution.

Building the plugin project also builds its `client/` Vue bundle (via an
MSBuild target that runs `npm install`/`npm run build`). The next time
`NetVueTemplate.Demo.App` starts, `Billing` shows up automatically.

See `plugins/Billing/README.md` (generated with the plugin) for the expected
`plugins/<name>/bin/*.dll` + `plugins/<name>/client/dist/` layout the loader
looks for, and for how the plugin's `client/src/index.ts` registers itself
with the shell.

## Menu, cards, modals, and event hooks

`@GaetanVigner/client` ships two families of mechanism for a plugin to add UI
without the shell knowing about it in advance. This demo currently only
exercises the second family — worth knowing if you go looking for the
first:

- **`registerExtension`/`ExtensionPoint`/`overrideComponent`** — stack
  components into a named slot, or replace a whole shell component
  (`host.overrideComponent('SomeSlot', MyComponent)`, resolved via
  `resolveComponent()`). No plugin in this demo currently calls these — they
  were used here originally (see git history) before every card migrated to
  `registerCard`, which is a strict superset for the "list of cards" case
  (see below). Still the right tool for a slot with no id-addressable
  replace semantics needed.
- **`registerCard`/`getCards`/`CardList`** — like `registerExtension`, but
  each entry has an `id` (unique within its `listName`) and a `priority`:
  registering an *existing* id replaces it if `priority` is >= the
  existing one's. `HomeView.vue` renders `<CardList name="landing-cards" />`;
  `Weather`/`Calculator`/`GifViewer`/`VideoPlayer` each call
  `host.registerCard({ id, listName: 'landing-cards', component })`.
- **`registerMenuEntry`/`getMenu`** — a live `category → entries` dictionary
  (a `Map`, built on the fly — the first entry in a new category name
  creates it), each entry globally id-unique with the same
  priority-replace rule as cards. `App.vue`'s sidebar renders `getMenu()`
  directly (no ready-made menu component — presentation is left to the
  app) and dispatches each entry's `action` (`route` / `modal` / `command`)
  itself. Only `Showcase` calls `registerMenuEntry`, in one `"Showcase"`
  category, three entries.
- **`openModal`/`closeModal`/`ModalHost`** — a single shared modal slot;
  `<ModalHost />` is mounted once in `App.vue`. `Showcase`'s "Modal Demo"
  page calls `host.openModal(ExampleModal)` — no route, no native window.
- **`registerEventHook`/`runEvent`** — a priority-ordered interceptor
  chain: each handler gets `(args, next)` and decides whether to call
  `next()` and fall through (optionally transforming the result) or not
  call it at all (a full override). `Showcase`'s "Event Hook Demo" page
  registers two handlers on the same event at different priorities, in the
  same plugin, and shows the actual run order live when you click the
  button — see `plugins/Showcase/client/src/index.ts` and
  `EventHookDemoPage.vue`.
- **`host.getExtensions(pointName)`** gives read access to the
  `registerExtension` registry, for a plugin that overrides a whole page
  but still wants to render what other plugins put into an extension point
  that lived inside it — not currently exercised by any plugin here either.

## Plugin activation and dependencies

Three plugins exist purely to demonstrate activation, and they are wired to be
switched off rather than to look impressive.

| Plugin | Shows |
| --- | --- |
| `Storage` | the parent — provides `IDemoStore`, switchable, on by default |
| `StorageNotes` | the dependent — `RequiredPlugins => ["Storage"]` |
| `StorageCloud` | the unhealthy — child of `Storage`, and off by default because it needs an address and a token |

Switch `Storage` off and both children go with it. Ask
`GET /plugin-activation/impact?plugin=Storage&enable=false` first and the host
names them, so an operator sees what a switch takes with it *before*
confirming.

Two behaviours worth understanding, because they are the whole design:

**Intent is stored, effect is derived.** Only the plugin an operator actually
touched gets a settings key. Switching `Storage` back on restores `StorageNotes`
but leaves `StorageCloud` off, because somebody switched *that one* off
deliberately. Cascading by writing the children's keys would erase that
distinction with no way back.

**A disabled plugin is absent, not hidden.** It never reaches `manifest.json`,
so its client bundle is never imported and its cards never exist. Nothing on the
page has to check whether it should be there.

`StorageCloud` reports `NotConfigured`, not `Unavailable` — an operator has a
field to fill in, not a network to inspect, and one shared "unhealthy" verdict
for both is what sends them looking in the wrong place.

## Background services

`Storage` also declares one, in `GetBackgroundServices()`. Watch the console:
`[storage-housekeeping] passe 1`, then a line every five seconds. Ask
`GET /background-services` for its state, failure count and last error.

The service itself is one `ExecuteAsync` method. Everything that normally goes
wrong with background work on an appliance is the framework's:

| Hazard | What handles it |
|---|---|
| Started twice, two loops on one cache | `BackgroundServiceHost` keys by `Name` and refuses the second |
| Outlives the app — a ghost process | one linked token, cancelled when the window closes, and thread-pool tasks only |
| One throw takes the app down | each service isolated; the failure lands in its status |
| A failed pass ends the loop silently | `PeriodicBackgroundService` retries after `RetryDelay` |
| A failure retries in a tight spin | `RetryDelay`, shorter than `Interval` but not zero |

Two things worth trying:

- Switch `Storage` off in the settings screen and restart. The loop is not
  there — services start only for an **active** plugin, so a plugin switched off
  to stop it reaching something is not still reaching it in the background.
- Uncomment the `throw` in `HousekeepingService.ExecuteAsync`. The app keeps
  running, the loop keeps trying, and `/background-services` reports
  `failureCount` with the message.

An application's own services — not a plugin's — go in
`NetVueHostOptions.BackgroundServices`. They start as soon as the container is
built, without waiting for plugin discovery.
