namespace NetVue.Core;

/// <summary>
/// Long-running work that outlives a single request: refreshing a cache,
/// polling a remote system, sweeping a folder.
///
/// The contract is deliberately one method. Everything that makes background
/// work go wrong on an appliance — starting twice, outliving the app, taking
/// the app down when it throws, spinning after a failure — is the runner's job
/// (<see cref="BackgroundServiceHost"/>), not each service's. A service that
/// had to get all of that right itself would get it wrong differently every
/// time.
///
/// Two rules for an implementation:
///
/// 1. **Honour the token.** It is cancelled when the app is shutting down, and
///    a service that ignores it is exactly the ghost this design exists to
///    prevent. Pass it to every await; do not catch
///    <see cref="OperationCanceledException"/> to keep going.
/// 2. **Never use a foreground thread.** Returning a Task that runs on the
///    thread pool is what makes the work die with the process even if the
///    orderly stop below fails. <c>new Thread { IsBackground = false }</c>
///    would keep the process alive after the window closed, with no window to
///    close it from.
/// </summary>
public interface IBackgroundService
{
    /// <summary>
    /// Identity, and the single-instance key: the runner refuses to start a
    /// second service with the same name. Use something stable and specific —
    /// "catalog-cache", not "refresher".
    /// </summary>
    string Name { get; }

    /// <summary>
    /// Runs until the token is cancelled. Returning early is allowed and means
    /// "done, nothing more to do" — the runner records it as completed rather
    /// than restarting it.
    /// </summary>
    Task RunAsync(CancellationToken cancellationToken);
}

/// <summary>
/// The common case: do something, wait, do it again, until shutdown.
///
/// Exists so a periodic service is a single <see cref="ExecuteAsync"/> method
/// rather than a hand-rolled while/delay/try-catch loop. Those loops are where
/// the same three bugs keep appearing: a swallowed cancellation that turns
/// shutdown into a hang, a throw that kills the loop silently so the cache is
/// never refreshed again, and a failure that retries in a tight spin.
/// </summary>
public abstract class PeriodicBackgroundService : IBackgroundService
{
    public abstract string Name { get; }

    /// <summary>How long to wait between runs, measured from the END of one run to the start of the next.</summary>
    public abstract TimeSpan Interval { get; }

    /// <summary>
    /// Whether to run once immediately rather than waiting out the first
    /// interval. True for a cache that is empty until the first run — nobody
    /// wants a fifteen-minute wait for the first catalogue.
    /// </summary>
    protected virtual bool RunImmediately => true;

    /// <summary>
    /// How long to wait after a failure, instead of <see cref="Interval"/>.
    ///
    /// Shorter than the interval on purpose: a failed refresh should be retried
    /// sooner than a successful one is repeated. Long enough that a permanently
    /// broken dependency is not hammered.
    /// </summary>
    protected virtual TimeSpan RetryDelay => TimeSpan.FromSeconds(30);

    /// <summary>
    /// One pass. Throwing is survivable — the runner records it and the loop
    /// tries again after <see cref="RetryDelay"/> — but a service that throws
    /// every time will say so in its status rather than in a log nobody reads.
    /// </summary>
    protected abstract Task ExecuteAsync(CancellationToken cancellationToken);

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        if (!RunImmediately)
        {
            await Task.Delay(Interval, cancellationToken).ConfigureAwait(false);
        }

        while (!cancellationToken.IsCancellationRequested)
        {
            var delay = Interval;
            try
            {
                await ExecuteAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Shutdown, not a failure. Rethrown so the runner records this
                // as a clean stop; swallowing it here would restart the loop
                // and hang the shutdown it was meant to obey.
                throw;
            }
            catch (Exception e)
            {
                Failed?.Invoke(this, e);
                delay = RetryDelay;
            }

            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Raised when <see cref="ExecuteAsync"/> throws. The runner subscribes so
    /// the failure reaches the service's status; a service may also use it to
    /// report in its own terms.
    /// </summary>
    public event Action<IBackgroundService, Exception>? Failed;
}

/// <summary>What a background service is doing, for the diagnostics endpoint and the tests.</summary>
public enum BackgroundServiceState
{
    /// <summary>Started and still running.</summary>
    Running = 0,

    /// <summary>Returned on its own — finished its work, not an error.</summary>
    Completed = 1,

    /// <summary>Stopped because the app is shutting down.</summary>
    Stopped = 2,

    /// <summary>Threw out of <see cref="IBackgroundService.RunAsync"/> and is no longer running.</summary>
    Faulted = 3,
}

/// <summary>
/// One service's state, in-process. <paramref name="LastError"/> is empty unless
/// something failed.
/// </summary>
public sealed record BackgroundServiceStatus(string Name, BackgroundServiceState State, string LastError, int FailureCount);

/// <summary>
/// The same thing as served by <c>GET /background-services</c>, with the state
/// as a NAME rather than an ordinal.
///
/// A diagnostics endpoint answering <c>"state": 0</c> is a diagnostics endpoint
/// nobody can read without the source open — and the whole reason it exists is
/// for somebody to look at a kiosk that is misbehaving. Same reasoning, same
/// shape, as PluginHealthReport and PluginActivationReport.
/// </summary>
public sealed record BackgroundServiceReport(string Name, string State, string LastError, int FailureCount)
{
    public static BackgroundServiceReport From(BackgroundServiceStatus status) =>
        new(status.Name, status.State.ToString(), status.LastError, status.FailureCount);
}

/// <summary>
/// A background service built when it starts, from the FINAL container of
/// the composition — not when the module declares it. A module's
/// <see cref="IAppModule.GetBackgroundServices"/> is called before the
/// container exists; a module whose loop needs its own registered services
/// returns one of these with the swappable provider it received in
/// <see cref="IAppModule.UseServices"/>:
/// <code>
/// public IReadOnlyList&lt;IBackgroundService&gt; GetBackgroundServices() =>
///     [new DeferredBackgroundService("catalog.cache", () => _services!.GetRequiredService&lt;CatalogCache&gt;())];
/// </code>
/// The runner starts services after the final container is swapped in, so
/// the factory runs against a complete composition.
/// </summary>
public sealed class DeferredBackgroundService(string name, Func<IBackgroundService> factory) : IBackgroundService
{
    public string Name => name;

    public Task RunAsync(CancellationToken cancellationToken) => factory().RunAsync(cancellationToken);
}
