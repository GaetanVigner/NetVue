using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NetVue.Core;
using NetVue.Engine.Tests.StaticPlugin;

namespace NetVue.Engine.Tests;

/// <summary>
/// One plugin failing to compose costs that plugin only — the rest of the app
/// comes up. Found in Any360Launcher, where a module built against an
/// assembly the host did not ship threw from ConfigureServices and the
/// launcher started with no modules at all.
/// </summary>
public sealed class CompositionFailureTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("netvue-compose-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    public sealed class Marker;

    /// <summary>Registers a service, then throws: neither may survive.</summary>
    public sealed class ThrowingModule : IAppModule
    {
        public string Name => "Throwing";

        public string ClientEntryScript => "index.js";

        public IReadOnlyList<ModuleRoute> GetRoutes() => [];

        public void ConfigureServices(IServiceCollection services)
        {
            services.AddSingleton(new Marker());
            throw new FileNotFoundException("Could not load file or assembly 'Missing.Dependency'.");
        }

        public IReadOnlyList<PluginSettingsSection> GetSettingsSections() => [];
    }

    /// <summary>No client bundle by design.</summary>
    public sealed class BackendOnlyModule : IAppModule
    {
        public string Name => "BackendOnly";

        public string ClientEntryScript => "";

        public IReadOnlyList<ModuleRoute> GetRoutes() => [];

        public void ConfigureServices(IServiceCollection services) { }

        public void MapApi(IPluginApiBuilder api) => api.MapGet("ping", _ => new { pong = true });
    }

    private NetVueEngine Compose(bool withThrowing = true)
    {
        var bundle = Directory.CreateDirectory(Path.Combine(_root, "wwwroot", "plugins", "Good"));
        File.WriteAllText(Path.Combine(bundle.FullName, "index.js"), "export default {}");

        var engine = new NetVueEngine(new NetVueEngineOptions
        {
            ContentRoot = _root,
            PluginSource = NetVuePluginSource.Static,
            StaticPlugins =
            [
                .. withThrowing ? [new StaticPluginRegistration("Throwing", () => new ThrowingModule())] : Array.Empty<StaticPluginRegistration>(),
                new StaticPluginRegistration("Good", () => new StaticTestModule()),
                new StaticPluginRegistration("BackendOnly", () => new BackendOnlyModule()),
            ],
        });
        engine.Start();
        return engine;
    }

    private static JsonElement Json(NetVueResponse? response) => JsonDocument.Parse(response!.Body).RootElement;

    [Fact]
    public async Task A_plugin_throwing_in_ConfigureServices_is_skipped_and_the_others_still_compose()
    {
        var engine = Compose();
        await engine.Composition.WaitAsync(TimeSpan.FromSeconds(10));

        var status = Json(await engine.HandleAsync(new NetVueRequest { Method = "GET", Path = "/startup-status" }));
        Assert.True(status.GetProperty("done").GetBoolean());
        Assert.NotEqual("Startup failed", status.GetProperty("message").GetString());

        var manifest = Json(await engine.HandleAsync(new NetVueRequest { Method = "GET", Path = "/manifest.json" }));
        var names = manifest.GetProperty("plugins").EnumerateArray().Select(p => p.GetProperty("name").GetString()).ToList();
        Assert.Equal(["StaticTest"], names);

        Assert.Equal(404, (await engine.HandleAsync(new NetVueRequest { Method = "GET", Path = "/api/Throwing/anything" }))!.StatusCode);
        Assert.Equal(200, (await engine.HandleAsync(new NetVueRequest { Method = "GET", Path = "/api/BackendOnly/ping" }))!.StatusCode);

        // Staged registrations: what the failing plugin added before throwing is gone too.
        Assert.Null(engine.Services.GetService(typeof(Marker)));
    }

    [Fact]
    public async Task A_backend_only_plugin_is_served_without_a_missing_bundle_warning()
    {
        var output = new StringWriter();
        var previous = Console.Out;
        Console.SetOut(output);
        try
        {
            var engine = Compose(withThrowing: false);
            await engine.Composition.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            Console.SetOut(previous);
        }

        Assert.DoesNotContain("'BackendOnly' has no built client bundle", output.ToString());
    }
}
