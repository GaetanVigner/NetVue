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
        var window = new PhotinoWindow()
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
