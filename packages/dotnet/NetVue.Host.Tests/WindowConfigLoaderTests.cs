using Microsoft.Extensions.Configuration;
using Xunit;

namespace NetVue.Host.Tests;

/// <summary>
/// WindowConfigLoader.Bind is the one call site NetVue.Host.csproj's
/// EnableConfigurationBindingGenerator turns into generated, reflection-free
/// code for WindowSpec (see the csproj and NetVueJsonContext-style comment on
/// Bind itself) — these pin down that the generated binding still behaves
/// exactly like plain ConfigurationBinder.Bind: every key applied, missing
/// keys leaving WindowSpec's own defaults alone, including the nullable
/// Left/Top/IconPath properties.
///
/// Tests that touch Window.json on disk (Load_...) all live in this one
/// class so xUnit's "one test collection per class runs sequentially" default
/// keeps them from treading on each other's temp file.
/// </summary>
public class WindowConfigLoaderTests
{
    private static IConfiguration ConfigurationFrom(string json) =>
        new ConfigurationBuilder()
            .AddJsonStream(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json)))
            .Build();

    [Fact]
    public void Bind_AppliesEveryConfiguredValue()
    {
        var configuration = ConfigurationFrom("""
            {
                "Title": "Kiosk",
                "Width": 1280,
                "Height": 800,
                "Fullscreen": true,
                "Chromeless": true,
                "Resizable": false,
                "Topmost": true,
                "Centered": false,
                "Left": 100,
                "Top": 50,
                "IconPath": "app.ico"
            }
            """);

        var spec = WindowConfigLoader.Bind(configuration);

        Assert.Equal("Kiosk", spec.Title);
        Assert.Equal(1280, spec.Width);
        Assert.Equal(800, spec.Height);
        Assert.True(spec.Fullscreen);
        Assert.True(spec.Chromeless);
        Assert.False(spec.Resizable);
        Assert.True(spec.Topmost);
        Assert.False(spec.Centered);
        Assert.Equal(100, spec.Left);
        Assert.Equal(50, spec.Top);
        Assert.Equal("app.ico", spec.IconPath);
    }

    [Fact]
    public void Bind_LeavesWindowSpecsOwnDefaultsForKeysNotPresent()
    {
        var spec = WindowConfigLoader.Bind(ConfigurationFrom("""{ "Title": "Only Title" }"""));

        Assert.Equal("Only Title", spec.Title);
        Assert.Equal(1024, spec.Width);
        Assert.Equal(720, spec.Height);
        Assert.True(spec.Resizable);
        Assert.True(spec.Centered);
        Assert.Null(spec.Left);
        Assert.Null(spec.Top);
        Assert.Null(spec.IconPath);
    }

    [Fact]
    public void Bind_OnAnEmptyConfiguration_ReturnsAllDefaults()
    {
        var spec = WindowConfigLoader.Bind(ConfigurationFrom("{}"));

        var defaults = new WindowSpec();
        Assert.Equal(defaults.Title, spec.Title);
        Assert.Equal(defaults.Width, spec.Width);
        Assert.Equal(defaults.Height, spec.Height);
        Assert.Equal(defaults.Resizable, spec.Resizable);
        Assert.Equal(defaults.Centered, spec.Centered);
    }

    // --- Load() itself: the file-system + defaults-on-missing-file wiring
    // around Bind, none of which the generator touches.

    private static string WindowJsonPath => Path.Combine(AppContext.BaseDirectory, "Window.json");

    [Fact]
    public void Load_ReturnsDefaultsWhenNoWindowJsonExists()
    {
        Assert.False(File.Exists(WindowJsonPath));

        var spec = WindowConfigLoader.Load();

        Assert.Equal(new WindowSpec().Title, spec.Title);
    }

    [Fact]
    public void Load_ReadsAndBindsARealWindowJsonNextToTheExecutable()
    {
        File.WriteAllText(WindowJsonPath, """{ "Title": "From disk", "Width": 640 }""");
        try
        {
            var spec = WindowConfigLoader.Load();

            Assert.Equal("From disk", spec.Title);
            Assert.Equal(640, spec.Width);
        }
        finally
        {
            File.Delete(WindowJsonPath);
        }
    }

    [Fact]
    public void Load_FallsBackToDefaultsWhenWindowJsonIsMalformed()
    {
        File.WriteAllText(WindowJsonPath, "{ not valid json ");
        try
        {
            var spec = WindowConfigLoader.Load();

            Assert.Equal(new WindowSpec().Title, spec.Title);
        }
        finally
        {
            File.Delete(WindowJsonPath);
        }
    }

    // The two new knobs are bound from Window.json like everything else, and the
    // binding is source-generated (EnableConfigurationBindingGenerator), so a new
    // property that the generator does not pick up would silently stay at its
    // default rather than fail.
    [Fact]
    public void Bind_ReadsTheGpuAndBrowserArgumentOptions()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["PreferHighPerformanceGpu"] = "true",
                ["BrowserArguments"] = "--some-flag",
            })
            .Build();

        var spec = WindowConfigLoader.Bind(configuration);

        Assert.True(spec.PreferHighPerformanceGpu);
        Assert.Equal("--some-flag", spec.BrowserArguments);
    }

    // Defaults matter here more than usual: the discrete GPU costs real battery,
    // and raw browser arguments are a way to switch security features off.
    // Neither may become true or non-null by accident.
    [Fact]
    public void Bind_LeavesTheGpuAndBrowserArgumentOptionsOffByDefault()
    {
        var spec = WindowConfigLoader.Bind(new ConfigurationBuilder().Build());

        Assert.False(spec.PreferHighPerformanceGpu);
        Assert.Null(spec.BrowserArguments);
    }
}
