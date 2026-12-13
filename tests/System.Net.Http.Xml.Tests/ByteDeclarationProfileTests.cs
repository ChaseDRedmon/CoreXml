using System.Net.Http.Headers;
using System.Text;
using System.Text.Xml;
using Xunit;

namespace System.Net.Http.Xml.Tests;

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

    [Theory]
    [InlineData(null, "utf8")]
    [InlineData(null, "US-ASCII")]
    [InlineData("utf8", "utf8")]
    [InlineData("utf-8", "US-ASCII")]
    public async Task Raw_UTF8_documents_use_the_strict_XML_declaration_profile(string? charset, string label)
    {
        using var reflection = Input(charset, label);
        await Assert.ThrowsAsync<XmlProcessingException>(() => reflection.ReadFromXmlAsync<HttpOrderDto>());
        using var generated = Input(charset, label);
        await Assert.ThrowsAsync<XmlProcessingException>(() => generated.ReadFromXmlAsync<HttpOrderDto>(HttpXmlTestContext.Default));
    }

    [Theory]
    [InlineData("utf8", "UTF-8")]
    [InlineData("US-ASCII", "US-ASCII")]
    [InlineData("ascii", "US-ASCII")]
    public async Task MIME_charset_aliases_remain_supported(string charset, string label)
    {
        using var reflection = Input(charset, label);
        Assert.Equal("Al", (await reflection.ReadFromXmlAsync<HttpOrderDto>())?.Customer);
        using var generated = Input(charset, label);
        Assert.Equal("Al", (await generated.ReadFromXmlAsync<HttpOrderDto>(HttpXmlTestContext.Default))?.Customer);
    }
}
