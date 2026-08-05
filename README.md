# NetVueTemplate

`dotnet new` templates for a **Photino.NET + Vue 3** desktop app with a
runtime plugin system: standard feature toggles for things baked into the
main codebase, plus a real C#/Vue plugin loader for client-specific
screens and logic that shouldn't live in the shared solution at all.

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
- [`packages/js`](packages/js) — `@netvue/client` (the host shell:
  `createNetVueClient`, extension points, the vue/vue-router-sharing import
  map) and `@netvue/plugin-sdk` (the `PluginHost` type, a plugin's Vite
  config helper). npm packages, referenced the same way.

No public feed yet — both package READMEs cover the one-time local setup
(a machine-registered NuGet source, `npm link`) that makes scaffolded
projects resolve them regardless of where they live on disk.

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
cd packages/js/netvue-plugin-sdk && npm install && npm run build && npm link && cd -
cd packages/js/netvue-client && npm install && npm link @netvue/plugin-sdk && npm run build && npm link && cd -

# 1. Scaffold the solution
dotnet new netvue-app -n Contoso.Billing -o ../Contoso.Billing
cd ../Contoso.Billing
npm link "<repo-root>\packages\js\netvue-client" --prefix Contoso.Billing.Client
dotnet build Contoso.Billing.slnx

# 2. Add a plugin — no parameters needed, it references NetVue.Core by
#    package id. It just has to land directly under plugins/.
dotnet new netvue-plugin -n Reports -o plugins/Reports
npm link "<repo-root>\packages\js\netvue-plugin-sdk" --prefix plugins/Reports/client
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

- **Feature toggles** (turning a standard, already-shared-codebase feature on
  or off per client) don't need any of this — that's just a flag read from
  config/license and an `if` in the UI. This template doesn't model that; add
  a settings/license service to the App project for it if you need one.
- **Plugins** (client-specific C# logic and screens that shouldn't live in the
  main codebase at all) are what this template is for: an isolated
  `AssemblyLoadContext` per plugin on the .NET side, a native `import()` of a
  standalone Vue bundle on the JS side, bridged by one `manifest.json` the
  host writes at startup and the shell reads before it mounts. No DLL/JS
  registry to maintain by hand — drop a built plugin folder into `plugins/`
  and restart.
