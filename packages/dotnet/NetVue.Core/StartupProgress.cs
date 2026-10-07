namespace NetVue.Core;

/// <summary>
/// Snapshot polled by the Vue shell's startup overlay via the App's
/// "/startup-status" endpoint.
/// </summary>
public sealed record StartupStatus(string Message, int Completed, int Total, bool Done);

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
///
/// The same instance lives for the whole process and is <see cref="Reset"/>
/// at the start of every hot reload: the shell reloads its page, polls this
/// again, and must see "not done" until the new composition is complete —
/// otherwise it would fetch a manifest that is being rewritten.
/// </summary>
public sealed class StartupProgress
{
    private readonly Lock _lock = new();
    private string _message = "Starting…";
    private int _completed;
    private int _total = 1;
    private bool _done;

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
    /// Starts over: not done, nothing completed, one step until
    /// <see cref="SetTotal"/> says otherwise. Called by the host at the start
    /// of a hot reload, BEFORE it tells the client to reload its page, so the
    /// reloaded page never observes the previous composition's Done.
    /// </summary>
    public void Reset(string message = "Restarting…")
    {
        lock (_lock)
        {
            _message = message;
            _completed = 0;
            _total = 1;
            _done = false;
        }
    }

    public StartupStatus Snapshot()
    {
        lock (_lock)
        {
            return new StartupStatus(_message, _completed, _total, _done);
        }
    }
}
