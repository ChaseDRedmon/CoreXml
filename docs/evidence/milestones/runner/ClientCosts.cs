// This code is compiled only in the component measurement process.
namespace System.Text.Xml.CoreWCF.Tests;

internal static class ClientCosts
{
    internal const int WriteCall = 0, ReadCall = 1, ReadStaging = 2, WriteArray = 3,
        WriteCopy = 4, TreeLoad = 5, Request = 6, Reply = 7;
    private static readonly long[] Totals = new long[8];
    private static readonly int[] Counts = new int[8];

    internal static void Reset()
    {
        Array.Clear(Totals);
        Array.Clear(Counts);
    }

    internal static void Record(int index, long value)
    {
        Interlocked.Add(ref Totals[index], value);
        Interlocked.Increment(ref Counts[index]);
    }

    internal static void Print()
    {
        for (int i = 0; i < Totals.Length; i++)
            Console.WriteLine($"cost,{i},{Counts[i]},{Totals[i]}");
    }

    // A scope never spans an await.
    internal readonly struct Counter(int index) : IDisposable
    {
        private readonly long _start = GC.GetAllocatedBytesForCurrentThread();

        public void Dispose() => Record(index, GC.GetAllocatedBytesForCurrentThread() - _start);
    }
}
