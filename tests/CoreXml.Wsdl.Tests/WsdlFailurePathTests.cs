using System.Text;
using CoreXml.Wsdl;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Wsdl.Tests;

[TestFixture]
public sealed class WsdlFailurePathTests
{
    [Test]
    public void Wsdl11Parser_InvalidStyleAndMalformedXml_ScrubsWireValuesAndNormalizesExceptions()
    {
        const string sentinel = "SECRET_WSDL_STYLE_999";
        string badStyleWsdl =
            "<definitions xmlns=\"http://schemas.xmlsoap.org/wsdl/\" xmlns:soap=\"http://schemas.xmlsoap.org/wsdl/soap/\" targetNamespace=\"urn:test\">" +
            $"<binding name=\"{sentinel}\" type=\"t:Port\" xmlns:t=\"urn:test\">" +
            $"<soap:binding style=\"{sentinel}\" transport=\"http://schemas.xmlsoap.org/soap/http\"/>" +
            "</binding></definitions>";

        WsdlException ex = Should.Throw<WsdlException>(() => Wsdl11Document.Parse(badStyleWsdl));
        ex.FailureKind.ShouldBe(WsdlFailureKind.UnsupportedBindingStyle);
        ex.Message.ShouldNotContain(sentinel);

        // Malformed embedded schema must throw WsdlException without leaking raw XmlProcessingException
        string badEmbeddedSchema =
            "<definitions xmlns=\"http://schemas.xmlsoap.org/wsdl/\" xmlns:xs=\"http://www.w3.org/2001/XMLSchema\" targetNamespace=\"urn:test\">" +
            "<types><xs:schema targetNamespace=\"urn:test\"><xs:element name=\"A\" attr=\"\u0001\"/></xs:schema></types>" +
            "</definitions>";

        WsdlException schemaEx = Should.Throw<WsdlException>(() => Wsdl11Document.Parse(badEmbeddedSchema));
        schemaEx.FailureKind.ShouldBe(WsdlFailureKind.SyntaxError);
        schemaEx.Message.ShouldBe("Malformed WSDL XML document.");
    }

    [Test]
    public void Wsdl20Parser_ProhibitedEncodingStyle_ScrubsWireBindingName()
    {
        const string sentinel = "SECRET_WSDL20_BINDING_999";
        string badWsdl20 =
            "<description xmlns=\"http://www.w3.org/ns/wsdl\" xmlns:wsoap=\"http://www.w3.org/ns/wsdl/soap\" targetNamespace=\"urn:test\">" +
            $"<binding name=\"{sentinel}\" interface=\"t:I\" xmlns:t=\"urn:test\" type=\"http://www.w3.org/ns/wsdl/soap\" wsoap:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\"/>" +
            "</description>";

        WsdlException ex = Should.Throw<WsdlException>(() => Wsdl20Document.Parse(badWsdl20));
        ex.FailureKind.ShouldBe(WsdlFailureKind.RpcEncodedProhibited);
        ex.Message.ShouldNotContain(sentinel);
    }

    [Test]
    public void WsdlCodeGenerator_DeepNestedSchemaExceedingDefaultReaderDepth_ThrowsWsdlExceptionNotRawXmlProcessingException()
    {
        var sb = new StringBuilder();
        sb.Append("<definitions xmlns=\"http://schemas.xmlsoap.org/wsdl/\" xmlns:xs=\"http://www.w3.org/2001/XMLSchema\" targetNamespace=\"urn:test\"><types><xs:schema targetNamespace=\"urn:test\">");
        for (int i = 0; i < 70; i++) sb.Append("<xs:annotation>");
        for (int i = 0; i < 70; i++) sb.Append("</xs:annotation>");
        sb.Append("</xs:schema></types></definitions>");

        Wsdl11Document doc = Wsdl11Document.Parse(sb.ToString(), new WsdlParseOptions { CompileSchemas = false, MaxDepth = 100 });
        WsdlException ex = Should.Throw<WsdlException>(() => WsdlCodeGenerator.Generate(doc));
        ex.FailureKind.ShouldBe(WsdlFailureKind.LimitExceeded);
    }
}
