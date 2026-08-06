namespace NetVue.Host;

/// <summary>App-specific knobs for <see cref="NetVueHost.Run"/> — everything else about
/// running a NetVue app (plugin discovery, the startup overlay's backing endpoint, the
/// plugin API catch-all route) is fixed behavior, not configurable per app.</summary>
public sealed class NetVueHostOptions
{
    /// <summary>
    /// Customize the window beyond what Window.config specifies (or set it up
    /// entirely, if there's no Window.config next to the app's executable) —
    /// runs after the file, if any, has already been bound, so anything set
    /// here always wins for this run:
    /// <code>
    /// ConfigureWindow = window => window.Fullscreen = ShouldRunKiosk(),
    /// </code>
    /// </summary>
    public Action<WindowSpec>? ConfigureWindow { get; init; }

    /// <summary>When true, loads <see cref="DebugServerUrl"/> (a Vite dev server) instead
    /// of the built wwwroot/index.html — set this, then separately run `npm run dev` in
    /// the Client project alongside this app for frontend hot-reload.</summary>
    public bool IsDebugMode { get; init; }

    public string DebugServerUrl { get; init; } = "http://localhost:5173";

    /// <summary>Pass the app's own `string[] args` straight through — PhotinoServer parses
    /// a handful of its own flags out of these.</summary>
    public required string[] Args { get; init; }
}
