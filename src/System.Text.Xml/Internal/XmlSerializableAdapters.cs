using System.Globalization;
using System.Xml;

namespace System.Text.Xml.Internal;

internal sealed class CoreXmlReaderToXmlReaderAdapter : XmlReader, IXmlNamespaceResolver, IXmlLineInfo
{
    private readonly CoreXmlReader _inner;
    private readonly XmlReaderSettings _settings;
    private readonly int _baseDepth;
    private readonly bool _isEmptyRoot;
    private XmlNameTable? _nameTable;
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
        _isEmptyRoot = inner.IsEmptyElement;
        _settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = options.MaxCharactersInDocument,
            MaxCharactersFromEntities = options.MaxCharactersFromEntities
        };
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

        return true;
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
    private readonly CoreXmlWriter _inner;
    private readonly int _maxDepth;
    private int _elementDepth;
    private bool _inAttribute;
    private bool _closed;

    public CoreXmlWriterToXmlWriterAdapter(CoreXmlWriter inner, XmlSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(options);
        _inner = inner;
        _maxDepth = options.MaxDepth;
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
        if (_elementDepth + 1 >= _maxDepth)
            ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {_maxDepth}."));
        _inner.WriteStartElement(prefix, localName, ns);
        _elementDepth++;
    }

    public override void WriteEndElement()
    {
        EnsureOpen();
        if (_elementDepth <= 0)
            ThrowHelper.ThrowInvalidOperationException("IXmlSerializable.WriteXml cannot close the containing element.");
        _inner.WriteEndElement();
        _elementDepth--;
    }

    public override void WriteFullEndElement()
    {
        EnsureOpen();
        if (_elementDepth <= 0)
            ThrowHelper.ThrowInvalidOperationException("IXmlSerializable.WriteXml cannot close the containing element.");
        _inner.WriteFullEndElement();
        _elementDepth--;
    }

    public override void WriteStartAttribute(string? prefix, string localName, string? ns)
    {
        EnsureOpen();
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
        _inner.WriteCData(text);
    }

    public override void WriteComment(string? text)
    {
        EnsureOpen();
        _inner.WriteComment(text);
    }

    public override void WriteProcessingInstruction(string name, string? text)
    {
        EnsureOpen();
        _inner.WriteProcessingInstruction(name, text);
    }

    public override void WriteEntityRef(string name) =>
        ThrowHelper.ThrowNotSupportedException("WriteEntityRef is not permitted inside IXmlSerializable.WriteXml.");

    public override void WriteCharEntity(char ch)
    {
        EnsureOpen();
        _inner.WriteCharEntity(ch);
    }

    public override void WriteWhitespace(string? ws)
    {
        EnsureOpen();
        _inner.WriteWhitespace(ws);
    }

    public override void WriteString(string? text)
    {
        EnsureOpen();
        _inner.WriteString(text);
    }

    public override void WriteSurrogateCharEntity(char lowChar, char highChar)
    {
        EnsureOpen();
        _inner.WriteSurrogateCharEntity(lowChar, highChar);
    }

    public override void WriteChars(char[] buffer, int index, int count)
    {
        EnsureOpen();
        _inner.WriteChars(buffer, index, count);
    }

    public override void WriteRaw(char[] buffer, int index, int count)
    {
        EnsureOpen();
        _inner.WriteRaw(buffer, index, count);
    }

    public override void WriteRaw(string data)
    {
        EnsureOpen();
        _inner.WriteRaw(data);
    }

    public override void WriteBase64(byte[] buffer, int index, int count)
    {
        EnsureOpen();
        _inner.WriteBase64(buffer, index, count);
    }

    public override void WriteBinHex(byte[] buffer, int index, int count)
    {
        EnsureOpen();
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
