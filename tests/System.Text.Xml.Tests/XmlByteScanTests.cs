using System.Runtime.Intrinsics;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Internal;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class XmlByteScanTests
{
    private static bool CheckBlock(ReadOnlySpan<byte> bytes) => bytes.Length switch
    {
        8 => XmlByteScan.IsValidBlock(Vector64.Create(bytes)),
        16 => XmlByteScan.IsValidBlock(Vector128.Create(bytes)),
        32 => XmlByteScan.IsValidBlock(Vector256.Create(bytes)),
        64 => XmlByteScan.IsValidBlock(Vector512.Create(bytes)),
        _ => throw new ArgumentOutOfRangeException(nameof(bytes))
    };

    [Theory]
    [InlineData(8)]
    [InlineData(16)]
    [InlineData(32)]
    [InlineData(64)]
    public void Blocks_CheckEveryByteInEveryLane(int width)
    {
        byte[] block = new byte[width];
        Array.Fill(block, (byte)'\n');
        for (int i = 0; i < block.Length; i++)
        {
            for (int b = 0; b <= byte.MaxValue; b++)
            {
                block[i] = (byte)b;
                Assert.Equal(b is 9 or 10 or 13 or >= 32, CheckBlock(block));
            }
            block[i] = (byte)'x';
        }
        for (int i = 0; i <= block.Length - 3; i++)
        {
            Array.Fill(block, (byte)'x');
            block[i] = 0xEF;
            block[i + 1] = 0xBF;
            for (int b = 0x80; b <= 0xBF; b++)
            {
                block[i + 2] = (byte)b;
                Assert.Equal(b < 0xBE, CheckBlock(block));
            }
        }
    }

    [Fact]
    public void Spans_CheckEveryBoundaryAndTruncatedPrefix()
    {
        byte[] buffer = new byte[192];
        for (int n = 0; n <= 136; n++)
        {
            var bytes = buffer.AsSpan(1 + n % 31, n);
            bytes.Fill((byte)'\t');
            Assert.True(Utf8XmlPrimitives.HasNoForbiddenXmlBytes(bytes));
            for (int i = 0; i < n; i++)
            {
                bytes[i] = 0;
                Assert.False(Utf8XmlPrimitives.HasNoForbiddenXmlBytes(bytes));
                bytes[i] = 0xEF;
                if (i + 1 < n) bytes[i + 1] = 0xBF;
                if (i + 2 < n)
                {
                    bytes[i + 2] = 0xBD;
                    Assert.True(Utf8XmlPrimitives.HasNoForbiddenXmlBytes(bytes));
                    bytes[i + 2] = 0xBE;
                    Assert.False(Utf8XmlPrimitives.HasNoForbiddenXmlBytes(bytes));
                    bytes[i + 2] = 0xBF;
                    Assert.False(Utf8XmlPrimitives.HasNoForbiddenXmlBytes(bytes));
                    bytes[i + 2] = (byte)'x';
                }
                else
                {
                    // A partial prefix fails UTF-8 validation, independently of XML legality.
                    Assert.True(Utf8XmlPrimitives.HasNoForbiddenXmlBytes(bytes));
                    Assert.False(Utf8XmlPrimitives.IsValidXmlUtf8(bytes));
                }
                bytes[i] = (byte)'\r';
                if (i + 1 < n) bytes[i + 1] = (byte)'\n';
            }
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(31)]
    [InlineData(62)]
    [InlineData(63)]
    [InlineData(64)]
    [InlineData(128)]
    public void Writer_PreservesFirstUtf8AndXmlDiagnostics(int pad)
    {
        byte[] prefix = Encoding.UTF8.GetBytes(new string('a', pad));
        byte[] suffix = Encoding.UTF8.GetBytes(new string('b', 96));
        foreach (byte[] illegal in new byte[][] { [1], [0xEF, 0xBF, 0xBE], [0xEF, 0xBF, 0xBF] })
        {
            byte[] badXml = [.. prefix, .. illegal, .. suffix, 0xC0];
            var first = Assert.Throws<ArgumentException>(() => Utf8XmlWriter.ValidateUtf8XmlCharacters(badXml));
            Assert.Equal("value", first.ParamName);
            Assert.StartsWith("An invalid XML character was supplied.", first.Message, StringComparison.Ordinal);
            byte[] badUtf8 = [.. prefix, 0xC0, .. suffix, .. illegal];
            var second = Assert.Throws<ArgumentException>(() => Utf8XmlWriter.ValidateUtf8XmlCharacters(badUtf8));
            Assert.Equal("value", second.ParamName);
            Assert.StartsWith("Invalid or incomplete UTF-8 was supplied.", second.Message, StringComparison.Ordinal);
            Assert.False(Utf8XmlPrimitives.IsValidXmlUtf8(badXml));
            Assert.False(Utf8XmlPrimitives.IsValidXmlUtf8(badUtf8));
        }
    }

    [Fact]
    public void NameEndScansPreserveDelimiterSetsAndSliceBounds()
    {
        byte[] data = new byte[139];
        data.AsSpan().Fill((byte)'>');
        Span<byte> value = data.AsSpan(1, 137);
        value.Fill((byte)'z');
        Assert.Equal(-1, XmlByteScan.IndexOfOpenNameEnd(value));
        Assert.Equal(-1, XmlByteScan.IndexOfTokenNameEnd(value));
        for (int offset = 0; offset < value.Length; offset++)
        {
            for (int n = 0; n <= 255; n++)
            {
                value[offset] = (byte)n;
                bool open = n is 9 or 10 or 13 or 32 or '/' or '>';
                bool token = open || n is '=' or '?';
                Assert.Equal(open ? offset : -1, XmlByteScan.IndexOfOpenNameEnd(value));
                Assert.Equal(token ? offset : -1, XmlByteScan.IndexOfTokenNameEnd(value));
            }
            value[offset] = (byte)'z';
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    [InlineData(32)]
    [InlineData(63)]
    [InlineData(64)]
    [InlineData(128)]
    public void FastNameComparisonAndOpeningTagUseExactNames(int length)
    {
        string prefix = new('A', length);
        Assert.True(FastXmlReader.IsName(Encoding.UTF8.GetBytes(prefix), prefix));
        Assert.False(FastXmlReader.IsName(Encoding.UTF8.GetBytes(prefix + "a"), prefix + "A"));
        Assert.True(FastXmlReader.IsName(Encoding.UTF8.GetBytes(prefix + "Ω\U00010000"), prefix + "Ω\U00010000"));
        Assert.False(FastXmlReader.IsName(Encoding.UTF8.GetBytes(prefix + "é"), prefix + "aa"));
        Assert.False(FastXmlReader.IsName(new byte[] { 0xFF }, "ÿ"));
        Assert.False(FastXmlReader.IsName("é"u8, "\uD800"));

        string name = prefix + "n:item";
        var reader = new FastXmlReader(Encoding.UTF8.GetBytes(
            "<" + name + "\tx='a>b' xmlns:" + prefix + "n='urn:sample'/>"));
        Assert.True(FastXmlReader.IsName(reader.SkipRootOpenTag(), name));
        Assert.True(reader.HasNamespacePrefix);
        Assert.True(reader.IsSelfClosing);
        Assert.False(reader.StructuralError);
        Assert.Equal("a>b", reader.ReadAttribute("x"));
    }
}
