using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using BenchmarkDotNet.Attributes;
using NetVue.Core;
using NetVue.Host;

namespace NetVue.Benchmarks;

/// <summary>
/// Compares plain reflection-based System.Text.Json against
/// NetVueJsonContext's source-generated metadata, combined with a reflection
/// fallback the same way NetVueHost.JsonOptions does — for the handful of
/// shapes the host itself serializes (manifest.json, /startup-status,
/// /plugin-health, /plugin-settings). See NetVueJsonContext's doc comment for
/// why a plugin's own API response can't go through the source-gen path.
/// </summary>
[MemoryDiagnoser]
public class JsonSerializationBenchmarks
{
    private static readonly JsonSerializerOptions ReflectionOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private static readonly JsonSerializerOptions CombinedSourceGenOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        TypeInfoResolver = JsonTypeInfoResolver.Combine(NetVueJsonContext.Default, new DefaultJsonTypeInfoResolver()),
    };

    private PluginManifest _manifest = null!;
    private PluginHealthReport[] _healthReports = null!;
    private StartupStatus _status = null!;
    private BackgroundServiceReport[] _backgroundServiceReports = null!;

    [GlobalSetup]
    public void Setup()
    {
        // Five plugins with a couple of routes each — a generous kiosk
        // install, not an edge case.
        _manifest = new PluginManifest([.. Enumerable.Range(0, 5).Select(i => new PluginManifestEntry(
            $"Plugin{i}",
            $"/plugins/plugin-{i}/index.js",
            [new ModuleRoute($"/plugin-{i}", $"Plugin{i}View", $"plugin-{i}")],
            $"/plugins/plugin-{i}/style.css"))]);

        _healthReports = [.. Enumerable.Range(0, 5).Select(i =>
            new PluginHealthReport($"Plugin{i}", nameof(PluginHealthState.Healthy), "", true))];

        _status = new StartupStatus("Loading Plugin3", 3, 6, false);

        _backgroundServiceReports = [.. Enumerable.Range(0, 5).Select(i =>
            new BackgroundServiceReport($"service-{i}", nameof(BackgroundServiceState.Running), "", 0))];
    }

    [Benchmark(Baseline = true)]
    public string SerializeManifest_Reflection() => JsonSerializer.Serialize(_manifest, ReflectionOptions);

    [Benchmark]
    public string SerializeManifest_SourceGen() => JsonSerializer.Serialize(_manifest, CombinedSourceGenOptions);

    [Benchmark]
    public string SerializeHealthReports_Reflection() => JsonSerializer.Serialize(_healthReports, ReflectionOptions);

    [Benchmark]
    public string SerializeHealthReports_SourceGen() => JsonSerializer.Serialize(_healthReports, CombinedSourceGenOptions);

    [Benchmark]
    public string SerializeStartupStatus_Reflection() => JsonSerializer.Serialize(_status, ReflectionOptions);

    [Benchmark]
    public string SerializeStartupStatus_SourceGen() => JsonSerializer.Serialize(_status, CombinedSourceGenOptions);

    [Benchmark]
    public string SerializeBackgroundServiceReports_Reflection() =>
        JsonSerializer.Serialize(_backgroundServiceReports, ReflectionOptions);

    [Benchmark]
    public string SerializeBackgroundServiceReports_SourceGen() =>
        JsonSerializer.Serialize(_backgroundServiceReports, CombinedSourceGenOptions);
}
