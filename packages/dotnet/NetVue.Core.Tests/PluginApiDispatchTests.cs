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
}
