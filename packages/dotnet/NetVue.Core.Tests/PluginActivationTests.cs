using NetVue.Core;
using Xunit;

namespace NetVue.Core.Tests;

/// <summary>
/// Activation and its cascade. The rule under test throughout is
/// store-intent-derive-effect: the settings hold only what an operator asked
/// for, and everything else is computed — see PluginActivation's class comment
/// for why writing the cascade instead would destroy their choices.
/// </summary>
public class PluginActivationTests
{
    private static PluginActivationDescriptor Plugin(
        string name, string[]? requires = null, bool byDefault = true, bool canDisable = true) =>
        new(name, requires ?? [], byDefault, canDisable);

    private static Dictionary<string, string> Settings(params (string Plugin, bool Enabled)[] choices) =>
        choices.ToDictionary(c => PluginActivation.SettingKey(c.Plugin), c => c.Enabled ? "1" : "0");

    // ---- The key convention ------------------------------------------------

    /// <summary>
    /// One key shape, owned by the framework. Nine plugins inventing nine keys
    /// is how a host ends up unable to see that any of them is switched off.
    /// </summary>
    [Fact]
    public void TheSettingKeyIsDerivedFromThePluginName()
    {
        Assert.Equal("PLUGIN_STORAGE_ENABLED", PluginActivation.SettingKey("Storage"));
        Assert.Equal("PLUGIN_STORAGENOTES_ENABLED", PluginActivation.SettingKey("StorageNotes"));
    }

    // PluginActivationDescriptor.SettingKey caches PluginActivation.SettingKey(Name)
    // at construction rather than recomputing it on every IntendedEnabled/
    // PreviewChange call (see the descriptor's own doc comment) — this must
    // still agree with the static method for the exact same name.
    [Fact]
    public void TheDescriptorsCachedSettingKeyMatchesTheStaticMethod()
    {
        var descriptor = Plugin("StorageCloud");

        Assert.Equal(PluginActivation.SettingKey("StorageCloud"), descriptor.SettingKey);
    }

    [Fact]
    public void ResolveStillHonoursASettingWrittenByTheStaticSettingKeyMethod()
    {
        // Guards against the cached and the static path ever drifting apart:
        // Settings() below (like NetVueHost's POST /plugin-activation handler)
        // only ever has a plugin NAME, so it can only use the static method —
        // Resolve must still find that key via the descriptor's cached one.
        var settings = Settings(("Storage", false));

        var result = PluginActivation.Resolve([Plugin("Storage")], settings);

        Assert.False(result["Storage"].IsEnabled);
    }

    // ---- Intent ------------------------------------------------------------

    [Fact]
    public void AnUntouchedPluginFollowsItsOwnDefault()
    {
        var on = PluginActivation.Resolve([Plugin("A", byDefault: true)], new Dictionary<string, string>());
        var off = PluginActivation.Resolve([Plugin("B", byDefault: false)], new Dictionary<string, string>());

        Assert.Equal(PluginActivationState.Enabled, on["A"].State);
        Assert.Equal(PluginActivationState.DisabledByOperator, off["B"].State);
    }

    /// <summary>
    /// A structural plugin ignores the setting entirely, so a stray "0" left in
    /// the store — by a bad migration, a hand-edited file — cannot take the
    /// application down.
    /// </summary>
    [Fact]
    public void APluginThatRefusesToBeDisabledStaysEnabledEvenIfTheSettingSaysOtherwise()
    {
        var resolved = PluginActivation.Resolve(
            [Plugin("Core", canDisable: false)], Settings(("Core", false)));

        Assert.Equal(PluginActivationState.Enabled, resolved["Core"].State);
        Assert.False(resolved["Core"].CanBeDisabled);
    }

    // ---- The cascade -------------------------------------------------------

    [Fact]
    public void DisablingAParentDisablesItsDependents()
    {
        var plugins = new[] { Plugin("Storage"), Plugin("Notes", ["Storage"]) };

        var resolved = PluginActivation.Resolve(plugins, Settings(("Storage", false)));

        Assert.Equal(PluginActivationState.DisabledByOperator, resolved["Storage"].State);
        Assert.Equal(PluginActivationState.DisabledByDependency, resolved["Notes"].State);
        Assert.Equal(["Storage"], resolved["Notes"].BlockedBy);
    }

    [Fact]
    public void TheCascadeReachesGrandchildren()
    {
        var plugins = new[] { Plugin("A"), Plugin("B", ["A"]), Plugin("C", ["B"]) };

        var resolved = PluginActivation.Resolve(plugins, Settings(("A", false)));

        Assert.False(resolved["B"].IsEnabled);
        Assert.False(resolved["C"].IsEnabled);
    }

    /// <summary>
    /// The reason intent is stored rather than the effect. Re-enabling the
    /// parent must bring back exactly the children nobody switched off by hand
    /// — and leave the others alone.
    /// </summary>
    [Fact]
    public void ReEnablingAParentRestoresOnlyTheChildrenNobodyDisabledDeliberately()
    {
        var plugins = new[] { Plugin("Storage"), Plugin("Notes", ["Storage"]), Plugin("Cloud", ["Storage"]) };

        // The operator switched Cloud off deliberately, then switched the
        // parent off, then changed their mind about the parent.
        var settings = Settings(("Cloud", false), ("Storage", true));
        var resolved = PluginActivation.Resolve(plugins, settings);

        Assert.True(resolved["Notes"].IsEnabled);
        Assert.Equal(PluginActivationState.DisabledByOperator, resolved["Cloud"].State);
    }

    /// <summary>Absent is not the same as switched off: one is installed, the other is not.</summary>
    [Fact]
    public void ARequirementThatIsNotInstalledIsReportedApartFromOneSwitchedOff()
    {
        var resolved = PluginActivation.Resolve([Plugin("Child", ["Absent"])], new Dictionary<string, string>());

        Assert.Equal(PluginActivationState.NotInstalled, resolved["Child"].State);
        Assert.Equal(["Absent"], resolved["Child"].BlockedBy);
    }

    /// <summary>
    /// A cycle must resolve, not overflow the stack. Crashing a settings screen
    /// over a plugin misconfiguration is a far worse outcome than reporting it.
    /// </summary>
    [Fact]
    public void ADependencyCycleDoesNotRecurseForever()
    {
        var resolved = PluginActivation.Resolve(
            [Plugin("A", ["B"]), Plugin("B", ["A"])], new Dictionary<string, string>());

        Assert.Equal(2, resolved.Count);
        Assert.False(resolved["A"].IsEnabled);
        Assert.False(resolved["B"].IsEnabled);
    }

    // ---- The preview -------------------------------------------------------

    [Fact]
    public void PreviewNamesTheDependentsThatWouldGoDownWithAParent()
    {
        var plugins = new[] { Plugin("Storage"), Plugin("Notes", ["Storage"]), Plugin("Cloud", ["Storage"]) };

        var impact = PluginActivation.PreviewChange(plugins, new Dictionary<string, string>(), "Storage", enable: false);

        Assert.True(impact.Allowed);
        Assert.Equal(["Notes", "Cloud"], impact.AlsoAffected);
    }

    /// <summary>
    /// Something already off must not appear in the prompt. Warning about a
    /// plugin switched off a month ago is the noise that trains an operator to
    /// click straight through the confirmation.
    /// </summary>
    [Fact]
    public void PreviewSeparatesWhatIsAlreadyOffFromWhatWouldChange()
    {
        var plugins = new[] { Plugin("Storage"), Plugin("Notes", ["Storage"]), Plugin("Cloud", ["Storage"]) };

        var impact = PluginActivation.PreviewChange(plugins, Settings(("Cloud", false)), "Storage", enable: false);

        Assert.Equal(["Notes"], impact.AlsoAffected);
        Assert.Equal(["Cloud"], impact.AlreadyInThatState);
    }

    /// <summary>
    /// Switching a child on while its parent is off would otherwise look like a
    /// switch that does nothing.
    /// </summary>
    [Fact]
    public void PreviewNamesTheParentsThatMustComeUpWithAChild()
    {
        var plugins = new[] { Plugin("Storage"), Plugin("Notes", ["Storage"]) };

        var impact = PluginActivation.PreviewChange(plugins, Settings(("Storage", false)), "Notes", enable: true);

        Assert.Contains("Storage", impact.AlsoAffected);
    }

    [Fact]
    public void PreviewRefusesToDisableAStructuralPlugin()
    {
        var impact = PluginActivation.PreviewChange(
            [Plugin("Core", canDisable: false)], new Dictionary<string, string>(), "Core", enable: false);

        Assert.False(impact.Allowed);
        Assert.Empty(impact.AlsoAffected);
    }

    [Fact]
    public void PreviewOfAnUnknownPluginIsRefusedRatherThanThrowing()
    {
        var impact = PluginActivation.PreviewChange(
            [Plugin("A")], new Dictionary<string, string>(), "Ghost", enable: true);

        Assert.False(impact.Allowed);
    }

    /// <summary>A preview must not persist anything — that is what makes it a preview.</summary>
    [Fact]
    public void PreviewLeavesTheSettingsUntouched()
    {
        var settings = Settings(("Storage", true));
        var before = new Dictionary<string, string>(settings);

        PluginActivation.PreviewChange([Plugin("Storage")], settings, "Storage", enable: false);

        Assert.Equal(before, settings);
    }
}
