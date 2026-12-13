using System.Buffers;
using System.Text.Json;

namespace System.Text.Xml.Json;

/// <summary>
/// Only the first child of an undecided sibling run needs a replay buffer.
/// Once a second sibling arrives, the rest of the run goes directly to the writer.
/// Ordered content uses the text key for a suffix of strings and singleton objects.
/// </summary>
internal sealed class ConventionInput(IBufferWriter<byte> sink, XmlJsonTranscodeOptions options)
    : XmlInput(sink, options)
{
    private readonly List<Level> _levels = [];
    private int _depth;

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

        if (_depth == _levels.Count) _levels.Add(new Level(Options, JsonOptions));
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

    private sealed class Level(XmlJsonTranscodeOptions options, JsonWriterOptions writerOptions) : IDisposable
    {
        private readonly HashSet<string> _names = new(StringComparer.Ordinal);
        private readonly ByteStore _first = new(options.MaxBufferedBytes);
        private Utf8JsonWriter? _staging;
        private Utf8JsonWriter _target = null!;
        private string? _group;
        private bool _object;
        private bool _mixed;
        private bool _array;
        private int _nameBytes;
        internal ByteStore Text { get; } = new(options.MaxTokenBytes);

        internal void Start(Utf8JsonWriter target, Tag tag)
        {
            _target = target;
            _object = _mixed = _array = false;
            _group = null;
            _names.Clear();
            _nameBytes = 0;
            Text.Reset();
            if (tag.Attributes.Count == 0) return;
            StartObject();
            foreach (TagAttribute a in tag.Attributes)
                _target.WriteString(options.AttributePrefix + a.Name.Name, tag.Value(a));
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
            _nameBytes += Encoding.UTF8.GetByteCount(name);
            if (_nameBytes > options.MaxBufferedBytes)
                throw new InvalidDataException("Too many distinct sibling names.");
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
                return;
            }
            EndGroup();
            if (_mixed || (_names.Count > 0 && Text.Length > 0))
            {
                OrderedText();
                _target.WriteEndArray();
            }
            else if (Text.Length > 0) _target.WriteString(options.TextKey, Text.Written);
            _target.WriteEndObject();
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
                _first.Dispose();
                Text.Dispose();
            }
        }
    }
}
