// Standalone probe, deliberately NOT a BenchmarkDotNet class: what is being
// measured here is a per-PROCESS property (how long a host takes to become
// ready, and how much memory it holds once it is), which BDN's in-process
// iteration model cannot isolate. Each flavour therefore runs in its own
// process invocation, selected by argv.
//
// Question it answers: PhotinoServer.CreateStaticFileServer uses
// WebApplication.CreateBuilder — the FULL builder — which registers every
// default configuration provider and every default logging provider, including
// Console. NetVueHost never touches logging, so a NetVue app inherits that.
// CreateSlimBuilder plus ClearProviders is the same server without any of it.
// The three numbers below say whether that choice is worth making.

using System.Diagnostics;
using System.Net.Http;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace NetVue.Probes;

/// <summary>
/// Run with: dotnet run --project packages/dotnet/NetVue.Probes -- host [flavour] [requests]
/// </summary>
internal static class HostProbe
{
    public static async Task RunAsync(string[] args)
    {

        var flavour = args.Length > 0 ? args[0] : "full";
        var requests = args.Length > 1 ? int.Parse(args[1]) : 2000;

        var startupWatch = Stopwatch.StartNew();

        WebApplication app;
        switch (flavour)
        {
            // What PhotinoServer.CreateStaticFileServer does today.
            case "full":
                {
                    var builder = WebApplication.CreateBuilder();
                    builder.WebHost.UseUrls("http://127.0.0.1:0");
                    app = builder.Build();
                    app.UseStaticFiles();
                    break;
                }

            // Same builder, but with the Console/Debug/EventSource logging providers
            // removed — isolating what the default logging stack alone costs per
            // request, separately from the builder itself.
            case "full-nolog":
                {
                    var builder = WebApplication.CreateBuilder();
                    builder.WebHost.UseUrls("http://127.0.0.1:0");
                    builder.Logging.ClearProviders();
                    app = builder.Build();
                    app.UseStaticFiles();
                    break;
                }

            // The minimal-hosting equivalent: no config providers beyond env vars, no
            // logging providers, no hosting-startup assembly scan.
            case "slim":
                {
                    var builder = WebApplication.CreateSlimBuilder();
                    builder.WebHost.UseUrls("http://127.0.0.1:0");
                    builder.Logging.ClearProviders();
                    app = builder.Build();
                    app.UseStaticFiles();
                    break;
                }

            default:
                throw new ArgumentException($"unknown flavour '{flavour}'");
        }

        // One trivial endpoint standing in for the plugin catch-all: the point is to
        // measure the pipeline around a handler, not the handler.
        app.MapGet("/api/{plugin}/{*subPath}", (string plugin, string? subPath) =>
            Results.Json(new { plugin, subPath, ok = true }));

        await app.StartAsync();
        startupWatch.Stop();

        var readyMs = startupWatch.Elapsed.TotalMilliseconds;
        var url = app.Urls.First();

        using var client = new HttpClient { BaseAddress = new Uri(url) };

        // Warm the connection, route table and JSON type model so the loop below is
        // steady state.
        for (var i = 0; i < 50; i++)
        {
            await client.GetStringAsync("/api/Calculator/status");
        }

        var requestWatch = Stopwatch.StartNew();
        for (var i = 0; i < requests; i++)
        {
            await client.GetStringAsync("/api/Calculator/status");
        }

        requestWatch.Stop();

        // Working set after serving traffic, with the managed heap settled — the
        // number that matters for "how light is this on a kiosk", not the number right
        // after startup.
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        var process = Process.GetCurrentProcess();
        process.Refresh();

        Console.Error.WriteLine(
            $"{flavour,-11} ready={readyMs,7:F1} ms  " +
            $"per-request={requestWatch.Elapsed.TotalMicroseconds / requests,8:F1} us  " +
            $"workingSet={process.WorkingSet64 / 1024.0 / 1024.0,6:F1} MB  " +
            $"managedHeap={GC.GetTotalMemory(false) / 1024.0 / 1024.0,5:F1} MB  " +
            $"gen0={GC.CollectionCount(0)} gen1={GC.CollectionCount(1)} gen2={GC.CollectionCount(2)}");

        await app.StopAsync();
    }
}

