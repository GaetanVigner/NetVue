namespace NetVue.Core;

/// <summary>One occurrence of a named event, with whatever payload the publisher attached.</summary>
/// <param name="Name">The event's name, e.g. "OnCommandPaid" — matched case-insensitively by <see cref="AppEventBus"/>.</param>
/// <param name="Payload">Whatever shape the publisher documents for this event name. Null when an event carries no data beyond its own occurrence.</param>
/// <param name="OccurredAt">When <see cref="AppEventBus.PublishAsync"/> was called — not necessarily when a given subscriber gets around to reacting.</param>
public sealed record AppEvent(string Name, object? Payload, DateTimeOffset OccurredAt);

/// <summary>Reacts to one occurrence of a named event.</summary>
public delegate Task AppEventHandler(AppEvent appEvent, CancellationToken cancellationToken);

/// <summary>
/// Publishes and subscribes to named application events — the seam a plugin
/// reacts through without the thing that happened needing to know the
/// plugin exists.
///
/// **Why this exists.** Every extension point NetVue had before this shared
/// one shape: the app asks a REGISTRY for whichever ONE plugin answers a
/// question it already knows it needs to ask (<see cref="ProviderRegistry{TProvider}"/> —
/// which payment provider, which printer). That covers "who handles this,"
/// not "something happened, and any number of plugins might care." An order
/// getting paid is one moment with several independent reactions —
/// e-mailing a receipt, awarding loyalty points, syncing to a back office —
/// and none of those should require the code that JUST PAID THE ORDER to
/// know any of them exist, still less to be edited every time a site adds
/// one more. Publishing "OnCommandPaid" once and letting whoever cares
/// subscribe is what keeps that list open-ended.
///
/// **String-named, not one type per event.** A plugin loaded through
/// <see cref="PluginLoadContext"/> shares this very assembly with the host
/// (see that class's own doc comment on why), so subscribing needs nothing
/// more than the event's name and an agreed shape for its payload — the
/// application that PUBLISHES an event documents what it hands subscribers,
/// the same way a REST endpoint documents its own response body. A closed
/// C# type per event would force every publisher to live in a shared
/// assembly ahead of time, which is exactly the kind of coupling this exists
/// to avoid.
///
/// **Process-wide singleton, deliberately** — same reasoning as
/// <see cref="ProviderRegistry{TProvider}"/>: a plugin subscribed to one
/// AppEventBus instance and a publisher announcing to a different one would
/// never meet. There is exactly one event bus in a NetVue process, the same
/// way there is exactly one PaymentProviderRegistry.
/// </summary>
public sealed class AppEventBus
{
    public static AppEventBus Instance { get; } = new();

    private readonly Lock _gate = new();
    private readonly Dictionary<string, List<AppEventHandler>> _handlers =
        new(StringComparer.OrdinalIgnoreCase);

    // Subscribers to EVERY event, whatever its name. Kept apart from the
    // per-name lists so a wildcard subscriber is not re-added under each
    // name as it appears. The one consumer today is the host's server→client
    // channel, which forwards events to the Vue shell without knowing their
    // names in advance.
    private readonly List<AppEventHandler> _wildcard = [];

    /// <summary>
    /// Reacts to every future publish of <paramref name="eventName"/>.
    ///
    /// A plugin normally never needs the returned handle: it subscribes
    /// once, from its own <see cref="IAppModule.InitializeAsync"/>, and is
    /// never reconsidered because a DISABLED plugin's InitializeAsync never
    /// runs at all — see <see cref="PluginLoader"/>'s own activation
    /// gating, which this relies on rather than duplicating: there is no
    /// separate "am I still enabled" check here, because a disabled plugin
    /// simply never subscribed in the first place. The handle exists for
    /// the narrower case of something that wants to listen only for as long
    /// as it itself is running (a background service's own lifetime, say).
    /// </summary>
    public IDisposable Subscribe(string eventName, AppEventHandler handler)
    {
        lock (_gate)
        {
            if (!_handlers.TryGetValue(eventName, out var list))
            {
                list = [];
                _handlers[eventName] = list;
            }

            list.Add(handler);
        }

        return new Subscription(this, eventName, handler);
    }

    /// <summary>
    /// Reacts to every future publish, whatever the event's name.
    ///
    /// For infrastructure, not for plugins: a plugin knows which events it
    /// cares about and names them. The host uses this to relay events to the
    /// client, where the choice of what to forward is made once, by the
    /// application, rather than by subscribing to each name as it is invented.
    /// </summary>
    public IDisposable SubscribeAll(AppEventHandler handler)
    {
        lock (_gate)
        {
            _wildcard.Add(handler);
        }

        return new WildcardSubscription(this, handler);
    }

    /// <summary>
    /// Drops every subscriber, named and wildcard.
    ///
    /// The host calls this while reloading: the subscribers registered so far
    /// belong to plugin instances that are being disposed and to a container
    /// that is being rebuilt, and the next discovery subscribes their
    /// replacements. Nothing else should call it — an application that empties
    /// the bus in service silently stops every reaction to every sale.
    /// </summary>
    public void Clear()
    {
        lock (_gate)
        {
            _handlers.Clear();
            _wildcard.Clear();
        }
    }

    /// <summary>
    /// Runs every current subscriber to <paramref name="eventName"/>,
    /// concurrently, and waits for all of them to be GIVEN the event.
    ///
    /// **One subscriber's failure never stops another's, or reaches the
    /// publisher.** The moment this announces has already happened —
    /// an order was paid — and nothing a subscriber does can undo that;
    /// letting one broken reaction propagate back out of PublishAsync
    /// would mean a plugin bug in "send a marketing e-mail" could make the
    /// checkout endpoint itself report failure. Each subscriber's exception
    /// is caught individually and reported through <see cref="HandlerFailed"/>.
    ///
    /// "Waits for all of them" means each subscriber's own AppEventHandler
    /// call returns — not that whatever work it eventually does elsewhere
    /// (a background sync, say) has finished. A subscriber that itself only
    /// enqueues work and returns immediately is the expected shape for
    /// anything slower than a request should wait for; see
    /// <see cref="PeriodicBackgroundService"/> for the periodic-retry half
    /// of that pattern.
    /// </summary>
    public async Task PublishAsync(string eventName, object? payload = null, CancellationToken cancellationToken = default)
    {
        List<AppEventHandler> snapshot;
        lock (_gate)
        {
            var named = _handlers.GetValueOrDefault(eventName);
            if ((named is null || named.Count == 0) && _wildcard.Count == 0)
            {
                return;
            }

            snapshot = named is null ? [.. _wildcard] : [.. named, .. _wildcard];
        }

        var appEvent = new AppEvent(eventName, payload, DateTimeOffset.UtcNow);
        await Task.WhenAll(snapshot.Select(handler => RunOneAsync(eventName, handler, appEvent, cancellationToken)))
            .ConfigureAwait(false);
    }

    private async Task RunOneAsync(
        string eventName, AppEventHandler handler, AppEvent appEvent, CancellationToken cancellationToken)
    {
        try
        {
            await handler(appEvent, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            HandlerFailed?.Invoke(eventName, e);
        }
    }

    /// <summary>
    /// Raised when a subscriber throws. The publisher never sees this
    /// (see <see cref="PublishAsync"/>'s own doc comment for why) — an app
    /// should subscribe to this once, itself, and log it, or a broken
    /// plugin fails silently forever.
    /// </summary>
    public event Action<string, Exception>? HandlerFailed;

    /// <summary>Kept for the existing tests; the same thing as <see cref="Clear"/>.</summary>
    internal void ClearAllSubscriptionsForTests() => Clear();

    private sealed class WildcardSubscription(AppEventBus bus, AppEventHandler handler) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            lock (bus._gate)
            {
                bus._wildcard.Remove(handler);
            }
        }
    }

    private sealed class Subscription(AppEventBus bus, string eventName, AppEventHandler handler) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            lock (bus._gate)
            {
                if (bus._handlers.TryGetValue(eventName, out var list))
                {
                    list.Remove(handler);
                }
            }
        }
    }
}
