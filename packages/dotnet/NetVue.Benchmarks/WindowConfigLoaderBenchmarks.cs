using BenchmarkDotNet.Attributes;
using Microsoft.Extensions.Configuration;
using NetVue.Host;

namespace NetVue.Benchmarks;

/// <summary>
/// WindowConfigLoader.Load() runs exactly once per app launch, so nothing
/// here is about a hot path — it's about a genuinely free win the .NET SDK
/// ships and NetVue.Host wasn't using: the Configuration Binding Source
/// Generator (see NetVue.Host.csproj's EnableConfigurationBindingGenerator,
/// https://learn.microsoft.com/dotnet/core/extensions/configuration-generator).
/// One MSBuild property, zero source changes at the call site, and the
/// binding for WindowSpec stops being reflection-based — which also means
/// this call site no longer needs reflection to work at all, relevant if
/// this framework's web port ever wants Native AOT.
///
/// Bind_Reflection's call to configuration.Bind(spec) is written directly in
/// THIS project, which does not set EnableConfigurationBindingGenerator —
/// interception is call-site-based, so this line is genuinely the old
/// reflection path, not a stale copy of it.
/// Bind_SourceGenerated calls WindowConfigLoader.Bind, whose
/// configuration.Bind(spec) call is written in NetVue.Host's own
/// compilation and is the one the generator actually rewrites.
/// </summary>
[MemoryDiagnoser]
public class WindowConfigLoaderBenchmarks
{
    private IConfiguration _configuration = null!;

    [GlobalSetup]
    public void Setup()
    {
        var json = """
            {
                "Title": "Demo Kiosk",
                "Width": 1280,
                "Height": 800,
                "Fullscreen": false,
                "Chromeless": true,
                "Resizable": true,
                "Topmost": false,
                "Centered": true,
                "Left": 100,
                "Top": 50,
                "IconPath": "app.ico"
            }
            """;

        _configuration = new ConfigurationBuilder()
            .AddJsonStream(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json)))
            .Build();
    }

    [Benchmark(Baseline = true)]
    public WindowSpec Bind_Reflection()
    {
        var spec = new WindowSpec();
        _configuration.Bind(spec);
        return spec;
    }

    [Benchmark]
    public WindowSpec Bind_SourceGenerated() => WindowConfigLoader.Bind(_configuration);
}
