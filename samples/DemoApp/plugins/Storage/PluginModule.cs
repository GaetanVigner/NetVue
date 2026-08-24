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

    /// <summary>
    /// A background service, declared rather than started.
    ///
    /// Watch what the framework does with it, because none of this is in the
    /// service itself: it starts only if this plugin is ACTIVE (switch Storage
    /// off in the settings screen and the loop is not there), it cannot be
    /// started twice under the same name, it stops when the window closes, and
    /// if it throws the app keeps running with the failure visible at
    /// <c>GET /background-services</c>.
    /// </summary>
    public IReadOnlyList<IBackgroundService> GetBackgroundServices() => [new HousekeepingService()];
}

/// <summary>
/// The sample's background service: it stamps a counter into the store every
/// few seconds, so you can watch it work by reloading the page.
///
/// The point of the sample is how little there is here. No while loop, no
/// try/catch, no CancellationTokenSource, no "am I already running" flag — all
/// of that is <see cref="PeriodicBackgroundService"/> and
/// <see cref="BackgroundServiceHost"/>. What is left is the actual work.
/// </summary>
public sealed class HousekeepingService : PeriodicBackgroundService
{
    private int _passes;

    /// <summary>
    /// The single-instance key. Stable and specific: the runner refuses a
    /// second service with this name, which is what stops two loops writing to
    /// one store.
    /// </summary>
    public override string Name => "storage-housekeeping";

    public override TimeSpan Interval => TimeSpan.FromSeconds(5);

    protected override Task ExecuteAsync(CancellationToken cancellationToken)
    {
        _passes++;

        // Uncomment to watch a failure being contained: the app keeps running,
        // the loop keeps trying, and /background-services shows the message and
        // the failure count.
        // if (_passes == 2) throw new InvalidOperationException("échec simulé");

        Console.WriteLine($"[storage-housekeeping] passe {_passes}");
        return Task.CompletedTask;
    }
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
