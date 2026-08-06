using NetVue.Core;
using Xunit;

namespace NetVue.Core.Tests;

public class StartupProgressTests
{
    [Fact]
    public void InitialSnapshot_HasExpectedDefaults()
    {
        var progress = new StartupProgress();
        var snapshot = progress.Snapshot();

        Assert.Equal("Starting…", snapshot.Message);
        Assert.Equal(0, snapshot.Completed);
        Assert.Equal(1, snapshot.Total);
        Assert.False(snapshot.Done);
    }

    [Fact]
    public void SetTotal_UpdatesTotal()
    {
        var progress = new StartupProgress();
        progress.SetTotal(5);
        Assert.Equal(5, progress.Snapshot().Total);
    }

    [Fact]
    public void SetTotal_ClampsToAtLeastOne()
    {
        var progress = new StartupProgress();
        progress.SetTotal(0);
        Assert.Equal(1, progress.Snapshot().Total);
    }

    [Fact]
    public void Report_IncrementsCompletedAndUpdatesMessage()
    {
        var progress = new StartupProgress();
        progress.SetTotal(3);

        progress.Report("Step 1");
        var snapshot = progress.Snapshot();

        Assert.Equal(1, snapshot.Completed);
        Assert.Equal("Step 1", snapshot.Message);
        Assert.False(snapshot.Done);
    }

    [Fact]
    public void Report_MultipleCalls_AccumulateCompleted()
    {
        var progress = new StartupProgress();
        progress.SetTotal(3);

        progress.Report("Step 1");
        progress.Report("Step 2");

        Assert.Equal(2, progress.Snapshot().Completed);
    }

    [Fact]
    public void Report_NeverExceedsTotal()
    {
        var progress = new StartupProgress();
        progress.SetTotal(1);

        progress.Report("a");
        progress.Report("b");
        progress.Report("c");

        Assert.Equal(1, progress.Snapshot().Completed);
    }

    [Fact]
    public void Complete_SetsDoneAndCompletedEqualsTotal()
    {
        var progress = new StartupProgress();
        progress.SetTotal(5);

        progress.Complete();
        var snapshot = progress.Snapshot();

        Assert.True(snapshot.Done);
        Assert.Equal(5, snapshot.Completed);
        Assert.Equal("Ready", snapshot.Message);
    }

    [Fact]
    public void Complete_WithCustomMessage_UsesIt()
    {
        var progress = new StartupProgress();
        progress.Complete("All done");
        Assert.Equal("All done", progress.Snapshot().Message);
    }
}
