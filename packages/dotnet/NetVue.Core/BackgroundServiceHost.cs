using System.Collections.Concurrent;

namespace NetVue.Core;

/// <summary>
/// Starts, tracks and stops every <see cref="IBackgroundService"/> in the app.
///
/// The three failures this exists to make impossible, each a real hazard on an
/// appliance that runs unattended for weeks:
///
/// **Started twice.** Plugin discovery is asynchronous, and the ways it can run
/// again are easy to miss — a settings change that re-initialises a plugin, a
/// retry after a failed load. Two refresh loops against one cache is a data race
/// that surfaces only as occasionally wrong prices. <see cref="Start"/> is keyed
/// by <see cref="IBackgroundService.Name"/>, and a second call is a no-op that
/// reports itself rather than an exception every caller must remember to catch.
///
/// **Outliving the app.** Every service runs under one linked token, cancelled
/// by <see cref="StopAllAsync"/>. Nothing here ever creates a thread, so even a
/// service that ignores its token dies with the process — while one that honours
/// it gets to finish the write it was in the middle of.
///
/// **Taking the app down.** A service that throws must not reach the process's
/// unhandled-exception handler. Each is isolated, its failure recorded in its
/// status, and the others keep running.
///
/// Not a general-purpose scheduler, deliberately: it knows nothing about cron
/// expressions or ordering between services. One that must run at 3 a.m. works
/// that out itself.
/// </summary>
public sealed class BackgroundServiceHost : IAsyncDisposable
{
    /// <summary>
    /// How long <see cref="StopAllAsync"/> waits for services to notice
    /// cancellation before giving up on them.
    ///
    /// Bounded on purpose. A service that ignores its token must not be able to
    /// hold the window open: someone pressed close and the app has to go. Five
    /// seconds is long enough for a well-behaved service to finish a write, and
    /// short enough that nobody concludes the app has hung.
    /// </summary>
    public static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(5);

    private readonly CancellationTokenSource _shutdown = new();
    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private volatile bool _stopped;

    // Plain volatile fields, not auto-properties: State and LastError are
    // written from the service's own Task.Run continuation (RunAsync below,
    // or the Failed handler) and read from GetStatus()/StopAllAsync() on
    // whatever thread called those — a different thread from the writer, on
    // every one of these fields, every time. Same reasoning as _stopped
    // above; C# doesn't allow `volatile` on an auto-implemented property, so
    // this has to be a field-backed class rather than the property shorthand.
    private sealed class Entry(IBackgroundService service)
    {
        public IBackgroundService Service { get; } = service;
        public volatile Task? Task;
        public volatile BackgroundServiceState State = BackgroundServiceState.Running;
        public volatile string LastError = "";
        public int FailureCount;
    }

    /// <summary>
    /// Raised whenever a service fails, so the application can report it.
    ///
    /// An event rather than a logger dependency: NetVue.Core takes no logging
    /// framework, and the application has already decided how it reports.
    /// </summary>
    public event Action<string, Exception>? ServiceFailed;

    /// <summary>
    /// Starts one service, unless one of that name is already known.
    ///
    /// Returns false both for "already running" and for "we are shutting down".
    /// Both mean "not started", and neither is a distinction the caller should
    /// have to make. A service belonging to a plugin that is disabled and
    /// re-enabled without a restart hits the first case — precisely the
    /// duplicate this guards against.
    /// </summary>
    public bool Start(IBackgroundService service)
    {
        ArgumentNullException.ThrowIfNull(service);

        if (_stopped)
        {
            return false;
        }

        var entry = new Entry(service);
        if (!_entries.TryAdd(service.Name, entry))
        {
            return false;
        }

        if (service is PeriodicBackgroundService periodic)
        {
            periodic.Failed += (_, error) =>
            {
                entry.LastError = error.Message;
                Interlocked.Increment(ref entry.FailureCount);
                ServiceFailed?.Invoke(service.Name, error);
            };
        }

        // Task.Run, not a Thread: thread-pool work cannot keep the process
        // alive, which is the last line of defence against a ghost.
        entry.Task = Task.Run(() => RunAsync(entry), CancellationToken.None);
        return true;
    }

    /// <summary>Starts several, returning how many actually started — the rest were duplicates.</summary>
    public int StartAll(IEnumerable<IBackgroundService> services) => services.Count(Start);

    private async Task RunAsync(Entry entry)
    {
        try
        {
            await entry.Service.RunAsync(_shutdown.Token).ConfigureAwait(false);

            // Returned on its own. Not restarted: a service that decides it is
            // finished knows something the runner does not.
            entry.State = _shutdown.IsCancellationRequested
                ? BackgroundServiceState.Stopped
                : BackgroundServiceState.Completed;
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
        {
            entry.State = BackgroundServiceState.Stopped;
        }
        catch (Exception e)
        {
            // Isolated at the top of the service's own task, so nothing reaches
            // the process. The status is how this becomes visible; the event is
            // how it reaches the console.
            entry.State = BackgroundServiceState.Faulted;
            entry.LastError = e.Message;
            Interlocked.Increment(ref entry.FailureCount);
            ServiceFailed?.Invoke(entry.Service.Name, e);
        }
    }

    /// <summary>
    /// Cancels every service and waits, up to <see cref="StopTimeout"/>.
    ///
    /// Safe to call twice, and safe to call with nothing running — the shutdown
    /// path is not the place to be discovering a missing null check.
    /// </summary>
    public async Task StopAllAsync()
    {
        if (_stopped)
        {
            return;
        }

        _stopped = true;
        await _shutdown.CancelAsync().ConfigureAwait(false);

        var running = _entries.Values.Select(e => e.Task).OfType<Task>().ToArray();
        if (running.Length == 0)
        {
            return;
        }

        // One timeout for all of them, not one each: a single badly behaved
        // service must not add its five seconds on top of every other service's,
        // or shutting down a dozen could take a minute.
        var all = Task.WhenAll(running);
        var finished = await Task.WhenAny(all, Task.Delay(StopTimeout)).ConfigureAwait(false);

        if (finished != all)
        {
            foreach (var entry in _entries.Values.Where(e => e.State == BackgroundServiceState.Running))
            {
                entry.LastError = $"N'a pas répondu à l'arrêt en {StopTimeout.TotalSeconds:0} s.";
            }
        }
    }

    /// <summary>Every known service's state, for the diagnostics endpoint.</summary>
    public IReadOnlyList<BackgroundServiceStatus> GetStatus() =>
    [
        .. _entries.Values
            .Select(e => new BackgroundServiceStatus(e.Service.Name, e.State, e.LastError, e.FailureCount))
            .OrderBy(s => s.Name, StringComparer.Ordinal)
    ];

    /// <summary>True when a service of that name is already known — running, finished or faulted.</summary>
    public bool IsRegistered(string name) => _entries.ContainsKey(name);

    public async ValueTask DisposeAsync()
    {
        await StopAllAsync().ConfigureAwait(false);
        _shutdown.Dispose();
    }
}
