// Capacity harness — the question BenchmarkDotNet structurally cannot answer.
//
// TransportBenchmarks measures ONE request at a time and reports a mean: 182 us
// per plugin API call over the Kestrel loopback. That is a latency number. It
// says nothing about what happens when the WebView issues twenty fetches at
// once, which is exactly what NetVue's own startup does (loadPlugins imports
// every plugin bundle, every card polls its own endpoint). Under concurrency the
// interesting failures are different in kind: thread-pool starvation, socket
// exhaustion on loopback, contention on the shared dispatch dictionaries, and a
// p99 that bears no relation to the mean.
//
// So this measures throughput and the latency DISTRIBUTION at a given
// concurrency level, against the real NetVue.Host pipeline (same catch-all
// route, same module dispatch, same JSON options), and it does it at several
// concurrency levels so the shape of the curve is visible rather than one point
// on it.
//
// Deliberately not NBomber/Gatling: those are worth adopting if this becomes a
// standing CI gate, but for an audit an in-repo harness with no new dependency
// is easier to trust and to read — every number below can be traced to the loop
// that produced it.

using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NetVue.Core;

namespace NetVue.Probes;

/// <summary>
/// Run with: dotnet run --project packages/dotnet/NetVue.Probes -- load [flavour] [requests]
/// </summary>
internal static class LoadProbe
{
    public static async Task RunAsync(string[] args)
    {

        // "kestrel"        — the cached dispatch table (today, after this audit's change)
        // "kestrel-remap"   — the same server with RemapApiPerRequest = true, i.e. the
        //                     per-request rebuild that was the default before. The point
        //                     is not the mean (PluginApiDispatchBenchmarks already has
        //                     that) but whether 8.5x the allocation per request shows up
        //                     in the TAIL, which is what a user actually perceives.
        // "inproc"          — no HTTP at all: the same dispatch called directly, same
        //                     percentile machinery. The floor.
        var flavour = args.Length > 0 ? args[0] : "kestrel";
        var totalRequests = args.Length > 1 ? int.Parse(args[1]) : 20_000;

        IAppModule module = flavour == "kestrel-remap"
            ? new RemappingLoadPluginModule()
            : new LoadPluginModule();

        var jsonOptions = new System.Text.Json.JsonSerializerOptions
        {
            PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
        };

        // ── The server under test ────────────────────────────────────────────────────

        // Slim + no logging providers: measuring the CEILING the transport can reach,
        // not the penalty of the default host (hostprobe already measured that
        // separately). Anything slower than this is the transport's own floor, not
        // hosting overhead.
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var app = builder.Build();

        app.MapMethods(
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

                var query = new Dictionary<string, string>(request.Query.Count);
                foreach (var pair in request.Query)
                {
                    query[pair.Key] = pair.Value.ToString();
                }

                var result = await module.HandleApiRequestAsync(new PluginApiRequest
                {
                    Method = request.Method.ToUpperInvariant(),
                    SubPath = subPath ?? "",
                    Query = query,
                    Body = body,
                });

                return result is null ? Results.NotFound() : Results.Json(result, jsonOptions);
            });

        await app.StartAsync();
        var baseUri = new Uri(app.Urls.First());

        // One handler shared by every worker, with a connection pool big enough not to
        // be the bottleneck itself — a per-worker HttpClient would measure connection
        // setup, and a default-limit pool would measure the pool.
        var handler = new SocketsHttpHandler
        {
            MaxConnectionsPerServer = 512,
            PooledConnectionLifetime = Timeout.InfiniteTimeSpan,
        };
        using var client = new HttpClient(handler) { BaseAddress = baseUri };

        Console.Error.WriteLine($"transport={flavour}  server={baseUri}  requests={totalRequests}");
        Console.Error.WriteLine(
            $"{"concurrency",11} {"throughput",14} {"p50",9} {"p90",9} {"p99",9} {"p99.9",9} {"max",9} {"errors",7} {"gen0",6} {"heapMB",7}");

        foreach (var concurrency in new[] { 1, 2, 4, 8, 16, 32, 64, 128 })
        {
            await RunLevel(concurrency);
        }

        await app.StopAsync();
        return;

        async Task RunLevel(int concurrency)
        {
            // Warm this concurrency level before measuring it: the thread pool grows on
            // demand, so the first burst at a new level would otherwise measure the
            // pool's ramp-up rather than the server.
            await Drive(concurrency, Math.Min(2_000, totalRequests / 4), collect: false);

            var gen0Before = GC.CollectionCount(0);
            var stopwatch = Stopwatch.StartNew();
            var (latencies, errors) = await Drive(concurrency, totalRequests, collect: true);
            stopwatch.Stop();

            latencies.Sort();

            var throughput = totalRequests / stopwatch.Elapsed.TotalSeconds;

            Console.Error.WriteLine(
                $"{concurrency,11} {throughput,10:N0} rps {Pct(latencies, 0.50),7:F0}us {Pct(latencies, 0.90),7:F0}us " +
                $"{Pct(latencies, 0.99),7:F0}us {Pct(latencies, 0.999),7:F0}us {latencies[^1],7:F0}us {errors,7} " +
                $"{GC.CollectionCount(0) - gen0Before,6} {GC.GetTotalMemory(false) / 1024.0 / 1024.0,7:F1}");
        }

        // `collect: false` skips recording latencies so warm-up does not allocate a
        // 20k-element list it will throw away.
        async Task<(List<double> Latencies, int Errors)> Drive(int concurrency, int requests, bool collect)
        {
            var perWorker = Math.Max(1, requests / concurrency);
            var latencyBags = new List<double>[concurrency];
            var errorCounts = new int[concurrency];

            var workers = new Task[concurrency];
            for (var w = 0; w < concurrency; w++)
            {
                var index = w;
                latencyBags[index] = collect ? new List<double>(perWorker) : [];

                workers[index] = Task.Run(async () =>
                {
                    var bag = latencyBags[index];
                    var timestamps = new Stopwatch();

                    for (var i = 0; i < perWorker; i++)
                    {
                        timestamps.Restart();
                        try
                        {
                            if (flavour == "inproc")
                            {
                                // Same JSON-out work the route does, so this row is a
                                // transport comparison and not a "skipped serialization"
                                // comparison.
                                var value = await module.HandleApiRequestAsync(
                                    PluginApiRequest.Get("echo", new Dictionary<string, string> { ["value"] = "x" }));
                                if (System.Text.Json.JsonSerializer.Serialize(value, jsonOptions).Length == 0)
                                {
                                    errorCounts[index]++;
                                }
                            }
                            else
                            {
                                using var response = await client.GetAsync(
                                    "/api/LoadPlugin/echo?value=x", HttpCompletionOption.ResponseContentRead);
                                if (response.StatusCode != HttpStatusCode.OK)
                                {
                                    errorCounts[index]++;
                                }
                            }
                        }
                        catch
                        {
                            errorCounts[index]++;
                        }

                        timestamps.Stop();
                        if (collect)
                        {
                            bag.Add(timestamps.Elapsed.TotalMicroseconds);
                        }
                    }
                });
            }

            await Task.WhenAll(workers);

            var all = new List<double>(collect ? requests : 0);
            foreach (var bag in latencyBags)
            {
                all.AddRange(bag);
            }

            return (all, errorCounts.Sum());
        }

        static double Pct(List<double> sorted, double q)
        {
            if (sorted.Count == 0)
            {
                return 0;
            }

            var rank = (int)Math.Ceiling(q * sorted.Count) - 1;
            return sorted[Math.Clamp(rank, 0, sorted.Count - 1)];
        }

    }
}

/// <summary>
/// Same endpoint shape as NetVue.Benchmarks' RealisticPluginModule: one
/// [PluginApi] GET returning a small object. The handler is deliberately trivial
/// so the numbers describe the transport and the dispatch, not a plugin's own
/// work.
/// </summary>
internal class LoadPluginModule : IAppModule
{
    public string Name => "LoadPlugin";

    public string ClientEntryScript => "index.js";

    public IReadOnlyList<ModuleRoute> GetRoutes() => [];

    public void ConfigureServices(IServiceCollection services) { }

    [PluginApi("echo")]
    public object? Echo(IReadOnlyDictionary<string, string> query) =>
        new { value = query.GetValueOrDefault("value", ""), ok = true };

    public void MapApi(IPluginApiBuilder api)
    {
        // A second endpoint declared the MapApi way, so the per-request rebuild
        // in the "kestrel-remap" flavour has realistic work to redo rather than
        // an empty MapApi.
        api.MapGet("status", static _ => (object?)"ok");
    }
}

/// <summary>
/// Same plugin, opted into the pre-audit behaviour. IAppModule is re-listed on
/// purpose: a matching member on a derived type does not re-map a default
/// interface member the base type already satisfied.
/// </summary>
internal sealed class RemappingLoadPluginModule : LoadPluginModule, IAppModule
{
    public bool RemapApiPerRequest => true;
}
