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

        // One catch-all route for every plugin's optional backend API,
        // registered once, upfront, before RunAsync(). Routes added to a
        // WebApplication AFTER RunAsync() has started do not take effect for
        // live requests — confirmed via testing — which matters here because
        // plugins are only known once discovery (below) finishes, on a
        // background thread, after this server is already serving the
        // startup overlay. So instead of registering a route per plugin,
        // this single route dispatches dynamically through apiModules, which
        // discovery populates as each plugin loads — no route-table change
        // needed for that, it's just a dictionary read per request.
        webApp.MapGet("/api/{plugin}/{*subPath}", async (string plugin, string? subPath, HttpRequest request) =>
        {
            if (!apiModules.TryGetValue(plugin, out var module))
            {
                return Results.NotFound();
            }

            var query = request.Query.ToDictionary(kv => kv.Key, kv => kv.Value.ToString());
            var result = await module.HandleApiRequestAsync(subPath ?? "", query);
            return result is null ? Results.NotFound() : Results.Json(result, JsonOptions);
        });

        webApp.RunAsync();

        string wwwroot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        _ = Task.Run(() => DiscoverPluginsAndWriteManifestAsync(wwwroot, progress, apiModules));

        string appUrl = options.IsDebugMode ? options.DebugServerUrl : $"{baseUrl}/index.html";
        Console.WriteLine($"Serving Vue app at {appUrl}");

        // Window.config (if present, next to this app's .exe) provides the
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
    /// Scans the plugins directory, lets each plugin register its backend
    /// services, publishes each plugin's built Vue bundle under wwwroot so the
    /// static file server can reach it, and writes wwwroot/manifest.json for
    /// the Vue shell to fetch once startup is done.
    /// </summary>
    private static async Task DiscoverPluginsAndWriteManifestAsync(
        string wwwroot, StartupProgress progress, ConcurrentDictionary<string, IAppModule> apiModules)
    {
        var publishedPluginsDir = Path.Combine(wwwroot, "plugins");
        if (Directory.Exists(publishedPluginsDir))
        {
            // Clear out anything published by a previous run so removed/renamed
            // plugins don't linger.
            Directory.Delete(publishedPluginsDir, recursive: true);
        }

        var pluginsRoot = PluginPathResolver.Resolve();
        var loadedPlugins = await PluginLoader.LoadAllAsync(pluginsRoot, progress);

        var services = new ServiceCollection();
        var manifestEntries = new List<PluginManifestEntry>();

        foreach (var plugin in loadedPlugins)
        {
            plugin.Module.ConfigureServices(services);

            // Reachable at /api/{plugin.FolderName}/{subPath} — see the
            // catch-all route above and IAppModule.HandleApiRequestAsync.
            apiModules[plugin.FolderName] = plugin.Module;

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

        // The built service provider is available here for wiring plugin
        // backend services into future IPC/local API handlers, e.g.:
        // var provider = services.BuildServiceProvider();

        var manifest = new PluginManifest(manifestEntries);
        Directory.CreateDirectory(wwwroot);
        File.WriteAllText(
            Path.Combine(wwwroot, "manifest.json"),
            JsonSerializer.Serialize(manifest, JsonOptions));

        // Only after this point is manifest.json guaranteed to reflect every
        // plugin above — that's why the Vue shell waits for Done before
        // fetching it (see the Client's startup/waitForStartup.ts).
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
