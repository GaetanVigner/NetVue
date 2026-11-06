using System.Collections.Frozen;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using NetVue.Core;
using NetVue.Engine;

namespace NetVue.Host;

/// <summary>
/// Runs a NetVue app in a Photino window backed by a Kestrel server. Call once
/// from the app's own `[STAThread] static void Main` — only
/// <see cref="NetVueHostOptions"/> varies per app.
///
/// **What is left here.** Everything an app actually does — plugin discovery,
/// activation, the manifest, the startup/health/settings endpoints, the plugin
/// API — lives in <see cref="NetVueEngine"/> (NetVue.Engine), which takes a
/// request and returns a response and knows nothing of Kestrel or Photino.
/// This class is the transport: it hands every request Kestrel's static files
/// did not answer to the engine, translates the result back, and opens the
/// window. NetVue.Host.Tauri does the same job for a Tauri custom protocol,
/// which is how one app runs unchanged on both.
/// </summary>
public static class NetVueHost
{
    private static readonly string[] Verbs = ["GET", "HEAD", "POST", "PUT", "PATCH", "DELETE"];

    public static void Run(NetVueHostOptions options)
    {
        // Anchors wwwroot resolution to the app's own folder however it was
        // launched (F5, `dotnet run` from elsewhere, a double-clicked .exe).
        Directory.SetCurrentDirectory(AppContext.BaseDirectory);

        var engine = new NetVueEngine(options.ToEngineOptions());

        // Our own slim Kestrel host — see NetVueStaticFileServer for the
        // measurements behind not using PhotinoServer's.
        var webApp = NetVueStaticFileServer.Create(options.Args, out string baseUrl, options.CrossOriginIsolated);

        // The engine as middleware, after the static files and before the
        // final 404 — NOT as a catch-all endpoint: StaticFileMiddleware skips
        // any request that already matched an endpoint, so a "/{**path}" route
        // would swallow index.html and every plugin bundle. Registered before
        // RunAsync like everything else (Kestrel does not observe pipeline
        // changes once serving); plugins discovered later are found per
        // request, which is all the old /api/{plugin}/{*subPath} route did.
        //
        // A request that matched one of the app's own ConfigureApi endpoints
        // passes straight through to it, so those keep precedence as before.
        webApp.Use(async (context, next) =>
        {
            if (context.GetEndpoint() is not null || !await TryDispatchAsync(engine, context))
            {
                await next(context);
            }
        });

        // App-owned ASP.NET Core endpoints, as before. Routes declared through
        // ConfigureRoutes instead live in the engine and work on every transport.
        options.ConfigureApi?.Invoke(webApp, engine.Services);

        webApp.RunAsync();
        engine.Start();

        string appUrl = options.IsDebugMode ? options.DebugServerUrl : $"{baseUrl}/index.html";
        Console.WriteLine($"Serving Vue app at {appUrl}");

        // Window.json then ConfigureWindow — see WindowSpec. Window creation
        // itself is behind IWindowRuntime, PhotinoWindowRuntime here.
        var windowSpec = engine.LoadWindowSpec();
        IWindowRuntime windowRuntime = new PhotinoWindowRuntime();
        windowRuntime.Run(windowSpec, appUrl); // the application event loop

        // The window has closed. Give background services a bounded moment to
        // finish what they were writing. Synchronous on purpose: Run is called
        // from an [STAThread] Main and this is the last statement it runs.
        engine.StopAsync().GetAwaiter().GetResult();
    }

    /// <summary>Hands one request to the engine; false when no engine route answers it.</summary>
    private static async Task<bool> TryDispatchAsync(NetVueEngine engine, HttpContext context)
    {
        var request = context.Request;
        var method = request.Method.ToUpperInvariant();
        if (!Verbs.Contains(method))
        {
            return false;
        }

        var response = await engine.HandleAsync(new NetVueRequest
        {
            Method = method,
            Path = request.Path.Value ?? "/",
            Query = ToQueryDictionary(request.Query),
            // The bytes that arrived — see PluginApiRequest.BodyUtf8 and
            // NetVue.Benchmarks' RequestBodyBenchmarks for why not a string.
            BodyUtf8 = RequestMayHaveBody(method) ? await ReadBodyUtf8Async(request) : ReadOnlyMemory<byte>.Empty,
        });

        if (response is null)
        {
            return false;
        }

        context.Response.StatusCode = response.StatusCode;
        if (response.Headers is { } headers)
        {
            foreach (var (name, value) in headers)
            {
                context.Response.Headers[name] = value;
            }
        }

        if (!response.Body.IsEmpty)
        {
            context.Response.ContentType = response.ContentType;
            await context.Response.Body.WriteAsync(response.Body);
        }

        return true;
    }

    /// <summary>
    /// A plugin's settings sections, or none if asking it threw. Kept here for
    /// callers of the old internal API; the logic is <see cref="NetVueEngine.DescribeSettings"/>.
    /// </summary>
    internal static IReadOnlyList<PluginSettingsSection> DescribeSettings(IAppModule module) =>
        NetVueEngine.DescribeSettings(module);

    /// <summary>
    /// The request body as the bytes it arrived as, in one exactly-sized array.
    ///
    /// Exactly-sized rather than pooled: nothing stops a plugin from holding on
    /// to its <see cref="PluginApiRequest"/> past the dispatch, and returning a
    /// buffer still referenced elsewhere corrupts whatever rents it next.
    /// </summary>
    private static async Task<ReadOnlyMemory<byte>> ReadBodyUtf8Async(HttpRequest request)
    {
        if (request.ContentLength is { } length)
        {
            if (length == 0)
            {
                return ReadOnlyMemory<byte>.Empty;
            }

            var buffer = new byte[length];
            await request.Body.ReadExactlyAsync(buffer).ConfigureAwait(false);
            return buffer;
        }

        using var copy = new MemoryStream();
        await request.Body.CopyToAsync(copy).ConfigureAwait(false);
        return copy.ToArray();
    }

    // GET and HEAD never carry a body; everything else is read. Internal so
    // NetVue.Host.Tests can pin it per verb without a real server.
    internal static bool RequestMayHaveBody(string method) =>
        !HttpMethods.IsGet(method) && !HttpMethods.IsHead(method);

    // The common GET has no query string: the shared empty FrozenDictionary
    // costs nothing per request. Presized otherwise.
    private static readonly IReadOnlyDictionary<string, string> EmptyQuery = FrozenDictionary<string, string>.Empty;

    internal static IReadOnlyDictionary<string, string> ToQueryDictionary(IQueryCollection query)
    {
        if (query.Count == 0)
        {
            return EmptyQuery;
        }

        var result = new Dictionary<string, string>(query.Count);
        foreach (var pair in query)
        {
            result[pair.Key] = pair.Value.ToString();
        }

        return result;
    }
}
