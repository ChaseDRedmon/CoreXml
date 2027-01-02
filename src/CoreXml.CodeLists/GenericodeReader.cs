using System.Collections.Frozen;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

namespace CoreXml.CodeLists;

/// <summary>
/// Streaming UTF-8 reader for OASIS genericode 1.0 (<c>.gc</c>) code list files built on <see cref="Utf8XmlReader"/>.
/// Rejects DTD/XXE declarations and skips unknown/foreign extension elements without truncating tables or rows.
/// </summary>
public static class GenericodeReader
{
    /// <summary>The OASIS genericode 1.0 XML namespace URI.</summary>
    public const string GenericodeNamespace = "http://docs.oasis-open.org/codelist/ns/genericode/1.0/";

    private static ReadOnlySpan<byte> GenericodeNsUtf8 => "http://docs.oasis-open.org/codelist/ns/genericode/1.0/"u8;

    /// <summary>Parses a genericode 1.0 document from a UTF-8 byte span into an immutable <see cref="CodeListTable"/>.</summary>
    public static CodeListTable Read(ReadOnlySpan<byte> utf8Xml, CodeListOptions? options = null)
    {
        CodeListOptions opts = (options ?? new CodeListOptions()).ValidateAndClone();
        if (utf8Xml.Length > opts.MaxBytes)
        {
            throw new CodeListsException(
                string.Create(CultureInfo.InvariantCulture, $"Genericode document exceeds MaxBytes ({opts.MaxBytes})."),
                CodeListsFailureKind.LimitExceeded);
        }

        if (utf8Xml.IsEmpty)
            throw new CodeListsException("Genericode document is empty.", CodeListsFailureKind.SyntaxError);

        var readerOptions = new Utf8XmlReaderOptions
        {
            MaxDepth = opts.MaxDepth,
            MaxAttributes = 64,
            SkipComments = true,
            SkipProcessingInstructions = true,
            SkipWhitespace = true,
        };

        using var ns = new Utf8XmlNamespaceResolver();
        var parser = new Parser(utf8Xml, readerOptions, opts, ns);
        return parser.ParseRoot();
    }

    /// <summary>Parses a genericode 1.0 document from XML text into an immutable <see cref="CodeListTable"/>.</summary>
    public static CodeListTable Read(string xml, CodeListOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(xml);
        CodeListOptions opts = (options ?? new CodeListOptions()).ValidateAndClone();
        if (xml.Length > opts.MaxBytes)
        {
            throw new CodeListsException(
                string.Create(CultureInfo.InvariantCulture, $"Genericode document exceeds MaxBytes ({opts.MaxBytes})."),
                CodeListsFailureKind.LimitExceeded);
        }

        int pooledMax = (int)Math.Min(opts.MaxBytes, Array.MaxLength);
        int initialCapacity = Math.Min(Math.Max(xml.Length, 256), pooledMax);
        using var writer = new XmlPooledBufferWriter(initialCapacity, zeroBuffersOnDispose: true, maxBytes: pooledMax);
        try
        {
            _ = writer.WriteStrictUtf8(xml.AsSpan(), pooledMax);
        }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded)
        {
            throw new CodeListsException(
                string.Create(CultureInfo.InvariantCulture, $"Genericode document exceeds MaxBytes ({opts.MaxBytes})."),
                CodeListsFailureKind.LimitExceeded,
                opts.PrivacySafeDiagnostics ? null : ex);
        }
        catch (EncoderFallbackException ex)
        {
            string msg = opts.PrivacySafeDiagnostics
                ? "Malformed genericode XML document."
                : "Malformed genericode XML document: Invalid UTF-16 surrogate in XML input.";
            throw new CodeListsException(msg, CodeListsFailureKind.SyntaxError, opts.PrivacySafeDiagnostics ? null : ex);
        }

        return Read(writer.WrittenSpan, opts);
    }

    /// <summary>Parses a genericode 1.0 document from a UTF-8 stream into an immutable <see cref="CodeListTable"/>.</summary>
    public static CodeListTable Read(Stream utf8Stream, CodeListOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(utf8Stream);
        CodeListOptions opts = (options ?? new CodeListOptions()).ValidateAndClone();

        int pooledMax = (int)Math.Min(opts.MaxBytes, Array.MaxLength);
        using var pooled = new XmlPooledBufferWriter(initialCapacity: Math.Min(16 * 1024, pooledMax), zeroBuffersOnDispose: true, maxBytes: pooledMax);
        if (!pooled.TryReadFrom(utf8Stream))
        {
            string message = opts.MaxBytes > Array.MaxLength
                ? string.Create(CultureInfo.InvariantCulture, $"Genericode stream exceeds maximum contiguous buffer length ({Array.MaxLength}; configured MaxBytes={opts.MaxBytes}).")
                : string.Create(CultureInfo.InvariantCulture, $"Genericode stream exceeds MaxBytes ({opts.MaxBytes}).");
            throw new CodeListsException(message, CodeListsFailureKind.LimitExceeded);
        }

        return Read(pooled.WrittenSpan, opts);
    }

    private ref struct Parser
    {
        private Utf8XmlReader _reader;
        private bool _hasCurrent;
        private readonly CodeListOptions _options;
        private readonly Utf8XmlNamespaceResolver _ns;

        private string? _shortName;
        private string? _longName;
        private string? _version;
        private string? _canonicalUri;
        private string? _canonicalVersionUri;
        private readonly List<string> _locationUris;

        private readonly List<CodeListColumn> _columns;
        private readonly Dictionary<string, int> _columnIndexMap;
        private readonly List<string> _singleColumnKeys;
        private readonly List<CodeListRow> _rows;
        private readonly List<Dictionary<string, int>> _perColumnIndexes;
        private FrozenDictionary<string, int>? _frozenColumnIndexes;
        private Utf8OrdinalIndex? _utf8ColumnIndexes;
        private string? _primaryKeyColumnId;

        internal Parser(ReadOnlySpan<byte> utf8Xml, Utf8XmlReaderOptions readerOptions, CodeListOptions options, Utf8XmlNamespaceResolver ns)
        {
            _reader = new Utf8XmlReader(utf8Xml, isFinalBlock: true, new Utf8XmlReaderState(readerOptions));
            _hasCurrent = false;
            _options = options;
            _ns = ns;
            _locationUris = [];
            _columns = [];
            _columnIndexMap = [with(StringComparer.Ordinal)];
            _singleColumnKeys = [];
            _rows = [];
            _perColumnIndexes = [];
        }

        internal CodeListTable ParseRoot()
        {
            while (MoveNext() && _reader.TokenType != XmlTokenType.StartElement)
            {
            }

            if (!_hasCurrent || _reader.TokenType != XmlTokenType.StartElement)
                throw new CodeListsException("Genericode document does not contain a root <CodeList> element.", CodeListsFailureKind.SyntaxError);

            ReadOnlySpan<byte> rootPrefix = _reader.PrefixSpan;
            ReadOnlySpan<byte> rootLocal = _reader.LocalNameSpan;

            _ns.PushScope();
            AdvancePastAttributes();

            if (!rootLocal.SequenceEqual("CodeList"u8) || !IsGenericodeNamespace(rootPrefix, allowEmpty: false))
            {
                throw new CodeListsException(
                    "Root element must be <CodeList> in namespace 'http://docs.oasis-open.org/codelist/ns/genericode/1.0/'.",
                    CodeListsFailureKind.InvalidDocument);
            }

            while (_hasCurrent)
            {
                if (_reader.TokenType == XmlTokenType.EndElement)
                {
                    MoveNext();
                    break;
                }

                if (_reader.TokenType != XmlTokenType.StartElement)
                {
                    MoveNext();
                    continue;
                }

                ReadOnlySpan<byte> prefix = _reader.PrefixSpan;
                ReadOnlySpan<byte> local = _reader.LocalNameSpan;
                _ns.PushScope();

                if (!IsGenericodeNamespace(prefix, allowEmpty: true))
                {
                    AdvancePastAttributes();
                    SkipBody();
                    _ns.PopScope();
                    continue;
                }

                if (local.SequenceEqual("Identification"u8))
                {
                    AdvancePastAttributes();
                    ParseIdentification();
                }
                else if (local.SequenceEqual("ColumnSet"u8))
                {
                    AdvancePastAttributes();
                    ParseColumnSet();
                }
                else if (local.SequenceEqual("SimpleCodeList"u8))
                {
                    if (_columns.Count == 0)
                        throw new CodeListsException("Genericode <SimpleCodeList> appeared before <ColumnSet> column definitions.", CodeListsFailureKind.InvalidDocument);

                    EnsureColumnIndexFrozen();
                    AdvancePastAttributes();
                    ParseSimpleCodeList();
                }
                else
                {
                    // Skip Annotation or any unknown extension element safely without truncating siblings.
                    AdvancePastAttributes();
                    SkipBody();
                }

                _ns.PopScope();
            }

            _ns.PopScope();

            if (_columns.Count == 0)
                throw new CodeListsException("Genericode document contains no <Column> definitions.", CodeListsFailureKind.InvalidDocument);

            EnsureColumnIndexFrozen();
            string primaryKeyId = ResolvePrimaryKeyColumnId();
            int primaryColIdx = _columnIndexMap[primaryKeyId];

            var primaryCodes = _perColumnIndexes[primaryColIdx].Keys.ToFrozenSet(StringComparer.Ordinal);
            var primaryRowIndex = _perColumnIndexes[primaryColIdx].ToFrozenDictionary(StringComparer.Ordinal);
            var primaryRowUtf8Index = Utf8OrdinalIndex.Build(_perColumnIndexes[primaryColIdx]);

            var columnIndexesDict = new Dictionary<string, FrozenDictionary<string, int>>(StringComparer.Ordinal);
            var columnRowUtf8Indexes = new Utf8OrdinalIndex?[_columns.Count];
            for (int i = 0; i < _columns.Count; i++)
            {
                string colId = _columns[i].Id;
                if (string.Equals(colId, primaryKeyId, StringComparison.Ordinal))
                {
                    columnIndexesDict[colId] = primaryRowIndex;
                    columnRowUtf8Indexes[i] = primaryRowUtf8Index;
                }
                else if (ContainsKeyColumn(colId))
                {
                    columnIndexesDict[colId] = _perColumnIndexes[i].ToFrozenDictionary(StringComparer.Ordinal);
                    columnRowUtf8Indexes[i] = Utf8OrdinalIndex.Build(_perColumnIndexes[i]);
                }
            }

            var keyColumnIds = _singleColumnKeys.Count > 0 ? _singleColumnKeys.ToArray() : [primaryKeyId];
            var ident = new CodeListIdentification(
                _shortName,
                _longName,
                _version,
                _canonicalUri,
                _canonicalVersionUri,
                [.. _locationUris]);

            return new CodeListTable(
                ident,
                [.. _columns],
                keyColumnIds,
                primaryKeyId,
                _frozenColumnIndexes!,
                _utf8ColumnIndexes!,
                [.. _rows],
                primaryCodes,
                primaryRowIndex,
                primaryRowUtf8Index,
                columnIndexesDict.ToFrozenDictionary(StringComparer.Ordinal),
                columnRowUtf8Indexes);
        }

        private readonly bool ContainsKeyColumn(string colId)
        {
            for (int i = 0; i < _singleColumnKeys.Count; i++)
            {
                if (string.Equals(_singleColumnKeys[i], colId, StringComparison.Ordinal))
                    return true;
            }

            return false;
        }

        private readonly string ResolvePrimaryKeyColumnId()
        {
            if (_primaryKeyColumnId is not null && _columnIndexMap.ContainsKey(_primaryKeyColumnId))
                return _primaryKeyColumnId;

            if (_singleColumnKeys.Count > 0 && _columnIndexMap.ContainsKey(_singleColumnKeys[0]))
                return _singleColumnKeys[0];

            if (_columnIndexMap.ContainsKey("code"))
                return "code";

            return _columns[0].Id;
        }

        private void EnsureColumnIndexFrozen()
        {
            if (_frozenColumnIndexes is null)
            {
                _frozenColumnIndexes = _columnIndexMap.ToFrozenDictionary(StringComparer.Ordinal);
                _utf8ColumnIndexes = Utf8OrdinalIndex.Build(_columnIndexMap);
            }
        }

        private void ParseIdentification()
        {
            while (_hasCurrent)
            {
                if (_reader.TokenType == XmlTokenType.EndElement)
                {
                    MoveNext();
                    return;
                }

                if (_reader.TokenType != XmlTokenType.StartElement)
                {
                    MoveNext();
                    continue;
                }

                ReadOnlySpan<byte> prefix = _reader.PrefixSpan;
                ReadOnlySpan<byte> local = _reader.LocalNameSpan;
                _ns.PushScope();

                if (!IsGenericodeNamespace(prefix, allowEmpty: true))
                {
                    AdvancePastAttributes();
                    SkipBody();
                    _ns.PopScope();
                    continue;
                }

                AdvancePastAttributes();
                if (local.SequenceEqual("ShortName"u8))
                {
                    _shortName = ReadElementText();
                }
                else if (local.SequenceEqual("LongName"u8))
                {
                    _longName = ReadElementText();
                }
                else if (local.SequenceEqual("Version"u8))
                {
                    _version = ReadElementText();
                }
                else if (local.SequenceEqual("CanonicalUri"u8))
                {
                    _canonicalUri = ReadElementText();
                }
                else if (local.SequenceEqual("CanonicalVersionUri"u8))
                {
                    _canonicalVersionUri = ReadElementText();
                }
                else if (local.SequenceEqual("LocationUri"u8))
                {
                    string loc = ReadElementText();
                    if (!string.IsNullOrEmpty(loc))
                        _locationUris.Add(loc);
                }
                else
                {
                    SkipBody();
                }

                _ns.PopScope();
            }
        }

        private void ParseColumnSet()
        {
            while (_hasCurrent)
            {
                if (_reader.TokenType == XmlTokenType.EndElement)
                {
                    MoveNext();
                    return;
                }

                if (_reader.TokenType != XmlTokenType.StartElement)
                {
                    MoveNext();
                    continue;
                }

                ReadOnlySpan<byte> prefix = _reader.PrefixSpan;
                ReadOnlySpan<byte> local = _reader.LocalNameSpan;
                _ns.PushScope();

                if (!IsGenericodeNamespace(prefix, allowEmpty: true))
                {
                    AdvancePastAttributes();
                    SkipBody();
                    _ns.PopScope();
                    continue;
                }

                if (local.SequenceEqual("Column"u8))
                {
                    ParseColumn();
                }
                else if (local.SequenceEqual("Key"u8))
                {
                    ParseKey();
                }
                else
                {
                    AdvancePastAttributes();
                    SkipBody();
                }

                _ns.PopScope();
            }
        }

        private void ParseColumn()
        {
            if (_columns.Count >= _options.MaxColumns)
            {
                throw new CodeListsException(
                    string.Create(CultureInfo.InvariantCulture, $"Genericode column count exceeds MaxColumns ({_options.MaxColumns})."),
                    CodeListsFailureKind.LimitExceeded);
            }

            string? id = null;
            CodeListColumnUse use = CodeListColumnUse.Optional;

            while (MoveNext() && _reader.TokenType == XmlTokenType.Attribute)
            {
                ReadOnlySpan<byte> prefix = _reader.PrefixSpan;
                ReadOnlySpan<byte> local = _reader.LocalNameSpan;
                if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(prefix, local, out ReadOnlySpan<byte> declared))
                {
                    DeclareNamespace(declared);
                }
                else if (prefix.IsEmpty && local.SequenceEqual("Id"u8))
                {
                    id = ReadBoundedString();
                }
                else if (prefix.IsEmpty && local.SequenceEqual("Use"u8))
                {
                    if (_reader.ValueTextEquals("required"u8))
                        use = CodeListColumnUse.Required;
                }
            }

            if (string.IsNullOrEmpty(id))
                throw new CodeListsException("Genericode <Column> element is missing required 'Id' attribute.", CodeListsFailureKind.InvalidDocument);

            string? shortName = null;
            string? longName = null;
            string? dataType = null;
            string? dataTypeLibrary = null;
            string? lang = null;

            while (_hasCurrent)
            {
                if (_reader.TokenType == XmlTokenType.EndElement)
                {
                    MoveNext();
                    break;
                }

                if (_reader.TokenType != XmlTokenType.StartElement)
                {
                    MoveNext();
                    continue;
                }

                ReadOnlySpan<byte> prefix = _reader.PrefixSpan;
                ReadOnlySpan<byte> local = _reader.LocalNameSpan;
                _ns.PushScope();

                if (!IsGenericodeNamespace(prefix, allowEmpty: true))
                {
                    AdvancePastAttributes();
                    SkipBody();
                    _ns.PopScope();
                    continue;
                }

                if (local.SequenceEqual("ShortName"u8))
                {
                    AdvancePastAttributes();
                    shortName = ReadElementText();
                }
                else if (local.SequenceEqual("LongName"u8))
                {
                    AdvancePastAttributes();
                    longName = ReadElementText();
                }
                else if (local.SequenceEqual("Data"u8))
                {
                    while (MoveNext() && _reader.TokenType == XmlTokenType.Attribute)
                    {
                        ReadOnlySpan<byte> ap = _reader.PrefixSpan;
                        ReadOnlySpan<byte> al = _reader.LocalNameSpan;
                        if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(ap, al, out ReadOnlySpan<byte> d))
                            DeclareNamespace(d);
                        else if (ap.IsEmpty && al.SequenceEqual("Type"u8))
                            dataType = ReadBoundedString();
                        else if (ap.IsEmpty && al.SequenceEqual("DataTypeLibrary"u8))
                            dataTypeLibrary = ReadBoundedString();
                        else if (ap.IsEmpty && al.SequenceEqual("Lang"u8))
                            lang = ReadBoundedString();
                    }

                    SkipBody();
                }
                else
                {
                    AdvancePastAttributes();
                    SkipBody();
                }

                _ns.PopScope();
            }

            if (!_columnIndexMap.TryAdd(id, _columns.Count))
                throw new CodeListsException("Duplicate <Column> identifier in genericode document.", CodeListsFailureKind.InvalidDocument);

            _columns.Add(new CodeListColumn(id, use, shortName, longName, dataType, dataTypeLibrary, lang));
            _perColumnIndexes.Add([with(StringComparer.Ordinal)]);
        }

        private void ParseKey()
        {
            while (MoveNext() && _reader.TokenType == XmlTokenType.Attribute)
            {
                ReadOnlySpan<byte> prefix = _reader.PrefixSpan;
                ReadOnlySpan<byte> local = _reader.LocalNameSpan;
                if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(prefix, local, out ReadOnlySpan<byte> declared))
                    DeclareNamespace(declared);
            }

            List<string>? refs = null;
            while (_hasCurrent)
            {
                if (_reader.TokenType == XmlTokenType.EndElement)
                {
                    MoveNext();
                    break;
                }

                if (_reader.TokenType != XmlTokenType.StartElement)
                {
                    MoveNext();
                    continue;
                }

                ReadOnlySpan<byte> prefix = _reader.PrefixSpan;
                ReadOnlySpan<byte> local = _reader.LocalNameSpan;
                _ns.PushScope();

                if (IsGenericodeNamespace(prefix, allowEmpty: true) && local.SequenceEqual("ColumnRef"u8))
                {
                    string? colRef = null;
                    while (MoveNext() && _reader.TokenType == XmlTokenType.Attribute)
                    {
                        ReadOnlySpan<byte> ap = _reader.PrefixSpan;
                        ReadOnlySpan<byte> al = _reader.LocalNameSpan;
                        if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(ap, al, out ReadOnlySpan<byte> d))
                            DeclareNamespace(d);
                        else if (ap.IsEmpty && al.SequenceEqual("Ref"u8))
                            colRef = ReadBoundedString();
                    }

                    if (!string.IsNullOrEmpty(colRef))
                    {
                        refs ??= [];
                        refs.Add(colRef);
                    }

                    SkipBody();
                }
                else
                {
                    AdvancePastAttributes();
                    SkipBody();
                }

                _ns.PopScope();
            }

            if (refs is { Count: 1 })
            {
                string colId = refs[0];
                _primaryKeyColumnId ??= colId;
                if (!ContainsKeyColumn(colId))
                    _singleColumnKeys.Add(colId);
            }
        }

        private void ParseSimpleCodeList()
        {
            while (_hasCurrent)
            {
                if (_reader.TokenType == XmlTokenType.EndElement)
                {
                    MoveNext();
                    return;
                }

                if (_reader.TokenType != XmlTokenType.StartElement)
                {
                    MoveNext();
                    continue;
                }

                ReadOnlySpan<byte> prefix = _reader.PrefixSpan;
                ReadOnlySpan<byte> local = _reader.LocalNameSpan;
                _ns.PushScope();

                if (IsGenericodeNamespace(prefix, allowEmpty: true) && local.SequenceEqual("Row"u8))
                {
                    AdvancePastAttributes();
                    ParseRow();
                }
                else
                {
                    AdvancePastAttributes();
                    SkipBody();
                }

                _ns.PopScope();
            }
        }

        private void ParseRow()
        {
            if (_rows.Count >= _options.MaxRows)
            {
                throw new CodeListsException(
                    string.Create(CultureInfo.InvariantCulture, $"Genericode row count exceeds MaxRows ({_options.MaxRows})."),
                    CodeListsFailureKind.LimitExceeded);
            }

            int rowIndex = _rows.Count;
            string?[] values = new string?[_columns.Count];
            bool[] seenColumns = new bool[_columns.Count];
            int valuesSeen = 0;

            while (_hasCurrent)
            {
                if (_reader.TokenType == XmlTokenType.EndElement)
                {
                    MoveNext();
                    break;
                }

                if (_reader.TokenType != XmlTokenType.StartElement)
                {
                    MoveNext();
                    continue;
                }

                ReadOnlySpan<byte> prefix = _reader.PrefixSpan;
                ReadOnlySpan<byte> local = _reader.LocalNameSpan;
                _ns.PushScope();

                if (IsGenericodeNamespace(prefix, allowEmpty: true) && local.SequenceEqual("Value"u8))
                {
                    valuesSeen++;
                    if (valuesSeen > _options.MaxValuesPerRow)
                    {
                        throw new CodeListsException(
                            string.Create(CultureInfo.InvariantCulture, $"Genericode row value count exceeds MaxValuesPerRow ({_options.MaxValuesPerRow})."),
                            CodeListsFailureKind.LimitExceeded);
                    }

                    int colIdx = -1;
                    while (MoveNext() && _reader.TokenType == XmlTokenType.Attribute)
                    {
                        ReadOnlySpan<byte> ap = _reader.PrefixSpan;
                        ReadOnlySpan<byte> al = _reader.LocalNameSpan;
                        if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(ap, al, out ReadOnlySpan<byte> d))
                        {
                            DeclareNamespace(d);
                        }
                        else if (ap.IsEmpty && al.SequenceEqual("ColumnRef"u8))
                        {
                            colIdx = ResolveColumnIndexFromAttribute();
                        }
                    }

                    string? cellValue = ParseValueBody();
                    if (colIdx >= 0 && cellValue is not null)
                    {
                        if (seenColumns[colIdx])
                            throw new CodeListsException("Duplicate <Value> for the same ColumnRef within a genericode <Row>.", CodeListsFailureKind.InvalidDocument);

                        seenColumns[colIdx] = true;
                        values[colIdx] = cellValue;
                        _perColumnIndexes[colIdx].TryAdd(cellValue, rowIndex);
                    }
                }
                else
                {
                    AdvancePastAttributes();
                    SkipBody();
                }

                _ns.PopScope();
            }

            _rows.Add(new CodeListRow(rowIndex, values, _frozenColumnIndexes!, _utf8ColumnIndexes!));
        }

        private readonly int ResolveColumnIndexFromAttribute()
        {
            if (!_reader.HasValueSequence && !_reader.ValueIsEscaped)
                return _utf8ColumnIndexes!.TryGetValue(_reader.ValueSpan, out int idx) ? idx : -1;

            string colRef = ReadBoundedString();
            return _columnIndexMap.TryGetValue(colRef, out int mapped) ? mapped : -1;
        }

        private string? ParseValueBody()
        {
            string? simpleValue = null;
            while (_hasCurrent)
            {
                if (_reader.TokenType == XmlTokenType.EndElement)
                {
                    MoveNext();
                    break;
                }

                if (_reader.TokenType != XmlTokenType.StartElement)
                {
                    MoveNext();
                    continue;
                }

                ReadOnlySpan<byte> prefix = _reader.PrefixSpan;
                ReadOnlySpan<byte> local = _reader.LocalNameSpan;
                _ns.PushScope();
                AdvancePastAttributes();

                if (IsGenericodeNamespace(prefix, allowEmpty: true) && local.SequenceEqual("SimpleValue"u8))
                {
                    simpleValue = ReadElementText();
                }
                else
                {
                    SkipBody();
                }

                _ns.PopScope();
            }

            return simpleValue;
        }

        private string ReadElementText()
        {
            StringBuilder? sb = null;
            string? single = null;
            int totalLength = 0;

            while (_hasCurrent)
            {
                XmlTokenType token = _reader.TokenType;
                if (token == XmlTokenType.EndElement)
                {
                    MoveNext();
                    break;
                }

                if (token is XmlTokenType.Text or XmlTokenType.CData or XmlTokenType.Whitespace)
                {
                    string chunk = ReadBoundedString();
                    totalLength += chunk.Length;
                    if (totalLength > _options.MaxStringLength)
                    {
                        throw new CodeListsException(
                            string.Create(CultureInfo.InvariantCulture, $"Genericode text value exceeds MaxStringLength ({_options.MaxStringLength})."),
                            CodeListsFailureKind.LimitExceeded);
                    }

                    if (sb is not null)
                    {
                        sb.Append(chunk);
                    }
                    else if (single is null)
                    {
                        single = chunk;
                    }
                    else
                    {
                        sb = new StringBuilder(single.Length + chunk.Length);
                        sb.Append(single);
                        sb.Append(chunk);
                    }

                    MoveNext();
                }
                else if (token == XmlTokenType.StartElement)
                {
                    _ns.PushScope();
                    AdvancePastAttributes();
                    SkipBody();
                    _ns.PopScope();
                }
                else
                {
                    MoveNext();
                }
            }

            return sb?.ToString() ?? single ?? string.Empty;
        }

        private readonly string ReadBoundedString()
        {
            string value = _reader.GetString();
            if (value.Length > _options.MaxStringLength)
            {
                throw new CodeListsException(
                    string.Create(CultureInfo.InvariantCulture, $"Genericode value exceeds MaxStringLength ({_options.MaxStringLength})."),
                    CodeListsFailureKind.LimitExceeded);
            }

            return value;
        }

        private void AdvancePastAttributes()
        {
            while (MoveNext() && _reader.TokenType == XmlTokenType.Attribute)
            {
                ReadOnlySpan<byte> prefix = _reader.PrefixSpan;
                ReadOnlySpan<byte> local = _reader.LocalNameSpan;
                if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(prefix, local, out ReadOnlySpan<byte> declared))
                    DeclareNamespace(declared);
            }
        }

        private void DeclareNamespace(scoped ReadOnlySpan<byte> declaredPrefix)
        {
            try
            {
                _ = _ns.DeclareAttributeValue(declaredPrefix, ref _reader);
            }
            catch (Exception ex) when (ex is XmlProcessingException or FormatException or InvalidOperationException)
            {
                throw CreateException("Invalid XML namespace declaration in genericode document.", CodeListsFailureKind.SyntaxError, ex);
            }
        }

        private void SkipBody()
        {
            int depth = 1;
            while (depth > 0 && _hasCurrent)
            {
                if (_reader.TokenType == XmlTokenType.StartElement)
                    depth++;
                else if (_reader.TokenType == XmlTokenType.EndElement)
                    depth--;

                MoveNext();
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private readonly bool IsGenericodeNamespace(scoped ReadOnlySpan<byte> prefix, bool allowEmpty)
        {
            if (_ns.TryLookupNamespace(prefix, isAttribute: false, out ReadOnlySpan<byte> uriUtf8))
                return uriUtf8.SequenceEqual(GenericodeNsUtf8) || (allowEmpty && uriUtf8.IsEmpty);

            return allowEmpty && prefix.IsEmpty;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool MoveNext()
        {
            try
            {
                _hasCurrent = _reader.Read();
                return _hasCurrent;
            }
            catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.DtdProhibited)
            {
                throw CreateException("DTD declarations are prohibited in genericode documents.", CodeListsFailureKind.DtdProhibited, ex);
            }
            catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxDepthExceeded)
            {
                throw CreateException("Genericode document exceeded MaxDepth.", CodeListsFailureKind.LimitExceeded, ex);
            }
            catch (Exception ex) when (ex is XmlProcessingException or FormatException)
            {
                string msg = _options.PrivacySafeDiagnostics ? "Malformed genericode XML document." : $"Malformed genericode XML document: {ex.Message}";
                throw CreateException(msg, CodeListsFailureKind.SyntaxError, ex);
            }
        }

        private readonly CodeListsException CreateException(string message, CodeListsFailureKind failureKind, Exception inner) =>
            new(message, failureKind, _options.PrivacySafeDiagnostics ? null : inner);
    }
}
