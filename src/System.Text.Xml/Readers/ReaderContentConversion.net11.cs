using System.Buffers.Text;

namespace System.Text.Xml;

internal static partial class ReaderContentConversion
{
    private static byte[] DecodeBase64(string value) =>
        Base64.DecodeFromChars(value.AsSpan().Trim(XmlWhitespace));

    private static byte[][] DecodeBase64List(string value)
    {
        // XML whitespace separates list items, but is allowed inside a scalar byte[].
        // Count nonempty ranges first so only the final array and decoded items escape.
        ReadOnlySpan<char> text = value;
        int count = 0;
        foreach (Range range in text.SplitAny(XmlWhitespace))
        {
            if (!text[range].IsEmpty) count++;
        }

        if (count == 0) return [];
        var result = new byte[count][];
        int index = 0;
        foreach (Range range in text.SplitAny(XmlWhitespace))
        {
            ReadOnlySpan<char> token = text[range];
            if (!token.IsEmpty) result[index++] = Base64.DecodeFromChars(token);
        }
        return result;
    }
}
