namespace NetVue.Host.Tests;

/// <summary>
/// Chromeless on Windows requires an explicit window position: Photino throws
/// "Startup Parameters Are Not Valid: Chromeless cannot be used with
/// UseOsDefaultLocation or UseOsDefaultSize" otherwise — seen live with a
/// chromeless + centered Window.json (KC.Updater panel). The runtime must
/// therefore compute an explicit position when the spec gives none.
/// </summary>
public class ChromelessPositionTests
{
    [Fact]
    public void Centered_on_the_primary_screen()
    {
        var (left, top) = PhotinoWindowRuntime.ComputeExplicitPosition(480, 640, 1920, 1080);

        Assert.Equal((1920 - 480) / 2, left);
        Assert.Equal((1080 - 640) / 2, top);
    }

    [Fact]
    public void Window_larger_than_the_screen_clamps_to_origin()
    {
        // A 1024x768 kiosk screen with a taller window: never negative
        // coordinates, the title-drag area must stay reachable.
        var (left, top) = PhotinoWindowRuntime.ComputeExplicitPosition(1280, 900, 1024, 768);

        Assert.Equal(0, left);
        Assert.Equal(0, top);
    }

    [Fact]
    public void Unknown_screen_metrics_fall_back_to_a_safe_visible_spot()
    {
        Assert.Equal((100, 100), PhotinoWindowRuntime.ComputeExplicitPosition(480, 640, 0, 0));
    }
}
