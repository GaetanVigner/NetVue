using NetVue.Core;
using Xunit;

namespace NetVue.Core.Tests;

/// <summary>
/// AppEventBus.Instance is a process-wide singleton (same reasoning as
/// ProviderRegistry's own Instance), so every test here publishes under its
/// own GUID-derived event name rather than sharing one — the same isolation
/// concern ProviderRegistryTests solves the same way, and for the same
/// reason: a test asserting "zero subscribers reacted" must not depend on
/// what some OTHER test in the same run left subscribed.
/// </summary>
public class AppEventBusTests
{
    private static string UniqueEventName() => $"test-event-{Guid.NewGuid():n}";

    [Fact]
    public async Task PublishAsyncRunsEverySubscriberToTheNamedEvent()
    {
        var eventName = UniqueEventName();
        var received = new List<AppEvent>();

        AppEventBus.Instance.Subscribe(eventName, (e, _) =>
        {
            received.Add(e);
            return Task.CompletedTask;
        });

        await AppEventBus.Instance.PublishAsync(eventName, payload: "hello");

        var appEvent = Assert.Single(received);
        Assert.Equal(eventName, appEvent.Name);
        Assert.Equal("hello", appEvent.Payload);
    }

    [Fact]
    public async Task MatchesEventNamesCaseInsensitively()
    {
        var eventName = UniqueEventName();
        var received = 0;

        AppEventBus.Instance.Subscribe(eventName.ToUpperInvariant(), (_, _) =>
        {
            received++;
            return Task.CompletedTask;
        });

        await AppEventBus.Instance.PublishAsync(eventName.ToLowerInvariant());

        Assert.Equal(1, received);
    }

    [Fact]
    public async Task RunsMultipleSubscribersToTheSameEvent()
    {
        var eventName = UniqueEventName();
        var first = 0;
        var second = 0;

        AppEventBus.Instance.Subscribe(eventName, (_, _) => { first++; return Task.CompletedTask; });
        AppEventBus.Instance.Subscribe(eventName, (_, _) => { second++; return Task.CompletedTask; });

        await AppEventBus.Instance.PublishAsync(eventName);

        Assert.Equal(1, first);
        Assert.Equal(1, second);
    }

    /// <summary>
    /// The whole reason PublishAsync catches each handler's exception
    /// individually: an order was already paid by the time this announces
    /// it, and a broken "send a marketing e-mail" subscriber must not make
    /// PublishAsync itself throw back at the checkout code that called it.
    /// </summary>
    [Fact]
    public async Task OneSubscriberThrowingDoesNotStopAnotherOrThePublisher()
    {
        var eventName = UniqueEventName();
        var secondRan = false;

        AppEventBus.Instance.Subscribe(eventName, (_, _) => throw new InvalidOperationException("boom"));
        AppEventBus.Instance.Subscribe(eventName, (_, _) => { secondRan = true; return Task.CompletedTask; });

        await AppEventBus.Instance.PublishAsync(eventName); // must not throw

        Assert.True(secondRan);
    }

    [Fact]
    public async Task ReportsAThrowingSubscriberThroughHandlerFailed()
    {
        var eventName = UniqueEventName();
        var thrown = default(Exception);
        void OnFailed(string name, Exception e)
        {
            if (name == eventName)
            {
                thrown = e;
            }
        }

        AppEventBus.Instance.HandlerFailed += OnFailed;
        try
        {
            AppEventBus.Instance.Subscribe(eventName, (_, _) => throw new InvalidOperationException("boom"));
            await AppEventBus.Instance.PublishAsync(eventName);

            Assert.NotNull(thrown);
            Assert.IsType<InvalidOperationException>(thrown);
        }
        finally
        {
            AppEventBus.Instance.HandlerFailed -= OnFailed;
        }
    }

    [Fact]
    public async Task PublishingAnEventWithNoSubscribersDoesNothing()
    {
        // Must not throw, must not hang — the common case for most events
        // most of the time (a site with no plugin caring about this one).
        await AppEventBus.Instance.PublishAsync(UniqueEventName());
    }

    [Fact]
    public async Task DisposingTheSubscriptionStopsFurtherDeliveries()
    {
        var eventName = UniqueEventName();
        var received = 0;

        var subscription = AppEventBus.Instance.Subscribe(eventName, (_, _) => { received++; return Task.CompletedTask; });
        await AppEventBus.Instance.PublishAsync(eventName);
        subscription.Dispose();
        await AppEventBus.Instance.PublishAsync(eventName);

        Assert.Equal(1, received);
    }
}
