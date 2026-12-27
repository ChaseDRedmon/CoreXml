using CoreXml.Schema;
using StxSchemaSet = CoreXml.Schema.XmlSchemaSet;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Schema.Tests;

public sealed class High1StrictUtf8Tests
{
    private const string ValidXsd =
        "<xs:schema xmlns:xs='http://www.w3.org/2001/XMLSchema'><xs:element name='r' type='xs:string'/></xs:schema>";

    [Test]
    public void ValidateString_WithUnpairedSurrogate_ReturnsInvalidXmlSyntaxResultMatchingByteSpan()
    {
        XmlCompiledSchema schema = XmlCompiledSchema.Compile(ValidXsd);

        XmlSchemaValidationResult fromBytes = schema.Validate([.. "<r>"u8, 0xFF, .. "</r>"u8]);
        fromBytes.IsValid.ShouldBeFalse();
        fromBytes.Diagnostics.Any(d => d.ErrorCode == XmlSchemaErrorCode.XmlSyntaxError).ShouldBeTrue();

        XmlSchemaValidationResult fromStringHigh = schema.Validate("<r>bad\uD800</r>");
        fromStringHigh.IsValid.ShouldBeFalse();
        fromStringHigh.Truncated.ShouldBeTrue();
        fromStringHigh.Diagnostics.Any(d => d.ErrorCode == XmlSchemaErrorCode.XmlSyntaxError).ShouldBeTrue();

        XmlSchemaValidationResult fromStringLow = schema.Validate("<r>bad\uDC00</r>");
        fromStringLow.IsValid.ShouldBeFalse();
        fromStringLow.Diagnostics.Any(d => d.ErrorCode == XmlSchemaErrorCode.XmlSyntaxError).ShouldBeTrue();
    }

    [Test]
    public void SchemaSetAndResolver_AddStringWithUnpairedSurrogate_ThrowsXmlSchemaException()
    {
        string badXsd = "<xs:schema xmlns:xs='http://www.w3.org/2001/XMLSchema'><xs:annotation><xs:documentation>\uD800</xs:documentation></xs:annotation></xs:schema>";

        XmlSchemaException compileEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSchemaException>(() => XmlCompiledSchema.Compile(badXsd));
        compileEx.ErrorCode.ShouldBe(XmlSchemaErrorCode.XmlSyntaxError);

        var set = new StxSchemaSet();
        XmlSchemaException setEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSchemaException>(() => set.Add(null, badXsd, "bad.xsd"));
        setEx.ErrorCode.ShouldBe(XmlSchemaErrorCode.XmlSyntaxError);

        var resolver = new DictionaryXmlSchemaResolver();
        XmlSchemaException resEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSchemaException>(() => resolver.Add("bad.xsd", badXsd));
        resEx.ErrorCode.ShouldBe(XmlSchemaErrorCode.XmlSyntaxError);
    }
}
