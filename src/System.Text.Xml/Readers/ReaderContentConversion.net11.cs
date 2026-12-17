using System.Buffers.Text;

namespace System.Text.Xml;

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
            result[i] = Base64.DecodeFromChars(NextListItem(ref text));
        return result;
    }
}
