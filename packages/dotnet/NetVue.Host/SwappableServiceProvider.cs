namespace NetVue.Host;

/// <summary>
/// An `IServiceProvider` whose backing provider can be atomically replaced.
/// Exists because of a hard ordering constraint in this host: endpoints are
/// mapped once, before the server starts, but the container they resolve
/// from is rebuilt — at the end of every composition (the app's services
/// plus every active plugin's), and again on every hot reload.
///
/// Resolution always goes through the CURRENT inner provider, so an endpoint
/// handler that takes `IServiceProvider` and resolves lazily (per request,
/// not captured once at startup) transparently sees the latest composition
/// with no coordination on the caller's side. Safe because of one more
/// guarantee this host provides: the Vue shell's own startup overlay
/// (`waitForStartup`) blocks the app from making any real API call until
/// `/startup-status` reports Done, which is only true after the swap to the
/// final container has already happened.
///
/// A plugin that stored this during <c>UseServices</c> and resolves per call
/// therefore survives a reload untouched; one that resolved once and kept the
/// result holds a reference into a disposed container, which is the
/// "discarded twin" <c>IAppModule.UseServices</c> warns about.
/// </summary>
public sealed class SwappableServiceProvider(IServiceProvider initial) : IServiceProvider
{
    private volatile IServiceProvider _current = initial;

    /// <summary>Replaces the backing provider and returns the previous one, for the caller to dispose.</summary>
    public IServiceProvider Swap(IServiceProvider next) => Interlocked.Exchange(ref _current, next);

    public object? GetService(Type serviceType) => _current.GetService(serviceType);
}
