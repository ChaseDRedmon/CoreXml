using System;
using System.Text;
using System.Xml;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

// Read-fidelity fixes for the generated one-pass path, each derived from a divergence between
// FastXmlReader and the reflection reader / BCL XmlReader (probe evidence: no-space self-closing
// scan, numeric-reference overflow and hex marker, illegal literal characters, and astral
// surrogate-pair construction). Every fact fails on the pre-fix reader.

public class FidelityItems
{
    public string[] Items { get; set; } = Array.Empty<string>();
}

[XmlSerializable(typeof(FidelityItems))]
public partial class FidelityItemsContext : XmlSerializerContext;

public class FidelityTxt
{
    [XmlText] public string T { get; set; } = "";
}

[XmlSerializable(typeof(FidelityTxt))]
public partial class FidelityTxtContext : XmlSerializerContext;

public class FidelityAttrs
{
    [XmlAttribute("A")] public string A { get; set; } = "x";
}

[XmlSerializable(typeof(FidelityAttrs))]
public partial class FidelityAttrsContext : XmlSerializerContext;

public sealed class FastPathReadFidelityTests
{
    private static byte[] Utf(string s) => Encoding.UTF8.GetBytes(s);

    [Theory]
    [InlineData(0)]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(31)]
    [InlineData(32)]
    [InlineData(63)]
    [InlineData(64)]
    [InlineData(4095)]
    public void LiteralText_MatchesXmlReaderAcrossScanBoundaries(int prefixLength)
    {
        string prefix = new('x', prefixLength);
        var ctx = new FidelityTxtContext(new XmlSerializerOptions());
        foreach (string suffix in new[]
        {
            " ~\u007F", "]", "]]", "]]&gt;", "]]\r\n>", "]&amp;\r", "René", "漢字", "😀",
            "\t\né", "&amp;]]", "]]<!--gap-->&gt;", "<![CDATA[é\r\n]]>end"
        })
        {
            string xml = $"<FidelityTxt>{prefix}{suffix}</FidelityTxt>";
            using var reference = XmlReader.Create(new System.IO.StringReader(xml));
            reference.MoveToContent();
            string expected = reference.ReadElementContentAsString();
            byte[] bytes = Utf(xml);
            Assert.True(ctx.TryDeserialize(typeof(FidelityTxt), bytes, out var fast));
            Assert.Equal(expected, Assert.IsType<FidelityTxt>(fast).T);
            Assert.Equal(expected, S.Deserialize<FidelityTxt>(bytes)!.T);
        }
    }

    [Theory]
    [InlineData("5D5D3E")] // ]]>
    [InlineData("26616D703B5D5D3E")]
    [InlineData("0D5D5D3E")]
    [InlineData("01")]
    [InlineData("80")]
    [InlineData("C3")]
    [InlineData("C0AF")]
    [InlineData("EDA080")]
    [InlineData("EFBFBE")]
    public void LiteralText_RejectsForbiddenSequencesAfterAscii(string hex)
    {
        var ctx = new FidelityTxtContext(new XmlSerializerOptions());
        foreach (int length in new[] { 0, 15, 31, 63, 4095 })
        {
            byte[] bytes = [.. Utf("<FidelityTxt>"), .. Utf(new string('x', length)),
                .. Convert.FromHexString(hex), .. Utf("</FidelityTxt>")];
            Assert.False(ctx.TryDeserialize(typeof(FidelityTxt), bytes, out _));
        }
    }

    [Fact]
    public void NoSpaceSelfClosingItem_ReadsLike_TheSpacedForm()
    {
        var tight = new FidelityItemsContext(new XmlSerializerOptions());
        var spaced = new FidelityItemsContext(new XmlSerializerOptions());
        Assert.True(tight.TryDeserialize(typeof(FidelityItems), Utf("<FidelityItems><Items><Item/></Items></FidelityItems>"), out object? tightValue));
        Assert.True(spaced.TryDeserialize(typeof(FidelityItems), Utf("<FidelityItems><Items><Item /></Items></FidelityItems>"), out object? spacedValue));
        var tightModel = Assert.IsType<FidelityItems>(tightValue);
        var spacedModel = Assert.IsType<FidelityItems>(spacedValue);
        Assert.Equal(spacedModel.Items, tightModel.Items);
        Assert.Equal(new[] { "" }, tightModel.Items);
    }

    [Fact]
    public void AstralCharacterReference_FormsASurrogatePair_NotAFillerRun()
    {
        var ctx = new FidelityTxtContext(new XmlSerializerOptions());
        Assert.True(ctx.TryDeserialize(typeof(FidelityTxt), Utf("<FidelityTxt>&#x10000;</FidelityTxt>"), out object? first));
        Assert.True(ctx.TryDeserialize(typeof(FidelityTxt), Utf("<FidelityTxt>&#x1F600;</FidelityTxt>"), out object? second));
        var text = Assert.IsType<FidelityTxt>(first).T;
        // The pre-fix reader bound new string((char)high, (char)low) to the (char, int) overload:
        // a lone-surrogate filler run instead of the two-character pair.
        Assert.Equal("\U00010000", text);
        Assert.Equal(2, text.Length);
        Assert.Equal("\U0001F600", Assert.IsType<FidelityTxt>(second).T);
    }

    [Fact]
    public void NumericReference_Overflow_RejectsWithoutWrapping_AndKeepsFullPrecision()
    {
        var ctx = new FidelityTxtContext(new XmlSerializerOptions());
        // 0x41 + 2^32: an unchecked int cast decoded this as 'A' before the fix.
        foreach (string xml in new[]
        {
            "<FidelityTxt>&#4294967361;</FidelityTxt>",
            "<FidelityTxt>&#x100000041;</FidelityTxt>",
            // 2^64: the long accumulator wrapped to zero; now it declines as malformed.
            "<FidelityTxt>&#18446744073709551616;</FidelityTxt>",
            // 2^64 + 'A': without the guard this wraps to exactly 65 and decoded as 'A' (review P3 —
            // the 2^64 row above already failed pre-fix via the old zero check, so it proves nothing here).
            "<FidelityTxt>&#18446744073709551681;</FidelityTxt>",
            "<FidelityTxt>&#x10000000000000041;</FidelityTxt>",
        })
        {
            Assert.False(ctx.TryDeserialize(typeof(FidelityTxt), Utf(xml), out _));
            Assert.Throws<XmlProcessingException>(() => S.Deserialize<FidelityTxt>(Utf(xml), ctx));
        }
        // #415: FastXmlReader declines cleanly instead of throwing XmlException so reflection reports XmlProcessingException.
        Assert.False(ctx.TryDeserialize(typeof(FidelityTxt), Utf("<FidelityTxt>&#99999999999;</FidelityTxt>"), out _));
        var ex = Assert.Throws<XmlProcessingException>(() => S.Deserialize<FidelityTxt>(Utf("<FidelityTxt>&#99999999999;</FidelityTxt>"), ctx));
        Assert.Contains("Unicode range", ex.Message);
    }

    [Fact]
    public void UpperXHexMarker_IsMalformed_AndTheMessageSpellsItOnce()
    {
        var ctx = new FidelityTxtContext(new XmlSerializerOptions());
        // The CharRef production allows only the lowercase 'x' marker; fast path declines cleanly (#415) so reflection rejects '&#X41;'.
        Assert.False(ctx.TryDeserialize(typeof(FidelityTxt), Utf("<FidelityTxt>&#X41;</FidelityTxt>"), out _));
        var ex = Assert.Throws<XmlProcessingException>(() => S.Deserialize<FidelityTxt>(Utf("<FidelityTxt>&#X41;</FidelityTxt>"), ctx));
        Assert.Contains("digits", ex.Message);
    }

    [Theory]
    [InlineData("<FidelityTxt>\u0001x</FidelityTxt>")]          // literal C0 control in text
    [InlineData("<FidelityTxt><![CDATA[\u0001]]></FidelityTxt>")]  // literal control inside CDATA
    [InlineData("<FidelityTxt>&#1;</FidelityTxt>")]             // reference decoding to a control
    [InlineData("<FidelityTxt>&#xFFFE;</FidelityTxt>")]         // Unicode non-character
    public void IllegalLiteralAndReferencedCharacters_Reject(string xml)
    {
        var ctx = new FidelityTxtContext(new XmlSerializerOptions());
        Assert.False(ctx.TryDeserialize(typeof(FidelityTxt), Utf(xml), out _));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<FidelityTxt>(Utf(xml), ctx));
    }

    [Theory]
    [InlineData("<FidelityAttrs/A=\"y\"></FidelityAttrs>")]  // slash-led attribute token, no space
    [InlineData("<FidelityAttrs /A=\"y\"></FidelityAttrs>")]
    public void SlashNotImmediatelyBeforeCloseTag_Declines_InsteadOfAccepting(string xml)
    {
        var ctx = new FidelityAttrsContext(new XmlSerializerOptions());
        Assert.False(ctx.TryDeserialize(typeof(FidelityAttrs), Utf(xml), out _));
        // The decline routes through the public entry to reflection, which reports its own error
        // (the library's fallback contract type, as pinned by FastPathStructureTests).
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<FidelityAttrs>(Utf(xml), new FidelityAttrsContext(new XmlSerializerOptions())));
    }

    [Fact]
    public void AttributeValues_ValidateLiteralsAndReferences_WithoutOverRejecting()
    {
        var ctx = new FidelityAttrsContext(new XmlSerializerOptions());
        foreach (string bad in new[]
        {
            "<FidelityAttrs A=\"x\u0001\"></FidelityAttrs>",
            "<FidelityAttrs A=\"&#1;\"></FidelityAttrs>",
            "<FidelityAttrs A=\"&#xFFFE;\"></FidelityAttrs>",
        })
        {
            Assert.False(ctx.TryDeserialize(typeof(FidelityAttrs), Utf(bad), out _));
            Assert.Throws<XmlProcessingException>(() => S.Deserialize<FidelityAttrs>(Utf(bad), ctx));
        }
        // A tab arriving by reference is legal and survives, matching reflection (issue #358 semantics).
        Assert.True(ctx.TryDeserialize(typeof(FidelityAttrs), Utf("<FidelityAttrs A=\"a&#9;b\"></FidelityAttrs>"), out object? ok));
        Assert.Equal("a\tb", Assert.IsType<FidelityAttrs>(ok).A);
    }

    [Fact]
    public void LegalContent_MatchesReflection_AcrossTheFixedFamily()
    {
        var options = new XmlSerializerOptions();
        foreach (var xml in new[]
        {
            "<FidelityTxt>\tx\n&#xD;&#10;&#9;x</FidelityTxt>",   // legal literal and referenced controls
            "<FidelityTxt>&#x10FFFF;</FidelityTxt>",               // top of the Char production
            "<FidelityTxt>&amp;&#38;&#60;&#62;&quot;&apos; text</FidelityTxt>",
        })
        {
            var bytes = Utf(xml);
            var ctx = new FidelityTxtContext(new XmlSerializerOptions());
            Assert.True(ctx.TryDeserialize(typeof(FidelityTxt), bytes, out object? fast));
            var reflection = S.Deserialize<FidelityTxt>(bytes, options);
            Assert.Equal(reflection!.T, Assert.IsType<FidelityTxt>(fast).T);
        }
    }
}
