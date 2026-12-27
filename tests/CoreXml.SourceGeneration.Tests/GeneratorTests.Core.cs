using System.Globalization;
using System.Runtime.Loader;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using CoreXml.SourceGeneration;
using CoreXml.Serialization;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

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
    [TestCase("Default","Fourth","Fifth")]
    [TestCase("Default","Fifth","Fourth")]
    [TestCase("Metadata","Fourth","Fifth")]
    [TestCase("Metadata","Fifth","Fourth")]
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
            run.Diagnostics.ShouldBeEmpty();
            var result = run.Results.ShouldHaveSingleItem(); result.Exception.ShouldBeNull();
            string generated = result.GeneratedSources.ShouldHaveSingleItem().SourceText.ToString();
            var generatedRoot = CSharpSyntaxTree.ParseText(generated).GetRoot();
            var optionsMethod = generatedRoot.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax>()
                .Where(m => string.Equals(m.Identifier.ValueText, "CreateGeneratedOptions", StringComparison.Ordinal) && m.ParameterList.Parameters.Count == 0)
                .ShouldHaveSingleItem();
            var optionsCreation = optionsMethod.ExpressionBody!.Expression.ShouldBeOfType<Microsoft.CodeAnalysis.CSharp.Syntax.ObjectCreationExpressionSyntax>();
            optionsCreation.Type.ToString().ShouldBe("global::CoreXml.XmlSerializerOptions");
            optionsCreation.Initializer.ShouldNotBeNull();
            var editionAssignment = optionsCreation.Initializer!.Expressions.ShouldHaveSingleItem().ShouldBeOfType<Microsoft.CodeAnalysis.CSharp.Syntax.AssignmentExpressionSyntax>();
            editionAssignment.Left.ToString().ShouldBe("XmlEdition");
            editionAssignment.Right.ToString().ShouldBe("global::CoreXml.Xml10Edition." + edition);
            generated.ShouldNotContain("Xml10Edition." + opposite,Shouldly.Case.Sensitive);
            if (string.Equals(mode, "Default", StringComparison.Ordinal)) generated.ShouldContain("static (global::CoreXml.Utf8XmlWriter writer, global::Model value) =>",Shouldly.Case.Sensitive);
            else generated.ShouldNotContain("global::CoreXml.Utf8XmlWriter",Shouldly.Case.Sensitive);
            EmitHintConsumer(output).ShouldBe("ok");
        }
    }
    [TestCase("Default","Fourth")]
    [TestCase("Default","Fifth")]
    [TestCase("Metadata","Fourth")]
    [TestCase("Metadata","Fifth")]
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
        run.Diagnostics.ShouldBeEmpty(); run.Results.ShouldHaveSingleItem().Exception.ShouldBeNull();
        run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem();
        EmitHintConsumer(output).ShouldBe("ok");
    }
    [TestCase("","Default")]
    [TestCase("[XmlSourceGenerationOptions]","Default")]
    [TestCase("[XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode.Default)]","Default")]
    [TestCase("[XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode.Metadata)]","Metadata")]
    [TestCase("[XmlSourceGenerationOptions(WriteIndented=true)]","Default")]
    [TestCase("[XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode.Metadata,WriteIndented=true)]","Metadata")]
    public void Independent_edition_omitted_setting_has_no_incidental_generated_edition_binding(string attribute, string mode)
    {
        var (output, run) = Generate("public sealed class Model { public int Value {get;set;} }",
            contextDeclaration: attribute + " public partial class Context : XmlSerializerContext");
        run.Diagnostics.ShouldBeEmpty();
        var result = run.Results.ShouldHaveSingleItem(); result.Exception.ShouldBeNull();
        string generated = result.GeneratedSources.ShouldHaveSingleItem().SourceText.ToString();
        generated.ShouldNotContain("XmlEdition",Shouldly.Case.Sensitive); generated.ShouldNotContain("Xml10Edition",Shouldly.Case.Sensitive);
        if (attribute.Contains("WriteIndented", StringComparison.Ordinal))
        {
            var optionsMethod = CSharpSyntaxTree.ParseText(generated).GetRoot()
                .DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax>()
                .Where(m => string.Equals(m.Identifier.ValueText, "CreateGeneratedOptions", StringComparison.Ordinal) && m.ParameterList.Parameters.Count == 0)
                .ShouldHaveSingleItem();
            var optionsCreation = optionsMethod.ExpressionBody!.Expression.ShouldBeOfType<Microsoft.CodeAnalysis.CSharp.Syntax.ObjectCreationExpressionSyntax>();
            optionsCreation.Type.ToString().ShouldBe("global::CoreXml.XmlSerializerOptions");
            optionsCreation.Initializer.ShouldNotBeNull();
            var indentAssignment = optionsCreation.Initializer!.Expressions.ShouldHaveSingleItem().ShouldBeOfType<Microsoft.CodeAnalysis.CSharp.Syntax.AssignmentExpressionSyntax>();
            indentAssignment.Left.ToString().ShouldBe("WriteIndented");
            indentAssignment.Right.ToString().ShouldBe("true");
        }
        else generated.ShouldNotContain("CreateGeneratedOptions",Shouldly.Case.Sensitive);
        if (string.Equals(mode, "Default", StringComparison.Ordinal)) generated.ShouldContain("global::CoreXml.Utf8XmlWriter",Shouldly.Case.Sensitive);
        else generated.ShouldNotContain("global::CoreXml.Utf8XmlWriter",Shouldly.Case.Sensitive);
        output.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error).ShouldBeFalse();
        using var pe = new MemoryStream(); var emitted = output.Emit(pe);
        emitted.Success.ShouldBeTrue(string.Join("\n", emitted.Diagnostics)); pe.Length.ShouldNotBe(0);
    }
    [TestCase("Default","0")]
    [TestCase("Default","3")]
    [TestCase("Default","6")]
    [TestCase("Default","-1")]
    [TestCase("Default","int.MinValue")]
    [TestCase("Default","int.MaxValue")]
    [TestCase("Metadata","0")]
    [TestCase("Metadata","3")]
    [TestCase("Metadata","6")]
    [TestCase("Metadata","-1")]
    [TestCase("Metadata","int.MinValue")]
    [TestCase("Metadata","int.MaxValue")]
    public void Independent_edition_invalid_constants_report_exact_STXG005_and_preserve_a_healthy_sibling(string mode, string value)
    {
        string setting = "XmlEdition=(Xml10Edition)" + value;
        string arguments = "GenerationMode=XmlSourceGenerationMode." + mode + "," + setting;
        string bad = SettingsContext(arguments, "Bad"), plain = SettingsContext(arguments, "Plain", roots: false);
        foreach (bool reverse in new[] { false, true })
        {
            string[] inputs = [SettingsModel, bad, plain, SettingsGood];
            var (output, run) = GenerateSources(reverse ? inputs.Reverse().ToArray() : inputs);
            var result = run.Results.ShouldHaveSingleItem(); result.Exception.ShouldBeNull();
            run.Diagnostics.Length.ShouldBe(2);
            run.Diagnostics.ShouldAllMatch(diagnostic => {
                diagnostic.Id.ShouldBe("CXMLG005"); diagnostic.Severity.ShouldBe(DiagnosticSeverity.Error);
                diagnostic.Descriptor.Category.ShouldBe("CoreXml");
                diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture).ShouldBe("'XmlEdition' must be Fourth (4) or Fifth (5).");
                diagnostic.Location.IsInSource.ShouldBeTrue();
                diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan).ShouldBe(setting);
            });
            run.Diagnostics.Select(d => d.Location.SourceTree!.ToString()).Order(StringComparer.Ordinal).ShouldBe(new[] { bad, plain }.Order(StringComparer.Ordinal));
            result.GeneratedSources.ShouldHaveSingleItem();
            output.GetDiagnostics().Any(d => string.Equals(d.Id, "CS0534", StringComparison.Ordinal) && d.Severity == DiagnosticSeverity.Error).ShouldBeTrue();
            using var pe = new MemoryStream(); output.Emit(pe).Success.ShouldBeFalse(); pe.Length.ShouldBe(0);
            var rejected = output.SyntaxTrees.Where(t => string.Equals(t.ToString(), bad, StringComparison.Ordinal) || string.Equals(t.ToString(), plain, StringComparison.Ordinal)).ToArray();
            EmitHintConsumer(output.RemoveSyntaxTrees(rejected)).ShouldBe("wire");
        }
    }
    [TestCase("enum Xml10Edition { Fourth=4, Fifth=5 }",true)]
    [TestCase("enum Xml10Edition { Fourth=0, Fifth=1 }",true)]
    [TestCase("class Xml10Edition {}",true)]
    [TestCase("class XmlSerializerOptions { public core::CoreXml.Xml10Edition XmlEdition {get;set;} }",true)]
    [TestCase("class XmlSerializerOptions { public int XmlEdition {get;set;} }",true)]
    [TestCase("class XmlSerializerOptions { public core::CoreXml.Xml10Edition XmlEdition {get;} }",true)]
    [TestCase("class XmlSerializerOptions { public core::CoreXml.Xml10Edition XmlEdition {get;init;} }",true)]
    [TestCase("class XmlSerializerOptions {}",true)]
    [TestCase("class XmlSourceGenerationOptionsAttribute { public core::CoreXml.Xml10Edition XmlEdition {get;set;} }",true)]
    [TestCase("class XmlSourceGenerationOptionsAttribute {}",true)]
    [TestCase("",false)]
    public void Independent_edition_explicit_requests_require_genuine_globally_bound_Core_capabilities(string shadow, bool globalCore)
    {
        // Current genuine Core, not a stub or a historical-Core compatibility witness.
        string corePath = typeof(XmlSerializerContext).Assembly.Location;
        var references = References.DistinctBy(r => r.Display, StringComparer.Ordinal).Select(r => string.Equals(r.Display, corePath
, StringComparison.Ordinal) ? MetadataReference.CreateFromFile(corePath, MetadataReferenceProperties.Assembly.WithAliases(globalCore ? ["global", "core"] : ["core"])) : r).ToArray();
        references.Where(r => r.Properties.Aliases.Contains("core", StringComparer.Ordinal)).ShouldHaveSingleItem();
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
            NUnit.Framework.Assert.That(input.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), Is.EqualTo(new[] { "CS0534" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            var genuine = input.SourceModule.ReferencedAssemblySymbols.Single(a => a.GetTypeByMetadataName("CoreXml.XmlSerializer") is not null);
            var edition = genuine.GetTypeByMetadataName("CoreXml.Xml10Edition")!;
            var options = genuine.GetTypeByMetadataName("CoreXml.XmlSerializerOptions")!;
            edition.TypeKind.ShouldBe(TypeKind.Enum);
            SymbolEqualityComparer.Default.Equals(edition, options.GetMembers("XmlEdition").OfType<IPropertySymbol>().ShouldHaveSingleItem().Type).ShouldBeTrue();
            GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
            driver = driver.RunGeneratorsAndUpdateCompilation(input, out var output, out _);
            var run = driver.GetRunResult(); var result = run.Results.ShouldHaveSingleItem();
            result.Exception.ShouldBeNull(); result.GeneratedSources.ShouldBeEmpty();
            var diagnostic = run.Diagnostics.ShouldHaveSingleItem();
            diagnostic.Id.ShouldBe("CXMLG001"); diagnostic.Severity.ShouldBe(DiagnosticSeverity.Error);
            diagnostic.Descriptor.Category.ShouldBe("CoreXml");
            diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture).ShouldBe("Context 'Context' cannot emit XmlEdition with the expected globally bound Core enum and properties.");
            diagnostic.Location.IsInSource.ShouldBeTrue();
            diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan).ShouldBe("Context");
            output.GetDiagnostics().Any(d => string.Equals(d.Id, "CS8785", StringComparison.Ordinal)).ShouldBeFalse();
            using var pe = new MemoryStream(); var emitted = output.Emit(pe);
            emitted.Success.ShouldBeFalse(); pe.Length.ShouldBe(0);
            emitted.Diagnostics.Any(d => string.Equals(d.Id, "CS0534", StringComparison.Ordinal) && d.Severity == DiagnosticSeverity.Error).ShouldBeTrue();
        }
    }
    [TestCase("Default")]
    [TestCase("Metadata")]
    public void Generated_integer_and_Boolean_formatting_uses_invariant_and_literal_expressions(string mode)
    {
        var (output, run) = Generate("public sealed class Model { public int Number { get; set; } public bool Flag { get; set; } }",
            contextDeclaration: "[XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode." + mode + ")] public partial class Context : XmlSerializerContext");
        run.Diagnostics.ShouldBeEmpty();
        var result = run.Results.ShouldHaveSingleItem();
        result.Exception.ShouldBeNull();
        string source = result.GeneratedSources.ShouldHaveSingleItem().SourceText.ToString();
        source.ShouldNotContain("global::System.Xml.XmlConvert.ToString",Shouldly.Case.Sensitive);
        if (string.Equals(mode, "Default", StringComparison.Ordinal))
        {
            source.ShouldContain("static (global::CoreXml.Utf8XmlWriter writer, global::Model value) =>",Shouldly.Case.Sensitive);
            source.ShouldContain("writer.Text(member.ToString(global::System.Globalization.CultureInfo.InvariantCulture));",Shouldly.Case.Sensitive);
            source.ShouldContain("writer.Text(member ? \"true\" : \"false\");",Shouldly.Case.Sensitive);
        }
        else
        {
            source.ShouldNotContain("global::CoreXml.Utf8XmlWriter",Shouldly.Case.Sensitive);
            source.ShouldNotContain("CultureInfo.InvariantCulture",Shouldly.Case.Sensitive);
        }
        output.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error).ShouldBeFalse();
        using var pe = new MemoryStream();
        var emitted = output.Emit(pe);
        emitted.Success.ShouldBeTrue(string.Join("\n", emitted.Diagnostics));
    }
    [TestCase("long","Default")] [TestCase("long","Metadata")]
    [TestCase("decimal","Default")] [TestCase("decimal","Metadata")]
    [TestCase("mixed","Default")] [TestCase("mixed","Metadata")]
    public void Generated_wide_numeric_formatters_bind_only_the_used_framework_overloads(string shape, string mode)
    {
        string members = string.Equals(shape, "mixed", StringComparison.Ordinal) ? "public long Number {get;set;} public decimal Amount {get;set;}" : $"public {shape} Value {{get;set;}}";
        var (output, run) = Generate("public sealed class Model { " + members + " }",
            contextDeclaration: "[XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode." + mode + ")] public partial class Context : XmlSerializerContext");
        run.Diagnostics.ShouldBeEmpty(); var result = run.Results.ShouldHaveSingleItem(); result.Exception.ShouldBeNull();
        var generated = result.GeneratedSources.ShouldHaveSingleItem(); string source = generated.SourceText.ToString();
        bool direct = string.Equals(mode, "Default", StringComparison.Ordinal);
        source.Contains("static (global::CoreXml.Utf8XmlWriter writer, global::Model value) =>", StringComparison.Ordinal).ShouldBe(direct);
        source.Contains("global::System.Globalization.CultureInfo.InvariantCulture", StringComparison.Ordinal).ShouldBe(direct && !string.Equals(shape, "decimal", StringComparison.Ordinal));
        source.Contains("global::System.Globalization.NumberFormatInfo.InvariantInfo", StringComparison.Ordinal).ShouldBe(direct && !string.Equals(shape, "long", StringComparison.Ordinal));
        var semantic = output.GetSemanticModel(generated.SyntaxTree);
        var calls = generated.SyntaxTree.GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>()
            .Where(n => n.Expression.ToString().EndsWith(".ToString", StringComparison.Ordinal) && n.ArgumentList.Arguments.Count == 1).ToArray();
        calls.Length.ShouldBe(direct ? string.Equals(shape, "mixed", StringComparison.Ordinal) ? 2 : 1 : 0);
        foreach (var call in calls)
        {
            var method = semantic.GetSymbolInfo(call).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!;
            (method.ContainingType.SpecialType is SpecialType.System_Int64 or SpecialType.System_Decimal).ShouldBeTrue();
            method.Parameters.ShouldHaveSingleItem().Type.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString().ShouldBe("System.IFormatProvider");
            var provider = semantic.GetSymbolInfo(call.ArgumentList.Arguments[0].Expression).Symbol.ShouldBeAssignableTo<IPropertySymbol>()!;
            (provider.ContainingType.ToDisplayString() + "." + provider.Name).ShouldBe(method.ContainingType.SpecialType == SpecialType.System_Decimal ? "System.Globalization.NumberFormatInfo.InvariantInfo" : "System.Globalization.CultureInfo.InvariantCulture");
            provider.Locations.Any(l => l.IsInSource).ShouldBeFalse();
        }
        output.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error).ShouldBeFalse();
        using var pe = new MemoryStream(); var emitted = output.Emit(pe);
        emitted.Success.ShouldBeTrue(string.Join("\n", emitted.Diagnostics));
    }
    [TestCase("long","CultureInfo","InvariantCulture",false)]
    [TestCase("decimal","NumberFormatInfo","InvariantInfo",false)]
    [TestCase("long","NumberFormatInfo","InvariantInfo",true)]
    [TestCase("decimal","CultureInfo","InvariantCulture",true)]
    public void Wide_numeric_formatter_shadows_reject_only_the_used_provider(string scalar, string shadow, string property, bool direct)
    {
        string model = $"public sealed class Model {{ public {scalar} Value {{get;set;}} }} namespace System.Globalization {{ public sealed class {shadow} {{ public static {shadow} {property} => new(); }} }}";
        var (output, run) = Generate(model);
        run.Diagnostics.ShouldBeEmpty(); var result = run.Results.ShouldHaveSingleItem(); result.Exception.ShouldBeNull();
        string source = result.GeneratedSources.ShouldHaveSingleItem().SourceText.ToString();
        source.Contains("static (global::CoreXml.Utf8XmlWriter writer, global::Model value) =>", StringComparison.Ordinal).ShouldBe(direct);
        source.ShouldNotContain("global::System.Globalization." + shadow + "." + property,Shouldly.Case.Sensitive);
        output.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error).ShouldBeFalse();
        using var pe = new MemoryStream(); var emitted = output.Emit(pe);
        emitted.Success.ShouldBeTrue(string.Join("\n", emitted.Diagnostics));
    }
    [TestCase("Default")]
    [TestCase("Metadata")]
    public void Generated_Boolean_and_string_only_formatting_has_no_incidental_culture_dependency(string mode)
    {
        var (output, run) = Generate("public sealed class Model { public bool Flag { get; set; } public string Label { get; set; } = \"plain\"; }",
            contextDeclaration: "[XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode." + mode + ")] public partial class Context : XmlSerializerContext");
        run.Diagnostics.ShouldBeEmpty();
        var result = run.Results.ShouldHaveSingleItem();
        result.Exception.ShouldBeNull();
        string source = result.GeneratedSources.ShouldHaveSingleItem().SourceText.ToString();
        source.ShouldNotContain("global::System.Xml.XmlConvert.ToString",Shouldly.Case.Sensitive);
        source.ShouldNotContain("System.Globalization",Shouldly.Case.Sensitive);
        source.ShouldNotContain("IFormatProvider",Shouldly.Case.Sensitive);
        if (string.Equals(mode, "Default", StringComparison.Ordinal))
        {
            SyntaxNode generatedRoot = CSharpSyntaxTree.ParseText(source).GetRoot();
            generatedRoot.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ParenthesizedLambdaExpressionSyntax>()
                .Any(l => l.Modifiers.Any(m => m.IsKind(SyntaxKind.StaticKeyword)) &&
                          l.ParameterList.Parameters.Count == 2 &&
                          string.Equals(l.ParameterList.Parameters[0].Type?.ToString(), "global::CoreXml.Utf8XmlWriter", StringComparison.Ordinal) &&
                          string.Equals(l.ParameterList.Parameters[0].Identifier.ValueText, "writer", StringComparison.Ordinal) &&
                          string.Equals(l.ParameterList.Parameters[1].Type?.ToString(), "global::Model", StringComparison.Ordinal) &&
                          string.Equals(l.ParameterList.Parameters[1].Identifier.ValueText, "value", StringComparison.Ordinal))
                .ShouldBeTrue();
            generatedRoot.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>()
                .Any(inv => string.Equals(inv.Expression.ToString(), "writer.Text", StringComparison.Ordinal) &&
                            inv.ArgumentList.Arguments.Count == 1 &&
                            inv.ArgumentList.Arguments[0].Expression is Microsoft.CodeAnalysis.CSharp.Syntax.ConditionalExpressionSyntax cond &&
                            string.Equals(cond.Condition.ToString(), "member", StringComparison.Ordinal) &&
                            string.Equals(cond.WhenTrue.ToString(), "\"true\"", StringComparison.Ordinal) &&
                            string.Equals(cond.WhenFalse.ToString(), "\"false\"", StringComparison.Ordinal))
                .ShouldBeTrue();
            generatedRoot.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.IfStatementSyntax>()
                .Any(ifs => ifs.Condition is Microsoft.CodeAnalysis.CSharp.Syntax.BinaryExpressionSyntax bin &&
                            bin.IsKind(SyntaxKind.GreaterThanExpression) &&
                            string.Equals(bin.Left.ToString(), "member.Length", StringComparison.Ordinal) &&
                            string.Equals(bin.Right.ToString(), "0", StringComparison.Ordinal) &&
                            ifs.Statement is Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionStatementSyntax stmt &&
                            stmt.Expression is Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax inv &&
                            string.Equals(inv.Expression.ToString(), "writer.Text", StringComparison.Ordinal) &&
                            inv.ArgumentList.Arguments.Count == 1 &&
                            string.Equals(inv.ArgumentList.Arguments[0].Expression.ToString(), "member", StringComparison.Ordinal))
                .ShouldBeTrue();
        }
        else
            source.ShouldNotContain("global::CoreXml.Utf8XmlWriter",Shouldly.Case.Sensitive);
        output.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error).ShouldBeFalse();
        using var pe = new MemoryStream();
        var emitted = output.Emit(pe);
        emitted.Success.ShouldBeTrue(string.Join("\n", emitted.Diagnostics));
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
    [TestCaseSource(nameof(XmlNameAdmissionCases))]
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
            var result = run.Results.ShouldHaveSingleItem();
            result.Exception.ShouldBeNull();
            run.Diagnostics.Any(d => string.Equals(d.Id, "CS8785", StringComparison.Ordinal)).ShouldBeFalse();
            output.GetDiagnostics().Any(d => string.Equals(d.Id, "CS8785", StringComparison.Ordinal)).ShouldBeFalse();
            using var pe = new MemoryStream();
            // Keep the original theory rows/identities; current Core admits Fifth Edition names.
            if (accepted || fifthEditionOnly)
            {
                run.Diagnostics.ShouldBeEmpty();
                result.GeneratedSources.ShouldNotBeEmpty();
                output.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error).ShouldBeFalse();
                output.Emit(pe).Success.ShouldBeTrue();
                pe.Length.ShouldNotBe(0);
            }
            else
            {
                var diagnostic = run.Diagnostics.ShouldHaveSingleItem();
                // Invalid names are unsupported models, not invalid context/property aliases.
                diagnostic.Id.ShouldBe("CXMLG002");
                diagnostic.Severity.ShouldBe(DiagnosticSeverity.Error);
                diagnostic.Descriptor.Category.ShouldBe("CoreXml");
                diagnostic.GetMessage(CultureInfo.InvariantCulture).ShouldContain(string.Equals(mapping, "root", StringComparison.Ordinal) ? "root" : string.Equals(mapping, "field", StringComparison.Ordinal) ? "field 'Value'" : "property 'Value'",Shouldly.Case.Sensitive);
                diagnostic.GetMessage(CultureInfo.InvariantCulture).ShouldNotContain("valid XML 1.0 Fifth Edition NCName",Shouldly.Case.Sensitive);
                if (string.Equals(mapping, "field", StringComparison.Ordinal) && escapedName.Length == 0)
                    diagnostic.GetMessage(CultureInfo.InvariantCulture).ShouldContain("invalid XmlElement payload",Shouldly.Case.Sensitive);
                else
                    diagnostic.GetMessage(CultureInfo.InvariantCulture).ShouldContain("name",Shouldly.Case.Insensitive);
                diagnostic.GetMessage(CultureInfo.InvariantCulture).ShouldNotContain("native",Shouldly.Case.Sensitive);
                result.GeneratedSources.ShouldBeEmpty();
                output.Emit(pe).Success.ShouldBeFalse();
                pe.Length.ShouldBe(0);
            }
        }
    }
    [TestCase("Default")][TestCase("Metadata")]
    public void Implicit_Fifth_Edition_only_CLR_root_keeps_native_admission(string mode)
    {
        var (output, run) = Generate("public sealed class \u037F { public int Value { get; set; } }", registration: "\u037F",
            contextDeclaration: "[XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode." + mode + ")] public partial class Context : XmlSerializerContext");
        var diagnostic = run.Diagnostics.ShouldHaveSingleItem();
        diagnostic.Id.ShouldBe("CXMLG002");
        diagnostic.GetMessage(CultureInfo.InvariantCulture).ShouldContain("root",Shouldly.Case.Sensitive);
        run.Results.ShouldHaveSingleItem().Exception.ShouldBeNull();
        run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldBeEmpty();
        using var pe = new MemoryStream();
        output.Emit(pe).Success.ShouldBeFalse(); pe.Length.ShouldBe(0);
    }
    [TestCase("public bool UseNativeReader { get; set; }")]
    [TestCase("public string UseNativeReader { get; set; }")]
    [TestCase("public static bool UseNativeReader { get; set; }")]
    [TestCase("public bool UseNativeReader { get; }")]
    [TestCase("public bool UseNativeReader { get; init; }")]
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
        genuine.GetMembers("UseNativeReader").ShouldBeEmpty();
        var edition = core.GetTypeByMetadataName("CoreXml.Xml10Edition")!;
        edition.TypeKind.ShouldBe(TypeKind.Enum);
        edition.DeclaredAccessibility.ShouldBe(Accessibility.Public);
        edition.EnumUnderlyingType!.SpecialType.ShouldBe(SpecialType.System_Int32);
        SymbolEqualityComparer.Default.Equals(core, edition.ContainingAssembly).ShouldBeTrue();
        foreach (var (name, value) in new[] { ("Fourth", 4), ("Fifth", 5) })
        {
            var field = edition.GetMembers(name).ShouldHaveSingleItem().ShouldBeAssignableTo<IFieldSymbol>()!;
            field.DeclaredAccessibility.ShouldBe(Accessibility.Public);
            (field.IsStatic && field.IsConst && field.HasConstantValue).ShouldBeTrue();
            field.ConstantValue.ShouldBeOfType<int>().ShouldBe(value);
            SymbolEqualityComparer.Default.Equals(edition, field.Type).ShouldBeTrue();
            SymbolEqualityComparer.Default.Equals(edition, field.ContainingType).ShouldBeTrue();
        }
        foreach (var owner in new[] { genuine, core.GetTypeByMetadataName("CoreXml.Serialization.XmlSourceGenerationOptionsAttribute")! })
        {
            owner.TypeKind.ShouldBe(TypeKind.Class);
            owner.DeclaredAccessibility.ShouldBe(Accessibility.Public);
            SymbolEqualityComparer.Default.Equals(core, owner.ContainingAssembly).ShouldBeTrue();
            var property = owner.GetMembers("XmlEdition").ShouldHaveSingleItem().ShouldBeAssignableTo<IPropertySymbol>()!;
            property.DeclaredAccessibility.ShouldBe(Accessibility.Public);
            (property.IsStatic || property.IsIndexer || property.ReturnsByRef || property.ReturnsByRefReadonly).ShouldBeFalse();
            property.Parameters.ShouldBeEmpty();
            SymbolEqualityComparer.Default.Equals(edition, property.Type).ShouldBeTrue();
            SymbolEqualityComparer.Default.Equals(owner, property.ContainingType).ShouldBeTrue();
            var getter = property.GetMethod!;
            var setter = property.SetMethod!;
            getter.ShouldNotBeNull(); setter.ShouldNotBeNull();
            getter.MethodKind.ShouldBe(MethodKind.PropertyGet);
            setter.MethodKind.ShouldBe(MethodKind.PropertySet);
            getter.DeclaredAccessibility.ShouldBe(Accessibility.Public);
            setter.DeclaredAccessibility.ShouldBe(Accessibility.Public);
            (getter.IsStatic || getter.ReturnsByRef || getter.ReturnsByRefReadonly || setter.IsStatic || setter.IsInitOnly).ShouldBeFalse();
            getter.Parameters.ShouldBeEmpty(); setter.ReturnsVoid.ShouldBeTrue();
            SymbolEqualityComparer.Default.Equals(edition, getter.ReturnType).ShouldBeTrue();
            SymbolEqualityComparer.Default.Equals(owner, getter.ContainingType).ShouldBeTrue();
            SymbolEqualityComparer.Default.Equals(owner, setter.ContainingType).ShouldBeTrue();
            var parameter = setter.Parameters.ShouldHaveSingleItem();
            parameter.RefKind.ShouldBe(RefKind.None);
            SymbolEqualityComparer.Default.Equals(edition, parameter.Type).ShouldBeTrue();
        }
        var shadow = output.Assembly.GetTypeByMetadataName("CoreXml.XmlSerializerOptions")!;
        SymbolEqualityComparer.Default.Equals(genuine, shadow).ShouldBeFalse();
        shadow.Locations.Any(l => l.IsInSource).ShouldBeTrue();
        var diagnostic = run.Diagnostics.ShouldHaveSingleItem();
        diagnostic.Id.ShouldBe("CXMLG002");
        diagnostic.Severity.ShouldBe(DiagnosticSeverity.Error);
        diagnostic.Descriptor.Category.ShouldBe("CoreXml");
        diagnostic.GetMessage(CultureInfo.InvariantCulture).ShouldBe("Type 'Model' is unsupported: root name '\u037F' is a valid XML 1.0 Fifth Edition NCName but is not supported by the native XML backend");
        run.Results.ShouldHaveSingleItem().Exception.ShouldBeNull();
        run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldBeEmpty();
        using var pe = new MemoryStream();
        var emitted = output.Emit(pe);
        emitted.Success.ShouldBeFalse(); pe.Length.ShouldBe(0);
        emitted.Diagnostics.Any(d => string.Equals(d.Id, "CS8785", StringComparison.Ordinal)).ShouldBeFalse();
        emitted.Diagnostics.Any(d => string.Equals(d.Id, "CS0534", StringComparison.Ordinal)).ShouldBeTrue();
    }
    [TestCase("[XmlAttribute(\"v\")]")]
    [TestCase("[XmlText]")]
    public void Source_owned_Version_lookalikes_do_not_gain_scalar_mapping(string mapping)
    {
        var (_, run) = Generate("namespace System { public sealed class Version {} } " +
            "public class Model { " + mapping + " public global::System.Version Value { get; set; } = new(); }");
        run.Diagnostics.ShouldHaveSingleItem().Id.ShouldBe("CXMLG002");
        run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldBeEmpty();
    }
    [TestCase("Memory","[XmlAttribute(\"b\")]")]
    [TestCase("Memory","[XmlText]")]
    [TestCase("ReadOnlyMemory","[XmlAttribute(\"b\")]")]
    [TestCase("ReadOnlyMemory","[XmlText]")]
    public void Source_owned_byte_memory_lookalikes_do_not_gain_scalar_mapping(string name, string mapping)
    {
        var (_, run) = Generate("namespace System { public struct " + name + "<T> {} } " +
            "public class Model { " + mapping + " public global::System." + name + "<byte> Value { get; set; } }");
        run.Diagnostics.ShouldHaveSingleItem().Id.ShouldBe("CXMLG002");
        run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldBeEmpty();
    }
    [TestCase("[XmlAttribute(\"h\")]")]
    [TestCase("[XmlText]")]
    public void Source_owned_Half_lookalikes_do_not_gain_scalar_mapping(string mapping)
    {
        var (_, run) = Generate("namespace System { public sealed class Half {} } " +
            "public class Model { " + mapping + " public global::System.Half Value { get; set; } = new(); }");
        run.Diagnostics.ShouldHaveSingleItem().Id.ShouldBe("CXMLG002");
        run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldBeEmpty();
    }
    [TestCase("Memory")]
    [TestCase("ReadOnlyMemory")]
    [TestCase("DateOnly")]
    public void Genuine_scalar_types_with_rebound_global_names_reject_before_emission(string name)
    {
        string corePath = typeof(Memory<byte>).Assembly.Location;
        var references = References.DistinctBy(r => r.Display, StringComparer.Ordinal).Select(r => string.Equals(r.Display, corePath
, StringComparison.Ordinal) ? MetadataReference.CreateFromFile(corePath, MetadataReferenceProperties.Assembly.WithAliases(["global", "bcl"])) : r).ToArray();
        references.Where(r => r.Properties.Aliases.Contains("bcl", StringComparer.Ordinal)).ShouldHaveSingleItem();
        string generic = string.Equals(name, "DateOnly", StringComparison.Ordinal) ? "" : "<T>";
        string argument = string.Equals(name, "DateOnly", StringComparison.Ordinal) ? "" : "<byte>";
        string source = "extern alias bcl; using CoreXml.Serialization; " +
            "namespace System { public class " + name + generic + " {} } " +
            "public class Model { [XmlAttribute(\"b\")] public bcl::System." + name + argument + " Value { get; } } " +
            "[XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext {}";
        var input = CSharpCompilation.Create("ScalarEmissionProbe", [CSharpSyntaxTree.ParseText(source)], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        // Only the expected not-yet-generated context override may be missing.
        NUnit.Framework.Assert.That(input.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), Is.EqualTo(new[] { "CS0534" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        var property = input.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>().ShouldHaveSingleItem();
        property.Type.ContainingAssembly.Name.ShouldBe(typeof(Memory<byte>).Assembly.GetName().Name);
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
        driver = driver.RunGeneratorsAndUpdateCompilation(input, out _, out _);
        var run = driver.GetRunResult();
        run.Diagnostics.ShouldHaveSingleItem().Id.ShouldBe("CXMLG002");
        run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldBeEmpty();
    }

    [Test]
    public void Ordinary_nongeneric_Memory_named_classes_keep_object_contract_fallback()
    {
        var (output, run) = Generate("namespace System { public class Memory { public int Value { get; set; } } } " +
            "public class Model { public global::System.Memory Value { get; set; } = new(); }");
        run.Diagnostics.ShouldBeEmpty();
        using var pe = new MemoryStream();
        var emitted = output.Emit(pe);
        emitted.Success.ShouldBeTrue(string.Join("\n", emitted.Diagnostics));
    }

    [Test]
    public void Byte_memory_struct_root_generation_emits_cleanly()
    {
        var (output, run) = Generate("", "global::System.Memory<byte>");
        run.Diagnostics.ShouldBeEmpty();
        using var pe = new MemoryStream();
        var emitted = output.Emit(pe);
        emitted.Success.ShouldBeTrue(string.Join("\n", emitted.Diagnostics));
    }
}
