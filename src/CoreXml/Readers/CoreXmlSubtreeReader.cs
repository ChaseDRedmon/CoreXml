// Bounded cursor and namespace behavior adapted from .NET runtime v10.0.8
// XmlSubtreeReader.cs and XmlWrappingReader.cs, commit b82454cad0aaaae3db2cf18fbf2cccc36e201ccc.
// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See DOTNET-LICENSE.txt in this directory.

using CoreXml.Internal.Reader;

namespace CoreXml;

internal sealed partial class CoreXmlSubtreeReader : CoreXmlReader
{
    private sealed class NodeData(CoreXmlNodeType type, string localName, string prefix,
        string name, string namespaceUri, string value)
    {
        internal CoreXmlNodeType Type = type;
        internal readonly string LocalName = localName;
        internal readonly string Prefix = prefix;
        internal readonly string Name = name;
        internal readonly string NamespaceUri = namespaceUri;
        internal string Value = value;
    }

    private enum State { Initial, Interactive, Error, EndOfFile, Closed, PopNamespaceScope, ClearNsAttributes }

    private readonly CoreXmlReader _reader;
    private readonly int _initialDepth;
    private readonly int _maxDepth;
    private State _state;
    private readonly ReaderNamespaceContext _namespaces;
    private readonly List<NodeData> _nsAttributes = [];
    private int _curNsAttr = -1;
    private int _nsIncReadOffset;
    private readonly string _xmlns;
    private readonly string _xmlnsUri;
    private bool _useCurNode = true;
    private NodeData _curNode;
    private readonly NodeData _emptyNode = new(CoreXmlNodeType.None, "", "", "", "", "");

    internal CoreXmlSubtreeReader(CoreXmlReader reader)
        : this(reader, ResolveDefaultMaxDepth(reader))
    {
    }

    internal CoreXmlSubtreeReader(CoreXmlReader reader, int maxDepth)
    {
        _reader = reader;
        _initialDepth = reader.Depth;
        _maxDepth = maxDepth;
        _namespaces = new ReaderNamespaceContext(reader.NameTable);
        _xmlns = reader.NameTable.Add("xmlns");
        _xmlnsUri = reader.NameTable.Add("http://www.w3.org/2000/xmlns/");
        _curNode = _emptyNode;
    }

    private static int ResolveDefaultMaxDepth(CoreXmlReader reader)
    {
        if (reader is CoreXmlSubtreeReader parent && parent._maxDepth >= 0)
            return Math.Max(0, parent._maxDepth - parent.Depth);
        return reader.Settings is { MaxDepth: > 0 } settings
            ? Math.Max(0, settings.MaxDepth - reader.Depth)
            : -1;
    }

    private bool ParentFaultedOrClosed => _reader.ReadState is CoreXmlReadState.Error or CoreXmlReadState.Closed;
    private bool Active => _state is State.Interactive or State.PopNamespaceScope or State.ClearNsAttributes && !ParentFaultedOrClosed;
    public override CoreXmlNodeType NodeType => _useCurNode ? _curNode.Type : _reader.NodeType;
    public override string Name => _useCurNode ? _curNode.Name : _reader.Name;
    public override string LocalName => _useCurNode ? _curNode.LocalName : _reader.LocalName;
    public override string Prefix => _useCurNode ? _curNode.Prefix : _reader.Prefix;
    public override string NamespaceURI => _useCurNode ? _curNode.NamespaceUri : _reader.NamespaceURI;
    public override string Value => _useCurNode ? _curNode.Value : _reader.Value;
    public override int Depth =>
        _state is State.Initial or State.EndOfFile or State.Closed or State.Error || ParentFaultedOrClosed ? 0
        : !_useCurNode ? Math.Max(0, _reader.Depth - _initialDepth)
        : _curNsAttr < 0 ? 0 : Math.Max(0, _reader.Depth - _initialDepth) + (_curNode.Type == CoreXmlNodeType.Text ? 2 : 1);
    public override string BaseURI => _reader.BaseURI;
    public override bool IsEmptyElement => !_useCurNode && _state != State.Error && !ParentFaultedOrClosed && _reader.IsEmptyElement;
    public override bool HasValue => _useCurNode
        ? _state != State.Error && !ParentFaultedOrClosed && _curNode.Type is CoreXmlNodeType.Attribute or CoreXmlNodeType.Text
        : _state != State.Error && !ParentFaultedOrClosed && _reader.HasValue;
    public override bool IsDefault => !_useCurNode && _state != State.Error && !ParentFaultedOrClosed && _reader.IsDefault;
    public override char QuoteChar => _useCurNode || _state == State.Error || ParentFaultedOrClosed ? '"' : _reader.QuoteChar;
    public override string XmlLang => _reader.XmlLang;
    public override CoreXmlSpace XmlSpace => _reader.XmlSpace;
    public override Type ValueType => _reader.ValueType;
    // XmlWrappingReader forwards this observation, even for synthetic-only attributes.
    public override bool HasAttributes => _reader.HasAttributes;
    public override CoreXmlNameTable NameTable => _reader.NameTable;
    public override CoreXmlReaderSettings? Settings => _reader.Settings;
    public override XmlDtdMetadata? DtdMetadata => _state == State.Closed ? null : _reader.DtdMetadata;
    public override bool EOF => _state is State.EndOfFile or State.Closed;
    public override CoreXmlReadState ReadState => _reader.ReadState == CoreXmlReadState.Error
        ? CoreXmlReadState.Error
        : _state switch
        {
            State.Initial => CoreXmlReadState.Initial,
            State.Error => CoreXmlReadState.Error,
            State.EndOfFile => CoreXmlReadState.EndOfFile,
            State.Closed => CoreXmlReadState.Closed,
            _ => CoreXmlReadState.Interactive
        };
    public override int LineNumber => _useCurNode ? 0 : _reader.LineNumber;
    public override int LinePosition => _useCurNode ? 0 : _reader.LinePosition;
    public override bool HasLineInfo() => _reader.HasLineInfo();
    public override bool CanResolveEntity => _reader.CanResolveEntity;
    public override void ResolveEntity() => _reader.ResolveEntity();
    public override bool CanReadValueChunk => _reader.CanReadValueChunk;
    // Binary cursor/decoder states are not part of the admitted candidate contract.
    // The inherited binary methods explicitly throw NotSupportedException.
    public override bool CanReadBinaryContent => false;
    public override int AttributeCount => Active ? _reader.AttributeCount + _nsAttributes.Count : 0;

    public override string? GetAttribute(string name)
    {
        if (!Active) return null;
        string? value = _reader.GetAttribute(name);
        if (value is not null) return value;
        foreach (NodeData attribute in _nsAttributes)
            if (string.Equals(attribute.Name, name, StringComparison.Ordinal)) return attribute.Value;
        return null;
    }

    public override string? GetAttribute(string name, string? namespaceURI)
    {
        if (!Active) return null;
        string? value = _reader.GetAttribute(name, namespaceURI);
        if (value is not null) return value;
        foreach (NodeData attribute in _nsAttributes)
            if (string.Equals(attribute.LocalName, name, StringComparison.Ordinal) && string.Equals(namespaceURI, _xmlnsUri, StringComparison.Ordinal)) return attribute.Value;
        return null;
    }

    public override string GetAttribute(int i)
    {
        if (!Active) ThrowHelper.ThrowArgumentOutOfRangeException(nameof(i));
        int count = _reader.AttributeCount;
        if (i < count) return _reader.GetAttribute(i);
        if (i - count < _nsAttributes.Count) return _nsAttributes[i - count].Value;
        ThrowHelper.ThrowArgumentOutOfRangeException(nameof(i));
        return string.Empty;
    }

    public override bool MoveToAttribute(string name)
    {
        if (!Active) return false;
        if (_reader.MoveToAttribute(name))
        {
            _curNsAttr = -1;
            _useCurNode = false;
            return true;
        }
        for (int i = 0; i < _nsAttributes.Count; i++)
            if (string.Equals(_nsAttributes[i].Name, name, StringComparison.Ordinal)) { MoveToNsAttribute(i); return true; }
        return false;
    }

    public override bool MoveToAttribute(string name, string? ns)
    {
        if (!Active) return false;
        if (_reader.MoveToAttribute(name, ns))
        {
            _curNsAttr = -1;
            _useCurNode = false;
            return true;
        }
        for (int i = 0; i < _nsAttributes.Count; i++)
            if (string.Equals(_nsAttributes[i].LocalName, name, StringComparison.Ordinal) && string.Equals(ns, _xmlnsUri, StringComparison.Ordinal)) { MoveToNsAttribute(i); return true; }
        return false;
    }

    public override void MoveToAttribute(int i)
    {
        if (!Active) ThrowHelper.ThrowArgumentOutOfRangeException(nameof(i));
        int count = _reader.AttributeCount;
        if (i < count)
        {
            _reader.MoveToAttribute(i);
            _curNsAttr = -1;
            _useCurNode = false;
        }
        else if (i - count < _nsAttributes.Count) MoveToNsAttribute(i - count);
        else ThrowHelper.ThrowArgumentOutOfRangeException(nameof(i));
    }

    public override bool MoveToFirstAttribute()
    {
        if (!Active) return false;
        if (_reader.MoveToFirstAttribute())
        {
            // Retain the authority's synthetic-index bookkeeping on this route.
            _useCurNode = false;
            return true;
        }
        if (_nsAttributes.Count == 0) return false;
        MoveToNsAttribute(0);
        return true;
    }

    public override bool MoveToNextAttribute()
    {
        if (!Active) return false;
        if (_curNsAttr == -1 && _reader.MoveToNextAttribute()) return true;
        if (_curNsAttr + 1 >= _nsAttributes.Count) return false;
        MoveToNsAttribute(_curNsAttr + 1);
        return true;
    }

    public override bool MoveToElement()
    {
        if (!Active) return false;
        _useCurNode = false;
        if (_curNsAttr < 0) return _reader.MoveToElement();
        _curNsAttr = -1;
        return true;
    }

    public override bool ReadAttributeValue()
    {
        if (!Active) return false;
        if (!_useCurNode || _curNsAttr < 0) return _reader.ReadAttributeValue();
        if (_curNode.Type == CoreXmlNodeType.Text) return false;
        _emptyNode.Type = CoreXmlNodeType.Text;
        _emptyNode.Value = _curNode.Value;
        _curNode = _emptyNode;
        _nsIncReadOffset = 0;
        _useCurNode = true;
        return true;
    }

    public override bool Read()
    {
        if (_state == State.Initial)
        {
            _useCurNode = false;
            _state = State.Interactive;
            ProcessNamespaces();
            return true;
        }
        if (!PrepareRead()) return false;
        if (_reader.Read()) { ProcessNamespaces(); return true; }
        SetEmptyNode();
        return false;
    }

    // Scope and synthetic declarations remain visible on empty/end nodes until
    // the next advance, including after navigating their attribute values.
    private void ClearPendingNamespaces()
    {
        if (_state == State.PopNamespaceScope) _namespaces.PopScope();
        if (_state is State.PopNamespaceScope or State.ClearNsAttributes)
        {
            _nsAttributes.Clear();
            _state = State.Interactive;
        }
    }

    private bool PrepareRead()
    {
        if (!Active) return false;
        ClearPendingNamespaces();
        _curNsAttr = -1;
        _useCurNode = false;
        _reader.MoveToElement();
        if (_reader.Depth == _initialDepth &&
            (_reader.NodeType == CoreXmlNodeType.EndElement ||
             _reader.NodeType == CoreXmlNodeType.Element && _reader.IsEmptyElement))
        {
            SetEndOfFile();
            return false;
        }
        return true;
    }

    public override void Close()
    {
        if (_state == State.Closed) return;
        try
        {
            if (_state != State.EndOfFile)
            {
                _reader.MoveToElement();
                if (_reader.Depth == _initialDepth && _reader.NodeType == CoreXmlNodeType.Element && !_reader.IsEmptyElement)
                    _reader.Read();
                while (_reader.Depth > _initialDepth && _reader.Read()) { }
            }
        }
        catch { /* Close never masks the primary failure; the parent retains it. */ }
        finally
        {
            _curNsAttr = -1;
            _state = State.Closed;
            SetEmptyNode();
        }
    }

    protected override void Dispose(bool disposing)
    {
        Close();
        base.Dispose(disposing);
    }

    public override void Skip()
    {
        if (_state == State.Initial) { Read(); return; }
        if (!Active) return;
        ClearPendingNamespaces();
        _curNsAttr = -1;
        _useCurNode = false;
        _reader.MoveToElement();
        if (_reader.Depth == _initialDepth)
        {
            if (_reader.NodeType == CoreXmlNodeType.Element && !_reader.IsEmptyElement)
            {
                if (_maxDepth >= 0)
                {
                    while (_reader.Read())
                    {
                        CheckElementDepth();
                        if (_reader.Depth <= _initialDepth)
                            break;
                    }
                }
                else if (_reader.Read())
                {
                    // A nested EndElement is not the subtree boundary.
                    while (_reader.Depth > _initialDepth && _reader.ReadState == CoreXmlReadState.Interactive) _reader.Skip();
                }
            }
            SetEndOfFile();
            return;
        }
        if (_reader.NodeType == CoreXmlNodeType.Element && !_reader.IsEmptyElement)
        {
            _namespaces.PopScope();
            if (_maxDepth >= 0)
            {
                int skipDepth = _reader.Depth;
                while (_reader.Read())
                {
                    CheckElementDepth();
                    if (_reader.Depth <= skipDepth && _reader.NodeType == CoreXmlNodeType.EndElement)
                    {
                        if (!_reader.Read())
                        {
                            SetEmptyNode();
                            return;
                        }
                        ProcessNamespaces();
                        return;
                    }
                    if (_reader.Depth < skipDepth)
                    {
                        ProcessNamespaces();
                        return;
                    }
                }
                SetEmptyNode();
                return;
            }
        }
        _reader.Skip();
        if (_reader.ReadState != CoreXmlReadState.Interactive)
            SetEmptyNode();
        else
            ProcessNamespaces();
    }

    private void CheckElementDepth()
    {
        if (_reader.NodeType == CoreXmlNodeType.Element && _maxDepth >= 0 && _reader.Depth - _initialDepth >= _maxDepth)
        {
            _state = State.Error;
            SetEmptyNode();
            XmlSerializer.ThrowDepthExceeded(_reader, _maxDepth);
        }
    }

    public override object ReadContentAsObject() => ReadContent(static reader => reader.ReadContentAsObject());
    public override bool ReadContentAsBoolean() => ReadContent(static reader => reader.ReadContentAsBoolean());
    public override DateTime ReadContentAsDateTime() => ReadContent(static reader => reader.ReadContentAsDateTime());
    public override DateTimeOffset ReadContentAsDateTimeOffset() => ReadContent(static reader => reader.ReadContentAsDateTimeOffset());
    public override double ReadContentAsDouble() => ReadContent(static reader => reader.ReadContentAsDouble());
    public override float ReadContentAsFloat() => ReadContent(static reader => reader.ReadContentAsFloat());
    public override decimal ReadContentAsDecimal() => ReadContent(static reader => reader.ReadContentAsDecimal());
    public override int ReadContentAsInt() => ReadContent(static reader => reader.ReadContentAsInt());
    public override long ReadContentAsLong() => ReadContent(static reader => reader.ReadContentAsLong());
    public override string ReadContentAsString() => ReadContent(static reader => reader.ReadContentAsString());
    public override object ReadContentAs(Type returnType, ICoreXmlNamespaceResolver? namespaceResolver) =>
        ReadContent(reader => reader.ReadContentAs(returnType, namespaceResolver));

    private T ReadContent<T>(Func<CoreXmlReader, T> read)
    {
        try
        {
            InitReadContent();
            // Deliberately delegate even on a synthetic xmlns attribute/value:
            // the authority uses the parent's actual cursor, not its synthetic string.
            T result = read(_reader);
            FinishReadContent();
            return result;
        }
        catch { _state = State.Error; throw; }
    }

    private void InitReadContent()
    {
        ThrowIfReaderFailed();
        if (!Active) ThrowHelper.ThrowInvalidOperationException("The XmlReader is closed or in error state.");
    }

    protected override void ThrowIfReaderFailed()
    {
        // Use the parent's virtual failure gate, without advancing its physical
        // cursor. In particular Close must not replace its captured exception.
        if (_reader.ReadState == CoreXmlReadState.Error) _reader.ReadContentAsString();
    }

    private void FinishReadContent()
    {
        switch (NodeType)
        {
            case CoreXmlNodeType.Element: ProcessNamespaces(); break;
            case CoreXmlNodeType.EndElement: _state = State.PopNamespaceScope; break;
        }
    }

    public override int ReadValueChunk(char[] buffer, int index, int count)
    {
        if (!Active) return 0;
        return _useCurNode && _curNsAttr != -1 && _reader.CanReadValueChunk
            ? ReadNamespaceChunk(buffer, index, count)
            : _reader.ReadValueChunk(buffer, index, count);
    }

    private int ReadNamespaceChunk(char[] buffer, int index, int count)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, buffer.Length - index);
        int copied = Math.Min(count, _curNode.Value.Length - _nsIncReadOffset);
        if (copied > 0) _curNode.Value.CopyTo(_nsIncReadOffset, buffer, index, copied);
        _nsIncReadOffset += copied;
        return copied;
    }

    public override string? LookupNamespace(string prefix) => Active ? _namespaces.LookupNamespace(prefix) : null;
    internal override string? LookupNamespace(ReadOnlySpan<char> prefix) => Active ? _namespaces.LookupNamespace(prefix) : null;
    public override string? LookupPrefix(string namespaceName) => Active ? _namespaces.LookupPrefix(namespaceName) : null;
    public override IDictionary<string, string> GetNamespacesInScope(CoreXmlNamespaceScope scope) =>
        Active ? _namespaces.GetNamespacesInScope(scope) : new Dictionary<string, string>(StringComparer.Ordinal);

    private void ProcessNamespaces()
    {
        switch (_reader.NodeType)
        {
            case CoreXmlNodeType.Element:
                CheckElementDepth();
                _namespaces.PushScope();
                string prefix = _reader.Prefix;
                string ns = _reader.NamespaceURI;
                if (!string.Equals(_namespaces.LookupNamespace(prefix), ns, StringComparison.Ordinal)) AddNamespace(prefix, ns);
                if (_reader.MoveToFirstAttribute())
                {
                    do
                    {
                        prefix = _reader.Prefix;
                        ns = _reader.NamespaceURI;
                        if (ReferenceEquals(ns, _xmlnsUri))
                        {
                            if (prefix.Length == 0)
                            {
                                _namespaces.AddNamespace(string.Empty, _reader.Value);
                                RemoveNamespace(string.Empty, _xmlns);
                            }
                            else
                            {
                                prefix = _reader.LocalName;
                                _namespaces.AddNamespace(prefix, _reader.Value);
                                RemoveNamespace(_xmlns, prefix);
                            }
                        }
                        else if (prefix.Length != 0 && !string.Equals(_namespaces.LookupNamespace(prefix), ns, StringComparison.Ordinal))
                            AddNamespace(prefix, ns);
                    } while (_reader.MoveToNextAttribute());
                    _reader.MoveToElement();
                }
                if (_reader.IsEmptyElement) _state = State.PopNamespaceScope;
                break;
            case CoreXmlNodeType.EndElement:
                _state = State.PopNamespaceScope;
                break;
        }
    }

    private void AddNamespace(string prefix, string ns)
    {
        _namespaces.AddNamespace(prefix, ns);
        _nsAttributes.Add(prefix.Length == 0
            ? new NodeData(CoreXmlNodeType.Attribute, _xmlns, "", _xmlns, _xmlnsUri, ns)
            : new NodeData(CoreXmlNodeType.Attribute, prefix, _xmlns, NameTable.Add($"{_xmlns}:{prefix}"), _xmlnsUri, ns));
        _state = State.ClearNsAttributes;
        _curNsAttr = -1;
    }

    private void RemoveNamespace(string prefix, string localName)
    {
        for (int i = 0; i < _nsAttributes.Count; i++)
        {
            NodeData attribute = _nsAttributes[i];
            if (ReferenceEquals(prefix, attribute.Prefix) && ReferenceEquals(localName, attribute.LocalName))
            {
                _nsAttributes[i] = _nsAttributes[^1];
                _nsAttributes.RemoveAt(_nsAttributes.Count - 1);
                break;
            }
        }
    }

    private void MoveToNsAttribute(int index)
    {
        _reader.MoveToElement();
        _curNsAttr = index;
        _nsIncReadOffset = 0;
        _curNode = _nsAttributes[index];
        _useCurNode = true;
    }

    private void SetEndOfFile()
    {
        _state = State.EndOfFile;
        SetEmptyNode();
    }

    private void SetEmptyNode()
    {
        _emptyNode.Type = CoreXmlNodeType.None;
        _emptyNode.Value = string.Empty;
        _curNode = _emptyNode;
        _useCurNode = true;
    }
}
