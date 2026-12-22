using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using NetVue.Core;
using NetVue.Core.Tests.FakePlugin;
using Xunit;

namespace NetVue.Core.Tests;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class LifecycleCollection
{
    public const string Name = "lifecycle (process-wide state)";
}

/// <summary>
/// What the host's hot reload needs from NetVue.Core, pinned one by one:
/// registries that can be emptied, an event bus that can be emptied and
/// observed as a whole, a startup progress that can start over, and a plugin
/// handle whose load context can actually be unloaded.
///
/// Runs alone (see the collection definition below): ResetAll reaches every
/// live registry in the process, including the ones another test class is
/// asserting on at the same moment.
/// </summary>
[Collection(LifecycleCollection.Name)]
public class LifecycleCoreTests
{
    private interface IThing : IKeyedProvider;

    private sealed record Thing(string Key) : IThing
    {
        public string DisplayName => Key;
    }

    private sealed class ThingRegistry : ProviderRegistry<IThing>;

    [Fact]
    public void Registry_Reset_EmptiesEverything()
    {
        var registry = new ThingRegistry();
        registry.Register(new Thing("a"));
        registry.Register(new Thing("b"));

        registry.Reset();

        Assert.Empty(registry.All);
        Assert.Null(registry.Default);
        Assert.Null(registry.Get("a"));
    }

    [Fact]
    public void Registry_RegisterAfterReset_StartsFromScratch()
    {
        var registry = new ThingRegistry();
        registry.Register(new Thing("a"));
        registry.Reset();

        registry.Register(new Thing("b"));

        var only = Assert.Single(registry.All);
        Assert.Equal("b", only.Key);
        Assert.Equal("b", registry.Default?.Key);
    }

    [Fact]
    public void ProviderRegistries_ResetAll_ReachesEveryLiveRegistry()
    {
        var first = new ThingRegistry();
        var second = new ThingRegistry();
        first.Register(new Thing("a"));
        second.Register(new Thing("b"));

        var reset = ProviderRegistries.ResetAll();

        Assert.Empty(first.All);
        Assert.Empty(second.All);
        Assert.True(reset >= 2, $"expected at least the two registries of this test to be reset, got {reset}");
    }

    [Fact]
    public async Task EventBus_Clear_DropsEverySubscriber()
    {
        var bus = new AppEventBus();
        var calls = 0;
        bus.Subscribe("x", (_, _) => { calls++; return Task.CompletedTask; });
        bus.SubscribeAll((_, _) => { calls++; return Task.CompletedTask; });

        bus.Clear();
        await bus.PublishAsync("x");

        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task EventBus_SubscribeAll_SeesEveryEventName()
    {
        var bus = new AppEventBus();
        var seen = new List<string>();
        bus.SubscribeAll((e, _) => { seen.Add(e.Name); return Task.CompletedTask; });

        await bus.PublishAsync("first", 1);
        await bus.PublishAsync("second");

        Assert.Equal(["first", "second"], seen);
    }

    [Fact]
    public async Task EventBus_SubscribeAll_FailureIsContainedLikeAnyOther()
    {
        var bus = new AppEventBus();
        Exception? reported = null;
        bus.HandlerFailed += (_, e) => reported = e;
        bus.SubscribeAll((_, _) => throw new InvalidOperationException("boom"));

        await bus.PublishAsync("x");

        Assert.IsType<InvalidOperationException>(reported);
    }

    [Fact]
    public async Task EventBus_SubscribeAll_HandleUnsubscribes()
    {
        var bus = new AppEventBus();
        var calls = 0;
        var handle = bus.SubscribeAll((_, _) => { calls++; return Task.CompletedTask; });

        handle.Dispose();
        await bus.PublishAsync("x");

        Assert.Equal(0, calls);
    }

    [Fact]
    public void StartupProgress_Reset_StartsOverWithoutBeingDone()
    {
        var progress = new StartupProgress();
        progress.SetTotal(3);
        progress.Report("a");
        progress.Complete();

        progress.Reset("Rechargement…");
        var snapshot = progress.Snapshot();

        Assert.False(snapshot.Done);
        Assert.Equal(0, snapshot.Completed);
        Assert.Equal(1, snapshot.Total);
        Assert.Equal("Rechargement…", snapshot.Message);
    }

    [Fact]
    public void Discover_HandsBackAHandle_ThatUnloadsTheContext()
    {
        var root = CreateTempDir();
        try
        {
            CopyFakePluginAssembly(Path.Combine(root, "FakePlugin"));

            var weak = LoadAndUnload(root);

            // The handle releases the context; the runtime collects it once
            // nothing references its assemblies any more. A few GC passes are
            // the documented way to observe that.
            for (var i = 0; i < 10 && weak.IsAlive; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }

            Assert.False(weak.IsAlive, "the plugin's AssemblyLoadContext was not collected after Unload()");
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    // Kept out of the test body so no local keeps the context or module alive
    // while the GC runs — a stack slot is enough to defeat the assertion.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference LoadAndUnload(string root)
    {
        var discovered = PluginLoader.Discover(root);
        var plugin = Assert.Single(discovered);
        Assert.NotNull(plugin.Handle);

        var weak = plugin.Handle!.ContextForTests();
        plugin.Handle.Unload();
        return weak;
    }

    [Fact]
    public async Task LoadedPlugin_CarriesTheSameHandleAsDiscovery()
    {
        var root = CreateTempDir();
        try
        {
            CopyFakePluginAssembly(Path.Combine(root, "FakePlugin"));

            var discovered = PluginLoader.Discover(root);
            var loaded = await PluginLoader.InitializeAsync(discovered);

            Assert.Same(discovered[0].Handle, Assert.Single(loaded).Handle);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public async Task DisposeModuleAsync_PrefersAsyncDisposable_AndSwallowsNothingSilently()
    {
        var module = new DisposableModule();

        await PluginLoader.DisposeModuleAsync(module);

        Assert.True(module.AsyncDisposed);
        Assert.False(module.SyncDisposed);
    }

    [Fact]
    public async Task DisposeModuleAsync_ReportsAThrowingDisposer_InsteadOfPropagating()
    {
        var module = new ThrowingDisposableModule();

        var error = await PluginLoader.DisposeModuleAsync(module);

        Assert.NotNull(error);
        Assert.Contains("boom", error!.Message);
    }

    private sealed class DisposableModule : IAppModule, IAsyncDisposable, IDisposable
    {
        public bool AsyncDisposed;
        public bool SyncDisposed;
        public string Name => "Disposable";
        public string ClientEntryScript => "index.js";
        public IReadOnlyList<ModuleRoute> GetRoutes() => [];
        public void ConfigureServices(Microsoft.Extensions.DependencyInjection.IServiceCollection services) { }
        public ValueTask DisposeAsync() { AsyncDisposed = true; return ValueTask.CompletedTask; }
        public void Dispose() => SyncDisposed = true;
    }

    private sealed class ThrowingDisposableModule : IAppModule, IDisposable
    {
        public string Name => "Throwing";
        public string ClientEntryScript => "index.js";
        public IReadOnlyList<ModuleRoute> GetRoutes() => [];
        public void ConfigureServices(Microsoft.Extensions.DependencyInjection.IServiceCollection services) { }
        public void Dispose() => throw new InvalidOperationException("boom");
    }

    private static void CopyFakePluginAssembly(string pluginDir)
    {
        var binDir = Path.Combine(pluginDir, "bin");
        Directory.CreateDirectory(binDir);
        var sourceAssemblyPath = typeof(TestPluginModule).Assembly.Location;
        File.Copy(sourceAssemblyPath, Path.Combine(binDir, Path.GetFileName(sourceAssemblyPath)));
        var depsJsonPath = Path.ChangeExtension(sourceAssemblyPath, ".deps.json");
        if (File.Exists(depsJsonPath))
        {
            File.Copy(depsJsonPath, Path.Combine(binDir, Path.GetFileName(depsJsonPath)));
        }
    }

    private static string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "netvue-core-tests-" + Guid.NewGuid());
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDeleteDirectory(string path)
    {
        try { Directory.Delete(path, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
