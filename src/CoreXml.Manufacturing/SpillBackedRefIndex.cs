using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using CoreXml.Internal;
using Microsoft.Win32.SafeHandles;

namespace CoreXml.Manufacturing;

/// <summary>Metadata extracted for a single STEP-XML entity element inside <c>&lt;uos&gt;</c>.</summary>
public sealed record StepEntityInfo(string Id, string EntityType, IReadOnlyList<string> References);

/// <summary>Header metadata extracted from a STEP-XML AP242 <c>&lt;header&gt;</c> section.</summary>
public sealed record StepXmlHeader(
    string? Name,
    string? TimeStamp,
    string? Author,
    string? Organization,
    string? PreprocessorVersion,
    string? OriginatingSystem,
    string? Authorization);

/// <summary>Outcome of traversing a STEP-XML <c>id</c>/<see langword="ref"/> subgraph with cycle and diamond-DAG guards.</summary>
public sealed record StepGraphTraversalResult(int NodesVisited, int EdgesTraversed, int MaxDepthReached);

/// <summary>
/// Bounded-heap, optionally disk-spilled <c>id</c>/<see langword="ref"/> graph index produced by <see cref="StepXmlReader"/>.
/// Temporary spill files are deleted deterministically on <see cref="Dispose"/>.
/// </summary>
public sealed class StepXmlIndex : IDisposable
{
    private const int BucketBits = 5;
    private const int BucketCount = 1 << BucketBits; // 32
    private const int BucketMask = BucketCount - 1;
    private const int MinMaxPartitionRecords = 4096;
    private const int MaxSubPartitionDepth = 11; // 12 * 5 = 60 independent hash bits
    private const int IndexSlotBytes = 16; // ulong hash64 (8) + long recordOffset (8)
    private const long EmptySlotOffset = -1L;
    private const int IndexWriteChunkBytes = 64 * 1024; // multiple of 16
    private const int MaxOpenLeafHandlePairs = 16; // <= 32 OS file descriptors total

    private readonly int _inMemoryThreshold;
    private readonly long _maxSpillBytes;
    private readonly string? _configuredSpillDirectory;
    private readonly bool _privacySafe;
    private readonly ulong _hashSeed;
    private readonly Dictionary<string, StepEntityInfo> _inMemory;
    private readonly long[] _bucketCounts = new long[BucketCount];
    private readonly Lock _completeLock = new();
    private readonly Lock _handleLock = new();
    private readonly List<LeafHandleEntry> _openHandleCache = [with(MaxOpenLeafHandlePairs)];

    private string? _spillRunDirectory;
    private string? _pendingCleanupDir;
    private FileStream?[]? _bucketWriters;
    private PartitionNode?[]? _partitions;
    private int _nextSubFileId;
    private bool _spilled;
    private long _spillBytesWritten;
    private int _spillFileCount;
    private long _entityCount;
    private long _referenceCount;
    private bool _sealed;
    private bool _completionFailed;
    private ManufacturingFailureKind _completionFailureKind;
    private string? _completionFailureCode;
    private string? _completionFailureMessage;
    private int _disposed;

    internal StepXmlIndex(
        int inMemoryThreshold,
        string? configuredSpillDirectory,
        bool privacySafe,
        long maxSpillBytes = 1L * 1024 * 1024 * 1024)
    {
        _inMemoryThreshold = inMemoryThreshold;
        _maxSpillBytes = maxSpillBytes;
        _configuredSpillDirectory = configuredSpillDirectory;
        _privacySafe = privacySafe;

        StackBuffer8<byte> seedStorage = default;
        Span<byte> seedSpan = seedStorage.AsSpan();
        RandomNumberGenerator.Fill(seedSpan);
        _hashSeed = BinaryPrimitives.ReadUInt64LittleEndian(seedSpan);

        _inMemory = new Dictionary<string, StepEntityInfo>(Math.Min(inMemoryThreshold, 1024), StringComparer.Ordinal);
    }

    /// <summary>Gets the STEP-XML header metadata, if present.</summary>
    public StepXmlHeader? Header { get; internal set; }

    /// <summary>Gets the namespace URI declared on the root <c>&lt;uos&gt;</c> element (empty when unqualified).</summary>
    public string UosNamespaceUri { get; internal set; } = string.Empty;

    /// <summary>Gets the total number of indexed entities.</summary>
    public long EntityCount => _entityCount;

    /// <summary>Gets the total number of <see langword="ref"/> edges recorded across all indexed entities.</summary>
    public long ReferenceCount => _referenceCount;

    /// <summary>Gets a value indicating whether the index spilled to temporary disk bucket files.</summary>
    public bool HasSpilled => _spilled;

    /// <summary>Gets the total number of bytes written to temporary spill files.</summary>
    public long SpillBytesWritten => _spillBytesWritten;

    /// <summary>Gets the number of temporary spill bucket files created (zero until spilled or after disposal).</summary>
    public int SpillFileCount => IsDisposed ? 0 : Volatile.Read(ref _spillFileCount);

    private bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    internal void Add(StepEntityInfo entity)
    {
        if (!_spilled)
        {
            if (!_inMemory.TryAdd(entity.Id, entity))
            {
                throw ManufacturingDiagnostics.Create(
                    ManufacturingFailureKind.DuplicateElement,
                    "MFG_STEP_DUPLICATE_ID",
                    "STEP-XML document contains a duplicate entity id.",
                    _privacySafe);
            }

            _entityCount++;
            _referenceCount += entity.References.Count;

            if (_inMemory.Count >= _inMemoryThreshold)
                SpillToDisk();

            return;
        }

        WriteToBucket(entity);
        _entityCount++;
        _referenceCount += entity.References.Count;
    }

    internal void Complete()
    {
        lock (_completeLock)
        {
            if (_completionFailed)
                ThrowTerminalCompletionFailure();
            if (_sealed)
                return;

            if (!_spilled || _bucketWriters is null)
            {
                Volatile.Write(ref _sealed, true);
                return;
            }

            long maxPartitionRecords = Math.Max((long)_inMemoryThreshold, MinMaxPartitionRecords);
            var builtPartitions = new PartitionNode?[BucketCount];

            // Verify exact duplicate-ID freedom and build O(1) on-disk open-addressed hash-offset indexes
            // one bounded leaf partition at a time (peak RAM strictly O(maxPartitionRecords)).
            var seen = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                FileStream?[]? writers = Interlocked.Exchange(ref _bucketWriters, null);
                if (writers is not null)
                {
                    IOException? firstDisposeError = null;
                    for (int i = 0; i < writers.Length; i++)
                    {
                        FileStream? writer = Interlocked.Exchange(ref writers[i], null);
                        if (writer is null)
                            continue;
                        try
                        {
                            writer.Dispose();
                        }
                        catch (IOException ex)
                        {
                            firstDisposeError ??= ex;
                        }
                    }

                    if (firstDisposeError is not null)
                        ExceptionDispatchInfo.Capture(firstDisposeError).Throw();
                }

                for (int b = 0; b < BucketCount; b++)
                {
                    if (_bucketCounts[b] == 0)
                        continue;

                    string path = GetBucketPath(b);
                    builtPartitions[b] = FinalizePartition(path, _bucketCounts[b], level: 0, maxPartitionRecords, seen);
                }

                Volatile.Write(ref _partitions, builtPartitions);
                Volatile.Write(ref _sealed, true);
            }
            catch (ManufacturingException ex)
            {
                RecordCompletionFailure(ex.FailureKind, ex.FailureCode, "STEP-XML disk spill index failed to finalize.");
                CleanupSpillFiles();
                throw;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                RecordCompletionFailure(ManufacturingFailureKind.SpillIoFailure, "MFG_STEP_SPILL_READ_IO", "Failed to finalize STEP-XML disk spill store.");
                CleanupSpillFiles();
                throw ManufacturingDiagnostics.Create(
                    ManufacturingFailureKind.SpillIoFailure,
                    "MFG_STEP_SPILL_READ_IO",
                    "Failed to finalize STEP-XML disk spill store.",
                    _privacySafe,
                    ex);
            }
            catch
            {
                RecordCompletionFailure(ManufacturingFailureKind.SpillIoFailure, "MFG_STEP_SPILL_FINALIZE_FAILED", "Failed to finalize STEP-XML disk spill store.");
                CleanupSpillFiles();
                throw;
            }
        }
    }

    private void RecordCompletionFailure(ManufacturingFailureKind kind, string code, string message)
    {
        _completionFailureKind = kind;
        _completionFailureCode = code;
        _completionFailureMessage = message;
        Volatile.Write(ref _completionFailed, true);
        Volatile.Write(ref _sealed, true);
    }

    private void ThrowTerminalCompletionFailure()
    {
        throw ManufacturingDiagnostics.Create(
            _completionFailureKind == default ? ManufacturingFailureKind.SpillIoFailure : _completionFailureKind,
            _completionFailureCode ?? "MFG_STEP_SPILL_FINALIZE_FAILED",
            _completionFailureMessage ?? "STEP-XML disk spill index failed to finalize.",
            _privacySafe);
    }

    private PartitionNode FinalizePartition(
        string dataPath,
        long recordCount,
        int level,
        long maxPartitionRecords,
        HashSet<string> seen)
    {
        if (recordCount > maxPartitionRecords && level < MaxSubPartitionDepth)
            return SubPartitionAndFinalize(dataPath, level, maxPartitionRecords, seen);

        return BuildIndexedLeafPartition(dataPath, recordCount, seen);
    }

    private PartitionNode SubPartitionAndFinalize(
        string dataPath,
        int level,
        long maxPartitionRecords,
        HashSet<string> seen)
    {
        int nextLevel = level + 1;
        int shift = nextLevel * BucketBits;

        var childWriters = new FileStream?[BucketCount];
        var childPaths = new string?[BucketCount];
        var childCounts = new long[BucketCount];
        IOException? firstDisposeError = null;

        try
        {
            using (var fs = new FileStream(dataPath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536))
            {
                string? prevId = null;
                while (fs.Position < fs.Length)
                {
                    StepEntityInfo item = ReadRecord(fs, _privacySafe);
                    if (prevId is not null && string.Equals(item.Id, prevId, StringComparison.Ordinal))
                    {
                        throw ManufacturingDiagnostics.Create(
                            ManufacturingFailureKind.DuplicateElement,
                            "MFG_STEP_DUPLICATE_ID",
                            "STEP-XML document contains a duplicate entity id.",
                            _privacySafe);
                    }
                    prevId = item.Id;

                    ulong hash64 = ComputeHash64(item.Id);
                    int sub = (int)((hash64 >> shift) & BucketMask);
                    FileStream? writer = childWriters[sub];
                    if (writer is null)
                    {
                        string subPath = GetNextSubPartitionPath();
                        childPaths[sub] = subPath;
                        writer = new FileStream(subPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 32768);
                        childWriters[sub] = writer;
                        _spillFileCount++;
                    }

                    long written = WriteRecord(writer, item);
                    AccountSpillBytes(written);
                    childCounts[sub]++;
                }
            }
        }
        finally
        {
            for (int i = 0; i < childWriters.Length; i++)
            {
                FileStream? writer = childWriters[i];
                childWriters[i] = null;
                if (writer is null)
                    continue;
                try
                {
                    writer.Dispose();
                }
                catch (IOException ex)
                {
                    firstDisposeError ??= ex;
                }
            }
        }

        if (firstDisposeError is not null)
            ExceptionDispatchInfo.Capture(firstDisposeError).Throw();

        // Parent bucket file has been completely redistributed into sub-buckets; delete it to bound disk usage.
        try
        {
            File.Delete(dataPath);
            if (_spillFileCount > 0)
                _spillFileCount--;
        }
        catch (IOException)
        {
            // Best-effort removal; entire spill run directory is removed on Dispose().
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort removal; entire spill run directory is removed on Dispose().
        }

        var node = new PartitionNode
        {
            Children = new PartitionNode?[BucketCount],
        };
        for (int sub = 0; sub < BucketCount; sub++)
        {
            if (childCounts[sub] == 0)
                continue;
            node.Children[sub] = FinalizePartition(childPaths[sub]!, childCounts[sub], nextLevel, maxPartitionRecords, seen);
        }
        return node;
    }

    private PartitionNode BuildIndexedLeafPartition(string dataPath, long recordCount, HashSet<string> seen)
    {
        if (recordCount <= 0 || recordCount > int.MaxValue / 4)
        {
            throw ManufacturingDiagnostics.Create(
                ManufacturingFailureKind.LimitExceeded,
                "MFG_STEP_SPILL_LIMIT",
                "STEP-XML disk spill partition exceeded maximum indexable capacity.",
                _privacySafe);
        }

        ulong minSlots = (ulong)Math.Max(4L, recordCount * 2L);
        ulong roundedSlots = BitOperations.RoundUpToPowerOf2(minSlots);
        if (roundedSlots > int.MaxValue / 2)
        {
            throw ManufacturingDiagnostics.Create(
                ManufacturingFailureKind.LimitExceeded,
                "MFG_STEP_SPILL_LIMIT",
                "STEP-XML disk spill index exceeded maximum slot capacity.",
                _privacySafe);
        }

        int slotCount = (int)roundedSlots;
        long idxBytes = checked((long)slotCount * IndexSlotBytes);
        AccountSpillBytes(idxBytes);

        ulong slotMask = (ulong)(slotCount - 1);
        ulong[]? slotHashes = null;
        long[]? slotOffsets = null;
        long dataLength;
        string idxPath = dataPath + ".idx";

        try
        {
            slotHashes = ArrayPool<ulong>.Shared.Rent(slotCount);
            slotOffsets = ArrayPool<long>.Shared.Rent(slotCount);
            slotHashes.AsSpan(0, slotCount).Clear();
            slotOffsets.AsSpan(0, slotCount).Fill(EmptySlotOffset);
            seen.Clear();

            long recordsRead = 0;
            using (var fs = new FileStream(dataPath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536))
            {
                dataLength = fs.Length;
                while (fs.Position < dataLength)
                {
                    if (++recordsRead > recordCount)
                    {
                        throw ManufacturingDiagnostics.Create(
                            ManufacturingFailureKind.SpillIoFailure,
                            "MFG_STEP_SPILL_CORRUPT",
                            "STEP-XML spill store contained more records than expected.",
                            _privacySafe);
                    }

                    long recordOffset = fs.Position;
                    StepEntityInfo item = ReadRecord(fs, _privacySafe);
                    if (!seen.Add(item.Id))
                    {
                        throw ManufacturingDiagnostics.Create(
                            ManufacturingFailureKind.DuplicateElement,
                            "MFG_STEP_DUPLICATE_ID",
                            "STEP-XML document contains a duplicate entity id.",
                            _privacySafe);
                    }

                    ulong hash64 = ComputeHash64(item.Id);
                    int slotIdx = (int)(ComputeSlotHash(hash64) & slotMask);
                    bool placed = false;
                    for (int probes = 0; probes < slotCount; probes++)
                    {
                        if (slotOffsets[slotIdx] == EmptySlotOffset)
                        {
                            slotHashes[slotIdx] = hash64;
                            slotOffsets[slotIdx] = recordOffset;
                            placed = true;
                            break;
                        }
                        slotIdx = (slotIdx + 1) & (slotCount - 1);
                    }

                    if (!placed)
                    {
                        throw ManufacturingDiagnostics.Create(
                            ManufacturingFailureKind.SpillIoFailure,
                            "MFG_STEP_SPILL_CORRUPT",
                            "STEP-XML spill index table overflowed unexpectedly.",
                            _privacySafe);
                    }
                }
            }

            WriteIndexFile(idxPath, slotHashes, slotOffsets, slotCount);
            _spillFileCount++;
        }
        finally
        {
            seen.Clear();
            if (slotHashes is not null)
                ArrayPool<ulong>.Shared.Return(slotHashes, clearArray: true);
            if (slotOffsets is not null)
                ArrayPool<long>.Shared.Return(slotOffsets, clearArray: true);
        }

        return new PartitionNode
        {
            DataPath = dataPath,
            IndexPath = idxPath,
            DataLength = dataLength,
            SlotCount = slotCount,
            SlotMask = slotMask,
        };
    }

    private static void WriteIndexFile(string idxPath, ulong[] slotHashes, long[] slotOffsets, int slotCount)
    {
        byte[] chunk = ArrayPool<byte>.Shared.Rent(IndexWriteChunkBytes);
        try
        {
            using var idxStream = new FileStream(idxPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, IndexWriteChunkBytes);
            int slotsPerChunk = IndexWriteChunkBytes / IndexSlotBytes;
            int offset = 0;
            while (offset < slotCount)
            {
                int count = Math.Min(slotsPerChunk, slotCount - offset);
                Span<byte> buf = chunk.AsSpan(0, count * IndexSlotBytes);
                for (int i = 0; i < count; i++)
                {
                    int pos = i * IndexSlotBytes;
                    BinaryPrimitives.WriteUInt64LittleEndian(buf.Slice(pos, 8), slotHashes[offset + i]);
                    BinaryPrimitives.WriteInt64LittleEndian(buf.Slice(pos + 8, 8), slotOffsets[offset + i]);
                }
                idxStream.Write(buf);
                offset += count;
            }
        }
        finally
        {
            ZeroingArrayPool.Return(chunk);
        }
    }

    /// <summary>Looks up an indexed STEP-XML entity by its <c>id</c>.</summary>
    public bool TryGetEntity(string id, out StepEntityInfo? entity)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        ArgumentException.ThrowIfNullOrEmpty(id);

        if (!_spilled)
            return _inMemory.TryGetValue(id, out entity);

        if (Volatile.Read(ref _completionFailed))
            ThrowTerminalCompletionFailure();

        if (!Volatile.Read(ref _sealed))
            Complete();

        if (Volatile.Read(ref _completionFailed))
            ThrowTerminalCompletionFailure();

        PartitionNode?[]? partitions = Volatile.Read(ref _partitions);
        if (partitions is null)
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);
            if (Volatile.Read(ref _completionFailed))
                ThrowTerminalCompletionFailure();
            entity = null;
            return false;
        }

        ulong hash64 = ComputeHash64(id);
        int level = 0;
        PartitionNode? node = partitions[(int)(hash64 & BucketMask)];
        while (node is not null && node.Children is not null)
        {
            level++;
            int sub = (int)((hash64 >> (level * BucketBits)) & BucketMask);
            node = node.Children[sub];
        }

        if (node is null || node.IndexPath is null || node.DataPath is null)
        {
            entity = null;
            return false;
        }

        LeafHandleEntry? lease = null;
        try
        {
            lease = AcquireLeafHandles(node);
            int slotCount = node.SlotCount;
            ulong slotMask = node.SlotMask;
            int slotIdx = (int)(ComputeSlotHash(hash64) & slotMask);
            StackBuffer16<byte> slotBufStorage = default;
            Span<byte> slotBuf = slotBufStorage.AsSpan();

            for (int probes = 0; probes < slotCount; probes++)
            {
                long idxFileOffset = (long)slotIdx * IndexSlotBytes;
                ReadExactlyRandomAccess(lease.IndexHandle, slotBuf, idxFileOffset, _privacySafe);
                ulong entryHash = BinaryPrimitives.ReadUInt64LittleEndian(slotBuf[..8]);
                long recordOffset = BinaryPrimitives.ReadInt64LittleEndian(slotBuf[8..]);

                if (recordOffset == EmptySlotOffset)
                {
                    entity = null;
                    return false;
                }

                if (entryHash == hash64)
                {
                    if (recordOffset < 0 || recordOffset >= node.DataLength)
                    {
                        throw ManufacturingDiagnostics.Create(
                            ManufacturingFailureKind.SpillIoFailure,
                            "MFG_STEP_SPILL_CORRUPT",
                            "STEP-XML spill index contained an invalid record offset.",
                            _privacySafe);
                    }

                    StepEntityInfo candidate = ReadRecordRandomAccess(lease.DataHandle, node.DataLength, recordOffset, _privacySafe);
                    if (string.Equals(candidate.Id, id, StringComparison.Ordinal))
                    {
                        entity = candidate;
                        return true;
                    }
                }

                slotIdx = (slotIdx + 1) & (slotCount - 1);
            }
        }
        catch (ManufacturingException)
        {
            throw;
        }
        catch (ObjectDisposedException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw ManufacturingDiagnostics.Create(
                ManufacturingFailureKind.SpillIoFailure,
                "MFG_STEP_SPILL_READ_IO",
                "Failed to read STEP-XML disk spill store.",
                _privacySafe,
                ex);
        }
        finally
        {
            if (lease is not null)
                ReleaseLeafHandles(lease);
        }

        entity = null;
        return false;
    }

    private LeafHandleEntry AcquireLeafHandles(PartitionNode leaf)
    {
        LeafHandleEntry? evictedToDispose = null;
        try
        {
            lock (_handleLock)
            {
                ObjectDisposedException.ThrowIf(IsDisposed, this);

                int count = _openHandleCache.Count;
                for (int i = count - 1; i >= 0; i--)
                {
                    LeafHandleEntry existing = _openHandleCache[i];
                    if (ReferenceEquals(existing.Key, leaf))
                    {
                        if (i != count - 1)
                        {
                            _openHandleCache.RemoveAt(i);
                            _openHandleCache.Add(existing);
                        }
                        existing.ActiveReaders++;
                        return existing;
                    }
                }

                SafeFileHandle dataHandle = File.OpenHandle(leaf.DataPath!, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.RandomAccess);
                SafeFileHandle? idxHandle = null;
                LeafHandleEntry? created = null;
                try
                {
                    idxHandle = File.OpenHandle(leaf.IndexPath!, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.RandomAccess);
                    created = new LeafHandleEntry(leaf, dataHandle, idxHandle)
                    {
                        ActiveReaders = 1,
                    };

                    if (_openHandleCache.Count >= MaxOpenLeafHandlePairs)
                    {
                        int evictIdx = 0;
                        for (int i = 0; i < _openHandleCache.Count; i++)
                        {
                            if (_openHandleCache[i].ActiveReaders == 0)
                            {
                                evictIdx = i;
                                break;
                            }
                        }

                        LeafHandleEntry evicted = _openHandleCache[evictIdx];
                        _openHandleCache.RemoveAt(evictIdx);
                        evicted.Retired = true;
                        if (evicted.ActiveReaders == 0)
                            evictedToDispose = evicted;
                    }

                    _openHandleCache.Add(created);
                    return created;
                }
                catch
                {
                    if (created is not null)
                    {
                        created.Dispose();
                    }
                    else
                    {
                        idxHandle?.Dispose();
                        dataHandle.Dispose();
                    }

                    throw;
                }
            }
        }
        finally
        {
            if (evictedToDispose is not null)
                DisposeHandleEntryBestEffort(evictedToDispose);
        }
    }

    private void ReleaseLeafHandles(LeafHandleEntry entry)
    {
        bool shouldDispose = false;
        lock (_handleLock)
        {
            entry.ActiveReaders--;
            if (entry.Retired && entry.ActiveReaders == 0)
                shouldDispose = true;
        }

        if (!shouldDispose)
            return;

        DisposeHandleEntryBestEffort(entry);

        string? pendingDir;
        lock (_handleLock)
        {
            pendingDir = _pendingCleanupDir;
        }

        if (pendingDir is not null && TryDeleteSpillDirectory(pendingDir))
        {
            lock (_handleLock)
            {
                if (string.Equals(_pendingCleanupDir, pendingDir, StringComparison.Ordinal))
                    _pendingCleanupDir = null;
            }
        }
    }

    private static void DisposeHandleEntryBestEffort(LeafHandleEntry entry)
    {
        try
        {
            entry.Dispose();
        }
        catch (IOException)
        {
            // Best-effort cleanup during eviction or disposal.
        }
    }

    /// <summary>
    /// Traverses the <see langword="ref"/> graph starting at <paramref name="rootId"/> with cycle detection,
    /// depth limits, and diamond-DAG visit amplification guards.
    /// </summary>
    public StepGraphTraversalResult TraverseReferences(
        string rootId,
        int maxDepth = 64,
        int maxVisits = 100_000)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        ArgumentException.ThrowIfNullOrEmpty(rootId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxDepth);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxDepth, 1024);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxVisits);

        var activePath = new HashSet<string>(StringComparer.Ordinal);
        var stack = new List<TraversalFrame>(Math.Min(maxDepth + 1, 64));
        int visits = 0;
        int edges = 0;
        int maxReached = 0;

        EnterTraversalNode(rootId, depth: 0, maxDepth, maxVisits, activePath, stack, ref visits, ref maxReached);

        while (stack.Count > 0)
        {
            int topIdx = stack.Count - 1;
            TraversalFrame top = stack[topIdx];
            IReadOnlyList<string> refs = top.References;
            if (top.NextRefIndex < refs.Count)
            {
                string childId = refs[top.NextRefIndex];
                top.NextRefIndex++;
                stack[topIdx] = top;

                edges++;
                EnterTraversalNode(childId, top.Depth + 1, maxDepth, maxVisits, activePath, stack, ref visits, ref maxReached);
            }
            else
            {
                activePath.Remove(top.Id);
                stack.RemoveAt(topIdx);
            }
        }

        return new StepGraphTraversalResult(visits, edges, maxReached);
    }

    private void EnterTraversalNode(
        string id,
        int depth,
        int maxDepth,
        int maxVisits,
        HashSet<string> activePath,
        List<TraversalFrame> stack,
        ref int visits,
        ref int maxReached)
    {
        if (depth > maxDepth)
        {
            throw ManufacturingDiagnostics.Create(
                ManufacturingFailureKind.GraphAmplificationLimitExceeded,
                "MFG_STEP_MAX_DEPTH",
                "STEP-XML reference traversal exceeded maximum allowed depth.",
                _privacySafe);
        }

        if (!activePath.Add(id))
        {
            throw ManufacturingDiagnostics.Create(
                ManufacturingFailureKind.CyclicReferenceDetected,
                "MFG_STEP_CYCLE",
                "STEP-XML reference graph contains a cycle.",
                _privacySafe);
        }

        if (++visits > maxVisits)
        {
            throw ManufacturingDiagnostics.Create(
                ManufacturingFailureKind.GraphAmplificationLimitExceeded,
                "MFG_STEP_MAX_VISITS",
                "STEP-XML reference traversal exceeded maximum visit budget (possible diamond-DAG amplification).",
                _privacySafe);
        }

        if (depth > maxReached)
            maxReached = depth;

        if (TryGetEntity(id, out StepEntityInfo? entity) && entity is not null && entity.References.Count > 0)
        {
            stack.Add(new TraversalFrame(id, entity.References, depth));
            return;
        }

        activePath.Remove(id);
    }

    private void SpillToDisk()
    {
        string rootDir = ManufacturingPathGuard.ValidateSpillRootDirectory(_configuredSpillDirectory, _privacySafe);
        string runDir = Path.Combine(rootDir, "stx-step-" + Guid.NewGuid().ToString("N"));
        try
        {
            if (OperatingSystem.IsWindows())
                Directory.CreateDirectory(runDir);
            else
                Directory.CreateDirectory(runDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            _spillRunDirectory = runDir;
            _bucketWriters = new FileStream?[BucketCount];
            _spilled = true;

            foreach (StepEntityInfo item in _inMemory.Values)
                WriteToBucket(item);

            _inMemory.Clear();
            _inMemory.TrimExcess();
        }
        catch (ManufacturingException)
        {
            CleanupSpillFiles();
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            CleanupSpillFiles();
            throw ManufacturingDiagnostics.Create(
                ManufacturingFailureKind.SpillIoFailure,
                "MFG_STEP_SPILL_CREATE",
                "Failed to initialize STEP-XML disk spill store.",
                _privacySafe,
                ex);
        }
    }

    private void WriteToBucket(StepEntityInfo entity)
    {
        int bucket = (int)(ComputeHash64(entity.Id) & BucketMask);
        FileStream? writer = _bucketWriters![bucket];
        if (writer is null)
        {
            string path = GetBucketPath(bucket);
            writer = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 32768);
            _bucketWriters[bucket] = writer;
            _spillFileCount++;
        }

        long written = WriteRecord(writer, entity);
        AccountSpillBytes(written);
        _bucketCounts[bucket]++;
    }

    private void AccountSpillBytes(long bytes)
    {
        if (bytes < 0 || bytes > _maxSpillBytes - _spillBytesWritten)
        {
            throw ManufacturingDiagnostics.Create(
                ManufacturingFailureKind.LimitExceeded,
                "MFG_STEP_SPILL_LIMIT",
                "STEP-XML disk spill store exceeded maximum allowed byte limit.",
                _privacySafe);
        }
        _spillBytesWritten += bytes;
    }

    private string GetBucketPath(int bucket) =>
        Path.Combine(_spillRunDirectory!, string.Concat("b", bucket.ToString("D2", CultureInfo.InvariantCulture), ".bin"));

    private string GetNextSubPartitionPath() =>
        Path.Combine(_spillRunDirectory!, string.Concat("p", (++_nextSubFileId).ToString("D6", CultureInfo.InvariantCulture), ".bin"));

    private ulong ComputeHash64(string id)
    {
        // Per-instance cryptographically seeded 64-bit avalanche hash over UTF-16 code units.
        ulong seed = _hashSeed;
        int len = id.Length;
        ulong h = seed ^ ((ulong)len * 0x9E3779B97F4A7C15UL);
        int i = 0;
        while (i + 3 < len)
        {
            ulong lane = id[i]
                | ((ulong)id[i + 1] << 16)
                | ((ulong)id[i + 2] << 32)
                | ((ulong)id[i + 3] << 48);
            h ^= Mix64(lane ^ seed);
            h = (BitOperations.RotateLeft(h, 27) * 0x94D049BB133111EBUL) + 0x52DCE729UL;
            i += 4;
        }

        ulong tail = 0;
        int shift = 0;
        while (i < len)
        {
            tail |= (ulong)id[i] << shift;
            shift += 16;
            i++;
        }
        if (shift > 0)
        {
            h ^= Mix64(tail ^ seed);
            h = (BitOperations.RotateLeft(h, 27) * 0x94D049BB133111EBUL) + 0x52DCE729UL;
        }

        return Mix64(h ^ (ulong)len);
    }

    private static ulong ComputeSlotHash(ulong hash64) => Mix64(hash64 ^ 0xA0761D6478BD642FUL);

    private static ulong Mix64(ulong z)
    {
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    private static long WriteRecord(Stream stream, StepEntityInfo entity)
    {
        long bytes = 0;
        bytes += WriteLengthPrefixedString(stream, entity.Id);
        bytes += WriteLengthPrefixedString(stream, entity.EntityType);

        StackBuffer4<byte> countBufStorage = default;
        Span<byte> countBuf = countBufStorage.AsSpan();
        BinaryPrimitives.WriteInt32LittleEndian(countBuf, entity.References.Count);
        stream.Write(countBuf);
        bytes += 4;

        for (int i = 0; i < entity.References.Count; i++)
            bytes += WriteLengthPrefixedString(stream, entity.References[i]);

        return bytes;
    }

    private static StepEntityInfo ReadRecord(Stream stream, bool privacySafe)
    {
        string id = ReadLengthPrefixedString(stream, privacySafe);
        string entityType = ReadLengthPrefixedString(stream, privacySafe);
        StackBuffer4<byte> countBufStorage = default;
        Span<byte> countBuf = countBufStorage.AsSpan();
        stream.ReadExactly(countBuf);
        int refCount = BinaryPrimitives.ReadInt32LittleEndian(countBuf);
        if (refCount < 0 || refCount > 1_000_000)
        {
            throw ManufacturingDiagnostics.Create(
                ManufacturingFailureKind.SpillIoFailure,
                "MFG_STEP_SPILL_CORRUPT",
                "STEP-XML spill store contained an invalid reference count.",
                privacySafe);
        }

        if (refCount == 0)
            return new StepEntityInfo(id, entityType, []);

        var refs = new string[refCount];
        for (int i = 0; i < refCount; i++)
            refs[i] = ReadLengthPrefixedString(stream, privacySafe);

        return new StepEntityInfo(id, entityType, refs);
    }

    private static StepEntityInfo ReadRecordRandomAccess(
        SafeFileHandle handle,
        long dataLength,
        long recordOffset,
        bool privacySafe)
    {
        StackBuffer512<byte> windowStorage = default;
        Span<byte> window = windowStorage.AsSpan();
        try
        {
            var reader = new RandomAccessRecordReader(handle, dataLength, recordOffset, window, privacySafe);

            string id = reader.ReadLengthPrefixedString();
            string entityType = reader.ReadLengthPrefixedString();
            int refCount = reader.ReadInt32();
            if (refCount < 0 || refCount > 1_000_000)
            {
                throw ManufacturingDiagnostics.Create(
                    ManufacturingFailureKind.SpillIoFailure,
                    "MFG_STEP_SPILL_CORRUPT",
                    "STEP-XML spill store contained an invalid reference count.",
                    privacySafe);
            }

            if (refCount == 0)
                return new StepEntityInfo(id, entityType, []);

            var refs = new string[refCount];
            for (int i = 0; i < refCount; i++)
                refs[i] = reader.ReadLengthPrefixedString();

            return new StepEntityInfo(id, entityType, refs);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(window);
        }
    }

    private static void ReadExactlyRandomAccess(
        SafeFileHandle handle,
        Span<byte> destination,
        long fileOffset,
        bool privacySafe)
    {
        int totalRead = 0;
        while (totalRead < destination.Length)
        {
            int n = RandomAccess.Read(handle, destination[totalRead..], fileOffset + totalRead);
            if (n <= 0)
            {
                throw ManufacturingDiagnostics.Create(
                    ManufacturingFailureKind.SpillIoFailure,
                    "MFG_STEP_SPILL_CORRUPT",
                    "STEP-XML spill store ended unexpectedly.",
                    privacySafe);
            }
            totalRead += n;
        }
    }

    private static long WriteLengthPrefixedString(Stream stream, string value)
    {
        int byteCount = Encoding.UTF8.GetByteCount(value);
        StackBuffer4<byte> lenBufStorage = default;
        Span<byte> lenBuf = lenBufStorage.AsSpan();
        BinaryPrimitives.WriteInt32LittleEndian(lenBuf, byteCount);
        stream.Write(lenBuf);
        if (byteCount == 0)
            return 4;

        if (byteCount <= 256)
        {
            StackBuffer256<byte> tmpStorage = default;
            Span<byte> tmp = tmpStorage.AsSpan();
            try
            {
                int n = Encoding.UTF8.GetBytes(value.AsSpan(), tmp);
                stream.Write(tmp[..n]);
                return 4 + n;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(tmp);
            }
        }

        byte[] rented = ArrayPool<byte>.Shared.Rent(byteCount);
        try
        {
            int n = Encoding.UTF8.GetBytes(value.AsSpan(), rented);
            stream.Write(rented, 0, n);
            return 4 + n;
        }
        finally
        {
            ZeroingArrayPool.Return(rented);
        }
    }

    private static string ReadLengthPrefixedString(Stream stream, bool privacySafe)
    {
        StackBuffer4<byte> lenBufStorage = default;
        Span<byte> lenBuf = lenBufStorage.AsSpan();
        stream.ReadExactly(lenBuf);
        int byteCount = BinaryPrimitives.ReadInt32LittleEndian(lenBuf);
        if (byteCount < 0 || byteCount > 16 * 1024 * 1024)
        {
            throw ManufacturingDiagnostics.Create(
                ManufacturingFailureKind.SpillIoFailure,
                "MFG_STEP_SPILL_CORRUPT",
                "STEP-XML spill store contained an invalid string length.",
                privacySafe);
        }

        if (byteCount == 0)
            return string.Empty;

        byte[] rented = ArrayPool<byte>.Shared.Rent(byteCount);
        try
        {
            stream.ReadExactly(rented, 0, byteCount);
            return Encoding.UTF8.GetString(rented, 0, byteCount);
        }
        finally
        {
            ZeroingArrayPool.Return(rented);
        }
    }

    private void CleanupSpillFiles()
    {
        List<LeafHandleEntry>? handlesToDispose = null;
        string? spillDir = Interlocked.Exchange(ref _spillRunDirectory, null);
        lock (_handleLock)
        {
            if (_openHandleCache.Count > 0)
            {
                handlesToDispose = [with(_openHandleCache.Count)];
                for (int i = 0; i < _openHandleCache.Count; i++)
                {
                    LeafHandleEntry entry = _openHandleCache[i];
                    entry.Retired = true;
                    if (entry.ActiveReaders == 0)
                        handlesToDispose.Add(entry);
                }
                _openHandleCache.Clear();
            }

            if (spillDir is not null)
                _pendingCleanupDir = spillDir;
        }

        if (handlesToDispose is not null)
        {
            for (int i = 0; i < handlesToDispose.Count; i++)
                DisposeHandleEntryBestEffort(handlesToDispose[i]);
        }

        _ = Interlocked.Exchange(ref _partitions, null);

        FileStream?[]? writers = Interlocked.Exchange(ref _bucketWriters, null);
        if (writers is not null)
        {
            for (int i = 0; i < writers.Length; i++)
            {
                FileStream? writer = Interlocked.Exchange(ref writers[i], null);
                if (writer is not null)
                {
                    try
                    {
                        writer.Dispose();
                    }
                    catch (IOException)
                    {
                        // Best-effort cleanup during disposal.
                    }
                }
            }
        }

        if (spillDir is not null && TryDeleteSpillDirectory(spillDir))
        {
            lock (_handleLock)
            {
                if (string.Equals(_pendingCleanupDir, spillDir, StringComparison.Ordinal))
                    _pendingCleanupDir = null;
            }
        }

        Volatile.Write(ref _spillFileCount, 0);
    }

    private static bool TryDeleteSpillDirectory(string spillDir)
    {
        try
        {
            if (Directory.Exists(spillDir))
                Directory.Delete(spillDir, recursive: true);
            return true;
        }
        catch (DirectoryNotFoundException)
        {
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        CleanupSpillFiles();
        _inMemory.Clear();
    }

    [StructLayout(LayoutKind.Auto)]
    private struct TraversalFrame(string id, IReadOnlyList<string> references, int depth)
    {
        public string Id = id;
        public IReadOnlyList<string> References = references;
        public int NextRefIndex;
        public int Depth = depth;
    }

    private sealed class PartitionNode
    {
        public PartitionNode?[]? Children;
        public string? DataPath;
        public string? IndexPath;
        public long DataLength;
        public int SlotCount;
        public ulong SlotMask;
    }

    private sealed class LeafHandleEntry(PartitionNode key, SafeFileHandle dataHandle, SafeFileHandle indexHandle) : IDisposable
    {
        public PartitionNode Key { get; } = key;
        public SafeFileHandle DataHandle { get; } = dataHandle;
        public SafeFileHandle IndexHandle { get; } = indexHandle;
        public int ActiveReaders;
        public bool Retired;

        public void Dispose()
        {
            try
            {
                IndexHandle.Dispose();
            }
            finally
            {
                DataHandle.Dispose();
            }
        }
    }

    private ref struct RandomAccessRecordReader(
        SafeFileHandle handle,
        long fileLength,
        long startOffset,
        Span<byte> window,
        bool privacySafe)
    {
        private readonly SafeFileHandle _handle = handle;
        private readonly long _fileLength = fileLength;
        private readonly Span<byte> _window = window;
        private readonly bool _privacySafe = privacySafe;
        private long _nextFileOffset = startOffset;
        private int _windowPos;
        private int _windowLen;

        public int ReadInt32()
        {
            if (_windowLen - _windowPos >= 4)
            {
                int val = BinaryPrimitives.ReadInt32LittleEndian(_window.Slice(_windowPos, 4));
                _windowPos += 4;
                return val;
            }

            StackBuffer4<byte> tmpStorage = default;
            Span<byte> tmp = tmpStorage.AsSpan();
            ReadExactly(tmp);
            return BinaryPrimitives.ReadInt32LittleEndian(tmp);
        }

        public string ReadLengthPrefixedString()
        {
            int byteCount = ReadInt32();
            if (byteCount < 0 || byteCount > 16 * 1024 * 1024)
            {
                throw ManufacturingDiagnostics.Create(
                    ManufacturingFailureKind.SpillIoFailure,
                    "MFG_STEP_SPILL_CORRUPT",
                    "STEP-XML spill store contained an invalid string length.",
                    _privacySafe);
            }

            if (byteCount == 0)
                return string.Empty;

            if (_windowLen - _windowPos >= byteCount)
            {
                string result = Encoding.UTF8.GetString(_window.Slice(_windowPos, byteCount));
                _windowPos += byteCount;
                return result;
            }

            byte[] rented = ArrayPool<byte>.Shared.Rent(byteCount);
            try
            {
                ReadExactly(rented.AsSpan(0, byteCount));
                return Encoding.UTF8.GetString(rented, 0, byteCount);
            }
            finally
            {
                ZeroingArrayPool.Return(rented);
            }
        }

        private void ReadExactly(scoped Span<byte> destination)
        {
            int dstPos = 0;
            while (dstPos < destination.Length)
            {
                int avail = _windowLen - _windowPos;
                if (avail > 0)
                {
                    int take = Math.Min(avail, destination.Length - dstPos);
                    _window.Slice(_windowPos, take).CopyTo(destination.Slice(dstPos, take));
                    _windowPos += take;
                    dstPos += take;
                    continue;
                }

                int remaining = destination.Length - dstPos;
                if (remaining >= _window.Length)
                {
                    ReadExactlyRandomAccess(_handle, destination.Slice(dstPos, remaining), _nextFileOffset, _privacySafe);
                    _nextFileOffset += remaining;
                    return;
                }

                RefillWindow();
            }
        }

        private void RefillWindow()
        {
            long bytesLeft = _fileLength - _nextFileOffset;
            if (bytesLeft <= 0)
            {
                throw ManufacturingDiagnostics.Create(
                    ManufacturingFailureKind.SpillIoFailure,
                    "MFG_STEP_SPILL_CORRUPT",
                    "STEP-XML spill store ended unexpectedly.",
                    _privacySafe);
            }

            int toRead = (int)Math.Min(_window.Length, bytesLeft);
            ReadExactlyRandomAccess(_handle, _window[..toRead], _nextFileOffset, _privacySafe);
            _nextFileOffset += toRead;
            _windowPos = 0;
            _windowLen = toRead;
        }
    }
}
