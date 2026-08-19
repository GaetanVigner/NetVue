using NetVue.Core;
using Xunit;

namespace NetVue.Core.Tests;

/// <summary>
/// The three contract additions of 0.4.0. Each defends a decision that is easy
/// to reverse by accident, and whose reversal would only show up on a customer's
/// kiosk.
/// </summary>
public class PluginContractTests
{
    // ---- Health -----------------------------------------------------------

    /// <summary>
    /// The default must stay Unknown-and-usable. Making it Unavailable would
    /// silently disable every plugin written before this contract existed.
    /// </summary>
    [Fact]
    public void APluginThatDoesNotImplementAHealthCheckIsStillUsable()
    {
        // Through the interface: a default interface member is not visible
        // on the concrete type, which is exactly how a plugin that never heard
        // of this contract still answers.
        var health = ((IAppModule)new MapApiModule()).CheckHealthAsync().Result;

        Assert.Equal(PluginHealthState.Unknown, health.State);
        Assert.True(health.IsUsable);
    }

    [Fact]
    public void OnlyUnavailableStopsAPluginFromBeingOffered()
    {
        Assert.True(PluginHealth.Healthy().IsUsable);
        Assert.True(PluginHealth.Degraded("presque plus de papier").IsUsable);
        Assert.True(PluginHealth.Unknown().IsUsable);
        Assert.False(PluginHealth.Unavailable("plus de papier").IsUsable);
    }

    /// <summary>
    /// The reason is what an operator reads at a counter, so it must survive
    /// the round trip — "unhealthy" tells them nothing, "Plus de papier" tells
    /// them where to go.
    /// </summary>
    [Fact]
    public void AnUnavailablePluginCarriesTheReasonForAnOperator()
    {
        var health = ((IAppModule)new UnhealthyModule()).CheckHealthAsync().Result;

        Assert.Equal(PluginHealthState.Unavailable, health.State);
        Assert.Equal("Plus de papier.", health.Reason);
    }

    // ---- Required plugins -------------------------------------------------

    [Fact]
    public void APluginRequiresNothingByDefault()
    {
        Assert.Empty(((IAppModule)new MapApiModule()).RequiredPlugins);
    }

    [Fact]
    public void AChildDeclaresItsParent()
    {
        Assert.Equal(["Parent"], ((IAppModule)new ChildModule()).RequiredPlugins);
    }

    // ---- Settings categories ----------------------------------------------

    /// <summary>
    /// Both new parameters follow Fields with defaults. Positional
    /// construction is how every existing plugin builds a section, and moving
    /// them earlier would break all of them at once.
    /// </summary>
    [Fact]
    public void ASectionWithoutACategoryStaysAtTheTopLevel()
    {
        var section = new PluginSettingsSection("ads", "Publicité", []);

        Assert.Null(section.Category);
        Assert.Null(section.Group);
    }

    [Fact]
    public void ASectionCanDeclareItsTabAndSubTab()
    {
        var section = ((IAppModule)new CategorisedSettingsModule()).GetSettingsSections().Single();

        Assert.Equal("Paiement", section.Category);
        Assert.Equal("Terminaux", section.Group);
    }
}
