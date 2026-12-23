using System.Buffers;
using System.Buffers.Text;
using System.Diagnostics.CodeAnalysis;
using CoreXml.Internal;

namespace CoreXml;

internal static partial class ReaderContentConversion
{
    private static byte[][] DecodeBase64List(string value)
    {
        // XML whitespace separates list items, but is allowed inside a scalar byte[].
        // Count nonempty ranges first so only the final array and decoded items escape.
        ReadOnlySpan<char> text = value;
        int count = CountListItems(text);
        if (count == 0) return [];
        var result = new byte[count][];
        for (int i = 0; i < result.Length; i++)
            result[i] = DecodeBase64Item(NextListItem(ref text));
        return result;
    }

    private static byte[] DecodeBase64Item(ReadOnlySpan<char> chars)
    {
        int maxBytes = Base64.GetMaxDecodedFromUtf8Length(chars.Length);
        if (maxBytes == 0)
        {
            if (!Convert.TryFromBase64Chars(chars, Span<byte>.Empty, out _))
                ThrowInvalidBase64(chars);
            return [];
        }

        byte[]? rented = maxBytes > 256 ? ArrayPool<byte>.Shared.Rent(maxBytes) : null;
        StackBuffer256<byte> scratchStorage = default;
        Span<byte> scratch = rented is not null ? rented.AsSpan(0, maxBytes) : scratchStorage.AsSpan(maxBytes);
        try
        {
            if (!Convert.TryFromBase64Chars(chars, scratch, out int written))
                ThrowInvalidBase64(chars);
            return written == 0 ? [] : scratch[..written].ToArray();
        }
        finally
        {
            if (rented is not null)
                ArrayPool<byte>.Shared.Return(rented, clearArray: true);
        }
    }

    [DoesNotReturn]
    private static void ThrowInvalidBase64(ReadOnlySpan<char> chars)
    {
        _ = Convert.FromBase64String(chars.ToString());
        throw new FormatException("The input is not a valid Base-64 string.");
    }
}
