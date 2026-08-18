using System.Text.Json;

namespace NetVue.Core;

/// <summary>
/// Everything a plugin endpoint handler gets about the incoming call. Exists
/// because <c>MapPost</c> needs a request body, and threading a second
/// parameter through every handler signature would have made the GET case
/// noisier for no gain — one request object covers both verbs.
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

    /// <summary>"GET" or "POST" — uppercase, as the host normalises it.</summary>
    public string Method { get; init; } = "GET";

    /// <summary>The part after /api/{plugin}/ — what handlers are keyed by.</summary>
    public string SubPath { get; init; } = "";

    public IReadOnlyDictionary<string, string> Query { get; init; } = new Dictionary<string, string>();

    /// <summary>Raw request body; empty for GET. Use <see cref="ReadJson{T}"/> rather than parsing this by hand.</summary>
    public string Body { get; init; } = "";

    /// <summary>
    /// Deserialises <see cref="Body"/>. Returns <c>default</c> for an empty
    /// body or malformed JSON rather than throwing — a handler that needs to
    /// distinguish "absent" from "invalid" should check
    /// <see cref="Body"/> itself, but the common case is a null check.
    /// </summary>
    public T? ReadJson<T>()
    {
        if (string.IsNullOrWhiteSpace(Body))
        {
            return default;
        }

        try
        {
            return JsonSerializer.Deserialize<T>(Body, JsonOptions);
        }
        catch (JsonException)
        {
            return default;
        }
    }

    /// <summary>Convenience for the query-only case, so tests and simple handlers don't build a whole request.</summary>
    public static PluginApiRequest Get(string subPath, IReadOnlyDictionary<string, string>? query = null) =>
        new() { Method = "GET", SubPath = subPath, Query = query ?? new Dictionary<string, string>() };

    public static PluginApiRequest Post(string subPath, string body, IReadOnlyDictionary<string, string>? query = null) =>
        new() { Method = "POST", SubPath = subPath, Body = body, Query = query ?? new Dictionary<string, string>() };
}
