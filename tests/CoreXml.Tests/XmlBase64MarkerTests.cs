using System.Text;
using CoreXml.Internal;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

public sealed class XmlBase64MarkerTests
{
    [Test]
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
                end.ShouldBe(code == '<' ? position : 268);
                special.ShouldBe(code <= '&' ? position : -1);
            }
        }
    }

    [Test]
    public void SearchDoesNotIncludeBytesBeyondTheSpan()
    {
        byte[] buffer = new byte[320];
        foreach (int offset in new[] { 0, 3, 31 })
        for (int length = 0; length <= 257; length++)
        {
            Span<byte> data = buffer.AsSpan(offset, length);
            data.Fill((byte)'A');
            buffer[offset + length] = (byte)'<';
            XmlBase64Whitespace.FindMarkup(data, out int special).ShouldBe(-1);
            special.ShouldBe(-1);
            if (data.IsEmpty) continue;
            data[^1] = (byte)'\t';
            XmlBase64Whitespace.FindMarkup(data, out special).ShouldBe(-1);
            special.ShouldBe(-1);
            data[^1] = (byte)'<';
            XmlBase64Whitespace.FindMarkup(data, out special).ShouldBe(length - 1);
            special.ShouldBe(-1);
        }
    }

    [Test]
    public void EarlierBlockWinsEvenWhenTheNextHitHasALowerLaneNumber()
    {
        byte[] data = new byte[273];
        foreach (int width in new[] { 8, 16, 32, 64 })
        foreach (int first in new[] { width - 1, 3 * width - 1 })
        {
            Array.Fill(data, (byte)'A');
            data[first] = (byte)'<';
            data[first + 1] = (byte)'&';
            XmlBase64Whitespace.FindMarkup(data, out int special).ShouldBe(first);
            special.ShouldBe(-1);
            data[first] = (byte)' ';
            data[first + 1] = (byte)'<';
            XmlBase64Whitespace.FindMarkup(data, out special).ShouldBe(first + 1);
            special.ShouldBe(first);
            data[first + 1] = (byte)'&';
            data[^1] = (byte)'<';
            XmlBase64Whitespace.FindMarkup(data, out special).ShouldBe(data.Length - 1);
            special.ShouldBe(first);
        }
    }

    [Test]
    public void WhitespaceBeforeAReferenceOrMarkupPreservesTheFollowingScalars()
    {
        foreach (int length in new[] { 0, 28, 60, 124, 128, 252, 4096 })
        foreach (string tail in new[] { "TWFu", "T&#87;Fu", "T<!--x-->WFu", "T<?note x?>WFu", "T<![CDATA[WF]]>u" })
        {
            string prefix = new string('A', length);
            byte[] data = Encoding.UTF8.GetBytes("<r><b>" + prefix + " \t" + tail +
                "</b><i>7&#51;</i><ok>true</ok></r>");
            var reader = new FastXmlReader(data);
            reader.SkipRootOpenTag().SequenceEqual("r"u8).ShouldBeTrue();
            (reader.NextTag(out var name) && name.SequenceEqual("b"u8)).ShouldBeTrue();
            reader.TryReadBase64(out byte[] decoded).ShouldBeTrue();
            decoded.ShouldBe(Convert.FromBase64String(prefix + "TWFu"));
            (reader.NextTag(out name) && name.SequenceEqual("i"u8)).ShouldBeTrue();
            reader.TryReadInt32(out int number).ShouldBeTrue();
            number.ShouldBe(73);
            (reader.NextTag(out name) && name.SequenceEqual("ok"u8)).ShouldBeTrue();
            (reader.TryReadBoolean(out bool flag) && flag).ShouldBeTrue();
            reader.NextTag(out _).ShouldBeFalse();
            reader.AtDocumentEnd().ShouldBeTrue();
            reader.StructuralError.ShouldBeFalse();
        }
    }

    [Test]
    public void InvalidOrMissingEndTagsLatchStructuralError()
    {
        foreach (string suffix in new[] { "", "<", "</b", "</other>", "<child/>", " </other>", " \t", " &#65;</other>" })
        {
            var reader = new FastXmlReader(Encoding.UTF8.GetBytes("<r><b>" + new string('A', 256) + suffix));
            _ = reader.SkipRootOpenTag();
            reader.NextTag(out _).ShouldBeTrue();
            reader.TryReadBase64(out byte[] result).ShouldBeFalse();
            result.ShouldBeEmpty();
            reader.StructuralError.ShouldBeTrue();
        }
    }

    [Test]
    public void AnInvalidByteIsNeverRemovedAsXmlWhitespace()
    {
        foreach (int code in new[] { 0, 1, 11, 12, 31, 33, 37, 39, 127, 128, 255 })
        {
            byte[] data = Encoding.UTF8.GetBytes("<r><b>" + new string('A', 256) + "</b></r>");
            data[6 + 127] = (byte)code;
            var reader = new FastXmlReader(data);
            _ = reader.SkipRootOpenTag();
            reader.NextTag(out _).ShouldBeTrue();
            reader.TryReadBase64(out byte[] result).ShouldBeFalse();
            result.ShouldBeEmpty();
            reader.StructuralError.ShouldBeTrue();
        }
    }
}
