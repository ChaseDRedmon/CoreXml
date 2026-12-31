using System.Buffers;
using System.Text;
using System.Text.Json;

namespace CoreXml.Json;

/// <summary>
/// Only the first child of an undecided sibling run needs a replay buffer.
/// Once a second sibling arrives, the rest of the run goes directly to the writer.
/// Ordered content uses the text key for a suffix of strings and singleton objects.
/// </summary>
internal sealed class ConventionInput : XmlInput
{
    private readonly List<Level> _levels = [];
    private readonly long _maxActiveBufferedBytes;
    private readonly long _maxReplayedBytes;
    private readonly Action<int> _adjustBufferedBytes;
    private long _activeBufferedBytes;
    private long _totalReplayedBytes;
    private int _depth;

    internal ConventionInput(IBufferWriter<byte> sink, XmlJsonTranscodeOptions options)
        : base(sink, options)
    {
        _maxActiveBufferedBytes = ((long)options.MaxBufferedBytes + options.MaxTokenBytes) * 2L;
        long docCap = options.MaxDocumentBytes > long.MaxValue / 2 ? long.MaxValue : options.MaxDocumentBytes * 2L;
        _maxReplayedBytes = Math.Max(docCap, options.MaxBufferedBytes * 4L);
        _adjustBufferedBytes = AdjustBufferedBytes;
    }

    private void AdjustBufferedBytes(int delta)
    {
        if (delta > 0 && delta > _maxActiveBufferedBytes - _activeBufferedBytes)
            throw new InvalidDataException("Aggregate convention buffering exceeds its byte limit.");
        _activeBufferedBytes += delta;
    }

    private void RecordReplay(int bytes)
    {
        if (bytes > _maxReplayedBytes - _totalReplayedBytes)
            throw new InvalidDataException("Cumulative convention replay exceeds its byte limit.");
        _totalReplayedBytes += bytes;
    }

    protected override void Open(Tag tag)
    {
        Utf8JsonWriter target;
        if (_depth == 0)
        {
            target = Output;
            target.WriteStartObject();
            target.WritePropertyName(tag.Name.Name);
        }
        else
        {
            target = _levels[_depth - 1].Child(tag.Name.Name);
        }

        if (_depth == _levels.Count) _levels.Add(new Level(this, Options, JsonOptions));
        _levels[_depth++].Start(target, tag);
    }

    protected override void Text(ReadOnlySpan<byte> value) => _levels[_depth - 1].Text.Append(value);

    protected override void Close()
    {
        _levels[--_depth].End();
        if (_depth == 0) Output.WriteEndObject();
        else _levels[_depth - 1].FinishChild();
    }

    public override void Dispose()
    {
        foreach (Level level in _levels) level.Dispose();
        base.Dispose();
    }

    private sealed class Level(ConventionInput session, XmlJsonTranscodeOptions options, JsonWriterOptions writerOptions) : IDisposable
    {
        private readonly HashSet<string> _names = [with(StringComparer.Ordinal)];
        private readonly ByteStore _first = new(options.MaxBufferedBytes, session._adjustBufferedBytes);
        private Utf8JsonWriter? _staging;
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "Borrowed target Utf8JsonWriter owned by the enclosing ConventionInput session.")]
        private Utf8JsonWriter _target = null!;
        private string? _group;
        private bool _object;
        private bool _mixed;
        private bool _array;
        private int _nameBytes;
        internal ByteStore Text { get; } = new(options.MaxTokenBytes, session._adjustBufferedBytes);

        internal void Start(Utf8JsonWriter target, Tag tag)
        {
            _target = target;
            _object = _mixed = _array = false;
            _group = null;
            ResetNames();
            Text.Reset();
            if (tag.Attributes.Count == 0) return;
            StartObject();
            foreach (TagAttribute a in tag.Attributes)
                _target.WriteString(options.AttributePrefix + a.Name.Name, tag.Value(a));
        }

        private void ResetNames()
        {
            _names.Clear();
            if (_nameBytes != 0)
            {
                session.AdjustBufferedBytes(-_nameBytes);
                _nameBytes = 0;
            }
        }

        private void StartObject()
        {
            if (_object) return;
            _target.WriteStartObject();
            _object = true;
        }

        internal Utf8JsonWriter Child(string name)
        {
            StartObject();
            if (_mixed || Text.Length != 0) return OrderedChild(name);
            if (string.Equals(name, _group, StringComparison.Ordinal))
            {
                if (!_array)
                {
                    _target.WriteStartArray(name);
                    _array = true;
                    Replay();
                }
                return _target;
            }

            EndGroup();
            if (!_names.Add(name)) return OrderedChild(name);
            int nameBytes = Encoding.UTF8.GetByteCount(name);
            if (_nameBytes + nameBytes > options.MaxBufferedBytes)
                throw new InvalidDataException("Too many distinct sibling names.");
            session.AdjustBufferedBytes(nameBytes);
            _nameBytes += nameBytes;
            _group = name;
            _first.Reset();
            if (_staging is null) _staging = new Utf8JsonWriter(_first, writerOptions);
            else _staging.Reset(_first);
            return _staging;
        }

        private Utf8JsonWriter OrderedChild(string name)
        {
            OrderedText();
            _target.WriteStartObject();
            _target.WritePropertyName(name);
            return _target;
        }

        private void OrderedText()
        {
            if (!_mixed)
            {
                EndGroup();
                _target.WriteStartArray(options.TextKey);
                _mixed = true;
            }
            if (Text.Length == 0) return;
            _target.WriteStringValue(Text.Written);
            Text.Reset();
        }

        internal void FinishChild()
        {
            if (_mixed) _target.WriteEndObject();
        }

        private void Replay()
        {
            _staging!.Flush();
            session.RecordReplay(_first.Length);
            // This byte region was produced exclusively by our validating writer.
            _target.WriteRawValue(_first.Written, skipInputValidation: true);
            _first.Reset();
        }

        private void EndGroup()
        {
            if (_group is null) return;
            if (_array) _target.WriteEndArray();
            else
            {
                _target.WritePropertyName(_group);
                Replay();
            }
            _group = null;
            _array = false;
        }

        internal void End()
        {
            if (!_object)
            {
                _target.WriteStringValue(Text.Written);
                Text.Reset();
                return;
            }
            EndGroup();
            if (_mixed || (_names.Count > 0 && Text.Length > 0))
            {
                OrderedText();
                _target.WriteEndArray();
            }
            else if (Text.Length > 0)
            {
                _target.WriteString(options.TextKey, Text.Written);
                Text.Reset();
            }
            _target.WriteEndObject();
            ResetNames();
        }

        public void Dispose()
        {
            try
            {
                _staging?.Reset();
                _staging?.Dispose();
            }
            finally
            {
                ResetNames();
                _first.Dispose();
                Text.Dispose();
            }
        }
    }
}
