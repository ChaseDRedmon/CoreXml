using System.Reflection;
using System.Runtime.Loader;
using System.Text.Xml.Serialization;
using System.Text.Xml.SourceGeneration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class GeneratedContextDefaultTests
{
    private static readonly MetadataReference[] References = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
        .Split(Path.PathSeparator).Select(p => MetadataReference.CreateFromFile(p))
        .Append(MetadataReference.CreateFromFile(typeof(XmlSerializerContext).Assembly.Location)).ToArray();

    [Fact]
    public void Concurrent_first_access_publishes_one_context_not_models()
    {
        var contexts = new CountingDefaultContext[64];
        Parallel.For(0, contexts.Length, i => contexts[i] = CountingDefaultContext.Default);
        Assert.All(contexts, c => Assert.Same(contexts[0], c)); Assert.Equal(1, DefaultContextCounter.Count);
        Assert.Same(contexts[0].Entry, contexts[0].GetTypeInfo(typeof(DefaultUnconstructedModel)));
        Assert.Equal(0, DefaultUnconstructedModel.Constructed);
        var property = typeof(CountingDefaultContext).GetProperty("Default", BindingFlags.Public | BindingFlags.Static)!;
        Assert.Equal(typeof(CountingDefaultContext), property.PropertyType); Assert.False(property.CanWrite);
    }

    [Fact]
    public void Typeof_manual_construction_and_metadata_access_do_not_create_the_default()
    {
        Assert.Equal(0, LazyDefaultCounter.Count);
        Assert.Equal(nameof(LazyDefaultContext), typeof(LazyDefaultContext).Name); Assert.Equal(0, LazyDefaultCounter.Count);
        var manual = new LazyDefaultContext(); Assert.Equal(1, LazyDefaultCounter.Count);
        Assert.Same(manual.Entry, manual.GetTypeInfo(typeof(DefaultUnconstructedModel))); Assert.Equal(1, LazyDefaultCounter.Count);
        var singleton = LazyDefaultContext.Default; Assert.NotSame(manual, singleton); Assert.Equal(2, LazyDefaultCounter.Count);
        Assert.Same(manual.Entry, singleton.Entry); Assert.Same(singleton, LazyDefaultContext.Default); Assert.Equal(2, LazyDefaultCounter.Count);
        Assert.Equal(0, DefaultUnconstructedModel.Constructed);
    }

    [Fact]
    public void Different_context_types_have_separate_singletons_and_metadata()
    {
        Assert.NotSame((XmlSerializerContext)FirstDefaultContext.Default, SecondDefaultContext.Default);
        Assert.NotSame(FirstDefaultContext.Default.Entry, SecondDefaultContext.Default.Entry);
        Assert.Same(new FirstDefaultContext().Entry, FirstDefaultContext.Default.Entry);
        Assert.Null(FirstDefaultContext.Default.GetTypeInfo(typeof(string)));
    }

    [Fact]
    public void Constructor_failure_is_cached_with_original_exception_identity_during_parallel_access()
    {
        var failures = new Exception?[64];
        Parallel.For(0, failures.Length, i => failures[i] = Xunit.Record.Exception(() => _ = ThrowingDefaultContext.Default));
        Assert.All(failures, failure => Assert.Same(DefaultFailureCounter.Error, failure)); Assert.Equal(1, DefaultFailureCounter.Count);
        Assert.Same(DefaultFailureCounter.Error, Xunit.Record.Exception(() => _ = ThrowingDefaultContext.Default));
    }

    [Fact]
    public void Uncaught_constructor_reentry_uses_standard_lazy_failure_and_caches_it()
    {
        var first = Assert.Throws<InvalidOperationException>(() => _ = RecursiveDefaultContext.Default);
        Assert.Same(first, Assert.Throws<InvalidOperationException>(() => _ = RecursiveDefaultContext.Default));
        Assert.Equal(1, RecursiveDefaultCounter.Count);
    }

    [Theory]
    [InlineData("")] [InlineData("public Context() {}")]
    [InlineData("private Context() {}")]
    [InlineData("protected Context() {}")]
    [InlineData("internal Context() {}")]
    [InlineData("protected internal Context() {}")]
    [InlineData("private protected Context() {}")]
    [InlineData("private Context() {} public Context(int value=1) {} public Context(string value=\"\") {}")]
    public void Actual_zero_parameter_context_constructor_is_called_from_inside_generated_class(string constructor)
    {
        Assert.Equal("ok", Execute("public class Model {}\n[XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext { " + constructor + " }\n" + Consumer("return object.ReferenceEquals(Context.Default, Context.Default) && Context.Default.Model.Type == typeof(Model) ? \"ok\" : \"wrong\";")));
    }

    [Theory]
    [InlineData("public abstract partial class Context : XmlSerializerContext {}")]
    [InlineData("public partial class Context : XmlSerializerContext { public Context(int value) {} }")]
    [InlineData("public partial class Context : XmlSerializerContext { public Context(int value=1) {} }")]
    [InlineData("public partial class Context : XmlSerializerContext { public Context(params object[] values) {} }")]
    [InlineData("public partial class Context : XmlSerializerContext { public Context() {} public Context() {} }")]
    [InlineData("public partial class Context : XmlSerializerContext { public required string State {get;set;} }")]
    [InlineData("public partial class Context : XmlSerializerContext { public required int State; }")]
    [InlineData("public partial class Context : XmlSerializerContext { [Obsolete(\"not callable\",true)] public Context() {} }")]
    public void Unsupported_default_construction_reports_STXG001_without_generator_crash(string declaration)
    {
        Invalid("public class Model {}\n[XmlSerializable(typeof(Model))] " + declaration, "STXG001");
    }

    [Fact]
    public void SetsRequiredMembers_keeps_the_users_constructor_and_assignments()
    {
        Assert.Equal("ready", Execute("""
            public class Model {}
            [XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext {
                public required string State {get;set;}
                [System.Diagnostics.CodeAnalysis.SetsRequiredMembers] private Context() { State="ready"; }
            }
            """ + Consumer("return Context.Default.State;")));
    }

    [Theory]
    [InlineData("public const int Default = 1;")]
    [InlineData("public object Default(int value) => new();")]
    [InlineData("public object get_Default() => new();")]
    [InlineData("public object get_Default(int value) => new();")]
    [InlineData("private int __xmlInfoDefault;")]
    [InlineData("public int Default {get;set;}")]
    public void Default_property_getter_and_cache_names_are_reserved_across_partial_declarations(string members)
    {
        Invalid("public class Model {}\n[XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext {}\npublic partial class Context { " + members + " }", "STXG003");
    }

    [Theory]
    [InlineData("Default")] [InlineData("get_Default")] [InlineData("__xmlInfoDefault")]
    public void Context_name_cannot_equal_its_generated_default_footprint(string name)
    {
        Invalid("public class Model {}\n[XmlSerializable(typeof(Model))] public partial class " + name + " : XmlSerializerContext {}", "STXG003");
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Default_access_from_user_static_initializer_survives_partial_tree_order(bool reverse)
    {
        string first = "public class Model {} public static class Counter {public static int Count;}\n[XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext {public Context(){System.Threading.Interlocked.Increment(ref Counter.Count);}}";
        string second = "public partial class Context {public static Context Captured = Default;}\n" + Consumer("var captured=Context.Captured; if(Counter.Count!=1 || !object.ReferenceEquals(captured,Context.Default)) throw new Exception(\"static ordering\"); return Context.Default.Model.Type==typeof(Model) ? \"ok\" : \"wrong\";");
        Assert.Equal("ok", Execute(reverse ? [second, first] : [first, second]));
    }

    [Fact]
    public void Public_default_consumer_with_escaped_context_namespace_and_named_typed_metadata_roundtrips()
    {
        Assert.Equal("<wire><Value>9</Value></wire>", Execute("""
            [XmlRoot("wire")] public class Model {public int Value {get;set;}}
            namespace @namespace {
                [XmlSerializable(typeof(global::Model),TypeInfoPropertyName="Entry")]
                public partial class @event : XmlSerializerContext {}
            }
            public static class Consumer {
                public static string Run() {
                    var context = global::@namespace.@event.Default;
                    System.Text.Xml.Serialization.Metadata.XmlTypeInfo<Model> info = context.Entry;
                    if(!object.ReferenceEquals(info,context.GetTypeInfo(typeof(Model)))) throw new Exception("metadata");
                    var options = new XmlSerializerOptions {TypeInfoResolver=context};
                    string xml = XmlSerializer.Serialize(new Model {Value=9}, options);
                    if(XmlSerializer.Deserialize<Model>(xml,options)!.Value!=9) throw new Exception("roundtrip");
                    return xml;
                }
            }
            """));
    }

    [Fact]
    public void Default_resolver_options_keep_wire_null_converter_and_no_fallback_behavior()
    {
        Assert.Equal("ok", Execute("""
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
            """));
    }

    [Theory]
    [InlineData("public abstract partial class Bad : XmlSerializerContext {}", "STXG001")]
    [InlineData("public partial class Bad : XmlSerializerContext {public int Default;}", "STXG003")]
    public void Invalid_default_context_does_not_suppress_valid_sibling(string declaration, string code)
    {
        var (_, run) = Generate("public class Model {}\n[XmlSerializable(typeof(Model))] " + declaration + "\n[XmlSerializable(typeof(Model))] public partial class Good : XmlSerializerContext {}");
        Assert.Contains(run.Diagnostics, d => string.Equals(d.Id, code, StringComparison.Ordinal) && d.Location.IsInSource);
        Assert.Equal("0047006F006F0064.XmlSerializer.g.cs", Assert.Single(Assert.Single(run.Results).GeneratedSources).HintName);
    }

    [Fact]
    public void Default_cache_has_no_initializer_while_existing_metadata_cache_remains_readonly_lazy()
    {
        var (output, run) = Generate("public class Model {}\n[XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext {}"); Valid(output, run);
        var tree = CSharpSyntaxTree.ParseText(Assert.Single(Assert.Single(run.Results).GeneratedSources).SourceText);
        var fields = tree.GetRoot().DescendantNodes().OfType<FieldDeclarationSyntax>().ToArray();
        var singleton = Assert.Single(fields, f => string.Equals(f.Declaration.Variables.Single().Identifier.ValueText, "__xmlInfoDefault", StringComparison.Ordinal));
        Assert.Null(Assert.Single(singleton.Declaration.Variables).Initializer); Assert.DoesNotContain(singleton.Modifiers, m => m.IsKind(SyntaxKind.ReadOnlyKeyword));
        var metadata = Assert.Single(fields, f => string.Equals(f.Declaration.Variables.Single().Identifier.ValueText, "__xmlInfo0", StringComparison.Ordinal));
        Assert.NotNull(Assert.Single(metadata.Declaration.Variables).Initializer); Assert.Contains(metadata.Modifiers, m => m.IsKind(SyntaxKind.ReadOnlyKeyword));
        var type = output.GetTypeByMetadataName("Context")!; var property = Assert.Single(type.GetMembers("Default").OfType<IPropertySymbol>());
        Assert.True(property.IsStatic); Assert.Equal(Accessibility.Public, property.DeclaredAccessibility); Assert.Null(property.SetMethod);
        Assert.True(SymbolEqualityComparer.Default.Equals(type, property.Type));
    }

    private static string Consumer(string body) => "public static class Consumer {public static string Run(){" + body + "}}";
    private static string Execute(params string[] sources)
    {
        var (output, run) = Generate(sources); Valid(output, run);
        using var bytes = new MemoryStream(); var emitted = output.Emit(bytes); Assert.True(emitted.Success, string.Join('\n', emitted.Diagnostics)); bytes.Position = 0;
        var load = new AssemblyLoadContext("stx-default-consumer-" + Guid.NewGuid().ToString("N"), isCollectible: true);
        try
        {
            var method = load.LoadFromStream(bytes).GetType("Consumer", throwOnError: true)!.GetMethod("Run", BindingFlags.Public | BindingFlags.Static)!;
            return Assert.IsType<string>(method.Invoke(null, null));
        }
        finally { load.Unload(); }
    }
    private static (Compilation Output, GeneratorDriverRunResult Run) Generate(params string[] sources)
    {
        var parse = new CSharpParseOptions(LanguageVersion.CSharp14);
        var trees = sources.Select((s, i) => CSharpSyntaxTree.ParseText("#nullable enable\nusing System; using System.Text.Xml; using System.Text.Xml.Serialization;\n" + s,
            parse, path: "DefaultConsumer" + i + ".cs"));
        var compilation = CSharpCompilation.Create("DefaultConsumer_" + Guid.NewGuid().ToString("N"), trees, References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()], parseOptions: parse);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);
        return (output, driver.GetRunResult());
    }
    private static void Valid(Compilation output, GeneratorDriverRunResult run)
    {
        Assert.Empty(run.Diagnostics); Assert.Empty(output.GetDiagnostics().Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning));
    }
    private static void Invalid(string source, string code)
    {
        var (_, run) = Generate(source);
        Assert.Contains(run.Diagnostics, d => string.Equals(d.Id, code, StringComparison.Ordinal) && d.Severity == DiagnosticSeverity.Error && d.Location.IsInSource);
        Assert.DoesNotContain(run.Diagnostics, d => string.Equals(d.Id, "CS8785", StringComparison.Ordinal)); Assert.Empty(Assert.Single(run.Results).GeneratedSources);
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
