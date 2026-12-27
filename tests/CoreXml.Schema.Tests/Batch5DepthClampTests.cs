using CoreXml.Schema;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Schema.Tests;

public sealed class Batch5DepthClampTests
{
    private const string SimpleXsd =
        "<xs:schema xmlns:xs='http://www.w3.org/2001/XMLSchema'><xs:element name='r' type='xs:string'/></xs:schema>";

    [Test]
    public void Issue1278_SchemaOptions_DepthClampsTo1024()
    {
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() =>
            XmlCompiledSchema.Compile(SimpleXsd, new XmlSchemaCompilationOptions { MaxCompilationDepth = 1025 }));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() =>
            XmlCompiledSchema.Compile(SimpleXsd, new XmlSchemaCompilationOptions { MaxIncludeDepth = 1025 }));

        XmlCompiledSchema compiled = XmlCompiledSchema.Compile(
            SimpleXsd,
            new XmlSchemaCompilationOptions { MaxCompilationDepth = 1024, MaxIncludeDepth = 1024 });

        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() =>
            compiled.Validate("<r>ok</r>", new XmlSchemaValidationOptions { MaxDepth = 1025 }));
        compiled.Validate("<r>ok</r>", new XmlSchemaValidationOptions { MaxDepth = 1024 }).IsValid.ShouldBeTrue();
    }
}
