using CoreXml.Schema;
using Xunit;
using StxSchemaSet = CoreXml.Schema.XmlSchemaSet;

namespace CoreXml.Schema.Tests;

public sealed class High1StrictUtf8Tests
{
    private const string ValidXsd =
        "<xs:schema xmlns:xs='http://www.w3.org/2001/XMLSchema'><xs:element name='r' type='xs:string'/></xs:schema>";

    [Fact]
    public void ValidateString_WithUnpairedSurrogate_ReturnsInvalidXmlSyntaxResultMatchingByteSpan()
    {
        XmlCompiledSchema schema = XmlCompiledSchema.Compile(ValidXsd);

        XmlSchemaValidationResult fromBytes = schema.Validate([.. "<r>"u8, 0xFF, .. "</r>"u8]);
        Assert.False(fromBytes.IsValid);
        Assert.Contains(fromBytes.Diagnostics, d => d.ErrorCode == XmlSchemaErrorCode.XmlSyntaxError);

        XmlSchemaValidationResult fromStringHigh = schema.Validate("<r>bad\uD800</r>");
        Assert.False(fromStringHigh.IsValid);
        Assert.True(fromStringHigh.Truncated);
        Assert.Contains(fromStringHigh.Diagnostics, d => d.ErrorCode == XmlSchemaErrorCode.XmlSyntaxError);

        XmlSchemaValidationResult fromStringLow = schema.Validate("<r>bad\uDC00</r>");
        Assert.False(fromStringLow.IsValid);
        Assert.Contains(fromStringLow.Diagnostics, d => d.ErrorCode == XmlSchemaErrorCode.XmlSyntaxError);
    }

    [Fact]
    public void SchemaSetAndResolver_AddStringWithUnpairedSurrogate_ThrowsXmlSchemaException()
    {
        string badXsd = "<xs:schema xmlns:xs='http://www.w3.org/2001/XMLSchema'><xs:annotation><xs:documentation>\uD800</xs:documentation></xs:annotation></xs:schema>";

        XmlSchemaException compileEx = Assert.Throws<XmlSchemaException>(() => XmlCompiledSchema.Compile(badXsd));
        Assert.Equal(XmlSchemaErrorCode.XmlSyntaxError, compileEx.ErrorCode);

        var set = new StxSchemaSet();
        XmlSchemaException setEx = Assert.Throws<XmlSchemaException>(() => set.Add(null, badXsd, "bad.xsd"));
        Assert.Equal(XmlSchemaErrorCode.XmlSyntaxError, setEx.ErrorCode);

        var resolver = new DictionaryXmlSchemaResolver();
        XmlSchemaException resEx = Assert.Throws<XmlSchemaException>(() => resolver.Add("bad.xsd", badXsd));
        Assert.Equal(XmlSchemaErrorCode.XmlSyntaxError, resEx.ErrorCode);
    }
}
