using System.Text;
using CoreXml;
using CoreXml.Serialization;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public class CharRefTextModel
{
    [XmlText] public string Text { get; set; } = string.Empty;
}

[XmlSerializable(typeof(CharRefTextModel))]
public partial class CharRefContext : XmlSerializerContext;

public sealed class FastPathCharRefTests
{
    private static readonly XmlSerializerOptions Options = new();
    private static readonly CharRefContext Context = new();

    /// <summary>Prove the generated fast path (not reflection fallback) handled the parse.</summary>
    private static CharRefTextModel DeserializeViaFastPath(byte[] xml, out bool fastPath)
    {
        object? value;
        fastPath = Context.TryDeserialize(typeof(CharRefTextModel), xml, out value);
        fastPath.ShouldBeTrue("expected the one-pass fast path to handle this model, not fall back to reflection");
        return (CharRefTextModel)value!;
    }

    [Test]
    public void NumericDecimalCharRefDeserialize_UsesFastPath()
    {
        // &#123; must decode to '{'; the legacy reader emitted the raw "#123;".
        var xml = Encoding.UTF8.GetBytes("<CharRefTextModel>foo &#123; bar</CharRefTextModel>");
        var m = DeserializeViaFastPath(xml, out _);
        m.Text.ShouldBe("foo { bar");
    }

    [Test]
    public void NumericHexCharRefDeserialize_UsesFastPath()
    {
        var xml = Encoding.UTF8.GetBytes("<CharRefTextModel>&#x41;BC</CharRefTextModel>");
        var m = DeserializeViaFastPath(xml, out _);
        m.Text.ShouldBe("ABC");
    }

    [Test]
    public void NamedEntityBeforeMultibyteDeserialize_UsesFastPath()
    {
        // A named entity followed by a two-byte UTF-8 character; the legacy reader
        // appended non-entity bytes as single (char)s, corrupting multi-byte values.
        var xml = Encoding.UTF8.GetBytes("<CharRefTextModel>&amp;\u00e9</CharRefTextModel>");
        var m = DeserializeViaFastPath(xml, out _);
        m.Text.ShouldBe("&\u00e9");
    }

    [Test]
    public void MixedRefsAndMultibyteDeserialize_MatchesReflection()
    {
        var xml = Encoding.UTF8.GetBytes("<CharRefTextModel>&#x27; &amp; \u00e9 &#38;</CharRefTextModel>");
        var fast = DeserializeViaFastPath(xml, out _);
        var reflection = S.Deserialize<CharRefTextModel>(new MemoryStream(xml), Options)!;
        fast.Text.ShouldBe(reflection.Text);
    }

    [Test]
    public void UndefinedEntityDeserialize_Throws()
    {
        // 'foo' is not a predefined entity; well-formedness requires it to be rejected.
        var xml = Encoding.UTF8.GetBytes("<CharRefTextModel>&foo;</CharRefTextModel>");
        Context.TryDeserialize(typeof(CharRefTextModel), xml, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<CharRefTextModel>(xml, Context));
    }

    [Test]
    public void InvalidCodePointDeserialize_Throws()
    {
        // 0xD800 is a surrogate, which is not a valid character reference code point.
        var xml = Encoding.UTF8.GetBytes("<CharRefTextModel>&#xD800;</CharRefTextModel>");
        Context.TryDeserialize(typeof(CharRefTextModel), xml, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<CharRefTextModel>(xml, Context));
    }

    [Test]
    public void CdataContentDeserialize_UsesFastPath()
    {
        // CDATA content is character data: preserved verbatim (the legacy scan dropped it entirely).
        var xml = Encoding.UTF8.GetBytes("<CharRefTextModel><![CDATA[abc]]></CharRefTextModel>");
        var m = DeserializeViaFastPath(xml, out _);
        m.Text.ShouldBe("abc");
    }

    [Test]
    public void CdataEntitiesStayLiteral_MatchesReflection()
    {
        // Entity markup inside CDATA is data, not a reference; the reflection path returns it raw.
        var xml = Encoding.UTF8.GetBytes("<CharRefTextModel><![CDATA[a &amp; b]]></CharRefTextModel>");
        var fast = DeserializeViaFastPath(xml, out _);
        var reflection = S.Deserialize<CharRefTextModel>(new MemoryStream(xml), Options)!;
        reflection.Text.ShouldBe("a &amp; b");
        fast.Text.ShouldBe(reflection.Text);
    }

    [Test]
    public void CdataLineEndsDeserialize_MatchesReflection()
    {
        // Oracle: a literal CRLF inside CDATA normalizes to LF like any other character data.
        var xml = Encoding.UTF8.GetBytes("<CharRefTextModel><![CDATA[a\r\nb]]></CharRefTextModel>");
        var fast = DeserializeViaFastPath(xml, out _);
        var reflection = S.Deserialize<CharRefTextModel>(new MemoryStream(xml), Options)!;
        fast.Text.ShouldBe(reflection.Text);
    }

    [Test]
    public void CarriageReturnReferenceDeserialize_UsesFastPath()
    {
        // &#xD; is decoded after line-end normalization, so the CR survives (XML line-end processing
        // model applies to literal character data only).
        var xml = Encoding.UTF8.GetBytes("<CharRefTextModel>a&#xD;b</CharRefTextModel>");
        var fast = DeserializeViaFastPath(xml, out _);
        fast.Text.ShouldBe("a\rb");
        var reflection = S.Deserialize<CharRefTextModel>(new MemoryStream(xml), Options)!;
        fast.Text.ShouldBe(reflection.Text);
    }

    [Test]
    public void LiteralCarriageReturnsStillNormalize_UsesFastPath()
    {
        // Control: literal CR and CRLF in character data still normalize to LF.
        var xml = Encoding.UTF8.GetBytes("<CharRefTextModel>a\r\nb\rc</CharRefTextModel>");
        var m = DeserializeViaFastPath(xml, out _);
        m.Text.ShouldBe("a\nb\nc");
    }

    [Test]
    public void MixedCdataAndRefsDeserialize_MatchesReflection()
    {
        // CDATA (containing markup characters), literal text and references interleaved.
        var xml = Encoding.UTF8.GetBytes("<CharRefTextModel>pre <![CDATA[x<y]]> post &#65;&#13;</CharRefTextModel>");
        var fast = DeserializeViaFastPath(xml, out _);
        var reflection = S.Deserialize<CharRefTextModel>(new MemoryStream(xml), Options)!;
        fast.Text.ShouldBe(reflection.Text);
    }
}
