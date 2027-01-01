using System.Buffers;
using System.Text;
using System.Text.Json;

namespace CoreXml.Json;

internal sealed class QName
{
    internal QName(ReadOnlySpan<byte> bytes)
    {
        Bytes = bytes.ToArray();
        int colonByte = bytes.IndexOf((byte)':');
        PrefixByteLength = colonByte < 0 ? 0 : colonByte;
        LocalByteOffset = colonByte < 0 ? 0 : colonByte + 1;
        Name = Encoding.UTF8.GetString(bytes);
        int colon = Name.IndexOf(':', StringComparison.Ordinal);
        Local = colon < 0 ? Name : Name[(colon + 1)..];
        Prefix = colon < 0 ? "" : Name[..colon];
    }

    internal byte[] Bytes { get; }
    internal int PrefixByteLength { get; }
    internal int LocalByteOffset { get; }
    internal ReadOnlySpan<byte> PrefixUtf8 => Bytes.AsSpan(0, PrefixByteLength);
    internal ReadOnlySpan<byte> LocalUtf8 => Bytes.AsSpan(LocalByteOffset);
    internal string Name { get; }
    internal string Local { get; }
    internal string Prefix { get; }
    internal bool Declaration => Utf8XmlNamespaceResolver.IsNamespaceDeclaration(PrefixUtf8, LocalUtf8, out _);
}

/// <summary>Resolves each complete tag after collecting declarations in any attribute order.</summary>
internal sealed class XmlNamespaces : IDisposable
{
    internal static string Xml => XmlNamespace.Xml.NamespaceName;
    internal const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";

    private readonly Utf8XmlNamespaceResolver _resolver = new();
    private Dictionary<int, (byte[] Bytes, string Value)>? _interned;

    internal bool Empty => !_resolver.HasBindings;

    internal void Push() => _resolver.PushScope();

    internal void Reset() => _resolver.Reset();

    private string Intern(ReadOnlySpan<byte> ns)
    {
        if (ns.IsEmpty) return "";
        if (ns.SequenceEqual("http://hl7.org/fhir"u8)) return FhirSchema.Namespace;
        if (ns.SequenceEqual("http://www.w3.org/1999/xhtml"u8)) return FhirSchema.Xhtml;
        if (ns.SequenceEqual("http://www.w3.org/2001/XMLSchema-instance"u8)) return Xsi;
        if (ns.SequenceEqual("http://www.w3.org/XML/1998/namespace"u8)) return Xml;

        var hash = new HashCode();
        hash.AddBytes(ns);
        int key = hash.ToHashCode();
        if (_interned is not null && _interned.TryGetValue(key, out (byte[] Bytes, string Value) cached) && ns.SequenceEqual(cached.Bytes))
            return cached.Value;

        string value = Encoding.UTF8.GetString(ns);
        _interned ??= [];
        if (_interned.Count < 64)
            _interned[key] = (ns.ToArray(), value);
        return value;
    }

    internal void Resolve(Tag tag)
    {
        if (!_resolver.HasBindings && tag.Name.PrefixByteLength == 0 && tag.Attributes.Count == 0)
        {
            tag.Namespace = "";
            return;
        }

        try
        {
            foreach (TagAttribute a in tag.Attributes)
            {
                if (!Utf8XmlNamespaceResolver.IsNamespaceDeclaration(a.Name.PrefixUtf8, a.Name.LocalUtf8, out ReadOnlySpan<byte> declaredPrefix))
                    continue;
                _resolver.Declare(declaredPrefix, tag.Value(a));
            }

            ReadOnlySpan<byte> elemNs = _resolver.LookupNamespace(tag.Name.PrefixUtf8, isAttribute: false);
            tag.Namespace = Intern(elemNs);

            _resolver.BeginAttributeCheck();
            for (int i = 0; i < tag.Attributes.Count; i++)
            {
                TagAttribute a = tag.Attributes[i];
                if (a.Name.Declaration) continue;
                ReadOnlySpan<byte> attrNs = _resolver.LookupNamespace(a.Name.PrefixUtf8, isAttribute: true);
                _resolver.AddExpandedAttribute(attrNs, a.Name.LocalUtf8);
                tag.Attributes[i] = a with { Namespace = Intern(attrNs) };
            }
        }
        catch (FormatException)
        {
            ThrowInvalidNamespace();
        }
    }

    [System.Diagnostics.CodeAnalysis.DoesNotReturn]
    private static void ThrowInvalidNamespace() =>
        throw new InvalidDataException("Invalid XML namespace declaration or attribute.");

    internal void Pop() => _resolver.PopScope();

    public void Dispose() => _resolver.Dispose();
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

    internal void Reset()
    {
        Name = null!;
        Namespace = "";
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
    private readonly Utf8XmlReaderOptions _readerOptions;
    private Utf8XmlReaderState _state;
    private readonly Tag _tag;
    private readonly XmlNamespaces _namespaces = new();
    private readonly ByteStore _decoded;
    private Dictionary<int, QName>? _names;
    private int _depth;
    private bool _pending;
    private bool _root;
    private long _textBytes;

    protected XmlSource(XmlJsonTranscodeOptions options) : base(options)
    {
        _readerOptions = new Utf8XmlReaderOptions
        {
            MaxDepth = options.MaxDepth,
            MaxAttributes = options.MaxAttributes,
            MaxNameLength = Math.Min(options.MaxTokenBytes, 4096),
        };
        _state = new Utf8XmlReaderState(_readerOptions);
        _decoded = new ByteStore(options.MaxTokenBytes);
        _tag = new Tag(options.MaxBufferedBytes);
    }

    protected void ResetSource()
    {
        _state = new Utf8XmlReaderState(_readerOptions);
        _namespaces.Reset();
        _tag.Reset();
        _decoded.Reset();
        _depth = 0;
        _pending = false;
        _root = false;
        _textBytes = 0;
    }

    protected virtual BoundedWriter? BoundedSink => null;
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
        if (_names is not null && _names.TryGetValue(key, out QName? known) && name.SequenceEqual(known.Bytes)) return known;
        var qname = new QName(name);
        _names ??= [];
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
        try
        {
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
                    _namespaces.Resolve(_tag);
                    Open(_tag);
                    _pending = false;
                }
                if (reader.TokenType is XmlTokenType.Comment or XmlTokenType.ProcessingInstruction or XmlTokenType.XmlDeclaration)
                {
                    if (reader.TokenType == XmlTokenType.XmlDeclaration && IsXml11DeclarationData(reader.ValueSpan))
                        throw new InvalidDataException("XML 1.1 declarations are not supported.");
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
                        _namespaces.Push();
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
                        _namespaces.Pop();
                        _depth--;
                        break;
                }
            }
            if (final && (!_root || _depth != 0)) throw new InvalidDataException("Expected a complete XML document.");
            if (!final) _state = reader.CurrentState;
            return checked((int)reader.BytesConsumed);
        }
        catch (Exception ex) when (IsNormalizedXmlSourceException(ex))
        {
            throw TranslateXmlSourceException(ex);
        }
    }

    private bool IsNormalizedXmlSourceException(Exception ex) =>
        ex is XmlProcessingException
            or FormatException
            or DecoderFallbackException
            or OverflowException
            or (ArgumentException and not ArgumentNullException)
            or (InvalidOperationException and not ObjectDisposedException) &&
        !ReferenceEquals(ex, BoundedSink?.SinkException);

    private static InvalidDataException TranslateXmlSourceException(Exception ex) =>
        ex switch
        {
            XmlProcessingException => new InvalidDataException("Malformed XML input or XML limit exceeded."),
            FormatException or DecoderFallbackException or OverflowException => new InvalidDataException("Invalid XML value or encoding."),
            ArgumentException => new InvalidDataException("Invalid XML name or character for JSON output."),
            _ => new InvalidDataException("XML transcoding exceeds configured limits or violates wire constraints."),
        };

    private static bool IsXml11DeclarationData(ReadOnlySpan<byte> data)
    {
        if (!data.StartsWith("version"u8))
            return false;
        int i = 7;
        while (i < data.Length && data[i] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            i++;
        if (i >= data.Length || data[i] != (byte)'=')
            return false;
        i++;
        while (i < data.Length && data[i] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            i++;
        if (i + 4 >= data.Length)
            return false;
        byte q = data[i];
        if (q is not ((byte)'"' or (byte)'\''))
            return false;
        return data[i + 1] == (byte)'1' && data[i + 2] == (byte)'.' && data[i + 3] == (byte)'1' && data[i + 4] == q;
    }

    public override void Dispose()
    {
        try
        {
            _namespaces.Dispose();
        }
        finally
        {
            try
            {
                _tag.Dispose();
            }
            finally
            {
                _decoded.Dispose();
            }
        }
    }
}

internal abstract class XmlInput : XmlSource
{
    protected XmlInput(IBufferWriter<byte> sink, XmlJsonTranscodeOptions options) : base(options)
    {
        BoundedSink = sink as BoundedWriter;
        JsonOptions = new JsonWriterOptions { MaxDepth = options.JsonDepth };
        Output = new Utf8JsonWriter(sink, JsonOptions);
    }

    protected override BoundedWriter? BoundedSink { get; }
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
