using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;
using Xunit;

namespace NetVue.Host.Tests;

/// <summary>
/// NetVueHost.ToQueryDictionary replaced IQueryCollection.ToDictionary(...)
/// on the plugin-dispatch path with a capacity-hinted manual build (and a
/// shared empty instance for the common no-query-string case) — these pin
/// down that the output is identical to what LINQ's ToDictionary produced.
/// </summary>
public class ToQueryDictionaryTests
{
    private static IQueryCollection Query(Dictionary<string, StringValues> values) => new QueryCollection(values);

    [Fact]
    public void EmptyQueryString_ReturnsAnEmptyDictionary()
    {
        var result = NetVueHost.ToQueryDictionary(Query([]));

        Assert.Empty(result);
    }

    [Fact]
    public void EmptyQueryString_ReturnsTheSameSharedInstanceEveryTime()
    {
        // Not just "empty" but literally the same object, so a no-query GET
        // (the common case) allocates nothing per request.
        var first = NetVueHost.ToQueryDictionary(Query([]));
        var second = NetVueHost.ToQueryDictionary(Query([]));

        Assert.Same(first, second);
    }

    [Fact]
    public void SingleValue_IsCarriedOverAsIs()
    {
        var result = NetVueHost.ToQueryDictionary(Query(new Dictionary<string, StringValues>
        {
            ["value"] = "hello",
        }));

        Assert.Equal("hello", result["value"]);
    }

    [Fact]
    public void MultipleKeys_AreAllPresent()
    {
        var result = NetVueHost.ToQueryDictionary(Query(new Dictionary<string, StringValues>
        {
            ["a"] = "1",
            ["b"] = "2",
        }));

        Assert.Equal(2, result.Count);
        Assert.Equal("1", result["a"]);
        Assert.Equal("2", result["b"]);
    }

    // ?tag=a&tag=b arrives as one StringValues with two entries; matches
    // StringValues.ToString()'s own comma-joining, same as the LINQ version
    // that called kv.Value.ToString() too.
    [Fact]
    public void RepeatedKey_JoinsValuesTheSameWayStringValuesToStringDoes()
    {
        var multi = new StringValues(["a", "b"]);

        var result = NetVueHost.ToQueryDictionary(Query(new Dictionary<string, StringValues>
        {
            ["tag"] = multi,
        }));

        Assert.Equal(multi.ToString(), result["tag"]);
    }
}
