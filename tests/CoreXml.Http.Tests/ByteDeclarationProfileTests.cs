using System.Net.Http.Headers;
using System.Text;
using CoreXml;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Http.Tests;

public sealed class ByteDeclarationProfileTests
{
    private static ByteArrayContent Input(string? charset, string declaration)
    {
        string body = $"<?xml version='1.0' encoding='{declaration}'?>" +
            "<HttpOrder xmlns='urn:stx:http:v1' id='one'><Customer>Al</Customer></HttpOrder>";
        var content = new ByteArrayContent(Encoding.ASCII.GetBytes(body));
        content.Headers.ContentType = new MediaTypeHeaderValue("application/xml") { CharSet = charset };
        return content;
    }
    [TestCase(null,"utf8")]
    [TestCase(null,"US-ASCII")]
    [TestCase("utf8","utf8")]
    [TestCase("utf-8","US-ASCII")]
    public async Task Raw_UTF8_documents_use_the_strict_XML_declaration_profile(string? charset, string label)
    {
        using var reflection = Input(charset, label);
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => reflection.ReadFromXmlAsync<HttpOrderDto>());
        using var generated = Input(charset, label);
        await Assert.ThrowsAsync<XmlProcessingException>(() => generated.ReadFromXmlAsync<HttpOrderDto>(HttpXmlTestContext.Default));
    }
    [TestCase("utf8","UTF-8")]
    [TestCase("US-ASCII","US-ASCII")]
    [TestCase("ascii","US-ASCII")]
    public async Task MIME_charset_aliases_remain_supported(string charset, string label)
    {
        using var reflection = Input(charset, label);
        ((await reflection.ReadFromXmlAsync<HttpOrderDto>())?.Customer).ShouldBe("Al");
        using var generated = Input(charset, label);
        ((await generated.ReadFromXmlAsync<HttpOrderDto>(HttpXmlTestContext.Default))?.Customer).ShouldBe("Al");
    }
}
