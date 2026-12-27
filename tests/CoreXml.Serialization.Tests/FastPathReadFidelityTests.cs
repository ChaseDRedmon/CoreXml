using System;
using System.Text;
using System.Xml;
using CoreXml;
using CoreXml.Serialization;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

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
    [TestCase(0)]
    [TestCase(15)]
    [TestCase(16)]
    [TestCase(31)]
    [TestCase(32)]
    [TestCase(63)]
    [TestCase(64)]
    [TestCase(4095)]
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
            ctx.TryDeserialize(typeof(FidelityTxt), bytes, out var fast).ShouldBeTrue();
            fast.ShouldBeOfType<FidelityTxt>().T.ShouldBe(expected);
            S.Deserialize<FidelityTxt>(bytes)!.T.ShouldBe(expected);
        }
    }
    [TestCase("5D5D3E")] // ]]>
    [TestCase("26616D703B5D5D3E")]
    [TestCase("0D5D5D3E")]
    [TestCase("01")]
    [TestCase("80")]
    [TestCase("C3")]
    [TestCase("C0AF")]
    [TestCase("EDA080")]
    [TestCase("EFBFBE")]
    public void LiteralText_RejectsForbiddenSequencesAfterAscii(string hex)
    {
        var ctx = new FidelityTxtContext(new XmlSerializerOptions());
        foreach (int length in new[] { 0, 15, 31, 63, 4095 })
        {
            byte[] bytes = [.. Utf("<FidelityTxt>"), .. Utf(new string('x', length)),
                .. Convert.FromHexString(hex), .. Utf("</FidelityTxt>")];
            ctx.TryDeserialize(typeof(FidelityTxt), bytes, out _).ShouldBeFalse();
        }
    }

    [Test]
    public void NoSpaceSelfClosingItem_ReadsLike_TheSpacedForm()
    {
        var tight = new FidelityItemsContext(new XmlSerializerOptions());
        var spaced = new FidelityItemsContext(new XmlSerializerOptions());
        tight.TryDeserialize(typeof(FidelityItems), Utf("<FidelityItems><Items><Item/></Items></FidelityItems>"), out object? tightValue).ShouldBeTrue();
        spaced.TryDeserialize(typeof(FidelityItems), Utf("<FidelityItems><Items><Item /></Items></FidelityItems>"), out object? spacedValue).ShouldBeTrue();
        var tightModel = tightValue.ShouldBeOfType<FidelityItems>();
        var spacedModel = spacedValue.ShouldBeOfType<FidelityItems>();
        tightModel.Items.ShouldBe(spacedModel.Items);
        tightModel.Items.ShouldBe(new[] { "" });
    }

    [Test]
    public void AstralCharacterReference_FormsASurrogatePair_NotAFillerRun()
    {
        var ctx = new FidelityTxtContext(new XmlSerializerOptions());
        ctx.TryDeserialize(typeof(FidelityTxt), Utf("<FidelityTxt>&#x10000;</FidelityTxt>"), out object? first).ShouldBeTrue();
        ctx.TryDeserialize(typeof(FidelityTxt), Utf("<FidelityTxt>&#x1F600;</FidelityTxt>"), out object? second).ShouldBeTrue();
        var text = first.ShouldBeOfType<FidelityTxt>().T;
        // The pre-fix reader bound new string((char)high, (char)low) to the (char, int) overload:
        // a lone-surrogate filler run instead of the two-character pair.
        text.ShouldBe("\U00010000");
        text.Length.ShouldBe(2);
        second.ShouldBeOfType<FidelityTxt>().T.ShouldBe("\U0001F600");
    }

    [Test]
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
            ctx.TryDeserialize(typeof(FidelityTxt), Utf(xml), out _).ShouldBeFalse();
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<FidelityTxt>(Utf(xml), ctx));
        }
        // #415: FastXmlReader declines cleanly instead of throwing XmlException so reflection reports XmlProcessingException.
        ctx.TryDeserialize(typeof(FidelityTxt), Utf("<FidelityTxt>&#99999999999;</FidelityTxt>"), out _).ShouldBeFalse();
        var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<FidelityTxt>(Utf("<FidelityTxt>&#99999999999;</FidelityTxt>"), ctx));
        ex.Message.ShouldContain("Unicode range",Shouldly.Case.Sensitive);
    }

    [Test]
    public void UpperXHexMarker_IsMalformed_AndTheMessageSpellsItOnce()
    {
        var ctx = new FidelityTxtContext(new XmlSerializerOptions());
        // The CharRef production allows only the lowercase 'x' marker; fast path declines cleanly (#415) so reflection rejects '&#X41;'.
        ctx.TryDeserialize(typeof(FidelityTxt), Utf("<FidelityTxt>&#X41;</FidelityTxt>"), out _).ShouldBeFalse();
        var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<FidelityTxt>(Utf("<FidelityTxt>&#X41;</FidelityTxt>"), ctx));
        ex.Message.ShouldContain("digits",Shouldly.Case.Sensitive);
    }
    [TestCase("<FidelityTxt>\u0001x</FidelityTxt>")]          // literal C0 control in text
    [TestCase("<FidelityTxt><![CDATA[\u0001]]></FidelityTxt>")]  // literal control inside CDATA
    [TestCase("<FidelityTxt>&#1;</FidelityTxt>")]             // reference decoding to a control
    [TestCase("<FidelityTxt>&#xFFFE;</FidelityTxt>")]         // Unicode non-character
    public void IllegalLiteralAndReferencedCharacters_Reject(string xml)
    {
        var ctx = new FidelityTxtContext(new XmlSerializerOptions());
        ctx.TryDeserialize(typeof(FidelityTxt), Utf(xml), out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<FidelityTxt>(Utf(xml), ctx));
    }
    [TestCase("<FidelityAttrs/A=\"y\"></FidelityAttrs>")]  // slash-led attribute token, no space
    [TestCase("<FidelityAttrs /A=\"y\"></FidelityAttrs>")]
    public void SlashNotImmediatelyBeforeCloseTag_Declines_InsteadOfAccepting(string xml)
    {
        var ctx = new FidelityAttrsContext(new XmlSerializerOptions());
        ctx.TryDeserialize(typeof(FidelityAttrs), Utf(xml), out _).ShouldBeFalse();
        // The decline routes through the public entry to reflection, which reports its own error
        // (the library's fallback contract type, as pinned by FastPathStructureTests).
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<FidelityAttrs>(Utf(xml), new FidelityAttrsContext(new XmlSerializerOptions())));
    }

    [Test]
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
            ctx.TryDeserialize(typeof(FidelityAttrs), Utf(bad), out _).ShouldBeFalse();
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<FidelityAttrs>(Utf(bad), ctx));
        }
        // A tab arriving by reference is legal and survives, matching reflection (issue #358 semantics).
        ctx.TryDeserialize(typeof(FidelityAttrs), Utf("<FidelityAttrs A=\"a&#9;b\"></FidelityAttrs>"), out object? ok).ShouldBeTrue();
        ok.ShouldBeOfType<FidelityAttrs>().A.ShouldBe("a\tb");
    }

    [Test]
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
            ctx.TryDeserialize(typeof(FidelityTxt), bytes, out object? fast).ShouldBeTrue();
            var reflection = S.Deserialize<FidelityTxt>(bytes, options);
            fast.ShouldBeOfType<FidelityTxt>().T.ShouldBe(reflection!.T);
        }
    }
}
