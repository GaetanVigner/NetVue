using System.Net.Http;
using System.Text;
using System.Text.Json;
using BenchmarkDotNet.Attributes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using NetVue.Core;

namespace NetVue.Benchmarks;

/// <summary>
/// The number that reframes every other benchmark in this project.
///
/// NetVue does not use Photino's IPC at all: `grep -r SendWebMessage` over
/// packages/ and samples/ finds only comments. The Vue shell reaches its
/// plugins with `fetch('/api/{plugin}/{subPath}')` over a Kestrel static-file
/// server bound to localhost, so EVERY plugin API call is a full HTTP round
/// trip — socket, request parse, routing, middleware, JSON in, JSON out,
/// response write — inside a single desktop process talking to itself.
///
/// PluginApiDispatchBenchmarks measures what happens once that request has
/// already arrived: ~0.5 µs. This measures what it costs to arrive. Until
/// both numbers are on the same page, optimizing the 0.5 µs is optimizing
/// the wrong end of the call.
///
/// `InProcessDispatch` is the floor for a transport that hands the payload
/// straight to the module (Photino's WebMessageReceived, or a custom scheme
/// handler) — it does the same JSON deserialize/serialize work an IPC
/// transport would still have to do, and none of the HTTP work. The gap
/// between the two rows is what a transport swap is worth, not a guess at it.
/// </summary>
[MemoryDiagnoser]
public class TransportBenchmarks
{
    private WebApplication _app = null!;
    private HttpClient _client = null!;
    private string _baseUrl = null!;
    private readonly RealisticPluginModule _module = new();

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    [GlobalSetup]
    public void Setup()
    {
        // Deliberately the same shape NetVueHost.Run builds: one catch-all
        // route dispatching through a module lookup, Results.Json on the way
        // out. Not PhotinoServer.CreateStaticFileServer itself (that one
        // wants a wwwroot on disk and picks its own port), but the request
        // pipeline a plugin call actually travels is identical.
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        _app = builder.Build();

        _app.MapMethods(
            "/api/{plugin}/{*subPath}",
            ["GET", "POST"],
            async (string plugin, string? subPath, HttpRequest request) =>
            {
                var body = "";
                if (!HttpMethods.IsGet(request.Method))
                {
                    using var reader = new StreamReader(request.Body);
                    body = await reader.ReadToEndAsync();
                }

                var result = await ((IAppModule)_module).HandleApiRequestAsync(new PluginApiRequest
                {
                    Method = request.Method.ToUpperInvariant(),
                    SubPath = subPath ?? "",
                    Query = NetVue.Host.NetVueHost.ToQueryDictionary(request.Query),
                    Body = body,
                });

                return result is null ? Results.NotFound() : Results.Json(result, JsonOptions);
            });

        _app.StartAsync().GetAwaiter().GetResult();
        _baseUrl = _app.Urls.First();
        _client = new HttpClient { BaseAddress = new Uri(_baseUrl) };

        // Warm the connection, the route table and the JSON type model, so the
        // measurement is steady-state per-call cost and not first-call setup.
        _client.GetStringAsync("/api/RealisticPlugin/echo?value=x").GetAwaiter().GetResult();
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _client.Dispose();
        _app.StopAsync().GetAwaiter().GetResult();
        ((IAsyncDisposable)_app).DisposeAsync().GetAwaiter().GetResult();
    }

    // ── Over the wire: what the Vue shell does today ──────────────────────

    [Benchmark(Baseline = true, Description = "GET over Kestrel loopback (today)")]
    public async Task<string> HttpLoopback_Get() =>
        await _client.GetStringAsync("/api/RealisticPlugin/echo?value=x");

    [Benchmark(Description = "POST+body over Kestrel loopback (today)")]
    public async Task<string> HttpLoopback_Post()
    {
        using var content = new StringContent("""{"message":"x"}""", Encoding.UTF8, "application/json");
        using var response = await _client.PostAsync("/api/RealisticPlugin/submit", content);
        return await response.Content.ReadAsStringAsync();
    }

    // ── In process: the floor an IPC transport would land near ────────────

    // Same deserialize-request/serialize-response work, no HTTP. The response
    // is materialized as a string on purpose so this row is not accidentally
    // cheaper than the HTTP rows by skipping serialization altogether.
    [Benchmark(Description = "In-process dispatch, same JSON work")]
    public async Task<string> InProcessDispatch_Get()
    {
        var result = await ((IAppModule)_module).HandleApiRequestAsync(
            PluginApiRequest.Get("echo", new Dictionary<string, string> { ["value"] = "x" }));
        return JsonSerializer.Serialize(result, JsonOptions);
    }

    [Benchmark(Description = "In-process dispatch + body, same JSON work")]
    public async Task<string> InProcessDispatch_Post()
    {
        var result = await ((IAppModule)_module).HandleApiRequestAsync(
            PluginApiRequest.Post("submit", """{"message":"x"}"""));
        return JsonSerializer.Serialize(result, JsonOptions);
    }
}
