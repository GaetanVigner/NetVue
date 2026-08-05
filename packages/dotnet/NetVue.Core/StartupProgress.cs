namespace NetVue.Core;

/// <summary>Snapshot polled by the Vue shell's startup overlay via the App's "/startup-status" endpoint.</summary>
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

    public StartupStatus Snapshot()
    {
        lock (_lock)
        {
            return new StartupStatus(_message, _completed, _total, _done);
        }
    }
}
