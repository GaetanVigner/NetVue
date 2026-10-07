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
public abstract class ProviderRegistry<TProvider> : IResettableRegistry where TProvider : class, IKeyedProvider
{
    protected ProviderRegistry()
    {
        // So the host's hot reload can find and empty this registry without
        // knowing its concrete type — see ProviderRegistries.
        ProviderRegistries.Track(this);
    }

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

    // A SEPARATE, genuinely insertion-ordered view, for Default/All only.
    //
    // The defect this fixes: Default and All used to read straight off
    // _snapshot.Values, and a FrozenDictionary lays its values out by
    // whatever internal hash-bucket order makes lookup fastest — NOT
    // insertion order, despite Default's own doc comment promising "the
    // first registered provider". With exactly one provider installed the
    // two orders can't disagree, so this went unnoticed until a kiosk had
    // BOTH a mock card-terminal plugin and the real one active at once: with
    // no PAYMENT_PROVIDER setting to disambiguate, "cc" payments landed on
    // whichever of the two the hash order happened to put first — the mock,
    // on that kiosk — and the customer's card was never actually sent to the
    // terminal. Silently: the mock answers "success" like a real one would.
    //
    // A plain array, not ImmutableArray<TProvider> — that's a struct, and a
    // struct field cannot be marked volatile in C#. An array reference can:
    // same trick _snapshot already relies on (a FrozenDictionary is a
    // reference type too), and the "immutable" part is enforced by
    // discipline here rather than by the type system — Register only ever
    // publishes a freshly built array, never mutates one in place.
    //
    // Holds PROVIDERS, not keys: All hands back providers, and building that
    // array fresh on every call (looking each key up in _snapshot) would
    // undo the very "cheap repeated read" this registry exists for. Rebuilt
    // alongside _snapshot inside the same lock, so the two can never
    // disagree about what is registered.
    private volatile TProvider[] _ordered = [];

    private readonly Lock _writeLock = new();

    /// <summary>
    /// Last registration for a given <see cref="IKeyedProvider.Key"/> wins,
    /// so a site can ship a plugin that deliberately shadows a built-in
    /// provider by reusing its key.
    ///
    /// Re-registering an EXISTING key replaces the value in place rather than
    /// moving it to the end — "last write wins" is about which instance
    /// answers for that key, not about which plugin loaded most recently
    /// jumping the queue for <see cref="Default"/>.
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

            var current = _ordered;
            var existingIndex = Array.FindIndex(
                current, p => string.Equals(p.Key, provider.Key, StringComparison.OrdinalIgnoreCase));

            if (existingIndex >= 0)
            {
                var replaced = (TProvider[])current.Clone();
                replaced[existingIndex] = provider;
                _ordered = replaced;
            }
            else
            {
                var appended = new TProvider[current.Length + 1];
                Array.Copy(current, appended, current.Length);
                appended[current.Length] = provider;
                _ordered = appended;
            }
        }
    }

    /// <summary>
    /// Forgets every registration.
    ///
    /// Called by the host between unloading the plugins and discovering them
    /// again (<c>IAppLifecycle.ReloadAsync</c>): the providers registered so
    /// far belong to assemblies that are about to be gone, and the next
    /// discovery registers their replacements. Application code has no reason
    /// to call this outside that sequence — a registry that is emptied while
    /// the application runs leaves every endpoint without a provider.
    /// </summary>
    public void Reset()
    {
        lock (_writeLock)
        {
            _snapshot = FrozenDictionary<string, TProvider>.Empty.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
            _ordered = [];
        }
    }

    /// <summary>Exact lookup by key. Null (rather than throwing) when nothing matches — a site simply may not have that plugin installed.</summary>
    public TProvider? Get(string? key) =>
        string.IsNullOrWhiteSpace(key) ? null : _snapshot.GetValueOrDefault(key);

    /// <summary>
    /// The first REGISTERED provider — a reasonable default when a site has
    /// installed exactly one, which is the common case. With two or more
    /// providers of the same concern active and no settings key to pick
    /// between them, "first" means the order they actually loaded in, not an
    /// implementation detail of how the lookup table is laid out — see the
    /// field comment on <c>_ordered</c> for the bug that shape of ambiguity
    /// caused when left unspecified.
    /// </summary>
    public TProvider? Default => _ordered.Length > 0 ? _ordered[0] : null;

    /// <summary>
    /// What endpoints should call: the provider a settings key names, or the
    /// single installed one when that key is unset or names something no
    /// longer installed. Saves every call site from re-writing
    /// <c>Get(key) ?? Default</c>.
    ///
    /// When more than one provider of this concern is active, this is a
    /// GUESS, not a decision — see <see cref="Default"/>. A site running two
    /// payment plugins at once should set the settings key explicitly; this
    /// exists so a bare install with exactly one plugin needs no setting at
    /// all, not so two can be told apart by luck.
    /// </summary>
    public TProvider? Resolve(string? key) => Get(key) ?? Default;

    /// <summary>
    /// Every registered provider, in the order it was first registered.
    /// Returns the immutable array directly rather than copying — safe
    /// because it is never mutated after a Register call publishes it, only
    /// ever replaced by a new one.
    /// </summary>
    public IReadOnlyCollection<TProvider> All => _ordered;
}
