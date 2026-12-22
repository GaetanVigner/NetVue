using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NetVue.Core;
using NetVue.Core.Tests.FakePlugin;

namespace NetVue.Host.Tests;

/// <summary>
/// The host's lifecycle, exercised end to end over HTTP against the headless
/// host: boot, reload, safe mode, the guard, and what a reload actually
/// releases. These are the behaviours an application's "Apply" button and a
/// kiosk's unattended restart depend on.
///
/// One collection, not parallel: ProviderRegistries.ResetAll and
/// AppEventBus.Instance are process-wide, and two hosts reloading at once
/// would reset each other's registries.
/// </summary>
[Collection(HostCollection.Name)]
public class LifecycleTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed record Lifecycle(string State, int Generation, DateTimeOffset? LastReloadAt, string? LastReloadReason);

    private sealed record Startup(string Message, int Completed, int Total, bool Done);

    private sealed record Reload(bool Accepted, string? DeniedReason);

    [Fact]
    public async Task Boots_ToRunning_WithNoPlugins()
    {
        using var dirs = new TempDirs();
        await using var app = await NetVueHost.StartHeadlessAsync(Options(dirs));
        await app.Ready;
        using var http = new HttpClient { BaseAddress = new Uri(app.BaseUrl) };

        var startup = await http.GetFromJsonAsync<Startup>("/startup-status", Json);
        var lifecycle = await http.GetFromJsonAsync<Lifecycle>("/lifecycle", Json);

        Assert.True(startup!.Done);
        Assert.Equal("Running", lifecycle!.State);
        Assert.Equal(1, lifecycle.Generation);
        Assert.True(File.Exists(Path.Combine(dirs.WebRoot, "manifest.json")));
    }

    [Fact]
    public async Task Reload_RunsTheCompositionAgain_AndIncrementsTheGeneration()
    {
        using var dirs = new TempDirs();
        var compositions = 0;
        await using var app = await NetVueHost.StartHeadlessAsync(Options(dirs, configureServices: _ => compositions++));
        await app.Ready;
        using var http = new HttpClient { BaseAddress = new Uri(app.BaseUrl) };

        var response = await http.PostAsJsonAsync("/lifecycle/reload", new { reason = "test" });
        var lifecycle = await http.GetFromJsonAsync<Lifecycle>("/lifecycle", Json);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, compositions);
        Assert.Equal("Running", lifecycle!.State);
        Assert.Equal(2, lifecycle.Generation);
        Assert.Equal("test", lifecycle.LastReloadReason);
        Assert.NotNull(lifecycle.LastReloadAt);
    }

    [Fact]
    public async Task Reload_IsRefused_WhenTheApplicationGuardSaysSo()
    {
        using var dirs = new TempDirs();
        await using var app = await NetVueHost.StartHeadlessAsync(Options(dirs, reloadGuard: () => "Une transaction est en cours."));
        await app.Ready;
        using var http = new HttpClient { BaseAddress = new Uri(app.BaseUrl) };

        var response = await http.PostAsJsonAsync("/lifecycle/reload", new { reason = "test" });
        var body = await response.Content.ReadFromJsonAsync<Reload>(Json);
        var lifecycle = await http.GetFromJsonAsync<Lifecycle>("/lifecycle", Json);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.False(body!.Accepted);
        Assert.Equal("Une transaction est en cours.", body.DeniedReason);
        Assert.Equal(1, lifecycle!.Generation);
    }

    /// <summary>
    /// The defect a reset exists to prevent: the app's composition registers
    /// a provider; without emptying the registry between compositions, the
    /// second run would leave two.
    /// </summary>
    [Fact]
    public async Task Reload_DoesNotAccumulateProviders_AcrossCompositions()
    {
        using var dirs = new TempDirs();
        var registry = new ThingRegistry();
        await using var app = await NetVueHost.StartHeadlessAsync(Options(dirs, configureServices: _ => registry.Register(new Thing("from-compose"))));
        await app.Ready;

        await app.Lifecycle.ReloadAsync("test");

        Assert.Single(registry.All);
    }

    [Fact]
    public async Task Reload_RestartsTheApplicationsBackgroundServices()
    {
        using var dirs = new TempDirs();
        var service = new CountingService();
        await using var app = await NetVueHost.StartHeadlessAsync(Options(dirs, backgroundServices: [service]));
        await app.Ready;
        // Start hands the loop to the thread pool; Ready does not wait for
        // the loop to have actually begun.
        await WaitUntilAsync(() => service.Runs == 1);

        await app.Lifecycle.ReloadAsync("test");

        await WaitUntilAsync(() => service.Runs == 2);
        Assert.Equal(1, service.Cancellations);
    }

    [Fact]
    public async Task Reload_RebuildsFactoryServices_FromTheNewContainer()
    {
        using var dirs = new TempDirs();
        var built = new List<CountingService>();
        await using var app = await NetVueHost.StartHeadlessAsync(Options(dirs, backgroundServicesFactory: services =>
            {
                Assert.NotNull(services.GetService<IAppLifecycle>());
                var service = new CountingService();
                built.Add(service);
                return [service];
            }));
        await app.Ready;

        await app.Lifecycle.ReloadAsync("test");

        Assert.Equal(2, built.Count);
        Assert.Equal(1, built[0].Cancellations);
        await WaitUntilAsync(() => built[1].Runs == 1);
    }

    [Fact]
    public async Task Reload_DropsEventBusSubscribers_MadeByThePreviousComposition()
    {
        using var dirs = new TempDirs();
        var calls = 0;
        await using var app = await NetVueHost.StartHeadlessAsync(Options(dirs, configureServices: _ => AppEventBus.Instance.Subscribe("ping", (_, _) => { calls++; return Task.CompletedTask; })));
        await app.Ready;

        await app.Lifecycle.ReloadAsync("test");
        await AppEventBus.Instance.PublishAsync("ping");

        // One subscriber (the new composition's), not two.
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Reload_ReinitialisesARealPlugin_FromAFreshLoadContext()
    {
        using var dirs = new TempDirs();
        dirs.StageFakePlugin();
        await using var app = await NetVueHost.StartHeadlessAsync(Options(dirs));
        await app.Ready;
        using var http = new HttpClient { BaseAddress = new Uri(app.BaseUrl) };

        var before = await http.GetStringAsync("/plugin-activation");
        await app.Lifecycle.ReloadAsync("test");
        var after = await http.GetStringAsync("/plugin-activation");
        var lifecycle = await http.GetFromJsonAsync<Lifecycle>("/lifecycle", Json);

        Assert.Contains(TestPluginModule.InitializedName, before);
        Assert.Contains(TestPluginModule.InitializedName, after);
        Assert.Equal(2, lifecycle!.Generation);
    }

    [Fact]
    public async Task Reload_PublishesReloadingThenReloaded_OnTheServerEventsChannel()
    {
        using var dirs = new TempDirs();
        await using var app = await NetVueHost.StartHeadlessAsync(Options(dirs));
        await app.Ready;
        using var http = new HttpClient { BaseAddress = new Uri(app.BaseUrl) };

        using var stream = await http.GetStreamAsync("/events");
        using var reader = new StreamReader(stream);
        await ReadUntilAsync(reader, ": connected");

        await app.Lifecycle.ReloadAsync("test");

        // lifecycle.state frames interleave (one per state change); the two
        // the shell acts on must both arrive, in this order.
        var first = await ReadUntilAsync(reader, "event: lifecycle.reload");
        var second = await ReadUntilAsync(reader, "event: lifecycle.reload");

        Assert.Equal("event: lifecycle.reloading", first);
        Assert.Equal("event: lifecycle.reloaded", second);
    }

    [Fact]
    public async Task SafeMode_ComposesWithoutInitialisingPlugins_AndReloadLeavesIt()
    {
        using var dirs = new TempDirs();
        dirs.StageFakePlugin();
        await using var app = await NetVueHost.StartHeadlessAsync(Options(dirs, safeMode: true));
        await app.Ready;
        using var http = new HttpClient { BaseAddress = new Uri(app.BaseUrl) };

        var lifecycle = await http.GetFromJsonAsync<Lifecycle>("/lifecycle", Json);
        var activation = await http.GetStringAsync("/plugin-activation");
        Assert.Equal("SafeMode", lifecycle!.State);
        // Discovered — its switch and settings are visible — but never
        // initialised: the name a plugin only takes after InitializeAsync is
        // absent.
        Assert.Contains(TestPluginModule.NotInitializedName, activation);
        Assert.DoesNotContain(TestPluginModule.InitializedName, activation);

        await app.Lifecycle.ReloadAsync("operator fixed the configuration");

        lifecycle = await http.GetFromJsonAsync<Lifecycle>("/lifecycle", Json);
        activation = await http.GetStringAsync("/plugin-activation");
        Assert.Equal("Running", lifecycle!.State);
        Assert.Contains(TestPluginModule.InitializedName, activation);
    }

    [Fact]
    public async Task SafeMode_IsTakenFromTheCommandLine_WhenNotSetExplicitly()
    {
        using var dirs = new TempDirs();
        await using var app = await NetVueHost.StartHeadlessAsync(Options(dirs, args: ["--safe-mode"]));
        await app.Ready;

        Assert.Equal(LifecycleState.SafeMode, app.Lifecycle.State);
    }

    [Fact]
    public async Task AFailingComposition_FallsBackToSafeMode_InsteadOfLeavingNoScreen()
    {
        using var dirs = new TempDirs();
        var attempts = 0;
        await using var app = await NetVueHost.StartHeadlessAsync(Options(dirs,
            // Throws the first time only: the fallback composition must get a
            // working composition root, as a real application's would be once
            // the plugin that broke it is no longer initialised.
            configureServices: _ => { if (attempts++ == 0) throw new InvalidOperationException("boom"); }));
        await app.Ready;
        using var http = new HttpClient { BaseAddress = new Uri(app.BaseUrl) };

        var startup = await http.GetFromJsonAsync<Startup>("/startup-status", Json);
        var lifecycle = await http.GetFromJsonAsync<Lifecycle>("/lifecycle", Json);

        Assert.True(startup!.Done);
        Assert.Equal("SafeMode", lifecycle!.State);
        Assert.Contains("boom", lifecycle.LastReloadReason);
    }

    [Fact]
    public async Task TheLifecycle_IsResolvableFromTheComposedContainer()
    {
        using var dirs = new TempDirs();
        await using var app = await NetVueHost.StartHeadlessAsync(Options(dirs));
        await app.Ready;

        var lifecycle = app.Services.GetService<IAppLifecycle>();

        Assert.Same(app.Lifecycle, lifecycle);
    }

    // ---- helpers --------------------------------------------------------------

    private static NetVueHostOptions Options(
        TempDirs dirs,
        Action<IServiceCollection>? configureServices = null,
        Func<string?>? reloadGuard = null,
        IReadOnlyList<IBackgroundService>? backgroundServices = null,
        Func<IServiceProvider, IReadOnlyList<IBackgroundService>>? backgroundServicesFactory = null,
        bool? safeMode = null,
        string[]? args = null) => new()
    {
        Args = args ?? [],
        PluginsRoot = dirs.Plugins,
        WebRoot = dirs.WebRoot,
        ConfigureServices = configureServices,
        ReloadGuard = reloadGuard,
        BackgroundServices = backgroundServices ?? [],
        BackgroundServicesFactory = backgroundServicesFactory,
        SafeMode = safeMode,
    };

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("Condition not met within 5 s.");
            }

            await Task.Delay(10);
        }
    }

    private static async Task<string> ReadUntilAsync(StreamReader reader, string prefix)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            var line = await reader.ReadLineAsync(timeout.Token);
            if (line is null)
            {
                throw new EndOfStreamException("The event stream ended before '" + prefix + "' arrived.");
            }

            if (line.StartsWith(prefix, StringComparison.Ordinal))
            {
                return line;
            }
        }
    }

    private interface IThing : IKeyedProvider;

    private sealed record Thing(string Key) : IThing
    {
        public string DisplayName => Key;
    }

    private sealed class ThingRegistry : ProviderRegistry<IThing>;

    private sealed class CountingService : IBackgroundService
    {
        public int Runs;
        public int Cancellations;
        public string Name => "counting";

        public async Task RunAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Runs);
            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                Interlocked.Increment(ref Cancellations);
                throw;
            }
        }
    }

    private sealed class TempDirs : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "netvue-host-tests-" + Guid.NewGuid());
        public string Plugins => Path.Combine(Root, "plugins");
        public string WebRoot => Path.Combine(Root, "wwwroot");

        public TempDirs()
        {
            Directory.CreateDirectory(Plugins);
            Directory.CreateDirectory(WebRoot);
        }

        public void StageFakePlugin()
        {
            var binDir = Path.Combine(Plugins, "FakePlugin", "bin");
            Directory.CreateDirectory(binDir);
            var source = typeof(TestPluginModule).Assembly.Location;
            File.Copy(source, Path.Combine(binDir, Path.GetFileName(source)));
            var deps = Path.ChangeExtension(source, ".deps.json");
            if (File.Exists(deps))
            {
                File.Copy(deps, Path.Combine(binDir, Path.GetFileName(deps)));
            }
        }

        public void Dispose()
        {
            // Best effort: a plugin assembly loaded into a collectible context
            // keeps its file open until the context is collected.
            try { Directory.Delete(Root, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class HostCollection
{
    public const string Name = "host (process-wide state)";
}
