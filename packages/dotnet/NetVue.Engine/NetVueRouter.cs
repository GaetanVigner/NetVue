namespace NetVue.Engine;

/// <summary>
/// How an application adds its own endpoints to the engine — the
/// transport-independent counterpart of NetVue.Host's
/// <c>ConfigureApi(WebApplication, …)</c>. Routes declared here answer the
/// same way under Kestrel and under a Tauri custom protocol, which is what an
/// app that wants to run in both should use.
///
/// Exact paths only (case-insensitive); read parameters from
/// <see cref="NetVueRequest.Query"/> or the body.
/// </summary>
public interface INetVueRouteBuilder
{
    /// <summary>The general form: any verb, full control over the response.</summary>
    void Map(string method, string path, Func<NetVueRequest, Task<NetVueResponse>> handler);

    /// <summary>A GET answering JSON; a null result answers 404.</summary>
    void MapGet(string path, Func<NetVueRequest, object?> handler);

    void MapGet(string path, Func<NetVueRequest, Task<object?>> handler);

    /// <summary>A POST answering JSON; a null result answers 404.</summary>
    void MapPost(string path, Func<NetVueRequest, object?> handler);

    void MapPost(string path, Func<NetVueRequest, Task<object?>> handler);
}

/// <summary>Exact (verb, path) routes. Built once at startup, read concurrently after.</summary>
internal sealed class NetVueRouter : INetVueRouteBuilder
{
    private readonly Dictionary<(string Method, string Path), Func<NetVueRequest, Task<NetVueResponse>>> _routes =
        new(new RouteKeyComparer());

    public void Map(string method, string path, Func<NetVueRequest, Task<NetVueResponse>> handler) =>
        _routes[(method.ToUpperInvariant(), Normalize(path))] = handler;

    public void MapGet(string path, Func<NetVueRequest, object?> handler) =>
        Map("GET", path, request => Task.FromResult(JsonOrNotFound(handler(request))));

    public void MapGet(string path, Func<NetVueRequest, Task<object?>> handler) =>
        Map("GET", path, async request => JsonOrNotFound(await handler(request).ConfigureAwait(false)));

    public void MapPost(string path, Func<NetVueRequest, object?> handler) =>
        Map("POST", path, request => Task.FromResult(JsonOrNotFound(handler(request))));

    public void MapPost(string path, Func<NetVueRequest, Task<object?>> handler) =>
        Map("POST", path, async request => JsonOrNotFound(await handler(request).ConfigureAwait(false)));

    public bool TryGet(NetVueRequest request, out Func<NetVueRequest, Task<NetVueResponse>> handler) =>
        _routes.TryGetValue((request.Method, Normalize(request.Path)), out handler!);

    private static NetVueResponse JsonOrNotFound(object? result) =>
        result is null ? NetVueResponse.NotFound() : NetVueResponse.Json(result);

    private static string Normalize(string path) =>
        path.Length > 1 && path.EndsWith('/') ? path.TrimEnd('/') : path;

    private sealed class RouteKeyComparer : IEqualityComparer<(string Method, string Path)>
    {
        public bool Equals((string Method, string Path) x, (string Method, string Path) y) =>
            string.Equals(x.Method, y.Method, StringComparison.OrdinalIgnoreCase)
            && string.Equals(x.Path, y.Path, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string Method, string Path) key) => HashCode.Combine(
            StringComparer.OrdinalIgnoreCase.GetHashCode(key.Method),
            StringComparer.OrdinalIgnoreCase.GetHashCode(key.Path));
    }
}
