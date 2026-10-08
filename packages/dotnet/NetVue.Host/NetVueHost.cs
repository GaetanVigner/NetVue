using System.Collections.Frozen;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using NetVue.Core;

namespace NetVue.Host;

/// <summary>
/// Runs a NetVue app: opens a Photino window backed by a Kestrel static file
/// server, composes the application (its services, every plugin, the
/// manifest) on a background thread while the window is already open, and
/// keeps it composable for the life of the process — a hot reload tears the
/// composition down and builds it again without the window or the server
/// ever closing (see <see cref="IAppLifecycle"/>).
///
/// Call <see cref="Run"/> once from the app's own `[STAThread] static void
/// Main`. <see cref="StartHeadlessAsync"/> is the same host without the
/// window, for integration tests and tooling.
/// </summary>
public static class NetVueHost
{
    // NetVueJsonContext.Default first: the source-generated fast path for the
    // handful of shapes this host itself serializes (manifest.json,
    // /startup-status, /plugin-health, /plugin-settings, /lifecycle). Falls
    // through to reflection (DefaultJsonTypeInfoResolver) for everything
    // else, which is required, not incidental — DispatchToPluginAsync
    // serializes whatever object a plugin's own handler returns, and the
    // server-to-client channel serializes whatever payload an event carries.
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        TypeInfoResolver = JsonTypeInfoResolver.Combine(NetVueJsonContext.Default, new DefaultJsonTypeInfoResolver()),
    };

    public static void Run(NetVueHostOptions options)
    {
        // Kestrel resolves its content/web root relative to
        // Directory.GetCurrentDirectory(), which is whatever directory the
        // process was launched from (varies: F5 in Visual Studio, `dotnet run`
        // from a different folder, double-clicking the .exe). Anchoring it to
        // this assembly's own folder makes wwwroot resolution independent of
        // how the app was launched.
        Directory.SetCurrentDirectory(AppContext.BaseDirectory);

        var runtime = new NetVueRuntime(options, JsonOptions);
        var webApp = BuildServer(options, runtime, out var baseUrl);

        webApp.RunAsync();

        // The first composition, on a background thread: the window below
        // opens at once on the shell's startup overlay, which polls
        // /startup-status until this is done.
        _ = Task.Run(runtime.BootAsync);

        string appUrl = options.IsDebugMode ? options.DebugServerUrl : $"{baseUrl}/index.html";
        Console.WriteLine($"Serving Vue app at {appUrl}");

        // Window.json (if present, next to this app's .exe) provides the
        // defaults; ConfigureWindow — if the app set one — runs after, so it
        // always wins for whatever it touches. See WindowSpec's doc comment
        // for why neither of these know anything about Photino: window
        // creation itself is delegated to an IWindowRuntime (PhotinoWindowRuntime
        // today), the one seam that would need a new implementation if the
        // underlying windowing library ever changes.
        var windowSpec = WindowConfigLoader.Load();
        options.ConfigureWindow?.Invoke(windowSpec);

        IWindowRuntime windowRuntime = new PhotinoWindowRuntime();
        windowRuntime.Run(windowSpec, appUrl); // Starts the application event loop

        // The window has closed, so the app is going. Tear the composition
        // down — background services cancelled and given a bounded moment to
        // finish, modules disposed — see BackgroundServiceHost.StopTimeout.
        //
        // GetAwaiter().GetResult() rather than an async Main: Run() must stay
        // synchronous because it is called from a [STAThread] entry point, and
        // this is the last statement in the process either way.
        runtime.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    /// <summary>
    /// The host without a window: the same server, routes, composition and
    /// lifecycle as <see cref="Run"/>, reachable over HTTP at
    /// <see cref="NetVueHeadlessApp.BaseUrl"/>. For integration tests, end-to-end
    /// test runners and tooling. Returns once the server listens; await
    /// <see cref="NetVueHeadlessApp.Ready"/> for the first composition.
    /// </summary>
    public static async Task<NetVueHeadlessApp> StartHeadlessAsync(NetVueHostOptions options)
    {
        var runtime = new NetVueRuntime(options, JsonOptions);
        var webApp = BuildServer(options, runtime, out var baseUrl);

        await webApp.StartAsync().ConfigureAwait(false);
        var ready = Task.Run(runtime.BootAsync);

        return new NetVueHeadlessApp(baseUrl, runtime, webApp, ready);
    }

    private static WebApplication BuildServer(NetVueHostOptions options, NetVueRuntime runtime, out string baseUrl)
    {
        // Our own Kestrel host rather than PhotinoServer.CreateStaticFileServer.
        // See NetVueStaticFileServer for the measurements: about 11 MB of working
        // set and a third of the startup time, from using the slim builder and
        // not registering logging providers nothing in this host writes to.
        var webApp = NetVueStaticFileServer.Create(options.Args, out baseUrl, options.CrossOriginIsolated, options.WebRoot);

        // Polled by the Vue shell's startup overlay while composition runs on
        // a background thread. Deliberately plain HTTP, not a message pushed
        // into the native window: Photino's SendWebMessage crashes when called
        // from any thread other than the one blocked inside WaitForClose()
        // (reproduced during development) — see StartupProgress.
        webApp.MapGet("/startup-status", () => runtime.Progress.Snapshot());

        // The server-to-client channel. See ServerEvents.
        webApp.MapGet("/events", runtime.Events.ServeAsync);

        webApp.MapGet("/lifecycle", () => Results.Json(runtime.Report(), JsonOptions));

        // "Apply": the operator changed something and wants it to take effect.
        // 409 with the application's own words when its guard says not now.
        webApp.MapPost("/lifecycle/reload", async (ReloadRequest? request, CancellationToken cancellationToken) =>
        {
            var result = await runtime.ReloadAsync(request?.Reason ?? "requested over HTTP", cancellationToken)
                .ConfigureAwait(false);
            return result.Accepted
                ? Results.Json(result, JsonOptions)
                : Results.Json(result, JsonOptions, statusCode: StatusCodes.Status409Conflict);
        });

        // One catch-all route covering every verb IPluginApiBuilder supports,
        // for every plugin's optional backend API, registered once, upfront,
        // before the server starts. Routes added to a WebApplication AFTER it
        // has started do not take effect for live requests — confirmed via
        // testing — which matters here because plugins are only known once
        // composition finishes, on a background thread, after this server is
        // already serving the startup overlay. So instead of registering a
        // route per plugin, this dispatches dynamically through the current
        // composition's modules.
        //
        // One MapMethods call rather than one Map* call per verb: a single
        // route with several accepted methods, not several competing routes
        // for the route matcher to consider. No OPTIONS: see
        // IPluginApiBuilder's doc comment for why that one is a
        // host/CORS-middleware concern, not a plugin endpoint's.
        webApp.MapMethods(
            "/api/{plugin}/{*subPath}",
            ["GET", "HEAD", "POST", "PUT", "PATCH", "DELETE"],
            (string plugin, string? subPath, HttpRequest request) =>
                DispatchToPluginAsync(runtime, plugin, subPath, request));

        // What the settings screen reads to draw each plugin's switch and its
        // state. Served even for disabled plugins: hiding a switched-off plugin
        // here would leave no way to switch it back on.
        webApp.MapGet("/plugin-activation", () => Results.Json(
            runtime.Activation.Values
                .OrderBy(a => a.Plugin, StringComparer.Ordinal)
                .Select(a => new PluginActivationReport(
                    a.Plugin, a.State.ToString(), a.CanBeDisabled, a.BlockedBy))
                .ToArray(),
            JsonOptions));

        // The dry run. An operator sees what a switch would take with it BEFORE
        // confirming, which is the whole reason this is a separate call rather
        // than a side effect of the write below.
        webApp.MapGet("/plugin-activation/impact", (string plugin, bool enable) => Results.Json(
            PluginActivation.PreviewChange(runtime.Installed, runtime.ReadActivationSettings(), plugin, enable),
            JsonOptions));

        // Writes ONE key — the operator's own decision. The dependents follow
        // by derivation, never by writing their keys too: see
        // NetVue.Core's PluginActivation on why cascading by write destroys
        // choices that cannot then be recovered.
        webApp.MapPost("/plugin-activation", (PluginActivationChange change) =>
        {
            if (options.ActivationStore is null)
            {
                return Results.Problem("No activation store is configured.", statusCode: 501);
            }

            var impact = PluginActivation.PreviewChange(
                runtime.Installed, runtime.ReadActivationSettings(), change.Plugin, change.Enable);
            if (!impact.Allowed)
            {
                return Results.Problem(
                    $"'{change.Plugin}' cannot be switched {(change.Enable ? "on" : "off")}.", statusCode: 409);
            }

            options.ActivationStore.Write(
                PluginActivation.SettingKey(change.Plugin), change.Enable ? "1" : "0");
            runtime.Activation = PluginActivation.Resolve(runtime.Installed, runtime.ReadActivationSettings());

            // Takes effect on the next composition: POST /lifecycle/reload, or
            // the shell's own "Apply". Said plainly here rather than pretended
            // otherwise — a plugin bundle already imported cannot be
            // un-registered from a running page.
            return Results.Json(new { applied = true, reloadRequired = true, impact }, JsonOptions);
        });

        // What is actually running in the background, and what failed. A cache
        // that silently stopped refreshing is otherwise invisible: the screens
        // keep serving the last data they had, looking entirely healthy.
        webApp.MapGet("/background-services", () => Results.Json(
            runtime.BackgroundStatus.Select(BackgroundServiceReport.From).ToArray(), JsonOptions));

        // Asked repeatedly by the shell, not once at startup: a plugin's health
        // changes while the app runs — a roll empties, a terminal is unplugged
        // — which is exactly what distinguishes this from InitializeAsync.
        //
        // Every plugin is probed in parallel and each failure is contained: one
        // plugin that hangs or throws must not deny the operator the state of
        // all the others.
        webApp.MapGet("/plugin-health", async () =>
        {
            var probes = runtime.ApiModules.Values.Select(async module =>
            {
                try
                {
                    var health = await module.CheckHealthAsync().ConfigureAwait(false);
                    return new PluginHealthReport(module.Name, health.State.ToString(), health.Reason, health.IsUsable);
                }
                catch (Exception e)
                {
                    // Unknown, not Unavailable: a plugin that cannot answer is
                    // not thereby broken, and treating it as broken would
                    // disable it on the strength of our own failure.
                    return new PluginHealthReport(module.Name, nameof(PluginHealthState.Unknown), e.Message, true);
                }
            });

            var reports = await Task.WhenAll(probes).ConfigureAwait(false);
            return Results.Json(reports.OrderBy(r => r.Plugin, StringComparer.Ordinal).ToArray(), JsonOptions);
        });

        // Every loaded plugin's settings schema, including plugins with no
        // client bundle (which never appear in manifest.json) — see
        // PluginSettingsManifest for why this isn't part of that file.
        webApp.MapGet("/plugin-settings", () => Results.Json(
            new PluginSettingsManifest([.. runtime.SettingsModules
                .Select(entry => new PluginSettingsGroup(entry.Key, DescribeSettings(entry.Value)))
                .Where(group => group.Sections.Count > 0)
                .OrderBy(group => group.Plugin, StringComparer.Ordinal)]),
            JsonOptions));

        // Compile-time modules' own minimal APIs (IEndpointModule): mapped
        // once, here, behind a filter that answers 404 while the module is
        // switched off. Handlers resolve through runtime.Services, which
        // always points at the current composition. Plugins from disk keep
        // the dispatched MapApi: a mapped delegate would pin their load
        // context across reloads.
        foreach (var module in options.Modules)
        {
            if (module is not IEndpointModule endpoints)
            {
                continue;
            }

            var name = module.Name;
            var group = webApp.MapGroup(string.Empty);
            group.AddEndpointFilter(async (context, next) =>
                runtime.IsActive(name) ? await next(context).ConfigureAwait(false) : Results.NotFound());
            endpoints.MapEndpoints(group, runtime.Services);
        }

        // App-owned endpoints (this app's own presentation layer, as opposed
        // to a plugin's) — mapped last so they can freely use more specific
        // routes than the plugin catch-all above without route-ordering
        // surprises, but still before the server starts.
        options.ConfigureApi?.Invoke(webApp, runtime.Services);

        return webApp;
    }

    /// <summary>The body of <c>POST /lifecycle/reload</c>.</summary>
    public sealed record ReloadRequest(string? Reason);

    /// <summary>
    /// Shared by every verb the catch-all route answers: all of them do the
    /// same module lookup and hand off to
    /// <see cref="IAppModule.HandleApiRequestAsync"/>, differing only in
    /// whether there's a body to read.
    /// </summary>
    private static async Task<IResult> DispatchToPluginAsync(
        NetVueRuntime runtime, string plugin, string? subPath, HttpRequest request)
    {
        if (runtime.State == LifecycleState.Reloading)
        {
            // Said explicitly: the plugin may well exist, it is simply between
            // two compositions. The shell is reloading its page anyway.
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }

        if (!runtime.ApiModules.TryGetValue(plugin, out var module))
        {
            return Results.NotFound();
        }

        var result = await module.HandleApiRequestAsync(new PluginApiRequest
        {
            Method = request.Method.ToUpperInvariant(),
            SubPath = subPath ?? "",
            Query = ToQueryDictionary(request.Query),
            // The bytes that arrived, not a string built from them. See
            // PluginApiRequest.BodyUtf8 for why: a StreamReader here produced a
            // UTF-16 string that ReadJson<T> then transcoded straight back to
            // UTF-8, so the same body existed in three representations per
            // write request. Measured in NetVue.Benchmarks'
            // RequestBodyBenchmarks.
            BodyUtf8 = RequestMayHaveBody(request.Method)
                ? await ReadBodyUtf8Async(request)
                : ReadOnlyMemory<byte>.Empty,
        });

        return result is null ? Results.NotFound() : Results.Json(result, JsonOptions);
    }

    /// <summary>
    /// The request body as the bytes it arrived as, in one exactly-sized array.
    ///
    /// Exactly-sized rather than a pooled buffer on purpose. A rented array
    /// would have to be returned once the handler finishes, and nothing stops a
    /// plugin from holding on to the <see cref="PluginApiRequest"/> past that
    /// point — a handler that stashes the request for later, or an async
    /// handler whose continuation outlives the dispatch. Returning a buffer
    /// still referenced elsewhere corrupts whatever rents it next, silently,
    /// which is a far worse trade than one array per write request.
    /// </summary>
    private static async Task<ReadOnlyMemory<byte>> ReadBodyUtf8Async(HttpRequest request)
    {
        if (request.ContentLength is { } length)
        {
            if (length == 0)
            {
                return ReadOnlyMemory<byte>.Empty;
            }

            var buffer = new byte[length];
            await request.Body.ReadExactlyAsync(buffer).ConfigureAwait(false);
            return buffer;
        }

        using var copy = new MemoryStream();
        await request.Body.CopyToAsync(copy).ConfigureAwait(false);
        return copy.ToArray();
    }

    // GET and HEAD are the only two verbs in IPluginApiBuilder's supported
    // set that never carry a body (see its doc comment) — everything else
    // (POST/PUT/PATCH/DELETE) is read. Internal, not private, so
    // NetVue.Host.Tests can pin this decision down per verb without standing
    // up a real Kestrel server, same reasoning as ToQueryDictionary.
    internal static bool RequestMayHaveBody(string method) =>
        !HttpMethods.IsGet(method) && !HttpMethods.IsHead(method);

    // A GET with no query string is the common case (most plugin endpoints
    // in samples/DemoApp take none), so it's worth not allocating for: the
    // shared empty FrozenDictionary costs nothing per request, versus LINQ's
    // ToDictionary allocating a fresh (even if empty) Dictionary every time.
    private static readonly IReadOnlyDictionary<string, string> EmptyQuery = FrozenDictionary<string, string>.Empty;

    // Internal (not private) so NetVue.Host.Tests can exercise it directly.
    internal static IReadOnlyDictionary<string, string> ToQueryDictionary(IQueryCollection query)
    {
        if (query.Count == 0)
        {
            return EmptyQuery;
        }

        var result = new Dictionary<string, string>(query.Count);
        foreach (var pair in query)
        {
            result[pair.Key] = pair.Value.ToString();
        }

        return result;
    }

    /// <summary>
    /// A plugin's settings sections, or none if asking it threw.
    ///
    /// GetSettingsSections is called per request rather than once at startup,
    /// so it runs plugin code while an operator is looking at the settings
    /// screen. A plugin that enumerates printers, reads a template off disk or
    /// otherwise touches the outside world can fail there, and one plugin
    /// having a bad day must not blank out every other plugin's settings — the
    /// operator may well be opening the screen precisely to fix it.
    /// </summary>
    internal static IReadOnlyList<PluginSettingsSection> DescribeSettings(IAppModule module)
    {
        try
        {
            return module.GetSettingsSections();
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"Plugin '{module.Name}' failed to describe its settings: {e.Message}");
            return [];
        }
    }
}

/// <summary>
/// A running host without a window — what <see cref="NetVueHost.StartHeadlessAsync"/>
/// returns. Dispose it to stop the server and tear the composition down.
/// </summary>
public sealed class NetVueHeadlessApp : IAsyncDisposable
{
    private readonly NetVueRuntime _runtime;
    private readonly WebApplication _webApp;

    internal NetVueHeadlessApp(string baseUrl, NetVueRuntime runtime, WebApplication webApp, Task ready)
    {
        BaseUrl = baseUrl;
        _runtime = runtime;
        _webApp = webApp;
        Ready = ready;
    }

    /// <summary>e.g. <c>http://localhost:8000</c>.</summary>
    public string BaseUrl { get; }

    /// <summary>Completes when the first composition has finished (Running or SafeMode).</summary>
    public Task Ready { get; }

    public IAppLifecycle Lifecycle => _runtime;

    /// <summary>Always the current composition's container.</summary>
    public IServiceProvider Services => _runtime.Services;

    public async ValueTask DisposeAsync()
    {
        await _runtime.DisposeAsync().ConfigureAwait(false);
        await _webApp.StopAsync().ConfigureAwait(false);
        await _webApp.DisposeAsync().ConfigureAwait(false);
    }
}
