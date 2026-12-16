using System.Buffers;
using System.Text.Json;

namespace System.Text.Xml.Json;

internal sealed class QName
{
    internal QName(ReadOnlySpan<byte> bytes)
    {
        Bytes = bytes.ToArray();
        Name = Encoding.UTF8.GetString(bytes);
        int colon = Name.IndexOf(':', StringComparison.Ordinal);
        Local = colon < 0 ? Name : Name[(colon + 1)..];
        Prefix = colon < 0 ? "" : Name[..colon];
    }

    internal byte[] Bytes { get; }
    internal string Name { get; }
    internal string Local { get; }
    internal string Prefix { get; }
    internal bool Declaration => string.Equals(Prefix, "xmlns", StringComparison.Ordinal) ||
        string.Equals(Name, "xmlns", StringComparison.Ordinal);
}

/// <summary>Resolves each complete tag after collecting declarations in any attribute order.</summary>
internal sealed class XmlNamespaces
{
    internal const string Xml = "http://www.w3.org/XML/1998/namespace";
    internal const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private const string Xmlns = "http://www.w3.org/2000/xmlns/";

    private readonly List<(int Depth, string Prefix, string Uri)> _scope = [];
    private readonly HashSet<(string Local, string Uri)> _expanded = [];

    internal bool Empty => _scope.Count == 0;

    internal void Resolve(Tag tag, int depth)
    {
        foreach (TagAttribute a in tag.Attributes)
        {
            if (!a.Name.Declaration) continue;
            string prefix = a.Name.Prefix.Length == 0 ? "" : a.Name.Local;
            string uri = Encoding.UTF8.GetString(tag.Value(a));
            if (string.Equals(prefix, "xmlns", StringComparison.Ordinal) || string.Equals(uri, Xmlns, StringComparison.Ordinal) ||
                string.Equals(prefix, "xml", StringComparison.Ordinal) != string.Equals(uri, Xml, StringComparison.Ordinal) ||
                (prefix.Length != 0 && uri.Length == 0))
                throw new InvalidDataException("Invalid XML namespace binding.");
            _scope.Add((depth, prefix, uri));
        }
        tag.Namespace = Lookup(tag.Name.Prefix);
        _expanded.Clear();
        for (int i = 0; i < tag.Attributes.Count; i++)
        {
            TagAttribute a = tag.Attributes[i];
            if (a.Name.Declaration) continue;
            string ns = a.Name.Prefix.Length == 0 ? "" : Lookup(a.Name.Prefix);
            if (!_expanded.Add((a.Name.Local, ns)))
                throw new InvalidDataException("Duplicate expanded attribute name.");
            tag.Attributes[i] = a with { Namespace = ns };
        }
    }

    private string Lookup(string prefix)
    {
        if (string.Equals(prefix, "xml", StringComparison.Ordinal)) return Xml;
        for (int i = _scope.Count - 1; i >= 0; --i)
            if (string.Equals(prefix, _scope[i].Prefix, StringComparison.Ordinal)) return _scope[i].Uri;
        return prefix.Length == 0 ? "" : throw new InvalidDataException("Undeclared XML prefix.");
    }

    internal void Pop(int depth)
    {
        while (_scope.Count != 0 && _scope[^1].Depth == depth)
            _scope.RemoveAt(_scope.Count - 1);
    }
}

internal readonly record struct TagAttribute(QName Name, int Start, int Length, string Namespace)
{
    internal bool IsNil => string.Equals(Name.Local, "nil", StringComparison.Ordinal) &&
        string.Equals(Namespace, XmlNamespaces.Xsi, StringComparison.Ordinal);
}

internal sealed class Tag(int maxBytes) : IDisposable
{
    private readonly ByteStore _values = new(maxBytes);
    internal QName Name { get; private set; } = null!;
    internal string Namespace { get; set; } = "";
    internal List<TagAttribute> Attributes { get; } = [];
    internal ReadOnlySpan<byte> Value(TagAttribute a) => _values.Written.Slice(a.Start, a.Length);

    internal void Start(QName name)
    {
        Name = name;
        Attributes.Clear();
        _values.Reset();
    }

    internal void Add(QName name, ReadOnlySpan<byte> value)
    {
        Attributes.Add(new(name, _values.Length, value.Length, ""));
        _values.Append(value);
    }

    public void Dispose() => _values.Dispose();
}

internal abstract class XmlSource : TranscodeSession
{
    private Utf8XmlReaderState _state;
    private readonly Tag _tag;
    private readonly XmlNamespaces _namespaces = new();
    private readonly ByteStore _decoded;
    private readonly Dictionary<int, QName> _names = [];
    private int _depth;
    private bool _pending;
    private bool _root;
    private long _textBytes;

    protected XmlSource(XmlJsonTranscodeOptions options) : base(options)
    {
        _state = new Utf8XmlReaderState(new Utf8XmlReaderOptions
        {
            MaxDepth = options.MaxDepth,
            MaxAttributes = options.MaxAttributes,
            MaxNameLength = Math.Min(options.MaxTokenBytes, 4096),
        });
        _decoded = new ByteStore(options.MaxTokenBytes);
        _tag = new Tag(options.MaxBufferedBytes);
    }

    protected virtual bool RequireBareElement => false;
    protected abstract void Open(Tag tag);
    protected abstract void Text(ReadOnlySpan<byte> value);
    protected abstract void Close();

    private QName Name(ReadOnlySpan<byte> name)
    {
        // Cache only a bounded number of lexical names. Hash collisions
        // always fall back to byte comparisons and a fresh name.
        var hash = new HashCode();
        hash.AddBytes(name);
        int key = hash.ToHashCode();
        if (_names.TryGetValue(key, out QName? known) && name.SequenceEqual(known.Bytes)) return known;
        var qname = new QName(name);
        if (_names.Count < 256) _names[key] = qname;
        return qname;
    }

    protected ReadOnlySpan<byte> DecodeText(ReadOnlySpan<byte> raw)
    {
        _decoded.Reset();
        if (!Utf8XmlReader.TryUnescapeUtf8(raw, XmlTokenType.Text, _decoded.GetSpan(raw.Length), out int written))
            throw new InvalidDataException("Invalid XML text.");
        _decoded.Advance(written);
        return _decoded.Written;
    }

    protected override int Read(ReadOnlySpan<byte> bytes, bool final)
    {
        var reader = new Utf8XmlReader(bytes, final, _state);
        while (reader.Read())
        {
            CheckToken(reader.NameSpan.Length);
            // Text is allowed to end at a transport boundary. Count the raw bytes
            // of the entire lexical run, including entity references. Comments and
            // processing instructions are inspected for quotas even when omitted.
            _textBytes = reader.TokenType is XmlTokenType.Text or XmlTokenType.Whitespace
                ? _textBytes + reader.ValueSpan.Length : 0;
            CheckToken(Math.Max(_textBytes, reader.ValueSpan.Length));
            if (_pending && reader.TokenType != XmlTokenType.Attribute)
            {
                _namespaces.Resolve(_tag, _depth);
                Open(_tag);
                _pending = false;
            }
            if (reader.TokenType is XmlTokenType.Comment or XmlTokenType.ProcessingInstruction or XmlTokenType.XmlDeclaration)
            {
                if (_depth == 0 && RequireBareElement) throw new InvalidDataException("Unexpected markup outside the element.");
                continue;
            }
            ReadOnlySpan<byte> value = reader.ValueSpan;
            if (reader.ValueIsEscaped)
            {
                _decoded.Reset();
                if (!reader.TryCopyValueTo(_decoded.GetSpan(value.Length), out int count))
                    throw new InvalidDataException("Invalid XML text.");
                _decoded.Advance(count);
                value = _decoded.Written;
            }
            switch (reader.TokenType)
            {
                case XmlTokenType.StartElement:
                    if (_depth == 0)
                    {
                        if (_root) throw new InvalidDataException("Multiple root elements.");
                        _root = true;
                    }
                    if (++_depth > Options.MaxDepth) throw new InvalidDataException("Too many XML levels.");
                    _tag.Start(Name(reader.NameSpan));
                    if (this is SchemaInput schema && reader.InElementContent && _namespaces.Empty &&
                        _tag.Name.Prefix.Length == 0)
                    {
                        // No attributes follow this start tag. The empty scope also excludes
                        // an inherited default namespace or an undeclared prefix.
                        _tag.Namespace = "";
                        Open(_tag);
                        schema.ReadSimpleMembers(ref reader);
                    }
                    else _pending = true;
                    break;
                case XmlTokenType.Attribute:
                    _tag.Add(Name(reader.NameSpan), value);
                    break;
                case XmlTokenType.Text:
                case XmlTokenType.CData:
                case XmlTokenType.Whitespace:
                    if (_depth > 0) Text(value);
                    break;
                case XmlTokenType.EndElement:
                    Close();
                    _namespaces.Pop(_depth--);
                    break;
            }
        }
        if (final && (!_root || _depth != 0)) throw new InvalidDataException("Expected a complete XML document.");
        if (!final) _state = reader.CurrentState;
        return checked((int)reader.BytesConsumed);
    }

    public override void Dispose()
    {
        _tag.Dispose();
        _decoded.Dispose();
    }
}

internal abstract class XmlInput : XmlSource
{
    protected XmlInput(IBufferWriter<byte> sink, XmlJsonTranscodeOptions options) : base(options)
    {
        JsonOptions = new JsonWriterOptions { MaxDepth = options.JsonDepth };
        Output = new Utf8JsonWriter(sink, JsonOptions);
    }

    protected Utf8JsonWriter Output { get; }
    protected JsonWriterOptions JsonOptions { get; }
    protected override void Flush() => Output.Flush();

    public override void Dispose()
    {
        base.Dispose();
        // Success was flushed explicitly. Never retry an unsuccessful Advance.
        Output.Reset();
        Output.Dispose();
    }
}
