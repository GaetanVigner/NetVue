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
    private static readonly IReadOnlyDictionary<string, string> EmptyQuery = new Dictionary<string, string>();

    private static IReadOnlyDictionary<string, string> QueryWith(string value) =>
        new Dictionary<string, string> { ["value"] = value };

    [Fact]
    public async Task MapApi_DispatchesSyncHandler()
    {
        IAppModule module = new MapApiModule();
        var result = await module.HandleApiRequestAsync("sync", QueryWith("hello"));
        Assert.Equal("hello", result);
    }

    [Fact]
    public async Task MapApi_DispatchesAsyncHandler()
    {
        IAppModule module = new MapApiModule();
        var result = await module.HandleApiRequestAsync("async", QueryWith("world"));
        Assert.Equal("world", result);
    }

    [Fact]
    public async Task MapApi_UnmappedSubPath_ReturnsNull()
    {
        IAppModule module = new MapApiModule();
        var result = await module.HandleApiRequestAsync("nope", EmptyQuery);
        Assert.Null(result);
    }

    [Fact]
    public async Task PluginApiAttribute_DispatchesSyncMethod()
    {
        IAppModule module = new AttributedModule();
        var result = await module.HandleApiRequestAsync("sync", QueryWith("hello"));
        Assert.Equal("hello", result);
    }

    [Fact]
    public async Task PluginApiAttribute_DispatchesAsyncMethod()
    {
        IAppModule module = new AttributedModule();
        var result = await module.HandleApiRequestAsync("async", QueryWith("world"));
        Assert.Equal("world", result);
    }

    [Fact]
    public async Task PluginApiAttribute_UnmappedSubPath_ReturnsNull()
    {
        IAppModule module = new AttributedModule();
        var result = await module.HandleApiRequestAsync("nope", EmptyQuery);
        Assert.Null(result);
    }

    [Fact]
    public async Task MapApiAndPluginApiAttribute_BothReachable_InSameModule()
    {
        IAppModule module = new MixedModule();

        Assert.Equal("from-mapapi", await module.HandleApiRequestAsync("viaMapApi", EmptyQuery));
        Assert.Equal("from-attribute", await module.HandleApiRequestAsync("viaAttribute", EmptyQuery));
    }

    [Fact]
    public async Task PluginApiAttribute_OnMismatchedSignature_ThrowsInvalidOperationException()
    {
        IAppModule module = new BadSignatureModule();
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => module.HandleApiRequestAsync("bad", EmptyQuery));
    }
}
