using CoreXml;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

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

    [Test]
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
                Scalar.ParseEnum(input, typeof(Channel)).ShouldBeOfType<Channel>().ShouldBe(Channel.Read | Channel.Réception | Channel.送信);
                Scalar.ParseEnum(gap, typeof(Channel)).ShouldBeOfType<Channel>().ShouldBe(Channel.None);
            }
        }
    }
    [TestCase("Réception,")]
    [TestCase("READ")]
    [TestCase("R\u200Bead")]
    [TestCase("送信\uFEFF")]
    [TestCase("Read\u0001more")]
    [TestCase("Read\u007f")]
    [TestCase("3")]
    public void TheFirstUnknownNameRetainsItsOriginalSpelling(string token)
    {
        string input = "\u3000Read\r\n" + token + "\u0085later";
        var error = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Scalar.ParseEnum(input, typeof(Channel)));
        error.Message.ShouldBe("Instance validation error: XML value is not a valid value for global::CoreXml.Tests.XmlEnumSeparatorTests.Channel.");
    }
}
