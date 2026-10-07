using System.Collections.Concurrent;

namespace NetVue.Core;

/// <summary>
/// What a <see cref="ProviderRegistry{TProvider}"/> exposes to the host's
/// lifecycle, independently of its provider type.
/// </summary>
public interface IResettableRegistry
{
    /// <summary>Forgets every registration. See <see cref="ProviderRegistry{TProvider}.Reset"/>.</summary>
    void Reset();
}

/// <summary>
/// Every live <see cref="ProviderRegistry{TProvider}"/> in the process, so
/// the host can empty them all before re-running plugin discovery.
///
/// **Why the host needs this.** A hot reload unloads every plugin and runs
/// discovery again. Each plugin's <c>InitializeAsync</c> registers its
/// providers into a registry it does not own — a static <c>Instance</c>
/// declared by the application's shared contracts assembly, which the host
/// has no way to enumerate by type. Without a reset, the second discovery
/// adds a second copy of every provider on top of the first: the old one
/// still answers, built on a plugin whose assembly has just been unloaded.
///
/// Registries register themselves here from their constructor, through a
/// weak reference, so a registry created for a test and dropped is not kept
/// alive by this list.
/// </summary>
public static class ProviderRegistries
{
    private static readonly ConcurrentBag<WeakReference<IResettableRegistry>> Known = [];

    internal static void Track(IResettableRegistry registry) => Known.Add(new WeakReference<IResettableRegistry>(registry));

    /// <summary>Resets every registry still alive, and returns how many were reached.</summary>
    public static int ResetAll()
    {
        var reset = 0;
        foreach (var reference in Known)
        {
            if (reference.TryGetTarget(out var registry))
            {
                registry.Reset();
                reset++;
            }
        }

        return reset;
    }
}
