using BenchmarkDotNet.Attributes;
using NetVue.Core;

namespace NetVue.Benchmarks;

/// <summary>
/// Registrations happen a handful of times at plugin-load time; Get/Resolve/All
/// are what a plugin's own endpoint handlers call per request afterwards (e.g.
/// "which payment provider is configured right now"). ProviderCount models a
/// site with that many providers of one concern installed at once — small in
/// practice (a kiosk rarely has more than two or three card terminals to pick
/// from) but swept wider here to see how each shape scales.
/// </summary>
[MemoryDiagnoser]
public class ProviderRegistryBenchmarks
{
    public sealed record FakeProvider(string Key, string DisplayName = "Fake") : IKeyedProvider;

    private sealed class TestRegistry : ProviderRegistry<FakeProvider>;

    [Params(1, 5, 20)]
    public int ProviderCount { get; set; }

    private TestRegistry _registry = null!;
    private string _existingKey = "";
    private FakeProvider _extra = null!;

    [GlobalSetup]
    public void Setup()
    {
        _registry = new TestRegistry();
        for (var i = 0; i < ProviderCount; i++)
        {
            _registry.Register(new FakeProvider($"provider-{i}"));
        }

        _existingKey = $"provider-{ProviderCount / 2}";
        _extra = new FakeProvider("extra");
    }

    [Benchmark(Baseline = true)]
    public FakeProvider? Get() => _registry.Get(_existingKey);

    [Benchmark]
    public FakeProvider? Resolve() => _registry.Resolve(_existingKey);

    [Benchmark]
    public FakeProvider? ResolveMissingFallsBackToDefault() => _registry.Resolve("not-installed");

    [Benchmark]
    public int All() => _registry.All.Count;

    [Benchmark]
    public void Register() => _registry.Register(_extra);
}
