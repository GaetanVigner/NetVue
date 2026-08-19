using BenchmarkDotNet.Attributes;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;
using NetVue.Host;

namespace NetVue.Benchmarks;

/// <summary>
/// NetVueHost.DispatchToPluginAsync runs this once per incoming plugin API
/// request to build PluginApiRequest.Query. NoQueryString is the common case
/// today (most sample-plugin endpoints take none) and would stay common on a
/// web port serving many small, mostly-parameterless polling requests — so
/// it's worth being zero-allocation specifically, not just "fast".
/// </summary>
[MemoryDiagnoser]
public class QueryDictionaryBenchmarks
{
    private static readonly IQueryCollection NoQueryString = new QueryCollection(new Dictionary<string, StringValues>());

    private static readonly IQueryCollection WithQueryString = new QueryCollection(new Dictionary<string, StringValues>
    {
        ["value"] = "hello",
        ["page"] = "2",
        ["sort"] = "desc",
    });

    private static IReadOnlyDictionary<string, string> ViaLinqToDictionary(IQueryCollection query) =>
        query.ToDictionary(kv => kv.Key, kv => kv.Value.ToString());

    [Benchmark(Baseline = true)]
    public IReadOnlyDictionary<string, string> NoQueryString_LinqToDictionary() => ViaLinqToDictionary(NoQueryString);

    [Benchmark]
    public IReadOnlyDictionary<string, string> NoQueryString_ToQueryDictionary() => NetVueHost.ToQueryDictionary(NoQueryString);

    [Benchmark]
    public IReadOnlyDictionary<string, string> WithQueryString_LinqToDictionary() => ViaLinqToDictionary(WithQueryString);

    [Benchmark]
    public IReadOnlyDictionary<string, string> WithQueryString_ToQueryDictionary() => NetVueHost.ToQueryDictionary(WithQueryString);
}
