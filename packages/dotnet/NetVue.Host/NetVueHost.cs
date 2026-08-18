using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetVue.Core;
using Photino.NET.Server;

namespace NetVue.Host;

/// <summary>
/// Runs a NetVue app: opens a Photino window backed by a Kestrel static file server,
/// scans `plugins/` on a background thread while the window is already open (reporting
/// progress the Vue shell's startup overlay polls), and dispatches each plugin's backend
/// API calls through a single catch-all route. Call once from the app's own
/// `[STAThread] static void Main` — everything here is fixed "framework" behavior; only
/// <see cref="NetVueHostOptions"/> varies per app.
/// </summary>
public static class NetVueHost
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static void Run(NetVueHostOptions options)
    {
        // PhotinoServer.CreateStaticFileServer resolves its content/web root
        // relative to Directory.GetCurrentDirectory(), which is whatever
        // directory the process was launched from (varies: F5 in Visual
        // Studio, `dotnet run` from a different folder, double-clicking the
        // .exe). Anchoring it to this assembly's own folder makes wwwroot
        // resolution independent of how the app was launched.
        Directory.SetCurrentDirectory(AppContext.BaseDirectory);

        var progress = new StartupProgress();
        var apiModules = new ConcurrentDictionary<string, IAppModule>();
        // Populated by discovery below, read by the /plugin-settings endpoint
        // registered before RunAsync — same late-population pattern as
        // apiModules, and for the same reason (routes can't be added once
        // Kestrel is serving), so it needs the same concurrency-safe shape.
        var pluginSettings = new ConcurrentDictionary<string, IReadOnlyList<PluginSettingsSection>>();

        // One shared IServiceCollection for the whole process: the app's own
        // ConfigureServices registers first, so anything a plugin's
        // ConfigureServices later adds can depend on (constructor-inject)
        // the app's services and reuse the exact same singleton instances —
        // nothing gets built twice. See SwappableServiceProvider's doc
        // comment for why this can't just be `app.Services`.
        var services = new ServiceCollection();
        options.ConfigureServices?.Invoke(services);
        var appServices = new SwappableServiceProvider(services.BuildServiceProvider());

        var webApp = PhotinoServer.CreateStaticFileServer(options.Args, out string baseUrl);

        // Polled by the Vue shell's startup overlay while plugin discovery
        // below runs on a background thread. Deliberately plain HTTP, not a
        // message pushed into the native window: Photino's SendWebMessage
        // crashes when called from any thread other than the one blocked
        // inside PhotinoWindow.WaitForClose() (reproduced during
        // development), and discovery has to run concurrently with the
        // window being open for the overlay to be useful at all — see
        // StartupProgress's doc comment for the full story.
        webApp.MapGet("/startup-status", () => progress.Snapshot());

        // Two catch-all routes (one per verb) for every plugin's optional
        // backend API, registered once, upfront, before RunAsync(). Routes
        // added to a WebApplication AFTER RunAsync() has started do not take
        // effect for live requests — confirmed via testing — which matters
        // here because plugins are only known once discovery (below)
        // finishes, on a background thread, after this server is already
        // serving the startup overlay. So instead of registering a route per
        // plugin, these dispatch dynamically through apiModules, which
        // discovery populates as each plugin loads — no route-table change
        // needed for that, it's just a dictionary read per request.
        webApp.MapGet("/api/{plugin}/{*subPath}", (string plugin, string? subPath, HttpRequest request) =>
            DispatchToPluginAsync(apiModules, plugin, subPath, request));

        // POST exists so a plugin can own endpoints that take a body — the
        // side of a payment, print or order integration that can't be a query
        // string. Without it those endpoints had to live in the host app,
        // which meant the host held code for hardware only the plugin knows.
        webApp.MapPost("/api/{plugin}/{*subPath}", (string plugin, string? subPath, HttpRequest request) =>
            DispatchToPluginAsync(apiModules, plugin, subPath, request));

        // Every loaded plugin's settings schema, including plugins with no
        // client bundle (which never appear in manifest.json) — see
        // PluginSettingsManifest for why this isn't part of that file. The
        // host app's management screen reads this to render configuration for
        // plugins it knows nothing about at build time.
        webApp.MapGet("/plugin-settings", () => Results.Json(
            new PluginSettingsManifest([.. pluginSettings
                .Where(entry => entry.Value.Count > 0)
                .OrderBy(entry => entry.Key, StringComparer.Ordinal)
                .Select(entry => new PluginSettingsGroup(entry.Key, entry.Value))]),
            JsonOptions));

        // App-owned endpoints (this app's own presentation layer, as opposed
        // to a plugin's) — mapped last so they can freely use more specific
        // routes than the plugin catch-all above without route-ordering
        // surprises, but still before RunAsync() per the ordering constraint
        // noted on ConfigureApi's doc comment.
        options.ConfigureApi?.Invoke(webApp, appServices);

        webApp.RunAsync();

        string wwwroot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        _ = Task.Run(() => DiscoverPluginsAndWriteManifestAsync(
            wwwroot, progress, apiModules, pluginSettings, services, appServices));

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
    }

    /// <summary>
    /// Shared by the GET and POST catch-all routes: both do the same
    /// module lookup and hand off to <see cref="IAppModule.HandleApiRequestAsync"/>,
    /// differing only in whether there's a body to read.
    /// </summary>
    private static async Task<IResult> DispatchToPluginAsync(
        ConcurrentDictionary<string, IAppModule> apiModules, string plugin, string? subPath, HttpRequest request)
    {
        if (!apiModules.TryGetValue(plugin, out var module))
        {
            return Results.NotFound();
        }

        var body = "";
        if (HttpMethods.IsPost(request.Method))
        {
            using var reader = new StreamReader(request.Body);
            body = await reader.ReadToEndAsync();
        }

        var result = await module.HandleApiRequestAsync(new PluginApiRequest
        {
            Method = request.Method.ToUpperInvariant(),
            SubPath = subPath ?? "",
            Query = request.Query.ToDictionary(kv => kv.Key, kv => kv.Value.ToString()),
            Body = body,
        });

        return result is null ? Results.NotFound() : Results.Json(result, JsonOptions);
    }

    /// <summary>
    /// Scans the plugins directory, lets each plugin register its backend
    /// services, publishes each plugin's built Vue bundle under wwwroot so the
    /// static file server can reach it, and writes wwwroot/manifest.json for
    /// the Vue shell to fetch once startup is done.
    /// </summary>
    private static async Task DiscoverPluginsAndWriteManifestAsync(
        string wwwroot, StartupProgress progress, ConcurrentDictionary<string, IAppModule> apiModules,
        ConcurrentDictionary<string, IReadOnlyList<PluginSettingsSection>> pluginSettings,
        ServiceCollection services, SwappableServiceProvider appServices)
    {
        var publishedPluginsDir = Path.Combine(wwwroot, "plugins");
        if (Directory.Exists(publishedPluginsDir))
        {
            // Clear out anything published by a previous run so removed/renamed
            // plugins don't linger.
            Directory.Delete(publishedPluginsDir, recursive: true);
        }

        var pluginsRoot = PluginPathResolver.Resolve();
        // appServices, not a snapshot: it's the swappable provider, so a
        // plugin that stores it in UseServices and resolves lazily at request
        // time sees the fully composed container, including services
        // registered by plugins loaded after it.
        var loadedPlugins = await PluginLoader.LoadAllAsync(pluginsRoot, progress, appServices);

        var manifestEntries = new List<PluginManifestEntry>();

        foreach (var plugin in loadedPlugins)
        {
            plugin.Module.ConfigureServices(services);

            // Reachable at /api/{plugin.FolderName}/{subPath} — see the
            // catch-all route above and IAppModule.HandleApiRequestAsync.
            apiModules[plugin.FolderName] = plugin.Module;

            // Collected before the client-bundle check below, on purpose: a
            // plugin with no UI still has settings an operator must be able
            // to edit.
            pluginSettings[plugin.Module.Name] = plugin.Module.GetSettingsSections();

            if (!Directory.Exists(plugin.ClientDistPath))
            {
                Console.WriteLine($"Plugin '{plugin.Module.Name}' has no built client bundle at " +
                    $"'{plugin.ClientDistPath}' — run its client's `npm run build` first. Skipping.");
                continue;
            }

            var publishDir = Path.Combine(publishedPluginsDir, plugin.FolderName);
            CopyDirectory(plugin.ClientDistPath, publishDir);

            // Vite's library-mode build names extracted CSS "style.css" by
            // default — see PluginManifestEntry.StyleSheet's doc comment for
            // why this has to be tracked and loaded separately from the JS.
            var styleSheetPath = Path.Combine(plugin.ClientDistPath, "style.css");
            var styleSheetUrl = File.Exists(styleSheetPath)
                ? $"/plugins/{plugin.FolderName}/style.css"
                : null;

            manifestEntries.Add(new PluginManifestEntry(
                plugin.Module.Name,
                $"/plugins/{plugin.FolderName}/{plugin.Module.ClientEntryScript}",
                plugin.Module.GetRoutes(),
                styleSheetUrl));
        }

        // Rebuild once every plugin has had a chance to add to `services` —
        // this is the step that turns "the app's own services" into "the
        // app's services plus every plugin's", and it's the one PopinaKiosk2
        // (and any app relying on plugin-provided services, e.g. a payment
        // or loyalty provider) needs reported distinctly: dependency
        // composition can itself be non-trivial work, worth its own visible
        // tick on the startup overlay rather than being silently folded into
        // "Ready".
        progress.Report("Composing services");
        appServices.Swap(services.BuildServiceProvider());

        var manifest = new PluginManifest(manifestEntries);
        Directory.CreateDirectory(wwwroot);
        File.WriteAllText(
            Path.Combine(wwwroot, "manifest.json"),
            JsonSerializer.Serialize(manifest, JsonOptions));

        // Only after this point are manifest.json AND appServices guaranteed
        // to reflect every plugin above — that's why the Vue shell waits for
        // Done before fetching the manifest or making any real API call (see
        // the Client's startup/waitForStartup.ts).
        progress.Complete();
    }

    private static void CopyDirectory(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (var file in Directory.EnumerateFiles(sourceDir))
        {
            File.Copy(file, Path.Combine(destDir, Path.GetFileName(file)), overwrite: true);
        }
        foreach (var dir in Directory.EnumerateDirectories(sourceDir))
        {
            CopyDirectory(dir, Path.Combine(destDir, Path.GetFileName(dir)));
        }
    }
}
