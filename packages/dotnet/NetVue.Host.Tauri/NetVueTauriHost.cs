using System.Text;
using NetVue.Engine;
using NetVue.Host;

namespace NetVue.Host.Tauri;

/// <summary>
/// The .NET side of a NetVue app running in a Tauri shell.
///
/// **The shape.** The app, its plugins and NetVue compile to ONE NativeAOT
/// shared library (<c>.dll</c>/<c>.so</c>/<c>.dylib</c>). The Tauri shell — a
/// small, generic Rust program (packages/tauri/netvue-shell) — loads it
/// in-process, asks it for the window (Window.json), registers a
/// <c>netvue://</c> custom protocol, and hands every request on that protocol
/// to <see cref="NativeExports"/>. Compared with NetVue.Host there is no
/// Kestrel, no TCP port, no second process and no .NET runtime to install;
/// the WebView is the platform's own, managed by Tauri's installer.
///
/// **What the app writes.** Only its options, from one method marked
/// <see cref="NetVueTauriAppAttribute"/> (there is no Main in a library); the
/// generated netvue_start calls it:
///
/// <code>
/// [NetVueTauriApp]
/// internal static NetVueEngineOptions Configure() =&gt; new()
/// {
///     ConfigureServices = services =&gt; ...,
///     ConfigureRoutes = (routes, services) =&gt; ...,
/// };
/// </code>
///
/// Plugins are composed statically (see NetVue.Core's StaticPluginCatalog):
/// referencing a plugin project with <c>&lt;NetVuePlugin Include="…" /&gt;</c>
/// is what installs it, and this package's build targets copy its Vue bundle
/// to <c>wwwroot/plugins/{name}</c> next to the library.
/// </summary>
public static class NetVueTauriHost
{
    private static readonly Lock Gate = new();
    private static NetVueEngineOptions? _configured;
    private static NetVueEngine? _engine;
    private static NetVueStaticFiles? _staticFiles;

    private static readonly IReadOnlyDictionary<string, string> CrossOriginHeaders = new Dictionary<string, string>
    {
        // See NetVueHostOptions.CrossOriginIsolated for why these three.
        ["Cross-Origin-Opener-Policy"] = "same-origin",
        ["Cross-Origin-Embedder-Policy"] = "require-corp",
        ["Cross-Origin-Resource-Policy"] = "cross-origin",
    };

    /// <summary>
    /// Sets the app's options. The generated netvue_start calls this with the
    /// result of the app's [NetVueTauriApp] method, just before starting the
    /// engine; calling it by hand earlier works too. <see cref="NetVueEngineOptions.ContentRoot"/> and
    /// <see cref="NetVueEngineOptions.PluginSource"/> are overridden — the shell
    /// says where the app lives, and a NativeAOT library can only compose its
    /// plugins statically.
    /// </summary>
    public static void Configure(NetVueEngineOptions options)
    {
        lock (Gate)
        {
            _configured = options;
        }
    }

    /// <summary>The running engine, once the shell has started it.</summary>
    public static NetVueEngine? Engine => _engine;

    internal static void Start(string contentRoot)
    {
        lock (Gate)
        {
            if (_engine is not null)
            {
                return;
            }

            var app = _configured ?? new NetVueEngineOptions();
            var options = new NetVueEngineOptions
            {
                ContentRoot = contentRoot,
                WebRoot = app.WebRoot,
                PluginSource = NetVuePluginSource.Static,
                StaticPlugins = app.StaticPlugins,
                WriteManifestFile = false,
                ConfigureServices = app.ConfigureServices,
                ConfigureRoutes = app.ConfigureRoutes,
                ActivationStore = app.ActivationStore,
                BackgroundServices = app.BackgroundServices,
                TwoPhaseStartup = app.TwoPhaseStartup,
                ConfigureServicesOnLaunch = app.ConfigureServicesOnLaunch,
                BackgroundServicesOnLaunch = app.BackgroundServicesOnLaunch,
                ConfigureWindow = app.ConfigureWindow,
                CrossOriginIsolated = app.CrossOriginIsolated,
            };

            var engine = new NetVueEngine(options);
            _staticFiles = new NetVueStaticFiles(engine.WebRoot);
            engine.Start();
            _engine = engine;
        }
    }

    internal static WindowSpec WindowSpec() =>
        (_engine ?? throw new InvalidOperationException("netvue_start was not called.")).LoadWindowSpec();

    /// <summary>
    /// One request: the engine's routes first, then the static files, then 404.
    /// Blocking on purpose — the shell calls this from a worker thread of its
    /// own, never from the WebView's.
    /// </summary>
    internal static NetVueResponse Handle(NetVueRequest request)
    {
        var engine = _engine ?? throw new InvalidOperationException("netvue_start was not called.");
        NetVueResponse response;
        try
        {
            response = engine.HandleAsync(request).GetAwaiter().GetResult()
                ?? ServeStatic(request)
                ?? Unrouted;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"[netvue] {request.Method} {request.Path} failed: {e}");
            response = NetVueResponse.Problem(e.Message, 500);
        }

        return engine.Options.CrossOriginIsolated
            ? new NetVueResponse
            {
                StatusCode = response.StatusCode,
                ContentType = response.ContentType,
                Body = response.Body,
                Headers = response.Headers is null
                    ? CrossOriginHeaders
                    : response.Headers.Concat(CrossOriginHeaders).ToDictionary(p => p.Key, p => p.Value),
            }
            : response;
    }

    /// <summary>
    /// Set by the shell (NETVUE_DEV_SERVER, e.g. http://localhost:5173) while
    /// developing the Vue shell: the app's own files then come from Vite,
    /// with hot reload, instead of the built wwwroot.
    /// </summary>
    private static readonly bool DevServer =
        !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NETVUE_DEV_SERVER"));

    /// <summary>
    /// What nothing here answered. The header tells the shell it may try its
    /// dev server — as opposed to a route that answered 404 on purpose.
    /// </summary>
    private static readonly NetVueResponse Unrouted = new()
    {
        StatusCode = 404,
        ContentType = "text/plain; charset=utf-8",
        Headers = new Dictionary<string, string> { ["X-NetVue-Unrouted"] = "1" },
    };

    /// <summary>
    /// The built shell and plugin bundles — or, under a dev server, only the
    /// plugin bundles: a stale built index.html must not shadow Vite's.
    /// </summary>
    private static NetVueResponse? ServeStatic(NetVueRequest request) =>
        DevServer && !request.Path.StartsWith("/plugins/", StringComparison.OrdinalIgnoreCase)
            ? null
            : _staticFiles!.TryServe(request);

    internal static void Stop()
    {
        NetVueEngine? engine;
        lock (Gate)
        {
            engine = _engine;
            _engine = null;
        }

        engine?.StopAsync().GetAwaiter().GetResult();
    }

    internal static string FormatHeaders(IReadOnlyDictionary<string, string>? headers)
    {
        if (headers is null || headers.Count == 0)
        {
            return "";
        }

        var sb = new StringBuilder();
        foreach (var (name, value) in headers)
        {
            sb.Append(name).Append(": ").Append(value).Append('\n');
        }

        return sb.ToString();
    }
}
