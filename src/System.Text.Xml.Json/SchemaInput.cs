using System.Buffers;
using System.Text.Xml.Serialization.Metadata;

namespace System.Text.Xml.Json;

/// <summary>Emits typed values immediately. An unwrapped array remains open across adjacent siblings.</summary>
internal sealed class SchemaInput(IBufferWriter<byte> sink, XmlJsonTranscodeOptions options, Field root)
    : XmlInput(sink, options)
{
    private readonly List<Level> _levels = [];
    private int _depth;

    protected override void Open(Tag tag)
    {
        Field field;
        if (_depth == 0)
        {
            field = root;
            field.CheckName(tag.Name.Local, tag.Namespace);
            Output.WriteStartObject();
            Output.WritePropertyName(field.EncodedKey);
        }
        else
        {
            field = Child(_levels[_depth - 1], tag);
        }

        if (_depth == _levels.Count) _levels.Add(new Level(Options.MaxTokenBytes));
        Level level = _levels[_depth++];
        level.Start(field);
        foreach (TagAttribute a in tag.Attributes)
            if (a.IsNil) level.Nil = Scalar.Boolean(tag.Value(a));
        if (level.Nil)
        {
            if (!field.Nullable) throw new InvalidDataException("This member does not accept null.");
            Output.WriteNullValue();
        }
        else if (field.Kind == WireKind.Array) Output.WriteStartArray();
        else if (field.Kind == WireKind.Object) Output.WriteStartObject();

        foreach (TagAttribute a in tag.Attributes)
        {
            if (a.Name.Declaration || a.IsNil) continue;
            if (level.Nil || field.Shape is null)
                throw new InvalidDataException("Attributes require an object value.");
            Field member = field.Shape.FindXml(XmlMemberKind.Attribute, a.Name.Local, a.Namespace);
            level.Seen.Add(member);
            Output.WritePropertyName(member.EncodedKey);
            Scalar.Write(Output, member.Kind, tag.Value(a));
        }
    }

    internal void ReadSimpleMembers(ref Utf8XmlReader reader)
    {
        Level level = _levels[_depth - 1];
        if (level.Field.Shape is not { Text: null } shape || shape.Members.Length is 0 or > 64) return;
        // Only entered immediately after starting a plain object in an empty namespace
        // scope. Match a prefix of distinct scalar members in declaration order.
        Field[] members = shape.Members;
        int matched;
        do
        {
            matched = 0;
            foreach (Field field in members)
            {
                if (field.Simple is not { } simple || !reader.TryReadScalarElement(simple, out var raw, out bool escaped))
                    break;
                CheckToken(raw.Length);
                Output.WritePropertyName(field.EncodedKey);
                Scalar.Write(Output, field.Kind, escaped ? DecodeText(raw) : raw);
                ++matched;
            }
            if (matched != members.Length || level.Field.RepeatedObject is not { } item || !reader.TryMoveToSibling(item))
                break;
            // Every member, including every required one, was present exactly once.
            // The parent keeps its array open. Reuse this clean level for the next item.
            Output.WriteEndObject();
            Output.WriteStartObject();
        } while (true);
        level.HasChildren = matched != 0;
        level.Seen.MarkPrefix(matched);
    }

    private Field Child(Level parent, Tag tag)
    {
        if (parent.Nil) throw new InvalidDataException("A nil element must be empty.");
        if (parent.Field.Item is { } item)
        {
            item.CheckName(tag.Name.Local, tag.Namespace);
            return item;
        }
        if (parent.Field.Shape is not { } shape)
            throw new InvalidDataException("Nested elements require an object or array.");
        if (shape.Text is not null && parent.Value.Length != 0)
            throw new InvalidDataException("Use convention mode for mixed content.");
        parent.HasChildren = true;
        Field field = shape.FindXml(XmlMemberKind.Element, tag.Name.Local, tag.Namespace);
        if (parent.Active == field) return field.Item!;
        if (parent.Active is not null)
        {
            Output.WriteEndArray();
            parent.Active = null;
        }
        parent.Seen.Add(field);
        Output.WritePropertyName(field.EncodedKey);
        if (!field.Unwrapped) return field;
        parent.Active = field;
        Output.WriteStartArray();
        return field.Item!;
    }

    protected override void Text(ReadOnlySpan<byte> value)
    {
        Level level = _levels[_depth - 1];
        if (level.Nil) throw new InvalidDataException("A nil element must be empty.");
        if (level.Field.Kind == WireKind.Array || (level.Field.Shape is { } shape && shape.Text is null))
        {
            if (!value.Trim(" \r\n\t"u8).IsEmpty)
                throw new InvalidDataException("Unexpected text inside an object or array.");
            return;
        }
        if (level.HasChildren) throw new InvalidDataException("Use convention mode for mixed content.");
        level.Value.Append(value);
    }

    protected override void Close()
    {
        Level level = _levels[--_depth];
        if (!level.Nil)
        {
            if (level.Active is not null) Output.WriteEndArray();
            if (level.Field.Shape is { } shape)
            {
                if (shape.Text is { } text && !level.HasChildren)
                {
                    level.Seen.Add(text);
                    Output.WritePropertyName(text.EncodedKey);
                    Scalar.Write(Output, text.Kind, level.Value.Written);
                }
                level.Seen.Verify(shape);
                Output.WriteEndObject();
            }
            else if (level.Field.Kind == WireKind.Array) Output.WriteEndArray();
            else Scalar.Write(Output, level.Field.Kind, level.Value.Written);
        }
        if (_depth == 0) Output.WriteEndObject();
    }

    public override void Dispose()
    {
        foreach (Level level in _levels) level.Dispose();
        base.Dispose();
    }

    private sealed class Level(int limit) : IDisposable
    {
        internal Field Field { get; private set; } = null!;
        internal Field? Active { get; set; }
        internal SeenMembers Seen { get; } = new();
        internal ByteStore Value { get; } = new(limit);
        internal bool Nil { get; set; }
        internal bool HasChildren { get; set; }

        internal void Start(Field field)
        {
            Field = field;
            Active = null;
            Nil = HasChildren = false;
            Seen.Clear();
            Value.Reset();
        }

        public void Dispose() => Value.Dispose();
    }
}
