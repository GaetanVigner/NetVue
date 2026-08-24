using Xunit;

namespace NetVue.Host.Tests;

/// <summary>
/// DispatchToPluginAsync only reads the request stream when
/// NetVueHost.RequestMayHaveBody says so — GET and HEAD never carry one, the
/// four other verbs the plugin API catch-all route answers
/// (POST/PUT/PATCH/DELETE) might.
/// </summary>
public class RequestMayHaveBodyTests
{
    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    [InlineData("post")]
    public void TrueForBodyCarryingVerbs(string method) =>
        Assert.True(NetVueHost.RequestMayHaveBody(method));

    [Theory]
    [InlineData("GET")]
    [InlineData("HEAD")]
    [InlineData("get")]
    [InlineData("head")]
    public void FalseForGetAndHead(string method) =>
        Assert.False(NetVueHost.RequestMayHaveBody(method));
}
