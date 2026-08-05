using System.Reflection;

namespace NetVue.Core;

/// <summary>
/// Lets a plugin register one handler per sub-path instead of a single
/// HandleApiRequestAsync override with a manual if/switch on subPath — call
/// api.MapGet(...) once per endpoint from IAppModule.MapApi, the same way
/// a NetVue.Host app itself wires up its own routes. GET-only, matching the
/// single catch-all route the host registers (see
/// IAppModule.HandleApiRequestAsync's doc comment for why there's only one).
/// </summary>
public interface IPluginApiBuilder
{
    void MapGet(string subPath, Func<IReadOnlyDictionary<string, string>, object?> handler);

    void MapGet(string subPath, Func<IReadOnlyDictionary<string, string>, Task<object?>> handler);
}

internal sealed class PluginApiBuilder : IPluginApiBuilder
{
    private readonly Dictionary<string, Func<IReadOnlyDictionary<string, string>, Task<object?>>> _handlers = new();

    public void MapGet(string subPath, Func<IReadOnlyDictionary<string, string>, object?> handler) =>
        _handlers[subPath] = query => Task.FromResult(handler(query));

    public void MapGet(string subPath, Func<IReadOnlyDictionary<string, string>, Task<object?>> handler) =>
        _handlers[subPath] = handler;

    /// <summary>
    /// Scans <paramref name="instance"/> for public instance methods marked
    /// [PluginApi("subPath")] and maps each one — the reflection-based
    /// counterpart to calling MapGet by hand. Re-scanned on every request
    /// (same as MapApi being re-invoked every request): negligible overhead
    /// for a desktop app's occasional API calls, not worth adding a cache
    /// for.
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
            if (parameters.Length != 1 || parameters[0].ParameterType != typeof(IReadOnlyDictionary<string, string>))
            {
                throw new InvalidOperationException(
                    $"'{instance.GetType().Name}.{method.Name}' has [PluginApi] but its signature doesn't match " +
                    "object? MethodName(IReadOnlyDictionary<string, string> query) or Task<object?> MethodName(...).");
            }

            _handlers[attribute.SubPath] = typeof(Task).IsAssignableFrom(method.ReturnType)
                ? query => (Task<object?>)method.Invoke(instance, [query])!
                : query => Task.FromResult((object?)method.Invoke(instance, [query]));
        }
    }

    public Task<object?> DispatchAsync(string subPath, IReadOnlyDictionary<string, string> query) =>
        _handlers.TryGetValue(subPath, out var handler) ? handler(query) : Task.FromResult<object?>(null);
}
