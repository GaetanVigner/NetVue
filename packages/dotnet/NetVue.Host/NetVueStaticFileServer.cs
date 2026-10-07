using System.Net;
using System.Net.Sockets;
using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace NetVue.Host;

/// <summary>
/// The Kestrel server that hands the WebView its own assets — replacing
/// <c>PhotinoServer.CreateStaticFileServer</c>, which NetVue used until now.
///
/// <b>Why replace it.</b> That helper calls
/// <see cref="WebApplication.CreateBuilder(string[])"/> — the full builder — which
/// registers every default configuration provider and every default logging
/// provider, Console included, at Information level. Since the Vue shell reaches
/// its plugins over this same server, "per HTTP request" is "per plugin API
/// call", and Console.Out is synchronized on Windows. Measured across three
/// interleaved runs of the audit's host probe:
///
/// <code>
/// full builder + default logging   219-352 ms ready   317-642 us/req   76-83 MB
/// full builder, providers cleared  147-421 ms ready   200-481 us/req   74-81 MB
/// CreateSlimBuilder, cleared       145-215 ms ready   224-294 us/req   71.6-72.0 MB
/// </code>
///
/// The per-request timings are noisy on a Windows loopback, but their ordering
/// held on every run and the working set is stable and clear: about 11 MB and
/// roughly a third of the ready time. It also drops a dependency —
/// Photino.NET.Server ships a <c>net6.0</c> library and its upstream has had no
/// commit since 2026-03-26.
///
/// <b>What it must keep doing.</b> The behaviour NetVue depends on is
/// specific, so it is reproduced rather than approximated: a composite file
/// provider that serves the physical <c>wwwroot</c> next to the executable AND
/// files embedded in the entry assembly, so an app can ship either way; and a
/// port scan, because the port has to be free on a user's machine, not
/// on a build agent.
/// </summary>
internal static class NetVueStaticFileServer
{
    /// <summary>
    /// Where the scan starts. Same range Photino's own server used, so an app
    /// that hard-coded a URL somewhere during development keeps working.
    /// </summary>
    private const int FirstPort = 8000;

    private const int LastPort = 9000;

    /// <summary>
    /// Builds and configures the server. Does not start it — the caller maps its
    /// own routes first, which must happen before <c>RunAsync</c> (see
    /// NetVueHost's catch-all route for why that ordering is not optional).
    /// </summary>
    /// <param name="baseUrl">e.g. <c>http://localhost:8000</c>, for the window to navigate to.</param>
    public static WebApplication Create(string[] args, out string baseUrl, bool crossOriginIsolated = false, string? webRootOverride = null)
    {
        var port = FindFreePort();
        baseUrl = $"http://localhost:{port}";

        var builder = WebApplication.CreateSlimBuilder(args);
        builder.WebHost.UseUrls(baseUrl);

        // The whole point of the slim builder is undone if the default providers
        // come back, and nothing else in this host writes through ILogger — the
        // startup overlay reports progress over HTTP instead (see
        // StartupProgress). An app that wants request logging adds its own
        // provider through NetVueHostOptions.
        builder.Logging.ClearProviders();

        var app = builder.Build();

        if (crossOriginIsolated)
        {
            // What SharedArrayBuffer -- and therefore WebAssembly threads -- is
            // gated behind. An engine-class WASM module (an Emscripten port of a
            // real game engine, say) is single-threaded without this, which for
            // that class of workload is the difference between running and not.
            //
            // Measured rather than assumed, against this WebView: with these
            // three headers `crossOriginIsolated` and `SharedArrayBuffer` both
            // come back true, and without them both are false. No Chromium
            // feature flag is needed -- and passing one instead would be worse
            // than useless, since --enable-features=SharedArrayBuffer grants
            // shared memory WITHOUT isolation, i.e. with the Spectre mitigations
            // it exists to require turned off.
            //
            // On EVERY response, not just the document: once COEP require-corp
            // is in force a subresource that does not carry CORP is blocked
            // outright.
            //
            // Off by default because it is not free: require-corp blocks any
            // cross-origin subresource that does not opt in, so an app embedding
            // a third-party iframe, font or analytics script has to make that
            // resource CORP-clean first.
            app.Use(async (context, next) =>
            {
                var headers = context.Response.Headers;
                headers["Cross-Origin-Opener-Policy"] = "same-origin";
                headers["Cross-Origin-Embedder-Policy"] = "require-corp";
                headers["Cross-Origin-Resource-Policy"] = "cross-origin";
                await next();
            });
        }

        var webRoot = webRootOverride ?? Path.Combine(AppContext.BaseDirectory, "wwwroot");
        var providers = new List<IFileProvider>();

        // Physical first: a file on disk wins over an embedded one of the same
        // name. That is what makes plugin bundles work — discovery copies each
        // plugin's built client into wwwroot/plugins at runtime, long after the
        // entry assembly was compiled.
        if (Directory.Exists(webRoot))
        {
            providers.Add(new PhysicalFileProvider(webRoot));
        }

        if (TryCreateEmbeddedProvider() is { } embedded)
        {
            providers.Add(embedded);
        }

        if (providers.Count > 0)
        {
            app.Environment.WebRootFileProvider = providers.Count == 1
                ? providers[0]
                : new CompositeFileProvider(providers);
        }

        app.UseStaticFiles();

        return app;
    }

    /// <summary>
    /// The entry assembly's embedded files, or null when it has none.
    ///
    /// <see cref="ManifestEmbeddedFileProvider"/> throws when the assembly was
    /// built without <c>GenerateEmbeddedFilesManifest</c>, and most apps built on
    /// this host serve everything from disk — so the absence of a manifest is the
    /// normal case, not a failure. Returning null keeps such an app starting
    /// instead of throwing at it about a feature it never asked for.
    /// </summary>
    private static IFileProvider? TryCreateEmbeddedProvider()
    {
        var entryAssembly = Assembly.GetEntryAssembly();
        if (entryAssembly is null)
        {
            return null;
        }

        try
        {
            return new ManifestEmbeddedFileProvider(entryAssembly);
        }
        catch (InvalidOperationException)
        {
            // No manifest embedded in this assembly. Expected; see above.
            return null;
        }
    }

    /// <summary>
    /// The first port in the range nothing is listening on.
    ///
    /// Binding to port 0 and asking the OS would be simpler, and is what the
    /// audit's own probes do — but it is wrong here. A kiosk gets a different
    /// port on every launch that way, which breaks anything a user or an operator
    /// wrote down, and breaks a WebView's per-origin storage: localStorage,
    /// IndexedDB and cookies are all scoped to the origin, so a new port every
    /// launch silently discards the app's local state.
    ///
    /// Racy in principle — another process can take the port between this check
    /// and Kestrel binding it — but the window is microseconds and the failure is
    /// a clear bind error at startup, not silent corruption.
    /// </summary>
    private static int FindFreePort()
    {
        for (var port = FirstPort; port <= LastPort; port++)
        {
            if (IsFree(port))
            {
                return port;
            }
        }

        throw new IOException(
            $"No free TCP port between {FirstPort} and {LastPort} for the NetVue static file server.");
    }

    private static bool IsFree(int port)
    {
        // Loopback specifically, matching what the server binds to: a port taken
        // on another interface does not stop us listening here.
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            socket.Bind(new IPEndPoint(IPAddress.Loopback, port));
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }
}
