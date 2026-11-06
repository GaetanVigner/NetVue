using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace NetVue.Core;

/// <summary>
/// Lets a plugin register one handler per endpoint instead of a single
/// HandleApiRequestAsync override with a manual if/switch on subPath — call
/// api.MapGet/MapPost/... once per endpoint from IAppModule.MapApi, the same
/// way a NetVue.Host app itself wires up its own routes.
///
/// Two parameter shapes, chosen by whether the verb conventionally carries a
/// body: GET and HEAD handlers take just the query string; POST, PUT, PATCH
/// and DELETE handlers take the whole <see cref="PluginApiRequest"/> so they
/// can read it. Verb and sub-path together identify a handler, so the same
/// sub-path can answer more than one verb (a REST-shaped "GET /x, PUT /x,
/// DELETE /x" trio for one resource).
///
/// No MapOptions: OPTIONS on this framework's API surface is a CORS
/// preflight concern, handled (if at all) by host-level middleware in front
/// of every plugin, not a thing an individual plugin endpoint answers.
/// </summary>
public interface IPluginApiBuilder
{
    void MapGet(string subPath, Func<IReadOnlyDictionary<string, string>, object?> handler);

    void MapGet(string subPath, Func<IReadOnlyDictionary<string, string>, Task<object?>> handler);

    /// <summary>Same shape as <see cref="MapGet(string, Func{IReadOnlyDictionary{string, string}, object})"/> — HEAD never has a body to read either.</summary>
    void MapHead(string subPath, Func<IReadOnlyDictionary<string, string>, object?> handler);

    void MapHead(string subPath, Func<IReadOnlyDictionary<string, string>, Task<object?>> handler);

    /// <summary>
    /// Read the posted body with <c>request.ReadJson&lt;T&gt;()</c>. Returning
    /// null makes the host respond 404, same as for GET — return an empty
    /// object (e.g. <c>new { ok = true }</c>) for a "succeeded, nothing to
    /// say" result.
    /// </summary>
    void MapPost(string subPath, Func<PluginApiRequest, object?> handler);

    void MapPost(string subPath, Func<PluginApiRequest, Task<object?>> handler);

    /// <summary>Same shape as <see cref="MapPost(string, Func{PluginApiRequest, object})"/> — a full replacement of the resource.</summary>
    void MapPut(string subPath, Func<PluginApiRequest, object?> handler);

    void MapPut(string subPath, Func<PluginApiRequest, Task<object?>> handler);

    /// <summary>Same shape as <see cref="MapPost(string, Func{PluginApiRequest, object})"/> — a partial update.</summary>
    void MapPatch(string subPath, Func<PluginApiRequest, object?> handler);

    void MapPatch(string subPath, Func<PluginApiRequest, Task<object?>> handler);

    /// <summary>
    /// Same shape as <see cref="MapPost(string, Func{PluginApiRequest, object})"/> —
    /// DELETE isn't required to carry a body, but some clients send filter
    /// criteria in one, so the handler gets the full request rather than
    /// only the query, same as PUT/PATCH.
    /// </summary>
    void MapDelete(string subPath, Func<PluginApiRequest, object?> handler);

    void MapDelete(string subPath, Func<PluginApiRequest, Task<object?>> handler);
}

internal sealed class PluginApiBuilder : IPluginApiBuilder
{
    // Keyed by verb + sub-path so "GET /current" and "PUT /current" can
    // coexist. Case-insensitive on the sub-path: it comes off a URL, and a
    // 404 over capitalisation is never the behaviour anyone wants. Adding a
    // verb costs one more string literal here, nothing structural — the
    // lookup in DispatchAsync doesn't know or care how many distinct verbs
    // are registered.
    private readonly Dictionary<(string Method, string SubPath), Func<PluginApiRequest, Task<object?>>> _handlers = new(
        new HandlerKeyComparer());

    private void MapQueryOnly(string method, string subPath, Func<IReadOnlyDictionary<string, string>, object?> handler) =>
        _handlers[(method, subPath)] = request => Task.FromResult(handler(request.Query));

    private void MapQueryOnly(string method, string subPath, Func<IReadOnlyDictionary<string, string>, Task<object?>> handler) =>
        _handlers[(method, subPath)] = request => handler(request.Query);

    private void MapWithBody(string method, string subPath, Func<PluginApiRequest, object?> handler) =>
        _handlers[(method, subPath)] = request => Task.FromResult(handler(request));

    private void MapWithBody(string method, string subPath, Func<PluginApiRequest, Task<object?>> handler) =>
        _handlers[(method, subPath)] = handler;

    public void MapGet(string subPath, Func<IReadOnlyDictionary<string, string>, object?> handler) =>
        MapQueryOnly("GET", subPath, handler);

    public void MapGet(string subPath, Func<IReadOnlyDictionary<string, string>, Task<object?>> handler) =>
        MapQueryOnly("GET", subPath, handler);

    public void MapHead(string subPath, Func<IReadOnlyDictionary<string, string>, object?> handler) =>
        MapQueryOnly("HEAD", subPath, handler);

    public void MapHead(string subPath, Func<IReadOnlyDictionary<string, string>, Task<object?>> handler) =>
        MapQueryOnly("HEAD", subPath, handler);

    public void MapPost(string subPath, Func<PluginApiRequest, object?> handler) =>
        MapWithBody("POST", subPath, handler);

    public void MapPost(string subPath, Func<PluginApiRequest, Task<object?>> handler) =>
        MapWithBody("POST", subPath, handler);

    public void MapPut(string subPath, Func<PluginApiRequest, object?> handler) =>
        MapWithBody("PUT", subPath, handler);

    public void MapPut(string subPath, Func<PluginApiRequest, Task<object?>> handler) =>
        MapWithBody("PUT", subPath, handler);

    public void MapPatch(string subPath, Func<PluginApiRequest, object?> handler) =>
        MapWithBody("PATCH", subPath, handler);

    public void MapPatch(string subPath, Func<PluginApiRequest, Task<object?>> handler) =>
        MapWithBody("PATCH", subPath, handler);

    public void MapDelete(string subPath, Func<PluginApiRequest, object?> handler) =>
        MapWithBody("DELETE", subPath, handler);

    public void MapDelete(string subPath, Func<PluginApiRequest, Task<object?>> handler) =>
        MapWithBody("DELETE", subPath, handler);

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
        // Bindings the source generator wrote at compile time win over the
        // reflection scan below: same methods, same verbs and sub-paths, same
        // errors for a malformed signature — but direct calls, which is what
        // NativeAOT needs (see PluginApiRegistry). A plugin built before the
        // generator existed has no registration and takes the scan, unchanged.
        if (PluginApiRegistry.TryGet(instance.GetType(), out var bindings))
        {
            MapGenerated(instance, bindings);
            return;
        }

        MapAttributedByReflection(instance);
    }

    private void MapGenerated(object instance, PluginApiBinding[] bindings)
    {
        foreach (var binding in bindings)
        {
            if (binding.InvalidSignatureError is not null || binding.Invoker is null)
            {
                throw new InvalidOperationException(binding.InvalidSignatureError
                    ?? $"[PluginApi] binding for '{binding.SubPath}' has no invoker.");
            }

            var invoker = binding.Invoker;
            _handlers[(binding.Method, binding.SubPath)] = request => invoker(instance, request);
        }
    }

    // The JIT-only path. Under NativeAOT a plugin's [PluginApi] methods come
    // from PluginApiRegistry instead (the generator ships inside the
    // NetVue.Core package, so any plugin compiled against it has them), and
    // plugin assemblies are rooted whole by NetVue.Host.Tauri's build targets,
    // so even an older plugin keeps the metadata this scan reads.
    [UnconditionalSuppressMessage("Trimming", "IL2075",
        Justification = "Fallback for plugins compiled without NetVue.Core's generator; plugin assemblies are rooted.")]
    [UnconditionalSuppressMessage("AOT", "IL3050",
        Justification = "Fallback for plugins compiled without NetVue.Core's generator; generated bindings are used under NativeAOT.")]
    private void MapAttributedByReflection(object instance)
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

    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Fallback for plugins compiled without NetVue.Core's generator; plugin assemblies are rooted.")]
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

    /// <summary>
    /// A route that matched nothing. One instance for the whole process
    /// rather than a fresh <c>Task.FromResult(null)</c> per miss: a probe
    /// loop or a stale client hitting a removed endpoint is exactly the
    /// traffic pattern that would otherwise allocate a Task per request for
    /// a result that is always the same null.
    /// </summary>
    private static readonly Task<object?> NotHandled = Task.FromResult<object?>(null);

    /// <summary>
    /// Set by <see cref="Freeze"/> once this builder is known to be immutable
    /// (i.e. it is being cached and reused across requests). Null for a
    /// builder still being mapped, or for a module that opted into
    /// per-request remapping — in both cases <see cref="_handlers"/> is the
    /// live table and reading it is correct.
    /// </summary>
    private FrozenDictionary<(string Method, string SubPath), Func<PluginApiRequest, Task<object?>>>? _frozen;

    private void Freeze() => _frozen = _handlers.ToFrozenDictionary(new HandlerKeyComparer());

    public Task<object?> DispatchAsync(PluginApiRequest request)
    {
        var key = (request.Method, request.SubPath);

        // Two explicit paths rather than one through IReadOnlyDictionary:
        // this is the single hottest line in the framework, and an interface
        // dispatch on TryGetValue would cost more than the branch does.
        if (_frozen is { } frozen)
        {
            return frozen.TryGetValue(key, out var frozenHandler) ? frozenHandler(request) : NotHandled;
        }

        return _handlers.TryGetValue(key, out var handler) ? handler(request) : NotHandled;
    }

    /// <summary>
    /// One built, frozen dispatch table per module instance, keyed weakly so
    /// unloading a plugin's <see cref="System.Runtime.Loader.AssemblyLoadContext"/>
    /// is not held up by this cache.
    ///
    /// <see cref="ConditionalWeakTable{TKey, TValue}"/> rather than a
    /// <c>ConcurrentDictionary</c> for exactly that reason: the key is a
    /// plugin-authored object living in a collectible load context, and a
    /// strong reference from a static field in NetVue.Core (which lives in
    /// the Default context) would pin that context for the life of the
    /// process — turning a cache into a leak, and defeating
    /// <see cref="PluginLoadContext"/>'s whole point.
    /// </summary>
    private static readonly ConditionalWeakTable<IAppModule, PluginApiBuilder> BuilderCache = new();

    /// <summary>
    /// The dispatch entry point behind <see cref="IAppModule.HandleApiRequestAsync"/>'s
    /// default implementation.
    ///
    /// **Why this is cached now.** That default implementation used to build
    /// a fresh <see cref="PluginApiBuilder"/>, re-run
    /// <see cref="MapAttributed"/>'s delegate binding and re-run the module's
    /// <see cref="IAppModule.MapApi"/> on every single request — roughly 1.5 KB
    /// allocated per request purely to rediscover a routing table that had
    /// not changed. The mapping is a function of the module instance, and
    /// every handler shape the contract documents takes everything it needs
    /// from the <see cref="PluginApiRequest"/> argument handed to it at
    /// dispatch time, not from anything captured at map time — see the
    /// Calculator and Weather plugins in samples/DemoApp for both shapes.
    ///
    /// A module that genuinely needs the old behaviour — one whose MapApi
    /// closes over state that changes between requests — says so by
    /// returning true from <see cref="IAppModule.RemapApiPerRequest"/>, and
    /// gets exactly what it got before. That is the one case where freezing
    /// would silently change behaviour, so it is opt-out rather than
    /// unconditional.
    /// </summary>
    internal static Task<object?> DispatchAsync(IAppModule module, PluginApiRequest request)
    {
        if (module.RemapApiPerRequest)
        {
            return BuildFor(module).DispatchAsync(request);
        }

        // GetValue's factory can run more than once under contention, but only
        // one result is ever published and each run produces a complete,
        // independent table — so a race costs a discarded build, never a
        // half-mapped one. A build that throws (a malformed [PluginApi]
        // signature) stores nothing, so the next request re-throws exactly as
        // it did before this cache existed.
        return BuilderCache.GetValue(module, static m =>
        {
            var builder = BuildFor(m);
            builder.Freeze();
            return builder;
        }).DispatchAsync(request);
    }

    private static PluginApiBuilder BuildFor(IAppModule module)
    {
        var builder = new PluginApiBuilder();
        builder.MapAttributed(module);
        module.MapApi(builder);
        return builder;
    }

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
