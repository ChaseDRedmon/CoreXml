using System.Globalization;
using System.Xml;

namespace CoreXml.Internal;

internal sealed class CoreXmlReaderToXmlReaderAdapter : XmlReader, IXmlNamespaceResolver, IXmlLineInfo
{
    private const long DefaultMaxCharactersInDocument = 16L * 1024 * 1024;
    private const long DefaultMaxCharactersFromEntities = 1024L * 1024;

    private readonly CoreXmlReader _inner;
    private readonly XmlReaderSettings _settings;
    private readonly int _baseDepth;
    private readonly int _maxDepth;
    private readonly long _maxCharacters;
    private readonly bool _isEmptyRoot;
    private XmlNameTable? _nameTable;
    private long _readCharacters;
    private bool _onRootStart = true;
    private bool _finishedRoot;
    private bool _eof;
    private bool _closed;

    public CoreXmlReaderToXmlReaderAdapter(CoreXmlReader inner, XmlSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(options);
        if (inner.NodeType != CoreXmlNodeType.Element)
            ThrowHelper.ThrowInvalidOperationException("IXmlSerializable bridge requires the reader to be positioned on an element.");
        _inner = inner;
        _baseDepth = inner.Depth;
        _maxDepth = Math.Max(0, options.MaxDepth - XmlSerializer.GetCurrentConverterReadDepth());
        _maxCharacters = options.MaxCharactersInDocument > 0 ? options.MaxCharactersInDocument : DefaultMaxCharactersInDocument;
        long maxEntityChars = options.MaxCharactersFromEntities > 0 ? options.MaxCharactersFromEntities : DefaultMaxCharactersFromEntities;
        _isEmptyRoot = inner.IsEmptyElement;
        _settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = _maxCharacters,
            MaxCharactersFromEntities = maxEntityChars
        };
        EnforceCurrentNodeQuotas();
    }

    private bool IsInactive => _eof || _closed;

    public override XmlReaderSettings Settings => _settings;

    private string Atomize(string value) => value.Length == 0 ? string.Empty : NameTable.Add(value);

    public override XmlNodeType NodeType => IsInactive ? XmlNodeType.None : MapNodeType(_inner.NodeType);
    public override string Name => IsInactive ? string.Empty : Atomize(_inner.Name);
    public override string LocalName => IsInactive ? string.Empty : Atomize(_inner.LocalName);
    public override string NamespaceURI => IsInactive ? string.Empty : Atomize(_inner.NamespaceURI);
    public override string Prefix => IsInactive ? string.Empty : Atomize(_inner.Prefix);
    public override string Value => IsInactive ? string.Empty : _inner.Value;
    public override int Depth => IsInactive ? 0 : Math.Max(0, _inner.Depth - _baseDepth);
    public override string BaseURI => IsInactive ? string.Empty : _inner.BaseURI;
    public override bool IsEmptyElement => !IsInactive && _inner.IsEmptyElement;
    public override bool IsDefault => !IsInactive && _inner.IsDefault;
    public override char QuoteChar => IsInactive ? '"' : _inner.QuoteChar;
    public override XmlSpace XmlSpace => IsInactive ? XmlSpace.None : MapXmlSpace(_inner.XmlSpace);
    public override string XmlLang => IsInactive ? string.Empty : _inner.XmlLang;
    public override int AttributeCount => IsInactive ? 0 : _inner.AttributeCount;
    public override bool EOF => _eof;
    public override ReadState ReadState => _closed ? ReadState.Closed : _eof ? ReadState.EndOfFile : MapReadState(_inner.ReadState);
    public override XmlNameTable NameTable => _nameTable ??= new NameTable();
    public override bool CanResolveEntity => false;

    public override string? GetAttribute(string name) => IsInactive ? null : _inner.GetAttribute(name);
    public override string? GetAttribute(string name, string? namespaceURI) => IsInactive ? null : _inner.GetAttribute(name, namespaceURI);
    public override string GetAttribute(int i)
    {
        if (IsInactive) ThrowHelper.ThrowArgumentOutOfRangeException(nameof(i));
        return _inner.GetAttribute(i);
    }

    public override bool MoveToAttribute(string name) => !IsInactive && _inner.MoveToAttribute(name);
    public override bool MoveToAttribute(string name, string? ns) => !IsInactive && _inner.MoveToAttribute(name, ns);
    public override void MoveToAttribute(int i)
    {
        if (IsInactive) ThrowHelper.ThrowArgumentOutOfRangeException(nameof(i));
        _inner.MoveToAttribute(i);
    }
    public override bool MoveToFirstAttribute() => !IsInactive && _inner.MoveToFirstAttribute();
    public override bool MoveToNextAttribute() => !IsInactive && _inner.MoveToNextAttribute();
    public override bool MoveToElement() => !IsInactive && _inner.MoveToElement();
    public override bool ReadAttributeValue() => !IsInactive && _inner.ReadAttributeValue();

    public override bool Read()
    {
        if (_eof || _closed)
            return false;

        if (_onRootStart && _isEmptyRoot)
        {
            _onRootStart = false;
            _inner.Read();
            XmlSerializer.ThrowIfReaderFailed(_inner);
            _eof = true;
            return false;
        }

        if (_finishedRoot)
        {
            _inner.Read();
            XmlSerializer.ThrowIfReaderFailed(_inner);
            _eof = true;
            return false;
        }

        _onRootStart = false;
        if (!_inner.Read())
        {
            XmlSerializer.ThrowIfReaderFailed(_inner);
            _eof = true;
            return false;
        }

        XmlSerializer.ThrowIfReaderFailed(_inner);

        if (_inner.NodeType is CoreXmlNodeType.DocumentType or CoreXmlNodeType.EntityReference)
            ThrowHelper.ThrowXmlProcessingException("DTD and entity references are prohibited in IXmlSerializable bridge.");

        if (_inner.Depth < _baseDepth)
        {
            _eof = true;
            return false;
        }

        if (_inner.Depth == _baseDepth && _inner.NodeType == CoreXmlNodeType.EndElement)
            _finishedRoot = true;

        EnforceCurrentNodeQuotas();
        return true;
    }

    private void EnforceCurrentNodeQuotas()
    {
        switch (_inner.NodeType)
        {
            case CoreXmlNodeType.Element:
                if (_inner.Depth - _baseDepth >= _maxDepth)
                    XmlSerializer.ThrowDepthExceeded(_inner, _maxDepth);
                AccountReadCharacters(_inner.Name.Length);
                if (_inner.HasAttributes && _inner.MoveToFirstAttribute())
                {
                    try
                    {
                        do
                        {
                            AccountReadCharacters((long)_inner.Name.Length + _inner.Value.Length);
                        }
                        while (_inner.MoveToNextAttribute());
                    }
                    finally
                    {
                        _inner.MoveToElement();
                    }
                }
                break;
            case CoreXmlNodeType.Text:
            case CoreXmlNodeType.CDATA:
            case CoreXmlNodeType.Whitespace:
            case CoreXmlNodeType.SignificantWhitespace:
            case CoreXmlNodeType.Comment:
                AccountReadCharacters(_inner.Value.Length);
                break;
            case CoreXmlNodeType.ProcessingInstruction:
                AccountReadCharacters((long)_inner.Name.Length + _inner.Value.Length);
                break;
        }
    }

    private void AccountReadCharacters(long count)
    {
        if (count <= 0) return;
        _readCharacters = _readCharacters > long.MaxValue - count ? long.MaxValue : _readCharacters + count;
        if (_readCharacters > _maxCharacters)
            ThrowHelper.ThrowXmlProcessingException("XML document exceeds maximum character limit.");
    }

    public override string? LookupNamespace(string prefix) => IsInactive ? null : _inner.LookupNamespace(prefix);

    public override void ResolveEntity() =>
        ThrowHelper.ThrowInvalidOperationException("Entity resolution is prohibited in IXmlSerializable bridge.");

    public override void Close() => _closed = true;

    protected override void Dispose(bool disposing)
    {
        // Never close or dispose the caller-owned CoreXmlReader.
        _closed = true;
        base.Dispose(disposing);
    }

    public IDictionary<string, string> GetNamespacesInScope(XmlNamespaceScope scope) =>
        IsInactive
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : _inner.GetNamespacesInScope(scope switch
            {
                XmlNamespaceScope.All => CoreXmlNamespaceScope.All,
                XmlNamespaceScope.ExcludeXml => CoreXmlNamespaceScope.ExcludeXml,
                _ => CoreXmlNamespaceScope.Local
            });

    public string? LookupPrefix(string namespaceName) => IsInactive ? null : _inner.LookupPrefix(namespaceName);

    public bool HasLineInfo() => !IsInactive && _inner.HasLineInfo();
    public int LineNumber => IsInactive ? 0 : _inner.LineNumber;
    public int LinePosition => IsInactive ? 0 : _inner.LinePosition;

    private static XmlNodeType MapNodeType(CoreXmlNodeType type) => type switch
    {
        CoreXmlNodeType.None => XmlNodeType.None,
        CoreXmlNodeType.Element => XmlNodeType.Element,
        CoreXmlNodeType.Attribute => XmlNodeType.Attribute,
        CoreXmlNodeType.Text => XmlNodeType.Text,
        CoreXmlNodeType.CDATA => XmlNodeType.CDATA,
        CoreXmlNodeType.EntityReference => XmlNodeType.EntityReference,
        CoreXmlNodeType.ProcessingInstruction => XmlNodeType.ProcessingInstruction,
        CoreXmlNodeType.Comment => XmlNodeType.Comment,
        CoreXmlNodeType.DocumentType => XmlNodeType.DocumentType,
        CoreXmlNodeType.Whitespace => XmlNodeType.Whitespace,
        CoreXmlNodeType.SignificantWhitespace => XmlNodeType.SignificantWhitespace,
        CoreXmlNodeType.EndElement => XmlNodeType.EndElement,
        CoreXmlNodeType.EndEntity => XmlNodeType.EndEntity,
        CoreXmlNodeType.XmlDeclaration => XmlNodeType.XmlDeclaration,
        _ => XmlNodeType.None
    };

    private static ReadState MapReadState(CoreXmlReadState state) => state switch
    {
        CoreXmlReadState.Initial => ReadState.Initial,
        CoreXmlReadState.Interactive => ReadState.Interactive,
        CoreXmlReadState.Error => ReadState.Error,
        CoreXmlReadState.EndOfFile => ReadState.EndOfFile,
        CoreXmlReadState.Closed => ReadState.Closed,
        _ => ReadState.Interactive
    };

    private static XmlSpace MapXmlSpace(CoreXmlSpace space) => space switch
    {
        CoreXmlSpace.Default => XmlSpace.Default,
        CoreXmlSpace.Preserve => XmlSpace.Preserve,
        _ => XmlSpace.None
    };
}

internal sealed class CoreXmlWriterToXmlWriterAdapter : XmlWriter
{
    private const long DefaultMaxCharactersInDocument = 16L * 1024 * 1024;

    private readonly CoreXmlWriter _inner;
    private readonly int _maxDepth;
    private readonly int _baseDepth;
    private readonly long _maxCharacters;
    private long _writtenCharacters;
    private int _elementDepth;
    private bool _inAttribute;
    private bool _closed;

    public CoreXmlWriterToXmlWriterAdapter(CoreXmlWriter inner, XmlSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(options);
        _inner = inner;
        _maxDepth = options.MaxDepth;
        _baseDepth = XmlSerializer.GetCurrentConverterWriteDepth();
        _maxCharacters = options.MaxCharactersInDocument > 0 ? options.MaxCharactersInDocument : DefaultMaxCharactersInDocument;
    }

    private static int SafeLength(string? value) => value?.Length ?? 0;

    private void AccountWrittenCharacters(long count)
    {
        if (count <= 0) return;
        _writtenCharacters = _writtenCharacters > long.MaxValue - count ? long.MaxValue : _writtenCharacters + count;
        if (_writtenCharacters > _maxCharacters)
            ThrowHelper.ThrowXmlProcessingException("XML document exceeds maximum character limit.");
    }

    public void VerifyBalanced()
    {
        if (_elementDepth != 0 || _inAttribute)
            ThrowHelper.ThrowXmlProcessingException("IXmlSerializable.WriteXml left an unclosed XML element or attribute.");
    }

    private void EnsureOpen()
    {
        if (_closed)
            ThrowHelper.ThrowInvalidOperationException("The XML writer adapter is closed.");
    }

    public override WriteState WriteState => _closed
        ? WriteState.Closed
        : _inner.WriteState switch
        {
            CoreXmlWriteState.Start => WriteState.Start,
            CoreXmlWriteState.Prolog => WriteState.Prolog,
            CoreXmlWriteState.Element => WriteState.Element,
            CoreXmlWriteState.Attribute => WriteState.Attribute,
            CoreXmlWriteState.Content => WriteState.Content,
            CoreXmlWriteState.Closed => WriteState.Closed,
            _ => WriteState.Error
        };

    public override void WriteStartDocument() =>
        ThrowHelper.ThrowNotSupportedException("WriteStartDocument is not permitted inside IXmlSerializable.WriteXml.");

    public override void WriteStartDocument(bool standalone) =>
        ThrowHelper.ThrowNotSupportedException("WriteStartDocument is not permitted inside IXmlSerializable.WriteXml.");

    public override void WriteEndDocument() =>
        ThrowHelper.ThrowNotSupportedException("WriteEndDocument is not permitted inside IXmlSerializable.WriteXml.");

    public override void WriteDocType(string name, string? pubid, string? sysid, string? subset) =>
        ThrowHelper.ThrowNotSupportedException("WriteDocType is not permitted inside IXmlSerializable.WriteXml.");

    public override void WriteStartElement(string? prefix, string localName, string? ns)
    {
        EnsureOpen();
        if (_baseDepth + _elementDepth + 1 >= _maxDepth)
            throw new XmlProcessingException(
                string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {_maxDepth}."),
                XmlProcessingFailureKind.MaxDepthExceeded);
        AccountWrittenCharacters((long)SafeLength(prefix) + SafeLength(localName) + SafeLength(ns) + 2);
        _inner.WriteStartElement(prefix, localName, ns);
        _elementDepth++;
    }

    public override void WriteEndElement()
    {
        EnsureOpen();
        if (_elementDepth <= 0)
            ThrowHelper.ThrowInvalidOperationException("IXmlSerializable.WriteXml cannot close the containing element.");
        AccountWrittenCharacters(3);
        _inner.WriteEndElement();
        _elementDepth--;
    }

    public override void WriteFullEndElement()
    {
        EnsureOpen();
        if (_elementDepth <= 0)
            ThrowHelper.ThrowInvalidOperationException("IXmlSerializable.WriteXml cannot close the containing element.");
        AccountWrittenCharacters(3);
        _inner.WriteFullEndElement();
        _elementDepth--;
    }

    public override void WriteStartAttribute(string? prefix, string localName, string? ns)
    {
        EnsureOpen();
        AccountWrittenCharacters((long)SafeLength(prefix) + SafeLength(localName) + SafeLength(ns) + 3);
        _inner.WriteStartAttribute(prefix, localName, ns);
        _inAttribute = true;
    }

    public override void WriteEndAttribute()
    {
        EnsureOpen();
        if (!_inAttribute)
            ThrowHelper.ThrowInvalidOperationException("No XML attribute is open.");
        _inner.WriteEndAttribute();
        _inAttribute = false;
    }

    public override void WriteCData(string? text)
    {
        EnsureOpen();
        AccountWrittenCharacters((text?.Length ?? 0) + 12L);
        _inner.WriteCData(text);
    }

    public override void WriteComment(string? text)
    {
        EnsureOpen();
        AccountWrittenCharacters((text?.Length ?? 0) + 7L);
        _inner.WriteComment(text);
    }

    public override void WriteProcessingInstruction(string name, string? text)
    {
        EnsureOpen();
        AccountWrittenCharacters((long)SafeLength(name) + SafeLength(text) + 4);
        _inner.WriteProcessingInstruction(name, text);
    }

    public override void WriteEntityRef(string name) =>
        ThrowHelper.ThrowNotSupportedException("WriteEntityRef is not permitted inside IXmlSerializable.WriteXml.");

    public override void WriteCharEntity(char ch)
    {
        EnsureOpen();
        AccountWrittenCharacters(1);
        _inner.WriteCharEntity(ch);
    }

    public override void WriteWhitespace(string? ws)
    {
        EnsureOpen();
        AccountWrittenCharacters(ws?.Length ?? 0);
        _inner.WriteWhitespace(ws);
    }

    public override void WriteString(string? text)
    {
        EnsureOpen();
        AccountWrittenCharacters(text?.Length ?? 0);
        _inner.WriteString(text);
    }

    public override void WriteSurrogateCharEntity(char lowChar, char highChar)
    {
        EnsureOpen();
        AccountWrittenCharacters(2);
        _inner.WriteSurrogateCharEntity(lowChar, highChar);
    }

    public override void WriteChars(char[] buffer, int index, int count)
    {
        EnsureOpen();
        if (count > 0) AccountWrittenCharacters(count);
        _inner.WriteChars(buffer, index, count);
    }

    public override void WriteRaw(char[] buffer, int index, int count)
    {
        EnsureOpen();
        if (count > 0) AccountWrittenCharacters(count);
        _inner.WriteRaw(buffer, index, count);
    }

    public override void WriteRaw(string data)
    {
        EnsureOpen();
        AccountWrittenCharacters(SafeLength(data));
        _inner.WriteRaw(data);
    }

    public override void WriteBase64(byte[] buffer, int index, int count)
    {
        EnsureOpen();
        if (count > 0) AccountWrittenCharacters(((long)count + 2) / 3 * 4);
        _inner.WriteBase64(buffer, index, count);
    }

    public override void WriteBinHex(byte[] buffer, int index, int count)
    {
        EnsureOpen();
        if (count > 0) AccountWrittenCharacters((long)count * 2);
        _inner.WriteBinHex(buffer, index, count);
    }

    public override void Flush()
    {
        EnsureOpen();
        _inner.Flush();
    }

    public override string? LookupPrefix(string ns) => _closed ? null : _inner.LookupPrefix(ns);

    public override void Close() => _closed = true;

    protected override void Dispose(bool disposing)
    {
        // Never close or dispose the caller-owned CoreXmlWriter.
        _closed = true;
        base.Dispose(disposing);
    }
}
