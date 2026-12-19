using System.Globalization;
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
            using System.Text.Xml;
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
            Assert.Contains("CreateGeneratedOptions() => new global::System.Text.Xml.XmlSerializerOptions { XmlEdition = global::System.Text.Xml.Xml10Edition." + edition + " };", generated);
            Assert.DoesNotContain("Xml10Edition." + opposite, generated);
            if (string.Equals(mode, "Default", StringComparison.Ordinal)) Assert.Contains("static (global::System.Text.Xml.Utf8XmlWriter writer, global::Model value) =>", generated);
            else Assert.DoesNotContain("global::System.Text.Xml.Utf8XmlWriter", generated);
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
        const string model = "[System.Text.Xml.Serialization.XmlRoot(\"\\u037F\")] public class Model { [System.Text.Xml.Serialization.XmlElement(\"\\U00010000\")] public int Value {get;set;} }";
        string context = SettingsContext("GenerationMode=XmlSourceGenerationMode." + mode + ",XmlEdition=Xml10Edition." + edition);
        const string consumer = """
            using System;
            using System.Text.Xml;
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
            Assert.Contains("CreateGeneratedOptions() => new global::System.Text.Xml.XmlSerializerOptions { WriteIndented = true };", generated);
        else Assert.DoesNotContain("CreateGeneratedOptions", generated);
        if (string.Equals(mode, "Default", StringComparison.Ordinal)) Assert.Contains("global::System.Text.Xml.Utf8XmlWriter", generated);
        else Assert.DoesNotContain("global::System.Text.Xml.Utf8XmlWriter", generated);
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
                Assert.Equal("STXG005", diagnostic.Id); Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
                Assert.Equal("System.Text.Xml", diagnostic.Descriptor.Category);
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
    [InlineData("class XmlSerializerOptions { public core::System.Text.Xml.Xml10Edition XmlEdition {get;set;} }", true)]
    [InlineData("class XmlSerializerOptions { public int XmlEdition {get;set;} }", true)]
    [InlineData("class XmlSerializerOptions { public core::System.Text.Xml.Xml10Edition XmlEdition {get;} }", true)]
    [InlineData("class XmlSerializerOptions { public core::System.Text.Xml.Xml10Edition XmlEdition {get;init;} }", true)]
    [InlineData("class XmlSerializerOptions {}", true)]
    [InlineData("class XmlSourceGenerationOptionsAttribute { public core::System.Text.Xml.Xml10Edition XmlEdition {get;set;} }", true)]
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
                (shadow.Length == 0 ? "" : "namespace System.Text.Xml" +
                    (shadow.Contains("XmlSourceGenerationOptionsAttribute", StringComparison.Ordinal) ? ".Serialization" : "") + " { public " + shadow + " } ") +
                "public class Model { public int Value {get;set;} } " +
                "[core::System.Text.Xml.Serialization.XmlSourceGenerationOptions(GenerationMode=core::System.Text.Xml.Serialization.XmlSourceGenerationMode." + mode +
                ",XmlEdition=core::System.Text.Xml.Xml10Edition.Fourth)] " +
                "[core::System.Text.Xml.Serialization.XmlSerializable(typeof(Model))] " +
                "public partial class Context : core::System.Text.Xml.Serialization.XmlSerializerContext {}";
            var input = CSharpCompilation.Create("EditionBindingProbe", [CSharpSyntaxTree.ParseText(source)], references,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            Assert.Equal(new[] { "CS0534" }, input.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), StringComparer.Ordinal);
            var genuine = input.SourceModule.ReferencedAssemblySymbols.Single(a => a.GetTypeByMetadataName("System.Text.Xml.XmlSerializer") is not null);
            var edition = genuine.GetTypeByMetadataName("System.Text.Xml.Xml10Edition")!;
            var options = genuine.GetTypeByMetadataName("System.Text.Xml.XmlSerializerOptions")!;
            Assert.Equal(TypeKind.Enum, edition.TypeKind);
            Assert.True(SymbolEqualityComparer.Default.Equals(edition, Assert.Single(options.GetMembers("XmlEdition").OfType<IPropertySymbol>()).Type));
            GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
            driver = driver.RunGeneratorsAndUpdateCompilation(input, out var output, out _);
            var run = driver.GetRunResult(); var result = Assert.Single(run.Results);
            Assert.Null(result.Exception); Assert.Empty(result.GeneratedSources);
            var diagnostic = Assert.Single(run.Diagnostics);
            Assert.Equal("STXG001", diagnostic.Id); Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
            Assert.Equal("System.Text.Xml", diagnostic.Descriptor.Category);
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
            Assert.Contains("static (global::System.Text.Xml.Utf8XmlWriter writer, global::Model value) =>", source);
            Assert.Contains("writer.Text(member.ToString(global::System.Globalization.CultureInfo.InvariantCulture));", source);
            Assert.Contains("writer.Text(member ? \"true\" : \"false\");", source);
        }
        else
        {
            Assert.DoesNotContain("global::System.Text.Xml.Utf8XmlWriter", source);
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
        Assert.Equal(direct, source.Contains("static (global::System.Text.Xml.Utf8XmlWriter writer, global::Model value) =>", StringComparison.Ordinal));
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
        Assert.Equal(direct, source.Contains("static (global::System.Text.Xml.Utf8XmlWriter writer, global::Model value) =>", StringComparison.Ordinal));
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
            Assert.Contains("static (global::System.Text.Xml.Utf8XmlWriter writer, global::Model value) =>", source);
            Assert.Contains("writer.Text(member ? \"true\" : \"false\");", source);
            Assert.Contains("if (member.Length > 0) writer.Text(member);", source);
        }
        else
            Assert.DoesNotContain("global::System.Text.Xml.Utf8XmlWriter", source);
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
                Assert.Equal("STXG002", diagnostic.Id);
                Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
                Assert.Equal("System.Text.Xml", diagnostic.Descriptor.Category);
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
        Assert.Equal("STXG002", diagnostic.Id);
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
        string source = "using System.Text.Xml.Serialization; " +
            "namespace System.Text.Xml { public class XmlSerializerOptions { " + declaration + " } } " +
            "[XmlRoot(\"\\u037F\")] public sealed class Model { public int Value { get; set; } } " +
            "[XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext {}";
        var (output, run) = GenerateSources(source);
        var core = output.GetTypeByMetadataName("System.Text.Xml.Serialization.XmlSerializerContext")!.ContainingAssembly;
        var genuine = core.GetTypeByMetadataName("System.Text.Xml.XmlSerializerOptions")!;
        Assert.Empty(genuine.GetMembers("UseNativeReader"));
        var edition = core.GetTypeByMetadataName("System.Text.Xml.Xml10Edition")!;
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
        foreach (var owner in new[] { genuine, core.GetTypeByMetadataName("System.Text.Xml.Serialization.XmlSourceGenerationOptionsAttribute")! })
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
        var shadow = output.Assembly.GetTypeByMetadataName("System.Text.Xml.XmlSerializerOptions")!;
        Assert.False(SymbolEqualityComparer.Default.Equals(genuine, shadow));
        Assert.True(shadow.Locations.Any(l => l.IsInSource));
        var diagnostic = Assert.Single(run.Diagnostics);
        Assert.Equal("STXG002", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal("System.Text.Xml", diagnostic.Descriptor.Category);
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
        Assert.Equal("STXG002", Assert.Single(run.Diagnostics).Id);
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
        Assert.Equal("STXG002", Assert.Single(run.Diagnostics).Id);
        Assert.Empty(Assert.Single(run.Results).GeneratedSources);
    }

    [Theory]
    [InlineData("[XmlAttribute(\"h\")]")]
    [InlineData("[XmlText]")]
    public void Source_owned_Half_lookalikes_do_not_gain_scalar_mapping(string mapping)
    {
        var (_, run) = Generate("namespace System { public sealed class Half {} } " +
            "public class Model { " + mapping + " public global::System.Half Value { get; set; } = new(); }");
        Assert.Equal("STXG002", Assert.Single(run.Diagnostics).Id);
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
        string source = "extern alias bcl; using System.Text.Xml.Serialization; " +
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
        Assert.Equal("STXG002", Assert.Single(run.Diagnostics).Id);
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
    public void Byte_memory_struct_root_generation_remains_unsupported()
    {
        var (_, run) = Generate("", "global::System.Memory<byte>");
        Assert.Equal("STXG002", Assert.Single(run.Diagnostics).Id);
    }

    [Fact]
    public void Nonenumerable_generic_interface_names_do_not_obstruct_ordinary_contracts()
    {
        // Inspect the genuine definitions from the actual referenced BCL assembly before the loop.
        var baseline = CSharpCompilation.Create("BclInterfaceInheritance", references: References);
        var genericEnumerable = baseline.GetSpecialType(SpecialType.System_Collections_Generic_IEnumerable_T);
        var coreEnumerable = genericEnumerable.ContainingAssembly;
        var contracts = new[] {
            ("ICollection`1", "System.Collections.Generic.ICollection<T>"),
            ("IList`1", "System.Collections.Generic.IList<T>"),
            ("IReadOnlyList`1", "System.Collections.Generic.IReadOnlyList<T>"),
            ("IReadOnlyCollection`1", "System.Collections.Generic.IReadOnlyCollection<T>"),
            ("IReadOnlyDictionary`2", "System.Collections.Generic.IReadOnlyDictionary<TKey, TValue>"),
            ("IDictionary`2", "System.Collections.Generic.IDictionary<TKey, TValue>")
        };
        foreach (var (metadataName, displayName) in contracts)
        {
            var definition = coreEnumerable.GetTypeByMetadataName("System.Collections.Generic." + metadataName)!;
            Assert.Equal(displayName, definition.ToDisplayString());
            Assert.Contains(definition.AllInterfaces, i => SymbolEqualityComparer.Default.Equals(i.OriginalDefinition, genericEnumerable));
        }

        var cases = new[] {
            ("ICollection`1", "ICollection<int>"), ("IList`1", "IList<int>"),
            ("IReadOnlyList`1", "IReadOnlyList<int>"), ("IReadOnlyCollection`1", "IReadOnlyCollection<int>"),
            ("IReadOnlyDictionary`2", "IReadOnlyDictionary<string,int>"), ("IDictionary`2", "IDictionary<string,int>")
        };
        foreach (var (metadataName, fakeUse) in cases)
        {
            string fakeType = metadataName.EndsWith("`2", StringComparison.Ordinal) ? "<TKey,TValue>" : "<T>";
            string fakeDeclaration = "namespace System.Collections.Generic { public interface " + metadataName[..metadataName.IndexOf('`')] + fakeType + " {} }";
            string source = $$"""
                #nullable enable
                using System;
                using System.Collections.Generic;
                using System.Linq;
                using System.Text.Xml;
                using System.Text.Xml.Serialization;
                using System.Text.Xml.Serialization.Metadata;
                using S = System.Text.Xml.XmlSerializer;
                {{fakeDeclaration}}
                public class Leaf { public string Name {get;set;} = ""; }
                [global::System.Text.Xml.Serialization.XmlUnmappedMemberHandling(global::System.Text.Xml.XmlUnmappedMemberHandling.Disallow)]
                public class Ordinary : global::System.Collections.Generic.{{fakeUse}}, IXmlOnSerializing, IXmlOnSerialized, IXmlOnDeserializing, IXmlOnDeserialized {
                    public static int Created, Serializing, Serialized, Deserializing, Deserialized;
                    public Ordinary(){Created++;}
                    public int Value {get;set;}
                    public Leaf? Leaf {get;set;}
                    public void OnSerializing()=>Serializing++;
                    public void OnSerialized()=>Serialized++;
                    public void OnDeserializing()=>Deserializing++;
                    public void OnDeserialized()=>Deserialized++;
                }
                public class Plain : global::System.Collections.Generic.{{fakeUse}}, IXmlOnSerializing, IXmlOnSerialized, IXmlOnDeserializing, IXmlOnDeserialized {
                    public static int Calls;
                    public int Value {get;set;}
                    public void OnSerializing()=>Calls++;
                    public void OnSerialized()=>Calls++;
                    public void OnDeserializing()=>Calls++;
                    public void OnDeserialized()=>Calls++;
                }
                public class Model { public Ordinary? Item {get;set;} public Plain? Plain {get;set;} public Ordinary[]? Array {get;set;} public List<Ordinary>? List {get;set;} public Dictionary<string,Ordinary>? Map {get;set;} }
                [XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext {}
                public static class Consumer {
                    public static string Run(){
                        var realEnumerable=typeof(int[]).GetInterfaces().Single(t=>t.IsGenericType&&t.GetGenericTypeDefinition().FullName=="System.Collections.Generic.IEnumerable`1");
                        var symbol=Context.Default.GetTypeInfo(typeof(Ordinary));
                        if(symbol is null || Context.Default.GetTypeInfo(typeof(Leaf)) is null)throw new Exception("transitive discovery");
                        var ordinary=typeof(Ordinary);
                        if(realEnumerable.IsAssignableFrom(ordinary))throw new Exception("fake runtime interface");
                        if(Ordinary.Created+Ordinary.Serializing+Ordinary.Serialized+Ordinary.Deserializing+Ordinary.Deserialized!=0)throw new Exception("metadata invoked callbacks");
                        string xml="<Model><Item><Value>7</Value><Leaf><Name>x</Name></Leaf></Item><Plain><Value>4</Value></Plain><Array><Item><Value>8</Value></Item></Array><List><Item><Value>9</Value></Item></List><Map><Entry key=\"k\"><Value><Value>10</Value></Value></Entry></Map></Model>";
                        if(symbol.Type!=typeof(Ordinary)||symbol.Properties.Count!=2||symbol.CreateObject is null||symbol.OnSerializing is null||symbol.OnSerialized is null||symbol.OnDeserializing is null||symbol.OnDeserialized is null||symbol.UnmappedMemberHandling!=XmlUnmappedMemberHandling.Disallow)throw new Exception("metadata identity/slots");
                        var options=new XmlSerializerOptions{TypeInfoResolver=Context.Default,IgnoreNullValues=true};
                        var value=S.Deserialize<Model>(xml,options)!;
                        if(value.Item?.Value!=7||value.Item.Leaf?.Name!="x"||value.Array?[0].Value!=8||value.List?[0].Value!=9||value.Map?["k"].Value!=10||value.Plain?.Value!=4)throw new Exception("deserialize");
                        if(Ordinary.Deserializing!=4||Ordinary.Deserialized!=4||Plain.Calls!=2)throw new Exception("deserialize callbacks");
                        if(S.Serialize(value,options)!=xml||Ordinary.Serializing!=4||Ordinary.Serialized!=4||Plain.Calls!=4)throw new Exception("serialize callbacks/rewrite");
                        Ordinary.Serializing=Ordinary.Serialized=Ordinary.Deserializing=Ordinary.Deserialized=0; Plain.Calls=0;
                        var reflected=new XmlSerializerOptions{TypeInfoResolver=ReflectionXmlTypeInfoResolver.Instance,IgnoreNullValues=true};
                        if(S.Serialize(S.Deserialize<Model>(xml,reflected)!,reflected)!=xml||Plain.Calls!=4||Ordinary.Serializing!=4||Ordinary.Serialized!=4||Ordinary.Deserializing!=4||Ordinary.Deserialized!=4)throw new Exception("reflection sibling");
                        bool rejected=false;try{S.Deserialize<Model>("<Model><Item><Unknown /></Item></Model>",options);}catch(global::System.Text.Xml.XmlProcessingException ex) when(ex.Message.Contains("Unmapped XML member",StringComparison.Ordinal)){rejected=true;}
                        if(!rejected)throw new Exception("unmapped disallow");
                        return "nonenumerable-interface-identity";
                    }
                }
                """;
            var (output, run) = GenerateSources(source);
            Assert.Empty(run.Diagnostics);
            var result = Assert.Single(run.Results); Assert.Null(result.Exception);
            string generated = Assert.Single(result.GeneratedSources).SourceText.ToString();
            var fake = output.GetTypeByMetadataName("System.Collections.Generic." + metadataName)!;
            Assert.Equal(SpecialType.None, fake.SpecialType);
            Assert.Equal("System.Collections.Generic." + metadataName[..metadataName.IndexOf('`')] + (string.Equals(fakeType, "<T>", StringComparison.Ordinal) ? "<T>" : "<TKey, TValue>"), fake.ToDisplayString());
            var ordinarySymbol = output.GetTypeByMetadataName("Ordinary")!;
            Assert.Contains(ordinarySymbol.AllInterfaces, i => SymbolEqualityComparer.Default.Equals(i.OriginalDefinition, fake));
            Assert.DoesNotContain(ordinarySymbol.AllInterfaces, i => SymbolEqualityComparer.Default.Equals(i.OriginalDefinition, output.GetSpecialType(SpecialType.System_Collections_Generic_IEnumerable_T)));
            Assert.DoesNotContain(ordinarySymbol.AllInterfaces, i => i.SpecialType == SpecialType.System_Collections_IEnumerable);
            Assert.Contains("global::Ordinary", generated); Assert.Contains("global::Leaf", generated);
            Assert.DoesNotContain("typeof(global::System.Collections.Generic." + fakeUse.Replace(",", ", ") + ")", generated);
            var warnings = output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning).ToArray();
            Assert.Equal(2, warnings.Length); Assert.All(warnings, d => Assert.Equal("CS0436", d.Id));
            Assert.Equal("nonenumerable-interface-identity", EmitHintConsumer(output, "CS0436", expectedWarningCount: 2));

            string unique = metadataName.Replace('`', '_');
            string metadataModel = "using System.Collections.Generic; using System.Text.Xml.Serialization; namespace System.Collections.Generic { public interface " + metadataName[..metadataName.IndexOf('`')] + fakeType + " {} } public class Leaf { public int Value {get;set;} } [System.Text.Xml.Serialization.XmlUnmappedMemberHandling(global::System.Text.Xml.XmlUnmappedMemberHandling.Disallow)] public class Ordinary : " + fakeUse + ", System.Text.Xml.Serialization.IXmlOnSerialized { public Leaf? Child {get;set;} public void OnSerialized(){} } public class Parent { public Ordinary? Item {get;set;} }";
            var library = CSharpCompilation.Create("FakeInterfaceMetadata_" + unique, [CSharpSyntaxTree.ParseText(metadataModel)], References,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
            using var pe = new MemoryStream(); var emitted = library.Emit(pe);
            Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics)); Assert.NotEqual(0, pe.Length);
            Assert.Equal("CS0436", Assert.Single(emitted.Diagnostics, d => d.Severity == DiagnosticSeverity.Warning).Id);
            var reference = MetadataReference.CreateFromImage(pe.ToArray());
            string consumerSource = "using System.Text.Xml.Serialization; [XmlSerializable(typeof(Parent))] public partial class ConsumerContext : XmlSerializerContext {}";
            var input = CSharpCompilation.Create("FakeInterfaceConsumer_" + unique, [CSharpSyntaxTree.ParseText(consumerSource)], References.Append(reference),
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
            var metadataAssembly = (IAssemblySymbol)input.GetAssemblyOrModuleSymbol(reference)!;
            var metadataFake = metadataAssembly.GetTypeByMetadataName("System.Collections.Generic." + metadataName)!;
            Assert.Equal(SpecialType.None, metadataFake.SpecialType);
            Assert.Equal(fake.ToDisplayString(), metadataFake.ToDisplayString());
            var metadataOrdinary = metadataAssembly.GetTypeByMetadataName("Ordinary")!;
            Assert.Contains(metadataOrdinary.AllInterfaces, i => SymbolEqualityComparer.Default.Equals(i.OriginalDefinition, metadataFake));
            Assert.DoesNotContain(metadataOrdinary.AllInterfaces, i => SymbolEqualityComparer.Default.Equals(i.OriginalDefinition, input.GetSpecialType(SpecialType.System_Collections_Generic_IEnumerable_T)));
            Assert.DoesNotContain(metadataOrdinary.AllInterfaces, i => i.SpecialType == SpecialType.System_Collections_IEnumerable);
            Assert.Equal("System.Collections.Generic." + metadataName[..metadataName.IndexOf('`')] + (string.Equals(fakeType, "<T>", StringComparison.Ordinal) ? "<T>" : "<TKey, TValue>"), metadataFake.ToDisplayString());
            GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
            driver = driver.RunGeneratorsAndUpdateCompilation(input, out var metadataOutput, out _);
            var metadataRun = driver.GetRunResult(); Assert.Empty(metadataRun.Diagnostics);
            Assert.Null(Assert.Single(metadataRun.Results).Exception);
            string metadataGenerated = Assert.Single(Assert.Single(metadataRun.Results).GeneratedSources).SourceText.ToString();
            Assert.Contains("global::Parent", metadataGenerated); Assert.Contains("global::Ordinary", metadataGenerated); Assert.Contains("global::Leaf", metadataGenerated);
            Assert.DoesNotContain("typeof(global::System.Collections.Generic." + fakeUse.Replace(",", ", ") + ")", metadataGenerated);
            Assert.Empty(metadataOutput.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning));
            using var metadataConsumerPe = new MemoryStream(); Assert.True(metadataOutput.Emit(metadataConsumerPe).Success);
            Assert.NotEqual(0, metadataConsumerPe.Length);
        }

        const string fakeDictionary = "namespace System.Collections.Generic { public interface IDictionary<TKey,TValue> {} } public class Real : IDictionary<string,int>, global::System.Collections.Generic.IEnumerable<int> { global::System.Collections.Generic.IEnumerator<int> global::System.Collections.Generic.IEnumerable<int>.GetEnumerator() => throw new global::System.NotSupportedException(); global::System.Collections.IEnumerator global::System.Collections.IEnumerable.GetEnumerator() => throw new global::System.NotSupportedException(); } public class Model { public Real? Item {get;set;} }";
        var (dictionaryOutput, dictionaryRun) = Generate(fakeDictionary);
        var dictionaryDiagnostic = Assert.Single(dictionaryRun.Diagnostics);
        Assert.Equal("STXG002", dictionaryDiagnostic.Id); Assert.Equal(DiagnosticSeverity.Error, dictionaryDiagnostic.Severity);
        Assert.Equal("System.Text.Xml", dictionaryDiagnostic.Descriptor.Category);
        Assert.Equal(dictionaryOutput.GetTypeByMetadataName("Model")!.Locations.Single(), dictionaryDiagnostic.Location);
        Assert.Null(Assert.Single(dictionaryRun.Results).Exception);
        Assert.Equal("Type 'Model' is unsupported: property 'Item': unsupported collection type 'Real?'", dictionaryDiagnostic.GetMessage(CultureInfo.InvariantCulture));
        Assert.Equal("CS0436", Assert.Single(dictionaryOutput.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Warning).Id);
        Assert.Equal("CS0534", Assert.Single(dictionaryOutput.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error).Id);
        Assert.Empty(Assert.Single(dictionaryRun.Results).GeneratedSources);
        using var dictionaryPe = new MemoryStream(); Assert.False(dictionaryOutput.Emit(dictionaryPe).Success); Assert.Equal(0, dictionaryPe.Length);

    }

    [Fact]
    public void Generic_enumerable_obstruction_requires_runtime_interface_identity()
    {
        const string source = """
            #nullable enable
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using System.Text.Xml;
            using System.Text.Xml.Serialization;
            using System.Text.Xml.Serialization.Metadata;
            using S = System.Text.Xml.XmlSerializer;
            namespace System.Collections.Generic { public interface IEnumerable<T> {} }
            public class Leaf { public string Name {get;set;} = ""; }
            [global::System.Text.Xml.Serialization.XmlUnmappedMemberHandling(global::System.Text.Xml.XmlUnmappedMemberHandling.Disallow)]
            public class Ordinary : global::System.Collections.Generic.IEnumerable<int>, IXmlOnSerializing, IXmlOnSerialized, IXmlOnDeserializing, IXmlOnDeserialized {
                public static int Created, Serializing, Serialized, Deserializing, Deserialized;
                public Ordinary(){Created++;}
                public int Value {get;set;}
                public Leaf? Leaf {get;set;}
                public void OnSerializing()=>Serializing++;
                public void OnSerialized()=>Serialized++;
                public void OnDeserializing()=>Deserializing++;
                public void OnDeserialized()=>Deserialized++;
            }
            public class Plain : global::System.Collections.Generic.IEnumerable<int>, IXmlOnSerializing, IXmlOnSerialized, IXmlOnDeserializing, IXmlOnDeserialized {
                public static int Calls;
                public int Value {get;set;}
                public void OnSerializing()=>Calls++;
                public void OnSerialized()=>Calls++;
                public void OnDeserializing()=>Calls++;
                public void OnDeserialized()=>Calls++;
            }
            public class Model { public Ordinary? Item {get;set;} public Plain? Plain {get;set;} public Ordinary[]? Array {get;set;} public List<Ordinary>? List {get;set;} public Dictionary<string,Ordinary>? Map {get;set;} }
            [XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext {}
            public static class Consumer {
                public static string Run(){
                    var realEnumerable=typeof(global::System.Collections.Generic.IList<int>).GetInterfaces().Single(t=>t.IsGenericType&&t.GetGenericTypeDefinition().FullName=="System.Collections.Generic.IEnumerable`1");
                    var symbol=Context.Default.GetTypeInfo(typeof(Ordinary));
                    if(symbol is null || Context.Default.GetTypeInfo(typeof(Leaf)) is null)throw new Exception("transitive discovery");
                    var ordinary=typeof(Ordinary);
                    if(realEnumerable.IsAssignableFrom(ordinary))throw new Exception("fake runtime interface");
                    if(Ordinary.Created+Ordinary.Serializing+Ordinary.Serialized+Ordinary.Deserializing+Ordinary.Deserialized!=0)throw new Exception("metadata invoked callbacks");
                    string xml="<Model><Item><Value>7</Value><Leaf><Name>x</Name></Leaf></Item><Plain><Value>4</Value></Plain><Array><Item><Value>8</Value></Item></Array><List><Item><Value>9</Value></Item></List><Map><Entry key=\"k\"><Value><Value>10</Value></Value></Entry></Map></Model>";
                    if(symbol.Type!=typeof(Ordinary)||symbol.Properties.Count!=2||symbol.CreateObject is null||symbol.OnSerializing is null||symbol.OnSerialized is null||symbol.OnDeserializing is null||symbol.OnDeserialized is null||symbol.UnmappedMemberHandling!=XmlUnmappedMemberHandling.Disallow)throw new Exception("metadata identity/slots");
                    var options=new XmlSerializerOptions{TypeInfoResolver=Context.Default,IgnoreNullValues=true};
                    var value=S.Deserialize<Model>(xml,options)!;
                    if(value.Item?.Value!=7||value.Item.Leaf?.Name!="x"||value.Array?[0].Value!=8||value.List?[0].Value!=9||value.Map?["k"].Value!=10||value.Plain?.Value!=4)throw new Exception("deserialize");
                    if(Ordinary.Deserializing!=4||Ordinary.Deserialized!=4||Plain.Calls!=2)throw new Exception("deserialize callbacks");
                    if(S.Serialize(value,options)!=xml||Ordinary.Serializing!=4||Ordinary.Serialized!=4||Plain.Calls!=4)throw new Exception("serialize callbacks/rewrite");
                    Ordinary.Serializing=Ordinary.Serialized=Ordinary.Deserializing=Ordinary.Deserialized=0; Plain.Calls=0;
                    var reflected=new XmlSerializerOptions{TypeInfoResolver=ReflectionXmlTypeInfoResolver.Instance,IgnoreNullValues=true};
                    if(S.Serialize(S.Deserialize<Model>(xml,reflected)!,reflected)!=xml||Plain.Calls!=4||Ordinary.Serializing!=4||Ordinary.Serialized!=4||Ordinary.Deserializing!=4||Ordinary.Deserialized!=4)throw new Exception("reflection sibling");
                    bool rejected=false;try{S.Deserialize<Model>("<Model><Item><Unknown /></Item></Model>",options);}catch(global::System.Text.Xml.XmlProcessingException ex) when(ex.Message.Contains("Unmapped XML member",StringComparison.Ordinal)){rejected=true;}
                    if(!rejected)throw new Exception("unmapped disallow");
                    return "generic-enumerable-identity";
                }
            }
            """;
        var (output, run) = GenerateSources(source);
        Assert.Empty(run.Diagnostics);
        var result = Assert.Single(run.Results); Assert.Null(result.Exception);
        string generated = Assert.Single(result.GeneratedSources).SourceText.ToString();
        var fake = output.GetTypeByMetadataName("System.Collections.Generic.IEnumerable`1")!;
        Assert.Equal(SpecialType.None, fake.SpecialType);
        var coreEnumerable = output.GetSpecialType(SpecialType.System_Collections_Generic_IEnumerable_T);
        Assert.DoesNotContain(output.GetTypeByMetadataName("Ordinary")!.AllInterfaces, i => SymbolEqualityComparer.Default.Equals(i.OriginalDefinition, coreEnumerable));
        Assert.Contains("global::Ordinary", generated); Assert.Contains("global::Leaf", generated);
        Assert.DoesNotContain("typeof(global::System.Collections.Generic.IEnumerable<int>)", generated);
        var warnings = output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning).ToArray();
        Assert.Equal(2, warnings.Length); Assert.All(warnings, d => Assert.Equal("CS0436", d.Id));
        Assert.Equal("generic-enumerable-identity", EmitHintConsumer(output, "CS0436", expectedWarningCount: 2));

        const string metadataModel = "using System.Collections.Generic; using System.Text.Xml.Serialization; namespace System.Collections.Generic { public interface IEnumerable<T> {} } public class Leaf { public int Value {get;set;} } [System.Text.Xml.Serialization.XmlUnmappedMemberHandling(global::System.Text.Xml.XmlUnmappedMemberHandling.Disallow)] public class Ordinary : IEnumerable<int>, System.Text.Xml.Serialization.IXmlOnSerialized { public Leaf? Child {get;set;} public void OnSerialized(){} } public class Parent { public Ordinary? Item {get;set;} }";
        var library = CSharpCompilation.Create("FakeGenericEnumerableMetadata", [CSharpSyntaxTree.ParseText(metadataModel)], References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        using var pe = new MemoryStream(); var emitted = library.Emit(pe);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics));
        Assert.Equal("CS0436", Assert.Single(emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Warning)).Id);
        var reference = MetadataReference.CreateFromImage(pe.ToArray());
        var consumerSource = "using System.Text.Xml.Serialization; [XmlSerializable(typeof(Parent))] public partial class ConsumerContext : XmlSerializerContext {}";
        var input = CSharpCompilation.Create("MetadataGenericEnumerableConsumer", [CSharpSyntaxTree.ParseText(consumerSource)], References.Append(reference),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var metadataAssembly = (IAssemblySymbol)input.GetAssemblyOrModuleSymbol(reference)!;
        var metadataFake = metadataAssembly.GetTypeByMetadataName("System.Collections.Generic.IEnumerable`1")!;
        Assert.Equal(SpecialType.None, metadataFake.SpecialType);
        Assert.Equal("System.Collections.Generic.IEnumerable<T>", metadataFake.ToDisplayString());
        Assert.DoesNotContain(metadataAssembly.GetTypeByMetadataName("Ordinary")!.AllInterfaces, i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T);
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
        driver = driver.RunGeneratorsAndUpdateCompilation(input, out var metadataOutput, out _);
        var metadataRun = driver.GetRunResult(); Assert.Empty(metadataRun.Diagnostics);
        Assert.Null(Assert.Single(metadataRun.Results).Exception);
        string metadataGenerated = Assert.Single(Assert.Single(metadataRun.Results).GeneratedSources).SourceText.ToString();
        Assert.Contains("global::Parent", metadataGenerated); Assert.Contains("global::Ordinary", metadataGenerated); Assert.Contains("global::Leaf", metadataGenerated);
        Assert.DoesNotContain("global::System.Collections.Generic.IEnumerable<int>", metadataGenerated);
        Assert.Empty(metadataOutput.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning));
        using var metadataConsumerPe = new MemoryStream(); Assert.True(metadataOutput.Emit(metadataConsumerPe).Success);
        Assert.NotEqual(0, metadataConsumerPe.Length);

        foreach (string body in new[] {
            "public class Real : System.Collections.Generic.IEnumerable<int> { public System.Collections.Generic.IEnumerator<int> GetEnumerator()=>throw new System.NotImplementedException(); System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator()=>GetEnumerator(); }",
            "public class Base : System.Collections.Generic.IEnumerable<int> { public System.Collections.Generic.IEnumerator<int> GetEnumerator()=>throw new System.NotImplementedException(); System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator()=>GetEnumerator(); } public class Real : Base {}"
        }) {
            var (rejected, rejectedRun) = Generate(body + " public class Model { public Real? Item {get;set;} }");
            var diagnostic = Assert.Single(rejectedRun.Diagnostics);
            Assert.Equal("STXG002", diagnostic.Id); Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
            Assert.Equal("System.Text.Xml", diagnostic.Descriptor.Category);
            Assert.Equal("Type 'Model' is unsupported: property 'Item': unsupported collection type 'Real?'", diagnostic.GetMessage(CultureInfo.InvariantCulture));
            Assert.Equal(rejected.GetTypeByMetadataName("Model")!.Locations.Single(), diagnostic.Location);
            Assert.Null(Assert.Single(rejectedRun.Results).Exception); Assert.Empty(Assert.Single(rejectedRun.Results).GeneratedSources);
            Assert.Empty(rejected.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning));
            Assert.Equal("CS0534", Assert.Single(rejected.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).Id);
            using var rejectedPe = new MemoryStream(); Assert.False(rejected.Emit(rejectedPe).Success); Assert.Equal(0, rejectedPe.Length);
        }
        const string realCallback = "public class Real : System.Collections.Generic.IEnumerable<int>, IXmlOnSerialized { public System.Collections.Generic.IEnumerator<int> GetEnumerator()=>throw new System.NotImplementedException(); System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator()=>GetEnumerator(); public void OnSerialized(){} }";
        var (realOutput, realRun) = Generate(realCallback, "Real");
        Assert.Empty(realRun.Diagnostics); Assert.Null(Assert.Single(realRun.Results).Exception);
        string realGenerated = Assert.Single(Assert.Single(realRun.Results).GeneratedSources).SourceText.ToString();
        Assert.DoesNotContain("IXmlOnSerialized", realGenerated);
        Assert.DoesNotContain(realOutput.GetDiagnostics(), d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning);
        using var realPe = new MemoryStream(); Assert.True(realOutput.Emit(realPe).Success); Assert.NotEqual(0, realPe.Length);
        var (policyOutput, policyRun) = Generate("[XmlUnmappedMemberHandling(global::System.Text.Xml.XmlUnmappedMemberHandling.Disallow)]" + realCallback, "Real");
        var policyDiagnostic = Assert.Single(policyRun.Diagnostics);
        Assert.Equal("STXG002", policyDiagnostic.Id); Assert.Equal(DiagnosticSeverity.Error, policyDiagnostic.Severity);
        Assert.Equal("System.Text.Xml", policyDiagnostic.Descriptor.Category);
        Assert.Equal("Type 'Real' is unsupported: XmlUnmappedMemberHandling requires Skip (0) or Disallow (1) on a supported non-enumerable ordinary class.", policyDiagnostic.GetMessage(CultureInfo.InvariantCulture));
        Assert.Null(Assert.Single(policyRun.Results).Exception); Assert.Empty(Assert.Single(policyRun.Results).GeneratedSources);
        Assert.Empty(policyOutput.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning));
        Assert.Equal("CS0534", Assert.Single(policyOutput.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).Id);
        using var policyPe = new MemoryStream(); Assert.False(policyOutput.Emit(policyPe).Success); Assert.Equal(0, policyPe.Length);
    }

    [Fact]
    public void Nongeneric_enumerable_classification_requires_runtime_interface_identity()
    {
        const string source = """
            #nullable enable
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using System.Text.Xml;
            using System.Text.Xml.Serialization;
            using System.Text.Xml.Serialization.Metadata;
            using S = System.Text.Xml.XmlSerializer;
            namespace System.Collections { public interface IEnumerable {} }
            public class Leaf { public string Name {get;set;} = ""; }
            [global::System.Text.Xml.Serialization.XmlUnmappedMemberHandling(global::System.Text.Xml.XmlUnmappedMemberHandling.Disallow)]
            public class Ordinary : global::System.Collections.IEnumerable, IXmlOnSerializing, IXmlOnSerialized, IXmlOnDeserializing, IXmlOnDeserialized {
                public static int Created, Serializing, Serialized, Deserializing, Deserialized;
                public Ordinary(){Created++;}
                public int Value {get;set;}
                public Leaf? Leaf {get;set;}
                public void OnSerializing()=>Serializing++;
                public void OnSerialized()=>Serialized++;
                public void OnDeserializing()=>Deserializing++;
                public void OnDeserialized()=>Deserialized++;
            }
            public class Plain : global::System.Collections.IEnumerable, IXmlOnSerializing, IXmlOnSerialized, IXmlOnDeserializing, IXmlOnDeserialized {
                public static int Calls;
                public int Value {get;set;}
                public void OnSerializing()=>Calls++;
                public void OnSerialized()=>Calls++;
                public void OnDeserializing()=>Calls++;
                public void OnDeserialized()=>Calls++;
            }
            public class Model { public Ordinary? Item {get;set;} public Plain? Plain {get;set;} public Ordinary[]? Array {get;set;} public List<Ordinary>? List {get;set;} public Dictionary<string,Ordinary>? Map {get;set;} }
            [XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext {}
            public static class Consumer {
                public static string Run(){
                    var realEnumerable=typeof(global::System.Collections.IList).GetInterfaces().Single(t=>t.FullName=="System.Collections.IEnumerable");
                    var symbol=Context.Default.GetTypeInfo(typeof(Ordinary));
                    if(symbol is null || Context.Default.GetTypeInfo(typeof(Leaf)) is null)throw new Exception("transitive discovery");
                    var ordinary=typeof(Ordinary);
                    if(realEnumerable.IsAssignableFrom(ordinary))throw new Exception("fake runtime interface");
                    if(Ordinary.Created+Ordinary.Serializing+Ordinary.Serialized+Ordinary.Deserializing+Ordinary.Deserialized!=0)throw new Exception("metadata invoked callbacks");
                    string xml="<Model><Item><Value>7</Value><Leaf><Name>x</Name></Leaf></Item><Plain><Value>4</Value></Plain><Array><Item><Value>8</Value></Item></Array><List><Item><Value>9</Value></Item></List><Map><Entry key=\"k\"><Value><Value>10</Value></Value></Entry></Map></Model>";
                    if(symbol.Type!=typeof(Ordinary)||symbol.Properties.Count!=2||symbol.CreateObject is null||symbol.OnSerializing is null||symbol.OnSerialized is null||symbol.OnDeserializing is null||symbol.OnDeserialized is null||symbol.UnmappedMemberHandling!=XmlUnmappedMemberHandling.Disallow)throw new Exception("metadata identity/slots");
                    var options=new XmlSerializerOptions{TypeInfoResolver=Context.Default,IgnoreNullValues=true};
                    var value=S.Deserialize<Model>(xml,options)!;
                    if(value.Item?.Value!=7||value.Item.Leaf?.Name!="x"||value.Array?[0].Value!=8||value.List?[0].Value!=9||value.Map?["k"].Value!=10||value.Plain?.Value!=4)throw new Exception("deserialize");
                    if(Ordinary.Deserializing!=4||Ordinary.Deserialized!=4||Plain.Calls!=2)throw new Exception("deserialize callbacks");
                    if(S.Serialize(value,options)!=xml||Ordinary.Serializing!=4||Ordinary.Serialized!=4||Plain.Calls!=4)throw new Exception("serialize callbacks/rewrite");
                    Ordinary.Serializing=Ordinary.Serialized=Ordinary.Deserializing=Ordinary.Deserialized=0; Plain.Calls=0;
                    var reflected=new XmlSerializerOptions{TypeInfoResolver=ReflectionXmlTypeInfoResolver.Instance,IgnoreNullValues=true};
                    if(S.Serialize(S.Deserialize<Model>(xml,reflected)!,reflected)!=xml||Plain.Calls!=4||Ordinary.Serializing!=4||Ordinary.Serialized!=4||Ordinary.Deserializing!=4||Ordinary.Deserialized!=4)throw new Exception("reflection sibling");
                    bool rejected=false;try{S.Deserialize<Model>("<Model><Item><Unknown /></Item></Model>",options);}catch(global::System.Text.Xml.XmlProcessingException ex) when(ex.Message.Contains("Unmapped XML member",StringComparison.Ordinal)){rejected=true;}
                    if(!rejected)throw new Exception("unmapped disallow");
                    return "nongeneric-identity";
                }
            }
            """;
        var (output, run) = GenerateSources(source);
        Assert.Empty(run.Diagnostics);
        var result = Assert.Single(run.Results); Assert.Null(result.Exception);
        string generated = Assert.Single(result.GeneratedSources).SourceText.ToString();
        var fake = output.GetTypeByMetadataName("System.Collections.IEnumerable")!;
        Assert.Equal(SpecialType.None, fake.SpecialType);
        var coreEnumerable = output.GetSpecialType(SpecialType.System_Collections_IEnumerable);
        Assert.DoesNotContain(output.GetTypeByMetadataName("Ordinary")!.AllInterfaces, i => SymbolEqualityComparer.Default.Equals(i, coreEnumerable));
        Assert.Contains("global::Ordinary", generated); Assert.Contains("global::Leaf", generated);
        Assert.DoesNotContain("typeof(global::System.Collections.IEnumerable)", generated);
        var warnings = output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning).ToArray();
        Assert.Equal(2, warnings.Length); Assert.All(warnings, d => Assert.Equal("CS0436", d.Id));
        Assert.Equal("nongeneric-identity", EmitHintConsumer(output, "CS0436", expectedWarningCount: 2));

        const string metadataModel = "using System.Collections; using System.Text.Xml.Serialization; namespace System.Collections { public interface IEnumerable {} } public class Leaf { public int Value {get;set;} } [System.Text.Xml.Serialization.XmlUnmappedMemberHandling(global::System.Text.Xml.XmlUnmappedMemberHandling.Disallow)] public class Ordinary : IEnumerable, System.Text.Xml.Serialization.IXmlOnSerialized { public Leaf? Child {get;set;} public void OnSerialized(){} } public class Parent { public Ordinary? Item {get;set;} }";
        var library = CSharpCompilation.Create("FakeEnumerableMetadata", [CSharpSyntaxTree.ParseText(metadataModel)], References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        using var pe = new MemoryStream(); var emitted = library.Emit(pe);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics));
        Assert.Equal("CS0436", Assert.Single(emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Warning)).Id);
        var reference = MetadataReference.CreateFromImage(pe.ToArray());
        var consumerSource = "using System.Text.Xml.Serialization; [XmlSerializable(typeof(Parent))] public partial class ConsumerContext : XmlSerializerContext {}";
        var input = CSharpCompilation.Create("MetadataEnumerableConsumer", [CSharpSyntaxTree.ParseText(consumerSource)], References.Append(reference),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var metadataAssembly = (IAssemblySymbol)input.GetAssemblyOrModuleSymbol(reference)!;
        var metadataFake = metadataAssembly.GetTypeByMetadataName("System.Collections.IEnumerable")!;
        Assert.Equal(SpecialType.None, metadataFake.SpecialType);
        Assert.Equal("System.Collections.IEnumerable", metadataFake.ToDisplayString());
        Assert.DoesNotContain(metadataAssembly.GetTypeByMetadataName("Ordinary")!.AllInterfaces, i => i.SpecialType == SpecialType.System_Collections_IEnumerable);
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
        driver = driver.RunGeneratorsAndUpdateCompilation(input, out var metadataOutput, out _);
        var metadataRun = driver.GetRunResult(); Assert.Empty(metadataRun.Diagnostics);
        Assert.Null(Assert.Single(metadataRun.Results).Exception);
        string metadataGenerated = Assert.Single(Assert.Single(metadataRun.Results).GeneratedSources).SourceText.ToString();
        Assert.Contains("global::Parent", metadataGenerated); Assert.Contains("global::Ordinary", metadataGenerated); Assert.Contains("global::Leaf", metadataGenerated);
        Assert.DoesNotContain("global::System.Collections.IEnumerable", metadataGenerated);
        Assert.Empty(metadataOutput.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning));
        using var metadataConsumerPe = new MemoryStream(); Assert.True(metadataOutput.Emit(metadataConsumerPe).Success);
        Assert.NotEqual(0, metadataConsumerPe.Length);

        foreach (string body in new[] {
            "public class Real : System.Collections.IEnumerable { public System.Collections.IEnumerator GetEnumerator()=>throw new System.NotImplementedException(); }",
            "public class Base : System.Collections.IEnumerable { public System.Collections.IEnumerator GetEnumerator()=>throw new System.NotImplementedException(); } public class Real : Base {}"
        }) {
            var (rejected, rejectedRun) = Generate(body + " public class Model { public Real? Item {get;set;} }");
            var diagnostic = Assert.Single(rejectedRun.Diagnostics);
            Assert.Equal("STXG002", diagnostic.Id); Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
            Assert.Equal("System.Text.Xml", diagnostic.Descriptor.Category);
            Assert.Equal("Type 'Model' is unsupported: property 'Item': unsupported collection type 'Real?'", diagnostic.GetMessage(CultureInfo.InvariantCulture));
            Assert.Equal(rejected.GetTypeByMetadataName("Model")!.Locations.Single(), diagnostic.Location);
            Assert.Null(Assert.Single(rejectedRun.Results).Exception); Assert.Empty(Assert.Single(rejectedRun.Results).GeneratedSources);
            Assert.Empty(rejected.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning));
            Assert.Equal("CS0534", Assert.Single(rejected.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).Id);
            using var rejectedPe = new MemoryStream(); Assert.False(rejected.Emit(rejectedPe).Success); Assert.Equal(0, rejectedPe.Length);
        }
        const string realCallback = "public class Real : System.Collections.IEnumerable, IXmlOnSerialized { public System.Collections.IEnumerator GetEnumerator()=>throw new System.NotImplementedException(); public void OnSerialized(){} }";
        var (realOutput, realRun) = Generate(realCallback, "Real");
        Assert.Empty(realRun.Diagnostics); Assert.Null(Assert.Single(realRun.Results).Exception);
        string realGenerated = Assert.Single(Assert.Single(realRun.Results).GeneratedSources).SourceText.ToString();
        Assert.DoesNotContain("IXmlOnSerialized", realGenerated);
        Assert.DoesNotContain(realOutput.GetDiagnostics(), d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning);
        using var realPe = new MemoryStream(); Assert.True(realOutput.Emit(realPe).Success); Assert.NotEqual(0, realPe.Length);
        var (policyOutput, policyRun) = Generate("[XmlUnmappedMemberHandling(global::System.Text.Xml.XmlUnmappedMemberHandling.Disallow)]" + realCallback, "Real");
        var policyDiagnostic = Assert.Single(policyRun.Diagnostics);
        Assert.Equal("STXG002", policyDiagnostic.Id); Assert.Equal(DiagnosticSeverity.Error, policyDiagnostic.Severity);
        Assert.Equal("System.Text.Xml", policyDiagnostic.Descriptor.Category);
        Assert.Equal("Type 'Real' is unsupported: XmlUnmappedMemberHandling requires Skip (0) or Disallow (1) on a supported non-enumerable ordinary class.", policyDiagnostic.GetMessage(CultureInfo.InvariantCulture));
        Assert.Null(Assert.Single(policyRun.Results).Exception); Assert.Empty(Assert.Single(policyRun.Results).GeneratedSources);
        Assert.Empty(policyOutput.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning));
        Assert.Equal("CS0534", Assert.Single(policyOutput.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).Id);
        using var policyPe = new MemoryStream(); Assert.False(policyOutput.Emit(policyPe).Success); Assert.Equal(0, policyPe.Length);
    }

    [Fact]
    public void Named_scalar_classification_requires_runtime_symbol_identity()
    {
        string[] names = ["DateTime", "DateTimeOffset", "TimeSpan", "Guid", "Uri", "DateOnly", "TimeOnly"];
        string declarations = string.Join("\n", names.Select(n =>
            $"namespace System {{ [global::System.Text.Xml.Serialization.XmlUnmappedMemberHandling(global::System.Text.Xml.XmlUnmappedMemberHandling.Disallow)] public class {n} : global::System.Text.Xml.Serialization.IXmlOnSerialized {{ public static int Calls; public {n}(){{Calls++;}} public int Number {{get;set;}} public Leaf? Leaf {{get;set;}} public void OnSerialized(){{}} }} }}")) +
            "\npublic class Leaf { public string Name {get;set;} = \"\"; }";
        const string fakeTemplate = """
            #nullable enable
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using System.Text.Xml;
            using System.Text.Xml.Serialization;
            using System.Text.Xml.Serialization.Metadata;
            using S = System.Text.Xml.XmlSerializer;
            DECLARATIONS
            [XmlRoot("wire")]
            public class Model {
            PROPERTIES
                public global::System.Uri[]? Array {get;set;}
                public List<global::System.Guid>? List {get;set;}
                public IDictionary<string,global::System.TimeSpan>? Map {get;set;}
            }
            [XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext {}
            public static class Consumer {
                public static string Run(){
                    var c=Context.Default;
                    Type[] types=[TYPES];
                    foreach(var type in types){
                        var item=c.GetTypeInfo(type);
                        if(item is null)throw new Exception("Transitive named-scalar contract is missing.");
                        if(item.Type!=type||item.Properties.Count!=2||item.CreateObject is null||item.OnSerialized is null||item.OnSerializing is not null||item.OnDeserializing is not null||item.OnDeserialized is not null||item.UnmappedMemberHandling!=XmlUnmappedMemberHandling.Disallow)throw new Exception("fake metadata");
                    }
                    if(c.Model.Properties.Count!=10||c.GetTypeInfo(typeof(Leaf))?.Properties.Count!=1||CALLS!=0)throw new Exception("dormancy/root");
                    const string wire="WIRE";
                    int round=0;
                    foreach(var resolver in new IXmlTypeInfoResolver[]{c,ReflectionXmlTypeInfoResolver.Instance}){
                        var options=new XmlSerializerOptions{TypeInfoResolver=resolver,IgnoreNullValues=true};
                        var a=S.Deserialize<Model>(wire,options)!;
                        if(CALLS!=10*++round||a.Array?.Length!=1||a.Array[0].Number!=8||a.List?.Count!=1||a.List[0].Number!=9||a.Map?["k"].Number!=10||S.Serialize(a,options)!=wire)throw new Exception("read-first/collections/wire");
                        for(int i=0;i<types.Length;i++){
                            var item=c.Model.Properties[i].Get(a)!;
                            var info=c.GetTypeInfo(types[i])!;
                            var reflected=ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(types[i])!;
                            var number=info.Properties.Single(p=>p.Name=="Number");
                            var other=reflected.Properties.Single(p=>p.Name=="Number");
                            if(item.GetType()!=types[i]||(int)number.Get(item)! !=7||((Leaf)info.Properties.Single(p=>p.Name=="Leaf").Get(item)!).Name!="x")throw new Exception("graph identity");
                            number.Set!(item,11);if((int)other.Get(item)! !=11)throw new Exception("setter");
                            other.Set!(item,7);if((int)number.Get(item)! !=7)throw new Exception("getter");
                        }
                        var reflectedModel=ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(Model))!;
                        if(S.Serialize(a,options,c.Model)!=wire||S.Serialize(a,options,reflectedModel)!=wire||S.Serialize(c.Model.CreateObject!(),options,c.Model)!="<wire />")throw new Exception("rewrite/null parity");
                    }
                    foreach(var type in types)if(c.GetTypeInfo(type)!.CreateObject!().GetType()!=type)throw new Exception("factory identity");
                    if(CALLS!=27)throw new Exception("factory count");
                    return "named-scalars";
                }
            }
            """;
        string wire = "<wire>" + string.Concat(names.Select(n => $"<{n}><Number>7</Number><Leaf><Name>x</Name></Leaf></{n}>")) +
            "<Array><Item><Number>8</Number></Item></Array><List><Item><Number>9</Number></Item></List><Map><Entry key=\"k\"><Value><Number>10</Number></Value></Entry></Map></wire>";
        string source = fakeTemplate.Replace("DECLARATIONS", declarations)
            .Replace("PROPERTIES", string.Join("\n", names.Select(n => $"    public global::System.{n}? {n} {{get;set;}}")))
            .Replace("TYPES", string.Join(",", names.Select(n => $"typeof(global::System.{n})")))
            .Replace("CALLS", "(" + string.Join("+", names.Select(n => $"global::System.{n}.Calls")) + ")")
            .Replace("\"WIRE\"", SymbolDisplay.FormatLiteral(wire, true));
        var (output, run) = GenerateSources(source);
        Assert.Empty(run.Diagnostics);
        Assert.Null(Assert.Single(run.Results).Exception);
        string generated = Assert.Single(Assert.Single(run.Results).GeneratedSources).SourceText.ToString();
        var core = output.GetTypeByMetadataName("Context")!.BaseType!.ContainingAssembly;
        foreach (string name in names)
        {
            var fake = output.GetTypeByMetadataName("System." + name)!;
            Assert.Equal(SpecialType.None, fake.SpecialType);
            Assert.Equal(TypeKind.Class, fake.TypeKind);
            Assert.True(SymbolEqualityComparer.Default.Equals(output.Assembly, fake.ContainingAssembly));
            Assert.DoesNotContain(core.Modules.SelectMany(m => m.ReferencedAssemblySymbols), a =>
                SymbolEqualityComparer.Default.Equals(fake, a.GetTypeByMetadataName("System." + name) ?? a.ResolveForwardedType("System." + name)));
        }
        string[] roots = CSharpSyntaxTree.ParseText(generated).GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.AttributeSyntax>()
            .Where(a => a.Name.ToString().EndsWith(".DynamicDependency", StringComparison.Ordinal))
            .SelectMany(a => a.ArgumentList!.Arguments.Select(x => x.Expression).OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>())
            .Select(x => x.Type.ToString()).OrderBy(x => x, StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { "global::System.Collections.Generic.Dictionary<string, global::System.TimeSpan>", "global::System.Collections.Generic.List<global::System.Guid>" }, roots);
        var warnings = output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning).ToArray();
        Assert.NotEmpty(warnings);
        Assert.All(warnings, d => Assert.Equal("CS0436", d.Id));
        Assert.Equal("named-scalars", EmitHintConsumer(output, "CS0436", expectedWarningCount: warnings.Length));

        static (Compilation Output, GeneratorDriverRunResult Run) Run(CSharpCompilation input)
        {
            GeneratorDriver driver = CSharpGeneratorDriver.Create(new XmlSerializerGenerator().AsSourceGenerator());
            driver = driver.RunGeneratorsAndUpdateCompilation(input, out var result, out _);
            return (result, driver.GetRunResult());
        }
        static void Reject(Compilation rejected, GeneratorDriverRunResult result, string reason, bool sourceLocation)
        {
            var d = Assert.Single(result.Diagnostics);
            Assert.Equal("STXG002", d.Id); Assert.Equal(DiagnosticSeverity.Error, d.Severity);
            Assert.Equal("System.Text.Xml", d.Descriptor.Category);
            Assert.Equal("Type 'Model' is unsupported: property 'Value' maps a non-scalar type as " + reason, d.GetMessage(CultureInfo.InvariantCulture));
            Assert.Equal(sourceLocation, d.Location.IsInSource);
            if (sourceLocation)
                Assert.Equal("Model", d.Location.SourceTree!.GetText().ToString(d.Location.SourceSpan));
            else
            {
                Assert.Equal(rejected.GetTypeByMetadataName("Model")!.Locations.Single(), d.Location);
                Assert.Equal(LocationKind.MetadataFile, d.Location.Kind);
                Assert.True(d.Location.IsInMetadata);
                Assert.False(d.Location.IsInSource);
                Assert.Null(d.Location.SourceTree);
            }
            var generator = Assert.Single(result.Results);
            Assert.Null(generator.Exception); Assert.Empty(generator.GeneratedSources);
            var error = Assert.Single(rejected.GetDiagnostics().Where(x => x.Severity == DiagnosticSeverity.Error));
            Assert.Equal("CS0534", error.Id);
            Assert.Equal("'Context' does not implement inherited abstract member 'XmlSerializerContext.GetTypeInfo(Type)'", error.GetMessage(CultureInfo.InvariantCulture));
            using var pe = new MemoryStream();
            Assert.False(rejected.Emit(pe).Success); Assert.Equal(0, pe.Length);
        }
        MetadataReference? unrelated = null;
        foreach (string name in names)
            foreach (string kind in new[] { "Attribute", "Text" })
            {
                string mapping = string.Equals(kind, "Attribute", StringComparison.Ordinal) ? "[XmlAttribute(\"Value\")]" : "[XmlText]";
                string model = "#nullable enable\nusing System.Text.Xml.Serialization;\n" + declarations +
                    $"\npublic class Model {{ {mapping} public global::System.{name}? Value {{get;set;}} }}";
                const string context = "using System.Text.Xml.Serialization; [XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext {}";
                var (sourceRejected, sourceRun) = GenerateSources(model, context);
                Reject(sourceRejected, sourceRun, kind, true);
                Assert.Equal("CS0436", Assert.Single(sourceRejected.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning)).Id);

                // Metadata lookalikes are inspected by Roslyn only: their PE is never runtime-loaded or executed.
                var library = CSharpCompilation.Create("NamedScalarLookalikes" + name + kind, [CSharpSyntaxTree.ParseText(model)], References,
                    new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
                using var metadataPe = new MemoryStream();
                var emitted = library.Emit(metadataPe);
                Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics));
                Assert.Equal("CS0436", Assert.Single(emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Warning)).Id);
                var reference = MetadataReference.CreateFromImage(metadataPe.ToArray());
                unrelated ??= reference.WithAliases(["impostor"]);
                var input = CSharpCompilation.Create("MetadataNamedScalarProbe", [CSharpSyntaxTree.ParseText(context)], References.Append(reference),
                    new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
                var metadataAssembly = (IAssemblySymbol)input.GetAssemblyOrModuleSymbol(reference)!;
                var fake = metadataAssembly.GetTypeByMetadataName("System." + name)!;
                Assert.Equal(SpecialType.None, fake.SpecialType); Assert.False(fake.Locations.Any(l => l.IsInSource));
                var (metadataRejected, metadataRun) = Run(input);
                Reject(metadataRejected, metadataRun, kind, false);
                Assert.Empty(metadataRejected.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning));
            }

        const string realTemplate = """
            #nullable enable
            using System;
            using System.Text.Xml;
            using System.Text.Xml.Serialization;
            using System.Text.Xml.Serialization.Metadata;
            using S = System.Text.Xml.XmlSerializer;
            [XmlRoot("wire")] public class Model { MAPPING public TYPEOPTIONAL Value {get;set;} = EXPRESSION; }
            [XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext {}
            public static class Consumer {
                public static string Run(){
                    var c=Context.Default;var p=c.Model.Properties[0];
                    var reflected=ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(Model))!;
                    var q=reflected.Properties[0];
                    if(c.Model.Properties.Count!=1||reflected.Properties.Count!=1||(Nullable.GetUnderlyingType(p.PropertyType)??p.PropertyType)!=typeof(TYPE)||p.PropertyType!=q.PropertyType||p.Kind!=q.Kind||p.Name!=q.Name||c.GetTypeInfo(typeof(TYPE))!=null)throw new Exception("real metadata");
                    var created=c.Model.CreateObject!();object? other=typeof(TYPE).IsValueType?Activator.CreateInstance(typeof(TYPE)):null;
                    p.Set!(created,other);if(!Equals(p.Get(created),other))throw new Exception("real setter mutation");
                    p.Set!(created,EXPRESSION);
                    if(!Equals(p.Get(created),EXPRESSION))throw new Exception("real delegates");
                    string wire="WIRE";bool optional=ISOPTIONAL;
                    foreach(var resolver in new IXmlTypeInfoResolver[]{c,ReflectionXmlTypeInfoResolver.Instance}){
                        var options=new XmlSerializerOptions{TypeInfoResolver=resolver};
                        var a=S.Deserialize<Model>(wire,options)!;
                        if(!Equals(p.Get(a),EXPRESSION)||S.Serialize(a,options)!=wire||S.Serialize(a,options,c.Model)!=wire)throw new Exception("real read-first/wire");
                        if(optional&&p.Kind!=XmlMemberKind.Text){
                            p.Set!(a,null);
                            string empty=S.Serialize(a,options);
                            if(p.Kind==XmlMemberKind.Attribute&&empty!="<wire />")throw new Exception("null attribute");
                            if(!Equals(p.Get(S.Deserialize<Model>(empty,options)!),p.Kind==XmlMemberKind.Attribute?(object)EXPRESSION:null))throw new Exception("null/absent roundtrip");
                            if(S.Serialize(a,new XmlSerializerOptions{TypeInfoResolver=resolver,IgnoreNullValues=true})!="<wire />")throw new Exception("null omission");
                        }
                    }
                    return "real-named-scalars";
                }
            }
            """;
        (string Name, string Expression, string Lexical)[] values = [
            ("DateTime", "new DateTime(2020,1,2,3,4,5,DateTimeKind.Utc)", "2020-01-02T03:04:05Z"),
            ("DateTimeOffset", "new DateTimeOffset(2020,1,2,3,4,5,TimeSpan.FromMinutes(330))", "2020-01-02T03:04:05+05:30"),
            ("TimeSpan", "TimeSpan.FromSeconds(7)", "PT7S"),
            ("Guid", "Guid.Parse(\"00112233-4455-6677-8899-aabbccddeeff\")", "00112233-4455-6677-8899-aabbccddeeff"),
            ("Uri", "new Uri(\"https://example.test/a?x=1&y=2\")", "https://example.test/a?x=1&amp;y=2"),
            ("DateOnly", "new DateOnly(2020,1,2)", "2020-01-02"),
            ("TimeOnly", "new TimeOnly(3,4,5)", "03:04:05.0000000")
        ];
        string? baselineUri = null, uriSource = null;
        foreach (var value in values)
            foreach (string kind in new[] { "Element", "Attribute", "Text" })
                foreach (bool nullable in new[] { false, true })
                {
                    string mapping = string.Equals(kind, "Text", StringComparison.Ordinal) ? "[XmlText]" : $"[Xml{kind}(\"Value\")]";
                    string expected = kind switch {
                        "Element" => $"<wire><Value>{value.Lexical}</Value></wire>",
                        "Attribute" => $"<wire Value=\"{value.Lexical}\" />",
                        _ => $"<wire>{value.Lexical}</wire>"
                    };
                    string sample = realTemplate.Replace("MAPPING", mapping)
                        .Replace("TYPEOPTIONAL", "global::System." + value.Name + (nullable ? "?" : ""))
                        .Replace("TYPE", "global::System." + value.Name).Replace("EXPRESSION", value.Expression)
                        .Replace("ISOPTIONAL", nullable ? "true" : "false").Replace("\"WIRE\"", SymbolDisplay.FormatLiteral(expected, true));
                    var (actual, actualRun) = GenerateSources(sample);
                    Assert.Empty(actualRun.Diagnostics); Assert.Null(Assert.Single(actualRun.Results).Exception);
                    Assert.Empty(actual.GetDiagnostics().Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning));
                    string text = Assert.Single(Assert.Single(actualRun.Results).GeneratedSources).SourceText.ToString();
                    Assert.Contains("typeof(global::System." + value.Name + (nullable && !string.Equals(value.Name, "Uri", StringComparison.Ordinal) ? "?" : "") + ")", text);
                    var modelType = ((IPropertySymbol)actual.GetTypeByMetadataName("Model")!.GetMembers("Value").Single()).Type;
                    if (modelType is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } wrapped)
                        modelType = wrapped.TypeArguments[0];
                    var actualCore = actual.GetTypeByMetadataName("Context")!.BaseType!.ContainingAssembly;
                    var facade = Assert.Single(actualCore.Modules.SelectMany(m => m.ReferencedAssemblySymbols), a => string.Equals(a.Identity.Name, "System.Runtime", StringComparison.Ordinal));
                    Assert.Null(facade.GetTypeByMetadataName("System." + value.Name));
                    Assert.True(SymbolEqualityComparer.Default.Equals(modelType, facade.ResolveForwardedType("System." + value.Name)));
                    Assert.Equal("real-named-scalars", EmitHintConsumer(actual));
                    if (string.Equals(value.Name, "Uri", StringComparison.Ordinal) && string.Equals(kind, "Element", StringComparison.Ordinal) && !nullable) { baselineUri = text; uriSource = sample; }
                }
        Assert.NotNull(baselineUri); Assert.NotNull(uriSource); Assert.NotNull(unrelated);
        foreach (var references in new[] { References.Prepend(unrelated), References.Append(unrelated) })
        {
            var input = CSharpCompilation.Create("GeneratorProbe", [CSharpSyntaxTree.ParseText(uriSource)], references,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
            var (actual, actualRun) = Run(input);
            Assert.Empty(actualRun.Diagnostics); Assert.Null(Assert.Single(actualRun.Results).Exception);
            Assert.Empty(actual.GetDiagnostics().Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning));
            Assert.Equal(baselineUri, Assert.Single(Assert.Single(actualRun.Results).GeneratedSources).SourceText.ToString());
        }
    }

    [Fact]
    public void Byte_array_scalar_classification_requires_builtin_element_identity()
    {
        const string fakeSource = """
            #nullable enable
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using System.Text.Xml;
            using System.Text.Xml.Serialization;
            using System.Text.Xml.Serialization.Metadata;
            using FakeByte = System.Byte;
            using S = System.Text.Xml.XmlSerializer;
            namespace System {
                public class Byte {
                    public static int Calls;
                    public Byte(){Calls++;}
                    public int Value {get;set;}
                    public Leaf? Leaf {get;set;}
                }
            }
            public class Leaf { public string Name {get;set;} = ""; }
            [XmlRoot("wire")]
            public class Model {
                public FakeByte[]? Items {get;set;}
                public FakeByte[][]? Nested {get;set;}
                public List<FakeByte[]>? Lists {get;set;}
                public IDictionary<string,FakeByte[]>? Map {get;set;}
                public byte[] Real {get;set;} = [];
            }
            [XmlSerializable(typeof(Model))]
            public partial class Context : XmlSerializerContext {}
            public static class Consumer {
                public static string Run(){
                    var c=Context.Default;
                    var item=c.GetTypeInfo(typeof(FakeByte));
                    if(item is null)throw new Exception("Transitive fake-byte contract is missing.");
                    var leaf=c.GetTypeInfo(typeof(Leaf));
                    if(item.Type!=typeof(FakeByte)||item.Properties.Count!=2||leaf is null||leaf.Type!=typeof(Leaf)||leaf.Properties.Count!=1||
                       c.Model.Properties.Count!=5||c.GetTypeInfo(typeof(byte))!=null||c.GetTypeInfo(typeof(byte[]))!=null||
                       typeof(FakeByte)==typeof(byte)||!typeof(FakeByte).IsClass||FakeByte.Calls!=0)throw new Exception("contract identity/dormancy");
                    var reflected=ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(FakeByte))!;
                    var value=item.Properties.Single(p=>p.Name=="Value");
                    var reflectedValue=reflected.Properties.Single(p=>p.Name=="Value");
                    var options=new XmlSerializerOptions{TypeInfoResolver=c,IgnoreNullValues=true};
                    const string first="<wire><Items><Item><Value>7</Value><Leaf><Name>x</Name></Leaf></Item></Items><Real>AQID</Real></wire>";
                    var a=S.Deserialize<Model>(first,options,c.Model)!;
                    if(a.Items?.Length!=1||a.Items[0].GetType()!=typeof(FakeByte)||a.Items[0].Value!=7||a.Items[0].Leaf?.Name!="x"||
                       !a.Real.SequenceEqual(new byte[]{1,2,3})||FakeByte.Calls!=1||S.Serialize(a,options,c.Model)!=first)throw new Exception("read-first");
                    value.Set!(a.Items[0],11);
                    if((int)reflectedValue.Get(a.Items[0])! !=11)throw new Exception("generated setter");
                    reflectedValue.Set!(a.Items[0],7);
                    if((int)value.Get(a.Items[0])! !=7)throw new Exception("generated getter");
                    a.Nested=[a.Items];a.Lists=[a.Items];a.Map=new Dictionary<string,FakeByte[]>{{"k",a.Items}};
                    string xml=S.Serialize(a,options,c.Model);
                    var reflectedModel=ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(Model))!;
                    if(S.Serialize(a,options,reflectedModel)!=xml)throw new Exception("reflection parity");
                    var b=S.Deserialize<Model>(xml,options,c.Model)!;
                    if(b.Nested?[0][0].Value!=7||b.Lists?[0][0].Leaf?.Name!="x"||b.Map?["k"][0].Value!=7||
                       S.Serialize(b,options,c.Model)!=xml)throw new Exception("nested/list/dictionary rewrite");
                    b.Items=null;b.Nested=null;b.Lists=null;b.Map=null;b.Real=[0,255];
                    if(S.Serialize(b,options,c.Model)!="<wire><Real>AP8=</Real></wire>")throw new Exception("null/builtin base64");
                    return "fake-byte-array";
                }
            }

            """;
        var (output, run) = GenerateSources(fakeSource);
        Assert.Empty(run.Diagnostics);
        var result = Assert.Single(run.Results);
        Assert.Null(result.Exception);
        var generated = Assert.Single(result.GeneratedSources).SourceText.ToString();
        var sourceByte = output.GetTypeByMetadataName("System.Byte")!;
        Assert.Equal(TypeKind.Class, sourceByte.TypeKind);
        Assert.Equal(SpecialType.None, sourceByte.SpecialType);
        Assert.True(SymbolEqualityComparer.Default.Equals(output.Assembly, sourceByte.ContainingAssembly));
        var model = output.GetTypeByMetadataName("Model")!;
        var fakeArray = Assert.IsAssignableFrom<IArrayTypeSymbol>(Assert.Single(model.GetMembers("Items").OfType<IPropertySymbol>()).Type);
        var realArray = Assert.IsAssignableFrom<IArrayTypeSymbol>(Assert.Single(model.GetMembers("Real").OfType<IPropertySymbol>()).Type);
        Assert.Equal("System.Byte[]", fakeArray.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString());
        Assert.True(SymbolEqualityComparer.Default.Equals(sourceByte, fakeArray.ElementType));
        Assert.Equal(SpecialType.System_Byte, realArray.ElementType.SpecialType);
        Assert.False(SymbolEqualityComparer.Default.Equals(sourceByte, realArray.ElementType));
        Assert.Equal(1, fakeArray.Rank); Assert.True(fakeArray.IsSZArray);
        var context = output.GetTypeByMetadataName("Context")!;
        Assert.Single(context.GetMembers("Byte").OfType<IPropertySymbol>());
        Assert.Single(context.GetMembers("Leaf").OfType<IPropertySymbol>());
        Assert.Contains("new global::System.Collections.Generic.List<global::System.Byte[]>();", generated);
        Assert.Contains("new global::System.Collections.Generic.Dictionary<string, global::System.Byte[]>();", generated);
        Assert.DoesNotContain("new global::System.Collections.Generic.List<global::System.Byte>();", generated);
        var warnings = output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning).ToArray();
        Assert.NotEmpty(warnings); Assert.All(warnings, d => Assert.Equal("CS0436", d.Id));
        Assert.Contains(warnings, d => string.Equals(d.Location.SourceTree!.ToString(), fakeSource, StringComparison.Ordinal));
        Assert.Contains(warnings, d => string.Equals(d.Location.SourceTree!.ToString(), generated, StringComparison.Ordinal));
        Assert.Equal("fake-byte-array", EmitHintConsumer(output, "CS0436", expectedWarningCount: warnings.Length));

        const string realTemplate = """
            #nullable enable
            using System;
            using System.Linq;
            using System.Text.Xml;
            using System.Text.Xml.Serialization;
            using S = System.Text.Xml.XmlSerializer;
            [XmlRoot("wire")]
            public class Model { MAPPING public byte[]NULLABLE Value {get;set;} = [1,2,3]; }
            [XmlSerializable(typeof(Model))]
            public partial class Context : XmlSerializerContext {}
            public static class Consumer {
                public static string Run(){
                    var c=Context.Default;var info=c.Model;
                    if(info.Properties.Count!=1||info.Properties[0].PropertyType!=typeof(byte[])||
                       c.GetTypeInfo(typeof(byte))!=null)throw new Exception("builtin metadata");
                    var options=new XmlSerializerOptions{TypeInfoResolver=c};
                    string xml=S.Serialize(new Model(),options,info);
                    var root=System.Xml.Linq.XElement.Parse(xml);
                    string? text=KIND==1?root.Attribute("Value")?.Value:KIND==2?root.Value:root.Element("Value")?.Value;
                    if(text!="AQID"||!S.Deserialize<Model>(xml,options,info)!.Value.SequenceEqual(new byte[]{1,2,3})||
                       S.Serialize(S.Deserialize<Model>(xml,options,info)!,options,info)!=xml)throw new Exception("builtin base64");
                    return "real-byte-array";
                }
            }

            """;
        foreach (var (mapping, kind) in new[] { ("[XmlElement(\"Value\")]", 0), ("[XmlAttribute(\"Value\")]", 1), ("[XmlText]", 2) })
            foreach (string nullable in new[] { "", "?" })
            {
                string source = realTemplate.Replace("MAPPING", mapping).Replace("NULLABLE", nullable)
                    .Replace("KIND", kind.ToString(global::System.Globalization.CultureInfo.InvariantCulture));
                var (realOutput, realRun) = GenerateSources(source);
                Assert.Empty(realRun.Diagnostics); Assert.Null(Assert.Single(realRun.Results).Exception);
                Assert.DoesNotContain("XmlTypeInfo<byte>", Assert.Single(Assert.Single(realRun.Results).GeneratedSources).SourceText.ToString());
                Assert.Equal("real-byte-array", EmitHintConsumer(realOutput));
            }

        foreach (var (type, mapping, reason) in new[] {
            ("FakeByte[]", "[XmlAttribute(\"Value\")]", "property 'Value' maps a non-scalar type as Attribute"),
            ("FakeByte[]", "[XmlText]", "property 'Value' maps a non-scalar type as Text"),
            ("FakeByte[,]", "", ""),
            ("byte[,]", "", "")
        })
        {
            string source = "#nullable enable\nusing System;\nusing System.Text.Xml.Serialization;\nusing FakeByte = System.Byte;\n" +
                "namespace System { public class Byte { public int Value {get;set;} } }\n" +
                $"public class Model {{ {mapping} public {type} Value {{get;set;}} = null!; }}\n" +
                "[XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext {}";
            var (rejected, rejectedRun) = GenerateSources(source);
            var rejectedResult = Assert.Single(rejectedRun.Results);
            Assert.Null(rejectedResult.Exception); Assert.Empty(rejectedResult.GeneratedSources);
            var diagnostic = Assert.Single(rejectedRun.Diagnostics);
            Assert.Equal("STXG002", diagnostic.Id); Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
            Assert.Equal("System.Text.Xml", diagnostic.Descriptor.Category);
            var propertyType = Assert.Single(rejected.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>()).Type;
            string detail = reason.Length != 0 ? reason : $"property 'Value': unsupported array type '{propertyType}'";
            Assert.Equal("Type 'Model' is unsupported: " + detail, diagnostic.GetMessage(CultureInfo.InvariantCulture));
            Assert.Equal("Model", diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan));
            Assert.Equal(source.IndexOf("class Model", StringComparison.Ordinal) + "class ".Length, diagnostic.Location.SourceSpan.Start);
            var errors = rejected.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
            Assert.Equal("CS0534", Assert.Single(errors).Id);
            var conflict = Assert.Single(rejected.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Warning);
            Assert.Equal("CS0436", conflict.Id);
            using var pe = new MemoryStream(); var emitted = rejected.Emit(pe);
            Assert.False(emitted.Success); Assert.Equal(0, pe.Length);
            Assert.Equal("CS0534", Assert.Single(emitted.Diagnostics, d => d.Severity == DiagnosticSeverity.Error).Id);
        }
        var md = new global::System.Reflection.Metadata.Ecma335.MetadataBuilder();
        md.AddModule(0, md.GetOrAddString("NonSzMetadata.dll"), md.GetOrAddGuid(Guid.NewGuid()), default, default);
        md.AddAssembly(md.GetOrAddString("NonSzMetadata"), new Version(1, 0, 0, 0), default, default, default(global::System.Reflection.AssemblyFlags), global::System.Reflection.AssemblyHashAlgorithm.None);
        var coreName = typeof(object).Assembly.GetName();
        var core = md.AddAssemblyReference(md.GetOrAddString(coreName.Name!), coreName.Version!, default,
            md.GetOrAddBlob(coreName.GetPublicKeyToken()!), default(global::System.Reflection.AssemblyFlags), default);
        var objectType = md.AddTypeReference(core, md.GetOrAddString("System"), md.GetOrAddString("Object"));
        md.AddTypeDefinition(global::System.Reflection.TypeAttributes.NotPublic, default, md.GetOrAddString("<Module>"), default,
            global::System.Reflection.Metadata.Ecma335.MetadataTokens.FieldDefinitionHandle(1),
            global::System.Reflection.Metadata.Ecma335.MetadataTokens.MethodDefinitionHandle(1));
        var modelType = md.AddTypeDefinition(global::System.Reflection.TypeAttributes.Public, default, md.GetOrAddString("NonSzModel"), objectType,
            global::System.Reflection.Metadata.Ecma335.MetadataTokens.FieldDefinitionHandle(1),
            global::System.Reflection.Metadata.Ecma335.MetadataTokens.MethodDefinitionHandle(1));
        var ctorSig = new global::System.Reflection.Metadata.BlobBuilder();
        new global::System.Reflection.Metadata.Ecma335.BlobEncoder(ctorSig).MethodSignature(isInstanceMethod: true)
            .Parameters(0, r => r.Void(), _ => { });
        md.AddMethodDefinition(global::System.Reflection.MethodAttributes.Public | global::System.Reflection.MethodAttributes.SpecialName |
            global::System.Reflection.MethodAttributes.RTSpecialName, global::System.Reflection.MethodImplAttributes.Runtime,
            md.GetOrAddString(".ctor"), md.GetOrAddBlob(ctorSig), -1, global::System.Reflection.Metadata.Ecma335.MetadataTokens.ParameterHandle(1));
        static void NonSzReturn(global::System.Reflection.Metadata.Ecma335.ReturnTypeEncoder r) =>
            r.Type().Array(t => t.Byte(), shape => shape.Shape(1, [], [0]));
        var getterSig = new global::System.Reflection.Metadata.BlobBuilder();
        new global::System.Reflection.Metadata.Ecma335.BlobEncoder(getterSig).MethodSignature(isInstanceMethod: true)
            .Parameters(0, NonSzReturn, _ => { });
        var getter = md.AddMethodDefinition(global::System.Reflection.MethodAttributes.Public | global::System.Reflection.MethodAttributes.SpecialName |
            global::System.Reflection.MethodAttributes.HideBySig, global::System.Reflection.MethodImplAttributes.Runtime,
            md.GetOrAddString("get_Value"), md.GetOrAddBlob(getterSig), -1, global::System.Reflection.Metadata.Ecma335.MetadataTokens.ParameterHandle(1));
        var propertySig = new global::System.Reflection.Metadata.BlobBuilder();
        new global::System.Reflection.Metadata.Ecma335.BlobEncoder(propertySig).PropertySignature(isInstanceProperty: true)
            .Parameters(0, NonSzReturn, _ => { });
        var property = md.AddProperty(global::System.Reflection.PropertyAttributes.None, md.GetOrAddString("Value"), md.GetOrAddBlob(propertySig));
        md.AddPropertyMap(modelType, property); md.AddMethodSemantics(property, global::System.Reflection.MethodSemanticsAttributes.Getter, getter);
        var metadata = new global::System.Reflection.Metadata.BlobBuilder();
        new global::System.Reflection.PortableExecutable.ManagedPEBuilder(
            new global::System.Reflection.PortableExecutable.PEHeaderBuilder(imageCharacteristics:
                global::System.Reflection.PortableExecutable.Characteristics.ExecutableImage | global::System.Reflection.PortableExecutable.Characteristics.Dll),
            new global::System.Reflection.Metadata.Ecma335.MetadataRootBuilder(md), new global::System.Reflection.Metadata.BlobBuilder()).Serialize(metadata);
        var parse = new CSharpParseOptions(LanguageVersion.Latest);
        var nonSz = CSharpCompilation.Create("NonSzProbe",
            [CSharpSyntaxTree.ParseText("using System.Text.Xml.Serialization; [XmlSerializable(typeof(NonSzModel))] public partial class Context : XmlSerializerContext {}", parse)],
            References.Append(MetadataReference.CreateFromImage(metadata.ToArray())), new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var array = Assert.IsAssignableFrom<IArrayTypeSymbol>(Assert.Single(nonSz.GetTypeByMetadataName("NonSzModel")!.GetMembers("Value").OfType<IPropertySymbol>()).Type);
        Assert.Equal(1, array.Rank); Assert.False(array.IsSZArray); Assert.Equal(SpecialType.System_Byte, array.ElementType.SpecialType);
        GeneratorDriver nonSzDriver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()], parseOptions: parse);
        nonSzDriver = nonSzDriver.RunGeneratorsAndUpdateCompilation(nonSz, out var nonSzOutput, out _);
        var nonSzRun = nonSzDriver.GetRunResult(); var nonSzResult = Assert.Single(nonSzRun.Results);
        Assert.Null(nonSzResult.Exception); Assert.Empty(nonSzResult.GeneratedSources);
        var nonSzDiagnostic = Assert.Single(nonSzRun.Diagnostics);
        Assert.Equal("STXG002", nonSzDiagnostic.Id); Assert.Equal(DiagnosticSeverity.Error, nonSzDiagnostic.Severity);
        Assert.Equal($"Type 'NonSzModel' is unsupported: property 'Value': unsupported array type '{array}'", nonSzDiagnostic.GetMessage(CultureInfo.InvariantCulture));
        Assert.False(nonSzDiagnostic.Location.IsInSource);
        Assert.Empty(nonSzOutput.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning));
        Assert.Equal("CS0534", Assert.Single(nonSzOutput.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error).Id);
        using var nonSzPe = new MemoryStream(); Assert.False(nonSzOutput.Emit(nonSzPe).Success); Assert.Equal(0, nonSzPe.Length);
    }

    [Fact]
    public void Inherited_property_access_uses_selected_declaring_type()
    {
        const string source = """
            #nullable enable
            using System;
            using System.Text.Xml;
            using System.Text.Xml.Serialization;
            using System.Text.Xml.Serialization.Metadata;
            using S = System.Text.Xml.XmlSerializer;
            [XmlRoot("wire")]
            public class Base { [XmlElement("value"), XmlPropertyOrder(-2)] public int Value {get;set;} = 11; }
            public class Same : Base { public new int Value = 901; }
            public class Different : Base { public new string Value = "shadow"; }
            public class StaticHide : Base { public new static int Value = 903; }
            public class MethodHide : Base { public int Calls; public new int Value(){Calls++;return 904;} }
            public class EventHide : Base {
                public int Adds, Removes;
                public new event Action? Value { add {Adds++;} remove {Removes++;} }
            }
            public class NestedHide : Base { public new class Value {} }
            public class Plain : Base {}
            [XmlRoot("wire")]
            public class GenericBase<T> { [XmlElement("value"), XmlPropertyOrder(-2)] public T Value {get;set;} = default!; }
            public class GenericDerived : GenericBase<int> { public new int Value = 905; }
            public class RealProperty : Base {
                [XmlElement("value"), XmlPropertyOrder(-2)] public new int Value {get;set;} = 906;
            }
            public class IgnoredProperty : Base {
                [XmlIgnore] public new int Value {get=>throw new Exception("ignored getter");set=>throw new Exception("ignored setter");}
            }
            [XmlRoot("wire")]
            public class GetterBase { [XmlElement("value"), XmlPropertyOrder(-2)] public int Value => 51; }
            public class GetterOnly : GetterBase { public new int Value = 907; }
            [XmlRoot("wire")]
            public class VirtualBase { [XmlElement("value"), XmlPropertyOrder(-2)] public virtual int Value {get;set;} }
            public class VirtualCarrier : VirtualBase {}
            public class RuntimeOverride : VirtualCarrier {
                public int Gets, Sets;
                public override int Value {get{Gets++;return base.Value;}set{Sets++;base.Value=value;}}
            }
            [XmlSerializable(typeof(Same)), XmlSerializable(typeof(Different)), XmlSerializable(typeof(StaticHide))]
            [XmlSerializable(typeof(MethodHide)), XmlSerializable(typeof(EventHide)), XmlSerializable(typeof(NestedHide))]
            [XmlSerializable(typeof(Plain)), XmlSerializable(typeof(GenericDerived)), XmlSerializable(typeof(RealProperty))]
            [XmlSerializable(typeof(IgnoredProperty)), XmlSerializable(typeof(GetterOnly)), XmlSerializable(typeof(VirtualCarrier))]
            public partial class Context : XmlSerializerContext {}
            public static class Consumer {
                static string Wire(int n)=>"<wire><value>"+n+"</value></wire>";
                static void Check<T>(XmlTypeInfo<T> g, Action<T,int> set, Func<T,int> get, Func<T,string> shadow) where T:class {
                    var r=ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(T))!;
                    if(g.Type!=typeof(T)||g.CreateObject!().GetType()!=typeof(T)||g.Properties.Count!=1||r.Properties.Count!=1||
                       g.RootName.Name!="wire"||!g.RootName.Equals(r.RootName))throw new Exception("model/factory/property count");
                    var p=g.Properties[0];var q=r.Properties[0];
                    if(p.Name!="value"||p.PropertyType!=typeof(int)||p.Order!=-2||p.Kind!=XmlMemberKind.Element||p.NamespaceUri!=""||
                       p.IsRequired||p.Set==null||q.Name!=p.Name||q.PropertyType!=p.PropertyType||q.Order!=p.Order||
                       q.Kind!=p.Kind||q.NamespaceUri!=p.NamespaceUri||q.IsRequired!=p.IsRequired||q.Set==null)throw new Exception("metadata");
                    var v=(T)g.CreateObject!();string originalShadow=shadow(v);set(v,17);
                    if((int)p.Get(v)! !=17||(int)q.Get(v)! !=17)throw new Exception("selected getter");
                    p.Set!(v,23);if(get(v)!=23||shadow(v)!=originalShadow)throw new Exception("selected setter/shadow");
                    q.Set!(v,29);if(get(v)!=29||(int)p.Get(v)! !=29||shadow(v)!=originalShadow)throw new Exception("reflected setter/shadow");
                    var options=new XmlSerializerOptions{TypeInfoResolver=Context.Default,WriteIndented=false};
                    if(S.Serialize(v,options,g)!=Wire(29)||S.Serialize(v,options,r)!=Wire(29))throw new Exception("wire equivalence");
                    var a=S.Deserialize<T>(Wire(31),options,g)!;var b=(T)S.Deserialize(Wire(31),options,r)!;
                    if(a.GetType()!=typeof(T)||b.GetType()!=typeof(T)||get(a)!=31||get(b)!=31||
                       shadow(a)!=originalShadow||shadow(b)!=originalShadow||S.Serialize(a,options,g)!=Wire(31))throw new Exception("read/rewrite/storage");
                }
                public static string Run(){
                    var c=Context.Default;
                    Check(c.Same,(v,n)=>((Base)v).Value=n,v=>((Base)v).Value,v=>v.Value.ToString());
                    Check(c.Different,(v,n)=>((Base)v).Value=n,v=>((Base)v).Value,v=>v.Value);
                    Check(c.StaticHide,(v,n)=>((Base)v).Value=n,v=>((Base)v).Value,v=>StaticHide.Value.ToString());
                    Check(c.MethodHide,(v,n)=>((Base)v).Value=n,v=>((Base)v).Value,v=>v.Calls.ToString());
                    Check(c.EventHide,(v,n)=>((Base)v).Value=n,v=>((Base)v).Value,v=>v.Adds+":"+v.Removes);
                    Check(c.NestedHide,(v,n)=>((Base)v).Value=n,v=>((Base)v).Value,v=>typeof(NestedHide.Value).Name);
                    Check(c.Plain,(v,n)=>((Base)v).Value=n,v=>((Base)v).Value,v=>"plain");
                    Check(c.GenericDerived,(v,n)=>((GenericBase<int>)v).Value=n,v=>((GenericBase<int>)v).Value,v=>v.Value.ToString());
                    Check(c.RealProperty,(v,n)=>v.Value=n,v=>v.Value,v=>((Base)v).Value.ToString());
                    var ignored=c.IgnoredProperty;var reflectedIgnore=ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(IgnoredProperty))!;
                    if(ignored.Properties.Count!=0||reflectedIgnore.Properties.Count!=0)throw new Exception("ignored hiding selection");
                    var options=new XmlSerializerOptions{TypeInfoResolver=c};
                    if(System.Xml.Linq.XElement.Parse(S.Serialize(new IgnoredProperty(),options,ignored)).HasElements||
                       ((Base)S.Deserialize<IgnoredProperty>("<wire/>",options,ignored)!).Value!=11)throw new Exception("ignored delegates reached");
                    var getter=c.GetterOnly.Properties[0];var reflectedGetter=ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(GetterOnly))!.Properties[0];
                    var readOnly=new GetterOnly();
                    if(getter.Set!=null||reflectedGetter.Set!=null||(int)getter.Get(readOnly)! !=51||(int)reflectedGetter.Get(readOnly)! !=51||
                       readOnly.Value!=907||S.Serialize(readOnly,options,c.GetterOnly)!=Wire(51))throw new Exception("getter-only hiding");
                    var instance=new RuntimeOverride();var virtualProperty=c.VirtualCarrier.Properties[0];
                    virtualProperty.Set!(instance,41);
                    if((int)virtualProperty.Get(instance)! !=41||instance.Gets!=1||instance.Sets!=1)throw new Exception("ordinary virtual dispatch");
                    var reflectedVirtual=ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(VirtualCarrier))!.Properties[0];
                    reflectedVirtual.Set!(instance,43);
                    if((int)reflectedVirtual.Get(instance)! !=43||instance.Gets!=2||instance.Sets!=2)throw new Exception("reflected virtual dispatch");
                    bool rejected=false;
                    try{S.Serialize<VirtualCarrier>(instance,options,c.VirtualCarrier);}
                    catch(NotSupportedException ex){rejected=ex.Message=="Polymorphism requires an explicit converter (not implicit type truncation).";}
                    if(!rejected||S.Serialize(new VirtualCarrier{Value=43},options,c.VirtualCarrier)!=Wire(43))throw new Exception("polymorphism boundary");
                    return "ok";
                }
            }
            """;
        var (output, run) = GenerateSources(source);
        Assert.Empty(run.Diagnostics);
        var result = Assert.Single(run.Results);
        Assert.Null(result.Exception);
        Assert.Empty(result.Diagnostics);
        var generated = Assert.Single(result.GeneratedSources).SourceText.ToString();
        Assert.Empty(output.GetDiagnostics().Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning));
        Assert.Contains("((global::Base)o).Value", generated);
        Assert.Contains("((global::GenericBase<int>)o).Value", generated);
        Assert.Contains("((global::RealProperty)o).Value", generated);
        Assert.Contains("((global::GetterBase)o).Value", generated);
        Assert.Contains("((global::VirtualBase)o).Value", generated);
        Assert.Contains("XmlTypeInfo<global::Different>", generated);
        Assert.Contains("new global::Different()", generated);
        Assert.DoesNotContain("((global::Different)o).Value", generated);
        Assert.DoesNotContain("((global::IgnoredProperty)o).Value", generated);
        Assert.Equal("ok", EmitHintConsumer(output));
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

    [Theory]
    [InlineData(LanguageVersion.CSharp9, "global")]
    [InlineData(LanguageVersion.CSharp9, "block")]
    [InlineData(LanguageVersion.CSharp10, "global")]
    [InlineData(LanguageVersion.CSharp10, "block")]
    [InlineData(LanguageVersion.CSharp10, "file")]
    [InlineData(LanguageVersion.CSharp14, "global")]
    [InlineData(LanguageVersion.CSharp14, "block")]
    [InlineData(LanguageVersion.CSharp14, "file")]
    public void Generated_namespaces_compile_for_explicit_consumer_language(LanguageVersion language, string scope)
    {
        const string code = """
            #nullable enable
            using System;
            using System.Collections.Generic;
            using System.Diagnostics.CodeAnalysis;
            using System.Linq;
            using System.Reflection;
            using System.Runtime.CompilerServices;
            using System.Text.Xml;
            using System.Text.Xml.Serialization;
            using System.Text.Xml.Serialization.Metadata;
            __OPEN__
            [XmlRoot("wire")]
            public class Model
            {
                public int Value { get; set; }
                public IList<Leaf> Items { get; set; } = new List<Leaf>();
                public IDictionary<string, Leaf> Map { get; set; } = new Dictionary<string, Leaf>();
                public Leaf[] Array { get; set; } = System.Array.Empty<Leaf>();
            }
            public class Leaf { public int Value { get; set; } }
            [XmlSourceGenerationOptions(WriteIndented = true)]
            [XmlSerializable(typeof(Model), TypeInfoPropertyName = "Entry")]
            public partial class Context : XmlSerializerContext { }
            __CLOSE__
            public static class Consumer
            {
                public static string Run()
                {
                    var context = new __PREFIX__Context();
                    var info = context.Entry;
                    if (info.Type != typeof(__PREFIX__Model) || !ReferenceEquals(info, context.GetTypeInfo(typeof(__PREFIX__Model))) ||
                        context.Leaf.Type != typeof(__PREFIX__Leaf) || !context.Options.WriteIndented ||
                        !__PREFIX__Context.Default.Options.WriteIndented)
                        throw new Exception("metadata/defaults");
                    var model = new __PREFIX__Model { Value = 7,
                        Items = new List<__PREFIX__Leaf> { new __PREFIX__Leaf { Value = 8 } },
                        Map = new Dictionary<string, __PREFIX__Leaf> { ["key"] = new __PREFIX__Leaf { Value = 9 } },
                        Array = new __PREFIX__Leaf[] { new __PREFIX__Leaf { Value = 10 } } };
                    const string expected = "<wire><Value>7</Value><Items><Item><Value>8</Value></Item></Items><Map><Entry key=\"key\"><Value><Value>9</Value></Value></Entry></Map><Array><Item><Value>10</Value></Item></Array></wire>";
                    var options = new XmlSerializerOptions { TypeInfoResolver = context, WriteIndented = false };
                    var wire = XmlSerializer.Serialize(model, options, info);
                    var read = XmlSerializer.Deserialize(wire, options, info)!;
                    if (wire != expected || read.Value != 7 || read.Items.Single().Value != 8 || read.Map["key"].Value != 9 ||
                        read.Array.Single().Value != 10 || !options.IsReadOnly || !context.Options.WriteIndented ||
                        XmlSerializer.Serialize(read, options, info) != expected || !XmlSerializer.Serialize(model, context).Contains("\n"))
                        throw new Exception("wire/read/options");
                    var field = typeof(__PREFIX__Context).GetFields(BindingFlags.Static | BindingFlags.NonPublic)
                        .Single(f => f.FieldType == typeof(Lazy<XmlTypeInfo<__PREFIX__Model>>));
                    var dependencies = field.GetCustomAttributesData().Where(a => a.AttributeType == typeof(DynamicDependencyAttribute)).ToArray();
                    var constructors = dependencies.Where(a => a.ConstructorArguments.Count == 2).ToArray();
                    var roots = dependencies.Where(a => a.ConstructorArguments.Count == 1).ToArray();
                    if (dependencies.Length != 3 || constructors.Length != 2 || roots.Length != 1 ||
                        constructors.Any(a => (int)a.ConstructorArguments[0].Value! != (int)DynamicallyAccessedMemberTypes.PublicParameterlessConstructor) ||
                        !constructors.Select(a => (Type)a.ConstructorArguments[1].Value!).ToHashSet().SetEquals(
                            new[] { typeof(List<__PREFIX__Leaf>), typeof(Dictionary<string, __PREFIX__Leaf>) }) ||
                        (string?)roots[0].ConstructorArguments[0].Value != field.Name + "Collections")
                        throw new Exception("exact constructor roots");
                    return wire;
                }
            }
            public static class Program
            {
                public static void Main()
                {
                    if (Environment.Version != new Version(10, 0, 16) || !RuntimeFeature.IsDynamicCodeSupported) throw new Exception("runtime");
                    Console.WriteLine(Consumer.Run());
                    Console.WriteLine("PASS namespace");
                }
            }
            """;
        bool global = string.Equals(scope, "global", StringComparison.Ordinal);
        string source = code.Replace("__OPEN__", global ? "" : string.Equals(scope, "file", StringComparison.Ordinal) ? "namespace Compatibility.@event;" : "namespace Compatibility.@event {")
            .Replace("__CLOSE__", string.Equals(scope, "block", StringComparison.Ordinal) ? "}" : "")
            .Replace("__PREFIX__", global ? "global::" : "global::Compatibility.@event.");
        var (output, run) = GenerateSources(language, source);
        Assert.Empty(run.Diagnostics); var result = Assert.Single(run.Results); Assert.Null(result.Exception);
        var generated = Assert.Single(result.GeneratedSources);
        var syntax = generated.SyntaxTree.GetRoot();
        Assert.DoesNotContain(syntax.DescendantNodes(), n => n is Microsoft.CodeAnalysis.CSharp.Syntax.FileScopedNamespaceDeclarationSyntax);
        var namespaces = syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.NamespaceDeclarationSyntax>().ToArray();
        Assert.Equal(global ? 0 : 1, namespaces.Length);
        if (!global) Assert.Equal("Compatibility.@event", Assert.Single(namespaces).Name.ToString());
        var symbol = output.GetTypeByMetadataName(global ? "Context" : "Compatibility.event.Context")!;
        Assert.Equal(global, symbol.ContainingNamespace.IsGlobalNamespace);
        string hint = string.Concat(symbol.ToDisplayString().Select(c => ((int)c).ToString("X4", System.Globalization.CultureInfo.InvariantCulture))) + ".XmlSerializer.g.cs";
        Assert.Equal(hint, generated.HintName);
        Assert.Equal(language, ((CSharpParseOptions)generated.SyntaxTree.Options).LanguageVersion);
        const string wire = "<wire><Value>7</Value><Items><Item><Value>8</Value></Item></Items><Map><Entry key=\"key\"><Value><Value>9</Value></Value></Entry></Map><Array><Item><Value>10</Value></Item></Array></wire>";
        Assert.Equal(wire, EmitHintConsumer(output, consumerType: string.Equals(scope, "file", StringComparison.Ordinal) ? "Compatibility.event.Consumer" : "Consumer"));
    }

    [Fact]
    public void Unsupported_generic_model_discovery_does_not_expand_type_arguments()
    {
        const string growing = """
            public class Growing<T> {
                public Growing<List<T>> Next { get; set; } = null!;
                public Unreachable Hidden { get; set; } = null!;
            }
            public class Unreachable { private Unreachable() {} }
            """;
        const string reason = "only public, nonnested, nongeneric concrete classes are supported";
        static void Reject(string model, string registration, string? shape = null, string identifier = "Growing")
        {
            var (output, run) = Generate(model, registration);
            var result = Assert.Single(run.Results);
            Assert.Null(result.Exception); Assert.Empty(result.GeneratedSources);
            ITypeSymbol rejected = shape is null
                ? (INamedTypeSymbol)output.GetTypeByMetadataName("Context")!.GetAttributes().Single().ConstructorArguments[0].Value!
                : output.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>().Single().Type;
            while (true)
            {
                if (rejected is IArrayTypeSymbol array) { rejected = array.ElementType; continue; }
                if (rejected is INamedTypeSymbol named && !string.Equals(named.Name, "Growing", StringComparison.Ordinal) && !string.Equals(named.Name, "Nested", StringComparison.Ordinal))
                { rejected = named.TypeArguments.Last(); continue; }
                break;
            }
            Assert.True(((INamedTypeSymbol)rejected).IsGenericType);
            string message = "Type '" + rejected.ToDisplayString() + "' is unsupported: " + reason;
            string[] expected = shape is null ? [message] : [message, "Type 'Model' is unsupported: property 'Value': "];
            Assert.Equal(expected.OrderBy(m => m, StringComparer.Ordinal),
                run.Diagnostics.Select(d => d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)).OrderBy(m => m, StringComparer.Ordinal));
            Assert.All(run.Diagnostics, d =>
            {
                Assert.Equal("STXG002", d.Id); Assert.Equal(DiagnosticSeverity.Error, d.Severity);
                Assert.Equal("System.Text.Xml", d.Descriptor.Category); Assert.True(d.Location.IsInSource);
                string text = d.Location.SourceTree!.GetText().ToString();
                string name = shape is not null && d.GetMessage(System.Globalization.CultureInfo.InvariantCulture).StartsWith("Type 'Model'", StringComparison.Ordinal) ? "Model" : identifier;
                Assert.Equal(name, text.Substring(d.Location.SourceSpan.Start, d.Location.SourceSpan.Length));
                Assert.Equal(text.IndexOf("public class " + name, StringComparison.Ordinal) + "public class ".Length, d.Location.SourceSpan.Start);
            });
            Assert.DoesNotContain(output.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Warning);
            Assert.Equal(new[] { "CS0534" }, output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), StringComparer.Ordinal);
            using var pe = new MemoryStream(); var emitted = output.Emit(pe);
            Assert.False(emitted.Success); Assert.Equal(0, pe.Length);
            Assert.Equal(new[] { "CS0534" }, emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), StringComparer.Ordinal);
        }
        Reject(growing, "Growing<int>");
        Reject(growing, "Growing<>");
        foreach (string shape in new[] { "Growing<int>", "Growing<int>?", "Growing<int>[]", "List<Growing<int>>",
            "IDictionary<string, Growing<int>>", "IEnumerable<Growing<int>>", "List<Growing<int>[]>" })
            Reject(growing + "public class Model { public " + shape + " Value { get; set; } = null!; }", "Model", shape);
        Reject("public class Outer<T> { public class Nested { public Outer<List<T>>.Nested Next { get; set; } = null!; } }", "Outer<int>.Nested", identifier: "Nested");
        const string finite = "public class Growing<T> { public Growing<T>? Next { get; set; } }";
        Reject(finite, "Growing<int>");
        Reject(finite + "public class Model { public Growing<int> Value { get; set; } = null!; }", "Model", "Growing<int>");

        const string positive = """
            public class GenericBase<T> { public T Value { get; set; } = default!; }
            public class Derived : GenericBase<int> {}
            public class Node { public int Value { get; set; } public Node? Next { get; set; } }
            [XmlRoot("wire")]
            public class Model {
                public Derived First { get; set; } = new();
                public Derived Second { get; set; } = new();
                public List<Derived> Items { get; set; } = new();
                public Node? Head { get; set; }
            }
            """;
        const string consumer = """
            public static class Consumer {
                public static string Run() {
                    var c = Context.Default; var info = c.Model;
                    if(c.Derived.Type != typeof(Derived) || c.Node.Type != typeof(Node) ||
                       c.GetTypeInfo(typeof(GenericBase<int>)) != null || c.GetTypeInfo(typeof(List<Derived>)) != null ||
                       info.Properties.Count != 4 || c.Node.Properties.Count != 2 || c.Derived.Properties.Count != 1)
                        throw new Exception("ordinary graph discovery");
                    var node = new Node { Value = 5 }; node.Next = node;
                    var next = global::System.Linq.Enumerable.Single(c.Node.Properties, p => p.Name == "Next");
                    if(!ReferenceEquals(next.Get(node), node)) throw new Exception("recursive metadata");
                    next.Set!(node, null);
                    var model = new Model { First = new Derived { Value = 1 }, Second = new Derived { Value = 2 },
                        Items = new List<Derived> { new() { Value = 3 } }, Head = node };
                    var options = new global::System.Text.Xml.XmlSerializerOptions { TypeInfoResolver = c };
                    const string wire = "<wire><First><Value>1</Value></First><Second><Value>2</Value></Second><Items><Item><Value>3</Value></Item></Items><Head><Value>5</Value><Next xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" /></Head></wire>";
                    var reflected = global::System.Text.Xml.Serialization.Metadata.ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(Model))!;
                    if(global::System.Text.Xml.XmlSerializer.Serialize(model, options, info) != wire ||
                       global::System.Text.Xml.XmlSerializer.Serialize(model, options, reflected) != wire)
                        throw new Exception("ordinary graph wire");
                    var copy = global::System.Text.Xml.XmlSerializer.Deserialize<Model>(wire, options, info)!;
                    if(copy.First.Value != 1 || copy.Second.Value != 2 || copy.Items.Count != 1 || copy.Items[0].Value != 3 ||
                       copy.Head!.Value != 5 || copy.Head.Next != null || global::System.Text.Xml.XmlSerializer.Serialize(copy, options, info) != wire)
                        throw new Exception("ordinary graph read/rewrite");
                    return "ok";
                }
            }
            """;
        var (accepted, generated) = Generate(positive);
        Assert.Empty(generated.Diagnostics); Assert.Null(Assert.Single(generated.Results).Exception);
        var source = Assert.Single(Assert.Single(generated.Results).GeneratedSources).SourceText.ToString();
        Assert.Contains("new global::System.Collections.Generic.List<global::Derived>();", source, StringComparison.Ordinal);
        Assert.DoesNotContain("new global::System.Collections.Generic.List<global::Node>();", source, StringComparison.Ordinal);
        var (output, run) = GenerateSources(accepted.SyntaxTrees.First().GetText().ToString() + consumer);
        Assert.Empty(run.Diagnostics); Assert.Equal("ok", EmitHintConsumer(output));
    }

    [Fact]
    public void Collection_dependencies_do_not_bind_context_nameof_members()
    {
        const string models = """
            public enum Number { Seven = 7, Eight = 8, Nine = 9 }
            [XmlRoot("wire")] public class Model {
                public IList<Number> Items { get; set; } = null!;
                public IDictionary<string, Number> Map { get; set; } = null!;
            }
            """;
        const string consumer = """
            public static class Consumer {
                public static string Run() {
                    var c = __CONTEXT__.Default; var info = c.__INFO__;
                    __CHECK__
                    if(info.Type != typeof(Model) || info.CreateObject!().GetType() != typeof(Model) || info.Properties.Count != 2 ||
                        !ReferenceEquals(info, c.GetTypeInfo(typeof(Model)))) throw new Exception("metadata/factory");
                    var field = typeof(__CONTEXT__).GetFields(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)
                        .Single(f => f.FieldType == typeof(Lazy<global::System.Text.Xml.Serialization.Metadata.XmlTypeInfo<Model>>));
                    var dependencies = field.GetCustomAttributesData().Where(a => a.AttributeType == typeof(System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute)).ToArray();
                    var helper = dependencies.Single(a => a.ConstructorArguments.Count == 1);
                    var constructors = dependencies.Where(a => a.ConstructorArguments.Count == 2).ToArray();
                    if(dependencies.Length != 3 || (string?)helper.ConstructorArguments[0].Value != field.Name + "Collections" ||
                        constructors.Length != 2 || constructors.Any(a => (int)a.ConstructorArguments[0].Value! !=
                            (int)System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicParameterlessConstructor) ||
                        !constructors.Select(a => (Type)a.ConstructorArguments[1].Value!).ToHashSet().SetEquals(
                            new[] { typeof(List<Number>), typeof(Dictionary<string, Number>) })) throw new Exception("dependency identity");
                    var options = new global::System.Text.Xml.XmlSerializerOptions { TypeInfoResolver = c };
                    const string wire = "<wire><Items><Item>Seven</Item><Item>Eight</Item></Items><Map><Entry key=\"key\"><Value>Nine</Value></Entry></Map></wire>";
                    const string empty = "<wire><Items /><Map /></wire>";
                    var model = global::System.Text.Xml.XmlSerializer.Deserialize<Model>(wire, options, info)!;
                    if(model.Items.GetType() != typeof(List<Number>) || model.Map.GetType() != typeof(Dictionary<string, Number>) ||
                        !model.Items.SequenceEqual(new[] { Number.Seven, Number.Eight }) || model.Map.Count != 1 || model.Map["key"] != Number.Nine ||
                        global::System.Text.Xml.XmlSerializer.Serialize(model, options, info) != wire) throw new Exception("populated graph");
                    var cleared = global::System.Text.Xml.XmlSerializer.Deserialize<Model>(empty, options, info)!;
                    if(cleared.Items.Count != 0 || cleared.Map.Count != 0 ||
                        global::System.Text.Xml.XmlSerializer.Serialize(cleared, options, info) != empty) throw new Exception("empty graph");
                    __CHECK__
                    return "ok";
                }
            }
            """;
        var cases = new[] {
            (Context: "Context", Info: "Model", Members: "", Check: ""),
            (Context: "Context", Info: "Model", Members: "public static string nameof(Action value) => throw new Exception(\"unexpected method\");", Check: ""),
            (Context: "Context", Info: "Model", Members: "public static int nameof = 901;", Check: "if(Context.nameof != 901) throw new Exception(\"static field\");"),
            (Context: "Context", Info: "Model", Members: "public int nameof = 901;", Check: "if(c.nameof != 901) throw new Exception(\"instance field\");"),
            (Context: "Context", Info: "Model", Members: "public static int nameof { get => throw new Exception(\"unexpected getter\"); }", Check: ""),
            (Context: "Context", Info: "Model", Members: "public class nameof {}", Check: "if(typeof(Context.nameof).DeclaringType != typeof(Context)) throw new Exception(\"nested type\");"),
            (Context: "Context", Info: "nameof", Members: "", Check: ""),
            (Context: "nameof", Info: "Model", Members: "", Check: "")
        };
        foreach (var item in cases)
        {
            // CS8981 only concerns lowercase user type names, not generated dependency binding.
            string source = "#nullable enable\n#pragma warning disable CS8981\nusing System; using System.Linq; using System.Collections.Generic; using System.Text.Xml.Serialization; " + models +
                "[XmlSerializable(typeof(Model), TypeInfoPropertyName=\"" + item.Info + "\")] public partial class " + item.Context + " : XmlSerializerContext { " + item.Members + " }" +
                consumer.Replace("__CONTEXT__", item.Context).Replace("__INFO__", item.Info).Replace("__CHECK__", item.Check);
            var (output, run) = GenerateSources(source);
            Assert.Empty(run.Diagnostics); var result = Assert.Single(run.Results); Assert.Null(result.Exception);
            Assert.Empty(result.Diagnostics);
            var tree = Assert.Single(result.GeneratedSources).SyntaxTree;
            var syntax = tree.GetRoot(); var semantic = output.GetSemanticModel(tree);
            var field = Assert.Single(syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.FieldDeclarationSyntax>(),
                f => string.Equals(f.Declaration.Variables.Single().Identifier.ValueText, "__xmlInfo0", StringComparison.Ordinal));
            var root = Assert.Single(field.AttributeLists.SelectMany(a => a.Attributes), a => a.ArgumentList!.Arguments.Count == 1);
            var literal = Assert.IsType<Microsoft.CodeAnalysis.CSharp.Syntax.LiteralExpressionSyntax>(root.ArgumentList!.Arguments.Single().Expression);
            Assert.True(literal.IsKind(SyntaxKind.StringLiteralExpression));
            Assert.Equal("__xmlInfo0Collections", literal.Token.ValueText);
            Assert.Equal("__xmlInfo0Collections", semantic.GetConstantValue(literal).Value);
            Assert.Single(syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax>(), m => string.Equals(m.Identifier.ValueText, "__xmlInfo0Collections", StringComparison.Ordinal));
            Assert.DoesNotContain(syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.IdentifierNameSyntax>(), n => string.Equals(n.Identifier.ValueText, "__xmlInfo0Collections", StringComparison.Ordinal));
            Assert.Equal("ok", EmitHintConsumer(output));
        }
    }

    [Fact]
    public void Collection_constructor_helpers_do_not_bind_context_underscore_members()
    {
        const string models = """
            public enum Number { Seven = 7, Eight = 8, Nine = 9 }
            [XmlRoot("wire")] public class Model {
                public IList<Number> Items { get; set; } = null!;
                public IDictionary<string, Number> Map { get; set; } = null!;
            }
            """;
        const string consumer = """
            public static class Consumer {
                public static string Run() {
                    var c = __CONTEXT__.Default; var info = c.__INFO__;
                    __CHECK__
                    if(info.Type != typeof(Model) || info.CreateObject!().GetType() != typeof(Model) || info.Properties.Count != 2) throw new Exception("model/factory");
                    var options = new global::System.Text.Xml.XmlSerializerOptions { TypeInfoResolver = c };
                    const string wire = "<wire><Items><Item>Seven</Item><Item>Eight</Item></Items><Map><Entry key=\"key\"><Value>Nine</Value></Entry></Map></wire>";
                    const string empty = "<wire><Items /><Map /></wire>";
                    var model = global::System.Text.Xml.XmlSerializer.Deserialize<Model>(wire, options, info)!;
                    if(model.Items.GetType() != typeof(List<Number>) || model.Map.GetType() != typeof(Dictionary<string, Number>) ||
                        !model.Items.SequenceEqual(new[] { Number.Seven, Number.Eight }) || model.Map.Count != 1 || model.Map["key"] != Number.Nine ||
                        global::System.Text.Xml.XmlSerializer.Serialize(model, options, info) != wire) throw new Exception("populated graph");
                    var cleared = global::System.Text.Xml.XmlSerializer.Deserialize<Model>(empty, options, info)!;
                    if(cleared.Items.GetType() != typeof(List<Number>) || cleared.Map.GetType() != typeof(Dictionary<string, Number>) ||
                        cleared.Items.Count != 0 || cleared.Map.Count != 0 || global::System.Text.Xml.XmlSerializer.Serialize(cleared, options, info) != empty) throw new Exception("empty graph");
                    if(!ReferenceEquals(info, c.GetTypeInfo(typeof(Model)))) throw new Exception("metadata identity");
                    __CHECK__
                    return "ok";
                }
            }
            """;
        var cases = new[] {
            (Context: "Context", Info: "Model", Members: "public static int _ = 901;", Check: "if(Context._ != 901) throw new Exception(\"static field\");"),
            (Context: "Context", Info: "Model", Members: "public int _ = 901;", Check: "if(c._ != 901) throw new Exception(\"instance field\");"),
            (Context: "Context", Info: "Model", Members: "public static int _ { get => throw new Exception(\"unexpected getter\"); set => throw new Exception(\"unexpected setter\"); }", Check: ""),
            (Context: "Context", Info: "Model", Members: "public static int _(int value) => value;", Check: "if(Context._(901) != 901) throw new Exception(\"method\");"),
            (Context: "Context", Info: "Model", Members: "public const int _ = 901;", Check: "if(Context._.ToString(global::System.Globalization.CultureInfo.InvariantCulture) != \"901\") throw new Exception(\"constant\");"),
            (Context: "Context", Info: "Model", Members: "public class _ {}", Check: "if(typeof(Context._).DeclaringType != typeof(Context)) throw new Exception(\"nested type\");"),
            (Context: "Context", Info: "_", Members: "", Check: ""),
            (Context: "_", Info: "Model", Members: "", Check: ""),
            (Context: "Context", Info: "Model", Members: "public static readonly object Token = new(); public static object _ = Token;", Check: "if(!ReferenceEquals(Context._, Context.Token)) throw new Exception(\"object sentinel\");")
        };
        foreach (var item in cases)
        {
            string source = "using System; using System.Linq; using System.Collections.Generic; using System.Text.Xml.Serialization; " + models +
                "[XmlSerializable(typeof(Model), TypeInfoPropertyName=\"" + item.Info + "\")] public partial class " + item.Context + " : XmlSerializerContext { " + item.Members + " }" +
                consumer.Replace("__CONTEXT__", item.Context).Replace("__INFO__", item.Info).Replace("__CHECK__", item.Check);
            var (output, run) = GenerateSources(source);
            Assert.Empty(run.Diagnostics); var result = Assert.Single(run.Results); Assert.Null(result.Exception);
            var tree = Assert.Single(result.GeneratedSources).SyntaxTree;
            var syntax = tree.GetRoot(); var model = output.GetSemanticModel(tree);
            var helper = Assert.Single(syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax>(), m => string.Equals(m.Identifier.ValueText, "__xmlInfo0Collections", StringComparison.Ordinal));
            Assert.Equal(new[] { SyntaxKind.PrivateKeyword, SyntaxKind.StaticKeyword }, helper.Modifiers.Select(m => m.Kind()));
            Assert.Equal("void", helper.ReturnType.ToString()); Assert.Empty(helper.ParameterList.Parameters); Assert.Null(helper.ExpressionBody);
            var types = helper.Body!.Statements.Select(s =>
            {
                var creation = Assert.IsType<Microsoft.CodeAnalysis.CSharp.Syntax.ObjectCreationExpressionSyntax>(Assert.IsType<Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionStatementSyntax>(s).Expression);
                Assert.Empty(creation.ArgumentList!.Arguments); Assert.Null(creation.Initializer);
                var constructor = Assert.IsAssignableFrom<IMethodSymbol>(model.GetSymbolInfo(creation).Symbol);
                Assert.Equal(MethodKind.Constructor, constructor.MethodKind); Assert.Equal(Accessibility.Public, constructor.DeclaredAccessibility);
                return creation.Type.ToString();
            });
            Assert.Equal(new[] { "global::System.Collections.Generic.Dictionary<string, global::Number>", "global::System.Collections.Generic.List<global::Number>" }, types, StringComparer.Ordinal);
            Assert.DoesNotContain(syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.IdentifierNameSyntax>(), n => string.Equals(n.Identifier.ValueText, "__xmlInfo0Collections", StringComparison.Ordinal));
            Assert.Equal("ok", EmitHintConsumer(output));
        }
    }

    [Fact]
    public void Collection_constructor_dependencies_are_exact_per_model()
    {
        var (output, run) = Generate("""
            using System.Linq;
            public class @event
            {
                public IList<Leaf> Interfaces { get; set; } = null!;
                public ICollection<Leaf> Collection { get; set; } = null!;
                public IEnumerable<Leaf> Enumerable { get; set; } = null!;
                public IReadOnlyList<Leaf> ReadOnlyList { get; set; } = null!;
                public IReadOnlyCollection<Leaf> ReadOnlyCollection { get; set; } = null!;
                public List<Leaf> Items { get; set; } = null!;
                public List<Leaf?> NullableItems { get; set; } = null!;
                public Dictionary<string, Leaf> Map { get; set; } = null!;
                public IDictionary<string, Leaf> MapInterface { get; set; } = null!;
                public IDictionary<string, string?> TextMap { get; set; } = null!;
                public List<List<Leaf>> Nested { get; set; } = null!;
                public List<IDictionary<string, Leaf>> NestedInterface { get; set; } = null!;
                public List<Leaf[]> Arrays { get; set; } = null!;
                public List<Leaf>[] ArrayOfLists { get; set; } = null!;
                public Leaf[] Objects { get; set; } = null!;
                public List<int?> NullableValues { get; set; } = null!;
                public List<string?> NullableText { get; set; } = null!;
                public Other? Child { get; set; }
                [XmlIgnore] public HashSet<decimal> Ignored { get; set; } = null!;
                public static List<double> Static { get; set; } = null!;
                public List<double> this[int i] { get => null!; set { } }
                public List<double> HiddenGetter { private get; set; } = null!;
            }
            public class Other
            {
                public Dictionary<string, int> Values { get; set; } = null!;
                public Other? Next { get; set; }
                public @event? Parent { get; set; }
            }
            public class Leaf { public byte[] Bytes { get; set; } = []; }
            public static class Consumer
            {
                public static string Run()
                {
                    var expected = new Dictionary<Type, Type[]>
                    {
                        [typeof(@event)] = [typeof(Dictionary<string, Leaf>), typeof(Dictionary<string, string>),
                            typeof(List<Leaf>), typeof(List<Leaf[]>), typeof(List<List<Leaf>>),
                            typeof(List<IDictionary<string, Leaf>>), typeof(List<int?>), typeof(List<string>)],
                        [typeof(Leaf)] = [],
                        [typeof(Other)] = [typeof(Dictionary<string, int>)]
                    };
                    var fields = typeof(Context).GetFields(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
                        .Where(f => f.Name != "__xmlInfoDefault").ToArray();
                    if (fields.Length != expected.Count) throw new Exception("metadata field count");
                    foreach (var field in fields)
                    {
                        var model = field.FieldType.GetGenericArguments()[0].GetGenericArguments()[0];
                        var attrs = field.GetCustomAttributesData()
                            .Where(a => a.AttributeType == typeof(System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute)).ToArray();
                        var constructors = attrs.Where(a => a.ConstructorArguments.Count == 2).ToArray();
                        var roots = attrs.Where(a => a.ConstructorArguments.Count == 1).ToArray();
                        if (attrs.Length != constructors.Length + roots.Length || constructors.Any(a =>
                            (int)a.ConstructorArguments[0].Value! != (int)System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicParameterlessConstructor))
                            throw new Exception("broad dependency");
                        var types = constructors.Select(a => (Type)a.ConstructorArguments[1].Value!).ToArray();
                        if (types.Length != expected[model].Length || !types.ToHashSet().SetEquals(expected[model]))
                            throw new Exception("wrong dependencies: " + model);
                        string helperName = field.Name + "Collections";
                        var helper = typeof(Context).GetMethod(helperName, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
                        if (roots.Length != (types.Length == 0 ? 0 : 1) || (types.Length == 0 ? helper != null :
                            (string?)roots[0].ConstructorArguments[0].Value != helperName || helper == null ||
                            !helper.IsPrivate || !helper.IsStatic || helper.ReturnType != typeof(void) || helper.GetParameters().Length != 0))
                            throw new Exception("native constructor reference root");
                    }
                    return "ok";
                }
            }
            """, "@event");
        Assert.Empty(run.Diagnostics);
        var result = Assert.Single(run.Results); Assert.Null(result.Exception);
        Assert.Empty(result.Diagnostics);
        Assert.Empty(output.GetDiagnostics().Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning));
        var expected = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["event"] = ["global::System.Collections.Generic.Dictionary<string, global::Leaf>",
                "global::System.Collections.Generic.Dictionary<string, string>",
                "global::System.Collections.Generic.List<global::Leaf>",
                "global::System.Collections.Generic.List<global::Leaf[]>",
                "global::System.Collections.Generic.List<global::System.Collections.Generic.IDictionary<string, global::Leaf>>",
                "global::System.Collections.Generic.List<global::System.Collections.Generic.List<global::Leaf>>",
                "global::System.Collections.Generic.List<int?>", "global::System.Collections.Generic.List<string>"],
            ["Leaf"] = [],
            ["Other"] = ["global::System.Collections.Generic.Dictionary<string, int>"]
        };
        var tree = Assert.Single(result.GeneratedSources).SyntaxTree;
        var methods = tree.GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax>()
            .Where(m => m.Identifier.ValueText.StartsWith("__xmlInfo", StringComparison.Ordinal) && m.Identifier.ValueText.EndsWith("Collections", StringComparison.Ordinal)).ToArray();
        Assert.Equal(2, methods.Length);
        var fields = tree.GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.FieldDeclarationSyntax>()
            .Where(f => f.Declaration.Variables.Single().Identifier.ValueText.StartsWith("__xmlInfo", StringComparison.Ordinal) &&
                !string.Equals(f.Declaration.Variables.Single().Identifier.ValueText, "__xmlInfoDefault", StringComparison.Ordinal)).ToArray();
        Assert.Equal(expected.Count, fields.Length);
        foreach (var field in fields)
        {
            var symbol = (IFieldSymbol)output.GetSemanticModel(tree).GetDeclaredSymbol(field.Declaration.Variables.Single())!;
            var model = ((INamedTypeSymbol)((INamedTypeSymbol)symbol.Type).TypeArguments[0]).TypeArguments[0].Name;
            var attributes = field.AttributeLists.SelectMany(a => a.Attributes).ToArray();
            Assert.All(attributes, a => Assert.Equal("global::System.Diagnostics.CodeAnalysis.DynamicDependency", a.Name.ToString()));
            var constructors = attributes.Where(a => a.ArgumentList!.Arguments.Count == 2).ToArray();
            var roots = attributes.Where(a => a.ArgumentList!.Arguments.Count == 1).ToArray();
            Assert.Equal(attributes.Length, constructors.Length + roots.Length);
            var actual = constructors.Select(a => a.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>().Single().Type.ToString()).ToArray();
            Assert.Equal(expected[model].OrderBy(t => t, StringComparer.Ordinal), actual, StringComparer.Ordinal);
            string helperName = symbol.Name + "Collections";
            if (expected[model].Length == 0)
            {
                Assert.Empty(roots); Assert.DoesNotContain(methods, m => string.Equals(m.Identifier.ValueText, helperName, StringComparison.Ordinal)); continue;
            }
            var root = Assert.IsType<Microsoft.CodeAnalysis.CSharp.Syntax.LiteralExpressionSyntax>(Assert.Single(roots).ArgumentList!.Arguments.Single().Expression);
            Assert.True(root.IsKind(SyntaxKind.StringLiteralExpression)); Assert.Equal(helperName, root.Token.ValueText);
            Assert.Equal(helperName, output.GetSemanticModel(tree).GetConstantValue(root).Value);
            var method = Assert.Single(methods, m => string.Equals(m.Identifier.ValueText, helperName, StringComparison.Ordinal));
            Assert.Equal(new[] { SyntaxKind.PrivateKeyword, SyntaxKind.StaticKeyword }, method.Modifiers.Select(m => m.Kind()));
            Assert.Equal("void", method.ReturnType.ToString()); Assert.Empty(method.ParameterList.Parameters);
            Assert.Null(method.ExpressionBody);
            var creations = method.Body!.Statements.Select(s =>
            {
                var creation = Assert.IsType<Microsoft.CodeAnalysis.CSharp.Syntax.ObjectCreationExpressionSyntax>(Assert.IsType<Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionStatementSyntax>(s).Expression);
                Assert.Empty(creation.ArgumentList!.Arguments); Assert.Null(creation.Initializer); return creation.Type.ToString();
            });
            Assert.Equal(expected[model].OrderBy(t => t, StringComparer.Ordinal), creations, StringComparer.Ordinal);
            // A literal dependency name leaves no invocation, delegate or initializer reference.
            Assert.DoesNotContain(tree.GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.IdentifierNameSyntax>(), n => string.Equals(n.Identifier.ValueText, helperName, StringComparison.Ordinal));
        }
        Assert.Equal("ok", EmitHintConsumer(output));
        foreach (string unsupported in new[] { "Bag<int>", "Dictionary<int, string>" })
        {
            var (_, rejected) = Generate("public class Bag<T> : List<T> {} public class Model { public " + unsupported + " Values { get; set; } = null!; }");
            Assert.Contains(rejected.Diagnostics, d => string.Equals(d.Id, "STXG002", StringComparison.Ordinal) && d.Severity == DiagnosticSeverity.Error);
            Assert.Null(Assert.Single(rejected.Results).Exception);
            Assert.Empty(Assert.Single(rejected.Results).GeneratedSources);
        }
        foreach (string member in new[] { "private static void __xmlInfo0Collections() {}", "public int __xmlInfo0Collections;", "public class __xmlInfo0Collections {}" })
        {
            var (_, rejected) = GenerateSources("using System.Collections.Generic; using System.Text.Xml.Serialization; public class Model { public List<int> Values { get; set; } = null!; } [XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext { " + member + " }");
            var error = Assert.Single(rejected.Diagnostics); Assert.Equal("STXG003", error.Id);
            Assert.Equal("Context 'Context' already declares reserved generated member '__xmlInfo0Collections'.", error.GetMessage(System.Globalization.CultureInfo.InvariantCulture));
            Assert.Null(Assert.Single(rejected.Results).Exception); Assert.Empty(Assert.Single(rejected.Results).GeneratedSources);
        }
        var (_, nameCollision) = Generate("public class Model { public List<int> Values { get; set; } = null!; }", "Model", "public partial class __xmlInfo0Collections : XmlSerializerContext");
        Assert.Equal("STXG003", Assert.Single(nameCollision.Diagnostics).Id); Assert.Empty(Assert.Single(nameCollision.Results).GeneratedSources);
        var (empty, allowed) = GenerateSources("using System.Text.Xml.Serialization; public class Model {} [XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext { private static void __xmlInfo0Collections() {} } public static class Consumer { public static string Run() => new Context().Model.RootName.Name; }");
        Assert.Empty(allowed.Diagnostics); Assert.Equal("Model", EmitHintConsumer(empty));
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
    [InlineData("public class Model { public int Value { get; private init; } }")]
    [InlineData("public class Model { public required string Value { get; set; } }")]
    [InlineData("public class Model { public required string Value; }")]
    [InlineData("public class Model { [XmlText] public List<int> Value { get; set; } = new(); }")]
    [InlineData("public class Model { [XmlAttribute(\"nil\", Namespace=\"http://www.w3.org/2001/XMLSchema-instance\")] public bool Nil { get; set; } }")]
    [InlineData("public class Model { [XmlElement(\"a:b\")] public string Name { get; set; } = \"\"; }")]
    [InlineData("public class Model { public byte[,] Value { get; set; } = new byte[1,1]; }")]
    [InlineData("public class Model { public Dictionary<int,string> Value { get; set; } = new(); }")]
    [InlineData("public class Model { [XmlElement(\"a\")] public int A { get; set; } [XmlElement(\"a\")] public int B { get; set; } }")]
    [InlineData("public class Model { [XmlElement(\"a\"),XmlAttribute(\"b\")] public int A { get; set; } }")]
    [InlineData("[XmlRoot(\"root\", Namespace=\"http://www.w3.org/2000/xmlns/\")] public class Model { }")]
    public void Unsupported_models_report_actionable_diagnostic(string model)
    {
        var (_, run) = Generate(model);
        Assert.Contains(run.Diagnostics, d => string.Equals(d.Id, "STXG002", StringComparison.Ordinal) && d.Severity == DiagnosticSeverity.Error);
        Assert.Empty(Assert.Single(run.Results).GeneratedSources);
    }

    [Fact]
    public void Error_obsolete_generated_property_access_is_rejected()
    {
        const string hard = "[Obsolete(\"hard\", true)]";
        const string reason = "property 'Value' requires generated access not marked Obsolete(error: true)";
        static string Property(string property = "", string getter = "", string setter = "", string setterAccess = "") =>
            property + " public int Value { " + getter + " get => storage; " + setter + " " + setterAccess + " set => storage = value; }";
        static string Model(string members) => "[XmlRoot(\"wire\")] public class Model { protected int storage = 7; public int Stored() => storage; " + members + " }";
        static string Derived(string members, string baseMembers) =>
            "public class Base { protected int storage = 7; public int Stored() => storage; " + baseMembers + " } [XmlRoot(\"wire\")] public class Model : Base { " + members + " }";
        static void Reject(string source, params string[] messages)
        {
            var (output, run) = Generate(source);
            Assert.Null(Assert.Single(run.Results).Exception); Assert.Empty(Assert.Single(run.Results).GeneratedSources);
            Assert.All(run.Diagnostics, d =>
            {
                Assert.Equal("STXG002", d.Id); Assert.Equal(DiagnosticSeverity.Error, d.Severity);
                Assert.Equal("System.Text.Xml", d.Descriptor.Category); Assert.True(d.Location.IsInSource);
                string text = d.Location.SourceTree!.GetText().ToString(), name = text.Substring(d.Location.SourceSpan.Start, d.Location.SourceSpan.Length);
                Assert.Equal(text.IndexOf("public class " + name, StringComparison.Ordinal) + "public class ".Length, d.Location.SourceSpan.Start);
            });
            Assert.Equal(messages.OrderBy(m => m, StringComparer.Ordinal), run.Diagnostics.Select(d => d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)).OrderBy(m => m, StringComparer.Ordinal));
            Assert.Equal(new[] { "CS0534" }, output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), StringComparer.Ordinal);
            Assert.All(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning), d =>
            { Assert.Equal("CS0672", d.Id); Assert.Equal(output.SyntaxTrees.First(), d.Location.SourceTree); });
            using var pe = new MemoryStream(); var emitted = output.Emit(pe);
            Assert.False(emitted.Success); Assert.Equal(0, pe.Length);
            Assert.Equal(new[] { "CS0534" }, emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), StringComparer.Ordinal);
        }
        string message = "Type 'Model' is unsupported: " + reason;
        foreach (string member in new[] { Property(hard), Property(getter: hard), Property(setter: hard),
            Property("[Obsolete(\"soft\", false)]", hard), Property("[Obsolete(\"soft\", false)]", setter: hard),
            Property("[Obsolete(\"\", true)]") }) Reject(Model(member), message);
        Reject(Derived("", Property(hard)), message);
        Reject(Derived("public override int Value { get => storage; set => storage = value; }", hard + " public virtual int Value { get => storage; set => storage = value; }"), message);
        Reject(Derived("public override int Value { get => storage; set => storage = value; }", "public virtual int Value { " + hard + " get => storage; set => storage = value; }"), message);
        Reject(Derived("public override int Value { get => storage; set => storage = value; }", "public virtual int Value { get => storage; " + hard + " set => storage = value; }"), message);
        Reject("public class GenericBase<T> { " + hard + " public T Value { get; set; } = default!; } public class Model : GenericBase<int> { }", message);
        Reject("public class Base { " + hard + " public virtual int Value { get; set; } } public class Middle : Base { public override int Value { get; set; } } public class Model : Middle { public override int Value { get; set; } }", message);
        foreach (string shape in new[] { "Bad?", "List<Bad>", "Dictionary<string, Bad>", "Bad[]" })
        {
            string bad = "public class Bad { " + hard + " public int Value { get; set; } }";
            Reject(bad + "public class Model { public " + shape + " Child { get; set; } = default!; }",
                "Type '" + (string.Equals(shape, "Bad?", StringComparison.Ordinal) ? "Bad?" : "Bad") + "' is unsupported: " + reason,
                "Type 'Model' is unsupported: property 'Child': ");
        }
        Reject("public class Model { public Model(int unused) {} " + hard + " public int Value { get; set; } }", "Type 'Model' is unsupported: a public parameterless constructor is required");
        Reject("public class Model { public required int Needed { get; set; } " + hard + " public int Value { get; set; } }", "Type 'Model' is unsupported: required member 'Needed' prevents generated construction");
        Reject(Model("[XmlIgnore, XmlRequired] " + Property(hard)), "Type 'Model' is unsupported: property 'Value' has conflicting XmlIgnore and XmlRequired attributes");
        Reject("public class Model { [XmlConstructor] public Model() {} " + hard + " public int Value { get; init; } }", "Type 'Model' is unsupported: property 'Value' is init-only");

        const string consumer = """
            public static class Consumer {
                static string Wire(int n) => "<wire><Value>" + n + "</Value></wire>";
                public static string Run() {
                    var c = Context.Default; var info = c.Model;
                    if(info.Type != typeof(Model) || info.CreateObject!().GetType() != typeof(Model) || info.Properties.Count != 1) throw new Exception("model/factory/selection");
                    var p = info.Properties[0]; var model = new Model();
                    if(p.PropertyType != typeof(int) || p.Name != "Value" || (int)p.Get(model)! != 7 || model.Stored() != 7) throw new Exception("getter");
                    if(p.Set is not null) { p.Set(model, 23); if(model.Stored() != 23) throw new Exception("setter"); }
                    var options = new global::System.Text.Xml.XmlSerializerOptions { TypeInfoResolver = c };
                    string xml = global::System.Text.Xml.XmlSerializer.Serialize(model, options, info);
                    if(xml != Wire(model.Stored())) throw new Exception("wire");
                    if(p.Set is not null) {
                        var copy = global::System.Text.Xml.XmlSerializer.Deserialize<Model>(Wire(31), options, info)!;
                        if(copy.Stored() != 31 || global::System.Text.Xml.XmlSerializer.Serialize(copy, options, info) != Wire(31)) throw new Exception("read/rewrite");
                    }
                    return "ok";
                }
            }
            """;
        var positives = new[] {
            (Source: Model(Property("[Obsolete(\"soft\", false)]")), Warning: "CS0618", Count: 2),
            (Source: Model(Property("[Obsolete]")), Warning: "CS0612", Count: 2),
            (Source: Model(Property("[Obsolete(null, true)]")), Warning: "CS0612", Count: 2),
            (Source: Model(Property(getter: "[Obsolete(\"soft\", false)]")), Warning: "CS0618", Count: 1),
            (Source: Model(Property(setter: "[Obsolete(\"soft\", false)]")), Warning: "CS0618", Count: 1),
            (Source: Model(Property(getter: "[Obsolete(null, true)]")), Warning: "CS0612", Count: 1),
            (Source: Model(Property(setter: "[Obsolete(null, true)]")), Warning: "CS0612", Count: 1),
            (Source: Derived(hard + " public override int Value { get => storage; set => storage = value; }", "public virtual int Value { get => storage; set => storage = value; }"), Warning: "CS0809", Count: 1),
            (Source: Derived("public override int Value { " + hard + " get => storage; set => storage = value; }", "public virtual int Value { get => storage; set => storage = value; }"), Warning: "CS0809", Count: 1),
            (Source: Derived("public override int Value { get => storage; " + hard + " set => storage = value; }", "public virtual int Value { get => storage; set => storage = value; }"), Warning: "CS0809", Count: 1),
            (Source: Derived("public new int Value { get => storage; set => storage = value; }", Property(hard)), Warning: (string?)null, Count: 0),
            (Source: Model(Property(setter: hard, setterAccess: "private")), Warning: (string?)null, Count: 0),
            (Source: Model(Property(setter: hard, setterAccess: "protected")), Warning: (string?)null, Count: 0),
            (Source: Model(Property(setter: hard, setterAccess: "internal")), Warning: (string?)null, Count: 0),
            (Source: Model("[XmlElement(\"Value\")] public int Kept { get => storage; set => storage = value; } [XmlIgnore] " + hard + " public int Value { get; init; }"), Warning: (string?)null, Count: 0),
            (Source: Model("[XmlElement(\"Value\")] public int Kept { get => storage; set => storage = value; } " + hard + " public static int Value { get; set; }"), Warning: (string?)null, Count: 0),
            (Source: Model("[XmlElement(\"Value\")] public int Kept { get => storage; set => storage = value; } " + hard + " public int this[int index] { get => 0; set {} }"), Warning: (string?)null, Count: 0),
            (Source: Model("[XmlElement(\"Value\")] public int Kept { get => storage; set => storage = value; } " + hard + " public int Value { private get; set; }"), Warning: (string?)null, Count: 0)
        };
        foreach (var item in positives)
        {
            var (output, run) = Generate(item.Source + consumer);
            Assert.Empty(run.Diagnostics); Assert.Null(Assert.Single(run.Results).Exception); Assert.Single(Assert.Single(run.Results).GeneratedSources);
            var warnings = output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning).ToArray();
            Assert.DoesNotContain(output.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
            Assert.All(warnings, d => Assert.Equal(item.Warning, d.Id));
            Assert.Equal(item.Count, warnings.Length);
            Assert.Equal("ok", EmitHintConsumer(output, item.Warning, expectedWarningCount: warnings.Length));
            if (item.Warning is not null)
            {
                var strict = output.WithOptions(((CSharpCompilationOptions)output.Options).WithGeneralDiagnosticOption(ReportDiagnostic.Error));
                using var pe = new MemoryStream(); var emitted = strict.Emit(pe);
                Assert.False(emitted.Success); Assert.Equal(0, pe.Length);
                Assert.All(emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error), d => Assert.Equal(item.Warning, d.Id));
            }
        }
    }

    [Theory]
    [InlineData("direct")]
    [InlineData("property")]
    [InlineData("list")]
    [InlineData("dictionary")]
    public void Error_obsolete_model_constructor_is_rejected_before_generation(string shape)
    {
        string root = shape switch
        {
            "direct" => "",
            "property" => "public class Model { public Bad? Value { get; set; } }",
            "list" => "public class Model { public List<Bad> Value { get; set; } = []; }",
            "dictionary" => "public class Model { public Dictionary<string, Bad> Value { get; set; } = []; }",
            _ => throw new ArgumentOutOfRangeException(nameof(shape))
        };
        var (output, run) = Generate("public class Bad { [Obsolete(\"not callable\", true)] public Bad() {} }\n" + root, root.Length == 0 ? "Bad" : "Model");
        const string bad = "Type 'Bad' is unsupported: a public parameterless constructor not marked Obsolete(error: true) is required";
        const string badNullable = "Type 'Bad?' is unsupported: a public parameterless constructor not marked Obsolete(error: true) is required";
        var expected = root.Length == 0 ? new[] { ("Bad", bad) } : new[] { ("Bad", string.Equals(shape, "property", StringComparison.Ordinal) ? badNullable : bad), ("Model", "Type 'Model' is unsupported: property 'Value': ") };
        Assert.All(run.Diagnostics, d =>
        {
            Assert.Equal("STXG002", d.Id); Assert.Equal(DiagnosticSeverity.Error, d.Severity);
            Assert.Equal("System.Text.Xml", d.Descriptor.Category); Assert.True(d.Location.IsInSource);
            string text = d.Location.SourceTree!.GetText().ToString(), name = text.Substring(d.Location.SourceSpan.Start, d.Location.SourceSpan.Length);
            Assert.Equal(text.IndexOf("public class " + name, StringComparison.Ordinal) + "public class ".Length, d.Location.SourceSpan.Start);
        });
        Assert.Equal(expected, run.Diagnostics.Select(d => (Name: d.Location.SourceTree!.GetText().ToString(d.Location.SourceSpan), Message: d.GetMessage(System.Globalization.CultureInfo.InvariantCulture))).OrderBy(v => v.Name, StringComparer.Ordinal).ToArray());
        Assert.Null(Assert.Single(run.Results).Exception); Assert.Empty(Assert.Single(run.Results).GeneratedSources);
        Assert.Equal(new[] { "CS0534" }, output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id).ToArray());
        Assert.Empty(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning));
        using var pe = new MemoryStream(); var emitted = output.Emit(pe);
        Assert.False(emitted.Success); Assert.Equal(0, pe.Length);
        Assert.Equal(new[] { "CS0534" }, emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id).ToArray());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Warning_only_or_unrelated_obsolete_constructors_remain_callable(bool warningOnly)
    {
        string constructor = warningOnly ? "[Obsolete(\"soft\", false)] public Model() { Calls++; }" :
            "public Model() { Calls++; } [Obsolete(\"not callable\", true)] public Model(int unused) { Other++; }";
        var (output, run) = Generate($$"""
            [XmlRoot("wire")] public class Model {
                public static int Calls, Other;
                {{constructor}}
                public int Value { get; set; }
            }
            public static class Consumer {
                public static string Run() {
                    var context = Context.Default;
                    var model = (Model)context.Model.CreateObject!(); model.Value = 7;
                    string xml = global::System.Text.Xml.XmlSerializer.Serialize(model, context);
                    var read = global::System.Text.Xml.XmlSerializer.Deserialize<Model>(xml, context)!;
                    if(read.Value != 7 || Model.Calls != 2 || Model.Other != 0) throw new Exception("constructor route");
                    return xml;
                }
            }
            """);
        Assert.Empty(run.Diagnostics); Assert.Null(Assert.Single(run.Results).Exception);
        Assert.Single(Assert.Single(run.Results).GeneratedSources);
        Assert.Equal("<wire><Value>7</Value></wire>", EmitHintConsumer(output, warningOnly ? "CS0618" : null));
    }


    [Fact]
    public void Nullable_URI_scalar_classification_preserves_emitted_annotations()
    {
        const string preamble = "#nullable enable\nusing System;\nusing System.Collections.Generic;\nusing System.Text.Xml;\nusing System.Text.Xml.Serialization;\nusing System.Text.Xml.Serialization.Metadata;\nusing U = System.Uri;\n";
        const string registration = "[XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext { }\n";
        const string directConsumer = """
            public static class Consumer
            {
                public static string Run()
                {
                    var context = (XmlSerializerContext)typeof(Context).GetProperty("Default")!.GetValue(null)!;
                    var generated = (XmlTypeInfo<Model>)typeof(Context).GetProperty("Model")!.GetValue(context)!;
                    var reflected = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(Model))!;
                    if (context.GetTypeInfo(typeof(Uri)) is not null || generated.Properties.Count != 1 || reflected.Properties.Count != 1)
                        throw new Exception("Unexpected URI object contract or property count.");
                    var p = generated.Properties[0]; var q = reflected.Properties[0]; string kind = p.Kind.ToString();
                    if (generated.RootName.Name != "wire" || p.PropertyType != typeof(Uri) || kind != "__KIND__" ||
                        p.Name != "Value" || p.Name != q.Name || p.PropertyType != q.PropertyType || p.Kind != q.Kind ||
                        p.NamespaceUri != q.NamespaceUri || p.IsRequired != q.IsRequired || p.Order != q.Order || p.Set is null || q.Set is null)
                        throw new Exception("Generated/reflection URI metadata mismatch.");
                    var created = generated.CreateObject!();
                    p.Set(created, new Uri("factory", UriKind.Relative));
                    if (((Uri)p.Get(created)!).OriginalString != "factory") throw new Exception("Generated URI accessors.");
                    var generatedOptions = new XmlSerializerOptions { TypeInfoResolver = context };
                    foreach (var options in new[] { generatedOptions, new XmlSerializerOptions { TypeInfoResolver = new ReflectionXmlTypeInfoResolver() } })
                    {
                        foreach (string lexical in new[] { "part?a=1&b=2", "https://example.test/p?a=1&b=2" })
                        {
                            string escaped = lexical.Replace("&", "&amp;");
                            string wire = kind switch
                            {
                                "Element" => "<wire><Value>" + escaped + "</Value></wire>",
                                "Attribute" => "<wire Value=\"" + escaped + "\" />",
                                _ => "<wire>" + escaped + "</wire>"
                            };
                            var value = new Model { Value = new Uri(lexical, UriKind.RelativeOrAbsolute) };
                            if (XmlSerializer.Serialize(value, options) != wire) throw new Exception("URI exact wire.");
                            var read = XmlSerializer.Deserialize<Model>(wire, options)!;
                            if (read.Value!.OriginalString != lexical || XmlSerializer.Serialize(read, options) != wire)
                                throw new Exception("URI original-string/read/rewrite.");
                        }
                        var empty = new Model { Value = null! };
                        if (kind == "Text")
                        {
                            try { XmlSerializer.Serialize(empty, options); throw new Exception("Null URI Text accepted."); }
                            catch (System.Text.Xml.XmlProcessingException error) when (error.Message == "Null text 'Value' has no unambiguous XML representation; use an element member.") { }
                        }
                        else
                        {
                            string wire = XmlSerializer.Serialize(empty, options);
                            if (kind == "Attribute" && wire != "<wire />") throw new Exception("Null URI attribute not omitted.");
                            if (kind == "Element")
                            {
                                var node = System.Xml.Linq.XElement.Parse(wire).Element("Value")!;
                                if ((string?)node.Attribute(System.Xml.Linq.XName.Get("nil", "http://www.w3.org/2001/XMLSchema-instance")) != "true")
                                    throw new Exception("Null URI element lacks nil marker.");
                            }
                            if (XmlSerializer.Deserialize<Model>(wire, options)!.Value is not null) throw new Exception("Null URI roundtrip.");
                        }
                    }
                    if (kind == "Element" && XmlSerializer.Serialize(new Model { Value = null! },
                        new XmlSerializerOptions { TypeInfoResolver = context, IgnoreNullValues = true }) != "<wire />")
                        throw new Exception("Optional URI nil omission.");
                    return "nullable-uri";
                }
            }
            """;
        foreach (string kind in new[] { "Element", "Attribute", "Text" })
        foreach (bool nullable in new[] { false, true })
        {
            string marker = string.Equals(kind, "Text", StringComparison.Ordinal) ? "[XmlText]" : "[Xml" + kind + "(\"Value\")]";
            string source = preamble + "[XmlRoot(\"wire\")] public class Model { " + marker + " public U" +
                (nullable ? "?" : "") + " Value { get; set; } = null!; }\n" + registration + directConsumer.Replace("__KIND__", kind, StringComparison.Ordinal);
            var (output, run) = GenerateSources(source);
            Assert.Empty(run.Diagnostics); Assert.Null(Assert.Single(run.Results).Exception);
            var property = Assert.Single(output.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>());
            Assert.Equal(nullable ? NullableAnnotation.Annotated : NullableAnnotation.NotAnnotated, property.Type.NullableAnnotation);
            Assert.Equal(nullable ? "System.Uri?" : "System.Uri", property.Type.ToDisplayString());
            string generated = Assert.Single(Assert.Single(run.Results).GeneratedSources).SourceText.ToString();
            Assert.DoesNotContain("XmlTypeInfo<global::System.Uri", generated);
            Assert.Contains(nullable ? "(global::System.Uri?)v!" : "(global::System.Uri)v!", generated);
            Assert.Equal("nullable-uri", EmitHintConsumer(output));
        }
        {
            string source = preamble + "public class Base { [XmlAttribute(\"Value\")] public U? Value { get; set; } } " +
                "[XmlRoot(\"wire\")] public class Model : Base { }\n" + registration + directConsumer.Replace("__KIND__", "Attribute", StringComparison.Ordinal);
            var (output, run) = GenerateSources(source); Assert.Empty(run.Diagnostics); Assert.Null(Assert.Single(run.Results).Exception);
            string generated = Assert.Single(Assert.Single(run.Results).GeneratedSources).SourceText.ToString();
            Assert.Contains("((global::Base)o).Value = (global::System.Uri?)v!", generated);
            Assert.DoesNotContain("XmlTypeInfo<global::System.Uri", generated);
            Assert.Equal("nullable-uri", EmitHintConsumer(output));
        }
        {
            const string model = "[XmlRoot(\"wire\")] public class Model { public Uri?[] Array { get; set; } = []; public List<Uri?> Items { get; set; } = []; public Dictionary<string, Uri?> Map { get; set; } = []; }\n";
            const string consumer = """
                public static class Consumer
                {
                    public static string Run()
                    {
                        var context = (XmlSerializerContext)typeof(Context).GetProperty("Default")!.GetValue(null)!;
                        var info = (XmlTypeInfo<Model>)typeof(Context).GetProperty("Model")!.GetValue(context)!;
                        if (context.GetTypeInfo(typeof(Uri)) is not null || info.Properties.Count != 3) throw new Exception("URI graph metadata.");
                        const string wire = "<wire><Array><Item>relative</Item><Item xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" /></Array><Items><Item>https://example.test/?a=1&amp;b=2</Item></Items><Map><Entry key=\"key\"><Value>part</Value></Entry></Map></wire>";
                        foreach (var options in new[] { new XmlSerializerOptions { TypeInfoResolver = context },
                            new XmlSerializerOptions { TypeInfoResolver = new ReflectionXmlTypeInfoResolver() } })
                        {
                            var read = XmlSerializer.Deserialize<Model>(wire, options)!;
                            if (read.Array.Length != 2 || read.Array[0]!.OriginalString != "relative" || read.Array[1] is not null ||
                                read.Items.Count != 1 || read.Items[0]!.OriginalString != "https://example.test/?a=1&b=2" ||
                                read.Map.Count != 1 || read.Map["key"]!.OriginalString != "part" || XmlSerializer.Serialize(read, options) != wire)
                                throw new Exception("URI graph exact read-first/wire.");
                        }
                        return "nullable-uri";
                    }
                }
                """;
            var (output, run) = GenerateSources(preamble + model + registration + consumer);
            Assert.Empty(run.Diagnostics); Assert.Null(Assert.Single(run.Results).Exception);
            string generated = Assert.Single(Assert.Single(run.Results).GeneratedSources).SourceText.ToString();
            Assert.DoesNotContain("XmlTypeInfo<global::System.Uri", generated);
            Assert.Contains("(global::System.Uri?[])v!", generated);
            Assert.Contains("(global::System.Collections.Generic.List<global::System.Uri?>)v!", generated);
            Assert.Contains("new global::System.Collections.Generic.List<global::System.Uri>();", generated);
            Assert.Contains("new global::System.Collections.Generic.Dictionary<string, global::System.Uri>();", generated);
            Assert.Equal("nullable-uri", EmitHintConsumer(output));
        }
        {
            var (output, run) = GenerateSources(preamble + """
                namespace Other { public class Uri { public int Number { get; set; } } }
                [XmlRoot("wire")] public class Model { public Other.Uri? Value { get; set; } }
                """ + registration + """
                public static class Consumer { public static string Run() {
                    var context = Context.Default;
                    if (context.GetTypeInfo(typeof(Other.Uri)) is null) throw new Exception("Ordinary nullable class lost metadata.");
                    const string wire = "<wire><Value><Number>7</Number></Value></wire>";
                    var value = XmlSerializer.Deserialize<Model>(wire, context)!;
                    if (value.Value!.Number != 7 || XmlSerializer.Serialize(value, context) != wire) throw new Exception("Ordinary nullable class wire.");
                    return "nullable-uri";
                } }
                """);
            Assert.Empty(run.Diagnostics); Assert.Null(Assert.Single(run.Results).Exception);
            Assert.Equal("nullable-uri", EmitHintConsumer(output));
        }
        static void Reject(string model, string reason)
        {
            var (output, run) = Generate(model);
            var result = Assert.Single(run.Results); Assert.Null(result.Exception); Assert.Empty(result.GeneratedSources);
            var diagnostic = Assert.Single(run.Diagnostics);
            Assert.Equal("STXG002", diagnostic.Id); Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
            Assert.Equal("System.Text.Xml", diagnostic.Descriptor.Category);
            Assert.Equal("Type 'Model' is unsupported: " + reason, diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture));
            Assert.True(diagnostic.Location.IsInSource);
            string text = diagnostic.Location.SourceTree!.GetText().ToString();
            Assert.Equal("Model", text.Substring(diagnostic.Location.SourceSpan.Start, diagnostic.Location.SourceSpan.Length));
            Assert.Equal(text.IndexOf("public class Model", StringComparison.Ordinal) + "public class ".Length, diagnostic.Location.SourceSpan.Start);
            Assert.Equal(new[] { "CS0534" }, output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), StringComparer.Ordinal);
            Assert.Empty(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning));
            using var pe = new MemoryStream(); var emitted = output.Emit(pe);
            Assert.False(emitted.Success); Assert.Equal(0, pe.Length);
            Assert.Equal(new[] { "CS0534" }, emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), StringComparer.Ordinal);
        }
        foreach (string kind in new[] { "Attribute", "Text" })
            Reject("namespace Other { public class Uri { } } public class Model { [Xml" + kind + (string.Equals(kind, "Attribute", StringComparison.Ordinal) ? "(\"Value\")" : "") + "] public Other.Uri? Value { get; set; } }",
                "property 'Value' maps a non-scalar type as " + kind);
        Reject("public class Model { [XmlAttribute(\"Value\"), XmlElement(\"Value\")] public Uri? Value { get; set; } }", "property 'Value' has conflicting mapping attributes");
        Reject("public class Model { [XmlAttribute(\"a:b\")] public Uri? Value { get; set; } }", "property 'Value' has invalid XML name 'a:b'");
        Reject("public class Model { [XmlAttribute(\"xmlns\")] public Uri? Value { get; set; } }", "property 'Value' uses a reserved XML name or namespace");
        Reject("public class Model { [XmlAttribute(\"dup\")] public Uri? Value { get; set; } [XmlAttribute(\"dup\")] public Uri? Other { get; set; } }", "duplicate Attribute mapping '{}dup'");
        Reject("public class Model { [XmlText] public Uri? Value { get; set; } [XmlText] public Uri? Other { get; set; } }", "only one text-mapped property is supported");
        Reject("public class Model { [XmlText] public Uri? Value { get; set; } public int Other { get; set; } }", "text and element mappings cannot be combined");
        Reject("public class Model { private Model() { } public Uri? Value { get; set; } }", "a public parameterless constructor is required");
    }

    [Fact]
    public void Constructor_obsolete_null_messages_remain_warning_only()
    {
        string[] shapes = ["direct", "property", "list", "dictionary", "array"];
        string Root(string shape) => shape switch
        {
            "direct" => "",
            "property" => "[XmlRoot(\"outer\")] public class Model { public Bad? Value { get; set; } }",
            "list" => "[XmlRoot(\"outer\")] public class Model { public List<Bad> Value { get; set; } = null!; }",
            "dictionary" => "[XmlRoot(\"outer\")] public class Model { public Dictionary<string, Bad> Value { get; set; } = null!; }",
            "array" => "[XmlRoot(\"outer\")] public class Model { public Bad[] Value { get; set; } = null!; }",
            _ => throw new ArgumentOutOfRangeException(nameof(shape))
        };
        foreach (var (annotation, shape) in shapes.Select(s => ("[Obsolete(null, true)]", s)).Concat(new[]
        {
            ("[Obsolete((string?)null, true)]", "direct"), ("[Obsolete(null, false)]", "direct"),
            ("[Obsolete]", "direct"), ("[Obsolete(\"soft\", false)]", "direct")
        }))
        {
            string rootType = string.Equals(shape, "direct", StringComparison.Ordinal) ? "Bad" : "Model";
            string value = shape switch
            {
                "direct" => "", "property" => "root.Value = bad;",
                "list" => "root.Value = new List<Bad> { bad };",
                "dictionary" => "root.Value = new Dictionary<string, Bad> { [\"key\"] = bad };",
                _ => "root.Value = new[] { bad };"
            };
            string readValue = shape switch
            {
                "direct" => "read.Value", "property" => "read.Value!.Value",
                "dictionary" => "read.Value[\"key\"].Value", _ => "read.Value[0].Value"
            };
            string wire = shape switch
            {
                "direct" => "<wire><Value>7</Value></wire>",
                "property" => "<outer><Value><Value>7</Value></Value></outer>",
                "dictionary" => "<outer><Value><Entry key=\"key\"><Value><Value>7</Value></Value></Entry></Value></outer>",
                _ => "<outer><Value><Item><Value>7</Value></Item></Value></outer>"
            };
            var (output, run) = Generate($$"""
                [XmlRoot("wire")] public class Bad {
                    public static int Calls, Other;
                    {{annotation}} public Bad() { Calls++; }
                    [Obsolete("unused", true)] public Bad(int unused) { Other++; }
                    public int Value { get; set; }
                }
                {{Root(shape)}}
                public static class Consumer {
                    public static string Run() {
                        var context = Context.Default;
                        if(context.Bad.Type != typeof(Bad) || context.Bad.CreateObject == null ||
                           !object.ReferenceEquals(context.Bad, context.GetTypeInfo(typeof(Bad)))) throw new Exception("metadata");
                        var bad = (Bad)context.Bad.CreateObject!(); bad.Value = 7;
                        {{(string.Equals(shape, "direct", StringComparison.Ordinal) ? "var root = bad;" : "var root = (Model)context.Model.CreateObject!();")}}
                        {{value}}
                        string xml = global::System.Text.Xml.XmlSerializer.Serialize(root, context);
                        var read = global::System.Text.Xml.XmlSerializer.Deserialize<{{rootType}}>(xml, context)!;
                        if({{readValue}} != 7 || Bad.Calls != 2 || Bad.Other != 0 ||
                           global::System.Text.Xml.XmlSerializer.Serialize(read, context) != xml) throw new Exception("constructor graph");
                        return xml;
                    }
                }
                """, rootType);
            Positive(output, run, annotation.Contains("soft", StringComparison.Ordinal) ? "CS0618" : "CS0612", wire);
        }
        foreach (string access in new[] { "public", "private" })
            foreach (string annotation in new[] { "[Obsolete(null, true)]", "[Obsolete(null, false)]", "[Obsolete]", "[Obsolete(\"soft\", false)]" })
            {
                var (output, run) = GenerateSources($$"""
                    #nullable enable
                    using System; using System.Text.Xml; using System.Text.Xml.Serialization;
                    [XmlRoot("wire")] public class Model { public int Value { get; set; } }
                    [XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext {
                        public static int Calls;
                        {{annotation}} {{access}} Context() { Calls++; }
                    }
                    public static class Consumer {
                        public static string Run() {
                            var options = new XmlSerializerOptions(); var supplied = new Context(options);
                            if(Context.Calls != 0 || !object.ReferenceEquals(supplied.Options, options) || !options.IsReadOnly ||
                               !object.ReferenceEquals(options.TypeInfoResolver, supplied)) throw new Exception("options constructor");
                            var context = Context.Default;
                            if(Context.Calls != 1 || !object.ReferenceEquals(context, Context.Default) ||
                               !object.ReferenceEquals(context.Model, supplied.Model) ||
                               !object.ReferenceEquals(context.Model, context.GetTypeInfo(typeof(Model)))) throw new Exception("Default");
                            var model = (Model)context.Model.CreateObject!(); model.Value = 7;
                            string xml = XmlSerializer.Serialize(model, context);
                            var read = XmlSerializer.Deserialize<Model>(xml, context)!;
                            if(read.Value != 7 || Context.Calls != 1 || XmlSerializer.Serialize(read, context) != xml) throw new Exception("read");
                            return xml;
                        }
                    }
                    """);
                Positive(output, run, annotation.Contains("soft", StringComparison.Ordinal) ? "CS0618" : "CS0612", "<wire><Value>7</Value></wire>");
            }
        foreach (string shape in shapes)
        {
            var (output, run) = Generate("public class Bad { [Obsolete(\"\", true)] public Bad() {} }" + Root(shape), string.Equals(shape, "direct", StringComparison.Ordinal) ? "Bad" : "Model");
            string name = string.Equals(shape, "property", StringComparison.Ordinal) ? "Bad?" : "Bad";
            var expected = string.Equals(shape, "direct", StringComparison.Ordinal) ? new[] { ("Bad", $"Type '{name}' is unsupported: a public parameterless constructor not marked Obsolete(error: true) is required") } :
                new[] { ("Bad", $"Type '{name}' is unsupported: a public parameterless constructor not marked Obsolete(error: true) is required"), ("Model", "Type 'Model' is unsupported: property 'Value': ") };
            Rejected(output, run, "STXG002", expected);
        }
        var (hardOutput, hardRun) = Generate("public class Bad { [Obsolete(\"hard\", true)] public Bad() {} }", "Bad");
        Rejected(hardOutput, hardRun, "STXG002", [("Bad", "Type 'Bad' is unsupported: a public parameterless constructor not marked Obsolete(error: true) is required")]);
        foreach (string access in new[] { "public", "private" })
        {
            var (output, run) = GenerateSources("using System; using System.Text.Xml.Serialization; public class Model {} [XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext { [Obsolete(\"\", true)] " + access + " Context() {} }");
            Rejected(output, run, "STXG001", [("Context", "'Context' Default requires a zero-parameter constructor that satisfies required members and is not marked Obsolete(error: true).")]);
        }

        static void Positive(Compilation output, GeneratorDriverRunResult run, string warning, string wire)
        {
            Assert.Empty(run.Diagnostics); Assert.Null(Assert.Single(run.Results).Exception); Assert.Single(Assert.Single(run.Results).GeneratedSources);
            var diagnostic = Assert.Single(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning));
            Assert.Equal(warning, diagnostic.Id); Assert.EndsWith(".XmlSerializer.g.cs", diagnostic.Location.SourceTree!.FilePath);
            Assert.Equal(wire, EmitHintConsumer(output, warning));
            var strict = output.WithOptions(((CSharpCompilationOptions)output.Options).WithGeneralDiagnosticOption(ReportDiagnostic.Error));
            using var pe = new MemoryStream(); var emitted = strict.Emit(pe);
            Assert.False(emitted.Success); Assert.Equal(0, pe.Length);
            Assert.Equal(warning, Assert.Single(emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)).Id);
        }
        static void Rejected(Compilation output, GeneratorDriverRunResult run, string id, (string Name, string Message)[] expected)
        {
            Assert.Equal(expected, run.Diagnostics.Select(d => (Name: d.Location.SourceTree!.GetText().ToString(d.Location.SourceSpan), Message: d.GetMessage(System.Globalization.CultureInfo.InvariantCulture))).OrderBy(d => d.Name, StringComparer.Ordinal).ToArray());
            Assert.All(run.Diagnostics, d =>
            {
                Assert.Equal(id, d.Id); Assert.Equal(DiagnosticSeverity.Error, d.Severity); Assert.Equal("System.Text.Xml", d.Descriptor.Category);
                string text = d.Location.SourceTree!.GetText().ToString(), name = text.Substring(d.Location.SourceSpan.Start, d.Location.SourceSpan.Length);
                Assert.Equal(text.IndexOf("public " + (string.Equals(name, "Context", StringComparison.Ordinal) ? "partial " : "") + "class " + name, StringComparison.Ordinal) + ("public " + (string.Equals(name, "Context", StringComparison.Ordinal) ? "partial " : "") + "class ").Length, d.Location.SourceSpan.Start);
            });
            Assert.Null(Assert.Single(run.Results).Exception); Assert.Empty(Assert.Single(run.Results).GeneratedSources);
            Assert.Empty(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning));
            Assert.Equal("CS0534", Assert.Single(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).Id);
            using var pe = new MemoryStream(); var emitted = output.Emit(pe);
            Assert.False(emitted.Success); Assert.Equal(0, pe.Length);
            Assert.Equal("CS0534", Assert.Single(emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)).Id);
        }
    }

    [Theory]
    [InlineData("public class Context : XmlSerializerContext")]
    [InlineData("public partial class Context")]
    public void Invalid_context_reports_diagnostic(string context)
    {
        var (_, run) = Generate("public class Model { }", contextDeclaration: context);
        Assert.Contains(run.Diagnostics, d => string.Equals(d.Id, "STXG001", StringComparison.Ordinal));
        var diagnostic = Assert.Single(run.Diagnostics);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity); Assert.Equal("System.Text.Xml", diagnostic.Descriptor.Category);
        Assert.Equal("'Context' must be a public, concrete, partial, nonnested, nongeneric class explicitly deriving from XmlSerializerContext with an actual zero-parameter instance constructor.", diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture));
        Assert.True(diagnostic.Location.IsInSource); Assert.Equal("Context", diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan));
        Assert.Null(Assert.Single(run.Results).Exception); Assert.Empty(Assert.Single(run.Results).GeneratedSources);
    }

    [Fact]
    public void Array_registration_is_rejected_rather_than_silently_ignored()
    {
        var (_, run) = Generate("public class Model { }", "Model[]");
        Assert.Contains(run.Diagnostics, d => string.Equals(d.Id, "STXG001", StringComparison.Ordinal));
        var diagnostic = Assert.Single(run.Diagnostics);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity); Assert.Equal("System.Text.Xml", diagnostic.Descriptor.Category);
        Assert.Equal("XmlSerializable requires a supported model type.", diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture));
        Assert.True(diagnostic.Location.IsInSource); Assert.Equal("Context", diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan));
        Assert.Null(Assert.Single(run.Results).Exception); Assert.Empty(Assert.Single(run.Results).GeneratedSources);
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
            Assert.Equal(new[] { firstNs + "." + firstName, secondNs + "." + secondName }.OrderBy(s => s, StringComparer.Ordinal), decoded, StringComparer.Ordinal);
            if (prior is not null) Assert.Equal(prior.OrderBy(p => p.Key, StringComparer.Ordinal), mapping.OrderBy(p => p.Key, StringComparer.Ordinal));
            prior = mapping;
            Assert.Equal("<wire><Value>7</Value></wire>|<wire><Value>7</Value></wire>", EmitHintConsumer(output));
        }
    }

    [Fact]
    public void Context_hint_at_the_filename_limit_keeps_the_original_encoding()
    {
        string ns = new string('N', 57);
        var (_, run) = GenerateSources(HintModel, HintContext(ns, "C"), HintContext(ns, "CC"));
        Assert.Empty(run.Diagnostics);
        var names = Assert.Single(run.Results).GeneratedSources.Select(s => s.HintName).ToArray();
        string exact = Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(ns + ".C")) + ".XmlSerializer.g.cs";
        Assert.Equal(255, exact.Length);
        Assert.Contains(exact, names, StringComparer.Ordinal);
        Assert.Matches("^H[0-9A-F]{64}\\.XmlSerializer\\.g\\.cs$", Assert.Single(names, name => !string.Equals(name, exact, StringComparison.Ordinal)));
    }

    [Fact]
    public void Long_hints_distinguish_case_and_qualified_name_boundaries_in_both_input_orders()
    {
        string ns = "Directory." + new string('X', 256);
        string consumer = $$"""
            public static class Consumer {
                public static string Run() {
                    var a = {{ns}}.A.B_Context.Default;
                    var b = {{ns}}.A_B.Context.Default;
                    var c = {{ns}}.A_B.ConText.Default;
                    string wire = System.Text.Xml.XmlSerializer.Serialize(new Model { Value = 7 }, a);
                    var copy = System.Text.Xml.XmlSerializer.Deserialize<Model>(wire, b)!;
                    return System.Text.Xml.XmlSerializer.Serialize(copy, c);
                }
            }
            """;
        string[] input = [HintModel, HintContext(ns + ".A", "B_Context"),
            HintContext(ns + ".A_B", "Context"), HintContext(ns + ".A_B", "ConText"), consumer];
        Dictionary<string, string>? expected = null;
        foreach (bool reverse in new[] { false, true })
        {
            var (output, run) = GenerateSources(reverse ? input.Reverse().ToArray() : input);
            Assert.Empty(run.Diagnostics);
            var result = Assert.Single(run.Results);
            Assert.Null(result.Exception);
            var files = result.GeneratedSources.ToDictionary(s => s.HintName, s => s.SourceText.ToString(), StringComparer.OrdinalIgnoreCase);
            Assert.Equal(3, files.Count);
            Assert.All(files.Keys, name => Assert.Matches("^H[0-9A-F]{64}\\.XmlSerializer\\.g\\.cs$", name));
            if (expected is not null)
                Assert.Equal(expected.OrderBy(p => p.Key, StringComparer.Ordinal), files.OrderBy(p => p.Key, StringComparer.Ordinal));
            expected = files;
            Assert.Equal("<wire><Value>7</Value></wire>", EmitHintConsumer(output));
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
    private static string EmitHintConsumer(Compilation output, string? expectedWarning = null, string consumerType = "Consumer", int expectedWarningCount = 1)
    {
        var diagnostics = output.GetDiagnostics();
        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error || (d.Severity == DiagnosticSeverity.Warning && !string.Equals(d.Id, expectedWarning, StringComparison.Ordinal)));
        if (expectedWarning is not null) Assert.Equal(expectedWarningCount, diagnostics.Count(d => d.Severity == DiagnosticSeverity.Warning && string.Equals(d.Id, expectedWarning, StringComparison.Ordinal)));
        using var pe = new MemoryStream(); var emitted = output.Emit(pe);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics)); pe.Position = 0;
        var context = new AssemblyLoadContext("SourceHintProbe", isCollectible: true);
        context.Resolving += (_, name) => string.Equals(name.Name, typeof(XmlSerializerContext).Assembly.GetName().Name, StringComparison.Ordinal) ? typeof(XmlSerializerContext).Assembly : null;
        try { return (string)context.LoadFromStream(pe).GetType(consumerType)!.GetMethod("Run")!.Invoke(null, null)!; }
        finally { context.Unload(); }
    }

    [Fact]
    public void Mode_API_is_additive_and_does_not_expose_unimplemented_runtime_settings()
    {
        Assert.Equal(new[] { 0, 1, 2 }, Enum.GetValues<XmlSourceGenerationMode>().Select(v => (int)v));
        Assert.NotNull(Attribute.GetCustomAttribute(typeof(XmlSourceGenerationMode), typeof(FlagsAttribute)));
        Assert.Equal(XmlSourceGenerationMode.Default, new XmlSerializableAttribute(typeof(object)).GenerationMode);
        Assert.Equal(XmlSourceGenerationMode.Default, new XmlSourceGenerationOptionsAttribute().GenerationMode);
        var usage = Assert.IsType<AttributeUsageAttribute>(Attribute.GetCustomAttribute(typeof(XmlSourceGenerationOptionsAttribute), typeof(AttributeUsageAttribute)));
        Assert.Equal(AttributeTargets.Class, usage.ValidOn); Assert.False(usage.AllowMultiple); Assert.False(usage.Inherited);
        Assert.True(typeof(XmlSourceGenerationOptionsAttribute).IsSealed);
        Assert.Empty(Assert.Single(typeof(XmlSourceGenerationOptionsAttribute).GetConstructors()).GetParameters());
        Assert.Equal(new[] { "AllowDtd", "ApplyDefaultValuesOnRead", "DefaultIgnoreCondition", "DictionaryKeyPolicy", "GenerationMode", "IgnoreNullValues", "IndentCharacter", "IndentSize", "InferClosedTypePolymorphism", "MaxCharactersFromEntities", "MaxCharactersInDocument", "MaxDepth", "NewLine", "PreserveInitOnlyPropertyDefaults", "PreserveObjectReferences", "PropertyNameCaseInsensitive", "PropertyNamingPolicy", "RespectNullableAnnotations", "RespectRequiredConstructorParameters", "UnmappedMemberHandling", "UseDataContractAttributes", "WriteIndented", "XmlEdition", "XmlVersion" },
            typeof(XmlSourceGenerationOptionsAttribute).GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly).Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal), StringComparer.Ordinal);
        Assert.Empty(typeof(ModeDerived).GetCustomAttributes(typeof(XmlSourceGenerationOptionsAttribute), inherit: true));
    }

    [XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
    private class ModeBase;
    private sealed class ModeDerived : ModeBase;

    [Theory]
    [InlineData(null, null)] [InlineData(null, "0")] [InlineData(null, "1")]
    [InlineData("0", null)] [InlineData("0", "0")] [InlineData("0", "1")]
    [InlineData("1", null)] [InlineData("1", "0")] [InlineData("1", "1")]
    public void Metadata_mode_uses_unchanged_read_write_graph_options_and_all_context_routes(string? classMode, string? registrationMode)
    {
        var (_, baseline) = GenerateSources(ModeModels, ModeRegistration(null), ModeSettings(null));
        string expected = Assert.Single(Assert.Single(baseline.Results).GeneratedSources).SourceText.ToString();
        string[] sources = [ModeModels, ModeRegistration(registrationMode), ModeSettings(classMode), ModeConsumer];
        foreach (bool reverse in new[] { false, true })
        {
            var (output, run) = GenerateSources(reverse ? sources.Reverse().ToArray() : sources);
            Assert.Empty(run.Diagnostics); Assert.Null(Assert.Single(run.Results).Exception);
            Assert.Equal(expected, Assert.Single(Assert.Single(run.Results).GeneratedSources).SourceText.ToString());
            Assert.Equal("ok", EmitHintConsumer(output));
        }
    }

    [Theory]
    [InlineData(2)] [InlineData(3)] [InlineData(4)] [InlineData(5)]
    [InlineData(-1)] [InlineData(int.MinValue)] [InlineData(int.MaxValue)]
    public void Unsupported_modes_diagnose_each_attribute_even_when_masked_or_without_registrations(int mode)
    {
        string value = mode.ToString(System.Globalization.CultureInfo.InvariantCulture);
        const string message = "GenerationMode must be Default or Metadata. Optimized Serialization and unknown modes are not supported.";
        foreach (bool atClass in new[] { false, true })
        {
            string[] sources = [ModeModels, ModeRegistration(atClass ? "1" : value), ModeSettings(atClass ? value : "1"), ModeGood];
            var (_, run) = GenerateSources(sources); AssertModeErrors(run, 1);
            var diagnostic = Assert.Single(run.Diagnostics);
            Assert.Equal(message, diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture));
            Assert.Equal(sources[atClass ? 2 : 1], diagnostic.Location.SourceTree!.ToString());
            Assert.Contains("partial class Good", Assert.Single(Assert.Single(run.Results).GeneratedSources).SourceText.ToString());
        }
        // A class without roots still validates its own mode; the good sibling can emit and execute.
        var (output, alone) = GenerateSources(ModeModels, ModeSettings(value, "Plain"), ModeGood,
            "public static class Consumer { public static string Run() => Good.Default.Entry.RootName.Name; }");
        AssertModeErrors(alone, 1); Assert.Equal("wire", EmitHintConsumer(output));
        var rootless = Assert.Single(alone.Diagnostics);
        Assert.Equal(message, rootless.GetMessage(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(ModeSettings(value, "Plain"), rootless.Location.SourceTree!.ToString());
    }

    [Theory]
    [InlineData(null, null, null, true)] [InlineData(null, null, "0", true)]
    [InlineData(null, "0", "1", false)] [InlineData("0", null, "1", false)]
    [InlineData("1", null, "1", true)] [InlineData("1", "0", "1", true)]
    [InlineData("1", "1", "1", true)] [InlineData(null, "1", "1", true)] [InlineData("1", "0", "0", true)]
    public void Duplicate_registrations_compare_inherited_logical_intent_not_just_current_output(string? classMode, string? first, string? second, bool accepted)
    {
        string[] roots = [ModeRegistration(first), ModeRegistration(second, declaration: false)];
        foreach (bool reverse in new[] { false, true })
        {
            var (_, run) = GenerateSources(ModeModels, ModeSettings(classMode), roots[reverse ? 1 : 0], roots[reverse ? 0 : 1]);
            if (accepted) { Assert.Empty(run.Diagnostics); Assert.Single(Assert.Single(run.Results).GeneratedSources); }
            else { AssertModeErrors(run, 1); Assert.Empty(Assert.Single(run.Results).GeneratedSources); }
        }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Three_registration_mode_conflicts_cannot_be_cleared_by_later_dictionary_overwrite(bool metadataContext)
    {
        foreach (bool reverse in new[] { false, true })
        {
            string[] registrations = [ModeRegistration("0"), ModeRegistration("1", false), ModeRegistration("0", false)];
            var (_, run) = GenerateSources(new[] { ModeModels, ModeSettings(metadataContext ? "1" : null) }.Concat(reverse ? registrations.Reverse() : registrations).ToArray());
            if (metadataContext) { Assert.Empty(run.Diagnostics); Assert.Single(Assert.Single(run.Results).GeneratedSources); }
            else { AssertModeErrors(run, 2); Assert.Empty(Assert.Single(run.Results).GeneratedSources); }
        }
    }

    [Fact]
    public void All_bad_requests_and_duplicate_settings_are_reported_before_structural_validation()
    {
        var (_, run) = GenerateSources(ModeModels, "using System.Text.Xml.Serialization; [XmlSourceGenerationOptions(GenerationMode=(XmlSourceGenerationMode)2)] [XmlSerializable(typeof(Model),GenerationMode=(XmlSourceGenerationMode)3)] public class Broken {}",
            "using System.Text.Xml.Serialization; [XmlSourceGenerationOptions(GenerationMode=(XmlSourceGenerationMode)4)] public partial class Broken {}");
        AssertModeErrors(run, 4); Assert.Empty(Assert.Single(run.Results).GeneratedSources);
        var (_, equal) = GenerateSources(ModeModels, ModeRegistration("1"), ModeSettings("1"), ModeSettings("1"));
        AssertModeErrors(equal, 1); Assert.Empty(Assert.Single(equal.Results).GeneratedSources);
    }

    [Theory]
    [InlineData("Missing")] [InlineData("null")] [InlineData("1.5")] [InlineData("\"Metadata\"")] [InlineData("Compute()")]
    public void Invalid_mode_expressions_and_unknown_settings_never_crash_or_successfully_compile(string expression)
    {
        foreach (bool atClass in new[] { false, true })
        {
            string cast = "(System.Text.Xml.Serialization.XmlSourceGenerationMode)(" + expression + ")";
            var (output, run) = GenerateSources(ModeModels, ModeRegistration(atClass ? "1" : expression).Replace(cast, expression, StringComparison.Ordinal), ModeSettings(atClass ? expression : "1").Replace(cast, expression, StringComparison.Ordinal));
            Assert.Null(Assert.Single(run.Results).Exception);
            Assert.Contains(output.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
        }
        var (unknown, result) = GenerateSources(ModeModels, ModeRegistration("1"), "using System.Text.Xml.Serialization; [XmlSourceGenerationOptions(WriteIndented=true)] public partial class Context {}");
        // The original WriteIndented fixture is now admitted; keep its input and all five theory IDs.
        Assert.Null(Assert.Single(result.Results).Exception); Assert.Empty(result.Diagnostics);
        Assert.DoesNotContain(unknown.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains("WriteIndented = true", Assert.Single(Assert.Single(result.Results).GeneratedSources).SourceText.ToString());
        var (stillUnknown, rejected) = GenerateSources(ModeModels, ModeRegistration("1"), "using System.Text.Xml.Serialization; [XmlSourceGenerationOptions(DefinitelyUnknown=true)] public partial class Context {}");
        Assert.Null(Assert.Single(rejected.Results).Exception); Assert.Contains(stillUnknown.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Settings_alone_do_not_register_or_inherit_or_create_an_empty_context()
    {
        var (output, run) = GenerateSources("using System.Text.Xml.Serialization; [XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode.Metadata)] public class Base {} public class Derived:Base {} public static class Consumer {public static string Run()=>typeof(Derived).GetCustomAttributes(typeof(XmlSourceGenerationOptionsAttribute),true).Length.ToString();}");
        Assert.Empty(run.Diagnostics); Assert.Empty(Assert.Single(run.Results).GeneratedSources); Assert.Equal("0", EmitHintConsumer(output));
    }

    [Fact]
    public void Mode_validation_preserves_registration_shape_naming_and_explicit_transitive_names()
    {
        var (_, wrong) = GenerateSources(ModeModels, ModeRegistration("1").Replace("typeof(Model)", "typeof(Model[])", StringComparison.Ordinal));
        Assert.Contains(wrong.Diagnostics, d => string.Equals(d.Id, "STXG001", StringComparison.Ordinal)); Assert.Null(Assert.Single(wrong.Results).Exception);
        var (_, conflicting) = GenerateSources(ModeModels, ModeSettings("1"), ModeRegistration("0"), ModeRegistration("1", false).Replace("Entry", "Other", StringComparison.Ordinal));
        Assert.Contains(conflicting.Diagnostics, d => string.Equals(d.Id, "STXG003", StringComparison.Ordinal)); Assert.Empty(Assert.Single(conflicting.Results).GeneratedSources);
        string child = "using System.Text.Xml.Serialization; [XmlSerializable(typeof(Leaf),GenerationMode=XmlSourceGenerationMode.Default,TypeInfoPropertyName=\"ChildInfo\")] public partial class Context {}";
        foreach (bool reverse in new[] { false, true })
        {
            string[] roots = [ModeRegistration("1"), child];
            string consumer = ModeConsumer.Replace("var info=a.Entry;", "var info=a.Entry; if(!object.ReferenceEquals(a.ChildInfo,a.GetTypeInfo(typeof(Leaf)))) throw new Exception(\"child metadata\");", StringComparison.Ordinal);
            var (output, run) = GenerateSources(ModeModels, ModeSettings("1"), roots[reverse ? 1 : 0], roots[reverse ? 0 : 1], consumer);
            Assert.Empty(run.Diagnostics); Assert.Single(output.GetTypeByMetadataName("Context")!.GetMembers("ChildInfo"));
            Assert.DoesNotContain(output.GetTypeByMetadataName("Context")!.GetMembers(), m => string.Equals(m.Name, "Leaf", StringComparison.Ordinal));
            Assert.Equal("ok", EmitHintConsumer(output));
        }
    }

    [Theory]
    [InlineData("extension-lambda")] [InlineData("static-func")]
    [InlineData("extension-func")] [InlineData("extension-method-group")]
    public void Immutable_modifier_external_generated_consumers_compile_and_execute(string shape)
    {
        string call = shape switch {
            "extension-lambda" => "a.WithAddedModifier(i => Transform(i))",
            "static-func" => "XmlTypeInfoResolver.WithAddedModifier(a, modifier)",
            "extension-func" => "a.WithAddedModifier(modifier)",
            _ => "a.WithAddedModifier(Transform)"
        };
        const string models = "using System.Text.Xml.Serialization; [XmlRoot(\"wire\",Namespace=\"urn:original\")] public class Model {public static int Calls; public Model(){Calls++;} [XmlRequired] public int Value{get;set;} public Model? Next{get;set;}} public class Missing {}";
        const string contexts = "using System.Text.Xml.Serialization; [XmlSerializable(typeof(Model),TypeInfoPropertyName=\"Entry\")] public partial class A:XmlSerializerContext {} [XmlSerializable(typeof(Model),TypeInfoPropertyName=\"Entry\")] public partial class B:XmlSerializerContext {}";
        string consumer = ModifierConsumer.Replace("__CALL__", call, StringComparison.Ordinal);
        foreach (bool reverse in new[] { false, true })
        {
            string[] sources = [models, contexts, consumer];
            var (output, run) = GenerateSources(reverse ? sources.Reverse().ToArray() : sources);
            Assert.Empty(run.Diagnostics); Assert.Null(Assert.Single(run.Results).Exception);
            Assert.Equal(2, Assert.Single(run.Results).GeneratedSources.Length);
            Assert.Equal("ok", EmitHintConsumer(output));
        }
    }

    [Theory]
    [InlineData("a.WithAddedModifier(observer)", "CS1503")]
    [InlineData("XmlTypeInfoResolver.WithAddedModifier(a, observer)", "CS1503")]
    [InlineData("a.WithAddedModifier(i => {})", "CS1643")]
    public void Immutable_modifier_does_not_admit_Action_observers(string call, string error)
    {
        string source = "using System; using System.Text.Xml.Serialization; using System.Text.Xml.Serialization.Metadata; public class Model {} [XmlSerializable(typeof(Model))] public partial class Context:XmlSerializerContext {} public static class Consumer {public static void Run(){var a=Context.Default; Action<XmlTypeInfo> observer=_=>{}; var rejected=" + call + ";}}";
        var (output, run) = GenerateSources(source);
        Assert.Empty(run.Diagnostics); Assert.Null(Assert.Single(run.Results).Exception);
        Assert.Contains(output.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error && string.Equals(d.Id, error, StringComparison.Ordinal));
    }

    private const string ModifierConsumer = """
        #nullable enable
        using System;
        using System.IO;
        using System.Linq;
        using System.Text;
        using System.Text.Xml;
        using System.Text.Xml.Serialization.Metadata;
        public static class Consumer {
            private static int Calls;
            public static XmlTypeInfo Transform(XmlTypeInfo info) {
                Calls++;
                return new XmlTypeInfo(info.Type,"changed",info.CreateObject,info.Properties.Select(p =>
                    p.Name=="Value" ? new XmlPropertyInfo("code",p.PropertyType,p.Get,p.Set,XmlMemberKind.Attribute,"urn:code",p.IsRequired) : p),"urn:changed");
            }
            public static string Run() {
                var a=A.Default; var b=B.Default; var original=a.Entry;
                Func<XmlTypeInfo,XmlTypeInfo> modifier=Transform;
                var resolver=__CALL__;
                if(Calls!=0 || Model.Calls!=0) throw new Exception("eager user code");
                var info=resolver.GetTypeInfo(typeof(Model));
                if(info is null || info is XmlTypeInfo<Model> || info.RootName.Name!="changed" || Model.Calls!=0 || Calls!=1) throw new Exception("replacement");
                var options=new XmlSerializerOptions {TypeInfoResolver=resolver};
                var value=new Model {Value=7,Next=new Model{Value=8}};
                string xml=XmlSerializer.Serialize(value,options);
                if(System.Xml.Linq.XElement.Parse(xml).Name!=System.Xml.Linq.XName.Get("changed","urn:changed") || !xml.Contains("code=")) throw new Exception("wire");
                if(xml!=XmlSerializer.Serialize(value,typeof(Model),options)) throw new Exception("runtime route");
                byte[] bytes=XmlSerializer.SerializeToUtf8Bytes(value,options);
                if(!bytes.SequenceEqual(Encoding.UTF8.GetBytes(xml))) throw new Exception("encoding");
                using var output=new MemoryStream(); XmlSerializer.Serialize(output,value,options);
                if(!output.CanWrite || !bytes.SequenceEqual(output.ToArray())) throw new Exception("output");
                Check(XmlSerializer.Deserialize<Model>(xml,options));
                Check((Model?)XmlSerializer.Deserialize(xml,typeof(Model),options));
                using var input=new MemoryStream(bytes); Check(XmlSerializer.Deserialize<Model>(input,options));
                if(!input.CanRead) throw new Exception("input");
                Check(XmlSerializer.Deserialize<Model>(new ReadOnlySpan<byte>(bytes),options));
                if(Calls!=2 || !options.IsReadOnly || !object.ReferenceEquals(original,a.Entry) || !object.ReferenceEquals(original,a.GetTypeInfo(typeof(Model))) || object.ReferenceEquals(original,b.Entry) || !object.ReferenceEquals(a,a.Options.TypeInfoResolver) || object.ReferenceEquals(options,a.Options)) throw new Exception("ownership/cache");
                if(resolver.GetTypeInfo(typeof(Missing))!=null) throw new Exception("missing");
                try {XmlSerializer.Serialize(new Missing(),options); throw new Exception("reflection fallback");} catch(NotSupportedException){}
                if(System.Xml.Linq.XElement.Parse(XmlSerializer.Serialize(value,a)).Name.LocalName!="wire") throw new Exception("original mutation");
                return "ok";
            }
            private static void Check(Model? value) {if(value is null || value.Value!=7 || value.Next is not {Value:8,Next:null}) throw new Exception("roundtrip");}
        }
        """;

    private static void AssertModeErrors(GeneratorDriverRunResult run, int count)
    {
        Assert.Null(Assert.Single(run.Results).Exception); Assert.Equal(count, run.Diagnostics.Length);
        Assert.All(run.Diagnostics, d => {
            Assert.Equal("STXG004", d.Id); Assert.Equal(DiagnosticSeverity.Error, d.Severity); Assert.True(d.Location.IsInSource);
            Assert.Equal("System.Text.Xml", d.Descriptor.Category);
            var attribute = d.Location.SourceTree!.GetRoot().FindNode(d.Location.SourceSpan);
            Assert.IsType<Microsoft.CodeAnalysis.CSharp.Syntax.AttributeSyntax>(attribute);
            Assert.Contains("Xml", attribute.ToString());
        });
    }
    private static string ModeValue(string? mode) => mode is null ? "" : ",GenerationMode=(System.Text.Xml.Serialization.XmlSourceGenerationMode)(" + mode + ")";
    private static string ModeRegistration(string? mode, bool declaration = true) => "[System.Text.Xml.Serialization.XmlSerializable(typeof(Model),TypeInfoPropertyName=\"Entry\"" + ModeValue(mode) + ")] public partial class Context" + (declaration ? ":System.Text.Xml.Serialization.XmlSerializerContext { public static int Calls; public Context(){Calls++;} }" : "{}");
    private static string ModeSettings(string? mode, string name = "Context") => (mode is null ? "" : "[System.Text.Xml.Serialization.XmlSourceGenerationOptions(GenerationMode=(System.Text.Xml.Serialization.XmlSourceGenerationMode)(" + mode + "))]") + " public partial class " + name + " {}";
    private const string ModeGood = "[System.Text.Xml.Serialization.XmlSerializable(typeof(Model),TypeInfoPropertyName=\"Entry\")] public partial class Good:System.Text.Xml.Serialization.XmlSerializerContext {}";
    private const string ModeModels = """
        #nullable enable
        using System.Collections.Generic;
        using System.Text.Xml.Serialization;
        [XmlRoot("wire",Namespace="urn:wire")] public class Model {
            public static int Calls; public Model(){System.Threading.Interlocked.Increment(ref Calls);}
            [XmlElement("n")] public int Value {get;set;}
            public Leaf? First {get;set;} public List<Leaf> Items {get;set;} = new(); public Model? Next {get;set;}
        }
        public class Leaf {public int Value{get;set;} public Leaf? Next{get;set;}}
        public class Missing {}
        """;
    private const string ModeConsumer = """
        #nullable enable
        using System;
        using System.IO;
        using System.Text.Xml;
        using System.Text.Xml.Serialization;
        public sealed class Offset : XmlConverter<int> {
            public override int Read(CoreXmlReader r,XmlSerializerOptions o)=>r.ReadElementContentAsInt()-100;
            public override void Write(CoreXmlWriter w,int v,XmlSerializerOptions o)=>w.WriteValue(v+100);
        }
        public static class Consumer {
            public static string Run() {
                if(Context.Calls!=0 || Model.Calls!=0) throw new Exception("eager user code");
                var a=Context.Default; var info=a.Entry;
                if(Context.Calls!=1 || Model.Calls!=0 || !object.ReferenceEquals(info,a.GetTypeInfo(typeof(Model))) || a.GetTypeInfo(typeof(Leaf))==null) throw new Exception("metadata");
                var zero=new Context(); var empty=new Context((XmlSerializerOptions?)null);
                if(Context.Calls!=2 || !object.ReferenceEquals(zero.Entry,info) || !object.ReferenceEquals(empty.Entry,info)) throw new Exception("constructors");
                if(a.Options.MaxDepth!=64 || a.Options.MaxCharactersInDocument!=16*1024*1024 || a.Options.MaxCharactersFromEntities!=1024*1024 || a.Options.AllowDtd || a.Options.WriteIndented || a.Options.IgnoreNullValues || !a.Options.IsReadOnly) throw new Exception("default runtime settings");
                var options=new XmlSerializerOptions {IgnoreNullValues=true,WriteIndented=true,MaxDepth=20}; options.Converters.Add(new Offset());
                var custom=new Context(options);
                if(!object.ReferenceEquals(custom.Options,options) || !object.ReferenceEquals(options.TypeInfoResolver,custom) || !options.IsReadOnly || !object.ReferenceEquals(custom.Entry,info)) throw new Exception("provided options");
                var leaf=new Leaf {Value=8,Next=new Leaf{Value=9}};
                var value=new Model {Value=7,First=leaf,Items=new(){leaf},Next=new Model{Value=10}};
                foreach(XmlSerializerContext context in new XmlSerializerContext[]{a,zero,empty,custom}) {
                    string xml=XmlSerializer.Serialize(value,context);
                    if(System.Xml.Linq.XDocument.Parse(xml).Root!.Name!=System.Xml.Linq.XName.Get("wire","urn:wire")) throw new Exception("wire name");
                    Check(XmlSerializer.Deserialize<Model>(xml,context));
                    Check((Model?)XmlSerializer.Deserialize(XmlSerializer.Serialize(value,typeof(Model),context),typeof(Model),context));
                    Check(XmlSerializer.Deserialize<Model>(new ReadOnlySpan<byte>(XmlSerializer.SerializeToUtf8Bytes(value,context)),context));
                    using var stream=new MemoryStream(); XmlSerializer.Serialize(stream,value,context); stream.Position=0;
                    Check(XmlSerializer.Deserialize<Model>(stream,context)); if(!stream.CanRead) throw new Exception("ownership");
                }
                if(!XmlSerializer.Serialize(value,custom).Contains(">107<")) throw new Exception("converter");
                if(a.GetTypeInfo(typeof(Missing))!=null) throw new Exception("missing metadata");
                try {XmlSerializer.Serialize(new Missing(),a);throw new Exception("reflection fallback");}catch(NotSupportedException){}
                try {using var reader=a.Options.CreateReader(new StringReader("<!DOCTYPE wire [<!ENTITY e 'bad'>]><wire/>"));while(reader.Read()){}throw new Exception("DTD default");}catch(System.Text.Xml.XmlProcessingException){}
                System.Threading.Tasks.Parallel.For(0,16,_=>{Check(XmlSerializer.Deserialize<Model>(XmlSerializer.Serialize(value,a),a));});
                return "ok";
            }
            private static void Check(Model? value) {if(value is null || value.Value!=7 || value.First is null || value.First.Value!=8 || value.First.Next?.Value!=9 || value.Items.Count!=1 || value.Items[0].Value!=8 || value.Items[0].Next?.Value!=9 || value.Next?.Value!=10) throw new Exception("roundtrip");}
        }
        """;

    [Theory]
    [InlineData("public class Model { [XmlIgnore,XmlRequired] public string? Value {get;set;} }", "Model")]
    [InlineData("public class Base { [XmlIgnore,XmlRequired] public string? Value {get;set;} } public class Model:Base {}", "Model")]
    [InlineData("public class Base { [XmlIgnore,XmlRequired] public virtual string? Value {get;set;} } public class Model:Base { public override string? Value {get;set;} }", "Model")]
    [InlineData("public class Base { [XmlIgnore] public virtual string? Value {get;set;} } public class Model:Base { [XmlRequired] public override string? Value {get;set;} }", "Model")]
    [InlineData("public class Base { [XmlRequired] public virtual string? Value {get;set;} } public class Model:Base { [XmlIgnore] public override string? Value {get;set;} }", "Model")]
    [InlineData("public class Base { [XmlRequired] public virtual string? Value {get;set;} } public class Model:Base { [XmlIgnore,XmlRequired] public override string? Value {get;set;} }", "Model")]
    [InlineData("public class Model { [XmlIgnore,XmlRequired] public object? Value {get;init;} }", "Model")]
    [InlineData("public class Model { [XmlIgnore,XmlRequired] public string? Value => throw new Exception(\"getter\"); }", "Model")]
    [InlineData("public class Model { public Bad? Child {get;set;} } public class Bad { [XmlIgnore,XmlRequired] public string? Value {get;set;} }", "Bad")]
    public void Ignore_required_conflicts_diagnose_before_filtering_and_good_sibling_executes(string model, string badType)
    {
        model = "#nullable enable\nusing System; using System.Text.Xml.Serialization; " + model.Replace("public class Model", "public partial class Model", StringComparison.Ordinal) +
            " public static class Probe { public static int Calls; } public partial class Model { public Model(){Probe.Calls++;} } public class GoodModel { [XmlRequired] public string? Value {get;set;} }";
        const string badContext = "using System.Text.Xml.Serialization; [XmlSerializable(typeof(Model))] public partial class BadContext:XmlSerializerContext {}";
        const string goodContext = "using System.Text.Xml.Serialization; [XmlSerializable(typeof(GoodModel))] public partial class GoodContext:XmlSerializerContext {}";
        string consumer = "using System; using System.Text.Xml; using System.Text.Xml.Serialization.Metadata; public static class Consumer { public static string Run() { if(Probe.Calls!=0) throw new Exception(\"construction\"); try {ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(" + badType + ")); throw new Exception(\"missing reflection rejection\");} catch(InvalidOperationException e){if(e.Message!=\"Conflicting XmlIgnore and XmlRequired on property 'Value'.\") throw;} if(Probe.Calls!=0) throw new Exception(\"factory\"); var context=GoodContext.Default; var value=new GoodModel {Value=\"ok\"}; if(XmlSerializer.Deserialize<GoodModel>(XmlSerializer.Serialize(value,context),context)?.Value!=\"ok\") throw new Exception(\"sibling roundtrip\"); return \"ok\"; } }";
        foreach (bool reverse in new[] { false, true })
        {
            string[] sources = [model, badContext, goodContext, consumer];
            var (output, run) = GenerateSources(reverse ? sources.Reverse().ToArray() : sources);
            Assert.Null(Assert.Single(run.Results).Exception);
            Assert.Contains(run.Diagnostics, d => string.Equals(d.Id, "STXG002", StringComparison.Ordinal) && d.Severity == DiagnosticSeverity.Error && d.GetMessage(CultureInfo.InvariantCulture).Contains("property 'Value' has conflicting XmlIgnore and XmlRequired attributes", StringComparison.Ordinal));
            Assert.DoesNotContain(run.Diagnostics, d => !string.Equals(d.Id, "STXG002", StringComparison.Ordinal));
            Assert.Contains("partial class GoodContext", Assert.Single(Assert.Single(run.Results).GeneratedSources).SourceText.ToString());
            Assert.Contains(output.GetDiagnostics(), d => string.Equals(d.Id, "CS0534", StringComparison.Ordinal)); // rejected BadContext has no generated abstract-method implementation.
            // Assert the negative project first. Only remove its rejected declaration to execute the independently emitted sibling.
            var sibling = output.RemoveSyntaxTrees(output.SyntaxTrees.Single(t => string.Equals(t.ToString(), badContext, StringComparison.Ordinal)));
            Assert.Equal("ok", EmitHintConsumer(sibling));
        }
    }

    [Theory]
    [InlineData("direct")] [InlineData("inherited")] [InlineData("hiding")] [InlineData("excluded")]
    public void Ordinary_ignore_required_and_effective_admission_execute_in_public_generated_consumers(string shape)
    {
        const string required = "[XmlElement(\"required\",Namespace=\"urn:member\"),XmlRequired] public virtual string? Value {get;set;}";
        string model = shape switch {
            "inherited" => "public class Base {" + required + "} public partial class Model:Base { public override string? Value {get;set;} }",
            "hiding" => "public class Base { [XmlRequired] public string? Secret {get;set;} } public partial class Model:Base {" + required + "[XmlIgnore] public new string? Secret {get=>throw new Exception(\"ignored hidden\");set=>throw new Exception(\"ignored hidden\");} }",
            "excluded" => "public partial class Model {" + required + "[XmlIgnore,XmlRequired] public static int Static {get=>throw new Exception();set=>throw new Exception();} [XmlIgnore,XmlRequired] public int this[int i] {get=>throw new Exception();set=>throw new Exception();} [XmlIgnore,XmlRequired] public string? PrivateGetter {private get=>throw new Exception();set=>throw new Exception();} [XmlIgnore,XmlRequired] private string? Private {get=>throw new Exception();set=>throw new Exception();} }",
            _ => "public partial class Model {" + required + "}"
        };
        model = "#nullable enable\nusing System; using System.Collections.Generic; using System.Text.Xml.Serialization; " + model + """
            public static class Probe { public static int Calls; }
            [XmlRoot("wire",Namespace="urn:root")] public partial class Model {
                public Model(){Probe.Calls++;}
                [XmlIgnore] public object? Unsupported {get=>throw new Exception("ignored");init=>throw new Exception("ignored");}
                [XmlIgnore] public Dictionary<int,object>? BadDictionary {get=>throw new Exception("ignored");set=>throw new Exception("ignored");}
                [XmlIgnore] public int[,]? Matrix {get=>throw new Exception("ignored");set=>throw new Exception("ignored");}
                [XmlIgnore,XmlElement("bad:name"),XmlAttribute("xmlns")] public object? BadMapping {get=>throw new Exception("ignored");set=>throw new Exception("ignored");}
            }
            """;
        const string context = "using System.Text.Xml.Serialization; [XmlSerializable(typeof(Model))] public partial class Context:XmlSerializerContext {}";
        foreach (bool reverse in new[] { false, true })
        {
            string[] sources = [model, context, IgnoreRequiredConsumer];
            var (output, run) = GenerateSources(reverse ? sources.Reverse().ToArray() : sources);
            Assert.Empty(run.Diagnostics); Assert.Null(Assert.Single(run.Results).Exception);
            string source = Assert.Single(Assert.Single(run.Results).GeneratedSources).SourceText.ToString();
            Assert.DoesNotContain("BadDictionary", source); Assert.DoesNotContain("BadMapping", source); Assert.DoesNotContain("Unsupported", source);
            Assert.Equal("ok", EmitHintConsumer(output));
        }
    }

    [Fact]
    public void CSharp_required_rejection_precedes_XML_ignore_required_conflict()
    {
        var (_, run) = Generate("public class Model { [XmlIgnore,XmlRequired] public required string Value {get;set;} }");
        var diagnostic = Assert.Single(run.Diagnostics);
        Assert.Equal("STXG002", diagnostic.Id); Assert.Contains("required member 'Value'", diagnostic.GetMessage(CultureInfo.InvariantCulture));
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity); Assert.Equal("System.Text.Xml", diagnostic.Descriptor.Category);
        Assert.Equal("Type 'Model' is unsupported: required member 'Value' prevents generated construction", diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture));
        Assert.True(diagnostic.Location.IsInSource); Assert.Equal("Model", diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan));
        Assert.Null(Assert.Single(run.Results).Exception);
        Assert.DoesNotContain("conflicting XmlIgnore", diagnostic.GetMessage(CultureInfo.InvariantCulture)); Assert.Empty(Assert.Single(run.Results).GeneratedSources);
    }

    private const string IgnoreRequiredConsumer = """
        #nullable enable
        using System; using System.IO; using System.Text; using System.Text.Xml; using System.Text.Xml.Serialization; using System.Text.Xml.Serialization.Metadata;
        public static class Consumer {
            public static string Run() {
                var generated=Context.Default.Model; var reflected=ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(Model))!;
                if(Probe.Calls!=0 || generated.Properties.Count!=1 || reflected.Properties.Count!=1 || !generated.Properties[0].IsRequired || !reflected.Properties[0].IsRequired || generated.Properties[0].Name!="required" || reflected.Properties[0].Name!="required" || generated.Properties[0].NamespaceUri!="urn:member" || reflected.Properties[0].NamespaceUri!="urn:member") throw new Exception("metadata/factory");
                for(int profile=0;profile<3;profile++) {
                    var options=new XmlSerializerOptions {IgnoreNullValues=true}; XmlSerializerContext? context=null;
                    if(profile==1) options.TypeInfoResolver=Context.Default; else if(profile==2) context=new Context(options);
                    var value=new Model {Value="ok"};
                    string xml=context is null?XmlSerializer.Serialize(value,options):XmlSerializer.Serialize(value,context);
                    string runtime=context is null?XmlSerializer.Serialize(value,typeof(Model),options):XmlSerializer.Serialize(value,typeof(Model),context);
                    byte[] bytes=context is null?XmlSerializer.SerializeToUtf8Bytes(value,options):XmlSerializer.SerializeToUtf8Bytes(value,context);
                    using(var output=new MemoryStream()) {if(context is null) XmlSerializer.Serialize(output,value,options);else XmlSerializer.Serialize(output,value,context);if(!output.CanWrite || Encoding.UTF8.GetString(output.ToArray())!=xml) throw new Exception("write ownership");}
                    if(runtime!=xml || Encoding.UTF8.GetString(bytes)!=xml) throw new Exception("wire");
                    Check(context is null?XmlSerializer.Deserialize<Model>(xml,options):XmlSerializer.Deserialize<Model>(xml,context),"ok");
                    Check((Model?)(context is null?XmlSerializer.Deserialize(xml,typeof(Model),options):XmlSerializer.Deserialize(xml,typeof(Model),context)),"ok");
                    using(var input=new MemoryStream(bytes)){Check(context is null?XmlSerializer.Deserialize<Model>(input,options):XmlSerializer.Deserialize<Model>(input,context),"ok");if(!input.CanRead) throw new Exception("read ownership");}
                    Check(context is null?XmlSerializer.Deserialize<Model>(bytes.AsSpan(),options):XmlSerializer.Deserialize<Model>(bytes.AsSpan(),context),"ok");
                    value.Value=null; string nil=context is null?XmlSerializer.Serialize(value,options):XmlSerializer.Serialize(value,context);
                    if(!nil.Contains("nil=\"true\"")) throw new Exception("required omitted");
                    Check(context is null?XmlSerializer.Deserialize<Model>(nil,options):XmlSerializer.Deserialize<Model>(nil,context),null);
                    try {if(context is null) XmlSerializer.Deserialize<Model>("<wire xmlns='urn:root'/>",options);else XmlSerializer.Deserialize<Model>("<wire xmlns='urn:root'/>",context);throw new Exception("required missing accepted");}catch(System.Text.Xml.XmlProcessingException){}
                    if(!options.IsReadOnly || !object.ReferenceEquals(generated,Context.Default.Model)) throw new Exception("ownership");
                }
                return "ok";
            }
            private static void Check(Model? value,string? expected){if(value is null || value.Value!=expected) throw new Exception("roundtrip");}
        }
        """;

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Manual_default_factory_works_in_generated_partials_without_settings_and_with_mode_only(bool modeAttribute)
    {
        const string model = "#nullable enable\n[System.Text.Xml.Serialization.XmlRoot(\"wire\")] public class Model {public int Value{get;set;} public string? Label{get;set;}}";
        const string declaration = "using System.Text.Xml.Serialization; [XmlSerializable(typeof(Model),TypeInfoPropertyName=\"Entry\")] public partial class Context:XmlSerializerContext {}";
        string implementation = "#nullable enable\nusing System; using System.Text.Xml; using System.Text.Xml.Serialization; " + (modeAttribute ? "[XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode.Metadata)] " : "") + """
            public partial class Context {
                public static int Constructed, Factories;
                public Context(){Constructed++;}
                protected override XmlSerializerOptions? CreateGeneratedOptions(){
                    System.Threading.Interlocked.Increment(ref Factories);
                    var options=new XmlSerializerOptions {WriteIndented=true,IgnoreNullValues=true,MaxDepth=5}; options.Converters.Add(new Offset(100)); return options;
                }
            }
            public sealed class Offset(int offset):XmlConverter<int> {
                public override int Read(CoreXmlReader reader,XmlSerializerOptions options)=>reader.ReadElementContentAsInt()-offset;
                public override void Write(CoreXmlWriter writer,int value,XmlSerializerOptions options)=>writer.WriteValue(value+offset);
            }
            """;
        foreach (bool reverse in new[] { false, true }) {
            string[] inputs = [model, declaration, implementation, DefaultFactoryConsumer];
            var (output, run) = GenerateSources(reverse ? inputs.Reverse().ToArray() : inputs);
            Assert.Empty(run.Diagnostics); Assert.Null(Assert.Single(run.Results).Exception);
            string generated = Assert.Single(Assert.Single(run.Results).GeneratedSources).SourceText.ToString();
            Assert.DoesNotContain("CreateGeneratedOptions", generated); Assert.DoesNotContain("ReflectionXmlTypeInfoResolver", generated);
            Assert.Equal("ok", EmitHintConsumer(output));
        }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Factory_method_name_is_reserved_for_metadata_by_existing_inherited_member_checks(bool implicitName)
    {
        string name = implicitName ? "CreateGeneratedOptions" : "Model";
        string model = "[System.Text.Xml.Serialization.XmlRoot(\"wire\")] public class " + name + " {}";
        string bad = "using System.Text.Xml.Serialization; [XmlSerializable(typeof(" + name + ")" + (implicitName ? "" : ",TypeInfoPropertyName=\"CreateGeneratedOptions\"") + ")] public partial class Bad:XmlSerializerContext {}";
        string good = "using System.Text.Xml.Serialization; [XmlSerializable(typeof(" + name + "),TypeInfoPropertyName=\"Entry\")] public partial class Good:XmlSerializerContext {} public static class Consumer {public static string Run()=>Good.Default.Entry.RootName.Name;}";
        foreach (bool reverse in new[] { false, true }) {
            string[] inputs = [model, bad, good]; var (output, run) = GenerateSources(reverse ? inputs.Reverse().ToArray() : inputs);
            var diagnostic = Assert.Single(run.Diagnostics); Assert.Equal("STXG003", diagnostic.Id); Assert.True(diagnostic.Location.IsInSource);
            Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity); Assert.Equal("System.Text.Xml", diagnostic.Descriptor.Category);
            Assert.Equal("Generated property 'CreateGeneratedOptions' or its getter conflicts with another context member. Set TypeInfoPropertyName explicitly.", diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture));
            Assert.Equal("Bad", diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan)); Assert.Equal(bad, diagnostic.Location.SourceTree!.ToString());
            Assert.Null(Assert.Single(run.Results).Exception);
            Assert.Contains("CreateGeneratedOptions", diagnostic.GetMessage(CultureInfo.InvariantCulture)); Assert.Single(Assert.Single(run.Results).GeneratedSources);
            Assert.Contains(output.GetDiagnostics(), d => string.Equals(d.Id, "CS0534", StringComparison.Ordinal) && d.Severity == DiagnosticSeverity.Error);
            var sibling = output.RemoveSyntaxTrees(output.SyntaxTrees.Single(t => string.Equals(t.ToString(), bad, StringComparison.Ordinal)));
            Assert.Equal("wire", EmitHintConsumer(sibling));
        }
    }

    [Theory]
    [InlineData("")] [InlineData("new ")]
    public void Existing_hidden_factory_method_needs_explicit_new_and_is_not_an_override(string modifier)
    {
        string context = "#nullable enable\nusing System.Text.Xml; using System.Text.Xml.Serialization; [XmlSerializable(typeof(Model))] public partial class Context:XmlSerializerContext {protected " + modifier + "XmlSerializerOptions? CreateGeneratedOptions()=>throw new System.Exception(\"hidden must not run\");}";
        const string model = "public class Model {} public static class Consumer {public static string Run()=>Context.Default.Options.WriteIndented?\"wrong\":\"ok\";}";
        foreach (bool reverse in new[] { false, true }) {
            string[] inputs = [model, context]; var (output, run) = GenerateSources(reverse ? inputs.Reverse().ToArray() : inputs);
            Assert.Empty(run.Diagnostics);
            if (modifier.Length != 0) Assert.Equal("ok", EmitHintConsumer(output));
            else {
                Assert.Contains(output.GetDiagnostics(), d => string.Equals(d.Id, "CS0114", StringComparison.Ordinal) && d.Severity == DiagnosticSeverity.Warning);
                var strict = ((CSharpCompilation)output).WithOptions(((CSharpCompilationOptions)output.Options).WithGeneralDiagnosticOption(ReportDiagnostic.Error));
                using var bytes = new MemoryStream(); var emit = strict.Emit(bytes); Assert.False(emit.Success);
                Assert.Contains(emit.Diagnostics, d => string.Equals(d.Id, "CS0114", StringComparison.Ordinal) && d.IsWarningAsError);
            }
        }
    }

    [Fact]
    public void Context_named_factory_and_metadata_named_get_prefix_are_not_falsely_reserved()
    {
        const string context = "using System.Text.Xml.Serialization; [XmlSerializable(typeof(Model),TypeInfoPropertyName=\"get_CreateGeneratedOptions\")] public partial class CreateGeneratedOptions:XmlSerializerContext {}";
        const string model = "[System.Text.Xml.Serialization.XmlRoot(\"wire\")] public class Model {} public static class Consumer {public static string Run(){var context=CreateGeneratedOptions.Default; if(!object.ReferenceEquals(context,context.Options.TypeInfoResolver)) throw new System.Exception();return context.get_CreateGeneratedOptions.RootName.Name;}}";
        foreach (bool reverse in new[] { false, true }) {
            string[] inputs = [model, context]; var (output, run) = GenerateSources(reverse ? inputs.Reverse().ToArray() : inputs);
            Assert.Empty(run.Diagnostics); Assert.Equal("wire", EmitHintConsumer(output));
        }
    }

    private const string DefaultFactoryConsumer = """
        #nullable enable
        using System; using System.IO; using System.Text; using System.Text.Xml; using System.Text.Xml.Serialization;
        public static class Consumer {
            public static string Run() {
                var a=Context.Default;var b=new Context();var c=new Context((XmlSerializerOptions?)null);
                var supplied=new XmlSerializerOptions();supplied.Converters.Add(new Offset(200));var d=new Context(supplied);
                if(Context.Constructed!=2 || Context.Factories!=0 || !supplied.IsReadOnly || !object.ReferenceEquals(d,supplied.TypeInfoResolver))throw new Exception("construction");
                var metadata=a.Entry;if(!object.ReferenceEquals(metadata,b.Entry)||!object.ReferenceEquals(metadata,c.Entry)||!object.ReferenceEquals(metadata,d.Entry)||Context.Factories!=0)throw new Exception("shared metadata");
                var external=new XmlSerializerOptions {TypeInfoResolver=a}; string plain=XmlSerializer.Serialize(new Model{Value=7},external);
                if(!plain.Contains("<Value>7</Value>")||!plain.Contains("nil=")||Context.Factories!=0)throw new Exception("external defaults");
                foreach(var context in new[]{a,b,c,d}) {
                    bool provided=object.ReferenceEquals(context,d); var value=new Model{Value=7};
                    string xml=XmlSerializer.Serialize(value,context),runtime=XmlSerializer.Serialize(value,typeof(Model),context);byte[] bytes=XmlSerializer.SerializeToUtf8Bytes(value,context);
                    if(runtime!=xml||Encoding.UTF8.GetString(bytes)!=xml||!xml.Contains(provided?"<Value>207</Value>":"<Value>107</Value>")||xml.Contains("nil=")!=provided||xml.Contains('\n')==provided)throw new Exception("defaults wire");
                    using(var output=new MemoryStream()){XmlSerializer.Serialize(output,value,context);if(!output.CanWrite||Encoding.UTF8.GetString(output.ToArray())!=xml)throw new Exception("write ownership");}
                    Check(XmlSerializer.Deserialize<Model>(xml,context));Check((Model?)XmlSerializer.Deserialize(xml,typeof(Model),context));
                    using(var input=new MemoryStream(bytes)){Check(XmlSerializer.Deserialize<Model>(input,context));if(!input.CanRead)throw new Exception("read ownership");}
                    Check(XmlSerializer.Deserialize<Model>(bytes.AsSpan(),context));
                    if(!context.Options.IsReadOnly||!object.ReferenceEquals(context,context.Options.TypeInfoResolver)||!object.ReferenceEquals(metadata,context.Entry)||context.Options.MaxDepth!=(provided?64:5))throw new Exception("owner");
                }
                if(Context.Factories!=3 || !object.ReferenceEquals(supplied,d.Options) || object.ReferenceEquals(a.Options,b.Options) || !object.ReferenceEquals(a,Context.Default))throw new Exception("publication");
                return "ok";
            }
            private static void Check(Model? model){if(model is null||model.Value!=7||model.Label is not null)throw new Exception("roundtrip");}
        }
        """;

    [Theory]
    [InlineData("", "")]
    [InlineData("GenerationMode=XmlSourceGenerationMode.Metadata", "")]
    [InlineData("WriteIndented=true", "WriteIndented = true")]
    [InlineData("WriteIndented=false", "WriteIndented = false")]
    [InlineData("IgnoreNullValues=true", "IgnoreNullValues = true")]
    [InlineData("IgnoreNullValues=false", "IgnoreNullValues = false")]
    [InlineData("AllowDtd=true", "AllowDtd = true")]
    [InlineData("AllowDtd=false", "AllowDtd = false")]
    [InlineData("PropertyNameCaseInsensitive=true", "PropertyNameCaseInsensitive = true")]
    [InlineData("PropertyNameCaseInsensitive=false", "PropertyNameCaseInsensitive = false")]
    [InlineData("MaxDepth=1", "MaxDepth = 1")]
    [InlineData("MaxDepth=64", "MaxDepth = 64")]
    [InlineData("MaxDepth=1024", "MaxDepth = 1024")]
    [InlineData("MaxCharactersInDocument=1", "MaxCharactersInDocument = 1L")]
    [InlineData("MaxCharactersInDocument=16777216", "MaxCharactersInDocument = 16777216L")]
    [InlineData("MaxCharactersInDocument=long.MaxValue", "MaxCharactersInDocument = 9223372036854775807L")]
    [InlineData("MaxCharactersFromEntities=1", "MaxCharactersFromEntities = 1L")]
    [InlineData("MaxCharactersFromEntities=1048576", "MaxCharactersFromEntities = 1048576L")]
    [InlineData("MaxCharactersFromEntities=long.MaxValue", "MaxCharactersFromEntities = 9223372036854775807L")]
    [InlineData("UnmappedMemberHandling=XmlUnmappedMemberHandling.Skip", "UnmappedMemberHandling = global::System.Text.Xml.XmlUnmappedMemberHandling.Skip")]
    [InlineData("UnmappedMemberHandling=XmlUnmappedMemberHandling.Disallow", "UnmappedMemberHandling = global::System.Text.Xml.XmlUnmappedMemberHandling.Disallow")]
    [InlineData("WriteIndented=true,IgnoreNullValues=true,AllowDtd=true,MaxDepth=8,MaxCharactersInDocument=4096,MaxCharactersFromEntities=64,UnmappedMemberHandling=XmlUnmappedMemberHandling.Disallow", "WriteIndented = true, IgnoreNullValues = true, AllowDtd = true, MaxDepth = 8, MaxCharactersInDocument = 4096L, MaxCharactersFromEntities = 64L, UnmappedMemberHandling = global::System.Text.Xml.XmlUnmappedMemberHandling.Disallow")]
    [InlineData("PropertyNameCaseInsensitive=true,WriteIndented=true", "WriteIndented = true, PropertyNameCaseInsensitive = true")]
    public void Explicit_runtime_settings_are_present_only_canonical_invariant_fresh_and_bypassed_by_supplied_options(string arguments, string assignments)
    {
        string? baseline = null; var culture = System.Globalization.CultureInfo.CurrentCulture;
        try {
            foreach (bool reverse in new[] { false, true }) {
                System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo(reverse ? "ar-SA" : "en-US");
                string requested = reverse ? string.Join(",", arguments.Split(',').Reverse()) : arguments;
                const string body = "public static int Constructors; public Context(){Constructors++;} public XmlSerializerOptions? ProbeFactory()=>CreateGeneratedOptions();";
                string runtime = string.Join(",", arguments.Split(',').Where(a => !a.StartsWith("GenerationMode", StringComparison.Ordinal)));
                string consumer = SettingsValuesConsumer.Replace("__EXPECTED__", runtime, StringComparison.Ordinal).Replace("__HAS__", assignments.Length != 0 ? "true" : "false", StringComparison.Ordinal);
                string[] inputs = [SettingsModel, SettingsContext(requested, members: body), consumer];
                var (output, run) = GenerateSources(reverse ? inputs.Reverse().ToArray() : inputs);
                Assert.Empty(run.Diagnostics); Assert.Null(Assert.Single(run.Results).Exception);
                string generated = Assert.Single(Assert.Single(run.Results).GeneratedSources).SourceText.ToString();
                if (baseline is null) baseline = generated; else Assert.Equal(baseline, generated);
                if (assignments.Length == 0) Assert.DoesNotContain("CreateGeneratedOptions", generated);
                else Assert.Contains("CreateGeneratedOptions() => new global::System.Text.Xml.XmlSerializerOptions { " + assignments + " };", generated);
                Assert.Equal("ok", EmitHintConsumer(output));
            }
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = culture; }
    }

    [Theory]
    [InlineData("MaxDepth=0")] [InlineData("MaxDepth=-1")] [InlineData("MaxDepth=1025")] [InlineData("MaxDepth=int.MinValue")] [InlineData("MaxDepth=int.MaxValue")]
    [InlineData("MaxCharactersInDocument=0")] [InlineData("MaxCharactersInDocument=-1")] [InlineData("MaxCharactersInDocument=long.MinValue")]
    [InlineData("MaxCharactersFromEntities=0")] [InlineData("MaxCharactersFromEntities=-1")] [InlineData("MaxCharactersFromEntities=long.MinValue")]
    [InlineData("UnmappedMemberHandling=(XmlUnmappedMemberHandling)(-1)")] [InlineData("UnmappedMemberHandling=(XmlUnmappedMemberHandling)2")] [InlineData("UnmappedMemberHandling=(XmlUnmappedMemberHandling)int.MinValue")]
    public void Invalid_runtime_settings_diagnose_the_argument_with_or_without_roots_and_preserve_a_valid_sibling(string setting)
    {
        string message = setting[..setting.IndexOf('=')] switch {
            "MaxDepth" => "'MaxDepth' must be an integer constant from 1 through 1024.",
            "MaxCharactersInDocument" => "'MaxCharactersInDocument' must be an integer constant from 1 through 9223372036854775807.",
            "MaxCharactersFromEntities" => "'MaxCharactersFromEntities' must be an integer constant from 1 through 9223372036854775807.",
            "UnmappedMemberHandling" => "'UnmappedMemberHandling' must be Skip (0) or Disallow (1).",
            _ => throw new InvalidOperationException("Unexpected invalid-setting fixture.")
        };
        foreach (bool reverse in new[] { false, true }) {
            string bad = SettingsContext(setting, "Bad"), plain = SettingsContext(setting, "Plain", roots: false);
            string[] inputs = [SettingsModel, bad, plain, SettingsGood];
            var (output, run) = GenerateSources(reverse ? inputs.Reverse().ToArray() : inputs);
            Assert.Null(Assert.Single(run.Results).Exception); Assert.Equal(2, run.Diagnostics.Length);
            Assert.All(run.Diagnostics, d => { Assert.Equal("STXG005", d.Id); Assert.Equal(DiagnosticSeverity.Error, d.Severity); Assert.True(d.Location.IsInSource); Assert.Equal(setting, d.Location.SourceTree!.GetText().ToString(d.Location.SourceSpan));
                Assert.Equal("System.Text.Xml", d.Descriptor.Category); Assert.Equal(message, d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)); });
            Assert.Equal(new[] { bad, plain }.Order(StringComparer.Ordinal), run.Diagnostics.Select(d => d.Location.SourceTree!.ToString()).Order(StringComparer.Ordinal));
            Assert.Single(Assert.Single(run.Results).GeneratedSources); Assert.Contains(output.GetDiagnostics(), d => string.Equals(d.Id, "CS0534", StringComparison.Ordinal));
            var rejected = output.SyntaxTrees.Where(t => string.Equals(t.ToString(), bad, StringComparison.Ordinal) || string.Equals(t.ToString(), plain, StringComparison.Ordinal)).ToArray();
            Assert.Equal("wire", EmitHintConsumer(output.RemoveSyntaxTrees(rejected)));
        }
    }

    [Fact]
    public void Duplicate_settings_and_bad_modes_do_not_mask_any_runtime_errors_before_structural_checks()
    {
        const string bad = "using System.Text.Xml; using System.Text.Xml.Serialization; [XmlSerializable(typeof(Model),GenerationMode=(XmlSourceGenerationMode)3)] [XmlSourceGenerationOptions(GenerationMode=(XmlSourceGenerationMode)2,MaxDepth=0,MaxCharactersInDocument=0,MaxCharactersFromEntities=0,UnmappedMemberHandling=(XmlUnmappedMemberHandling)2)] public class Broken {}";
        const string later = "using System.Text.Xml.Serialization; [XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode.Metadata,MaxDepth=64)] public partial class Broken {}";
        foreach (bool reverse in new[] { false, true }) {
            string[] inputs = [SettingsModel, bad, later, SettingsGood]; var (output, run) = GenerateSources(reverse ? inputs.Reverse().ToArray() : inputs);
            Assert.Null(Assert.Single(run.Results).Exception); Assert.Equal(7, run.Diagnostics.Length);
            Assert.Equal(3, run.Diagnostics.Count(d => string.Equals(d.Id, "STXG004", StringComparison.Ordinal))); Assert.Equal(4, run.Diagnostics.Count(d => string.Equals(d.Id, "STXG005", StringComparison.Ordinal)));
            Assert.Single(Assert.Single(run.Results).GeneratedSources);
            Assert.Equal("wire", EmitHintConsumer(output.RemoveSyntaxTrees(output.SyntaxTrees.Where(t => string.Equals(t.ToString(), bad, StringComparison.Ordinal) || string.Equals(t.ToString(), later, StringComparison.Ordinal)).ToArray())));
        }
    }

    [Theory]
    [InlineData("null")] [InlineData("new int[]{1}")] [InlineData("typeof(string)")] [InlineData("Missing")]
    public void Malformed_runtime_values_and_unknown_properties_never_crash_or_successfully_emit(string expression)
    {
        foreach (string name in new[] { "WriteIndented", "IgnoreNullValues", "AllowDtd", "MaxDepth", "MaxCharactersInDocument", "MaxCharactersFromEntities", "UnmappedMemberHandling", "PropertyNameCaseInsensitive" }) {
            var (output, run) = GenerateSources(SettingsModel, SettingsContext(name + "=" + expression));
            Assert.Null(Assert.Single(run.Results).Exception); Assert.Contains(output.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error && !string.Equals(d.Id, "CS0534", StringComparison.Ordinal));
            using var bytes = new MemoryStream(); Assert.False(output.Emit(bytes).Success);
        }
        var (unknown, result) = GenerateSources(SettingsModel, SettingsContext("WriteIndented=true,DefinitelyUnknown=true"));
        Assert.Null(Assert.Single(result.Results).Exception); Assert.Contains(unknown.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error && !string.Equals(d.Id, "CS0534", StringComparison.Ordinal));
        using var pe = new MemoryStream(); Assert.False(unknown.Emit(pe).Success);
    }

    [Theory]
    [InlineData("protected override XmlSerializerOptions? CreateGeneratedOptions()=>null;")]
    [InlineData("protected new XmlSerializerOptions? CreateGeneratedOptions()=>null;")]
    [InlineData("private int CreateGeneratedOptions;")]
    [InlineData("public object CreateGeneratedOptions(int value)=>new();")]
    [InlineData("public new object CreateGeneratedOptions=>new();")]
    [InlineData("public new class CreateGeneratedOptions {}")]
    public void Runtime_settings_reject_own_factory_members_across_partials_instead_of_ignoring_requests(string member)
    {
        string declaration = SettingsContext("WriteIndented=false", "Bad");
        string implementation = "#nullable enable\nusing System.Text.Xml; public partial class Bad {" + member + "}";
        foreach (bool reverse in new[] { false, true }) {
            string[] inputs = [SettingsModel, declaration, implementation, SettingsGood]; var (output, run) = GenerateSources(reverse ? inputs.Reverse().ToArray() : inputs);
            var diagnostic = Assert.Single(run.Diagnostics); Assert.Equal("STXG003", diagnostic.Id); Assert.Contains("CreateGeneratedOptions", diagnostic.GetMessage(CultureInfo.InvariantCulture));
            Assert.Contains(output.GetDiagnostics(), d => string.Equals(d.Id, "CS0534", StringComparison.Ordinal)); Assert.Single(Assert.Single(run.Results).GeneratedSources);
            Assert.Equal("wire", EmitHintConsumer(output.RemoveSyntaxTrees(output.SyntaxTrees.Where(t => string.Equals(t.ToString(), declaration, StringComparison.Ordinal) || string.Equals(t.ToString(), implementation, StringComparison.Ordinal)).ToArray())));
        }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Factory_context_name_is_rejected_only_when_an_override_would_be_emitted(bool explicitSetting)
    {
        string declaration = SettingsContext(explicitSetting ? "WriteIndented=false" : "", "CreateGeneratedOptions");
        string consumer = "public static class Consumer {public static string Run()=>CreateGeneratedOptions.Default.Entry.RootName.Name;}";
        foreach (bool reverse in new[] { false, true }) {
            string[] inputs = [SettingsModel, declaration, consumer]; var (output, run) = GenerateSources(reverse ? inputs.Reverse().ToArray() : inputs);
            if (explicitSetting) { Assert.Equal("STXG003", Assert.Single(run.Diagnostics).Id); Assert.Empty(Assert.Single(run.Results).GeneratedSources); }
            else { Assert.Empty(run.Diagnostics); Assert.Equal("wire", EmitHintConsumer(output)); }
        }
    }

    [Fact]
    public void Generated_factory_has_no_getter_reservation_and_settings_alone_do_not_register_types()
    {
        string declaration = SettingsContext("WriteIndented=true", members: "public int get_CreateGeneratedOptions()=>42;");
        const string consumer = "public static class Consumer {public static string Run(){var c=Context.Default;if(!c.Options.WriteIndented||c.get_CreateGeneratedOptions()!=42)throw new System.Exception();return c.Entry.RootName.Name;}}";
        foreach (bool reverse in new[] { false, true }) {
            string[] inputs = [SettingsModel, declaration, consumer, SettingsContext("AllowDtd=true", "Plain", roots: false)];
            var (output, run) = GenerateSources(reverse ? inputs.Reverse().ToArray() : inputs);
            Assert.Empty(run.Diagnostics); Assert.Single(Assert.Single(run.Results).GeneratedSources); Assert.Equal("wire", EmitHintConsumer(output));
        }
        var (inherited, result) = GenerateSources("using System.Text.Xml.Serialization; [XmlSourceGenerationOptions(WriteIndented=true)] public class Base {} public class Derived:Base {} public static class Consumer {public static string Run()=>typeof(Derived).GetCustomAttributes(typeof(XmlSourceGenerationOptionsAttribute),true).Length.ToString();}");
        Assert.Empty(result.Diagnostics); Assert.Empty(Assert.Single(result.Results).GeneratedSources); Assert.Equal("0", EmitHintConsumer(inherited));
    }

    [Fact]
    public void Generated_settings_preserve_primary_and_user_owned_constructor_authority()
    {
        const string contexts = """
            #nullable enable
            using System.Text.Xml; using System.Text.Xml.Serialization;
            [XmlSourceGenerationOptions(WriteIndented=true)] [XmlSerializable(typeof(Model),TypeInfoPropertyName="Entry")]
            public partial class Primary(XmlSerializerOptions? options):XmlSerializerContext(options) {public Primary():this(null){}}
            [XmlSourceGenerationOptions(WriteIndented=true)] [XmlSerializable(typeof(Model),TypeInfoPropertyName="Entry")]
            public partial class User:XmlSerializerContext {
                public User():base(new XmlSerializerOptions {WriteIndented=false}){}
                public User(XmlSerializerOptions? options):this(){}
            }
            public static class Consumer {public static string Run(){
                var supplied=new XmlSerializerOptions();var primary=new Primary(supplied);
                if(!Primary.Default.Options.WriteIndented||!new Primary(null).Options.WriteIndented||primary.Options.WriteIndented||!object.ReferenceEquals(supplied,primary.Options))throw new System.Exception("primary");
                var ignored=new XmlSerializerOptions {WriteIndented=true};var user=new User(ignored);
                if(User.Default.Options.WriteIndented||new User(null).Options.WriteIndented||user.Options.WriteIndented||ignored.IsReadOnly||ignored.TypeInfoResolver is not null)throw new System.Exception("user authority");
                return "ok";
            }}
            """;
        foreach (bool reverse in new[] { false, true }) {
            string[] inputs = [SettingsModel, contexts]; var (output, run) = GenerateSources(reverse ? inputs.Reverse().ToArray() : inputs);
            Assert.Empty(run.Diagnostics); Assert.Equal(2, Assert.Single(run.Results).GeneratedSources.Length); Assert.Equal("ok", EmitHintConsumer(output));
        }
    }

    [Fact]
    public void Explicit_false_case_setting_still_participates_in_factory_name_collision_checks()
    {
        var (output, run) = GenerateSources(SettingsModel, SettingsContext("PropertyNameCaseInsensitive=false", "CreateGeneratedOptions"));
        Assert.Equal("STXG003", Assert.Single(run.Diagnostics).Id);
        Assert.Empty(Assert.Single(run.Results).GeneratedSources);
        Assert.Contains(output.GetDiagnostics(), d => string.Equals(d.Id, "CS0534", StringComparison.Ordinal));
    }

    private const string SettingsModel = "#nullable enable\n[System.Text.Xml.Serialization.XmlRoot(\"wire\")] public class Model {public static int Created;public Model(){Created++;}public int Value{get;set;}public string? Label{get;set;}}";
    private const string SettingsGood = "using System.Text.Xml.Serialization; [XmlSerializable(typeof(Model),TypeInfoPropertyName=\"Entry\")] public partial class Good:XmlSerializerContext {} public static class Consumer {public static string Run()=>Good.Default.Entry.RootName.Name;}";
    private static string SettingsContext(string arguments, string name = "Context", string members = "", bool roots = true) =>
        "#nullable enable\nusing System; using System.Text.Xml; using System.Text.Xml.Serialization; [XmlSourceGenerationOptions(" + arguments + ")] " +
        (roots ? "[XmlSerializable(typeof(Model),TypeInfoPropertyName=\"Entry\")] public partial class " + name + ":XmlSerializerContext" : "public class " + name) + " {" + members + "}";
    private const string SettingsValuesConsumer = """
        #nullable enable
        using System; using System.Text.Xml;
        public static class Consumer {
            public static string Run() {
                var expected=new XmlSerializerOptions {__EXPECTED__};var a=Context.Default;var b=new Context();var c=new Context((XmlSerializerOptions?)null);
                var supplied=new XmlSerializerOptions {WriteIndented=!expected.WriteIndented,IgnoreNullValues=!expected.IgnoreNullValues,AllowDtd=!expected.AllowDtd,PropertyNameCaseInsensitive=!expected.PropertyNameCaseInsensitive,
                    MaxDepth=expected.MaxDepth==1?2:1,MaxCharactersInDocument=expected.MaxCharactersInDocument==1?2:1,MaxCharactersFromEntities=expected.MaxCharactersFromEntities==1?2:1,
                    UnmappedMemberHandling=expected.UnmappedMemberHandling==XmlUnmappedMemberHandling.Skip?XmlUnmappedMemberHandling.Disallow:XmlUnmappedMemberHandling.Skip};
                var d=new Context(supplied);var metadata=a.Entry;
                if(Model.Created!=0||Context.Constructors!=2||!object.ReferenceEquals(metadata,b.Entry)||!object.ReferenceEquals(metadata,c.Entry)||!object.ReferenceEquals(metadata,d.Entry))throw new Exception("construction/metadata");
                var raw1=a.ProbeFactory();var raw2=a.ProbeFactory();
                bool has=__HAS__;if(has){if(raw1 is null||raw2 is null||object.ReferenceEquals(raw1,raw2)||raw1.IsReadOnly||raw2.IsReadOnly||raw1.TypeInfoResolver is not null||raw2.TypeInfoResolver is not null)throw new Exception("fresh factory");Check(expected,raw1);Check(expected,raw2);}
                else if(raw1 is not null||raw2 is not null)throw new Exception("unexpected override");
                foreach(var context in new[]{a,b,c}) {var actual=context.Options;Check(expected,actual);if(!actual.IsReadOnly||!object.ReferenceEquals(context,actual.TypeInfoResolver)||!object.ReferenceEquals(actual,context.Options))throw new Exception("owner");}
                Check(supplied,d.Options);if(!object.ReferenceEquals(supplied,d.Options)||!supplied.IsReadOnly||!object.ReferenceEquals(d,supplied.TypeInfoResolver)||object.ReferenceEquals(a.Options,b.Options)||Model.Created!=0)throw new Exception("supplied/isolation");
                if(supplied.WriteIndented==expected.WriteIndented||supplied.IgnoreNullValues==expected.IgnoreNullValues||supplied.AllowDtd==expected.AllowDtd||supplied.PropertyNameCaseInsensitive==expected.PropertyNameCaseInsensitive||supplied.MaxDepth==expected.MaxDepth||supplied.MaxCharactersInDocument==expected.MaxCharactersInDocument||supplied.MaxCharactersFromEntities==expected.MaxCharactersFromEntities||supplied.UnmappedMemberHandling==expected.UnmappedMemberHandling)throw new Exception("supplied settings merged");
                return "ok";
            }
            private static void Check(XmlSerializerOptions e,XmlSerializerOptions a){if(e.WriteIndented!=a.WriteIndented||e.IgnoreNullValues!=a.IgnoreNullValues||e.AllowDtd!=a.AllowDtd||e.PropertyNameCaseInsensitive!=a.PropertyNameCaseInsensitive||e.MaxDepth!=a.MaxDepth||e.MaxCharactersInDocument!=a.MaxCharactersInDocument||e.MaxCharactersFromEntities!=a.MaxCharactersFromEntities||e.UnmappedMemberHandling!=a.UnmappedMemberHandling||a.Converters.Count!=0)throw new Exception("settings");}
        }
        """;

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Typed_string_consumers_use_explicit_options_not_metadata_context_ownership(bool reverse)
    {
        const string models = """
            #nullable enable
            using System;
            using System.Text.Xml;
            using System.Text.Xml.Serialization;
            [XmlRoot("wire", Namespace="urn:wire")] public class Model { public int Value {get;set;} public string? Label {get;set;} }
            [XmlSerializable(typeof(Model), TypeInfoPropertyName="Entry")]
            [XmlSourceGenerationOptions(WriteIndented=true, IgnoreNullValues=true)]
            public partial class Context : XmlSerializerContext { }
            [XmlSerializable(typeof(Model), TypeInfoPropertyName="Entry")]
            public partial class UnusedOwner : XmlSerializerContext {
                public static int Calls;
                protected override XmlSerializerOptions? CreateGeneratedOptions() { Calls++; throw new Exception("owner factory"); }
            }
            """;
        const string consumer = """
            #nullable enable
            using System;
            using System.Text.Xml;
            using System.Text.Xml.Serialization;
            using System.Text.Xml.Serialization.Metadata;
            using S=System.Text.Xml.XmlSerializer;
            public class Offset : XmlConverter<int> {
                readonly int amount; public Offset(int value) {amount=value;}
                public override int Read(CoreXmlReader reader, XmlSerializerOptions options) => reader.ReadElementContentAsInt()-amount;
                public override void Write(CoreXmlWriter writer,int value,XmlSerializerOptions options) => writer.WriteValue(value+amount);
            }
            public static class Consumer {
                public static string Run() {
                    var ao=new XmlSerializerOptions{IgnoreNullValues=true};ao.Converters.Add(new Offset(100));
                    var bo=new XmlSerializerOptions{WriteIndented=true};bo.Converters.Add(new Offset(200));
                    var a=new Context(ao);var b=new Context(bo);var info=a.Entry;var value=new Model{Value=7};
                    if(!ReferenceEquals(info,b.Entry)||!ReferenceEquals(info,a.GetTypeInfo(typeof(Model))))throw new Exception("definition identity");
                    string ax=S.Serialize(value,ao,info),bx=S.Serialize(value,bo,info);
                    if(!ax.Contains(">107<")||ax.Contains("Label")||!bx.Contains(">207<")||!bx.Contains("nil=")||!bx.Contains("\n"))throw new Exception("options isolation");
                    if(S.Deserialize(ax,ao,info)!.Value!=7||S.Deserialize(bx,bo,info)!.Value!=7)throw new Exception("roundtrip");
                    var external=new XmlSerializerOptions{TypeInfoResolver=a};external.Converters.Add(new Offset(300));
                    var foreignInfo=UnusedOwner.Default.Entry;
                    string ex=S.Serialize(value,external,foreignInfo);
                    if(!ex.Contains(">307<")||S.Deserialize(ex,external,foreignInfo)!.Value!=7||UnusedOwner.Calls!=0)throw new Exception("external owner");
                    var manual=new XmlTypeInfo<Model>("manual",()=>new Model(),info.Properties,"urn:manual");
                    string mx=S.Serialize(value,ao,manual);
                    if(!mx.Contains("<manual")||!mx.Contains("urn:manual")||S.Deserialize(mx,ao,manual)!.Value!=7)throw new Exception("manual root");
                    if(S.Serialize(value,ao)!=ax||!ReferenceEquals(a.Entry,info)||!ReferenceEquals(ao.TypeInfoResolver,a))throw new Exception("cache or owner mutation");
                    return "ok";
                }
            }
            """;
        var (output, run) = GenerateSources(reverse ? new[] { consumer, models } : new[] { models, consumer });
        Assert.Empty(run.Diagnostics); Assert.Equal(2, Assert.Single(run.Results).GeneratedSources.Length);
        Assert.Equal("ok", EmitHintConsumer(output));
    }

    [Theory]
    [InlineData("S.Serialize(model, info)")]
    [InlineData("S.Deserialize<Model>(\"<wire/>\", info)")]
    [InlineData("S.Serialize(model, info, options)")]
    [InlineData("S.Deserialize<Model>(\"<wire/>\", info, options)")]
    [InlineData("S.Serialize(model, options, wrong)")]
    [InlineData("S.Deserialize<Model>(\"<wire/>\", options, wrong)")]
    public void Typed_string_metadata_requires_correct_definition_and_explicit_options(string expression)
    {
        var (output, run) = GenerateSources(TypedStringProbe(expression));
        Assert.Empty(run.Diagnostics);
        // Preserve the original call: base metadata now admits it, with value compatibility checked at runtime.
        if (string.Equals(expression, "S.Serialize(model, options, wrong)", StringComparison.Ordinal)) {
            Assert.DoesNotContain(output.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
            var call = Assert.Single(output.SyntaxTrees).GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>().Single();
            var method = Assert.IsAssignableFrom<IMethodSymbol>(output.GetSemanticModel(call.SyntaxTree).GetSymbolInfo(call).Symbol);
            Assert.False(method.IsGenericMethod); Assert.Equal("XmlTypeInfo", method.Parameters[^1].Type.Name);
            Assert.Equal("ok", EmitHintConsumer(output)); return;
        }
        Assert.Contains(output.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
        using var pe = new MemoryStream(); Assert.False(output.Emit(pe).Success);
    }

    [Theory]
    [InlineData("S.Serialize(model, options, info)", true)]
    [InlineData("S.Deserialize(\"<wire/>\", options, info)", true)]
    [InlineData("S.Serialize(value:model, typeInfo:info, options:options)", true)]
    [InlineData("S.Deserialize<Model>(typeInfo:info, options:options, xml:\"<wire/>\")", true)]
    [InlineData("S.Serialize(model, null, options)", false)]
    [InlineData("S.Serialize(model, (System.Type)null, options)", false)]
    [InlineData("S.Serialize<object>(stream, null, options)", false)]
    [InlineData("S.Serialize<System.IO.Stream>(stream, null, options)", false)]
    [InlineData("S.Serialize(stream, options, (XmlSerializerOptions)null)", false)]
    [InlineData("S.Deserialize(\"<wire/>\", (System.Type)null, options)", false)]
    public void Typed_string_and_legacy_consumer_symbols_are_explicit(string expression, bool typed)
    {
        var (output, run) = GenerateSources(TypedStringProbe(expression)); Assert.Empty(run.Diagnostics);
        var syntax = Assert.Single(output.SyntaxTrees).GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>().Single();
        var method = Assert.IsAssignableFrom<IMethodSymbol>(output.GetSemanticModel(syntax.SyntaxTree).GetSymbolInfo(syntax).Symbol);
        Assert.Equal(typed, string.Equals(method.Parameters[^1].Name, "typeInfo", StringComparison.Ordinal));
        if (typed) { Assert.Equal("options", method.Parameters[1].Name); Assert.All(method.Parameters, p => Assert.False(p.IsOptional)); }
        Assert.Equal("ok", EmitHintConsumer(output));
    }

    [Theory]
    [InlineData("S.Serialize(model, null, info)")]
    [InlineData("S.Serialize(model, options, null)")]
    [InlineData("S.Deserialize<Model>(\"<wire/>\", null, info)")]
    [InlineData("S.Deserialize<Model>(\"<wire/>\", options, null)")]
    [InlineData("S.Deserialize<Model>(null, options, info)")]
    public void Typed_string_required_reference_arguments_expose_nullable_warnings(string expression)
    {
        var (output, run) = GenerateSources("#nullable enable\n" + TypedStringProbe(expression).Replace("#nullable disable", ""));
        Assert.Empty(run.Diagnostics);
        // Keep the original null-input row: string/Stream typed routes now require an explicit source type.
        if (string.Equals(expression, "S.Deserialize<Model>(null, options, info)", StringComparison.Ordinal)) {
            Assert.Contains(output.GetDiagnostics(), d => string.Equals(d.Id, "CS0121", StringComparison.Ordinal));
            using var failed = new MemoryStream(); Assert.False(output.Emit(failed).Success); return;
        }
        Assert.DoesNotContain(output.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains(output.GetDiagnostics(), d => string.Equals(d.Id, "CS8625", StringComparison.Ordinal));
        using var pe = new MemoryStream(); Assert.True(output.Emit(pe).Success);
    }

    private static string TypedStringProbe(string expression) => """
        #nullable disable
        using System.Text.Xml;
        using System.Text.Xml.Serialization.Metadata;
        using S=System.Text.Xml.XmlSerializer;
        public class Model { public int Value {get;set;} }
        public static class Consumer {
            public static string Run()=>"ok";
            public static void CompileOnly(Model model,System.IO.Stream stream,XmlSerializerOptions options,XmlTypeInfo<Model> info,XmlTypeInfo<string> wrong) {
        """ + expression + ";}}";

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Generated_typed_IO_consumers_keep_actual_options_and_root_authority(bool reverse)
    {
        const string models = """
            #nullable enable
            using System;
            using System.Text.Xml;
            using System.Text.Xml.Serialization;
            [XmlRoot("wire",Namespace="urn:wire")] public class Model {public int Value{get;set;} public string? Label{get;set;}}
            [XmlSerializable(typeof(Model),TypeInfoPropertyName="Entry")]
            [XmlSourceGenerationOptions(WriteIndented=true,IgnoreNullValues=true)]
            public partial class Context : XmlSerializerContext { }
            [XmlSerializable(typeof(Model),TypeInfoPropertyName="Entry")]
            public partial class UnusedOwner : XmlSerializerContext {
                public static int Calls;
                protected override XmlSerializerOptions? CreateGeneratedOptions(){Calls++;throw new Exception("owner hook");}
            }
            """;
        const string consumer = """
            #nullable enable
            using System;
            using System.IO;
            using System.Text;
            using System.Text.Xml;
            using System.Text.Xml.Serialization;
            using System.Text.Xml.Serialization.Metadata;
            using S=System.Text.Xml.XmlSerializer;
            public class Offset : XmlConverter<int> {
                readonly int amount; public Offset(int value){amount=value;}
                public override int Read(CoreXmlReader reader,XmlSerializerOptions options)=>reader.ReadElementContentAsInt()-amount;
                public override void Write(CoreXmlWriter writer,int value,XmlSerializerOptions options)=>writer.WriteValue(value+amount);
            }
            public static class Consumer {
                public static string Run(){
                    var custom=new XmlSerializerOptions();custom.Converters.Add(new Offset(100));var context=new Context(custom);
                    var external=new XmlSerializerOptions{TypeInfoResolver=context,IgnoreNullValues=true};external.Converters.Add(new Offset(200));
                    var value=new Model{Value=7,Label="é😀<&\r\n"};var shared=context.Entry;
                    foreach(var options in new[]{Context.Default.Options,custom,external}){
                        foreach(var info in new[]{shared,UnusedOwner.Default.Entry,new XmlTypeInfo<Model>("manual",()=>new Model(),shared.Properties,"urn:manual")}){
                            string expected=S.Serialize(value,options,info);byte[] bytes=S.SerializeToUtf8Bytes(value,options,info);
                            if(!bytes.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(expected))||bytes[0]!=60)throw new Exception("UTF8 wire");
                            using var output=new MemoryStream();S.Serialize(output,value,options,info);
                            if(!output.CanWrite||!output.ToArray().AsSpan().SequenceEqual(bytes))throw new Exception("write ownership");
                            using var input=new MemoryStream(bytes);var a=S.Deserialize(input,options,info);var b=S.Deserialize(bytes.AsSpan(),options,info);
                            if(!input.CanRead||a is null||b is null||a.Value!=7||b.Value!=7||a.Label!=value.Label||b.Label!=value.Label)throw new Exception("read owner/value");
                        }
                    }
                    if(UnusedOwner.Calls!=0||!ReferenceEquals(shared,context.GetTypeInfo(typeof(Model))))throw new Exception("definition owner");
                    return "ok";
                }
            }
            """;
        var (output, run) = GenerateSources(reverse ? new[] { consumer, models } : new[] { models, consumer });
        Assert.Empty(run.Diagnostics); Assert.Equal("ok", EmitHintConsumer(output));
    }

    [Theory]
    [InlineData("S.SerializeToUtf8Bytes(model, options, info)")]
    [InlineData("S.Serialize(stream, model, options, info)")]
    [InlineData("S.Deserialize(stream, options, info)")]
    [InlineData("S.Deserialize(default(System.ReadOnlySpan<byte>), options, info)")]
    [InlineData("S.SerializeToUtf8Bytes(value:model, typeInfo:info, options:options)")]
    [InlineData("S.Serialize(utf8Xml:stream, value:model, typeInfo:info, options:options)")]
    [InlineData("S.Deserialize<Model>(xml:stream, typeInfo:info, options:options)")]
    [InlineData("S.Deserialize<Model>(utf8Xml:default(System.ReadOnlySpan<byte>), typeInfo:info, options:options)")]
    public void Typed_IO_compile_only_probes_select_required_metadata_last_methods(string expression)
    {
        var (output, run) = GenerateSources(TypedStringProbe(expression)); Assert.Empty(run.Diagnostics);
        var syntax = Assert.Single(output.SyntaxTrees).GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>().Single();
        var method = Assert.IsAssignableFrom<IMethodSymbol>(output.GetSemanticModel(syntax.SyntaxTree).GetSymbolInfo(syntax).Symbol);
        Assert.Equal("typeInfo", method.Parameters[^1].Name); Assert.Equal("options", method.Parameters[^2].Name); Assert.All(method.Parameters, p => Assert.False(p.IsOptional));
        Assert.Equal("ok", EmitHintConsumer(output));
    }

    [Theory]
    [InlineData("S.SerializeToUtf8Bytes(model, info)")]
    [InlineData("S.Serialize(stream, model, info)")]
    [InlineData("S.Deserialize<Model>(stream, info)")]
    [InlineData("S.Deserialize<Model>(default(System.ReadOnlySpan<byte>), info)")]
    [InlineData("S.SerializeToUtf8Bytes(model, options, wrong)")]
    [InlineData("S.Serialize(stream, model, options, wrong)")]
    [InlineData("S.Deserialize<Model>(stream, options, wrong)")]
    [InlineData("S.Deserialize<Model>(default(System.ReadOnlySpan<byte>), options, wrong)")]
    public void Typed_IO_requires_options_and_matching_typed_metadata(string expression)
    {
        var (output, run) = GenerateSources(TypedStringProbe(expression)); Assert.Empty(run.Diagnostics);
        // Keep both original wrong-write rows: base metadata now binds, with runtime value checks.
        if (expression is "S.SerializeToUtf8Bytes(model, options, wrong)" or "S.Serialize(stream, model, options, wrong)") {
            Assert.DoesNotContain(output.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
            var call = Assert.Single(output.SyntaxTrees).GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>().Single();
            var method = Assert.IsAssignableFrom<IMethodSymbol>(output.GetSemanticModel(call.SyntaxTree).GetSymbolInfo(call).Symbol);
            Assert.False(method.IsGenericMethod); Assert.Equal("XmlTypeInfo", method.Parameters[^1].Type.Name);
            Assert.Equal("ok", EmitHintConsumer(output)); return;
        }
        Assert.Contains(output.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
        using var pe = new MemoryStream(); Assert.False(output.Emit(pe).Success);
    }

    [Theory]
    [InlineData("S.Deserialize<Model>(null, options, info)")]
    [InlineData("S.Deserialize<Model>(default, options, info)")]
    [InlineData("S.Deserialize<Model>(xml:null, options:options, typeInfo:info)")]
    public void Typed_IO_exposes_null_input_overload_migration_without_rewriting_old_calls(string expression)
    {
        var (output, run) = GenerateSources(TypedStringProbe(expression)); Assert.Empty(run.Diagnostics);
        Assert.Contains(output.GetDiagnostics(), d => string.Equals(d.Id, "CS0121", StringComparison.Ordinal));
        using var pe = new MemoryStream(); Assert.False(output.Emit(pe).Success);
    }

    [Theory]
    [InlineData("S.Deserialize<Model>((string?)null, options, info)")]
    [InlineData("S.Deserialize<Model>((System.IO.Stream?)null, options, info)")]
    public void Typed_IO_typed_null_migration_still_reports_nonnull_source_warning(string expression)
    {
        var (output, run) = GenerateSources("#nullable enable\n" + TypedStringProbe(expression).Replace("#nullable disable", ""));
        Assert.Empty(run.Diagnostics); Assert.DoesNotContain(output.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains(output.GetDiagnostics(), d => string.Equals(d.Id, "CS8625", StringComparison.Ordinal));
        using var pe = new MemoryStream(); Assert.True(output.Emit(pe).Success);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Generated_base_metadata_strings_keep_actual_owner_and_definition(bool reverse)
    {
        const string models = """
            #nullable enable
            using System;using System.Text.Xml;using System.Text.Xml.Serialization;
            [XmlRoot("generated")] public class Model {public int Value{get;set;}public Model? Next{get;set;}}
            [XmlSerializable(typeof(Model),TypeInfoPropertyName="Entry")] public partial class Context:XmlSerializerContext{}
            [XmlSerializable(typeof(Model),TypeInfoPropertyName="Entry")] public partial class Origin:XmlSerializerContext{
                public static int Calls;protected override XmlSerializerOptions? CreateGeneratedOptions(){Calls++;throw new Exception("origin options");}
            }
            """;
        const string consumer = """
            #nullable enable
            using System;using System.Text.Xml;using System.Text.Xml.Serialization;using System.Text.Xml.Serialization.Metadata;using S=System.Text.Xml.XmlSerializer;
            public class Offset:XmlConverter<int>{readonly int amount;public Offset(int a){amount=a;}public override int Read(CoreXmlReader r,XmlSerializerOptions o)=>r.ReadElementContentAsInt()-amount;public override void Write(CoreXmlWriter w,int v,XmlSerializerOptions o)=>w.WriteValue(v+amount);}
            public static class Consumer{public static string Run(){
                var supplied=new XmlSerializerOptions();supplied.Converters.Add(new Offset(10));var context=new Context(supplied);
                var external=new XmlSerializerOptions{TypeInfoResolver=context};external.Converters.Add(new Offset(20));
                var second=new Context(new XmlSerializerOptions());object value=new Model{Value=7,Next=new Model{Value=8}};
                XmlTypeInfo original=context.Entry;XmlTypeInfo origin=Origin.Default.Entry;
                XmlTypeInfo manual=new XmlTypeInfo(typeof(Model),"manual",()=>new Model(),original.Properties);
                foreach(var options in new[]{context.Options,second.Options,external})foreach(var info in new[]{original,origin,manual}){
                    string xml=S.Serialize(value,options,info);var copy=(Model?)S.Deserialize(xml,options,info);
                    if(copy?.Value!=7||copy.Next?.Value!=8||!xml.StartsWith("<"+info.RootName.Name,StringComparison.Ordinal))throw new Exception("owner/root/self");
                    if(info!=manual&&xml!=S.Serialize((Model)value,options,context.Entry))throw new Exception("generic discrepancy");
                }
                if(Origin.Calls!=0||!ReferenceEquals(original,context.GetTypeInfo(typeof(Model))))throw new Exception("metadata owner");return "ok";
            }}
            """;
        var (output, run) = GenerateSources(reverse ? new[] { consumer, models } : new[] { models, consumer });
        Assert.Empty(run.Diagnostics); Assert.Equal("ok", EmitHintConsumer(output));
    }

    [Theory]
    [InlineData("S.Serialize(boxed, options, info)", false, "String")]
    [InlineData("S.Serialize(model, options, info)", false, "String")]
    [InlineData("S.Deserialize(\"<m/>\", options, info)", false, "Object")]
    [InlineData("S.Serialize(value:boxed, typeInfo:info, options:options)", false, "String")]
    [InlineData("S.Deserialize(xml:\"<m/>\", typeInfo:info, options:options)", false, "Object")]
    [InlineData("S.Serialize(model, options, typed)", true, "String")]
    [InlineData("S.Deserialize(\"<m/>\", options, typed)", true, "Model")]
    [InlineData("S.Serialize(boxed, options, typed)", false, "String")]
    [InlineData("S.Serialize(model, options, (XmlTypeInfo)null)", false, "String")]
    [InlineData("S.Deserialize(\"<m/>\", options, (XmlTypeInfo)null)", false, "Object")]
    [InlineData("S.Serialize(model, options, (XmlTypeInfo<Model>)null)", true, "String")]
    [InlineData("S.Deserialize(\"<m/>\", options, (XmlTypeInfo<Model>)null)", true, "Model")]
    [InlineData("S.Serialize(model, options, null)", true, "String")]
    [InlineData("S.Serialize(model, options, wrong)", false, "String")]
    public void Base_metadata_compile_only_symbols_distinguish_generic_and_runtime_roots(string expression, bool generic, string result)
    {
        var (output, run) = GenerateSources(UntypedStringProbe(expression)); Assert.Empty(run.Diagnostics);
        var call = Assert.Single(output.SyntaxTrees).GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>().Single();
        var method = Assert.IsAssignableFrom<IMethodSymbol>(output.GetSemanticModel(call.SyntaxTree).GetSymbolInfo(call).Symbol);
        Assert.Equal(generic, method.IsGenericMethod); Assert.Equal(result, method.ReturnType.Name);
        Assert.Equal("options", method.Parameters[1].Name); Assert.Equal("typeInfo", method.Parameters[2].Name);
        Assert.Equal("System.Text.Xml.XmlSerializerOptions", method.Parameters[1].Type.ToDisplayString());
        Assert.Equal(generic, ((INamedTypeSymbol)method.Parameters[2].Type).IsGenericType); Assert.All(method.Parameters, p => Assert.False(p.IsOptional));
        Assert.Equal("ok", EmitHintConsumer(output));
    }

    [Theory]
    [InlineData("S.Serialize(boxed, info)")]
    [InlineData("S.Deserialize(\"<m/>\", info)")]
    [InlineData("S.Serialize(boxed, info, options)")]
    [InlineData("S.Deserialize(\"<m/>\", info, options)")]
    [InlineData("S.Serialize<Model>(model, options, wrong)")]
    [InlineData("S.Deserialize<Model>(\"<m/>\", options, info)")]
    public void Base_metadata_does_not_invent_owner_or_erase_explicit_generic_type_checks(string expression)
    {
        var (output, run) = GenerateSources(UntypedStringProbe(expression)); Assert.Empty(run.Diagnostics);
        Assert.Contains(output.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
        using var pe = new MemoryStream(); Assert.False(output.Emit(pe).Success);
    }

    [Fact]
    public void Function_pointer_root_is_rejected_before_nil_or_preparation()
    {
        const string source = """
            #nullable enable
            using System;using System.Text.Xml;using System.Text.Xml.Serialization.Metadata;using S=System.Text.Xml.XmlSerializer;
            public static class Consumer{public static unsafe string Run(){
                var info=new XmlTypeInfo(typeof(delegate*<void>),"f",null,Array.Empty<XmlPropertyInfo>());var options=new XmlSerializerOptions();
                foreach(bool write in new[]{true,false}){try{if(write)S.Serialize(null,options,info);else S.Deserialize("<f xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>",options,info);throw new Exception("accepted pointer");}catch(NotSupportedException ex){if(!ex.Message.Contains("XML metadata root",StringComparison.Ordinal)||options.IsReadOnly)throw;}}
                return "ok";
            }}
            """;
        var (output, run) = GenerateSources(source); Assert.Empty(run.Diagnostics);
        output = output.WithOptions(((CSharpCompilationOptions)output.Options).WithAllowUnsafe(true));
        Assert.Equal("ok", EmitHintConsumer(output));
    }

    private static string UntypedStringProbe(string expression) => """
        #nullable disable
        using System.Text.Xml;using System.Text.Xml.Serialization.Metadata;using S=System.Text.Xml.XmlSerializer;
        public class Model{public int Value{get;set;}}
        public static class Consumer{public static string Run()=>"ok";
        public static void CompileOnly(object boxed,Model model,System.IO.Stream stream,XmlSerializerOptions options,XmlTypeInfo info,XmlTypeInfo<Model> typed,XmlTypeInfo<string> wrong){
        """ + expression + ";}}";

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Generated_base_metadata_IO_keeps_actual_owner_and_operation_local_roots(bool reverse)
    {
        const string models = """
            #nullable enable
            using System;using System.Collections.Generic;using System.Text.Xml;using System.Text.Xml.Serialization;
            [XmlRoot("generated")]public class Model{public int Value{get;set;}public Model? Next{get;set;}public List<Model>? Items{get;set;}public Dictionary<string,Model>? Map{get;set;}}
            [XmlSerializable(typeof(Model),TypeInfoPropertyName="Entry")]public partial class Context:XmlSerializerContext{}
            [XmlSerializable(typeof(Model),TypeInfoPropertyName="Entry")]public partial class Origin:XmlSerializerContext{public static int Calls;protected override XmlSerializerOptions? CreateGeneratedOptions(){Calls++;throw new Exception("origin");}}
            """;
        const string consumer = """
            #nullable enable
            using System;using System.IO;using System.Text;using System.Text.Xml;using System.Text.Xml.Serialization;using System.Text.Xml.Serialization.Metadata;using S=System.Text.Xml.XmlSerializer;
            public class Offset:XmlConverter<int>{readonly int n;public Offset(int value){n=value;}public override int Read(CoreXmlReader r,XmlSerializerOptions o)=>r.ReadElementContentAsInt()-n;public override void Write(CoreXmlWriter w,int v,XmlSerializerOptions o)=>w.WriteValue(v+n);}
            public static class Consumer{public static string Run(){
                var custom=new XmlSerializerOptions();custom.Converters.Add(new Offset(10));var context=new Context(custom);
                var external=new XmlSerializerOptions{TypeInfoResolver=context};external.Converters.Add(new Offset(20));
                object value=new Model{Value=7,Next=new Model{Value=8},Items=new(){new Model{Value=9}},Map=new(){["k"]=new Model{Value=10}}};
                XmlTypeInfo shared=context.Entry;XmlTypeInfo origin=Origin.Default.Entry;XmlTypeInfo manual=new XmlTypeInfo(typeof(Model),"manual",()=>new Model(),shared.Properties);
                foreach(var options in new[]{Context.Default.Options,custom,external})foreach(var info in new[]{shared,origin,manual}){
                    string xml=S.Serialize(value,options,info);byte[] bytes=S.SerializeToUtf8Bytes(value,options,info);
                    if(!bytes.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(xml))||bytes[0]!=60)throw new Exception("wire");
                    using var output=new MemoryStream();S.Serialize(output,value,options,info);if(!output.CanWrite||!output.ToArray().AsSpan().SequenceEqual(bytes))throw new Exception("output");
                    using var input=new MemoryStream(bytes);Check((Model?)S.Deserialize(input,options,info));Check((Model?)S.Deserialize(bytes.AsSpan(),options,info));if(!input.CanRead)throw new Exception("input ownership");
                }
                if(Origin.Calls!=0||!ReferenceEquals(shared,context.GetTypeInfo(typeof(Model))))throw new Exception("definition owner");return "ok";
            }
            static void Check(Model? m){if(m is null||m.Value!=7||m.Next?.Value!=8||m.Items?[0].Value!=9||m.Map?["k"].Value!=10)throw new Exception("root/self/owner");}}
            """;
        var (output, run) = GenerateSources(reverse ? new[] { consumer, models } : new[] { models, consumer });
        Assert.Empty(run.Diagnostics); Assert.Equal("ok", EmitHintConsumer(output));
    }

    [Theory]
    [InlineData("S.SerializeToUtf8Bytes(boxed,options,info)", false)]
    [InlineData("S.Serialize(stream,boxed,options,info)", false)]
    [InlineData("S.Deserialize(stream,options,info)", false)]
    [InlineData("S.Deserialize(default(System.ReadOnlySpan<byte>),options,info)", false)]
    [InlineData("S.SerializeToUtf8Bytes(value:boxed,typeInfo:info,options:options)", false)]
    [InlineData("S.Serialize(utf8Xml:stream,value:boxed,typeInfo:info,options:options)", false)]
    [InlineData("S.Deserialize(xml:stream,typeInfo:info,options:options)", false)]
    [InlineData("S.Deserialize(utf8Xml:default(System.ReadOnlySpan<byte>),typeInfo:info,options:options)", false)]
    [InlineData("S.SerializeToUtf8Bytes(model,options,typed)", true)]
    [InlineData("S.Serialize(stream,model,options,typed)", true)]
    [InlineData("S.Deserialize(stream,options,typed)", true)]
    [InlineData("S.Deserialize(default(System.ReadOnlySpan<byte>),options,typed)", true)]
    public void Base_IO_compile_only_symbols_distinguish_generic_and_runtime_metadata(string expression, bool generic)
    {
        var (output, run) = GenerateSources(UntypedStringProbe(expression)); Assert.Empty(run.Diagnostics);
        var call = Assert.Single(output.SyntaxTrees).GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>().Single();
        var method = Assert.IsAssignableFrom<IMethodSymbol>(output.GetSemanticModel(call.SyntaxTree).GetSymbolInfo(call).Symbol);
        Assert.Equal(generic, method.IsGenericMethod); Assert.Equal(generic, ((INamedTypeSymbol)method.Parameters[^1].Type).IsGenericType);
        Assert.Equal("typeInfo", method.Parameters[^1].Name); Assert.Equal("options", method.Parameters[^2].Name); Assert.All(method.Parameters, p => Assert.False(p.IsOptional));
        if (string.Equals(method.Name, "SerializeToUtf8Bytes", StringComparison.Ordinal)) Assert.Equal(SpecialType.System_Byte, Assert.IsAssignableFrom<IArrayTypeSymbol>(method.ReturnType).ElementType.SpecialType);
        else if (string.Equals(method.Name, "Serialize", StringComparison.Ordinal)) Assert.True(method.ReturnsVoid);
        else Assert.Equal(generic ? "Model" : "Object", method.ReturnType.Name);
        Assert.Equal("ok", EmitHintConsumer(output));
    }

    [Theory]
    [InlineData("S.SerializeToUtf8Bytes<Model>(model, options, wrong)")]
    [InlineData("S.Serialize<Model>(stream, model, options, wrong)")]
    [InlineData("S.SerializeToUtf8Bytes(boxed, info)")]
    [InlineData("S.Serialize(stream, boxed, info)")]
    [InlineData("S.Deserialize(stream, info)")]
    [InlineData("S.Deserialize(default(System.ReadOnlySpan<byte>), info)")]
    public void Base_IO_does_not_guess_owner_or_erase_explicit_generic_checks(string expression)
    {
        var (output, run) = GenerateSources(UntypedStringProbe(expression)); Assert.Empty(run.Diagnostics);
        Assert.Contains(output.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
        using var pe = new MemoryStream(); Assert.False(output.Emit(pe).Success);
    }

    [Theory]
    [InlineData("S.Deserialize(null, options, info)")]
    [InlineData("S.Deserialize(default, options, info)")]
    [InlineData("S.Deserialize(xml:null, options:options, typeInfo:info)")]
    public void Base_IO_preserves_original_null_default_calls_as_explicit_source_migrations(string expression)
    {
        var (output, run) = GenerateSources(UntypedStringProbe(expression)); Assert.Empty(run.Diagnostics);
        Assert.Contains(output.GetDiagnostics(), d => string.Equals(d.Id, "CS0121", StringComparison.Ordinal));
        using var pe = new MemoryStream(); Assert.False(output.Emit(pe).Success);
    }

    [Fact]
    public void Function_pointer_root_cannot_enter_IO_or_nil_bypasses()
    {
        const string source = """
            #nullable enable
            using System;using System.IO;using System.Text;using System.Text.Xml;using System.Text.Xml.Serialization.Metadata;using S=System.Text.Xml.XmlSerializer;
            public static class Consumer{public static unsafe string Run(){
                var info=new XmlTypeInfo(typeof(delegate*<void>),"f",null,Array.Empty<XmlPropertyInfo>());var options=new XmlSerializerOptions();byte[] bytes=Encoding.UTF8.GetBytes("<f xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>");
                using var input=new MemoryStream(bytes);using var output=new MemoryStream();
                for(int route=0;route<4;route++){try{if(route==0)S.SerializeToUtf8Bytes(null,options,info);else if(route==1)S.Serialize(output,null,options,info);else if(route==2)S.Deserialize(input,options,info);else S.Deserialize(bytes.AsSpan(),options,info);throw new Exception("accepted pointer");}catch(NotSupportedException ex){if(!ex.Message.Contains("XML metadata root",StringComparison.Ordinal)||options.IsReadOnly||input.Position!=0||output.Length!=0)throw;}}
                return "ok";
            }}
            """;
        var (output, run) = GenerateSources(source); Assert.Empty(run.Diagnostics);
        output = output.WithOptions(((CSharpCompilationOptions)output.Options).WithAllowUnsafe(true));
        Assert.Equal("ok", EmitHintConsumer(output));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Runtime_function_pointer_root_precedes_generated_context_options(bool reverse)
    {
        const string model = "public class Model { public int Value { get; set; } }";
        const string source = """
            #nullable enable
            using System;using System.Text.Xml;using System.Text.Xml.Serialization;using S=System.Text.Xml.XmlSerializer;
            [XmlSerializable(typeof(Model))] public partial class C : XmlSerializerContext {
                public int FactoryCalls;public XmlSerializerOptions Produced {get;}=new();
                protected override XmlSerializerOptions? CreateGeneratedOptions(){FactoryCalls++;return Produced;}
            }
            public static class Consumer {public static unsafe string Run(){
                Type type=typeof(delegate*<void>);var options=new XmlSerializerOptions();var context=new C();
                for(int route=0;route<4;route++){
                    try{if(route==0)S.Serialize((object?)null,type,options);else if(route==1)S.Deserialize("<malformed",type,options);else if(route==2)S.Serialize((object?)null,type,context);else S.Deserialize("<malformed",type,context);throw new Exception("accepted pointer");}
                    catch(NotSupportedException ex){if(ex.Message!=$"'{type}' cannot be used as an XML metadata root."||options.IsReadOnly||context.Produced.IsReadOnly||context.FactoryCalls!=0)throw;}
                }
                string xml=S.Serialize(new Model{Value=7},typeof(Model),context);
                if(((Model?)S.Deserialize(xml,typeof(Model),context))?.Value!=7||context.FactoryCalls!=1||!ReferenceEquals(context.Options,context.Produced))throw new Exception("valid generated owner");
                return "ok";
            }}
            """;
        var (output, run) = GenerateSources(reverse ? [model, source] : [source, model]); Assert.Empty(run.Diagnostics);
        output = output.WithOptions(((CSharpCompilationOptions)output.Options).WithAllowUnsafe(true));
        var tree = output.SyntaxTrees.Single(t => string.Equals(t.GetText().ToString(), source, StringComparison.Ordinal));
        var calls = tree.GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>()
            .Where(n => n.Expression.ToString() is "S.Serialize" or "S.Deserialize").ToArray();
        Assert.Equal(6, calls.Length);
        foreach (var call in calls)
        {
            var method = Assert.IsAssignableFrom<IMethodSymbol>(output.GetSemanticModel(tree).GetSymbolInfo(call).Symbol);
            Assert.False(method.IsGenericMethod); Assert.Equal("System.Type", method.Parameters[1].Type.ToDisplayString());
        }
        Assert.Equal("ok", EmitHintConsumer(output));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Generated_property_order_preserves_discovery_and_actual_owner_semantics(bool reverse)
    {
        const string models = """
            #nullable enable
            using System;using System.Collections.Generic;using System.Text.Xml.Serialization;
            [XmlRoot("model")] public class Model {
                [XmlIgnore] public List<string> Trace {get;}=new();[XmlIgnore] public Dictionary<string,int> Seen {get;}=new();
                int G(string key,int value){Trace.Add(key);return value;}
                [XmlElement("last"),XmlPropertyOrder(int.MaxValue)] public int Last {get=>G("last",1);set=>Seen["last"]=value;}
                [XmlAttribute("a-first"),XmlPropertyOrder(int.MinValue)] public int AFirst {get=>G("a-first",2);set=>Seen["a-first"]=value;}
                [XmlElement("first"),XmlPropertyOrder(int.MinValue),XmlRequired] public int First {get=>G("first",3);set=>Seen["first"]=value;}
                [XmlAttribute("a-last"),XmlPropertyOrder(int.MaxValue)] public int ALast {get=>G("a-last",4);set=>Seen["a-last"]=value;}
                public int Zero1 {get=>G("zero1",5);set=>Seen["zero1"]=value;}
                [XmlPropertyOrder(0)] public int Zero2 {get=>G("zero2",6);set=>Seen["zero2"]=value;}
                [XmlIgnore,XmlPropertyOrder(int.MinValue)] public Dictionary<int,int> Ignored {get=>throw new Exception("ignored");set=>throw new Exception("ignored");}
                [XmlPropertyOrder(int.MinValue)] public int this[int i] {get=>throw new Exception("indexer");set=>throw new Exception("indexer");}
                [XmlPropertyOrder(int.MinValue)] public static int Static {get=>throw new Exception("static");set=>throw new Exception("static");}
                [XmlPropertyOrder(int.MinValue)] public int SetterOnly {set=>throw new Exception("setter");}
            }
            public class ZeroModel {public int C {get;set;}[XmlPropertyOrder(0)] public int B {get;set;}public int A {get;set;}}
            public class Base {[XmlPropertyOrder(-5)] public virtual int Late {get;set;}public int Middle {get;set;}}
            public class Inherited : Base {public override int Late {get;set;}[XmlPropertyOrder(-10)] public int Extra {get;set;}}
            public class OverrideZero : Base {[XmlPropertyOrder(0)] public override int Late {get;set;}[XmlPropertyOrder(-1)] public int Extra {get;set;}}
            public class Hidden : Base {public new int Late {get;set;}[XmlPropertyOrder(-1)] public int Extra {get;set;}}
            public interface IOrder {[XmlPropertyOrder(int.MinValue)] int Late {get;set;}}
            public class InterfaceModel : IOrder {public int Middle {get;set;}public int Late {get;set;}}
            [XmlRoot("text")] public class TextModel {[XmlText,XmlPropertyOrder(int.MinValue)] public string Text {get;set;}="body";[XmlAttribute("stamp"),XmlPropertyOrder(int.MaxValue)] public int Stamp {get;set;}=1;}
            public class Graph {[XmlPropertyOrder(100)] public ChildZ Z {get;set;}=new();[XmlPropertyOrder(-100)] public ChildA A {get;set;}=new();}
            public class ChildZ {public int Value {get;set;}}
            public class ChildA {public int Value {get;set;}}
            """;
        const string context = """
            #nullable enable
            using System;using System.Linq;using System.Xml.Linq;using System.Text.Xml;using System.Text.Xml.Serialization;using System.Text.Xml.Serialization.Metadata;using S=System.Text.Xml.XmlSerializer;
            [XmlSerializable(typeof(Model)),XmlSerializable(typeof(ZeroModel)),XmlSerializable(typeof(Inherited)),XmlSerializable(typeof(OverrideZero)),XmlSerializable(typeof(Hidden)),XmlSerializable(typeof(InterfaceModel)),XmlSerializable(typeof(TextModel)),XmlSerializable(typeof(Graph))]
            public partial class C : XmlSerializerContext {public int Factories;protected override XmlSerializerOptions? CreateGeneratedOptions(){Factories++;return new();}}
            [XmlSerializable(typeof(Model)),XmlSerializable(typeof(ZeroModel)),XmlSerializable(typeof(Inherited)),XmlSerializable(typeof(OverrideZero)),XmlSerializable(typeof(Hidden)),XmlSerializable(typeof(InterfaceModel)),XmlSerializable(typeof(TextModel)),XmlSerializable(typeof(Graph))]
            public partial class D : XmlSerializerContext {public int Factories;protected override XmlSerializerOptions? CreateGeneratedOptions(){Factories++;return new();}}
            public static class Consumer {
                static int Hooks(XmlSerializerContext c)=>c is C a?a.Factories:((D)c).Factories;
                static void Check(XmlSerializerOptions options,XmlTypeInfo<Model> definition){
                    string? reference=null;
                    for(int route=0;route<3;route++){
                        var value=new Model();string xml=route==0?S.Serialize(value,options):route==1?S.Serialize(value,options,definition):S.Serialize((object)value,options,(XmlTypeInfo)definition);
                        if(reference!=null&&reference!=xml)throw new Exception("wire authority");reference=xml;
                        if(!value.Trace.SequenceEqual(new[]{"a-first","a-last","first","zero1","zero2","last"}))throw new Exception("getter phases");
                        var tree=XElement.Parse(xml);if(!tree.Elements().Select(e=>e.Name.LocalName).SequenceEqual(new[]{"first","Zero1","Zero2","last"})||!tree.Attributes().Select(a=>a.Name.LocalName).SequenceEqual(new[]{"a-first","a-last"}))throw new Exception("wire order");
                        string input=new XElement(tree.Name,tree.Attributes().Reverse(),tree.Elements().Reverse()).ToString(SaveOptions.DisableFormatting);
                        var copy=route==0?S.Deserialize<Model>(input,options):route==1?S.Deserialize(input,options,definition):(Model?)S.Deserialize(input,options,(XmlTypeInfo)definition);
                        if(copy?.Seen.Count!=6||copy.Seen["first"]!=3||copy.Trace.Count!=0)throw new Exception("arbitrary input order");
                    }
                    if(S.Serialize(new TextModel(),options)!="<text stamp=\"1\">body</text>")throw new Exception("text phase");
                    string graphXml=S.Serialize(new Graph{A=new ChildA{Value=1},Z=new ChildZ{Value=9}},options);
                    if(!XElement.Parse(graphXml).Elements().Select(e=>e.Name.LocalName).SequenceEqual(new[]{"A","Z"}))throw new Exception("graph wire order");
                    var graphCopy=S.Deserialize<Graph>(graphXml,options);if(graphCopy?.A.Value!=1||graphCopy.Z.Value!=9)throw new Exception("child contract closure");
                }
                public static string Run(){
                    foreach(XmlSerializerContext origin in new XmlSerializerContext[]{new C(),new D()}){
                        var definition=(XmlTypeInfo<Model>)origin.GetTypeInfo(typeof(Model))!;
                        if(Hooks(origin)!=0||!definition.Properties.Select(p=>p.Name).SequenceEqual(new[]{"a-first","first","Zero1","Zero2","last","a-last"}))throw new Exception("definition");
                        foreach(Type type in new[]{typeof(ZeroModel),typeof(Inherited),typeof(OverrideZero),typeof(Hidden),typeof(InterfaceModel)}){
                            var generated=origin.GetTypeInfo(type)!;var reflected=ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(type)!;
                            if(!generated.Properties.Select(p=>p.Name).SequenceEqual(reflected.Properties.Select(p=>p.Name)))throw new Exception("inheritance/ties");
                        }
                        if(!origin.GetTypeInfo(typeof(Graph))!.Properties.Select(p=>p.Name).SequenceEqual(new[]{"A","Z"}))throw new Exception("graph sort");
                        var external=new XmlSerializerOptions{TypeInfoResolver=origin};Check(external,definition);if(Hooks(origin)!=0)throw new Exception("external adopted factory");
                        var suppliedOptions=new XmlSerializerOptions();XmlSerializerContext supplied=origin is C?new C(suppliedOptions):new D(suppliedOptions);
                        if(!ReferenceEquals(supplied.Options,suppliedOptions)||!ReferenceEquals(supplied.GetTypeInfo(typeof(Model)),definition)||Hooks(supplied)!=0)throw new Exception("supplied owner");Check(suppliedOptions,definition);
                        Check(origin.Options,definition);if(Hooks(origin)!=1)throw new Exception("lazy owner");
                    }
                    return "ok";
                }
            }
            """;
        var (output, run) = GenerateSources(reverse ? [context, models] : [models, context]); Assert.Empty(run.Diagnostics);
        var generated = run.Results.SelectMany(r => r.GeneratedSources).Select(s => s.SourceText.ToString()).ToArray(); Assert.Equal(2, generated.Length);
        foreach (string text in generated)
        {
            int z = text.IndexOf(" ChildZ =>", StringComparison.Ordinal), a = text.IndexOf(" ChildA =>", StringComparison.Ordinal);
            Assert.True(z >= 0 && a > z); // property sorting must not reorder transitive discovery or metadata names
        }
        Assert.Equal("ok", EmitHintConsumer(output));
    }

    [Theory]
    [InlineData("[XmlPropertyOrder(1)] public int Field;", "CS0592")]
    [InlineData("[XmlPropertyOrder(1),XmlPropertyOrder(2)] public int Value {get;set;}", "CS0579")]
    [InlineData("[XmlPropertyOrder(\"bad\")] public int Value {get;set;}", "CS1503")]
    [InlineData("[XmlPropertyOrder] public int Value {get;set;}", "CS7036")]
    [InlineData("public void M(){new XmlPropertyOrderAttribute(1).Order=2;}", "CS0200")]
    public void Property_order_API_rejects_unsupported_usage_without_suppressing_compiler_errors(string member, string diagnostic)
    {
        var (output, run) = GenerateSources("using System.Text.Xml.Serialization;public class Model{" + member + "}"); Assert.Empty(run.Diagnostics);
        Assert.Contains(output.GetDiagnostics(), d => string.Equals(d.Id, diagnostic, StringComparison.Ordinal));
        using var pe = new MemoryStream(); Assert.False(output.Emit(pe).Success);
    }

    [Theory]
    [InlineData(false, false)] [InlineData(true, false)] [InlineData(false, true)] [InlineData(true, true)]
    public void Generated_immutable_member_orders_use_required_constructor_and_invariant_literals(bool reverse, bool unusualCulture)
    {
        const string models = """
            #nullable enable
            using System.Text.Xml.Serialization;
            [XmlRoot("wire")] public class Model {
                [XmlPropertyOrder(int.MaxValue)] public int C {get;set;}
                [XmlPropertyOrder(int.MaxValue),XmlAttribute("high")] public int Q {get;set;}
                [XmlPropertyOrder(int.MinValue)] public int A {get;set;}
                [XmlPropertyOrder(int.MinValue),XmlAttribute("low")] public int P {get;set;}
                [XmlPropertyOrder(-3)] public int N {get;set;}
                [XmlPropertyOrder(0)] public int Z {get;set;}
                public int I {get;set;}
            }
            public class Base {[XmlPropertyOrder(-7)] public virtual int Late {get;set;}}
            public class Inherited : Base {public override int Late {get;set;}}
            public class OverrideZero : Base {[XmlPropertyOrder(0)] public override int Late {get;set;}}
            public class Zero {public int C {get;set;}[XmlPropertyOrder(0)] public int B {get;set;}public int A {get;set;}}
            """;
        const string consumer = """
            #nullable enable
            using System;using System.Linq;using System.Text.Xml;using System.Text.Xml.Serialization;using System.Text.Xml.Serialization.Metadata;using S=System.Text.Xml.XmlSerializer;
            [XmlSerializable(typeof(Model)),XmlSerializable(typeof(Inherited)),XmlSerializable(typeof(OverrideZero)),XmlSerializable(typeof(Zero))]
            public partial class C : XmlSerializerContext {public int Hooks;protected override XmlSerializerOptions? CreateGeneratedOptions(){Hooks++;return new();}}
            [XmlSerializable(typeof(Model)),XmlSerializable(typeof(Inherited)),XmlSerializable(typeof(OverrideZero)),XmlSerializable(typeof(Zero))]
            public partial class D : XmlSerializerContext {public int Hooks;protected override XmlSerializerOptions? CreateGeneratedOptions(){Hooks++;return new();}}
            public static class Consumer {
                static void Check(XmlSerializerOptions options,XmlTypeInfo<Model> info){
                    var value=new Model{C=1,Q=2,A=3,P=4,N=5,Z=6,I=7};string xml=S.Serialize(value,options,info);
                    if(xml!="<wire low=\"4\" high=\"2\"><A>3</A><N>5</N><Z>6</Z><I>7</I><C>1</C></wire>"||S.Serialize(value,options)!=xml)throw new Exception("wire");
                    var copy=S.Deserialize(xml,options,info);if(copy?.C!=1||copy.Q!=2||copy.A!=3||copy.P!=4||copy.N!=5||copy.Z!=6||copy.I!=7)throw new Exception("payload");
                    if(S.Serialize(new Zero{C=1,B=2,A=3},options)!="<Zero><C>1</C><B>2</B><A>3</A></Zero>")throw new Exception("zero order");
                }
                public static string Run(){
                    foreach(XmlSerializerContext origin in new XmlSerializerContext[]{new C(),new D()}){
                        var info=(XmlTypeInfo<Model>)origin.GetTypeInfo(typeof(Model))!;
                        if(!info.Properties.Select(p=>p.Order).SequenceEqual(new[]{int.MinValue,int.MinValue,-3,0,0,int.MaxValue,int.MaxValue})||!info.Properties.Select(p=>p.Name).SequenceEqual(new[]{"A","low","N","Z","I","C","high"}))throw new Exception("metadata order");
                        var reflection=ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(Model))!;
                        if(!reflection.Properties.Select(p=>(p.Name,p.Order)).SequenceEqual(info.Properties.Select(p=>(p.Name,p.Order))))throw new Exception("reflection values");
                        if(origin.GetTypeInfo(typeof(Inherited))!.Properties.Single().Order!=-7||origin.GetTypeInfo(typeof(OverrideZero))!.Properties.Single().Order!=0||origin.GetTypeInfo(typeof(Zero))!.Properties.Any(p=>p.Order!=0))throw new Exception("inheritance/zero");
                        Check(new XmlSerializerOptions{TypeInfoResolver=origin},info);if((origin is C c?c.Hooks:((D)origin).Hooks)!=0)throw new Exception("external owner");
                        var suppliedOptions=new XmlSerializerOptions();XmlSerializerContext supplied=origin is C?new C(suppliedOptions):new D(suppliedOptions);
                        if(!ReferenceEquals(supplied.GetTypeInfo(typeof(Model)),info)||!ReferenceEquals(supplied.Options,suppliedOptions))throw new Exception("supplied owner");Check(suppliedOptions,info);
                        Check(origin.Options,info);if((origin is C c2?c2.Hooks:((D)origin).Hooks)!=1)throw new Exception("lazy owner");
                    }
                    return "ok";
                }
            }
            """;
        var originalCulture = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            var culture = (System.Globalization.CultureInfo)System.Globalization.CultureInfo.InvariantCulture.Clone(); if (unusualCulture) culture.NumberFormat.NegativeSign = "~";
            System.Globalization.CultureInfo.CurrentCulture = culture;
            var (output, run) = GenerateSources(reverse ? [consumer, models] : [models, consumer]); Assert.Empty(run.Diagnostics);
            var constructions = output.SyntaxTrees.SelectMany(t => t.GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ObjectCreationExpressionSyntax>().Select(n => (Tree: t, Node: n)))
                .Where(p => string.Equals(p.Node.Type.ToString(), "global::System.Text.Xml.Serialization.Metadata.XmlPropertyInfo", StringComparison.Ordinal)).ToArray();
            Assert.Equal(24, constructions.Length);
            foreach (var (tree, node) in constructions) { var constructor = Assert.IsAssignableFrom<IMethodSymbol>(output.GetSemanticModel(tree).GetSymbolInfo(node).Symbol); Assert.Equal(11, constructor.Parameters.Length); Assert.Equal(SpecialType.System_Int32, constructor.Parameters[7].Type.SpecialType); Assert.All(constructor.Parameters, p => Assert.False(p.IsOptional)); }
            foreach (var generated in run.Results.SelectMany(r => r.GeneratedSources)) { string text = generated.SourceText.ToString(); Assert.True(text.IndexOf(")o).C", StringComparison.Ordinal) < text.IndexOf(")o).A", StringComparison.Ordinal)); Assert.DoesNotContain("~3", text); }
            Assert.Equal("ok", EmitHintConsumer(output));
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = originalCulture; }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Generated_definitions_accept_immutable_predicate_replacements_under_actual_owners(bool reverse)
    {
        const string models = """
            #nullable enable
            using System.Text.Xml.Serialization;
            [XmlRoot("g")] public class Model {
                [XmlPropertyOrder(10)] public int Tail {get;set;}
                [XmlPropertyOrder(-10),XmlAttribute("stamp")] public int Stamp {get;set;}
                public string? Drop {get;set;}
                [XmlRequired] public string? Required {get;set;}
            }
            """;
        const string consumer = """
            #nullable enable
            using System;using System.Linq;using System.Xml.Linq;using System.Text.Xml;using System.Text.Xml.Serialization;using System.Text.Xml.Serialization.Metadata;using S=System.Text.Xml.XmlSerializer;
            [XmlSerializable(typeof(Model))] public partial class C : XmlSerializerContext {public int Hooks;protected override XmlSerializerOptions? CreateGeneratedOptions(){Hooks++;return new();}}
            [XmlSerializable(typeof(Model))] public partial class D : XmlSerializerContext {public int Hooks;protected override XmlSerializerOptions? CreateGeneratedOptions(){Hooks++;return new();}}
            public static class Consumer {
                sealed class Counts {public int Predicates;}
                static XmlTypeInfo<Model> Replace(XmlTypeInfo<Model> source,Counts counts)=>new XmlTypeInfo<Model>(source.RootName.Name,()=> (Model)source.CreateObject!(),source.Properties.Select(p=>new XmlPropertyInfo(p.Name,p.PropertyType,p.Get,p.Set,p.Kind,p.NamespaceUri,p.IsRequired,p.Order,(o,v)=>{counts.Predicates++;return p.Name!="Drop";})),source.RootName.Namespace);
                static void Payload(Model? m){if(m?.Tail!=11||m.Stamp!=12||m.Drop!="read"||m.Required!="readkeep")throw new Exception("payload");}
                static void Check(XmlSerializerOptions options,XmlTypeInfo<Model> source){
                    var counts=new Counts();var replacement=Replace(source,counts);var value=new Model{Tail=1,Stamp=2,Drop="omit",Required="keep"};string original=S.Serialize(value,options);
                    if(XElement.Parse(original).Element("Drop")?.Value!="omit"||source.Properties.Any(p=>p.ShouldSerialize!=null))throw new Exception("default predicate/cache");
                    string typed=S.Serialize(value,options,replacement),untyped=S.Serialize((object)value,options,(XmlTypeInfo)replacement);
                    if(typed!=untyped||XElement.Parse(typed).Element("Drop")!=null||XElement.Parse(typed).Element("Required")?.Value!="keep"||!XElement.Parse(typed).Elements().Select(e=>e.Name.LocalName).SequenceEqual(new[]{"Required","Tail"})||counts.Predicates!=8)throw new Exception("replacement phases");
                    const string input="<g stamp='12'><Required>readkeep</Required><Drop>read</Drop><Tail>11</Tail></g>";
                    Payload(S.Deserialize(input,options,replacement));Payload((Model?)S.Deserialize(input,options,(XmlTypeInfo)replacement));if(counts.Predicates!=8||S.Serialize(value,options)!=original)throw new Exception("read/operation-local isolation");
                }
                public static string Run(){
                    foreach(XmlSerializerContext origin in new XmlSerializerContext[]{new C(),new D()}){
                        var source=(XmlTypeInfo<Model>)origin.GetTypeInfo(typeof(Model))!;Check(new XmlSerializerOptions{TypeInfoResolver=origin},source);
                        if((origin is C c?c.Hooks:((D)origin).Hooks)!=0)throw new Exception("external adopted owner");
                        var suppliedOptions=new XmlSerializerOptions();XmlSerializerContext supplied=origin is C?new C(suppliedOptions):new D(suppliedOptions);
                        if(!ReferenceEquals(supplied.Options,suppliedOptions)||!ReferenceEquals(supplied.GetTypeInfo(typeof(Model)),source))throw new Exception("owner identity");Check(suppliedOptions,source);Check(origin.Options,source);
                        if((origin is C c2?c2.Hooks:((D)origin).Hooks)!=1)throw new Exception("lazy owner");
                        var counts=new Counts();int modifiers=0;var replacement=Replace(source,counts);var modified=new XmlSerializerOptions{TypeInfoResolver=origin.WithAddedModifier(_=>{modifiers++;return replacement;})};
                        var tree=XElement.Parse(S.Serialize(new Model{Tail=7,Stamp=8,Drop="omit",Required="keep"},modified));if(tree.Element("Drop")!=null||tree.Element("Tail")?.Value!="7"||modifiers!=1||counts.Predicates!=4)throw new Exception("modifier consumption");
                        if(S.Deserialize<Model>("<g stamp='12'><Drop>read</Drop><Tail>11</Tail><Required>readkeep</Required></g>",modified) is not Model copy)throw new Exception("modifier read");Payload(copy);if(modifiers!=1||counts.Predicates!=4||source.Properties.Any(p=>p.ShouldSerialize!=null))throw new Exception("modifier cache");
                    }
                    return "ok";
                }
            }
            """;
        var (output, run) = GenerateSources(reverse ? [consumer, models] : [models, consumer]); Assert.Empty(run.Diagnostics);
        var constructions = output.SyntaxTrees.SelectMany(t => t.GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ObjectCreationExpressionSyntax>().Select(n => (Tree: t, Node: n)))
            .Where(p => string.Equals(p.Node.Type.ToString(), "global::System.Text.Xml.Serialization.Metadata.XmlPropertyInfo", StringComparison.Ordinal)).ToArray(); Assert.Equal(8, constructions.Length);
        foreach (var (tree, node) in constructions) { var symbol = Assert.IsAssignableFrom<IMethodSymbol>(output.GetSemanticModel(tree).GetSymbolInfo(node).Symbol); Assert.Equal(11, symbol.Parameters.Length); }
        Assert.Equal("ok", EmitHintConsumer(output));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Declared_unmapped_attributes_bind_actual_owners_children_callbacks_and_replacements(bool reverse)
    {
        const string models = """
            #nullable enable
            using System.Collections.Generic;using System.Text.Xml;using System.Text.Xml.Serialization;
            [XmlRoot("m")]public class Plain{private int a,v;public Plain(){Trace.Add("factory");}[XmlIgnore]public List<string> Trace{get;}=new();[XmlAttribute("a"),XmlPropertyOrder(-3)]public int A{get{Trace.Add("get-a");return a;}set{Trace.Add("set-a");a=value;Assignments++;}}[XmlPropertyOrder(7)]public int V{get{Trace.Add("get-v");return v;}set{Trace.Add("set-v");v=value;Assignments++;}}[XmlIgnore]public int Assignments{get;private set;}}
            [XmlUnmappedMemberHandling(XmlUnmappedMemberHandling.Disallow)]public class Strict:Plain{}
            [XmlUnmappedMemberHandling(XmlUnmappedMemberHandling.Skip)]public class Loose:Plain,IXmlOnSerializing,IXmlOnSerialized,IXmlOnDeserializing,IXmlOnDeserialized{public int BeforeWrite,AfterWrite,BeforeRead,AfterRead;public object? Receiver;public void OnSerializing(){Trace.Add("before-write");BeforeWrite++;Receiver=this;}public void OnSerialized(){Trace.Add("after-write");AfterWrite++;Receiver=this;}public void OnDeserializing(){if(Assignments!=0)throw new System.Exception("read hook must precede setters");Trace.Add("before-read");BeforeRead++;Receiver=this;}public void OnDeserialized(){if(Assignments!=2)throw new System.Exception("read hook must follow setters");Trace.Add("after-read");AfterRead++;Receiver=this;}}
            public class DerivedStrict:Strict{}public class DerivedLoose:Loose{}
            [XmlUnmappedMemberHandling(XmlUnmappedMemberHandling.Skip)]public class Own:Strict{}
            [XmlRoot("g"),XmlUnmappedMemberHandling(XmlUnmappedMemberHandling.Skip)]public class Graph{public Strict? Strict{get;set;}public Loose? Loose{get;set;}public Plain? Plain{get;set;}}
            """;
        const string consumer = """
            #nullable enable
            using System;using System.Linq;using System.Xml;using System.Text.Xml;using System.Text.Xml.Serialization;using System.Text.Xml.Serialization.Metadata;using S=System.Text.Xml.XmlSerializer;
            [XmlSerializable(typeof(Graph))][XmlSerializable(typeof(DerivedStrict))][XmlSerializable(typeof(DerivedLoose))][XmlSerializable(typeof(Own))]public partial class C:XmlSerializerContext{public int Hooks;protected override XmlSerializerOptions? CreateGeneratedOptions(){Hooks++;return new();}}
            [XmlSerializable(typeof(Graph))][XmlSerializable(typeof(DerivedStrict))][XmlSerializable(typeof(DerivedLoose))][XmlSerializable(typeof(Own))]public partial class D:XmlSerializerContext{public int Hooks;protected override XmlSerializerOptions? CreateGeneratedOptions(){Hooks++;return new();}}
            public static class Consumer{
                const string Input="<m a='11' extra='x'><V>17</V><Noise/></m>";
                static void Bound(Plain p){if(!p.Trace.SequenceEqual(p is Loose?new[]{"factory","before-read","set-a","set-v","after-read"}:new[]{"factory","set-a","set-v"}))throw new Exception("read event order");if(p.A!=11||p.V!=17||p.Assignments!=2)throw new Exception("real setters");if(p is Loose l&&(l.BeforeRead!=1||l.AfterRead!=1||l.BeforeWrite!=0||l.AfterWrite!=0||!ReferenceEquals(l.Receiver,l)))throw new Exception("callback receiver/order");}
                static void Check(XmlSerializerOptions options,XmlSerializerContext source){
                    foreach(var type in new[]{typeof(Plain),typeof(Strict),typeof(Loose),typeof(DerivedStrict),typeof(DerivedLoose),typeof(Own)}){
                        var info=source.GetTypeInfo(type)!;XmlUnmappedMemberHandling? expected=type==typeof(Strict)?XmlUnmappedMemberHandling.Disallow:(type==typeof(Loose)||type==typeof(Own)?XmlUnmappedMemberHandling.Skip:null);
                        if(info.UnmappedMemberHandling!=expected||!info.Properties.Select(p=>p.Order).SequenceEqual(new[]{-3,7}))throw new Exception("declaration/order");
                        bool rejected=false;Plain? copy=null;try{copy=(Plain?)S.Deserialize(Input,type,options);}catch(XmlProcessingException){rejected=true;}
                        if(rejected!=((expected??options.UnmappedMemberHandling)==XmlUnmappedMemberHandling.Disallow))throw new Exception("actual options/declaration");if(!rejected)Bound(copy!);
                    }
                    var loose=(XmlTypeInfo<Loose>)source.GetTypeInfo(typeof(Loose))!;int factories=0;Loose? created=null;
                    foreach(var policy in new XmlUnmappedMemberHandling?[]{null,XmlUnmappedMemberHandling.Skip,XmlUnmappedMemberHandling.Disallow}){
                        var replacement=new XmlTypeInfo<Loose>("m",()=>{factories++;return created=(Loose)loose.CreateObject!();},loose.Properties,"",loose.OnSerializing,loose.OnSerialized,loose.OnDeserializing,loose.OnDeserialized,policy);
                        if(!ReferenceEquals(replacement.OnDeserialized,loose.OnDeserialized))throw new Exception("action identity");
                        for(int form=0;form<2;form++){int before=factories;bool rejected=false;Loose? copy=null;try{copy=form==0?S.Deserialize(Input,options,replacement):(Loose?)S.Deserialize(Input,options,(XmlTypeInfo)replacement);}catch(XmlProcessingException){rejected=true;}
                            if(factories!=before+1||rejected!=((policy??options.UnmappedMemberHandling)==XmlUnmappedMemberHandling.Disallow))throw new Exception("replacement/factory");if(!rejected){if(!ReferenceEquals(copy,created))throw new Exception("factory receiver");Bound(copy!);}}
                    }
                    var value=new Loose{A=11,V=17};value.Trace.Clear();string wire=S.Serialize(value,options);if(!value.Trace.SequenceEqual(new[]{"before-write","get-a","get-v","after-write"}))throw new Exception("write event order");if(!wire.Contains("a=\"11\"")||!wire.Contains("<V>17</V>")||value.BeforeWrite!=1||value.AfterWrite!=1||value.BeforeRead!=0||value.AfterRead!=0||!ReferenceEquals(value.Receiver,value))throw new Exception("normal write callbacks");
                    var graph=S.Deserialize<Graph>("<g><Noise/><Loose a='11' extra='x'><V>17</V></Loose></g>",options)!;Bound(graph.Loose!);
                    bool strictRejected=false;try{S.Deserialize<Graph>("<g><Strict><Noise/></Strict></g>",options);}catch(XmlProcessingException){strictRejected=true;}if(!strictRejected)throw new Exception("child policy");
                    if(loose.UnmappedMemberHandling!=XmlUnmappedMemberHandling.Skip)throw new Exception("source contamination");
                }
                public static string Run(){
                    foreach(XmlSerializerContext origin in new XmlSerializerContext[]{new C(),new D()}){
                        var definition=origin.GetTypeInfo(typeof(Loose))!;
                        foreach(var global in new[]{XmlUnmappedMemberHandling.Skip,XmlUnmappedMemberHandling.Disallow})Check(new XmlSerializerOptions{TypeInfoResolver=origin,UnmappedMemberHandling=global},origin);
                        if((origin is C c?c.Hooks:((D)origin).Hooks)!=0)throw new Exception("external owner hook");
                        var suppliedOptions=new XmlSerializerOptions{UnmappedMemberHandling=XmlUnmappedMemberHandling.Disallow};XmlSerializerContext supplied=origin is C?new C(suppliedOptions):new D(suppliedOptions);
                        if(!ReferenceEquals(supplied.Options,suppliedOptions)||!ReferenceEquals(supplied.GetTypeInfo(typeof(Loose)),definition))throw new Exception("supplied identity");Check(suppliedOptions,supplied);Check(origin.Options,origin);
                        if((origin is C c2?c2.Hooks:((D)origin).Hooks)!=1)throw new Exception("lazy owner");
                        int modifiers=0;var modified=new XmlSerializerOptions{TypeInfoResolver=origin.WithAddedModifier(i=>{modifiers++;return new XmlTypeInfo(i.Type,i.RootName.Name,i.CreateObject,i.Properties,i.RootName.Namespace,i.OnSerializing,i.OnSerialized,i.OnDeserializing,i.OnDeserialized,null);})};
                        for(int n=0;n<2;n++)Bound(S.Deserialize<Strict>("<m a='11'><V>17</V><Noise/></m>",modified)!);
                        if(modifiers!=1||definition.UnmappedMemberHandling!=XmlUnmappedMemberHandling.Skip)throw new Exception("cache isolation");
                    }return "ok";
                }
            }
            """;
        var (output, run) = GenerateSources(reverse ? [consumer, models] : [models, consumer]); Assert.Empty(run.Diagnostics);
        var created = output.SyntaxTrees.SelectMany(t => t.GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ObjectCreationExpressionSyntax>().Select(n => (Tree: t, Node: n)))
            .Where(p => p.Node.Type.ToString().StartsWith("global::System.Text.Xml.Serialization.Metadata.XmlTypeInfo<global::", StringComparison.Ordinal)).ToArray();
        Assert.Equal(14, created.Length); int fours = 0, eights = 0, nines = 0;
        foreach (var (tree, node) in created) {
            var symbol = Assert.IsAssignableFrom<IMethodSymbol>(output.GetSemanticModel(tree).GetSymbolInfo(node).Symbol);
            var type = Assert.Single(symbol.ContainingType.TypeArguments).Name; int count = type is "Plain" or "DerivedStrict" ? 4 : string.Equals(type, "DerivedLoose", StringComparison.Ordinal) ? 8 : 9;
            Assert.Equal(count, symbol.Parameters.Length); if (count == 4) fours++; else if (count == 8) eights++; else nines++;
            if (count == 9) { Assert.Equal("unmappedMemberHandling", symbol.Parameters[^1].Name); var nullable = Assert.IsAssignableFrom<INamedTypeSymbol>(symbol.Parameters[^1].Type); Assert.Equal(SpecialType.System_Nullable_T, nullable.OriginalDefinition.SpecialType); Assert.Equal("XmlUnmappedMemberHandling", Assert.Single(nullable.TypeArguments).Name); }
        }
        Assert.Equal(4, fours); Assert.Equal(2, eights); Assert.Equal(8, nines); Assert.Equal("ok", EmitHintConsumer(output));
    }

    [Theory]
    [InlineData(-1)] [InlineData(2)] [InlineData(int.MinValue)]
    public void Invalid_declared_unmapped_policy_diagnoses_reachable_model_without_poisoning_sibling(int value)
    {
        string bad = "using System.Text.Xml;using System.Text.Xml.Serialization;[XmlUnmappedMemberHandling((XmlUnmappedMemberHandling)" + value.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")]public class Bad{public int V{get;set;}}public class Graph{public Bad Child{get;set;}=new();}[XmlSerializable(typeof(Graph))]public partial class Broken:XmlSerializerContext{}";
        const string good = "using System.Text.Xml.Serialization;public class Good{public int V{get;set;}}[XmlSerializable(typeof(Good))]public partial class Healthy:XmlSerializerContext{}public static class Consumer{public static string Run()=>Healthy.Default.Good.Type==typeof(Good)?\"ok\":\"bad\";}";
        foreach (bool reverse in new[] { false, true }) {
            var (output, run) = GenerateSources(reverse ? [good, bad] : [bad, good]); var diagnostic = Assert.Single(run.Diagnostics); Assert.Equal("STXG002", diagnostic.Id); Assert.Contains("XmlUnmappedMemberHandling requires Skip (0) or Disallow (1)", diagnostic.GetMessage(CultureInfo.InvariantCulture));
            Assert.Single(run.Results.SelectMany(r => r.GeneratedSources));
            Assert.Equal(value < 0 ? new[] { "CS0075", "CS0534" } : new[] { "CS0534" }, output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id).OrderBy(id => id, StringComparer.Ordinal), StringComparer.Ordinal);
            // Preserve the original erroneous spelling above; separately test a legal negative constant.
            string legal = bad.Replace("(XmlUnmappedMemberHandling)" + value.ToString(System.Globalization.CultureInfo.InvariantCulture), "(XmlUnmappedMemberHandling)(" + value.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")", StringComparison.Ordinal);
            var (legalOutput, legalRun) = GenerateSources(reverse ? [good, legal] : [legal, good]);
            Assert.Equal("STXG002", Assert.Single(legalRun.Diagnostics).Id); Assert.Single(legalRun.Results.SelectMany(r => r.GeneratedSources));
            Assert.Equal("CS0534", Assert.Single(legalOutput.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error).Id);
        }
        var (alone, sibling) = GenerateSources(good); Assert.Empty(sibling.Diagnostics); Assert.Equal("ok", EmitHintConsumer(alone));
    }

    [Fact]
    public void Registered_annotated_collection_is_not_an_object_metadata_policy()
    {
        const string source = "using System.Collections.Generic;using System.Text.Xml;using System.Text.Xml.Serialization;[XmlUnmappedMemberHandling(XmlUnmappedMemberHandling.Skip)]public class Bag:List<int>{}[XmlSerializable(typeof(Bag))]public partial class Context:XmlSerializerContext{}";
        var (output, run) = GenerateSources(source); Assert.Equal("STXG002", Assert.Single(run.Diagnostics).Id); Assert.Empty(run.Results.SelectMany(r => r.GeneratedSources)); Assert.Equal("CS0534", Assert.Single(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).Id);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Source_owned_unmapped_attribute_lookalike_is_not_the_actual_core_contract(bool reverse)
    {
        const string fake = "using System;namespace System.Text.Xml.Serialization{[AttributeUsage(AttributeTargets.Class)]public sealed class XmlUnmappedMemberHandlingAttribute:Attribute{public XmlUnmappedMemberHandlingAttribute(global::System.Text.Xml.XmlUnmappedMemberHandling value){throw new Exception(\"must not construct fake metadata\");}}}";
        const string model = "using System;using System.Text.Xml;using System.Text.Xml.Serialization;[XmlRoot(\"m\"),XmlUnmappedMemberHandling(XmlUnmappedMemberHandling.Disallow)]public class Model{public int V{get;set;}}[XmlSerializable(typeof(Model))]public partial class Context:XmlSerializerContext{}public static class Consumer{public static string Run(){var c=new Context();if(c.Model.UnmappedMemberHandling!=null)throw new Exception(\"fake mapped\");var copy=global::System.Text.Xml.XmlSerializer.Deserialize<Model>(\"<m><V>17</V><Noise/></m>\",c.Options);if(copy?.V!=17)throw new Exception(\"read\");if(global::System.Text.Xml.Serialization.Metadata.ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(Model))!.UnmappedMemberHandling!=null)throw new Exception(\"reflection fake\");return \"ok\";}}";
        var (output, run) = GenerateSources(reverse ? [model, fake] : [fake, model]); Assert.Empty(run.Diagnostics);
        var node = Assert.Single(output.SyntaxTrees.SelectMany(t => t.GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ObjectCreationExpressionSyntax>()), n => string.Equals(n.Type.ToString(), "global::System.Text.Xml.Serialization.Metadata.XmlTypeInfo<global::Model>", StringComparison.Ordinal));
        var symbol = Assert.IsAssignableFrom<IMethodSymbol>(output.GetSemanticModel(node.SyntaxTree).GetSymbolInfo(node).Symbol); Assert.Equal(4, symbol.Parameters.Length);
        Assert.Equal("ok", EmitHintConsumer(output, expectedWarning: "CS0436"));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Actual_core_root_and_ignore_still_apply_in_generated_and_reflected_metadata(bool inherited)
    {
        string carrier = inherited ? "Base" : "Model";
        string model = $$"""
            using System.Text.Xml.Serialization;
            [XmlRoot("real",Namespace="urn:core")] public class {{carrier}}
            { [XmlIgnore] public object? Unsupported {get;set;}
              [XmlElement("value",Namespace="urn:core")] public int Value {get;set;} }
            {{(inherited ? "public class Model:Base{}" : "")}}
            [XmlSerializable(typeof(Model))] public partial class Context:XmlSerializerContext{}
            """;
        const string consumer = """
            using System;using System.Text.Xml;using System.Text.Xml.Serialization.Metadata;
            public static class Consumer { public static string Run() {
                var g=Context.Default.Model; var r=ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(Model))!;
                if(g.RootName.Name!="real"||g.RootName.Namespace!="urn:core"||!g.RootName.Equals(r.RootName)||
                   g.Properties.Count!=1||r.Properties.Count!=1||g.Properties[0].Name!="value"||r.Properties[0].Name!="value")
                    throw new Exception("real metadata");
                var v=new Model{Value=7}; string xml=XmlSerializer.Serialize(v,Context.Default);
                if(xml!="<real xmlns=\"urn:core\"><value>7</value></real>"||
                   xml!=XmlSerializer.Serialize(v,new XmlSerializerOptions(),r)||
                   XmlSerializer.Deserialize<Model>(xml,Context.Default)?.Value!=7||
                   ((Model)XmlSerializer.Deserialize(xml,new XmlSerializerOptions(),r)!).Value!=7)
                    throw new Exception("real wire/read");
                return "ok";
            }}
            """;
        var(output,run)=GenerateSources(model,consumer);
        Assert.Empty(run.Diagnostics); Assert.Null(Assert.Single(run.Results).Exception);
        Assert.Equal("ok",EmitHintConsumer(output));
    }

    [Theory]
    [InlineData("XmlRoot","string name")]
    [InlineData("XmlElement","string name")]
    [InlineData("XmlAttribute","string name")]
    [InlineData("XmlText","")]
    [InlineData("XmlIgnore","")]
    [InlineData("XmlRequired","")]
    [InlineData("XmlPropertyOrder","int order")]
    public void Source_owned_core_mapping_lookalikes_do_not_change_generated_identity(string name, string parameters)
    {
        string fake = "using System; namespace System.Text.Xml.Serialization { [AttributeUsage(AttributeTargets."+
            (string.Equals(name, "XmlRoot", StringComparison.Ordinal) ? "Class":"Property")+")] public sealed class "+name+"Attribute:Attribute { public "+name+
            "Attribute("+parameters+") {throw new Exception(\"fake constructed\");} public string Namespace {get;set;} = \"\"; } }";
        string applied = "["+name+(name switch {
            "XmlRoot" or "XmlElement" or "XmlAttribute" => "(\"changed\",Namespace=\"urn:fake\")",
            "XmlPropertyOrder" => "(2147483647)", _ => ""
        })+"]";
        const string context = "using System.Text.Xml.Serialization; [XmlSerializable(typeof(Model))] public partial class Context:XmlSerializerContext {}";
        const string consumer = """
            using System;using System.Linq;using System.Text.Xml;using System.Text.Xml.Serialization.Metadata;
            public static class Consumer { public static string Run() {
                var c=Context.Default; var g=c.Model; var r=ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(Model))!;
                if(!g.RootName.Equals(r.RootName)||g.Properties.Count!=r.Properties.Count)throw new Exception("root/count");
                for(int i=0;i<g.Properties.Count;i++) {
                    var a=g.Properties[i];var b=r.Properties[i];
                    if(a.Name!=b.Name||a.NamespaceUri!=b.NamespaceUri||a.PropertyType!=b.PropertyType||
                       a.Kind!=b.Kind||a.IsRequired!=b.IsRequired||a.Order!=b.Order)throw new Exception("member metadata");
                }
                if(g.RootName.Name!="Model"||g.RootName.Namespace!=""||g.Properties.Count!=2||
                   g.Properties[0].Name!="V"||g.Properties[1].Name!="W"||
                   g.Properties.Any(p=>p.Kind!=XmlMemberKind.Element||p.IsRequired||p.Order!=0)||
                   c.GetTypeInfo(typeof(Child))==null)throw new Exception("fake applied/discovery");
                var value=new Model{V=new Child{Value=7},W=8};
                string wire=XmlSerializer.Serialize(value,c.Options,g);
                if(wire!="<Model><V><Value>7</Value></V><W>8</W></Model>"||
                   wire!=XmlSerializer.Serialize(value,new XmlSerializerOptions(),r))throw new Exception("wire");
                Check(XmlSerializer.Deserialize<Model>(wire,c),7);
                Check((Model?)XmlSerializer.Deserialize(wire,new XmlSerializerOptions(),r),7);
                Check(XmlSerializer.Deserialize<Model>("<Model><W>8</W></Model>",c),0);
                Check((Model?)XmlSerializer.Deserialize("<Model><W>8</W></Model>",new XmlSerializerOptions(),r),0);
                return "ok";
            }
            static void Check(Model? m,int expected) {if(m==null||m.V?.Value!=expected||m.W!=8)throw new Exception("read");}}
            """;
        foreach(bool inherited in new[]{false,true}) {
            string carrier=inherited?"Base":"Model";
            string model="using System.Text.Xml.Serialization;public class Child{public int Value{get;set;}}"+
                (string.Equals(name, "XmlRoot", StringComparison.Ordinal) ? applied:"")+"public class "+carrier+"{"+(string.Equals(name, "XmlRoot", StringComparison.Ordinal) ? "":applied)+
                "public Child V{get;set;}=new();public int W{get;set;}}"+(inherited?"public class Model:Base{}":"");
            string? prior=null;
            foreach(bool reverse in new[]{false,true}) {
                string[] sources=[fake,model,context,consumer];
                var(output,run)=GenerateSources(reverse?sources.Reverse().ToArray():sources);
                Assert.Empty(run.Diagnostics);var result=Assert.Single(run.Results);Assert.Null(result.Exception);
                var generated=Assert.Single(result.GeneratedSources).SourceText.ToString();
                if(prior is not null)Assert.Equal(prior,generated);prior=generated;
                Assert.Equal("ok",EmitHintConsumer(output,expectedWarning:"CS0436"));
            }
        }
    }

    [Theory]
    [InlineData("[XmlUnmappedMemberHandling(XmlUnmappedMemberHandling.Skip)]public struct Model{}", "CS0592")]
    [InlineData("[XmlUnmappedMemberHandling(XmlUnmappedMemberHandling.Skip)]public interface Model{}", "CS0592")]
    [InlineData("public class Model{[XmlUnmappedMemberHandling(XmlUnmappedMemberHandling.Skip)]public int V{get;set;}}", "CS0592")]
    [InlineData("[XmlUnmappedMemberHandling(XmlUnmappedMemberHandling.Skip),XmlUnmappedMemberHandling(XmlUnmappedMemberHandling.Disallow)]public class Model{}", "CS0579")]
    [InlineData("[XmlUnmappedMemberHandling(\"bad\")]public class Model{}", "CS1503")]
    [InlineData("[XmlUnmappedMemberHandling]public class Model{}", "CS7036")]
    [InlineData("public class Model{public void M(){new XmlUnmappedMemberHandlingAttribute(XmlUnmappedMemberHandling.Skip).UnmappedMemberHandling=XmlUnmappedMemberHandling.Disallow;}}", "CS0200")]
    public void Unmapped_attribute_misuse_keeps_ordinary_compiler_errors(string declaration, string diagnostic)
    {
        var (output, run) = GenerateSources("using System.Text.Xml;using System.Text.Xml.Serialization;" + declaration); Assert.Empty(run.Diagnostics);
        Assert.Contains(output.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error && string.Equals(d.Id, diagnostic, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Generated_definitions_accept_unmapped_metadata_replacements_under_actual_owners(bool reverse)
    {
        const string model = """
            #nullable enable
            using System.Text.Xml.Serialization;
            [XmlRoot("m")] public class Model {[XmlAttribute("a")]public int A{get;set;}public int V{get;set;}}
            [XmlRoot("h")] public sealed class Hooked:Model,IXmlOnDeserialized {public int Hooks;public void OnDeserialized(){Hooks++;}}
            """;
        const string consumer = """
            #nullable enable
            using System;using System.Xml;using System.Text.Xml;using System.Text.Xml.Serialization;using System.Text.Xml.Serialization.Metadata;using S=System.Text.Xml.XmlSerializer;
            [XmlSerializable(typeof(Model))][XmlSerializable(typeof(Hooked))]public partial class C:XmlSerializerContext{public int Hooks;protected override XmlSerializerOptions? CreateGeneratedOptions(){Hooks++;return new();}}
            [XmlSerializable(typeof(Model))][XmlSerializable(typeof(Hooked))]public partial class D:XmlSerializerContext{public int Hooks;protected override XmlSerializerOptions? CreateGeneratedOptions(){Hooks++;return new();}}
            public static class Consumer{
                static XmlTypeInfo<T> Replace<T>(XmlTypeInfo<T> source,XmlUnmappedMemberHandling? policy)where T:Model =>
                    new(source.RootName.Name,()=>(T)source.CreateObject!(),source.Properties,source.RootName.Namespace,source.OnSerializing,source.OnSerialized,source.OnDeserializing,source.OnDeserialized,policy);
                static void Check<T>(XmlSerializerOptions options,XmlTypeInfo<T> source)where T:Model,new(){
                    if(source.UnmappedMemberHandling!=null)throw new Exception("generated default");
                    string name=source.RootName.Name;var plain=new T{A=1,V=2};string original=S.Serialize(plain,options);
                    if(!original.Contains("a=\"1\"")||!original.Contains("<V>2</V>"))throw new Exception("original");
                    foreach(string xml in new[]{"<"+name+" a='11' extra='x'><V>17</V></"+name+">","<"+name+" a='11'><V>17</V><Noise/></"+name+">"}){
                        bool rejected=false;T? global=null;try{global=S.Deserialize<T>(xml,options);}catch(XmlProcessingException){rejected=true;}
                        if(rejected!=(options.UnmappedMemberHandling==XmlUnmappedMemberHandling.Disallow))throw new Exception("actual owner fallback");
                        if(!rejected&&(global?.A!=11||global.V!=17))throw new Exception("global binding");
                        foreach(var policy in new[]{XmlUnmappedMemberHandling.Skip,XmlUnmappedMemberHandling.Disallow}){
                            var replacement=Replace(source,policy);
                            if(!ReferenceEquals(replacement.OnDeserialized,source.OnDeserialized))throw new Exception("callback identity");
                            for(int form=0;form<2;form++){
                                rejected=false;T? copy=null;try{copy=form==0?S.Deserialize(xml,options,replacement):(T?)S.Deserialize(xml,options,(XmlTypeInfo)replacement);}catch(XmlProcessingException){rejected=true;}
                                if(rejected!=(policy==XmlUnmappedMemberHandling.Disallow))throw new Exception("explicit override");
                                if(!rejected&&(copy?.A!=11||copy.V!=17||(copy is Hooked h&&h.Hooks!=1)))throw new Exception("replacement binding/callback");
                            }
                        }
                    }
                    if(S.Serialize(plain,options)!=original||source.UnmappedMemberHandling!=null)throw new Exception("owner contamination");
                }
                static void Both(XmlSerializerOptions options,XmlSerializerContext origin){Check(options,(XmlTypeInfo<Model>)origin.GetTypeInfo(typeof(Model))!);Check(options,(XmlTypeInfo<Hooked>)origin.GetTypeInfo(typeof(Hooked))!);}
                public static string Run(){
                    foreach(XmlSerializerContext origin in new XmlSerializerContext[]{new C(),new D()}){
                        var source=origin.GetTypeInfo(typeof(Model))!;
                        foreach(var policy in new[]{XmlUnmappedMemberHandling.Skip,XmlUnmappedMemberHandling.Disallow})Both(new XmlSerializerOptions{TypeInfoResolver=origin,UnmappedMemberHandling=policy},origin);
                        if((origin is C c?c.Hooks:((D)origin).Hooks)!=0)throw new Exception("external hook");
                        var suppliedOptions=new XmlSerializerOptions{UnmappedMemberHandling=XmlUnmappedMemberHandling.Disallow};XmlSerializerContext supplied=origin is C?new C(suppliedOptions):new D(suppliedOptions);
                        if(!ReferenceEquals(supplied.Options,suppliedOptions)||!ReferenceEquals(supplied.GetTypeInfo(typeof(Model)),source))throw new Exception("owner identity");
                        Both(suppliedOptions,supplied);Both(origin.Options,origin);
                        if((origin is C c2?c2.Hooks:((D)origin).Hooks)!=1)throw new Exception("lazy owner");
                        int modifiers=0;var modified=new XmlSerializerOptions{TypeInfoResolver=origin.WithAddedModifier(i=>{
                            if(i.Type!=typeof(Model))return i;modifiers++;return new XmlTypeInfo(i.Type,i.RootName.Name,i.CreateObject,i.Properties,i.RootName.Namespace,i.OnSerializing,i.OnSerialized,i.OnDeserializing,i.OnDeserialized,XmlUnmappedMemberHandling.Disallow);})};
                        for(int n=0;n<2;n++){bool rejected=false;try{S.Deserialize<Model>("<m><Noise/><V>17</V></m>",modified);}catch(XmlProcessingException){rejected=true;}if(!rejected)throw new Exception("modifier policy");}
                        if(modifiers!=1||source.UnmappedMemberHandling!=null)throw new Exception("modifier cache/isolation");
                    }
                    return "ok";
                }
            }
            """;
        var (output, run) = GenerateSources(reverse ? [consumer, model] : [model, consumer]); Assert.Empty(run.Diagnostics);
        var constructions = output.SyntaxTrees.SelectMany(t => t.GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ObjectCreationExpressionSyntax>().Select(n => (Tree: t, Node: n)))
            .Where(p => p.Node.Type.ToString().StartsWith("global::System.Text.Xml.Serialization.Metadata.XmlTypeInfo<global::", StringComparison.Ordinal)).ToArray();
        Assert.Equal(4, constructions.Length);
        foreach (var (tree, node) in constructions) {
            var symbol = Assert.IsAssignableFrom<IMethodSymbol>(output.GetSemanticModel(tree).GetSymbolInfo(node).Symbol);
            var hooked = node.Type.ToString().Contains("Hooked", StringComparison.Ordinal); Assert.Equal(hooked ? 8 : 4, symbol.Parameters.Length);
            Assert.Equal(SpecialType.System_String, symbol.Parameters[0].Type.SpecialType);
            var factory = Assert.IsAssignableFrom<INamedTypeSymbol>(symbol.Parameters[1].Type); Assert.Equal("Func", factory.Name);
            Assert.Equal(hooked ? "Hooked" : "Model", Assert.Single(factory.TypeArguments).Name);
            if (hooked) Assert.All(symbol.Parameters.Skip(4), p => {
                var action = Assert.IsAssignableFrom<INamedTypeSymbol>(p.Type); Assert.Equal("Action", action.Name);
                Assert.Equal(SpecialType.System_Object, Assert.Single(action.TypeArguments).SpecialType); Assert.Equal(NullableAnnotation.Annotated, p.NullableAnnotation);
            });
        }
        Assert.Equal("ok", EmitHintConsumer(output));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Generated_definitions_accept_lifecycle_replacements_under_actual_owners(bool reverse)
    {
        const string model = """
            #nullable enable
            using System.Text.Xml.Serialization;
            [XmlRoot("m")] public class Model {[XmlAttribute("a")]public int A{get;set;}[XmlRequired]public int V{get;set;}}
            """;
        const string consumer = """
            #nullable enable
            using System;using System.Linq;using System.Text.Xml;using System.Text.Xml.Serialization;using System.Text.Xml.Serialization.Metadata;using S=System.Text.Xml.XmlSerializer;
            [XmlSerializable(typeof(Model))] public partial class C:XmlSerializerContext{public int Hooks;protected override XmlSerializerOptions? CreateGeneratedOptions(){Hooks++;return new();}}
            [XmlSerializable(typeof(Model))] public partial class D:XmlSerializerContext{public int Hooks;protected override XmlSerializerOptions? CreateGeneratedOptions(){Hooks++;return new();}}
            public static class Consumer{
                static void NoCallbacks(XmlTypeInfo i){if(i.OnSerializing!=null||i.OnSerialized!=null||i.OnDeserializing!=null||i.OnDeserialized!=null)throw new Exception("producer default");}
                static void Check(XmlSerializerOptions options,XmlTypeInfo<Model> source){
                    NoCallbacks(source);var plain=new Model{A=1,V=2};string original=S.Serialize(plain,options);if(original!="<m a=\"1\"><V>2</V></m>")throw new Exception("original");
                    int[] calls=new int[4];object? writing=null;object? reading=null;
                    var replacement=new XmlTypeInfo<Model>(source.RootName.Name,()=>{reading=source.CreateObject!();return (Model)reading;},source.Properties,source.RootName.Namespace,
                        o=>{calls[0]++;if(!ReferenceEquals(o,writing))throw new Exception("write receiver");((Model)o).A=7;((Model)o).V=9;},
                        o=>{calls[1]++;if(((Model)o).V!=9)throw new Exception("write sequence");((Model)o).V=99;},
                        o=>{calls[2]++;if(!ReferenceEquals(o,reading))throw new Exception("read receiver");((Model)o).V=100;},
                        o=>{calls[3]++;if(((Model)o).V!=11)throw new Exception("read sequence");((Model)o).V++;});
                    for(int form=0;form<2;form++){
                        var value=new Model();writing=value;string xml=form==0?S.Serialize(value,options,replacement):S.Serialize((object)value,options,(XmlTypeInfo)replacement);
                        if(xml!="<m a=\"7\"><V>9</V></m>"||value.V!=99)throw new Exception("callback wire");
                        const string input="<m a='12'><V>11</V></m>";var copy=form==0?S.Deserialize(input,options,replacement):(Model?)S.Deserialize(input,options,(XmlTypeInfo)replacement);
                        if(copy?.A!=12||copy.V!=12||!ReferenceEquals(copy,reading))throw new Exception("callback payload");
                    }
                    if(calls.Any(n=>n!=2)||S.Serialize(plain,options)!=original)throw new Exception("operation isolation");NoCallbacks(source);
                }
                public static string Run(){
                    foreach(XmlSerializerContext origin in new XmlSerializerContext[]{new C(),new D()}){
                        var source=(XmlTypeInfo<Model>)origin.GetTypeInfo(typeof(Model))!;Check(new XmlSerializerOptions{TypeInfoResolver=origin},source);
                        if((origin is C c?c.Hooks:((D)origin).Hooks)!=0)throw new Exception("external hook");
                        var suppliedOptions=new XmlSerializerOptions();XmlSerializerContext supplied=origin is C?new C(suppliedOptions):new D(suppliedOptions);
                        if(!ReferenceEquals(supplied.Options,suppliedOptions)||!ReferenceEquals(supplied.GetTypeInfo(typeof(Model)),source))throw new Exception("owner identity");Check(suppliedOptions,source);Check(origin.Options,source);
                        if((origin is C c2?c2.Hooks:((D)origin).Hooks)!=1)throw new Exception("lazy owner");
                        int modifiers=0,callbacks=0;var modified=new XmlSerializerOptions{TypeInfoResolver=origin.WithAddedModifier(i=>{modifiers++;return new XmlTypeInfo(i.Type,i.RootName.Name,i.CreateObject,i.Properties,i.RootName.Namespace,_=>callbacks++,null,null,null);})};
                        if(S.Serialize(new Model{A=3,V=4},modified)!="<m a=\"3\"><V>4</V></m>"||S.Serialize(new Model{A=5,V=6},modified)!="<m a=\"5\"><V>6</V></m>"||modifiers!=1||callbacks!=2)throw new Exception("modifier cache");NoCallbacks(source);
                    }
                    return "ok";
                }
            }
            """;
        var (output, run) = GenerateSources(reverse ? [consumer, model] : [model, consumer]); Assert.Empty(run.Diagnostics);
        var created = output.SyntaxTrees.SelectMany(t => t.GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ObjectCreationExpressionSyntax>().Select(n => (Tree: t, Node: n)))
            .Where(p => string.Equals(p.Node.Type.ToString(), "global::System.Text.Xml.Serialization.Metadata.XmlTypeInfo<global::Model>", StringComparison.Ordinal)).ToArray(); Assert.Equal(2, created.Length);
        foreach (var (tree, node) in created) { var symbol = Assert.IsAssignableFrom<IMethodSymbol>(output.GetSemanticModel(tree).GetSymbolInfo(node).Symbol); Assert.Equal(4, symbol.Parameters.Length); }
        Assert.Equal("ok", EmitHintConsumer(output));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Interface_callbacks_use_real_core_symbols_and_shared_slots_under_generated_owners(bool reverse)
    {
        const string model = """
            #nullable enable
            using System;using System.Collections;using System.Collections.Generic;using System.Text.Xml.Serialization;
            [XmlRoot("m",Namespace="urn:hooks")]public class Model:IXmlOnSerializing,IXmlOnSerialized,IXmlOnDeserializing,IXmlOnDeserialized{
                public Model(){Trace.Add("ctor");}[XmlAttribute("a")]public int A{get;set;}[XmlRequired]public int V{get;set;}[XmlIgnore]public List<string> Trace{get;}=new();[XmlIgnore]public object? Receiver{get;private set;}
                public void OnSerializing(){Receiver=this;Trace.Add("bw");A=7;V=9;}public void OnSerialized(){Receiver=this;Trace.Add("aw");V=99;}
                public void OnDeserializing(){Receiver=this;Trace.Add("br");V=100;}public void OnDeserialized(){Receiver=this;Trace.Add("ar");V++;}}
            public class Counter{[XmlIgnore]public int Calls{get;set;}}
            public class S0:Counter,IXmlOnSerializing{public void OnSerializing(){Calls++;}}
            public class S1:Counter,IXmlOnSerialized{public void OnSerialized(){Calls++;}}
            public class S2:Counter,IXmlOnDeserializing{public void OnDeserializing(){Calls++;}}
            public class S3:Counter,IXmlOnDeserialized{public void OnDeserialized(){Calls++;}}
            public class Base:Counter,IXmlOnSerializing{public virtual void OnSerializing(){Calls++;}}
            public class Inherited:Base{}public class Overridden:Base{public override void OnSerializing(){Calls+=10;}}
            public class Reimplemented:Base,IXmlOnSerializing{void IXmlOnSerializing.OnSerializing(){Calls+=20;}}
            public class Explicit:Counter,IXmlOnSerializing{void IXmlOnSerializing.OnSerializing(){Calls+=30;}public void OnSerializing(){Calls+=1000;}}
            public class Convention:Counter{public void OnSerializing(){Calls+=1000;}}
            public class Generic:Counter,IEnumerable<int>,IXmlOnSerializing{public IEnumerator<int> GetEnumerator(){yield break;}IEnumerator IEnumerable.GetEnumerator()=>GetEnumerator();public void OnSerializing(){Calls++;}}
            public class Nongeneric:Counter,IEnumerable,IXmlOnSerialized{public IEnumerator GetEnumerator(){yield break;}public void OnSerialized(){Calls++;}}
            """;
        const string consumer = """
            #nullable enable
            using System;using System.Linq;using System.Xml.Linq;using System.Text.Xml;using System.Text.Xml.Serialization;using System.Text.Xml.Serialization.Metadata;using S=System.Text.Xml.XmlSerializer;
            [XmlSerializable(typeof(Model))][XmlSerializable(typeof(S0))][XmlSerializable(typeof(S1))][XmlSerializable(typeof(S2))][XmlSerializable(typeof(S3))][XmlSerializable(typeof(Inherited))][XmlSerializable(typeof(Overridden))][XmlSerializable(typeof(Reimplemented))][XmlSerializable(typeof(Explicit))][XmlSerializable(typeof(Convention))][XmlSerializable(typeof(Generic))][XmlSerializable(typeof(Nongeneric))]
            public partial class C:XmlSerializerContext{public int Hooks;protected override XmlSerializerOptions? CreateGeneratedOptions(){Hooks++;return new();}}
            [XmlSerializable(typeof(Model))][XmlSerializable(typeof(S0))][XmlSerializable(typeof(S1))][XmlSerializable(typeof(S2))][XmlSerializable(typeof(S3))][XmlSerializable(typeof(Inherited))][XmlSerializable(typeof(Overridden))][XmlSerializable(typeof(Reimplemented))][XmlSerializable(typeof(Explicit))][XmlSerializable(typeof(Convention))][XmlSerializable(typeof(Generic))][XmlSerializable(typeof(Nongeneric))]
            public partial class D:XmlSerializerContext{public int Hooks;protected override XmlSerializerOptions? CreateGeneratedOptions(){Hooks++;return new();}}
            public static class Consumer{
                static Action<object>?[] Slots(XmlTypeInfo i)=>new[]{i.OnSerializing,i.OnSerialized,i.OnDeserializing,i.OnDeserialized};
                static void Check(XmlSerializerOptions options,XmlTypeInfo<Model> info){
                    if(Slots(info).Any(a=>a==null)||info.RootName.Namespace!="urn:hooks")throw new Exception("source slots/ns");
                    for(int form=0;form<3;form++){
                        var value=new Model();string xml=form==0?S.Serialize(value,options):form==1?S.Serialize(value,options,info):S.Serialize((object)value,options,(XmlTypeInfo)info);var tree=XElement.Parse(xml);
                        if(tree.Name.NamespaceName!="urn:hooks"||tree.Attribute("a")?.Value!="7"||tree.Element(XName.Get("V",""))?.Value!="9"||value.V!=99||!ReferenceEquals(value,value.Receiver)||!value.Trace.SequenceEqual(new[]{"ctor","bw","aw"}))throw new Exception("write hooks");
                        const string input="<m xmlns='urn:hooks' a='12'><V xmlns=''>11</V></m>";var copy=form==0?S.Deserialize<Model>(input,options):form==1?S.Deserialize(input,options,info):(Model?)S.Deserialize(input,options,(XmlTypeInfo)info);
                        if(copy?.A!=12||copy.V!=12||!ReferenceEquals(copy,copy.Receiver)||!copy.Trace.SequenceEqual(new[]{"ctor","br","ar"}))throw new Exception("read hooks");
                    }
                    var legacy=new XmlTypeInfo<Model>("m",()=>new Model(),info.Properties,"urn:hooks");var nohooks=new Model{A=1,V=2};var plain=XElement.Parse(S.Serialize(nohooks,options,legacy));if(plain.Element("V")?.Value!="2"||nohooks.Trace.Count!=1)throw new Exception("legacy authority");
                }
                public static string Run(){
                    var cases=new[]{(typeof(S0),0,1),(typeof(S1),1,1),(typeof(S2),2,1),(typeof(S3),3,1),(typeof(Inherited),0,1),(typeof(Overridden),0,10),(typeof(Reimplemented),0,20),(typeof(Explicit),0,30),(typeof(Convention),-1,0),(typeof(Generic),-1,0),(typeof(Nongeneric),-1,0)};
                    foreach(XmlSerializerContext origin in new XmlSerializerContext[]{new C(),new D()}){
                        foreach(var (type,slot,count) in cases){var info=origin.GetTypeInfo(type)!;var reflected=ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(type)!;var actions=Slots(info);var other=Slots(reflected);for(int i=0;i<4;i++)if((actions[i]!=null)!=(i==slot)||(actions[i]!=null)!=(other[i]!=null))throw new Exception("slot parity");var value=(Counter)info.CreateObject!();if(slot>=0)actions[slot]!(value);if(value.Calls!=count)throw new Exception("single CLR dispatch");}
                        var root=(XmlTypeInfo<Model>)origin.GetTypeInfo(typeof(Model))!;Check(new XmlSerializerOptions{TypeInfoResolver=origin},root);if((origin is C c?c.Hooks:((D)origin).Hooks)!=0)throw new Exception("external owner hook");
                        var options=new XmlSerializerOptions();XmlSerializerContext supplied=origin is C?new C(options):new D(options);if(!ReferenceEquals(supplied.Options,options)||!ReferenceEquals(root,supplied.GetTypeInfo(typeof(Model))))throw new Exception("owner identity");Check(options,root);Check(origin.Options,root);if((origin is C c2?c2.Hooks:((D)origin).Hooks)!=1)throw new Exception("lazy owner");
                    }
                    return "ok";
                }
            }
            """;
        var (output, run) = GenerateSources(reverse ? [consumer, model] : [model, consumer]); Assert.Empty(run.Diagnostics);
        var constructions = output.SyntaxTrees.SelectMany(t => t.GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ObjectCreationExpressionSyntax>().Select(n => (Tree: t, Node: n)))
            .Where(p => p.Node.Type.ToString().StartsWith("global::System.Text.Xml.Serialization.Metadata.XmlTypeInfo<", StringComparison.Ordinal)).ToArray(); Assert.Equal(24, constructions.Length);
        int extended = 0;
        foreach (var (tree, node) in constructions) { var symbol = Assert.IsAssignableFrom<IMethodSymbol>(output.GetSemanticModel(tree).GetSymbolInfo(node).Symbol); Assert.Contains(symbol.Parameters.Length, new[] { 4, 8 }); if (symbol.Parameters.Length == 8) extended++; }
        Assert.Equal(18, extended); Assert.Equal("ok", EmitHintConsumer(output));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Source_defined_same_fullname_interface_is_not_the_core_callback_contract(bool reverse)
    {
        const string model = """
            #nullable enable
            namespace System.Text.Xml.Serialization{public interface IXmlOnSerializing{void OnSerializing();}}
            public class Fake:System.Text.Xml.Serialization.IXmlOnSerializing{[System.Text.Xml.Serialization.XmlIgnore]public int Calls{get;set;}public void OnSerializing(){Calls++;}}
            public class Real:System.Text.Xml.Serialization.IXmlOnSerialized{[System.Text.Xml.Serialization.XmlIgnore]public int Calls{get;set;}public void OnSerialized(){Calls++;}}
            """;
        const string consumer = """
            #nullable enable
            using System;using System.Text.Xml;using System.Text.Xml.Serialization;using System.Text.Xml.Serialization.Metadata;
            [XmlSerializable(typeof(Fake))][XmlSerializable(typeof(Real))]public partial class C:XmlSerializerContext{}
            public static class Consumer{public static string Run(){var c=new C();var f=c.Fake;var r=c.Real;if(f.OnSerializing!=null||ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(Fake))!.OnSerializing!=null||r.OnSerializing!=null||r.OnSerialized==null)throw new Exception("identity");var fake=new Fake();var real=new Real();XmlSerializer.Serialize(fake,c);XmlSerializer.Serialize(real,c);if(fake.Calls!=0||real.Calls!=1)throw new Exception("dispatch");return "ok";}}
            """;
        var (output, run) = GenerateSources(reverse ? [consumer, model] : [model, consumer]); Assert.Empty(run.Diagnostics);
        var warning = Assert.Single(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning)); Assert.Equal("CS0436", warning.Id);
        Assert.DoesNotContain(output.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error); Assert.Equal("ok", EmitHintConsumer(output, expectedWarning: "CS0436"));
    }

    [Fact]
    public void Callback_interfaces_do_not_admit_struct_models_to_generation()
    {
        var (output, run) = Generate("public struct Model:IXmlOnSerializing{public void OnSerializing(){throw new System.Exception(\"not called\");}}");
        Assert.Contains(run.Diagnostics, d => string.Equals(d.Id, "STXG002", StringComparison.Ordinal)); Assert.Empty(run.Results.SelectMany(r => r.GeneratedSources));
        var error = Assert.Single(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)); Assert.Equal("CS0534", error.Id);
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
