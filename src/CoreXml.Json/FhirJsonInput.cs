using System.Buffers;
using System.Text.Json;

namespace CoreXml.Json;

/// <summary>
/// Keep resource fields as token bytes. For large searchsets, close the header
/// once the bounded reordering window fills and stream the remaining entries.
/// </summary>
internal sealed class FhirJsonInput : JsonSource
{
    private readonly ByteStore _header;
    private readonly ByteStore _entry;
    private readonly ByteStore _pending;
    private int[] _starts;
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
        _mapper = new FhirObjectWriter(Output, options, BoundedSink);
        _starts = ArrayPool<int>.Shared.Rent(options.JsonDepth);
    }

    protected override int Read(ReadOnlySpan<byte> bytes, bool final)
    {
        var reader = new Utf8JsonReader(bytes, final, State);
        try
        {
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
        }

        ByteStore target = _inEntries ? _entry : _header;
        if (type is JsonTokenType.StartObject or JsonTokenType.StartArray)
        {
            _starts[_depth++] = target.Length;
            FhirTokens.Begin(target, type);
        }
        else if (type is JsonTokenType.EndObject or JsonTokenType.EndArray)
        {
            FhirTokens.End(target, _starts[--_depth]);
        }
        else
        {
            FhirTokens.Append(target, type, value);
        }
        if (_inEntries && _depth == 2 && type == JsonTokenType.EndObject)
        {
            _entryCount++;
            if (!_streaming && _pending.Length + _entry.Length > Options.MaxBufferedBytes)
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
                _pending.Append(_entry.Written);
            }
        }
    }

    private void WriteHeader()
    {
        FhirTokens.End(_header, _starts[0]);
        _mapper.Resource(_header.Written, root: true, followedByEntries: _hadEntries);
        ReadOnlySpan<byte> pending = _pending.Written;
        while (!pending.IsEmpty)
            _mapper.Entry(FhirTokens.Take(ref pending));
        _pending.Release();
    }

    public override void Dispose()
    {
        int[] starts = _starts;
        _starts = [];
        try
        {
            _mapper.Dispose();
        }
        finally
        {
            try
            {
                if (starts.Length != 0)
                    ArrayPool<int>.Shared.Return(starts, clearArray: true);
            }
            finally
            {
                try
                {
                    _header.Dispose();
                }
                finally
                {
                    try
                    {
                        _entry.Dispose();
                    }
                    finally
                    {
                        try
                        {
                            _pending.Dispose();
                        }
                        finally
                        {
                            base.Dispose();
                        }
                    }
                }
            }
        }
    }
}
