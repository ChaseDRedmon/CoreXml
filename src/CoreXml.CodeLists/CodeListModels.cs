using System.Collections.Frozen;
using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Text;

namespace CoreXml.CodeLists;

/// <summary>Specifies whether a genericode column is required or optional.</summary>
public enum CodeListColumnUse
{
    /// <summary>Optional column.</summary>
    Optional = 0,

    /// <summary>Required column.</summary>
    Required = 1,
}

/// <summary>Identification metadata extracted from a genericode <c>Identification</c> element.</summary>
public sealed class CodeListIdentification
{
    /// <summary>Initializes a new <see cref="CodeListIdentification"/>.</summary>
    public CodeListIdentification(
        string? shortName,
        string? longName,
        string? version,
        string? canonicalUri,
        string? canonicalVersionUri,
        IReadOnlyList<string> locationUris)
    {
        ArgumentNullException.ThrowIfNull(locationUris);
        ShortName = shortName;
        LongName = longName;
        Version = version;
        CanonicalUri = canonicalUri;
        CanonicalVersionUri = canonicalVersionUri;
        LocationUris = locationUris;
    }

    /// <summary>Gets the short name of the code list, if present.</summary>
    public string? ShortName { get; }

    /// <summary>Gets the long name of the code list, if present.</summary>
    public string? LongName { get; }

    /// <summary>Gets the version identifier, if present.</summary>
    public string? Version { get; }

    /// <summary>Gets the canonical URI, if present.</summary>
    public string? CanonicalUri { get; }

    /// <summary>Gets the canonical version URI, if present.</summary>
    public string? CanonicalVersionUri { get; }

    /// <summary>Gets any declared location URIs.</summary>
    public IReadOnlyList<string> LocationUris { get; }
}

/// <summary>Metadata describing a single column in a genericode <see cref="CodeListTable"/>.</summary>
public sealed class CodeListColumn
{
    /// <summary>Initializes a new <see cref="CodeListColumn"/>.</summary>
    public CodeListColumn(
        string id,
        CodeListColumnUse use,
        string? shortName = null,
        string? longName = null,
        string? dataType = null,
        string? dataTypeLibrary = null,
        string? language = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        Id = id;
        Use = use;
        ShortName = shortName;
        LongName = longName;
        DataType = dataType;
        DataTypeLibrary = dataTypeLibrary;
        Language = language;
    }

    /// <summary>Gets the unique column identifier (<c>Id</c>).</summary>
    public string Id { get; }

    /// <summary>Gets whether the column is required or optional.</summary>
    public CodeListColumnUse Use { get; }

    /// <summary>Gets the column short name, if present.</summary>
    public string? ShortName { get; }

    /// <summary>Gets the column long name, if present.</summary>
    public string? LongName { get; }

    /// <summary>Gets the declared datatype name, if present.</summary>
    public string? DataType { get; }

    /// <summary>Gets the declared datatype library URI, if present.</summary>
    public string? DataTypeLibrary { get; }

    /// <summary>Gets the declared language tag, if present.</summary>
    public string? Language { get; }
}

/// <summary>Immutable row in a <see cref="CodeListTable"/> supporting zero-allocation span lookups by column identifier.</summary>
public sealed class CodeListRow
{
    private readonly FrozenDictionary<string, int> _columnIndexes;
    private readonly Utf8OrdinalIndex _utf8ColumnIndexes;
    private readonly string?[] _values;

    internal CodeListRow(int index, string?[] values, FrozenDictionary<string, int> columnIndexes, Utf8OrdinalIndex utf8ColumnIndexes)
    {
        Index = index;
        _values = values;
        _columnIndexes = columnIndexes;
        _utf8ColumnIndexes = utf8ColumnIndexes;
        Values = Array.AsReadOnly(values);
    }

    /// <summary>Gets the zero-based row index within the owning table.</summary>
    public int Index { get; }

    /// <summary>Gets the column-aligned cell values for this row.</summary>
    public IReadOnlyList<string?> Values { get; }

    /// <summary>Attempts to retrieve the cell value for the specified column identifier.</summary>
    public bool TryGetValue(string columnId, out string? value)
    {
        ArgumentNullException.ThrowIfNull(columnId);
        if (_columnIndexes.TryGetValue(columnId, out int idx) && (uint)idx < (uint)_values.Length)
        {
            value = _values[idx];
            return value is not null;
        }

        value = null;
        return false;
    }

    /// <summary>Attempts to retrieve the cell value using a character span column identifier without allocation.</summary>
    public bool TryGetValue(ReadOnlySpan<char> columnId, out string? value)
    {
        FrozenDictionary<string, int>.AlternateLookup<ReadOnlySpan<char>> lookup =
            _columnIndexes.GetAlternateLookup<ReadOnlySpan<char>>();
        if (lookup.TryGetValue(columnId, out int idx) && (uint)idx < (uint)_values.Length)
        {
            value = _values[idx];
            return value is not null;
        }

        value = null;
        return false;
    }

    /// <summary>Attempts to retrieve the cell value using a UTF-8 column identifier without allocation.</summary>
    public bool TryGetValue(ReadOnlySpan<byte> utf8ColumnId, out string? value)
    {
        if (_utf8ColumnIndexes.TryGetValue(utf8ColumnId, out int idx) && (uint)idx < (uint)_values.Length)
        {
            value = _values[idx];
            return value is not null;
        }

        value = null;
        return false;
    }
}

/// <summary>
/// Immutable, allocation-free UTF-8 ordinal hash table mapping UTF-8 byte spans to integer indices
/// with zero UTF-8/UTF-16 transcoding on lookup.
/// </summary>
internal sealed class Utf8OrdinalIndex
{
    public static readonly Utf8OrdinalIndex Empty = new([], [], []);

    [StructLayout(LayoutKind.Auto)]
    private readonly struct Entry(int offset, int length, uint hash, int value, int next)
    {
        public readonly int Offset = offset;
        public readonly int Length = length;
        public readonly uint Hash = hash;
        public readonly int Value = value;
        public readonly int Next = next;
    }

    private readonly byte[] _pool;
    private readonly int[] _buckets;
    private readonly Entry[] _entries;

    private Utf8OrdinalIndex(byte[] pool, int[] buckets, Entry[] entries)
    {
        _pool = pool;
        _buckets = buckets;
        _entries = entries;
    }

    public static Utf8OrdinalIndex Build(IReadOnlyDictionary<string, int> source)
    {
        if (source.Count == 0)
            return Empty;

        int bucketCount = 1;
        int target = Math.Max(4, source.Count * 2);
        while (bucketCount < target)
            bucketCount <<= 1;

        var buckets = new int[bucketCount];
        Array.Fill(buckets, -1);

        int totalBytes = 0;
        foreach (string key in source.Keys)
            totalBytes += Encoding.UTF8.GetByteCount(key);

        byte[] pool = totalBytes == 0 ? [] : new byte[totalBytes];
        var entries = new Entry[source.Count];
        int mask = bucketCount - 1;
        int offset = 0;
        int entryIndex = 0;

        foreach (KeyValuePair<string, int> kvp in source)
        {
            int written = kvp.Key.Length == 0 ? 0 : Encoding.UTF8.GetBytes(kvp.Key.AsSpan(), pool.AsSpan(offset));
            uint hash = ComputeHash(pool.AsSpan(offset, written));
            int bucket = (int)(hash & (uint)mask);
            entries[entryIndex] = new Entry(offset, written, hash, kvp.Value, buckets[bucket]);
            buckets[bucket] = entryIndex;
            offset += written;
            entryIndex++;
        }

        return new Utf8OrdinalIndex(pool, buckets, entries);
    }

    public bool ContainsKey(ReadOnlySpan<byte> utf8Key) => TryGetValue(utf8Key, out _);

    public bool TryGetValue(ReadOnlySpan<byte> utf8Key, out int value)
    {
        int[] buckets = _buckets;
        if (buckets.Length == 0)
        {
            value = 0;
            return false;
        }

        uint hash = ComputeHash(utf8Key);
        int idx = buckets[(int)(hash & (uint)(buckets.Length - 1))];
        Entry[] entries = _entries;
        byte[] pool = _pool;

        while (idx >= 0)
        {
            ref readonly Entry entry = ref entries[idx];
            if (entry.Hash == hash && entry.Length == utf8Key.Length &&
                pool.AsSpan(entry.Offset, entry.Length).SequenceEqual(utf8Key))
            {
                value = entry.Value;
                return true;
            }

            idx = entry.Next;
        }

        value = 0;
        return false;
    }

    private static uint ComputeHash(ReadOnlySpan<byte> bytes)
    {
        uint hash = 2166136261u;
        for (int i = 0; i < bytes.Length; i++)
            hash = (hash ^ bytes[i]) * 16777619u;
        return hash;
    }
}

/// <summary>
/// Immutable, thread-safe OASIS genericode 1.0 code list table backed by <see cref="FrozenDictionary{TKey, TValue}"/>,
/// <see cref="FrozenSet{T}"/>, and a flat UTF-8 ordinal hash index so warm <see cref="ReadOnlySpan{T}"/> character
/// and UTF-8 byte lookups allocate 0 B.
/// </summary>
public sealed class CodeListTable
{
    private readonly FrozenDictionary<string, int> _columnIndexes;
    private readonly FrozenDictionary<string, int>.AlternateLookup<ReadOnlySpan<char>> _columnCharLookup;
    private readonly Utf8OrdinalIndex _columnUtf8Index;

    private readonly FrozenSet<string> _primaryCodes;
    private readonly FrozenSet<string>.AlternateLookup<ReadOnlySpan<char>> _primaryCodeCharLookup;

    private readonly FrozenDictionary<string, int> _primaryRowIndex;
    private readonly FrozenDictionary<string, int>.AlternateLookup<ReadOnlySpan<char>> _primaryRowCharLookup;
    private readonly Utf8OrdinalIndex _primaryRowUtf8Index;

    private readonly FrozenDictionary<string, FrozenDictionary<string, int>> _columnRowIndexes;
    private readonly FrozenDictionary<string, FrozenDictionary<string, int>>.AlternateLookup<ReadOnlySpan<char>> _columnRowMapCharLookup;
    private readonly Utf8OrdinalIndex?[] _columnRowUtf8Indexes;

    private readonly CodeListRow[] _rows;

    internal CodeListTable(
        CodeListIdentification identification,
        IReadOnlyList<CodeListColumn> columns,
        IReadOnlyList<string> keyColumnIds,
        string? primaryKeyColumnId,
        FrozenDictionary<string, int> columnIndexes,
        Utf8OrdinalIndex columnUtf8Index,
        CodeListRow[] rows,
        FrozenSet<string> primaryCodes,
        FrozenDictionary<string, int> primaryRowIndex,
        Utf8OrdinalIndex primaryRowUtf8Index,
        FrozenDictionary<string, FrozenDictionary<string, int>> columnRowIndexes,
        Utf8OrdinalIndex?[] columnRowUtf8Indexes)
    {
        Identification = identification;
        Columns = columns;
        KeyColumnIds = keyColumnIds;
        PrimaryKeyColumnId = primaryKeyColumnId;
        _columnIndexes = columnIndexes;
        _columnCharLookup = columnIndexes.GetAlternateLookup<ReadOnlySpan<char>>();
        _columnUtf8Index = columnUtf8Index;
        _rows = rows;
        Rows = new ReadOnlyCollection<CodeListRow>(rows);
        _primaryCodes = primaryCodes;
        _primaryCodeCharLookup = primaryCodes.GetAlternateLookup<ReadOnlySpan<char>>();
        _primaryRowIndex = primaryRowIndex;
        _primaryRowCharLookup = primaryRowIndex.GetAlternateLookup<ReadOnlySpan<char>>();
        _primaryRowUtf8Index = primaryRowUtf8Index;
        _columnRowIndexes = columnRowIndexes;
        _columnRowMapCharLookup = columnRowIndexes.GetAlternateLookup<ReadOnlySpan<char>>();
        _columnRowUtf8Indexes = columnRowUtf8Indexes;
    }

    /// <summary>Gets the identification metadata for this code list.</summary>
    public CodeListIdentification Identification { get; }

    /// <summary>Gets the ordered column definitions.</summary>
    public IReadOnlyList<CodeListColumn> Columns { get; }

    /// <summary>Gets the column identifiers declared in single-column keys.</summary>
    public IReadOnlyList<string> KeyColumnIds { get; }

    /// <summary>Gets the primary key column identifier indexed for default lookups, if any.</summary>
    public string? PrimaryKeyColumnId { get; }

    /// <summary>Gets the number of rows in the table.</summary>
    public int RowCount => _rows.Length;

    /// <summary>Gets the immutable sequence of rows.</summary>
    public IReadOnlyList<CodeListRow> Rows { get; }

    /// <summary>Determines whether the primary key index contains <paramref name="code"/>.</summary>
    public bool ContainsCode(string code)
    {
        ArgumentNullException.ThrowIfNull(code);
        return _primaryCodes.Contains(code);
    }

    /// <summary>Determines whether the primary key index contains <paramref name="code"/> with zero allocation.</summary>
    public bool ContainsCode(ReadOnlySpan<char> code) => _primaryCodeCharLookup.Contains(code);

    /// <summary>Determines whether the primary key index contains the UTF-8 <paramref name="utf8Code"/> with zero allocation.</summary>
    public bool ContainsCode(ReadOnlySpan<byte> utf8Code) => _primaryRowUtf8Index.ContainsKey(utf8Code);

    /// <summary>Attempts to retrieve the row whose primary key equals <paramref name="code"/>.</summary>
    public bool TryGetRow(string code, out CodeListRow? row)
    {
        ArgumentNullException.ThrowIfNull(code);
        if (_primaryRowIndex.TryGetValue(code, out int idx))
        {
            row = _rows[idx];
            return true;
        }

        row = null;
        return false;
    }

    /// <summary>Attempts to retrieve the row whose primary key equals <paramref name="code"/> with zero allocation.</summary>
    public bool TryGetRow(ReadOnlySpan<char> code, out CodeListRow? row)
    {
        if (_primaryRowCharLookup.TryGetValue(code, out int idx))
        {
            row = _rows[idx];
            return true;
        }

        row = null;
        return false;
    }

    /// <summary>Attempts to retrieve the row whose primary key equals <paramref name="utf8Code"/> with zero allocation.</summary>
    public bool TryGetRow(ReadOnlySpan<byte> utf8Code, out CodeListRow? row)
    {
        if (_primaryRowUtf8Index.TryGetValue(utf8Code, out int idx))
        {
            row = _rows[idx];
            return true;
        }

        row = null;
        return false;
    }

    /// <summary>Determines whether the specified indexed column contains <paramref name="value"/>.</summary>
    public bool ContainsCodeInColumn(string columnId, string value)
    {
        ArgumentNullException.ThrowIfNull(columnId);
        ArgumentNullException.ThrowIfNull(value);
        return _columnRowIndexes.TryGetValue(columnId, out FrozenDictionary<string, int>? index) && index.ContainsKey(value);
    }

    /// <summary>Determines whether the specified indexed column contains <paramref name="value"/> with zero allocation.</summary>
    public bool ContainsCodeInColumn(ReadOnlySpan<char> columnId, ReadOnlySpan<char> value)
    {
        if (!_columnRowMapCharLookup.TryGetValue(columnId, out FrozenDictionary<string, int>? index))
            return false;

        FrozenDictionary<string, int>.AlternateLookup<ReadOnlySpan<char>> lookup = index.GetAlternateLookup<ReadOnlySpan<char>>();
        return lookup.ContainsKey(value);
    }

    /// <summary>Determines whether the specified indexed column contains <paramref name="utf8Value"/> with zero allocation.</summary>
    public bool ContainsCodeInColumn(ReadOnlySpan<byte> utf8ColumnId, ReadOnlySpan<byte> utf8Value)
    {
        if (_columnUtf8Index.TryGetValue(utf8ColumnId, out int colIdx) &&
            (uint)colIdx < (uint)_columnRowUtf8Indexes.Length &&
            _columnRowUtf8Indexes[colIdx] is { } utf8Values)
        {
            return utf8Values.ContainsKey(utf8Value);
        }

        return false;
    }

    /// <summary>Attempts to retrieve the first row where the specified indexed column matches <paramref name="value"/>.</summary>
    public bool TryGetRowByColumn(string columnId, string value, out CodeListRow? row)
    {
        ArgumentNullException.ThrowIfNull(columnId);
        ArgumentNullException.ThrowIfNull(value);
        if (_columnRowIndexes.TryGetValue(columnId, out FrozenDictionary<string, int>? index) &&
            index.TryGetValue(value, out int rowIdx))
        {
            row = _rows[rowIdx];
            return true;
        }

        row = null;
        return false;
    }

    /// <summary>Attempts to retrieve the first row where the specified indexed column matches <paramref name="value"/> with zero allocation.</summary>
    public bool TryGetRowByColumn(ReadOnlySpan<char> columnId, ReadOnlySpan<char> value, out CodeListRow? row)
    {
        if (_columnRowMapCharLookup.TryGetValue(columnId, out FrozenDictionary<string, int>? index))
        {
            FrozenDictionary<string, int>.AlternateLookup<ReadOnlySpan<char>> lookup = index.GetAlternateLookup<ReadOnlySpan<char>>();
            if (lookup.TryGetValue(value, out int rowIdx))
            {
                row = _rows[rowIdx];
                return true;
            }
        }

        row = null;
        return false;
    }

    /// <summary>Attempts to retrieve the first row where the specified indexed column matches <paramref name="utf8Value"/> with zero allocation.</summary>
    public bool TryGetRowByColumn(ReadOnlySpan<byte> utf8ColumnId, ReadOnlySpan<byte> utf8Value, out CodeListRow? row)
    {
        if (_columnUtf8Index.TryGetValue(utf8ColumnId, out int colIdx) &&
            (uint)colIdx < (uint)_columnRowUtf8Indexes.Length &&
            _columnRowUtf8Indexes[colIdx] is { } utf8Values &&
            utf8Values.TryGetValue(utf8Value, out int rowIdx))
        {
            row = _rows[rowIdx];
            return true;
        }

        row = null;
        return false;
    }

    /// <summary>Attempts to look up the zero-based column index for <paramref name="columnId"/>.</summary>
    public bool TryGetColumnIndex(ReadOnlySpan<char> columnId, out int index) => _columnCharLookup.TryGetValue(columnId, out index);

    /// <summary>Attempts to look up the zero-based column index for a UTF-8 <paramref name="utf8ColumnId"/>.</summary>
    public bool TryGetColumnIndex(ReadOnlySpan<byte> utf8ColumnId, out int index) => _columnUtf8Index.TryGetValue(utf8ColumnId, out index);

    /// <summary>Returns the row at the specified zero-based index.</summary>
    public CodeListRow GetRow(int index) => _rows[index];
}
