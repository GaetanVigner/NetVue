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
    private static readonly IReadOnlyDictionary<string, string> EmptySettings = new Dictionary<string, string>();

    /// <param name="pluginsRoot">Directory whose subfolders are scanned.</param>
    /// <param name="progress">Optional startup-overlay reporter.</param>
    /// <param name="services">
    /// Handed to each module via <see cref="IAppModule.UseServices"/> before
    /// its InitializeAsync — how a plugin resolves host services. Pass the
    /// host's swappable provider, not a snapshot: plugins loaded later in this
    /// same pass haven't registered theirs yet.
    /// </param>
    /// <param name="readActivationSettings">
    /// Read once, before initialising anything, to decide WHICH plugins get
    /// <see cref="IAppModule.InitializeAsync"/> called at all.
    ///
    /// **The bug this closes.** InitializeAsync is where a plugin registers
    /// into a shared registry — a payment provider, a printer, a loyalty
    /// integration — or otherwise starts touching the outside world. It used
    /// to run for every discovered plugin unconditionally, with activation
    /// checked only afterwards, downstream, to decide whether to expose the
    /// plugin's routes and UI. That gated visibility, not existence: a card
    /// payment provider an operator had switched OFF still registered itself
    /// and could still be chosen to handle a real transaction — reporting
    /// success to the kiosk while no money changed hands anywhere. A
    /// disabled plugin must not exist for anything downstream to pick, not
    /// merely stay unlisted.
    ///
    /// Null means "no activation store wired up" — every plugin behaves as
    /// if fully enabled by its own default, matching the framework's
    /// existing behaviour for an application that never wired up
    /// <c>NetVueHostOptions.ActivationStore</c> at all.
    /// </param>
    public static async Task<IReadOnlyList<LoadedPlugin>> LoadAllAsync(
        string pluginsRoot, StartupProgress? progress = null, IServiceProvider? services = null,
        Func<IReadOnlyDictionary<string, string>>? readActivationSettings = null)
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
        // PASS 1 — instantiate everything, initialise nothing.
        //
        // Dependencies cannot be checked while loading, because a plugin's
        // RequiredPlugins names other MODULES and a module's name is only known
        // once its assembly is loaded. Checking as we went would accept or
        // reject a child depending on whether its folder happened to sort
        // before its parent, which is not a property anyone should have to
        // reason about.
        var candidates = new List<(string FolderName, string PluginDir, IAppModule Module)>();
        foreach (var pluginDir in pluginDirs)
        {
            var folderName = Path.GetFileName(pluginDir);
            var (module, failureReason) = TryInstantiateModule(pluginDir);

            if (module is null)
            {
                progress?.Report(failureReason is null
                    ? $"{folderName}: skipped"
                    : $"{folderName}: {failureReason}");
                continue;
            }

            candidates.Add((folderName, pluginDir, module));
        }

        // Resolved from every INSTANTIATED candidate, before any of them is
        // initialised. Name/RequiredPlugins/EnabledByDefault/CanBeDisabled are
        // plain properties on the module PASS 1 already created — none of
        // them need InitializeAsync to have run, which is exactly what makes
        // it possible to decide activation before touching the outside world.
        var descriptors = candidates
            .Select(c => new PluginActivationDescriptor(
                c.Module.Name, c.Module.RequiredPlugins, c.Module.EnabledByDefault, c.Module.CanBeDisabled))
            .ToList();
        var activation = PluginActivation.Resolve(descriptors, readActivationSettings?.Invoke() ?? EmptySettings);

        // PASS 2 — initialise parents before children, skipping anything whose
        // requirements are absent.
        var present = candidates.Select(c => c.Module.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var (folderName, pluginDir, module) in OrderByDependency(candidates))
        {
            var missing = module.RequiredPlugins.Where(r => !present.Contains(r)).ToList();
            if (missing.Count > 0)
            {
                // Skipped, never fatal: these appliances are updated remotely,
                // and a partial deployment must not leave one unable to start.
                // A kiosk missing a payment method can still be repaired from
                // its own management screen; one that refuses to boot needs
                // someone on site.
                progress?.Report($"{folderName}: requires {string.Join(", ", missing)}, not installed");
                continue;
            }

            // Before InitializeAsync, so a plugin that needs a host service
            // to decide *whether* to register itself has it available there.
            // Unconditional even when off: UseServices only stores a
            // reference on real plugins (see e.g. PaymentTerminal's), and a
            // disabled plugin switched back on later must not need a restart
            // to have one.
            if (services is not null)
            {
                module.UseServices(services);
            }

            if (!(activation.GetValueOrDefault(module.Name)?.IsEnabled ?? true))
            {
                // Not initialised — see readActivationSettings's doc comment
                // for why this is a correctness fix, not just tidiness. Still
                // added to `loaded` below: its own settings must stay
                // editable, and switching it back on later needs it tracked
                // without a rescan.
                progress?.Report($"{folderName}: désactivé");
                loaded.Add(new LoadedPlugin(folderName, module, Path.Combine(pluginDir, "client", "dist")));
                continue;
            }

            try
            {
                await module.InitializeAsync();
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"'{module.Name}'.InitializeAsync() threw: {ex.Message}");
                progress?.Report($"{folderName}: failed to initialize");
                continue;
            }

            progress?.Report($"Loaded {module.Name}");
            loaded.Add(new LoadedPlugin(folderName, module, Path.Combine(pluginDir, "client", "dist")));
        }

        return loaded;
    }

    /// <summary>
    /// Parents before children, so a child can rely on whatever its parent
    /// registered during InitializeAsync.
    ///
    /// A depth-first walk rather than a strict topological sort, because it has
    /// to survive input a sort would choke on: a cycle (A needs B, B needs A),
    /// and a requirement naming a plugin that is not installed. Both are
    /// tolerated here by emitting the plugin anyway — the missing-requirement
    /// check in the caller decides whether it actually runs, and a cycle
    /// degrades to an arbitrary but stable order rather than an exception
    /// during startup.
    /// </summary>
    internal static List<(string FolderName, string PluginDir, IAppModule Module)> OrderByDependency(
        List<(string FolderName, string PluginDir, IAppModule Module)> candidates)
    {
        var byName = new Dictionary<string, (string FolderName, string PluginDir, IAppModule Module)>(
            StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in candidates)
        {
            byName.TryAdd(candidate.Module.Name, candidate);
        }

        var ordered = new List<(string FolderName, string PluginDir, IAppModule Module)>(candidates.Count);
        var emitted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Visit((string FolderName, string PluginDir, IAppModule Module) candidate)
        {
            var name = candidate.Module.Name;
            // `visiting` is the cycle guard: without it A -> B -> A recurses
            // until the stack runs out, and a crash at startup is a far worse
            // outcome than an unspecified order.
            if (!emitted.Add(name) || !visiting.Add(name))
            {
                return;
            }

            foreach (var required in candidate.Module.RequiredPlugins)
            {
                if (byName.TryGetValue(required, out var parent))
                {
                    Visit(parent);
                }
            }

            visiting.Remove(name);
            ordered.Add(candidate);
        }

        foreach (var candidate in candidates)
        {
            Visit(candidate);
        }

        return ordered;
    }

    /// <summary>
    /// Loads and instantiates a plugin's module WITHOUT initialising it.
    ///
    /// The split matters: LoadAllAsync has to know every module's Name before
    /// it can honour RequiredPlugins, and a name is only knowable once the
    /// assembly is loaded. Initialising here would run children before their
    /// parents whenever the filesystem happened to list them first.
    /// </summary>
    private static (IAppModule? Module, string? FailureReason) TryInstantiateModule(string pluginDir)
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
