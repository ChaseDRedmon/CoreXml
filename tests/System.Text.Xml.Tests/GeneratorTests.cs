using System.Runtime.Loader;
using System.Text;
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
        return GenerateSources(code);
    }

    private static (Compilation Output, GeneratorDriverRunResult Run) GenerateSources(params string[] sources)
    {
        var compilation = CSharpCompilation.Create("GeneratorProbe",
            sources.Select(code => CSharpSyntaxTree.ParseText(code, new CSharpParseOptions(LanguageVersion.Latest))), References,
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

    [Theory]
    [InlineData("A", "B_Context", "A_B", "Context")]
    [InlineData("A", "Context", "a", "Context")]
    [InlineData("A_", "B", "A", "_B")]
    [InlineData("@class", "@event", "_class", "_event")]
    [InlineData("\u00C5", "Context", "A\u030A", "Context")]
    public void Distinct_context_hints_are_reversible_and_order_independent(string firstNs, string firstName, string secondNs, string secondName)
    {
        string first = "global::" + firstNs + "." + firstName, second = "global::" + secondNs + "." + secondName;
        string consumer = $$"""
            public static class Consumer {
                public static string Run() {
                    var a={{first}}.Default; var b={{second}}.Default;
                    if(!object.ReferenceEquals(a.Entry,a.GetTypeInfo(typeof(Model))) ||
                       !object.ReferenceEquals(b.Entry,b.GetTypeInfo(typeof(Model))) ||
                       object.ReferenceEquals(a.Entry,b.Entry)) throw new System.Exception("metadata identity");
                    var options=new System.Text.Xml.XmlSerializerOptions {WriteIndented=true};
                    var custom=new {{first}}(options);
                    if(!object.ReferenceEquals(custom.Options,options) || !options.IsReadOnly ||
                       !object.ReferenceEquals(options.TypeInfoResolver,custom) ||
                       !object.ReferenceEquals(custom.Entry,a.Entry)) throw new System.Exception("options");
                    var model=new Model {Value=7};
                    string x=System.Text.Xml.XmlSerializer.Serialize(model,a), y=System.Text.Xml.XmlSerializer.Serialize(model,b);
                    if(System.Text.Xml.XmlSerializer.Deserialize<Model>(x,a)!.Value!=7 ||
                       System.Text.Xml.XmlSerializer.Deserialize<Model>(y,b)!.Value!=7) throw new System.Exception("roundtrip");
                    return x+"|"+y;
                }
            }
            """;
        string[] sources = [HintModel, HintContext(firstNs, firstName), HintContext(secondNs, secondName), consumer];
        Dictionary<string, string>? prior = null;
        foreach (bool reverse in new[] { false, true })
        {
            var (output, run) = GenerateSources(reverse ? sources.Reverse().ToArray() : sources);
            Assert.Empty(run.Diagnostics);
            var result = Assert.Single(run.Results); Assert.Null(result.Exception); Assert.Equal(2, result.GeneratedSources.Length);
            var mapping = result.GeneratedSources.ToDictionary(s => s.HintName, s => s.SourceText.ToString(), StringComparer.Ordinal);
            Assert.Equal(2, mapping.Keys.Distinct(StringComparer.OrdinalIgnoreCase).Count());
            string[] decoded = mapping.Keys.Select(h => {
                const string suffix = ".XmlSerializer.g.cs";
                Assert.EndsWith(suffix, h); string stem = h[..^suffix.Length];
                Assert.Equal(0, stem.Length % 4); Assert.All(stem, c => Assert.True(c is >= '0' and <= '9' or >= 'A' and <= 'F'));
                return Encoding.BigEndianUnicode.GetString(Convert.FromHexString(stem));
            }).OrderBy(s => s, StringComparer.Ordinal).ToArray();
            Assert.Equal(new[] { firstNs + "." + firstName, secondNs + "." + secondName }.OrderBy(s => s, StringComparer.Ordinal), decoded);
            if (prior is not null) Assert.Equal(prior.OrderBy(p => p.Key, StringComparer.Ordinal), mapping.OrderBy(p => p.Key, StringComparer.Ordinal));
            prior = mapping;
            Assert.Equal("<wire><Value>7</Value></wire>|<wire><Value>7</Value></wire>", EmitHintConsumer(output));
        }
    }

    [Fact]
    public void Same_context_partial_registrations_still_emit_one_source_in_either_order()
    {
        const string duplicate = "namespace A { [System.Text.Xml.Serialization.XmlSerializable(typeof(Model),TypeInfoPropertyName=\"Entry\")] public partial class Context { } }";
        const string consumer = "public static class Consumer { public static string Run() => A.Context.Default.Entry.RootName.Name; }";
        string[] sources = [HintModel, HintContext("A", "Context"), duplicate, consumer];
        string? hint = null, generated = null;
        foreach (bool reverse in new[] { false, true })
        {
            var (output, run) = GenerateSources(reverse ? sources.Reverse().ToArray() : sources);
            Assert.Empty(run.Diagnostics); var result = Assert.Single(run.Results); Assert.Null(result.Exception);
            var source = Assert.Single(result.GeneratedSources);
            Assert.Single(output.GetTypeByMetadataName("A.Context")!.GetMembers("Entry").OfType<IPropertySymbol>());
            if (hint is not null) { Assert.Equal(hint, source.HintName); Assert.Equal(generated, source.SourceText.ToString()); }
            hint = source.HintName; generated = source.SourceText.ToString(); Assert.Equal("wire", EmitHintConsumer(output));
        }
    }

    private const string HintModel = "#nullable enable\n[System.Text.Xml.Serialization.XmlRoot(\"wire\")] public class Model { public int Value {get;set;} }";
    private static string HintContext(string ns, string name) => "namespace " + ns + " { [System.Text.Xml.Serialization.XmlSerializable(typeof(global::Model),TypeInfoPropertyName=\"Entry\")] public partial class " + name + " : System.Text.Xml.Serialization.XmlSerializerContext { } }";
    private static string EmitHintConsumer(Compilation output)
    {
        Assert.DoesNotContain(output.GetDiagnostics(), d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning);
        using var pe = new MemoryStream(); var emitted = output.Emit(pe);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics)); pe.Position = 0;
        var context = new AssemblyLoadContext("SourceHintProbe", isCollectible: true);
        context.Resolving += (_, name) => name.Name == typeof(XmlSerializerContext).Assembly.GetName().Name ? typeof(XmlSerializerContext).Assembly : null;
        try { return (string)context.LoadFromStream(pe).GetType("Consumer")!.GetMethod("Run")!.Invoke(null, null)!; }
        finally { context.Unload(); }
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
