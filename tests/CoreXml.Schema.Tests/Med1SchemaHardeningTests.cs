using System.IO.Pipelines;
using System.Text;
using CoreXml;
using CoreXml.Schema;
using StxSchemaSet = CoreXml.Schema.XmlSchemaSet;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Schema.Tests;

public sealed class Med1SchemaHardeningTests
{
    private const string ValidXsd =
        "<xs:schema xmlns:xs='http://www.w3.org/2001/XMLSchema'><xs:element name='r' type='xs:string'/></xs:schema>";

    // ---- #1305: Leading U+FEFF rejected on string entry points ----

    [Test]
    public void StringEntryPoints_RejectLeadingUfeff_WhileUtf8BomBytesRemainValid()
    {
        XmlSchemaException compileEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSchemaException>(() => XmlCompiledSchema.Compile("\uFEFF" + ValidXsd));
        compileEx.ErrorCode.ShouldBe(XmlSchemaErrorCode.XmlSyntaxError);

        var set = new StxSchemaSet();
        XmlSchemaException addEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSchemaException>(() => set.Add(null, "\uFEFF" + ValidXsd, "bom.xsd"));
        addEx.ErrorCode.ShouldBe(XmlSchemaErrorCode.XmlSyntaxError);

        var resolver = new DictionaryXmlSchemaResolver();
        XmlSchemaException resEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSchemaException>(() => resolver.Add("bom.xsd", "\uFEFF" + ValidXsd));
        resEx.ErrorCode.ShouldBe(XmlSchemaErrorCode.XmlSyntaxError);

        XmlCompiledSchema schema = XmlCompiledSchema.Compile(ValidXsd);
        XmlSchemaValidationResult strRes = schema.Validate("\uFEFF<r>ok</r>");
        strRes.IsValid.ShouldBeFalse();
        strRes.Diagnostics.Any(d => d.ErrorCode == XmlSchemaErrorCode.XmlSyntaxError).ShouldBeTrue();

        byte[] bomBytes = [0xEF, 0xBB, 0xBF, .. "<r>ok</r>"u8];
        schema.Validate(bomBytes).IsValid.ShouldBeTrue();
    }

    // ---- #1307: Reject <?xml version="1.1"?> under XmlVersion.Xml10 ----

    [Test]
    public async Task SchemaCompileAndValidate_RejectXml11DeclarationUnderXml10()
    {
        const string xml11Xsd = "<?xml version=\"1.1\"?>" + ValidXsd;
        XmlSchemaException cStr = ShouldlyTestExtensions.ShouldThrowExact<XmlSchemaException>(() => XmlCompiledSchema.Compile(xml11Xsd));
        cStr.ErrorCode.ShouldBe(XmlSchemaErrorCode.XmlSyntaxError);
        XmlSchemaException cBytes = ShouldlyTestExtensions.ShouldThrowExact<XmlSchemaException>(() => XmlCompiledSchema.Compile(Encoding.UTF8.GetBytes(xml11Xsd)));
        cBytes.ErrorCode.ShouldBe(XmlSchemaErrorCode.XmlSyntaxError);

        XmlCompiledSchema schema = XmlCompiledSchema.Compile(ValidXsd);
        const string xml11Doc = "<?xml version=\"1.1\"?><r>ok</r>";
        byte[] xml11Utf8 = Encoding.UTF8.GetBytes(xml11Doc);

        AssertInvalidXmlSyntax(schema.Validate(xml11Doc));
        AssertInvalidXmlSyntax(schema.Validate(xml11Utf8));
        AssertInvalidXmlSyntax(schema.Validate(xml11Utf8.AsMemory()));

        using (var ms = new MemoryStream(xml11Utf8))
            AssertInvalidXmlSyntax(schema.Validate(ms));

        using (var ms = new MemoryStream(xml11Utf8))
            AssertInvalidXmlSyntax(await schema.ValidateAsync(ms));

        var pipe = new Pipe();
        await pipe.Writer.WriteAsync(xml11Utf8);
        await pipe.Writer.CompleteAsync();
        AssertInvalidXmlSyntax(await schema.ValidateAsync(pipe.Reader));
        await pipe.Reader.CompleteAsync();

        var reader = new Utf8XmlReader(xml11Utf8, isFinalBlock: true);
        AssertInvalidXmlSyntax(schema.Validate(ref reader));
    }

    private static void AssertInvalidXmlSyntax(XmlSchemaValidationResult result)
    {
        result.IsValid.ShouldBeFalse();
        result.Diagnostics.Any(d => d.ErrorCode == XmlSchemaErrorCode.XmlSyntaxError).ShouldBeTrue();
    }
}
