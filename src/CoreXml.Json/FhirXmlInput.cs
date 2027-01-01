using System.Buffers;
using System.Text.Json;

namespace CoreXml.Json;

/// <summary>Writes FHIR JSON in XML sibling order, buffering only narrative and primitive companion arrays.</summary>
internal sealed class FhirXmlInput(IBufferWriter<byte> sink, XmlJsonTranscodeOptions options)
    : XmlInput(sink, options)
{
    private readonly List<Level> _levels = [];
    private readonly ByteStore _narrative = new(options.MaxBufferedBytes);
    private Utf8XmlWriter? _xhtml;
    private int _htmlDepth;
    private bool _hasText;
    private int _depth;

    private static bool IsXhtmlWriterException(Exception ex) =>
        ex is (ArgumentException and not ArgumentNullException)
            or (InvalidOperationException and not ObjectDisposedException)
            or XmlProcessingException;

    [System.Diagnostics.CodeAnalysis.DoesNotReturn]
    private static void ThrowInvalidXhtmlNarrative() =>
        throw new InvalidDataException("Invalid or oversized XHTML narrative.");

    protected override void Open(Tag tag)
    {
        if (_htmlDepth != 0)
        {
            try
            {
                FhirNarrative.Start(_xhtml!, tag, root: false);
            }
            catch (Exception ex) when (IsXhtmlWriterException(ex))
            {
                ThrowInvalidXhtmlNarrative();
            }
            _htmlDepth++;
            return;
        }
        Level? parent = _depth == 0 ? null : _levels[_depth - 1];
        if (parent is null || parent.Kind == FhirKind.Resource)
        {
            RequireFhir(tag);
            FhirKind kind = FhirSchema.Resource(tag.Name.Local);
            if (parent is not null)
            {
                if (parent.Seen != 0) throw new InvalidDataException("Multiple resources in a wrapper.");
                parent.Seen = 1;
            }
            Level resource = Push(kind, parent?.Writer ?? Output);
            resource.Writer.WriteStartObject();
            resource.Writer.WriteString("resourceType"u8, tag.Name.LocalUtf8);
            resource.Attributes(tag);
            return;
        }

        if (parent.Primitive is not null) parent.StartInfo(_levels[_depth - 2]);
        FhirField field = parent.Child(tag.Name.Local);
        if (field.Kind == FhirKind.Xhtml)
        {
            _narrative.Reset();
            if (_xhtml is null)
            {
                _xhtml = new Utf8XmlWriter(_narrative, new XmlWriterOptions
                {
                    NamespaceMode = true, MaxDocumentBytes = Options.MaxBufferedBytes,
                    MaxDepth = Options.MaxDepth, MaxAttributes = Options.MaxAttributes, MaxNameLength = 4096,
                });
            }
            else
            {
                _xhtml.Reset(_narrative);
            }
            try
            {
                FhirNarrative.Start(_xhtml, tag, root: true);
            }
            catch (Exception ex) when (IsXhtmlWriterException(ex))
            {
                ThrowInvalidXhtmlNarrative();
            }
            _htmlDepth = 1;
            _hasText = false;
            return;
        }

        RequireFhir(tag);
        if (field.Primitive)
        {
            Push(FhirKind.PrimitiveInfo, parent.Writer).StartPrimitive(tag, field, parent);
            return;
        }
        Level current = Push(field.Kind, parent.Writer);
        if (field.Kind == FhirKind.Resource)
        {
            foreach (TagAttribute a in tag.Attributes)
                if (!a.Name.Declaration) throw new InvalidDataException("Unexpected resource wrapper attribute.");
            return;
        }
        current.Writer.WriteStartObject();
        current.Attributes(tag);
    }

    private Level Push(FhirKind kind, Utf8JsonWriter writer)
    {
        if (_levels.Count == _depth) _levels.Add(new Level(Options.MaxBufferedBytes, JsonOptions));
        Level level = _levels[_depth++];
        level.Start(kind, writer);
        return level;
    }

    private static void RequireFhir(Tag tag)
    {
        if (!string.Equals(tag.Namespace, FhirSchema.Namespace, StringComparison.Ordinal))
            throw new InvalidDataException("Expected the FHIR XML namespace.");
    }

    protected override void Text(ReadOnlySpan<byte> value)
    {
        if (_htmlDepth > 0)
        {
            _hasText |= FhirSchema.HasContent(value);
            try
            {
                _xhtml!.TextUtf8(value);
            }
            catch (Exception ex) when (IsXhtmlWriterException(ex))
            {
                ThrowInvalidXhtmlNarrative();
            }
        }
        else if (!value.Trim(" \r\n\t"u8).IsEmpty)
            throw new InvalidDataException("Unexpected FHIR XML character content.");
    }

    protected override void Close()
    {
        if (_htmlDepth > 0)
        {
            try
            {
                _xhtml!.EndElement();
            }
            catch (Exception ex) when (IsXhtmlWriterException(ex))
            {
                ThrowInvalidXhtmlNarrative();
            }
            if (--_htmlDepth == 0)
            {
                if (!_hasText) throw new InvalidDataException("Empty directory narrative.");
                try
                {
                    _xhtml.Complete();
                }
                catch (Exception ex) when (IsXhtmlWriterException(ex))
                {
                    ThrowInvalidXhtmlNarrative();
                }
                _levels[_depth - 1].Writer.WriteStringValue(_narrative.Written);
            }
            return;
        }

        Level level = _levels[--_depth];
        level.EndGroup();
        if (level.Kind == FhirKind.Resource)
        {
            if (level.Seen == 0) throw new InvalidDataException("Empty resource wrapper.");
            return;
        }
        if (level.Primitive is not null)
        {
            level.EndPrimitive(_levels[_depth - 1]);
            return;
        }
        FhirSchema.CheckObject(level.Kind, level.Seen);
        level.Writer.WriteEndObject();
    }

    public override void Dispose()
    {
        try
        {
            _xhtml?.Dispose();
        }
        finally
        {
            try
            {
                _narrative.Dispose();
            }
            finally
            {
                try
                {
                    foreach (Level level in _levels) level.Dispose();
                }
                finally
                {
                    base.Dispose();
                }
            }
        }
    }

    private sealed class Level(int limit, JsonWriterOptions writerOptions) : IDisposable
    {
        private readonly ByteStore _companion = new(limit);
        private Utf8JsonWriter? _info;
        private int _last;
        private int _runLength;
        private bool _hasCompanion;
        private bool _hasInfo;
        private bool _hasValue;
        private FhirField? _active;

        internal FhirKind Kind { get; private set; }
        internal FhirField? Primitive { get; private set; }
        internal Utf8JsonWriter Writer { get; private set; } = null!;
        internal ulong Seen { get; set; }

        internal void Start(FhirKind kind, Utf8JsonWriter target)
        {
            Kind = kind;
            Writer = target;
            Seen = 0;
            Primitive = null;
            _last = -1;
            _runLength = 0;
            _active = null;
            _hasCompanion = _hasInfo = _hasValue = false;
        }

        internal void Attributes(Tag tag)
        {
            FhirField[] fields = FhirSchema.Members(Kind);
            foreach (TagAttribute a in tag.Attributes)
            {
                if (a.Name.Declaration) continue;
                int i = a.Name.Name switch
                {
                    "id" when fields[0].Kind == FhirKind.Attribute => 0,
                    "url" when Kind == FhirKind.Extension => 1,
                    _ => throw new InvalidDataException("Unsupported FHIR XML attribute."),
                };
                if (!FhirSchema.HasContent(tag.Value(a))) throw new InvalidDataException("Empty attribute.");
                Seen |= 1UL << i;
                Writer.WriteString(fields[i].Key, tag.Value(a));
            }
        }

        internal FhirField Child(string name)
        {
            if (_active is not null && string.Equals(_active.Name, name, StringComparison.Ordinal)) return _active;
            EndGroup();
            FhirField[] fields = FhirSchema.Members(Kind);
            for (int i = _last + 1; i < fields.Length; i++)
            {
                FhirField field = fields[i];
                if (field.Kind == FhirKind.Attribute || !string.Equals(field.Name, name, StringComparison.Ordinal)) continue;
                Seen |= 1UL << i;
                _last = i;
                if (field.Repeats)
                {
                    Writer.WriteStartArray(field.Key);
                    _active = field;
                }
                else if (!field.Primitive) Writer.WritePropertyName(field.Key);
                return field;
            }
            throw new InvalidDataException("Unknown, repeated or out-of-order FHIR XML member.");
        }

        internal void StartPrimitive(Tag tag, FhirField field, Level parent)
        {
            Primitive = field;
            int idIndex = -1;
            List<TagAttribute> attributes = tag.Attributes;
            for (int i = 0; i < attributes.Count; i++)
            {
                TagAttribute a = attributes[i];
                if (a.Name.Declaration) continue;
                if (string.Equals(a.Name.Name, "id", StringComparison.Ordinal))
                {
                    idIndex = i;
                    continue;
                }
                if (!string.Equals(a.Name.Name, "value", StringComparison.Ordinal))
                    throw new InvalidDataException("Unexpected primitive attribute.");
                ReadOnlySpan<byte> value = tag.Value(a);
                FhirSchema.CheckValue(field.Kind, value);
                if (!field.Repeats) parent.Writer.WritePropertyName(field.Key);
                if (field.Kind == FhirKind.String) parent.Writer.WriteStringValue(value);
                else parent.Writer.WriteRawValue(value, skipInputValidation: true);
                _hasValue = true;
            }
            if (!_hasValue && field.Repeats) parent.Writer.WriteNullValue();
            if (idIndex >= 0)
            {
                ReadOnlySpan<byte> idValue = tag.Value(attributes[idIndex]);
                if (!FhirSchema.HasContent(idValue)) throw new InvalidDataException("Empty primitive identifier.");
                StartInfo(parent);
                Writer.WriteString("id"u8, idValue);
                Seen |= 1;
            }
        }

        internal void StartInfo(Level parent)
        {
            if (_hasInfo) return;
            FhirField field = Primitive!;
            if (field.Repeats) Writer = parent.Companion();
            else Writer.WritePropertyName(field.InfoKey);
            Writer.WriteStartObject();
            _hasInfo = true;
        }

        private Utf8JsonWriter Companion()
        {
            if (_hasCompanion) return _info!;
            _hasCompanion = true;
            _companion.Reset();
            if (_info is null) _info = new Utf8JsonWriter(_companion, writerOptions);
            else _info.Reset(_companion);
            _info.WriteStartArray();
            for (int i = 0; i < _runLength; ++i) _info.WriteNullValue();
            return _info;
        }

        internal void EndPrimitive(Level parent)
        {
            if (!_hasInfo && !_hasValue) throw new InvalidDataException("Empty FHIR primitive.");
            if (_hasInfo) Writer.WriteEndObject();
            if (!Primitive!.Repeats) return;
            if (!_hasInfo && parent._hasCompanion) parent._info!.WriteNullValue();
            parent._runLength++;
        }

        internal void EndGroup()
        {
            if (_active is null) return;
            Writer.WriteEndArray();
            if (_hasCompanion)
            {
                _info!.WriteEndArray();
                _info.Flush();
                Writer.WritePropertyName(_active.InfoKey);
                Writer.WriteRawValue(_companion.Written, skipInputValidation: true);
                _hasCompanion = false;
            }
            _runLength = 0;
            _active = null;
        }

        public void Dispose()
        {
            try
            {
                _info?.Reset();
                _info?.Dispose();
            }
            finally
            {
                _companion.Dispose();
            }
        }
    }
}
