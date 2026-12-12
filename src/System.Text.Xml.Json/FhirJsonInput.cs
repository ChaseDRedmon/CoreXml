using System.Buffers;
using System.Buffers.Binary;
using System.Text.Json;

namespace System.Text.Xml.Json;

/// <summary>
/// Keep resource fields as token bytes. For large searchsets, close the header
/// once the bounded reordering window fills and stream the remaining entries.
/// </summary>
internal sealed class FhirJsonInput : JsonSource
{
    private readonly ByteStore _header;
    private readonly ByteStore _entry;
    private readonly ByteStore _pending;
    private readonly Utf8JsonWriter _headerWriter;
    private readonly Utf8JsonWriter _entryWriter;
    private readonly FhirObjectWriter _mapper;
    private bool _expectArray;
    private bool _inEntries;
    private bool _hadEntries;
    private bool _streaming;
    private bool _done;
    private int _depth;
    private int _entryCount;

    internal FhirJsonInput(IBufferWriter<byte> output, XmlJsonTranscodeOptions options)
        : base(output, options)
    {
        _header = new ByteStore(options.MaxBufferedBytes);
        _entry = new ByteStore(options.MaxBufferedBytes);
        _pending = new ByteStore(options.MaxBufferedBytes);
        var writerOptions = new JsonWriterOptions { MaxDepth = options.JsonDepth };
        _headerWriter = new Utf8JsonWriter(_header, writerOptions);
        _entryWriter = new Utf8JsonWriter(_entry, writerOptions);
        _mapper = new FhirObjectWriter(Output, options);
    }

    protected override int Read(ReadOnlySpan<byte> bytes, bool final)
    {
        var reader = new Utf8JsonReader(bytes, final, State);
        while (reader.Read())
        {
            CheckToken(reader.ValueSpan.Length);
            ReadOnlySpan<byte> value = reader.TokenType is JsonTokenType.PropertyName or JsonTokenType.String
                ? ReadString(ref reader) : reader.ValueSpan;
            Token(reader.TokenType, value);
        }
        if (final)
        {
            if (!_done) throw new InvalidDataException("Incomplete FHIR resource.");
            Output.Complete();
        }
        else State = reader.CurrentState;
        return checked((int)reader.BytesConsumed);
    }

    private void Token(JsonTokenType type, ReadOnlySpan<byte> value)
    {
        if (_depth == 0 && (type != JsonTokenType.StartObject || _done))
            throw new InvalidDataException("Expected a FHIR resource object.");
        if (_expectArray)
        {
            if (type != JsonTokenType.StartArray) throw new InvalidDataException("Bundle.entry requires an array.");
            _expectArray = false;
            _inEntries = true;
            _depth++;
            return;
        }
        if (_depth == 1 && type == JsonTokenType.PropertyName)
        {
            if (_streaming)
                throw new InvalidDataException("A large Bundle requires all header fields before entry.");
            if (value.SequenceEqual("entry"u8))
            {
                if (_hadEntries) throw new InvalidDataException("Duplicate Bundle.entry.");
                _expectArray = _hadEntries = true;
                return;
            }
        }
        if (_depth == 1 && type == JsonTokenType.EndObject)
        {
            if (!_streaming) WriteHeader();
            if (_hadEntries) Output.EndElement();
            _done = true;
            _depth--;
            return;
        }
        if (_inEntries && _depth == 2)
        {
            if (type == JsonTokenType.EndArray)
            {
                if (_entryCount == 0) throw new InvalidDataException("Empty entry array.");
                _inEntries = false;
                _depth--;
                return;
            }
            if (type != JsonTokenType.StartObject) throw new InvalidDataException("Expected a Bundle entry object.");
            _entry.Reset();
            _entryWriter.Reset(_entry);
        }

        Utf8JsonWriter writer = _inEntries ? _entryWriter : _headerWriter;
        switch (type)
        {
            case JsonTokenType.StartObject: writer.WriteStartObject(); _depth++; break;
            case JsonTokenType.EndObject: writer.WriteEndObject(); _depth--; break;
            case JsonTokenType.StartArray: writer.WriteStartArray(); _depth++; break;
            case JsonTokenType.EndArray: writer.WriteEndArray(); _depth--; break;
            case JsonTokenType.PropertyName: writer.WritePropertyName(value); break;
            case JsonTokenType.String: writer.WriteStringValue(value); break;
            case JsonTokenType.Number: writer.WriteRawValue(value, skipInputValidation: true); break;
            case JsonTokenType.True: writer.WriteBooleanValue(true); break;
            case JsonTokenType.False: writer.WriteBooleanValue(false); break;
            case JsonTokenType.Null: writer.WriteNullValue(); break;
            default: throw new InvalidDataException("Unsupported JSON token.");
        }
        if (_inEntries && _depth == 2 && type == JsonTokenType.EndObject)
        {
            _entryWriter.Flush();
            _entryCount++;
            if (!_streaming && _pending.Length + sizeof(int) + _entry.Length > Options.MaxBufferedBytes)
            {
                WriteHeader();
                _streaming = true;
            }
            if (_streaming)
            {
                _mapper.Entry(_entry.Written);
            }
            else
            {
                BinaryPrimitives.WriteInt32LittleEndian(_pending.GetSpan(sizeof(int)), _entry.Length);
                _pending.Advance(sizeof(int));
                _pending.Append(_entry.Written);
            }
        }
    }

    private void WriteHeader()
    {
        _headerWriter.WriteEndObject();
        _headerWriter.Flush();
        _mapper.Resource(_header.Written, root: true, followedByEntries: _hadEntries);
        ReadOnlySpan<byte> pending = _pending.Written;
        while (!pending.IsEmpty)
        {
            int length = BinaryPrimitives.ReadInt32LittleEndian(pending);
            _mapper.Entry(pending.Slice(sizeof(int), length));
            pending = pending[(sizeof(int) + length)..];
        }
        _pending.Reset();
    }

    public override void Dispose()
    {
        _headerWriter.Reset();
        _entryWriter.Reset();
        _headerWriter.Dispose();
        _entryWriter.Dispose();
        _header.Dispose();
        _entry.Dispose();
        _pending.Dispose();
        _mapper.Dispose();
        base.Dispose();
    }
}
