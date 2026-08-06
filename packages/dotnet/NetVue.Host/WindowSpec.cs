namespace NetVue.Host;

/// <summary>
/// Everything about the main window's appearance/placement — bound from
/// Window.config (see <see cref="WindowConfigLoader"/>) and/or set in code
/// via <see cref="NetVueHostOptions.ConfigureWindow"/>, which always wins
/// for whatever it touches since it runs after the file is bound.
///
/// Deliberately has no dependency on Photino or any other windowing
/// library: <see cref="NetVueHost.Run"/> resolves this against whichever
/// <see cref="IWindowRuntime"/> is active (<see cref="PhotinoWindowRuntime"/>
/// today) through an internal adapter, so swapping the underlying library
/// later changes neither this type nor the Window.config file format.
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
}
