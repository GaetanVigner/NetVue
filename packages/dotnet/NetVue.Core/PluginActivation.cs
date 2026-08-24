namespace NetVue.Core;

/// <summary>Why a plugin is, or is not, active.</summary>
public enum PluginActivationState
{
    /// <summary>Exposed: its routes, cards, settings and API are all live.</summary>
    Enabled = 0,

    /// <summary>An operator switched it off.</summary>
    DisabledByOperator = 1,

    /// <summary>Switched on, but something it requires is not — see <see cref="PluginActivation.BlockedBy"/>.</summary>
    DisabledByDependency = 2,

    /// <summary>Required by an installed plugin but absent from disk.</summary>
    NotInstalled = 3,
}

/// <summary>What the host needs to know about a plugin to decide whether it is active.</summary>
/// <param name="Name">Matches <see cref="IAppModule.Name"/>.</param>
/// <param name="RequiredPlugins">From <see cref="IAppModule.RequiredPlugins"/>.</param>
/// <param name="EnabledByDefault">What a fresh install does before anyone opens the settings screen.</param>
/// <param name="CanBeDisabled">False for a structural plugin the app cannot run without.</param>
public sealed record PluginActivationDescriptor(
    string Name,
    IReadOnlyList<string> RequiredPlugins,
    bool EnabledByDefault = true,
    bool CanBeDisabled = true)
{
    // Computed once, at construction, rather than recomputed by every
    // IntendedEnabled/PreviewChange call: descriptors are long-lived (built
    // once at plugin discovery — see NetVueHost's `installed` list — and
    // then evaluated again on every Resolve(), which runs on every manifest
    // emission and settings save). Benchmarked in
    // NetVue.Benchmarks/PluginActivationBenchmarks — this was the ~128 B
    // per plugin per Resolve the README flagged as "the obvious first
    // optimization if this ever needs one."
    //
    // Not `with`-safe against a changed Name: a descriptor's Name is already
    // treated as a fixed identity everywhere else it's used (it's the key
    // PluginActivation.Resolve's `byName` dictionary indexes by), so a
    // `with { Name = ... }` was never a supported operation on this type —
    // this doesn't introduce a new hazard, just another symptom of the same
    // one.
    internal string SettingKey { get; } = PluginActivation.SettingKey(Name);
}

/// <summary>One plugin's activation, as computed by <see cref="PluginActivation"/>.</summary>
/// <param name="BlockedBy">
/// The plugins standing in the way, when <see cref="State"/> is
/// DisabledByDependency or NotInstalled. Empty otherwise.
/// </param>
public sealed record PluginActivationStatus(
    string Plugin,
    PluginActivationState State,
    bool CanBeDisabled,
    IReadOnlyList<string> BlockedBy)
{
    public bool IsEnabled => State == PluginActivationState.Enabled;
}

/// <summary>
/// What switching a plugin on or off would actually do, before it is done.
/// </summary>
/// <param name="Plugin">The plugin the operator touched.</param>
/// <param name="Enable">The direction asked for.</param>
/// <param name="Allowed">False when the plugin refuses to be switched off (<see cref="PluginActivationDescriptor.CanBeDisabled"/>).</param>
/// <param name="AlsoAffected">
/// Plugins that change state as a CONSEQUENCE — the dependents that go down
/// with a parent, or the parents that must come up with a child. This is what
/// the operator is shown before confirming.
/// </param>
/// <param name="AlreadyInThatState">
/// Plugins that are already off (or on) and therefore should NOT be listed in
/// the prompt. Announcing "StorageCloud will be disabled" about something
/// switched off a month ago is noise that teaches an operator to click through
/// the warning.
/// </param>
public sealed record PluginActivationImpact(
    string Plugin,
    bool Enable,
    bool Allowed,
    IReadOnlyList<string> AlsoAffected,
    IReadOnlyList<string> AlreadyInThatState);

/// <summary>
/// Decides which plugins are active, from the operator's choices and the
/// dependency graph.
///
/// **The rule that shapes everything here: store INTENT, derive EFFECT.**
///
/// The settings store holds one value per plugin — the operator's own decision,
/// written only when they touch that plugin's own switch. Whether a plugin is
/// actually active is computed from that plus its dependencies, never written
/// back.
///
/// The alternative is tempting and wrong. Cascading by WRITING
/// PLUGIN_CHILD_ENABLED=0 when a parent goes off destroys the operator's own
/// choices: re-enabling the parent can no longer tell a child that was off
/// because of the parent from one the operator switched off last week. There is
/// no undo, and the loss is silent. Deriving costs a graph walk per read and
/// keeps both facts intact.
///
/// Activation is deliberately separate from <see cref="PluginHealth"/>. A
/// disabled plugin is not asked about its health at all — the host knows it is
/// off, and making every plugin re-answer "am I enabled" is how an application
/// ends up with one bespoke ENABLED key per plugin and a host that cannot see
/// any of them.
/// </summary>
public static class PluginActivation
{
    /// <summary>
    /// The settings key holding an operator's decision for one plugin.
    ///
    /// Owned by the framework, not by the plugin. Every plugin inventing its
    /// own key — PRINTER_WINDOWS_ENABLED, PRINTER_ESCPOS_ENABLED — is exactly
    /// how a host ends up unable to tell that a plugin is switched off, and
    /// therefore publishing it anyway.
    /// </summary>
    public static string SettingKey(string pluginName) =>
        $"PLUGIN_{pluginName.ToUpperInvariant()}_ENABLED";

    /// <summary>
    /// Every plugin's activation, keyed by name.
    ///
    /// <paramref name="settings"/> is read, never written: see the class
    /// comment on intent versus effect.
    /// </summary>
    public static IReadOnlyDictionary<string, PluginActivationStatus> Resolve(
        IReadOnlyCollection<PluginActivationDescriptor> installed,
        IReadOnlyDictionary<string, string> settings)
    {
        var byName = new Dictionary<string, PluginActivationDescriptor>(StringComparer.OrdinalIgnoreCase);
        foreach (var descriptor in installed)
        {
            byName.TryAdd(descriptor.Name, descriptor);
        }

        var result = new Dictionary<string, PluginActivationStatus>(StringComparer.OrdinalIgnoreCase);
        foreach (var descriptor in installed)
        {
            result[descriptor.Name] = Evaluate(descriptor, byName, settings, result, []);
        }

        return result;
    }

    /// <summary>Whether the operator has asked for this plugin, ignoring its dependencies.</summary>
    public static bool IntendedEnabled(
        PluginActivationDescriptor descriptor, IReadOnlyDictionary<string, string> settings)
    {
        if (!descriptor.CanBeDisabled)
        {
            // Structural: the setting is not consulted, so a stray "0" in the
            // store cannot take the application down.
            return true;
        }

        var value = settings.GetValueOrDefault(descriptor.SettingKey);
        return string.IsNullOrWhiteSpace(value)
            ? descriptor.EnabledByDefault
            : value is "1" or "true" or "True";
    }

    private static PluginActivationStatus Evaluate(
        PluginActivationDescriptor descriptor,
        Dictionary<string, PluginActivationDescriptor> byName,
        IReadOnlyDictionary<string, string> settings,
        Dictionary<string, PluginActivationStatus> memo,
        HashSet<string> visiting)
    {
        if (memo.TryGetValue(descriptor.Name, out var known))
        {
            return known;
        }

        // Cycle guard. A -> B -> A must not recurse until the stack runs out:
        // a settings screen that crashes the application over a plugin
        // misconfiguration is far worse than one that reports the cycle.
        if (!visiting.Add(descriptor.Name))
        {
            return new PluginActivationStatus(
                descriptor.Name, PluginActivationState.DisabledByDependency, descriptor.CanBeDisabled,
                [.. descriptor.RequiredPlugins]);
        }

        try
        {
            if (!IntendedEnabled(descriptor, settings))
            {
                return memo[descriptor.Name] = new PluginActivationStatus(
                    descriptor.Name, PluginActivationState.DisabledByOperator, descriptor.CanBeDisabled, []);
            }

            var missing = new List<string>();
            var blocked = new List<string>();
            foreach (var required in descriptor.RequiredPlugins)
            {
                if (!byName.TryGetValue(required, out var parent))
                {
                    missing.Add(required);
                    continue;
                }

                if (!Evaluate(parent, byName, settings, memo, visiting).IsEnabled)
                {
                    blocked.Add(required);
                }
            }

            // Absent is reported apart from present-but-off, because the fixes
            // differ: install the plugin, or switch it back on.
            if (missing.Count > 0)
            {
                return memo[descriptor.Name] = new PluginActivationStatus(
                    descriptor.Name, PluginActivationState.NotInstalled, descriptor.CanBeDisabled, missing);
            }

            if (blocked.Count > 0)
            {
                return memo[descriptor.Name] = new PluginActivationStatus(
                    descriptor.Name, PluginActivationState.DisabledByDependency, descriptor.CanBeDisabled, blocked);
            }

            return memo[descriptor.Name] = new PluginActivationStatus(
                descriptor.Name, PluginActivationState.Enabled, descriptor.CanBeDisabled, []);
        }
        finally
        {
            visiting.Remove(descriptor.Name);
        }
    }

    /// <summary>
    /// What would happen if the operator flipped one switch — computed without
    /// changing anything, so the answer can be put in front of them first.
    ///
    /// Both directions are covered, because both surprise people. Switching a
    /// parent OFF takes its dependents with it. Switching a child ON is
    /// pointless while its parent is off, so the parents that must come up are
    /// listed too rather than leaving the operator with a switch that appears
    /// to do nothing.
    /// </summary>
    public static PluginActivationImpact PreviewChange(
        IReadOnlyCollection<PluginActivationDescriptor> installed,
        IReadOnlyDictionary<string, string> settings,
        string plugin,
        bool enable)
    {
        var descriptor = installed.FirstOrDefault(d => d.Name.Equals(plugin, StringComparison.OrdinalIgnoreCase));
        if (descriptor is null)
        {
            return new PluginActivationImpact(plugin, enable, false, [], []);
        }

        if (!enable && !descriptor.CanBeDisabled)
        {
            return new PluginActivationImpact(plugin, enable, false, [], []);
        }

        var before = Resolve(installed, settings);

        // The proposed state, applied to a COPY. Nothing is persisted until the
        // operator confirms, which is the whole point of a preview.
        var proposed = new Dictionary<string, string>(settings, StringComparer.OrdinalIgnoreCase)
        {
            [descriptor.SettingKey] = enable ? "1" : "0",
        };
        var after = Resolve(installed, proposed);

        var affected = new List<string>();
        var already = new List<string>();
        foreach (var other in installed)
        {
            if (other.Name.Equals(descriptor.Name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var wasEnabled = before[other.Name].IsEnabled;
            var willBeEnabled = after[other.Name].IsEnabled;

            if (wasEnabled != willBeEnabled)
            {
                affected.Add(other.Name);
            }
            else if (!enable && !wasEnabled)
            {
                // Off before, off after: mentioning it in the prompt would be
                // noise, and noise is what trains people to click through.
                already.Add(other.Name);
            }
        }

        // Enabling a child whose parents are off: name them, so the operator
        // is not left with a switch that visibly does nothing.
        if (enable && !after[descriptor.Name].IsEnabled)
        {
            foreach (var blocker in after[descriptor.Name].BlockedBy)
            {
                if (!affected.Contains(blocker, StringComparer.OrdinalIgnoreCase))
                {
                    affected.Add(blocker);
                }
            }
        }

        return new PluginActivationImpact(descriptor.Name, enable, true, affected, already);
    }
}

/// <summary>One plugin's activation as served by <c>GET /plugin-activation</c>.</summary>
public sealed record PluginActivationReport(
    string Plugin, string State, bool CanBeDisabled, IReadOnlyList<string> BlockedBy);

/// <summary>The body of <c>POST /plugin-activation</c> — one operator decision.</summary>
public sealed record PluginActivationChange(string Plugin, bool Enable);
