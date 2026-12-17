using System.Reflection;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Xml.Linq;
using Xunit;

namespace SystemTextXml.Tests;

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

    [Fact]
    public void XmlSingleByteDecoder_Windows_and_ReflectionDiscoveryPolicy_have_BeforeFieldInit()
    {
        Assembly asm = typeof(XmlSerializer).Assembly;

        Type? windowsType = asm.GetType("System.Text.Xml.Internal.Reader.XmlSingleByteDecoder+Windows", throwOnError: false);
        Assert.NotNull(windowsType);
        Assert.True(windowsType!.Attributes.HasFlag(TypeAttributes.BeforeFieldInit));

        Type? policyType = asm.GetType("System.Text.Xml.XmlSerializerOptions+ReflectionDiscoveryPolicy", throwOnError: false);
        Assert.NotNull(policyType);
        Assert.True(policyType!.Attributes.HasFlag(TypeAttributes.BeforeFieldInit));
    }

    [Fact]
    public void XmlEncoding_ResolveXmlEncoding_handles_mixed_case_ASCII_and_rejects_invalid_names()
    {
        Assert.Equal(Encoding.UTF8.CodePage, XmlEncoding.ResolveXmlEncoding("UTF-8")!.CodePage);
        Assert.Equal(Encoding.UTF8.CodePage, XmlEncoding.ResolveXmlEncoding("uTf-8")!.CodePage);
        Assert.Equal(Encoding.Latin1.CodePage, XmlEncoding.ResolveXmlEncoding("ISO-8859-1")!.CodePage);
        Assert.Equal(Encoding.ASCII.CodePage, XmlEncoding.ResolveXmlEncoding("US-ASCII")!.CodePage);
        Assert.Equal(1252, XmlEncoding.ResolveXmlEncoding("WiNdOwS-1252")!.CodePage);

        // Non-ASCII and oversized names fail closed cleanly
        Assert.Null(XmlEncoding.ResolveXmlEncoding("utf-\u0130"));
        Assert.Null(XmlEncoding.ResolveXmlEncoding(new string('a', 65)));
    }

    [Fact]
    public void ReflectionFastWrite_escapes_special_attribute_and_namespace_characters_identically()
    {
        var model = new AttrEscapeModel { Tag = "a&b\"c<d>e", Value = "plain" };
        var opts = new XmlSerializerOptions();
        byte[] bytes = XmlSerializer.SerializeToUtf8Bytes(model, opts);
        string xml = Encoding.UTF8.GetString(bytes);
        Assert.Contains("Tag=\"a&amp;b&quot;c&lt;d&gt;e\"", xml, StringComparison.Ordinal);

        AttrEscapeModel? roundTripped = XmlSerializer.Deserialize<AttrEscapeModel>(bytes, opts);
        Assert.NotNull(roundTripped);
        Assert.Equal("a&b\"c<d>e", roundTripped!.Tag);
        Assert.Equal("plain", roundTripped.Value);

        // Unescaped fast path
        var plain = new AttrEscapeModel { Tag = "simple-tag", Value = "ok" };
        AttrEscapeModel? plainRt = XmlSerializer.Deserialize<AttrEscapeModel>(XmlSerializer.SerializeToUtf8Bytes(plain, opts), opts);
        Assert.Equal("simple-tag", plainRt!.Tag);

        // Namespace URI attribute escaping via ReflectionFastWrite.EscapeAttr (both escaped and unescaped paths)
        byte[] escapedNsBytes = XmlSerializer.SerializeToUtf8Bytes(new EscapedNamespaceModel { Value = "v1" }, opts);
        string escapedNsXml = Encoding.UTF8.GetString(escapedNsBytes);
        Assert.Contains("xmlns=\"urn:a&amp;b&quot;c&lt;d&gt;e\"", escapedNsXml, StringComparison.Ordinal);
        Assert.Equal("v1", XmlSerializer.Deserialize<EscapedNamespaceModel>(escapedNsBytes, opts)!.Value);

        byte[] plainNsBytes = XmlSerializer.SerializeToUtf8Bytes(new PlainNamespaceModel { Value = "v2" }, opts);
        string plainNsXml = Encoding.UTF8.GetString(plainNsBytes);
        Assert.Contains("xmlns=\"urn:plain:ns\"", plainNsXml, StringComparison.Ordinal);
        Assert.Equal("v2", XmlSerializer.Deserialize<PlainNamespaceModel>(plainNsBytes, opts)!.Value);
    }

    [Fact]
    public void XmlExtensionData_object_value_distinguishes_namespace_declarations_from_ordinary_attributes()
    {
        const string xml =
            "<ExtDataHolder>" +
            "<Plain xmlns:p=\"urn:test\">hello</Plain>" +
            "<WithAttr xmlns:p=\"urn:test\" k=\"1\">world</WithAttr>" +
            "</ExtDataHolder>";

        ExtDataHolder? parsed = XmlSerializer.Deserialize<ExtDataHolder>(xml);
        Assert.NotNull(parsed?.Extra);
        Assert.Equal("hello", Assert.IsType<string>(parsed!.Extra!["Plain"]));
        XElement withAttr = Assert.IsType<XElement>(parsed.Extra["WithAttr"]);
        Assert.Equal("1", withAttr.Attribute("k")?.Value);
    }
}
