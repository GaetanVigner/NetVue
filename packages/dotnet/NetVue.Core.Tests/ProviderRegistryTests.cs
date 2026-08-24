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

    // The defect these pin: Default and All used to read straight off the
    // backing FrozenDictionary's own Values, and a FrozenDictionary lays
    // values out by whatever hash-bucket order makes lookup fastest — NOT
    // insertion order. With exactly one provider registered the two orders
    // can never disagree, so this went unnoticed until a kiosk ran a mock
    // card-terminal plugin ALONGSIDE the real one: with no settings key to
    // disambiguate, "cc" payments landed on whichever the hash order put
    // first — which was the mock — and the customer's card was never sent to
    // the real terminal at all. Silently: the mock answers "success" just
    // like a real one would.
    //
    // Many providers and several key SHAPES on purpose: a FrozenDictionary's
    // bucket order depends on the actual key strings involved, so a test with
    // only two short, similar keys could pass by coincidence even with the
    // bug present. This name set is chosen to make coincidence unlikely: KEYS
    // include ones that could plausibly hash into an early bucket the way
    // "card-terminal-mock" apparently did for the reported case.
    [Fact]
    public void DefaultIsTheFirstProviderRegisteredRegardlessOfKeyHashOrder()
    {
        var registry = new TestRegistry();
        var keysInRegistrationOrder = new[]
        {
            "NEPTING", "card-terminal-mock", "YAVIN", "ICT220", "zzz-provider", "a",
        };

        foreach (var key in keysInRegistrationOrder)
        {
            registry.Register(new FakeProvider(key));
        }

        Assert.Equal("NEPTING", registry.Default!.Key);
        Assert.Equal(keysInRegistrationOrder, registry.All.Select(p => p.Key));
    }

    // Re-registering an existing key (a plugin re-initialising, or a settings
    // change that rebuilds a provider) must replace the VALUE without moving
    // its position — otherwise Default could change out from under an
    // operator who never touched which plugin loads first.
    [Fact]
    public void ReRegisteringAnExistingKeyKeepsItsOriginalPosition()
    {
        var registry = new TestRegistry();
        registry.Register(new FakeProvider("first"));
        registry.Register(new FakeProvider("second"));

        var replacement = new FakeProvider("first", "replaced");
        registry.Register(replacement);

        Assert.Equal(["first", "second"], registry.All.Select(p => p.Key));
        Assert.Same(replacement, registry.Default);
    }
}
