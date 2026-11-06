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
        Assert.Contains(run.Diagnostics, d => d.Id == "STXG001");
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
    private static string EmitHintConsumer(Compilation output, string? expectedWarning = null)
    {
        var diagnostics = output.GetDiagnostics();
        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error || (d.Severity == DiagnosticSeverity.Warning && d.Id != expectedWarning));
        if (expectedWarning is not null) Assert.Single(diagnostics.Where(d => d.Severity == DiagnosticSeverity.Warning && d.Id == expectedWarning));
        using var pe = new MemoryStream(); var emitted = output.Emit(pe);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics)); pe.Position = 0;
        var context = new AssemblyLoadContext("SourceHintProbe", isCollectible: true);
        context.Resolving += (_, name) => name.Name == typeof(XmlSerializerContext).Assembly.GetName().Name ? typeof(XmlSerializerContext).Assembly : null;
        try { return (string)context.LoadFromStream(pe).GetType("Consumer")!.GetMethod("Run")!.Invoke(null, null)!; }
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
        Assert.Equal(new[] { "AllowDtd", "GenerationMode", "IgnoreNullValues", "MaxCharactersFromEntities", "MaxCharactersInDocument", "MaxDepth", "PropertyNameCaseInsensitive", "UnmappedMemberHandling", "WriteIndented" },
            typeof(XmlSourceGenerationOptionsAttribute).GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly).Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal));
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
        Assert.Contains(wrong.Diagnostics, d => d.Id == "STXG001"); Assert.Null(Assert.Single(wrong.Results).Exception);
        var (_, conflicting) = GenerateSources(ModeModels, ModeSettings("1"), ModeRegistration("0"), ModeRegistration("1", false).Replace("Entry", "Other", StringComparison.Ordinal));
        Assert.Contains(conflicting.Diagnostics, d => d.Id == "STXG003"); Assert.Empty(Assert.Single(conflicting.Results).GeneratedSources);
        string child = "using System.Text.Xml.Serialization; [XmlSerializable(typeof(Leaf),GenerationMode=XmlSourceGenerationMode.Default,TypeInfoPropertyName=\"ChildInfo\")] public partial class Context {}";
        foreach (bool reverse in new[] { false, true })
        {
            string[] roots = [ModeRegistration("1"), child];
            string consumer = ModeConsumer.Replace("var info=a.Entry;", "var info=a.Entry; if(!object.ReferenceEquals(a.ChildInfo,a.GetTypeInfo(typeof(Leaf)))) throw new Exception(\"child metadata\");", StringComparison.Ordinal);
            var (output, run) = GenerateSources(ModeModels, ModeSettings("1"), roots[reverse ? 1 : 0], roots[reverse ? 0 : 1], consumer);
            Assert.Empty(run.Diagnostics); Assert.Single(output.GetTypeByMetadataName("Context")!.GetMembers("ChildInfo"));
            Assert.DoesNotContain(output.GetTypeByMetadataName("Context")!.GetMembers(), m => m.Name == "Leaf");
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
        Assert.Contains(output.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error && d.Id == error);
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
            public override int Read(System.Xml.XmlReader r,XmlSerializerOptions o)=>r.ReadElementContentAsInt()-100;
            public override void Write(System.Xml.XmlWriter w,int v,XmlSerializerOptions o)=>w.WriteValue(v+100);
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
                try {using var reader=a.Options.CreateReader(new StringReader("<!DOCTYPE wire [<!ENTITY e 'bad'>]><wire/>"));while(reader.Read()){}throw new Exception("DTD default");}catch(System.Xml.XmlException){}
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
            Assert.Contains(run.Diagnostics, d => d.Id == "STXG002" && d.Severity == DiagnosticSeverity.Error && d.GetMessage().Contains("property 'Value' has conflicting XmlIgnore and XmlRequired attributes", StringComparison.Ordinal));
            Assert.DoesNotContain(run.Diagnostics, d => d.Id != "STXG002");
            Assert.Contains("partial class GoodContext", Assert.Single(Assert.Single(run.Results).GeneratedSources).SourceText.ToString());
            Assert.Contains(output.GetDiagnostics(), d => d.Id == "CS0534"); // rejected BadContext has no generated abstract-method implementation.
            // Assert the negative project first. Only remove its rejected declaration to execute the independently emitted sibling.
            var sibling = output.RemoveSyntaxTrees(output.SyntaxTrees.Single(t => t.ToString() == badContext));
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
        Assert.Equal("STXG002", diagnostic.Id); Assert.Contains("required member 'Value'", diagnostic.GetMessage());
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity); Assert.Equal("System.Text.Xml", diagnostic.Descriptor.Category);
        Assert.Equal("Type 'Model' is unsupported: required member 'Value' prevents generated construction", diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture));
        Assert.True(diagnostic.Location.IsInSource); Assert.Equal("Model", diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan));
        Assert.Null(Assert.Single(run.Results).Exception);
        Assert.DoesNotContain("conflicting XmlIgnore", diagnostic.GetMessage()); Assert.Empty(Assert.Single(run.Results).GeneratedSources);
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
                    try {if(context is null) XmlSerializer.Deserialize<Model>("<wire xmlns='urn:root'/>",options);else XmlSerializer.Deserialize<Model>("<wire xmlns='urn:root'/>",context);throw new Exception("required missing accepted");}catch(System.Xml.XmlException){}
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
                public override int Read(System.Xml.XmlReader reader,XmlSerializerOptions options)=>reader.ReadElementContentAsInt()-offset;
                public override void Write(System.Xml.XmlWriter writer,int value,XmlSerializerOptions options)=>writer.WriteValue(value+offset);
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
            Assert.Contains("CreateGeneratedOptions", diagnostic.GetMessage()); Assert.Single(Assert.Single(run.Results).GeneratedSources);
            Assert.Contains(output.GetDiagnostics(), d => d.Id == "CS0534" && d.Severity == DiagnosticSeverity.Error);
            var sibling = output.RemoveSyntaxTrees(output.SyntaxTrees.Single(t => t.ToString() == bad));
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
                Assert.Contains(output.GetDiagnostics(), d => d.Id == "CS0114" && d.Severity == DiagnosticSeverity.Warning);
                var strict = ((CSharpCompilation)output).WithOptions(((CSharpCompilationOptions)output.Options).WithGeneralDiagnosticOption(ReportDiagnostic.Error));
                using var bytes = new MemoryStream(); var emit = strict.Emit(bytes); Assert.False(emit.Success);
                Assert.Contains(emit.Diagnostics, d => d.Id == "CS0114" && d.IsWarningAsError);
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
            Assert.Single(Assert.Single(run.Results).GeneratedSources); Assert.Contains(output.GetDiagnostics(), d => d.Id == "CS0534");
            var rejected = output.SyntaxTrees.Where(t => t.ToString() == bad || t.ToString() == plain).ToArray();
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
            Assert.Equal(3, run.Diagnostics.Count(d => d.Id == "STXG004")); Assert.Equal(4, run.Diagnostics.Count(d => d.Id == "STXG005"));
            Assert.Single(Assert.Single(run.Results).GeneratedSources);
            Assert.Equal("wire", EmitHintConsumer(output.RemoveSyntaxTrees(output.SyntaxTrees.Where(t => t.ToString() == bad || t.ToString() == later).ToArray())));
        }
    }

    [Theory]
    [InlineData("null")] [InlineData("new int[]{1}")] [InlineData("typeof(string)")] [InlineData("Missing")]
    public void Malformed_runtime_values_and_unknown_properties_never_crash_or_successfully_emit(string expression)
    {
        foreach (string name in new[] { "WriteIndented", "IgnoreNullValues", "AllowDtd", "MaxDepth", "MaxCharactersInDocument", "MaxCharactersFromEntities", "UnmappedMemberHandling", "PropertyNameCaseInsensitive" }) {
            var (output, run) = GenerateSources(SettingsModel, SettingsContext(name + "=" + expression));
            Assert.Null(Assert.Single(run.Results).Exception); Assert.Contains(output.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error && d.Id != "CS0534");
            using var bytes = new MemoryStream(); Assert.False(output.Emit(bytes).Success);
        }
        var (unknown, result) = GenerateSources(SettingsModel, SettingsContext("WriteIndented=true,DefinitelyUnknown=true"));
        Assert.Null(Assert.Single(result.Results).Exception); Assert.Contains(unknown.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error && d.Id != "CS0534");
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
            var diagnostic = Assert.Single(run.Diagnostics); Assert.Equal("STXG003", diagnostic.Id); Assert.Contains("CreateGeneratedOptions", diagnostic.GetMessage());
            Assert.Contains(output.GetDiagnostics(), d => d.Id == "CS0534"); Assert.Single(Assert.Single(run.Results).GeneratedSources);
            Assert.Equal("wire", EmitHintConsumer(output.RemoveSyntaxTrees(output.SyntaxTrees.Where(t => t.ToString() == declaration || t.ToString() == implementation).ToArray())));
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
        Assert.Contains(output.GetDiagnostics(), d => d.Id == "CS0534");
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
                public override int Read(System.Xml.XmlReader reader, XmlSerializerOptions options) => reader.ReadElementContentAsInt()-amount;
                public override void Write(System.Xml.XmlWriter writer,int value,XmlSerializerOptions options) => writer.WriteValue(value+amount);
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
        if (expression == "S.Serialize(model, options, wrong)") {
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
        Assert.Equal(typed, method.Parameters[^1].Name == "typeInfo");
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
        if (expression == "S.Deserialize<Model>(null, options, info)") {
            Assert.Contains(output.GetDiagnostics(), d => d.Id == "CS0121");
            using var failed = new MemoryStream(); Assert.False(output.Emit(failed).Success); return;
        }
        Assert.DoesNotContain(output.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains(output.GetDiagnostics(), d => d.Id == "CS8625");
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
                public override int Read(System.Xml.XmlReader reader,XmlSerializerOptions options)=>reader.ReadElementContentAsInt()-amount;
                public override void Write(System.Xml.XmlWriter writer,int value,XmlSerializerOptions options)=>writer.WriteValue(value+amount);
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
        Assert.Contains(output.GetDiagnostics(), d => d.Id == "CS0121");
        using var pe = new MemoryStream(); Assert.False(output.Emit(pe).Success);
    }

    [Theory]
    [InlineData("S.Deserialize<Model>((string?)null, options, info)")]
    [InlineData("S.Deserialize<Model>((System.IO.Stream?)null, options, info)")]
    public void Typed_IO_typed_null_migration_still_reports_nonnull_source_warning(string expression)
    {
        var (output, run) = GenerateSources("#nullable enable\n" + TypedStringProbe(expression).Replace("#nullable disable", ""));
        Assert.Empty(run.Diagnostics); Assert.DoesNotContain(output.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains(output.GetDiagnostics(), d => d.Id == "CS8625");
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
            public class Offset:XmlConverter<int>{readonly int amount;public Offset(int a){amount=a;}public override int Read(System.Xml.XmlReader r,XmlSerializerOptions o)=>r.ReadElementContentAsInt()-amount;public override void Write(System.Xml.XmlWriter w,int v,XmlSerializerOptions o)=>w.WriteValue(v+amount);}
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
            public class Offset:XmlConverter<int>{readonly int n;public Offset(int value){n=value;}public override int Read(System.Xml.XmlReader r,XmlSerializerOptions o)=>r.ReadElementContentAsInt()-n;public override void Write(System.Xml.XmlWriter w,int v,XmlSerializerOptions o)=>w.WriteValue(v+n);}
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
        if (method.Name == "SerializeToUtf8Bytes") Assert.Equal(SpecialType.System_Byte, Assert.IsAssignableFrom<IArrayTypeSymbol>(method.ReturnType).ElementType.SpecialType);
        else if (method.Name == "Serialize") Assert.True(method.ReturnsVoid);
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
        Assert.Contains(output.GetDiagnostics(), d => d.Id == "CS0121");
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
        var tree = output.SyntaxTrees.Single(t => t.GetText().ToString() == source);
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
        Assert.Contains(output.GetDiagnostics(), d => d.Id == diagnostic);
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
                .Where(p => p.Node.Type.ToString() == "global::System.Text.Xml.Serialization.Metadata.XmlPropertyInfo").ToArray();
            Assert.Equal(24, constructions.Length);
            foreach (var (tree, node) in constructions) { var constructor = Assert.IsAssignableFrom<IMethodSymbol>(output.GetSemanticModel(tree).GetSymbolInfo(node).Symbol); Assert.Equal(8, constructor.Parameters.Length); Assert.Equal(SpecialType.System_Int32, constructor.Parameters[7].Type.SpecialType); Assert.All(constructor.Parameters, p => Assert.False(p.IsOptional)); }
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
            .Where(p => p.Node.Type.ToString() == "global::System.Text.Xml.Serialization.Metadata.XmlPropertyInfo").ToArray(); Assert.Equal(8, constructions.Length);
        foreach (var (tree, node) in constructions) { var symbol = Assert.IsAssignableFrom<IMethodSymbol>(output.GetSemanticModel(tree).GetSymbolInfo(node).Symbol); Assert.Equal(8, symbol.Parameters.Length); }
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
                        bool rejected=false;Plain? copy=null;try{copy=(Plain?)S.Deserialize(Input,type,options);}catch(XmlException){rejected=true;}
                        if(rejected!=((expected??options.UnmappedMemberHandling)==XmlUnmappedMemberHandling.Disallow))throw new Exception("actual options/declaration");if(!rejected)Bound(copy!);
                    }
                    var loose=(XmlTypeInfo<Loose>)source.GetTypeInfo(typeof(Loose))!;int factories=0;Loose? created=null;
                    foreach(var policy in new XmlUnmappedMemberHandling?[]{null,XmlUnmappedMemberHandling.Skip,XmlUnmappedMemberHandling.Disallow}){
                        var replacement=new XmlTypeInfo<Loose>("m",()=>{factories++;return created=(Loose)loose.CreateObject!();},loose.Properties,"",loose.OnSerializing,loose.OnSerialized,loose.OnDeserializing,loose.OnDeserialized,policy);
                        if(!ReferenceEquals(replacement.OnDeserialized,loose.OnDeserialized))throw new Exception("action identity");
                        for(int form=0;form<2;form++){int before=factories;bool rejected=false;Loose? copy=null;try{copy=form==0?S.Deserialize(Input,options,replacement):(Loose?)S.Deserialize(Input,options,(XmlTypeInfo)replacement);}catch(XmlException){rejected=true;}
                            if(factories!=before+1||rejected!=((policy??options.UnmappedMemberHandling)==XmlUnmappedMemberHandling.Disallow))throw new Exception("replacement/factory");if(!rejected){if(!ReferenceEquals(copy,created))throw new Exception("factory receiver");Bound(copy!);}}
                    }
                    var value=new Loose{A=11,V=17};value.Trace.Clear();string wire=S.Serialize(value,options);if(!value.Trace.SequenceEqual(new[]{"before-write","get-a","get-v","after-write"}))throw new Exception("write event order");if(!wire.Contains("a=\"11\"")||!wire.Contains("<V>17</V>")||value.BeforeWrite!=1||value.AfterWrite!=1||value.BeforeRead!=0||value.AfterRead!=0||!ReferenceEquals(value.Receiver,value))throw new Exception("normal write callbacks");
                    var graph=S.Deserialize<Graph>("<g><Noise/><Loose a='11' extra='x'><V>17</V></Loose></g>",options)!;Bound(graph.Loose!);
                    bool strictRejected=false;try{S.Deserialize<Graph>("<g><Strict><Noise/></Strict></g>",options);}catch(XmlException){strictRejected=true;}if(!strictRejected)throw new Exception("child policy");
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
            var type = Assert.Single(symbol.ContainingType.TypeArguments).Name; int count = type is "Plain" or "DerivedStrict" ? 4 : type == "DerivedLoose" ? 8 : 9;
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
            var (output, run) = GenerateSources(reverse ? [good, bad] : [bad, good]); var diagnostic = Assert.Single(run.Diagnostics); Assert.Equal("STXG002", diagnostic.Id); Assert.Contains("XmlUnmappedMemberHandling requires Skip (0) or Disallow (1)", diagnostic.GetMessage());
            Assert.Single(run.Results.SelectMany(r => r.GeneratedSources));
            Assert.Equal(value < 0 ? new[] { "CS0075", "CS0534" } : new[] { "CS0534" }, output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id).OrderBy(id => id, StringComparer.Ordinal));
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
        var node = Assert.Single(output.SyntaxTrees.SelectMany(t => t.GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ObjectCreationExpressionSyntax>()), n => n.Type.ToString() == "global::System.Text.Xml.Serialization.Metadata.XmlTypeInfo<global::Model>");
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
            (name=="XmlRoot"?"Class":"Property")+")] public sealed class "+name+"Attribute:Attribute { public "+name+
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
                (name=="XmlRoot"?applied:"")+"public class "+carrier+"{"+(name=="XmlRoot"?"":applied)+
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
        Assert.Contains(output.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error && d.Id == diagnostic);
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
                        bool rejected=false;T? global=null;try{global=S.Deserialize<T>(xml,options);}catch(XmlException){rejected=true;}
                        if(rejected!=(options.UnmappedMemberHandling==XmlUnmappedMemberHandling.Disallow))throw new Exception("actual owner fallback");
                        if(!rejected&&(global?.A!=11||global.V!=17))throw new Exception("global binding");
                        foreach(var policy in new[]{XmlUnmappedMemberHandling.Skip,XmlUnmappedMemberHandling.Disallow}){
                            var replacement=Replace(source,policy);
                            if(!ReferenceEquals(replacement.OnDeserialized,source.OnDeserialized))throw new Exception("callback identity");
                            for(int form=0;form<2;form++){
                                rejected=false;T? copy=null;try{copy=form==0?S.Deserialize(xml,options,replacement):(T?)S.Deserialize(xml,options,(XmlTypeInfo)replacement);}catch(XmlException){rejected=true;}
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
                        for(int n=0;n<2;n++){bool rejected=false;try{S.Deserialize<Model>("<m><Noise/><V>17</V></m>",modified);}catch(XmlException){rejected=true;}if(!rejected)throw new Exception("modifier policy");}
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
            .Where(p => p.Node.Type.ToString() == "global::System.Text.Xml.Serialization.Metadata.XmlTypeInfo<global::Model>").ToArray(); Assert.Equal(2, created.Length);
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
        Assert.Contains(run.Diagnostics, d => d.Id == "STXG002"); Assert.Empty(run.Results.SelectMany(r => r.GeneratedSources));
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
