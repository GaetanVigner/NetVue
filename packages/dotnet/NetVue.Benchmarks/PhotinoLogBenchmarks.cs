using System.Runtime.CompilerServices;
using BenchmarkDotNet.Attributes;

namespace NetVue.Benchmarks;

/// <summary>
/// Photino.NET's own logging shape, which NetVue pays for on every single
/// interop call it makes.
///
/// PhotinoWindow.Log is `private void Log(string message) { if (LogVerbosity
/// &lt; 1) return; ... }` and there are 57 call sites of the form
/// `Log($".SendWebMessage({message})")`. The verbosity test happens INSIDE
/// Log, so the interpolated string is fully built — boxing, ToString, one or
/// two string allocations — before the method that discards it is even
/// entered. `SendWebMessage`, `Load`, `SetTitle`, `SetSize`, `Center`,
/// `Close` and every fluent setter do this.
///
/// The BCL's own answer to exactly this problem is an interpolated string
/// handler whose constructor takes `out bool shouldAppend` — the pattern
/// behind `Debug.Assert`, `ArgumentNullException.ThrowIfNull`'s message
/// building and `ILogger`'s `LogInformation($"...")` in .NET 8+. When the
/// handler says no, the compiler emits *no* Append calls at all, so nothing
/// is formatted and nothing is allocated. This measures both shapes at the
/// two verbosity settings that matter: off (the default for a shipped app
/// that called SetLogVerbosity(0), and what a kiosk runs) and on.
/// </summary>
[MemoryDiagnoser]
public class PhotinoLogBenchmarks
{
    // Stand-in for the JSON payload a real SendWebMessage carries — the
    // interpolation cost scales with it, which is the point: a bigger message
    // makes the wasted work bigger, and SendWebMessage is the one call
    // an app makes at UI frequency rather than once at startup.
    // NOT `const`. A const operand lets Roslyn fold the whole interpolated
    // string into a compile-time constant, which the first version of this
    // benchmark did — and duly measured 0.00 ns for the "before" row, because
    // there was nothing left to execute. Photino's real call sites interpolate
    // method parameters, so these are fields the JIT cannot fold either.
    private static readonly string Message =
        """{"type":"order.updated","id":"3f7c1a90","lines":[{"sku":"CB-01","qty":2},{"sku":"FR-04","qty":1}],"total":18.4}""";

    private int _left = 120;
    private int _top = 64;

    // ── The shape Photino.NET has today ──────────────────────────────────

    private int _verbosity;

    private void LogToday(string message)
    {
        if (_verbosity < 1)
        {
            return;
        }

        Consume(message);
    }

    // ── The shape the BCL uses for the same problem ───────────────────────

    private void LogWithHandler([InterpolatedStringHandlerArgument("")] ref PhotinoLogHandler handler)
    {
        if (handler.Enabled)
        {
            Consume(handler.ToStringAndClear());
        }
    }

    [InterpolatedStringHandler]
    public ref struct PhotinoLogHandler
    {
        private DefaultInterpolatedStringHandler _inner;

        internal bool Enabled { get; }

        // `out bool shouldAppend` is the whole trick: the compiler tests it
        // and skips every AppendLiteral/AppendFormatted call when it's false,
        // so an interpolation hole never even evaluates its expression.
        public PhotinoLogHandler(
            int literalLength, int formattedCount, PhotinoLogBenchmarks owner, out bool shouldAppend)
        {
            Enabled = owner._verbosity >= 1;
            shouldAppend = Enabled;
            _inner = Enabled ? new DefaultInterpolatedStringHandler(literalLength, formattedCount) : default;
        }

        public void AppendLiteral(string value) => _inner.AppendLiteral(value);

        public void AppendFormatted<T>(T value) => _inner.AppendFormatted(value);

        internal string ToStringAndClear() => _inner.ToStringAndClear();
    }

    // Keeps the JIT from eliding the formatting work as dead code.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Consume(string value)
    {
        if (value.Length == int.MaxValue)
        {
            throw new InvalidOperationException();
        }
    }

    // ── Verbosity OFF: what a shipped app actually runs ───────────────────

    [Benchmark(Baseline = true, Description = "Today, verbosity off — SendWebMessage")]
    public void Today_Off_SendWebMessage()
    {
        _verbosity = 0;
        LogToday($".SendWebMessage({Message})");
    }

    [Benchmark(Description = "Handler, verbosity off — SendWebMessage")]
    public void Handler_Off_SendWebMessage()
    {
        _verbosity = 0;
        LogWithHandler($".SendWebMessage({Message})");
    }

    // Two int holes rather than one string hole: this is SetPosition/SetSize,
    // where today's shape also BOXES both values through
    // DefaultInterpolatedStringHandler's generic AppendFormatted before
    // throwing the result away.
    [Benchmark(Description = "Today, verbosity off — SetPosition(int, int)")]
    public void Today_Off_SetPosition()
    {
        _verbosity = 0;
        LogToday($".SetPosition({_left}, {_top})");
    }

    [Benchmark(Description = "Handler, verbosity off — SetPosition(int, int)")]
    public void Handler_Off_SetPosition()
    {
        _verbosity = 0;
        LogWithHandler($".SetPosition({_left}, {_top})");
    }

    // ── Verbosity ON: confirms the handler costs nothing extra when it does log ──

    [Benchmark(Description = "Today, verbosity on — SendWebMessage")]
    public void Today_On_SendWebMessage()
    {
        _verbosity = 2;
        LogToday($".SendWebMessage({Message})");
    }

    [Benchmark(Description = "Handler, verbosity on — SendWebMessage")]
    public void Handler_On_SendWebMessage()
    {
        _verbosity = 2;
        LogWithHandler($".SendWebMessage({Message})");
    }
}
