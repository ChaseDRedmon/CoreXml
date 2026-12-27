using System.Reflection;
using System.Runtime.Loader;
using CoreXml.Serialization;
using CoreXml.SourceGeneration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

[NonParallelizable]
public sealed class GeneratedContextDefaultTests
{
    private static readonly System.Collections.Immutable.ImmutableArray<MetadataReference> References = CoreXml.TestSupport.RoslynTestReferences.Full;

    [Test]
    public void Concurrent_first_access_publishes_one_context_not_models()
    {
        var contexts = new CountingDefaultContext[64];
        Parallel.For(0, contexts.Length, i => contexts[i] = CountingDefaultContext.Default);
        contexts.ShouldAllMatch(c => c.ShouldBeSameAs(contexts[0])); DefaultContextCounter.Count.ShouldBe(1);
        contexts[0].GetTypeInfo(typeof(DefaultUnconstructedModel)).ShouldBeSameAs(contexts[0].Entry);
        DefaultUnconstructedModel.Constructed.ShouldBe(0);
        var property = typeof(CountingDefaultContext).GetProperty("Default", BindingFlags.Public | BindingFlags.Static)!;
        property.PropertyType.ShouldBe(typeof(CountingDefaultContext)); property.CanWrite.ShouldBeFalse();
    }

    [Test]
    public void Typeof_manual_construction_and_metadata_access_do_not_create_the_default()
    {
        LazyDefaultCounter.Count.ShouldBe(0);
        typeof(LazyDefaultContext).Name.ShouldBe(nameof(LazyDefaultContext)); LazyDefaultCounter.Count.ShouldBe(0);
        var manual = new LazyDefaultContext(); LazyDefaultCounter.Count.ShouldBe(1);
        manual.GetTypeInfo(typeof(DefaultUnconstructedModel)).ShouldBeSameAs(manual.Entry); LazyDefaultCounter.Count.ShouldBe(1);
        var singleton = LazyDefaultContext.Default; singleton.ShouldNotBeSameAs(manual); LazyDefaultCounter.Count.ShouldBe(2);
        singleton.Entry.ShouldBeSameAs(manual.Entry); LazyDefaultContext.Default.ShouldBeSameAs(singleton); LazyDefaultCounter.Count.ShouldBe(2);
        DefaultUnconstructedModel.Constructed.ShouldBe(0);
    }

    [Test]
    public void Different_context_types_have_separate_singletons_and_metadata()
    {
        SecondDefaultContext.Default.ShouldNotBeSameAs((XmlSerializerContext)FirstDefaultContext.Default);
        SecondDefaultContext.Default.Entry.ShouldNotBeSameAs(FirstDefaultContext.Default.Entry);
        FirstDefaultContext.Default.Entry.ShouldBeSameAs(new FirstDefaultContext().Entry);
        FirstDefaultContext.Default.GetTypeInfo(typeof(string)).ShouldBeNull();
    }

    [Test]
    public void Constructor_failure_is_cached_with_original_exception_identity_during_parallel_access()
    {
        var failures = new Exception?[64];
        Parallel.For(0, failures.Length, i => failures[i] = TestRecord.Exception(() => _ = ThrowingDefaultContext.Default));
        failures.ShouldAllMatch(failure => failure.ShouldBeSameAs(DefaultFailureCounter.Error)); DefaultFailureCounter.Count.ShouldBe(1);
        TestRecord.Exception(() => _ = ThrowingDefaultContext.Default).ShouldBeSameAs(DefaultFailureCounter.Error);
    }

    [Test]
    public void Uncaught_constructor_reentry_uses_standard_lazy_failure_and_caches_it()
    {
        var first = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => _ = RecursiveDefaultContext.Default);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => _ = RecursiveDefaultContext.Default).ShouldBeSameAs(first);
        RecursiveDefaultCounter.Count.ShouldBe(1);
    }
    [TestCase("")] [TestCase("public Context() {}")]
    [TestCase("private Context() {}")]
    [TestCase("protected Context() {}")]
    [TestCase("internal Context() {}")]
    [TestCase("protected internal Context() {}")]
    [TestCase("private protected Context() {}")]
    [TestCase("private Context() {} public Context(int value=1) {} public Context(string value=\"\") {}")]
    public void Actual_zero_parameter_context_constructor_is_called_from_inside_generated_class(string constructor)
    {
        Execute("public class Model {}\n[XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext { " + constructor + " }\n" + Consumer("return object.ReferenceEquals(Context.Default, Context.Default) && Context.Default.Model.Type == typeof(Model) ? \"ok\" : \"wrong\";")).ShouldBe("ok");
    }
    [TestCase("public abstract partial class Context : XmlSerializerContext {}")]
    [TestCase("public partial class Context : XmlSerializerContext { public Context(int value) {} }")]
    [TestCase("public partial class Context : XmlSerializerContext { public Context(int value=1) {} }")]
    [TestCase("public partial class Context : XmlSerializerContext { public Context(params object[] values) {} }")]
    [TestCase("public partial class Context : XmlSerializerContext { public Context() {} public Context() {} }")]
    [TestCase("public partial class Context : XmlSerializerContext { public required string State {get;set;} }")]
    [TestCase("public partial class Context : XmlSerializerContext { public required int State; }")]
    [TestCase("public partial class Context : XmlSerializerContext { [Obsolete(\"not callable\",true)] public Context() {} }")]
    public void Unsupported_default_construction_reports_STXG001_without_generator_crash(string declaration)
    {
        Invalid("public class Model {}\n[XmlSerializable(typeof(Model))] " + declaration, "CXMLG001");
    }

    [Test]
    public void SetsRequiredMembers_keeps_the_users_constructor_and_assignments()
    {
        Execute("""
            public class Model {}
            [XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext {
                public required string State {get;set;}
                [System.Diagnostics.CodeAnalysis.SetsRequiredMembers] private Context() { State="ready"; }
            }
            """ + Consumer("return Context.Default.State;")).ShouldBe("ready");
    }
    [TestCase("public const int Default = 1;")]
    [TestCase("public object Default(int value) => new();")]
    [TestCase("public object get_Default() => new();")]
    [TestCase("public object get_Default(int value) => new();")]
    [TestCase("private int __xmlInfoDefault;")]
    [TestCase("public int Default {get;set;}")]
    public void Default_property_getter_and_cache_names_are_reserved_across_partial_declarations(string members)
    {
        Invalid("public class Model {}\n[XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext {}\npublic partial class Context { " + members + " }", "CXMLG003");
    }
    [TestCase("Default")] [TestCase("get_Default")] [TestCase("__xmlInfoDefault")]
    public void Context_name_cannot_equal_its_generated_default_footprint(string name)
    {
        Invalid("public class Model {}\n[XmlSerializable(typeof(Model))] public partial class " + name + " : XmlSerializerContext {}", "CXMLG003");
    }
    [TestCase(false)] [TestCase(true)]
    public void Default_access_from_user_static_initializer_survives_partial_tree_order(bool reverse)
    {
        string first = "public class Model {} public static class Counter {public static int Count;}\n[XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext {public Context(){System.Threading.Interlocked.Increment(ref Counter.Count);}}";
        string second = "public partial class Context {public static Context Captured = Default;}\n" + Consumer("var captured=Context.Captured; if(Counter.Count!=1 || !object.ReferenceEquals(captured,Context.Default)) throw new Exception(\"static ordering\"); return Context.Default.Model.Type==typeof(Model) ? \"ok\" : \"wrong\";");
        Execute(reverse ? [second, first] : [first, second]).ShouldBe("ok");
    }

    [Test]
    public void Public_default_consumer_with_escaped_context_namespace_and_named_typed_metadata_roundtrips()
    {
        Execute("""
            [XmlRoot("wire")] public class Model {public int Value {get;set;}}
            namespace @namespace {
                [XmlSerializable(typeof(global::Model),TypeInfoPropertyName="Entry")]
                public partial class @event : XmlSerializerContext {}
            }
            public static class Consumer {
                public static string Run() {
                    var context = global::@namespace.@event.Default;
                    CoreXml.Serialization.Metadata.XmlTypeInfo<Model> info = context.Entry;
                    if(!object.ReferenceEquals(info,context.GetTypeInfo(typeof(Model)))) throw new Exception("metadata");
                    var options = new XmlSerializerOptions {TypeInfoResolver=context};
                    string xml = XmlSerializer.Serialize(new Model {Value=9}, options);
                    if(XmlSerializer.Deserialize<Model>(xml,options)!.Value!=9) throw new Exception("roundtrip");
                    return xml;
                }
            }
            """).ShouldBe("<wire><Value>9</Value></wire>");
    }

    [Test]
    public void Default_resolver_options_keep_wire_null_converter_and_no_fallback_behavior()
    {
        Execute("""
            [XmlRoot("wire")] public class Model {public int Value {get;set;} public string? Label{get;set;}}
            public class Missing {public int Value{get;set;}}
            [XmlSerializable(typeof(Model),TypeInfoPropertyName="Entry")] public partial class Context : XmlSerializerContext {}
            public sealed class Offset : XmlConverter<int> {
                public override int Read(CoreXmlReader reader,XmlSerializerOptions options)=>reader.ReadElementContentAsInt()-100;
                public override void Write(CoreXmlWriter writer,int value,XmlSerializerOptions options)=>writer.WriteValue(value+100);
            }
            public static class Consumer {
                public static string Run() {
                    var plain=new XmlSerializerOptions{TypeInfoResolver=Context.Default,IgnoreNullValues=true};
                    var converted=new XmlSerializerOptions{TypeInfoResolver=Context.Default}; converted.Converters.Add(new Offset());
                    string a=XmlSerializer.Serialize(new Model{Value=7},plain), b=XmlSerializer.Serialize(new Model{Value=7},converted);
                    if(!a.Contains("<Value>7</Value>") || a.Contains("nil=") || !b.Contains("<Value>107</Value>") || !b.Contains("nil=")) throw new Exception("options");
                    if(XmlSerializer.Deserialize<Model>(a,plain)!.Value!=7 || XmlSerializer.Deserialize<Model>(b,converted)!.Value!=7) throw new Exception("read");
                    if(Context.Default.GetTypeInfo(typeof(Missing))!=null) throw new Exception("miss");
                    try {XmlSerializer.Serialize(new Missing(),plain); throw new Exception("fallback");} catch(NotSupportedException) {}
                    return "ok";
                }
            }
            """).ShouldBe("ok");
    }
    [TestCase("public abstract partial class Bad : XmlSerializerContext {}","CXMLG001")]
    [TestCase("public partial class Bad : XmlSerializerContext {public int Default;}","CXMLG003")]
    public void Invalid_default_context_does_not_suppress_valid_sibling(string declaration, string code)
    {
        var (_, run) = Generate("public class Model {}\n[XmlSerializable(typeof(Model))] " + declaration + "\n[XmlSerializable(typeof(Model))] public partial class Good : XmlSerializerContext {}");
        run.Diagnostics.Any(d => string.Equals(d.Id, code, StringComparison.Ordinal) && d.Location.IsInSource).ShouldBeTrue();
        run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().HintName.ShouldBe("0047006F006F0064.XmlSerializer.g.cs");
    }

    [Test]
    public void Default_cache_has_no_initializer_while_existing_metadata_cache_remains_readonly_lazy()
    {
        var (output, run) = Generate("public class Model {}\n[XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext {}"); Valid(output, run);
        var tree = CSharpSyntaxTree.ParseText(run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText);
        var fields = tree.GetRoot().DescendantNodes().OfType<FieldDeclarationSyntax>().ToArray();
        var singleton = fields.Where(f => string.Equals(f.Declaration.Variables.Single().Identifier.ValueText, "__xmlInfoDefault", StringComparison.Ordinal)).ShouldHaveSingleItem();
        singleton.Declaration.Variables.ShouldHaveSingleItem().Initializer.ShouldBeNull(); singleton.Modifiers.Any(m => m.IsKind(SyntaxKind.ReadOnlyKeyword)).ShouldBeFalse();
        var metadata = fields.Where(f => string.Equals(f.Declaration.Variables.Single().Identifier.ValueText, "__xmlInfo0", StringComparison.Ordinal)).ShouldHaveSingleItem();
        metadata.Declaration.Variables.ShouldHaveSingleItem().Initializer.ShouldNotBeNull(); metadata.Modifiers.Any(m => m.IsKind(SyntaxKind.ReadOnlyKeyword)).ShouldBeTrue();
        var type = output.GetTypeByMetadataName("Context")!; var property = type.GetMembers("Default").OfType<IPropertySymbol>().ShouldHaveSingleItem();
        property.IsStatic.ShouldBeTrue(); property.DeclaredAccessibility.ShouldBe(Accessibility.Public); property.SetMethod.ShouldBeNull();
        SymbolEqualityComparer.Default.Equals(type, property.Type).ShouldBeTrue();
    }

    private static string Consumer(string body) => "public static class Consumer {public static string Run(){" + body + "}}";
    private static string Execute(params string[] sources)
    {
        var (output, run) = Generate(sources); Valid(output, run);
        using var bytes = new MemoryStream(); var emitted = output.Emit(bytes); emitted.Success.ShouldBeTrue(string.Join('\n', emitted.Diagnostics)); bytes.Position = 0;
        var load = new AssemblyLoadContext("stx-default-consumer-" + Guid.NewGuid().ToString("N"), isCollectible: true);
        try
        {
            var method = load.LoadFromStream(bytes).GetType("Consumer", throwOnError: true)!.GetMethod("Run", BindingFlags.Public | BindingFlags.Static)!;
            return method.Invoke(null, null).ShouldBeOfType<string>();
        }
        finally { load.Unload(); }
    }
    private static (Compilation Output, GeneratorDriverRunResult Run) Generate(params string[] sources)
    {
        var parse = new CSharpParseOptions(LanguageVersion.CSharp14);
        var trees = sources.Select((s, i) => CSharpSyntaxTree.ParseText("#nullable enable\nusing System; using CoreXml; using CoreXml.Serialization;\n" + s,
            parse, path: "DefaultConsumer" + i + ".cs"));
        var compilation = CSharpCompilation.Create("DefaultConsumer_" + Guid.NewGuid().ToString("N"), trees, References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()], parseOptions: parse);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);
        return (output, driver.GetRunResult());
    }
    private static void Valid(Compilation output, GeneratorDriverRunResult run)
    {
        run.Diagnostics.ShouldBeEmpty(); output.GetDiagnostics().Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning).ShouldBeEmpty();
    }
    private static void Invalid(string source, string code)
    {
        var (_, run) = Generate(source);
        run.Diagnostics.Any(d => string.Equals(d.Id, code, StringComparison.Ordinal) && d.Severity == DiagnosticSeverity.Error && d.Location.IsInSource).ShouldBeTrue();
        run.Diagnostics.Any(d => string.Equals(d.Id, "CS8785", StringComparison.Ordinal)).ShouldBeFalse(); run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldBeEmpty();
    }
}

public class DefaultUnconstructedModel
{
    public static int Constructed;
    public DefaultUnconstructedModel() => Interlocked.Increment(ref Constructed);
    public DefaultUnconstructedModel? Next {get;set;}
}
public static class DefaultContextCounter {public static int Count;}
public static class LazyDefaultCounter {public static int Count;}
public static class DefaultFailureCounter {public static int Count; public static readonly Exception Error = new InvalidOperationException("context sentinel");}
public static class RecursiveDefaultCounter {public static int Count;}
[XmlSerializable(typeof(DefaultUnconstructedModel),TypeInfoPropertyName="Entry")]
public partial class CountingDefaultContext : XmlSerializerContext {public CountingDefaultContext() => Interlocked.Increment(ref DefaultContextCounter.Count);}
[XmlSerializable(typeof(DefaultUnconstructedModel),TypeInfoPropertyName="Entry")]
public partial class LazyDefaultContext : XmlSerializerContext {public LazyDefaultContext() => Interlocked.Increment(ref LazyDefaultCounter.Count);}
[XmlSerializable(typeof(DefaultUnconstructedModel),TypeInfoPropertyName="Entry")]
public partial class FirstDefaultContext : XmlSerializerContext;
[XmlSerializable(typeof(DefaultUnconstructedModel),TypeInfoPropertyName="Entry")]
public partial class SecondDefaultContext : XmlSerializerContext;
[XmlSerializable(typeof(DefaultUnconstructedModel))]
public partial class ThrowingDefaultContext : XmlSerializerContext {public ThrowingDefaultContext(){Interlocked.Increment(ref DefaultFailureCounter.Count);throw DefaultFailureCounter.Error;}}
[XmlSerializable(typeof(DefaultUnconstructedModel))]
public partial class RecursiveDefaultContext : XmlSerializerContext {public RecursiveDefaultContext(){Interlocked.Increment(ref RecursiveDefaultCounter.Count);_ = Default;}}
