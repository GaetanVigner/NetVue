# NetVueTemplate

[![CI](https://github.com/GaetanVigner/NetVue/actions/workflows/ci.yml/badge.svg)](https://github.com/GaetanVigner/NetVue/actions/workflows/ci.yml)

`dotnet new` templates for a **Photino.NET + Vue 3** desktop app built as a
**modular monolith where everything is a plugin**: a screen, a card, a
popup, a banner, a background worker, a device driver, a provider behind a
registry — each is an `IAppModule` with its own presentation, business
logic and data, declaring its settings, its health, its API and its
dependencies.

The same `IAppModule` exists in two forms:

| Form | Where it lives | Loaded | Switched | For |
| --- | --- | --- | --- | --- |
| **Plugin** | `plugins/<Name>/` next to the executable | at runtime, in its own `AssemblyLoadContext`, with its own Vue bundle | per installation, from the management screen (`PLUGIN_<NAME>_ENABLED`), effective at the next reload | what varies by site: a payment terminal, a loyalty scheme, a theme, a client-specific screen |
| **Module** | a project linked into the host (`NetVueHostOptions.Modules`) | at compile time, in process, screens compiled into the shell | the same switch, or `CanBeDisabled = false` for what the product cannot run without | what defines a product edition: a Lite build and a Pro build are the same host with a different `Modules` list |

Both go through one pipeline on every composition: dependency order
(`RequiredPlugins`, a plugin may require a module), activation, settings
(`/plugin-settings`), health (`/plugin-health`), API dispatch
(`/api/<Name>/…`), background services, dispose on reload. **Moving a
feature between the two forms is moving a folder**, with one asymmetry: a
module may also map minimal-API endpoints through `IEndpointModule`, a
plugin uses the dispatched `MapApi` (a mapped delegate would pin its load
context across reloads).

Two templates:

| Template | Short name | Produces |
| --- | --- | --- |
| App | `netvue-app` | The full solution: App (Photino host), Client (Vue shell), empty `plugins/` folder |
| Plugin | `netvue-plugin` | One plugin: a C# module (`IAppModule`) paired with a standalone Vue bundle |

Both templates are minimal scaffolds — plugin loading, controller/API
registration, and the startup-progress overlay all live in separately
versioned packages (below), not in copy-pasted template source. Scaffolded
projects reference them like any other dependency.

See [`templates/App/README.md`](templates/App/README.md) for how the pieces
fit together at runtime (manifest.json, `AssemblyLoadContext` isolation,
extension points, component overrides, the startup progress overlay), and
[`templates/Plugin/README.md`](templates/Plugin/README.md) for what a plugin
needs to implement.

[`samples/DemoApp`](samples/DemoApp) is a checked-in, ready-to-run instance
of both templates with two sample plugins — see its README for what to look
at (a slow plugin visibly stalling the startup progress bar, real front +
server logic per plugin, PrimeVue components shared across the shell/plugin
boundary). There's no automated sync between it and the templates; see its
README for that caveat.

## Packages

- [`packages/dotnet`](packages/dotnet) — `NetVue.Core` (plugin contracts,
  loader, manifest, API dispatch) and `NetVue.Host` (`NetVueHost.Run(...)`:
  Photino/Kestrel wiring, plugin discovery, the startup-status and plugin-API
  endpoints). NuGet packages, referenced by the App/Plugin templates.
- [`packages/js`](packages/js) — `@gaetanvigner/client` (the host shell:
  `createNetVueClient`, extension points, the vue/vue-router-sharing import
  map) and `@gaetanvigner/plugin-sdk` (the `PluginHost` type, a plugin's Vite
  config helper). npm packages, referenced the same way.

No public feed yet — both package READMEs cover the one-time local setup
(a machine-registered NuGet source, a local Verdaccio npm registry — see
`tools/verdaccio/`) that makes scaffolded projects resolve them regardless
of where they live on disk. `@gaetanvigner/client` and `@gaetanvigner/plugin-sdk`
themselves are an npm workspace (root `package.json`), so that one
in-repo dependency edge resolves via a symlink instead — Verdaccio is only
needed for consumers outside this repo (scaffolded apps/plugins, CI's
template-pack sanity check).

`templates/NetVueTemplate.Templates.csproj` packs both templates into a
single installable NuGet template pack (`dotnet new install
NetVueTemplate.Templates`) — an alternative to `dotnet new install
./templates/App`/`./templates/Plugin` used for local template development.
[`.github/workflows/ci.yml`](.github/workflows/ci.yml) builds all three
package families (NuGet, npm, template pack) on every push/PR and uploads
them as workflow artifacts. Pushing a `v*` tag additionally publishes all
three to **GitHub Packages** (NuGet and npm, both scoped to this repo — npm
packages had to move from `@netvue` to `@gaetanvigner` for this, since
GitHub's npm registry only accepts scopes matching the repo owner) and
creates a GitHub Release with every package attached.

## Install

```bash
dotnet new install ./templates/App
dotnet new install ./templates/Plugin
```

Re-run the same command after editing template source to pick up changes
(`dotnet new install` on an already-installed path updates it in place).

## Use

```bash
# 0. One-time per machine — see packages/dotnet/README.md and packages/js/README.md
dotnet nuget add source "<repo-root>\artifacts\nuget" --name NetVueLocal
npm config set @gaetanvigner:registry http://127.0.0.1:4873 --location=global
cd <repo-root> && npm install && npm run registry   # leave running in its own terminal
cd <repo-root> && npm run publish:local

# 1. Scaffold the solution
dotnet new netvue-app -n Contoso.Billing -o ../Contoso.Billing
cd ../Contoso.Billing
dotnet build Contoso.Billing.slnx

# 2. Add a plugin — no parameters needed, it references NetVue.Core by
#    package id. It just has to land directly under plugins/.
dotnet new netvue-plugin -n Reports -o plugins/Reports
dotnet build plugins/Reports/Reports.csproj

# 3. Run — the host discovers plugins/Reports/ at startup
dotnet run --project Contoso.Billing.App
```

## Uninstall

```bash
dotnet new uninstall ./templates/App
dotnet new uninstall ./templates/Plugin
```

## Why this shape

- **One contract, two forms.** The question "module or plugin?" is not a
  design question, it is a packaging one, answered per feature and
  reversible: does this vary by site (plugin), or does it define the
  edition (module)? Code written as an `IAppModule` does not care. A
  feature toggle inside a module is just a setting the module reads; a
  feature that a site may not have at all is a plugin.
- **The composition is rebuildable.** The host composes the app (its
  services, every plugin, the manifest) at boot and again on
  `IAppLifecycle.ReloadAsync` — plugins disposed and their load contexts
  unloaded in between — so a configuration change takes effect without the
  process, the window or the server restarting. A safe mode composes with
  no plugin at all when one of them stops the normal start. See
  `templates/App/README.md`, "Lifecycle".
- **Plugins** (client-specific C# logic and screens that shouldn't live in the
  main codebase at all) are what this template is for: an isolated
  `AssemblyLoadContext` per plugin on the .NET side, a native `import()` of a
  standalone Vue bundle on the JS side, bridged by one `manifest.json` the
  host writes at startup and the shell reads before it mounts. No DLL/JS
  registry to maintain by hand — drop a built plugin folder into `plugins/`
  and restart.
