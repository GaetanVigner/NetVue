using BenchmarkDotNet.Attributes;

namespace NetVue.Benchmarks;

/// <summary>
/// Checks a specific assumption before acting on it: does
/// string.ToUpperInvariant() avoid allocating when the input is already
/// all-uppercase? If the BCL already no-ops for that case, NetVueHost's
/// `request.Method.ToUpperInvariant()` (called on every plugin API request,
/// and virtually always already "GET"/"POST"/etc. — see
/// PluginApiDispatchBenchmarks) costs nothing extra and there's nothing to
/// fix. If it still allocates, that's a genuine per-request allocation on
/// this codebase's one real hot path.
/// </summary>
[MemoryDiagnoser]
public class StringCasingBenchmarks
{
    private const string AlreadyUppercase = "GET";
    private const string NeedsChange = "get";

    [Benchmark(Baseline = true)]
    public string ToUpperInvariant_AlreadyUppercase() => AlreadyUppercase.ToUpperInvariant();

    [Benchmark]
    public string ToUpperInvariant_NeedsChange() => NeedsChange.ToUpperInvariant();
}
