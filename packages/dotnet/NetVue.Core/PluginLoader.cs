namespace NetVue.Core;

/// <summary>A successfully loaded plugin: its C# module instance plus where its built Vue bundle lives on disk.</summary>
public sealed record LoadedPlugin(string FolderName, IAppModule Module, string ClientDistPath);

/// <summary>
/// Scans a plugins directory and loads every subfolder that looks like a plugin.
/// Expected layout per plugin, matching what the netvue-plugin template produces:
///   plugins/&lt;FolderName&gt;/bin/&lt;FolderName&gt;.dll
///   plugins/&lt;FolderName&gt;/client/dist/...
/// No manifest or registration file is required — dropping a built plugin folder
/// in is enough. Each attempt is also a lightweight integrity check: a plugin
/// whose assembly fails to load, that has no IAppModule implementation, or
/// whose InitializeAsync() throws, is skipped (logged, and reported via
/// progress if provided) rather than crashing the host.
/// </summary>
public static class PluginLoader
{
    /// <param name="pluginsRoot">Directory whose subfolders are scanned.</param>
    /// <param name="progress">Optional startup-overlay reporter.</param>
    /// <param name="services">
    /// Handed to each module via <see cref="IAppModule.UseServices"/> before
    /// its InitializeAsync — how a plugin resolves host services. Pass the
    /// host's swappable provider, not a snapshot: plugins loaded later in this
    /// same pass haven't registered theirs yet.
    /// </param>
    public static async Task<IReadOnlyList<LoadedPlugin>> LoadAllAsync(
        string pluginsRoot, StartupProgress? progress = null, IServiceProvider? services = null)
    {
        var loaded = new List<LoadedPlugin>();
        if (!Directory.Exists(pluginsRoot))
        {
            return loaded;
        }

        var pluginDirs = Directory.EnumerateDirectories(pluginsRoot).ToList();
        progress?.SetTotal(pluginDirs.Count + 1);

        // Loaded one at a time (not Task.WhenAll) so progress reporting stays
        // a single readable line at a time. If startup time with many
        // plugins becomes a real problem, this loop is the place to
        // parallelize — IAppModule.InitializeAsync being real async is what
        // makes that safe to do later without further contract changes.
        foreach (var pluginDir in pluginDirs)
        {
            var folderName = Path.GetFileName(pluginDir);
            var (module, failureReason) = await TryLoadModuleAsync(pluginDir, services);

            if (module is null)
            {
                progress?.Report(failureReason is null
                    ? $"{folderName}: skipped"
                    : $"{folderName}: {failureReason}");
                continue;
            }

            progress?.Report($"Loaded {module.Name}");

            var clientDistPath = Path.Combine(pluginDir, "client", "dist");
            loaded.Add(new LoadedPlugin(folderName, module, clientDistPath));
        }

        return loaded;
    }

    private static async Task<(IAppModule? Module, string? FailureReason)> TryLoadModuleAsync(
        string pluginDir, IServiceProvider? services)
    {
        var binDir = Path.Combine(pluginDir, "bin");
        if (!Directory.Exists(binDir))
        {
            return (null, "no build output (bin/) yet");
        }

        var folderName = Path.GetFileName(pluginDir);
        var assemblyPath = Path.Combine(binDir, $"{folderName}.dll");
        if (!File.Exists(assemblyPath))
        {
            // Falls back to a single-dll heuristic in case AssemblyName doesn't
            // match the plugin's folder name.
            assemblyPath = Directory.EnumerateFiles(binDir, "*.dll").FirstOrDefault();
        }

        if (assemblyPath is null || !File.Exists(assemblyPath))
        {
            return (null, "no plugin assembly found in bin/");
        }

        IAppModule module;
        try
        {
            var context = new PluginLoadContext(assemblyPath);
            var assembly = context.LoadFromAssemblyPath(assemblyPath);

            var moduleType = GetLoadableTypes(assembly)
                .FirstOrDefault(t => typeof(IAppModule).IsAssignableFrom(t) && !t.IsAbstract && !t.IsInterface);

            if (moduleType is null)
            {
                return (null, "no IAppModule implementation found");
            }

            if (Activator.CreateInstance(moduleType) is not IAppModule created)
            {
                return (null, $"{moduleType.Name} could not be instantiated");
            }

            module = created;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Failed to load plugin from '{assemblyPath}': {ex.Message}");
            return (null, "failed to load");
        }

        try
        {
            // Before InitializeAsync, so a plugin that needs a host service to
            // decide *whether* to register itself has it available there.
            if (services is not null)
            {
                module.UseServices(services);
            }

            await module.InitializeAsync();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"'{module.Name}'.InitializeAsync() threw: {ex.Message}");
            return (null, "failed to initialize");
        }

        return (module, null);
    }

    private static IEnumerable<Type> GetLoadableTypes(System.Reflection.Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (System.Reflection.ReflectionTypeLoadException ex)
        {
            return ex.Types.Where(t => t is not null)!;
        }
    }
}
