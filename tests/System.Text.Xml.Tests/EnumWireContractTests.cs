using System.Text.Xml;
using System.Text.Xml.Serialization;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

// Stock-oracle-backed enum wire contract (#365). Every expectation below was observed against the
// BCL XmlSerializer on SDK 10.0.300/.NET 10.0.8 (oracle runs in /var/tmp/stx-bcl-enum-oracle01
// and -oracle02): ordinary enums read exact member names only — no trimming, numbers, commas,
// case variants or empty text; [Flags] reads whitespace-separated exact member names OR-combined
// (commas never split, duplicates and padding fine, numbers rejected); writes validate against the
// defined set and throw in the stock "Instance validation error" shape; flag combinations write
// space-separated ascending member names (Enum.Format "G" commas are NOT used).

public enum WireColor { Red, Green, Blue }

[Flags]
public enum WirePerm { None = 0, Read = 1, Write = 2, Execute = 4 }

public class ColorHolder { public WireColor E { get; set; } }
public class NullableColorHolder { public WireColor? E { get; set; } }
public class PermHolder { public WirePerm P { get; set; } }

public class ComplexHolder
{
    [XmlAttribute("e")] public WireColor E { get; set; }
}

public sealed class EnumWireContractTests
{
    private static string XmlOf<T>(T value) => Serializer.Serialize(value);

    private static string Element(string inner) => "<ColorHolder><E>" + inner + "</E></ColorHolder>";
    private static string PermElement(string inner) => "<PermHolder><P>" + inner + "</P></PermHolder>";

    // ---- writes: defined values ----

    [Fact]
    public void Ordinary_defined_value_writes_member_name()
    {
        Assert.Contains("<E>Green</E>", XmlOf(new ColorHolder { E = WireColor.Green }));
    }

    [Fact]
    public void Flags_combination_writes_space_separated_ascending_names()
    {
        // Constructed out of order to prove ascending-value ordering, not insertion order.
        string xml = XmlOf(new PermHolder { P = WirePerm.Execute | WirePerm.Read | WirePerm.Write });
        Assert.Contains("<P>Read Write Execute</P>", xml);
    }

    [Fact]
    public void Flags_none_writes_None()
    {
        Assert.Contains("<P>None</P>", XmlOf(new PermHolder { P = WirePerm.None }));
    }

    // ---- writes: undefined values throw in the stock shape ----

    [Fact]
    public void Ordinary_undefined_value_throws_stock_validation_error()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => XmlOf(new ColorHolder { E = (WireColor)7 }));
        Assert.Equal("Instance validation error: '7' is not a valid value for WireColor.", ex.Message);
    }

    [Fact]
    public void Flags_undefined_bit_throws_stock_validation_error()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => XmlOf(new PermHolder { P = (WirePerm)8 }));
        Assert.StartsWith("Instance validation error: '8' is not a valid value for WirePerm.", ex.Message);
    }

    // ---- reads: ordinary enum exact-name-only ----

    [Theory]
    [InlineData("Red")]
    [InlineData("Green")]
    [InlineData("Blue")]
    public void Ordinary_exact_member_name_reads(string name)
    {
        var holder = Serializer.Deserialize<ColorHolder>(Element(name));
        Assert.Equal(name, holder!.E.ToString());
    }

    [Theory]
    [InlineData("green")]      // case variant
    [InlineData("7")]          // numeric
    [InlineData("1")]          // defined numeric still rejects (stock-observed)
    [InlineData("Red, Green")] // comma list on a non-Flags enum
    [InlineData("Red Green")]  // space multi-token: no OR semantics for ordinary enums
    [InlineData("")]           // empty text
    [InlineData("Purple")]     // unknown name
    public void Ordinary_non_member_name_text_rejects(string text)
    {
        var ex = Assert.Throws<InvalidOperationException>(() => Serializer.Deserialize<ColorHolder>(Element(text)));
        Assert.Equal($"Instance validation error: '{text}' is not a valid value for WireColor.", ex.Message);
    }

    [Fact]
    public void Ordinary_padded_member_name_rejects_without_trimming()
    {
        // Stock does NOT trim enum values: '  Green  ' fails with the padded text in the message.
        var ex = Assert.Throws<InvalidOperationException>(() => Serializer.Deserialize<ColorHolder>(Element("  Green  ")));
        Assert.Equal("Instance validation error: '  Green  ' is not a valid value for WireColor.", ex.Message);
    }

    // ---- reads: [Flags] whitespace tokens OR-combined ----

    [Theory]
    [InlineData("Read Write", "Read, Write")]
    [InlineData("Read Write Execute", "Read, Write, Execute")]
    [InlineData("None Read", "Read")]          // None contributes nothing
    [InlineData("Read Read", "Read")]          // duplicates allowed
    [InlineData("  Read Write  ", "Read, Write")] // padding trimmed by token split
    [InlineData("Read", "Read")]
    public void Flags_whitespace_tokens_combine(string text, string expected)
    {
        var holder = Serializer.Deserialize<PermHolder>(PermElement(text));
        Assert.Equal(expected, holder!.P.ToString());
    }

    [Theory]
    [InlineData("Read, Write")]   // commas never split flag tokens
    [InlineData("3")]             // numeric rejected even for a defined combination
    [InlineData("read write")]   // case-sensitive tokens
    [InlineData("Read Purple")]  // unknown token names itself in the error
    public void Flags_non_token_text_rejects(string text)
    {
        Assert.Throws<InvalidOperationException>(() => Serializer.Deserialize<PermHolder>(PermElement(text)));
    }

    [Fact]
    public void Flags_bad_token_error_names_the_offending_token()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => Serializer.Deserialize<PermHolder>(PermElement("Read Purple")));
        Assert.Equal("Instance validation error: 'Purple' is not a valid value for WirePerm.", ex.Message);
    }

    // ---- nullable and member-route coverage ----

    [Fact]
    public void Nullable_enum_round_trips_value_and_nil()
    {
        string withValue = Serializer.Serialize(new NullableColorHolder { E = WireColor.Green });
        Assert.Contains("<E>Green</E>", withValue);
        Assert.Equal(WireColor.Green, Serializer.Deserialize<NullableColorHolder>(withValue)!.E);

        string nil = "<NullableColorHolder xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"><E xsi:nil=\"true\" /></NullableColorHolder>";
        Assert.Null(Serializer.Deserialize<NullableColorHolder>(nil)!.E);
    }

    [Fact]
    public void Enum_members_inside_complex_contracts_follow_the_same_contract()
    {
        // Attribute route binds through the scalar codec on both write and read.
        string attr = Serializer.Serialize(new ComplexHolder { E = WireColor.Green });
        Assert.Contains("e=\"Green\"", attr);
        Assert.Equal(WireColor.Green, Serializer.Deserialize<ComplexHolder>(attr)!.E);
        Assert.Throws<InvalidOperationException>(() => Serializer.Deserialize<ComplexHolder>("<ComplexHolder e=\"7\" />"));
    }

    // ---- round-trip closure ----

    [Theory]
    [InlineData(WireColor.Red)]
    [InlineData(WireColor.Green)]
    [InlineData(WireColor.Blue)]
    public void Ordinary_round_trips_through_element_text(WireColor value)
    {
        string xml = Serializer.Serialize(new ColorHolder { E = value });
        Assert.Equal(value, Serializer.Deserialize<ColorHolder>(xml)!.E);
    }

    public static IEnumerable<object[]> FlagValues =>
    [
        [WirePerm.None],
        [WirePerm.Read],
        [WirePerm.Read | WirePerm.Write],
        [WirePerm.Execute | WirePerm.Read | WirePerm.Write],
    ];

    [Theory]
    [MemberData(nameof(FlagValues))]
    public void Flags_round_trip_through_element_text(WirePerm value)
    {
        string xml = Serializer.Serialize(new PermHolder { P = value });
        Assert.Equal(value, Serializer.Deserialize<PermHolder>(xml)!.P);
    }
}