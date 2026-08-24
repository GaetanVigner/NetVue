using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using BenchmarkDotNet.Attributes;

namespace NetVue.Benchmarks;

/// <summary>
/// What a message costs to cross the native boundary, in both directions —
/// the numbers that decide whether TransportBenchmarks' in-process floor is
/// actually reachable through Photino's IPC, or whether marshalling would
/// eat the win.
///
/// Photino declares the inbound callback as
/// <c>delegate void CppWebMessageReceivedDelegate(string message)</c> with
/// <c>CharSet = CharSet.Auto</c> (PhotinoNativeDelegates.cs:16). A `string`
/// parameter on a reverse-P/Invoke delegate means the runtime builds a
/// managed string for every message before any C# code sees it. Outbound,
/// <c>Photino_SendWebMessage</c> takes a `string` too, which the generated
/// LibraryImport stub then transcodes back to UTF-8.
///
/// So a JSON payload today makes this trip: UTF-8 on the JS side → UTF-16
/// string (runtime marshaller) → parsed by System.Text.Json, which
/// internally transcodes UTF-16 back to UTF-8 to run its own UTF-8 reader.
/// Two transcodes and one string allocation that nothing ever reads as text.
///
/// The alternative is a callback declared as `(byte* utf8, int length)` — or
/// `nint` — feeding <c>JsonSerializer.Deserialize&lt;T&gt;(ReadOnlySpan&lt;byte&gt;)</c>
/// directly. Same bytes the WebView already had, no string, no transcode.
/// Both rows below deserialize the same payload to the same type, so the
/// difference is exactly the marshalling strategy.
/// </summary>
public sealed record OrderLine(string Sku, int Qty);

public sealed record OrderMessage(string Type, string Id, OrderLine[] Lines, decimal Total);

/// <summary>
/// Source-generated metadata for the IPC payload — declared at namespace
/// scope because the JSON source generator only emits into a containing type
/// that is itself partial, and a benchmark class is not.
/// </summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(OrderMessage))]
internal sealed partial class MessageContext : JsonSerializerContext;

[MemoryDiagnoser]
public unsafe class WebMessageMarshallingBenchmarks
{
    private static readonly JsonSerializerOptions Reflection = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private const string Payload =
        """{"type":"order.updated","id":"3f7c1a90","lines":[{"sku":"CB-01","qty":2},{"sku":"FR-04","qty":1}],"total":18.4}""";

    // A pointer to UTF-8 bytes is exactly what the native side hands over —
    // allocated unmanaged so nothing about this measurement depends on the
    // GC heap the way a pinned managed array would.
    private byte* _nativeUtf8;
    private int _nativeUtf8Length;

    private OrderMessage _outbound = null!;

    [GlobalSetup]
    public void Setup()
    {
        var bytes = Encoding.UTF8.GetBytes(Payload);
        _nativeUtf8Length = bytes.Length;
        _nativeUtf8 = (byte*)NativeMemory.Alloc((nuint)bytes.Length);
        bytes.CopyTo(new Span<byte>(_nativeUtf8, bytes.Length));

        _outbound = JsonSerializer.Deserialize<OrderMessage>(Payload, Reflection)!;
    }

    [GlobalCleanup]
    public void Cleanup() => NativeMemory.Free(_nativeUtf8);

    // ── Inbound: JS → C# ─────────────────────────────────────────────────

    // What happens today: the runtime marshaller materializes a string (this
    // stands in for that with PtrToStringUTF8 — the same work the stub does),
    // then System.Text.Json transcodes it straight back to UTF-8 to parse it.
    [Benchmark(Baseline = true, Description = "Inbound: marshal to string, then parse (today)")]
    public OrderMessage? Inbound_ViaString()
    {
        var message = Marshal.PtrToStringUTF8((nint)_nativeUtf8, _nativeUtf8Length);
        return JsonSerializer.Deserialize<OrderMessage>(message, Reflection);
    }

    // The bytes the WebView already had, parsed where they are.
    [Benchmark(Description = "Inbound: parse the UTF-8 span in place")]
    public OrderMessage? Inbound_ViaUtf8Span() =>
        JsonSerializer.Deserialize<OrderMessage>(
            new ReadOnlySpan<byte>(_nativeUtf8, _nativeUtf8Length), Reflection);

    // Same span, plus source-generated metadata instead of the reflection
    // type model — the two optimizations are independent, so this row shows
    // what they are worth together.
    [Benchmark(Description = "Inbound: UTF-8 span + source-gen")]
    public OrderMessage? Inbound_ViaUtf8Span_SourceGen() =>
        JsonSerializer.Deserialize(
            new ReadOnlySpan<byte>(_nativeUtf8, _nativeUtf8Length), MessageContext.Default.OrderMessage);

    // ── Outbound: C# → JS ────────────────────────────────────────────────

    // Today: serialize to a UTF-16 string (System.Text.Json writes UTF-8 and
    // transcodes UP to give you the string), hand it to SendWebMessage, whose
    // stub transcodes it back DOWN to UTF-8. Both transcodes are pure waste.
    // The final GetByteCount/GetBytes pair stands in for that second one.
    [Benchmark(Description = "Outbound: serialize to string, re-encode (today)")]
    public int Outbound_ViaString()
    {
        var json = JsonSerializer.Serialize(_outbound, Reflection);
        var count = Encoding.UTF8.GetByteCount(json);
        Span<byte> buffer = count <= 256 ? stackalloc byte[256] : new byte[count];
        return Encoding.UTF8.GetBytes(json, buffer);
    }

    // Straight to the bytes the native side wants.
    [Benchmark(Description = "Outbound: SerializeToUtf8Bytes")]
    public int Outbound_ViaUtf8Bytes() =>
        JsonSerializer.SerializeToUtf8Bytes(_outbound, Reflection).Length;

    // Same, into a pooled writer instead of a fresh array per message — what
    // a real SendWebMessage(ReadOnlySpan<byte>) overload would be fed from.
    private readonly System.Buffers.ArrayBufferWriter<byte> _writer = new(512);

    [Benchmark(Description = "Outbound: pooled Utf8JsonWriter + source-gen")]
    public int Outbound_ViaPooledWriter()
    {
        _writer.ResetWrittenCount();
        using var writer = new Utf8JsonWriter(_writer);
        JsonSerializer.Serialize(writer, _outbound, MessageContext.Default.OrderMessage);
        writer.Flush();
        return _writer.WrittenCount;
    }
}
