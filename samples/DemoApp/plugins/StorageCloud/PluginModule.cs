using Microsoft.Extensions.DependencyInjection;

namespace StorageCloud;

/// <summary>
/// A plugin that is installed, enabled, and STILL cannot run — the sample's
/// demonstration of a health check that fails.
///
/// It needs a remote endpoint and a token. Ship it with neither and it is not
/// broken: it is simply not configured yet, which is a different situation
/// from a service that is down, and calls for a different action from the
/// operator. Those two cases are reported distinctly on purpose:
///
///   no address / no token  -> NotConfigured : finish the settings
///   address unreachable    -> Unavailable   : go look at the network
///
/// A single "unhealthy" verdict for both is what makes an operator hunt in the
/// wrong place, which is why the distinction belongs in the contract rather
/// than in each plugin's wording.
///
/// It is also a child of Storage, so it demonstrates both axes at once: a
/// dependency that can take it down, and a health check that can too.
/// </summary>
public sealed class PluginModule : IAppModule
{
    public const string AddressSetting = "STORAGE_CLOUD_URL";
    public const string TokenSetting = "STORAGE_CLOUD_TOKEN";

    private IServiceProvider? _services;

    public string Name => "StorageCloud";

    public string ClientEntryScript => "index.js";

    public IReadOnlyList<string> RequiredPlugins => ["Storage"];

    public IReadOnlyList<ModuleRoute> GetRoutes() => [];

    /// <summary>
    /// OFF on a fresh install, because it cannot work without an address and a
    /// token. Shipping a plugin enabled when its first act is to fail is what
    /// teaches an operator to distrust the whole screen.
    /// </summary>
    public bool EnabledByDefault => false;

    public void ConfigureServices(IServiceCollection services)
    {
    }

    public void UseServices(IServiceProvider services) => _services = services;

    public IReadOnlyList<PluginSettingsSection> GetSettingsSections() =>
    [
        new PluginSettingsSection("storage-cloud", "Sauvegarde distante", [
            new PluginSettingField(AddressSetting, "Adresse du service", Default: "",
                Help: "Laissez vide pour voir ce plugin se signaler « non configuré »."),
            new PluginSettingField(TokenSetting, "Jeton", Type: "password", Default: ""),
        ], Category: "Démonstration", Group: "Stockage"),
    ];

    /// <summary>
    /// Deliberately fails out of the box, because a sample that only ever
    /// shows the happy path demonstrates nothing about failure handling.
    /// </summary>
    public Task<PluginHealth> CheckHealthAsync()
    {
        var settings = _services?.GetService<IDemoSettings>();
        var address = settings?.Get(AddressSetting) ?? "";
        var token = settings?.Get(TokenSetting) ?? "";

        if (string.IsNullOrWhiteSpace(address) || string.IsNullOrWhiteSpace(token))
        {
            // NotConfigured, not Unavailable: the operator has a field to fill
            // in, not a network to go and inspect. Reporting both the same way
            // is what sends them looking in the wrong place.
            return Task.FromResult(PluginHealth.NotConfigured(
                "Adresse ou jeton manquant — renseignez-les dans les réglages."));
        }

        // A real plugin would probe here. Reaching a fictional host would only
        // teach the reader that the sample lies, so it says what it would do.
        return Task.FromResult(PluginHealth.Degraded($"Configuré pour {address}, non vérifié."));
    }
}

/// <summary>
/// The host's settings, as this sample sees them.
///
/// Declared here rather than taken from the host app, because the demo host
/// has no settings service: NetVue deliberately does not impose one (see the
/// framework README on why). A real app resolves its own — PopinaKiosk2 uses
/// ISettingsRepository — and the plugin reads the same keys it declared.
/// </summary>
public interface IDemoSettings
{
    string? Get(string key);
}
