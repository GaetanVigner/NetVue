using System.Text;

namespace NetVue.Engine;

/// <summary>An RFC 9457 problem body, the shape ASP.NET Core's <c>Results.Problem</c> wrote before.</summary>
public sealed record ProblemDetails(string Type, string Title, int Status, string Detail);

/// <summary>What the engine answers: a status, a content type, a body and any extra headers.</summary>
public sealed class NetVueResponse
{
    public int StatusCode { get; init; } = 200;

    public string ContentType { get; init; } = "application/json; charset=utf-8";

    public ReadOnlyMemory<byte> Body { get; init; }

    public IReadOnlyDictionary<string, string>? Headers { get; init; }

    /// <summary>
    /// <paramref name="value"/> as JSON, camelCase — see <see cref="EngineJson"/>
    /// for how each kind of value is written.
    /// </summary>
    public static NetVueResponse Json(object? value, int statusCode = 200) =>
        new() { StatusCode = statusCode, Body = EngineJson.Serialize(value) };

    public static NetVueResponse Text(string text, string contentType = "text/plain; charset=utf-8", int statusCode = 200) =>
        new() { StatusCode = statusCode, ContentType = contentType, Body = Encoding.UTF8.GetBytes(text) };

    public static NetVueResponse Status(int statusCode) =>
        new() { StatusCode = statusCode, ContentType = "text/plain; charset=utf-8" };

    public static NetVueResponse NotFound() => Status(404);

    public static NetVueResponse Accepted() => Status(202);

    public static NetVueResponse Problem(string detail, int statusCode) => new()
    {
        StatusCode = statusCode,
        ContentType = "application/problem+json",
        Body = EngineJson.Serialize(new ProblemDetails(
            $"https://tools.ietf.org/html/rfc9110#section-15.{(statusCode >= 500 ? 6 : 5)}.{statusCode % 100 + 1}",
            ReasonPhrase(statusCode), statusCode, detail)),
    };

    private static string ReasonPhrase(int statusCode) => statusCode switch
    {
        400 => "Bad Request",
        404 => "Not Found",
        409 => "Conflict",
        500 => "An error occurred while processing your request.",
        501 => "Not Implemented",
        _ => "Error",
    };
}
