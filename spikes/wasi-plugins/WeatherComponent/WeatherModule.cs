using Microsoft.Extensions.DependencyInjection;
using NetVue.Core;

namespace WeatherComponent;

/// <summary>
/// An ordinary NetVue plugin — same contract, same MapApi / [PluginApi] as a
/// .NET plugin (this is samples/DemoApp's Weather plus two Calculator
/// endpoints). Nothing here knows it runs inside WebAssembly.
/// </summary>
public sealed class WeatherModule : IAppModule
{
    private static readonly string[] Conditions = ["Sunny", "Cloudy", "Rainy", "Snowy", "Windy"];

    public string Name => "WasmWeather";

    public string ClientEntryScript => "index.js";

    public IReadOnlyList<ModuleRoute> GetRoutes() => [];

    public void ConfigureServices(IServiceCollection services) { }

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
            return new { city, temperatureC = -5 + hash / Conditions.Length % 40, condition = Conditions[hash % Conditions.Length], runtime = "wasi" };
        });

        api.MapPost("sum", request => request.ReadJson<SumRequest>() is { Operands.Count: > 0 } body
            ? new { operands = body.Operands, result = body.Operands.Sum() }
            : new { error = "operands must be a non-empty array" });
    }

    [PluginApi("add")]
    public object Add(IReadOnlyDictionary<string, string> query) =>
        double.TryParse(query.GetValueOrDefault("a"), out var a) && double.TryParse(query.GetValueOrDefault("b"), out var b)
            ? new { a, b, result = a + b }
            : new { error = "a and b must be numbers" };

    private sealed record SumRequest(List<double> Operands);

    private static int StableHash(string value)
    {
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
