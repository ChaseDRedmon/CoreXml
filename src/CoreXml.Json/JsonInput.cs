using System.Buffers;
using System.Text;
using System.Text.Json;
using System.Text.Unicode;
using CoreXml.Internal;
using CoreXml.Serialization.Metadata;

namespace CoreXml.Json;

internal abstract class JsonSource : TranscodeSession
{
    protected JsonReaderState State { get; set; }
    private readonly ByteStore _decoded;
    protected BoundedWriter? BoundedSink { get; }

    protected JsonSource(IBufferWriter<byte> sink, XmlJsonTranscodeOptions options) : base(options)
    {
        BoundedSink = sink as BoundedWriter;
        State = new JsonReaderState(new JsonReaderOptions { MaxDepth = options.JsonDepth });
        _decoded = new ByteStore(options.MaxTokenBytes);
        Output = new Utf8XmlWriter(sink, new XmlWriterOptions
        {
            NamespaceMode = true,
            MaxNameLength = 4096,
            MaxDepth = options.MaxDepth,
            MaxAttributes = options.MaxAttributes,
            MaxDocumentBytes = options.MaxDocumentBytes,
        });
    }

    protected bool IsNormalizedInputException(Exception ex) =>
        ex is JsonException
            or FormatException
            or DecoderFallbackException
            or OverflowException &&
        !ReferenceEquals(ex, BoundedSink?.SinkException);

    protected static InvalidDataException TranslateInputException(Exception ex) =>
        ex is JsonException
            ? new InvalidDataException("Malformed JSON input.")
            : new InvalidDataException("Invalid JSON or UTF-8 input.");

    protected bool IsWriterValidationException(Exception ex) =>
        ex is (ArgumentException and not ArgumentNullException)
            or (InvalidOperationException and not ObjectDisposedException)
            or XmlProcessingException &&
        !ReferenceEquals(ex, BoundedSink?.SinkException);

    protected static InvalidDataException TranslateWriterException(Exception ex) =>
        ex is ArgumentException
            ? new InvalidDataException("Invalid XML character or name in JSON input.")
            : new InvalidDataException("XML output exceeds configured limits or violates XML constraints.");

    protected Utf8XmlWriter Output { get; }

    protected override bool CanFinishToken(ReadOnlySpan<byte> pending, int copied) =>
        pending.Length > 0 && pending[0] == (byte)'"'
            ? pending[^copied..].IndexOfAny((byte)'"', (byte)':') >= 0
            : base.CanFinishToken(pending, copied);

    protected ReadOnlySpan<byte> ReadString(scoped ref Utf8JsonReader reader)
    {
        if (!reader.ValueIsEscaped)
        {
            if (!Utf8.IsValid(reader.ValueSpan)) throw new InvalidDataException("Invalid UTF-8 in JSON.");
            return reader.ValueSpan;
        }
        _decoded.Reset();
        _decoded.Advance(reader.CopyString(_decoded.GetSpan(reader.ValueSpan.Length)));
        return _decoded.Written;
    }

    protected override void Flush() { }

    public override void Dispose()
    {
        _decoded.Dispose();
        Output.Dispose();
    }
}

internal sealed class JsonInput(IBufferWriter<byte> sink, XmlJsonTranscodeOptions options, Field? root)
    : JsonSource(sink, options)
{
    private readonly Field? _root = root;
    private readonly List<Level> _levels = [];
    private int _depth;
    private bool _finished;

    protected override int Read(ReadOnlySpan<byte> bytes, bool final)
    {
        var reader = new Utf8JsonReader(bytes, final, State);
        try
        {
            while (reader.Read())
            {
                ReadOnlySpan<byte> value = reader.ValueSpan;
                CheckToken(value.Length);
                if (reader.TokenType == JsonTokenType.PropertyName && !reader.ValueIsEscaped && _depth > 0)
                {
                    Level parent = _levels[_depth - 1];
                    // Compiled keys are valid UTF-8. An exact byte match also validates
                    // this input name. Keep the selection across a split before its value.
                    if (parent.Container == Container.Object && parent.Namespace.Length == 0 &&
                        parent.Field?.Shape is { } shape && parent.Count < shape.Members.Length)
                    {
                        Field field = shape.Members[parent.Count];
                        if (field.Simple is { } simple && value.SequenceEqual(field.KeyBytes))
                        {
                            parent.Seen.Add(field);
                            parent.Select(field, field.Name, field.MemberKind);
                            if (!reader.Read()) break;
                            value = reader.ValueSpan;
                            CheckToken(value.Length);
                            if (reader.TokenType is JsonTokenType.String or JsonTokenType.Number or JsonTokenType.True or JsonTokenType.False)
                            {
                                parent.Content = true;
                                if (reader.TokenType == JsonTokenType.String)
                                    value = ReadString(ref reader);
                                WriteSimple(field, simple, reader.TokenType, value);
                                continue;
                            }
                        }
                    }
                }
                if (reader.TokenType is JsonTokenType.PropertyName or JsonTokenType.String)
                    value = ReadString(ref reader);
                Token(reader.TokenType, value);
            }
            if (final)
            {
                EndDocument();
                Output.Complete();
            }
            else State = reader.CurrentState;
            return checked((int)reader.BytesConsumed);
        }
        catch (Exception ex) when (IsNormalizedInputException(ex))
        {
            throw TranslateInputException(ex);
        }
        catch (Exception ex) when (IsWriterValidationException(ex))
        {
            throw TranslateWriterException(ex);
        }
    }

    private void Token(JsonTokenType type, ReadOnlySpan<byte> value)
    {
        if (_depth == 0)
        {
            if (_finished || type != JsonTokenType.StartObject)
                throw new InvalidDataException("Expected one JSON object containing a named XML root.");
            Push(Container.Envelope, _root, "", "");
            return;
        }

        Level level = _levels[_depth - 1];
        switch (type)
        {
            case JsonTokenType.PropertyName:
                Select(level, value);
                return;
            case JsonTokenType.EndObject:
            case JsonTokenType.EndArray:
                End(level);
                return;
        }

        if (level.Container == Container.Mixed)
        {
            if (type == JsonTokenType.String) Output.TextUtf8(value);
            else if (type == JsonTokenType.StartObject) Push(Container.OrderedChild, null, "", level.Namespace);
            else throw new InvalidDataException("Mixed content requires strings and named child objects.");
            return;
        }

        if (level.Container == Container.Array)
        {
            level.HasItem = true;
            Element(level, level.Field?.Item, level.Name, type, value);
            return;
        }

        Field? field = level.Selected;
        string name = level.SelectedName;
        if (level.Kind == XmlMemberKind.Attribute)
        {
            if (level.Content || type is JsonTokenType.Null or JsonTokenType.StartArray or JsonTokenType.StartObject)
                throw new InvalidDataException("Attributes must precede content and have a scalar value.");
            if (field?.Declaration is { } declaration) Output.Attribute(declaration, field.Namespace);
            Value(field, type, value, field?.QualifiedAttribute ?? name);
            return;
        }
        level.Content = true;
        if (level.Kind == XmlMemberKind.Text)
        {
            if (type == JsonTokenType.StartArray && field is null)
            {
                Push(Container.Mixed, null, "", level.Namespace);
                return;
            }
            if (type is JsonTokenType.StartObject or JsonTokenType.StartArray or JsonTokenType.Null)
                throw new InvalidDataException("Expected simple text.");
            Value(field, type, value);
            return;
        }

        if (type == JsonTokenType.StartArray)
        {
            if (field is not null && field.Kind != WireKind.Array)
                throw new InvalidDataException("Unexpected JSON array.");
            bool wrapper = field is { Unwrapped: false };
            if (!wrapper && level.Container == Container.Envelope)
                throw new InvalidDataException("An XML document requires one root.");
            string ns = wrapper ? Start(name, field, level.Namespace) : level.Namespace;
            Push(Container.Array, field, field?.Item?.Name ?? name, ns);
            return;
        }
        if (field is { Unwrapped: true }) throw new InvalidDataException("Expected an array of unwrapped siblings.");
        Element(level, field, name, type, value);
    }

    private void Select(Level level, ReadOnlySpan<byte> key)
    {
        if (level.Container is Container.Envelope or Container.OrderedChild)
        {
            if (level.Count != 0) throw new InvalidDataException("Expected a single named child.");
            if (level.Field is { } rootField)
            {
                if (!key.SequenceEqual(rootField.KeyBytes)) throw new InvalidDataException("Unexpected JSON root.");
                level.Select(rootField, rootField.Name, XmlMemberKind.Element);
            }
            else level.Select(null, Encoding.UTF8.GetString(key), XmlMemberKind.Element);
        }
        else if (level.Field?.Shape is { } shape)
        {
            Field field = shape.FindJson(key);
            level.Seen.Add(field);
            level.Select(field, field.Name, field.MemberKind);
        }
        else
        {
            string name = Encoding.UTF8.GetString(key);
            level.Remember(name, key.Length, Options.MaxBufferedBytes);
            if (string.Equals(name, Options.TextKey, StringComparison.Ordinal))
                level.Select(null, name, XmlMemberKind.Text);
            else if (name.StartsWith(Options.AttributePrefix, StringComparison.Ordinal))
                level.Select(null, name[Options.AttributePrefix.Length..], XmlMemberKind.Attribute);
            else level.Select(null, name, XmlMemberKind.Element);
        }
    }

    private void Element(Level parent, Field? field, string name, JsonTokenType type, ReadOnlySpan<byte> value)
    {
        if (type == JsonTokenType.StartArray) throw new InvalidDataException("An item cannot be an unnamed array.");
        if (field?.Simple is { } simple && parent.Namespace.Length == 0 &&
            type is not (JsonTokenType.StartObject or JsonTokenType.Null))
        {
            WriteSimple(field, simple, type, value);
            return;
        }

        string ns = Start(name, field, parent.Namespace);
        if (type == JsonTokenType.StartObject)
        {
            if (field is not null && field.Kind != WireKind.Object) throw new InvalidDataException("Expected a scalar or array.");
            Push(Container.Object, field, name, ns);
            return;
        }
        if (type == JsonTokenType.Null)
        {
            if (field is { Nullable: false }) throw new InvalidDataException("This member does not accept null.");
            Output.Attribute("xmlns:xsi", XmlNamespaces.Xsi);
            Output.Attribute("xsi:nil", "true");
        }
        else if (field is not null || type != JsonTokenType.String || !value.IsEmpty)
        {
            // A convention-mode empty string represents an empty element. Keep
            // its start tag open so the writer emits the compact spelling.
            Value(field, type, value);
        }
        Output.EndElement();
    }

    private void WriteSimple(Field field, XmlScalarElement element, JsonTokenType type, ReadOnlySpan<byte> value)
    {
        if (field.Kind == WireKind.Decimal && type == JsonTokenType.Number)
        {
            // Utf8JsonReader has checked the number grammar. Positive fixed-point
            // values with at most 28 digits already fit decimal and the XML grammar.
            if (value.Length <= 28 && value[0] != (byte)'-' && value.IndexOfAny((byte)'e', (byte)'E') < 0)
            {
                Output.WriteScalarElement(element, value);
                return;
            }
            StackBuffer64<byte> formattedStorage = default;
            Span<byte> formatted = formattedStorage.AsSpan(48);
            int length = Scalar.FormatDecimal(value, formatted);
            Output.WriteScalarElement(element, formatted[..length]);
            return;
        }
        Scalar.Validate(field.Kind, type, value);
        Output.WriteScalarElement(element, value);
    }

    private void Value(Field? field, JsonTokenType type, ReadOnlySpan<byte> bytes, string? attribute = null)
    {
        if (field?.Kind == WireKind.Decimal && type == JsonTokenType.Number)
        {
            // The XML decimal lexical space excludes exponents.
            StackBuffer64<byte> textStorage = default;
            Span<byte> text = textStorage.AsSpan(48);
            int length = Scalar.FormatDecimal(bytes, text);
            Write(text[..length], attribute);
            return;
        }
        if (field is not null) Scalar.Validate(field.Kind, type, bytes);
        Write(bytes, attribute);
    }

    private void Write(ReadOnlySpan<byte> bytes, string? attribute)
    {
        if (attribute is null)
        {
            Output.TextUtf8(bytes);
            return;
        }
        Level level = _levels[_depth - 1];
        level.AttributeBytes += bytes.Length;
        if (level.AttributeBytes > Options.MaxBufferedBytes) throw new InvalidDataException("Attribute buffer too large.");
        Output.AttributeUtf8(attribute, bytes);
    }

    private string Start(string name, Field? field, string inherited)
    {
        if (string.Equals(field?.Namespace, XmlNamespaces.Xml, StringComparison.Ordinal))
        {
            Output.StartElement("xml:" + name);
            return inherited;
        }
        if (field?.RepeatedObject is { } item) Output.StartElement(item.Name);
        else Output.StartElement(name);
        if (field is null) return inherited;
        if (!string.Equals(inherited, field.Namespace, StringComparison.Ordinal))
            Output.Attribute("xmlns", field.Namespace);
        return field.Namespace;
    }

    private void Push(Container kind, Field? field, string name, string ns)
    {
        if (_depth == _levels.Count) _levels.Add(new Level());
        _levels[_depth++].Start(kind, field, name, ns);
    }

    private void End(Level level)
    {
        switch (level.Container)
        {
            case Container.Envelope:
            case Container.OrderedChild:
                if (level.Count != 1) throw new InvalidDataException("Expected one named child.");
                break;
            case Container.Array:
                if (!level.HasItem && level.Field is { Unwrapped: true, Required: true })
                    throw new InvalidDataException("A required unwrapped collection needs at least one item.");
                if (level.Field is { Unwrapped: false }) Output.EndElement();
                break;
            case Container.Object:
                if (level.Field?.Shape is { } shape) level.Seen.Verify(shape);
                Output.EndElement();
                break;
        }
        _finished = --_depth == 0;
    }

    private void EndDocument()
    {
        if (!_finished) throw new InvalidDataException("Expected a complete JSON document.");
    }

    private enum Container { Envelope, Object, Array, Mixed, OrderedChild }

    private sealed class Level
    {
        private HashSet<string>? _names;
        private long _keyBytes;
        internal SeenMembers Seen { get; } = new();
        internal Field? Field { get; private set; }
        internal Container Container { get; private set; }
        internal string Name { get; private set; } = "";
        internal string Namespace { get; private set; } = "";
        internal Field? Selected { get; private set; }
        internal string SelectedName { get; private set; } = "";
        internal XmlMemberKind Kind { get; private set; }
        internal bool Content { get; set; }
        internal bool HasItem { get; set; }
        internal long AttributeBytes { get; set; }
        internal int Count { get; private set; }

        internal void Start(Container container, Field? field, string name, string ns)
        {
            Container = container;
            Name = name;
            Namespace = ns;
            Field = field;
            Content = HasItem = false;
            Count = 0;
            AttributeBytes = _keyBytes = 0;
            Seen.Clear();
            _names?.Clear();
        }

        internal void Select(Field? field, string name, XmlMemberKind kind)
        {
            Selected = field;
            SelectedName = name;
            Kind = kind;
            Count++;
        }

        internal void Remember(string name, int bytes, int limit)
        {
            _keyBytes += bytes;
            if (_keyBytes > limit) throw new InvalidDataException("Too many distinct sibling names.");
            _names ??= [with(StringComparer.Ordinal)];
            if (!_names.Add(name)) throw new InvalidDataException("Duplicate JSON property.");
        }
    }
}
