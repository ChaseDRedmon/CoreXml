using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text;
using CoreXml.Manufacturing;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Manufacturing.Tests;

public sealed class High3SpillIndexTests
{
    private static int LegacyFnv1aBucket(string id)
    {
        ulong hash = 14695981039346656037UL;
        for (int i = 0; i < id.Length; i++)
        {
            hash ^= id[i];
            hash *= 1099511628211UL;
        }
        return (int)(hash & 31UL);
    }

    private static List<string> GenerateLegacyFnv1aBucket0Ids(int count)
    {
        var ids = new List<string>(count);
        for (int i = 0; ids.Count < count; i++)
        {
            string candidate = string.Concat("fnv_", i.ToString(CultureInfo.InvariantCulture));
            if (LegacyFnv1aBucket(candidate) == 0)
                ids.Add(candidate);
        }
        return ids;
    }

    [Test]
    public void LegacyFnv1aBucket0Collisions_AreRandomizedAcrossBuckets_IndexedFast_AndRejectDuplicates()
    {
        List<string> ids = GenerateLegacyFnv1aBucket0Ids(1500);
        string spillDir = Path.Combine(Path.GetTempPath(), "stx-high3-fnv-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(spillDir);
        try
        {
            var sb = new StringBuilder(ids.Count * 40);
            sb.Append("<uos><data>");
            for (int i = 0; i < ids.Count; i++)
            {
                string nextRef = i + 1 < ids.Count ? $"<r ref=\"{ids[i + 1]}\"/>" : string.Empty;
                sb.Append(CultureInfo.InvariantCulture, $"<part id=\"{ids[i]}\">{nextRef}</part>");
            }
            sb.Append("</data></uos>");

            byte[] utf8 = Encoding.UTF8.GetBytes(sb.ToString());
            using (var ms = new MemoryStream(utf8))
            using (StepXmlIndex index = StepXmlReader.ReadStpx(ms, new StepXmlReaderOptions
            {
                InMemoryRefThreshold = 32,
                SpillDirectory = spillDir,
            }))
            {
                index.HasSpilled.ShouldBeTrue();
                index.EntityCount.ShouldBe(ids.Count);

                // Verify randomized per-instance hashing distributes legacy FNV-1a bucket-0 IDs across many buckets + .idx files.
                string[] binFiles = Directory.GetFiles(spillDir, "*.bin", SearchOption.AllDirectories);
                string[] idxFiles = Directory.GetFiles(spillDir, "*.idx", SearchOption.AllDirectories);
                (binFiles.Length >= 20).ShouldBeTrue($"Expected randomized spread across >= 20 buckets, got {binFiles.Length}.");
                idxFiles.Length.ShouldBe(binFiles.Length);

                var sw = Stopwatch.StartNew();
                for (int i = 0; i < ids.Count; i++)
                {
                    index.TryGetEntity(ids[i], out StepEntityInfo? info).ShouldBeTrue();
                    info!.EntityType.ShouldBe("part");
                }
                index.TryGetEntity("fnv_missing_id", out _).ShouldBeFalse();
                sw.Stop();
                (sw.Elapsed < TimeSpan.FromSeconds(5)).ShouldBeTrue($"Indexed lookups took too long: {sw.Elapsed}");

                // Traverse a 200-edge chain at the tail of the FNV-1a bucket-0 collision set.
                StepGraphTraversalResult trav = index.TraverseReferences(ids[ids.Count - 201], maxDepth: 200, maxVisits: 500);
                trav.NodesVisited.ShouldBe(201);
                trav.EdgesTraversed.ShouldBe(200);
                trav.MaxDepthReached.ShouldBe(200);
            }

            Directory.EnumerateFileSystemEntries(spillDir).ShouldBeEmpty();

            // Duplicate ID inside legacy FNV-1a bucket-0 set still fails closed with MFG_STEP_DUPLICATE_ID.
            var dupSb = new StringBuilder();
            dupSb.Append("<uos><data>");
            for (int i = 0; i < 100; i++)
                dupSb.Append(CultureInfo.InvariantCulture, $"<part id=\"{ids[i]}\"/>");
            dupSb.Append(CultureInfo.InvariantCulture, $"<part id=\"{ids[0]}\"/>");
            dupSb.Append("</data></uos>");

            using var dupMs = new MemoryStream(Encoding.UTF8.GetBytes(dupSb.ToString()));
            ManufacturingException dupEx = ShouldlyTestExtensions.ShouldThrowExact<ManufacturingException>(() =>
                StepXmlReader.ReadStpx(dupMs, new StepXmlReaderOptions
                {
                    InMemoryRefThreshold = 16,
                    SpillDirectory = spillDir,
                }));
            dupEx.FailureKind.ShouldBe(ManufacturingFailureKind.DuplicateElement);
            dupEx.FailureCode.ShouldBe("MFG_STEP_DUPLICATE_ID");
            Directory.EnumerateFileSystemEntries(spillDir).ShouldBeEmpty();
        }
        finally
        {
            if (Directory.Exists(spillDir))
                Directory.Delete(spillDir, recursive: true);
        }
    }

    [Test]
    public void OversizedBucket_TriggersRecursiveDiskSubPartitioning_AndDeterministicCleanup()
    {
        // 145,000 entities across 32 top-level buckets averages ~4,531 per bucket (> maxPartitionRecords = 4,096),
        // guaranteeing recursive disk sub-partitioning during Complete().
        const int entityCount = 145_000;
        string spillDir = Path.Combine(Path.GetTempPath(), "stx-high3-subpart-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(spillDir);
        try
        {
            var sb = new StringBuilder(entityCount * 18);
            sb.Append("<uos><data>");
            for (int i = 0; i < entityCount; i++)
                sb.Append(CultureInfo.InvariantCulture, $"<p id=\"e{i}\"/>");
            sb.Append("</data></uos>");

            byte[] utf8 = Encoding.UTF8.GetBytes(sb.ToString());
            using (var ms = new MemoryStream(utf8))
            using (StepXmlIndex index = StepXmlReader.ReadStpx(ms, new StepXmlReaderOptions
            {
                InMemoryRefThreshold = 128,
                SpillDirectory = spillDir,
            }))
            {
                index.HasSpilled.ShouldBeTrue();
                index.EntityCount.ShouldBe(entityCount);

                // Sub-partitioning produces > 32 leaf .bin files and matching .idx files.
                string[] binFiles = Directory.GetFiles(spillDir, "*.bin", SearchOption.AllDirectories);
                string[] idxFiles = Directory.GetFiles(spillDir, "*.idx", SearchOption.AllDirectories);
                (binFiles.Length > 32).ShouldBeTrue($"Expected sub-partitioned leaf buckets (> 32), got {binFiles.Length}.");
                idxFiles.Length.ShouldBe(binFiles.Length);
                index.SpillFileCount.ShouldBe(binFiles.Length + idxFiles.Length);

                // Verify O(1) indexed lookups across sub-partitioned leaves.
                for (int i = 0; i < entityCount; i += 1_000)
                {
                    string id = string.Concat("e", i.ToString(CultureInfo.InvariantCulture));
                    index.TryGetEntity(id, out StepEntityInfo? entity).ShouldBeTrue();
                    entity!.Id.ShouldBe(id);
                    entity.EntityType.ShouldBe("p");
                }

                index.TryGetEntity($"e{entityCount - 1}", out StepEntityInfo? last).ShouldBeTrue();
                last!.Id.ShouldBe($"e{entityCount - 1}");
                index.TryGetEntity("e_nonexistent", out _).ShouldBeFalse();

                // Bounded LRU handle cache must cap open leaf pairs at <= 16 (<= 32 OS FDs) despite > 32 leaf files.
                FieldInfo cacheField = typeof(StepXmlIndex).GetField("_openHandleCache", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var cache = (ICollection)cacheField.GetValue(index)!;
                (cache.Count > 0 && cache.Count <= 16).ShouldBeTrue($"Expected 1..16 open leaf handle pairs, got {cache.Count}.");
            }

            Directory.EnumerateFileSystemEntries(spillDir).ShouldBeEmpty();
        }
        finally
        {
            if (Directory.Exists(spillDir))
                Directory.Delete(spillDir, recursive: true);
        }
    }

    [Test]
    public async Task ConcurrentDispose_IsThreadSafeAndDeletesSpillFilesDeterministically()
    {
        string spillDir = Path.Combine(Path.GetTempPath(), "stx-high3-cdisp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(spillDir);
        try
        {
            var sb = new StringBuilder();
            sb.Append("<uos><data>");
            for (int i = 0; i < 400; i++)
                sb.Append(CultureInfo.InvariantCulture, $"<p id=\"d{i}\"/>");
            sb.Append("</data></uos>");

            using var ms = new MemoryStream(Encoding.UTF8.GetBytes(sb.ToString()));
            StepXmlIndex index = StepXmlReader.ReadStpx(ms, new StepXmlReaderOptions
            {
                InMemoryRefThreshold = 16,
                SpillDirectory = spillDir,
            });

            // Warm the bounded LRU handle cache across all 32 buckets.
            for (int i = 0; i < 400; i++)
                index.TryGetEntity($"d{i}", out _).ShouldBeTrue();

            using var gate = new ManualResetEventSlim(false);
            var tasks = new Task[16];
            for (int t = 0; t < tasks.Length; t++)
            {
                tasks[t] = Task.Run(() =>
                {
                    gate.Wait();
                    index.Dispose();
                });
            }

            gate.Set();
            await Task.WhenAll(tasks);

            index.SpillFileCount.ShouldBe(0);
            ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => index.TryGetEntity("d0", out _));
            Directory.EnumerateFileSystemEntries(spillDir).ShouldBeEmpty();
        }
        finally
        {
            if (Directory.Exists(spillDir))
                Directory.Delete(spillDir, recursive: true);
        }
    }

    [Test]
    public void FailedLazyComplete_RecordsTerminalFailure_AndSubsequentTryGetEntityFailsClosed()
    {
        string spillDir = Path.Combine(Path.GetTempPath(), "stx-high3-lazyfail-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(spillDir);
        try
        {
            ConstructorInfo ctor = typeof(StepXmlIndex).GetConstructor(
                BindingFlags.Instance | BindingFlags.NonPublic,
                binder: null,
                [typeof(int), typeof(string), typeof(bool), typeof(long)],
                modifiers: null)!;
            MethodInfo addMethod = typeof(StepXmlIndex).GetMethod("Add", BindingFlags.Instance | BindingFlags.NonPublic)!;

            using var index = (StepXmlIndex)ctor.Invoke([4, spillDir, true, 64L * 1024 * 1024]);
            for (int i = 0; i < 10; i++)
                addMethod.Invoke(index, [new StepEntityInfo($"id{i}", "part", Array.Empty<string>())]);
            // Add duplicate after spill so lazy Complete() fails during TryGetEntity.
            addMethod.Invoke(index, [new StepEntityInfo("id0", "part", Array.Empty<string>())]);

            ManufacturingException first = ShouldlyTestExtensions.ShouldThrowExact<ManufacturingException>(() => index.TryGetEntity("id1", out _));
            first.FailureKind.ShouldBe(ManufacturingFailureKind.DuplicateElement);
            first.FailureCode.ShouldBe("MFG_STEP_DUPLICATE_ID");

            // Second call must STILL fail closed instead of silently returning false.
            ManufacturingException second = ShouldlyTestExtensions.ShouldThrowExact<ManufacturingException>(() => index.TryGetEntity("id1", out _));
            second.FailureKind.ShouldBe(ManufacturingFailureKind.DuplicateElement);
            second.FailureCode.ShouldBe("MFG_STEP_DUPLICATE_ID");

            Directory.EnumerateFileSystemEntries(spillDir).ShouldBeEmpty();
        }
        finally
        {
            if (Directory.Exists(spillDir))
                Directory.Delete(spillDir, recursive: true);
        }
    }

    [Test]
    public void CorruptExtraRecordInSpillBucket_FailsClosedWithSpillCorrupt()
    {
        string spillDir = Path.Combine(Path.GetTempPath(), "stx-high3-corrupt-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(spillDir);
        try
        {
            ConstructorInfo ctor = typeof(StepXmlIndex).GetConstructor(
                BindingFlags.Instance | BindingFlags.NonPublic,
                binder: null,
                [typeof(int), typeof(string), typeof(bool), typeof(long)],
                modifiers: null)!;
            MethodInfo addMethod = typeof(StepXmlIndex).GetMethod("Add", BindingFlags.Instance | BindingFlags.NonPublic)!;

            using var index = (StepXmlIndex)ctor.Invoke([4, spillDir, true, 64L * 1024 * 1024]);
            for (int i = 0; i < 64; i++)
                addMethod.Invoke(index, [new StepEntityInfo($"rec{i}", "part", Array.Empty<string>())]);

            // Flush bucket writers and tamper with one bucket file by appending a duplicate copy of its own bytes
            // so actual record count exceeds _bucketCounts[b].
            FieldInfo writersField = typeof(StepXmlIndex).GetField("_bucketWriters", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var writers = (FileStream?[]?)writersField.GetValue(index);
            writers.ShouldNotBeNull();
            string? targetPath = null;
            for (int i = 0; i < writers!.Length; i++)
            {
                if (writers[i] is not null)
                {
                    targetPath ??= writers[i]!.Name;
                    writers[i]!.Flush();
                    writers[i]!.Dispose();
                    writers[i] = null;
                }
            }
            targetPath.ShouldNotBeNull();

            byte[] existing = File.ReadAllBytes(targetPath!);
            using (var appendStream = new FileStream(targetPath!, FileMode.Append, FileAccess.Write, FileShare.None))
                appendStream.Write(existing);

            ManufacturingException ex1 = ShouldlyTestExtensions.ShouldThrowExact<ManufacturingException>(() => index.TryGetEntity("rec0", out _));
            ex1.FailureKind.ShouldBe(ManufacturingFailureKind.SpillIoFailure);
            ex1.FailureCode.ShouldBe("MFG_STEP_SPILL_CORRUPT");

            ManufacturingException ex2 = ShouldlyTestExtensions.ShouldThrowExact<ManufacturingException>(() => index.TryGetEntity("rec0", out _));
            ex2.FailureKind.ShouldBe(ManufacturingFailureKind.SpillIoFailure);
            ex2.FailureCode.ShouldBe("MFG_STEP_SPILL_CORRUPT");
        }
        finally
        {
            if (Directory.Exists(spillDir))
                Directory.Delete(spillDir, recursive: true);
        }
    }

    [Test]
    public void IterativeTraversal_SupportsMaxDepth1024_DetectsDeepCycles_AndCleansSpillFilesOnDispose()
    {
        const int depth = 1024;
        string spillDir = Path.Combine(Path.GetTempPath(), "stx-high3-deep-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(spillDir);
        try
        {
            var sb = new StringBuilder((depth + 1) * 40);
            sb.Append("<uos><data>");
            for (int i = 0; i <= depth; i++)
            {
                string nextRef = i < depth ? $"<r ref=\"n{i + 1}\"/>" : string.Empty;
                sb.Append(CultureInfo.InvariantCulture, $"<n id=\"n{i}\">{nextRef}</n>");
            }
            sb.Append("</data></uos>");

            using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(sb.ToString())))
            using (StepXmlIndex index = StepXmlReader.ReadStpx(ms, new StepXmlReaderOptions
            {
                InMemoryRefThreshold = 32,
                SpillDirectory = spillDir,
            }))
            {
                index.HasSpilled.ShouldBeTrue();
                Directory.EnumerateFileSystemEntries(spillDir).ShouldNotBeEmpty();

                StepGraphTraversalResult res = index.TraverseReferences("n0", maxDepth: 1024, maxVisits: 5_000);
                res.NodesVisited.ShouldBe(depth + 1);
                res.EdgesTraversed.ShouldBe(depth);
                res.MaxDepthReached.ShouldBe(depth);

                ManufacturingException depthEx = ShouldlyTestExtensions.ShouldThrowExact<ManufacturingException>(() =>
                    index.TraverseReferences("n0", maxDepth: 1023, maxVisits: 5_000));
                depthEx.FailureKind.ShouldBe(ManufacturingFailureKind.GraphAmplificationLimitExceeded);
                depthEx.FailureCode.ShouldBe("MFG_STEP_MAX_DEPTH");
            }

            Directory.EnumerateFileSystemEntries(spillDir).ShouldBeEmpty();

            // Deep cycle at depth 900 -> 500 detected without stack overflow.
            var cycleSb = new StringBuilder();
            cycleSb.Append("<uos><data>");
            for (int i = 0; i < 900; i++)
                cycleSb.Append(CultureInfo.InvariantCulture, $"<n id=\"c{i}\"><r ref=\"c{i + 1}\"/></n>");
            cycleSb.Append("<n id=\"c900\"><r ref=\"c500\"/></n></data></uos>");

            using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(cycleSb.ToString())))
            using (StepXmlIndex idx = StepXmlReader.ReadStpx(ms, new StepXmlReaderOptions
            {
                InMemoryRefThreshold = 32,
                SpillDirectory = spillDir,
            }))
            {
                ManufacturingException cycleEx = ShouldlyTestExtensions.ShouldThrowExact<ManufacturingException>(() =>
                    idx.TraverseReferences("c0", maxDepth: 1024, maxVisits: 5_000));
                cycleEx.FailureKind.ShouldBe(ManufacturingFailureKind.CyclicReferenceDetected);
                cycleEx.FailureCode.ShouldBe("MFG_STEP_CYCLE");
            }

            Directory.EnumerateFileSystemEntries(spillDir).ShouldBeEmpty();
        }
        finally
        {
            if (Directory.Exists(spillDir))
                Directory.Delete(spillDir, recursive: true);
        }
    }
}
