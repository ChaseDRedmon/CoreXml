using System.Buffers.Text;
using System.Text.Json;

namespace System.Text.Xml.Json;

internal static class Scalar
{
    internal static bool Boolean(ReadOnlySpan<byte> bytes)
    {
        if (XmlScalar.TryParseBoolean(XmlWhitespace.Trim(bytes), out bool value))
            return value;
        throw new InvalidDataException("Invalid boolean.");
    }

    internal static void Write(Utf8JsonWriter writer, WireKind kind, ReadOnlySpan<byte> bytes)
    {
        switch (kind)
        {
            case WireKind.String:
                writer.WriteStringValue(bytes);
                break;
            case WireKind.Binary:
                CheckBase64(bytes);
                writer.WriteStringValue(bytes);
                break;
            case WireKind.Boolean:
                writer.WriteBooleanValue(Boolean(bytes));
                break;
            default:
                Number(kind, XmlWhitespace.Trim(bytes), writer);
                break;
        }
    }

    internal static void Validate(WireKind kind, JsonTokenType token, ReadOnlySpan<byte> bytes)
    {
        if (token == JsonTokenType.String && kind == WireKind.String) return;
        if (token == JsonTokenType.String && kind == WireKind.Binary)
        {
            CheckBase64(bytes);
            return;
        }
        if (token is JsonTokenType.True or JsonTokenType.False && kind == WireKind.Boolean) return;
        if (token != JsonTokenType.Number) throw new InvalidDataException("Wrong JSON value type.");
        Number(kind, bytes, null);
    }

    internal static int FormatDecimal(ReadOnlySpan<byte> json, Span<byte> destination)
    {
        if (!Utf8Parser.TryParse(json, out decimal value, out int consumed) || consumed != json.Length ||
            !Utf8Formatter.TryFormat(value, destination, out int length))
            throw new InvalidDataException("Invalid decimal.");
        return length;
    }

    private static void CheckBase64(ReadOnlySpan<byte> value)
    {
        if (!Base64.IsValid(value)) throw new InvalidDataException("Invalid Base64.");
    }

    private static void Number(WireKind kind, ReadOnlySpan<byte> bytes, Utf8JsonWriter? writer)
    {
        // Reject valid prefixes with trailing junk. Parse at the declared width
        // before writing, so both directions enforce the same range.
        switch (kind)
        {
            case WireKind.SByte:
            case WireKind.Int16:
            case WireKind.Int32:
            case WireKind.Int64:
                if (!Utf8Parser.TryParse(bytes, out long signed, out int signedBytes) || signedBytes != bytes.Length
                    || (kind == WireKind.SByte && signed is < sbyte.MinValue or > sbyte.MaxValue)
                    || (kind == WireKind.Int16 && signed is < short.MinValue or > short.MaxValue)
                    || (kind == WireKind.Int32 && signed is < int.MinValue or > int.MaxValue)) break;
                writer?.WriteNumberValue(signed);
                return;
            case WireKind.Byte:
            case WireKind.UInt16:
            case WireKind.UInt32:
            case WireKind.UInt64:
                if (bytes.StartsWith("+"u8)) bytes = bytes[1..];
                if (!Utf8Parser.TryParse(bytes, out ulong unsigned, out int unsignedBytes) || unsignedBytes != bytes.Length
                    || (kind == WireKind.Byte && unsigned > byte.MaxValue)
                    || (kind == WireKind.UInt16 && unsigned > ushort.MaxValue)
                    || (kind == WireKind.UInt32 && unsigned > uint.MaxValue)) break;
                writer?.WriteNumberValue(unsigned);
                return;
            case WireKind.Decimal:
                decimal precise;
                if (writer is not null)
                {
                    if (!XmlScalar.TryParseDecimal(bytes, out precise)) break;
                }
                else
                {
                    if (!Utf8Parser.TryParse(bytes, out precise, out int decimalBytes) || decimalBytes != bytes.Length) break;
                }
                writer?.WriteNumberValue(precise);
                return;
            case WireKind.Single:
                if (!Utf8Parser.TryParse(bytes, out float single, out int singleBytes)
                    || singleBytes != bytes.Length || !float.IsFinite(single)) break;
                writer?.WriteNumberValue(single);
                return;
            case WireKind.Double:
                if (!Utf8Parser.TryParse(bytes, out double real, out int doubleBytes)
                    || doubleBytes != bytes.Length || !double.IsFinite(real)) break;
                writer?.WriteNumberValue(real);
                return;
        }
        throw new InvalidDataException("Invalid, non-finite or out-of-range number.");
    }
}
