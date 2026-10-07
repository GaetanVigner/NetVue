# NetVue .NET packages

- **NetVue.Core** — the plugin contract (`IAppModule`, `ModuleRoute`), the
  plugin loader (`PluginLoader`, `PluginLoadContext`, `PluginPathResolver`),
  the manifest types (`PluginManifest`), the startup-progress channel
  (`StartupProgress`), and the plugin-API dispatch mechanism
  (`IPluginApiBuilder`/`PluginApiBuilder`, `[PluginApi]`). Referenced by both
  a NetVue host app and every one of its plugins.
- **NetVue.Host** — the Photino + Kestrel host itself (`NetVueHost.Run(...)`):
  plugin discovery, manifest writing, the `/startup-status`,
  `/api/{plugin}/{*subPath}`, `/lifecycle` and `/events` endpoints, window
  creation, and the lifecycle (`NetVueRuntime`: one composition at boot,
  `ReloadAsync` to run it again with plugins unloaded in between, safe
  mode). `NetVueHost.StartHeadlessAsync` is the same host without a window.
  Referenced only by the host app project (`netvue-app`'s `*.App` project).

Core also carries what the lifecycle needs from every app: `IAppLifecycle`
(the contract an app resolves to ask for a reload), `ProviderRegistry<T>.Reset`
and `ProviderRegistries.ResetAll`, `AppEventBus.Clear`/`SubscribeAll`,
`PluginHandle.Unload`, and `StartupProgress.Reset`.

Both build as NuGet packages (`GeneratePackageOnBuild`), output to
`../../artifacts/nuget` (gitignored).

## Tests

`NetVue.Core.Tests` (xUnit) covers `PluginApiBuilder`/`[PluginApi]` dispatch
(via `IAppModule.HandleApiRequestAsync`, the actual public entry point),
`StartupProgress`, `PluginPathResolver`'s env-var override, and
`PluginLoader` — including a real `AssemblyLoadContext` load of a fake
plugin assembly (`NetVue.Core.Tests.FakePlugin`, a separate tiny project so
the loaded assembly has exactly one `IAppModule` implementation, unambiguous
for `PluginLoader`'s reflection scan):

```bash
dotnet test packages/dotnet/NetVue.Core.Tests
```

`NetVue.Host.Tests` covers the static file server, the JSON context, the
swappable provider, window configuration — and, through
`NetVueHost.StartHeadlessAsync` (the host without a window), the whole
lifecycle over real HTTP: boot, reload (registries emptied, background
services restarted, bus subscribers dropped, a real plugin re-initialised
from a fresh load context), the reload guard, safe mode and the fallback to
it, and the server-events channel. `NetVueHost.Run` itself — the window —
stays covered by the manual scaffold verification in the root README.

```bash
dotnet test packages/dotnet/NetVue.Host.Tests
```

## Local development (current setup)

There's no real feed yet, so packages are consumed from a **local folder
feed**, registered once per machine:

```bash
dotnet nuget add source "<repo-root>\artifacts\nuget" --name NetVueLocal
```

After that one-time step, any project anywhere on disk — including a
`netvue-app`/`netvue-plugin` scaffold created outside this repo — resolves
`NetVue.Core`/`NetVue.Host` with a plain `<PackageReference>`, no
project-local `NuGet.Config` and no path knowledge. That's the whole point
of registering the source at the machine level instead of per-project.

To rebuild a package after making changes:

```bash
dotnet build packages/dotnet/NetVue.Core -c Release
dotnet build packages/dotnet/NetVue.Host -c Release
```

Bump `<Version>` in the package's `.csproj` when you want consumers to pick
up a new build — NuGet won't re-resolve the same version+id from a source
once it's cached in `~/.nuget/packages`.

## Switching to a real feed later

Nothing in a scaffolded project needs to change. Point (or add) a NuGet
source at the real feed URL instead of the local folder — packages are
referenced by id/version only, never by source path, so this is purely a
machine/CI configuration change.
