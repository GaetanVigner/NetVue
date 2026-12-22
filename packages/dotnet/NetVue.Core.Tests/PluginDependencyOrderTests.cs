using NetVue.Core;
using Xunit;

namespace NetVue.Core.Tests;

/// <summary>
/// Ordering plugins so a parent initialises before its children.
///
/// The bug this prevents: plugin folders are walked in filesystem order, so
/// without ordering a child would initialise before its parent whenever its
/// folder happened to sort first — and "Adelya" sorts before "Loyalty".
/// </summary>
public class PluginDependencyOrderTests
{
    private static List<DiscoveredPlugin> Candidates(params IAppModule[] modules) =>
        [.. modules.Select(m => new DiscoveredPlugin(m.Name, $"/plugins/{m.Name}", m))];

    private static List<string> Order(params IAppModule[] modules) =>
        [.. PluginLoader.OrderByDependency(Candidates(modules)).Select(c => c.Module.Name)];

    [Fact]
    public void AParentIsInitialisedBeforeItsChild()
    {
        // Child first, as the filesystem would hand them over alphabetically.
        Assert.Equal(["Parent", "Child"], Order(new ChildModule(), new ParentModule()));
    }

    [Fact]
    public void AnAlreadyCorrectOrderIsLeftAlone()
    {
        Assert.Equal(["Parent", "Child"], Order(new ParentModule(), new ChildModule()));
    }

    /// <summary>
    /// A requirement naming something absent must not drop the plugin here —
    /// LoadAllAsync is what decides to skip it, and it needs to see it to
    /// report why.
    /// </summary>
    [Fact]
    public void APluginWhoseRequirementIsAbsentIsStillOrdered()
    {
        Assert.Equal(["Orphan"], Order(new OrphanModule()));
    }

    /// <summary>
    /// A cycle must degrade to some stable order, never to a stack overflow:
    /// a crash during startup is far worse than an unspecified order, and it
    /// would take the whole kiosk down over a plugin misconfiguration.
    /// </summary>
    [Fact]
    public void ACycleDoesNotRecurseForever()
    {
        var ordered = Order(new CycleAModule(), new CycleBModule());

        Assert.Equal(2, ordered.Count);
        Assert.Contains("CycleA", ordered);
        Assert.Contains("CycleB", ordered);
    }

    [Fact]
    public void EveryPluginIsEmittedExactlyOnce()
    {
        var ordered = Order(new ChildModule(), new ParentModule(), new OrphanModule());

        Assert.Equal(3, ordered.Count);
        Assert.Equal(ordered.Count, ordered.Distinct().Count());
    }
}
