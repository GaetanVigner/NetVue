namespace NetVue.Core;

/// <summary>
/// Attribute-based alternative to registering an endpoint via
/// IAppModule.MapApi/IPluginApiBuilder.MapGet — put this directly on a
/// public instance method shaped like
/// <c>object? MethodName(IReadOnlyDictionary&lt;string, string&gt; query)</c>
/// or <c>Task&lt;object?&gt; MethodName(...)</c> and it's wired up the same
/// way automatically, reachable at /api/{plugin folder name}/{subPath}.
/// Mix and match with MapApi freely — both populate the same registry (see
/// IAppModule.HandleApiRequestAsync's default implementation).
///
/// Prefer this when each endpoint is naturally its own method (reads as a
/// list of small "controller actions"); prefer MapApi when a handler needs
/// to close over something built inline (see Calculate(...) in the
/// netvue-app sample's Calculator plugin for that shape).
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class PluginApiAttribute(string subPath) : Attribute
{
    public string SubPath { get; } = subPath;
}
