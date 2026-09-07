using NetVue.Core;
using Xunit;

namespace NetVue.Core.Tests;

/// <summary>
/// Exercises IAppModule.HandleApiRequestAsync's default implementation —
/// the actual dispatch mechanism behind both MapApi and [PluginApi], as a
/// module using it actually sees it (rather than reaching into the internal
/// PluginApiBuilder directly).
/// </summary>
public class PluginApiDispatchTests
{
    private static Task<object?> Get(IAppModule module, string subPath, string? value = null) =>
        module.HandleApiRequestAsync(PluginApiRequest.Get(
            subPath,
            value is null ? null : new Dictionary<string, string> { ["value"] = value }));

    [Fact]
    public async Task MapApi_DispatchesSyncHandler()
    {
        var result = await Get(new MapApiModule(), "sync", "hello");
        Assert.Equal("hello", result);
    }

    [Fact]
    public async Task MapApi_DispatchesAsyncHandler()
    {
        var result = await Get(new MapApiModule(), "async", "world");
        Assert.Equal("world", result);
    }

    [Fact]
    public async Task MapApi_UnmappedSubPath_ReturnsNull()
    {
        Assert.Null(await Get(new MapApiModule(), "nope"));
    }

    // A sub-path comes off a URL; a 404 over capitalisation is never wanted.
    [Fact]
    public async Task MapApi_SubPathMatchIsCaseInsensitive()
    {
        Assert.Equal("hello", await Get(new MapApiModule(), "SYNC", "hello"));
    }

    [Fact]
    public async Task PluginApiAttribute_DispatchesSyncMethod()
    {
        var result = await Get(new AttributedModule(), "sync", "hello");
        Assert.Equal("hello", result);
    }

    [Fact]
    public async Task PluginApiAttribute_DispatchesAsyncMethod()
    {
        var result = await Get(new AttributedModule(), "async", "world");
        Assert.Equal("world", result);
    }

    [Fact]
    public async Task PluginApiAttribute_UnmappedSubPath_ReturnsNull()
    {
        Assert.Null(await Get(new AttributedModule(), "nope"));
    }

    [Fact]
    public async Task MapApiAndPluginApiAttribute_BothReachable_InSameModule()
    {
        IAppModule module = new MixedModule();

        Assert.Equal("from-mapapi", await Get(module, "viaMapApi"));
        Assert.Equal("from-attribute", await Get(module, "viaAttribute"));
    }

    [Fact]
    public async Task PluginApiAttribute_OnMismatchedSignature_ThrowsInvalidOperationException()
    {
        IAppModule module = new BadSignatureModule();
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => Get(module, "bad"));
    }

    // --- POST ---

    [Fact]
    public async Task MapPost_DispatchesAndReadsTheJsonBody()
    {
        IAppModule module = new PostModule();

        var result = await module.HandleApiRequestAsync(
            PluginApiRequest.Post("echo", """{"message":"bonjour"}"""));

        Assert.Equal("bonjour", result);
    }

    [Fact]
    public async Task MapPost_DispatchesAsyncHandler()
    {
        IAppModule module = new PostModule();

        var result = await module.HandleApiRequestAsync(
            PluginApiRequest.Post("echoAsync", """{"message":"salut"}"""));

        Assert.Equal("salut", result);
    }

    // Verb is part of the handler key, so the same sub-path can be both.
    [Fact]
    public async Task GetAndPost_OnTheSameSubPath_DispatchIndependently()
    {
        IAppModule module = new PostModule();

        Assert.Equal("read", await Get(module, "resource"));
        Assert.Equal("written", await module.HandleApiRequestAsync(PluginApiRequest.Post("resource", "{}")));
    }

    [Fact]
    public async Task PostToAGetOnlySubPath_ReturnsNull()
    {
        IAppModule module = new MapApiModule();

        Assert.Null(await module.HandleApiRequestAsync(PluginApiRequest.Post("sync", "{}")));
    }

    [Fact]
    public async Task PluginApiAttribute_WithPostMethod_ReceivesTheRequest()
    {
        IAppModule module = new AttributedPostModule();

        var result = await module.HandleApiRequestAsync(
            PluginApiRequest.Post("submit", """{"message":"attribut"}"""));

        Assert.Equal("attribut", result);
    }

    // --- PluginApiRequest.ReadJson ---

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not json at all")]
    public void ReadJson_ReturnsDefaultForAnEmptyOrMalformedBody(string body)
    {
        Assert.Null(PluginApiRequest.Post("x", body).ReadJson<Payload>());
    }

    // The shell posts camelCase, a plugin's record is PascalCase — neither
    // side should have to annotate for that to line up.
    [Fact]
    public void ReadJson_MatchesPropertyNamesCaseInsensitively()
    {
        var payload = PluginApiRequest.Post("x", """{"MESSAGE":"criard"}""").ReadJson<Payload>();

        Assert.Equal("criard", payload?.Message);
    }

    // --- [PluginApi] reflection-scan cache (PluginApiBuilder.MapAttributed) ---
    //
    // MapAttributed's scan for [PluginApi] methods is cached per Type (see
    // its doc comment) so a busy endpoint doesn't re-walk reflection metadata
    // on every request. These pin down that the cache is genuinely
    // per-Type — never leaking state between instances or between distinct
    // module types — since that's exactly the kind of bug a naive cache key
    // (or none at all) would introduce silently.

    [Fact]
    public async Task AttributedDispatch_IsCorrectAcrossRepeatedCallsOnTheSameInstance()
    {
        IAppModule module = new AttributedModule();

        // Same Type, same instance, called enough times to exercise both the
        // cache miss (first call) and every subsequent cache hit.
        for (var i = 0; i < 5; i++)
        {
            Assert.Equal($"value-{i}", await Get(module, "sync", $"value-{i}"));
        }
    }

    [Fact]
    public async Task AttributedDispatch_IsIndependentAcrossDifferentInstancesOfTheSameType()
    {
        // Two instances of the same Type must not share dispatch state even
        // though the underlying [PluginApi] scan is cached by Type.
        IAppModule first = new AttributedModule();
        IAppModule second = new AttributedModule();

        Assert.Equal("from-first", await Get(first, "sync", "from-first"));
        Assert.Equal("from-second", await Get(second, "sync", "from-second"));
    }

    [Fact]
    public async Task AttributedDispatch_IsIndependentAcrossDifferentModuleTypes()
    {
        // AttributedModule and MixedModule both have [PluginApi] methods;
        // caching by Type must not confuse one module's handlers for the
        // other's.
        Assert.Equal("hello", await Get(new AttributedModule(), "sync", "hello"));
        Assert.Equal("from-attribute", await Get(new MixedModule(), "viaAttribute"));
        Assert.Null(await Get(new MixedModule(), "sync", "hello"));
    }

    [Fact]
    public async Task PluginApiAttribute_OnMismatchedSignature_ThrowsOnEveryCallNotJustTheFirst()
    {
        IAppModule module = new BadSignatureModule();

        var first = await Record.ExceptionAsync(() => Get(module, "bad"));
        var second = await Record.ExceptionAsync(() => Get(module, "bad"));

        Assert.IsType<InvalidOperationException>(first);
        Assert.IsType<InvalidOperationException>(second);
        Assert.Equal(first!.Message, second!.Message);
    }

    // A value-type return can't use PluginApiBuilder's delegate fast path
    // (see ConcreteReturnTypeModule's doc comment) — must still dispatch
    // correctly via the MethodInfo.Invoke fallback.
    [Fact]
    public async Task PluginApiAttribute_WithValueTypeReturn_DispatchesViaTheReflectionFallback()
    {
        Assert.Equal(42, await Get(new ConcreteReturnTypeModule(), "count"));
    }

    // A reference-type return other than object? uses the CLR's covariant
    // delegate binding, i.e. the fast path.
    [Fact]
    public async Task PluginApiAttribute_WithReferenceTypeReturn_DispatchesViaTheFastPath()
    {
        Assert.Equal("hello", await Get(new ConcreteReturnTypeModule(), "greeting"));
    }

    // ── PUT / PATCH / DELETE / HEAD via MapApi ────────────────────────────
    //
    // The dispatch dictionary is keyed by (verb, sub-path) and has always been
    // verb-agnostic, so these confirm the four extra verbs are genuinely
    // reachable and independently routed rather than assuming the mechanism
    // covers them.

    [Fact]
    public async Task MapHead_DispatchesWithTheQueryOnlyShape()
    {
        var result = await ((IAppModule)new RestVerbsModule()).HandleApiRequestAsync(PluginApiRequest.Head("resource"));
        Assert.Equal("head", result);
    }

    [Fact]
    public async Task MapPut_DispatchesAndReadsTheJsonBody()
    {
        var result = await ((IAppModule)new RestVerbsModule()).HandleApiRequestAsync(
            PluginApiRequest.Put("resource", """{"message":"replaced"}"""));
        Assert.Equal("put:replaced", result);
    }

    [Fact]
    public async Task MapPatch_DispatchesAndReadsTheJsonBody()
    {
        var result = await ((IAppModule)new RestVerbsModule()).HandleApiRequestAsync(
            PluginApiRequest.Patch("resource", """{"message":"tweaked"}"""));
        Assert.Equal("patch:tweaked", result);
    }

    [Fact]
    public async Task MapDelete_Dispatches()
    {
        var result = await ((IAppModule)new RestVerbsModule()).HandleApiRequestAsync(PluginApiRequest.Delete("resource"));
        Assert.Equal("deleted", result);
    }

    // DELETE is not required to carry a body, but some clients send filter
    // criteria in one — which is why its handler gets the whole request rather
    // than only the query.
    [Fact]
    public async Task MapDelete_CanStillReadABodyWhenOneIsSent()
    {
        var result = await ((IAppModule)new RestVerbsModule()).HandleApiRequestAsync(
            PluginApiRequest.Delete("resourceWithBody", """{"message":"filtered"}"""));
        Assert.Equal("deleted:filtered", result);
    }

    // One sub-path answering four verbs through [PluginApi], each independently
    // — the attribute counterpart to the MapApi rows above.
    [Fact]
    public async Task PluginApiAttribute_CoversPutPatchDeleteHead_OnTheSameSubPath()
    {
        IAppModule module = new AttributedRestVerbsModule();

        Assert.Equal("head", await module.HandleApiRequestAsync(PluginApiRequest.Head("resource")));
        Assert.Equal("put:a", await module.HandleApiRequestAsync(
            PluginApiRequest.Put("resource", """{"message":"a"}""")));
        Assert.Equal("patch:b", await module.HandleApiRequestAsync(
            PluginApiRequest.Patch("resource", """{"message":"b"}""")));
        Assert.Equal("deleted", await module.HandleApiRequestAsync(PluginApiRequest.Delete("resource")));
    }

    // ── Cached dispatch table ─────────────────────────────────────────────

    // The saving itself: MapApi used to run once per request. Asserting the
    // COUNT rather than a timing keeps this a real regression test — a future
    // refactor that reintroduces the per-request rebuild fails here rather
    // than merely getting slower somewhere no test looks.
    [Fact]
    public async Task Dispatch_ByDefault_RunsMapApiOncePerModuleInstance()
    {
        var module = new CountingMapApiModule();

        for (var i = 0; i < 5; i++)
        {
            Assert.Equal("first", await Get(module, "live"));
        }

        Assert.Equal(1, module.MapCount);
    }

    // Two instances of the same plugin type must not share a table: the cache
    // is keyed per instance precisely because handlers can close over `this`.
    [Fact]
    public async Task Dispatch_CachesPerInstanceNotPerType()
    {
        var first = new CountingMapApiModule { Reading = "alpha" };
        var second = new CountingMapApiModule { Reading = "beta" };

        Assert.Equal("alpha", await Get(first, "captured"));
        Assert.Equal("beta", await Get(second, "captured"));
    }

    // What the opt-out is for, stated as a test rather than only in a doc
    // comment: with the table frozen, a value captured at map time stays at
    // its map-time value.
    [Fact]
    public async Task Dispatch_ByDefault_FreezesValuesCapturedAtMapTime()
    {
        var module = new CountingMapApiModule { Reading = "first" };
        Assert.Equal("first", await Get(module, "captured"));

        module.Reading = "second";

        Assert.Equal("first", await Get(module, "captured"));
        Assert.Equal(1, module.MapCount);
    }

    // A handler that reads its state when CALLED rather than when mapped sees
    // the change either way — which is why freezing is the safe default.
    [Fact]
    public async Task Dispatch_ByDefault_StillSeesStateReadAtCallTime()
    {
        var module = new CountingMapApiModule { Reading = "first" };
        Assert.Equal("first", await Get(module, "live"));

        module.Reading = "second";

        Assert.Equal("second", await Get(module, "live"));
    }

    [Fact]
    public async Task Dispatch_WithRemapApiPerRequest_RebuildsEveryTimeAsBefore()
    {
        var module = new CountingMapApiModule(remapPerRequest: true) { Reading = "first" };
        Assert.Equal("first", await Get(module, "captured"));

        module.Reading = "second";

        Assert.Equal("second", await Get(module, "captured"));
        Assert.Equal(2, module.MapCount);
    }

    // ── Body: UTF-8 bytes and text are interchangeable ────────────────────

    // The host now supplies BodyUtf8 rather than Body. Both must reach the same
    // handler with the same parsed result, or the change would be a silent
    // behaviour break for every plugin that reads a posted body.
    [Fact]
    public async Task Dispatch_WithUtf8Body_ParsesTheSameAsATextBody()
    {
        IAppModule module = new BodyReadingModule();
        var json = """{"message":"salut"}""";

        var fromText = await module.HandleApiRequestAsync(PluginApiRequest.Post("echo", json));
        var fromBytes = await module.HandleApiRequestAsync(new PluginApiRequest
        {
            Method = "POST",
            SubPath = "echo",
            BodyUtf8 = System.Text.Encoding.UTF8.GetBytes(json),
        });

        Assert.Equal("salut", fromText);
        Assert.Equal("salut", fromBytes);
    }

    // Non-ASCII is the case a transcoding mistake actually shows up in — an
    // off-by-one in byte-versus-char counting passes every ASCII test. The
    // emoji is there for the surrogate pair specifically: it is two UTF-16
    // code units and four UTF-8 bytes, so any length confusion between the two
    // representations corrupts it.
    [Fact]
    public async Task Dispatch_WithUtf8Body_HandlesMultiByteCharacters()
    {
        IAppModule module = new BodyReadingModule();
        var text = "caf\u00e9 \u2014 \u00e9l\u00e8ve \ud83d\ude80";
        var json = $"{{\"message\":\"{text}\"}}";

        var result = await module.HandleApiRequestAsync(new PluginApiRequest
        {
            Method = "POST",
            SubPath = "echo",
            BodyUtf8 = System.Text.Encoding.UTF8.GetBytes(json),
        });

        Assert.Equal("caf\u00e9 \u2014 \u00e9l\u00e8ve \ud83d\ude80", result);
    }

    // Body is still readable as text on a request built from bytes — a plugin
    // that inspects the raw payload rather than deserializing it must keep
    // working.
    [Fact]
    public void Body_OnAUtf8Request_IsReadableAsText()
    {
        var json = "{\"message\":\"caf\u00e9\"}";
        var request = new PluginApiRequest
        {
            Method = "POST",
            SubPath = "echo",
            BodyUtf8 = System.Text.Encoding.UTF8.GetBytes(json),
        };

        Assert.Equal(json, request.Body);
    }

    // And the reverse: BodyUtf8 on a request built from text.
    [Fact]
    public void BodyUtf8_OnATextRequest_IsReadableAsBytes()
    {
        var json = "{\"message\":\"caf\u00e9\"}";
        var request = PluginApiRequest.Post("echo", json);

        Assert.Equal(System.Text.Encoding.UTF8.GetBytes(json), request.BodyUtf8.ToArray());
    }

    [Fact]
    public void ReadJson_OnAnEmptyUtf8Body_ReturnsDefault()
    {
        var request = new PluginApiRequest { Method = "POST", SubPath = "echo" };

        Assert.Null(request.ReadJson<BodyReadingModule.Payload>());
        Assert.Equal("", request.Body);
    }

    // Malformed JSON must still return default rather than throw — the
    // documented contract, now also on the bytes path.
    [Fact]
    public void ReadJson_OnMalformedUtf8Body_ReturnsDefault()
    {
        var request = new PluginApiRequest
        {
            Method = "POST",
            SubPath = "echo",
            BodyUtf8 = System.Text.Encoding.UTF8.GetBytes("{not json"),
        };

        Assert.Null(request.ReadJson<BodyReadingModule.Payload>());
    }
}
