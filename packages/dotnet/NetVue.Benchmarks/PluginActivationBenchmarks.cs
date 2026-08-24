using BenchmarkDotNet.Attributes;
using NetVue.Core;

namespace NetVue.Benchmarks;

/// <summary>
/// PluginActivation derives activation instead of persisting it (see that
/// class's own comment on intent versus effect), and the price of that choice
/// is a graph walk per READ — so it matters what a read costs. Two callers:
///
/// - <see cref="PluginActivation.Resolve"/> runs every time the host emits the
///   manifest, i.e. once per app start plus once per settings save, filtering
///   the plugin list down to the active ones. Not a per-request path like
///   PluginApiDispatch, but not startup-only like PluginLoader's ordering
///   either.
/// - <see cref="PluginActivation.PreviewChange"/> runs when an operator
///   touches a switch, and does TWO full Resolves (before/after) plus a copy
///   of the settings dictionary. That one is interactive — a human is waiting
///   on the confirmation prompt — so its floor cost is worth knowing even
///   when nothing cascades.
///
/// Both graph shapes are swept because the walk is recursive — but the shape
/// alone doesn't decide how deep it goes: Resolve memoizes, so a chain visited
/// root-first (Plugin0, then Plugin1 which already finds Plugin0 memoized...)
/// never recurses past depth one either. Only the LeafFirst variant below
/// forces the full PluginCount-deep recursion, which is why it is here as a
/// separate case rather than being assumed from the chain shape.
///
/// Every plugin here is CanBeDisabled and has an explicit setting value, which
/// is both the state of a working install whose settings screen has been saved
/// once and the worst case for the walk — nothing short-circuits early on a
/// structural plugin or a missing key.
/// </summary>
[MemoryDiagnoser]
public class PluginActivationBenchmarks
{
    /// <summary>
    /// 10 is a realistic kiosk; 200 is well past any expected deployment and
    /// is here to show how the walk scales, same as PluginLoaderOrdering's
    /// sweep.
    /// </summary>
    [Params(10, 50, 200)]
    public int PluginCount { get; set; }

    private PluginActivationDescriptor[] _chain = null!;
    private PluginActivationDescriptor[] _chainLeafFirst = null!;
    private PluginActivationDescriptor[] _flat = null!;
    private Dictionary<string, string> _settings = null!;
    private string _root = "";
    private string _leaf = "";

    [GlobalSetup]
    public void Setup()
    {
        // Deep chain: Plugin0 <- Plugin1 <- Plugin2 ..., in dependency order,
        // which is what PluginLoader.OrderByDependency hands the host.
        _chain = new PluginActivationDescriptor[PluginCount];
        for (var i = 0; i < PluginCount; i++)
        {
            _chain[i] = new PluginActivationDescriptor(
                $"Plugin{i}", i == 0 ? [] : [$"Plugin{i - 1}"]);
        }

        // Same chain, leaf first. This is the one that actually recurses
        // PluginCount deep: the first descriptor evaluated requires the second,
        // which requires the third, with nothing yet memoized. PluginLoader
        // hands out a dependency-ordered list, so root-first is the realistic
        // order and this is the stress case — same split as
        // PluginLoaderOrderingBenchmarks reversing its candidate list.
        _chainLeafFirst = [.. _chain.Reverse()];

        // Wide and flat: one hub every other plugin requires directly — the
        // shape a real install tends to have (everything needs the storage or
        // config plugin, nothing needs a five-deep chain).
        _flat = new PluginActivationDescriptor[PluginCount];
        _flat[0] = new PluginActivationDescriptor("Plugin0", []);
        for (var i = 1; i < PluginCount; i++)
        {
            _flat[i] = new PluginActivationDescriptor($"Plugin{i}", ["Plugin0"]);
        }

        // One entry per plugin, all switched on: the store as it looks after
        // an operator has saved the settings screen, and the case where the
        // walk actually has to visit everything.
        _settings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < PluginCount; i++)
        {
            _settings[PluginActivation.SettingKey($"Plugin{i}")] = "1";
        }

        _root = "Plugin0";
        _leaf = $"Plugin{PluginCount - 1}";
    }

    [Benchmark(Baseline = true)]
    public int Resolve_DeepChain_RootFirst() => PluginActivation.Resolve(_chain, _settings).Count;

    /// <summary>The one that recurses PluginCount deep — see Setup.</summary>
    [Benchmark]
    public int Resolve_DeepChain_LeafFirst() => PluginActivation.Resolve(_chainLeafFirst, _settings).Count;

    [Benchmark]
    public int Resolve_WideFlat() => PluginActivation.Resolve(_flat, _settings).Count;

    /// <summary>Worst case: the whole graph goes down with the root.</summary>
    [Benchmark]
    public int PreviewChange_DisableChainRoot() =>
        PluginActivation.PreviewChange(_chain, _settings, _root, enable: false).AlsoAffected.Count;

    [Benchmark]
    public int PreviewChange_DisableFlatHub() =>
        PluginActivation.PreviewChange(_flat, _settings, _root, enable: false).AlsoAffected.Count;

    /// <summary>
    /// Nothing cascades off a leaf, so this is the floor an operator pays for
    /// flipping any switch at all: two Resolves and a settings copy.
    /// </summary>
    [Benchmark]
    public int PreviewChange_DisableChainLeaf() =>
        PluginActivation.PreviewChange(_chain, _settings, _leaf, enable: false).AlsoAffected.Count;

    /// <summary>
    /// The cost IntendedEnabled used to pay on every call, before
    /// PluginActivationDescriptor.SettingKey started caching this. Kept as its
    /// own benchmark because it's still the real cost for a caller that only
    /// has a plugin NAME, not a descriptor — NetVueHost's
    /// POST /plugin-activation handler is exactly that caller. Independent of
    /// PluginCount — it repeats across the sweep only because the [Params] is
    /// class-wide.
    /// </summary>
    [Benchmark]
    public string SettingKey() => PluginActivation.SettingKey("StorageCloud");

    /// <summary>
    /// What IntendedEnabled and PreviewChange actually call now — a cached
    /// property read, not a recomputation. Same PluginCount-independence
    /// caveat as SettingKey above.
    /// </summary>
    [Benchmark]
    public string SettingKeyViaDescriptor() => _chain[0].SettingKey;
}
