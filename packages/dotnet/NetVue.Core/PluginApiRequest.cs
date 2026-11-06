using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace NetVue.Core;

/// <summary>
/// Everything a plugin endpoint handler gets about the incoming call. Exists
/// because a body-carrying verb needs a request body, and threading a second
/// parameter through every handler signature would have made the
/// no-body verbs noisier for no gain — one request object covers all of them.
/// </summary>
public sealed class PluginApiRequest
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        // The Vue shell posts camelCase; a plugin's C# record is PascalCase.
        // Case-insensitive matching means neither side has to annotate.
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>"GET", "HEAD", "POST", "PUT", "PATCH" or "DELETE" — uppercase, as the host normalises it.</summary>
    public string Method { get; init; } = "GET";

    /// <summary>The part after /api/{plugin}/ — what handlers are keyed by.</summary>
    public string SubPath { get; init; } = "";

    public IReadOnlyDictionary<string, string> Query { get; init; } = new Dictionary<string, string>();

    // Exactly one of these two is supplied by whoever built the request; the
    // other is derived on first read. The host supplies bytes (that is what
    // arrived on the socket); tests and the static factories below supply a
    // string (that is what is readable in a test). Neither conversion happens
    // unless something actually asks for the representation it did not get.
    private readonly ReadOnlyMemory<byte> _bodyUtf8;
    private readonly string? _bodyText;
    private string? _bodyTextFromUtf8;

    /// <summary>
    /// Raw request body as text; empty for GET/HEAD. Use <see cref="ReadJson{T}"/>
    /// rather than parsing this by hand — on the host's path the body arrives as
    /// UTF-8 bytes, and reading this property is what forces the transcode to
    /// UTF-16 that <see cref="ReadJson{T}"/> otherwise avoids entirely.
    /// </summary>
    public string Body
    {
        get => _bodyText ?? (_bodyTextFromUtf8 ??= Encoding.UTF8.GetString(_bodyUtf8.Span));
        init => _bodyText = value;
    }

    /// <summary>
    /// The body as the bytes that actually arrived, when the caller had them.
    ///
    /// **Why this exists.** NetVue.Host used to read the request body with a
    /// <c>StreamReader</c> into a <c>string</c>, and <see cref="ReadJson{T}"/>
    /// then handed that string to System.Text.Json — which transcodes it
    /// straight back to UTF-8, because UTF-8 is the only thing its reader
    /// consumes. Three representations of the same bytes per write request, two
    /// of which no plugin ever looks at. Set this instead and the bytes are
    /// parsed where they are (see NetVue.Benchmarks' RequestBodyBenchmarks:
    /// 6.30 KB allocated per small request becomes 1.84 KB; the CPU saving is
    /// modest, the GC saving is not).
    ///
    /// Must be a buffer the request may keep for its whole lifetime — do not
    /// hand it a pooled array you return before the handler completes.
    /// </summary>
    public ReadOnlyMemory<byte> BodyUtf8
    {
        get => _bodyText is null ? _bodyUtf8 : Encoding.UTF8.GetBytes(_bodyText);
        init => _bodyUtf8 = value;
    }

    /// <summary>Whether there is a body at all, without materializing either representation.</summary>
    private bool HasBody => _bodyText is not null ? _bodyText.Length > 0 : !_bodyUtf8.IsEmpty;

    /// <summary>
    /// Deserialises the body. Returns <c>default</c> for an empty
    /// body or malformed JSON rather than throwing — a handler that needs to
    /// distinguish "absent" from "invalid" should check
    /// <see cref="Body"/> itself, but the common case is a null check.
    ///
    /// Parses the UTF-8 bytes directly when the caller supplied them, which is
    /// the host's path; falls back to the string overload for a request built
    /// from text (tests, the factories below).
    /// </summary>
    public T? ReadJson<[DynamicallyAccessedMembers(NetVueJson.Members)] T>()
    {
        if (!HasBody)
        {
            return default;
        }

        // NativeAOT: System.Text.Json's reflection serializer cannot build
        // the generic converters a plugin's private record needs (see
        // NetVueJson's doc comment for the measured failure). Same contract
        // either way — case-insensitive names, default on malformed input.
        if (!RuntimeFeature.IsDynamicCodeSupported)
        {
            try
            {
                return _bodyText is null
                    ? NetVueJson.Deserialize<T>(_bodyUtf8.Span)
                    : string.IsNullOrWhiteSpace(_bodyText) ? default : NetVueJson.Deserialize<T>(_bodyText);
            }
            catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException
                or OverflowException or ArgumentException or InvalidCastException)
            {
                return default;
            }
        }

        return DeserializeWithSystemTextJson<T>();
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026",
        Justification = "JIT path only; under NativeAOT ReadJson takes NetVueJson instead.")]
    [UnconditionalSuppressMessage("AOT", "IL3050",
        Justification = "JIT path only; under NativeAOT ReadJson takes NetVueJson instead.")]
    private T? DeserializeWithSystemTextJson<T>()
    {
        try
        {
            return _bodyText is null
                ? JsonSerializer.Deserialize<T>(_bodyUtf8.Span, JsonOptions)
                : string.IsNullOrWhiteSpace(_bodyText)
                    ? default
                    : JsonSerializer.Deserialize<T>(_bodyText, JsonOptions);
        }
        catch (JsonException)
        {
            return default;
        }
    }

    /// <summary>Convenience for the query-only case, so tests and simple handlers don't build a whole request.</summary>
    public static PluginApiRequest Get(string subPath, IReadOnlyDictionary<string, string>? query = null) =>
        new() { Method = "GET", SubPath = subPath, Query = query ?? new Dictionary<string, string>() };

    /// <summary>Same shape as <see cref="Get"/> — HEAD never carries a body.</summary>
    public static PluginApiRequest Head(string subPath, IReadOnlyDictionary<string, string>? query = null) =>
        new() { Method = "HEAD", SubPath = subPath, Query = query ?? new Dictionary<string, string>() };

    public static PluginApiRequest Post(string subPath, string body, IReadOnlyDictionary<string, string>? query = null) =>
        new() { Method = "POST", SubPath = subPath, Body = body, Query = query ?? new Dictionary<string, string>() };

    public static PluginApiRequest Put(string subPath, string body, IReadOnlyDictionary<string, string>? query = null) =>
        new() { Method = "PUT", SubPath = subPath, Body = body, Query = query ?? new Dictionary<string, string>() };

    public static PluginApiRequest Patch(string subPath, string body, IReadOnlyDictionary<string, string>? query = null) =>
        new() { Method = "PATCH", SubPath = subPath, Body = body, Query = query ?? new Dictionary<string, string>() };

    /// <summary>
    /// <paramref name="body"/> defaults to empty — DELETE isn't required to
    /// carry one — but can be set for a client that sends filter criteria.
    /// </summary>
    public static PluginApiRequest Delete(string subPath, string body = "", IReadOnlyDictionary<string, string>? query = null) =>
        new() { Method = "DELETE", SubPath = subPath, Body = body, Query = query ?? new Dictionary<string, string>() };
}
