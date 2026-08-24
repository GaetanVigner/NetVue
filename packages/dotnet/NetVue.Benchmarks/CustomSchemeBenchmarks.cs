using System.Buffers;
using System.Runtime.InteropServices;
using BenchmarkDotNet.Attributes;

namespace NetVue.Benchmarks;

/// <summary>
/// Photino's custom-scheme handler — the alternative to running Kestrel just
/// to serve an app's own assets to its own WebView, and therefore directly
/// relevant to whether NetVue can drop the HTTP server (see
/// TransportBenchmarks for what that server costs per call).
///
/// It is also the one Photino path a WebView hits at asset frequency: every
/// script, stylesheet, font and image of the shell, plus every plugin bundle.
/// <c>PhotinoWindow.OnCustomScheme</c> (PhotinoNetDelegates.cs) does, per
/// request:
///
/// <code>
/// var scheme = url.Substring(0, colonPos).ToLower();   // two string allocations
/// if (!CustomSchemes.ContainsKey(scheme)) ...           // hash + probe
/// ... = CustomSchemes[scheme].Invoke(...)               // hash + probe again
/// </code>
///
/// then copies the response twice: <c>responseStream.CopyTo(ms)</c> into a
/// growing MemoryStream, then <c>Marshal.Copy</c> out of
/// <c>ms.GetBuffer()</c> into a <c>Marshal.AllocHGlobal</c> block.
///
/// .NET 9 added <c>Dictionary</c> alternate-key lookup
/// (<c>GetAlternateLookup&lt;ReadOnlySpan&lt;char&gt;&gt;()</c>), which turns
/// the whole scheme-extraction step into a slice of the string the caller
/// already has, with no allocation and one probe. And a stream whose length is
/// known needs one copy, not two. Every row below ends with the same bytes at
/// the same unmanaged address shape the native side reads.
/// </summary>
[MemoryDiagnoser]
public class CustomSchemeBenchmarks
{
    private readonly Dictionary<string, Func<string, int>> _schemes =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["app"] = static url => url.Length,
            ["asset"] = static url => url.Length,
            ["plugin"] = static url => url.Length,
        };

    private Dictionary<string, Func<string, int>>.AlternateLookup<ReadOnlySpan<char>> _lookup;

    private const string Url = "app://localhost/plugins/Calculator/index.js";

    // Representative asset sizes: a small plugin entry chunk and a shell
    // vendor bundle. Copy cost is per byte, so both matter.
    [Params(4096, 262144)]
    public int AssetBytes { get; set; }

    private byte[] _asset = null!;

    [GlobalSetup]
    public void Setup()
    {
        _lookup = _schemes.GetAlternateLookup<ReadOnlySpan<char>>();
        _asset = new byte[AssetBytes];
        Random.Shared.NextBytes(_asset);
    }

    // ── Scheme extraction ────────────────────────────────────────────────

    [Benchmark(Baseline = true, Description = "Scheme: Substring + ToLower + double probe (today)")]
    public int SchemeLookup_Today()
    {
        var colonPos = Url.IndexOf(':');
        var scheme = Url.Substring(0, colonPos).ToLower();

        if (!_schemes.ContainsKey(scheme))
        {
            throw new InvalidOperationException();
        }

        return _schemes[scheme].Invoke(Url);
    }

    [Benchmark(Description = "Scheme: span slice + alternate lookup, one probe")]
    public int SchemeLookup_SpanAlternateLookup()
    {
        var url = Url.AsSpan();
        var colonPos = url.IndexOf(':');

        // No Substring, no ToLower — the comparer already does the
        // case-insensitive part, ordinally, and the span is a view over the
        // string the caller already had.
        return _lookup.TryGetValue(url[..colonPos], out var handler)
            ? handler.Invoke(Url)
            : throw new InvalidOperationException();
    }

    // ── Response body copy ───────────────────────────────────────────────

    // MemoryStream growth, then GetBuffer, then a second copy into HGlobal.
    // Note that Photino never frees this block: the
    // `_hGlobalToFree.Add(buffer)` line that would have is commented out in
    // OnCustomScheme, so every asset request leaks its own body. Freed here so
    // the benchmark measures copying rather than exhausting the machine.
    [Benchmark(Description = "Body: MemoryStream + Marshal.Copy (today)")]
    public nint BodyCopy_Today()
    {
        using var responseStream = new MemoryStream(_asset, writable: false);
        using var ms = new MemoryStream();
        responseStream.CopyTo(ms);

        var numBytes = (int)ms.Position;
        var buffer = Marshal.AllocHGlobal(numBytes);
        Marshal.Copy(ms.GetBuffer(), 0, buffer, numBytes);

        Marshal.FreeHGlobal(buffer);
        return buffer;
    }

    // One allocation, one copy, straight into the unmanaged block the native
    // side reads. ReadExactly over a Span<byte> pointing at unmanaged memory
    // means the bytes are never staged on the GC heap at all.
    [Benchmark(Description = "Body: single copy into NativeMemory")]
    public unsafe nint BodyCopy_SingleCopy()
    {
        using var responseStream = new MemoryStream(_asset, writable: false);

        var numBytes = (int)responseStream.Length;
        var buffer = NativeMemory.Alloc((nuint)numBytes);
        responseStream.ReadExactly(new Span<byte>(buffer, numBytes));

        NativeMemory.Free(buffer);
        return (nint)buffer;
    }

    // The general case, where the stream's length is not known up front. The
    // first version of this row used a fresh ArrayBufferWriter per call and
    // measured WORSE than the code it was meant to improve (1.1 us / 24 KB at
    // 4 KB of payload, 212 us / 1 MB at 256 KB) — it allocated a new growing
    // array every request and never pooled anything, so it was a bad
    // implementation being measured honestly, not a bad idea. Renting from
    // ArrayPool and doubling is what actually avoids both the per-request
    // allocation and the LOH.
    [Benchmark(Description = "Body: pooled staging, length unknown")]
    public unsafe nint BodyCopy_PooledStaging()
    {
        using var responseStream = new MemoryStream(_asset, writable: false);

        var rented = ArrayPool<byte>.Shared.Rent(8192);
        var written = 0;
        try
        {
            while (true)
            {
                if (written == rented.Length)
                {
                    var bigger = ArrayPool<byte>.Shared.Rent(rented.Length * 2);
                    rented.AsSpan(0, written).CopyTo(bigger);
                    ArrayPool<byte>.Shared.Return(rented);
                    rented = bigger;
                }

                var read = responseStream.Read(rented.AsSpan(written));
                if (read == 0)
                {
                    break;
                }

                written += read;
            }

            var buffer = NativeMemory.Alloc((nuint)written);
            rented.AsSpan(0, written).CopyTo(new Span<byte>(buffer, written));

            NativeMemory.Free(buffer);
            return (nint)buffer;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }
}
