using System.Diagnostics.CodeAnalysis;

namespace NetVue.Core;

/// <summary>A successfully loaded plugin: its C# module instance plus where its built Vue bundle lives on disk.</summary>
public sealed record LoadedPlugin(string FolderName, IAppModule Module, string ClientDistPath);

/// <summary>
/// A plugin whose module has been instantiated but not yet initialised —
/// the result of <see cref="PluginLoader.Discover"/>. Everything on
/// <see cref="Module"/> that is a plain property (Name, RequiredPlugins,
/// EnabledByDefault, CanBeDisabled, GetSettingsSections()) is safe to read
/// off this; anything that touches the outside world (InitializeAsync) has
/// deliberately not run yet.
/// </summary>
public sealed record DiscoveredPlugin(string FolderName, string PluginDir, IAppModule Module)
{
    /// <summary>
    /// Where this plugin's built Vue bundle is, when it is not the dynamic
    /// layout's <c>{PluginDir}/client/dist</c>. Set by
    /// <see cref="PluginLoader.DiscoverStatic"/>, whose bundles were copied
    /// next to the application at build time.
    /// </summary>
    public string? ClientDistPath { get; init; }

    internal string ResolveClientDistPath() => ClientDistPath ?? Path.Combine(PluginDir, "client", "dist");
}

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
///
/// **Two stages, exposed separately.** <see cref="Discover"/> (assembly
/// loading, instantiation — read-only, no plugin code runs) and
/// <see cref="InitializeAsync"/> (dependency ordering, then each active
/// plugin's own InitializeAsync — where a plugin actually registers into a
/// shared registry, opens a connection, starts touching the outside world)
/// used to be one inseparable pass. They are split so a host can run
/// discovery ALONE — enough to expose every plugin's settings and
/// activation switch — well before deciding to run the rest, which is
/// exactly what <c>NetVueHostOptions.TwoPhaseStartup</c> needs: a
/// pre-launch screen that shows and lets an operator adjust plugin
/// configuration without any plugin's InitializeAsync having run at all.
/// <see cref="LoadAllAsync"/> composes both stages back to back, unchanged,
/// for the (default) single-phase case.
/// </summary>
public static class PluginLoader
{
    private static readonly IReadOnlyDictionary<string, string> EmptySettings = new Dictionary<string, string>();

    /// <summary>
    /// PASS 1 alone: finds every plugin folder, loads its assembly, and
    /// instantiates its <see cref="IAppModule"/> — nothing more. No plugin
    /// code runs beyond its own constructor; UseServices and InitializeAsync
    /// are both still ahead, in <see cref="InitializeAsync"/>.
    ///
    /// Dependencies (<see cref="IAppModule.RequiredPlugins"/>) are NOT
    /// resolved or ordered here — that needs every module's Name, which is
    /// exactly what this pass exists to discover; ordering is
    /// <see cref="InitializeAsync"/>'s job, once every candidate is known.
    /// </summary>
    public static IReadOnlyList<DiscoveredPlugin> Discover(string pluginsRoot, StartupProgress? progress = null)
    {
        var discovered = new List<DiscoveredPlugin>();
        if (!Directory.Exists(pluginsRoot))
        {
            return discovered;
        }

        var pluginDirs = Directory.EnumerateDirectories(pluginsRoot).ToList();
        progress?.SetTotal(pluginDirs.Count + 1);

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

            discovered.Add(new DiscoveredPlugin(folderName, pluginDir, module));
        }

        return discovered;
    }

    /// <summary>
    /// PASS 1 for plugins compiled into the application (see
    /// <see cref="StaticPluginCatalog"/>): instantiates each registered module,
    /// with the same per-plugin containment as <see cref="Discover"/> — a
    /// constructor that throws skips that plugin, not the host.
    ///
    /// The result goes through <see cref="InitializeAsync"/> exactly like a
    /// dynamic discovery's, so activation, dependency order and
    /// InitializeAsync behave identically in both modes.
    /// </summary>
    /// <param name="registrations">Usually <see cref="StaticPluginCatalog.Registrations"/>.</param>
    /// <param name="clientRoot">
    /// The folder holding each plugin's bundle under its folder name —
    /// <c>wwwroot/plugins</c> for an application whose build copied them there.
    /// </param>
    /// <param name="progress">Optional startup-overlay reporter.</param>
    public static IReadOnlyList<DiscoveredPlugin> DiscoverStatic(
        IEnumerable<StaticPluginRegistration> registrations, string clientRoot, StartupProgress? progress = null)
    {
        var list = registrations.ToList();
        progress?.SetTotal(list.Count + 1);

        var discovered = new List<DiscoveredPlugin>(list.Count);
        foreach (var registration in list)
        {
            IAppModule module;
            try
            {
                module = registration.Factory();
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Failed to create plugin '{registration.FolderName}': {ex.Message}");
                progress?.Report($"{registration.FolderName}: failed to load");
                continue;
            }

            var clientDist = Path.Combine(clientRoot, registration.FolderName);
            discovered.Add(new DiscoveredPlugin(registration.FolderName, clientDist, module)
            {
                ClientDistPath = clientDist,
            });
        }

        return discovered;
    }

    /// <summary>
    /// Every discovered plugin's activation descriptor — the plain-property
    /// read <see cref="PluginActivation.Resolve"/> needs, available straight
    /// off <see cref="Discover"/>'s result with no plugin code run beyond
    /// what already happened to produce it.
    /// </summary>
    public static IReadOnlyList<PluginActivationDescriptor> DescribeActivation(
        IReadOnlyList<DiscoveredPlugin> discovered) =>
        [.. discovered.Select(d => new PluginActivationDescriptor(
            d.Module.Name, d.Module.RequiredPlugins, d.Module.EnabledByDefault, d.Module.CanBeDisabled))];

    /// <param name="discovered">The result of a prior <see cref="Discover"/> call.</param>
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
    public static async Task<IReadOnlyList<LoadedPlugin>> InitializeAsync(
        IReadOnlyList<DiscoveredPlugin> discovered, StartupProgress? progress = null, IServiceProvider? services = null,
        Func<IReadOnlyDictionary<string, string>>? readActivationSettings = null)
    {
        var loaded = new List<LoadedPlugin>();
        var candidates = discovered.Select(d => (d.FolderName, d.PluginDir, d.Module)).ToList();
        var clientDistByFolder = discovered
            .GroupBy(d => d.FolderName, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().ResolveClientDistPath(), StringComparer.Ordinal);

        // Resolved from every DISCOVERED candidate, before any of them is
        // initialised. Name/RequiredPlugins/EnabledByDefault/CanBeDisabled are
        // plain properties on the module Discover already created — none of
        // them need InitializeAsync to have run, which is exactly what makes
        // it possible to decide activation before touching the outside world.
        var descriptors = DescribeActivation(discovered);
        var activation = PluginActivation.Resolve(descriptors, readActivationSettings?.Invoke() ?? EmptySettings);

        // Parents before children, skipping anything whose requirements are absent.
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
                loaded.Add(new LoadedPlugin(folderName, module, clientDistByFolder[folderName]));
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
            loaded.Add(new LoadedPlugin(folderName, module, clientDistByFolder[folderName]));
        }

        return loaded;
    }

    /// <summary>
    /// <see cref="Discover"/> followed immediately by <see cref="InitializeAsync"/> —
    /// the single-phase behaviour every NetVue app used before
    /// <c>NetVueHostOptions.TwoPhaseStartup</c> existed, and still the right
    /// call for an app that doesn't use it. Kept as one call for source
    /// compatibility with every existing caller of this method.
    /// </summary>
    public static Task<IReadOnlyList<LoadedPlugin>> LoadAllAsync(
        string pluginsRoot, StartupProgress? progress = null, IServiceProvider? services = null,
        Func<IReadOnlyDictionary<string, string>>? readActivationSettings = null) =>
        InitializeAsync(Discover(pluginsRoot, progress), progress, services, readActivationSettings);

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
    /// The split matters: dependency ordering has to know every module's Name
    /// before it can honour RequiredPlugins, and a name is only knowable once
    /// the assembly is loaded. Initialising here would run children before
    /// their parents whenever the filesystem happened to list them first.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Dynamic plugin loading is JIT-only; a NativeAOT host composes plugins statically (StaticPluginCatalog).")]
    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "Dynamic plugin loading is JIT-only; a NativeAOT host composes plugins statically (StaticPluginCatalog).")]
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

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Dynamic plugin loading is JIT-only; a NativeAOT host composes plugins statically (StaticPluginCatalog).")]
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
