using Microsoft.Extensions.DependencyInjection;

namespace StorageNotes;

/// <summary>
/// A CHILD that is meaningless without its parent — the sample's demonstration
/// of dependency.
///
/// It declares <see cref="RequiredPlugins"/>, and that one line is what makes
/// the host:
///
///  • initialise Storage BEFORE this plugin, so the store exists by the time
///    InitializeAsync runs here. Plugin folders are walked in filesystem order,
///    and "StorageNotes" sorts after "Storage" only by luck — a child named
///    "Acme" would have loaded first without this;
///  • skip this plugin entirely, with a reported reason, when Storage is not
///    installed at all;
///  • and, once the activation work lands, disable this plugin when an
///    operator switches Storage off — and warn them, before they confirm, that
///    this is one of the plugins going with it.
/// </summary>
public sealed class PluginModule : IAppModule
{
    private IServiceProvider? _services;

    public string Name => "StorageNotes";

    public string ClientEntryScript => "index.js";

    public IReadOnlyList<string> RequiredPlugins => ["Storage"];

    public IReadOnlyList<ModuleRoute> GetRoutes() => [];

    public void ConfigureServices(IServiceCollection services)
    {
    }

    public void UseServices(IServiceProvider services) => _services = services;

    public IReadOnlyList<PluginSettingsSection> GetSettingsSections() =>
    [
        new PluginSettingsSection("storage-notes", "Notes", [
            new PluginSettingField("STORAGE_NOTES_MAX", "Nombre de notes", Type: "number", Default: "50"),
        ], Category: "Démonstration", Group: "Stockage"),
    ];

    public Task InitializeAsync()
    {
        // Resolving the PARENT's service. This is the whole point of the
        // ordering guarantee: without it this line is a race, and the failure
        // would depend on how the two folders happen to sort.
        _services?.GetService<Storage.IDemoStore>()?.Put("notes.ready", "1");
        return Task.CompletedTask;
    }

    /// <summary>
    /// Healthy only if the parent's store actually arrived. A child that
    /// reports itself fine while its dependency is missing is worse than one
    /// that fails loudly.
    /// </summary>
    public Task<PluginHealth> CheckHealthAsync() =>
        Task.FromResult(_services?.GetService<Storage.IDemoStore>() is null
            ? PluginHealth.Unavailable("Le plugin Storage est absent ou désactivé.")
            : PluginHealth.Healthy("Prêt."));
}
