using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using NetVue.Core;

namespace NetVue.Engine;

/// <summary>
/// One call from the WebView, whatever carried it — a Kestrel request, a Tauri
/// custom-protocol request, or a test. What <see cref="NetVueEngine.HandleAsync"/>
/// takes, so the engine never sees a transport type.
/// </summary>
public sealed class NetVueRequest
{
    private static readonly IReadOnlyDictionary<string, string> EmptyQuery = FrozenDictionary<string, string>.Empty;

    /// <summary>Uppercase verb: "GET", "POST", …</summary>
    public required string Method { get; init; }

    /// <summary>The URL path, starting with '/', not decoded beyond what the transport did.</summary>
    public required string Path { get; init; }

    public IReadOnlyDictionary<string, string> Query { get; init; } = EmptyQuery;

    /// <summary>
    /// Request headers, case-insensitive. Only what the transport chose to
    /// pass — the Tauri shell passes all of them; the engine itself reads
    /// just Range (static files). Empty by default.
    /// </summary>
    public IReadOnlyDictionary<string, string> Headers { get; init; } = EmptyQuery;

    /// <summary>The body as it arrived. Must stay valid for the request's lifetime (see PluginApiRequest.BodyUtf8).</summary>
    public ReadOnlyMemory<byte> BodyUtf8 { get; init; }

    /// <summary>Deserializes the body, with the same rules as <see cref="PluginApiRequest.ReadJson{T}"/>.</summary>
    public T? ReadJson<[DynamicallyAccessedMembers(
        DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicProperties)] T>() =>
        new PluginApiRequest { BodyUtf8 = BodyUtf8 }.ReadJson<T>();

    /// <summary>
    /// Parses a raw query string ("a=1&amp;b=two", with or without the leading '?').
    /// A key given twice keeps its last value; '+' means space, as in a form post.
    /// </summary>
    public static IReadOnlyDictionary<string, string> ParseQuery(string? query)
    {
        if (string.IsNullOrEmpty(query))
        {
            return EmptyQuery;
        }

        var span = query.AsSpan().TrimStart('?');
        if (span.IsEmpty)
        {
            return EmptyQuery;
        }

        // Ordinal, like NetVue.Host's ToQueryDictionary: a handler sees the same
        // keys whichever transport carried the call.
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var range in span.Split('&'))
        {
            var pair = span[range];
            if (pair.IsEmpty)
            {
                continue;
            }

            var equals = pair.IndexOf('=');
            var key = equals < 0 ? pair : pair[..equals];
            var value = equals < 0 ? [] : pair[(equals + 1)..];
            result[Decode(key)] = Decode(value);
        }

        return result;
    }

    /// <summary>Parses "Name: value" lines into a case-insensitive dictionary.</summary>
    public static IReadOnlyDictionary<string, string> ParseHeaders(string? lines)
    {
        if (string.IsNullOrEmpty(lines))
        {
            return EmptyQuery;
        }

        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var colon = line.IndexOf(':');
            if (colon > 0)
            {
                result[line[..colon].Trim()] = line[(colon + 1)..].Trim();
            }
        }

        return result;
    }

    private static string Decode(ReadOnlySpan<char> component) =>
        Uri.UnescapeDataString(component.ToString().Replace('+', ' '));
}
