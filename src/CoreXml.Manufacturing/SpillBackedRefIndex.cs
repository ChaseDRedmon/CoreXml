using System.Buffers.Binary;
using System.Text;
using CoreXml.Internal;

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

/// <summary>Outcome of traversing a STEP-XML <c>id</c>/<c>ref</c> subgraph with cycle and diamond-DAG guards.</summary>
public sealed record StepGraphTraversalResult(int NodesVisited, int EdgesTraversed, int MaxDepthReached);

/// <summary>
/// Bounded-heap, optionally disk-spilled <c>id</c>/<c>ref</c> graph index produced by <see cref="StepXmlReader"/>.
/// Temporary spill files are deleted deterministically on <see cref="Dispose"/>.
/// </summary>
public sealed class StepXmlIndex : IDisposable
{
    private const int BucketCount = 32;

    private readonly int _inMemoryThreshold;
    private readonly long _maxSpillBytes;
    private readonly string? _configuredSpillDirectory;
    private readonly bool _privacySafe;
    private readonly Dictionary<string, StepEntityInfo> _inMemory;
    private readonly long[] _bucketCounts = new long[BucketCount];

    private string? _spillRunDirectory;
    private FileStream?[]? _bucketWriters;
    private bool _spilled;
    private long _spillBytesWritten;
    private int _spillFileCount;
    private long _entityCount;
    private long _referenceCount;
    private bool _sealed;
    private bool _disposed;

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
        _inMemory = new Dictionary<string, StepEntityInfo>(Math.Min(inMemoryThreshold, 1024), StringComparer.Ordinal);
    }

    /// <summary>Gets the STEP-XML header metadata, if present.</summary>
    public StepXmlHeader? Header { get; internal set; }

    /// <summary>Gets the namespace URI declared on the root <c>&lt;uos&gt;</c> element (empty when unqualified).</summary>
    public string UosNamespaceUri { get; internal set; } = string.Empty;

    /// <summary>Gets the total number of indexed entities.</summary>
    public long EntityCount => _entityCount;

    /// <summary>Gets the total number of <c>ref</c> edges recorded across all indexed entities.</summary>
    public long ReferenceCount => _referenceCount;

    /// <summary>Gets a value indicating whether the index spilled to temporary disk bucket files.</summary>
    public bool HasSpilled => _spilled;

    /// <summary>Gets the total number of bytes written to temporary spill files.</summary>
    public long SpillBytesWritten => _spillBytesWritten;

    /// <summary>Gets the number of temporary spill bucket files created (zero until spilled or after disposal).</summary>
    public int SpillFileCount => _disposed ? 0 : _spillFileCount;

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
        if (_sealed)
            return;
        _sealed = true;

        if (!_spilled || _bucketWriters is null)
            return;

        for (int i = 0; i < _bucketWriters.Length; i++)
        {
            _bucketWriters[i]?.Dispose();
            _bucketWriters[i] = null;
        }

        // Verify exact duplicate-ID freedom across every spilled bucket one bucket at a time (bounded heap).
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int b = 0; b < BucketCount; b++)
        {
            if (_bucketCounts[b] == 0)
                continue;

            seen.Clear();
            string path = GetBucketPath(b);
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536);
                while (fs.Position < fs.Length)
                {
                    StepEntityInfo item = ReadRecord(fs, _privacySafe);
                    if (!seen.Add(item.Id))
                    {
                        throw ManufacturingDiagnostics.Create(
                            ManufacturingFailureKind.DuplicateElement,
                            "MFG_STEP_DUPLICATE_ID",
                            "STEP-XML document contains a duplicate entity id.",
                            _privacySafe);
                    }
                }
            }
            catch (ManufacturingException)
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
        }
    }

    /// <summary>Looks up an indexed STEP-XML entity by its <c>id</c>.</summary>
    public bool TryGetEntity(string id, out StepEntityInfo? entity)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrEmpty(id);

        if (!_spilled)
            return _inMemory.TryGetValue(id, out entity);

        if (!_sealed)
            Complete();

        int bucket = ComputeBucket(id);
        if (_bucketCounts[bucket] == 0)
        {
            entity = null;
            return false;
        }

        string path = GetBucketPath(bucket);
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536);
            while (fs.Position < fs.Length)
            {
                StepEntityInfo candidate = ReadRecord(fs, _privacySafe);
                if (string.Equals(candidate.Id, id, StringComparison.Ordinal))
                {
                    entity = candidate;
                    return true;
                }
            }
        }
        catch (ManufacturingException)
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

        entity = null;
        return false;
    }

    /// <summary>
    /// Traverses the <c>ref</c> graph starting at <paramref name="rootId"/> with cycle detection,
    /// depth limits, and diamond-DAG visit amplification guards.
    /// </summary>
    public StepGraphTraversalResult TraverseReferences(
        string rootId,
        int maxDepth = 64,
        int maxVisits = 100_000)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrEmpty(rootId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxDepth);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxDepth, 1024);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxVisits);

        var activePath = new HashSet<string>(StringComparer.Ordinal);
        int visits = 0;
        int edges = 0;
        int maxReached = 0;

        Visit(rootId, depth: 0, maxDepth, maxVisits, activePath, ref visits, ref edges, ref maxReached);
        return new StepGraphTraversalResult(visits, edges, maxReached);
    }

    private void Visit(
        string id,
        int depth,
        int maxDepth,
        int maxVisits,
        HashSet<string> activePath,
        ref int visits,
        ref int edges,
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

        if (TryGetEntity(id, out StepEntityInfo? entity) && entity is not null)
        {
            for (int i = 0; i < entity.References.Count; i++)
            {
                edges++;
                Visit(entity.References[i], depth + 1, maxDepth, maxVisits, activePath, ref visits, ref edges, ref maxReached);
            }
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
        int bucket = ComputeBucket(entity.Id);
        FileStream? writer = _bucketWriters![bucket];
        if (writer is null)
        {
            string path = GetBucketPath(bucket);
            writer = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 32768);
            _bucketWriters[bucket] = writer;
            _spillFileCount++;
        }

        long written = WriteRecord(writer, entity);
        _spillBytesWritten += written;
        if (_spillBytesWritten > _maxSpillBytes)
        {
            throw ManufacturingDiagnostics.Create(
                ManufacturingFailureKind.LimitExceeded,
                "MFG_STEP_SPILL_LIMIT",
                "STEP-XML disk spill store exceeded maximum allowed byte limit.",
                _privacySafe);
        }

        _bucketCounts[bucket]++;
    }

    private string GetBucketPath(int bucket) =>
        Path.Combine(_spillRunDirectory!, string.Concat("b", bucket.ToString("D2", System.Globalization.CultureInfo.InvariantCulture), ".bin"));

    private static int ComputeBucket(string id)
    {
        // Deterministic 64-bit FNV-1a over UTF-16 code units (zero external packages).
        ulong hash = 14695981039346656037UL;
        for (int i = 0; i < id.Length; i++)
        {
            hash ^= id[i];
            hash *= 1099511628211UL;
        }

        return (int)(hash & (BucketCount - 1));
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
            return new StepEntityInfo(id, entityType, Array.Empty<string>());

        var refs = new string[refCount];
        for (int i = 0; i < refCount; i++)
            refs[i] = ReadLengthPrefixedString(stream, privacySafe);

        return new StepEntityInfo(id, entityType, refs);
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
            int n = Encoding.UTF8.GetBytes(value.AsSpan(), tmp);
            stream.Write(tmp[..n]);
            return 4 + n;
        }

        byte[] rented = System.Buffers.ArrayPool<byte>.Shared.Rent(byteCount);
        try
        {
            int n = Encoding.UTF8.GetBytes(value.AsSpan(), rented);
            stream.Write(rented, 0, n);
            return 4 + n;
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(rented, clearArray: true);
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

        byte[] rented = System.Buffers.ArrayPool<byte>.Shared.Rent(byteCount);
        try
        {
            stream.ReadExactly(rented, 0, byteCount);
            return Encoding.UTF8.GetString(rented, 0, byteCount);
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(rented, clearArray: true);
        }
    }

    private void CleanupSpillFiles()
    {
        if (_bucketWriters is not null)
        {
            for (int i = 0; i < _bucketWriters.Length; i++)
            {
                try
                {
                    _bucketWriters[i]?.Dispose();
                }
                catch (IOException)
                {
                    // Best-effort cleanup during disposal.
                }
                _bucketWriters[i] = null;
            }

            _bucketWriters = null;
        }

        if (_spillRunDirectory is not null)
        {
            try
            {
                if (Directory.Exists(_spillRunDirectory))
                    Directory.Delete(_spillRunDirectory, recursive: true);
            }
            catch (IOException)
            {
                // Best-effort cleanup during disposal.
            }
            catch (UnauthorizedAccessException)
            {
                // Best-effort cleanup during disposal.
            }

            _spillRunDirectory = null;
        }

        _spillFileCount = 0;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _inMemory.Clear();
        CleanupSpillFiles();
    }
}
