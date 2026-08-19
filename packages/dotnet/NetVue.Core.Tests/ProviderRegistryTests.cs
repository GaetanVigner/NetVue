using NetVue.Core;
using Xunit;

namespace NetVue.Core.Tests;

// Covers the behaviour shared by every extension point a host app declares.
// A concrete registry is a five-line subclass with nothing of its own to
// test beyond that it exposes a single Instance.
public class ProviderRegistryTests
{
    private sealed record FakeProvider(string Key, string DisplayName = "Fake") : IKeyedProvider;

    private sealed class TestRegistry : ProviderRegistry<FakeProvider>;

    [Fact]
    public void GetReturnsNullWhenNothingIsRegistered()
    {
        Assert.Null(new TestRegistry().Get("card"));
    }

    [Fact]
    public void RegisterThenGetByKeyReturnsTheSameProvider()
    {
        var registry = new TestRegistry();
        var provider = new FakeProvider("card");

        registry.Register(provider);

        Assert.Same(provider, registry.Get("card"));
    }

    // A settings value typed by hand shouldn't miss its provider over
    // capitalisation.
    [Fact]
    public void GetIsCaseInsensitive()
    {
        var registry = new TestRegistry();
        var provider = new FakeProvider("EPSON");

        registry.Register(provider);

        Assert.Same(provider, registry.Get("epson"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void GetTreatsAnUnsetKeyAsNoMatchRatherThanLookingItUp(string? key)
    {
        var registry = new TestRegistry();
        registry.Register(new FakeProvider("card"));

        Assert.Null(registry.Get(key));
    }

    [Fact]
    public void RegisteringTheSameKeyTwiceReplacesTheEarlierProvider()
    {
        var registry = new TestRegistry();
        var first = new FakeProvider("card", "first");
        var second = new FakeProvider("card", "second");

        registry.Register(first);
        registry.Register(second);

        Assert.Same(second, registry.Get("card"));
    }

    [Fact]
    public void DefaultReturnsTheOnlyRegisteredProviderInTheSingleInstallCase()
    {
        var registry = new TestRegistry();
        var provider = new FakeProvider("card");

        registry.Register(provider);

        Assert.Same(provider, registry.Default);
    }

    [Fact]
    public void AllReturnsEveryDistinctlyKeyedProvider()
    {
        var registry = new TestRegistry();
        registry.Register(new FakeProvider("card"));
        registry.Register(new FakeProvider("cash"));

        Assert.Equal(2, registry.All.Count);
    }

    [Fact]
    public void ResolvePrefersTheNamedProvider()
    {
        var registry = new TestRegistry();
        var card = new FakeProvider("card");
        var cash = new FakeProvider("cash");
        registry.Register(card);
        registry.Register(cash);

        Assert.Same(cash, registry.Resolve("cash"));
    }

    // The two cases a site actually hits: the setting was never filled in,
    // or it still names a plugin that has since been uninstalled.
    [Theory]
    [InlineData(null)]
    [InlineData("uninstalled-plugin")]
    public void ResolveFallsBackToTheInstalledProviderWhenTheKeyDoesNotMatch(string? key)
    {
        var registry = new TestRegistry();
        var only = new FakeProvider("card");
        registry.Register(only);

        Assert.Same(only, registry.Resolve(key));
    }

    [Fact]
    public void ResolveReturnsNullWhenNothingIsInstalledAtAll()
    {
        Assert.Null(new TestRegistry().Resolve("card"));
    }

    // The backing store swaps a whole snapshot on every Register (see
    // ProviderRegistry's doc comment) — these pin down that a reader never
    // sees a torn or stale view across that swap.

    [Fact]
    public void AllReflectsARegistrationMadeAfterAnEarlierAllCall()
    {
        var registry = new TestRegistry();
        registry.Register(new FakeProvider("card"));
        var before = registry.All;

        registry.Register(new FakeProvider("cash"));

        Assert.Single(before);
        Assert.Equal(2, registry.All.Count);
    }

    [Fact]
    public void ConcurrentRegistrationsAllSurvive()
    {
        var registry = new TestRegistry();
        const int count = 100;

        Parallel.For(0, count, i => registry.Register(new FakeProvider($"provider-{i}")));

        Assert.Equal(count, registry.All.Count);
        for (var i = 0; i < count; i++)
        {
            Assert.NotNull(registry.Get($"provider-{i}"));
        }
    }
}
