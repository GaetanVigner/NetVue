using System.Drawing;
using System.Runtime.InteropServices;

using Photino.NET;

namespace NetVue.Host;

/// <summary>
/// Wraps Photino — see <see cref="IWindowRuntime"/>'s doc comment for why
/// this is the only file outside the PhotinoServer/Kestrel wiring in
/// NetVueHost.cs itself that references Photino.NET.
/// </summary>
internal sealed class PhotinoWindowRuntime : IWindowRuntime
{
    public void Run(WindowSpec spec, string url)
    {
        var window = new PhotinoWindow();

        // Assigned before anything else, and as a property rather than through
        // SetLogVerbosity(...) — that fluent method logs its own call before
        // applying the new value, so calling it would emit the one line this is
        // here to prevent. See WindowSpec.LogVerbosity for why the default
        // matters.
        window.LogVerbosity = spec.LogVerbosity;

        // Composed before anything else touches the window: Photino forwards this
        // to the engine's command line at creation, so it has no effect if set
        // afterwards.
        var browserArguments = string.Join(' ', new[]
        {
            // Chromium's own flag for "give me the high-performance adapter".
            // Verified to move both WebGL2 and WebGPU onto the discrete GPU;
            // --ignore-gpu-blocklist was tried alongside it and changed nothing,
            // so it is not included.
            spec.PreferHighPerformanceGpu ? "--force_high_performance_gpu" : null,
            spec.BrowserArguments,
        }.Where(argument => !string.IsNullOrWhiteSpace(argument)));

        if (browserArguments.Length > 0)
        {
            window.BrowserControlInitParameters = browserArguments;
        }

        window
            .SetTitle(spec.Title)
            .SetUseOsDefaultSize(false)
            .SetSize(new Size(spec.Width, spec.Height))
            .SetResizable(spec.Resizable)
            .SetTopMost(spec.Topmost);

        window.Chromeless = spec.Chromeless;
        window.FullScreen = spec.Fullscreen;

        if (!string.IsNullOrEmpty(spec.IconPath))
        {
            window.IconFile = spec.IconPath;
        }

        if (spec.Left.HasValue && spec.Top.HasValue)
        {
            window.SetUseOsDefaultLocation(false);
            window.SetLeft(spec.Left.Value);
            window.SetTop(spec.Top.Value);
        }
        else if (spec.Chromeless)
        {
            // Photino on Windows refuses Chromeless combined with
            // UseOsDefaultLocation ("Startup Parameters Are Not Valid: Size and
            // location must be specified") — and Center() alone does not clear
            // UseOsDefaultLocation. Without explicit left/top, compute a
            // centered, clamped position ourselves so chromeless "just works".
            var (left, top) = ComputeExplicitPosition(spec.Width, spec.Height,
                PrimaryScreenWidth(), PrimaryScreenHeight());
            window.SetUseOsDefaultLocation(false);
            window.SetLeft(left);
            window.SetTop(top);
        }
        else if (spec.Centered)
        {
            window.Center();
        }

        window.Load(url);
        window.WaitForClose(); // Starts the application event loop
    }

    /// <summary>
    /// Explicit position for a chromeless window with no left/top in the spec:
    /// centered on the primary screen, clamped to non-negative so a window
    /// larger than the screen still lands at the origin. Pure so
    /// NetVue.Host.Tests can pin the arithmetic without a real screen.
    /// </summary>
    internal static (int Left, int Top) ComputeExplicitPosition(int width, int height, int screenWidth, int screenHeight)
    {
        if (screenWidth <= 0 || screenHeight <= 0)
            return (100, 100); // metrics unavailable (headless session): safe, visible spot

        return (Math.Max(0, (screenWidth - width) / 2), Math.Max(0, (screenHeight - height) / 2));
    }

    private const int SM_CXSCREEN = 0;
    private const int SM_CYSCREEN = 1;

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    private static int PrimaryScreenWidth() => OperatingSystem.IsWindows() ? GetSystemMetrics(SM_CXSCREEN) : 0;
    private static int PrimaryScreenHeight() => OperatingSystem.IsWindows() ? GetSystemMetrics(SM_CYSCREEN) : 0;
}
