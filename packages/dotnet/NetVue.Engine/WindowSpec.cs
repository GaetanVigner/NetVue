namespace NetVue.Host;

/// <summary>
/// Everything about the main window's appearance/placement — bound from
/// Window.json (see <see cref="WindowConfigLoader"/>) and/or set in code
/// via <see cref="NetVueHostOptions.ConfigureWindow"/>, which always wins
/// for whatever it touches since it runs after the file is bound.
///
/// Deliberately has no dependency on Photino or any other windowing
/// library: <see cref="NetVueHost.Run"/> resolves this against whichever
/// <see cref="IWindowRuntime"/> is active (<see cref="PhotinoWindowRuntime"/>
/// today) through an internal adapter, so swapping the underlying library
/// later changes neither this type nor the Window.json file format.
/// </summary>
public sealed class WindowSpec
{
    public string Title { get; set; } = "NetVue App";

    public int Width { get; set; } = 1024;

    public int Height { get; set; } = 720;

    public bool Fullscreen { get; set; }

    /// <summary>No title bar/borders/native chrome.</summary>
    public bool Chromeless { get; set; }

    public bool Resizable { get; set; } = true;

    public bool Topmost { get; set; }

    /// <summary>Ignored if <see cref="Left"/>/<see cref="Top"/> are both set.</summary>
    public bool Centered { get; set; } = true;

    public int? Left { get; set; }

    public int? Top { get; set; }

    /// <summary>Path to a .ico file, relative to the app's own output directory (next to the .exe).</summary>
    public string? IconPath { get; set; }

    /// <summary>
    /// How chatty the underlying windowing library is on stdout. 0 = silent,
    /// which is the default here and deliberately NOT the default Photino
    /// itself uses.
    ///
    /// **Why this is a performance setting and not a preference.**
    /// PhotinoWindow ships with <c>LogVerbosity = 2</c>, and its private
    /// <c>Log</c> method tests that value INSIDE itself — so all 57 of its
    /// <c>Log($".SetTitle({value})")</c>-style call sites build their
    /// interpolated string whether or not anything will read it, and at
    /// verbosity 2 each one then goes on to <c>Console.WriteLine</c>. Worse, the
    /// line it writes interpolates <c>Title</c>, whose getter is a native
    /// round trip through <c>Photino_GetTitle</c> once the window exists. So
    /// leaving Photino's default in place means every window interaction pays
    /// for a console write plus an extra P/Invoke it did not ask for.
    ///
    /// Raise it to 1 or 2 when debugging window creation itself; a shipped app
    /// wants 0. Measured in NetVue.Benchmarks' PhotinoLogBenchmarks.
    /// </summary>
    public int LogVerbosity { get; set; }

    /// <summary>
    /// Ask the WebView to render on the machine's discrete GPU rather than the
    /// integrated one. Defaults to false.
    ///
    /// On a laptop with switchable graphics the browser engine picks the
    /// integrated adapter by default, and it does so silently — measured on a
    /// machine with both an Intel UHD and an NVIDIA RTX A2000, the WebView
    /// reported <c>ANGLE (Intel, Intel(R) UHD Graphics …)</c> for both WebGL2 and
    /// WebGPU until told otherwise. Setting this flips both to the discrete
    /// adapter.
    ///
    /// Off by default because it is a real trade: the discrete GPU draws
    /// substantially more power, which on a battery-powered device matters more
    /// than frame rate for most applications. Turn it on for an app whose job is
    /// rendering — a 3D view, a game, a simulation.
    /// </summary>
    public bool PreferHighPerformanceGpu { get; set; }

    /// <summary>
    /// Extra command-line arguments for the underlying browser engine, appended
    /// after anything <see cref="PreferHighPerformanceGpu"/> contributes.
    ///
    /// An escape hatch, and a sharp one: these go straight to the engine's
    /// command line, so a wrong flag can disable security features rather than
    /// fail loudly. <c>--disable-web-security</c> is the obvious example of
    /// something that looks like a fix during development and is a hole in
    /// production.
    ///
    /// Note in particular that <c>SharedArrayBuffer</c> does NOT need a flag
    /// here: use <see cref="NetVueHostOptions.CrossOriginIsolated"/>, which
    /// obtains it through the isolation headers. Enabling it by flag instead
    /// grants shared memory with the Spectre mitigations it exists to require
    /// switched off.
    /// </summary>
    public string? BrowserArguments { get; set; }
}
