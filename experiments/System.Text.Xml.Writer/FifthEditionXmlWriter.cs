using System.Buffers;
using System.Text;
using System.Xml;
using System.Text.Xml.Internal;

namespace System.Text.Xml.Experimental.Writer;

/// <summary>Namespace-free experimental adapter. The sink is borrowed; failures are terminal.</summary>
internal sealed class FifthEditionXmlWriter : XmlWriter
{
    private readonly Utf8XmlWriter _writer;
    private readonly int _maxNameLength, _maxAttributes, _maxDocumentBytes;
    private readonly HashSet<string> _attributes = new(StringComparer.Ordinal);
    private StringBuilder? _value;
    private string? _attribute;
    private int _stagedCharacters, _depth;
    private bool _startOpen, _busy, _closed, _failed;
    private WriteState _state = WriteState.Start;

    public FifthEditionXmlWriter(IBufferWriter<byte> sink, int maxDepth = 64,
        int maxNameLength = 256, int maxAttributes = 64, int maxDocumentBytes = 1048576)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxAttributes);
        ArgumentNullException.ThrowIfNull(sink);
        _writer = new Utf8XmlWriter(new FencedSink(this, sink), maxDepth, maxNameLength, maxAttributes,
            maxDocumentBytes, namespaceMode: false, lexicalMode: true);
        _maxNameLength = maxNameLength;
        _maxAttributes = maxAttributes;
        _maxDocumentBytes = maxDocumentBytes;
    }

    public override WriteState WriteState => _closed ? WriteState.Closed : _failed ? WriteState.Error : _state;
    public override string XmlLang => string.Empty;
    public override XmlSpace XmlSpace => XmlSpace.None;

    private void Run(Action action)
    {
        if (_busy) _failed = true;
        if (_closed || _failed)
            throw new InvalidOperationException("The writer is closed, faulted or active in a sink callback.");
        _busy = true;
        try
        {
            action();
            if (_failed) throw new InvalidOperationException("A sink callback attempted to reenter the writer.");
        }
        catch { _failed = true; ClearAttribute(); throw; }
        finally { _busy = false; }
    }

    private void CheckSink()
    {
        if (_failed || _closed)
            throw new InvalidOperationException("A sink callback attempted to reenter the writer.");
    }

    // Check on both sides: a callback may catch a nested operation's rejection.
    // Already completed advances remain visible, but no later sink call is allowed.
    private sealed class FencedSink(FifthEditionXmlWriter owner, IBufferWriter<byte> sink) : IBufferWriter<byte>
    {
        public Span<byte> GetSpan(int sizeHint = 0)
        {
            owner.CheckSink();
            Span<byte> result = sink.GetSpan(sizeHint);
            owner.CheckSink();
            return result;
        }

        public Memory<byte> GetMemory(int sizeHint = 0)
        {
            owner.CheckSink();
            Memory<byte> result = sink.GetMemory(sizeHint);
            owner.CheckSink();
            return result;
        }

        public void Advance(int count)
        {
            owner.CheckSink();
            sink.Advance(count);
            owner.CheckSink();
        }
    }

    private void ClearAttribute() { _attribute = null; _value = null; }
    private void NoAttribute()
    {
        if (_attribute is not null) throw new InvalidOperationException("An attribute is still open.");
    }

    private void Name(string? prefix, string localName, string? ns, bool attribute)
    {
        if (!string.IsNullOrEmpty(prefix) || !string.IsNullOrEmpty(ns))
            throw new NotSupportedException("Namespaces are not supported.");
        ArgumentNullException.ThrowIfNull(localName);
        if (localName.Length == 0 || localName.Length > _maxNameLength || localName.Contains(':'))
            throw new ArgumentException("A bounded, unqualified NCName is required.", nameof(localName));
        if (attribute && localName == "xmlns") throw new NotSupportedException("Namespace declarations are not supported.");
        // Attribute events are buffered, so validate the name before accepting value fragments.
        if (attribute)
            for (int i = 0; i < localName.Length; i++)
            {
                bool first = i == 0;
                int scalar = char.ConvertToUtf32(localName, i);
                if (!(first ? XmlNameCharacters.IsStart(scalar) : XmlNameCharacters.IsCharacter(scalar)))
                    throw new ArgumentException("Invalid XML attribute name.", nameof(localName));
                if (scalar > char.MaxValue) i++;
            }
    }

    public override void WriteStartElement(string? prefix, string localName, string? ns) => Run(() =>
    {
        NoAttribute();
        Name(prefix, localName, ns, false);
        _writer.StartElement(localName);
        _depth++;
        _attributes.Clear();
        _stagedCharacters = 0;
        _startOpen = true;
        _state = WriteState.Element;
    });

    private void End(bool full) => Run(() =>
    {
        NoAttribute();
        if (full) _writer.Text(string.Empty);
        _writer.EndElement();
        _depth--;
        _startOpen = false;
        _state = WriteState.Content;
    });
    public override void WriteEndElement() => End(false);
    public override void WriteFullEndElement() => End(true);

    public override void WriteStartAttribute(string? prefix, string localName, string? ns) => Run(() =>
    {
        NoAttribute();
        Name(prefix, localName, ns, true);
        if (!_startOpen) throw new InvalidOperationException("Attributes require an open start tag.");
        if (_attributes.Count == _maxAttributes || !_attributes.Add(localName))
            throw new ArgumentException("Duplicate attribute or attribute quota exceeded.", nameof(localName));
        Reserve(localName.Length);
        _attribute = localName;
        _value = new StringBuilder();
        _state = WriteState.Attribute;
    });

    private void Reserve(int count)
    {
        // One shared UTF-16 staging budget per tag, not one document budget per attribute.
        if (count > _maxDocumentBytes - _stagedCharacters)
            throw new InvalidOperationException("Attribute staging quota exceeded.");
        _stagedCharacters += count;
    }

    public override void WriteEndAttribute() => Run(() =>
    {
        if (_attribute is null) throw new InvalidOperationException("No attribute is open.");
        _writer.Attribute(_attribute, _value!.ToString());
        ClearAttribute();
        _state = WriteState.Element;
    });

    private void Text(string? text)
    {
        text ??= string.Empty;
        if (_attribute is not null)
        {
            Reserve(text.Length);
            _value!.Append(text);
        }
        else
        {
            _writer.Text(text);
            _startOpen = false;
            _state = WriteState.Content;
        }
    }
    public override void WriteString(string? text) => Run(() => Text(text));
    public override void WriteChars(char[] buffer, int index, int count) => Run(() =>
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        if (index > buffer.Length - count) throw new ArgumentOutOfRangeException(nameof(count));
        if (count > _maxDocumentBytes || (_attribute is not null && count > _maxDocumentBytes - _stagedCharacters))
            throw new InvalidOperationException("Character buffer exceeds the document or staging quota.");
        Text(new string(buffer, index, count));
    });
    public override void WriteWhitespace(string? ws) => Run(() =>
    {
        ws ??= string.Empty;
        foreach (char c in ws)
            if (c is not (' ' or '\t' or '\r' or '\n')) throw new ArgumentException("XML whitespace required.", nameof(ws));
        Text(ws);
    });

    private void Lexical(Action action) => Run(() =>
    {
        NoAttribute();
        action();
        _startOpen = false;
        _state = _depth == 0 ? WriteState.Prolog : WriteState.Content;
    });
    public override void WriteComment(string? text) => Lexical(() => _writer.Comment(text ?? string.Empty));
    public override void WriteCData(string? text) => Lexical(() => _writer.CData(text ?? string.Empty));
    public override void WriteProcessingInstruction(string name, string? text) => Lexical(() =>
    {
        Name(null, name, null, false);
        _writer.ProcessingInstruction(name, text ?? string.Empty);
    });

    public override void Flush() => Run(() => { });
    public override void Close()
    {
        if (_closed) return;
        if (_busy)
        {
            _failed = true;
            throw new InvalidOperationException("Cannot close during a sink callback.");
        }
        if (_failed) { ClearAttribute(); _closed = true; return; }
        try { Run(() => { NoAttribute(); _writer.Complete(); }); }
        finally { ClearAttribute(); _closed = true; }
    }

    private void Unsupported() => Run(() => throw new NotSupportedException("Operation is outside the experimental writer contract."));
    public override string? LookupPrefix(string ns)
    {
        Run(() => throw new NotSupportedException("Namespace lookup is not supported."));
        return null;
    }
    public override void WriteStartDocument() => Unsupported();
    public override void WriteStartDocument(bool standalone) => Unsupported();
    public override void WriteEndDocument() => Unsupported();
    public override void WriteDocType(string name, string? pubid, string? sysid, string? subset) => Unsupported();
    public override void WriteEntityRef(string name) => Unsupported();
    public override void WriteCharEntity(char ch) => Unsupported();
    public override void WriteSurrogateCharEntity(char lowChar, char highChar) => Unsupported();
    public override void WriteRaw(string data) => Unsupported();
    public override void WriteRaw(char[] buffer, int index, int count) => Unsupported();
    public override void WriteBase64(byte[] buffer, int index, int count) => Unsupported();
    public override void WriteBinHex(byte[] buffer, int index, int count) => Unsupported();
    public override void WriteName(string name) => Unsupported();
    public override void WriteNmToken(string name) => Unsupported();
    public override void WriteQualifiedName(string localName, string? ns) => Unsupported();
}
