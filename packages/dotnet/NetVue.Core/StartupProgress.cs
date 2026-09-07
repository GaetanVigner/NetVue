namespace NetVue.Core;

/// <summary>
/// Snapshot polled by the Vue shell's startup overlay via the App's
/// "/startup-status" endpoint.
/// </summary>
/// <param name="AwaitingLaunch">
/// True only for a <c>NetVueHostOptions.TwoPhaseStartup</c> app, between
/// pre-launch discovery finishing and <c>POST /launch</c> being called — see
/// <see cref="StartupProgress.MarkAwaitingLaunch"/>. A single-phase app (the
/// default) never sets this; existing client code that only ever reads
/// <see cref="Done"/> keeps working exactly as before.
/// </param>
public sealed record StartupStatus(string Message, int Completed, int Total, bool Done, bool AwaitingLaunch = false);

/// <summary>
/// Minimal progress channel for the startup/plugin-loading phase. Call
/// <see cref="Report"/> anywhere in the startup sequence — each call is one
/// more visible line of progress, nothing else to wire up:
///
///   progress.Report("Checking configuration");
///   progress.Report("Loading Billing");
///
/// Plugin discovery runs on a background thread while the Photino window is
/// already open and showing the Vue shell's startup overlay, which polls
/// "/startup-status" over HTTP. That's a deliberate choice, not the obvious
/// one: pushing progress into the native window directly (Photino's
/// SendWebMessage) crashes when called from any thread other than the one
/// blocked inside WaitForClose() — reproduced during development. Polling
/// over HTTP from plain browser JS has no such constraint, so this type only
/// ever needs to be a thread-safe in-memory value, never touch Photino
/// itself.
/// </summary>
public sealed class StartupProgress
{
    private readonly Lock _lock = new();
    private string _message = "Starting…";
    private int _completed;
    private int _total = 1;
    private bool _done;
    private bool _awaitingLaunch;

    /// <summary>Call once discovery knows how many steps there'll be, before the first Report().</summary>
    public void SetTotal(int total)
    {
        lock (_lock)
        {
            _total = Math.Max(total, 1);
        }
    }

    /// <summary>Advances the step counter and updates the displayed message.</summary>
    public void Report(string message)
    {
        lock (_lock)
        {
            _message = message;
            _completed = Math.Min(_completed + 1, _total);
        }
    }

    /// <summary>Marks startup finished — the shell's overlay hides once it observes Done.</summary>
    public void Complete(string message = "Ready")
    {
        lock (_lock)
        {
            _message = message;
            _completed = _total;
            _done = true;
        }
    }

    /// <summary>
    /// Pre-launch discovery is done and there is nothing more to do until an
    /// operator (or the app itself) calls <c>POST /launch</c> — the shell
    /// shows its pre-launch screen (plugin activation, settings) rather than
    /// either the loading overlay or the real app. Only meaningful for a
    /// <c>TwoPhaseStartup</c> app; a single-phase one never calls this.
    /// </summary>
    public void MarkAwaitingLaunch(string message = "En attente du lancement")
    {
        lock (_lock)
        {
            _message = message;
            _completed = _total;
            _awaitingLaunch = true;
        }
    }

    /// <summary>
    /// Launch was triggered — resets the counters for phase 2's OWN progress
    /// (the same discovery a single-phase app runs immediately, now running
    /// for real) and clears <see cref="AwaitingLaunch"/>. <see cref="Done"/>
    /// stays false until <see cref="Complete"/> is called at the end of
    /// phase 2, exactly as it would for a single-phase app's one and only
    /// phase.
    /// </summary>
    public void BeginLaunch(string message = "Démarrage…")
    {
        lock (_lock)
        {
            _message = message;
            _completed = 0;
            _total = 1;
            _awaitingLaunch = false;
        }
    }

    public StartupStatus Snapshot()
    {
        lock (_lock)
        {
            return new StartupStatus(_message, _completed, _total, _done, _awaitingLaunch);
        }
    }
}
