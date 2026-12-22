using TgChannelBackup.Core;
using Xunit;

namespace TgChannelBackup.Core.Tests;

public class BackupRunStatsTests
{
    [Fact]
    public void Counters_Start_At_Zero()
    {
        var stats = new BackupRunStats();

        Assert.Equal(0, stats.Processed);
        Assert.Equal(0, stats.Written);
        Assert.Equal(0, stats.Mismatches);
        Assert.Equal(0, stats.Errors);
        Assert.Equal(0, stats.RetriedSuccess);
        Assert.Equal(0, stats.PendingRetries);
        Assert.Equal(0, stats.PendingRecovered);
    }

    [Fact]
    public void Increments_From_Parallel_Threads_Are_Thread_Safe()
    {
        const int iterations = 10_000;
        var stats = new BackupRunStats();

        Parallel.For(0, iterations, _ =>
        {
            stats.AddProcessed();
            stats.AddWritten();
            stats.AddMismatches();
            stats.AddErrors();
            stats.AddRetriedSuccess();
            stats.AddPendingRetries();
            stats.AddPendingRecovered();
        });

        Assert.Equal(iterations, stats.Processed);
        Assert.Equal(iterations, stats.Written);
        Assert.Equal(iterations, stats.Mismatches);
        Assert.Equal(iterations, stats.Errors);
        Assert.Equal(iterations, stats.RetriedSuccess);
        Assert.Equal(iterations, stats.PendingRetries);
        Assert.Equal(iterations, stats.PendingRecovered);
    }
}
