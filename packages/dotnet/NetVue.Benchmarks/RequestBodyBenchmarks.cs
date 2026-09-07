using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using System.Text.Json;
using BenchmarkDotNet.Attributes;
using NetVue.Core;

namespace NetVue.Benchmarks;

/// <summary>
/// The body-carrying half of NetVue.Host's plugin route, which today reads a
/// request in the most allocating way available.
///
/// <c>NetVueHost.DispatchToPluginAsync</c> does
/// <c>using var reader = new StreamReader(request.Body); body = await
/// reader.ReadToEndAsync();</c> and stores the result in
/// <see cref="PluginApiRequest.Body"/> as a <c>string</c>. Then
/// <see cref="PluginApiRequest.ReadJson{T}"/> calls
/// <c>JsonSerializer.Deserialize&lt;T&gt;(string)</c>, which transcodes that
/// string straight back to UTF-8 because UTF-8 is the only thing its reader
/// consumes.
///
/// So a POST body makes this trip: UTF-8 bytes on the socket, into a
/// StreamReader char buffer, into a UTF-16 string, back to UTF-8 inside
/// System.Text.Json. Three representations of the same bytes, two of which no
/// plugin ever looks at, on every write request.
///
/// Kestrel already exposes the body as a <see cref="PipeReader"/> over pooled
/// buffers, and System.Text.Json deserializes from
/// <see cref="ReadOnlySequence{T}"/> and <c>ReadOnlySpan&lt;byte&gt;</c>
/// directly. All the rows below produce the same object from the same bytes;
/// the difference is how many times those bytes get copied and re-encoded on
/// the way.
/// </summary>
[MemoryDiagnoser]
public class RequestBodyBenchmarks
{
    public sealed record SumRequest(List<double> Operands);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    // A body big enough to be representative of a real POST (an order, a
    // basket, a settings save) rather than the 15-byte literal the existing
    // dispatch benchmarks use — transcoding cost is per byte, so a toy
    // payload would understate it.
    private byte[] _bodyBytes = null!;

    [Params(64, 2048)]
    public int OperandCount { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        var operands = Enumerable.Range(0, OperandCount).Select(i => i * 1.5).ToList();
        _bodyBytes = JsonSerializer.SerializeToUtf8Bytes(new SumRequest(operands), JsonOptions);
    }

    // Rewindable stand-in for Kestrel's request body: same bytes, same reads,
    // no socket. Kestrel's own stream is a PipeReader-backed wrapper, so
    // per-read overhead is comparable; what these rows isolate is the
    // encode/decode work, which is identical either way.
    private MemoryStream FreshBody() => new(_bodyBytes, writable: false);

    // ── What NetVue.Host does today ──────────────────────────────────────

    [Benchmark(Baseline = true, Description = "StreamReader to string to Deserialize(string)")]
    public async Task<SumRequest?> ViaStringBody()
    {
        using var stream = FreshBody();
        using var reader = new StreamReader(stream);
        var body = await reader.ReadToEndAsync();

        // PluginApiRequest.ReadJson<T>'s exact shape, including its guard.
        return string.IsNullOrWhiteSpace(body)
            ? null
            : JsonSerializer.Deserialize<SumRequest>(body, JsonOptions);
    }

    // ── Straight from the bytes ──────────────────────────────────────────

    // One pooled rent, one read, no string, no transcode.
    [Benchmark(Description = "Pooled byte[] to Deserialize(ReadOnlySpan<byte>)")]
    public async Task<SumRequest?> ViaPooledUtf8Buffer()
    {
        using var stream = FreshBody();

        var buffer = ArrayPool<byte>.Shared.Rent((int)stream.Length);
        try
        {
            var read = 0;
            while (read < stream.Length)
            {
                var n = await stream.ReadAsync(buffer.AsMemory(read));
                if (n == 0)
                {
                    break;
                }

                read += n;
            }

            return read == 0
                ? null
                : JsonSerializer.Deserialize<SumRequest>(buffer.AsSpan(0, read), JsonOptions);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    // What a route handler taking Kestrel's PipeReader would do: no copy of
    // the body at all — System.Text.Json reads the pipe's own segments.
    [Benchmark(Description = "PipeReader to Deserialize(ReadOnlySequence<byte>)")]
    public async Task<SumRequest?> ViaPipeReader()
    {
        using var stream = FreshBody();
        var pipe = PipeReader.Create(stream);

        while (true)
        {
            var result = await pipe.ReadAsync();
            if (result.IsCompleted)
            {
                var sequence = result.Buffer;
                if (sequence.IsEmpty)
                {
                    return null;
                }

                var jsonReader = new Utf8JsonReader(sequence);
                var value = JsonSerializer.Deserialize<SumRequest>(ref jsonReader, JsonOptions);
                pipe.AdvanceTo(sequence.End);
                return value;
            }

            pipe.AdvanceTo(result.Buffer.Start, result.Buffer.End);
        }
    }

    // Isolates the transcode alone, with no stream involved: the pure cost
    // ReadJson<T> pays today for having been handed a string instead of the
    // bytes the socket delivered.
    [Benchmark(Description = "Transcode: GetString then Deserialize(string)")]
    public int TranscodeOnly_String()
    {
        var body = Encoding.UTF8.GetString(_bodyBytes);
        return JsonSerializer.Deserialize<SumRequest>(body, JsonOptions)!.Operands.Count;
    }

    [Benchmark(Description = "Transcode-free: Deserialize(span) on the same bytes")]
    public int TranscodeOnly_Span() =>
        JsonSerializer.Deserialize<SumRequest>(_bodyBytes.AsSpan(), JsonOptions)!.Operands.Count;
}
