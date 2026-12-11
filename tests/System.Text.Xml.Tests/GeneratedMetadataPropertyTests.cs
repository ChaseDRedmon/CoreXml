using System.Reflection;
using System.Runtime.Loader;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Text.Xml.SourceGeneration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class GeneratedMetadataPropertyTests
{
    private static readonly MetadataReference[] References = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
        .Split(Path.PathSeparator).Select(p => MetadataReference.CreateFromFile(p))
        .Append(MetadataReference.CreateFromFile(typeof(XmlSerializerContext).Assembly.Location)).ToArray();

    [Fact]
    public void Existing_attribute_base_constructor_and_typed_metadata_factory_contracts_coexist()
    {
        var attribute = new XmlSerializableAttribute(typeof(MetadataRecord));
        Assert.Equal(typeof(MetadataRecord), attribute.Type); Assert.Null(attribute.TypeInfoPropertyName);
        attribute.TypeInfoPropertyName = "Entry"; Assert.Equal("Entry", attribute.TypeInfoPropertyName);
        attribute.TypeInfoPropertyName = null; Assert.Null(attribute.TypeInfoPropertyName);
        var old = new XmlTypeInfo(typeof(MetadataRecord), "r", () => new MetadataRecord(), []);
        XmlTypeInfo typed = new XmlTypeInfo<MetadataRecord>("r", () => new MetadataRecord(), []);
        Assert.Equal(old.Type, typed.Type); Assert.IsType<MetadataRecord>(typed.CreateObject!());
        Assert.All(typeof(XmlTypeInfo).GetProperties(), p => { Assert.False(p.CanWrite); Assert.False(p.GetMethod!.IsVirtual); });
        Assert.False(typeof(XmlTypeInfo).IsSealed); Assert.True(typeof(XmlTypeInfo<MetadataRecord>).IsSealed);
        Assert.Equal(typeof(int), new XmlTypeInfo<int>("number", () => 42, []).Type);
        Assert.Equal(42, new XmlTypeInfo<int>("number", () => 42, []).CreateObject!());
        Assert.Null(new XmlTypeInfo<MetadataRecord>("r", null, []).CreateObject);
        Assert.Null(new XmlTypeInfo<MetadataRecord>("r", () => null!, []).CreateObject!());
        Assert.IsType<DerivedMetadataRecord>(new XmlTypeInfo<MetadataRecord>("r", () => new DerivedMetadataRecord(), []).CreateObject!());
        Assert.Throws<System.Text.Xml.XmlProcessingException>(() => new XmlTypeInfo<MetadataRecord>("not a name", null, []));
    }

    [Fact]
    public void Typed_properties_share_resolver_identity_but_not_other_context_caches()
    {
        var first = new MetadataNamedContext(); var second = new MetadataNamedContext();
        XmlTypeInfo<MetadataRecord> entry = first.Entry;
        XmlTypeInfo<MetadataChild> child = first.ChildInfo;
        Assert.Same(entry, first.GetTypeInfo(typeof(MetadataRecord))); Assert.Same(entry, second.Entry);
        Assert.Same(child, first.GetTypeInfo(typeof(MetadataChild))); Assert.Same(child, second.ChildInfo);
        var defaultContext = new MetadataDefaultContext();
        Assert.NotSame(entry, defaultContext.MetadataRecord);
        XmlTypeInfo<MetadataChild> transitive = defaultContext.MetadataChild;
        Assert.Same(transitive, defaultContext.GetTypeInfo(typeof(MetadataChild)));
        Assert.Same(new MetadataKeywordContext().@event, new MetadataKeywordContext().GetTypeInfo(typeof(MetadataRecord)));
        Assert.Equal(typeof(MetadataRecord), entry.Type); Assert.Equal("wire", entry.RootName.Name); Assert.Equal("urn:typed", entry.RootName.Namespace);
        Assert.IsType<MetadataRecord>(entry.CreateObject!());
    }

    [Fact]
    public void Concurrent_first_publication_constructs_metadata_not_models_and_preserves_recursive_contracts()
    {
        var values = new XmlTypeInfo<MetadataConcurrentRecord>[64];
        Parallel.For(0, values.Length, i => values[i] = new MetadataConcurrentContext().MetadataConcurrentRecord);
        Assert.All(values, value => Assert.Same(values[0], value));
        Assert.Equal(0, MetadataConcurrentRecord.Constructed);
        Assert.Single(values[0].Properties); Assert.Equal(typeof(MetadataConcurrentRecord), values[0].Properties[0].PropertyType);
    }

    [Fact]
    public void Names_do_not_change_wire_mappings_options_or_explicit_resolver_miss_behavior()
    {
        var context = new MetadataNamedContext();
        var model = new MetadataRecord { Value = 7, Child = new MetadataChild { Name = "child" } };
        var generated = new XmlSerializerOptions { TypeInfoResolver = context };
        Assert.Equal(Serializer.Serialize(model), Serializer.Serialize(model, generated));
        var copy = Serializer.Deserialize<MetadataRecord>(Serializer.Serialize(model, generated), generated)!;
        Assert.Equal(7, copy.Value); Assert.Equal("child", copy.Child!.Name);
        var omit = new XmlSerializerOptions { TypeInfoResolver = context, IgnoreNullValues = true };
        var keep = new XmlSerializerOptions { TypeInfoResolver = context, IgnoreNullValues = false };
        Assert.DoesNotContain("nil=", Serializer.Serialize(new MetadataRecord(), omit));
        Assert.Contains("nil=", Serializer.Serialize(new MetadataRecord(), keep));
        Assert.Null(context.GetTypeInfo(typeof(UnregisteredMetadataRecord)));
        Assert.Throws<NotSupportedException>(() => Serializer.Serialize(new UnregisteredMetadataRecord(), generated));
        var strict = new XmlSerializerOptions { TypeInfoResolver = context, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        Assert.Throws<System.Text.Xml.XmlProcessingException>(() => Serializer.Deserialize<MetadataRecord>("<wire xmlns='urn:typed'><extra/></wire>", strict));
        var converted = new XmlSerializerOptions { TypeInfoResolver = context, IgnoreNullValues = true };
        converted.Converters.Add(new OffsetIntConverter());
        string convertedXml = Serializer.Serialize(new MetadataRecord { Value = 7 }, converted);
        Assert.Contains("<Value xmlns=\"\">107</Value>", convertedXml);
        Assert.Equal(7, Serializer.Deserialize<MetadataRecord>(convertedXml, converted)!.Value);
        string plainXml = Serializer.Serialize(new MetadataRecord { Value = 7 }, omit);
        Assert.Contains("<Value xmlns=\"\">7</Value>", plainXml);
        Assert.Equal(7, Serializer.Deserialize<MetadataRecord>(plainXml, omit)!.Value);
        Assert.Same(context.Entry, context.GetTypeInfo(typeof(MetadataRecord)));
    }

    private sealed class OffsetIntConverter : XmlConverter<int>
    {
        public override int Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) => reader.ReadElementContentAsInt() - 100;
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => writer.WriteValue(value + 100);
    }

    [Fact]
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
        using var bytes = new MemoryStream(); var emitted = output.Emit(bytes); Assert.True(emitted.Success, string.Join('\n', emitted.Diagnostics)); bytes.Position = 0;
        var load = new AssemblyLoadContext("stx-public-consumer-" + Guid.NewGuid().ToString("N"), isCollectible: true);
        try
        {
            var assembly = load.LoadFromStream(bytes); var method = assembly.GetType("Consumer", throwOnError: true)!.GetMethod("Run", BindingFlags.Public | BindingFlags.Static)!;
            Assert.Equal("<wire><Value>9</Value></wire>", Assert.IsType<string>(method.Invoke(null, null)));
        }
        finally { load.Unload(); }
    }

    [Theory]
    [InlineData("Entry")] [InlineData("event")] [InlineData("record")] [InlineData("value")] [InlineData("Δεδομένα")] [InlineData("_")]
    public void Valid_logical_names_compile_as_typed_properties(string name)
    {
        var (output, run) = Generate("public class Model {}\n[XmlSerializable(typeof(Model), TypeInfoPropertyName=" + Literal(name) + ")] public partial class Context : XmlSerializerContext {}");
        Valid(output, run);
        var property = Assert.Single(output.GetTypeByMetadataName("Context")!.GetMembers(name).OfType<IPropertySymbol>());
        Assert.Equal("System.Text.Xml.Serialization.Metadata.XmlTypeInfo<Model>", property.Type.ToDisplayString());
    }

    [Theory]
    [InlineData("")] [InlineData(" ")] [InlineData("a-b")] [InlineData("a:b")] [InlineData("@event")] [InlineData("\\u0061")]
    [InlineData("A\u200CB")] [InlineData("A\u200DB")] [InlineData("A\uFEFFB")] [InlineData("x; public int Injected => 1; //")]
    [InlineData("x\nInjected")] [InlineData("x\0")]
    public void Hostile_or_noncanonical_names_report_STXG003_without_emitting_context(string name)
    {
        Invalid("public class Model {}\n[XmlSerializable(typeof(Model), TypeInfoPropertyName=" + Literal(name) + ")] public partial class Context : XmlSerializerContext {}");
    }

    [Theory]
    [InlineData("Context")] [InlineData("GetTypeInfo")] [InlineData("ToString")] [InlineData("GetType")] [InlineData("Default")]
    [InlineData("Options")] [InlineData("get_Default")] [InlineData("get_Options")] [InlineData("__xmlInfo0")] [InlineData("__xmlInfo999")]
    public void Reserved_metadata_names_are_diagnosed_instead_of_hidden_or_auto_suffixed(string name)
    {
        Invalid("public class Model {}\n[XmlSerializable(typeof(Model), TypeInfoPropertyName=" + Literal(name) + ")] public partial class Context : XmlSerializerContext {}");
    }

    [Theory]
    [InlineData("public int Model;")]
    [InlineData("public object get_Model() => new();")]
    [InlineData("public object get_Model(int value) => new();")]
    [InlineData("private int __xmlInfo0;")]
    [InlineData("public override XmlTypeInfo? GetTypeInfo(Type type) => null;")]
    public void Existing_context_members_and_generated_getter_footprints_are_reserved_by_name(string members)
    {
        Invalid("public class Model {}\n[XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext { " + members + " }");
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Properties_cannot_collide_with_another_generated_getter_in_either_order(bool reverse)
    {
        string a = "[XmlSerializable(typeof(Model),TypeInfoPropertyName=\"Entry\")]";
        string b = "[XmlSerializable(typeof(Other),TypeInfoPropertyName=\"get_Entry\")]";
        Invalid("public class Model {} public class Other {}\n" + (reverse ? b + a : a + b) + "public partial class Context : XmlSerializerContext {}");
    }

    [Theory]
    [InlineData("omitted", "null", false)] [InlineData("omitted", "\"Model\"", false)] [InlineData("omitted", "\"Entry\"", true)]
    [InlineData("null", "null", false)] [InlineData("null", "\"Model\"", false)]
    [InlineData("\"Entry\"", "\"Entry\"", false)] [InlineData("null", "\"Entry\"", true)]
    [InlineData("\"Entry\"", "\"Other\"", true)]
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
                Assert.Equal(2, properties.Length);
                Assert.Equal("System.Text.Xml.Serialization.Metadata.XmlTypeInfo<Model>", Assert.Single(properties, p => !p.IsStatic).Type.ToDisplayString());
                var singleton = Assert.Single(properties, p => p.IsStatic);
                Assert.Equal("Default", singleton.Name); Assert.True(SymbolEqualityComparer.Default.Equals(type, singleton.Type));
            }
        }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Explicit_child_name_wins_over_transitive_discovery_in_either_registration_order(bool reverse)
    {
        string root = "[XmlSerializable(typeof(Model))]"; string child = "[XmlSerializable(typeof(Child),TypeInfoPropertyName=\"Nested\")]";
        var (output, run) = Generate("public class Model { public Child? Child {get;set;} } public class Child {public Child? Next{get;set;}}\n" +
            (reverse ? child + root : root + child) + "public partial class Context : XmlSerializerContext {}");
        Valid(output, run); var type = output.GetTypeByMetadataName("Context")!;
        Assert.Single(type.GetMembers("Nested").OfType<IPropertySymbol>()); Assert.Empty(type.GetMembers("Child"));
    }

    [Fact]
    public void Same_simple_name_models_require_explicit_disambiguation_and_do_not_change_wire_names()
    {
        const string models = "namespace A {public class Model {}} namespace B {public class Model {}}\n";
        Invalid(models + "[XmlSerializable(typeof(A.Model)),XmlSerializable(typeof(B.Model))] public partial class Context : XmlSerializerContext {}");
        var (output, run) = Generate(models + "[XmlSerializable(typeof(A.Model),TypeInfoPropertyName=\"First\"),XmlSerializable(typeof(B.Model),TypeInfoPropertyName=\"Second\")] public partial class Context : XmlSerializerContext {}");
        Valid(output, run); Assert.Single(output.GetTypeByMetadataName("Context")!.GetMembers("First").OfType<IPropertySymbol>());
        Assert.Single(output.GetTypeByMetadataName("Context")!.GetMembers("Second").OfType<IPropertySymbol>());
        string generated = Assert.Single(Assert.Single(run.Results).GeneratedSources).SourceText.ToString(); Assert.Contains("(\"Model\",", generated);
    }

    [Fact]
    public void Invalid_context_does_not_suppress_a_valid_sibling_context()
    {
        var (_, run) = Generate("public class Model {}\n[XmlSerializable(typeof(Model),TypeInfoPropertyName=\"bad-name\")] public partial class Bad : XmlSerializerContext {}\n[XmlSerializable(typeof(Model))] public partial class Good : XmlSerializerContext {}");
        Assert.Contains(run.Diagnostics, d => string.Equals(d.Id, "STXG003", StringComparison.Ordinal));
        Assert.Equal("0047006F006F0064.XmlSerializer.g.cs", Assert.Single(Assert.Single(run.Results).GeneratedSources).HintName);
    }

    [Theory]
    [InlineData("GetTypeInfo")] [InlineData("__xmlInfo0")]
    public void Context_name_cannot_collide_with_its_generated_method_or_cache(string name)
    {
        Invalid("public class Model {}\n[XmlSerializable(typeof(Model))] public partial class " + name + " : XmlSerializerContext {}");
    }

    [Fact]
    public void Metadata_property_identity_is_ordinal_and_case_sensitive()
    {
        var (output, run) = Generate("public class Model {} public class Other {}\n[XmlSerializable(typeof(Model),TypeInfoPropertyName=\"Entry\"),XmlSerializable(typeof(Other),TypeInfoPropertyName=\"entry\")] public partial class Context : XmlSerializerContext {}");
        Valid(output, run); var type = output.GetTypeByMetadataName("Context")!;
        Assert.Single(type.GetMembers("Entry").OfType<IPropertySymbol>()); Assert.Single(type.GetMembers("entry").OfType<IPropertySymbol>());
    }

    private static (Compilation Output, GeneratorDriverRunResult Run) Generate(string source)
    {
        var parse = new CSharpParseOptions(LanguageVersion.CSharp14);
        var tree = CSharpSyntaxTree.ParseText("#nullable enable\nusing System; using System.Text.Xml; using System.Text.Xml.Serialization; using System.Text.Xml.Serialization.Metadata;\n" + source,
            parse, path: "MetadataPropertyConsumer.cs");
        var compilation = CSharpCompilation.Create("MetadataPropertyConsumer_" + Guid.NewGuid().ToString("N"), [tree], References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()], parseOptions: parse);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);
        return (output, driver.GetRunResult());
    }
    private static void Valid(Compilation output, GeneratorDriverRunResult run)
    {
        Assert.Empty(run.Diagnostics); Assert.Empty(output.GetDiagnostics().Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning));
    }
    private static void Invalid(string source)
    {
        var (_, run) = Generate(source);
        Assert.Contains(run.Diagnostics, d => string.Equals(d.Id, "STXG003", StringComparison.Ordinal) && d.Severity == DiagnosticSeverity.Error && d.Location.IsInSource);
        Assert.Empty(Assert.Single(run.Results).GeneratedSources);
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
