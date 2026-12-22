using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using NetVue.Core;

namespace NetVue.Host.Tests;

/// <summary>
/// A compile-time module (<see cref="NetVueHostOptions.Modules"/>) goes
/// through the same pipeline as a plugin found on disk: it configures
/// services on every composition, appears in the settings, health and
/// activation endpoints, serves its API through the dispatch AND through
/// its own minimal-API endpoints, and its background service starts from
/// the final container. Switched off, it is unreachable in every way.
/// </summary>
[Collection(HostCollection.Name)]
public class InProcessModuleTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed class Counter
    {
        public int Value { get; set; }
    }

    private sealed class Greeter(string name, bool canBeDisabled) : IAppModule, IEndpointModule, IDisposable
    {
        private IServiceProvider? _services;

        public int Compositions { get; private set; }

        public int Initialised { get; private set; }

        public int Disposed { get; private set; }

        public bool LoopRan { get; private set; }

        public string Name => name;

        public bool CanBeDisabled => canBeDisabled;

        public string ClientEntryScript => "";

        public IReadOnlyList<ModuleRoute> GetRoutes() => [];

        public void ConfigureServices(IServiceCollection services)
        {
            Compositions++;
            services.AddSingleton(new Counter { Value = Compositions });
        }

        public void UseServices(IServiceProvider services) => _services = services;

        public Task InitializeAsync()
        {
            Initialised++;
            return Task.CompletedTask;
        }

        public IReadOnlyList<PluginSettingsSection> GetSettingsSections() =>
            [new("greeter", "Greeter", [new PluginSettingField("GREETER_NAME", "Name", Default: "world")])];

        public Task<PluginHealth> CheckHealthAsync() => Task.FromResult(PluginHealth.Healthy("in-process"));

        public void MapApi(IPluginApiBuilder api) => api.MapGet("hello", _ => new { hello = "dispatched" });

        public void MapEndpoints(IEndpointRouteBuilder app, IServiceProvider services) =>
            app.MapGet("/api/greeter/counter", () => Results.Json(new { value = services.GetRequiredService<Counter>().Value }));

        public IReadOnlyList<IBackgroundService> GetBackgroundServices() =>
            [new DeferredBackgroundService("greeter.loop", () => new Loop(this, _services!))];

        public void Dispose() => Disposed++;

        private sealed class Loop(Greeter owner, IServiceProvider services) : IBackgroundService
        {
            public string Name => "greeter.loop";

            public Task RunAsync(CancellationToken cancellationToken)
            {
                // Resolving here proves the loop was built against the final container.
                _ = services.GetRequiredService<Counter>();
                owner.LoopRan = true;
                return Task.CompletedTask;
            }
        }
    }

    private sealed class Store : IPluginActivationStore
    {
        public Dictionary<string, string> Values { get; } = new(StringComparer.OrdinalIgnoreCase);

        public IReadOnlyDictionary<string, string> Read() => Values;

        public void Write(string key, string value) => Values[key] = value;
    }

    private sealed class Dirs : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "netvue-inprocess-tests-" + Guid.NewGuid());

        public string Plugins => Path.Combine(Root, "plugins");

        public string WebRoot => Path.Combine(Root, "wwwroot");

        public Dirs()
        {
            Directory.CreateDirectory(Plugins);
            Directory.CreateDirectory(WebRoot);
        }

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); } catch (IOException) { }
        }
    }

    private sealed record Activation(string Plugin, string State, bool CanBeDisabled);

    private sealed record Health(string Plugin, string State, string Reason);

    private sealed record Group(string Plugin, List<PluginSettingsSection> Sections);

    private sealed record Manifest(List<Group> Plugins);

    private static NetVueHostOptions Options(Dirs dirs, IReadOnlyList<IAppModule> modules, Store store) => new()
    {
        Args = [],
        PluginsRoot = dirs.Plugins,
        WebRoot = dirs.WebRoot,
        Modules = modules,
        ActivationStore = store,
    };

    [Fact]
    public async Task A_compile_time_module_is_a_plugin_in_every_endpoint_and_composes_on_every_reload()
    {
        using var dirs = new Dirs();
        var greeter = new Greeter("Greeter", canBeDisabled: false);
        await using var app = await NetVueHost.StartHeadlessAsync(Options(dirs, [greeter], new Store()));
        await app.Ready;
        using var http = new HttpClient { BaseAddress = new Uri(app.BaseUrl) };

        var activation = await http.GetFromJsonAsync<List<Activation>>("/plugin-activation", Json);
        Assert.Contains(activation!, a => a.Plugin == "Greeter" && a.State == "Enabled" && !a.CanBeDisabled);

        var health = await http.GetFromJsonAsync<List<Health>>("/plugin-health", Json);
        Assert.Contains(health!, h => h.Plugin == "Greeter" && h.State == "Healthy");

        var settings = await http.GetFromJsonAsync<Manifest>("/plugin-settings", Json);
        Assert.Contains(settings!.Plugins, g => g.Plugin == "Greeter" && g.Sections.Single().Key == "greeter");

        var dispatched = await http.GetFromJsonAsync<JsonElement>("/api/Greeter/hello", Json);
        Assert.Equal("dispatched", dispatched.GetProperty("hello").GetString());

        var counter = await http.GetFromJsonAsync<JsonElement>("/api/greeter/counter", Json);
        Assert.Equal(1, counter.GetProperty("value").GetInt32());
        Assert.Equal(1, greeter.Initialised);
        Assert.True(greeter.LoopRan, "the deferred background service ran against the final container");

        var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(dirs.WebRoot, "manifest.json")));
        Assert.DoesNotContain("Greeter", manifest.RootElement.ToString(), StringComparison.Ordinal);

        await app.Lifecycle.ReloadAsync("test");
        await app.Ready;
        counter = await http.GetFromJsonAsync<JsonElement>("/api/greeter/counter", Json);
        Assert.Equal(2, counter.GetProperty("value").GetInt32());
        Assert.Equal(2, greeter.Compositions);
        Assert.Equal(1, greeter.Disposed);
    }

    [Fact]
    public async Task A_module_switched_off_is_unreachable_and_comes_back_after_a_reload()
    {
        using var dirs = new Dirs();
        var greeter = new Greeter("Optional", canBeDisabled: true);
        var store = new Store();
        store.Write(PluginActivation.SettingKey("Optional"), "0");
        await using var app = await NetVueHost.StartHeadlessAsync(Options(dirs, [greeter], store));
        await app.Ready;
        using var http = new HttpClient { BaseAddress = new Uri(app.BaseUrl) };

        Assert.Equal(0, greeter.Compositions);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/api/greeter/counter")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/api/Optional/hello")).StatusCode);
        var activation = await http.GetFromJsonAsync<List<Activation>>("/plugin-activation", Json);
        Assert.Contains(activation!, a => a.Plugin == "Optional" && a.State == "DisabledByOperator" && a.CanBeDisabled);
        var settings = await http.GetFromJsonAsync<Manifest>("/plugin-settings", Json);
        Assert.Contains(settings!.Plugins, g => g.Plugin == "Optional");

        var switched = await http.PostAsJsonAsync("/plugin-activation", new { plugin = "Optional", enable = true });
        Assert.Equal(HttpStatusCode.OK, switched.StatusCode);
        await app.Lifecycle.ReloadAsync("test");
        await app.Ready;

        Assert.Equal(1, greeter.Compositions);
        var counter = await http.GetFromJsonAsync<JsonElement>("/api/greeter/counter", Json);
        Assert.Equal(1, counter.GetProperty("value").GetInt32());
    }
}
