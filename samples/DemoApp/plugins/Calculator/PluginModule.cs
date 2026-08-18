using Microsoft.Extensions.DependencyInjection;
// IAppModule/ModuleRoute come from the NetVue.Core package (see this
// project's .csproj) via a global using for its namespace.

namespace Calculator;

public sealed class PluginModule : IAppModule
{
    public string Name => "Calculator";

    // Must match the file emitted by client/vite.config.ts's build.lib.fileName.
    public string ClientEntryScript => "index.js";

    public IReadOnlyList<ModuleRoute> GetRoutes() => [];

    public void ConfigureServices(IServiceCollection services)
    {
        // Register plugin-specific backend services here, e.g.:
        // services.AddSingleton<ICalculatorService, CalculatorService>();
    }

    // DEMO ONLY: fake stand-in for whatever a real plugin might actually be
    // slow at on startup (loading currency/unit conversion tables, here).
    public async Task InitializeAsync()
    {
        await Task.Delay(TimeSpan.FromSeconds(1.2));
    }

    // The actual arithmetic happens here, server-side — CalculatorCard.vue
    // just sends operands and displays whatever comes back, rather than
    // computing the result itself. One method per operator via [PluginApi]
    // instead of a manual switch on an "op" query parameter or a MapApi
    // block — reads like a small list of controller actions. (MapApi is the
    // better fit when a handler needs to close over something built inline;
    // both populate the same registry and can be mixed freely.)
    [PluginApi("add")]
    public object Add(IReadOnlyDictionary<string, string> query) => Calculate(query, static (a, b) => a + b);

    [PluginApi("subtract")]
    public object Subtract(IReadOnlyDictionary<string, string> query) => Calculate(query, static (a, b) => a - b);

    [PluginApi("multiply")]
    public object Multiply(IReadOnlyDictionary<string, string> query) => Calculate(query, static (a, b) => a * b);

    [PluginApi("divide")]
    public object Divide(IReadOnlyDictionary<string, string> query) =>
        Calculate(query, static (a, b) => b != 0 ? a / b : null);

    // Demonstrates MapPost: a query string can't carry a list, so "sum an
    // arbitrary number of operands" needs a request body. Note the parameter
    // shape — a POST handler takes the whole PluginApiRequest so it can call
    // ReadJson<T>(), where a GET handler just takes the query dictionary.
    public void MapApi(IPluginApiBuilder api)
    {
        api.MapPost("sum", request =>
        {
            var payload = request.ReadJson<SumRequest>();
            if (payload?.Operands is null || payload.Operands.Count == 0)
            {
                return new { error = "operands must be a non-empty array" };
            }

            return new { operands = payload.Operands, result = payload.Operands.Sum() };
        });
    }

    private sealed record SumRequest(List<double> Operands);

    private static object Calculate(IReadOnlyDictionary<string, string> query, Func<double, double, double?> op)
    {
        if (!double.TryParse(query.GetValueOrDefault("a"), out var a) ||
            !double.TryParse(query.GetValueOrDefault("b"), out var b))
        {
            return new { error = "a and b must be numbers" };
        }

        var result = op(a, b);
        return result is null ? new { error = "cannot divide by zero" } : new { a, b, result };
    }
}
