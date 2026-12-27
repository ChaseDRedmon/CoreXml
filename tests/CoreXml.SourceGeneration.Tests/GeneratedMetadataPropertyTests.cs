using System.Reflection;
using System.Runtime.Loader;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using CoreXml.SourceGeneration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

[NonParallelizable]
public sealed class GeneratedMetadataPropertyTests
{
    private static readonly System.Collections.Immutable.ImmutableArray<MetadataReference> References = CoreXml.TestSupport.RoslynTestReferences.Full;

    [Test]
    public void Existing_attribute_base_constructor_and_typed_metadata_factory_contracts_coexist()
    {
        var attribute = new XmlSerializableAttribute(typeof(MetadataRecord));
        attribute.Type.ShouldBe(typeof(MetadataRecord)); attribute.TypeInfoPropertyName.ShouldBeNull();
        attribute.TypeInfoPropertyName = "Entry"; attribute.TypeInfoPropertyName.ShouldBe("Entry");
        attribute.TypeInfoPropertyName = null; attribute.TypeInfoPropertyName.ShouldBeNull();
        var old = new XmlTypeInfo(typeof(MetadataRecord), "r", () => new MetadataRecord(), []);
        XmlTypeInfo typed = new XmlTypeInfo<MetadataRecord>("r", () => new MetadataRecord(), []);
        typed.Type.ShouldBe(old.Type); typed.CreateObject!().ShouldBeOfType<MetadataRecord>();
        typeof(XmlTypeInfo).GetProperties().ShouldAllMatch(p => { p.CanWrite.ShouldBeFalse(); p.GetMethod!.IsVirtual.ShouldBeFalse(); });
        typeof(XmlTypeInfo).IsSealed.ShouldBeFalse(); typeof(XmlTypeInfo<MetadataRecord>).IsSealed.ShouldBeTrue();
        new XmlTypeInfo<int>("number", () => 42, []).Type.ShouldBe(typeof(int));
        new XmlTypeInfo<int>("number", () => 42, []).CreateObject!().ShouldBe(42);
        new XmlTypeInfo<MetadataRecord>("r", null, []).CreateObject.ShouldBeNull();
        new XmlTypeInfo<MetadataRecord>("r", () => null!, []).CreateObject!().ShouldBeNull();
        new XmlTypeInfo<MetadataRecord>("r", () => new DerivedMetadataRecord(), []).CreateObject!().ShouldBeOfType<DerivedMetadataRecord>();
        ShouldlyTestExtensions.ShouldThrowExact<CoreXml.XmlProcessingException>(() => new XmlTypeInfo<MetadataRecord>("not a name", null, []));
    }

    [Test]
    public void Typed_properties_share_resolver_identity_but_not_other_context_caches()
    {
        var first = new MetadataNamedContext(); var second = new MetadataNamedContext();
        XmlTypeInfo<MetadataRecord> entry = first.Entry;
        XmlTypeInfo<MetadataChild> child = first.ChildInfo;
        first.GetTypeInfo(typeof(MetadataRecord)).ShouldBeSameAs(entry); second.Entry.ShouldBeSameAs(entry);
        first.GetTypeInfo(typeof(MetadataChild)).ShouldBeSameAs(child); second.ChildInfo.ShouldBeSameAs(child);
        var defaultContext = new MetadataDefaultContext();
        defaultContext.MetadataRecord.ShouldNotBeSameAs(entry);
        XmlTypeInfo<MetadataChild> transitive = defaultContext.MetadataChild;
        defaultContext.GetTypeInfo(typeof(MetadataChild)).ShouldBeSameAs(transitive);
        (new MetadataKeywordContext().GetTypeInfo(typeof(MetadataRecord))).ShouldBeSameAs(new MetadataKeywordContext().@event);
        entry.Type.ShouldBe(typeof(MetadataRecord)); entry.RootName.Name.ShouldBe("wire"); entry.RootName.Namespace.ShouldBe("urn:typed");
        entry.CreateObject!().ShouldBeOfType<MetadataRecord>();
    }

    [Test]
    public void Concurrent_first_publication_constructs_metadata_not_models_and_preserves_recursive_contracts()
    {
        var values = new XmlTypeInfo<MetadataConcurrentRecord>[64];
        Parallel.For(0, values.Length, i => values[i] = new MetadataConcurrentContext().MetadataConcurrentRecord);
        values.ShouldAllMatch(value => value.ShouldBeSameAs(values[0]));
        MetadataConcurrentRecord.Constructed.ShouldBe(0);
        values[0].Properties.ShouldHaveSingleItem(); values[0].Properties[0].PropertyType.ShouldBe(typeof(MetadataConcurrentRecord));
    }

    [Test]
    public void Names_do_not_change_wire_mappings_options_or_explicit_resolver_miss_behavior()
    {
        var context = new MetadataNamedContext();
        var model = new MetadataRecord { Value = 7, Child = new MetadataChild { Name = "child" } };
        var generated = new XmlSerializerOptions { TypeInfoResolver = context };
        Serializer.Serialize(model, generated).ShouldBe(Serializer.Serialize(model));
        var copy = Serializer.Deserialize<MetadataRecord>(Serializer.Serialize(model, generated), generated)!;
        copy.Value.ShouldBe(7); copy.Child!.Name.ShouldBe("child");
        var omit = new XmlSerializerOptions { TypeInfoResolver = context, IgnoreNullValues = true };
        var keep = new XmlSerializerOptions { TypeInfoResolver = context, IgnoreNullValues = false };
        Serializer.Serialize(new MetadataRecord(), omit).ShouldNotContain("nil=",Shouldly.Case.Sensitive);
        Serializer.Serialize(new MetadataRecord(), keep).ShouldContain("nil=",Shouldly.Case.Sensitive);
        context.GetTypeInfo(typeof(UnregisteredMetadataRecord)).ShouldBeNull();
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Serializer.Serialize(new UnregisteredMetadataRecord(), generated));
        var strict = new XmlSerializerOptions { TypeInfoResolver = context, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        ShouldlyTestExtensions.ShouldThrowExact<CoreXml.XmlProcessingException>(() => Serializer.Deserialize<MetadataRecord>("<wire xmlns='urn:typed'><extra/></wire>", strict));
        var converted = new XmlSerializerOptions { TypeInfoResolver = context, IgnoreNullValues = true };
        converted.Converters.Add(new OffsetIntConverter());
        string convertedXml = Serializer.Serialize(new MetadataRecord { Value = 7 }, converted);
        convertedXml.ShouldContain("<Value xmlns=\"\">107</Value>",Shouldly.Case.Sensitive);
        Serializer.Deserialize<MetadataRecord>(convertedXml, converted)!.Value.ShouldBe(7);
        string plainXml = Serializer.Serialize(new MetadataRecord { Value = 7 }, omit);
        plainXml.ShouldContain("<Value xmlns=\"\">7</Value>",Shouldly.Case.Sensitive);
        Serializer.Deserialize<MetadataRecord>(plainXml, omit)!.Value.ShouldBe(7);
        context.GetTypeInfo(typeof(MetadataRecord)).ShouldBeSameAs(context.Entry);
    }

    private sealed class OffsetIntConverter : XmlConverter<int>
    {
        public override int Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) => reader.ReadElementContentAsInt() - 100;
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => writer.WriteValue(value + 100);
    }

    [Test]
    public void Emitted_public_consumer_executes_typed_keyword_property_and_existing_serializer_path()
    {
        var (output, run) = Generate("""
            [XmlRoot("wire")] public class Model { public int Value { get; set; } }
            [XmlSerializable(typeof(Model), TypeInfoPropertyName="event")] public partial class Context : XmlSerializerContext {}
            public static class Consumer {
                public static string Run() {
                    var context = new Context(); XmlTypeInfo<Model> info = context.@event;
                    if (!object.ReferenceEquals(info, context.GetTypeInfo(typeof(Model)))) throw new Exception("identity");
                    var options = new XmlSerializerOptions { TypeInfoResolver = context };
                    return XmlSerializer.Serialize(new Model { Value = 9 }, options);
                }
            }
            """);
        Valid(output, run);
        using var bytes = new MemoryStream(); var emitted = output.Emit(bytes); emitted.Success.ShouldBeTrue(string.Join('\n', emitted.Diagnostics)); bytes.Position = 0;
        var load = new AssemblyLoadContext("stx-public-consumer-" + Guid.NewGuid().ToString("N"), isCollectible: true);
        try
        {
            var assembly = load.LoadFromStream(bytes); var method = assembly.GetType("Consumer", throwOnError: true)!.GetMethod("Run", BindingFlags.Public | BindingFlags.Static)!;
            method.Invoke(null, null).ShouldBeOfType<string>().ShouldBe("<wire><Value>9</Value></wire>");
        }
        finally { load.Unload(); }
    }
    [TestCase("Entry")] [TestCase("event")] [TestCase("record")] [TestCase("value")] [TestCase("Δεδομένα")] [TestCase("_")]
    public void Valid_logical_names_compile_as_typed_properties(string name)
    {
        var (output, run) = Generate("public class Model {}\n[XmlSerializable(typeof(Model), TypeInfoPropertyName=" + Literal(name) + ")] public partial class Context : XmlSerializerContext {}");
        Valid(output, run);
        var property = output.GetTypeByMetadataName("Context")!.GetMembers(name).OfType<IPropertySymbol>().ShouldHaveSingleItem();
        property.Type.ToDisplayString().ShouldBe("CoreXml.Serialization.Metadata.XmlTypeInfo<Model>");
    }
    [TestCase("")] [TestCase(" ")] [TestCase("a-b")] [TestCase("a:b")] [TestCase("@event")] [TestCase("\\u0061")]
    [TestCase("A\u200CB")] [TestCase("A\u200DB")] [TestCase("A\uFEFFB")] [TestCase("x; public int Injected => 1; //")]
    [TestCase("x\nInjected")] [TestCase("x\0")]
    public void Hostile_or_noncanonical_names_report_STXG003_without_emitting_context(string name)
    {
        Invalid("public class Model {}\n[XmlSerializable(typeof(Model), TypeInfoPropertyName=" + Literal(name) + ")] public partial class Context : XmlSerializerContext {}");
    }
    [TestCase("Context")] [TestCase("GetTypeInfo")] [TestCase("ToString")] [TestCase("GetType")] [TestCase("Default")]
    [TestCase("Options")] [TestCase("get_Default")] [TestCase("get_Options")] [TestCase("__xmlInfo0")] [TestCase("__xmlInfo999")]
    public void Reserved_metadata_names_are_diagnosed_instead_of_hidden_or_auto_suffixed(string name)
    {
        Invalid("public class Model {}\n[XmlSerializable(typeof(Model), TypeInfoPropertyName=" + Literal(name) + ")] public partial class Context : XmlSerializerContext {}");
    }
    [TestCase("public int Model;")]
    [TestCase("public object get_Model() => new();")]
    [TestCase("public object get_Model(int value) => new();")]
    [TestCase("private int __xmlInfo0;")]
    [TestCase("public override XmlTypeInfo? GetTypeInfo(Type type) => null;")]
    public void Existing_context_members_and_generated_getter_footprints_are_reserved_by_name(string members)
    {
        Invalid("public class Model {}\n[XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext { " + members + " }");
    }
    [TestCase(false)] [TestCase(true)]
    public void Properties_cannot_collide_with_another_generated_getter_in_either_order(bool reverse)
    {
        string a = "[XmlSerializable(typeof(Model),TypeInfoPropertyName=\"Entry\")]";
        string b = "[XmlSerializable(typeof(Other),TypeInfoPropertyName=\"get_Entry\")]";
        Invalid("public class Model {} public class Other {}\n" + (reverse ? b + a : a + b) + "public partial class Context : XmlSerializerContext {}");
    }
    [TestCase("omitted","null",false)] [TestCase("omitted","\"Model\"",false)] [TestCase("omitted","\"Entry\"",true)]
    [TestCase("null","null",false)] [TestCase("null","\"Model\"",false)]
    [TestCase("\"Entry\"","\"Entry\"",false)] [TestCase("null","\"Entry\"",true)]
    [TestCase("\"Entry\"","\"Other\"",true)]
    public void Duplicate_explicit_registrations_have_order_independent_effective_name_rules(string first, string second, bool conflict)
    {
        foreach (bool reverse in new[] { false, true })
        {
            string a = "[XmlSerializable(typeof(Model)" + (string.Equals(first, "omitted", StringComparison.Ordinal) ? "" : ",TypeInfoPropertyName=" + first) + ")]";
            string b = "[XmlSerializable(typeof(Model)" + (string.Equals(second, "omitted", StringComparison.Ordinal) ? "" : ",TypeInfoPropertyName=" + second) + ")]";
            string source = "public class Model {}\n" + (reverse ? b + a : a + b) + "public partial class Context : XmlSerializerContext {}";
            if (conflict) Invalid(source);
            else
            {
                var (output, run) = Generate(source); Valid(output, run);
                var type = output.GetTypeByMetadataName("Context")!;
                var properties = type.GetMembers().OfType<IPropertySymbol>().ToArray();
                properties.Length.ShouldBe(2);
                properties.Where(p => !p.IsStatic).ShouldHaveSingleItem().Type.ToDisplayString().ShouldBe("CoreXml.Serialization.Metadata.XmlTypeInfo<Model>");
                var singleton = properties.Where(p => p.IsStatic).ShouldHaveSingleItem();
                singleton.Name.ShouldBe("Default"); SymbolEqualityComparer.Default.Equals(type, singleton.Type).ShouldBeTrue();
            }
        }
    }
    [TestCase(false)] [TestCase(true)]
    public void Explicit_child_name_wins_over_transitive_discovery_in_either_registration_order(bool reverse)
    {
        string root = "[XmlSerializable(typeof(Model))]"; string child = "[XmlSerializable(typeof(Child),TypeInfoPropertyName=\"Nested\")]";
        var (output, run) = Generate("public class Model { public Child? Child {get;set;} } public class Child {public Child? Next{get;set;}}\n" +
            (reverse ? child + root : root + child) + "public partial class Context : XmlSerializerContext {}");
        Valid(output, run); var type = output.GetTypeByMetadataName("Context")!;
        type.GetMembers("Nested").OfType<IPropertySymbol>().ShouldHaveSingleItem(); type.GetMembers("Child").ShouldBeEmpty();
    }

    [Test]
    public void Same_simple_name_models_require_explicit_disambiguation_and_do_not_change_wire_names()
    {
        const string models = "namespace A {public class Model {}} namespace B {public class Model {}}\n";
        Invalid(models + "[XmlSerializable(typeof(A.Model)),XmlSerializable(typeof(B.Model))] public partial class Context : XmlSerializerContext {}");
        var (output, run) = Generate(models + "[XmlSerializable(typeof(A.Model),TypeInfoPropertyName=\"First\"),XmlSerializable(typeof(B.Model),TypeInfoPropertyName=\"Second\")] public partial class Context : XmlSerializerContext {}");
        Valid(output, run); output.GetTypeByMetadataName("Context")!.GetMembers("First").OfType<IPropertySymbol>().ShouldHaveSingleItem();
        output.GetTypeByMetadataName("Context")!.GetMembers("Second").OfType<IPropertySymbol>().ShouldHaveSingleItem();
        string generated = run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString(); generated.ShouldContain("(\"Model\",",Shouldly.Case.Sensitive);
    }

    [Test]
    public void Invalid_context_does_not_suppress_a_valid_sibling_context()
    {
        var (_, run) = Generate("public class Model {}\n[XmlSerializable(typeof(Model),TypeInfoPropertyName=\"bad-name\")] public partial class Bad : XmlSerializerContext {}\n[XmlSerializable(typeof(Model))] public partial class Good : XmlSerializerContext {}");
        run.Diagnostics.Any(d => string.Equals(d.Id, "CXMLG003", StringComparison.Ordinal)).ShouldBeTrue();
        run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().HintName.ShouldBe("0047006F006F0064.XmlSerializer.g.cs");
    }
    [TestCase("GetTypeInfo")] [TestCase("__xmlInfo0")]
    public void Context_name_cannot_collide_with_its_generated_method_or_cache(string name)
    {
        Invalid("public class Model {}\n[XmlSerializable(typeof(Model))] public partial class " + name + " : XmlSerializerContext {}");
    }

    [Test]
    public void Metadata_property_identity_is_ordinal_and_case_sensitive()
    {
        var (output, run) = Generate("public class Model {} public class Other {}\n[XmlSerializable(typeof(Model),TypeInfoPropertyName=\"Entry\"),XmlSerializable(typeof(Other),TypeInfoPropertyName=\"entry\")] public partial class Context : XmlSerializerContext {}");
        Valid(output, run); var type = output.GetTypeByMetadataName("Context")!;
        type.GetMembers("Entry").OfType<IPropertySymbol>().ShouldHaveSingleItem(); type.GetMembers("entry").OfType<IPropertySymbol>().ShouldHaveSingleItem();
    }

    private static (Compilation Output, GeneratorDriverRunResult Run) Generate(string source)
    {
        var parse = new CSharpParseOptions(LanguageVersion.CSharp14);
        var tree = CSharpSyntaxTree.ParseText("#nullable enable\nusing System; using CoreXml; using CoreXml.Serialization; using CoreXml.Serialization.Metadata;\n" + source,
            parse, path: "MetadataPropertyConsumer.cs");
        var compilation = CSharpCompilation.Create("MetadataPropertyConsumer_" + Guid.NewGuid().ToString("N"), [tree], References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()], parseOptions: parse);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);
        return (output, driver.GetRunResult());
    }
    private static void Valid(Compilation output, GeneratorDriverRunResult run)
    {
        run.Diagnostics.ShouldBeEmpty(); output.GetDiagnostics().Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning).ShouldBeEmpty();
    }
    private static void Invalid(string source)
    {
        var (_, run) = Generate(source);
        run.Diagnostics.Any(d => string.Equals(d.Id, "CXMLG003", StringComparison.Ordinal) && d.Severity == DiagnosticSeverity.Error && d.Location.IsInSource).ShouldBeTrue();
        run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldBeEmpty();
    }
    private static string Literal(string value) => Microsoft.CodeAnalysis.CSharp.SymbolDisplay.FormatLiteral(value, quote: true);
}

[XmlRoot("wire", Namespace = "urn:typed")]
public class MetadataRecord
{
    public int Value { get; set; }
    public string? Label { get; set; }
    public MetadataChild? Child { get; set; }
}
public class DerivedMetadataRecord : MetadataRecord;
public class MetadataChild { public string Name { get; set; } = ""; public MetadataChild? Next { get; set; } }
public class UnregisteredMetadataRecord { public int Value { get; set; } }
public class MetadataConcurrentRecord
{
    public static int Constructed;
    public MetadataConcurrentRecord() => Interlocked.Increment(ref Constructed);
    public MetadataConcurrentRecord? Next { get; set; }
}
[XmlSerializable(typeof(MetadataRecord), TypeInfoPropertyName = "Entry")]
[XmlSerializable(typeof(MetadataChild), TypeInfoPropertyName = "ChildInfo")]
public partial class MetadataNamedContext : XmlSerializerContext;
[XmlSerializable(typeof(MetadataRecord))]
public partial class MetadataDefaultContext : XmlSerializerContext;
[XmlSerializable(typeof(MetadataRecord), TypeInfoPropertyName = "event")]
public partial class MetadataKeywordContext : XmlSerializerContext;
[XmlSerializable(typeof(MetadataConcurrentRecord))]
public partial class MetadataConcurrentContext : XmlSerializerContext;
