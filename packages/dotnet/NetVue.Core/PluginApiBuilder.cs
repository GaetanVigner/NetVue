using System.Reflection;

namespace NetVue.Core;

/// <summary>
/// Lets a plugin register one handler per endpoint instead of a single
/// HandleApiRequestAsync override with a manual if/switch on subPath — call
/// api.MapGet/MapPost once per endpoint from IAppModule.MapApi, the same way
/// a NetVue.Host app itself wires up its own routes.
///
/// GET handlers take just the query string, since that's all a GET has;
/// POST handlers take the whole <see cref="PluginApiRequest"/> so they can
/// read the body. Verb and sub-path together identify a handler, so the same
/// sub-path can have both (a REST-shaped "GET /x, POST /x" pair).
/// </summary>
public interface IPluginApiBuilder
{
    void MapGet(string subPath, Func<IReadOnlyDictionary<string, string>, object?> handler);

    void MapGet(string subPath, Func<IReadOnlyDictionary<string, string>, Task<object?>> handler);

    /// <summary>
    /// Read the posted body with <c>request.ReadJson&lt;T&gt;()</c>. Returning
    /// null makes the host respond 404, same as for GET — return an empty
    /// object (e.g. <c>new { ok = true }</c>) for a "succeeded, nothing to
    /// say" result.
    /// </summary>
    void MapPost(string subPath, Func<PluginApiRequest, object?> handler);

    void MapPost(string subPath, Func<PluginApiRequest, Task<object?>> handler);
}

internal sealed class PluginApiBuilder : IPluginApiBuilder
{
    // Keyed by verb + sub-path so "GET /current" and "POST /current" can
    // coexist. Case-insensitive on the sub-path: it comes off a URL, and a
    // 404 over capitalisation is never the behaviour anyone wants.
    private readonly Dictionary<(string Method, string SubPath), Func<PluginApiRequest, Task<object?>>> _handlers = new(
        new HandlerKeyComparer());

    public void MapGet(string subPath, Func<IReadOnlyDictionary<string, string>, object?> handler) =>
        _handlers[("GET", subPath)] = request => Task.FromResult(handler(request.Query));

    public void MapGet(string subPath, Func<IReadOnlyDictionary<string, string>, Task<object?>> handler) =>
        _handlers[("GET", subPath)] = request => handler(request.Query);

    public void MapPost(string subPath, Func<PluginApiRequest, object?> handler) =>
        _handlers[("POST", subPath)] = request => Task.FromResult(handler(request));

    public void MapPost(string subPath, Func<PluginApiRequest, Task<object?>> handler) =>
        _handlers[("POST", subPath)] = handler;

    /// <summary>
    /// Scans <paramref name="instance"/> for public instance methods marked
    /// [PluginApi] and maps each one — the reflection-based counterpart to
    /// calling MapGet/MapPost by hand. Re-scanned on every request (same as
    /// MapApi being re-invoked every request): negligible overhead for a
    /// desktop app's occasional API calls, not worth adding a cache for.
    ///
    /// Accepts either parameter shape, so an attributed POST handler can read
    /// the body: a method taking IReadOnlyDictionary&lt;string, string&gt;
    /// gets the query, one taking PluginApiRequest gets everything.
    /// </summary>
    public void MapAttributed(object instance)
    {
        foreach (var method in instance.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance))
        {
            var attribute = method.GetCustomAttribute<PluginApiAttribute>();
            if (attribute is null)
            {
                continue;
            }

            var parameters = method.GetParameters();
            var takesRequest = parameters.Length == 1 && parameters[0].ParameterType == typeof(PluginApiRequest);
            var takesQuery = parameters.Length == 1 && parameters[0].ParameterType == typeof(IReadOnlyDictionary<string, string>);

            if (!takesRequest && !takesQuery)
            {
                throw new InvalidOperationException(
                    $"'{instance.GetType().Name}.{method.Name}' has [PluginApi] but its signature doesn't match " +
                    "object? MethodName(IReadOnlyDictionary<string, string> query) or " +
                    "object? MethodName(PluginApiRequest request) (Task<object?> returns work too).");
            }

            var isAsync = typeof(Task).IsAssignableFrom(method.ReturnType);
            var target = instance;
            var captured = method;

            _handlers[(attribute.Method, attribute.SubPath)] = request =>
            {
                object?[] arguments = takesRequest ? [request] : [request.Query];
                return isAsync
                    ? (Task<object?>)captured.Invoke(target, arguments)!
                    : Task.FromResult(captured.Invoke(target, arguments));
            };
        }
    }

    public Task<object?> DispatchAsync(PluginApiRequest request) =>
        _handlers.TryGetValue((request.Method, request.SubPath), out var handler)
            ? handler(request)
            : Task.FromResult<object?>(null);

    private sealed class HandlerKeyComparer : IEqualityComparer<(string Method, string SubPath)>
    {
        public bool Equals((string Method, string SubPath) x, (string Method, string SubPath) y) =>
            string.Equals(x.Method, y.Method, StringComparison.OrdinalIgnoreCase)
            && string.Equals(x.SubPath, y.SubPath, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string Method, string SubPath) key) => HashCode.Combine(
            StringComparer.OrdinalIgnoreCase.GetHashCode(key.Method),
            StringComparer.OrdinalIgnoreCase.GetHashCode(key.SubPath));
    }
}
