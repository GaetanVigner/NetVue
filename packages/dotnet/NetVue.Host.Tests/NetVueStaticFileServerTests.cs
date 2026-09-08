using System.Net;
using System.Net.Sockets;
using System.Reflection;
using Microsoft.AspNetCore.Builder;
using NetVue.Host;

namespace NetVue.Host.Tests;

/// <summary>
/// Covers the Kestrel host that replaced PhotinoServer.CreateStaticFileServer.
///
/// Worth real tests rather than a smoke check: this is the only thing standing
/// between the WebView and every asset the app is made of, and its failure mode
/// is a blank window with no exception anywhere — the shell simply never loads.
/// The behaviours asserted here are exactly the ones NetVue depended on
/// Photino's helper for.
/// </summary>
public class NetVueStaticFileServerTests : IDisposable
{
    private readonly List<WebApplication> _started = [];

    public void Dispose() => StopAll();

    private void StopAll()
    {
        foreach (var app in _started)
        {
            app.StopAsync().GetAwaiter().GetResult();
            ((IAsyncDisposable)app).DisposeAsync().GetAwaiter().GetResult();
        }
        _started.Clear();
    }

    /// <summary>
    /// Kestrel releases the handle on a served file AFTER it has finished writing
    /// the response — which can be after the client has already read it. On a slow
    /// CI agent a bare File.Delete right after the GET races that and throws
    /// IOException. Stop the server first, then retry briefly; a marker left behind
    /// in bin/ is harmless, a flaky test is not.
    /// </summary>
    private static async Task DeleteWithRetryAsync(string path)
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            try
            {
                File.Delete(path);
                return;
            }
            catch (IOException) when (attempt < 19)
            {
                await Task.Delay(50);
            }
            catch (IOException)
            {
                // Last attempt: give up quietly, the file lives in the test's own bin/.
            }
        }
    }

    private WebApplication Start(out string baseUrl)
    {
        var app = NetVueStaticFileServer.Create([], out baseUrl);
        _started.Add(app);
        app.StartAsync().GetAwaiter().GetResult();
        return app;
    }

    [Fact]
    public void Create_ReturnsALoopbackUrlInTheExpectedRange()
    {
        NetVueStaticFileServer.Create([], out var baseUrl);

        var uri = new Uri(baseUrl);
        Assert.Equal("localhost", uri.Host);
        Assert.Equal(Uri.UriSchemeHttp, uri.Scheme);
        // The range matters: an app that hard-coded a dev URL keeps working, and
        // more importantly the port is STABLE across launches, which is what
        // keeps the WebView's localStorage and cookies (scoped per origin) from
        // being discarded every time the app starts.
        Assert.InRange(uri.Port, 8000, 9000);
    }

    [Fact]
    public void Create_SkipsAPortAlreadyInUse()
    {
        // Occupy the first port the scan would pick, and assert it moves on
        // rather than handing back a URL Kestrel cannot bind.
        using var squatter = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        squatter.Bind(new IPEndPoint(IPAddress.Loopback, 8000));
        squatter.Listen(1);

        NetVueStaticFileServer.Create([], out var baseUrl);

        Assert.NotEqual(8000, new Uri(baseUrl).Port);
    }

    [Fact]
    public async Task ServesAFileFromTheWwwrootNextToTheExecutable()
    {
        // Discovery copies each plugin's built client into wwwroot at RUNTIME,
        // long after the entry assembly was compiled — so serving from disk is
        // not a convenience here, it is how plugin bundles reach the browser at
        // all.
        var webRoot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        Directory.CreateDirectory(webRoot);
        var marker = Path.Combine(webRoot, "netvue-static-file-test.txt");
        await File.WriteAllTextAsync(marker, "served from disk");

        try
        {
            Start(out var baseUrl);

            using var client = new HttpClient { BaseAddress = new Uri(baseUrl) };
            var body = await client.GetStringAsync("/netvue-static-file-test.txt");

            Assert.Equal("served from disk", body);
        }
        finally
        {
            StopAll();
            await DeleteWithRetryAsync(marker);
        }
    }

    [Fact]
    public async Task UnknownPathIsNotFoundRatherThanAnError()
    {
        Start(out var baseUrl);

        using var client = new HttpClient { BaseAddress = new Uri(baseUrl) };
        using var response = await client.GetAsync("/does-not-exist.js");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task ServesTheCorrectContentTypeForAScript()
    {
        // The WebView refuses to execute a module served as text/plain, and that
        // failure is silent in the page — worth pinning down that the static
        // file middleware's content-type mapping is actually wired up.
        var webRoot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        Directory.CreateDirectory(webRoot);
        var marker = Path.Combine(webRoot, "netvue-static-file-test.js");
        await File.WriteAllTextAsync(marker, "export default 1;");

        try
        {
            Start(out var baseUrl);

            using var client = new HttpClient { BaseAddress = new Uri(baseUrl) };
            using var response = await client.GetAsync("/netvue-static-file-test.js");

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("text/javascript", response.Content.Headers.ContentType?.MediaType);
        }
        finally
        {
            File.Delete(marker);
        }
    }

    [Fact]
    public void Create_OnAnAssemblyWithNoEmbeddedManifest_DoesNotThrow()
    {
        // ManifestEmbeddedFileProvider throws when the entry assembly was built
        // without GenerateEmbeddedFilesManifest, which is the NORMAL case for an
        // app serving everything from disk. The test host itself is such an
        // assembly, so simply getting here is the assertion — but stated
        // explicitly, because a regression would break every app that never
        // opted into embedding.
        var entry = Assembly.GetEntryAssembly();
        Assert.NotNull(entry);

        var app = NetVueStaticFileServer.Create([], out _);

        Assert.NotNull(app);
    }
}
