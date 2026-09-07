namespace NetVue.Core;

/// <summary>
/// Attribute-based alternative to registering an endpoint via
/// IAppModule.MapApi/IPluginApiBuilder — put this directly on a public
/// instance method shaped like
/// <c>object? MethodName(IReadOnlyDictionary&lt;string, string&gt; query)</c>
/// (or <c>object? MethodName(PluginApiRequest request)</c> when the handler
/// needs the posted body; <c>Task&lt;object?&gt;</c> returns work for both)
/// and it's wired up automatically, reachable at
/// /api/{plugin folder name}/{subPath}. Mix and match with MapApi freely —
/// both populate the same registry (see IAppModule.HandleApiRequestAsync's
/// default implementation).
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

    /// <summary>
    /// HTTP verb this endpoint answers: "GET" (the default), "HEAD", "POST",
    /// "PUT", "PATCH" or "DELETE" — whatever NetVue.Host registers a plugin
    /// route for. A body-carrying verb (anything but GET/HEAD) almost always
    /// wants the <see cref="PluginApiRequest"/> parameter shape so it can
    /// call <c>ReadJson&lt;T&gt;()</c>.
    /// </summary>
    public string Method { get; init; } = "GET";
}
