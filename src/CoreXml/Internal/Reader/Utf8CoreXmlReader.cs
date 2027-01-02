using System.Buffers.Text;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Unicode;

namespace CoreXml.Internal.Reader;

/// <summary>
/// Synchronous, byte-based XML reader for the reflection path (issue #284). It reads UTF-8 directly
/// from an immutable byte array: no TextReader decode, no async state machine, no lock. It handles the
/// common XML 1.0 constructs (elements, attributes, text, CDATA, comments, processing instructions,
/// namespaces, character references). When it reaches a construct it does not support (a DTD, an entity
/// reference, or XML 1.1) it sets <see cref="RequiresFallback"/> and throws
/// <see cref="Utf8CoreXmlReaderFallbackException"/>; the caller then re-reads the same bytes with
/// <see cref="Utf16ConformanceXmlReader"/>.
/// </summary>
internal sealed class Utf8CoreXmlReader : CoreXmlReader
{
    private readonly byte[] _bytes;
    private readonly int _length;
    private int _pos;

    private const string XmlNsUri = "http://www.w3.org/2000/xmlns/";
    private const string XmlNamespaceUri = "http://www.w3.org/XML/1998/namespace";
    internal const int MaxOrdinaryAttributes = 256;
    internal const int MaxNameBytes = 4096;

    private CoreXmlNodeType _nodeType;
    private CoreXmlReadState _readState;
    private string _name = string.Empty;
    private string _localName = string.Empty;
    private string _prefix = string.Empty;
    private string _namespaceUri = string.Empty;
    private int _localNameUtf8Start;
    private int _localNameUtf8Length;
    private string? _value;
    private string? _chunkedRemainder;
    private int _valueOffset;
    private bool _isEmptyElement;

    private readonly List<AttributeInfo> _attributes = [];
    private List<RawAttribute>? _rawAttrs;
    private List<(string Name, string Uri)>? _declarations;
    private HashSet<string>? _lexicalNames;
    private HashSet<(string Local, string Uri)>? _expandedAttrs;
    private int _attrIndex = -1;
    private bool _attributeValue;
    private int _depth;
    private int _nodeStartPos;
    private readonly ReaderAtomTable _nameTable = new();
    private ReaderNamespaceContext _namespaces;
    private readonly Stack<ElementFrame> _elementStack = new();
    private bool _pendingPop;

    private readonly CoreXmlReaderSettings _settings;
    private readonly long _documentLimit;
    private readonly int _maxDepth;
    private readonly int _maxAttributes;
    private readonly int _maxNameLength;
    private readonly int _maxNamespaceDeclarations;
    private readonly bool _rejectProcessingInstructions;
    internal int ConfiguredMaxDepth => _maxDepth;
    private readonly bool _fourthEdition;
    private readonly bool _normalizeParserFailures;
    private readonly int _startPos;
    private bool _rootElementSeen;
    private ExceptionDispatchInfo? _failure;

    public bool RequiresFallback { get; private set; }

    internal Utf8CoreXmlReader(byte[] bytes, XmlSerializerOptions options, bool normalizeParserFailures = false)
        : this(bytes, (bytes ?? throw new ArgumentNullException(nameof(bytes))).Length, options, normalizeParserFailures)
    {
    }

    internal Utf8CoreXmlReader(byte[] bytes, int length, XmlSerializerOptions options, bool normalizeParserFailures = false, bool validatedUtf8 = false)
        : this(bytes, length,
            (options ?? throw new ArgumentNullException(nameof(options))).MaxCharactersInDocument,
            options.MaxDepth,
            options.XmlEdition,
            options.AllowDtd,
            options.MaxCharactersFromEntities,
            normalizeParserFailures,
            validatedUtf8,
            options.MaxAttributes,
            options.MaxNameLength,
            options.MaxNamespaceDeclarations,
            options.RejectProcessingInstructions)
    {
    }

    internal Utf8CoreXmlReader(byte[] bytes, long documentLimit = int.MaxValue, int maxDepth = 64,
        Xml10Edition xmlEdition = Xml10Edition.Fifth, bool allowDtd = false,
        long entityLimit = 1024 * 1024, bool normalizeParserFailures = false)
        : this(bytes, (bytes ?? throw new ArgumentNullException(nameof(bytes))).Length,
            documentLimit, maxDepth, xmlEdition, allowDtd, entityLimit, normalizeParserFailures, validatedUtf8: false)
    {
    }

    internal Utf8CoreXmlReader(byte[] bytes, int length, long documentLimit, int maxDepth,
        Xml10Edition xmlEdition, bool allowDtd, long entityLimit, bool normalizeParserFailures, bool validatedUtf8 = false,
        int maxAttributes = MaxOrdinaryAttributes, int maxNameLength = MaxNameBytes,
        int maxNamespaceDeclarations = ReaderNamespaceContext.DefaultMaxActiveBindings,
        bool rejectProcessingInstructions = false)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        _bytes = bytes;
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, bytes.Length);
        _length = length;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(documentLimit);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(entityLimit);
        if (maxDepth is < 1 or > 1024) ThrowHelper.ThrowArgumentOutOfRangeException(nameof(maxDepth));
        if (xmlEdition is not (Xml10Edition.Fourth or Xml10Edition.Fifth))
            ThrowHelper.ThrowArgumentOutOfRangeException(nameof(xmlEdition));

        _documentLimit = documentLimit;
        _maxDepth = maxDepth;
        _maxAttributes = maxAttributes;
        _maxNameLength = maxNameLength;
        _maxNamespaceDeclarations = maxNamespaceDeclarations;
        _rejectProcessingInstructions = rejectProcessingInstructions;
        _fourthEdition = xmlEdition == Xml10Edition.Fourth;
        _normalizeParserFailures = normalizeParserFailures;
        _settings = new CoreXmlReaderSettings(xmlEdition, allowDtd, maxDepth, documentLimit,
            maxCharactersFromEntities: entityLimit, maxEntityDepth: 64, maxContentModelDepth: 64,
            eventObservation: false);
        _namespaces = new ReaderNamespaceContext(_nameTable);

        // The byte reader only handles UTF-8. A non-UTF-8 byte order mark must be handled by the
        // candidate reader, which performs its own encoding selection.
        bool utf8Bom = length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        bool bom = (length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            || (length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            || utf8Bom;
        if (bom && !utf8Bom)
            ThrowHelper.ThrowUtf8CoreXmlReaderFallback("Non-UTF-8 byte order mark requires the candidate reader.");

        int startPos = utf8Bom ? 3 : 0;
        ReadOnlySpan<byte> payload = bytes.AsSpan(startPos, length - startPos);
        if (!validatedUtf8 && !Utf8.IsValid(payload))
        {
            var failure = new ParserFailure(ParserErrorCode.MalformedDocument, "Invalid UTF-8 byte sequence.", Location);
            throw normalizeParserFailures
                ? new XmlProcessingException(failure.RawMessage, failure.FailureKind, failure, failure.LineNumber, failure.LinePosition)
                : failure;
        }

        if (length - startPos > _documentLimit && XmlEncoding.CountUtf16Chars(payload) > _documentLimit)
        {
            var failure = new ParserFailure(ParserErrorCode.DocumentLimit, "XML document character limit exceeded.", Location);
            throw normalizeParserFailures
                ? new XmlProcessingException(failure.RawMessage, failure.FailureKind, failure, failure.LineNumber, failure.LinePosition)
                : failure;
        }

        _pos = startPos;
        _startPos = startPos;
        _nodeStartPos = startPos;
    }

    internal void ThrowIfFailed() => _failure?.Throw();

    protected override void ThrowIfReaderFailed() => _failure?.Throw();

    internal bool TryGetElementLocalNameUtf8(out ReadOnlySpan<byte> localUtf8)
    {
        if (_nodeType == CoreXmlNodeType.Element && _attrIndex < 0 && !_attributeValue && _localNameUtf8Length > 0)
        {
            localUtf8 = _bytes.AsSpan(_localNameUtf8Start, _localNameUtf8Length);
            return true;
        }
        localUtf8 = default;
        return false;
    }

    internal bool TryGetAttributeLocalNameUtf8(out ReadOnlySpan<byte> localUtf8)
    {
        if (_attrIndex >= 0 && !_attributeValue)
        {
            var attr = _attributes[_attrIndex];
            if (attr.LocalNameLength > 0)
            {
                localUtf8 = _bytes.AsSpan(attr.LocalNameStart, attr.LocalNameLength);
                return true;
            }
        }
        localUtf8 = default;
        return false;
    }

    internal bool TryGetAttributeValueAsciiUtf8(out ReadOnlySpan<byte> valueUtf8)
    {
        if (_attrIndex >= 0 && !_attributeValue)
        {
            var attr = _attributes[_attrIndex];
            if (!attr.NeedsUnescape && attr.IsAscii && attr.ValueLength > 0)
            {
                valueUtf8 = _bytes.AsSpan(attr.ValueStart, attr.ValueLength);
                return true;
            }
        }
        valueUtf8 = default;
        return false;
    }

    internal bool TryPeekSimpleScalarElementUtf8(out ReadOnlySpan<byte> trimmed, out int closeTagEndPos)
    {
        trimmed = default;
        closeTagEndPos = 0;
        if (RequiresFallback || _nodeType != CoreXmlNodeType.Element || _isEmptyElement ||
            _attrIndex >= 0 || _attributeValue || _pendingPop || _elementStack.Count == 0)
            return false;

        ReadOnlySpan<byte> remaining = _bytes.AsSpan(_pos, _length - _pos);
        int relLt = remaining.IndexOf((byte)'<');
        if (relLt <= 0 || relLt + 1 >= remaining.Length || remaining[relLt + 1] != (byte)'/')
            return false;

        ReadOnlySpan<byte> raw = remaining[..relLt];
        if (raw.ContainsAny((byte)'&', (byte)']') || !Ascii.IsValid(raw) || !Utf8XmlPrimitives.HasNoForbiddenXmlBytes(raw))
            return false;

        int closeNameStart = _pos + relLt + 2;
        int relGt = _bytes.AsSpan(closeNameStart, _length - closeNameStart).IndexOf((byte)'>');
        if (relGt <= 0)
            return false;

        int closeEnd = closeNameStart + relGt;
        while (closeEnd > closeNameStart && Utf8XmlPrimitives.IsXmlSpace(_bytes[closeEnd - 1]))
            closeEnd--;
        ReadOnlySpan<byte> closeSpan = _bytes.AsSpan(closeNameStart, closeEnd - closeNameStart);
        if (!FastXmlReader.IsName(closeSpan, _elementStack.Peek().FullName))
            return false;

        trimmed = Utf8XmlPrimitives.TrimXmlSpace(raw);
        if (trimmed.IsEmpty)
            return false;
        closeTagEndPos = closeNameStart + relGt + 1;
        return true;
    }

    internal void CommitSimpleScalarElement(int closeTagEndPos)
    {
        _elementStack.Pop();
        _namespaces.PopScope();
        _pos = closeTagEndPos;
        _nodeStartPos = closeTagEndPos;
        _pendingPop = false;
        _attributes.Clear();
        ResetAttributeCursor();
        Read();
    }

    internal bool TryReadSimpleStringElementUtf8(out string value)
    {
        value = string.Empty;
        if (RequiresFallback || _nodeType != CoreXmlNodeType.Element ||
            _attrIndex >= 0 || _attributeValue)
        {
            return false;
        }
        if (_isEmptyElement)
        {
            Read();
            return true;
        }
        if (_pendingPop || _elementStack.Count == 0)
            return false;

        ReadOnlySpan<byte> remaining = _bytes.AsSpan(_pos, _length - _pos);
        int relLt = remaining.IndexOf((byte)'<');
        if (relLt < 0 || relLt + 1 >= remaining.Length || remaining[relLt + 1] != (byte)'/')
            return false;

        int closeNameStart = _pos + relLt + 2;
        int relGt = _bytes.AsSpan(closeNameStart, _length - closeNameStart).IndexOf((byte)'>');
        if (relGt <= 0)
            return false;

        int closeEnd = closeNameStart + relGt;
        while (closeEnd > closeNameStart && Utf8XmlPrimitives.IsXmlSpace(_bytes[closeEnd - 1]))
            closeEnd--;
        ReadOnlySpan<byte> closeSpan = _bytes.AsSpan(closeNameStart, closeEnd - closeNameStart);
        if (!FastXmlReader.IsName(closeSpan, _elementStack.Peek().FullName))
            return false;

        ReadOnlySpan<byte> raw = remaining[..relLt];
        if (!Utf8XmlPrimitives.TryDecodeElementTextUtf8(raw, out string decoded))
            return false;

        value = decoded;
        CommitSimpleScalarElement(closeNameStart + relGt + 1);
        return true;
    }

    internal bool CanReadRawUnqualifiedDictionaryEntries =>
        !RequiresFallback &&
        _nodeType == CoreXmlNodeType.Element &&
        !_isEmptyElement &&
        _attrIndex < 0 &&
        !_attributeValue &&
        !_pendingPop &&
        _elementStack.Count > 0 &&
        _elementStack.Count + 2 <= _maxDepth &&
        string.IsNullOrEmpty(_namespaces.LookupNamespace(string.Empty));

    internal bool TryPeekRawDictionaryEntryUtf8(
        out string? key,
        out ReadOnlySpan<byte> rawValueUtf8,
        out bool isSelfClosingEmptyValue,
        out int nextPos)
    {
        key = null;
        rawValueUtf8 = default;
        isSelfClosingEmptyValue = false;
        nextPos = _pos;

        int p = _pos + Utf8XmlLexical.SkipXmlSpace(_bytes.AsSpan(_pos, _length - _pos));
        ReadOnlySpan<byte> rem = _bytes.AsSpan(p, _length - p);
        if (!rem.StartsWith("<Entry key=\""u8))
            return false;

        ReadOnlySpan<byte> afterKeyPrefix = rem[12..];
        int quoteRel = afterKeyPrefix.IndexOf((byte)'"');
        if (quoteRel < 0)
            return false;

        ReadOnlySpan<byte> keyBytes = afterKeyPrefix[..quoteRel];
        if (keyBytes.IndexOf((byte)'<') >= 0)
            return false;

        ReadOnlySpan<byte> afterKeyQuote = afterKeyPrefix[(quoteRel + 1)..];
        if (afterKeyQuote.StartsWith("><Value>"u8))
        {
            ReadOnlySpan<byte> afterValueOpen = afterKeyQuote[8..];
            int closeRel = afterValueOpen.IndexOf("</Value></Entry>"u8);
            if (closeRel < 0)
                return false;

            ReadOnlySpan<byte> valSpan = afterValueOpen[..closeRel];
            if (valSpan.IndexOf((byte)'<') >= 0)
                return false;

            if (!Utf8XmlPrimitives.TryDecodeAttributeTextUtf8(keyBytes, out key))
                return false;

            rawValueUtf8 = valSpan;
            nextPos = p + 12 + quoteRel + 1 + 8 + closeRel + 16;
            return true;
        }

        if (afterKeyQuote.StartsWith("><Value /></Entry>"u8))
        {
            if (!Utf8XmlPrimitives.TryDecodeAttributeTextUtf8(keyBytes, out key))
                return false;
            isSelfClosingEmptyValue = true;
            nextPos = p + 12 + quoteRel + 1 + 18;
            return true;
        }

        if (afterKeyQuote.StartsWith("><Value/></Entry>"u8))
        {
            if (!Utf8XmlPrimitives.TryDecodeAttributeTextUtf8(keyBytes, out key))
                return false;
            isSelfClosingEmptyValue = true;
            nextPos = p + 12 + quoteRel + 1 + 17;
            return true;
        }

        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void CommitRawPosition(int newPos) => _pos = newPos;

    // ---- CoreXmlReader properties ----
    public override CoreXmlReaderSettings Settings => _settings;
    public override CoreXmlNodeType NodeType =>
        _attributeValue ? CoreXmlNodeType.Text
        : _attrIndex >= 0 ? CoreXmlNodeType.Attribute
        : _nodeType;
    public override string Name =>
        _attributeValue ? string.Empty
        : _attrIndex >= 0 ? _attributes[_attrIndex].Name
        : _name;
    public override string LocalName =>
        _attributeValue ? string.Empty
        : _attrIndex >= 0 ? _attributes[_attrIndex].LocalName
        : _localName;
    public override string Prefix =>
        _attributeValue ? string.Empty
        : _attrIndex >= 0 ? _attributes[_attrIndex].Prefix
        : _prefix;
    public override string NamespaceURI =>
        _attributeValue ? string.Empty
        : _attrIndex >= 0 ? _attributes[_attrIndex].NamespaceUri
        : _namespaceUri;
    public override string Value
    {
        get
        {
            if (_chunkedRemainder is not null && _valueOffset == 0) return _chunkedRemainder;
            string value = CurrentRawValue;
            if (_valueOffset == 0) return value;
            value = value[_valueOffset..];
            if (_attributeValue || _attrIndex >= 0)
                _chunkedRemainder = value;
            else
                _value = value;
            _valueOffset = 0;
            return value;
        }
    }
    private string CurrentRawValue =>
        _chunkedRemainder ?? (_attrIndex >= 0 ? GetAttributeValueAt(_attrIndex) : (_value ?? string.Empty));

    private string MaterializeRawValue(int valStart, int valLen, bool needsUnescape, bool isAscii)
    {
        if (valLen == 0) return string.Empty;
        ReadOnlySpan<byte> valSpan = _bytes.AsSpan(valStart, valLen);
        return needsUnescape
            ? DecodeAndUnescapeUtf8(valSpan, isAttribute: true)
            : isAscii
                ? Encoding.Latin1.GetString(valSpan)
                : Encoding.UTF8.GetString(valSpan);
    }

    private string GetAttributeValueAt(int index)
    {
        ref AttributeInfo attr = ref CollectionsMarshal.AsSpan(_attributes)[index];
        string? value = attr.MaterializedValue;
        if (value is not null) return value;
        value = MaterializeRawValue(attr.ValueStart, attr.ValueLength, attr.NeedsUnescape, attr.IsAscii);
        attr.MaterializedValue = value;
        return value;
    }

    public override string BaseURI => string.Empty;
    public override int AttributeCount => _attributes.Count;
    public override bool HasValue => NodeType is CoreXmlNodeType.Attribute or CoreXmlNodeType.Text or CoreXmlNodeType.CDATA
        or CoreXmlNodeType.Comment or CoreXmlNodeType.ProcessingInstruction or CoreXmlNodeType.XmlDeclaration
        or CoreXmlNodeType.DocumentType or CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace;
    public override bool IsEmptyElement => NodeType == CoreXmlNodeType.Element && _isEmptyElement;
    public override bool EOF => _readState == CoreXmlReadState.EndOfFile;
    public override CoreXmlReadState ReadState => _readState;
    public override CoreXmlNameTable NameTable => _nameTable;
    public override bool CanResolveEntity => false;
    public override bool CanReadValueChunk => true;
    public override string XmlLang => _elementStack.Count == 0 ? string.Empty : _elementStack.Peek().XmlLang;
    public override CoreXmlSpace XmlSpace => _elementStack.Count == 0 ? CoreXmlSpace.None : _elementStack.Peek().XmlSpace;
    public override bool IsDefault => !_attributeValue && _attrIndex >= 0 && _attributes[_attrIndex].IsDefault;
    public override char QuoteChar => !_attributeValue && _attrIndex >= 0 ? _attributes[_attrIndex].Quote : '"';
    public override int Depth =>
        _attributeValue ? _depth + 2
        : _attrIndex >= 0 ? _depth + 1
        : _depth;

    public override int ReadValueChunk(char[] buffer, int index, int count)
    {
        ThrowIfFailed();
        if (!HasValue) ThrowHelper.ThrowInvalidOperationException("The current node has no value to read in chunks.");
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, buffer.Length - index);
        if (_readState != CoreXmlReadState.Interactive) return 0;

        string value = CurrentRawValue;
        int read = Math.Min(count, value.Length - _valueOffset);
        if (read > 0 && char.IsHighSurrogate(value[_valueOffset + read - 1]))
        {
            read--;
            if (read == 0)
            {
                var error = new ParserFailure(ParserErrorCode.ValueChunkCapacity,
                    "Not enough space for a surrogate pair.", Location);
                FaultReader(error);
                if (_normalizeParserFailures) _failure!.Throw();
                throw error;
            }
        }
        if (read > 0) value.AsSpan(_valueOffset, read).CopyTo(buffer.AsSpan(index, read));
        _valueOffset += read;
        return read;
    }

    // ---- Core navigation ----
    public override bool Read()
    {
        if (RequiresFallback || _readState is CoreXmlReadState.Error or CoreXmlReadState.Closed or CoreXmlReadState.EndOfFile)
            return false;

        try
        {
            ResetAttributeCursor();
            if (_pendingPop)
            {
                if (_elementStack.Count > 0) _elementStack.Pop();
                _namespaces.PopScope();
                _pendingPop = false;
            }

            if (_pos >= _length)
            {
                if (_elementStack.Count > 0)
                    ThrowHelper.ThrowParserFailure(ParserErrorCode.MalformedDocument, "Unexpected end of input.", Location);
                if (!_rootElementSeen)
                    RequireFallback("Document requires one complete root element.");
                ResetNode(CoreXmlNodeType.None);
                _readState = CoreXmlReadState.EndOfFile;
                return false;
            }

            _nodeStartPos = _pos;
            byte c = _bytes[_pos];
            if (c == (byte)'<')
                ReadMarkup();
            else
                ReadTextNode();

            _readState = CoreXmlReadState.Interactive;
            return true;
        }
        catch (Exception error)
        {
            FaultReader(error);
            if (_normalizeParserFailures && error is ParserFailure) _failure!.Throw();
            throw;
        }
    }

    public override Task<bool> ReadAsync() => Task.FromResult(Read());
    public override ValueTask<bool> ReadAsync(CancellationToken cancellationToken) =>
        cancellationToken.IsCancellationRequested ? ValueTask.FromCanceled<bool>(cancellationToken) : new ValueTask<bool>(Read());

    public override bool MoveToFirstAttribute()
    {
        if (_attributes.Count == 0) return false;
        _attrIndex = 0;
        _attributeValue = false;
        _chunkedRemainder = null;
        _valueOffset = 0;
        return true;
    }

    public override bool MoveToNextAttribute()
    {
        int next = _attrIndex + 1;
        if (next >= _attributes.Count) return false;
        _attrIndex = next;
        _attributeValue = false;
        _chunkedRemainder = null;
        _valueOffset = 0;
        return true;
    }

    public override bool MoveToElement()
    {
        if (_attrIndex < 0 && !_attributeValue) return false;
        ResetAttributeCursor();
        return true;
    }

    public override bool MoveToAttribute(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        for (int i = 0; i < _attributes.Count; i++)
        {
            if (string.Equals(_attributes[i].Name, name, StringComparison.Ordinal))
            {
                _attrIndex = i;
                _attributeValue = false;
                _chunkedRemainder = null;
                _valueOffset = 0;
                return true;
            }
        }
        return false;
    }

    public override bool MoveToAttribute(string name, string? ns)
    {
        ArgumentNullException.ThrowIfNull(name);
        string targetNs = ns ?? string.Empty;
        for (int i = 0; i < _attributes.Count; i++)
        {
            var a = _attributes[i];
            if (string.Equals(a.LocalName, name, StringComparison.Ordinal) && string.Equals(a.NamespaceUri, targetNs, StringComparison.Ordinal))
            {
                _attrIndex = i;
                _attributeValue = false;
                _chunkedRemainder = null;
                _valueOffset = 0;
                return true;
            }
        }
        return false;
    }

    public override void MoveToAttribute(int i)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(i);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(i, _attributes.Count);
        _attrIndex = i;
        _attributeValue = false;
        _chunkedRemainder = null;
        _valueOffset = 0;
    }

    public override bool ReadAttributeValue()
    {
        if (_attrIndex < 0 || _attributeValue) return false;
        _attributeValue = true;
        _chunkedRemainder = null;
        _valueOffset = 0;
        return true;
    }

    public override string? GetAttribute(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (_nodeType != CoreXmlNodeType.Element && _nodeType != CoreXmlNodeType.XmlDeclaration) return null;
        for (int i = 0; i < _attributes.Count; i++)
            if (string.Equals(_attributes[i].Name, name, StringComparison.Ordinal)) return GetAttributeValueAt(i);
        return null;
    }

    public override string? GetAttribute(string name, string? namespaceURI)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (_nodeType != CoreXmlNodeType.Element && _nodeType != CoreXmlNodeType.XmlDeclaration) return null;
        string targetNs = namespaceURI ?? string.Empty;
        for (int i = 0; i < _attributes.Count; i++)
        {
            var a = _attributes[i];
            if (string.Equals(a.LocalName, name, StringComparison.Ordinal) && string.Equals(a.NamespaceUri, targetNs, StringComparison.Ordinal))
                return GetAttributeValueAt(i);
        }
        return null;
    }

    public override string GetAttribute(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, _attributes.Count);
        return GetAttributeValueAt(index);
    }

    public override string? LookupNamespace(string prefix)
    {
        ArgumentNullException.ThrowIfNull(prefix);
        if (string.Equals(prefix, "xml", StringComparison.Ordinal)) return XmlNamespaceUri;
        if (string.Equals(prefix, "xmlns", StringComparison.Ordinal)) return XmlNsUri;
        return _namespaces.LookupNamespace(prefix);
    }

    internal override string? LookupNamespace(ReadOnlySpan<char> prefix)
    {
        if (prefix is "xml") return XmlNamespaceUri;
        if (prefix is "xmlns") return XmlNsUri;
        return _namespaces.LookupNamespace(prefix);
    }

    public override string? LookupPrefix(string namespaceName) =>
        _namespaces.LookupPrefix(namespaceName);

    public override IDictionary<string, string> GetNamespacesInScope(CoreXmlNamespaceScope scope) =>
        _namespaces.GetNamespacesInScope(scope);

    public override void Close()
    {
        ResetNode(CoreXmlNodeType.None);
        _elementStack.Clear();
        ClearScratchCollections();
        _pendingPop = false;
        _namespaces = new ReaderNamespaceContext(_nameTable);
        _readState = CoreXmlReadState.Closed;
    }

    private void ClearScratchCollections()
    {
        _rawAttrs?.Clear();
        _declarations?.Clear();
        _lexicalNames?.Clear();
        _expandedAttrs?.Clear();
    }

    // ---- Core parsing ----
    private void ReadMarkup()
    {
        if (_pos + 1 >= _length)
            ThrowHelper.ThrowParserFailure(ParserErrorCode.MalformedDocument, "Truncated markup.", Location);
        byte c2 = _bytes[_pos + 1];
        if (c2 == (byte)'/') ParseEndElement();
        else if (c2 == (byte)'?') ReadProcessingInstructionOrDeclaration();
        else if (c2 == (byte)'!') ReadCommentOrCdataOrDtd();
        else ParseStartElement();
    }

    private void ParseStartElement()
    {
        if (_elementStack.Count == 0 && _rootElementSeen)
            RequireFallback("Multiple document elements.");
        if (_elementStack.Count >= _maxDepth)
            ThrowHelper.ThrowParserFailure(ParserErrorCode.ElementNestingLimit, "XML element nesting limit exceeded.", Location);

        int pos = _pos + 1;
        int nameStart = pos;
        while (pos < _length && IsNameByte(_bytes[pos])) pos++;
        ReadOnlySpan<byte> nameSpan = _bytes.AsSpan(nameStart, pos - nameStart);
        _pos = pos;
        if (nameSpan.Length > _maxNameLength)
            ThrowHelper.ThrowParserFailure(ParserErrorCode.NameLengthLimit, "XML name length quota exceeded.", Location);
        if (!XmlNameCharacters.TryValidateUtf8QName(nameSpan, _fourthEdition, out int nameColon))
            RequireFallback("Invalid XML name.");
        string fullName = _nameTable.AddUtf8(nameSpan);
        bool hasColon = nameColon >= 0;
        int elLocalUtf8Start = hasColon ? nameStart + nameColon + 1 : nameStart;
        int elLocalUtf8Len = nameSpan.Length - (hasColon ? nameColon + 1 : 0);
        if (_elementStack.Count == 0) _rootElementSeen = true;

        SkipWhitespace();
        if (_pos >= _length)
            ThrowHelper.ThrowParserFailure(ParserErrorCode.TruncatedToken, "Truncated start tag.", Location);

        byte nextByte = _bytes[_pos];
        if (nextByte == (byte)'>' || nextByte == (byte)'/')
        {
            bool emptyTag = nextByte == (byte)'/';
            if (emptyTag)
            {
                _pos++;
                if (_pos >= _length || _bytes[_pos] != (byte)'>')
                    ThrowHelper.ThrowParserFailure(ParserErrorCode.MalformedDocument, "Expected '>'.", Location);
                _pos++;
            }
            else
            {
                _pos++;
            }

            _namespaces.PushScope();
            string elLocal, elPrefix, elUri;
            if (!hasColon)
            {
                elLocal = fullName;
                elPrefix = string.Empty;
                elUri = _namespaces.LookupNamespace(string.Empty) ?? string.Empty;
            }
            else
            {
                (elLocal, elPrefix, elUri) = ResolveElementName(fullName);
            }

            _depth = _elementStack.Count;
            _name = fullName;
            _localName = elLocal;
            _prefix = elPrefix;
            _namespaceUri = elUri;
            _localNameUtf8Start = elLocalUtf8Start;
            _localNameUtf8Length = elLocalUtf8Len;
            _isEmptyElement = emptyTag;
            _value = null;
            _nodeType = CoreXmlNodeType.Element;
            ResetAttributeCursor();
            _attributes.Clear();

            string emptyLang = _elementStack.Count == 0 ? string.Empty : _elementStack.Peek().XmlLang;
            CoreXmlSpace emptySpace = _elementStack.Count == 0 ? CoreXmlSpace.None : _elementStack.Peek().XmlSpace;
            _elementStack.Push(new ElementFrame(_name, _localName, _prefix, _namespaceUri, _depth, emptyLang, emptySpace));
            _pendingPop = emptyTag;
            return;
        }

        var rawAttrs = _rawAttrs ??= [with(4)];
        rawAttrs.Clear();
        _declarations?.Clear();
        bool usingLexicalSet = false;
        ulong lexicalBloom = 0;
        bool selfClosing = false;
        bool firstAttr = true;
        int prefixedNonXmlnsCount = 0;
        int ordinaryAttrCount = 0;

        while (true)
        {
            if (!firstAttr)
            {
                int beforeWs = _pos;
                SkipWhitespace();
                if (_pos >= _length)
                    ThrowHelper.ThrowParserFailure(ParserErrorCode.TruncatedToken, "Truncated start tag.", Location);
                byte b = _bytes[_pos];
                if (b == (byte)'/')
                {
                    selfClosing = true;
                    _pos++;
                    if (_pos >= _length || _bytes[_pos] != (byte)'>')
                        ThrowHelper.ThrowParserFailure(ParserErrorCode.MalformedDocument, "Expected '>'.", Location);
                    _pos++;
                    break;
                }
                if (b == (byte)'>')
                {
                    _pos++;
                    break;
                }
                if (_pos == beforeWs)
                    RequireFallback("Whitespace required between attributes.");
            }
            firstAttr = false;

            int anStart = _pos;
            ReadOnlySpan<byte> attrNameSpan;
            int attrColonIndex;
            int asciiLen = Utf8XmlLexical.ScanAsciiQName(_bytes.AsSpan(anStart, _length - anStart), out int asciiColon);
            if (asciiLen > 0)
            {
                _pos = anStart + asciiLen;
                attrNameSpan = _bytes.AsSpan(anStart, asciiLen);
                attrColonIndex = asciiColon;
            }
            else
            {
                while (_pos < _length && IsNameByte(_bytes[_pos])) _pos++;
                attrNameSpan = _bytes.AsSpan(anStart, _pos - anStart);
                if (attrNameSpan.Length > _maxNameLength)
                    ThrowHelper.ThrowParserFailure(ParserErrorCode.NameLengthLimit, "XML name length quota exceeded.", Location);
                ValidateAttributeNameFallback(attrNameSpan, out attrColonIndex);
            }
            if (attrNameSpan.Length > _maxNameLength)
                ThrowHelper.ThrowParserFailure(ParserErrorCode.NameLengthLimit, "XML name length quota exceeded.", Location);
            bool attrHasColon = attrColonIndex >= 0;
            int attrLocalUtf8Start = attrHasColon ? anStart + attrColonIndex + 1 : anStart;
            int attrLocalUtf8Len = attrNameSpan.Length - (attrHasColon ? attrColonIndex + 1 : 0);
            string attrFullName = _nameTable.AddUtf8(attrNameSpan);

            ulong attrMask = Utf8XmlLexical.ComputeAttributeBloomMask(attrNameSpan);
            if (usingLexicalSet)
            {
                if (!_lexicalNames!.Add(attrFullName))
                    ThrowHelper.ThrowParserFailure(ParserErrorCode.MalformedDocument, "Duplicate attribute name.", Location);
            }
            else if (rawAttrs.Count >= 24)
            {
                var set = _lexicalNames ??= [with(StringComparer.Ordinal)];
                set.Clear();
                for (int k = 0; k < rawAttrs.Count; k++) set.Add(rawAttrs[k].FullName);
                usingLexicalSet = true;
                if (!set.Add(attrFullName))
                    ThrowHelper.ThrowParserFailure(ParserErrorCode.MalformedDocument, "Duplicate attribute name.", Location);
            }
            else if ((lexicalBloom & attrMask) == attrMask)
            {
                for (int k = 0; k < rawAttrs.Count; k++)
                {
                    if (string.Equals(rawAttrs[k].FullName, attrFullName, StringComparison.Ordinal))
                        ThrowHelper.ThrowParserFailure(ParserErrorCode.MalformedDocument, "Duplicate attribute name.", Location);
                }
            }
            lexicalBloom |= attrMask;

            SkipWhitespace();
            if (_pos >= _length || _bytes[_pos] != (byte)'=')
                ThrowHelper.ThrowParserFailure(ParserErrorCode.MalformedDocument, "Malformed attribute.", Location);
            _pos++;
            SkipWhitespace();
            if (_pos >= _length)
                ThrowHelper.ThrowParserFailure(ParserErrorCode.TruncatedToken, "Truncated attribute value.", Location);

            byte quote = _bytes[_pos];
            if (quote != (byte)'"' && quote != (byte)'\'')
                ThrowHelper.ThrowParserFailure(ParserErrorCode.MalformedDocument, "Attribute value must be quoted.", Location);
            _pos++;
            int valStart = _pos;
            bool hasReferences = ScanValue(quote, inAttribute: true);
            if (_pos >= _length)
                ThrowHelper.ThrowParserFailure(ParserErrorCode.TruncatedToken, "Unterminated attribute value.", Location);

            int valLen = _pos - valStart;
            ReadOnlySpan<byte> valSpan = _bytes.AsSpan(valStart, valLen);
            _pos++; // past closing quote

            int firstNonFast = valSpan.IndexOfAnyExceptInRange((byte)0x20, (byte)0x7F);
            bool isAscii;
            bool needsUnescape;
            if (firstNonFast < 0)
            {
                isAscii = true;
                needsUnescape = hasReferences;
            }
            else
            {
                ReadOnlySpan<byte> tail = valSpan[firstNonFast..];
                if (!XmlByteScan.HasNoForbiddenXmlBytes(tail))
                    RequireFallback("Invalid XML character in attribute value.");
                isAscii = false;
                needsUnescape = hasReferences || tail.ContainsAny((byte)'\r', (byte)'\n', (byte)'\t');
            }

            if (string.Equals(attrFullName, "xmlns", StringComparison.Ordinal) || attrFullName.StartsWith("xmlns:", StringComparison.Ordinal))
            {
                string value = MaterializeRawValue(valStart, valLen, needsUnescape, isAscii);
                string nsName = string.Equals(attrFullName, "xmlns", StringComparison.Ordinal) ? string.Empty : attrFullName["xmlns:".Length..];
                if (string.Equals(nsName, "xml", StringComparison.Ordinal) && !string.Equals(value, XmlNamespaceUri, StringComparison.Ordinal))
                    RequireFallback("Invalid namespace declaration: the 'xml' prefix is reserved for the XML namespace.");
                if (string.Equals(nsName, "xmlns", StringComparison.Ordinal))
                    RequireFallback("Invalid namespace declaration: the 'xmlns' prefix is reserved and cannot be declared.");
                if (!string.Equals(nsName, "xml", StringComparison.Ordinal) && string.Equals(value, XmlNamespaceUri, StringComparison.Ordinal))
                    RequireFallback("Invalid namespace declaration: the XML namespace is reserved for the 'xml' prefix.");
                if (!string.Equals(nsName, "xmlns", StringComparison.Ordinal) && string.Equals(value, XmlNsUri, StringComparison.Ordinal))
                    RequireFallback("Invalid namespace declaration: the xmlns namespace is reserved for the 'xmlns' prefix.");
                if (nsName.Length > 0 && value.Length == 0)
                    RequireFallback("Invalid namespace declaration: prefix unbinding is not allowed in XML 1.0.");
                var decls = _declarations ??= [with(2)];
                if (_namespaces.ExplicitDeclarationCount + decls.Count >= _maxNamespaceDeclarations)
                    ThrowHelper.ThrowParserFailure(ParserErrorCode.NamespaceDeclarationLimit, "XML namespace declaration quota exceeded.", Location);
                decls.Add((nsName, value));
                rawAttrs.Add(new RawAttribute(attrFullName, valStart, valLen, value, needsUnescape, isAscii, IsXmlns: true, (char)quote, anStart, attrLocalUtf8Start, attrLocalUtf8Len));
            }
            else
            {
                if (++ordinaryAttrCount > _maxAttributes)
                    ThrowHelper.ThrowParserFailure(ParserErrorCode.AttributeCountLimit, "Attribute quota exceeded.", Location);
                if (attrHasColon) prefixedNonXmlnsCount++;
                rawAttrs.Add(new RawAttribute(attrFullName, valStart, valLen, valLen == 0 ? string.Empty : null, needsUnescape, isAscii, IsXmlns: false, (char)quote, anStart, attrLocalUtf8Start, attrLocalUtf8Len));
            }
        }

        _namespaces.PushScope();
        if (_declarations is { Count: > 0 })
        {
            for (int i = 0; i < _declarations.Count; i++)
                _namespaces.AddNamespace(_declarations[i].Name, _nameTable.Add(_declarations[i].Uri));
        }

        string local, prefix, uri;
        if (!hasColon)
        {
            local = fullName;
            prefix = string.Empty;
            uri = _namespaces.LookupNamespace(string.Empty) ?? string.Empty;
        }
        else
        {
            (local, prefix, uri) = ResolveElementName(fullName);
        }

        _depth = _elementStack.Count;
        _name = fullName;
        _localName = local;
        _prefix = prefix;
        _namespaceUri = uri;
        _localNameUtf8Start = elLocalUtf8Start;
        _localNameUtf8Length = elLocalUtf8Len;
        _isEmptyElement = selfClosing;
        _value = null;
        _nodeType = CoreXmlNodeType.Element;
        ResetAttributeCursor();
        _attributes.Clear();

        string lang = _elementStack.Count == 0 ? string.Empty : _elementStack.Peek().XmlLang;
        CoreXmlSpace space = _elementStack.Count == 0 ? CoreXmlSpace.None : _elementStack.Peek().XmlSpace;

        bool checkExpanded = prefixedNonXmlnsCount >= 2;
        bool usingExpandedSet = checkExpanded && rawAttrs.Count > 8;
        HashSet<(string Local, string Uri)>? expandedAttrs = null;
        if (usingExpandedSet)
        {
            expandedAttrs = _expandedAttrs ??= [];
            expandedAttrs.Clear();
        }

        for (int idx = 0; idx < rawAttrs.Count; idx++)
        {
            var raw = rawAttrs[idx];
            string afn = raw.FullName;
            string? av = raw.MaterializedValue;
            if (raw.IsXmlns)
            {
                bool isDefaultXmlns = string.Equals(afn, "xmlns", StringComparison.Ordinal);
                string attrLocal = isDefaultXmlns ? _nameTable.Add("xmlns") : _nameTable.Add(afn.AsSpan("xmlns:".Length));
                string attrPrefix = isDefaultXmlns ? string.Empty : _nameTable.Add("xmlns");
                string attrNs = _nameTable.Add(XmlNsUri);
                if (checkExpanded) CheckDuplicateExpandedAttribute(attrLocal, attrNs, usingExpandedSet, expandedAttrs);
                _attributes.Add(new AttributeInfo(afn, attrLocal, attrPrefix, attrNs, raw.ValueStart, raw.ValueLength, av, raw.NeedsUnescape, raw.IsAscii, raw.Quote, raw.StartPos, raw.LocalNameStart, raw.LocalNameLength));
                continue;
            }

            int colon = afn.IndexOf(':', StringComparison.Ordinal);
            if (colon < 0)
            {
                if (checkExpanded) CheckDuplicateExpandedAttribute(afn, string.Empty, usingExpandedSet, expandedAttrs);
                _attributes.Add(new AttributeInfo(afn, afn, string.Empty, string.Empty, raw.ValueStart, raw.ValueLength, av, raw.NeedsUnescape, raw.IsAscii, raw.Quote, raw.StartPos, raw.LocalNameStart, raw.LocalNameLength));
                continue;
            }

            ReadOnlySpan<char> al = afn.AsSpan(colon + 1);
            ReadOnlySpan<char> ap = afn.AsSpan(0, colon);
            string au;
            if (ap is "xmlns") au = XmlNsUri;
            else if (ap is "xml")
            {
                au = XmlNamespaceUri;
                if (al is "lang")
                {
                    av ??= MaterializeRawValue(raw.ValueStart, raw.ValueLength, raw.NeedsUnescape, raw.IsAscii);
                    lang = av;
                }
                else if (al is "space")
                {
                    av ??= MaterializeRawValue(raw.ValueStart, raw.ValueLength, raw.NeedsUnescape, raw.IsAscii);
                    if (string.Equals(av, "default", StringComparison.Ordinal)) space = CoreXmlSpace.Default;
                    else RequireFallback("xml:space requires Utf16ConformanceXmlReader handling.");
                }
            }
            else if (_namespaces.LookupNamespace(ap) is { Length: > 0 } resolvedUri) au = resolvedUri;
            else { ThrowHelper.ThrowUndeclaredNamespacePrefix(ap.ToString(), Location); au = string.Empty; }

            string atomLocal = _nameTable.Add(al);
            string atomPrefix = _nameTable.Add(ap);
            string atomNs = _nameTable.Add(au);
            if (checkExpanded) CheckDuplicateExpandedAttribute(atomLocal, atomNs, usingExpandedSet, expandedAttrs);
            _attributes.Add(new AttributeInfo(afn, atomLocal, atomPrefix, atomNs, raw.ValueStart, raw.ValueLength, av, raw.NeedsUnescape, raw.IsAscii, raw.Quote, raw.StartPos, raw.LocalNameStart, raw.LocalNameLength));
        }

        _elementStack.Push(new ElementFrame(_name, _localName, _prefix, _namespaceUri, _depth, lang, space));
        _pendingPop = selfClosing;
    }

    private void ValidateAttributeNameFallback(ReadOnlySpan<byte> attrNameSpan, out int colonIndex)
    {
        if (!XmlNameCharacters.TryValidateUtf8QName(attrNameSpan, _fourthEdition, out colonIndex))
        {
            int firstColon = attrNameSpan.IndexOf((byte)':');
            bool multipleColons = firstColon > 0 && firstColon + 1 < attrNameSpan.Length &&
                attrNameSpan[(firstColon + 1)..].IndexOf((byte)':') > 0;
            RequireFallback(multipleColons ? "Expected '='." : "Invalid XML name character.");
            colonIndex = -1;
            return;
        }
    }

    private void CheckDuplicateExpandedAttribute(string atomLocal, string atomNs, bool usingExpandedSet, HashSet<(string Local, string Uri)>? expandedAttrs)
    {
        if (usingExpandedSet)
        {
            if (!expandedAttrs!.Add((atomLocal, atomNs)))
                ThrowHelper.ThrowParserFailure(ParserErrorCode.MalformedDocument, "Duplicate expanded attribute name.", Location);
            return;
        }
        for (int k = 0; k < _attributes.Count; k++)
        {
            var existing = _attributes[k];
            if (string.Equals(existing.LocalName, atomLocal, StringComparison.Ordinal) &&
                string.Equals(existing.NamespaceUri, atomNs, StringComparison.Ordinal))
                ThrowHelper.ThrowParserFailure(ParserErrorCode.MalformedDocument, "Duplicate expanded attribute name.", Location);
        }
    }

    private void ParseEndElement()
    {
        int pos = _pos + 2;
        int nameStart = pos;
        while (pos < _length && IsNameByte(_bytes[pos])) pos++;
        ReadOnlySpan<byte> nameSpan = _bytes.AsSpan(nameStart, pos - nameStart);
        _pos = pos;
        if (nameSpan.Length > _maxNameLength)
            ThrowHelper.ThrowParserFailure(ParserErrorCode.NameLengthLimit, "XML name length quota exceeded.", Location);

        if (_elementStack.Count > 0 && FastXmlReader.IsName(nameSpan, _elementStack.Peek().FullName))
        {
            SkipWhitespace();
            if (_pos >= _length || _bytes[_pos] != (byte)'>')
                ThrowHelper.ThrowParserFailure(ParserErrorCode.MalformedDocument, "Malformed end tag.", Location);
            _pos++;

            var frame = _elementStack.Peek();
            _depth = frame.Depth;
            _nodeType = CoreXmlNodeType.EndElement;
            _name = frame.FullName;
            _localName = frame.LocalName;
            _prefix = frame.Prefix;
            _namespaceUri = frame.NamespaceUri;
            _value = null;
            _isEmptyElement = false;
            _attributes.Clear();
            ResetAttributeCursor();
            _pendingPop = true;
            return;
        }

        if (!XmlNameCharacters.TryValidateUtf8QName(nameSpan, _fourthEdition, out _))
            RequireFallback("Invalid XML name.");
        SkipWhitespace();
        if (_pos >= _length || _bytes[_pos] != (byte)'>')
            ThrowHelper.ThrowParserFailure(ParserErrorCode.MalformedDocument, "Malformed end tag.", Location);
        _pos++;

        if (_elementStack.Count == 0)
            RequireFallback("Unexpected end element.");

        RequireFallback("End element does not match its start element.");
    }

    private void ReadProcessingInstructionOrDeclaration()
    {
        int tagStart = _pos;
        int pos = _pos + 2;
        int relGt = _bytes.AsSpan(pos, _length - pos).IndexOf("?>"u8);
        if (relGt < 0)
            ThrowHelper.ThrowParserFailure(ParserErrorCode.TruncatedToken, "Unterminated processing instruction.", Location);
        int gt = pos + relGt;
        string content = Encoding.UTF8.GetString(_bytes.AsSpan(pos, gt - pos));
        _pos = gt + 2;
        int ws = FirstWhitespace(content);
        string target = ws >= 0 ? content[..ws] : content;
        if (Encoding.UTF8.GetByteCount(target) > _maxNameLength)
            ThrowHelper.ThrowParserFailure(ParserErrorCode.NameLengthLimit, "XML name length quota exceeded.", Location);
        if (target.Length == 0 || target.Contains(':', StringComparison.Ordinal) || !XmlNameCharacters.IsNCName(target, _fourthEdition))
            RequireFallback("Invalid processing instruction target.");

        if (string.Equals(target, "xml", StringComparison.Ordinal) && tagStart == _startPos)
        {
            _nodeType = CoreXmlNodeType.XmlDeclaration;
            _name = _nameTable.Add("xml");
            _localName = _name;
            _prefix = string.Empty;
            _namespaceUri = string.Empty;
            _value = DeclarationValue(content);
        }
        else if (target.Equals("xml", StringComparison.OrdinalIgnoreCase))
        {
            RequireFallback("Processing-instruction target cannot be 'xml'.");
        }
        else
        {
            if (_rejectProcessingInstructions)
                ThrowHelper.ThrowParserFailure(ParserErrorCode.MalformedDocument, "Processing instructions are prohibited by XmlSerializerOptions.RejectProcessingInstructions.", Location);
            int dataStart = ws + 1;
            while (dataStart < content.Length && IsDeclWs(content[dataStart])) dataStart++;
            string data = ws < 0 ? string.Empty : content[dataStart..];
            if (!HasOnlyValidXmlChars(data))
                RequireFallback("Invalid XML character in processing instruction.");
            _nodeType = CoreXmlNodeType.ProcessingInstruction;
            _name = _nameTable.Add(target);
            _localName = _name;
            _prefix = string.Empty;
            _namespaceUri = string.Empty;
            _value = NormalizeLineEndings(data);
        }

        _attributes.Clear();
        if (_nodeType == CoreXmlNodeType.XmlDeclaration) ParseDeclarationAttributes(content);
        _depth = _elementStack.Count;
        _isEmptyElement = false;
        ResetAttributeCursor();
    }

    private void ReadCommentOrCdataOrDtd()
    {
        if (_pos + 2 >= _length)
            ThrowHelper.ThrowParserFailure(ParserErrorCode.TruncatedToken, "Truncated markup.", Location);
        byte c3 = _bytes[_pos + 2];
        if (c3 == (byte)'-')
        {
            if (_pos + 3 >= _length || _bytes[_pos + 3] != (byte)'-')
                RequireFallback("Malformed comment.");
            int relGt = _bytes.AsSpan(_pos + 4, _length - (_pos + 4)).IndexOf("-->"u8);
            if (relGt < 0)
                ThrowHelper.ThrowParserFailure(ParserErrorCode.TruncatedToken, "Unterminated comment.", Location);
            int gt = _pos + 4 + relGt;
            string content = Encoding.UTF8.GetString(_bytes.AsSpan(_pos + 4, gt - (_pos + 4)));
            _pos = gt + 3;
            if (!HasOnlyValidXmlChars(content))
                RequireFallback("Invalid XML character in comment.");
            if (content.Contains("--", StringComparison.Ordinal))
                RequireFallback("Comment content cannot contain '--'.");
            if (content.Length > 0 && content[^1] == '-')
                RequireFallback("Comment content cannot end with a dash.");
            _nodeType = CoreXmlNodeType.Comment;
            _name = string.Empty;
            _localName = string.Empty;
            _prefix = string.Empty;
            _namespaceUri = string.Empty;
            _value = NormalizeLineEndings(content);
        }
        else if (c3 == (byte)'[')
        {
            if (_elementStack.Count == 0)
                RequireFallback("CDATA requires an open document element.");
            if (_pos + 9 > _length || !_bytes.AsSpan(_pos + 2, 7).SequenceEqual("[CDATA["u8))
                RequireFallback("Not a CDATA section.");
            int start = _pos + 9;
            int relEnd = _bytes.AsSpan(start, _length - start).IndexOf("]]>"u8);
            if (relEnd < 0)
                ThrowHelper.ThrowParserFailure(ParserErrorCode.TruncatedToken, "Unterminated CDATA.", Location);
            int end = start + relEnd;
            string content = Encoding.UTF8.GetString(_bytes.AsSpan(start, end - start));
            _pos = end + 3;
            if (!HasOnlyValidXmlChars(content))
                RequireFallback("Invalid XML character in CDATA.");
            _nodeType = CoreXmlNodeType.CDATA;
            _name = string.Empty;
            _localName = string.Empty;
            _prefix = string.Empty;
            _namespaceUri = string.Empty;
            _value = NormalizeLineEndings(content);
        }
        else if (c3 == (byte)'D' && _pos + 9 <= _length && _bytes.AsSpan(_pos + 2, 7).SequenceEqual("DOCTYPE"u8))
        {
            if (_normalizeParserFailures)
            {
                if (_rootElementSeen || _elementStack.Count != 0)
                    ThrowHelper.ThrowParserFailure(ParserErrorCode.MalformedDocument, "DOCTYPE must occur once before the root.", Location);
                if (!_settings.AllowDtd)
                    ThrowHelper.ThrowParserFailure(ParserErrorCode.DtdProhibited, "DTD processing is prohibited.", Location);
            }
            RequireFallback("DTD is not supported by the byte reader");
            return;
        }
        else
        {
            RequireFallback("Unsupported markup construct");
            return;
        }

        _depth = _elementStack.Count;
        _isEmptyElement = false;
        _attributes.Clear();
        ResetAttributeCursor();
    }

    private void ReadTextNode()
    {
        int start = _pos;
        bool hasReferences = ScanValue((byte)'<', inAttribute: false);
        ReadOnlySpan<byte> rawSpan = _bytes.AsSpan(start, _pos - start);
        string value;
        if (!hasReferences)
        {
            int firstSpecial = rawSpan.IndexOfAnyExcept(Utf8XmlPrimitives.SafeElementNoCdataAscii);
            if (firstSpecial < 0)
            {
                value = rawSpan.IsEmpty ? string.Empty : Encoding.Latin1.GetString(rawSpan);
            }
            else
            {
                ReadOnlySpan<byte> tail = rawSpan[firstSpecial..];
                if (tail.IndexOf("]]>"u8) >= 0)
                    RequireFallback("']]>' is forbidden in character data.");
                if (!XmlByteScan.HasNoForbiddenXmlBytes(tail))
                    RequireFallback("Invalid XML character in text.");
                value = tail.Contains((byte)'\r')
                    ? DecodeAndUnescapeUtf8(rawSpan, isAttribute: false)
                    : Utf8XmlPrimitives.DecodeValidatedUtf8(rawSpan, firstSpecial);
            }
        }
        else
        {
            if (rawSpan.IndexOf("]]>"u8) >= 0)
                RequireFallback("']]>' is forbidden in character data.");
            if (!XmlByteScan.HasNoForbiddenXmlBytes(rawSpan))
                RequireFallback("Invalid XML character in text.");
            value = DecodeAndUnescapeUtf8(rawSpan, isAttribute: false);
        }
        if (_elementStack.Count == 0 && !IsAllWhitespace(value))
            RequireFallback("Only whitespace is allowed outside the document element.");
        _depth = _elementStack.Count;
        _nodeType = ClassifyText(value);
        _name = string.Empty;
        _localName = string.Empty;
        _prefix = string.Empty;
        _namespaceUri = string.Empty;
        _value = value;
        _isEmptyElement = false;
        _attributes.Clear();
        ResetAttributeCursor();
    }

    // ---- Helpers ----
    private static bool IsNameByte(byte b) => XmlNameCharacters.IsPotentialUtf8NameByte(b);

    private static int FirstWhitespace(string s) => XmlCharacterScan.IndexOfSpace(s.AsSpan());

    private static string DeclarationValue(string content)
    {
        int i = content.StartsWith("xml", StringComparison.Ordinal) ? 3 : 0;
        while (i < content.Length && Utf8XmlPrimitives.IsXmlSpace(content[i])) i++;
        return Utf8XmlPrimitives.NormalizeLineEndings(content[i..].TrimEnd(' ', '\t', '\r', '\n'));
    }

    // ASCII delimiters cannot occur inside a multibyte UTF-8 scalar. Search only the logical
    // input and leave the cursor at each reference so diagnostics keep their original order.
    private bool ScanValue(byte terminator, bool inAttribute)
    {
        bool hasReferences = false;
        int plainLength = 0;
        int scanAfter = 4;
        while (_pos < _length)
        {
            byte marker = _bytes[_pos];
            if (marker == terminator) break;
            if (marker == (byte)'&')
            {
                hasReferences = true;
                _pos = ReadCharReference(_pos, inAttribute);
                plainLength = 0;
                continue;
            }
            if (marker == (byte)'<') RequireFallback("'<' is not permitted in an attribute value.");

            // Avoid starting a new span search between closely spaced references.
            _pos++;
            if (++plainLength != scanAfter || _length - _pos < 16) continue;
            ReadOnlySpan<byte> remaining = _bytes.AsSpan(_pos, _length - _pos);
            int index = inAttribute
                ? remaining.IndexOfAny(terminator, (byte)'&', (byte)'<')
                : remaining.IndexOfAny(terminator, (byte)'&');
            // A short gap makes another immediate vector search unlikely to pay off.
            scanAfter = (uint)index < 4 ? 12 : 4;
            _pos = index < 0 ? _length : _pos + index;
        }
        return hasReferences;
    }

    private string DecodeAndUnescapeUtf8(ReadOnlySpan<byte> utf8, bool isAttribute)
    {
        if (!Utf8XmlPrimitives.TryDecodeAndUnescapeUtf8(utf8, isAttribute, out string value))
            RequireFallback("Invalid character reference.");
        return value;
    }

    private static string NormalizeLineEndings(string s) => Utf8XmlPrimitives.NormalizeLineEndings(s);

    private int ReadCharReference(int pos, bool inAttribute)
    {
        if (!inAttribute && _elementStack.Count == 0)
            RequireFallback("References are not allowed outside the document element.");
        int j = pos + 1;
        if (j < _length && _bytes[j] == (byte)'#')
        {
            j++;
            bool hex = false;
            if (j < _length && _bytes[j] == (byte)'x') { hex = true; j++; }
            int start = j;
            while (j < _length && (hex ? char.IsAsciiHexDigit((char)_bytes[j]) : char.IsAsciiDigit((char)_bytes[j])))
                j++;
            if (j == start)
                ThrowHelper.ThrowParserFailure(ParserErrorCode.MalformedSubset, "Character reference requires digits.", Location);
            if (j >= _length || _bytes[j] != (byte)';')
                ThrowHelper.ThrowParserFailure(ParserErrorCode.MalformedSubset, "Malformed numeric character reference.", Location);
            ReadOnlySpan<byte> digits = _bytes.AsSpan(start, j - start).TrimStart((byte)'0');
            uint val = 0;
            if (!digits.IsEmpty && (!Utf8Parser.TryParse(digits, out val, out int consumed, hex ? 'X' : 'D') || consumed != digits.Length || val > 0x10FFFFu))
                ThrowHelper.ThrowParserFailure(ParserErrorCode.MalformedSubset, "Character reference exceeds the Unicode range.", Location);
            if (!IsXmlChar((int)val))
                ThrowHelper.ThrowParserFailure(ParserErrorCode.MalformedDocument, "Invalid character reference.", Location);
            return j + 1;
        }

        // Check the five complete XML spellings, including their semicolons.
        // Leave truncated and unknown references to the diagnostic path below.
        ReadOnlySpan<byte> suffix = _bytes.AsSpan(j, _length - j);
        if (suffix.StartsWith("amp;"u8)) return j + 4;
        if (suffix.StartsWith("lt;"u8) || suffix.StartsWith("gt;"u8)) return j + 3;
        if (suffix.StartsWith("quot;"u8) || suffix.StartsWith("apos;"u8)) return j + 5;

        int nameStart = pos + 1;
        while (j < _length && IsNameByte(_bytes[j])) j++;
        if (j >= _length || _bytes[j] != (byte)';')
            ThrowHelper.ThrowParserFailure(ParserErrorCode.MalformedSubset, "Malformed character reference.", Location);
        ReadOnlySpan<byte> entityName = _bytes.AsSpan(nameStart, j - nameStart);
        if (!Utf8XmlPrimitives.TryDecodePredefinedEntity(entityName, out _))
        {
            string name = Encoding.UTF8.GetString(entityName);
            RequireFallback($"Named entity reference '&{name};' is not supported by the byte reader");
        }
        return j + 1;
    }

    private static bool HasOnlyValidXmlChars(ReadOnlySpan<char> s) => Utf8XmlPrimitives.HasOnlyValidXmlChars(s);

    private static bool IsXmlChar(int code) => Utf8XmlPrimitives.IsXmlChar(code);

    private static (int line, int column) LinePositionOf(byte[] bytes, int startPos, int pos)
    {
        int line = 1;
        int column = 1;
        for (int i = startPos; i < pos; i++)
        {
            byte b = bytes[i];
            if (b == (byte)'\r')
            {
                line++;
                column = 1;
                if (i + 1 < pos && bytes[i + 1] == (byte)'\n') i++;
            }
            else if (b == (byte)'\n')
            {
                line++;
                column = 1;
            }
            else if ((b & 0xC0) != 0x80)
            {
                column += b >= 0xF0 ? 2 : 1;
            }
        }
        return (line, column);
    }

    private (string local, string prefix, string uri) ResolveElementName(string fullName)
    {
        int colon = fullName.IndexOf(':', StringComparison.Ordinal);
        if (colon < 0)
            return (fullName, string.Empty, _namespaces.LookupNamespace(string.Empty) ?? string.Empty);

        ReadOnlySpan<char> prefixSpan = fullName.AsSpan(0, colon);
        ReadOnlySpan<char> localSpan = fullName.AsSpan(colon + 1);
        if (prefixSpan is "xmlns")
            RequireFallback("Element names must not have the reserved 'xmlns' prefix.");
        string uri;
        if (prefixSpan is "xml")
        {
            uri = XmlNamespaceUri;
        }
        else
        {
            string? resolved = _namespaces.LookupNamespace(prefixSpan);
            if (resolved is null || resolved.Length == 0)
                ThrowHelper.ThrowUndeclaredNamespacePrefix(prefixSpan.ToString(), Location);
            uri = resolved;
        }
        return (_nameTable.Add(localSpan), _nameTable.Add(prefixSpan), _nameTable.Add(uri));
    }

    private static CoreXmlNodeType ClassifyText(string value) =>
        Utf8XmlPrimitives.IsAllXmlSpace(value.AsSpan()) ? CoreXmlNodeType.Whitespace : CoreXmlNodeType.Text;

    private static bool IsAllWhitespace(string value) =>
        Utf8XmlPrimitives.IsAllXmlSpace(value.AsSpan());

    private void SkipWhitespace() =>
        _pos += Utf8XmlLexical.SkipXmlSpace(_bytes.AsSpan(_pos, _length - _pos));

    private void RequireFallback(string reason)
    {
        if (_normalizeParserFailures)
            ThrowHelper.ThrowParserFailure(ParserErrorCode.MalformedDocument, reason, Location);
        RequiresFallback = true;
        ThrowHelper.ThrowUtf8CoreXmlReaderFallback(reason);
    }

    private void ParseDeclarationAttributes(string content)
    {
        int i = 3, len = content.Length;
        while (i < len && IsDeclWs(content[i])) i++;
        int stage = 0; // 0 = version (required), 1 = encoding or standalone, 2 = standalone, 3 = done
        while (i < len)
        {
            int beforeWs = i;
            while (i < len && IsDeclWs(content[i])) i++;
            if (i >= len) break;
            if (stage >= 3) RequireFallback("Invalid XML declaration.");
            if (stage > 0 && i == beforeWs) RequireFallback("Whitespace required between declaration attributes.");
            int nameStart = i;
            while (i < len && char.IsAsciiLetter(content[i])) i++;
            ReadOnlySpan<char> nameSpan = content.AsSpan(nameStart, i - nameStart);
            if (nameSpan.IsEmpty) RequireFallback("Invalid XML declaration.");

            string name;
            if (stage == 0)
            {
                if (nameSpan is not "version") RequireFallback("Invalid XML declaration attribute: '" + nameSpan.ToString() + "'.");
                name = "version";
                stage = 1;
            }
            else if (stage == 1)
            {
                if (nameSpan is "encoding") { name = "encoding"; stage = 2; }
                else if (nameSpan is "standalone") { name = "standalone"; stage = 3; }
                else { RequireFallback("Invalid XML declaration attribute: '" + nameSpan.ToString() + "'."); return; }
            }
            else
            {
                if (nameSpan is not "standalone") RequireFallback("Invalid XML declaration attribute: '" + nameSpan.ToString() + "'.");
                name = "standalone";
                stage = 3;
            }

            while (i < len && IsDeclWs(content[i])) i++;
            if (i >= len || content[i] != '=') RequireFallback("Invalid XML declaration.");
            i++;
            while (i < len && IsDeclWs(content[i])) i++;
            if (i >= len || (content[i] != '"' && content[i] != '\''))
                RequireFallback("Quoted XML declaration value required.");
            char quote = content[i];
            i++;
            int valueStart = i;
            while (i < len && content[i] != quote)
            {
                char ch = content[i];
                if (ch > 127 || ch < 0x20 || ch is '&' or '<')
                    RequireFallback("Invalid XML declaration value.");
                i++;
            }
            if (i >= len) RequireFallback("Invalid XML declaration.");
            ReadOnlySpan<char> valueSpan = content.AsSpan(valueStart, i - valueStart);
            string value = valueSpan switch
            {
                "1.0" => "1.0",
                "utf-8" => "utf-8",
                "UTF-8" => "UTF-8",
                "yes" => "yes",
                "no" => "no",
                _ => valueSpan.ToString(),
            };
            i++;
            string atomName = _nameTable.Add(name);
            _attributes.Add(new AttributeInfo(atomName, atomName, string.Empty, string.Empty, -1, 0, value, needsUnescape: false, isAscii: true, quote, _nodeStartPos, localNameStart: 0, localNameLength: 0));
        }

        if (stage == 0) RequireFallback("Invalid XML version.");
        foreach (var a in _attributes)
        {
            string val = a.MaterializedValue!;
            if (string.Equals(a.LocalName, "version", StringComparison.Ordinal))
            {
                if (!Utf8XmlPrimitives.IsValidXmlVersion(val.AsSpan())) RequireFallback("Invalid XML version.");
                if (_fourthEdition && !string.Equals(val, "1.0", StringComparison.Ordinal)) RequireFallback("XML 1.0 Fourth Edition requires version=1.0.");
                if (string.Equals(val, "1.1", StringComparison.Ordinal)) RequireFallback("XML 1.1 declaration requires the candidate reader.");
            }
            else if (string.Equals(a.LocalName, "encoding", StringComparison.Ordinal))
            {
                if (!Utf8XmlPrimitives.IsValidXmlEncodingName(val.AsSpan())) RequireFallback("Invalid XML encoding name.");
                if (!string.Equals(val, "utf-8", StringComparison.OrdinalIgnoreCase))
                    RequireFallback("Non-UTF-8 encoding declaration requires the candidate reader.");
            }
            else if (string.Equals(a.LocalName, "standalone", StringComparison.Ordinal) && val is not ("yes" or "no"))
            {
                RequireFallback("Invalid XML standalone value.");
            }
        }
    }

    private static bool IsDeclWs(char c) => Utf8XmlPrimitives.IsXmlSpace(c);

    private void ResetAttributeCursor()
    {
        _attrIndex = -1;
        _attributeValue = false;
        _chunkedRemainder = null;
        _valueOffset = 0;
    }

    private void ResetNode(CoreXmlNodeType type)
    {
        _nodeType = type;
        _name = string.Empty;
        _localName = string.Empty;
        _prefix = string.Empty;
        _namespaceUri = string.Empty;
        _localNameUtf8Start = 0;
        _localNameUtf8Length = 0;
        _value = null;
        _isEmptyElement = false;
        _depth = 0;
        _attributes.Clear();
        ResetAttributeCursor();
    }

    private void FaultReader(Exception error)
    {
        var location = error is ParserFailure failure ? failure : null;
        ResetNode(CoreXmlNodeType.None);
        _elementStack.Clear();
        ClearScratchCollections();
        _pendingPop = false;
        _namespaces = new ReaderNamespaceContext(_nameTable);
        _readState = CoreXmlReadState.Error;
        _failure ??= ExceptionDispatchInfo.Capture(
            _normalizeParserFailures && location is not null
                ? new XmlProcessingException(location.RawMessage, location.FailureKind, location, location.LineNumber, location.LinePosition)
                : error);
    }

    private int CurrentLinePosOffset =>
        _readState != CoreXmlReadState.Interactive ? _startPos
        : _attrIndex >= 0 ? _attributes[_attrIndex].StartPos
        : _nodeStartPos;

    private SourceLocation Location => new(string.Empty, LineNumber, LinePosition, 0);

    public override bool HasLineInfo() => _readState == CoreXmlReadState.Interactive;
    public override int LineNumber => _readState == CoreXmlReadState.Interactive
        ? LinePositionOf(_bytes, _startPos, CurrentLinePosOffset).line
        : 0;
    public override int LinePosition => _readState == CoreXmlReadState.Interactive
        ? LinePositionOf(_bytes, _startPos, CurrentLinePosOffset).column
        : 0;

    // ---- Nested types ----
    private readonly record struct RawAttribute(string FullName, int ValueStart, int ValueLength, string? MaterializedValue,
        bool NeedsUnescape, bool IsAscii, bool IsXmlns, char Quote, int StartPos, int LocalNameStart, int LocalNameLength);

    private struct AttributeInfo(string name, string localName, string prefix, string namespaceUri,
        int valueStart, int valueLength, string? materializedValue, bool needsUnescape, bool isAscii,
        char quote, int startPos, int localNameStart, int localNameLength, bool isDefault = false)
    {
        public readonly string Name = name;
        public readonly string LocalName = localName;
        public readonly string Prefix = prefix;
        public readonly string NamespaceUri = namespaceUri;
        public readonly int ValueStart = valueStart;
        public readonly int ValueLength = valueLength;
        public string? MaterializedValue = materializedValue;
        public readonly bool NeedsUnescape = needsUnescape;
        public readonly bool IsAscii = isAscii;
        public readonly char Quote = quote;
        public readonly int StartPos = startPos;
        public readonly int LocalNameStart = localNameStart;
        public readonly int LocalNameLength = localNameLength;
        public readonly bool IsDefault = isDefault;
    }
    private readonly record struct ElementFrame(string FullName, string LocalName, string Prefix, string NamespaceUri, int Depth,
        string XmlLang, CoreXmlSpace XmlSpace);
}

/// <exception>
/// Thrown by <see cref="Utf8CoreXmlReader"/> when it reaches a construct it does not support (a DTD,
/// an entity reference, or XML 1.1). The caller re-reads the same bytes with the candidate reader.
/// </exception>
internal sealed class Utf8CoreXmlReaderFallbackException : Exception
{
    public Utf8CoreXmlReaderFallbackException(string message) : base(message) { }
}
