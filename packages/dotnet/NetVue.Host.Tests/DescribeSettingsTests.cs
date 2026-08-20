using Microsoft.Extensions.DependencyInjection;
using NetVue.Core;
using NetVue.Host;
using Xunit;

namespace NetVue.Host.Tests;

/// <summary>
/// The settings manifest is built by asking each plugin, per request, rather
/// than from a snapshot taken during discovery. Two things have to hold for
/// that to be safe, and both are here.
/// </summary>
public class DescribeSettingsTests
{
    /// <summary>
    /// The point of asking per request: a plugin whose fields depend on its own
    /// configuration — a template picker that grows a field per placeholder in
    /// the selected file, say — must be able to report different fields on the
    /// next load. A snapshot could never do this.
    /// </summary>
    [Fact]
    public void ReflectsTheModulesCurrentSectionsRatherThanTheFirstAnswer()
    {
        var module = new MutableSettingsModule();

        var first = NetVueHost.DescribeSettings(module);
        Assert.Equal(["TEMPLATE"], first.Single().Fields.Select(f => f.Key));

        module.ExtraField = "TEMPLATE_Slogan";
        var second = NetVueHost.DescribeSettings(module);

        Assert.Equal(["TEMPLATE", "TEMPLATE_Slogan"], second.Single().Fields.Select(f => f.Key));
    }

    /// <summary>
    /// Asking per request runs plugin code while an operator is looking at the
    /// settings screen, so a plugin that enumerates printers or reads a file can
    /// now throw there. One plugin having a bad day must not blank out every
    /// other plugin's settings — the operator may be opening the screen
    /// precisely to fix it.
    /// </summary>
    [Fact]
    public void ReturnsNoSectionsWhenTheModuleThrowsRatherThanPropagating()
    {
        var sections = NetVueHost.DescribeSettings(new ThrowingSettingsModule());

        Assert.Empty(sections);
    }

    private sealed class MutableSettingsModule : IAppModule
    {
        public string? ExtraField { get; set; }

        public string Name => "Mutable";

        public string ClientEntryScript => "index.js";

        public IReadOnlyList<ModuleRoute> GetRoutes() => [];

        public void ConfigureServices(IServiceCollection services)
        {
        }

        public IReadOnlyList<PluginSettingsSection> GetSettingsSections()
        {
            var fields = new List<PluginSettingField> { new("TEMPLATE", "Template") };
            if (ExtraField is not null)
            {
                fields.Add(new PluginSettingField(ExtraField, "Slogan"));
            }

            return [new PluginSettingsSection("tpl", "Template", fields)];
        }
    }

    private sealed class ThrowingSettingsModule : IAppModule
    {
        public string Name => "Throwing";

        public string ClientEntryScript => "index.js";

        public IReadOnlyList<ModuleRoute> GetRoutes() => [];

        public void ConfigureServices(IServiceCollection services)
        {
        }

        public IReadOnlyList<PluginSettingsSection> GetSettingsSections() =>
            throw new InvalidOperationException("le lecteur est débranché");
    }
}
