namespace NetVue.Core;

/// <summary>Where the application is in its life, as the host sees it.</summary>
public enum LifecycleState
{
    /// <summary>The process started; plugins are being discovered and composed for the first time.</summary>
    Booting = 0,

    /// <summary>Composed and serving. The only state a customer ever sees.</summary>
    Running = 1,

    /// <summary>Tearing the previous composition down and building the next one — see <see cref="IAppLifecycle.ReloadAsync"/>.</summary>
    Reloading = 2,

    /// <summary>
    /// Composed WITHOUT initialising any plugin: the application's own
    /// services and screens only, so an operator can fix a configuration
    /// that stopped the normal start. Left by calling
    /// <see cref="IAppLifecycle.ReloadAsync"/>, which composes normally.
    /// </summary>
    SafeMode = 3,
}

/// <summary>What <see cref="IAppLifecycle.ReloadAsync"/> decided.</summary>
/// <param name="Accepted">True when a reload ran (or was already running and this call joined it).</param>
/// <param name="DeniedReason">
/// Why it did not, when it did not: the application's own guard said no (a
/// transaction is in progress, a payment is engaged), or the lifecycle was
/// still booting.
/// </param>
public sealed record ReloadResult(bool Accepted, string? DeniedReason = null)
{
    public static readonly ReloadResult Ok = new(true);

    public static ReloadResult Denied(string reason) => new(false, reason);
}

/// <summary>
/// The host's lifecycle, as the application and its plugins see it. Resolved
/// from the service container (the host registers the one instance as a
/// singleton), so an application endpoint — "Apply" on a settings screen, a
/// remote maintenance command — can ask for a reload without knowing how the
/// host does it.
///
/// **What a reload is.** The process, the window and the HTTP server stay.
/// Everything above them is torn down and rebuilt: background services are
/// stopped, every plugin is disposed and its load context unloaded, the
/// provider registries and the event bus are emptied, the service container
/// is rebuilt from the application's composition function, plugins are
/// discovered and initialised again, and the manifest is rewritten. The
/// client is then told to reload its page. This is how a configuration
/// change — a plugin switched on, a terminal address corrected — takes effect
/// without restarting the process.
///
/// **What it demands of the application.** Its composition
/// (<c>NetVueHostOptions.ConfigureServices</c>) is a function that may run
/// any number of times and must not capture process state; its long-lived
/// services are registered as instances or built by factories the host calls
/// per composition; and it says, through <c>NetVueHostOptions.ReloadGuard</c>,
/// when a reload must NOT happen.
/// </summary>
public interface IAppLifecycle
{
    LifecycleState State { get; }

    /// <summary>How many compositions have run, the first boot included. Increments on every successful reload.</summary>
    int Generation { get; }

    DateTimeOffset? LastReloadAt { get; }

    string? LastReloadReason { get; }

    /// <summary>
    /// Tears the current composition down and builds a new one — see the type's
    /// own doc comment. Returns once the new composition is complete, or at
    /// once with a denial when the application's guard refuses.
    ///
    /// Concurrent calls join the reload already in progress rather than
    /// queueing a second one: two operators pressing "Apply" within a second
    /// want one reload, not two.
    /// </summary>
    /// <param name="reason">Recorded, reported on <c>GET /lifecycle</c>, and published to the client. Say who asked and why.</param>
    Task<ReloadResult> ReloadAsync(string reason, CancellationToken cancellationToken = default);

    /// <summary>Raised on every state change, with the new state. Handlers must not block.</summary>
    event Action<LifecycleState>? StateChanged;
}

/// <summary>The lifecycle as served by <c>GET /lifecycle</c>.</summary>
public sealed record LifecycleReport(
    string State,
    int Generation,
    DateTimeOffset? LastReloadAt,
    string? LastReloadReason);

/// <summary>
/// Names of the events the host publishes on the <see cref="AppEventBus"/>
/// about its own lifecycle. Forwarded to the client like any other event, which
/// is how the Vue shell knows to reload its page.
/// </summary>
public static class LifecycleEvents
{
    /// <summary>A reload has been accepted and teardown is about to start. Payload: <see cref="LifecycleReport"/>. The client reloads its page on this.</summary>
    public const string Reloading = "lifecycle.reloading";

    /// <summary>The new composition is complete. Payload: <see cref="LifecycleReport"/>.</summary>
    public const string Reloaded = "lifecycle.reloaded";

    /// <summary>Any state change, including the two above and the first Running. Payload: <see cref="LifecycleReport"/>.</summary>
    public const string StateChanged = "lifecycle.state";
}
