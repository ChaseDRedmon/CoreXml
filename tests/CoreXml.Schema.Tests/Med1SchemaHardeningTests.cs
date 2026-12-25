using System.IO.Pipelines;
using System.Text;
using CoreXml;
using CoreXml.Schema;
using Xunit;
using StxSchemaSet = CoreXml.Schema.XmlSchemaSet;

namespace CoreXml.Schema.Tests;

public sealed class Med1SchemaHardeningTests
{
    private const string ValidXsd =
        "<xs:schema xmlns:xs='http://www.w3.org/2001/XMLSchema'><xs:element name='r' type='xs:string'/></xs:schema>";

    // ---- #1305: Leading U+FEFF rejected on string entry points ----

    [Fact]
    public void StringEntryPoints_RejectLeadingUfeff_WhileUtf8BomBytesRemainValid()
    {
        XmlSchemaException compileEx = Assert.Throws<XmlSchemaException>(() => XmlCompiledSchema.Compile("\uFEFF" + ValidXsd));
        Assert.Equal(XmlSchemaErrorCode.XmlSyntaxError, compileEx.ErrorCode);

        var set = new StxSchemaSet();
        XmlSchemaException addEx = Assert.Throws<XmlSchemaException>(() => set.Add(null, "\uFEFF" + ValidXsd, "bom.xsd"));
        Assert.Equal(XmlSchemaErrorCode.XmlSyntaxError, addEx.ErrorCode);

        var resolver = new DictionaryXmlSchemaResolver();
        XmlSchemaException resEx = Assert.Throws<XmlSchemaException>(() => resolver.Add("bom.xsd", "\uFEFF" + ValidXsd));
        Assert.Equal(XmlSchemaErrorCode.XmlSyntaxError, resEx.ErrorCode);

        XmlCompiledSchema schema = XmlCompiledSchema.Compile(ValidXsd);
        XmlSchemaValidationResult strRes = schema.Validate("\uFEFF<r>ok</r>");
        Assert.False(strRes.IsValid);
        Assert.Contains(strRes.Diagnostics, d => d.ErrorCode == XmlSchemaErrorCode.XmlSyntaxError);

        byte[] bomBytes = [0xEF, 0xBB, 0xBF, .. "<r>ok</r>"u8];
        Assert.True(schema.Validate(bomBytes).IsValid);
    }

    // ---- #1307: Reject <?xml version="1.1"?> under XmlVersion.Xml10 ----

    [Fact]
    public async Task SchemaCompileAndValidate_RejectXml11DeclarationUnderXml10()
    {
        const string xml11Xsd = "<?xml version=\"1.1\"?>" + ValidXsd;
        XmlSchemaException cStr = Assert.Throws<XmlSchemaException>(() => XmlCompiledSchema.Compile(xml11Xsd));
        Assert.Equal(XmlSchemaErrorCode.XmlSyntaxError, cStr.ErrorCode);
        XmlSchemaException cBytes = Assert.Throws<XmlSchemaException>(() => XmlCompiledSchema.Compile(Encoding.UTF8.GetBytes(xml11Xsd)));
        Assert.Equal(XmlSchemaErrorCode.XmlSyntaxError, cBytes.ErrorCode);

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
        Assert.False(result.IsValid);
        Assert.Contains(result.Diagnostics, d => d.ErrorCode == XmlSchemaErrorCode.XmlSyntaxError);
    }
}
