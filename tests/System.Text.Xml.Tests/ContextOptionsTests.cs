using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Internal.Reader;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Text.Xml.SourceGeneration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class ContextOptionsTests
{
    private static readonly MetadataReference[] References = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
        .Split(Path.PathSeparator).Select(p => MetadataReference.CreateFromFile(p))
        .Append(MetadataReference.CreateFromFile(typeof(XmlSerializerContext).Assembly.Location)).ToArray();

    [Fact]
    public void Protected_constructors_and_public_readonly_nonvirtual_options_keep_legacy_construction()
    {
        var property = typeof(XmlSerializerContext).GetProperty("Options")!;
        Assert.Equal(typeof(XmlSerializerOptions), property.PropertyType); Assert.False(property.CanWrite);
        Assert.True(property.GetMethod!.IsPublic); Assert.False(property.GetMethod.IsStatic); Assert.False(property.GetMethod.IsVirtual);
        var (output, run) = Generate("public class Model {}\n[XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext {}");
        Valid(output, run);
        var constructors = output.GetTypeByMetadataName("System.Text.Xml.Serialization.XmlSerializerContext")!.InstanceConstructors;
        Assert.Equal(2, constructors.Length); Assert.All(constructors, c => Assert.Equal(Accessibility.Protected, c.DeclaredAccessibility));
        Assert.Single(constructors, c => c.Parameters.Length == 0);
        var parameter = Assert.Single(constructors, c => c.Parameters.Length == 1).Parameters[0];
        Assert.Equal("System.Text.Xml.XmlSerializerOptions", parameter.Type.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString());
        Assert.Equal(NullableAnnotation.Annotated, parameter.Type.NullableAnnotation);
        Assert.Same(new ManualContext().GetType(), new ManualContext(null).GetType());
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Parameterless_or_null_binding_creates_stable_frozen_self_resolving_defaults_without_queries(bool passNull)
    {
        var context = passNull ? new ManualContext(null) : new ManualContext();
        Assert.Equal(0, context.Queries);
        var options = context.Options; Assert.Same(options, context.Options); Assert.Same(context, options.TypeInfoResolver); Assert.True(options.IsReadOnly);
        Assert.Equal(0, context.Queries);
        Assert.Equal(64, options.MaxDepth); Assert.Equal(16 * 1024 * 1024, options.MaxCharactersInDocument); Assert.Equal(1024 * 1024, options.MaxCharactersFromEntities);
        Assert.Equal(Xml10Edition.Fifth, options.XmlEdition); Assert.False(options.AllowDtd); Assert.False(options.WriteIndented); Assert.False(options.IgnoreNullValues);
        Assert.Equal(XmlUnmappedMemberHandling.Skip, options.UnmappedMemberHandling); Assert.Empty(options.Converters);
        Assert.NotSame(options, new ManualContext().Options);
    }

    [Fact]
    public void Supplied_options_are_retained_by_identity_preserve_settings_and_freeze_every_mutation_surface()
    {
        var converter = new OffsetIntConverter();
        var options = new XmlSerializerOptions { WriteIndented = true, IgnoreNullValues = true, XmlEdition = Xml10Edition.Fourth, AllowDtd = true, MaxDepth = 3,
            MaxCharactersInDocument = 512, MaxCharactersFromEntities = 64, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        options.Converters.Add(converter);
        var context = new ManualContext(options);
        Assert.Equal(0, context.Queries);
        Assert.Same(options, context.Options); Assert.Same(options, context.Options); Assert.Equal(0, context.Queries);
        Assert.Same(context, options.TypeInfoResolver); Assert.True(options.IsReadOnly);
        Assert.Equal(Xml10Edition.Fourth, options.XmlEdition); Assert.True(options.WriteIndented); Assert.True(options.IgnoreNullValues); Assert.True(options.AllowDtd);
        Assert.Equal(3, options.MaxDepth); Assert.Equal(512, options.MaxCharactersInDocument); Assert.Equal(64, options.MaxCharactersFromEntities);
        Assert.Equal(XmlUnmappedMemberHandling.Disallow, options.UnmappedMemberHandling); Assert.Same(converter, Assert.Single(options.Converters));
        Action[] mutations = [() => options.WriteIndented = false, () => options.IgnoreNullValues = false, () => options.AllowDtd = false,
            () => options.XmlEdition = Xml10Edition.Fifth, () => options.MaxDepth = 4, () => options.MaxCharactersInDocument = 600, () => options.MaxCharactersFromEntities = 70,
            () => options.UnmappedMemberHandling = XmlUnmappedMemberHandling.Skip, () => options.TypeInfoResolver = null,
            () => options.Converters.Add(converter), () => options.Converters.Insert(0, converter), () => options.Converters[0] = converter,
            () => options.Converters.RemoveAt(0), () => options.Converters.Remove(converter), () => options.Converters.Clear()];
        Assert.All(mutations, mutate => Assert.Throws<InvalidOperationException>(mutate));
        Assert.Same(converter, Assert.Single(options.Converters)); Assert.Same(context, options.TypeInfoResolver);
        Assert.Throws<InvalidOperationException>(() => new OwnedOptionsContext(options));
    }

    [Theory]
    [InlineData(false, true)] [InlineData(true, false)] [InlineData(true, true)]
    public void Invalid_binding_state_is_rejected_without_mutation_or_resolver_invocation(bool frozen, bool hasResolver)
    {
        var resolver = new ManualContext(); var converter = new OffsetIntConverter();
        var options = new XmlSerializerOptions { WriteIndented = true, IgnoreNullValues = true, AllowDtd = true, MaxDepth = 9,
            MaxCharactersInDocument = 1024, MaxCharactersFromEntities = 256, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow,
            TypeInfoResolver = hasResolver ? resolver : null };
        options.Converters.Add(converter); if (frozen) options.MakeReadOnly();
        Assert.Throws<InvalidOperationException>(() => new OwnedOptionsContext(options));
        Assert.Equal(frozen, options.IsReadOnly); Assert.Same(hasResolver ? resolver : null, options.TypeInfoResolver);
        Assert.True(options.WriteIndented); Assert.True(options.IgnoreNullValues); Assert.True(options.AllowDtd); Assert.Equal(9, options.MaxDepth);
        Assert.Equal(1024, options.MaxCharactersInDocument); Assert.Equal(256, options.MaxCharactersFromEntities);
        Assert.Equal(XmlUnmappedMemberHandling.Disallow, options.UnmappedMemberHandling);
        Assert.Same(converter, Assert.Single(options.Converters)); Assert.Equal(0, resolver.Queries);
    }

    [Fact]
    public void Derived_constructor_failure_preserves_original_exception_and_leaves_options_frozen_bound_without_rollback()
    {
        var options = new XmlSerializerOptions(); var sentinel = new InvalidOperationException("derived constructor sentinel");
        Assert.Same(sentinel, Xunit.Record.Exception(() => new FailingContext(options, sentinel)));
        Assert.True(options.IsReadOnly); var owner = Assert.IsType<FailingContext>(options.TypeInfoResolver); Assert.Same(options, owner.Options);
    }

    [Fact]
    public void Parallel_first_access_publishes_one_frozen_options_identity_without_resolver_callbacks()
    {
        var context = new ManualContext(); var values = new XmlSerializerOptions[64];
        Parallel.For(0, values.Length, i => values[i] = context.Options);
        Assert.All(values, value => { Assert.Same(values[0], value); Assert.True(value.IsReadOnly); Assert.Same(context, value.TypeInfoResolver); });
        Assert.Equal(0, context.Queries);
    }

    [Fact]
    public void Context_instances_have_distinct_options_but_share_immutable_generated_metadata()
    {
        var a = new OwnedOptionsContext(); var b = new OwnedOptionsContext(null);
        Assert.NotSame(a.Options, b.Options); Assert.Same(a, a.Options.TypeInfoResolver); Assert.Same(b, b.Options.TypeInfoResolver);
        Assert.Same(a.Entry, b.Entry); Assert.Same(a.Entry, a.GetTypeInfo(typeof(ContextOptionsModel)));
        Assert.Same(OwnedOptionsContext.Default.Options, OwnedOptionsContext.Default.Options);
        Assert.NotSame(a.Options, OwnedOptionsContext.Default.Options); Assert.Same(a.Entry, OwnedOptionsContext.Default.Entry);
    }

    [Fact]
    public void Owned_and_external_options_keep_converter_null_unmapped_and_explicit_miss_semantics()
    {
        var provided = new XmlSerializerOptions { IgnoreNullValues = true, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        provided.Converters.Add(new OffsetIntConverter()); var context = new OwnedOptionsContext(provided);
        var external = new XmlSerializerOptions { TypeInfoResolver = context };
        var value = new ContextOptionsModel { Value = 7 };
        string converted = Serializer.Serialize(value, context.Options), plain = Serializer.Serialize(value, external);
        Assert.Contains("<Value>107</Value>", converted); Assert.DoesNotContain("nil=", converted);
        Assert.Contains("<Value>7</Value>", plain); Assert.Contains("nil=", plain);
        Assert.Equal(7, Serializer.Deserialize<ContextOptionsModel>(converted, context.Options)!.Value);
        Assert.Equal(7, Serializer.Deserialize<ContextOptionsModel>(plain, external)!.Value);
        Assert.Throws<System.Text.Xml.XmlProcessingException>(() => Serializer.Deserialize<ContextOptionsModel>("<wire><unknown/></wire>", context.Options));
        Assert.NotNull(Serializer.Deserialize<ContextOptionsModel>("<wire><unknown/></wire>", external));
        Assert.Null(context.GetTypeInfo(typeof(ContextOptionsMissing)));
        Assert.Throws<NotSupportedException>(() => Serializer.Serialize(new ContextOptionsMissing(), context.Options));
        Assert.Throws<NotSupportedException>(() => Serializer.Serialize(new ContextOptionsMissing(), external));
        Assert.Same(context.Entry, OwnedOptionsContext.Default.Entry);
    }

    [Fact]
    public void Parallel_roundtrips_work_with_safely_published_owned_options()
    {
        var context = new OwnedOptionsContext(); var options = context.Options;
        Parallel.For(0, 32, i => Assert.Equal(i, Serializer.Deserialize<ContextOptionsModel>(Serializer.Serialize(new ContextOptionsModel { Value = i }, options), options)!.Value));
    }

    [Theory]
    [InlineData("dtd")] [InlineData("depth")] [InlineData("document")] [InlineData("entities")] [InlineData("external")] [InlineData("external-subset")]
    public void Context_reader_options_preserve_default_and_configured_native_security_limits(string policy)
    {
        var inputOptions = new XmlSerializerOptions(); string xml; string message;
        switch (policy)
        {
            case "dtd": xml = "<!DOCTYPE r [<!ENTITY x 'value'>]><r>&x;</r>"; message = "DTD"; break;
            case "depth": inputOptions.MaxDepth = 1; xml = "<r><c/></r>"; message = "XML element nesting limit exceeded."; break;
            case "document": inputOptions.MaxCharactersInDocument = 32; xml = "<r>" + new string('x', 64) + "</r>"; message = "XML document character limit exceeded."; break;
            case "entities": inputOptions.AllowDtd = true; inputOptions.MaxCharactersFromEntities = 4; xml = "<!DOCTYPE r [<!ENTITY x '12345'>]><r>&x;</r>"; message = "XML expanded entity character limit exceeded."; break;
            case "external": inputOptions.AllowDtd = true; xml = "<!DOCTYPE r [<!ENTITY x SYSTEM 'urn:stx:blocked'>]><r>&x;</r>"; message = "External XML entities and DTDs are not permitted."; break;
            default: inputOptions.AllowDtd = true; xml = "<!DOCTYPE r SYSTEM 'urn:stx:blocked'><r/>"; message = "External XML entities and DTDs are not permitted."; break;
        }
        var context = new OwnedOptionsContext(inputOptions);
        foreach (bool bytes in new[] { false, true })
        {
            var error = Assert.Throws<XmlProcessingException>(() =>
            {
                using var text = new StringReader(xml); using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
                using var reader = bytes ? context.Options.CreateReader(stream) : context.Options.CreateReader(text);
                while (reader.Read()) { }
            });
            Assert.Contains(message, error.Message);
            ParserErrorCode? code = policy switch { "depth" => ParserErrorCode.ElementNestingLimit, "document" => ParserErrorCode.DocumentLimit, "entities" => ParserErrorCode.EntityLimit, _ => null };
            if (code is { } quota)
            {
                var failure = Assert.IsType<ParserFailure>(error.InnerException);
                Assert.Equal(quota, failure.Code); Assert.Equal(message, failure.RawMessage);
            }
        }
    }

    [Theory]
    [InlineData("private int Options;")]
    [InlineData("public new string Options => \"hidden\";")]
    [InlineData("public new object Options(int value) => new();")]
    [InlineData("public object get_Options() => new();")]
    [InlineData("public object get_Options(int value) => new();")]
    [InlineData("private int get_Options;")]
    public void Own_options_names_across_partials_are_diagnosed_without_hiding_context_ownership(string members)
    {
        var (_, run) = Generate("public class Model {}\n[XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext {}\npublic partial class Context { " + members + " }");
        Assert.Contains(run.Diagnostics, d => string.Equals(d.Id, "STXG003", StringComparison.Ordinal) && d.Location.IsInSource); Assert.Empty(Assert.Single(run.Results).GeneratedSources);
    }

    [Fact]
    public void Invalid_options_hiding_context_does_not_suppress_a_valid_sibling()
    {
        var (_, run) = Generate("public class Model {}\n[XmlSerializable(typeof(Model))] public partial class Bad : XmlSerializerContext {public new int Options; }\n[XmlSerializable(typeof(Model))] public partial class Good : XmlSerializerContext {}");
        Assert.Contains(run.Diagnostics, d => string.Equals(d.Id, "STXG003", StringComparison.Ordinal)); Assert.Equal("0047006F006F0064.XmlSerializer.g.cs", Assert.Single(Assert.Single(run.Results).GeneratedSources).HintName);
    }

    [Fact]
    public void Public_consumer_context_named_Options_uses_explicit_user_constructors_and_default_zero_constructor()
    {
        Assert.Equal("<wire><Value>9</Value></wire>", Execute("""
            [XmlRoot("wire")] public class Model {public int Value{get;set;}}
            [XmlSerializable(typeof(Model))] public partial class Options : XmlSerializerContext {
                public string Mode{get;}
                public Options(){Mode="zero";}
                public Options(XmlSerializerOptions? options):base(options){Mode="provided";}
            }
            public static class Consumer {
                public static string Run() {
                    var provided=new XmlSerializerOptions {WriteIndented=false}; var context=new Options(provided);
                    if(context.Mode!="provided" || Options.Default.Mode!="zero" || !object.ReferenceEquals(context.Options,provided) || !object.ReferenceEquals(provided.TypeInfoResolver,context) || !provided.IsReadOnly) throw new Exception("binding");
                    if(!object.ReferenceEquals(context.Model,Options.Default.Model)) throw new Exception("metadata");
                    string xml=XmlSerializer.Serialize(new Model{Value=9},context.Options);
                    if(XmlSerializer.Deserialize<Model>(xml,context.Options)!.Value!=9) throw new Exception("roundtrip");
                    return xml;
                }
            }
            """));
    }

    private static string Execute(string source)
    {
        var (output, run) = Generate(source); Valid(output, run);
        using var bytes = new MemoryStream(); var emitted = output.Emit(bytes); Assert.True(emitted.Success, string.Join('\n', emitted.Diagnostics)); bytes.Position = 0;
        var load = new AssemblyLoadContext("stx-context-options-" + Guid.NewGuid().ToString("N"), isCollectible: true);
        try { return Assert.IsType<string>(load.LoadFromStream(bytes).GetType("Consumer", true)!.GetMethod("Run", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, null)); }
        finally { load.Unload(); }
    }
    private static (Compilation Output, GeneratorDriverRunResult Run) Generate(string source)
    {
        var parse = new CSharpParseOptions(LanguageVersion.CSharp14);
        var compilation = CSharpCompilation.Create("ContextOptionsConsumer_" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText("#nullable enable\nusing System; using System.Text.Xml; using System.Text.Xml.Serialization;\n" + source, parse, path: "ContextOptionsConsumer.cs")],
            References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()], parseOptions: parse);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _); return (output, driver.GetRunResult());
    }
    private static void Valid(Compilation output, GeneratorDriverRunResult run)
    {
        Assert.Empty(run.Diagnostics); Assert.Empty(output.GetDiagnostics().Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning));
    }
    private sealed class ManualContext : XmlSerializerContext
    {
        private int _queries;
        internal ManualContext() { }
        internal ManualContext(XmlSerializerOptions? options) : base(options) { }
        internal int Queries => Volatile.Read(ref _queries);
        public override XmlTypeInfo? GetTypeInfo(Type type) { Interlocked.Increment(ref _queries); return null; }
    }
    private sealed class FailingContext : XmlSerializerContext
    {
        internal FailingContext(XmlSerializerOptions options, Exception failure) : base(options) => throw failure;
        public override XmlTypeInfo? GetTypeInfo(Type type) => null;
    }
    private sealed class OffsetIntConverter : XmlConverter<int>
    {
        public override int Read(CoreXmlReader reader, XmlSerializerOptions options) => reader.ReadElementContentAsInt() - 100;
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => writer.WriteValue(value + 100);
    }
}

[XmlRoot("wire")]
public class ContextOptionsModel {public int Value{get;set;} public string? Label{get;set;}}
public class ContextOptionsMissing {public int Value{get;set;}}
[XmlSerializable(typeof(ContextOptionsModel), TypeInfoPropertyName="Entry")]
public partial class OwnedOptionsContext : XmlSerializerContext
{
    public OwnedOptionsContext() { }
    public OwnedOptionsContext(XmlSerializerOptions? options) : base(options) { }
}
