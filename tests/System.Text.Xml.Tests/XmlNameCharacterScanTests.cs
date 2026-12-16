using System;
using System.Text;
using System.Text.Xml.Internal;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class XmlNameCharacterScanTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AsciiStartAndContinuationAreDistinctAcrossBlocks(bool fourth)
    {
        char[] name = new string('a', 137).ToCharArray();
        foreach (int index in new[] { 0, 1, 7, 8, 15, 16, 31, 32, 63, 64, 65, 128, 136 })
        {
            for (char c = '\0'; c < 128; c++)
            {
                name[index] = c;
                bool start = c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or '_';
                bool valid = start || (index > 0 && c is >= '0' and <= '9' or '.' or '-');
                Assert.Equal(valid, XmlNameCharacters.IsNCName(name, fourth));
                Assert.Equal(valid, XmlNameCharacters.IsUtf8NCName(Encoding.UTF8.GetBytes(name), fourth));
            }
            name[index] = 'a';
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FallbackRetainsTheEditionAndRejectsMalformedUnits(bool fourth)
    {
        foreach (int length in new[] { 0, 7, 8, 31, 32, 33, 63, 64, 65, 128, 129 })
        {
            string prefix = new('A', length);
            foreach (string scalar in new[] { "Ω", "é", "\U00010000", "\U000F0000" })
            {
                string value = prefix + scalar + "tail";
                bool valid = scalar.Length == 1 || (!fourth && string.Equals(scalar, "\U00010000", StringComparison.Ordinal));
                Assert.Equal(valid, XmlNameCharacters.IsNCName(value, fourth));
                Assert.Equal(valid, XmlNameCharacters.IsUtf8NCName(Encoding.UTF8.GetBytes(value), fourth));
            }
            Assert.False(XmlNameCharacters.IsNCName(prefix + "\uD800", fourth));
            Assert.False(XmlNameCharacters.IsNCName(prefix + "\uDC00z", fourth));
            byte[] broken = Encoding.UTF8.GetBytes(prefix + "ab");
            broken[^2] = 0xC2;
            Assert.False(XmlNameCharacters.IsUtf8NCName(broken, fourth));
            Assert.False(XmlNameCharacters.IsUtf8NCName(broken.AsSpan(0, broken.Length - 1), fourth));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void QualifiedNameReportsByteOffsetAndRejectsBadLocalName(bool fourth)
    {
        foreach (int length in new[] { 7, 8, 31, 32, 63, 64, 65, 128, 129 })
        {
            string prefix = new string('x', length) + "Ω";
            string local = "n" + new string('5', length) + "_-.";
            Assert.True(XmlNameCharacters.TryValidateUtf8QName(
                Encoding.UTF8.GetBytes(prefix + ":" + local), fourth, out int colon));
            Assert.Equal(length + 2, colon);
            foreach (string invalid in new[] { "1" + local, local + ":z", local + " ", "" })
            {
                Assert.False(XmlNameCharacters.TryValidateUtf8QName(
                    Encoding.UTF8.GetBytes(prefix + ":" + invalid), fourth, out colon));
                Assert.Equal(-1, colon);
            }
        }
    }
}
