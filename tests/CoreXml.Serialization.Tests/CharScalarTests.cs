using System.Globalization;
using System.Text;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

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
    [TestCase('A',"65")]
    [TestCase('\t',"9")]
    [TestCase('<',"60")]
    [TestCase('&',"38")]
    [TestCase(' ',"32")]
    [TestCase('\u00e9',"233")] // e-acute: code points above 127 are not special-cased
    [TestCase('\uffff',"65535")]
    [TestCase('\0',"0")] // the old wire form emitted a literal NUL code unit that writer character validation rejected; all 65536 code points now serialize as digits
    public void Output_is_the_decimal_code_point(char value, string text)
    {
        string xml = "<Char>" + text + "</Char>";
        Serializer.Serialize(value).ShouldBe(xml);
        Encoding.UTF8.GetString(Serializer.SerializeToUtf8Bytes(value)).ShouldBe(xml);
        Serializer.Deserialize<char>(xml).ShouldBe(value);
    }
    [TestCase(" 65 ",'A')] // whitespace tolerance matches the fixed-width unsigned contract and the BCL oracle
    [TestCase(" \t\r\n65 \r\n",'A')]
    [TestCase("0",'\0')]
    [TestCase("9",'\t')]
    [TestCase("233",'\u00e9')]
    [TestCase("65535",'\uffff')]
    public void Input_reads_the_decimal_code_point(string text, char expected) =>
        Serializer.Deserialize<char>("<Char>" + text + "</Char>").ShouldBe(expected);
    [TestCase("A")] // the literal character is no longer accepted; pre-#253 STX silently did
    [TestCase("+65")]
    [TestCase("-1")]
    [TestCase("one")]
    [TestCase("1.0")]
    [TestCase("")]
    [TestCase("   ")] // leading/trailing whitespace is allowed but never substitutes for digits
    public void Invalid_lexicals_throw_FormatException(string text) =>
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => Serializer.Deserialize<char>("<Char>" + text + "</Char>"));
    [TestCase("65536")]
    [TestCase("70000")]
    public void Out_of_range_throws_OverflowException_like_fixed_width_siblings(string text) =>
        ShouldlyTestExtensions.ShouldThrowExact<OverflowException>(() => Serializer.Deserialize<char>("<Char>" + text + "</Char>"));

    [Test]
    public async Task All_routes_share_the_code_point_contract()
    {
        const string xml = "<Char>65</Char>";
        Serializer.Deserialize(xml, typeof(char)).ShouldBe((object)'A');
        Serializer.Deserialize<char?>(xml).ShouldBe((char?)'A');
        Serializer.Deserialize<char>(Encoding.UTF8.GetBytes(xml)).ShouldBe('A');
        using (var sync = new MemoryStream(Encoding.UTF8.GetBytes(xml)))
        {
            Serializer.Deserialize<char>(sync).ShouldBe('A');
            sync.CanRead.ShouldBeTrue();
        }

        var members = Serializer.Deserialize<IndependentScalarMembers<char>>("<scalar a='65'><value>65</value></scalar>")!;
        members.Attribute.ShouldBe('A');
        members.Element.ShouldBe('A');
        Serializer.Deserialize<IndependentScalarText<char>>("<text>65</text>")!.Value.ShouldBe('A');

        string written = Serializer.Serialize(new IndependentScalarMembers<char> { Attribute = 'A', Element = 'B' });
        written.ShouldContain("a=\"65\"",Shouldly.Case.Sensitive); // attribute position uses the same code point (BCL oracle: Ch="65")
        written.ShouldContain("<value>66</value>",Shouldly.Case.Sensitive);

        string listXml = "<List><Item>65</Item></List>";
        Serializer.Deserialize<List<char>>(listXml).ShouldBe(new[] { 'A' });

        using (var asyncStream = new MemoryStream(Encoding.UTF8.GetBytes(xml)))
        {
            (await Serializer.DeserializeAsync<char>(asyncStream)).ShouldBe('A');
        }
        using (var listStream = new MemoryStream(Encoding.UTF8.GetBytes(listXml)))
        {
            await using var items = Serializer.DeserializeAsyncEnumerable<char>(listStream).GetAsyncEnumerator();
            (await items.MoveNextAsync()).ShouldBeTrue();
            items.Current.ShouldBe('A');
            (await items.MoveNextAsync()).ShouldBeFalse();
        }
    }

    [Test]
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
            Serializer.Serialize('A').ShouldBe("<Char>65</Char>");
            Serializer.Deserialize<char>("<Char>65</Char>").ShouldBe('A');
            Serializer.Serialize(new IndependentScalarMembers<char> { Attribute = 'A' }).ShouldContain("a=\"65\"",Shouldly.Case.Sensitive);
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }
}