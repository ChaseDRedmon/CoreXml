using System.Runtime.ExceptionServices;
using System.Text.Unicode;

namespace System.Text.Xml.Internal.Reader;

/// <summary>
/// Synchronous, byte-based XML reader for the reflection path (issue #284). It reads UTF-8 directly
/// from an immutable byte array: no TextReader decode, no async state machine, no lock. It handles the
/// common XML 1.0 constructs (elements, attributes, text, CDATA, comments, processing instructions,
/// namespaces, character references). When it reaches a construct it does not support (a DTD, an entity
/// reference, or XML 1.1) it sets <see cref="RequiresFallback"/> and throws
/// <see cref="XmlByteReaderFallbackException"/>; the caller then re-reads the same bytes with
/// <see cref="CandidateXmlReader"/>.
/// </summary>
internal sealed class XmlByteReader : CoreXmlReader
{
    private readonly byte[] _bytes;
    private readonly int _length;
    private int _pos;

    private const string XmlNsUri = "http://www.w3.org/2000/xmlns/";
    private const string XmlNamespaceUri = "http://www.w3.org/XML/1998/namespace";
    private static readonly System.Buffers.SearchValues<byte> s_attrSpecialBytes =
        System.Buffers.SearchValues.Create([(byte)'&', (byte)'\r', (byte)'\n', (byte)'\t']);

    private CoreXmlNodeType _nodeType;
    private CoreXmlReadState _readState;
    private string _name = string.Empty;
    private string _localName = string.Empty;
    private string _prefix = string.Empty;
    private string _namespaceUri = string.Empty;
    private string? _value;
    private string? _chunkedRemainder;
    private int _valueOffset;
    private bool _isEmptyElement;

    private readonly List<AttributeInfo> _attributes = new();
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
    private readonly bool _fourthEdition;
    private readonly bool _normalizeParserFailures;
    private readonly int _startPos;
    private bool _rootElementSeen;
    private ExceptionDispatchInfo? _failure;

    public bool RequiresFallback { get; private set; }

    internal XmlByteReader(byte[] bytes, XmlSerializerOptions options, bool normalizeParserFailures = false)
        : this(bytes, (bytes ?? throw new ArgumentNullException(nameof(bytes))).Length, options, normalizeParserFailures)
    {
    }

    internal XmlByteReader(byte[] bytes, int length, XmlSerializerOptions options, bool normalizeParserFailures = false)
        : this(bytes, length,
            (options ?? throw new ArgumentNullException(nameof(options))).MaxCharactersInDocument,
            options.MaxDepth,
            options.XmlEdition,
            options.AllowDtd,
            options.MaxCharactersFromEntities,
            normalizeParserFailures)
    {
    }

    internal XmlByteReader(byte[] bytes, long documentLimit = int.MaxValue, int maxDepth = 64,
        Xml10Edition xmlEdition = Xml10Edition.Fifth, bool allowDtd = false,
        long entityLimit = 1024 * 1024, bool normalizeParserFailures = false)
        : this(bytes, (bytes ?? throw new ArgumentNullException(nameof(bytes))).Length,
            documentLimit, maxDepth, xmlEdition, allowDtd, entityLimit, normalizeParserFailures)
    {
    }

    internal XmlByteReader(byte[] bytes, int length, long documentLimit, int maxDepth,
        Xml10Edition xmlEdition, bool allowDtd, long entityLimit, bool normalizeParserFailures)
    {
        _bytes = bytes ?? throw new ArgumentNullException(nameof(bytes));
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, bytes.Length);
        _length = length;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(documentLimit);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(entityLimit);
        if (maxDepth is < 1 or > 1024) throw new ArgumentOutOfRangeException(nameof(maxDepth));
        if (xmlEdition is not (Xml10Edition.Fourth or Xml10Edition.Fifth))
            throw new ArgumentOutOfRangeException(nameof(xmlEdition));

        _documentLimit = documentLimit;
        _maxDepth = maxDepth;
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
            throw new XmlByteReaderFallbackException("Non-UTF-8 byte order mark requires the candidate reader.");

        int startPos = utf8Bom ? 3 : 0;
        ReadOnlySpan<byte> payload = bytes.AsSpan(startPos, length - startPos);
        if (!Utf8.IsValid(payload))
        {
            var failure = new ParserFailure(ParserErrorCode.MalformedDocument, "Invalid UTF-8 byte sequence.", Location);
            throw normalizeParserFailures
                ? new XmlProcessingException(failure.RawMessage, failure, failure.LineNumber, failure.LinePosition)
                : failure;
        }

        if (length - startPos > _documentLimit && Encoding.UTF8.GetCharCount(payload) > _documentLimit)
        {
            var failure = new ParserFailure(ParserErrorCode.DocumentLimit, "XML document character limit exceeded.", Location);
            throw normalizeParserFailures
                ? new XmlProcessingException(failure.RawMessage, failure, failure.LineNumber, failure.LinePosition)
                : failure;
        }

        _pos = startPos;
        _startPos = startPos;
        _nodeStartPos = startPos;
    }

    internal void ThrowIfFailed() => _failure?.Throw();

    protected override void ThrowIfReaderFailed() => _failure?.Throw();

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
        _chunkedRemainder ?? (_attrIndex >= 0 ? _attributes[_attrIndex].Value : (_value ?? string.Empty));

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
        if (!HasValue) throw new InvalidOperationException("The current node has no value to read in chunks.");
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
                    throw new ParserFailure(ParserErrorCode.MalformedDocument, "Unexpected end of input.", Location);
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
            if (string.Equals(_attributes[i].Name, name, StringComparison.Ordinal)) return _attributes[i].Value;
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
                return a.Value;
        }
        return null;
    }

    public override string GetAttribute(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, _attributes.Count);
        return _attributes[index].Value;
    }

    public override string? LookupNamespace(string prefix)
    {
        ArgumentNullException.ThrowIfNull(prefix);
        if (string.Equals(prefix, "xml", StringComparison.Ordinal)) return XmlNamespaceUri;
        if (string.Equals(prefix, "xmlns", StringComparison.Ordinal)) return XmlNsUri;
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
            throw new ParserFailure(ParserErrorCode.MalformedDocument, "Truncated markup.", Location);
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
            throw new ParserFailure(ParserErrorCode.ElementNestingLimit, "XML element nesting limit exceeded.", Location);

        int pos = _pos + 1;
        int nameStart = pos;
        while (pos < _length && IsNameByte(_bytes[pos])) pos++;
        ReadOnlySpan<byte> nameSpan = _bytes.AsSpan(nameStart, pos - nameStart);
        _pos = pos;
        string fullName;
        if (TryValidateAsciiQName(nameSpan, out bool hasColon))
        {
            fullName = _nameTable.AddUtf8(nameSpan);
        }
        else
        {
            if (Ascii.IsValid(nameSpan))
                RequireFallback("Invalid XML name.");
            string decoded = Encoding.UTF8.GetString(nameSpan);
            if (!IsValidQName(decoded))
                RequireFallback("Invalid XML name.");
            fullName = _nameTable.Add(decoded);
            hasColon = fullName.Contains(':', StringComparison.Ordinal);
        }
        if (_elementStack.Count == 0) _rootElementSeen = true;

        SkipWhitespace();
        if (_pos >= _length)
            throw new ParserFailure(ParserErrorCode.TruncatedToken, "Truncated start tag.", Location);

        byte nextByte = _bytes[_pos];
        if (nextByte == (byte)'>' || nextByte == (byte)'/')
        {
            bool emptyTag = nextByte == (byte)'/';
            if (emptyTag)
            {
                _pos++;
                if (_pos >= _length || _bytes[_pos] != (byte)'>')
                    throw new ParserFailure(ParserErrorCode.MalformedDocument, "Malformed start tag.", Location);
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
                if (string.Equals(elPrefix, "xmlns", StringComparison.Ordinal))
                    RequireFallback("Element names must not have the reserved 'xmlns' prefix.");
                elLocal = _nameTable.Add(elLocal);
                elPrefix = _nameTable.Add(elPrefix);
                elUri = _nameTable.Add(elUri);
            }

            _depth = _elementStack.Count;
            _name = fullName;
            _localName = elLocal;
            _prefix = elPrefix;
            _namespaceUri = elUri;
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

        var rawAttrs = _rawAttrs ??= new List<RawAttribute>(4);
        rawAttrs.Clear();
        _declarations?.Clear();
        bool usingLexicalSet = false;
        bool selfClosing = false;
        bool firstAttr = true;

        while (true)
        {
            if (!firstAttr)
            {
                int beforeWs = _pos;
                SkipWhitespace();
                if (_pos >= _length)
                    throw new ParserFailure(ParserErrorCode.TruncatedToken, "Truncated start tag.", Location);
                byte b = _bytes[_pos];
                if (b == (byte)'/')
                {
                    selfClosing = true;
                    _pos++;
                    if (_pos >= _length || _bytes[_pos] != (byte)'>')
                        throw new ParserFailure(ParserErrorCode.MalformedDocument, "Malformed start tag.", Location);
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
            while (_pos < _length && IsNameByte(_bytes[_pos])) _pos++;
            ReadOnlySpan<byte> attrNameSpan = _bytes.AsSpan(anStart, _pos - anStart);
            string attrFullName;
            if (TryValidateAsciiQName(attrNameSpan, out _))
            {
                attrFullName = _nameTable.AddUtf8(attrNameSpan);
            }
            else
            {
                if (Ascii.IsValid(attrNameSpan))
                    RequireFallback("Invalid XML attribute name.");
                string decodedAttr = Encoding.UTF8.GetString(attrNameSpan);
                if (!IsValidQName(decodedAttr))
                    RequireFallback("Invalid XML attribute name.");
                attrFullName = _nameTable.Add(decodedAttr);
            }

            if (usingLexicalSet)
            {
                if (!_lexicalNames!.Add(attrFullName))
                    throw new ParserFailure(ParserErrorCode.MalformedDocument, "Duplicate attribute name.", Location);
            }
            else if (rawAttrs.Count >= 8)
            {
                var set = _lexicalNames ??= new HashSet<string>(StringComparer.Ordinal);
                set.Clear();
                for (int k = 0; k < rawAttrs.Count; k++) set.Add(rawAttrs[k].FullName);
                usingLexicalSet = true;
                if (!set.Add(attrFullName))
                    throw new ParserFailure(ParserErrorCode.MalformedDocument, "Duplicate attribute name.", Location);
            }
            else
            {
                for (int k = 0; k < rawAttrs.Count; k++)
                {
                    if (string.Equals(rawAttrs[k].FullName, attrFullName, StringComparison.Ordinal))
                        throw new ParserFailure(ParserErrorCode.MalformedDocument, "Duplicate attribute name.", Location);
                }
            }

            SkipWhitespace();
            if (_pos >= _length || _bytes[_pos] != (byte)'=')
                throw new ParserFailure(ParserErrorCode.MalformedDocument, "Malformed attribute.", Location);
            _pos++;
            SkipWhitespace();
            if (_pos >= _length)
                throw new ParserFailure(ParserErrorCode.TruncatedToken, "Truncated attribute value.", Location);

            byte quote = _bytes[_pos];
            if (quote != (byte)'"' && quote != (byte)'\'')
                throw new ParserFailure(ParserErrorCode.MalformedDocument, "Attribute value must be quoted.", Location);
            _pos++;
            int valStart = _pos;
            bool needsDecode = false;
            while (_pos < _length && _bytes[_pos] != quote)
            {
                byte vb = _bytes[_pos];
                if (vb == (byte)'&') { needsDecode = true; _pos = ReadCharReference(_pos, inAttribute: true); }
                else if (vb == (byte)'<') RequireFallback("'<' is not permitted in an attribute value.");
                else
                {
                    if (vb == (byte)'\r' || vb == (byte)'\n' || vb == (byte)'\t') needsDecode = true;
                    _pos++;
                }
            }
            if (_pos >= _length)
                throw new ParserFailure(ParserErrorCode.TruncatedToken, "Unterminated attribute value.", Location);

            ReadOnlySpan<byte> valSpan = _bytes.AsSpan(valStart, _pos - valStart);
            _pos++; // past closing quote

            string value = needsDecode
                ? DecodeAndUnescapeUtf8(valSpan, isAttribute: true)
                : Encoding.UTF8.GetString(valSpan);
            if (!HasOnlyValidXmlChars(value.AsSpan()))
                RequireFallback("Invalid XML character in attribute value.");

            if (string.Equals(attrFullName, "xmlns", StringComparison.Ordinal) || attrFullName.StartsWith("xmlns:", StringComparison.Ordinal))
            {
                string nsName = string.Equals(attrFullName, "xmlns", StringComparison.Ordinal) ? string.Empty : attrFullName["xmlns:".Length..];
                if (string.Equals(nsName, "xml", StringComparison.Ordinal) && !string.Equals(value, XmlNamespaceUri, StringComparison.Ordinal))
                    RequireFallback("The 'xml' prefix is reserved for the XML namespace.");
                if (string.Equals(nsName, "xmlns", StringComparison.Ordinal))
                    RequireFallback("The 'xmlns' prefix is reserved and cannot be declared.");
                if (!string.Equals(nsName, "xml", StringComparison.Ordinal) && string.Equals(value, XmlNamespaceUri, StringComparison.Ordinal))
                    RequireFallback("The XML namespace is reserved for the 'xml' prefix.");
                if (!string.Equals(nsName, "xmlns", StringComparison.Ordinal) && string.Equals(value, XmlNsUri, StringComparison.Ordinal))
                    RequireFallback("The xmlns namespace is reserved for the 'xmlns' prefix.");
                if (nsName.Length > 0 && value.Length == 0)
                    RequireFallback("Prefix unbinding is not allowed in XML 1.0.");
                (_declarations ??= new List<(string, string)>(2)).Add((nsName, value));
                rawAttrs.Add(new RawAttribute(attrFullName, value, true, (char)quote, anStart));
            }
            else
            {
                rawAttrs.Add(new RawAttribute(attrFullName, value, false, (char)quote, anStart));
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
            if (string.Equals(prefix, "xmlns", StringComparison.Ordinal))
                RequireFallback("Element names must not have the reserved 'xmlns' prefix.");
            local = _nameTable.Add(local);
            prefix = _nameTable.Add(prefix);
            uri = _nameTable.Add(uri);
        }

        _depth = _elementStack.Count;
        _name = fullName;
        _localName = local;
        _prefix = prefix;
        _namespaceUri = uri;
        _isEmptyElement = selfClosing;
        _value = null;
        _nodeType = CoreXmlNodeType.Element;
        ResetAttributeCursor();
        _attributes.Clear();

        string lang = _elementStack.Count == 0 ? string.Empty : _elementStack.Peek().XmlLang;
        CoreXmlSpace space = _elementStack.Count == 0 ? CoreXmlSpace.None : _elementStack.Peek().XmlSpace;

        bool usingExpandedSet = rawAttrs.Count > 8;
        HashSet<(string Local, string Uri)>? expandedAttrs = null;
        if (usingExpandedSet)
        {
            expandedAttrs = _expandedAttrs ??= new HashSet<(string Local, string Uri)>();
            expandedAttrs.Clear();
        }

        for (int idx = 0; idx < rawAttrs.Count; idx++)
        {
            var raw = rawAttrs[idx];
            string afn = raw.FullName;
            string av = raw.Value;
            if (raw.IsXmlns)
            {
                string nsName = string.Equals(afn, "xmlns", StringComparison.Ordinal) ? string.Empty : afn["xmlns:".Length..];
                string attrLocal = _nameTable.Add(string.Equals(afn, "xmlns", StringComparison.Ordinal) ? "xmlns" : nsName);
                string attrPrefix = _nameTable.Add(string.Equals(afn, "xmlns", StringComparison.Ordinal) ? string.Empty : "xmlns");
                string attrNs = _nameTable.Add(XmlNsUri);
                CheckDuplicateExpandedAttribute(attrLocal, attrNs, usingExpandedSet, expandedAttrs);
                _attributes.Add(new AttributeInfo(afn, attrLocal, attrPrefix, attrNs, av, raw.Quote, raw.StartPos));
                continue;
            }

            int colon = afn.IndexOf(':', StringComparison.Ordinal);
            if (colon < 0)
            {
                CheckDuplicateExpandedAttribute(afn, string.Empty, usingExpandedSet, expandedAttrs);
                _attributes.Add(new AttributeInfo(afn, afn, string.Empty, string.Empty, av, raw.Quote, raw.StartPos));
                continue;
            }

            string al = afn[(colon + 1)..];
            string ap = afn[..colon];
            string au;
            if (string.Equals(ap, "xmlns", StringComparison.Ordinal)) au = XmlNsUri;
            else if (string.Equals(ap, "xml", StringComparison.Ordinal))
            {
                au = XmlNamespaceUri;
                if (string.Equals(al, "lang", StringComparison.Ordinal)) lang = av;
                else if (string.Equals(al, "space", StringComparison.Ordinal))
                {
                    if (string.Equals(av, "default", StringComparison.Ordinal)) space = CoreXmlSpace.Default;
                    else RequireFallback("xml:space requires CandidateXmlReader handling.");
                }
            }
            else if (_namespaces.LookupNamespace(ap) is { Length: > 0 } resolvedUri) au = resolvedUri;
            else throw new ParserFailure(ParserErrorCode.MalformedDocument, "Unrecognized namespace prefix: '" + ap + "'.", Location);

            string atomLocal = _nameTable.Add(al);
            string atomPrefix = _nameTable.Add(ap);
            string atomNs = _nameTable.Add(au);
            CheckDuplicateExpandedAttribute(atomLocal, atomNs, usingExpandedSet, expandedAttrs);
            _attributes.Add(new AttributeInfo(afn, atomLocal, atomPrefix, atomNs, av, raw.Quote, raw.StartPos));
        }

        _elementStack.Push(new ElementFrame(_name, _localName, _prefix, _namespaceUri, _depth, lang, space));
        _pendingPop = selfClosing;
    }

    private void CheckDuplicateExpandedAttribute(string atomLocal, string atomNs, bool usingExpandedSet, HashSet<(string Local, string Uri)>? expandedAttrs)
    {
        if (usingExpandedSet)
        {
            if (!expandedAttrs!.Add((atomLocal, atomNs)))
                throw new ParserFailure(ParserErrorCode.MalformedDocument, "Duplicate expanded attribute name.", Location);
            return;
        }
        for (int k = 0; k < _attributes.Count; k++)
        {
            var existing = _attributes[k];
            if (string.Equals(existing.LocalName, atomLocal, StringComparison.Ordinal) &&
                string.Equals(existing.NamespaceUri, atomNs, StringComparison.Ordinal))
                throw new ParserFailure(ParserErrorCode.MalformedDocument, "Duplicate expanded attribute name.", Location);
        }
    }

    private void ParseEndElement()
    {
        int pos = _pos + 2;
        int nameStart = pos;
        while (pos < _length && IsNameByte(_bytes[pos])) pos++;
        ReadOnlySpan<byte> nameSpan = _bytes.AsSpan(nameStart, pos - nameStart);
        _pos = pos;

        if (_elementStack.Count > 0 && FastXmlReader.IsName(nameSpan, _elementStack.Peek().FullName))
        {
            SkipWhitespace();
            if (_pos >= _length || _bytes[_pos] != (byte)'>')
                throw new ParserFailure(ParserErrorCode.MalformedDocument, "Malformed end tag.", Location);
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

        string fullName = Encoding.UTF8.GetString(nameSpan);
        if (!IsValidQName(fullName))
            RequireFallback("Invalid XML name.");
        SkipWhitespace();
        if (_pos >= _length || _bytes[_pos] != (byte)'>')
            throw new ParserFailure(ParserErrorCode.MalformedDocument, "Malformed end tag.", Location);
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
            throw new ParserFailure(ParserErrorCode.TruncatedToken, "Unterminated processing instruction.", Location);
        int gt = pos + relGt;
        string content = Encoding.UTF8.GetString(_bytes.AsSpan(pos, gt - pos));
        _pos = gt + 2;
        int ws = FirstWhitespace(content);
        string target = ws >= 0 ? content[..ws] : content;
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
            throw new ParserFailure(ParserErrorCode.TruncatedToken, "Truncated markup.", Location);
        byte c3 = _bytes[_pos + 2];
        if (c3 == (byte)'-')
        {
            if (_pos + 3 >= _length || _bytes[_pos + 3] != (byte)'-')
                RequireFallback("Malformed comment.");
            int relGt = _bytes.AsSpan(_pos + 4, _length - (_pos + 4)).IndexOf("-->"u8);
            if (relGt < 0)
                throw new ParserFailure(ParserErrorCode.TruncatedToken, "Unterminated comment.", Location);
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
                throw new ParserFailure(ParserErrorCode.TruncatedToken, "Unterminated CDATA.", Location);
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
        else if (c3 == (byte)'D' && _pos + 3 < _length && _bytes[_pos + 3] == (byte)'O')
        {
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
        bool needsDecode = false;
        while (_pos < _length && _bytes[_pos] != (byte)'<')
        {
            byte b = _bytes[_pos];
            if (b == (byte)'&') { needsDecode = true; _pos = ReadCharReference(_pos, inAttribute: false); }
            else
            {
                if (b == (byte)'\r') needsDecode = true;
                _pos++;
            }
        }
        ReadOnlySpan<byte> rawSpan = _bytes.AsSpan(start, _pos - start);
        if (rawSpan.IndexOf("]]>"u8) >= 0)
            RequireFallback("']]>' is forbidden in character data.");
        string value = needsDecode
            ? DecodeAndUnescapeUtf8(rawSpan, isAttribute: false)
            : Encoding.UTF8.GetString(rawSpan);
        if (!HasOnlyValidXmlChars(value.AsSpan()))
            RequireFallback("Invalid XML character in text.");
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
    private static bool TryValidateAsciiQName(ReadOnlySpan<byte> utf8, out bool hasColon)
    {
        hasColon = false;
        if (utf8.IsEmpty) return false;
        int colon = -1;
        for (int i = 0; i < utf8.Length; i++)
        {
            byte b = utf8[i];
            if (b >= 0x80) return false;
            if (b == (byte)':')
            {
                if (colon >= 0 || i == 0 || i == utf8.Length - 1) return false;
                colon = i;
                hasColon = true;
                continue;
            }
            bool isStart = i == 0 || i == colon + 1;
            bool ok = isStart
                ? (b >= (byte)'A' && b <= (byte)'Z') || (b >= (byte)'a' && b <= (byte)'z') || b == (byte)'_'
                : (b >= (byte)'A' && b <= (byte)'Z') || (b >= (byte)'a' && b <= (byte)'z') || b == (byte)'_' ||
                  (b >= (byte)'0' && b <= (byte)'9') || b == (byte)'-' || b == (byte)'.';
            if (!ok) return false;
        }
        return true;
    }

    private static bool IsNameByte(byte b) =>
        b == (byte)'-' || b == (byte)':' || b == (byte)'.' || b == (byte)'_' ||
        (b >= (byte)'0' && b <= (byte)'9') ||
        (b >= (byte)'A' && b <= (byte)'Z') ||
        (b >= (byte)'a' && b <= (byte)'z') ||
        b > (byte)127;

    private bool IsValidQName(string name)
    {
        if (name.Length == 0) return false;
        int colon = name.IndexOf(':', StringComparison.Ordinal);
        if (colon < 0)
            return XmlNameCharacters.IsNCName(name, _fourthEdition);
        if (name.IndexOf(':', colon + 1) >= 0) return false;
        return XmlNameCharacters.IsNCName(name.AsSpan(0, colon), _fourthEdition) &&
               XmlNameCharacters.IsNCName(name.AsSpan(colon + 1), _fourthEdition);
    }

    private static int FirstWhitespace(string s)
    {
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == ' ' || c == '\t' || c == '\n' || c == '\r') return i;
        }
        return -1;
    }

    private static string DeclarationValue(string content)
    {
        int i = content.StartsWith("xml", StringComparison.Ordinal) ? 3 : 0;
        while (i < content.Length && IsDeclWs(content[i])) i++;
        string text = content[i..].TrimEnd(' ', '\t', '\r', '\n');
        if (text.Contains('\r', StringComparison.Ordinal))
            text = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        return text;
    }

    private static string DecodeAndUnescapeUtf8(ReadOnlySpan<byte> utf8, bool isAttribute)
    {
        if (utf8.IsEmpty) return string.Empty;
        char[]? rented = utf8.Length > 256 ? System.Buffers.ArrayPool<char>.Shared.Rent(utf8.Length) : null;
        Span<char> dest = rented is not null ? rented.AsSpan(0, utf8.Length) : stackalloc char[utf8.Length];
        try
        {
            int written = 0;
            int i = 0;
            while (i < utf8.Length)
            {
                int rel = isAttribute
                    ? utf8.Slice(i).IndexOfAny(s_attrSpecialBytes)
                    : utf8.Slice(i).IndexOfAny((byte)'&', (byte)'\r');
                int segEnd = rel < 0 ? utf8.Length : i + rel;
                if (segEnd > i)
                {
                    ReadOnlySpan<byte> seg = utf8.Slice(i, segEnd - i);
                    if (Ascii.ToUtf16(seg, dest.Slice(written), out int asciiWritten) == System.Buffers.OperationStatus.Done)
                        written += asciiWritten;
                    else
                        written += Encoding.UTF8.GetChars(seg, dest.Slice(written));
                    i = segEnd;
                }
                if (i >= utf8.Length) break;

                byte b = utf8[i];
                if (b == (byte)'\r')
                {
                    dest[written++] = isAttribute ? ' ' : '\n';
                    i += (i + 1 < utf8.Length && utf8[i + 1] == (byte)'\n') ? 2 : 1;
                }
                else if (isAttribute && (b == (byte)'\n' || b == (byte)'\t'))
                {
                    dest[written++] = ' ';
                    i++;
                }
                else
                {
                    int semiRel = utf8.Slice(i + 1).IndexOf((byte)';');
                    if (semiRel < 0)
                    {
                        dest[written++] = '&';
                        i++;
                        continue;
                    }
                    written += WriteEntityTo(utf8.Slice(i + 1, semiRel), dest.Slice(written));
                    i = i + 1 + semiRel + 1;
                }
            }
            return new string(dest.Slice(0, written));
        }
        finally
        {
            if (rented is not null) System.Buffers.ArrayPool<char>.Shared.Return(rented);
        }
    }

    private static int WriteEntityTo(ReadOnlySpan<byte> entity, Span<char> dest)
    {
        if (entity.Length > 1 && entity[0] == (byte)'#')
        {
            bool hex = entity[1] == (byte)'x';
            int code = 0;
            bool ok = true;
            int start = hex ? 2 : 1;
            if (start >= entity.Length) ok = false;
            for (int k = start; k < entity.Length && ok; k++)
            {
                byte c = entity[k];
                if (hex)
                {
                    if (!IsHexDigit(c)) { ok = false; break; }
                    code = code * 16 + HexValue(c);
                }
                else
                {
                    if (!IsDecimalDigit(c)) { ok = false; break; }
                    code = code * 10 + (c - (byte)'0');
                }
                if (code > 0x10FFFF) { ok = false; break; }
            }
            if (ok)
            {
                if (code < 0x10000)
                {
                    dest[0] = (char)code;
                    return 1;
                }
                int adj = code - 0x10000;
                dest[0] = (char)(0xD800 + (adj >> 10));
                dest[1] = (char)(0xDC00 + (adj & 0x3FF));
                return 2;
            }
        }
        else if (entity.SequenceEqual("amp"u8)) { dest[0] = '&'; return 1; }
        else if (entity.SequenceEqual("lt"u8)) { dest[0] = '<'; return 1; }
        else if (entity.SequenceEqual("gt"u8)) { dest[0] = '>'; return 1; }
        else if (entity.SequenceEqual("quot"u8)) { dest[0] = '"'; return 1; }
        else if (entity.SequenceEqual("apos"u8)) { dest[0] = '\''; return 1; }
        return Encoding.UTF8.GetChars(entity, dest);
    }

    private static string NormalizeLineEndings(string s)
    {
        if (!s.Contains('\r', StringComparison.Ordinal)) return s;
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '\r')
            {
                sb.Append('\n');
                if (i + 1 < s.Length && s[i + 1] == '\n') i++;
            }
            else sb.Append(c);
        }
        return sb.ToString();
    }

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
            int val = 0;
            int start = j;
            while (j < _length && (hex ? IsHexDigit(_bytes[j]) : IsDecimalDigit(_bytes[j])))
            {
                if (val <= 0x10FFFF)
                    val = hex ? val * 16 + HexValue(_bytes[j]) : val * 10 + (_bytes[j] - (byte)'0');
                j++;
            }
            if (j == start || j >= _length || _bytes[j] != (byte)';')
                throw new ParserFailure(ParserErrorCode.MalformedSubset, "Malformed numeric character reference.", Location);
            if (!IsXmlChar(val))
                throw new ParserFailure(ParserErrorCode.MalformedDocument, "Invalid character reference.", Location);
            return j + 1;
        }
        int nameStart = pos + 1;
        while (j < _length && IsNameByte(_bytes[j])) j++;
        if (j >= _length || _bytes[j] != (byte)';')
            throw new ParserFailure(ParserErrorCode.MalformedSubset, "Malformed character reference.", Location);
        ReadOnlySpan<byte> entityName = _bytes.AsSpan(nameStart, j - nameStart);
        if (!entityName.SequenceEqual("amp"u8) && !entityName.SequenceEqual("lt"u8) &&
            !entityName.SequenceEqual("gt"u8) && !entityName.SequenceEqual("quot"u8) &&
            !entityName.SequenceEqual("apos"u8))
        {
            string name = Encoding.UTF8.GetString(entityName);
            RequireFallback($"Named entity reference '&{name};' is not supported by the byte reader");
        }
        return j + 1;
    }

    private static bool IsDecimalDigit(byte b) => b >= (byte)'0' && b <= (byte)'9';

    private static bool IsHexDigit(byte b) =>
        (b >= (byte)'0' && b <= (byte)'9') || (b >= (byte)'a' && b <= (byte)'f') || (b >= (byte)'A' && b <= (byte)'F');

    private static bool HasOnlyValidXmlChars(ReadOnlySpan<char> s)
    {
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if ((uint)(c - 0x20) <= (0xD7FF - 0x20)) continue;
            if (c is '\t' or '\n' or '\r') continue;
            if (c >= 0xE000 && c <= 0xFFFD) continue;
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 >= s.Length || !char.IsLowSurrogate(s[i + 1])) return false;
                i++;
                continue;
            }
            return false;
        }
        return true;
    }

    private static bool IsXmlChar(int code) =>
        code == 0x9 || code == 0xA || code == 0xD
        || (code >= 0x20 && code <= 0xD7FF)
        || (code >= 0xE000 && code <= 0xFFFD)
        || (code >= 0x10000 && code <= 0x10FFFF);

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

    private static int HexValue(byte b) =>
        b >= (byte)'a' ? b - (byte)'a' + 10
        : b >= (byte)'A' ? b - (byte)'A' + 10
        : b - (byte)'0';

    private (string local, string prefix, string uri) ResolveElementName(string fullName)
    {
        int colon = fullName.IndexOf(':', StringComparison.Ordinal);
        if (colon < 0)
            return (fullName, string.Empty, _namespaces.LookupNamespace(string.Empty) ?? string.Empty);

        string prefix = fullName[..colon];
        string local = fullName[(colon + 1)..];
        if (string.Equals(prefix, "xml", StringComparison.Ordinal)) return (local, prefix, XmlNamespaceUri);
        string? uri = _namespaces.LookupNamespace(prefix);
        if (uri is null || uri.Length == 0)
            throw new ParserFailure(ParserErrorCode.MalformedDocument, "Unrecognized namespace prefix: '" + prefix + "'.", Location);
        return (local, prefix, uri);
    }

    private static CoreXmlNodeType ClassifyText(string value)
    {
        if (value.Length == 0) return CoreXmlNodeType.Text;
        foreach (char c in value)
            if (c != ' ' && c != '\t' && c != '\n' && c != '\r') return CoreXmlNodeType.Text;
        return CoreXmlNodeType.Whitespace;
    }

    private static bool IsAllWhitespace(string value)
    {
        if (value.Length == 0) return false;
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c != ' ' && c != '\t' && c != '\n' && c != '\r') return false;
        }
        return true;
    }

    private void SkipWhitespace()
    {
        while (_pos < _length)
        {
            byte b = _bytes[_pos];
            if (b == (byte)' ' || b == (byte)'\t' || b == (byte)'\n' || b == (byte)'\r') _pos++;
            else break;
        }
    }

    private void RequireFallback(string reason)
    {
        RequiresFallback = true;
        throw new XmlByteReaderFallbackException(reason);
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
            string name = content.Substring(nameStart, i - nameStart);
            if (name.Length == 0) RequireFallback("Invalid XML declaration.");

            if (stage == 0)
            {
                if (!string.Equals(name, "version", StringComparison.Ordinal)) RequireFallback("Invalid XML declaration attribute: '" + name + "'.");
                stage = 1;
            }
            else if (stage == 1)
            {
                if (string.Equals(name, "encoding", StringComparison.Ordinal)) stage = 2;
                else if (string.Equals(name, "standalone", StringComparison.Ordinal)) stage = 3;
                else RequireFallback("Invalid XML declaration attribute: '" + name + "'.");
            }
            else
            {
                if (!string.Equals(name, "standalone", StringComparison.Ordinal)) RequireFallback("Invalid XML declaration attribute: '" + name + "'.");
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
            string value = content.Substring(valueStart, i - valueStart);
            i++;
            _attributes.Add(new AttributeInfo(_nameTable.Add(name), _nameTable.Add(name), string.Empty, string.Empty, value, quote, _nodeStartPos));
        }

        if (stage == 0) RequireFallback("Invalid XML version.");
        foreach (var a in _attributes)
        {
            if (string.Equals(a.LocalName, "version", StringComparison.Ordinal))
            {
                if (!IsValidXmlVersion(a.Value)) RequireFallback("Invalid XML version.");
                if (_fourthEdition && !string.Equals(a.Value, "1.0", StringComparison.Ordinal)) RequireFallback("XML 1.0 Fourth Edition requires version=1.0.");
                if (string.Equals(a.Value, "1.1", StringComparison.Ordinal)) RequireFallback("XML 1.1 declaration requires the candidate reader.");
            }
            else if (string.Equals(a.LocalName, "encoding", StringComparison.Ordinal))
            {
                if (!IsValidXmlEncoding(a.Value)) RequireFallback("Invalid XML encoding name.");
                if (!string.Equals(a.Value, "utf-8", StringComparison.OrdinalIgnoreCase))
                    RequireFallback("Non-UTF-8 encoding declaration requires the candidate reader.");
            }
            else if (string.Equals(a.LocalName, "standalone", StringComparison.Ordinal) && a.Value is not ("yes" or "no"))
            {
                RequireFallback("Invalid XML standalone value.");
            }
        }
    }

    private static bool IsDeclWs(char c) => c == ' ' || c == '\t' || c == '\n' || c == '\r';

    private static bool IsValidXmlVersion(string v) =>
        v.StartsWith("1.", StringComparison.Ordinal) && v.Length >= 3 && !v.AsSpan(2).ContainsAnyExceptInRange('0', '9');

    private static bool IsValidXmlEncoding(string v)
    {
        if (v.Length == 0 || !char.IsAsciiLetter(v[0])) return false;
        for (int i = 1; i < v.Length; i++)
        {
            char c = v[i];
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('.' or '_' or '-')) return false;
        }
        return true;
    }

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
                ? new XmlProcessingException(location.RawMessage, location, location.LineNumber, location.LinePosition)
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
    private readonly record struct RawAttribute(string FullName, string Value, bool IsXmlns, char Quote, int StartPos);
    private readonly record struct AttributeInfo(string Name, string LocalName, string Prefix, string NamespaceUri, string Value,
        char Quote, int StartPos, bool IsDefault = false);
    private readonly record struct ElementFrame(string FullName, string LocalName, string Prefix, string NamespaceUri, int Depth,
        string XmlLang, CoreXmlSpace XmlSpace);
}

/// <exception>
/// Thrown by <see cref="XmlByteReader"/> when it reaches a construct it does not support (a DTD,
/// an entity reference, or XML 1.1). The caller re-reads the same bytes with the candidate reader.
/// </exception>
internal sealed class XmlByteReaderFallbackException : Exception
{
    public XmlByteReaderFallbackException(string message) : base(message) { }
}
