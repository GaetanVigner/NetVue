using System.Text;
using System.Text.Json;
using NetVue.Core;
using NetVue.Engine.Tests.StaticPlugin;
using NetVue.Host;

namespace NetVue.Engine.Tests;

/// <summary>
/// The engine end to end, with no transport at all: requests in, responses out,
/// plugins composed statically the way a NativeAOT host composes them.
/// </summary>
public sealed class EngineTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("netvue-engine-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private NetVueEngine CreateEngine(
        Action<INetVueRouteBuilder, IServiceProvider>? routes = null,
        IPluginActivationStore? store = null,
        bool twoPhase = false,
        IReadOnlyList<StaticPluginRegistration>? plugins = null)
    {
        // The static plugin's bundle where a build would have copied it.
        var bundle = Directory.CreateDirectory(Path.Combine(_root, "wwwroot", "plugins", "NetVue.Engine.Tests.StaticPlugin"));
        File.WriteAllText(Path.Combine(bundle.FullName, "index.js"), "export default {}");
        File.WriteAllText(Path.Combine(bundle.FullName, "style.css"), "body{}");
        File.WriteAllText(Path.Combine(_root, "wwwroot", "index.html"), "<html></html>");

        return new NetVueEngine(new NetVueEngineOptions
        {
            ContentRoot = _root,
            PluginSource = NetVuePluginSource.Static,
            ConfigureRoutes = routes,
            ActivationStore = store,
            TwoPhaseStartup = twoPhase,
            StaticPlugins = plugins,
        });
    }

    private static NetVueRequest Get(string path, string? query = null) =>
        new() { Method = "GET", Path = path, Query = NetVueRequest.ParseQuery(query) };

    private static NetVueRequest Post(string path, string json) =>
        new() { Method = "POST", Path = path, BodyUtf8 = Encoding.UTF8.GetBytes(json) };

    private static JsonElement Json(NetVueResponse? response)
    {
        Assert.NotNull(response);
        return JsonDocument.Parse(response.Body).RootElement;
    }

    [Fact]
    public void Generator_registers_referenced_plugins_in_the_static_catalog()
    {
        var registration = Assert.Single(
            StaticPluginCatalog.Registrations, r => r.FolderName == "NetVue.Engine.Tests.StaticPlugin");
        Assert.IsType<StaticTestModule>(registration.Factory());
    }

    [Fact]
    public async Task Composes_static_plugins_and_serves_the_manifest_from_memory()
    {
        var engine = CreateEngine();
        engine.Start();
        await engine.Composition;

        var status = Json(await engine.HandleAsync(Get("/startup-status")));
        Assert.True(status.GetProperty("done").GetBoolean());

        var manifest = Json(await engine.HandleAsync(Get("/manifest.json")));
        var entry = Assert.Single(manifest.GetProperty("plugins").EnumerateArray());
        Assert.Equal("StaticTest", entry.GetProperty("name").GetString());
        Assert.Equal("/plugins/NetVue.Engine.Tests.StaticPlugin/index.js", entry.GetProperty("entryScript").GetString());
        Assert.Equal("/plugins/NetVue.Engine.Tests.StaticPlugin/style.css", entry.GetProperty("styleSheet").GetString());

        // Static mode never writes into the web root: it may be read-only.
        Assert.False(File.Exists(Path.Combine(_root, "wwwroot", "manifest.json")));
    }

    [Fact]
    public async Task Dispatches_generated_attribute_and_MapApi_endpoints()
    {
        var engine = CreateEngine();
        engine.Start();
        await engine.Composition;

        var add = Json(await engine.HandleAsync(Get("/api/NetVue.Engine.Tests.StaticPlugin/add", "a=2&b=40")));
        Assert.Equal(42, add.GetProperty("sum").GetInt32());

        var sum = Json(await engine.HandleAsync(Post(
            "/api/NetVue.Engine.Tests.StaticPlugin/sum", """{"values":[1,2,3.5],"label":"x","tags":[7,8]}""")));
        Assert.Equal(6.5, sum.GetProperty("total").GetDouble());
        Assert.Equal("x", sum.GetProperty("label").GetString());
        Assert.Equal(2, sum.GetProperty("count").GetInt32());

        var missing = await engine.HandleAsync(Get("/api/NetVue.Engine.Tests.StaticPlugin/nope"));
        Assert.Equal(404, missing!.StatusCode);
        Assert.Equal(404, (await engine.HandleAsync(Get("/api/Unknown/x")))!.StatusCode);
    }

    [Fact]
    public async Task Unrouted_requests_return_null_for_the_transport_to_try_static_files()
    {
        var engine = CreateEngine();
        Assert.Null(await engine.HandleAsync(Get("/index.html")));

        var files = new NetVueStaticFiles(engine.WebRoot);
        var index = files.TryServe(Get("/"));
        Assert.Equal("text/html; charset=utf-8", index!.ContentType);
        Assert.Null(files.TryServe(Get("/../secret.txt")));
        Assert.Null(files.TryServe(Get("/%2e%2e/secret.txt")));
        Assert.Null(files.TryServe(Post("/index.html", "")));
    }

    [Fact]
    public async Task App_routes_win_over_built_in_ones()
    {
        var engine = CreateEngine(routes: (r, _) =>
        {
            r.MapGet("/startup-status", _ => new { overridden = true });
            r.MapPost("/echo", req => req.ReadJson<Dictionary<string, string>>());
        });

        Assert.True(Json(await engine.HandleAsync(Get("/startup-status"))).GetProperty("overridden").GetBoolean());
        Assert.Equal("v", Json(await engine.HandleAsync(Post("/echo", """{"k":"v"}"""))).GetProperty("k").GetString());
    }

    [Fact]
    public async Task Activation_endpoints_read_preview_and_write()
    {
        var store = new MemoryStore();
        var engine = CreateEngine(store: store);
        engine.Start();
        await engine.Composition;

        var report = Assert.Single(Json(await engine.HandleAsync(Get("/plugin-activation"))).EnumerateArray());
        Assert.Equal("StaticTest", report.GetProperty("plugin").GetString());

        var impact = Json(await engine.HandleAsync(Get("/plugin-activation/impact", "plugin=StaticTest&enable=false")));
        Assert.True(impact.GetProperty("allowed").GetBoolean());
        Assert.Equal(400, (await engine.HandleAsync(Get("/plugin-activation/impact")))!.StatusCode);

        var write = Json(await engine.HandleAsync(Post("/plugin-activation", """{"plugin":"StaticTest","enable":false}""")));
        Assert.True(write.GetProperty("reloadRequired").GetBoolean());
        Assert.Equal("0", store.Values[PluginActivation.SettingKey("StaticTest")]);
    }

    [Fact]
    public async Task Activation_write_without_a_store_is_501_problem_json()
    {
        var engine = CreateEngine();
        var response = await engine.HandleAsync(Post("/plugin-activation", """{"plugin":"StaticTest","enable":false}"""));
        Assert.Equal(501, response!.StatusCode);
        Assert.Equal("application/problem+json", response.ContentType);
        Assert.Equal(501, Json(response).GetProperty("status").GetInt32());
    }

    [Fact]
    public async Task Two_phase_startup_waits_for_launch()
    {
        var engine = CreateEngine(twoPhase: true);
        engine.Start();

        // Phase 1 only: the overlay is told to show the pre-launch screen.
        for (var i = 0; i < 100 && !Json(await engine.HandleAsync(Get("/startup-status"))).GetProperty("awaitingLaunch").GetBoolean(); i++)
        {
            await Task.Delay(10);
        }

        Assert.False(engine.Composition.IsCompleted);
        Assert.Equal(404, (await engine.HandleAsync(Get("/manifest.json")))!.StatusCode);

        Assert.Equal(202, (await engine.HandleAsync(new NetVueRequest { Method = "POST", Path = "/launch" }))!.StatusCode);
        await engine.Composition.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(200, (await engine.HandleAsync(Get("/manifest.json")))!.StatusCode);
    }

    [Fact]
    public async Task Health_and_settings_answer_after_composition()
    {
        var engine = CreateEngine();
        engine.Start();
        await engine.Composition;

        var health = Assert.Single(Json(await engine.HandleAsync(Get("/plugin-health"))).EnumerateArray());
        Assert.Equal("Unknown", health.GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Array,
            Json(await engine.HandleAsync(Get("/plugin-settings"))).GetProperty("plugins").ValueKind);
        Assert.Equal(JsonValueKind.Array, Json(await engine.HandleAsync(Get("/background-services"))).ValueKind);
    }

    [Fact]
    public void Static_files_answer_range_requests()
    {
        var engine = CreateEngine();
        File.WriteAllBytes(Path.Combine(engine.WebRoot, "clip.mp4"), Enumerable.Range(0, 100).Select(i => (byte)i).ToArray());
        var files = new NetVueStaticFiles(engine.WebRoot);

        NetVueResponse Ranged(string range) => files.TryServe(new NetVueRequest
        {
            Method = "GET",
            Path = "/clip.mp4",
            Headers = NetVueRequest.ParseHeaders($"Range: {range}\nAccept: */*\n"),
        })!;

        var middle = Ranged("bytes=10-19");
        Assert.Equal(206, middle.StatusCode);
        Assert.Equal("bytes 10-19/100", middle.Headers!["Content-Range"]);
        Assert.Equal(Enumerable.Range(10, 10).Select(i => (byte)i), middle.Body.ToArray());

        Assert.Equal("bytes 90-99/100", Ranged("bytes=90-").Headers!["Content-Range"]);
        Assert.Equal("bytes 95-99/100", Ranged("bytes=-5").Headers!["Content-Range"]);
        Assert.Equal("bytes 95-99/100", Ranged("bytes=95-500").Headers!["Content-Range"]);
        Assert.Equal(416, Ranged("bytes=200-300").StatusCode);

        var whole = files.TryServe(Get("/clip.mp4"))!;
        Assert.Equal(200, whole.StatusCode);
        Assert.Equal(100, whole.Body.Length);
        Assert.Equal("bytes", whole.Headers!["Accept-Ranges"]);
    }

    [Fact]
    public void Header_parsing_is_case_insensitive()
    {
        var headers = NetVueRequest.ParseHeaders("range: bytes=0-1\nX-Thing:  value with: colon \n\nbroken");
        Assert.Equal("bytes=0-1", headers["Range"]);
        Assert.Equal("value with: colon", headers["x-thing"]);
        Assert.Equal(2, headers.Count);
    }

    [Fact]
    public void Query_parsing_decodes_and_keeps_the_last_duplicate()
    {
        var query = NetVueRequest.ParseQuery("?city=New+York&x=%C3%A9&x=2&flag");
        Assert.Equal("New York", query["city"]);
        Assert.Equal("2", query["x"]);
        Assert.Equal("", query["flag"]);
        Assert.Empty(NetVueRequest.ParseQuery(null));
    }

    private sealed class MemoryStore : IPluginActivationStore
    {
        public Dictionary<string, string> Values { get; } = [];

        public IReadOnlyDictionary<string, string> Read() => Values;

        public void Write(string key, string value) => Values[key] = value;
    }
}
