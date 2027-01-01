using System.Runtime.InteropServices;
using System.Text.Json;
using CoreXml.Internal;
using static CoreXml.Json.FhirTokens;

namespace CoreXml.Json;

/// <summary>
/// Reorders the properties of a bounded resource or entry to match the XML definition.
/// Slots refer to byte ranges in the caller's current input. They never own a JSON tree.
/// </summary>
internal sealed class FhirObjectWriter(Utf8XmlWriter output, XmlJsonTranscodeOptions options, BoundedWriter? boundedSink = null) : IDisposable
{
    private static readonly XmlEncodedText s_valueAttribute = XmlEncodedText.EncodeName("value");
    private FhirNarrative? _narrative;
    internal void Resource(ReadOnlySpan<byte> bytes, bool root, bool followedByEntries)
    {
        ReadOnlySpan<byte> members = Payload(bytes, JsonTokenType.StartObject);
        while (!members.IsEmpty)
        {
            ReadOnlySpan<byte> key = Payload(Take(ref members), JsonTokenType.PropertyName);
            ReadOnlySpan<byte> value = Take(ref members);
            if (!key.SequenceEqual("resourceType"u8)) continue;
            ReadOnlySpan<byte> type = Payload(value, JsonTokenType.String);
            string name = type.SequenceEqual("Bundle"u8) ? "Bundle" :
                type.SequenceEqual("Organization"u8) ? "Organization" :
                type.SequenceEqual("Endpoint"u8) ? "Endpoint" :
                type.SequenceEqual("Location"u8) ? "Location" :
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
        StackBuffer32<Slot> slotStorage = default;
        Span<Slot> slots = slotStorage.AsSpan(fields.Length);
        ulong seen = 0;
        bool typeSeen = false;
        ReadOnlySpan<byte> members = Payload(bytes, JsonTokenType.StartObject);
        while (!members.IsEmpty)
        {
            ReadOnlySpan<byte> key = Payload(Take(ref members), JsonTokenType.PropertyName);
            int start = bytes.Length - members.Length;
            ReadOnlySpan<byte> token = Take(ref members);
            if (resource && key.SequenceEqual("resourceType"u8))
            {
                if (typeSeen) throw new InvalidDataException("Duplicate resourceType.");
                typeSeen = true;
                continue;
            }
            int i = Find(key, fields, out bool metadata);
            if (token[0] == (byte)JsonTokenType.Null)
                throw new InvalidDataException("Unexpected FHIR null property.");
            int length = token.Length;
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

    private static int Find(ReadOnlySpan<byte> name, FhirField[] fields, out bool metadata)
    {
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
        ReadOnlySpan<byte> values = data.IsEmpty ? default : Payload(data, JsonTokenType.StartArray);
        ReadOnlySpan<byte> companions = metadata.IsEmpty ? default : Payload(metadata, JsonTokenType.StartArray);
        if (values.IsEmpty && companions.IsEmpty) throw new InvalidDataException("Empty FHIR array.");
        while (!values.IsEmpty || !companions.IsEmpty)
        {
            if (values.IsEmpty != companions.IsEmpty && !data.IsEmpty && !metadata.IsEmpty)
                throw new InvalidDataException("Primitive arrays have different lengths.");
            ReadOnlySpan<byte> value = Next(ref values);
            ReadOnlySpan<byte> info = Next(ref companions);
            if (value.IsEmpty && info.IsEmpty) throw new InvalidDataException("Unpaired FHIR null.");
            Item(field, value, info);
        }
    }

    private static ReadOnlySpan<byte> Next(ref ReadOnlySpan<byte> input)
    {
        if (input.IsEmpty) return default;
        ReadOnlySpan<byte> value = Take(ref input);
        return value[0] == (byte)JsonTokenType.Null ? default : value;
    }

    private void Item(FhirField field, ReadOnlySpan<byte> value, ReadOnlySpan<byte> info)
    {
        if (field.Kind == FhirKind.Attribute)
        {
            ReadOnlySpan<byte> attribute = Payload(value, JsonTokenType.String);
            if (!FhirSchema.HasContent(attribute)) throw new InvalidDataException("Blank FHIR attribute.");
            // Extension.url is the last attribute and must have child content.
            if (string.Equals(field.Name, "url", StringComparison.Ordinal)) output.FinishStartAttributeUtf8(field.XmlName, attribute);
            else output.AttributeUtf8(field.Name, attribute);
            return;
        }
        if (field.Kind == FhirKind.Xhtml)
        {
            if (_narrative is null) _narrative = new FhirNarrative(output, options, boundedSink);
            else _narrative.Reset();
            _narrative.Finish(Payload(value, JsonTokenType.String));
            return;
        }

        if (field.Primitive && !value.IsEmpty)
        {
            ReadOnlySpan<byte> literal = field.Kind switch
            {
                FhirKind.String => Payload(value, JsonTokenType.String),
                FhirKind.Boolean => Payload(value, value[0] == (byte)JsonTokenType.True
                    ? JsonTokenType.True : JsonTokenType.False),
                _ => Payload(value, JsonTokenType.Number),
            };
            FhirSchema.CheckValue(field.Kind, literal);
            if (info.IsEmpty)
            {
                output.WriteAttributeElement(field.XmlName, s_valueAttribute, literal);
                return;
            }
            output.StartElement(field.XmlName);
            output.AttributeUtf8("value", literal);
        }
        else output.StartElement(field.XmlName);
        if (field.Primitive) Members(FhirKind.PrimitiveInfo, info);
        else if (field.Kind == FhirKind.Resource) Resource(value, root: false, followedByEntries: false);
        else Members(field.Kind, value);
        output.EndElement();
    }

    [StructLayout(LayoutKind.Auto)]
    private struct Slot
    {
        internal int Start;
        internal int Length;
        internal int InfoStart;
        internal int InfoLength;
    }

    public void Dispose() => _narrative?.Dispose();
}
