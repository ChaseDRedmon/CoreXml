using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using CoreXml;
using CoreXml.Internal.Reader;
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

public sealed class ContextOptionsTests
{
    private static readonly System.Collections.Immutable.ImmutableArray<MetadataReference> References = CoreXml.TestSupport.RoslynTestReferences.Full;

    [Test]
    public void Protected_constructors_and_public_readonly_nonvirtual_options_keep_legacy_construction()
    {
        var property = typeof(XmlSerializerContext).GetProperty("Options")!;
        property.PropertyType.ShouldBe(typeof(XmlSerializerOptions)); property.CanWrite.ShouldBeFalse();
        property.GetMethod!.IsPublic.ShouldBeTrue(); property.GetMethod.IsStatic.ShouldBeFalse(); property.GetMethod.IsVirtual.ShouldBeFalse();
        var (output, run) = Generate("public class Model {}\n[XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext {}");
        Valid(output, run);
        var constructors = output.GetTypeByMetadataName("CoreXml.Serialization.XmlSerializerContext")!.InstanceConstructors;
        constructors.Length.ShouldBe(2); constructors.ShouldAllMatch(c => c.DeclaredAccessibility.ShouldBe(Accessibility.Protected));
        constructors.Where(c => c.Parameters.Length == 0).ShouldHaveSingleItem();
        var parameter = constructors.Where(c => c.Parameters.Length == 1).ShouldHaveSingleItem().Parameters[0];
        parameter.Type.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString().ShouldBe("CoreXml.XmlSerializerOptions");
        parameter.Type.NullableAnnotation.ShouldBe(NullableAnnotation.Annotated);
        new ManualContext(null).GetType().ShouldBeSameAs(new ManualContext().GetType());
    }
    [TestCase(false)] [TestCase(true)]
    public void Parameterless_or_null_binding_creates_stable_frozen_self_resolving_defaults_without_queries(bool passNull)
    {
        var context = passNull ? new ManualContext(null) : new ManualContext();
        context.Queries.ShouldBe(0);
        var options = context.Options; context.Options.ShouldBeSameAs(options); options.TypeInfoResolver.ShouldBeSameAs(context); options.IsReadOnly.ShouldBeTrue();
        context.Queries.ShouldBe(0);
        options.MaxDepth.ShouldBe(64); options.MaxCharactersInDocument.ShouldBe(16 * 1024 * 1024); options.MaxCharactersFromEntities.ShouldBe(1024 * 1024);
        options.XmlEdition.ShouldBe(Xml10Edition.Fifth); options.AllowDtd.ShouldBeFalse(); options.WriteIndented.ShouldBeFalse(); options.IgnoreNullValues.ShouldBeFalse();
        options.UnmappedMemberHandling.ShouldBe(XmlUnmappedMemberHandling.Skip); options.Converters.ShouldBeEmpty();
        new ManualContext().Options.ShouldNotBeSameAs(options);
    }

    [Test]
    public void Supplied_options_are_retained_by_identity_preserve_settings_and_freeze_every_mutation_surface()
    {
        var converter = new OffsetIntConverter();
        var options = new XmlSerializerOptions { WriteIndented = true, IgnoreNullValues = true, XmlEdition = Xml10Edition.Fourth, AllowDtd = true, MaxDepth = 3,
            MaxCharactersInDocument = 512, MaxCharactersFromEntities = 64, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        options.Converters.Add(converter);
        var context = new ManualContext(options);
        context.Queries.ShouldBe(0);
        context.Options.ShouldBeSameAs(options); context.Options.ShouldBeSameAs(options); context.Queries.ShouldBe(0);
        options.TypeInfoResolver.ShouldBeSameAs(context); options.IsReadOnly.ShouldBeTrue();
        options.XmlEdition.ShouldBe(Xml10Edition.Fourth); options.WriteIndented.ShouldBeTrue(); options.IgnoreNullValues.ShouldBeTrue(); options.AllowDtd.ShouldBeTrue();
        options.MaxDepth.ShouldBe(3); options.MaxCharactersInDocument.ShouldBe(512); options.MaxCharactersFromEntities.ShouldBe(64);
        options.UnmappedMemberHandling.ShouldBe(XmlUnmappedMemberHandling.Disallow); options.Converters.ShouldHaveSingleItem().ShouldBeSameAs(converter);
        Action[] mutations = [() => options.WriteIndented = false, () => options.IgnoreNullValues = false, () => options.AllowDtd = false,
            () => options.XmlEdition = Xml10Edition.Fifth, () => options.MaxDepth = 4, () => options.MaxCharactersInDocument = 600, () => options.MaxCharactersFromEntities = 70,
            () => options.UnmappedMemberHandling = XmlUnmappedMemberHandling.Skip, () => options.TypeInfoResolver = null,
            () => options.Converters.Add(converter), () => options.Converters.Insert(0, converter), () => options.Converters[0] = converter,
            () => options.Converters.RemoveAt(0), () => options.Converters.Remove(converter), () => options.Converters.Clear()];
        mutations.ShouldAllMatch(mutate => ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(mutate));
        options.Converters.ShouldHaveSingleItem().ShouldBeSameAs(converter); options.TypeInfoResolver.ShouldBeSameAs(context);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => new OwnedOptionsContext(options));
    }
    [TestCase(false,true)] [TestCase(true,false)] [TestCase(true,true)]
    public void Invalid_binding_state_is_rejected_without_mutation_or_resolver_invocation(bool frozen, bool hasResolver)
    {
        var resolver = new ManualContext(); var converter = new OffsetIntConverter();
        var options = new XmlSerializerOptions { WriteIndented = true, IgnoreNullValues = true, AllowDtd = true, MaxDepth = 9,
            MaxCharactersInDocument = 1024, MaxCharactersFromEntities = 256, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow,
            TypeInfoResolver = hasResolver ? resolver : null };
        options.Converters.Add(converter); if (frozen) options.MakeReadOnly();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => new OwnedOptionsContext(options));
        options.IsReadOnly.ShouldBe(frozen); options.TypeInfoResolver.ShouldBeSameAs(hasResolver ? resolver : null);
        options.WriteIndented.ShouldBeTrue(); options.IgnoreNullValues.ShouldBeTrue(); options.AllowDtd.ShouldBeTrue(); options.MaxDepth.ShouldBe(9);
        options.MaxCharactersInDocument.ShouldBe(1024); options.MaxCharactersFromEntities.ShouldBe(256);
        options.UnmappedMemberHandling.ShouldBe(XmlUnmappedMemberHandling.Disallow);
        options.Converters.ShouldHaveSingleItem().ShouldBeSameAs(converter); resolver.Queries.ShouldBe(0);
    }

    [Test]
    public void Derived_constructor_failure_preserves_original_exception_and_leaves_options_frozen_bound_without_rollback()
    {
        var options = new XmlSerializerOptions(); var sentinel = new InvalidOperationException("derived constructor sentinel");
        TestRecord.Exception(() => new FailingContext(options, sentinel)).ShouldBeSameAs(sentinel);
        options.IsReadOnly.ShouldBeTrue(); var owner = options.TypeInfoResolver.ShouldBeOfType<FailingContext>(); owner.Options.ShouldBeSameAs(options);
    }

    [Test]
    public void Parallel_first_access_publishes_one_frozen_options_identity_without_resolver_callbacks()
    {
        var context = new ManualContext(); var values = new XmlSerializerOptions[64];
        Parallel.For(0, values.Length, i => values[i] = context.Options);
        values.ShouldAllMatch(value => { value.ShouldBeSameAs(values[0]); value.IsReadOnly.ShouldBeTrue(); value.TypeInfoResolver.ShouldBeSameAs(context); });
        context.Queries.ShouldBe(0);
    }

    [Test]
    public void Context_instances_have_distinct_options_but_share_immutable_generated_metadata()
    {
        var a = new OwnedOptionsContext(); var b = new OwnedOptionsContext(null);
        b.Options.ShouldNotBeSameAs(a.Options); a.Options.TypeInfoResolver.ShouldBeSameAs(a); b.Options.TypeInfoResolver.ShouldBeSameAs(b);
        b.Entry.ShouldBeSameAs(a.Entry); a.GetTypeInfo(typeof(ContextOptionsModel)).ShouldBeSameAs(a.Entry);
        OwnedOptionsContext.Default.Options.ShouldBeSameAs(OwnedOptionsContext.Default.Options);
        OwnedOptionsContext.Default.Options.ShouldNotBeSameAs(a.Options); OwnedOptionsContext.Default.Entry.ShouldBeSameAs(a.Entry);
    }

    [Test]
    public void Owned_and_external_options_keep_converter_null_unmapped_and_explicit_miss_semantics()
    {
        var provided = new XmlSerializerOptions { IgnoreNullValues = true, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        provided.Converters.Add(new OffsetIntConverter()); var context = new OwnedOptionsContext(provided);
        var external = new XmlSerializerOptions { TypeInfoResolver = context };
        var value = new ContextOptionsModel { Value = 7 };
        string converted = Serializer.Serialize(value, context.Options), plain = Serializer.Serialize(value, external);
        converted.ShouldContain("<Value>107</Value>",Shouldly.Case.Sensitive); converted.ShouldNotContain("nil=",Shouldly.Case.Sensitive);
        plain.ShouldContain("<Value>7</Value>",Shouldly.Case.Sensitive); plain.ShouldContain("nil=",Shouldly.Case.Sensitive);
        Serializer.Deserialize<ContextOptionsModel>(converted, context.Options)!.Value.ShouldBe(7);
        Serializer.Deserialize<ContextOptionsModel>(plain, external)!.Value.ShouldBe(7);
        ShouldlyTestExtensions.ShouldThrowExact<CoreXml.XmlProcessingException>(() => Serializer.Deserialize<ContextOptionsModel>("<wire><unknown/></wire>", context.Options));
        Serializer.Deserialize<ContextOptionsModel>("<wire><unknown/></wire>", external).ShouldNotBeNull();
        context.GetTypeInfo(typeof(ContextOptionsMissing)).ShouldBeNull();
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Serializer.Serialize(new ContextOptionsMissing(), context.Options));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Serializer.Serialize(new ContextOptionsMissing(), external));
        OwnedOptionsContext.Default.Entry.ShouldBeSameAs(context.Entry);
    }

    [Test]
    public void Parallel_roundtrips_work_with_safely_published_owned_options()
    {
        var context = new OwnedOptionsContext(); var options = context.Options;
        Parallel.For(0, 32, i => Serializer.Deserialize<ContextOptionsModel>(Serializer.Serialize(new ContextOptionsModel { Value = i }, options), options)!.Value.ShouldBe(i));
    }
    [TestCase("dtd")] [TestCase("depth")] [TestCase("document")] [TestCase("entities")] [TestCase("external")] [TestCase("external-subset")]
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
            var error = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            {
                using var text = new StringReader(xml); using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
                using var reader = bytes ? context.Options.CreateReader(stream) : context.Options.CreateReader(text);
                while (reader.Read()) { }
            });
            error.Message.ShouldContain(message,Shouldly.Case.Sensitive);
            ParserErrorCode? code = policy switch { "depth" => ParserErrorCode.ElementNestingLimit, "document" => ParserErrorCode.DocumentLimit, "entities" => ParserErrorCode.EntityLimit, _ => null };
            if (code is { } quota)
            {
                var failure = error.InnerException.ShouldBeOfType<ParserFailure>();
                failure.Code.ShouldBe(quota); failure.RawMessage.ShouldBe(message);
            }
        }
    }
    [TestCase("private int Options;")]
    [TestCase("public new string Options => \"hidden\";")]
    [TestCase("public new object Options(int value) => new();")]
    [TestCase("public object get_Options() => new();")]
    [TestCase("public object get_Options(int value) => new();")]
    [TestCase("private int get_Options;")]
    public void Own_options_names_across_partials_are_diagnosed_without_hiding_context_ownership(string members)
    {
        var (_, run) = Generate("public class Model {}\n[XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext {}\npublic partial class Context { " + members + " }");
        run.Diagnostics.Any(d => string.Equals(d.Id, "CXMLG003", StringComparison.Ordinal) && d.Location.IsInSource).ShouldBeTrue(); run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldBeEmpty();
    }

    [Test]
    public void Invalid_options_hiding_context_does_not_suppress_a_valid_sibling()
    {
        var (_, run) = Generate("public class Model {}\n[XmlSerializable(typeof(Model))] public partial class Bad : XmlSerializerContext {public new int Options; }\n[XmlSerializable(typeof(Model))] public partial class Good : XmlSerializerContext {}");
        run.Diagnostics.Any(d => string.Equals(d.Id, "CXMLG003", StringComparison.Ordinal)).ShouldBeTrue(); run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().HintName.ShouldBe("0047006F006F0064.XmlSerializer.g.cs");
    }

    [Test]
    public void Public_consumer_context_named_Options_uses_explicit_user_constructors_and_default_zero_constructor()
    {
        Execute("""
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
            """).ShouldBe("<wire><Value>9</Value></wire>");
    }

    private static string Execute(string source)
    {
        var (output, run) = Generate(source); Valid(output, run);
        using var bytes = new MemoryStream(); var emitted = output.Emit(bytes); emitted.Success.ShouldBeTrue(string.Join('\n', emitted.Diagnostics)); bytes.Position = 0;
        var load = new AssemblyLoadContext("stx-context-options-" + Guid.NewGuid().ToString("N"), isCollectible: true);
        try { return load.LoadFromStream(bytes).GetType("Consumer", true)!.GetMethod("Run", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, null).ShouldBeOfType<string>(); }
        finally { load.Unload(); }
    }
    private static (Compilation Output, GeneratorDriverRunResult Run) Generate(string source)
    {
        var parse = new CSharpParseOptions(LanguageVersion.CSharp14);
        var compilation = CSharpCompilation.Create("ContextOptionsConsumer_" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText("#nullable enable\nusing System; using CoreXml; using CoreXml.Serialization;\n" + source, parse, path: "ContextOptionsConsumer.cs")],
            References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()], parseOptions: parse);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _); return (output, driver.GetRunResult());
    }
    private static void Valid(Compilation output, GeneratorDriverRunResult run)
    {
        run.Diagnostics.ShouldBeEmpty(); output.GetDiagnostics().Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning).ShouldBeEmpty();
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
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => writer.WriteValue(value + 100);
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
