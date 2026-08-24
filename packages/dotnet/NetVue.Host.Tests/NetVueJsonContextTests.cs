using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using NetVue.Core;
using Xunit;

namespace NetVue.Host.Tests;

/// <summary>
/// NetVueHost.JsonOptions combines NetVueJsonContext's source-generated
/// metadata (for the shapes this host itself serializes) with the ordinary
/// reflection-based resolver as a fallback (for a plugin's own, unknowable
/// at compile time, API response). This only pays for itself if the fast
/// path produces byte-identical output to plain reflection — these tests
/// pin that down for every shape currently in the context, and prove the
/// fallback still works for a type the context knows nothing about.
/// </summary>
public class NetVueJsonContextTests
{
    private static readonly JsonSerializerOptions ReflectionOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private static readonly JsonSerializerOptions CombinedOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        TypeInfoResolver = JsonTypeInfoResolver.Combine(NetVueJsonContext.Default, new DefaultJsonTypeInfoResolver()),
    };

    [Fact]
    public void PluginManifest_SerializesIdenticallyToReflection()
    {
        var manifest = new PluginManifest([
            new PluginManifestEntry("Weather", "/plugins/weather/index.js",
                [new ModuleRoute("/weather", "WeatherView", "weather")], "/plugins/weather/style.css"),
            new PluginManifestEntry("Calculator", "/plugins/calculator/index.js", []),
        ]);

        Assert.Equal(
            JsonSerializer.Serialize(manifest, ReflectionOptions),
            JsonSerializer.Serialize(manifest, CombinedOptions));
    }

    [Fact]
    public void PluginSettingsManifest_SerializesIdenticallyToReflection()
    {
        var manifest = new PluginSettingsManifest([
            new PluginSettingsGroup("Weather", [
                new PluginSettingsSection("weather-api", "API", [
                    new PluginSettingField("WEATHER_API_KEY", "Clé API", Type: "password", Help: "Depuis le portail fournisseur"),
                ], Category: "Météo"),
            ]),
        ]);

        Assert.Equal(
            JsonSerializer.Serialize(manifest, ReflectionOptions),
            JsonSerializer.Serialize(manifest, CombinedOptions));
    }

    [Fact]
    public void PluginHealthReportArray_SerializesIdenticallyToReflection()
    {
        PluginHealthReport[] reports =
        [
            new("Weather", nameof(PluginHealthState.Healthy), "", true),
            new("Printer", nameof(PluginHealthState.Unavailable), "Plus de papier.", false),
        ];

        Assert.Equal(
            JsonSerializer.Serialize(reports, ReflectionOptions),
            JsonSerializer.Serialize(reports, CombinedOptions));
    }

    [Fact]
    public void StartupStatus_SerializesIdenticallyToReflection()
    {
        var status = new StartupStatus("Loading Weather", 2, 5, false);

        Assert.Equal(
            JsonSerializer.Serialize(status, ReflectionOptions),
            JsonSerializer.Serialize(status, CombinedOptions));
    }

    [Fact]
    public void BackgroundServiceReportArray_SerializesIdenticallyToReflection()
    {
        BackgroundServiceReport[] reports =
        [
            new("catalog-cache", nameof(BackgroundServiceState.Running), "", 0),
            new("housekeeping", nameof(BackgroundServiceState.Faulted), "boom", 3),
        ];

        Assert.Equal(
            JsonSerializer.Serialize(reports, ReflectionOptions),
            JsonSerializer.Serialize(reports, CombinedOptions));
    }

    // DispatchToPluginAsync serializes whatever a plugin's own handler
    // returned — a type NetVueJsonContext was never told about. The combined
    // resolver has to fall through to reflection for that case rather than
    // throwing NotSupportedException, which is what a source-gen-only
    // resolver (no fallback) would do here.
    [Fact]
    public void ArbitraryPluginReturnType_StillSerializesViaReflectionFallback()
    {
        var pluginResponse = new { total = 42, items = new[] { "a", "b" } };

        var json = JsonSerializer.Serialize(pluginResponse, CombinedOptions);

        Assert.Equal("""{"total":42,"items":["a","b"]}""", json);
    }
}
