using System.Diagnostics;
using System.Runtime.InteropServices;

namespace System.Text.Xml.IntegrationBenchmarks;

[StructLayout(LayoutKind.Auto)]
internal readonly record struct BenchmarkWarmup(long Requests, double ElapsedMilliseconds)
{
    internal static async Task<BenchmarkWarmup> RunAsync(
        int minimumRequests,
        int minimumMilliseconds,
        int concurrency,
        Func<Task<(int ResponseBytes, double TtfbMs)>> executeOne)
    {
        long start = Stopwatch.GetTimestamp();
        long requests = 0;
        if (concurrency <= 1)
        {
            while (requests < minimumRequests || NeedsMoreTime(start, minimumMilliseconds))
            {
                await executeOne().ConfigureAwait(false);
                requests++;
            }
        }
        else
        {
            // All workers share one deadline and one minimum count for the whole row.
            long claims = 0;
            var workers = new Task[concurrency];
            for (int i = 0; i < workers.Length; i++)
            {
                workers[i] = Task.Run(async () =>
                {
                    while (Interlocked.Increment(ref claims) <= minimumRequests || NeedsMoreTime(start, minimumMilliseconds))
                    {
                        await executeOne().ConfigureAwait(false);
                    }
                });
            }
            await Task.WhenAll(workers).ConfigureAwait(false);
            // Each worker made one final claim that did not start a request.
            requests = claims - workers.Length;
        }

        return new BenchmarkWarmup(requests, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
    }

    private static bool NeedsMoreTime(long start, int minimumMilliseconds) =>
        minimumMilliseconds > 0 && Stopwatch.GetElapsedTime(start).TotalMilliseconds < minimumMilliseconds;
}
