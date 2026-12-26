using System.Diagnostics;
using CoreXml.IntegrationBenchmarks;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Integration.Tests;

public sealed class BenchmarkWarmupTests
{
    [TestCase(1,0)]
    [TestCase(1,13)]
    [TestCase(4,2)]
    [TestCase(4,37)]
    public async Task DefaultRunsExactlyTheFixtureCount(int concurrency, int minimum)
    {
        int completed = 0;
        BenchmarkWarmup warmup = await BenchmarkWarmup.RunAsync(minimum, 0, concurrency, async () =>
        {
            await Task.Yield();
            Interlocked.Increment(ref completed);
            return (42, 0);
        });

        completed.ShouldBe(minimum);
        warmup.Requests.ShouldBe(minimum);
        (warmup.ElapsedMilliseconds >= 0).ShouldBeTrue();
    }
    [TestCase(1)]
    [TestCase(4)]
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

        (Stopwatch.GetElapsedTime(start).TotalMilliseconds >= minimumMilliseconds).ShouldBeTrue();
        (warmup.ElapsedMilliseconds >= minimumMilliseconds).ShouldBeTrue();
        (completed >= 13).ShouldBeTrue();
        warmup.Requests.ShouldBe(completed);
    }

    [Test]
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
            pending.IsCompleted.ShouldBeFalse();
        }
        finally
        {
            release.TrySetResult();
        }

        (await pending).Requests.ShouldBe(4);
        started.ShouldBe(4);
    }
    [TestCase(1)]
    [TestCase(4)]
    public async Task WarmupFailureIsNotReportedAsSuccess(int concurrency)
    {
        var error = new IOException("request failed");
        IOException actual = await ShouldlyTestExtensions.ShouldThrowExactAsync<IOException>(() =>
            BenchmarkWarmup.RunAsync(1, 0, concurrency, () => throw error));
        actual.ShouldBeSameAs(error);
    }
}
