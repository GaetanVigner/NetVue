using NetVue.Core;
using NetVue.Core.Tests.FakePlugin;
using Xunit;

namespace NetVue.Core.Tests;

public class PluginLoaderTests
{
    [Fact]
    public async Task LoadAllAsync_ReturnsEmpty_WhenRootDoesNotExist()
    {
        var missingRoot = Path.Combine(Path.GetTempPath(), "netvue-core-tests-missing-" + Guid.NewGuid());

        var loaded = await PluginLoader.LoadAllAsync(missingRoot);

        Assert.Empty(loaded);
    }

    [Fact]
    public async Task LoadAllAsync_ReturnsEmpty_WhenRootHasNoSubdirectories()
    {
        var root = CreateTempDir();
        try
        {
            var loaded = await PluginLoader.LoadAllAsync(root);
            Assert.Empty(loaded);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public async Task LoadAllAsync_Skips_PluginWithNoBinFolder()
    {
        var root = CreateTempDir();
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "NoBin"));
            var progress = new StartupProgress();

            var loaded = await PluginLoader.LoadAllAsync(root, progress);

            Assert.Empty(loaded);
            Assert.Contains("no build output", progress.Snapshot().Message);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public async Task LoadAllAsync_Skips_PluginWithEmptyBinFolder()
    {
        var root = CreateTempDir();
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "EmptyBin", "bin"));
            var progress = new StartupProgress();

            var loaded = await PluginLoader.LoadAllAsync(root, progress);

            Assert.Empty(loaded);
            Assert.Contains("no plugin assembly found", progress.Snapshot().Message);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public async Task LoadAllAsync_Skips_AssemblyWithNoIAppModuleImplementation()
    {
        var root = CreateTempDir();
        try
        {
            var binDir = Path.Combine(root, "NotAPlugin", "bin");
            Directory.CreateDirectory(binDir);

            // Any real .dll with no IAppModule implementation — NetVue.Core's
            // own assembly (Default-context-loaded already, but the loader
            // doesn't know that, it just tries to load-and-scan) fits.
            var sourcePath = typeof(ModuleRoute).Assembly.Location;
            File.Copy(sourcePath, Path.Combine(binDir, "NotAPlugin.dll"));

            var progress = new StartupProgress();
            var loaded = await PluginLoader.LoadAllAsync(root, progress);

            Assert.Empty(loaded);
            Assert.Contains("no IAppModule implementation", progress.Snapshot().Message);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public async Task LoadAllAsync_Loads_RealPluginAssembly_AndAwaitsInitializeAsync()
    {
        var root = CreateTempDir();
        try
        {
            var pluginDir = Path.Combine(root, "FakePlugin");
            var binDir = Path.Combine(pluginDir, "bin");
            Directory.CreateDirectory(binDir);

            // This test project's own compiled DLL contains TestPluginModule
            // (a real IAppModule) — copying it into a fake plugins/<name>/bin/
            // folder and pointing PluginLoader at it exercises the actual
            // AssemblyLoadContext/reflection/instantiation path, not just the
            // dispatch logic covered elsewhere. PluginLoadContext resolves
            // this copy's reference to NetVue.Core back to the already-loaded
            // Default-context assembly — the exact mechanism a real plugin's
            // own dependency resolution relies on — which is what makes the
            // reloaded TestPluginModule instance still assignable to this
            // test's own IAppModule/ModuleRoute types below.
            var sourceAssemblyPath = typeof(TestPluginModule).Assembly.Location;
            File.Copy(sourceAssemblyPath, Path.Combine(binDir, Path.GetFileName(sourceAssemblyPath)));

            var depsJsonPath = Path.ChangeExtension(sourceAssemblyPath, ".deps.json");
            if (File.Exists(depsJsonPath))
            {
                File.Copy(depsJsonPath, Path.Combine(binDir, Path.GetFileName(depsJsonPath)));
            }

            var progress = new StartupProgress();
            var loaded = await PluginLoader.LoadAllAsync(root, progress);

            var plugin = Assert.Single(loaded);
            Assert.Equal("FakePlugin", plugin.FolderName);
            Assert.Equal(TestPluginModule.InitializedName, plugin.Module.Name);
            Assert.Equal(Path.Combine(pluginDir, "client", "dist"), plugin.ClientDistPath);
            Assert.Contains($"Loaded {TestPluginModule.InitializedName}", progress.Snapshot().Message);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    /// <summary>
    /// The whole point of splitting LoadAllAsync into Discover +
    /// InitializeAsync: a caller (NetVueHost's two-phase startup) needs to
    /// call the first alone, do something else entirely (show a pre-launch
    /// screen, wait for an operator), and only later call the second — with
    /// NO plugin's InitializeAsync having run in between. TestPluginModule's
    /// own Name flips from NotInitializedName to InitializedName only once
    /// InitializeAsync has actually run, which is what makes that observable
    /// from outside its AssemblyLoadContext.
    /// </summary>
    [Fact]
    public async Task Discover_InstantiatesWithoutCallingInitializeAsync()
    {
        var root = CreateTempDir();
        try
        {
            var pluginDir = Path.Combine(root, "FakePlugin");
            CopyFakePluginAssembly(pluginDir);

            var discovered = PluginLoader.Discover(root);

            var plugin = Assert.Single(discovered);
            Assert.Equal(TestPluginModule.NotInitializedName, plugin.Module.Name);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    /// <summary>
    /// The other half: InitializeAsync, called later against Discover's own
    /// result, still completes initialisation exactly as LoadAllAsync's
    /// single combined pass always has.
    /// </summary>
    [Fact]
    public async Task InitializeAsync_GivenAPriorDiscoverResult_StillInitialisesEachPlugin()
    {
        var root = CreateTempDir();
        try
        {
            var pluginDir = Path.Combine(root, "FakePlugin");
            CopyFakePluginAssembly(pluginDir);

            var discovered = PluginLoader.Discover(root);
            var loaded = await PluginLoader.InitializeAsync(discovered);

            var plugin = Assert.Single(loaded);
            Assert.Equal(TestPluginModule.InitializedName, plugin.Module.Name);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    /// <summary>
    /// The bug this pins: InitializeAsync used to run for every discovered
    /// plugin regardless of activation, with the activation check applied
    /// only afterwards to decide whether to expose the plugin's routes and
    /// UI. That gated visibility, not existence — a plugin an operator had
    /// switched off (a mock payment provider, say) still registered itself
    /// into whatever shared registry its InitializeAsync touches, and could
    /// still be picked up and used for real. TestPluginModule's own Name
    /// flips from NotInitializedName to InitializedName only once
    /// InitializeAsync has actually run, which is what makes "was this
    /// initialised at all" observable from outside its AssemblyLoadContext.
    /// </summary>
    [Fact]
    public async Task LoadAllAsync_DoesNotCallInitializeAsync_WhenThePluginIsDisabled()
    {
        var root = CreateTempDir();
        try
        {
            var pluginDir = Path.Combine(root, "FakePlugin");
            CopyFakePluginAssembly(pluginDir);

            var progress = new StartupProgress();
            var settings = new Dictionary<string, string>
            {
                // The setting key the framework derives from the module's OWN
                // Name, which — before InitializeAsync runs — is
                // TestPluginModule.NotInitializedName.
                [PluginActivation.SettingKey(TestPluginModule.NotInitializedName)] = "0",
            };

            var loaded = await PluginLoader.LoadAllAsync(root, progress, readActivationSettings: () => settings);

            var plugin = Assert.Single(loaded);
            Assert.Equal(TestPluginModule.NotInitializedName, plugin.Module.Name);
            Assert.Contains("désactivé", progress.Snapshot().Message);
            Assert.DoesNotContain($"Loaded {TestPluginModule.InitializedName}", progress.Snapshot().Message);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    /// <summary>
    /// The other half of the pin above: an explicitly ENABLED plugin still
    /// gets initialised exactly as before, once a readActivationSettings
    /// function is actually wired up (not merely omitted, which the existing
    /// "AndAwaitsInitializeAsync" test already covers).
    /// </summary>
    [Fact]
    public async Task LoadAllAsync_StillCallsInitializeAsync_WhenThePluginIsExplicitlyEnabled()
    {
        var root = CreateTempDir();
        try
        {
            var pluginDir = Path.Combine(root, "FakePlugin");
            CopyFakePluginAssembly(pluginDir);

            var progress = new StartupProgress();
            var settings = new Dictionary<string, string>
            {
                [PluginActivation.SettingKey(TestPluginModule.NotInitializedName)] = "1",
            };

            var loaded = await PluginLoader.LoadAllAsync(root, progress, readActivationSettings: () => settings);

            var plugin = Assert.Single(loaded);
            Assert.Equal(TestPluginModule.InitializedName, plugin.Module.Name);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    /// <summary>Same copy performed by the two tests above and the pre-existing "AndAwaitsInitializeAsync" test.</summary>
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

    // Loading a plugin assembly into a collectible AssemblyLoadContext keeps
    // its file handle open on Windows until that context is unloaded and
    // garbage-collected — PluginLoader never does either (plugins stay
    // loaded for the app's lifetime by design), so a test that loaded a real
    // assembly can't reliably delete it right after. Best-effort cleanup;
    // leftover temp files are harmless and get swept up with the OS temp
    // directory eventually.
    private static void TryDeleteDirectory(string path)
    {
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
