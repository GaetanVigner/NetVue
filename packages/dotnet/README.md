# NetVue .NET packages

- **NetVue.Core** — the plugin contract (`IAppModule`, `ModuleRoute`), the
  plugin loader (`PluginLoader`, `PluginLoadContext`, `PluginPathResolver`),
  the manifest types (`PluginManifest`), the startup-progress channel
  (`StartupProgress`), and the plugin-API dispatch mechanism
  (`IPluginApiBuilder`/`PluginApiBuilder`, `[PluginApi]`). Referenced by both
  a NetVue host app and every one of its plugins.
  It also ships **NetVue.Core.Generators** (in `analyzers/`), a source
  generator every project referencing NetVue.Core gets for free: it writes
  each plugin's `[PluginApi]` bindings and JSON collection shapes at compile
  time, and — in a project setting `<NetVueStaticPlugins>true</NetVueStaticPlugins>`
  — the list of plugins compiled into the app (`StaticPluginCatalog`). That is
  what lets the same plugin code run under NativeAOT. `NetVueJson` is the
  AOT-safe JSON used for plugin payloads there.
- **NetVue.Engine** — everything an app *does*, with the transport taken out:
  plugin discovery (from a `plugins/` folder or compiled in), activation, the
  manifest, the built-in endpoints (`/startup-status`, `/plugin-activation`,
  `/plugin-health`, `/plugin-settings`, `/background-services`, `/launch`)
  and the plugin API (`/api/{plugin}/{*subPath}`), all behind one
  `NetVueEngine.HandleAsync(NetVueRequest)`. App routes that should work on
  every transport go through `ConfigureRoutes` (`INetVueRouteBuilder`).
  NativeAOT-compatible (`IsAotCompatible`).
- **NetVue.Host** — the Photino + Kestrel transport (`NetVueHost.Run(...)`):
  serves the shell's static files, hands every other request to the engine,
  opens the window. Unchanged API for existing apps (`ConfigureApi` still
  takes the ASP.NET Core `WebApplication`). Referenced only by the host app
  project (`netvue-app`'s `*.App` project).
- **NetVue.Host.Tauri** — the Tauri transport: the app, its plugins and NetVue
  compile into one NativeAOT shared library that the generic Rust shell
  ([`packages/tauri/netvue-shell`](../tauri/netvue-shell)) loads in-process
  and calls through five C functions (generated into the app assembly) for
  every `netvue://` request. No Kestrel, no port, no .NET runtime to install.
  Plugins are listed with `<NetVuePlugin Include="…" />`; the app's options
  come from one `[NetVueTauriApp]` method. See
  [`samples/DemoApp`](../../samples/DemoApp/README.md#running-it-in-tauri-nativeaot).

All build as NuGet packages (`GeneratePackageOnBuild`), output to
`../../artifacts/nuget` (gitignored), in dependency order: Core → Engine →
Host / Host.Tauri, each consuming the previous one from that local feed.

No access to the private `photino-enhanced` feed? `-p:NetVueUpstreamPhotino=true`
builds NetVue.Host against upstream Photino.NET instead — fine for local
development, never for a release (it lacks the fork's Windows heap fix).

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
