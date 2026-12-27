using System.Reflection;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using System.Xml.Linq;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

public sealed class P24Batch1PerformanceInvariantTests
{
    [XmlRoot("EscapedNsModel", Namespace = "urn:a&b\"c<d>e")]
    public sealed class EscapedNamespaceModel
    {
        public string? Value { get; set; }
    }

    [XmlRoot("PlainNsModel", Namespace = "urn:plain:ns")]
    public sealed class PlainNamespaceModel
    {
        public string? Value { get; set; }
    }

    public sealed class AttrEscapeModel
    {
        [XmlAttribute("Tag")]
        public string? Tag { get; set; }

        public string? Value { get; set; }
    }

    public sealed class ExtDataHolder
    {
        [XmlExtensionData]
        public Dictionary<string, object?>? Extra { get; set; }
    }

    [Test]
    public void XmlSingleByteDecoder_Windows_and_ReflectionDiscoveryPolicy_have_BeforeFieldInit()
    {
        Assembly asm = typeof(XmlSerializer).Assembly;

        Type? windowsType = asm.GetType("CoreXml.Internal.Reader.XmlSingleByteDecoder+Windows", throwOnError: false);
        windowsType.ShouldNotBeNull();
        windowsType!.Attributes.HasFlag(TypeAttributes.BeforeFieldInit).ShouldBeTrue();

        Type? policyType = asm.GetType("CoreXml.XmlSerializerOptions+ReflectionDiscoveryPolicy", throwOnError: false);
        policyType.ShouldNotBeNull();
        policyType!.Attributes.HasFlag(TypeAttributes.BeforeFieldInit).ShouldBeTrue();
    }

    [Test]
    public void XmlEncoding_ResolveXmlEncoding_handles_mixed_case_ASCII_and_rejects_invalid_names()
    {
        XmlEncoding.ResolveXmlEncoding("UTF-8")!.CodePage.ShouldBe(Encoding.UTF8.CodePage);
        XmlEncoding.ResolveXmlEncoding("uTf-8")!.CodePage.ShouldBe(Encoding.UTF8.CodePage);
        XmlEncoding.ResolveXmlEncoding("ISO-8859-1")!.CodePage.ShouldBe(Encoding.Latin1.CodePage);
        XmlEncoding.ResolveXmlEncoding("US-ASCII")!.CodePage.ShouldBe(Encoding.ASCII.CodePage);
        XmlEncoding.ResolveXmlEncoding("WiNdOwS-1252")!.CodePage.ShouldBe(1252);

        // Non-ASCII and oversized names fail closed cleanly
        XmlEncoding.ResolveXmlEncoding("utf-\u0130").ShouldBeNull();
        XmlEncoding.ResolveXmlEncoding(new string('a', 65)).ShouldBeNull();
    }

    [Test]
    public void ReflectionFastWrite_escapes_special_attribute_and_namespace_characters_identically()
    {
        var model = new AttrEscapeModel { Tag = "a&b\"c<d>e", Value = "plain" };
        var opts = new XmlSerializerOptions();
        byte[] bytes = XmlSerializer.SerializeToUtf8Bytes(model, opts);
        string xml = Encoding.UTF8.GetString(bytes);
        xml.ShouldContain("Tag=\"a&amp;b&quot;c&lt;d&gt;e\"",Shouldly.Case.Sensitive);

        AttrEscapeModel? roundTripped = XmlSerializer.Deserialize<AttrEscapeModel>(bytes, opts);
        roundTripped.ShouldNotBeNull();
        roundTripped!.Tag.ShouldBe("a&b\"c<d>e");
        roundTripped.Value.ShouldBe("plain");

        // Unescaped fast path
        var plain = new AttrEscapeModel { Tag = "simple-tag", Value = "ok" };
        AttrEscapeModel? plainRt = XmlSerializer.Deserialize<AttrEscapeModel>(XmlSerializer.SerializeToUtf8Bytes(plain, opts), opts);
        plainRt!.Tag.ShouldBe("simple-tag");

        // Namespace URI attribute escaping via ReflectionFastWrite.EscapeAttr (both escaped and unescaped paths)
        byte[] escapedNsBytes = XmlSerializer.SerializeToUtf8Bytes(new EscapedNamespaceModel { Value = "v1" }, opts);
        string escapedNsXml = Encoding.UTF8.GetString(escapedNsBytes);
        escapedNsXml.ShouldContain("xmlns=\"urn:a&amp;b&quot;c&lt;d&gt;e\"",Shouldly.Case.Sensitive);
        XmlSerializer.Deserialize<EscapedNamespaceModel>(escapedNsBytes, opts)!.Value.ShouldBe("v1");

        byte[] plainNsBytes = XmlSerializer.SerializeToUtf8Bytes(new PlainNamespaceModel { Value = "v2" }, opts);
        string plainNsXml = Encoding.UTF8.GetString(plainNsBytes);
        plainNsXml.ShouldContain("xmlns=\"urn:plain:ns\"",Shouldly.Case.Sensitive);
        XmlSerializer.Deserialize<PlainNamespaceModel>(plainNsBytes, opts)!.Value.ShouldBe("v2");
    }

    [Test]
    public void XmlExtensionData_object_value_distinguishes_namespace_declarations_from_ordinary_attributes()
    {
        const string xml =
            "<ExtDataHolder>" +
            "<Plain xmlns:p=\"urn:test\">hello</Plain>" +
            "<WithAttr xmlns:p=\"urn:test\" k=\"1\">world</WithAttr>" +
            "</ExtDataHolder>";

        ExtDataHolder? parsed = XmlSerializer.Deserialize<ExtDataHolder>(xml);
        (parsed?.Extra).ShouldNotBeNull();
        parsed!.Extra!["Plain"].ShouldBeOfType<string>().ShouldBe("hello");
        XElement withAttr = parsed.Extra["WithAttr"].ShouldBeOfType<XElement>();
        (withAttr.Attribute("k")?.Value).ShouldBe("1");
    }
}
