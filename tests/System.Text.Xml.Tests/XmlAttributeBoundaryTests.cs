using System.Text;
using System.Text.Xml.Internal;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class XmlAttributeBoundaryTests
{
    private static ReadOnlySpan<int> Sizes => [1, 2, 3, 4, 5, 6, 7, 8, 9, 15, 16, 17, 31, 32, 33, 63, 64, 65, 127, 128, 129, 1024];

    [Fact]
    public void WhitespaceMasksCheckEveryByteIncludingUnalignedTails()
    {
        foreach (int n in Sizes)
        {
            byte[] data = new byte[n + 14];
            var space = data.AsSpan(7, n);
            for (int i = 0; i < n; i++) space[i] = " \t\r\n"u8[i % 4];
            Assert.Equal(-1, XmlByteScan.IndexOfNonSpace(space));
            foreach (int i in new[] { 0, n / 2, n - 1 })
            {
                byte original = space[i];
                for (int b = 0; b < 256; b++)
                {
                    space[i] = (byte)b;
                    int expected = b is ' ' or '\t' or '\r' or '\n' ? -1 : i;
                    Assert.Equal(expected, XmlByteScan.IndexOfNonSpace(space));
                }
                space[i] = original;
            }
        }
    }

    [Fact]
    public void OnlyEqualsAndXmlWhitespaceEndAnAttributeName()
    {
        foreach (int n in Sizes)
        {
            byte[] data = new byte[n + 6];
            Array.Fill(data, (byte)'a');
            data[2] = data[^3] = (byte)'=';
            var bytes = data.AsSpan(3, n);
            Assert.Equal(-1, XmlByteScan.IndexOfAttributeNameEnd(bytes));
            for (int i = 0; i < n; i++)
            {
                for (int b = 0; b < 256; b++)
                {
                    bytes[i] = (byte)b;
                    int expected = b is '=' or ' ' or '\r' or '\n' or '\t' ? i : -1;
                    Assert.Equal(expected, XmlByteScan.IndexOfAttributeNameEnd(bytes));
                }
                bytes[i] = (byte)'a';
            }
        }
    }

    [Fact]
    public void ReadTagAndAttributeAcrossDelimiterAndNamespaceBoundaries()
    {
        foreach (int n in Sizes)
        {
            string gap = new string(' ', n - 1) + "\r\n\t "[n % 4];
            string name = new string('x', n) + "é";
            var reader = new FastXmlReader(Encoding.UTF8.GetBytes(
                $"<r>{gap}<!--x-->{gap}<a{gap}xmlns{gap}={gap}'urn:a'{gap}" +
                $"xmlns:p{gap}={gap}'http://www.w3.org/2001/XMLSchema-instance'{gap}" +
                $"{name}{gap}={gap}'a &amp; >'{gap}p:nil{gap}={gap}'true'{gap}/>" +
                $"{gap}<a{gap}/>{gap}</r>{gap}<?end?>{gap}"));
            Assert.True(reader.SkipRootOpenTag().SequenceEqual("r"u8));
            Assert.True(reader.NextTag(out var tag));
            Assert.True(tag.SequenceEqual("a"u8));
            Assert.True(reader.IsSelfClosing);
            Assert.Equal("urn:a", reader.NamespaceUri);
            Assert.Equal("a & >", reader.ReadAttribute(name));
            Assert.Null(reader.ReadAttribute(name + "x"));
            Assert.True(reader.IsNilElement());
            Assert.True(reader.NextTag(out _));
            Assert.Null(reader.NamespaceUri);
            Assert.False(reader.IsNilElement());
            Assert.False(reader.NextTag(out tag));
            Assert.True(tag.SequenceEqual("r"u8));
            Assert.True(reader.AtDocumentEnd());
            Assert.False(reader.StructuralError);
        }
    }

    [Theory]
    [InlineData("a={0}unquoted b='v'")]
    [InlineData("a=unquoted{0}b='v'")]
    [InlineData("a='v'{0}a='w'")]
    [InlineData("a='v'b{0}='w'")]
    [InlineData("a{0}='v' {0}='w'")]
    [InlineData("a{0}=")]
    [InlineData("a/b{0}='w'")]
    [InlineData("a{0}\v='w'")]
    [InlineData("a{0}\f='w'")]
    [InlineData("a{0}\u00a0='w'")]
    public void InvalidAttributeCannotConsumeFollowingTag(string format)
    {
        foreach (int n in Sizes)
        {
            string body = string.Format(System.Globalization.CultureInfo.InvariantCulture, format, new string(' ', n));
            var reader = new FastXmlReader(Encoding.UTF8.GetBytes($"<r {body}/><s next='v'/>"));
            reader.SkipRootOpenTag();
            Assert.True(reader.StructuralError);
            Assert.Null(reader.ReadAttribute("next"));
            Assert.False(reader.AtDocumentEnd());
        }
    }

    [Fact]
    public void NonXmlSpaceAfterTheRootIsNotSkipped()
    {
        foreach (int n in Sizes)
        {
            var reader = new FastXmlReader(Encoding.UTF8.GetBytes($"<a/>{new string(' ', n)}\u00a0"));
            reader.SkipRootOpenTag();
            Assert.False(reader.AtDocumentEnd());
        }
    }
}
