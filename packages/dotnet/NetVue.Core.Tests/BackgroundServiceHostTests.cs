using NetVue.Core;
using Xunit;

namespace NetVue.Core.Tests;

/// <summary>
/// The guarantees a kiosk depends on: one instance, stops on shutdown, and a
/// failure that stays inside the service that caused it.
/// </summary>
public class BackgroundServiceHostTests
{
    /// <summary>Runs until cancelled, counting passes, and reports when it saw the token cancelled.</summary>
    private sealed class Counter(string name = "counter") : IBackgroundService
    {
        public string Name { get; } = name;
        public int Started;
        public bool SawCancellation;
        public readonly TaskCompletionSource Running = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task RunAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Started);
            Running.TrySetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                SawCancellation = true;
                throw;
            }
        }
    }

    private sealed class Thrower(string name = "thrower") : IBackgroundService
    {
        public string Name { get; } = name;
        public Task RunAsync(CancellationToken cancellationToken) =>
            Task.FromException(new InvalidOperationException("boom"));
    }

    /// <summary>Ignores its token entirely — the badly behaved case the stop timeout exists for.</summary>
    private sealed class Deaf : IBackgroundService
    {
        public string Name => "deaf";
        public Task RunAsync(CancellationToken cancellationToken) => Task.Delay(Timeout.Infinite, CancellationToken.None);
    }

    private sealed class Finisher : IBackgroundService
    {
        public string Name => "finisher";
        public Task RunAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    [Fact]
    public async Task StartsAService()
    {
        await using var host = new BackgroundServiceHost();
        var service = new Counter();

        Assert.True(host.Start(service));
        await service.Running.Task;

        Assert.Equal(1, service.Started);
        Assert.True(host.IsRegistered("counter"));
    }

    /// <summary>
    /// THE reason this class exists. Two refresh loops against one cache is a
    /// data race that shows up only as occasionally wrong prices.
    /// </summary>
    [Fact]
    public async Task RefusesASecondServiceOfTheSameName()
    {
        await using var host = new BackgroundServiceHost();
        var first = new Counter();
        var second = new Counter();

        Assert.True(host.Start(first));
        Assert.False(host.Start(second));
        await first.Running.Task;

        Assert.Equal(0, second.Started);
    }

    /// <summary>Name, not instance: the duplicate is usually a fresh object built by a re-run of the same discovery.</summary>
    [Fact]
    public async Task TheSameNameIsRefusedEvenForADifferentInstance()
    {
        await using var host = new BackgroundServiceHost();

        Assert.Equal(1, host.StartAll([new Counter("catalog-cache"), new Counter("catalog-cache")]));
    }

    [Fact]
    public async Task CancelsEveryServiceOnStop()
    {
        var host = new BackgroundServiceHost();
        var service = new Counter();
        host.Start(service);
        await service.Running.Task;

        await host.StopAllAsync();

        Assert.True(service.SawCancellation);
        Assert.Equal(BackgroundServiceState.Stopped, host.GetStatus().Single().State);
    }

    /// <summary>
    /// A service that ignores its token must not hold the window open. The stop
    /// returns anyway, and says which service did not answer.
    /// </summary>
    [Fact]
    public async Task StopGivesUpOnAServiceThatIgnoresItsToken()
    {
        var host = new BackgroundServiceHost();
        host.Start(new Deaf());

        // Real time, bounded by StopTimeout. Asserting on the clock rather than
        // the message because the point is that it RETURNS, not that it logs.
        var stopping = host.StopAllAsync();
        var completed = await Task.WhenAny(stopping, Task.Delay(BackgroundServiceHost.StopTimeout * 3));

        Assert.Same(stopping, completed);
        Assert.Contains("arrêt", host.GetStatus().Single().LastError);
    }

    [Fact]
    public async Task StopIsSafeToCallTwiceAndWithNothingRunning()
    {
        var host = new BackgroundServiceHost();

        await host.StopAllAsync();
        await host.StopAllAsync();
    }

    [Fact]
    public async Task NothingStartsAfterAStop()
    {
        var host = new BackgroundServiceHost();
        await host.StopAllAsync();

        var service = new Counter();
        Assert.False(host.Start(service));
        Assert.Equal(0, service.Started);
    }

    /// <summary>
    /// A throwing service is recorded and left stopped — it does NOT reach the
    /// process, and it does not stop the others.
    /// </summary>
    [Fact]
    public async Task AFailureIsRecordedAndDoesNotStopTheOthers()
    {
        await using var host = new BackgroundServiceHost();
        var failures = new List<string>();
        host.ServiceFailed += (name, _) => failures.Add(name);

        var survivor = new Counter("survivor");
        host.Start(new Thrower());
        host.Start(survivor);
        await survivor.Running.Task;

        // The faulted task settles on the thread pool; wait for the status to
        // reflect it rather than sleeping a guessed interval.
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (host.GetStatus().Single(s => s.Name == "thrower").State != BackgroundServiceState.Faulted
               && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        var thrower = host.GetStatus().Single(s => s.Name == "thrower");
        Assert.Equal(BackgroundServiceState.Faulted, thrower.State);
        Assert.Equal("boom", thrower.LastError);
        Assert.Equal(1, thrower.FailureCount);
        Assert.Contains("thrower", failures);
        Assert.Equal(BackgroundServiceState.Running, host.GetStatus().Single(s => s.Name == "survivor").State);
    }

    /// <summary>Returning on its own is not a failure, and is not restarted.</summary>
    [Fact]
    public async Task AServiceThatFinishesIsRecordedAsCompleted()
    {
        await using var host = new BackgroundServiceHost();
        host.Start(new Finisher());

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (host.GetStatus().Single().State == BackgroundServiceState.Running && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        Assert.Equal(BackgroundServiceState.Completed, host.GetStatus().Single().State);
    }
}

/// <summary>
/// The periodic base class, whose whole job is to stop three bugs recurring in
/// every hand-rolled while/delay loop: a swallowed cancellation that turns
/// shutdown into a hang, a throw that kills the loop silently, and a failure
/// that retries in a tight spin.
/// </summary>
public class PeriodicBackgroundServiceTests
{
    private sealed class Ticker : PeriodicBackgroundService
    {
        public override string Name => "ticker";
        public override TimeSpan Interval => TimeSpan.FromMilliseconds(10);
        public int Passes;
        public int ThrowFirst;
        public readonly TaskCompletionSource TwoPasses = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override TimeSpan RetryDelay => TimeSpan.FromMilliseconds(10);

        protected override Task ExecuteAsync(CancellationToken cancellationToken)
        {
            var pass = Interlocked.Increment(ref Passes);
            if (pass >= 2)
            {
                TwoPasses.TrySetResult();
            }

            if (pass <= ThrowFirst)
            {
                throw new InvalidOperationException($"pass {pass} failed");
            }

            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task RunsRepeatedlyUntilCancelled()
    {
        using var cts = new CancellationTokenSource();
        var ticker = new Ticker();
        var run = ticker.RunAsync(cts.Token);

        await ticker.TwoPasses.Task;
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);

        Assert.True(ticker.Passes >= 2);
    }

    /// <summary>
    /// A failed pass does not end the loop — otherwise one network blip means
    /// the cache is never refreshed again, silently, until someone reboots.
    /// </summary>
    [Fact]
    public async Task KeepsGoingAfterAFailedPass()
    {
        using var cts = new CancellationTokenSource();
        var ticker = new Ticker { ThrowFirst = 1 };
        var failures = new List<Exception>();
        ticker.Failed += (_, e) => failures.Add(e);

        var run = ticker.RunAsync(cts.Token);
        await ticker.TwoPasses.Task;
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);

        Assert.Single(failures);
        Assert.True(ticker.Passes >= 2);
    }

    /// <summary>
    /// Cancellation propagates out rather than being treated as a failed pass.
    /// Swallowing it would restart the loop and hang the shutdown it was meant
    /// to obey.
    /// </summary>
    [Fact]
    public async Task CancellationIsNotTreatedAsAFailure()
    {
        using var cts = new CancellationTokenSource();
        var ticker = new Ticker();
        var failures = new List<Exception>();
        ticker.Failed += (_, e) => failures.Add(e);

        var run = ticker.RunAsync(cts.Token);
        await ticker.TwoPasses.Task;
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);

        Assert.Empty(failures);
    }
}
