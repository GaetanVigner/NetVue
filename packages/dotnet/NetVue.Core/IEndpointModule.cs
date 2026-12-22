using Microsoft.AspNetCore.Routing;

namespace NetVue.Core;

/// <summary>
/// A module that maps its own minimal-API endpoints, with model binding,
/// route groups, filters — everything <see cref="IEndpointRouteBuilder"/>
/// gives — instead of (or in addition to) the dispatched
/// <see cref="IAppModule.MapApi"/> surface.
///
/// Mapped ONCE, when the server starts, behind a filter that answers 404
/// while the module is switched off. The <see cref="IServiceProvider"/>
/// handed in is the host's swappable one: it always points at the current
/// composition, so handlers resolve services at request time, never in
/// <see cref="MapEndpoints"/> itself (the container is empty at that
/// moment).
///
/// For in-process modules (<c>NetVueHostOptions.Modules</c>). A plugin
/// loaded from <c>plugins/</c> lives in a collectible load context that a
/// mapped delegate would pin in memory across reloads, so the host maps
/// endpoints for in-process modules only; a plugin uses <c>MapApi</c>.
/// Moving a module out to <c>plugins/</c> means moving its endpoints to
/// <c>MapApi</c> — the one asymmetry between the two forms.
/// </summary>
public interface IEndpointModule
{
    void MapEndpoints(IEndpointRouteBuilder app, IServiceProvider services);
}
