namespace NetVue.Host;

/// <summary>
/// An `IServiceProvider` whose backing provider can be atomically replaced.
/// Exists because of a hard ordering constraint in this host: the app's own
/// services are known and can be built immediately, but plugins are
/// discovered asynchronously on a background thread AFTER the server has
/// already started serving (so the Photino window opens fast, showing a
/// progress overlay, instead of blocking on plugin I/O first) — so "the
/// final container, containing both the app's and every plugin's
/// registrations" doesn't exist yet at the moment endpoints are mapped.
///
/// Resolution always goes through the CURRENT inner provider, so an endpoint
/// handler that takes `IServiceProvider` and resolves lazily (per request,
/// not captured once at startup) transparently starts seeing plugin-provided
/// services (e.g. a payment plugin's `IPaymentProvider`) the moment discovery
/// finishes and swaps this in — with no explicit coordination required on
/// the caller's side. Safe because of one more guarantee this host provides:
/// the Vue shell's own startup overlay (`waitForStartup`) blocks the app from
/// making any real API calls until `/startup-status` reports Done, which is
/// only true after this swap has already happened — so nothing observable
/// ever resolves against a stale, plugin-less container.
/// </summary>
public sealed class SwappableServiceProvider(IServiceProvider initial) : IServiceProvider
{
    private volatile IServiceProvider _current = initial;

    public void Swap(IServiceProvider next) => _current = next;

    public object? GetService(Type serviceType) => _current.GetService(serviceType);
}
