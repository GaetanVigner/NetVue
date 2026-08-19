using System.Collections.Frozen;

namespace NetVue.Core;

/// <summary>
/// The generic "div" a host app leaves for plugins to fill. One closed
/// subclass per concern, each a five-line
/// <c>: ProviderRegistry&lt;IX&gt;</c> with its own static <c>Instance</c>, so
/// adding the next extension point costs a file rather than another
/// re-implementation of this dictionary.
///
/// Why a static singleton per concern instead of the host's DI container:
/// that container is for the app's OWN, always-known-upfront dependency graph.
/// Plugin-supplied providers are a different shape — discovered
/// asynchronously from plugins loaded on a background thread, potentially
/// several at a time (a site can install both a card-terminal AND a
/// cash-acceptor plugin), and selected per request by a settings key rather
/// than resolved as one constructor dependency. A registry keyed by string
/// fits that regardless of how the container is wired.
///
/// Works across the plugin/host <c>AssemblyLoadContext</c> boundary because
/// the assembly declaring a concrete registry is loaded once into the default
/// context and referenced — not duplicated — by both the host and every
/// plugin (see any plugin's <c>PackageReference ... Private="false"</c>), so
/// <c>Instance</c> really is the same single object everywhere.
///
/// <example>
/// <code>
/// public sealed class AdsProviderRegistry : ProviderRegistry&lt;IAdsProvider&gt;
/// {
///     public static readonly AdsProviderRegistry Instance = new();
/// }
/// </code>
/// </example>
/// </summary>
/// <typeparam name="TProvider">The concern's own interface, deriving from <see cref="IKeyedProvider"/>.</typeparam>
public abstract class ProviderRegistry<TProvider> where TProvider : class, IKeyedProvider
{
    // Registration happens a handful of times, only while plugins are being
    // loaded; Get/Resolve/All are what a plugin's own endpoint handlers call
    // on every request afterwards (e.g. "which card terminal is configured
    // right now"). A FrozenDictionary snapshot fits that shape exactly — it
    // trades a slower one-time build for faster repeated lookups than a
    // general-purpose dictionary — so Register copies-on-write into a fresh
    // snapshot instead of mutating in place, and every read goes through the
    // current snapshot without taking a lock, same as the ConcurrentDictionary
    // this replaced. Benchmarked in NetVue.Benchmarks/ProviderRegistryBenchmarks.
    private volatile FrozenDictionary<string, TProvider> _snapshot =
        FrozenDictionary<string, TProvider>.Empty.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _writeLock = new();

    /// <summary>
    /// Last registration for a given <see cref="IKeyedProvider.Key"/> wins,
    /// so a site can ship a plugin that deliberately shadows a built-in
    /// provider by reusing its key.
    /// </summary>
    public void Register(TProvider provider)
    {
        // Locked, not Interlocked.CompareExchange-and-retry: Register only
        // runs a handful of times total (see above), so simplicity wins over
        // a lock-free write path that would only ever pay off under
        // contention this call never sees.
        lock (_writeLock)
        {
            var next = new Dictionary<string, TProvider>(_snapshot, StringComparer.OrdinalIgnoreCase)
            {
                [provider.Key] = provider,
            };
            _snapshot = next.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
        }
    }

    /// <summary>Exact lookup by key. Null (rather than throwing) when nothing matches — a site simply may not have that plugin installed.</summary>
    public TProvider? Get(string? key) =>
        string.IsNullOrWhiteSpace(key) ? null : _snapshot.GetValueOrDefault(key);

    /// <summary>The first registered provider — a reasonable default when a site has installed exactly one, which is the common case.</summary>
    public TProvider? Default => _snapshot.Count > 0 ? _snapshot.Values[0] : null;

    /// <summary>
    /// What endpoints should call: the provider a settings key names, or the
    /// single installed one when that key is unset or names something no
    /// longer installed. Saves every call site from re-writing
    /// <c>Get(key) ?? Default</c>.
    /// </summary>
    public TProvider? Resolve(string? key) => Get(key) ?? Default;

    /// <summary>
    /// Every registered provider. Returns the snapshot's own backing array
    /// directly rather than copying — safe because a FrozenDictionary's
    /// Values never change after it's built, so there's nothing for a caller
    /// to accidentally corrupt.
    /// </summary>
    public IReadOnlyCollection<TProvider> All => _snapshot.Values;
}
