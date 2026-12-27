using System.Runtime.Intrinsics;
using System.Text;
using CoreXml;
using CoreXml.Internal;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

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
    [TestCase(8)]
    [TestCase(16)]
    [TestCase(32)]
    [TestCase(64)]
    public void Blocks_CheckEveryByteInEveryLane(int width)
    {
        byte[] block = new byte[width];
        Array.Fill(block, (byte)'\n');
        for (int i = 0; i < block.Length; i++)
        {
            for (int b = 0; b <= byte.MaxValue; b++)
            {
                block[i] = (byte)b;
                CheckBlock(block).ShouldBe(b is 9 or 10 or 13 or >= 32);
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
                CheckBlock(block).ShouldBe(b < 0xBE);
            }
        }
    }

    [Test]
    public void Spans_CheckEveryBoundaryAndTruncatedPrefix()
    {
        byte[] buffer = new byte[192];
        for (int n = 0; n <= 136; n++)
        {
            var bytes = buffer.AsSpan(1 + n % 31, n);
            bytes.Fill((byte)'\t');
            Utf8XmlPrimitives.HasNoForbiddenXmlBytes(bytes).ShouldBeTrue();
            for (int i = 0; i < n; i++)
            {
                bytes[i] = 0;
                Utf8XmlPrimitives.HasNoForbiddenXmlBytes(bytes).ShouldBeFalse();
                bytes[i] = 0xEF;
                if (i + 1 < n) bytes[i + 1] = 0xBF;
                if (i + 2 < n)
                {
                    bytes[i + 2] = 0xBD;
                    Utf8XmlPrimitives.HasNoForbiddenXmlBytes(bytes).ShouldBeTrue();
                    bytes[i + 2] = 0xBE;
                    Utf8XmlPrimitives.HasNoForbiddenXmlBytes(bytes).ShouldBeFalse();
                    bytes[i + 2] = 0xBF;
                    Utf8XmlPrimitives.HasNoForbiddenXmlBytes(bytes).ShouldBeFalse();
                    bytes[i + 2] = (byte)'x';
                }
                else
                {
                    // A partial prefix fails UTF-8 validation, independently of XML legality.
                    Utf8XmlPrimitives.HasNoForbiddenXmlBytes(bytes).ShouldBeTrue();
                    Utf8XmlPrimitives.IsValidXmlUtf8(bytes).ShouldBeFalse();
                }
                bytes[i] = (byte)'\r';
                if (i + 1 < n) bytes[i + 1] = (byte)'\n';
            }
        }
    }
    [TestCase(0)]
    [TestCase(31)]
    [TestCase(62)]
    [TestCase(63)]
    [TestCase(64)]
    [TestCase(128)]
    public void Writer_PreservesFirstUtf8AndXmlDiagnostics(int pad)
    {
        byte[] prefix = Encoding.UTF8.GetBytes(new string('a', pad));
        byte[] suffix = Encoding.UTF8.GetBytes(new string('b', 96));
        foreach (byte[] illegal in new byte[][] { [1], [0xEF, 0xBF, 0xBE], [0xEF, 0xBF, 0xBF] })
        {
            byte[] badXml = [.. prefix, .. illegal, .. suffix, 0xC0];
            var first = ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => Utf8XmlWriter.ValidateUtf8XmlCharacters(badXml));
            first.ParamName.ShouldBe("value");
            first.Message.ShouldStartWith("An invalid XML character was supplied.",Shouldly.Case.Sensitive);
            byte[] badUtf8 = [.. prefix, 0xC0, .. suffix, .. illegal];
            var second = ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => Utf8XmlWriter.ValidateUtf8XmlCharacters(badUtf8));
            second.ParamName.ShouldBe("value");
            second.Message.ShouldStartWith("Invalid or incomplete UTF-8 was supplied.",Shouldly.Case.Sensitive);
            Utf8XmlPrimitives.IsValidXmlUtf8(badXml).ShouldBeFalse();
            Utf8XmlPrimitives.IsValidXmlUtf8(badUtf8).ShouldBeFalse();
        }
    }

    [Test]
    public void NameEndScansPreserveDelimiterSetsAndSliceBounds()
    {
        byte[] data = new byte[139];
        data.AsSpan().Fill((byte)'>');
        Span<byte> value = data.AsSpan(1, 137);
        value.Fill((byte)'z');
        XmlByteScan.IndexOfOpenNameEnd(value).ShouldBe(-1);
        XmlByteScan.IndexOfTokenNameEnd(value).ShouldBe(-1);
        for (int offset = 0; offset < value.Length; offset++)
        {
            for (int n = 0; n <= 255; n++)
            {
                value[offset] = (byte)n;
                bool open = n is 9 or 10 or 13 or 32 or '/' or '>';
                bool token = open || n is '=' or '?';
                XmlByteScan.IndexOfOpenNameEnd(value).ShouldBe(open ? offset : -1);
                XmlByteScan.IndexOfTokenNameEnd(value).ShouldBe(token ? offset : -1);
            }
            value[offset] = (byte)'z';
        }
    }
    [TestCase(0)]
    [TestCase(7)]
    [TestCase(32)]
    [TestCase(63)]
    [TestCase(64)]
    [TestCase(128)]
    public void FastNameComparisonAndOpeningTagUseExactNames(int length)
    {
        string prefix = new('A', length);
        FastXmlReader.IsName(Encoding.UTF8.GetBytes(prefix), prefix).ShouldBeTrue();
        FastXmlReader.IsName(Encoding.UTF8.GetBytes(prefix + "a"), prefix + "A").ShouldBeFalse();
        FastXmlReader.IsName(Encoding.UTF8.GetBytes(prefix + "Ω\U00010000"), prefix + "Ω\U00010000").ShouldBeTrue();
        FastXmlReader.IsName(Encoding.UTF8.GetBytes(prefix + "é"), prefix + "aa").ShouldBeFalse();
        FastXmlReader.IsName(new byte[] { 0xFF }, "ÿ").ShouldBeFalse();
        FastXmlReader.IsName("é"u8, "\uD800").ShouldBeFalse();

        string name = prefix + "n:item";
        var reader = new FastXmlReader(Encoding.UTF8.GetBytes(
            "<" + name + "\tx='a>b' xmlns:" + prefix + "n='urn:sample'/>"));
        FastXmlReader.IsName(reader.SkipRootOpenTag(), name).ShouldBeTrue();
        reader.HasNamespacePrefix.ShouldBeTrue();
        reader.IsSelfClosing.ShouldBeTrue();
        reader.StructuralError.ShouldBeFalse();
        reader.ReadAttribute("x").ShouldBe("a>b");
    }
}
