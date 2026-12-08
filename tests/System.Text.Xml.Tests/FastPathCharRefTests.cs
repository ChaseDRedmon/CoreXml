using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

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
        Assert.True(fastPath, "expected the one-pass fast path to handle this model, not fall back to reflection");
        return (CharRefTextModel)value!;
    }

    [Fact]
    public void NumericDecimalCharRefDeserialize_UsesFastPath()
    {
        // &#123; must decode to '{'; the legacy reader emitted the raw "#123;".
        var xml = Encoding.UTF8.GetBytes("<CharRefTextModel>foo &#123; bar</CharRefTextModel>");
        var m = DeserializeViaFastPath(xml, out _);
        Assert.Equal("foo { bar", m.Text);
    }

    [Fact]
    public void NumericHexCharRefDeserialize_UsesFastPath()
    {
        var xml = Encoding.UTF8.GetBytes("<CharRefTextModel>&#x41;BC</CharRefTextModel>");
        var m = DeserializeViaFastPath(xml, out _);
        Assert.Equal("ABC", m.Text);
    }

    [Fact]
    public void NamedEntityBeforeMultibyteDeserialize_UsesFastPath()
    {
        // A named entity followed by a two-byte UTF-8 character; the legacy reader
        // appended non-entity bytes as single (char)s, corrupting multi-byte values.
        var xml = Encoding.UTF8.GetBytes("<CharRefTextModel>&amp;\u00e9</CharRefTextModel>");
        var m = DeserializeViaFastPath(xml, out _);
        Assert.Equal("&\u00e9", m.Text);
    }

    [Fact]
    public void MixedRefsAndMultibyteDeserialize_MatchesReflection()
    {
        var xml = Encoding.UTF8.GetBytes("<CharRefTextModel>&#x27; &amp; \u00e9 &#38;</CharRefTextModel>");
        var fast = DeserializeViaFastPath(xml, out _);
        var reflection = S.Deserialize<CharRefTextModel>(new MemoryStream(xml), Options)!;
        Assert.Equal(reflection.Text, fast.Text);
    }

    [Fact]
    public void UndefinedEntityDeserialize_Throws()
    {
        // 'foo' is not a predefined entity; well-formedness requires it to be rejected.
        var xml = Encoding.UTF8.GetBytes("<CharRefTextModel>&foo;</CharRefTextModel>");
        Assert.Throws<System.Xml.XmlException>(() => Context.TryDeserialize(typeof(CharRefTextModel), xml, out _));
    }

    [Fact]
    public void InvalidCodePointDeserialize_Throws()
    {
        // 0xD800 is a surrogate, which is not a valid character reference code point.
        var xml = Encoding.UTF8.GetBytes("<CharRefTextModel>&#xD800;</CharRefTextModel>");
        Assert.Throws<System.Xml.XmlException>(() => Context.TryDeserialize(typeof(CharRefTextModel), xml, out _));
    }
}
