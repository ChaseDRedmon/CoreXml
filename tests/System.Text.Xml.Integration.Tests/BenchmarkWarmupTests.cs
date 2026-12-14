using System.Diagnostics;
using System.Text.Xml.IntegrationBenchmarks;
using Xunit;

namespace SystemTextXml.Integration.Tests;

public sealed class BenchmarkWarmupTests
{
    [Theory]
    [InlineData(1, 0)]
    [InlineData(1, 13)]
    [InlineData(4, 2)]
    [InlineData(4, 37)]
    public async Task DefaultRunsExactlyTheFixtureCount(int concurrency, int minimum)
    {
        int completed = 0;
        BenchmarkWarmup warmup = await BenchmarkWarmup.RunAsync(minimum, 0, concurrency, async () =>
        {
            await Task.Yield();
            Interlocked.Increment(ref completed);
            return (42, 0);
        });

        Assert.Equal(minimum, completed);
        Assert.Equal(minimum, warmup.Requests);
        Assert.True(warmup.ElapsedMilliseconds >= 0);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public async Task BothMinimumsApplyAndCompletedRequestsAreReported(int concurrency)
    {
        const int minimumMilliseconds = 5;
        int completed = 0;
        long start = Stopwatch.GetTimestamp();
        BenchmarkWarmup warmup = await BenchmarkWarmup.RunAsync(13, minimumMilliseconds, concurrency, async () =>
        {
            await Task.Yield();
            Interlocked.Increment(ref completed);
            return (1, 0);
        });

        Assert.True(Stopwatch.GetElapsedTime(start).TotalMilliseconds >= minimumMilliseconds);
        Assert.True(warmup.ElapsedMilliseconds >= minimumMilliseconds);
        Assert.True(completed >= 13);
        Assert.Equal(completed, warmup.Requests);
    }

    [Fact]
    public async Task ConcurrentWarmupWaitsForEveryOutstandingRequest()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int started = 0;
        Task<BenchmarkWarmup> pending = BenchmarkWarmup.RunAsync(4, 0, 4, async () =>
        {
            if (Interlocked.Increment(ref started) == 4)
                entered.SetResult();
            await release.Task;
            return (1, 0);
        });

        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.False(pending.IsCompleted);
        }
        finally
        {
            release.TrySetResult();
        }

        Assert.Equal(4, (await pending).Requests);
        Assert.Equal(4, started);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public async Task WarmupFailureIsNotReportedAsSuccess(int concurrency)
    {
        var error = new IOException("request failed");
        IOException actual = await Assert.ThrowsAsync<IOException>(() =>
            BenchmarkWarmup.RunAsync(1, 0, concurrency, () => throw error));
        Assert.Same(error, actual);
    }
}
