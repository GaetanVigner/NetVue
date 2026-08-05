using Microsoft.Extensions.DependencyInjection;
// IAppModule/ModuleRoute come from the NetVue.Core package (see this
// project's .csproj) via a global using for its namespace.

namespace Weather;

public sealed class PluginModule : IAppModule
{
    private static readonly string[] Conditions = ["Sunny", "Cloudy", "Rainy", "Snowy", "Windy"];

    public string Name => "Weather";

    // Must match the file emitted by client/vite.config.ts's build.lib.fileName.
    public string ClientEntryScript => "index.js";

    public IReadOnlyList<ModuleRoute> GetRoutes() => [];

    public void ConfigureServices(IServiceCollection services)
    {
        // Register plugin-specific backend services here, e.g.:
        // services.AddSingleton<IWeatherService, WeatherService>();
    }

    // DEMO ONLY: fake stand-in for whatever a real plugin might actually be
    // slow at connecting to on startup (a weather provider's API, here).
    public async Task InitializeAsync()
    {
        await Task.Delay(TimeSpan.FromSeconds(2.5));
    }

    // No real external weather API — deterministic, offline, no API key
    // needed for a template sample. Same city always returns the same
    // reading, giving the appearance of a real lookup without a network
    // dependency. WeatherCard.vue calls GET /api/Weather/current?city=...
    public void MapApi(IPluginApiBuilder api)
    {
        api.MapGet("current", query =>
        {
            var city = query.GetValueOrDefault("city", "").Trim();
            if (city.Length == 0)
            {
                return new { error = "city is required" };
            }

            var hash = StableHash(city.ToLowerInvariant());
            var condition = Conditions[hash % Conditions.Length];
            var temperatureC = -5 + hash / Conditions.Length % 40;

            return new { city, temperatureC, condition };
        });
    }

    private static int StableHash(string value)
    {
        // string.GetHashCode() is randomized per-process in .NET — need a
        // stable hash so the same city always maps to the same fake reading.
        unchecked
        {
            var hash = 17;
            foreach (var c in value)
            {
                hash = hash * 31 + c;
            }
            return Math.Abs(hash);
        }
    }
}
