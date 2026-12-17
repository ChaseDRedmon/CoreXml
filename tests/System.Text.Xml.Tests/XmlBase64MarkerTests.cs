using System.Text;
using System.Text.Xml.Internal;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class XmlBase64MarkerTests
{
    [Fact]
    public void EveryByteAtBlockBoundariesMatchesAnUnsignedScan()
    {
        byte[] buffer = new byte[320];
        foreach (int offset in new[] { 0, 3, 15, 31 })
        foreach (int position in new[] { 0, 7, 8, 15, 16, 31, 32, 63, 64, 127, 128, 191, 192, 255, 256 })
        {
            Span<byte> data = buffer.AsSpan(offset, 272);
            data.Fill((byte)'A');
            data[268] = (byte)'<';
            data[269] = (byte)'&';
            for (int code = 0; code <= byte.MaxValue; code++)
            {
                data[position] = (byte)code;
                int end = XmlBase64Whitespace.FindMarkup(data, out int special);
                Assert.Equal(code == '<' ? position : 268, end);
                Assert.Equal(code <= '&' ? position : -1, special);
            }
        }
    }

    [Fact]
    public void SearchDoesNotIncludeBytesBeyondTheSpan()
    {
        byte[] buffer = new byte[320];
        foreach (int offset in new[] { 0, 3, 31 })
        for (int length = 0; length <= 257; length++)
        {
            Span<byte> data = buffer.AsSpan(offset, length);
            data.Fill((byte)'A');
            buffer[offset + length] = (byte)'<';
            Assert.Equal(-1, XmlBase64Whitespace.FindMarkup(data, out int special));
            Assert.Equal(-1, special);
            if (data.IsEmpty) continue;
            data[^1] = (byte)'\t';
            Assert.Equal(-1, XmlBase64Whitespace.FindMarkup(data, out special));
            Assert.Equal(-1, special);
            data[^1] = (byte)'<';
            Assert.Equal(length - 1, XmlBase64Whitespace.FindMarkup(data, out special));
            Assert.Equal(-1, special);
        }
    }

    [Fact]
    public void EarlierBlockWinsEvenWhenTheNextHitHasALowerLaneNumber()
    {
        byte[] data = new byte[273];
        foreach (int width in new[] { 8, 16, 32, 64 })
        foreach (int first in new[] { width - 1, 3 * width - 1 })
        {
            Array.Fill(data, (byte)'A');
            data[first] = (byte)'<';
            data[first + 1] = (byte)'&';
            Assert.Equal(first, XmlBase64Whitespace.FindMarkup(data, out int special));
            Assert.Equal(-1, special);
            data[first] = (byte)' ';
            data[first + 1] = (byte)'<';
            Assert.Equal(first + 1, XmlBase64Whitespace.FindMarkup(data, out special));
            Assert.Equal(first, special);
            data[first + 1] = (byte)'&';
            data[^1] = (byte)'<';
            Assert.Equal(data.Length - 1, XmlBase64Whitespace.FindMarkup(data, out special));
            Assert.Equal(first, special);
        }
    }

    [Fact]
    public void WhitespaceBeforeAReferenceOrMarkupPreservesTheFollowingScalars()
    {
        foreach (int length in new[] { 0, 28, 60, 124, 128, 252, 4096 })
        foreach (string tail in new[] { "TWFu", "T&#87;Fu", "T<!--x-->WFu", "T<?note x?>WFu", "T<![CDATA[WF]]>u" })
        {
            string prefix = new string('A', length);
            byte[] data = Encoding.UTF8.GetBytes("<r><b>" + prefix + " \t" + tail +
                "</b><i>7&#51;</i><ok>true</ok></r>");
            var reader = new FastXmlReader(data);
            Assert.True(reader.SkipRootOpenTag().SequenceEqual("r"u8));
            Assert.True(reader.NextTag(out var name) && name.SequenceEqual("b"u8));
            Assert.True(reader.TryReadBase64(out byte[] decoded));
            Assert.Equal(Convert.FromBase64String(prefix + "TWFu"), decoded);
            Assert.True(reader.NextTag(out name) && name.SequenceEqual("i"u8));
            Assert.True(reader.TryReadInt32(out int number));
            Assert.Equal(73, number);
            Assert.True(reader.NextTag(out name) && name.SequenceEqual("ok"u8));
            Assert.True(reader.TryReadBoolean(out bool flag) && flag);
            Assert.False(reader.NextTag(out _));
            Assert.True(reader.AtDocumentEnd());
            Assert.False(reader.StructuralError);
        }
    }

    [Fact]
    public void InvalidOrMissingEndTagsLatchStructuralError()
    {
        foreach (string suffix in new[] { "", "<", "</b", "</other>", "<child/>", " </other>", " \t", " &#65;</other>" })
        {
            var reader = new FastXmlReader(Encoding.UTF8.GetBytes("<r><b>" + new string('A', 256) + suffix));
            _ = reader.SkipRootOpenTag();
            Assert.True(reader.NextTag(out _));
            Assert.False(reader.TryReadBase64(out byte[] result));
            Assert.Empty(result);
            Assert.True(reader.StructuralError);
        }
    }

    [Fact]
    public void AnInvalidByteIsNeverRemovedAsXmlWhitespace()
    {
        foreach (int code in new[] { 0, 1, 11, 12, 31, 33, 37, 39, 127, 128, 255 })
        {
            byte[] data = Encoding.UTF8.GetBytes("<r><b>" + new string('A', 256) + "</b></r>");
            data[6 + 127] = (byte)code;
            var reader = new FastXmlReader(data);
            _ = reader.SkipRootOpenTag();
            Assert.True(reader.NextTag(out _));
            Assert.False(reader.TryReadBase64(out byte[] result));
            Assert.Empty(result);
            Assert.True(reader.StructuralError);
        }
    }
}
