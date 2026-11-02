using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using System.Text.Xml.SourceGeneration;
using System.Text.Xml.Serialization;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class GeneratorTests
{
    private static readonly MetadataReference[] References = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
        .Split(Path.PathSeparator).Select(p => MetadataReference.CreateFromFile(p))
        .Append(MetadataReference.CreateFromFile(typeof(XmlSerializerContext).Assembly.Location)).ToArray();

    private static (Compilation Output, GeneratorDriverRunResult Run) Generate(string model, string registration = "Model", string contextDeclaration = "public partial class Context : XmlSerializerContext")
    {
        var code = """
            #nullable enable
            using System;
            using System.Collections.Generic;
            using System.Text.Xml.Serialization;
            """ + model + $"\n[XmlSerializable(typeof({registration}))] {contextDeclaration} {{ }}";
        var compilation = CSharpCompilation.Create("GeneratorProbe",
            [CSharpSyntaxTree.ParseText(code, new CSharpParseOptions(LanguageVersion.Latest))], References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new XmlSerializerGenerator().AsSourceGenerator());
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);
        return (output, driver.GetRunResult());
    }

    [Fact]
    public void Generated_contract_compiles_and_uses_direct_access()
    {
        var (output, run) = Generate("""
            [XmlRoot("model", Namespace = "urn:model")]
            public class Model
            {
                [XmlAttribute("id")] public int Id { get; set; }
                public string? @event { get; set; }
                public int? Optional { get; set; }
                public byte[] Bytes { get; set; } = [];
                public List<Child> Children { get; set; } = [];
                public Dictionary<string, Child> Map { get; set; } = [];
                public IDictionary<string, string?> NullableValues { get; set; } = new Dictionary<string,string?>();
                public List<List<int>> Matrix { get; set; } = [];
                [XmlIgnore] public object Secret { get; set; } = new();
            }
            public class Child { public string Name { get; set; } = ""; public Child? Next { get; set; } }
            """);
        Assert.Empty(run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));
        Assert.Empty(output.GetDiagnostics().Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning));
        var source = Assert.Single(Assert.Single(run.Results).GeneratedSources).SourceText.ToString();
        Assert.Contains("global::Model)o).@event", source);
        Assert.Contains("new global::Child()", source);
        Assert.Contains("global::System.Lazy", source);
        Assert.DoesNotContain("ReflectionXmlTypeInfoResolver", source);
        Assert.DoesNotContain("Secret", source);
    }

    [Fact]
    public void Xmlns_local_name_is_legal_for_elements_but_not_declaration_attributes()
    {
        var (output, run) = Generate("""
            [XmlRoot("xmlns")]
            public class Model { [XmlElement("xmlns")] public string Value { get; set; } = ""; }
            """);
        Assert.Empty(run.Diagnostics);
        Assert.Empty(output.GetDiagnostics().Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning));
    }

    [Theory]
    [InlineData("public class Model { [XmlAttribute(\"xmlns\")] public string Value { get; set; } = \"\"; }")]
    [InlineData("public class Model { public int Value { get; init; } }")]
    [InlineData("public class Model { public required string Value { get; set; } }")]
    [InlineData("public class Model { public required string Value; }")]
    [InlineData("public class Model { [XmlText] public List<int> Value { get; set; } = new(); }")]
    [InlineData("public class Model { [XmlAttribute(\"nil\", Namespace=\"http://www.w3.org/2001/XMLSchema-instance\")] public bool Nil { get; set; } }")]
    [InlineData("public class Model { [XmlElement(\"a:b\")] public string Name { get; set; } = \"\"; }")]
    [InlineData("public class Model { public byte[,] Value { get; set; } = new byte[1,1]; }")]
    [InlineData("public class Model { public HashSet<int> Value { get; set; } = new(); }")]
    [InlineData("public class Model { public Dictionary<int,string> Value { get; set; } = new(); }")]
    [InlineData("public class Model { [XmlElement(\"a\")] public int A { get; set; } [XmlElement(\"a\")] public int B { get; set; } }")]
    [InlineData("public class Model { [XmlElement(\"a\"),XmlAttribute(\"b\")] public int A { get; set; } }")]
    [InlineData("[XmlRoot(\"root\", Namespace=\"http://www.w3.org/2000/xmlns/\")] public class Model { }")]
    public void Unsupported_models_report_actionable_diagnostic(string model)
    {
        var (_, run) = Generate(model);
        Assert.Contains(run.Diagnostics, d => d.Id == "STXG002" && d.Severity == DiagnosticSeverity.Error);
        Assert.Empty(Assert.Single(run.Results).GeneratedSources);
    }

    [Theory]
    [InlineData("public class Context : XmlSerializerContext")]
    [InlineData("public partial class Context")]
    public void Invalid_context_reports_diagnostic(string context)
    {
        var (_, run) = Generate("public class Model { }", contextDeclaration: context);
        Assert.Contains(run.Diagnostics, d => d.Id == "STXG001");
    }

    [Fact]
    public void Array_registration_is_rejected_rather_than_silently_ignored()
    {
        var (_, run) = Generate("public class Model { }", "Model[]");
        Assert.Contains(run.Diagnostics, d => d.Id == "STXG001");
    }

    [Fact]
    public void Inherited_ignore_and_mapping_are_preserved()
    {
        var (output, run) = Generate("""
            public class Base
            {
                [XmlIgnore] public virtual string Secret { get; set; } = "";
                [XmlElement("renamed", Namespace="urn:member"), XmlRequired] public virtual int Value { get; set; }
            }
            public class Model : Base
            {
                public override string Secret { get; set; } = "";
                public override int Value { get; set; }
            }
            """);
        Assert.Empty(run.Diagnostics);
        Assert.Empty(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
        var source = Assert.Single(Assert.Single(run.Results).GeneratedSources).SourceText.ToString();
        Assert.DoesNotContain("Secret", source);
        Assert.Contains("\"renamed\"", source);
        Assert.Contains("\"urn:member\", true", source);
    }
}
