using System.Drawing;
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
        else if (spec.Centered)
        {
            window.Center();
        }

        window.Load(url);
        window.WaitForClose(); // Starts the application event loop
    }
}
