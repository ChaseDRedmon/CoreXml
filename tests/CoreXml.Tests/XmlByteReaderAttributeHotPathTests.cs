using System.Globalization;
using System.Text;
using CoreXml.Internal.Reader;
using CoreXml.Serialization;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class XmlByteReaderAttributeHotPathTests
{
    [XmlRoot("item")]
    public sealed class AttrHeavyModel
    {
        [XmlAttribute("keep")]
        public string? Keep { get; set; }

        [XmlAttribute("num")]
        public int Num { get; set; }

        [XmlText]
        public string? Text { get; set; }
    }

    [Test]
    public void Lazy_attribute_values_materialize_identically_across_all_accessors()
    {
        string xml = "<?xml version=\"1.0\" encoding=\"utf-8\" standalone=\"yes\"?>" +
                     "<r xmlns:p=\"urn:p\" empty=\"\" ascii=\"plain\" utf=\"café\" ent=\"a&amp;b&#x0A;c\" ws=\"x\r\n\ty\" p:q=\"nsv\"/>";
        byte[] bytes = Encoding.UTF8.GetBytes(xml);
        using var reader = new Utf8CoreXmlReader(bytes);

        reader.Read().ShouldBeTrue();
        reader.NodeType.ShouldBe(CoreXmlNodeType.XmlDeclaration);
        reader.GetAttribute("version").ShouldBe("1.0");
        reader.GetAttribute("encoding").ShouldBe("utf-8");
        reader.GetAttribute("standalone").ShouldBe("yes");

        reader.Read().ShouldBeTrue();
        reader.NodeType.ShouldBe(CoreXmlNodeType.Element);
        reader.GetAttribute("empty").ShouldBe(string.Empty);
        reader.GetAttribute("ascii").ShouldBe("plain");
        reader.GetAttribute("utf").ShouldBe("café");
        reader.GetAttribute("ent").ShouldBe("a&b\nc");
        reader.GetAttribute("ws").ShouldBe("x  y");
        reader.GetAttribute("q", "urn:p").ShouldBe("nsv");
        reader.GetAttribute(2).ShouldBe("plain");

        reader.MoveToAttribute("ent").ShouldBeTrue();
        reader.Value.ShouldBe("a&b\nc");
        reader.ReadAttributeValue().ShouldBeTrue();
        reader.Value.ShouldBe("a&b\nc");

        reader.MoveToAttribute("utf").ShouldBeTrue();
        char[] buf = new char[16];
        int read = reader.ReadValueChunk(buf, 0, buf.Length);
        new string(buf, 0, read).ShouldBe("café");
    }
    [TestCase("<r unread=\"bad\x01val\"/>")]
    [TestCase("<r unread=\"bad\x0Bval\"/>")]
    [TestCase("<r unread=\"bad\x00val\"/>")]
    [TestCase("<r unread=\"bad\uFFFEval\"/>")]
    [TestCase("<r unread=\"bad\uFFFFval\"/>")]
    public void Invalid_xml_chars_in_unread_attributes_fail_immediately_on_read(string xml)
    {
        using var reader = new Utf8CoreXmlReader(Encoding.UTF8.GetBytes(xml));
        ShouldlyTestExtensions.ShouldThrowExact<Utf8CoreXmlReaderFallbackException>(() => reader.Read());
    }

    [Test]
    public void Namespace_and_xml_scoping_and_space_fallback_work()
    {
        byte[] bytes = "<r xmlns=\"urn:d\" xmlns:p=\"urn:p\" xml:lang=\"en-US\" xml:space=\"default\" p:a=\"1\"/>"u8.ToArray();
        using var reader = new Utf8CoreXmlReader(bytes);
        reader.Read().ShouldBeTrue();
        reader.NamespaceURI.ShouldBe("urn:d");
        reader.XmlLang.ShouldBe("en-US");
        reader.XmlSpace.ShouldBe(CoreXmlSpace.Default);
        reader.GetAttribute("a", "urn:p").ShouldBe("1");

        using var preserveReader = new Utf8CoreXmlReader("<r xml:space=\"preserve\"/>"u8.ToArray());
        ShouldlyTestExtensions.ShouldThrowExact<Utf8CoreXmlReaderFallbackException>(() => preserveReader.Read());
    }

    [Test]
    public void Duplicate_lexical_bloom_collisions_overflow_and_expanded_duplicates_throw()
    {
        byte[] dupInline = "<r ax1yb=\"1\" az1wb=\"2\" ax1yb=\"3\"/>"u8.ToArray();
        using (var r = new Utf8CoreXmlReader(dupInline))
            ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => r.Read());

        var sb = new StringBuilder("<r");
        for (int i = 0; i < 26; i++)
            sb.Append(CultureInfo.InvariantCulture, $" attr_{i:D2}=\"{i}\"");
        sb.Append(" ax1yb=\"1\" az1wb=\"2\"/>");
        using (var ok = new Utf8CoreXmlReader(Encoding.UTF8.GetBytes(sb.ToString())))
        {
            ok.Read().ShouldBeTrue();
            ok.AttributeCount.ShouldBe(28);
            ok.GetAttribute("az1wb").ShouldBe("2");
        }

        using (var dupOv = new Utf8CoreXmlReader(Encoding.UTF8.GetBytes(sb.ToString().Replace("/>", " ax1yb=\"dup\"/>", StringComparison.Ordinal))))
            ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => dupOv.Read());

        byte[] dupExpanded = "<r xmlns:a=\"urn:x\" xmlns:b=\"urn:x\" a:k=\"1\" b:k=\"2\"/>"u8.ToArray();
        using (var r = new Utf8CoreXmlReader(dupExpanded))
            ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => r.Read());
    }
    [TestCase("<r :a=\"1\"/>","Invalid XML name character.")]
    [TestCase("<r a:=\"1\"/>","Invalid XML name character.")]
    [TestCase("<r a:b:c=\"1\"/>","Expected '='.")]
    [TestCase("<r a:1=\"1\"/>","Invalid XML name character.")]
    [TestCase("<r 1a=\"1\"/>","Invalid XML name character.")]
    public void Invalid_qnames_preserve_exact_fallback_message(string xml, string expectedMessage)
    {
        using var reader = new Utf8CoreXmlReader(Encoding.UTF8.GetBytes(xml));
        var ex = ShouldlyTestExtensions.ShouldThrowExact<Utf8CoreXmlReaderFallbackException>(() => reader.Read());
        ex.Message.ShouldBe(expectedMessage);
    }

    [Test]
    public void Non_ascii_and_prefixed_attributes_and_undeclared_prefix_behave_identically()
    {
        byte[] valid = Encoding.UTF8.GetBytes("<r xmlns:p=\"urn:p\" café=\"1\" p:café=\"2\"/>");
        using (var reader = new Utf8CoreXmlReader(valid))
        {
            reader.Read().ShouldBeTrue();
            reader.GetAttribute("café").ShouldBe("1");
            reader.GetAttribute("café", "urn:p").ShouldBe("2");
        }

        using var undeclared = new Utf8CoreXmlReader("<r p:a=\"1\"/>"u8.ToArray());
        ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => undeclared.Read());
    }

    [Test]
    public void Reflection_XmlSerializer_deserializes_attribute_heavy_model_with_ignored_and_bound_attributes()
    {
        byte[] xml = Encoding.UTF8.GetBytes(
            "<item u0=\"zero\" u1=\"one\" u2=\"two\" keep=\"ok\" u3=\"three\" u4=\"café\" num=\"42\" u5=\"a&amp;b\">hello</item>");
        using var ms = new MemoryStream(xml);
        var model = XmlSerializer.Deserialize<AttrHeavyModel>(ms).ShouldBeOfType<AttrHeavyModel>();
        model.Keep.ShouldBe("ok");
        model.Num.ShouldBe(42);
        model.Text.ShouldBe("hello");
    }
}
