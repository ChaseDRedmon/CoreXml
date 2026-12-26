using System.Text;
using CoreXml;
using System.Xml;
using NUnit.Framework;
using Shouldly;
using static CoreXml.TestSupport.ShouldlyTestExtensions;
using BclXmlSerializer = System.Xml.Serialization.XmlSerializer;

namespace CoreXml.BclParity.Tests;

/// <summary>
/// Bucket 3: Explicit regression proofs for INTENTIONAL security and specification divergences where
/// CoreXml fails closed while legacy System.Xml / System.Private.Xml permits looser behavior.
/// See docs/CONFORMANCE.md#bcl-systemxml-parity-and-intentional-divergences before changing any assertion in this file.
/// </summary>
public sealed class IntentionalDivergenceAndExclusionTests
{
    [Test]
    public void Divergence01_DtdProhibitedByDefault_UnlikeLegacyDtdParse()
    {
        const string bclDtdXml = "<!DOCTYPE string [<!ENTITY e \"hello\">]><string>&e;</string>";
        const string stxDtdXml = "<!DOCTYPE String [<!ENTITY e \"hello\">]><String>&e;</String>";

        // Legacy System.Xml with DtdProcessing.Parse accepts internal DTDs.
        using (var sr = new StringReader(bclDtdXml))
        using (var xr = XmlReader.Create(sr, new XmlReaderSettings { DtdProcessing = DtdProcessing.Parse }))
        {
            var bcl = new BclXmlSerializer(typeof(string));
            ((string?)bcl.Deserialize(xr)).ShouldBe("hello");
        }

        // CoreXml defaults to AllowDtd = false and rejects DTDs across serializer, CoreXmlReader, and Utf8XmlReader.
        XmlSerializerOptions.Default.AllowDtd.ShouldBeFalse();
        Should.Throw<Exception>(() => XmlSerializer.Deserialize<string>(stxDtdXml));

        XmlProcessingException ex = ShouldThrowExact<XmlProcessingException>(() =>
        {
            var r = new Utf8XmlReader(Encoding.UTF8.GetBytes(stxDtdXml));
            while (r.Read()) { }
        });
        ex.FailureKind.ShouldBe(XmlProcessingFailureKind.DtdProhibited);
    }

    [Test]
    public void Divergence02_ExternalDtdAndExternalEntityRefusedEvenWhenAllowDtdTrue()
    {
        const string xxeXml = "<!DOCTYPE String SYSTEM \"file:///etc/passwd\" [<!ENTITY xxe SYSTEM \"file:///etc/hostname\">]><String>&xxe;</String>";
        var allowInternalOnly = new XmlSerializerOptions { AllowDtd = true };
        allowInternalOnly.ExternalDtdResolver.ShouldBeNull();

        Should.Throw<Exception>(() => XmlSerializer.Deserialize<string>(xxeXml, allowInternalOnly));
    }

    [Test]
    public void Divergence03_WideBomDeclConflict_RejectedByStxWhileNativeSystemXmlSwitchesDecoders()
    {
        // Documented in docs/CONFORMANCE.md: FF FE + UTF-16LE declaration claiming utf-8 + UTF-8 body.
        byte[] witness =
        [
            0xFF, 0xFE,
            .. Encoding.Unicode.GetBytes("<?xml version='1.0' encoding='utf-8'?>"),
            .. Encoding.UTF8.GetBytes("<String>witness</String>"),
        ];

        // Native System.Xml accepts this decoder-switch witness:
        using (var msNative = new MemoryStream(witness, writable: false))
        using (var xr = XmlReader.Create(msNative))
        {
            string? text = null;
            while (xr.Read())
            {
                if (xr.NodeType == XmlNodeType.Text)
                    text = xr.Value;
            }
            text.ShouldBe("witness");
        }

        // CoreXml intentionally rejects the BOM/declaration encoding conflict!
        Should.Throw<Exception>(() => XmlSerializer.Deserialize<string>(witness));
    }

    [Test]
    public void Divergence04_BoundedDefaultQuotas_RejectDeepNestingAndBillionLaughsByDefault()
    {
        // Default MaxDepth = 64 rejects 80-deep nesting (whereas legacy XmlReaderSettings has no depth cap by default).
        string deepXml = string.Concat(Enumerable.Repeat("<a>", 80)) + "x" + string.Concat(Enumerable.Repeat("</a>", 80));

        // Legacy XmlReader accepts 80-deep XML without error.
        using (var sr = new StringReader(deepXml))
        using (var xr = XmlReader.Create(sr))
        {
            while (xr.Read()) { }
        }

        // CoreXml rejects depth > 64 by default on both CoreXmlReader and Utf8XmlReader.
        Should.Throw<Exception>(() =>
        {
            using var ms = new MemoryStream(Encoding.UTF8.GetBytes(deepXml), writable: false);
            using CoreXmlReader reader = new XmlSerializerOptions().CreateReader(ms);
            while (reader.Read()) { }
        });

        XmlProcessingException ex = ShouldThrowExact<XmlProcessingException>(() =>
        {
            var r = new Utf8XmlReader(Encoding.UTF8.GetBytes(deepXml));
            while (r.Read()) { }
        });
        ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxDepthExceeded);

        // Billion Laughs entity expansion hits MaxCharactersFromEntities even with AllowDtd = true.
        const string lolz =
            "<!DOCTYPE String [" +
            "<!ENTITY a \"01234567890123456789012345678901234567890123456789\">" +
            "<!ENTITY b \"&a;&a;&a;&a;&a;&a;&a;&a;&a;&a;\">" +
            "<!ENTITY c \"&b;&b;&b;&b;&b;&b;&b;&b;&b;&b;\">" +
            "<!ENTITY d \"&c;&c;&c;&c;&c;&c;&c;&c;&c;&c;\">" +
            "<!ENTITY e \"&d;&d;&d;&d;&d;&d;&d;&d;&d;&d;\">" +
            "]><String>&e;</String>";

        var opts = new XmlSerializerOptions { AllowDtd = true, MaxCharactersFromEntities = 10_000 };
        Should.Throw<Exception>(() => XmlSerializer.Deserialize<string>(lolz, opts));
    }

    [Test]
    public void Divergence05_IllegalXml10ControlCharsAndUnpairedSurrogates_AlwaysRejected()
    {
        // Legacy XmlWriterSettings { CheckCharacters = false } allows writing invalid XML 1.0 control chars.
        using (var sw = new StringWriter())
        using (var xw = XmlWriter.Create(sw, new XmlWriterSettings { CheckCharacters = false }))
        {
            xw.WriteStartElement("String");
            xw.WriteString("a\u0001b");
            xw.WriteEndElement();
            xw.Flush();
            sw.ToString().ShouldContain("&#x1;", Case.Sensitive);
        }

        // CoreXml strictly enforces XML 1.0 §2.2 on both write and read.
        Should.Throw<Exception>(() => XmlSerializer.Serialize("a\u0001b"));
        Should.Throw<Exception>(() => XmlSerializer.Serialize("bad\uD800surrogate"));
        Should.Throw<Exception>(() => XmlSerializer.Deserialize<string>("<String>&#x1;</String>"));
        Should.Throw<Exception>(() => XmlSerializer.Deserialize<string>("<String>&#xD800;</String>"));
    }

    [Test]
    public void Divergence06_Utf8XmlReader_RejectsUtf16BomExplicitly()
    {
        byte[] utf16Le = [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("<r/>")];
        ShouldThrowExact<NotSupportedException>(() =>
        {
            var r = new Utf8XmlReader(utf16Le);
            while (r.Read()) { }
        });
    }

    [Test]
    public void Divergence07_PureWhitespaceStringContent_PreservedByStx_StrippedByLegacyBclTextReader()
    {
        const string xml = "<ScalarsDoc><WhitespaceString>   \t  </WhitespaceString></ScalarsDoc>";

        // Legacy System.Xml.Serialization.XmlSerializer.Deserialize(TextReader) strips pure-whitespace element text to "".
        var bcl = new BclXmlSerializer(typeof(ScalarEdgeCaseParityModel));
        using var sr = new StringReader(xml);
        var bclResult = (ScalarEdgeCaseParityModel)bcl.Deserialize(sr)!;
        bclResult.WhitespaceString.ShouldBe("");

        // CoreXml preserves exact whitespace content across reflection and source generation.
        XmlSerializer.Deserialize<ScalarEdgeCaseParityModel>(xml)!.WhitespaceString.ShouldBe("   \t  ");
        XmlSerializer.Deserialize<ScalarEdgeCaseParityModel>(xml, BclParityXmlContext.Default)!.WhitespaceString.ShouldBe("   \t  ");
    }

    [Test]
    public void Divergence08_XsiNilOnUnattributedString_ReturnsNullInStxAndRejectsNonEmptyNilContent()
    {
        const string nilEmpty = """<ScalarsDoc xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance"><EmptyString xsi:nil="true" /></ScalarsDoc>""";
        const string nilWithText = """<ScalarsDoc xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance"><EmptyString xsi:nil="true">forbidden</EmptyString></ScalarsDoc>""";

        // Legacy BCL returns "" when [XmlElement(IsNullable = true)] is not explicitly specified on string.
        var bcl = new BclXmlSerializer(typeof(ScalarEdgeCaseParityModel));
        using (var sr = new StringReader(nilEmpty))
            ((ScalarEdgeCaseParityModel)bcl.Deserialize(sr)!).EmptyString.ShouldBe("");

        // CoreXml honors xsi:nil="true" as null and rejects non-empty nil elements per XML Schema §2.6.2.
        XmlSerializer.Deserialize<ScalarEdgeCaseParityModel>(nilEmpty)!.EmptyString.ShouldBeNull();
        XmlSerializer.Deserialize<ScalarEdgeCaseParityModel>(nilEmpty, BclParityXmlContext.Default)!.EmptyString.ShouldBeNull();
        ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<ScalarEdgeCaseParityModel>(nilWithText));
        ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<ScalarEdgeCaseParityModel>(nilWithText, BclParityXmlContext.Default));
    }

    [Test]
    public void Divergence09_ChildMembersWithoutExplicitNamespace_StayUnqualifiedInStxUnlikeBclRootInheritance()
    {
        var model = new NamespacedRootChildModel { Child = "v" };
        string stxXml = XmlSerializer.Serialize(model);

        var bcl = new BclXmlSerializer(typeof(NamespacedRootChildModel));
        using var sw = new StringWriter();
        bcl.Serialize(sw, model);
        string bclXml = sw.ToString();

        // STX keeps unattributed child elements unqualified (xmlns="") under a namespaced root;
        // BCL inherits the root namespace onto child elements (elementFormDefault="qualified").
        stxXml.ShouldContain("<Child xmlns=\"\">v</Child>", Case.Sensitive);
        bclXml.ShouldContain("<Child>v</Child>", Case.Sensitive);
    }

    [CoreXml.Serialization.XmlRoot("NsRoot", Namespace = "urn:parity:root")]
    [System.Xml.Serialization.XmlRoot("NsRoot", Namespace = "urn:parity:root")]
    public sealed class NamespacedRootChildModel
    {
        public string? Child { get; set; }
    }
}
