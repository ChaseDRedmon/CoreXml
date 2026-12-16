using System.Text;
using System.Text.Xml.Internal;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class FastPathEscapeTableShortValueTests
{
    [Theory]
    [InlineData(false, 15)]
    [InlineData(false, 16)]
    [InlineData(false, 17)]
    [InlineData(true, 15)]
    [InlineData(true, 16)]
    [InlineData(true, 17)]
    public void EscapedTail_RespectsAvailableSpaceAndAdjacentBytes(bool attribute, int length)
    {
        string mixed = "😀\r<\n漢&\t\"Ω>";
        string tail = mixed.PadRight(length, 'x');
        foreach (string value in new[]
        {
            "Ω & Co", "W & D", "a<b", "😀 + &", "&", "😀&x",
            new string('z', length - 1) + "&", new string('z', length - 2) + "&x", tail, mixed.PadLeft(length, 'y'),
            new string('z', length - 3) + "&😀", new string('<', length),
            new string(attribute ? '"' : '&', length), new string('a', 80) + "&" + tail
        })
        {
            FastWriteValidation.Validate(value);
            string encoded = value.Replace("&", "&amp;").Replace("<", "&lt;")
                .Replace(">", "&gt;").Replace("\r", "&#xD;");
            if (attribute)
                encoded = encoded.Replace("\"", "&quot;").Replace("\n", "&#xA;").Replace("\t", "&#x9;");

            byte[] expected = Encoding.UTF8.GetBytes("!" + encoded);
            int bound = value.Length * (attribute ? 6 : 5);
            foreach (int available in new[] { 0, expected.Length - 2, expected.Length - 1, bound - 1, bound, bound + 1 })
            {
                byte[] storage = new byte[available + 3];
                storage[0] = 0xA5;
                storage[^1] = 0x5A;
                var buffer = new FastUtf8Buffer(storage.AsSpan(1, available + 1));
                try
                {
                    buffer.WriteByte((byte)'!');
                    if (attribute) FastXmlEscape.WriteAttribute(ref buffer, value);
                    else FastXmlEscape.WriteText(ref buffer, value);

                    Assert.True(expected.AsSpan().SequenceEqual(buffer.WrittenSpan));
                    // A row of '<' fits in four bytes per character, even when the
                    // worst-case estimate for the entire value would require a rental.
                    if (available >= bound || (value[0] == '<' && available >= expected.Length - 1))
                        Assert.True(buffer.WrittenSpan.Overlaps(storage.AsSpan()));
                    Assert.Equal((byte)0xA5, storage[0]);
                    Assert.Equal((byte)0x5A, storage[^1]);
                }
                finally { buffer.Dispose(); }
            }
        }
    }
}
