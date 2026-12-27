using System.Runtime.Loader;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using CoreXml.SourceGeneration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using XmlSerializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public class GeneratorBindingTests
{
    private static readonly PortableExecutableReference Core = ((PortableExecutableReference)CoreXml.TestSupport.RoslynTestReferences.GetCachedFileReference(typeof(XmlSerializerContext).Assembly.Location))
        .WithAliases(["global", "xml"]);
    private static readonly System.Collections.Immutable.ImmutableArray<MetadataReference> References = CoreXml.TestSupport.RoslynTestReferences.WithCore(Core);
    private const string Header = "extern alias xml;using XS=xml::CoreXml.Serialization;";
    private const string Zero = "public class Model{public int Value{get;set;}}";
    private const string Argument = "public class Model(int value){public int Value{get;}=value;}";
    private const string Empty = "public class Model{}";
    private const string Good = "[XS.XmlSerializable(typeof(GoodModel))]public partial class Good():XS.XmlSerializerContext{}public class GoodModel{public int Value{get;set;}}";

    [Test]
    public void Ordinary_empty_and_argument_roots_require_global_Core_but_genuine_aliases_still_execute()
    {
        foreach (bool metadata in new[] { false, true })
            foreach (string model in new[] { Zero, Empty, Argument })
            {
                Reject(Header + model + Context(metadata), WithCore(Core.WithAliases(["xml"])), "CXMLG002");
                Execute(Header + model + Context(metadata));
                Execute("using XS=global::CoreXml.Serialization;" + model + Context(metadata), WithCore(Core.WithAliases(["global"])));
            }
    }

    [Test]
    public void Imported_roots_and_property_declaring_types_require_the_actual_global_identity()
    {
        foreach (bool metadata in new[] { false, true })
        {
            foreach (string model in new[] { Zero, Argument })
            {
                byte[] image = Foreign(model);
                var reference = MetadataReference.CreateFromImage(image, MetadataReferenceProperties.Assembly.WithAliases(["models"]));
                string source = "extern alias models;" + Header + Context(metadata, target: "models::Model");
                Reject(source, References.Append(reference), "CXMLG002");
                Reject("extern alias models;" + Header + Zero + Context(metadata, target: "models::Model"), References.Append(reference), "CXMLG002");
                Execute(source, References.Append(reference.WithAliases(["global", "models"])), image);
            }
            byte[] parent = Foreign("public class B{public int Value{get;set;}}");
            var inherited = MetadataReference.CreateFromImage(parent, MetadataReferenceProperties.Assembly.WithAliases(["models"]));
            string derived = "extern alias models;" + Header + "public class Model:models::B{}" + Context(metadata);
            Reject(derived, References.Append(inherited), "CXMLG002");
            Execute(derived, References.Append(inherited.WithAliases(["global", "models"])), parent);
        }
    }

    [Test]
    public void Core_metadata_names_reject_source_hiders_and_PE_ambiguity_without_rejecting_unused_member_kind()
    {
        string[] hiders = [
            "namespace CoreXml.Serialization.Metadata{public class XmlTypeInfo<T>{}}",
            "namespace CoreXml.Serialization.Metadata{public class XmlTypeInfo{}}",
            "namespace CoreXml.Serialization.Metadata{public class XmlPropertyInfo{}}",
            "namespace CoreXml.Serialization.Metadata{public enum XmlMemberKind{Element,Attribute,Text}}"
        ];
        foreach (bool metadata in new[] { false, true })
            foreach (string hider in hiders)
            {
                byte[] image = Foreign(hider);
                var reference = MetadataReference.CreateFromImage(image);
                foreach (string model in new[] { Zero, Argument })
                {
                    Reject(Header + model + hider + Context(metadata), References, "CXMLG002");
                    Reject(Header + model + Context(metadata), References.Append(reference), "CXMLG002");
                    Execute(Header + model + Context(metadata), References.Append(reference.WithAliases(["foreign"])));
                }
            }
        const string kind = "namespace CoreXml.Serialization.Metadata{public enum XmlMemberKind{Element,Attribute,Text}}";
        foreach (bool metadata in new[] { false, true })
        {
            Execute(Header + Empty + kind + Context(metadata));
            Execute(Header + Empty + Context(metadata), References.Append(MetadataReference.CreateFromImage(Foreign(kind))));
            Mixed(Header + Zero + kind + Context(metadata) + "[XS.XmlSerializable(typeof(EmptyModel))]public partial class Good():XS.XmlSerializerContext{}public class EmptyModel{}", "CXMLG002");
        }
    }

    [Test]
    public void Options_and_policy_globals_are_checked_only_when_the_affected_context_or_model_emits_them()
    {
        const string options = "namespace CoreXml{public class XmlSerializerOptions{}}";
        const string policy = "namespace CoreXml{public enum XmlUnmappedMemberHandling{Skip,Disallow}}";
        foreach (bool metadata in new[] { false, true })
            foreach (bool pe in new[] { false, true })
            {
                var refs = pe ? References.Append(MetadataReference.CreateFromImage(Foreign(options))) : References;
                string hider = pe ? "" : options;
                Reject(Header + Zero + hider + Context(metadata), refs, "CXMLG001");
                Execute(Header + Zero + hider + Context(metadata, primary: true), refs);
                Reject(Header + Zero + hider + Context(metadata, primary: true, settings: ",WriteIndented=true"), refs, "CXMLG001");
                Mixed(Header + Zero + hider + Context(metadata) + Good, "CXMLG001", refs);
                string own = "[XS.XmlSerializable(typeof(Model))]public partial class C:XS.XmlSerializerContext{public C(){}public C(xml::CoreXml.XmlSerializerOptions options):base(options){}}";
                Execute(Header + Zero + hider + own, refs);

                refs = pe ? References.Append(MetadataReference.CreateFromImage(Foreign(policy))) : References;
                hider = pe ? "" : policy;
                Execute(Header + Zero + hider + Context(metadata), refs);
                string setting = ",UnmappedMemberHandling=xml::CoreXml.XmlUnmappedMemberHandling.Skip";
                Reject(Header + Zero + hider + Context(metadata, primary: true, settings: setting), refs, "CXMLG001");
                Mixed(Header + Zero + hider + Context(metadata, primary: true, settings: setting) + Good, "CXMLG001", refs);
                Reject(Header + "[XS.XmlUnmappedMemberHandling(xml::CoreXml.XmlUnmappedMemberHandling.Skip)]" + Zero + hider + Context(metadata), refs, "CXMLG002");
            }
    }

    [Test]
    public void Every_emitted_lifecycle_cast_requires_the_genuine_Core_interface_for_both_creation_profiles()
    {
        foreach (bool metadata in new[] { false, true })
            foreach (string phase in new[] { "Serializing", "Serialized", "Deserializing", "Deserialized" })
            {
                string hider = "namespace CoreXml.Serialization{public interface IXmlOn" + phase + "{void On" + phase + "();}}";
                var reference = MetadataReference.CreateFromImage(Foreign(hider));
                foreach (bool argument in new[] { false, true })
                {
                    string model = "public class Model" + (argument ? "(int value)" : "") + ":xml::CoreXml.Serialization.IXmlOn" + phase +
                        "{public static int Calls;public int Value{get;" + (argument ? "}=value;" : "set;}") + "public void On" + phase + "(){Calls++;}}";
                    Reject(Header + model + hider + Context(metadata), References, "CXMLG002");
                    Reject(Header + model + Context(metadata), References.Append(reference), "CXMLG002");
                    Execute(Header + model + Context(metadata));
                    Execute(Header + model + Context(metadata), References.Append(reference.WithAliases(["foreign"])));
                    Mixed(Header + model + hider + Context(metadata) + Good, "CXMLG002");
                }
                Execute(Header + Zero + hider + Context(metadata));
                Execute(Header + Zero + Context(metadata), References.Append(reference));
            }
    }

    [Test]
    public void Changing_reference_aliases_rechecks_common_bindings_and_restores_identical_healthy_source()
    {
        foreach (bool metadata in new[] { false, true })
        {
            GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
            string source = Header + Zero + Context(metadata);
            string? first = null;
            foreach (bool hidden in new[] { false, true, false })
            {
                var input = Input(source, hidden ? WithCore(Core.WithAliases(["xml"])) : References);
                driver = driver.RunGeneratorsAndUpdateCompilation(input, out var output, out _);
                var run = driver.GetRunResult();
                run.Results.ShouldHaveSingleItem().Exception.ShouldBeNull();
                if (hidden)
                {
                    run.Diagnostics.ShouldHaveSingleItem().Id.ShouldBe("CXMLG002");
                    run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldBeEmpty();
                }
                else
                {
                    run.Diagnostics.ShouldBeEmpty();
                    string text = run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString();
                    if (first is null) first = text; else text.ShouldBe(first);
                    Emit(output);
                }
            }
            Execute(source);
        }
    }

    private static string Context(bool metadata, bool primary = false, string target = "Model", string settings = "") =>
        "[XS.XmlSourceGenerationOptions(GenerationMode=XS.XmlSourceGenerationMode." + (metadata ? "Metadata" : "Default") + settings + ")][XS.XmlSerializable(typeof(" + target + "))]public partial class C" + (primary ? "()" : "") + ":XS.XmlSerializerContext{}";

    private static IEnumerable<MetadataReference> WithCore(PortableExecutableReference core) => References.Where(r => r != Core).Append(core);
    private static CSharpCompilation Input(string source, IEnumerable<MetadataReference>? references = null) =>
        CSharpCompilation.Create("Binding" + Guid.NewGuid().ToString("N"), [CSharpSyntaxTree.ParseText(source)], references ?? References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

    private static (Compilation Output, GeneratorDriverRunResult Run) Generate(string source, IEnumerable<MetadataReference>? references = null)
    {
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
        driver = driver.RunGeneratorsAndUpdateCompilation(Input(source, references), out var output, out _);
        var run = driver.GetRunResult(); run.Results.ShouldHaveSingleItem().Exception.ShouldBeNull();
        return (output, run);
    }

    private static byte[] Emit(Compilation output)
    {
        using var pe = new MemoryStream(); var result = output.Emit(pe);
        result.Success.ShouldBeTrue(string.Join("\n", result.Diagnostics));
        result.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Warning).ShouldBeFalse();
        return pe.ToArray();
    }

    // Foreign hider PEs are compiler inputs only. Execute loads only explicit, controlled Model/B component images.
    private static byte[] Foreign(string source) => Emit(Input(source));

    private static void Reject(string source, IEnumerable<MetadataReference> references, string expected)
    {
        var (output, run) = Generate(source, references);
        run.Diagnostics.ShouldHaveSingleItem().Id.ShouldBe(expected);
        run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldBeEmpty();
        output.GetDiagnostics().Any(d => string.Equals(d.Id, "CS0534", StringComparison.Ordinal)).ShouldBeTrue();
        output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ShouldAllMatch(d => d.Id.ShouldBe("CS0534"));
    }

    private static void Mixed(string source, string expected, IEnumerable<MetadataReference>? references = null)
    {
        var (output, run) = Generate(source, references);
        run.Diagnostics.ShouldHaveSingleItem().Id.ShouldBe(expected);
        string text = run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString();
        text.ShouldContain("partial class Good",Shouldly.Case.Sensitive); text.ShouldNotContain("partial class C ",Shouldly.Case.Sensitive);
        output.GetDiagnostics().Any(d => string.Equals(d.Id, "CS0534", StringComparison.Ordinal)).ShouldBeTrue();
        output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ShouldAllMatch(d => d.Id.ShouldBe("CS0534"));
    }

    private static void Execute(string source, IEnumerable<MetadataReference>? references = null, params byte[][] components)
    {
        var (output, run) = Generate(source, references); run.Diagnostics.ShouldBeEmpty();
        var load = new AssemblyLoadContext("binding-check", true);
        try
        {
            var dependencies = components.Select(b => load.LoadFromStream(new MemoryStream(b))).ToArray();
            var assembly = load.LoadFromStream(new MemoryStream(Emit(output)));
            var type = assembly.GetType("Model") ?? dependencies.Select(a => a.GetType("Model")).First(t => t is not null)!;
            var owner = (XmlSerializerContext)Activator.CreateInstance(assembly.GetType("C", true)!)!;
            var info = owner.GetTypeInfo(type)!; info.Type.ShouldBeSameAs(type);
            info.Properties.ShouldAllMatch(p => p.GetType().ShouldBe(typeof(XmlPropertyInfo)));
            bool empty = type.GetProperty("Value") is null;
            var value = XmlSerializer.Deserialize(empty ? "<Model/>" : "<Model><Value>7</Value></Model>", type, owner);
            value.ShouldNotBeNull(); if (!empty) type.GetProperty("Value")!.GetValue(value).ShouldBe(7);
            XmlSerializer.Serialize(value, type, owner).ShouldContain("Model",Shouldly.Case.Sensitive);
            if (type.GetField("Calls") is { } calls) calls.GetValue(null).ShouldBe(1);
        }
        finally { load.Unload(); }
    }
}
