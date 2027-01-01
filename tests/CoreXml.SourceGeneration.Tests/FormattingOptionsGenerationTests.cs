using System.Buffers.Binary;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using CoreXml.SourceGeneration;
using CoreXml.TestSupport;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

public sealed class FormattingOptionsGenerationTests
{
    private static readonly JsonSerializerOptions s_indentedJson = new() { WriteIndented = true };
    private readonly char character;
    private readonly int size;
    private readonly string N;
    public FormattingOptionsGenerationTests() : this(' ', 2, Environment.NewLine) { }
    private FormattingOptionsGenerationTests(char character, int size, string newline)
    { this.character = character; this.size = size; N = newline; }
    private string Pad(int depth) => new(character, checked(size * depth));
    private static readonly string Core = typeof(XmlSerializerOptions).Assembly.Location;
    private static readonly System.Collections.Immutable.ImmutableArray<MetadataReference> Refs = RoslynTestReferences.Full;
    private const string Globals = "global using System;global using System.Collections.Generic;global using CoreXml;global using CoreXml.Serialization;";
    // Registered roots are ordinary public nonnested nongeneric classes, never standalone dictionaries/scalars.
    private const string Models = """
        [XmlRoot("r")]
        public class LayoutModel
        {
            [XmlAttribute("space", Namespace="http://www.w3.org/XML/1998/namespace")] public string? Space { get; set; }
            public int A { get; set; } = 1;
            public Dictionary<string,int> Map { get; set; } = new() { ["k"] = 7 };
            public LayoutPayload C { get; set; } = new();
        }
        public class LayoutPayload { public int Value { get; set; } = 2; }
        """;
    private static string Registration(string mode, string controls = "") => "[XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode." + mode + ",WriteIndented=true" + controls + ")][XmlSerializable(typeof(LayoutModel))]public partial class LayoutContext:XmlSerializerContext{}";
    private string Controls => ",IndentCharacter=" + Microsoft.CodeAnalysis.CSharp.SymbolDisplay.FormatLiteral(character, true) + ",IndentSize=" + size.ToString(System.Globalization.CultureInfo.InvariantCulture) + ",NewLine=" + Microsoft.CodeAnalysis.CSharp.SymbolDisplay.FormatLiteral(N, true);

    [Test]
    public void Genuine_source_and_separately_compiled_eligible_PE_roots_execute_both_modes_and_actual_owners()
    {
        foreach (var test in new[] { new FormattingOptionsGenerationTests('\t', 127, "\r\n"), new FormattingOptionsGenerationTests(' ', 0, "\n") })
            test.Source_and_imported_PE_both_modes_execute_all_eighteen_routes_defaults_supplied_options_and_opaque_preserve();
    }

    private void Source_and_imported_PE_both_modes_execute_all_eighteen_routes_defaults_supplied_options_and_opaque_preserve()
    {
        EmittedImage models = Emit(Input([Models])); // In-memory by default; closed whole-source/PE/PDB archive when STX_XML_ARCHIVE_TEST_IMAGES=1.
        foreach (bool imported in new[] { false, true }) foreach (string mode in new[] { "Default", "Metadata" })
        {
            var input = Input(imported ? [Registration(mode, Controls)] : [Models, Registration(mode, Controls)], imported ? Refs.Append(models.ToReference()) : Refs);
            var (output, run) = Generate(input); run.Diagnostics.ShouldBeEmpty();
            string generated = run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString();
            generated.ShouldContain("IndentCharacter = " + Microsoft.CodeAnalysis.CSharp.SymbolDisplay.FormatLiteral(character, true),Shouldly.Case.Sensitive);
            generated.ShouldContain("IndentSize = " + size.ToString(System.Globalization.CultureInfo.InvariantCulture),Shouldly.Case.Sensitive);
            generated.ShouldContain("NewLine = " + Microsoft.CodeAnalysis.CSharp.SymbolDisplay.FormatLiteral(N, true),Shouldly.Case.Sensitive);
            generated.ShouldContain("WriteIndented = true",Shouldly.Case.Sensitive); generated.ShouldContain("XmlTypeInfo<global::LayoutModel>",Shouldly.Case.Sensitive);
            EmittedImage image = Emit(output); var load = new AssemblyLoadContext("safe-layout-" + mode, true);
            try
            {
                Assembly? modelAssembly = imported ? Load(load, models) : null;
                var assembly = Load(load, image); modelAssembly ??= assembly;
                var contextType = assembly.GetType("LayoutContext", true)!;
                var model = modelAssembly.GetType("LayoutModel", true)!; var payload = modelAssembly.GetType("LayoutPayload", true)!;
                var value = Activator.CreateInstance(model)!;
                var defaults = (XmlSerializerContext)contextType.GetProperty("Default")!.GetValue(null)!;
                var definition = defaults.GetTypeInfo(model)!;
                var lazyField = typeof(XmlSerializerContext).GetField("_options", BindingFlags.Instance | BindingFlags.NonPublic)!;
                lazyField.GetValue(defaults).ShouldBeNull();
                var factory = contextType.GetMethod("CreateGeneratedOptions", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var raw1 = factory.Invoke(defaults, null).ShouldBeOfType<XmlSerializerOptions>();
                var raw2 = factory.Invoke(defaults, null).ShouldBeOfType<XmlSerializerOptions>();
                raw2.ShouldNotBeSameAs(raw1); raw1.IsReadOnly.ShouldBeFalse(); raw2.IsReadOnly.ShouldBeFalse();
                raw1.TypeInfoResolver.ShouldBeNull(); raw2.TypeInfoResolver.ShouldBeNull();
                raw1.IndentCharacter.ShouldBe(character); raw1.IndentSize.ShouldBe(size); raw1.NewLine.ShouldBe(N);
                lazyField.GetValue(defaults).ShouldBeNull();
                defaults.Options.WriteIndented.ShouldBeTrue(); defaults.Options.IsReadOnly.ShouldBeTrue(); defaults.Options.TypeInfoResolver.ShouldBeSameAs(defaults);
                Routes(model, value, defaults.Options, definition, defaults, Wire(true, false, false));
                foreach (object?[] args in new object?[][] { [], [null] })
                {
                    var lazyDefaults = (XmlSerializerContext)Activator.CreateInstance(contextType, args)!;
                    lazyDefaults.GetTypeInfo(model).ShouldBeSameAs(definition); lazyField.GetValue(lazyDefaults).ShouldBeNull();
                    lazyDefaults.Options.WriteIndented.ShouldBeTrue(); lazyDefaults.Options.IndentCharacter.ShouldBe(character);
                    lazyDefaults.Options.IndentSize.ShouldBe(size); lazyDefaults.Options.NewLine.ShouldBe(N);
                    lazyDefaults.Options.ShouldNotBeSameAs(defaults.Options);
                }
                foreach (bool indented in new[] { false, true }) foreach (bool opaque in new[] { false, true }) foreach (bool preserve in new[] { false, true })
                {
                    model.GetProperty("Space")!.SetValue(value, preserve ? "preserve" : null);
                    var options = new XmlSerializerOptions { IndentCharacter = character, IndentSize = size, NewLine = N, WriteIndented = indented };
                    var converter = new PayloadConverter(payload); if (opaque) options.Converters.Add(converter);
                    var supplied = (XmlSerializerContext)Activator.CreateInstance(contextType, [options])!;
                    supplied.Options.ShouldBeSameAs(options); options.IsReadOnly.ShouldBeTrue(); options.WriteIndented.ShouldBe(indented);
                    supplied.GetTypeInfo(model).ShouldBeSameAs(definition); options.TypeInfoResolver.ShouldBeSameAs(supplied);
                    string expected = Wire(indented, opaque, preserve);
                    string actual = Routes(model, value, options, definition, supplied, expected);
                    if (opaque) { converter.Writes.ShouldBe(18); converter.Options.ShouldAllMatch(o => o.ShouldBeSameAs(options)); }
                    else converter.Writes.ShouldBe(0);
                    var tree = XElement.Parse(actual, LoadOptions.PreserveWhitespace);
                    NUnit.Framework.Assert.That(tree.Elements().Select(e => e.Name.LocalName), Is.EqualTo(new[] { "A", "Map", "C" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
                    tree.Element("Map")!.Element("Entry")!.Element("Value")!.Value.ShouldBe("7");
                    tree.Element("Map")!.Element("Entry")!.Attribute("key")!.Value.ShouldBe("k");
                    if (opaque)
                    {
                        var nodes = tree.Element("C")!.Nodes().ToArray(); nodes.Length.ShouldBe(2);
                        nodes[0].ShouldBeOfType<XElement>().Name.LocalName.ShouldBe("e"); nodes[1].ShouldBeOfType<XText>().Value.ShouldBe("tail");
                    }
                    if (preserve) tree.Nodes().ShouldAllMatch(n => n.ShouldBeOfType<XElement>());
                    defaults.Options.WriteIndented.ShouldBeTrue(); defaults.Options.Converters.ShouldBeEmpty();
                }
                model.GetProperty("Space")!.SetValue(value, null);
                // Definition has no options owner: opposite operation options win, even using default context metadata/resolver.
                foreach (bool indented in new[] { false, true })
                {
                    var operation = new XmlSerializerOptions { IndentCharacter = character, IndentSize = size, NewLine = N, WriteIndented = indented, TypeInfoResolver = defaults };
                    S.Serialize(value, operation, definition).ShouldBe(Wire(indented, false, false));
                    S.SerializeToUtf8Bytes(value, operation, definition).ShouldBe(Encoding.UTF8.GetBytes(Wire(indented, false, false)));
                    operation.TypeInfoResolver.ShouldBeSameAs(defaults); defaults.Options.WriteIndented.ShouldBeTrue();
                    operation.GetTypeInfo(model).ShouldBeSameAs(definition);
                    var copy = new XmlSerializerOptions(operation); copy.IsReadOnly.ShouldBeFalse(); copy.TypeInfoResolver.ShouldBeSameAs(defaults);
                    var rejection = ShouldlyTestExtensions.ShouldThrowExact<TargetInvocationException>(() => Activator.CreateInstance(contextType, [copy]));
                    rejection.InnerException.ShouldBeOfType<InvalidOperationException>(); copy.IsReadOnly.ShouldBeFalse();
                }
            }
            finally { load.Unload(); }
        }
    }

    [Test]
    public void Whole_generated_text_is_stable_with_unused_models_and_failed_emits_are_retained_before_any_correction()
    {
        foreach (string mode in new[] { "Default", "Metadata" })
        {
            var (a, ar) = Generate(Input([Models, Registration(mode)]));
            var (b, br) = Generate(Input([Models, Registration(mode), "public class UnusedLayout { public int Other { get; set; } }"]));
            ar.Diagnostics.ShouldBeEmpty(); br.Diagnostics.ShouldBeEmpty();
            Encoding.UTF8.GetBytes(br.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString()).ShouldBe(Encoding.UTF8.GetBytes(ar.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString()));
            Emit(a); Emit(b);
            // Deliberately invalid compilation is archived whole, including its failed PE/PDB, with no salvage overwrite.
            var (failed, run) = Generate(Input([Models, Registration(mode), "public class BrokenLayout { public MissingLayoutType Value { get; set; } }"]));
            run.Diagnostics.ShouldBeEmpty(); Emit(failed, success: false);
        }
    }

    private string Wire(bool indented, bool opaque, bool preserve)
    {
        string c = opaque ? "<C><e />tail</C>" : indented && !preserve ? "<C>" + N + Pad(2) + "<Value>2</Value>" + N + Pad(1) + "</C>" : "<C><Value>2</Value></C>";
        if (preserve || !indented) return "<r" + (preserve ? " xml:space=\"preserve\"" : "") + "><A>1</A><Map><Entry key=\"k\"><Value>7</Value></Entry></Map>" + c + "</r>";
        return "<r>" + N + Pad(1) + "<A>1</A>" + N + Pad(1) + "<Map>" + N + Pad(2) + "<Entry key=\"k\">" + N + Pad(3) + "<Value>7</Value>" + N + Pad(2) + "</Entry>" + N + Pad(1) + "</Map>" + N + Pad(1) + c + N + "</r>";
    }
    private static string Routes(Type model, object value, XmlSerializerOptions options, XmlTypeInfo definition, XmlSerializerContext context, string expected)
    {
        // The generic parameter is the actual source/PE model type, not object or a stand-in wrapper.
        return (string)typeof(SafeIndentedWritingTests).GetMethod(nameof(SafeIndentedWritingTests.AssertRoutes))!.MakeGenericMethod(model)
            .Invoke(null, [value, options, definition, context, expected])!;
    }
    private static CSharpCompilation Input(IEnumerable<string> sources, IEnumerable<MetadataReference>? references = null, string globals = Globals) => CSharpCompilation.Create("FormattingOptions" + Guid.NewGuid().ToString("N"),
        sources.Prepend(globals).Select((s, i) => CSharpSyntaxTree.ParseText(s, path: "input" + i + ".cs", encoding: Encoding.UTF8)), references ?? Refs,
        new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release, nullableContextOptions: NullableContextOptions.Enable));
    [Test]
    public void Explicit_default_zero_and_nondefault_controls_emit_escaped_invariant_fixed_append_order()
    {
        (string Input, string Expected)[] cases = [
            ("IndentCharacter=' '", "IndentCharacter = ' '"),
            ("IndentCharacter='\\t'", "IndentCharacter = '\\t'"),
            ("IndentSize=0", "IndentSize = 0"), ("IndentSize=1", "IndentSize = 1"),
            ("IndentSize=2", "IndentSize = 2"), ("IndentSize=127", "IndentSize = 127"),
            ("NewLine=\"\\n\"", "NewLine = \"\\n\""), ("NewLine=\"\\r\\n\"", "NewLine = \"\\r\\n\""),
            ("NewLine=\"\\r\\n\",IndentSize=0,IndentCharacter='\\t'", "IndentCharacter = '\\t', IndentSize = 0, NewLine = \"\\r\\n\"")];
        EmittedImage models = Emit(Input([Models]));
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            foreach (bool imported in new[] { false, true }) foreach (string mode in new[] { "Default", "Metadata" }) foreach (var item in cases)
            {
                byte[]? prior = null;
                foreach (bool reverse in new[] { false, true })
                {
                    System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo(reverse ? "ar-SA" : "en-US");
                    string controls = reverse ? string.Join(",", item.Input.Split(',').Reverse()) : item.Input;
                    // Existing assignments precede all three new controls regardless of named-argument order.
                    string registration = Registration(mode, "," + controls + ",MaxDepth=8,IgnoreNullValues=true");
                    var (output, run) = Generate(Input(imported ? [registration] : [Models, registration], imported ? Refs.Append(models.ToReference()) : Refs)); run.Diagnostics.ShouldBeEmpty();
                    string generated = run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString();
                    generated.ShouldContain("CreateGeneratedOptions() => new global::CoreXml.XmlSerializerOptions { WriteIndented = true, IgnoreNullValues = true, MaxDepth = 8, " + item.Expected + " };",Shouldly.Case.Sensitive);
                    byte[] bytes = Encoding.UTF8.GetBytes(generated); if (prior is not null) bytes.ShouldBe(prior); prior = bytes;
                    AssertFormattingSymbols(output, run); Emit(output);
                }
            }
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = culture; }
    }

    [Test]
    public void Nonnull_options_bypass_not_merge_and_metadata_alone_never_imports_context_settings()
    {
        foreach (string mode in new[] { "Default", "Metadata" })
        {
            var (output, run) = Generate(Input([Models, Registration(mode, ",IndentCharacter='\\t',IndentSize=127,NewLine=\"\\r\\n\"")]));
            run.Diagnostics.ShouldBeEmpty(); EmittedImage image = Emit(output); var load = new AssemblyLoadContext("format-authority", true);
            try
            {
                var assembly = Load(load, image); Type type = assembly.GetType("LayoutContext", true)!, model = assembly.GetType("LayoutModel", true)!;
                var lazy = (XmlSerializerContext)Activator.CreateInstance(type)!; var definition = lazy.GetTypeInfo(model)!;
                var field = typeof(XmlSerializerContext).GetField("_options", BindingFlags.Instance | BindingFlags.NonPublic)!;
                field.GetValue(lazy).ShouldBeNull();
                const string compact = "<r><A>1</A><Map><Entry key=\"k\"><Value>7</Value></Entry></Map><C><Value>2</Value></C></r>";
                object read = S.Deserialize(compact, new XmlSerializerOptions(), definition)!;
                model.GetProperty("A")!.GetValue(read).ShouldBe(1);
                ((Dictionary<string, int>)model.GetProperty("Map")!.GetValue(read)!)["k"].ShouldBe(7);
                S.Serialize(read, new XmlSerializerOptions { TypeInfoResolver = lazy }, definition).ShouldBe(compact);
                field.GetValue(lazy).ShouldBeNull();
                foreach (bool indented in new[] { false, true })
                {
                    var supplied = new XmlSerializerOptions { WriteIndented = indented, IndentCharacter = ' ', IndentSize = 1, NewLine = "\n" };
                    var owner = (XmlSerializerContext)Activator.CreateInstance(type, [supplied])!;
                    owner.Options.ShouldBeSameAs(supplied); supplied.IndentCharacter.ShouldBe(' '); supplied.IndentSize.ShouldBe(1); supplied.NewLine.ShouldBe("\n");
                    owner.GetTypeInfo(model).ShouldBeSameAs(definition);
                    new FormattingOptionsGenerationTests(' ', 1, "\n").CheckAuthorityWire(model, read, owner, definition, indented);
                }
                field.GetValue(lazy).ShouldBeNull();
            }
            finally { load.Unload(); }
        }
    }

    private void CheckAuthorityWire(Type model, object value, XmlSerializerContext owner, XmlTypeInfo definition, bool indented) =>
        Routes(model, value, owner.Options, definition, owner, Wire(indented, false, false));

    private const string Healthy = "public class HealthyModel{public int Value{get;set;}}[XmlSerializable(typeof(HealthyModel))]public partial class H():XmlSerializerContext{}";

    [Test]
    public void Invalid_constants_diagnose_exact_arguments_even_compact_rootless_and_keep_healthy_siblings()
    {
        string[] arguments = ["IndentCharacter='x'", "IndentCharacter='\\0'", "IndentCharacter='\\n'", "IndentCharacter='\\r'",
            "IndentSize=-1", "IndentSize=128", "IndentSize=int.MinValue", "IndentSize=int.MaxValue",
            "NewLine=null", "NewLine=\"\"", "NewLine=\"\\r\"", "NewLine=\"x\""];
        EmittedImage models = Emit(Input([Models]));
        foreach (bool imported in new[] { false, true }) foreach (string mode in new[] { "Default", "Metadata" }) foreach (string argument in arguments)
        {
            string bad = Registration(mode, "," + argument).Replace("WriteIndented=true", "WriteIndented=false", StringComparison.Ordinal);
            string alone = "[XmlSourceGenerationOptions(WriteIndented=false," + argument + ")]public class Alone{}";
            var (output, run) = Generate(Input(imported ? [bad, alone, Healthy] : [Models, bad, alone, Healthy], imported ? Refs.Append(models.ToReference()) : Refs));
            run.Diagnostics.Length.ShouldBe(2);
            string name = argument[..argument.IndexOf('=')];
            string expected = name switch { "IndentCharacter" => "a space or horizontal tab character constant", "IndentSize" => "an integer constant from 0 through 127", _ => "a non-null LF or CRLF string constant" };
            run.Diagnostics.ShouldAllMatch(d => {
                d.Id.ShouldBe("CXMLG005"); d.Severity.ShouldBe(DiagnosticSeverity.Error); d.Descriptor.Category.ShouldBe("CoreXml");
                d.Location.SourceTree!.GetText().ToString(d.Location.SourceSpan).ShouldBe(argument);
                d.GetMessage(System.Globalization.CultureInfo.InvariantCulture).ShouldBe("'" + name + "' must be " + expected + "."); });
            run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString().ShouldContain("partial class H",Shouldly.Case.Sensitive); Emit(output, success: false);
            var healthy = output.RemoveSyntaxTrees(output.SyntaxTrees.Where(t => string.Equals(t.ToString(), bad, StringComparison.Ordinal) || string.Equals(t.ToString(), alone, StringComparison.Ordinal)).ToArray());
            Emit(healthy);
        }
    }

    [Test]
    public void Mixed_record_first_class_later_preserves_old_admission_guard_without_generator_exception()
    {
        const string first = "public partial record Broken : XmlSerializerContext {}";
        const string later = "[XmlSourceGenerationOptions(IndentCharacter='\\t',IndentSize=0,NewLine=\"\\n\")][XmlSerializable(typeof(LayoutModel))]public partial class Broken {}";
        var (output, run) = Generate(Input([Models, first, later, Healthy]));
        run.Results.ShouldHaveSingleItem().Exception.ShouldBeNull();
        var diagnostic = run.Diagnostics.ShouldHaveSingleItem(); diagnostic.Id.ShouldBe("CXMLG001");
        diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture).ShouldContain("must be a public, concrete, partial, nonnested, nongeneric class",Shouldly.Case.Sensitive);
        output.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error && !string.Equals(d.Id, "CS0534", StringComparison.Ordinal)).ShouldBeTrue();
        run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString().ShouldContain("partial class H",Shouldly.Case.Sensitive);
        // Mixed declaration is deliberately compiler-invalid, never a positive whole-PE execution.
        Emit(output, success: false);
        Emit(output.RemoveSyntaxTrees(output.SyntaxTrees.Where(t => string.Equals(t.ToString(), first, StringComparison.Ordinal) || string.Equals(t.ToString(), later, StringComparison.Ordinal)).ToArray()));
    }

    [Test]
    public void Unknown_compiler_errors_settings_alone_and_unsupported_modes_remain_distinct()
    {
        foreach (string controls in new[] { ",DefinitelyUnknown=true", ",IndentSize=Missing", ",NewLine=typeof(string)", ",IndentCharacter=\"x\"" })
        {
            var (output, run) = Generate(Input([Models, Registration("Default", controls)]));
            run.Results.ShouldHaveSingleItem().Exception.ShouldBeNull();
            output.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error && !string.Equals(d.Id, "CS0534", StringComparison.Ordinal)).ShouldBeTrue(); Emit(output, success: false);
        }
        foreach (string mode in new[] { "Serialization", "(XmlSourceGenerationMode)3" })
        {
            string bad = Registration("Default", ",IndentSize=0").Replace("XmlSourceGenerationMode.Default", string.Equals(mode, "Serialization", StringComparison.Ordinal) ? "XmlSourceGenerationMode.Serialization" : mode, StringComparison.Ordinal);
            var (output, run) = Generate(Input([Models, bad, Healthy])); run.Diagnostics.ShouldHaveSingleItem().Id.ShouldBe("CXMLG004"); Emit(output, success: false);
            run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString().ShouldContain("partial class H",Shouldly.Case.Sensitive);
        }
        var (alone, result) = Generate(Input(["[XmlSourceGenerationOptions(IndentCharacter='\\t',IndentSize=0,NewLine=\"\\n\")]public class Alone{}"]));
        result.Diagnostics.ShouldBeEmpty(); result.Results.ShouldHaveSingleItem().GeneratedSources.ShouldBeEmpty(); Emit(alone);
    }

    [Test]
    public void Represented_genuine_Core_properties_reject_wrong_accessors_types_owners_but_unused_siblings_do_not_poison()
    {
        EmittedImage models = Emit(Input([Models]));
        foreach (string name in new[] { "IndentCharacter", "IndentSize", "NewLine" })
        foreach (Type owner in new[] { typeof(XmlSerializerOptions), typeof(XmlSourceGenerationOptionsAttribute) })
        foreach (string mutation in new[] { "get-private", "set-private", "get-static", "set-static", "property-type", "get-type", "set-type", "owner-private", "set-init" })
        {
            MetadataReference altered = MutateCore(owner, name, mutation);
            foreach (bool imported in new[] { false, true }) foreach (string mode in new[] { "Default", "Metadata" })
            {
                string argument = name switch { "IndentCharacter" => "IndentCharacter=' '", "IndentSize" => "IndentSize=0", _ => "NewLine=\"\\n\"" };
                // A malformed DTO type still has a represented, compilable attribute constant of its altered type.
                if (owner == typeof(XmlSourceGenerationOptionsAttribute) && string.Equals(mutation, "property-type", StringComparison.Ordinal)) argument = name + "=true";
                var references = RoslynTestReferences.WithCore(altered);
                if (imported) references = references.Add(models.ToReference());
                var (output, run) = Generate(Input(imported ? [Registration(mode, "," + argument), Healthy] : [Models, Registration(mode, "," + argument), Healthy], references));
                AssertMutation(output, altered, owner, name, mutation);
                if (owner == typeof(XmlSourceGenerationOptionsAttribute) && string.Equals(mutation, "owner-private", StringComparison.Ordinal))
                {
                    run.Diagnostics.ShouldBeEmpty();
                    var tree = output.SyntaxTrees.Single(t => string.Equals(t.FilePath, imported ? "input1.cs" : "input2.cs", StringComparison.Ordinal));
                    var attribute = tree.GetRoot().DescendantNodes()
                        .OfType<Microsoft.CodeAnalysis.CSharp.Syntax.AttributeSyntax>()
                        .Single(a => string.Equals(a.Name.ToString(), "XmlSourceGenerationOptions", StringComparison.Ordinal));
                    var errors = output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)
                        .OrderBy(d => d.Location.SourceSpan.Start).ToArray();
                    errors.Length.ShouldBe(4);
                    errors.ShouldAllMatch(d => { d.Id.ShouldBe("CS0122"); d.Location.SourceTree.ShouldBeSameAs(tree); });
                    errors.Select(d => d.Location.SourceSpan).ShouldBe(new[] { attribute.Name.Span }.Concat(attribute.ArgumentList!.Arguments
                        .Select(a => a.NameEquals!.Name.Span)));

                    var core = (IAssemblySymbol)output.GetAssemblyOrModuleSymbol(altered)!;
                    output.GetTypeByMetadataName("LayoutContext")!.GetAttributes()
                        .Where(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass,
                            core.GetTypeByMetadataName(owner.FullName!)))
                        .SelectMany(a => a.NamedArguments).Any(a => string.Equals(a.Key, name, StringComparison.Ordinal)).ShouldBeFalse();

                    var generated = run.Results.ShouldHaveSingleItem().GeneratedSources.Select(s => s.SourceText.ToString()).ToArray();
                    generated.Length.ShouldBe(2);
                    generated.Where(s => s.Contains("partial class H\n{", StringComparison.Ordinal)).ShouldHaveSingleItem();
                    generated.Where(s => s.Contains("partial class LayoutContext\n{", StringComparison.Ordinal)).ShouldHaveSingleItem().ShouldNotContain("CreateGeneratedOptions",Shouldly.Case.Sensitive);
                }
                else
                {
                    run.Diagnostics.ShouldHaveSingleItem().Id.ShouldBe("CXMLG001");
                    run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString().ShouldContain("partial class H",Shouldly.Case.Sensitive);
                }
                Emit(output, success: false);
            }
            if (mutation is "get-private" or "set-private")
            {
                string sibling = string.Equals(name, "NewLine", StringComparison.Ordinal) ? "IndentSize=0" : "NewLine=\"\\n\"";
                var (omitted, omittedRun) = Generate(Input([Models, Registration("Default", "," + sibling)], RoslynTestReferences.WithCore(altered)));
                omittedRun.Diagnostics.ShouldBeEmpty(); omittedRun.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem(); Emit(omitted);
            }
        }
    }

    [Test]
    public void Runtime_ref_indexer_and_ref_setter_shapes_fail_closed_for_each_represented_control()
    {
        foreach (string name in new[] { "IndentCharacter", "IndentSize", "NewLine" })
        foreach (string mutation in new[] { "property-ref", "property-indexer", "set-ref" })
        {
            MetadataReference altered = MutateCore(typeof(XmlSerializerOptions), name, mutation);
            string argument = name switch { "IndentCharacter" => "IndentCharacter=' '", "IndentSize" => "IndentSize=0", _ => "NewLine=\"\\n\"" };
            foreach (string mode in new[] { "Default", "Metadata" })
            {
                var (output, run) = Generate(Input([Models, Registration(mode, "," + argument), Healthy], RoslynTestReferences.WithCore(altered)));
                AssertMutation(output, altered, typeof(XmlSerializerOptions), name, mutation);
                run.Diagnostics.ShouldHaveSingleItem().Id.ShouldBe("CXMLG001");
                run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString().ShouldContain("partial class H",Shouldly.Case.Sensitive); Emit(output, success: false);
            }
        }
    }

    [Test]
    public void Genuine_aliases_global_hiders_and_wrong_Core_anchor_do_not_bind_by_spelling()
    {
        foreach (string mode in new[] { "Default", "Metadata" }) foreach (string name in new[] { "IndentCharacter", "IndentSize", "NewLine" })
        {
            string argument = name switch { "IndentCharacter" => "IndentCharacter=' '", "IndentSize" => "IndentSize=0", _ => "NewLine=\"\\n\"" };
            var alias = RoslynTestReferences.GetCachedFileReference(Core).WithProperties(MetadataReferenceProperties.Assembly.WithAliases(["global", "core"]));
            var (positive, positiveRun) = Generate(Input([Models, Registration(mode, "," + argument)], RoslynTestReferences.WithCore(alias)));
            positiveRun.Diagnostics.ShouldBeEmpty(); AssertFormattingSymbols(positive, positiveRun); Emit(positive);
            string hidden = "extern alias core;[core::CoreXml.Serialization.XmlSourceGenerationOptions(" + argument + ")][core::CoreXml.Serialization.XmlSerializable(typeof(LayoutModel))]public partial class LayoutContext():core::CoreXml.Serialization.XmlSerializerContext{}";
            var (aliasOnly, rejected) = Generate(Input([Models, hidden], RoslynTestReferences.WithCore(alias.WithProperties(alias.Properties.WithAliases(["core"]))), "global using System;global using System.Collections.Generic;"));
            rejected.Diagnostics.ShouldHaveSingleItem().Id.ShouldBe("CXMLG001"); rejected.Results.ShouldHaveSingleItem().GeneratedSources.ShouldBeEmpty(); Emit(aliasOnly, success: false);
            const string healthyPrimary = "public class HealthyModel{public int Value{get;set;}}[XmlSerializable(typeof(HealthyModel))]public partial class H():XmlSerializerContext{}";
            const string hider = "namespace CoreXml{public class XmlSerializerOptions{}}";
            var (shadow, shadowRun) = Generate(Input([Models, Registration(mode, "," + argument), hider, healthyPrimary]));
            shadowRun.Diagnostics.ShouldHaveSingleItem().Id.ShouldBe("CXMLG001");
            shadowRun.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString().ShouldContain("partial class H",Shouldly.Case.Sensitive); Emit(shadow, success: false);
            const string dtoHider = "namespace CoreXml.Serialization{public class XmlSourceGenerationOptionsAttribute:System.Attribute{}}";
            string genuine = "extern alias core;" + Registration(mode, "," + argument).Replace("[XmlSourceGenerationOptions", "[core::CoreXml.Serialization.XmlSourceGenerationOptions", StringComparison.Ordinal);
            var (dtoShadow, dtoRun) = Generate(Input([Models, genuine, dtoHider, healthyPrimary], RoslynTestReferences.WithCore(alias)));
            dtoRun.Diagnostics.ShouldHaveSingleItem().Id.ShouldBe("CXMLG001");
            dtoRun.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString().ShouldContain("partial class H",Shouldly.Case.Sensitive); Emit(dtoShadow, success: false);
        }
        EmittedImage other = Emit(Input(["namespace CoreXml{public class XmlSerializer{}}"]));
        var (wrongOutput, wrongCore) = Generate(Input([Models, Registration("Default", ",IndentSize=0")], Refs.Append(other.ToReference(MetadataReferenceProperties.Assembly.WithAliases(["other"])))));
        // Preserve the existing ambiguous anchor behavior; do not broaden generator admission.
        wrongCore.Diagnostics.ShouldBeEmpty(); wrongCore.Results.ShouldHaveSingleItem().GeneratedSources.ShouldBeEmpty(); Emit(wrongOutput, success: false);
    }

    private static void AssertMutation(Compilation output, MetadataReference altered, Type owner, string name, string mutation)
    {
        var core = output.GetAssemblyOrModuleSymbol(output.References.Where(r => ReferenceEquals(r, altered)).ShouldHaveSingleItem()).ShouldBeAssignableTo<IAssemblySymbol>()!;
        var type = core.GetTypeByMetadataName(owner.FullName!)!;
        var property = type.GetMembers(name).ShouldHaveSingleItem().ShouldBeAssignableTo<IPropertySymbol>()!;
        switch (mutation)
        {
            case "owner-private": type.DeclaredAccessibility.ShouldNotBe(Accessibility.Public); break;
            case "get-private": (property.GetMethod is null || property.GetMethod.DeclaredAccessibility != Accessibility.Public).ShouldBeTrue(); break;
            case "set-private": (property.SetMethod is null || property.SetMethod.DeclaredAccessibility != Accessibility.Public).ShouldBeTrue(); break;
            case "get-static": property.GetMethod!.IsStatic.ShouldBeTrue(); break;
            case "set-static": property.SetMethod!.IsStatic.ShouldBeTrue(); break;
            case "property-type": property.Type.SpecialType.ShouldBe(SpecialType.System_Boolean); break;
            case "get-type": property.GetMethod!.ReturnType.SpecialType.ShouldBe(SpecialType.System_Boolean); break;
            case "set-type": property.SetMethod!.Parameters.ShouldHaveSingleItem().Type.SpecialType.ShouldBe(SpecialType.System_Boolean); break;
            case "set-init": property.SetMethod!.IsInitOnly.ShouldBeTrue(); SymbolEqualityComparer.Default.Equals(property.Type, property.SetMethod.Parameters.ShouldHaveSingleItem().Type).ShouldBeTrue(); break;
            case "property-ref": property.ReturnsByRef.ShouldBeTrue(); break;
            case "property-indexer": property.Parameters.ShouldHaveSingleItem(); break;
            case "set-ref": property.SetMethod!.Parameters.ShouldHaveSingleItem().RefKind.ShouldBe(RefKind.Ref); break;
            default: throw new ArgumentOutOfRangeException(nameof(mutation));
        }
    }

    private static MetadataReference MutateCore(Type owner, string name, string mutation)
    {
        string? dir = RoslynTestHarness.ArchiveImagesEnabled ? DirectoryFor("format-core-" + owner.Name + "-" + name + "-" + mutation) : null;
        byte[] original = File.ReadAllBytes(Core), image = (byte[])original.Clone();
        string symbols = Path.ChangeExtension(Core, ".pdb");
        string? path = dir is not null ? Path.Combine(dir, "altered-core.dll") : null;
        if (dir is not null)
        {
            File.WriteAllBytes(Path.Combine(dir, "original-core.dll"), original);
            File.Copy(symbols, Path.Combine(dir, "original-core.pdb"));
        }
        try
        {
        using (var pe = new PEReader(new MemoryStream(image)))
        {
            var md = pe.GetMetadataReader(); int start = pe.PEHeaders.MetadataStartOffset;
            var property = owner.GetProperty(name)!;
            var propertyHandle = MetadataTokens.PropertyDefinitionHandle(property.MetadataToken & 0xffffff);
            var definition = md.GetPropertyDefinition(propertyHandle);
            var method = mutation.StartsWith("get", StringComparison.Ordinal) ? property.GetMethod! : property.SetMethod!;
            var handle = MetadataTokens.MethodDefinitionHandle(method.MetadataToken & 0xffffff);
            var methodDefinition = md.GetMethodDefinition(handle);
            int Blob(BlobHandle blob) => start + md.GetHeapMetadataOffset(HeapIndex.Blob) + MetadataTokens.GetHeapOffset(blob);
            if (string.Equals(mutation, "owner-private", StringComparison.Ordinal))
            {
                int offset = start + md.GetTableMetadataOffset(TableIndex.TypeDef) + ((owner.MetadataToken & 0xffffff) - 1) * md.GetTableRowSize(TableIndex.TypeDef);
                uint flags = BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(offset));
                BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(offset), (flags & ~(uint)TypeAttributes.VisibilityMask) | (uint)TypeAttributes.NotPublic);
            }
            else if (mutation.EndsWith("private", StringComparison.Ordinal) || mutation.EndsWith("static", StringComparison.Ordinal))
            {
                int offset = start + md.GetTableMetadataOffset(TableIndex.MethodDef) + (MetadataTokens.GetRowNumber(handle) - 1) * md.GetTableRowSize(TableIndex.MethodDef) + 6;
                var flags = (MethodAttributes)BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(offset));
                flags = mutation.EndsWith("private", StringComparison.Ordinal) ? (flags & ~MethodAttributes.MemberAccessMask) | MethodAttributes.Private : flags | MethodAttributes.Static;
                BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(offset), (ushort)flags);
            }
            else if (mutation is "property-ref" or "property-indexer" or "set-ref")
            {
                var donorType = md.TypeDefinitions.Where(h => string.Equals(md.GetString(md.GetTypeDefinition(h).Name), "CollectionShape", StringComparison.Ordinal)).ShouldHaveSingleItem();
                var donorProperty = md.GetTypeDefinition(donorType).GetProperties().Where(h => string.Equals(md.GetString(md.GetPropertyDefinition(h).Name), "IsDictionary", StringComparison.Ordinal)).ShouldHaveSingleItem();
                var donor = md.GetMethodDefinition(md.GetPropertyDefinition(donorProperty).GetAccessors().Setter).Signature;
                byte type = name switch { "IndentCharacter" => 0x03, "IndentSize" => 0x08, _ => 0x0e };
                byte[] signature = mutation switch { "property-ref" => [0x28, 0, 0x10, type], "property-indexer" => [0x28, 1, type, 0x08], _ => [0x20, 1, 0x01, 0x10, type] };
                int blob = Blob(donor); image[blob].ShouldBeInRange((byte)signature.Length,(byte)127);
                image[blob] = (byte)signature.Length; signature.AsSpan().CopyTo(image.AsSpan(blob + 1));
                int width = md.GetHeapSize(HeapIndex.Blob) > ushort.MaxValue ? 4 : 2;
                int offset;
                if (string.Equals(mutation, "set-ref", StringComparison.Ordinal))
                {
                    (md.GetTableRowCount(TableIndex.Param) < ushort.MaxValue).ShouldBeTrue();
                    offset = start + md.GetTableMetadataOffset(TableIndex.MethodDef) + MetadataTokens.GetRowNumber(handle) * md.GetTableRowSize(TableIndex.MethodDef) - 2 - width;
                }
                else offset = start + md.GetTableMetadataOffset(TableIndex.Property) + MetadataTokens.GetRowNumber(propertyHandle) * md.GetTableRowSize(TableIndex.Property) - width;
                int replacement = MetadataTokens.GetHeapOffset(donor);
                if (width == 2) BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(offset), checked((ushort)replacement)); else BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(offset), replacement);
            }
            else if (string.Equals(mutation, "set-init", StringComparison.Ordinal))
            {
                // Redirect to a genuine Core init signature; do not synthesize an unretained PE.
                var donor = md.TypeDefinitions.Where(h => string.Equals(md.GetString(md.GetTypeDefinition(h).Name), "CollectionShape", StringComparison.Ordinal)).ShouldHaveSingleItem();
                var donorProperty = md.GetTypeDefinition(donor).GetProperties().Where(h => string.Equals(md.GetString(md.GetPropertyDefinition(h).Name), "IsDictionary", StringComparison.Ordinal)).ShouldHaveSingleItem();
                var signature = md.GetMethodDefinition(md.GetPropertyDefinition(donorProperty).GetAccessors().Setter).Signature;
                byte[] donorBytes = md.GetBlobBytes(signature); donorBytes[^1].ShouldBe((byte)0x02);
                // Retain only the init modifier difference; the parameter remains the selected control's exact type.
                image[Blob(signature) + donorBytes.Length] = name switch { "IndentCharacter" => 0x03, "IndentSize" => 0x08, _ => 0x0e };
                int width = md.GetHeapSize(HeapIndex.Blob) > ushort.MaxValue ? 4 : 2;
                int offset = start + md.GetTableMetadataOffset(TableIndex.MethodDef) + MetadataTokens.GetRowNumber(handle) * md.GetTableRowSize(TableIndex.MethodDef) - 2 - width;
                // ParamList has a two-byte index in this bounded actual Core image.
                (md.GetTableRowCount(TableIndex.Param) < ushort.MaxValue).ShouldBeTrue();
                int replacement = MetadataTokens.GetHeapOffset(signature);
                if (width == 2) BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(offset), checked((ushort)replacement)); else BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(offset), replacement);
            }
            else
            {
                var signature = string.Equals(mutation, "property-type", StringComparison.Ordinal) ? definition.Signature : methodDefinition.Signature;
                byte[] bytes = md.GetBlobBytes(signature);
                bytes.Length.ShouldBeInRange(3,127);
                new byte[] { 0x03, 0x08, 0x0e }.ShouldContain(bytes[string.Equals(mutation, "set-type", StringComparison.Ordinal) ? 3 : 2]);

                var donorType = md.GetTypeDefinition(
                    MetadataTokens.TypeDefinitionHandle(owner.MetadataToken & 0xffffff));
                var donorHandle = donorType.GetProperties().Where(h => string.Equals(md.GetString(md.GetPropertyDefinition(h).Name), "WriteIndented", StringComparison.Ordinal)).ShouldHaveSingleItem();
                var donor = md.GetPropertyDefinition(donorHandle);
                var donorAccessors = donor.GetAccessors();
                var getter = md.GetMethodDefinition(donorAccessors.Getter).Signature;
                var setter = md.GetMethodDefinition(donorAccessors.Setter).Signature;
                md.GetBlobBytes(donor.Signature).ShouldBe(new byte[] { 0x28, 0, 0x02 });
                md.GetBlobBytes(getter).ShouldBe(new byte[] { 0x20, 0, 0x02 });
                md.GetBlobBytes(setter).ShouldBe(new byte[] { 0x20, 1, 0x01, 0x02 });

                void Redirect(TableIndex table, int row, BlobHandle replacementSignature)
                {
                    int width = md.GetHeapSize(HeapIndex.Blob) > ushort.MaxValue ? 4 : 2;
                    if (table == TableIndex.MethodDef)
                        (md.GetTableRowCount(TableIndex.Param) < ushort.MaxValue).ShouldBeTrue();
                    int offset = start + md.GetTableMetadataOffset(table)
                        + row * md.GetTableRowSize(table) - width
                        - (table == TableIndex.MethodDef ? 2 : 0);
                    int replacement = MetadataTokens.GetHeapOffset(replacementSignature);
                    if (width == 2)
                        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(offset), checked((ushort)replacement));
                    else
                        BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(offset), replacement);
                }

                if (string.Equals(mutation, "property-type", StringComparison.Ordinal))
                {
                    var accessors = definition.GetAccessors();
                    Redirect(TableIndex.Property, MetadataTokens.GetRowNumber(propertyHandle), donor.Signature);
                    Redirect(TableIndex.MethodDef, MetadataTokens.GetRowNumber(accessors.Getter), getter);
                    Redirect(TableIndex.MethodDef, MetadataTokens.GetRowNumber(accessors.Setter), setter);
                }
                else
                    Redirect(TableIndex.MethodDef, MetadataTokens.GetRowNumber(handle),
string.Equals(mutation, "get-type", StringComparison.Ordinal) ? getter : setter);
            }
        }
        }
        catch (Exception error) { if (dir is not null) File.WriteAllText(Path.Combine(dir, "failure.txt"), error.ToString()); throw; }
        finally
        {
            if (dir is not null && path is not null)
            {
                File.WriteAllBytes(path, image); File.Copy(symbols, Path.ChangeExtension(path, ".pdb"));
                File.WriteAllText(Path.Combine(dir, "mutation.txt"), owner.FullName + "." + name + ":" + mutation + "\noriginal=" + Hash(Core) + "\naltered=" + Hash(path) + "\ncompile-only; never load altered Core");
            }
        }
        return path is not null ? MetadataReference.CreateFromFile(path) : MetadataReference.CreateFromImage(image);
    }

    private static void AssertFormattingSymbols(Compilation output, GeneratorDriverRunResult run)
    {
        var core = output.GetAssemblyOrModuleSymbol(output.References.Where(r => string.Equals(r.Display, Core, StringComparison.Ordinal)).ShouldHaveSingleItem()).ShouldBeAssignableTo<IAssemblySymbol>()!;
        string[] names = ["IndentCharacter", "IndentSize", "NewLine"]; SpecialType[] types = [SpecialType.System_Char, SpecialType.System_Int32, SpecialType.System_String];
        foreach (var source in run.Results.SelectMany(r => r.GeneratedSources))
        {
            var semantic = output.GetSemanticModel(source.SyntaxTree);
            foreach (var assignment in source.SyntaxTree.GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.AssignmentExpressionSyntax>().Where(n => names.Contains(n.Left.ToString())))
            {
                var property = semantic.GetSymbolInfo(assignment.Left).Symbol.ShouldBeAssignableTo<IPropertySymbol>()!;
                int index = Array.IndexOf(names, property.Name);
                SymbolEqualityComparer.Default.Equals(core, property.ContainingAssembly).ShouldBeTrue();
                property.ContainingType.ToDisplayString().ShouldBe("CoreXml.XmlSerializerOptions");
                property.Type.SpecialType.ShouldBe(types[index]); property.IsStatic.ShouldBeFalse(); property.IsIndexer.ShouldBeFalse(); property.ReturnsByRef.ShouldBeFalse(); property.ReturnsByRefReadonly.ShouldBeFalse();
                property.DeclaredAccessibility.ShouldBe(Accessibility.Public); property.GetMethod!.DeclaredAccessibility.ShouldBe(Accessibility.Public); property.SetMethod!.DeclaredAccessibility.ShouldBe(Accessibility.Public); property.SetMethod.IsInitOnly.ShouldBeFalse();
                SymbolEqualityComparer.Default.Equals(property.Type, property.GetMethod.ReturnType).ShouldBeTrue(); SymbolEqualityComparer.Default.Equals(property.Type, property.SetMethod.Parameters.ShouldHaveSingleItem().Type).ShouldBeTrue();
                var dto = core.GetTypeByMetadataName("CoreXml.Serialization.XmlSourceGenerationOptionsAttribute")!;
                var declared = dto.GetMembers(property.Name).ShouldHaveSingleItem().ShouldBeAssignableTo<IPropertySymbol>()!;
                declared.Type.SpecialType.ShouldBe(types[index]); declared.IsStatic.ShouldBeFalse(); declared.IsIndexer.ShouldBeFalse(); declared.ReturnsByRef.ShouldBeFalse(); declared.ReturnsByRefReadonly.ShouldBeFalse();
                declared.GetMethod!.DeclaredAccessibility.ShouldBe(Accessibility.Public); declared.SetMethod!.DeclaredAccessibility.ShouldBe(Accessibility.Public); declared.SetMethod.IsInitOnly.ShouldBeFalse();
            }
        }
    }

    // Literal whole-file oracle copied from the retained #98 generated artifact (LF, including final
    // LF), migrated byte-exactly for issue #385 (FastWriteValidation guard call), again for
    // issue #273 (escape-helper region only), and once more for issue #372: only the TrySerialize root
    // region changed when content-free roots gained the __bodyC close/rewrite emission. Verified by
    // decoding this constant and comparing against the real emitted artifact (md5
    // 77163bc1f96cf4058f4d6368ee1fb0b5, 8753 bytes). Migrated once more for the MaxDepth options gate: both emitted
    // route gates gained Options.MaxDepth != 64 (md5 a76ce8be09f0009e9e14b9d370439916,
    // 8805 bytes), verified by decoding this constant against the real emitted artifact. Migrated once more for the derived-instance write guard: the TrySerialize identity check now binds through an explicit System.Object cast so a model-hidden GetType cannot subvert it (md5
    // aabef3abfd7f761616f1a3cdb803a95a, 8880 bytes), verified by decoding this constant against the real emitted artifact. Migrated once more for issue #399: every generated serializer method gained a two-line exact-runtime-type identity guard at entry (md5
    // 9911359b90feba2544d5ed80053f3ee0, 9122 bytes), verified by decoding this constant against the real emitted artifact.
    // Migrated again for issues #411/#414/#415/#416: SequenceEqual(""u8) tag matching, r.IsNilElement()/r.StructuralError gates, FastScalar.ParseInt32 (zero XmlConvert), and FastUtf8Buffer direct UTF-8 serialization without redundant ignore checks (md5
    // 6c7f39c55cd8e534b02c6f8dbd651745, 9171 bytes), verified against the real emitted artifact.
    // Migrated again for issue #450: unknown-element skipping (TrySkipElement + HasNamespacePrefix guard) in Read, unified property tag dispatch, and fast-path IgnoreNullValues / DefaultIgnoreCondition support in TrySerialize/TryDeserialize (md5 8fc41b58420c0ef89e2c84c151aeb1e6, 9735 bytes), verified against the real emitted artifact.
    // Migrated again for issue #5 (streaming TrySerialize): extracted __TrySerializeCore and added streaming IBufferWriter<byte>, Stream, and string TrySerialize overrides on FastUtf8Buffer (md5 88f4892e1c975303d9dd2f50d59e16c4, 11316 bytes), verified against the real emitted artifact.
    // Migrated again for issue #457 (buffered read fast paths): struct Pending* with packed ulong Ord, zero-alloc FastXmlReader.TryRead* scalar reads, and SupportsFastDeserialize override for string/stream fast paths.
    // Migrated again for issues #508/#522 (direct CoreXmlReader/CoreXmlWriter fast paths + SourceWriter): added __ReadCore_*/TryDeserialize(CoreXmlReader) and __WriteCore_*/TrySerialize(CoreXmlWriter) (md5 ef78b683ae0095beb4e1a3fea59b5659, 16410 bytes), verified against the real emitted artifact.
    // Migrated again for ThrowHelper/XmlThrowHelper: generated null checks use ArgumentNullException.ThrowIfNull and generated hot-path throws call CoreXmlFastHelper.ThrowError/ThrowDuplicateMember/ThrowNullCannotRepresent and XmlThrowHelper.ThrowPolymorphismNotSupported (md5 ba516c87cfe4a0181588974c3ba00a61, 16205 bytes), verified against the real emitted artifact.
    // Migrated again for XML 1.1 (#304): read and write fast-path gates check Options.XmlVersion != XmlVersion.Xml10.
    // Migrated again for fused validated escape (#1203): AppendEscaped calls FastXmlEscape.WriteValidatedText(ref sb, value).
    // Migrated again for prefixed FastRead (#1204): root and child element dispatch resolve tags via FastXmlReader.TryResolveElementTag instead of rejecting HasNamespacePrefix.
    // Migrated again for inline array stack buffers (#1238): generated TrySerialize* entry points use CoreXml.Internal.StackBuffer512<byte> instead of stackalloc byte[512].
    // Migrated again for bounded CoreXmlReader skipping (#1303): generated __ReadCore_* unknown-element skip calls CoreXmlFastHelper.SkipBounded(r, __depth + 1, 64).
    // Migrated again for flat CoreReader discriminator guard (#1318): generated TryDeserialize(CoreXmlReader) guards Options.UseXsiTypeDiscriminator and Options.TypeDiscriminatorAttribute.
    // Migrated again for fast-path option handling & #1355: FastRead/CoreReader handle UnmappedMemberHandling, PropertyNameCaseInsensitive, RespectNullableAnnotations, UseCollectionPropertyNameAsItemName, and RespectRequiredConstructorParameters natively without opt-out guards.
    // Migrated again for #1354/#1390 & Metadata-mode transitive suppression: Default-mode root FastRead separates StructuralError/IsNilElement/HasAttributes and admits self-closing empty roots (<LayoutPayload />); Metadata-mode omits transitive fast paths for LayoutPayload (OldGeneratedMetadata).
    // Migrated again for SourceWriter/BlockScope PR 1 (CoreReader/CoreWriter): Allman braces and 4-space indentation with identical non-whitespace tokens.
    // Migrated again for SourceWriter/BlockScope PR 3 (FastRead): Allman braces and 4-space indentation with identical non-whitespace tokens.
    // Migrated again for SourceWriter/BlockScope PR 4 (FastWrite): Allman braces and 4-space indentation with identical non-whitespace tokens.
    // Migrated again for SourceWriter/BlockScope PR 6 (Metadata & remaining emitters): Allman braces and 4-space indentation with 0 non-whitespace and 0 token diffs.
    // Migrated again for TryDeserialize Options caching: caches Options once in __opts at TryDeserialize entry.
    // No trimming, line-ending rewriting, marker or new generated-hash oracle.
    // Migrated again for #1525: stack-backed FastUtf8Buffer uses zeroInitialBufferOnDispose: true and sync OperationCanceledException returns Task.FromCanceled.
    private const string OldGenerated = "// <auto-generated/>\n#nullable enable\npartial class LayoutContext\n{\n    public LayoutContext() { }\n    /// <summary>Binds and freezes supplied options; null uses lazy defaults. Does not call a user zero-argument constructor.</summary>\n    public LayoutContext(global::CoreXml.XmlSerializerOptions? options) : base(options) { }\n    protected override global::CoreXml.XmlSerializerOptions? CreateGeneratedOptions() => new global::CoreXml.XmlSerializerOptions { WriteIndented = true };\n    // No initializer: a user partial static initializer may access Default first.\n    private static global::System.Lazy<global::LayoutContext>? __xmlInfoDefault;\n    public static global::LayoutContext Default => global::System.Threading.LazyInitializer.EnsureInitialized(ref __xmlInfoDefault, static () => new global::System.Lazy<global::LayoutContext>(static () => new global::LayoutContext())).Value;\n    [global::System.Diagnostics.CodeAnalysis.DynamicDependency(\"__xmlInfo0Collections\")]\n    [global::System.Diagnostics.CodeAnalysis.DynamicDependency(global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicParameterlessConstructor, typeof(global::System.Collections.Generic.Dictionary<string, int>))]\n    private static readonly global::System.Lazy<global::CoreXml.Serialization.Metadata.XmlTypeInfo<global::LayoutModel>> __xmlInfo0 = new(() => new global::CoreXml.Serialization.Metadata.XmlTypeInfo<global::LayoutModel>(\"r\", static () => new global::LayoutModel(), new global::CoreXml.Serialization.Metadata.XmlPropertyInfo[] {new global::CoreXml.Serialization.Metadata.XmlPropertyInfo(\"space\", typeof(string), static o => ((global::LayoutModel)o).Space, static (o,v) => ((global::LayoutModel)o).Space = (string?)v!, global::CoreXml.Serialization.Metadata.XmlMemberKind.Attribute, \"http://www.w3.org/XML/1998/namespace\", false, 0, null, true, true),\nnew global::CoreXml.Serialization.Metadata.XmlPropertyInfo(\"A\", typeof(int), static o => ((global::LayoutModel)o).A, static (o,v) => ((global::LayoutModel)o).A = (int)v!, global::CoreXml.Serialization.Metadata.XmlMemberKind.Element, \"\", false, 0, null, false, false),\nnew global::CoreXml.Serialization.Metadata.XmlPropertyInfo(\"Map\", typeof(global::System.Collections.Generic.Dictionary<string, int>), static o => ((global::LayoutModel)o).Map, static (o,v) => ((global::LayoutModel)o).Map = (global::System.Collections.Generic.Dictionary<string, int>)v!, global::CoreXml.Serialization.Metadata.XmlMemberKind.Element, \"\", false, 0, null, false, false),\nnew global::CoreXml.Serialization.Metadata.XmlPropertyInfo(\"C\", typeof(global::LayoutPayload), static o => ((global::LayoutModel)o).C, static (o,v) => ((global::LayoutModel)o).C = (global::LayoutPayload)v!, global::CoreXml.Serialization.Metadata.XmlMemberKind.Element, \"\", false, 0, null, false, false),\n}, \"\"));\n    public global::CoreXml.Serialization.Metadata.XmlTypeInfo<global::LayoutModel> LayoutModel => __xmlInfo0.Value;\n    private static void __xmlInfo0Collections()\n    {\n        new global::System.Collections.Generic.Dictionary<string, int>();\n    }\n    private static readonly global::System.Lazy<global::CoreXml.Serialization.Metadata.XmlTypeInfo<global::LayoutPayload>> __xmlInfo1 = new(() => new global::CoreXml.Serialization.Metadata.XmlTypeInfo<global::LayoutPayload>(\"LayoutPayload\", static () => new global::LayoutPayload(), new global::CoreXml.Serialization.Metadata.XmlPropertyInfo[] {new global::CoreXml.Serialization.Metadata.XmlPropertyInfo(\"Value\", typeof(int), static o => ((global::LayoutPayload)o).Value, static (o,v) => ((global::LayoutPayload)o).Value = (int)v!, global::CoreXml.Serialization.Metadata.XmlMemberKind.Element, \"\", false, 0, null, false, false),\n}, \"\"));\n    public global::CoreXml.Serialization.Metadata.XmlTypeInfo<global::LayoutPayload> LayoutPayload => __xmlInfo1.Value;\n    private struct Pendingglobal_003A_003ALayoutPayload\n    {\n        public int B0;\n        public bool B0Seen;\n        public ulong Ord;\n        public int OrdN;\n    }\n    private static bool Readglobal_003A_003ALayoutPayload(ref global::CoreXml.Internal.FastXmlReader r, bool __disallowOpt, bool __ignoreCase, bool __respectNullable, bool __usePropItem, out Pendingglobal_003A_003ALayoutPayload p)\n    {\n        p = default;\n        if (r.StructuralError) return false;\n        while (true)\n        {\n            if (!r.NextTag(out var __tag))\n            {\n                if (__tag.Length == 0 || r.StructuralError) return false;\n                return true;\n            }\n            if (!r.TryResolveElementTag(__tag, out var __local, out var __ns)) return false;\n            if ((__ignoreCase ? global::CoreXml.Internal.FastXmlReader.IsNameIgnoreCase(__local, \"Value\"u8) : global::System.MemoryExtensions.SequenceEqual(__local, \"Value\"u8)) && __ns == null)\n            {\n                if (r.HasAttributes || r.IsSelfClosing || r.StructuralError) return false;\n                if (p.B0Seen) return false;\n                if (!r.TryReadInt32(out var __sv)) return false;\n                p.B0 = __sv;\n                p.Ord |= ((ulong)0 << (p.OrdN * 4)); p.OrdN++;\n                p.B0Seen = true;\n                continue;\n            }\n            if (__disallowOpt || !r.TrySkipElement(__tag)) return false;\n            continue;\n        }\n    }\n    private static global::LayoutPayload Materializeglobal_003A_003ALayoutPayload(in Pendingglobal_003A_003ALayoutPayload p)\n    {\n        var m = new global::LayoutPayload();\n        for (int __k = 0; __k < p.OrdN; __k++)\n        {\n            int __slot = (int)((p.Ord >> (__k * 4)) & 0xFUL);\n            switch (__slot)\n            {\n                case 0:\n                    if (p.B0Seen) m.Value = p.B0;\n                    break;\n            }\n        }\n        return m;\n    }\n    protected override bool SupportsFastDeserialize() => true;\n    public override bool TryDeserialize(global::System.Type type, global::System.ReadOnlySpan<byte> xml, out object? value)\n    {\n        var __opts = Options;\n        if (__opts.XmlVersion != global::CoreXml.XmlVersion.Xml10 || __opts.ReferenceHandler is not null || __opts.XopResolver is not null || __opts.Converters.Count != 0 || __opts.MaxDepth != 64 || xml.Length > __opts.MaxCharactersInDocument) { value = null; return false; }\n        bool __disallowOpt = (int)__opts.UnmappedMemberHandling == 1;\n        bool __ignoreCase = __opts.PropertyNameCaseInsensitive;\n        bool __respectNullable = __opts.RespectNullableAnnotations;\n        bool __usePropItem = __opts.UseCollectionPropertyNameAsItemName;\n        if (type == typeof(global::LayoutPayload))\n        {\n            var r = new global::CoreXml.Internal.FastXmlReader(xml);\n            var __root = r.SkipRootOpenTag();\n            if (!r.TryResolveElementTag(__root, out var __rootLocal, out var __rootNs) || !global::System.MemoryExtensions.SequenceEqual(__rootLocal, \"LayoutPayload\"u8) || r.StructuralError || __rootNs != null) { value = null; return false; }\n            if (r.IsNilElement()) { value = null; return false; }\n            if (r.HasAttributes) { value = null; return false; }\n            if (r.IsSelfClosing)\n            {\n                if (!r.AtDocumentEnd()) { value = null; return false; }\n                Pendingglobal_003A_003ALayoutPayload __ep = default;\n                value = Materializeglobal_003A_003ALayoutPayload(in __ep);\n                return true;\n            }\n            if (!Readglobal_003A_003ALayoutPayload(ref r, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem, out var __p)) { value = null; return false; }\n            if (!r.AtDocumentEnd()) { value = null; return false; }\n            value = Materializeglobal_003A_003ALayoutPayload(in __p);\n            return true;\n        }\n        value = null;\n        return false;\n    }\n    private static void __ValidateScalarAttrsCore(global::CoreXml.CoreXmlReader r, bool disallowUnmapped)\n    {\n        if (!disallowUnmapped || !r.HasAttributes) return;\n        if (r.MoveToFirstAttribute())\n        {\n            do\n            {\n                string __ans = r.NamespaceURI;\n                if (string.Equals(__ans, \"http://www.w3.org/2000/xmlns/\", global::System.StringComparison.Ordinal)) continue;\n                if (string.Equals(__ans, \"http://www.w3.org/2001/XMLSchema-instance\", global::System.StringComparison.Ordinal) && string.Equals(r.LocalName, \"nil\", global::System.StringComparison.Ordinal)) continue;\n                global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unmapped XML member '\" + r.Name + \"' is disallowed.\");\n            } while (r.MoveToNextAttribute());\n            r.MoveToElement();\n        }\n    }\n    private global::LayoutPayload __ReadCore_global_003A_003ALayoutPayload(global::CoreXml.CoreXmlReader r, int __depth, bool __disallowOpt, bool __ignoreCase, bool __respectNullable, bool __usePropItem)\n    {\n        if (__depth >= 64) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"XML depth exceeds the limit of 64.\");\n        var __res = new global::LayoutPayload();\n        ulong __seen0 = 0;\n        __ValidateScalarAttrsCore(r, __disallowOpt);\n        bool __empty = r.IsEmptyElement;\n        r.ReadStartElement();\n        if (__empty) return __res;\n        var __cmp = __ignoreCase ? global::System.StringComparison.OrdinalIgnoreCase : global::System.StringComparison.Ordinal;\n        while (r.NodeType != global::CoreXml.CoreXmlNodeType.EndElement)\n        {\n            if (r.EOF || r.NodeType == global::CoreXml.CoreXmlNodeType.None) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected end of XML.\");\n            if (r.NodeType == global::CoreXml.CoreXmlNodeType.Element)\n            {\n                string __ln = r.LocalName;\n                string __ns = r.NamespaceURI;\n                if (string.Equals(__ln, \"Value\", __cmp) && string.Equals(__ns, \"\", global::System.StringComparison.Ordinal))\n                {\n                    if ((__seen0 & (1UL << 0)) != 0) global::CoreXml.Internal.CoreXmlFastHelper.ThrowDuplicateMember(r);\n                    __seen0 |= (1UL << 0);\n                    if (global::CoreXml.Internal.CoreXmlFastHelper.IsNilElement(r))\n                    {\n                        __ValidateScalarAttrsCore(r, __disallowOpt);\n                        global::CoreXml.Internal.CoreXmlFastHelper.ConsumeNilElement(r);\n                        global::CoreXml.Internal.CoreXmlFastHelper.ThrowNullCannotRepresent(r, typeof(int));\n                    }\n                    else\n                    {\n                        __ValidateScalarAttrsCore(r, __disallowOpt);\n                        __res.Value = global::CoreXml.Internal.CoreXmlFastHelper.ReadElementInt32(r);\n                    }\n                }\n                else\n                {\n                    if (__disallowOpt) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unmapped XML member '\" + r.Name + \"' is disallowed.\"); global::CoreXml.Internal.CoreXmlFastHelper.SkipBounded(r, __depth + 1, 64);\n                }\n                continue;\n            }\n            if (r.NodeType is global::CoreXml.CoreXmlNodeType.Text or global::CoreXml.CoreXmlNodeType.CDATA or global::CoreXml.CoreXmlNodeType.Whitespace or global::CoreXml.CoreXmlNodeType.SignificantWhitespace)\n            {\n                if (!global::CoreXml.Internal.CoreXmlFastHelper.IsXmlWhitespaceOrEmpty(r.Value)) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected text in an object element.\");\n            }\n            if (!r.Read()) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected end of XML.\");\n        }\n        r.ReadEndElement();\n        return __res;\n    }\n    public override bool TryDeserialize(global::System.Type type, global::CoreXml.CoreXmlReader reader, out object? value)\n    {\n        global::System.ArgumentNullException.ThrowIfNull(reader);\n        if (Options.XmlVersion != global::CoreXml.XmlVersion.Xml10 || Options.ReferenceHandler is not null || Options.XopResolver is not null || Options.UseXsiTypeDiscriminator || Options.TypeDiscriminatorAttribute is not null || reader.XopResolver is not null || Options.Converters.Count != 0 || Options.MaxDepth != 64 || reader.NodeType != global::CoreXml.CoreXmlNodeType.Element) { value = null; return false; }\n        bool __disallowOpt = (int)Options.UnmappedMemberHandling == 1;\n        bool __ignoreCase = Options.PropertyNameCaseInsensitive;\n        bool __respectNullable = Options.RespectNullableAnnotations;\n        bool __usePropItem = Options.UseCollectionPropertyNameAsItemName;\n        if (type == typeof(global::LayoutPayload))\n        {\n            if (!string.Equals(reader.LocalName, \"LayoutPayload\", global::System.StringComparison.Ordinal) || !string.Equals(reader.NamespaceURI, \"\", global::System.StringComparison.Ordinal)) { value = null; return false; }\n            if (global::CoreXml.Internal.CoreXmlFastHelper.IsNilElement(reader)) { __ValidateScalarAttrsCore(reader, __disallowOpt); global::CoreXml.Internal.CoreXmlFastHelper.ConsumeNilElement(reader); value = null; return true; }\n            value = __ReadCore_global_003A_003ALayoutPayload(reader, 0, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem);\n            return true;\n        }\n        value = null;\n        return false;\n    }\n    private static void AppendEscaped(ref global::CoreXml.Internal.FastUtf8Buffer sb, string? value)\n    {\n        if (value is null) return;\n        global::CoreXml.Internal.FastXmlEscape.WriteValidatedText(ref sb, value);\n    }\n    private void AppendLayout(ref global::CoreXml.Internal.FastUtf8Buffer sb, int depth)\n    {\n        if (Options.IndentSize == 0 || depth == 0) { sb.WriteNewLine(Options.NewLine); return; }\n        sb.WriteNewLineAndIndent(Options.NewLine, Options.IndentCharacter, depth * Options.IndentSize);\n    }\n    private void Serializeglobal_003A_003ALayoutPayload(ref global::CoreXml.Internal.FastUtf8Buffer sb, global::LayoutPayload o, int depth, bool ignoreNull, bool ignoreDefault)\n    {\n        global::System.Object? __ident = o;\n        if (__ident is not null && __ident.GetType() != typeof(global::LayoutPayload)) global::CoreXml.Internal.XmlThrowHelper.ThrowPolymorphismNotSupported();\n        bool __wrote = false;\n        var __m0 = o.Value;\n        if (!ignoreDefault || __m0 != 0)\n        {\n            if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);\n            sb.Write(\"<Value>\"u8);\n            sb.WriteFormat(__m0);\n            sb.Write(\"</Value>\"u8);\n            __wrote = true;\n        }\n        if (Options.WriteIndented && __wrote) AppendLayout(ref sb, depth);\n    }\n    private bool __TrySerializeCore(global::System.Type type, global::System.Object? value, ref global::CoreXml.Internal.FastUtf8Buffer sb)\n    {\n        if (Options.XmlVersion != global::CoreXml.XmlVersion.Xml10 || Options.ReferenceHandler is not null || Options.XopResolver is not null || Options.Namespaces is { Count: > 0 } || Options.Converters.Count != 0 || ((int)Options.DefaultIgnoreCondition != 0 && (int)Options.DefaultIgnoreCondition != 2 && (int)Options.DefaultIgnoreCondition != 3) || Options.MaxDepth != 64) return false;\n        bool __ignoreNull = Options.IgnoreNullValues || (int)Options.DefaultIgnoreCondition != 0;\n        bool __ignoreDefault = (int)Options.DefaultIgnoreCondition == 2;\n        if (type == typeof(global::LayoutPayload))\n        {\n            var __v = value as global::LayoutPayload;\n            if (__v is null || ((global::System.Object)__v).GetType() != typeof(global::LayoutPayload)) return false;\n            sb.Write(\"<LayoutPayload>\"u8);\n            int __bodyC = sb.Length;\n            Serializeglobal_003A_003ALayoutPayload(ref sb, __v, 0, __ignoreNull, __ignoreDefault);\n            if (sb.Length > __bodyC) sb.Write(\"</LayoutPayload>\"u8);\n            else { sb.Length = __bodyC - 1; sb.Write(\" />\"u8); }\n            return true;\n        }\n        return false;\n    }\n    public override bool TrySerialize(global::System.Type type, global::System.Object? value, out byte[]? bytes)\n    {\n        global::CoreXml.Internal.StackBuffer512<byte> __init = default;\n        var sb = new global::CoreXml.Internal.FastUtf8Buffer(__init.AsSpan(), zeroInitialBufferOnDispose: true);\n        try\n        {\n            if (!__TrySerializeCore(type, value, ref sb)) { bytes = null; return false; }\n            bytes = sb.ToArray();\n            return true;\n        }\n        finally\n        {\n            sb.Dispose();\n        }\n    }\n    public override bool TrySerialize(global::System.Type type, global::System.Object? value, global::System.Buffers.IBufferWriter<byte> destination)\n    {\n        global::System.ArgumentNullException.ThrowIfNull(destination);\n        global::CoreXml.Internal.StackBuffer512<byte> __init = default;\n        var sb = new global::CoreXml.Internal.FastUtf8Buffer(__init.AsSpan(), zeroInitialBufferOnDispose: true);\n        try\n        {\n            if (!__TrySerializeCore(type, value, ref sb)) return false;\n            sb.CopyTo(destination);\n            return true;\n        }\n        finally\n        {\n            sb.Dispose();\n        }\n    }\n    public override bool TrySerialize(global::System.Type type, global::System.Object? value, global::System.IO.Stream destination)\n    {\n        global::System.ArgumentNullException.ThrowIfNull(destination);\n        global::CoreXml.Internal.StackBuffer512<byte> __init = default;\n        var sb = new global::CoreXml.Internal.FastUtf8Buffer(__init.AsSpan(), zeroInitialBufferOnDispose: true);\n        try\n        {\n            if (!__TrySerializeCore(type, value, ref sb)) return false;\n            destination.Write(sb.WrittenSpan);\n            return true;\n        }\n        finally\n        {\n            sb.Dispose();\n        }\n    }\n    public override bool TrySerializeToString(global::System.Type type, global::System.Object? value, out string? xml)\n    {\n        global::CoreXml.Internal.StackBuffer512<byte> __init = default;\n        var sb = new global::CoreXml.Internal.FastUtf8Buffer(__init.AsSpan(), zeroInitialBufferOnDispose: true);\n        try\n        {\n            if (!__TrySerializeCore(type, value, ref sb)) { xml = null; return false; }\n            xml = sb.ToUtf16String();\n            return true;\n        }\n        finally\n        {\n            sb.Dispose();\n        }\n    }\n    private void __WriteCore_global_003A_003ALayoutPayload(global::CoreXml.CoreXmlWriter w, global::LayoutPayload v, int __depth, bool ignoreNull, bool ignoreDefault)\n    {\n        var __s1 = v.Value;\n        if (!ignoreDefault || __s1 != 0)\n        {\n            global::CoreXml.Internal.CoreXmlFastHelper.WriteInt32Element(w, \"Value\", \"\", __s1);\n        }\n    }\n    public override bool TrySerialize(global::System.Type type, global::System.Object? value, global::CoreXml.CoreXmlWriter writer)\n    {\n        global::System.ArgumentNullException.ThrowIfNull(writer);\n        if (Options.XmlVersion != global::CoreXml.XmlVersion.Xml10 || Options.ReferenceHandler is not null || Options.XopResolver is not null || Options.Namespaces is { Count: > 0 } || writer.XopResolver is not null || Options.WriteIndented || Options.Converters.Count != 0 || ((int)Options.DefaultIgnoreCondition != 0 && (int)Options.DefaultIgnoreCondition != 2 && (int)Options.DefaultIgnoreCondition != 3) || Options.MaxDepth != 64) return false;\n        bool __ignoreNull = Options.IgnoreNullValues || (int)Options.DefaultIgnoreCondition != 0;\n        bool __ignoreDefault = (int)Options.DefaultIgnoreCondition == 2;\n        if (type == typeof(global::LayoutPayload))\n        {\n            var __v = value as global::LayoutPayload;\n            if (__v is null || ((global::System.Object)__v).GetType() != typeof(global::LayoutPayload)) return false;\n            writer.WriteStartElement(\"LayoutPayload\", \"\");\n            __WriteCore_global_003A_003ALayoutPayload(writer, __v, 0, __ignoreNull, __ignoreDefault);\n            writer.WriteEndElement();\n            return true;\n        }\n        return false;\n    }\n    public override bool TrySerializeAsync(global::System.Type type, global::System.Object? value, global::System.IO.Pipelines.PipeWriter destination, global::System.Threading.CancellationToken cancellationToken, out global::System.Threading.Tasks.Task? task)\n    {\n        global::System.ArgumentNullException.ThrowIfNull(destination);\n        if (Options.XmlVersion != global::CoreXml.XmlVersion.Xml10 || Options.ReferenceHandler is not null || Options.XopResolver is not null || Options.Namespaces is { Count: > 0 } || Options.IgnoreReferenceCycles || Options.Converters.Count != 0 || ((int)Options.DefaultIgnoreCondition != 0 && (int)Options.DefaultIgnoreCondition != 2 && (int)Options.DefaultIgnoreCondition != 3) || Options.MaxDepth != 64) { task = null; return false; }\n        if (type == typeof(global::LayoutPayload))\n        {\n            var __v = value as global::LayoutPayload;\n            if (__v is null || ((global::System.Object)__v).GetType() != typeof(global::LayoutPayload)) { task = null; return false; }\n            if (!Options.WriteIndented && Options.DefaultBufferSize >= 4096)\n            {\n                if (cancellationToken.IsCancellationRequested)\n                {\n                    task = global::System.Threading.Tasks.Task.FromCanceled(cancellationToken);\n                    return true;\n                }\n                try\n                {\n                    if (TrySerialize(type, value, destination))\n                    {\n                        task = global::CoreXml.Internal.PipeStreamingHelper.FlushFinalTask(destination, cancellationToken);\n                        return true;\n                    }\n                }\n                catch (global::System.OperationCanceledException __oce)\n                {\n                    task = global::System.Threading.Tasks.Task.FromCanceled(__oce.CancellationToken.IsCancellationRequested ? __oce.CancellationToken : (cancellationToken.IsCancellationRequested ? cancellationToken : new global::System.Threading.CancellationToken(true)));\n                    return true;\n                }\n                catch (global::System.Exception __ex)\n                {\n                    task = global::System.Threading.Tasks.Task.FromException(__ex);\n                    return true;\n                }\n            }\n            task = null;\n            return false;\n        }\n        task = null;\n        return false;\n    }\n    public override global::CoreXml.Serialization.Metadata.XmlTypeInfo? GetTypeInfo(global::System.Type type)\n    {\n        if (type == typeof(global::LayoutModel)) return __xmlInfo0.Value;\n        if (type == typeof(global::LayoutPayload)) return __xmlInfo1.Value;\n        return null;\n    }\n}\n";
    private const string OldGeneratedMetadata = "// <auto-generated/>\n#nullable enable\npartial class LayoutContext\n{\n    public LayoutContext() { }\n    /// <summary>Binds and freezes supplied options; null uses lazy defaults. Does not call a user zero-argument constructor.</summary>\n    public LayoutContext(global::CoreXml.XmlSerializerOptions? options) : base(options) { }\n    protected override global::CoreXml.XmlSerializerOptions? CreateGeneratedOptions() => new global::CoreXml.XmlSerializerOptions { WriteIndented = true };\n    // No initializer: a user partial static initializer may access Default first.\n    private static global::System.Lazy<global::LayoutContext>? __xmlInfoDefault;\n    public static global::LayoutContext Default => global::System.Threading.LazyInitializer.EnsureInitialized(ref __xmlInfoDefault, static () => new global::System.Lazy<global::LayoutContext>(static () => new global::LayoutContext())).Value;\n    [global::System.Diagnostics.CodeAnalysis.DynamicDependency(\"__xmlInfo0Collections\")]\n    [global::System.Diagnostics.CodeAnalysis.DynamicDependency(global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicParameterlessConstructor, typeof(global::System.Collections.Generic.Dictionary<string, int>))]\n    private static readonly global::System.Lazy<global::CoreXml.Serialization.Metadata.XmlTypeInfo<global::LayoutModel>> __xmlInfo0 = new(() => new global::CoreXml.Serialization.Metadata.XmlTypeInfo<global::LayoutModel>(\"r\", static () => new global::LayoutModel(), new global::CoreXml.Serialization.Metadata.XmlPropertyInfo[] {new global::CoreXml.Serialization.Metadata.XmlPropertyInfo(\"space\", typeof(string), static o => ((global::LayoutModel)o).Space, static (o,v) => ((global::LayoutModel)o).Space = (string?)v!, global::CoreXml.Serialization.Metadata.XmlMemberKind.Attribute, \"http://www.w3.org/XML/1998/namespace\", false, 0, null, true, true),\nnew global::CoreXml.Serialization.Metadata.XmlPropertyInfo(\"A\", typeof(int), static o => ((global::LayoutModel)o).A, static (o,v) => ((global::LayoutModel)o).A = (int)v!, global::CoreXml.Serialization.Metadata.XmlMemberKind.Element, \"\", false, 0, null, false, false),\nnew global::CoreXml.Serialization.Metadata.XmlPropertyInfo(\"Map\", typeof(global::System.Collections.Generic.Dictionary<string, int>), static o => ((global::LayoutModel)o).Map, static (o,v) => ((global::LayoutModel)o).Map = (global::System.Collections.Generic.Dictionary<string, int>)v!, global::CoreXml.Serialization.Metadata.XmlMemberKind.Element, \"\", false, 0, null, false, false),\nnew global::CoreXml.Serialization.Metadata.XmlPropertyInfo(\"C\", typeof(global::LayoutPayload), static o => ((global::LayoutModel)o).C, static (o,v) => ((global::LayoutModel)o).C = (global::LayoutPayload)v!, global::CoreXml.Serialization.Metadata.XmlMemberKind.Element, \"\", false, 0, null, false, false),\n}, \"\"));\n    public global::CoreXml.Serialization.Metadata.XmlTypeInfo<global::LayoutModel> LayoutModel => __xmlInfo0.Value;\n    private static void __xmlInfo0Collections()\n    {\n        new global::System.Collections.Generic.Dictionary<string, int>();\n    }\n    private static readonly global::System.Lazy<global::CoreXml.Serialization.Metadata.XmlTypeInfo<global::LayoutPayload>> __xmlInfo1 = new(() => new global::CoreXml.Serialization.Metadata.XmlTypeInfo<global::LayoutPayload>(\"LayoutPayload\", static () => new global::LayoutPayload(), new global::CoreXml.Serialization.Metadata.XmlPropertyInfo[] {new global::CoreXml.Serialization.Metadata.XmlPropertyInfo(\"Value\", typeof(int), static o => ((global::LayoutPayload)o).Value, static (o,v) => ((global::LayoutPayload)o).Value = (int)v!, global::CoreXml.Serialization.Metadata.XmlMemberKind.Element, \"\", false, 0, null, false, false),\n}, \"\"));\n    public global::CoreXml.Serialization.Metadata.XmlTypeInfo<global::LayoutPayload> LayoutPayload => __xmlInfo1.Value;\n    public override global::CoreXml.Serialization.Metadata.XmlTypeInfo? GetTypeInfo(global::System.Type type)\n    {\n        if (type == typeof(global::LayoutModel)) return __xmlInfo0.Value;\n        if (type == typeof(global::LayoutPayload)) return __xmlInfo1.Value;\n        return null;\n    }\n}\n";

    [Test]
    public void Omitted_controls_preserve_the_entire_old_generated_file_bytes_in_both_modes()
    {
        EmittedImage models = Emit(Input([Models]));
        foreach (bool imported in new[] { false, true }) foreach (string mode in new[] { "Default", "Metadata" })
        {
            var (output, run) = Generate(Input(imported ? [Registration(mode)] : [Models, Registration(mode)], imported ? Refs.Append(models.ToReference()) : Refs)); run.Diagnostics.ShouldBeEmpty();
            byte[] actual = Encoding.UTF8.GetBytes(run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString());
            string expected = string.Equals(mode, "Metadata", StringComparison.Ordinal) ? OldGeneratedMetadata : OldGenerated;
            actual.ShouldBe(Encoding.UTF8.GetBytes(expected)); EmittedImage image = Emit(output);
            var load = new AssemblyLoadContext("format-omitted", true);
            try
            {
                if (imported) Load(load, models);
                var assembly = Load(load, image); var type = assembly.GetType("LayoutContext", true)!;
                foreach (object?[] args in new object?[][] { [], [null] })
                {
                    var owner = (XmlSerializerContext)Activator.CreateInstance(type, args)!;
                    owner.Options.WriteIndented.ShouldBeTrue(); owner.Options.IndentCharacter.ShouldBe(' '); owner.Options.IndentSize.ShouldBe(2); owner.Options.NewLine.ShouldBe(Environment.NewLine);
                }
            }
            finally { load.Unload(); }
        }
    }

    private static string DirectoryFor(string name)
    {
        string root = Environment.GetEnvironmentVariable("STX_XML_TEST_IMAGE_ROOT") ?? throw new InvalidOperationException("Set STX_XML_TEST_IMAGE_ROOT to a fresh exclusive artifact root.");
        string dir = Path.Combine(root, name + "-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir); return dir;
    }
    private readonly record struct EmittedImage(byte[] PeBytes, byte[] PdbBytes, string? Path)
    {
        public MetadataReference ToReference(MetadataReferenceProperties properties = default) =>
            Path is not null ? MetadataReference.CreateFromFile(Path, properties) : MetadataReference.CreateFromImage(PeBytes, properties);
    }
    private static string Hash(string path) => RoslynTestReferences.GetCachedSha256(path);
    private static void Sources(Compilation compilation, string dir)
    {
        foreach (var pair in compilation.SyntaxTrees.Select((tree, i) => (tree, i)))
            File.WriteAllText(Path.Combine(dir, "source-" + pair.i + ".cs"), pair.tree.ToString(), new UTF8Encoding(false));
        var options = (CSharpCompilationOptions)compilation.Options;
        File.WriteAllText(Path.Combine(dir, "compiler-inputs.json"), JsonSerializer.Serialize(new {
            compilation.AssemblyName, Language = "CSharp", Pdb = "PortablePdb",
            Options = new { options.OutputKind, options.ModuleName, options.MainTypeName, options.ScriptClassName, Usings = options.Usings.ToArray(),
                options.OptimizationLevel, options.CheckOverflow, options.AllowUnsafe, options.Platform, options.GeneralDiagnosticOption, options.WarningLevel,
                options.ConcurrentBuild, options.Deterministic, options.ReportSuppressedDiagnostics, options.MetadataImportOptions, options.NullableContextOptions,
                SpecificDiagnosticOptions = options.SpecificDiagnosticOptions.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal),
                options.CryptoKeyContainer, options.CryptoKeyFile, CryptoPublicKey = options.CryptoPublicKey.IsDefault ? Array.Empty<byte>() : options.CryptoPublicKey.ToArray(), options.DelaySign, options.PublicSign,
                AssemblyIdentityComparer = options.AssemblyIdentityComparer.GetType().AssemblyQualifiedName,
                MetadataReferenceResolver = options.MetadataReferenceResolver?.GetType().AssemblyQualifiedName,
                SourceReferenceResolver = options.SourceReferenceResolver?.GetType().AssemblyQualifiedName,
                XmlReferenceResolver = options.XmlReferenceResolver?.GetType().AssemblyQualifiedName,
                StrongNameProvider = options.StrongNameProvider?.GetType().AssemblyQualifiedName },
            References = compilation.References.Select(r => new { r.Display, Aliases = r.Properties.Aliases.ToArray(), r.Properties.EmbedInteropTypes,
                Sha256 = r.Display is { } path && File.Exists(path) ? Hash(path) : throw new InvalidOperationException("Only retained file references are allowed.") }).ToArray(),
            Producers = new[] { typeof(XmlPropertyInfo).Assembly.Location, typeof(XmlSerializerGenerator).Assembly.Location, typeof(CSharpCompilation).Assembly.Location, typeof(Compilation).Assembly.Location, typeof(FormattingOptionsGenerationTests).Assembly.Location, typeof(object).Assembly.Location }
                .Select(p => new { Path = p, Sha256 = Hash(p) }).ToArray(),
            ParseOptions = compilation.SyntaxTrees.Select(t => new { t.FilePath, Encoding = t.Encoding?.WebName,
                LanguageVersion = ((CSharpParseOptions)t.Options).LanguageVersion.ToString(), t.Options.Kind, t.Options.DocumentationMode,
                Symbols = ((CSharpParseOptions)t.Options).PreprocessorSymbolNames.ToArray() }).ToArray()
        }, s_indentedJson));
        File.WriteAllText(Path.Combine(dir, "input-diagnostics.txt"), string.Join("\n", compilation.GetDiagnostics()));
    }
    private static (Compilation Output, GeneratorDriverRunResult Run) Generate(Compilation input)
    {
        string? dir = RoslynTestHarness.ArchiveImagesEnabled ? DirectoryFor(input.AssemblyName! + "-generator") : null;
        if (dir is not null) Sources(input, dir);
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
        try
        {
            driver = driver.RunGeneratorsAndUpdateCompilation(input, out var output, out var diagnostics); var run = driver.GetRunResult();
            if (dir is not null)
            {
                foreach (var source in run.Results.SelectMany(r => r.GeneratedSources))
                    File.WriteAllText(Path.Combine(dir, source.HintName), source.SourceText.ToString(), new UTF8Encoding(false));
                File.WriteAllText(Path.Combine(dir, "generator-diagnostics.txt"), string.Join("\n", run.Diagnostics.Concat(diagnostics)));
                File.WriteAllText(Path.Combine(dir, "compiler-diagnostics.txt"), string.Join("\n", output.GetDiagnostics()));
                File.WriteAllText(Path.Combine(dir, "generator-exceptions.txt"), string.Join("\n", run.Results.Select(r => r.Exception?.ToString())));
            }
            run.Results.ShouldHaveSingleItem().Exception.ShouldBeNull(); return (output, run);
        }
        catch (Exception error) { if (dir is not null) File.WriteAllText(Path.Combine(dir, "failure.txt"), error.ToString()); throw; }
    }
    private static EmittedImage Emit(Compilation compilation, bool success = true)
    {
        if (!RoslynTestHarness.ArchiveImagesEnabled)
        {
            using var pe = new MemoryStream();
            using var pdb = new MemoryStream();
            EmitResult memResult = compilation.Emit(pe, pdb, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb));
            memResult.Success.ShouldBe(success);
            if (success) memResult.Diagnostics.Any(d => d.Severity >= DiagnosticSeverity.Warning).ShouldBeFalse();
            return new EmittedImage(pe.ToArray(), pdb.ToArray(), Path: null);
        }
        string dir = DirectoryFor(compilation.AssemblyName! + "-emit"); Sources(compilation, dir);
        string path = Path.Combine(dir, compilation.AssemblyName + ".dll");
        EmitResult result;
        using (var pe = new FileStream(path, FileMode.CreateNew))
        using (var pdb = new FileStream(Path.ChangeExtension(path, ".pdb"), FileMode.CreateNew))
            result = compilation.Emit(pe, pdb, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb));
        File.WriteAllText(Path.Combine(dir, "diagnostics.txt"), string.Join("\n", result.Diagnostics));
        result.Success.ShouldBe(success);
        if (success) result.Diagnostics.Any(d => d.Severity >= DiagnosticSeverity.Warning).ShouldBeFalse();
        return new EmittedImage([], [], path); // No metadata reference, load or invocation precedes closed source/generated-text/PE/PDB files.
    }
    private static Assembly Load(AssemblyLoadContext load, EmittedImage image)
    {
        if (image.Path is not null)
        {
            using var pe = File.OpenRead(image.Path); using var pdb = File.OpenRead(Path.ChangeExtension(image.Path, ".pdb")); return load.LoadFromStream(pe, pdb);
        }
        using var peMem = new MemoryStream(image.PeBytes, writable: false);
        using var pdbMem = new MemoryStream(image.PdbBytes, writable: false);
        return load.LoadFromStream(peMem, pdbMem);
    }
    private sealed class PayloadConverter(Type payload) : XmlConverter
    {
        public int Writes; public readonly List<XmlSerializerOptions> Options = [];
        public override Type Type => payload;
        internal override object? ReadCore(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) => throw new NotSupportedException();
        internal override bool IsDefaultValue(object value) => throw new Exception("Unexpected default comparison");
        internal override void WriteCore(global::CoreXml.CoreXmlWriter writer, object value, XmlSerializerOptions options)
        {
            Writes++; Options.Add(options); writer.Settings!.Indent.ShouldBeFalse();
            writer.WriteStartElement("e"); writer.WriteEndElement(); writer.WriteString("tail");
        }
    }
}
