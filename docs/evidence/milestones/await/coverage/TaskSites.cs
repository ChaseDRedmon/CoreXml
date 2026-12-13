// Only compiled in a disposable diagnostic copy. Preserve the precise Task type.
namespace System.Text.Xml;

internal static class TaskSites
{
    private static readonly int[] Counts = new int[50];

    internal static T Observe<T>(T task, int site) where T : Task
    {
        bool completed = task.IsCompleted;
        Interlocked.Increment(ref Counts[site * 2 + (completed ? 0 : 1)]);
        return task;
    }

    internal static int[] Snapshot() => (int[])Counts.Clone();
}
