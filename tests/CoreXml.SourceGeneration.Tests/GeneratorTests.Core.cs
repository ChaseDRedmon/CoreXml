using System.Globalization;
using System.Runtime.Loader;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using CoreXml.SourceGeneration;
using CoreXml.Serialization;
using Xunit;

namespace CoreXml.Tests;

public sealed partial class GeneratorTests
{
    private static readonly System.Collections.Immutable.ImmutableArray<MetadataReference> References = CoreXml.TestSupport.RoslynTestReferences.Full;

    private static (Compilation Output, GeneratorDriverRunResult Run) Generate(string model, string registration = "Model", string contextDeclaration = "public partial class Context : XmlSerializerContext")
    {
        var code = """
            #nullable enable
            using System;
            using System.Collections.Generic;
            using CoreXml.Serialization;
            """ + model + $"\n[XmlSerializable(typeof({registration}))] {contextDeclaration} {{ }}";
        return GenerateSources(code);
    }

    private static (Compilation Output, GeneratorDriverRunResult Run) GenerateSources(params string[] sources) => GenerateSources(LanguageVersion.Latest, sources);

    private static (Compilation Output, GeneratorDriverRunResult Run) GenerateSources(LanguageVersion language, params string[] sources)
    {
        var parseOptions = new CSharpParseOptions(language);
        var compilation = CSharpCompilation.Create("GeneratorProbe",
            sources.Select(code => CSharpSyntaxTree.ParseText(code, parseOptions)), References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new[] { new XmlSerializerGenerator().AsSourceGenerator() }, parseOptions: parseOptions);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);
        return (output, driver.GetRunResult());
    }

    [Theory]
    [InlineData("Default", "Fourth", "Fifth")]
    [InlineData("Default", "Fifth", "Fourth")]
    [InlineData("Metadata", "Fourth", "Fifth")]
    [InlineData("Metadata", "Fifth", "Fourth")]
    public void Independent_edition_defaults_emit_compile_and_preserve_supplied_options_and_shared_metadata(string mode, string edition, string opposite)
    {
        string model = SettingsModel.Replace("public class Model", "public sealed class Model", StringComparison.Ordinal);
        string context = SettingsContext("GenerationMode=XmlSourceGenerationMode." + mode + ",XmlEdition=Xml10Edition." + edition,
            members: "public XmlSerializerOptions? ProbeFactory()=>CreateGeneratedOptions();");
        string consumer = $$"""
            #nullable enable
            using System;
            using CoreXml;
            public static class Consumer {
                public static string Run() {
                    var a=Context.Default;var b=new Context();var c=new Context((XmlSerializerOptions?)null);
                    var supplied=new XmlSerializerOptions {XmlEdition=Xml10Edition.{{opposite}},MaxDepth=7};
                    var d=new Context(supplied);
                    var metadata=a.Entry;
                    if(!object.ReferenceEquals(metadata,b.Entry)||!object.ReferenceEquals(metadata,c.Entry)||
                       !object.ReferenceEquals(metadata,d.Entry)||Model.Created!=0)throw new Exception("edition-neutral metadata");
                    foreach(var context in new[]{a,b,c}) {
                        if(context.Options.XmlEdition!=Xml10Edition.{{edition}}||!context.Options.IsReadOnly||
                           !object.ReferenceEquals(context,context.Options.TypeInfoResolver))throw new Exception("generated defaults");
                    }
                    if(!object.ReferenceEquals(supplied,d.Options)||supplied.XmlEdition!=Xml10Edition.{{opposite}}||
                       supplied.MaxDepth!=7||!supplied.IsReadOnly||!object.ReferenceEquals(d,supplied.TypeInfoResolver))
                        throw new Exception("supplied options were replaced or merged");
                    var first=a.ProbeFactory();var second=a.ProbeFactory();
                    if(first is null||second is null||object.ReferenceEquals(first,second)||first.IsReadOnly||second.IsReadOnly||
                       first.TypeInfoResolver is not null||second.TypeInfoResolver is not null||
                       first.XmlEdition!=Xml10Edition.{{edition}}||second.XmlEdition!=Xml10Edition.{{edition}})
                        throw new Exception("fresh edition defaults");
                    if(object.ReferenceEquals(a.Options,b.Options)||!object.ReferenceEquals(a,Context.Default))throw new Exception("publication");
                    return "ok";
                }
            }
            """;
        foreach (bool reverse in new[] { false, true })
        {
            string[] inputs = [model, context, consumer];
            var (output, run) = GenerateSources(reverse ? inputs.Reverse().ToArray() : inputs);
            Assert.Empty(run.Diagnostics);
            var result = Assert.Single(run.Results); Assert.Null(result.Exception);
            string generated = Assert.Single(result.GeneratedSources).SourceText.ToString();
            Assert.Contains("CreateGeneratedOptions() => new global::CoreXml.XmlSerializerOptions { XmlEdition = global::CoreXml.Xml10Edition." + edition + " };", generated);
            Assert.DoesNotContain("Xml10Edition." + opposite, generated);
            if (string.Equals(mode, "Default", StringComparison.Ordinal)) Assert.Contains("static (global::CoreXml.Utf8XmlWriter writer, global::Model value) =>", generated);
            else Assert.DoesNotContain("global::CoreXml.Utf8XmlWriter", generated);
            Assert.Equal("ok", EmitHintConsumer(output));
        }
    }

    [Theory]
    [InlineData("Default", "Fourth")]
    [InlineData("Default", "Fifth")]
    [InlineData("Metadata", "Fourth")]
    [InlineData("Metadata", "Fifth")]
    public void Independent_edition_generated_metadata_retains_Fifth_only_names_without_binding_an_operation(string mode, string edition)
    {
        const string model = "[CoreXml.Serialization.XmlRoot(\"\\u037F\")] public class Model { [CoreXml.Serialization.XmlElement(\"\\U00010000\")] public int Value {get;set;} }";
        string context = SettingsContext("GenerationMode=XmlSourceGenerationMode." + mode + ",XmlEdition=Xml10Edition." + edition);
        const string consumer = """
            using System;
            using CoreXml;
            public static class Consumer {
                public static string Run() {
                    var fourth=new Context(new XmlSerializerOptions {XmlEdition=Xml10Edition.Fourth});
                    var fifth=new Context(new XmlSerializerOptions {XmlEdition=Xml10Edition.Fifth});
                    var metadata=Context.Default.Entry;
                    if(!object.ReferenceEquals(metadata,fourth.Entry)||!object.ReferenceEquals(metadata,fifth.Entry)||
                       metadata.RootName.Name!="\u037F"||metadata.Properties.Count!=1||metadata.Properties[0].Name!="\U00010000"||
                       fourth.Options.XmlEdition!=Xml10Edition.Fourth||fifth.Options.XmlEdition!=Xml10Edition.Fifth)
                        throw new Exception("metadata acquired an operation edition");
                    return "ok";
                }
            }
            """;
        var (output, run) = GenerateSources(model, context, consumer);
        Assert.Empty(run.Diagnostics); Assert.Null(Assert.Single(run.Results).Exception);
        Assert.Single(Assert.Single(run.Results).GeneratedSources);
        Assert.Equal("ok", EmitHintConsumer(output));
    }

    [Theory]
    [InlineData("", "Default")]
    [InlineData("[XmlSourceGenerationOptions]", "Default")]
    [InlineData("[XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode.Default)]", "Default")]
    [InlineData("[XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode.Metadata)]", "Metadata")]
    [InlineData("[XmlSourceGenerationOptions(WriteIndented=true)]", "Default")]
    [InlineData("[XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode.Metadata,WriteIndented=true)]", "Metadata")]
    public void Independent_edition_omitted_setting_has_no_incidental_generated_edition_binding(string attribute, string mode)
    {
        var (output, run) = Generate("public sealed class Model { public int Value {get;set;} }",
            contextDeclaration: attribute + " public partial class Context : XmlSerializerContext");
        Assert.Empty(run.Diagnostics);
        var result = Assert.Single(run.Results); Assert.Null(result.Exception);
        string generated = Assert.Single(result.GeneratedSources).SourceText.ToString();
        Assert.DoesNotContain("XmlEdition", generated); Assert.DoesNotContain("Xml10Edition", generated);
        if (attribute.Contains("WriteIndented", StringComparison.Ordinal))
            Assert.Contains("CreateGeneratedOptions() => new global::CoreXml.XmlSerializerOptions { WriteIndented = true };", generated);
        else Assert.DoesNotContain("CreateGeneratedOptions", generated);
        if (string.Equals(mode, "Default", StringComparison.Ordinal)) Assert.Contains("global::CoreXml.Utf8XmlWriter", generated);
        else Assert.DoesNotContain("global::CoreXml.Utf8XmlWriter", generated);
        Assert.DoesNotContain(output.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
        using var pe = new MemoryStream(); var emitted = output.Emit(pe);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics)); Assert.NotEqual(0, pe.Length);
    }

    [Theory]
    [InlineData("Default", "0")]
    [InlineData("Default", "3")]
    [InlineData("Default", "6")]
    [InlineData("Default", "-1")]
    [InlineData("Default", "int.MinValue")]
    [InlineData("Default", "int.MaxValue")]
    [InlineData("Metadata", "0")]
    [InlineData("Metadata", "3")]
    [InlineData("Metadata", "6")]
    [InlineData("Metadata", "-1")]
    [InlineData("Metadata", "int.MinValue")]
    [InlineData("Metadata", "int.MaxValue")]
    public void Independent_edition_invalid_constants_report_exact_STXG005_and_preserve_a_healthy_sibling(string mode, string value)
    {
        string setting = "XmlEdition=(Xml10Edition)" + value;
        string arguments = "GenerationMode=XmlSourceGenerationMode." + mode + "," + setting;
        string bad = SettingsContext(arguments, "Bad"), plain = SettingsContext(arguments, "Plain", roots: false);
        foreach (bool reverse in new[] { false, true })
        {
            string[] inputs = [SettingsModel, bad, plain, SettingsGood];
            var (output, run) = GenerateSources(reverse ? inputs.Reverse().ToArray() : inputs);
            var result = Assert.Single(run.Results); Assert.Null(result.Exception);
            Assert.Equal(2, run.Diagnostics.Length);
            Assert.All(run.Diagnostics, diagnostic => {
                Assert.Equal("CXMLG005", diagnostic.Id); Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
                Assert.Equal("CoreXml", diagnostic.Descriptor.Category);
                Assert.Equal("'XmlEdition' must be Fourth (4) or Fifth (5).", diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture));
                Assert.True(diagnostic.Location.IsInSource);
                Assert.Equal(setting, diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan));
            });
            Assert.Equal(new[] { bad, plain }.Order(StringComparer.Ordinal), run.Diagnostics.Select(d => d.Location.SourceTree!.ToString()).Order(StringComparer.Ordinal));
            Assert.Single(result.GeneratedSources);
            Assert.Contains(output.GetDiagnostics(), d => string.Equals(d.Id, "CS0534", StringComparison.Ordinal) && d.Severity == DiagnosticSeverity.Error);
            using var pe = new MemoryStream(); Assert.False(output.Emit(pe).Success); Assert.Equal(0, pe.Length);
            var rejected = output.SyntaxTrees.Where(t => string.Equals(t.ToString(), bad, StringComparison.Ordinal) || string.Equals(t.ToString(), plain, StringComparison.Ordinal)).ToArray();
            Assert.Equal("wire", EmitHintConsumer(output.RemoveSyntaxTrees(rejected)));
        }
    }

    [Theory]
    [InlineData("enum Xml10Edition { Fourth=4, Fifth=5 }", true)]
    [InlineData("enum Xml10Edition { Fourth=0, Fifth=1 }", true)]
    [InlineData("class Xml10Edition {}", true)]
    [InlineData("class XmlSerializerOptions { public core::CoreXml.Xml10Edition XmlEdition {get;set;} }", true)]
    [InlineData("class XmlSerializerOptions { public int XmlEdition {get;set;} }", true)]
    [InlineData("class XmlSerializerOptions { public core::CoreXml.Xml10Edition XmlEdition {get;} }", true)]
    [InlineData("class XmlSerializerOptions { public core::CoreXml.Xml10Edition XmlEdition {get;init;} }", true)]
    [InlineData("class XmlSerializerOptions {}", true)]
    [InlineData("class XmlSourceGenerationOptionsAttribute { public core::CoreXml.Xml10Edition XmlEdition {get;set;} }", true)]
    [InlineData("class XmlSourceGenerationOptionsAttribute {}", true)]
    [InlineData("", false)]
    public void Independent_edition_explicit_requests_require_genuine_globally_bound_Core_capabilities(string shadow, bool globalCore)
    {
        // Current genuine Core, not a stub or a historical-Core compatibility witness.
        string corePath = typeof(XmlSerializerContext).Assembly.Location;
        var references = References.DistinctBy(r => r.Display, StringComparer.Ordinal).Select(r => string.Equals(r.Display, corePath
, StringComparison.Ordinal) ? MetadataReference.CreateFromFile(corePath, MetadataReferenceProperties.Assembly.WithAliases(globalCore ? ["global", "core"] : ["core"])) : r).ToArray();
        Assert.Single(references, r => r.Properties.Aliases.Contains("core", StringComparer.Ordinal));
        foreach (string mode in new[] { "Default", "Metadata" })
        {
            string source = "extern alias core; " +
                (shadow.Length == 0 ? "" : "namespace CoreXml" +
                    (shadow.Contains("XmlSourceGenerationOptionsAttribute", StringComparison.Ordinal) ? ".Serialization" : "") + " { public " + shadow + " } ") +
                "public class Model { public int Value {get;set;} } " +
                "[core::CoreXml.Serialization.XmlSourceGenerationOptions(GenerationMode=core::CoreXml.Serialization.XmlSourceGenerationMode." + mode +
                ",XmlEdition=core::CoreXml.Xml10Edition.Fourth)] " +
                "[core::CoreXml.Serialization.XmlSerializable(typeof(Model))] " +
                "public partial class Context : core::CoreXml.Serialization.XmlSerializerContext {}";
            var input = CSharpCompilation.Create("EditionBindingProbe", [CSharpSyntaxTree.ParseText(source)], references,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            Assert.Equal(new[] { "CS0534" }, input.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), StringComparer.Ordinal);
            var genuine = input.SourceModule.ReferencedAssemblySymbols.Single(a => a.GetTypeByMetadataName("CoreXml.XmlSerializer") is not null);
            var edition = genuine.GetTypeByMetadataName("CoreXml.Xml10Edition")!;
            var options = genuine.GetTypeByMetadataName("CoreXml.XmlSerializerOptions")!;
            Assert.Equal(TypeKind.Enum, edition.TypeKind);
            Assert.True(SymbolEqualityComparer.Default.Equals(edition, Assert.Single(options.GetMembers("XmlEdition").OfType<IPropertySymbol>()).Type));
            GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
            driver = driver.RunGeneratorsAndUpdateCompilation(input, out var output, out _);
            var run = driver.GetRunResult(); var result = Assert.Single(run.Results);
            Assert.Null(result.Exception); Assert.Empty(result.GeneratedSources);
            var diagnostic = Assert.Single(run.Diagnostics);
            Assert.Equal("CXMLG001", diagnostic.Id); Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
            Assert.Equal("CoreXml", diagnostic.Descriptor.Category);
            Assert.Equal("Context 'Context' cannot emit XmlEdition with the expected globally bound Core enum and properties.", diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture));
            Assert.True(diagnostic.Location.IsInSource);
            Assert.Equal("Context", diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan));
            Assert.DoesNotContain(output.GetDiagnostics(), d => string.Equals(d.Id, "CS8785", StringComparison.Ordinal));
            using var pe = new MemoryStream(); var emitted = output.Emit(pe);
            Assert.False(emitted.Success); Assert.Equal(0, pe.Length);
            Assert.Contains(emitted.Diagnostics, d => string.Equals(d.Id, "CS0534", StringComparison.Ordinal) && d.Severity == DiagnosticSeverity.Error);
        }
    }

    [Theory]
    [InlineData("Default")]
    [InlineData("Metadata")]
    public void Generated_integer_and_Boolean_formatting_uses_invariant_and_literal_expressions(string mode)
    {
        var (output, run) = Generate("public sealed class Model { public int Number { get; set; } public bool Flag { get; set; } }",
            contextDeclaration: "[XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode." + mode + ")] public partial class Context : XmlSerializerContext");
        Assert.Empty(run.Diagnostics);
        var result = Assert.Single(run.Results);
        Assert.Null(result.Exception);
        string source = Assert.Single(result.GeneratedSources).SourceText.ToString();
        Assert.DoesNotContain("global::System.Xml.XmlConvert.ToString", source);
        if (string.Equals(mode, "Default", StringComparison.Ordinal))
        {
            Assert.Contains("static (global::CoreXml.Utf8XmlWriter writer, global::Model value) =>", source);
            Assert.Contains("writer.Text(member.ToString(global::System.Globalization.CultureInfo.InvariantCulture));", source);
            Assert.Contains("writer.Text(member ? \"true\" : \"false\");", source);
        }
        else
        {
            Assert.DoesNotContain("global::CoreXml.Utf8XmlWriter", source);
            Assert.DoesNotContain("CultureInfo.InvariantCulture", source);
        }
        Assert.DoesNotContain(output.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
        using var pe = new MemoryStream();
        var emitted = output.Emit(pe);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics));
    }

    [Theory]
    [InlineData("long", "Default")] [InlineData("long", "Metadata")]
    [InlineData("decimal", "Default")] [InlineData("decimal", "Metadata")]
    [InlineData("mixed", "Default")] [InlineData("mixed", "Metadata")]
    public void Generated_wide_numeric_formatters_bind_only_the_used_framework_overloads(string shape, string mode)
    {
        string members = string.Equals(shape, "mixed", StringComparison.Ordinal) ? "public long Number {get;set;} public decimal Amount {get;set;}" : $"public {shape} Value {{get;set;}}";
        var (output, run) = Generate("public sealed class Model { " + members + " }",
            contextDeclaration: "[XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode." + mode + ")] public partial class Context : XmlSerializerContext");
        Assert.Empty(run.Diagnostics); var result = Assert.Single(run.Results); Assert.Null(result.Exception);
        var generated = Assert.Single(result.GeneratedSources); string source = generated.SourceText.ToString();
        bool direct = string.Equals(mode, "Default", StringComparison.Ordinal);
        Assert.Equal(direct, source.Contains("static (global::CoreXml.Utf8XmlWriter writer, global::Model value) =>", StringComparison.Ordinal));
        Assert.Equal(direct && !string.Equals(shape, "decimal", StringComparison.Ordinal), source.Contains("global::System.Globalization.CultureInfo.InvariantCulture", StringComparison.Ordinal));
        Assert.Equal(direct && !string.Equals(shape, "long", StringComparison.Ordinal), source.Contains("global::System.Globalization.NumberFormatInfo.InvariantInfo", StringComparison.Ordinal));
        var semantic = output.GetSemanticModel(generated.SyntaxTree);
        var calls = generated.SyntaxTree.GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>()
            .Where(n => n.Expression.ToString().EndsWith(".ToString", StringComparison.Ordinal) && n.ArgumentList.Arguments.Count == 1).ToArray();
        Assert.Equal(direct ? string.Equals(shape, "mixed", StringComparison.Ordinal) ? 2 : 1 : 0, calls.Length);
        foreach (var call in calls)
        {
            var method = Assert.IsAssignableFrom<IMethodSymbol>(semantic.GetSymbolInfo(call).Symbol);
            Assert.True(method.ContainingType.SpecialType is SpecialType.System_Int64 or SpecialType.System_Decimal);
            Assert.Equal("System.IFormatProvider", Assert.Single(method.Parameters).Type.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString());
            var provider = Assert.IsAssignableFrom<IPropertySymbol>(semantic.GetSymbolInfo(call.ArgumentList.Arguments[0].Expression).Symbol);
            Assert.Equal(method.ContainingType.SpecialType == SpecialType.System_Decimal ? "System.Globalization.NumberFormatInfo.InvariantInfo" : "System.Globalization.CultureInfo.InvariantCulture",
                provider.ContainingType.ToDisplayString() + "." + provider.Name);
            Assert.False(provider.Locations.Any(l => l.IsInSource));
        }
        Assert.DoesNotContain(output.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
        using var pe = new MemoryStream(); var emitted = output.Emit(pe);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics));
    }

    [Theory]
    [InlineData("long", "CultureInfo", "InvariantCulture", false)]
    [InlineData("decimal", "NumberFormatInfo", "InvariantInfo", false)]
    [InlineData("long", "NumberFormatInfo", "InvariantInfo", true)]
    [InlineData("decimal", "CultureInfo", "InvariantCulture", true)]
    public void Wide_numeric_formatter_shadows_reject_only_the_used_provider(string scalar, string shadow, string property, bool direct)
    {
        string model = $"public sealed class Model {{ public {scalar} Value {{get;set;}} }} namespace System.Globalization {{ public sealed class {shadow} {{ public static {shadow} {property} => new(); }} }}";
        var (output, run) = Generate(model);
        Assert.Empty(run.Diagnostics); var result = Assert.Single(run.Results); Assert.Null(result.Exception);
        string source = Assert.Single(result.GeneratedSources).SourceText.ToString();
        Assert.Equal(direct, source.Contains("static (global::CoreXml.Utf8XmlWriter writer, global::Model value) =>", StringComparison.Ordinal));
        Assert.DoesNotContain("global::System.Globalization." + shadow + "." + property, source);
        Assert.DoesNotContain(output.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
        using var pe = new MemoryStream(); var emitted = output.Emit(pe);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics));
    }

    [Theory]
    [InlineData("Default")]
    [InlineData("Metadata")]
    public void Generated_Boolean_and_string_only_formatting_has_no_incidental_culture_dependency(string mode)
    {
        var (output, run) = Generate("public sealed class Model { public bool Flag { get; set; } public string Label { get; set; } = \"plain\"; }",
            contextDeclaration: "[XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode." + mode + ")] public partial class Context : XmlSerializerContext");
        Assert.Empty(run.Diagnostics);
        var result = Assert.Single(run.Results);
        Assert.Null(result.Exception);
        string source = Assert.Single(result.GeneratedSources).SourceText.ToString();
        Assert.DoesNotContain("global::System.Xml.XmlConvert.ToString", source);
        Assert.DoesNotContain("System.Globalization", source);
        Assert.DoesNotContain("IFormatProvider", source);
        if (string.Equals(mode, "Default", StringComparison.Ordinal))
        {
            Assert.Contains("static (global::CoreXml.Utf8XmlWriter writer, global::Model value) =>", source);
            Assert.Contains("writer.Text(member ? \"true\" : \"false\");", source);
            Assert.Contains("if (member.Length > 0) writer.Text(member);", source);
        }
        else
            Assert.DoesNotContain("global::CoreXml.Utf8XmlWriter", source);
        Assert.DoesNotContain(output.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
        using var pe = new MemoryStream();
        var emitted = output.Emit(pe);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics));
    }

    public static IEnumerable<object[]> XmlNameAdmissionCases()
    {
        foreach (string mapping in new[] { "root", "property", "field", "attribute" })
        {
            yield return [mapping, "\\u037F", true, false];
            yield return [mapping, "\\U00010000", true, false];
            yield return [mapping, "a:b", false, false];
            yield return [mapping, "", false, false];
            // Keep the surrogate escaped in source so Roslyn, not the file encoding, sees it.
            yield return [mapping, "\\uD800", false, false];
            yield return [mapping, "ordinary_name-1", false, true];
            yield return [mapping, "\\u00E9", false, true];
        }
    }

    [Theory]
    [MemberData(nameof(XmlNameAdmissionCases))]
    public void Native_contract_name_admission_reports_diagnostics_without_generator_failure(
        string mapping, string escapedName, bool fifthEditionOnly, bool accepted)
    {
        foreach (string mode in new[] { "Default", "Metadata" })
        {
            string argument = "\"" + escapedName + "\"";
            string model = mapping switch
            {
                "root" => $"[XmlRoot({argument})] public class Model {{ public int Value {{get;set;}} }}",
                "property" => $"public class Model {{ [XmlElement({argument})] public int Value {{get;set;}} }}",
                "field" => $"public class Model {{ [XmlElement({argument})] public int Value; }}",
                "attribute" => $"public class Model {{ [XmlAttribute({argument})] public int Value {{get;set;}} }}",
                _ => throw new ArgumentOutOfRangeException(nameof(mapping))
            };
            var (output, run) = Generate(model, contextDeclaration:
                "[XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode." + mode + ")] public partial class Context : XmlSerializerContext");
            var result = Assert.Single(run.Results);
            Assert.Null(result.Exception);
            Assert.DoesNotContain(run.Diagnostics, d => string.Equals(d.Id, "CS8785", StringComparison.Ordinal));
            Assert.DoesNotContain(output.GetDiagnostics(), d => string.Equals(d.Id, "CS8785", StringComparison.Ordinal));
            using var pe = new MemoryStream();
            // Keep the original theory rows/identities; current Core admits Fifth Edition names.
            if (accepted || fifthEditionOnly)
            {
                Assert.Empty(run.Diagnostics);
                Assert.NotEmpty(result.GeneratedSources);
                Assert.DoesNotContain(output.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
                Assert.True(output.Emit(pe).Success);
                Assert.NotEqual(0, pe.Length);
            }
            else
            {
                var diagnostic = Assert.Single(run.Diagnostics);
                // Invalid names are unsupported models, not invalid context/property aliases.
                Assert.Equal("CXMLG002", diagnostic.Id);
                Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
                Assert.Equal("CoreXml", diagnostic.Descriptor.Category);
                Assert.Contains(string.Equals(mapping, "root", StringComparison.Ordinal) ? "root" : string.Equals(mapping, "field", StringComparison.Ordinal) ? "field 'Value'" : "property 'Value'", diagnostic.GetMessage(CultureInfo.InvariantCulture));
                Assert.DoesNotContain("valid XML 1.0 Fifth Edition NCName", diagnostic.GetMessage(CultureInfo.InvariantCulture));
                if (string.Equals(mapping, "field", StringComparison.Ordinal) && escapedName.Length == 0)
                    Assert.Contains("invalid XmlElement payload", diagnostic.GetMessage(CultureInfo.InvariantCulture));
                else
                    Assert.Contains("name", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("native", diagnostic.GetMessage(CultureInfo.InvariantCulture));
                Assert.Empty(result.GeneratedSources);
                Assert.False(output.Emit(pe).Success);
                Assert.Equal(0, pe.Length);
            }
        }
    }

    [Theory]
    [InlineData("Default")][InlineData("Metadata")]
    public void Implicit_Fifth_Edition_only_CLR_root_keeps_native_admission(string mode)
    {
        var (output, run) = Generate("public sealed class \u037F { public int Value { get; set; } }", registration: "\u037F",
            contextDeclaration: "[XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode." + mode + ")] public partial class Context : XmlSerializerContext");
        var diagnostic = Assert.Single(run.Diagnostics);
        Assert.Equal("CXMLG002", diagnostic.Id);
        Assert.Contains("root", diagnostic.GetMessage(CultureInfo.InvariantCulture));
        Assert.Null(Assert.Single(run.Results).Exception);
        Assert.Empty(Assert.Single(run.Results).GeneratedSources);
        using var pe = new MemoryStream();
        Assert.False(output.Emit(pe).Success); Assert.Equal(0, pe.Length);
    }

    [Theory]
    [InlineData("public bool UseNativeReader { get; set; }")]
    [InlineData("public string UseNativeReader { get; set; }")]
    [InlineData("public static bool UseNativeReader { get; set; }")]
    [InlineData("public bool UseNativeReader { get; }")]
    [InlineData("public bool UseNativeReader { get; init; }")]
    public void Source_shadow_options_cannot_authorize_Fifth_Edition_names_even_with_capability_spelling(string declaration)
    {
        // This is a current-Core binding control, not an older-Core binary compatibility witness.
        string source = "using CoreXml.Serialization; " +
            "namespace CoreXml { public class XmlSerializerOptions { " + declaration + " } } " +
            "[XmlRoot(\"\\u037F\")] public sealed class Model { public int Value { get; set; } } " +
            "[XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext {}";
        var (output, run) = GenerateSources(source);
        var core = output.GetTypeByMetadataName("CoreXml.Serialization.XmlSerializerContext")!.ContainingAssembly;
        var genuine = core.GetTypeByMetadataName("CoreXml.XmlSerializerOptions")!;
        Assert.Empty(genuine.GetMembers("UseNativeReader"));
        var edition = core.GetTypeByMetadataName("CoreXml.Xml10Edition")!;
        Assert.Equal(TypeKind.Enum, edition.TypeKind);
        Assert.Equal(Accessibility.Public, edition.DeclaredAccessibility);
        Assert.Equal(SpecialType.System_Int32, edition.EnumUnderlyingType!.SpecialType);
        Assert.True(SymbolEqualityComparer.Default.Equals(core, edition.ContainingAssembly));
        foreach (var (name, value) in new[] { ("Fourth", 4), ("Fifth", 5) })
        {
            var field = Assert.IsAssignableFrom<IFieldSymbol>(Assert.Single(edition.GetMembers(name)));
            Assert.Equal(Accessibility.Public, field.DeclaredAccessibility);
            Assert.True(field.IsStatic && field.IsConst && field.HasConstantValue);
            Assert.Equal(value, Assert.IsType<int>(field.ConstantValue));
            Assert.True(SymbolEqualityComparer.Default.Equals(edition, field.Type));
            Assert.True(SymbolEqualityComparer.Default.Equals(edition, field.ContainingType));
        }
        foreach (var owner in new[] { genuine, core.GetTypeByMetadataName("CoreXml.Serialization.XmlSourceGenerationOptionsAttribute")! })
        {
            Assert.Equal(TypeKind.Class, owner.TypeKind);
            Assert.Equal(Accessibility.Public, owner.DeclaredAccessibility);
            Assert.True(SymbolEqualityComparer.Default.Equals(core, owner.ContainingAssembly));
            var property = Assert.IsAssignableFrom<IPropertySymbol>(Assert.Single(owner.GetMembers("XmlEdition")));
            Assert.Equal(Accessibility.Public, property.DeclaredAccessibility);
            Assert.False(property.IsStatic || property.IsIndexer || property.ReturnsByRef || property.ReturnsByRefReadonly);
            Assert.Empty(property.Parameters);
            Assert.True(SymbolEqualityComparer.Default.Equals(edition, property.Type));
            Assert.True(SymbolEqualityComparer.Default.Equals(owner, property.ContainingType));
            var getter = property.GetMethod!;
            var setter = property.SetMethod!;
            Assert.NotNull(getter); Assert.NotNull(setter);
            Assert.Equal(MethodKind.PropertyGet, getter.MethodKind);
            Assert.Equal(MethodKind.PropertySet, setter.MethodKind);
            Assert.Equal(Accessibility.Public, getter.DeclaredAccessibility);
            Assert.Equal(Accessibility.Public, setter.DeclaredAccessibility);
            Assert.False(getter.IsStatic || getter.ReturnsByRef || getter.ReturnsByRefReadonly || setter.IsStatic || setter.IsInitOnly);
            Assert.Empty(getter.Parameters); Assert.True(setter.ReturnsVoid);
            Assert.True(SymbolEqualityComparer.Default.Equals(edition, getter.ReturnType));
            Assert.True(SymbolEqualityComparer.Default.Equals(owner, getter.ContainingType));
            Assert.True(SymbolEqualityComparer.Default.Equals(owner, setter.ContainingType));
            var parameter = Assert.Single(setter.Parameters);
            Assert.Equal(RefKind.None, parameter.RefKind);
            Assert.True(SymbolEqualityComparer.Default.Equals(edition, parameter.Type));
        }
        var shadow = output.Assembly.GetTypeByMetadataName("CoreXml.XmlSerializerOptions")!;
        Assert.False(SymbolEqualityComparer.Default.Equals(genuine, shadow));
        Assert.True(shadow.Locations.Any(l => l.IsInSource));
        var diagnostic = Assert.Single(run.Diagnostics);
        Assert.Equal("CXMLG002", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal("CoreXml", diagnostic.Descriptor.Category);
        Assert.Equal("Type 'Model' is unsupported: root name '\u037F' is a valid XML 1.0 Fifth Edition NCName but is not supported by the native XML backend", diagnostic.GetMessage(CultureInfo.InvariantCulture));
        Assert.Null(Assert.Single(run.Results).Exception);
        Assert.Empty(Assert.Single(run.Results).GeneratedSources);
        using var pe = new MemoryStream();
        var emitted = output.Emit(pe);
        Assert.False(emitted.Success); Assert.Equal(0, pe.Length);
        Assert.DoesNotContain(emitted.Diagnostics, d => string.Equals(d.Id, "CS8785", StringComparison.Ordinal));
        Assert.Contains(emitted.Diagnostics, d => string.Equals(d.Id, "CS0534", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("[XmlAttribute(\"v\")]")]
    [InlineData("[XmlText]")]
    public void Source_owned_Version_lookalikes_do_not_gain_scalar_mapping(string mapping)
    {
        var (_, run) = Generate("namespace System { public sealed class Version {} } " +
            "public class Model { " + mapping + " public global::System.Version Value { get; set; } = new(); }");
        Assert.Equal("CXMLG002", Assert.Single(run.Diagnostics).Id);
        Assert.Empty(Assert.Single(run.Results).GeneratedSources);
    }

    [Theory]
    [InlineData("Memory", "[XmlAttribute(\"b\")]")]
    [InlineData("Memory", "[XmlText]")]
    [InlineData("ReadOnlyMemory", "[XmlAttribute(\"b\")]")]
    [InlineData("ReadOnlyMemory", "[XmlText]")]
    public void Source_owned_byte_memory_lookalikes_do_not_gain_scalar_mapping(string name, string mapping)
    {
        var (_, run) = Generate("namespace System { public struct " + name + "<T> {} } " +
            "public class Model { " + mapping + " public global::System." + name + "<byte> Value { get; set; } }");
        Assert.Equal("CXMLG002", Assert.Single(run.Diagnostics).Id);
        Assert.Empty(Assert.Single(run.Results).GeneratedSources);
    }

    [Theory]
    [InlineData("[XmlAttribute(\"h\")]")]
    [InlineData("[XmlText]")]
    public void Source_owned_Half_lookalikes_do_not_gain_scalar_mapping(string mapping)
    {
        var (_, run) = Generate("namespace System { public sealed class Half {} } " +
            "public class Model { " + mapping + " public global::System.Half Value { get; set; } = new(); }");
        Assert.Equal("CXMLG002", Assert.Single(run.Diagnostics).Id);
        Assert.Empty(Assert.Single(run.Results).GeneratedSources);
    }

    [Theory]
    [InlineData("Memory")]
    [InlineData("ReadOnlyMemory")]
    [InlineData("DateOnly")]
    public void Genuine_scalar_types_with_rebound_global_names_reject_before_emission(string name)
    {
        string corePath = typeof(Memory<byte>).Assembly.Location;
        var references = References.DistinctBy(r => r.Display, StringComparer.Ordinal).Select(r => string.Equals(r.Display, corePath
, StringComparison.Ordinal) ? MetadataReference.CreateFromFile(corePath, MetadataReferenceProperties.Assembly.WithAliases(["global", "bcl"])) : r).ToArray();
        Assert.Single(references, r => r.Properties.Aliases.Contains("bcl", StringComparer.Ordinal));
        string generic = string.Equals(name, "DateOnly", StringComparison.Ordinal) ? "" : "<T>";
        string argument = string.Equals(name, "DateOnly", StringComparison.Ordinal) ? "" : "<byte>";
        string source = "extern alias bcl; using CoreXml.Serialization; " +
            "namespace System { public class " + name + generic + " {} } " +
            "public class Model { [XmlAttribute(\"b\")] public bcl::System." + name + argument + " Value { get; } } " +
            "[XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext {}";
        var input = CSharpCompilation.Create("ScalarEmissionProbe", [CSharpSyntaxTree.ParseText(source)], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        // Only the expected not-yet-generated context override may be missing.
        Assert.Equal(new[] { "CS0534" }, input.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), StringComparer.Ordinal);
        var property = Assert.Single(input.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>());
        Assert.Equal(typeof(Memory<byte>).Assembly.GetName().Name, property.Type.ContainingAssembly.Name);
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
        driver = driver.RunGeneratorsAndUpdateCompilation(input, out _, out _);
        var run = driver.GetRunResult();
        Assert.Equal("CXMLG002", Assert.Single(run.Diagnostics).Id);
        Assert.Empty(Assert.Single(run.Results).GeneratedSources);
    }

    [Fact]
    public void Ordinary_nongeneric_Memory_named_classes_keep_object_contract_fallback()
    {
        var (output, run) = Generate("namespace System { public class Memory { public int Value { get; set; } } } " +
            "public class Model { public global::System.Memory Value { get; set; } = new(); }");
        Assert.Empty(run.Diagnostics);
        using var pe = new MemoryStream();
        var emitted = output.Emit(pe);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics));
    }

    [Fact]
    public void Byte_memory_struct_root_generation_emits_cleanly()
    {
        var (output, run) = Generate("", "global::System.Memory<byte>");
        Assert.Empty(run.Diagnostics);
        using var pe = new MemoryStream();
        var emitted = output.Emit(pe);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics));
    }
}
