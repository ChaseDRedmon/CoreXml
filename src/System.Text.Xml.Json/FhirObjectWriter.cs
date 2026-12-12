using System.Runtime.InteropServices;
using System.Text.Json;

namespace System.Text.Xml.Json;

/// <summary>
/// Reorders the properties of a bounded resource or entry to match the XML definition.
/// Slots refer to byte ranges in the caller's current input. They never own a JSON tree.
/// </summary>
internal sealed class FhirObjectWriter(Utf8XmlWriter output, XmlJsonTranscodeOptions options) : IDisposable
{
    private readonly ByteStore _unescaped = new(options.MaxTokenBytes);
    private readonly JsonReaderOptions _jsonOptions = new() { MaxDepth = options.JsonDepth };

    internal void Resource(ReadOnlySpan<byte> bytes, bool root, bool followedByEntries)
    {
        var reader = new Utf8JsonReader(bytes, _jsonOptions);
        Expect(ref reader, JsonTokenType.StartObject);
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            if (!reader.ValueTextEquals("resourceType"u8))
            {
                reader.Skip();
                continue;
            }
            Expect(ref reader, JsonTokenType.String);
            string name = reader.ValueTextEquals("Bundle"u8) ? "Bundle" :
                reader.ValueTextEquals("Organization"u8) ? "Organization" :
                reader.ValueTextEquals("Endpoint"u8) ? "Endpoint" :
                reader.ValueTextEquals("Location"u8) ? "Location" :
                throw new InvalidDataException("Unsupported directory resource.");
            FhirKind kind = FhirSchema.Resource(name);
            if (followedByEntries && kind != FhirKind.Bundle)
                throw new InvalidDataException("Only a Bundle may have entries.");
            output.StartElement(name);
            if (root) output.Attribute("xmlns", FhirSchema.Namespace);
            Members(kind, bytes, resource: true);
            if (!followedByEntries) output.EndElement();
            return;
        }
        throw new InvalidDataException("Missing resourceType.");
    }

    internal void Entry(ReadOnlySpan<byte> bytes)
    {
        output.StartElement("entry");
        Members(FhirKind.Entry, bytes);
        output.EndElement();
    }

    private void Members(FhirKind kind, ReadOnlySpan<byte> bytes, bool resource = false)
    {
        FhirField[] fields = FhirSchema.Members(kind);
        Span<Slot> slots = stackalloc Slot[fields.Length];
        slots.Clear();
        ulong seen = 0;
        bool typeSeen = false;
        var reader = new Utf8JsonReader(bytes, _jsonOptions);
        Expect(ref reader, JsonTokenType.StartObject);
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            if (resource && reader.ValueTextEquals("resourceType"u8))
            {
                if (typeSeen) throw new InvalidDataException("Duplicate resourceType.");
                typeSeen = true;
                Expect(ref reader, JsonTokenType.String);
                continue;
            }
            int i = Find(ref reader, fields, out bool metadata);
            if (!reader.Read() || reader.TokenType == JsonTokenType.Null)
                throw new InvalidDataException("Unexpected FHIR null property.");
            int start = checked((int)reader.TokenStartIndex);
            reader.Skip();
            int length = checked((int)reader.BytesConsumed - start);
            ref Slot selected = ref slots[i];
            if (metadata)
            {
                if (selected.InfoLength != 0) throw new InvalidDataException("Duplicate primitive companion.");
                selected.InfoStart = start;
                selected.InfoLength = length;
            }
            else
            {
                if (selected.Length != 0) throw new InvalidDataException("Duplicate FHIR property.");
                selected.Start = start;
                selected.Length = length;
            }
            seen |= 1UL << i;
        }
        if (reader.TokenType != JsonTokenType.EndObject || reader.Read())
            throw new InvalidDataException("Expected one FHIR object.");
        FhirSchema.CheckObject(kind, seen);
        for (int i = 0; i < fields.Length; i++)
        {
            if ((seen & (1UL << i)) == 0) continue;
            Slot field = slots[i];
            ReadOnlySpan<byte> value = bytes.Slice(field.Start, field.Length);
            ReadOnlySpan<byte> info = bytes.Slice(field.InfoStart, field.InfoLength);
            if (fields[i].Repeats) Repeated(fields[i], value, info);
            else Item(fields[i], value, info);
        }
    }

    private static int Find(ref Utf8JsonReader reader, FhirField[] fields, out bool metadata)
    {
        // Property keys have already been rewritten by our staging writer.
        // All profile keys are ASCII and therefore unescaped.
        ReadOnlySpan<byte> name = reader.ValueSpan;
        metadata = name.StartsWith("_"u8);
        for (int i = 0; i < fields.Length; i++)
        {
            FhirField field = fields[i];
            if (metadata && !field.Primitive) continue;
            JsonEncodedText key = metadata ? field.InfoKey : field.Key;
            if (name.SequenceEqual(key.EncodedUtf8Bytes)) return i;
        }
        throw new InvalidDataException("Unsupported FHIR R4 directory property.");
    }

    private void Repeated(FhirField field, ReadOnlySpan<byte> data, ReadOnlySpan<byte> metadata)
    {
        var values = new Utf8JsonReader(data, _jsonOptions);
        var companions = new Utf8JsonReader(metadata, _jsonOptions);
        if (!data.IsEmpty) Expect(ref values, JsonTokenType.StartArray);
        if (!metadata.IsEmpty) Expect(ref companions, JsonTokenType.StartArray);

        bool any = false;
        while (true)
        {
            bool hasValue = !data.IsEmpty && values.Read() && values.TokenType != JsonTokenType.EndArray;
            bool hasInfo = !metadata.IsEmpty && companions.Read() && companions.TokenType != JsonTokenType.EndArray;
            if (hasValue != hasInfo && !data.IsEmpty && !metadata.IsEmpty)
                throw new InvalidDataException("Primitive arrays have different lengths.");
            if (!hasValue && !hasInfo) break;
            any = true;
            ReadOnlySpan<byte> value = hasValue ? Slice(data, ref values) : default;
            ReadOnlySpan<byte> info = hasInfo ? Slice(metadata, ref companions) : default;
            if (value.IsEmpty && info.IsEmpty) throw new InvalidDataException("Unpaired FHIR null.");
            Item(field, value, info);
        }
        if (!any) throw new InvalidDataException("Empty FHIR array.");
    }

    private static ReadOnlySpan<byte> Slice(ReadOnlySpan<byte> bytes, ref Utf8JsonReader reader)
    {
        if (reader.TokenType == JsonTokenType.Null) return [];
        int start = checked((int)reader.TokenStartIndex);
        reader.Skip();
        return bytes[start..checked((int)reader.BytesConsumed)];
    }

    private void Item(FhirField field, ReadOnlySpan<byte> value, ReadOnlySpan<byte> info)
    {
        if (field.Kind == FhirKind.Attribute)
        {
            ReadOnlySpan<byte> attribute = StringValue(value);
            if (!FhirSchema.HasContent(attribute)) throw new InvalidDataException("Blank FHIR attribute.");
            output.AttributeUtf8(field.Name, attribute);
            return;
        }
        if (field.Kind == FhirKind.Xhtml)
        {
            using var narrative = new FhirNarrative(output, options);
            narrative.Finish(StringValue(value));
            return;
        }

        if (field.Primitive && info.IsEmpty && !value.IsEmpty)
        {
            ReadOnlySpan<byte> primitive = field.Kind == FhirKind.String ? StringValue(value) : value;
            FhirSchema.CheckValue(field.Kind, primitive);
            output.WriteValueElement(field.XmlName, primitive);
            return;
        }
        output.StartElement(field.XmlName);
        if (field.Primitive)
        {
            if (!value.IsEmpty)
            {
                ReadOnlySpan<byte> literal = field.Kind == FhirKind.String ? StringValue(value) : value;
                FhirSchema.CheckValue(field.Kind, literal);
                output.AttributeUtf8("value", literal);
            }
            if (!info.IsEmpty) Members(FhirKind.PrimitiveInfo, info);
        }
        else if (field.Kind == FhirKind.Resource)
        {
            Resource(value, root: false, followedByEntries: false);
        }
        else Members(field.Kind, value);
        output.EndElement();
    }

    private ReadOnlySpan<byte> StringValue(ReadOnlySpan<byte> bytes)
    {
        // Staging already validated the JSON syntax and UTF-8. An unescaped
        // single string can pass its exact payload directly to the XML writer.
        if (bytes.Length > 2 && bytes[0] == (byte)'"' && bytes[^1] == (byte)'"' &&
            !bytes.Contains((byte)'\\'))
            return bytes[1..^1];
        var reader = new Utf8JsonReader(bytes, _jsonOptions);
        Expect(ref reader, JsonTokenType.String);
        if (reader.ValueSpan.IsEmpty) throw new InvalidDataException("Empty FHIR string.");
        if (!reader.ValueIsEscaped) return reader.ValueSpan;
        _unescaped.Reset();
        _unescaped.Advance(reader.CopyString(_unescaped.GetSpan(reader.ValueSpan.Length)));
        return _unescaped.Written;
    }

    private static void Expect(ref Utf8JsonReader reader, JsonTokenType type)
    {
        if (!reader.Read() || reader.TokenType != type) throw new InvalidDataException("Incorrect FHIR JSON shape.");
    }

    public void Dispose() => _unescaped.Dispose();

    [StructLayout(LayoutKind.Auto)]
    private struct Slot
    {
        internal int Start;
        internal int Length;
        internal int InfoStart;
        internal int InfoLength;
    }
}
