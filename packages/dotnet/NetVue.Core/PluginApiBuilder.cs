using System.Collections.Concurrent;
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
    /// calling MapGet/MapPost by hand. Called on every request (same as
    /// MapApi being re-invoked every request, see
    /// IAppModule.HandleApiRequestAsync), but the reflection scan itself
    /// (GetMethods + GetCustomAttribute per method, the signature check) only
    /// depends on <paramref name="instance"/>'s Type, never on the instance —
    /// so it runs once per Type via <see cref="AttributedSpecCache"/>, not
    /// once per request. What still runs per call is cheap: binding one
    /// cached delegate to <paramref name="instance"/> per attributed method
    /// (see <see cref="AttributedHandlerSpec.FastInvoker"/>) — no
    /// MethodInfo.Invoke, no args-array allocation, on the path a web-hosted
    /// deployment of this same plugin contract would call under real load.
    ///
    /// Accepts either parameter shape, so an attributed POST handler can read
    /// the body: a method taking IReadOnlyDictionary&lt;string, string&gt;
    /// gets the query, one taking PluginApiRequest gets everything.
    /// </summary>
    public void MapAttributed(object instance)
    {
        var specs = AttributedSpecCache.GetOrAdd(instance.GetType(), DiscoverAttributedSpecs);

        foreach (var spec in specs)
        {
            // A malformed method throws on every call, same as before caching
            // — just without re-walking reflection metadata to rediscover
            // that each time. A fresh exception per throw (rather than the
            // one built at discovery time) so a repeatedly-hit broken
            // endpoint doesn't grow one exception's stack trace without bound.
            if (spec.InvalidSignatureError is not null)
            {
                throw new InvalidOperationException(spec.InvalidSignatureError);
            }

            var target = instance;

            if (spec.FastInvoker is { } fastInvoker)
            {
                // The common case: the method matches the [PluginApi]
                // contract exactly (object? or Task<object?>, one of the two
                // parameter shapes), so a delegate bound straight to it at
                // discovery time exists — binding it to `target` here is the
                // only per-request cost.
                _handlers[(spec.Method, spec.SubPath)] = request => fastInvoker(target, request);
                continue;
            }

            // Fallback for a method the delegate-covariance check in
            // DiscoverAttributedSpecs couldn't bind (e.g. a return type more
            // specific than object, like a concrete Task<TResult>, which
            // Task<T>'s invariance rules out from a Task<object?> delegate).
            // Correct for that shape regardless, just paying reflection's
            // usual per-call cost instead of a direct call.
            var methodInfo = spec.MethodInfo;
            var takesRequest = spec.TakesRequest;
            var isAsync = spec.IsAsync;

            _handlers[(spec.Method, spec.SubPath)] = request =>
            {
                object?[] arguments = takesRequest ? [request] : [request.Query];
                return isAsync
                    ? (Task<object?>)methodInfo.Invoke(target, arguments)!
                    : Task.FromResult(methodInfo.Invoke(target, arguments));
            };
        }
    }

    // Bound once per attributed method at discovery time (see
    // DiscoverAttributedSpecs), then re-bound to each request's `target`
    // instance — an open-instance delegate call, not a MethodInfo.Invoke:
    // no args array, no reflection parameter/return validation per call.
    // Four shapes because a [PluginApi] method has two independent axes
    // (query vs. whole request; sync vs. async) and delegates aren't
    // generic over "takes one of these two parameter types".
    private delegate object? QuerySyncMethod(object target, IReadOnlyDictionary<string, string> query);

    private delegate Task<object?> QueryAsyncMethod(object target, IReadOnlyDictionary<string, string> query);

    private delegate object? RequestSyncMethod(object target, PluginApiRequest request);

    private delegate Task<object?> RequestAsyncMethod(object target, PluginApiRequest request);

    /// <summary>
    /// One Type's [PluginApi] methods, discovered once and reused for every
    /// instance of that Type — see MapAttributed's doc comment. Keyed by
    /// Type rather than by assembly or module, since that's the granularity
    /// at which GetMethods/GetCustomAttribute results are actually stable.
    /// </summary>
    private static readonly ConcurrentDictionary<Type, AttributedHandlerSpec[]> AttributedSpecCache = new();

    private static AttributedHandlerSpec[] DiscoverAttributedSpecs(Type type)
    {
        List<AttributedHandlerSpec>? specs = null;
        foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance))
        {
            var attribute = method.GetCustomAttribute<PluginApiAttribute>();
            if (attribute is null)
            {
                continue;
            }

            var parameters = method.GetParameters();
            var takesRequest = parameters.Length == 1 && parameters[0].ParameterType == typeof(PluginApiRequest);
            var takesQuery = parameters.Length == 1 && parameters[0].ParameterType == typeof(IReadOnlyDictionary<string, string>);

            string? invalidSignatureError = takesRequest || takesQuery
                ? null
                : $"'{type.Name}.{method.Name}' has [PluginApi] but its signature doesn't match " +
                  "object? MethodName(IReadOnlyDictionary<string, string> query) or " +
                  "object? MethodName(PluginApiRequest request) (Task<object?> returns work too).";

            var isAsync = typeof(Task).IsAssignableFrom(method.ReturnType);

            var fastInvoker = invalidSignatureError is null
                ? TryBindFastInvoker(method, takesRequest, isAsync)
                : null;

            (specs ??= []).Add(new AttributedHandlerSpec(
                attribute.Method, attribute.SubPath, method, takesRequest, isAsync, invalidSignatureError, fastInvoker));
        }

        return specs?.ToArray() ?? [];
    }

    /// <summary>
    /// Binds one of the four open-instance delegate shapes directly to
    /// <paramref name="method"/>, when its return type is exactly what that
    /// shape needs. The CLR allows a covariant reference-type return (a
    /// method returning <c>string</c> binds fine to a delegate returning
    /// <c>object?</c>), which covers every method written directly against
    /// the [PluginApi] contract's documented shape; it does NOT cover a
    /// value-type return (would need boxing the delegate call site can't
    /// insert) or the async case with anything other than exactly
    /// <c>Task&lt;object?&gt;</c> (Task&lt;T&gt; itself isn't covariant) —
    /// both fall back to reflection in MapAttributed instead of throwing here.
    /// </summary>
    private static Delegate? TryBindFastInvoker(MethodInfo method, bool takesRequest, bool isAsync)
    {
        try
        {
            return (takesRequest, isAsync) switch
            {
                (false, false) => method.CreateDelegate(typeof(QuerySyncMethod)),
                (false, true) => method.CreateDelegate(typeof(QueryAsyncMethod)),
                (true, false) => method.CreateDelegate(typeof(RequestSyncMethod)),
                (true, true) => method.CreateDelegate(typeof(RequestAsyncMethod)),
            };
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private sealed record AttributedHandlerSpec(
        string Method,
        string SubPath,
        MethodInfo MethodInfo,
        bool TakesRequest,
        bool IsAsync,
        string? InvalidSignatureError,
        Delegate? FastInvokerDelegate)
    {
        /// <summary>
        /// <see cref="FastInvokerDelegate"/> normalised to one shape
        /// (target, request) => Task&lt;object?&gt; regardless of which of
        /// the four the method actually matched, so MapAttributed doesn't
        /// need to know which. Null when TryBindFastInvoker couldn't bind —
        /// MapAttributed falls back to MethodInfo.Invoke for that spec.
        /// </summary>
        public Func<object, PluginApiRequest, Task<object?>>? FastInvoker { get; } = FastInvokerDelegate switch
        {
            QuerySyncMethod f => (target, request) => Task.FromResult(f(target, request.Query)),
            QueryAsyncMethod f => (target, request) => f(target, request.Query),
            RequestSyncMethod f => (target, request) => Task.FromResult(f(target, request)),
            RequestAsyncMethod f => (target, request) => f(target, request),
            _ => null,
        };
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
