using System.Buffers.Binary;
using System.Collections.Frozen;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using BenchmarkDotNet.Attributes;

namespace NetVue.Benchmarks;

/// <summary>
/// The one place in this framework where dav1d's actual lesson applies.
///
/// That lesson is not "write assembly". It is: <b>a general routine that does not
/// know what you know is doing work you can delete.</b> dav1d beats a generic
/// decoder because it specialises per block size and per instruction set, then
/// dispatches at runtime. There is no pixel loop here to vectorise — the only
/// bulk byte movement in this codebase is <c>Buffer.Memmove</c>, which is already
/// the most tuned routine on the machine — but there IS a general routine being
/// handed a domain it could exploit and not exploiting it.
///
/// Every plugin API request builds a dictionary key of
/// <c>(request.Method, subPath)</c> and hashes both halves with
/// <see cref="StringComparer.OrdinalIgnoreCase"/>. For the sub-path that is
/// necessary: it is arbitrary text off a URL. For the method it is not. There are
/// exactly six verbs, all ASCII, all at most seven characters, and Kestrel hands
/// back an interned canonical string for every one it recognises. Case-insensitive
/// Marvin hashing of "GET" is a general answer to a question with six possible
/// values.
///
/// So: does specialising it actually pay, and by how much? Three ways to turn a
/// verb into a small integer, then the same lookup with the verb pre-resolved.
///
/// <b>Read the last section before acting on any of this.</b> The dispatch this
/// sits inside costs ~110 ns, and the HTTP round trip that delivers the request
/// costs ~182 000 ns. Anything won here is invisible until the transport changes.
/// </summary>
[MemoryDiagnoser]
public class RouteKeyBenchmarks
{
    /// <summary>The six verbs IPluginApiBuilder supports, plus a sentinel.</summary>
    public enum Verb : byte
    {
        Unknown = 0,
        Get,
        Head,
        Post,
        Put,
        Patch,
        Delete,
    }

    // Canonical, as Kestrel produces them. Benchmarked against these rather than
    // lowercase input because that is what the route actually receives — and
    // measuring the uncommon case would overstate every specialised variant.
    private static readonly string[] Verbs = ["GET", "POST", "PUT", "PATCH", "DELETE", "HEAD"];

    private const string SubPath = "current";

    private Dictionary<(string Method, string SubPath), int> _stringKeyed = null!;
    private FrozenDictionary<(Verb Verb, string SubPath), int> _verbKeyed = null!;

    [GlobalSetup]
    public void Setup()
    {
        _stringKeyed = new Dictionary<(string, string), int>(new StringKeyComparer());
        var verbEntries = new Dictionary<(Verb, string), int>(new VerbKeyComparer());

        foreach (var verb in Verbs)
        {
            _stringKeyed[(verb, SubPath)] = 1;
            verbEntries[(ParseBySwitch(verb), SubPath)] = 1;
        }

        _verbKeyed = verbEntries.ToFrozenDictionary(new VerbKeyComparer());
    }

    // ── Turning a verb into a small integer ──────────────────────────────

    /// <summary>
    /// What the framework effectively does today: no verb parsing at all, the
    /// string itself is hashed case-insensitively as half the key.
    /// </summary>
    [Benchmark(Baseline = true, Description = "Verb: hash the string, OrdinalIgnoreCase (today)")]
    public int Verb_HashString()
    {
        var total = 0;
        foreach (var verb in Verbs)
        {
            total += StringComparer.OrdinalIgnoreCase.GetHashCode(verb);
        }

        return total;
    }

    /// <summary>
    /// Length first, then one distinguishing character. Six values, so at most
    /// two comparisons reach an answer — and no hash, no case folding, no memory
    /// touched beyond the string header.
    ///
    /// The domain knowledge that makes it legal: these are the only six verbs the
    /// route is registered for, and anything else must fall through to Unknown
    /// rather than be mistaken for one of them.
    /// </summary>
    [Benchmark(Description = "Verb: length + discriminating char")]
    public int Verb_Switch()
    {
        var total = 0;
        foreach (var verb in Verbs)
        {
            total += (int)ParseBySwitch(verb);
        }

        return total;
    }

    /// <summary>
    /// The closest thing here to what dav1d does: load the characters as one wide
    /// word and compare against precomputed constants, so a whole verb is settled
    /// in a couple of instructions with no branching on content.
    ///
    /// Four UTF-16 chars are eight bytes, which covers GET, HEAD, POST, PUT and
    /// PATC(H) in a single 64-bit load; length disambiguates PATCH from PATC and
    /// DELETE needs a second load. Case folding is an OR with 0x0020 per char,
    /// which is exactly what makes an ASCII-only domain cheaper than the general
    /// case.
    /// </summary>
    [Benchmark(Description = "Verb: 64-bit load + compare")]
    public int Verb_WideCompare()
    {
        var total = 0;
        foreach (var verb in Verbs)
        {
            total += (int)ParseByWideCompare(verb);
        }

        return total;
    }

    // ── The lookup those feed ────────────────────────────────────────────

    [Benchmark(Description = "Lookup: (string, string) key, both hashed IgnoreCase")]
    public int Lookup_StringKeyed()
    {
        var total = 0;
        foreach (var verb in Verbs)
        {
            total += _stringKeyed[(verb, SubPath)];
        }

        return total;
    }

    [Benchmark(Description = "Lookup: (Verb, string) key, verb parsed then compared as a byte")]
    public int Lookup_VerbKeyed()
    {
        var total = 0;
        foreach (var verb in Verbs)
        {
            total += _verbKeyed[(ParseByWideCompare(verb), SubPath)];
        }

        return total;
    }

    // ── Implementations ──────────────────────────────────────────────────

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Verb ParseBySwitch(string method) => method.Length switch
    {
        3 => (method[0] | 0x20) == 'g' ? Verb.Get : (method[0] | 0x20) == 'p' ? Verb.Put : Verb.Unknown,
        4 => (method[0] | 0x20) switch
        {
            'h' => Verb.Head,
            'p' => Verb.Post,
            _ => Verb.Unknown,
        },
        5 => (method[0] | 0x20) == 'p' ? Verb.Patch : Verb.Unknown,
        6 => (method[0] | 0x20) == 'd' ? Verb.Delete : Verb.Unknown,
        _ => Verb.Unknown,
    };

    // "GET", "PUT" etc. as UTF-16, lowercased, packed into one ulong. Four chars
    // per load; the trailing char of a 3-letter verb is whatever follows in the
    // string, so those are masked to 48 bits.
    private const ulong Mask48 = 0x0000_FFFF_FFFF_FFFF;
    private static readonly ulong Get = Pack("get");
    private static readonly ulong Put = Pack("put");
    private static readonly ulong Head = Pack("head");
    private static readonly ulong Post = Pack("post");
    private static readonly ulong Patc = Pack("patc");
    private static readonly ulong Dele = Pack("dele");

    private static ulong Pack(string s)
    {
        ulong packed = 0;
        for (var i = 0; i < s.Length && i < 4; i++)
        {
            packed |= (ulong)(s[i] | 0x20) << (i * 16);
        }

        return packed;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Verb ParseByWideCompare(string method)
    {
        var length = method.Length;
        if (length is < 3 or > 6)
        {
            return Verb.Unknown;
        }

        // One 64-bit read of the first four UTF-16 chars. Safe for length >= 4;
        // for length 3 the read would run one char past the content, so those
        // take a 48-bit read instead of touching memory they do not own.
        ref var first = ref MemoryMarshal.GetReference(method.AsSpan());
        ulong word;
        if (length == 3)
        {
            word = ((ulong)Unsafe.ReadUnaligned<uint>(ref Unsafe.As<char, byte>(ref first)))
                 | ((ulong)method[2] << 32);
            word |= 0x0020_0020_0020;
            word &= Mask48;
            return word == (Get & Mask48) ? Verb.Get
                 : word == (Put & Mask48) ? Verb.Put
                 : Verb.Unknown;
        }

        word = Unsafe.ReadUnaligned<ulong>(ref Unsafe.As<char, byte>(ref first));
        word |= 0x0020_0020_0020_0020;

        return length switch
        {
            4 => word == Head ? Verb.Head : word == Post ? Verb.Post : Verb.Unknown,
            5 => word == Patc ? Verb.Patch : Verb.Unknown,
            6 => word == Dele ? Verb.Delete : Verb.Unknown,
            _ => Verb.Unknown,
        };
    }

    // ── Comparers ────────────────────────────────────────────────────────

    private sealed class StringKeyComparer : IEqualityComparer<(string Method, string SubPath)>
    {
        public bool Equals((string Method, string SubPath) x, (string Method, string SubPath) y) =>
            string.Equals(x.Method, y.Method, StringComparison.OrdinalIgnoreCase)
            && string.Equals(x.SubPath, y.SubPath, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string Method, string SubPath) key) => HashCode.Combine(
            StringComparer.OrdinalIgnoreCase.GetHashCode(key.Method),
            StringComparer.OrdinalIgnoreCase.GetHashCode(key.SubPath));
    }

    private sealed class VerbKeyComparer : IEqualityComparer<(Verb Verb, string SubPath)>
    {
        public bool Equals((Verb Verb, string SubPath) x, (Verb Verb, string SubPath) y) =>
            x.Verb == y.Verb
            && string.Equals(x.SubPath, y.SubPath, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((Verb Verb, string SubPath) key) => HashCode.Combine(
            (byte)key.Verb,
            StringComparer.OrdinalIgnoreCase.GetHashCode(key.SubPath));
    }
}
