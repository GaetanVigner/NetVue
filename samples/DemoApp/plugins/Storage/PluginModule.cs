using Microsoft.Extensions.DependencyInjection;

namespace Storage;

/// <summary>
/// The PARENT of a plugin family, and the sample's demonstration of what
/// activation means.
///
/// It lays the groundwork others build on: a store that StorageNotes and
/// StorageCloud both need. On its own it does very little — which is exactly
/// the shape a real parent has (a loyalty plugin that owns the contract and
/// the registry, with one child per provider).
///
/// Three framework capabilities are shown here rather than described:
///
///  1. it can be switched off by an operator (CanBeDisabled), and
///  2. switching it off must take its children with it, because they cannot
///     work without the store — see StorageNotes.RequiredPlugins, and
///  3. it is enabled by default, so a fresh install works before anyone opens
///     the settings screen.
/// </summary>
public sealed class PluginModule : IAppModule
{
    public string Name => "Storage";

    public string ClientEntryScript => "index.js";

    public IReadOnlyList<ModuleRoute> GetRoutes() => [];

    /// <summary>
    /// Switchable, and enabled out of the box — this is the switch the demo is
    /// about. Turning it off must take StorageNotes and StorageCloud with it,
    /// and the settings screen must say so before it happens.
    /// </summary>
    public bool CanBeDisabled => true;

    public bool EnabledByDefault => true;

    public void ConfigureServices(IServiceCollection services) =>
        // What the children consume. Registered here so that a child loading
        // without this parent fails visibly rather than half-working.
        services.AddSingleton<IDemoStore, InMemoryDemoStore>();

    public IReadOnlyList<PluginSettingsSection> GetSettingsSections() =>
    [
        new PluginSettingsSection("storage", "Stockage", [
            new PluginSettingField("STORAGE_LABEL", "Nom du magasin", Default: "Réserve"),
        ], Category: "Démonstration", Group: "Stockage"),
    ];

    /// <summary>Nothing external to reach, so it can always run.</summary>
    public Task<PluginHealth> CheckHealthAsync() => Task.FromResult(PluginHealth.Healthy("Prêt."));
}

/// <summary>The service this family shares. Deliberately trivial.</summary>
public interface IDemoStore
{
    void Put(string key, string value);

    string? Get(string key);
}

internal sealed class InMemoryDemoStore : IDemoStore
{
    private readonly Dictionary<string, string> _values = [];

    public void Put(string key, string value) => _values[key] = value;

    public string? Get(string key) => _values.GetValueOrDefault(key);
}
