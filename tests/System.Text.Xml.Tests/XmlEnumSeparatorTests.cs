using System.Text.Xml;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class XmlEnumSeparatorTests
{
    [Flags]
    private enum Channel
    {
        None = 0,
        Read = 1,
        Réception = 2,
        送信 = 4
    }

    [Fact]
    public void FlagsKeepUnicodeNamesAndAcceptAllWhitespaceRuns()
    {
        for (int code = char.MinValue; code <= char.MaxValue; code++)
        {
            char separator = (char)code;
            if (!char.IsWhiteSpace(separator)) continue;
            foreach (int length in new[] { 1, 7, 8, 16, 31, 32, 65, 512 })
            {
                string gap = new(separator, length);
                string input = gap + "Read" + gap + "Réception" + gap + "送信" + gap + "Read" + gap;
                Assert.Equal(Channel.Read | Channel.Réception | Channel.送信,
                    Assert.IsType<Channel>(Scalar.ParseEnum(input, typeof(Channel))));
                Assert.Equal(Channel.None, Assert.IsType<Channel>(Scalar.ParseEnum(gap, typeof(Channel))));
            }
        }
    }

    [Theory]
    [InlineData("Réception,")]
    [InlineData("READ")]
    [InlineData("R\u200Bead")]
    [InlineData("送信\uFEFF")]
    [InlineData("Read\u0001more")]
    [InlineData("Read\u007f")]
    [InlineData("3")]
    public void TheFirstUnknownNameRetainsItsOriginalSpelling(string token)
    {
        string input = "\u3000Read\r\n" + token + "\u0085later";
        var error = Assert.Throws<InvalidOperationException>(() => Scalar.ParseEnum(input, typeof(Channel)));
        Assert.Equal($"Instance validation error: '{token}' is not a valid value for global::SystemTextXml.Tests.XmlEnumSeparatorTests.Channel.",
            error.Message);
    }
}
