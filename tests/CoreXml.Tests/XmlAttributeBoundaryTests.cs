using System.Text;
using CoreXml.Internal;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

public sealed class XmlAttributeBoundaryTests
{
    private static ReadOnlySpan<int> Sizes => [1, 2, 3, 4, 5, 6, 7, 8, 9, 15, 16, 17, 31, 32, 33, 63, 64, 65, 127, 128, 129, 1024];

    [Test]
    public void WhitespaceMasksCheckEveryByteIncludingUnalignedTails()
    {
        foreach (int n in Sizes)
        {
            byte[] data = new byte[n + 14];
            var space = data.AsSpan(7, n);
            for (int i = 0; i < n; i++) space[i] = " \t\r\n"u8[i % 4];
            XmlByteScan.IndexOfNonSpace(space).ShouldBe(-1);
            foreach (int i in new[] { 0, n / 2, n - 1 })
            {
                byte original = space[i];
                for (int b = 0; b < 256; b++)
                {
                    space[i] = (byte)b;
                    int expected = b is ' ' or '\t' or '\r' or '\n' ? -1 : i;
                    XmlByteScan.IndexOfNonSpace(space).ShouldBe(expected);
                }
                space[i] = original;
            }
        }
    }

    [Test]
    public void OnlyEqualsAndXmlWhitespaceEndAnAttributeName()
    {
        foreach (int n in Sizes)
        {
            byte[] data = new byte[n + 6];
            Array.Fill(data, (byte)'a');
            data[2] = data[^3] = (byte)'=';
            var bytes = data.AsSpan(3, n);
            XmlByteScan.IndexOfAttributeNameEnd(bytes).ShouldBe(-1);
            for (int i = 0; i < n; i++)
            {
                for (int b = 0; b < 256; b++)
                {
                    bytes[i] = (byte)b;
                    int expected = b is '=' or ' ' or '\r' or '\n' or '\t' ? i : -1;
                    XmlByteScan.IndexOfAttributeNameEnd(bytes).ShouldBe(expected);
                }
                bytes[i] = (byte)'a';
            }
        }
    }

    [Test]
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
            reader.SkipRootOpenTag().SequenceEqual("r"u8).ShouldBeTrue();
            reader.NextTag(out var tag).ShouldBeTrue();
            tag.SequenceEqual("a"u8).ShouldBeTrue();
            reader.IsSelfClosing.ShouldBeTrue();
            reader.NamespaceUri.ShouldBe("urn:a");
            reader.ReadAttribute(name).ShouldBe("a & >");
            reader.ReadAttribute(name + "x").ShouldBeNull();
            reader.IsNilElement().ShouldBeTrue();
            reader.NextTag(out _).ShouldBeTrue();
            reader.NamespaceUri.ShouldBeNull();
            reader.IsNilElement().ShouldBeFalse();
            reader.NextTag(out tag).ShouldBeFalse();
            tag.SequenceEqual("r"u8).ShouldBeTrue();
            reader.AtDocumentEnd().ShouldBeTrue();
            reader.StructuralError.ShouldBeFalse();
        }
    }
    [TestCase("a={0}unquoted b='v'")]
    [TestCase("a=unquoted{0}b='v'")]
    [TestCase("a='v'{0}a='w'")]
    [TestCase("a='v'b{0}='w'")]
    [TestCase("a{0}='v' {0}='w'")]
    [TestCase("a{0}=")]
    [TestCase("a/b{0}='w'")]
    [TestCase("a{0}\v='w'")]
    [TestCase("a{0}\f='w'")]
    [TestCase("a{0}\u00a0='w'")]
    public void InvalidAttributeCannotConsumeFollowingTag(string format)
    {
        foreach (int n in Sizes)
        {
            string body = string.Format(System.Globalization.CultureInfo.InvariantCulture, format, new string(' ', n));
            var reader = new FastXmlReader(Encoding.UTF8.GetBytes($"<r {body}/><s next='v'/>"));
            reader.SkipRootOpenTag();
            reader.StructuralError.ShouldBeTrue();
            reader.ReadAttribute("next").ShouldBeNull();
            reader.AtDocumentEnd().ShouldBeFalse();
        }
    }

    [Test]
    public void NonXmlSpaceAfterTheRootIsNotSkipped()
    {
        foreach (int n in Sizes)
        {
            var reader = new FastXmlReader(Encoding.UTF8.GetBytes($"<a/>{new string(' ', n)}\u00a0"));
            reader.SkipRootOpenTag();
            reader.AtDocumentEnd().ShouldBeFalse();
        }
    }
}
