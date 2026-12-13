using System.Buffers.Binary;
using System.Text.Json;

namespace System.Text.Xml.Json;

// One linear, private stream of tokens per bounded reordering window. A
// container's length lets a member scan skip the subtree in constant time.
// No object graph or borrowed input survives the pipe's AdvanceTo.
internal static class FhirTokens
{
    private const int LongPrefix = 2 + sizeof(int);

    internal static void Begin(ByteStore target, JsonTokenType type)
    {
        Span<byte> prefix = target.GetSpan(LongPrefix);
        prefix[0] = (byte)type;
        prefix[1] = byte.MaxValue;
        target.Advance(LongPrefix);
    }

    internal static void End(ByteStore target, int start) =>
        target.SetLengthPrefix(start + 2, target.Length - start - LongPrefix);

    internal static void Append(ByteStore target, JsonTokenType type, ReadOnlySpan<byte> value)
    {
        int offset = value.Length < byte.MaxValue ? 2 : LongPrefix;
        int length = offset + value.Length;
        Span<byte> token = target.GetSpan(length);
        token[0] = (byte)type;
        if (offset == 2) token[1] = (byte)value.Length;
        else
        {
            token[1] = byte.MaxValue;
            BinaryPrimitives.WriteInt32LittleEndian(token[2..], value.Length);
        }
        value.CopyTo(token[offset..]);
        target.Advance(length);
    }

    internal static ReadOnlySpan<byte> Take(ref ReadOnlySpan<byte> input)
    {
        int size = input[1] == byte.MaxValue
            ? LongPrefix + BinaryPrimitives.ReadInt32LittleEndian(input[2..])
            : 2 + input[1];
        ReadOnlySpan<byte> token = input[..size];
        input = input[size..];
        return token;
    }

    internal static ReadOnlySpan<byte> Payload(ReadOnlySpan<byte> token, JsonTokenType expected)
    {
        if (token.IsEmpty || token[0] != (byte)expected)
            throw new InvalidDataException("Incorrect FHIR JSON shape.");
        return token[(token[1] == byte.MaxValue ? LongPrefix : 2)..];
    }
}
