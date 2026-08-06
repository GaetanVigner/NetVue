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
