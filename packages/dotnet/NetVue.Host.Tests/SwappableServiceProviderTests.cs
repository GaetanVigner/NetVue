using Microsoft.Extensions.DependencyInjection;
using NetVue.Host;
using Xunit;

namespace NetVue.Host.Tests;

// Backs NetVueHostOptions.ConfigureApi's IServiceProvider parameter — an
// endpoint handler resolves from it once per request, so a plugin-provided
// service registered after the app already started serving (see
// NetVueHost.DiscoverPluginsAndWriteManifestAsync's late Swap()) has to
// become visible without anything re-subscribing or re-resolving explicitly.
public interface IGreeter
{
    string Greet();
}

public sealed class CoreGreeter : IGreeter
{
    public string Greet() => "core";
}

public sealed class PluginGreeter : IGreeter
{
    public string Greet() => "plugin";
}

public class SwappableServiceProviderTests
{
    [Fact]
    public void ResolvesFromTheInitialProviderBeforeAnySwap()
    {
        var initial = new ServiceCollection().AddSingleton<IGreeter, CoreGreeter>().BuildServiceProvider();
        var swappable = new SwappableServiceProvider(initial);

        var greeter = swappable.GetService(typeof(IGreeter)) as IGreeter;

        Assert.Equal("core", greeter?.Greet());
    }

    [Fact]
    public void ResolvesFromTheNewProviderImmediatelyAfterSwap()
    {
        var initial = new ServiceCollection().AddSingleton<IGreeter, CoreGreeter>().BuildServiceProvider();
        var swappable = new SwappableServiceProvider(initial);

        var withPlugin = new ServiceCollection().AddSingleton<IGreeter, PluginGreeter>().BuildServiceProvider();
        swappable.Swap(withPlugin);

        var greeter = swappable.GetService(typeof(IGreeter)) as IGreeter;

        Assert.Equal("plugin", greeter?.Greet());
    }

    [Fact]
    public void EachCallReResolvesRatherThanCachingTheFirstResult()
    {
        var initial = new ServiceCollection().AddSingleton<IGreeter, CoreGreeter>().BuildServiceProvider();
        var swappable = new SwappableServiceProvider(initial);

        var before = (swappable.GetService(typeof(IGreeter)) as IGreeter)!.Greet();

        swappable.Swap(new ServiceCollection().AddSingleton<IGreeter, PluginGreeter>().BuildServiceProvider());
        var after = (swappable.GetService(typeof(IGreeter)) as IGreeter)!.Greet();

        Assert.Equal("core", before);
        Assert.Equal("plugin", after);
    }

    [Fact]
    public void GetRequiredServiceExtensionWorksThroughTheWrapper()
    {
        var initial = new ServiceCollection().AddSingleton<IGreeter, CoreGreeter>().BuildServiceProvider();
        var swappable = new SwappableServiceProvider(initial);

        var greeter = swappable.GetRequiredService<IGreeter>();

        Assert.Equal("core", greeter.Greet());
    }
}
