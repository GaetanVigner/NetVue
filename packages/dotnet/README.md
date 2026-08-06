# NetVue .NET packages

- **NetVue.Core** — the plugin contract (`IAppModule`, `ModuleRoute`), the
  plugin loader (`PluginLoader`, `PluginLoadContext`, `PluginPathResolver`),
  the manifest types (`PluginManifest`), the startup-progress channel
  (`StartupProgress`), and the plugin-API dispatch mechanism
  (`IPluginApiBuilder`/`PluginApiBuilder`, `[PluginApi]`). Referenced by both
  a NetVue host app and every one of its plugins.
- **NetVue.Host** — the Photino + Kestrel host itself (`NetVueHost.Run(...)`):
  plugin discovery, manifest writing, the `/startup-status` and
  `/api/{plugin}/{*subPath}` endpoints, window creation. Referenced only by
  the host app project (`netvue-app`'s `*.App` project).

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

`NetVue.Host` isn't unit tested — `NetVueHost.Run` opens a real Photino
window and blocks on it, which isn't something to spin up in a test run.
It's covered instead by the manual end-to-end scaffold verification
described in the root README (`dotnet new netvue-app` into a temp dir,
build, run, hit the API). Pulling its plugin-discovery/manifest logic out
into something unit-testable without Photino would be a reasonable follow-up
if this needs tighter coverage later.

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
