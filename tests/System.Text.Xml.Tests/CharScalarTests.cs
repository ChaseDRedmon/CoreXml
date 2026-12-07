using System.Globalization;
using System.Text;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

// Wire-contract oracle (#253): stock BCL XmlSerializer (System.Xml.Serialization) observed on the pinned
// SDK 10.0.300 (raw output at /var/tmp/stx-bcl-char-oracle01/oracle-output.txt) writes char as its decimal
// Unicode code point - directly observed in element and attribute positions - and reads a whitespace-tolerant
// unsigned integer in [0, 65535]: " 65 " is accepted; the literal character ("A") and signs ("+65", "-1")
// are rejected as not being in a correct format; above-range values report a UInt16 range error. Text-position
// writes and the NUL boundary are derived extensions of that same scalar conversion (the observed positions
// share one code path) and are pinned here so any divergence fails. Expected values below derive from those
// observations, never STX self-serialization. Range failure follows this library's existing fixed-width
// sibling contract (OverflowException), matching the oracle's UInt16 range error.
public sealed class CharScalarTests
{
    [Theory]
    [InlineData('A', "65")]
    [InlineData('\t', "9")]
    [InlineData('<', "60")]
    [InlineData('&', "38")]
    [InlineData(' ', "32")]
    [InlineData('\u00e9', "233")] // e-acute: code points above 127 are not special-cased
    [InlineData('\uffff', "65535")]
    [InlineData('\0', "0")] // the old wire form emitted a literal NUL code unit that writer character validation rejected; all 65536 code points now serialize as digits
    public void Output_is_the_decimal_code_point(char value, string text)
    {
        string xml = "<Char>" + text + "</Char>";
        Assert.Equal(xml, Serializer.Serialize(value));
        Assert.Equal(xml, Encoding.UTF8.GetString(Serializer.SerializeToUtf8Bytes(value)));
        Assert.Equal(value, Serializer.Deserialize<char>(xml));
    }

    [Theory]
    [InlineData(" 65 ", 'A')] // whitespace tolerance matches the fixed-width unsigned contract and the BCL oracle
    [InlineData(" \t\r\n65 \r\n", 'A')]
    [InlineData("0", '\0')]
    [InlineData("9", '\t')]
    [InlineData("233", '\u00e9')]
    [InlineData("65535", '\uffff')]
    public void Input_reads_the_decimal_code_point(string text, char expected) =>
        Assert.Equal(expected, Serializer.Deserialize<char>("<Char>" + text + "</Char>"));

    [Theory]
    [InlineData("A")] // the literal character is no longer accepted; pre-#253 STX silently did
    [InlineData("+65")]
    [InlineData("-1")]
    [InlineData("one")]
    [InlineData("1.0")]
    [InlineData("")]
    [InlineData("   ")] // leading/trailing whitespace is allowed but never substitutes for digits
    public void Invalid_lexicals_throw_FormatException(string text) =>
        Assert.Throws<FormatException>(() => Serializer.Deserialize<char>("<Char>" + text + "</Char>"));

    [Theory]
    [InlineData("65536")]
    [InlineData("70000")]
    public void Out_of_range_throws_OverflowException_like_fixed_width_siblings(string text) =>
        Assert.Throws<OverflowException>(() => Serializer.Deserialize<char>("<Char>" + text + "</Char>"));

    [Fact]
    public async Task All_routes_share_the_code_point_contract()
    {
        const string xml = "<Char>65</Char>";
        Assert.Equal((object)'A', Serializer.Deserialize(xml, typeof(char)));
        Assert.Equal((char?)'A', Serializer.Deserialize<char?>(xml));
        Assert.Equal('A', Serializer.Deserialize<char>(Encoding.UTF8.GetBytes(xml)));
        using (var sync = new MemoryStream(Encoding.UTF8.GetBytes(xml)))
        {
            Assert.Equal('A', Serializer.Deserialize<char>(sync));
            Assert.True(sync.CanRead);
        }

        var members = Serializer.Deserialize<IndependentScalarMembers<char>>("<scalar a='65'><value>65</value></scalar>")!;
        Assert.Equal('A', members.Attribute);
        Assert.Equal('A', members.Element);
        Assert.Equal('A', Serializer.Deserialize<IndependentScalarText<char>>("<text>65</text>")!.Value);

        string written = Serializer.Serialize(new IndependentScalarMembers<char> { Attribute = 'A', Element = 'B' });
        Assert.Contains("a=\"65\"", written); // attribute position uses the same code point (BCL oracle: Ch="65")
        Assert.Contains("<value>66</value>", written);

        string listXml = "<List><Item>65</Item></List>";
        Assert.Equal(new[] { 'A' }, Serializer.Deserialize<List<char>>(listXml));

        using (var asyncStream = new MemoryStream(Encoding.UTF8.GetBytes(xml)))
        {
            Assert.Equal('A', await Serializer.DeserializeAsync<char>(asyncStream));
        }
        using (var listStream = new MemoryStream(Encoding.UTF8.GetBytes(listXml)))
        {
            await using var items = Serializer.DeserializeAsyncEnumerable<char>(listStream).GetAsyncEnumerator();
            Assert.True(await items.MoveNextAsync());
            Assert.Equal('A', items.Current);
            Assert.False(await items.MoveNextAsync());
        }
    }

    [Fact]
    public void Formatting_and_parsing_are_culture_invariant()
    {
        var previous = CultureInfo.CurrentCulture;
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NegativeSign = "negative";
        culture.NumberFormat.PositiveSign = "positive";
        culture.NumberFormat.NumberGroupSeparator = "_";
        try
        {
            CultureInfo.CurrentCulture = culture;
            Assert.Equal("<Char>65</Char>", Serializer.Serialize('A'));
            Assert.Equal('A', Serializer.Deserialize<char>("<Char>65</Char>"));
            Assert.Contains("a=\"65\"", Serializer.Serialize(new IndependentScalarMembers<char> { Attribute = 'A' }));
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }
}