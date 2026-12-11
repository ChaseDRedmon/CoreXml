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

public sealed class GeneratedOptionsConstructorTests
{
    private static readonly MetadataReference[] References = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
        .Split(Path.PathSeparator).Select(p => MetadataReference.CreateFromFile(p))
        .Append(MetadataReference.CreateFromFile(typeof(XmlSerializerContext).Assembly.Location)).ToArray();

    [Fact]
    public void Implicit_zero_is_preserved_and_options_constructor_is_public_nullable_and_generated()
    {
        var (output, run) = Generate("public class Model {} [XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext {}"); Valid(output, run);
        var constructors = output.GetTypeByMetadataName("Context")!.InstanceConstructors;
        Assert.Equal(2, constructors.Length); Assert.All(constructors, c => Assert.Equal(Accessibility.Public, c.DeclaredAccessibility));
        Assert.Single(constructors, c => c.Parameters.Length == 0);
        var parameter = Assert.Single(constructors, c => c.Parameters.Length == 1).Parameters[0];
        Assert.Equal("options", parameter.Name); Assert.Equal(RefKind.None, parameter.RefKind); Assert.Equal(NullableAnnotation.Annotated, parameter.Type.NullableAnnotation);
        Assert.Equal("System.Text.Xml.XmlSerializerOptions", parameter.Type.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString());
        Assert.All(constructors, c => Assert.EndsWith(".XmlSerializer.g.cs", Assert.Single(c.DeclaringSyntaxReferences).SyntaxTree.FilePath));
    }

    [Fact]
    public void Private_zero_body_is_only_used_by_Default_not_the_generated_options_route()
    {
        Assert.Equal("ok", Execute("""
            public class Model {}
            [XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext {
                public static int ZeroCalls; public string Mode="field";
                private Context(){ZeroCalls++; Mode="zero";}
            }
            public static class Consumer {public static string Run(){
                var options=new XmlSerializerOptions(); var value=new Context(options);
                if(Context.ZeroCalls!=0 || value.Mode!="field" || !object.ReferenceEquals(value.Options,options)) throw new Exception("zero body called");
                if(Context.Default.Mode!="zero" || Context.ZeroCalls!=1) throw new Exception("default");
                return "ok";
            }}
            """));
    }

    [Theory]
    [InlineData("public Context(XmlSerializerOptions options):base(options) {}")]
    [InlineData("public Context(XmlSerializerOptions? options):base(options) {}")]
    [InlineData("private Context(XmlSerializerOptions? config):base(config) {}")]
    [InlineData("public Context(XmlSerializerOptions? options=null):base(options) {}")]
    [InlineData("[Obsolete(\"old\")] public Context(XmlSerializerOptions? options):base(options) {}")]
    [InlineData("[Obsolete(\"old\",true)] public Context(XmlSerializerOptions? options):base(options) {}")]
    public void Existing_value_options_constructor_across_partials_is_owned_by_the_user(string declaration)
    {
        foreach (bool reverse in new[] { false, true })
        {
            string first = "public class Model {} [XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext {public Context(){}}";
            string second = "public partial class Context {" + declaration + "}";
            var (output, run) = Generate(reverse ? [second, first] : [first, second]); Valid(output, run);
            var constructors = output.GetTypeByMetadataName("Context")!.InstanceConstructors;
            Assert.Equal(2, constructors.Length);
            var options = Assert.Single(constructors, c => c.Parameters.Length == 1);
            Assert.DoesNotContain(".g.cs", Assert.Single(options.DeclaringSyntaxReferences).SyntaxTree.FilePath);
            Assert.Equal(declaration.StartsWith("private", StringComparison.Ordinal) ? Accessibility.Private : Accessibility.Public, options.DeclaredAccessibility);
            Assert.Equal(declaration.Contains("=null", StringComparison.Ordinal), options.Parameters[0].IsOptional);
        }
    }

    [Theory]
    [InlineData("ref")] [InlineData("in")] [InlineData("out")]
    public void By_reference_constructor_does_not_suppress_the_distinct_value_constructor(string modifier)
    {
        string assign = string.Equals(modifier, "out", StringComparison.Ordinal) ? "options=new XmlSerializerOptions();" : "";
        Assert.Equal("ok", Execute("public class Model {} [XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext {public string Mode=\"generated\"; public Context(){} public Context(" + modifier + " XmlSerializerOptions? options){" + assign + "Mode=\"user\";}}" +
            "public static class Consumer {public static string Run(){XmlSerializerOptions? options=null; var user=new Context(" + modifier + " options); var generated=new Context((XmlSerializerOptions?)null); if(user.Mode!=\"user\" || generated.Mode!=\"generated\" || !generated.Options.IsReadOnly) throw new Exception(\"route\"); return \"ok\";}}"));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Zero_primary_constructor_preserves_legacy_generation_without_an_invalid_base_initializer(bool reverse)
    {
        string first = "public class Model {} [XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext {}";
        string second = "public partial class Context() {}";
        string[] ordered = reverse ? [second, first] : [first, second];
        var (output, run) = Generate(ordered); Valid(output, run);
        Assert.DoesNotContain(Assert.Single(Assert.Single(run.Results).GeneratedSources).SourceText.ToString().Split('\n'), l => l.Contains("public Context(", StringComparison.Ordinal));
        Assert.Empty(Assert.Single(output.GetTypeByMetadataName("Context")!.InstanceConstructors).Parameters);
        Assert.Equal("ok", Execute([..ordered, "public static class Consumer {public static string Run()=>Context.Default.Model.Type==typeof(Model) ? \"ok\" : \"wrong\";}"]));
    }

    [Theory]
    [InlineData("Options")] [InlineData("@event")]
    public void Escaped_names_and_context_named_Options_have_real_generated_options_constructors(string name)
    {
        Assert.Equal("ok", Execute("public class Model {} [XmlSerializable(typeof(Model))] public partial class " + name + " : XmlSerializerContext {}" +
            "public static class Consumer {public static string Run(){var options=new XmlSerializerOptions(); var value=new " + name + "(options); return object.ReferenceEquals(value.Options,options) && object.ReferenceEquals(value.Model," + name + ".Default.Model) ? \"ok\" : \"wrong\";}}"));
    }

    [Theory]
    [InlineData("property")] [InlineData("field")]
    public void Required_members_are_not_promised_initialized_by_the_generated_options_constructor(string kind)
    {
        string member = string.Equals(kind, "property", StringComparison.Ordinal) ? "public required string State{get;set;}" : "public required string State;";
        string context = "public class Model {} [XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext {" + member + " [System.Diagnostics.CodeAnalysis.SetsRequiredMembers] private Context(){State=\"zero\";}}";
        var (output, run) = Generate(context + "public static class Consumer {public static Context Create()=>new Context(new XmlSerializerOptions());}");
        Assert.Empty(run.Diagnostics); Assert.Contains(output.GetDiagnostics(), d => string.Equals(d.Id, "CS9035", StringComparison.Ordinal));
        var constructor = Assert.Single(output.GetTypeByMetadataName("Context")!.InstanceConstructors, c => c.Parameters.Length == 1);
        Assert.DoesNotContain(constructor.GetAttributes(), a => string.Equals(a.AttributeClass?.Name, "SetsRequiredMembersAttribute", StringComparison.Ordinal));
        Assert.Equal("ok", Execute(context + "public static class Consumer {public static string Run(){var value=new Context(new XmlSerializerOptions()){State=\"provided\"}; return value.State==\"provided\" && Context.Default.State==\"zero\" ? \"ok\" : \"wrong\";}}"));
    }

    [Fact]
    public void Nullable_initialization_diagnostics_are_not_hidden_when_the_zero_body_is_bypassed()
    {
        var (output, run) = Generate("public class Model {} [XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext {public string State{get;set;} public Context(){State=\"zero\";}}");
        Assert.Empty(run.Diagnostics); Assert.Contains(output.GetDiagnostics(), d => string.Equals(d.Id, "CS8618", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("new Context(null)")]
    [InlineData("new Context(default)")]
    [InlineData("new Context(new())")]
    [InlineData("null-initializer")]
    public void Ambiguous_untyped_arguments_and_constructor_initializers_remain_visible_compiler_errors(string call)
    {
        string initializer = string.Equals(call, "null-initializer", StringComparison.Ordinal) ? "public Context(int ignored):this(null){}" : "";
        string consumer = string.Equals(call, "null-initializer", StringComparison.Ordinal) ? "" : "public static class Consumer {public static Context Create()=>" + call + ";}";
        var (output, run) = Generate("public class Model {} [XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext {public Context(){} public Context(string? text){}" + initializer + "}" + consumer);
        Assert.Empty(run.Diagnostics); Assert.Contains(output.GetDiagnostics(), d => string.Equals(d.Id, "CS0121", StringComparison.Ordinal));
    }

    [Fact]
    public void Typed_forms_keep_explicit_routes_while_object_and_params_calls_select_the_new_exact_overload()
    {
        Assert.Equal("ok", Execute("""
            public class Model {}
            [XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext {
                public string Mode="generated"; public Context(){} public Context(string? text){Mode="string";}
            }
            [XmlSerializable(typeof(Model))] public partial class ObjectContext : XmlSerializerContext {
                public string Mode="generated"; public ObjectContext(){} public ObjectContext(object? value){Mode="object";}
            }
            [XmlSerializable(typeof(Model))] public partial class ParamsContext : XmlSerializerContext {
                public string Mode="generated"; public ParamsContext(){} public ParamsContext(params object[] values){Mode="params";}
            }
            public static class Consumer {public static string Run(){
                Context zero=new(); Context a=new((XmlSerializerOptions?)null); Context b=new(default(XmlSerializerOptions)); Context c=new(new XmlSerializerOptions());
                if(!a.Options.IsReadOnly || !b.Options.IsReadOnly || !c.Options.IsReadOnly || zero.Options.TypeInfoResolver!=zero) throw new Exception("forms");
                if(new Context((string?)null).Mode!="string" || new ObjectContext(new XmlSerializerOptions()).Mode!="generated" || new ObjectContext((object?)null).Mode!="object") throw new Exception("object");
                if(new ParamsContext(new XmlSerializerOptions()).Mode!="generated" || new ParamsContext(new object[]{new XmlSerializerOptions()}).Mode!="params") throw new Exception("params");
                return "ok";
            }}
            """));
    }

    [Fact]
    public void Generated_path_binds_and_freezes_by_identity_preserves_converters_and_isolates_metadata_from_options()
    {
        var options = new XmlSerializerOptions { IgnoreNullValues = true, WriteIndented = true, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        var converter = new OffsetIntConverter(); options.Converters.Add(converter);
        var context = new ConstructorContext(options);
        Assert.Same(options, context.Options); Assert.Same(context, options.TypeInfoResolver); Assert.True(options.IsReadOnly);
        Assert.True(options.WriteIndented); Assert.Same(converter, Assert.Single(options.Converters));
        Assert.Throws<InvalidOperationException>(() => options.MaxDepth = 1);
        Assert.Throws<InvalidOperationException>(() => options.Converters.Clear());
        string xml = Serializer.Serialize(new ConstructorModel { Value = 7 }, context);
        Assert.Contains("107", xml); Assert.DoesNotContain("nil=", xml); Assert.Equal(7, Serializer.Deserialize<ConstructorModel>(xml, context)!.Value);
        Assert.Throws<System.Text.Xml.XmlProcessingException>(() => Serializer.Deserialize<ConstructorModel>("<wire><unknown/></wire>", context));
        var plain = new ConstructorContext(null); Assert.NotSame(options, plain.Options); Assert.Same(plain, plain.Options.TypeInfoResolver);
        Assert.Same(context.Entry, plain.Entry); Assert.Same(context.Entry, ConstructorContext.Default.Entry);
        Assert.Contains("<Value>7</Value>", Serializer.Serialize(new ConstructorModel { Value = 7 }, plain));
        Assert.Contains("nil=", Serializer.Serialize(new ConstructorModel(), plain));
    }

    [Fact]
    public void All_eight_serializer_routes_use_the_real_generated_constructor_options_and_leave_streams_open()
    {
        var options = new XmlSerializerOptions { IgnoreNullValues = true }; options.Converters.Add(new OffsetIntConverter());
        var context = new ConstructorContext(options); var model = new ConstructorModel { Value = 7 };
        string xml = Serializer.Serialize(model, context); Assert.Contains("<Value>107</Value>", xml); Assert.DoesNotContain("nil=", xml);
        Assert.Equal(xml, Serializer.Serialize(model, typeof(ConstructorModel), context));
        byte[] bytes = Serializer.SerializeToUtf8Bytes(model, context); Assert.Equal(xml, Encoding.UTF8.GetString(bytes));
        using var output = new MemoryStream(); Serializer.Serialize(output, model, context);
        Assert.True(output.CanWrite); Assert.Equal(bytes, output.ToArray());
        Assert.Equal(7, Serializer.Deserialize<ConstructorModel>(xml, context)!.Value);
        Assert.Equal(7, Assert.IsType<ConstructorModel>(Serializer.Deserialize(xml, typeof(ConstructorModel), context)).Value);
        using var input = new MemoryStream(bytes); Assert.Equal(7, Serializer.Deserialize<ConstructorModel>(input, context)!.Value); Assert.True(input.CanRead);
        Assert.Equal(7, Serializer.Deserialize<ConstructorModel>(bytes.AsSpan(), context)!.Value);
        Assert.Same(options, context.Options); Assert.Same(context, options.TypeInfoResolver); Assert.True(options.IsReadOnly);
    }

    [Theory]
    [InlineData(false, true)] [InlineData(true, false)] [InlineData(true, true)]
    public void Generated_path_rejects_frozen_or_resolved_options_without_mutation_or_resolver_queries(bool frozen, bool resolved)
    {
        var resolver = new CountingResolver(); var converter = new OffsetIntConverter();
        var options = new XmlSerializerOptions { WriteIndented = true, AllowDtd = true, MaxDepth = 9, MaxCharactersInDocument = 1024,
            MaxCharactersFromEntities = 256, TypeInfoResolver = resolved ? resolver : null };
        options.Converters.Add(converter); if (frozen) options.MakeReadOnly();
        Assert.Throws<InvalidOperationException>(() => new ConstructorContext(options));
        Assert.Equal(frozen, options.IsReadOnly); Assert.Same(resolved ? resolver : null, options.TypeInfoResolver); Assert.Equal(0, resolver.Queries);
        Assert.True(options.WriteIndented); Assert.True(options.AllowDtd); Assert.Equal(9, options.MaxDepth);
        Assert.Equal(1024, options.MaxCharactersInDocument); Assert.Equal(256, options.MaxCharactersFromEntities);
        Assert.Same(converter, Assert.Single(options.Converters));
    }

    [Fact]
    public void Generated_construction_does_not_create_models_and_safely_published_options_support_parallel_roundtrips()
    {
        var unused = new ConstructorUnconstructedContext(new XmlSerializerOptions()); _ = unused.Entry;
        Assert.Equal(0, ConstructorUnconstructedModel.Constructed);
        var context = new ConstructorContext(new XmlSerializerOptions { IgnoreNullValues = true });
        Parallel.For(0, 32, i => Assert.Equal(i, Serializer.Deserialize<ConstructorModel>(Serializer.Serialize(new ConstructorModel { Value = i }, context), context)!.Value));
        Assert.Same(context.Entry, new ConstructorContext(new XmlSerializerOptions()).Entry);
        Assert.NotSame(context.Options, new ConstructorContext(new XmlSerializerOptions()).Options);
    }

    [Theory]
    [InlineData("dtd")] [InlineData("depth")] [InlineData("document")] [InlineData("entity")] [InlineData("external")] [InlineData("external-subset")]
    // Legacy test name retained; reader policies now run through the shipping owned reader.
    public void Generated_constructor_preserves_native_reader_policies_for_Stream_and_TextReader(string policy)
    {
        var options = new XmlSerializerOptions(); string xml, message;
        switch (policy)
        {
            case "dtd": xml="<!DOCTYPE r [<!ENTITY e 'value'>]><r>&e;</r>"; message="DTD"; break;
            case "depth": options.MaxDepth=1; xml="<r><child/></r>"; message="XML element nesting limit exceeded."; break;
            case "document": options.MaxCharactersInDocument=32; xml="<r>"+new string('x',64)+"</r>"; message="XML document character limit exceeded."; break;
            case "entity": options.AllowDtd=true; options.MaxCharactersFromEntities=4; xml="<!DOCTYPE r [<!ENTITY e '12345'>]><r>&e;</r>"; message="XML expanded entity character limit exceeded."; break;
            case "external": options.AllowDtd=true; xml="<!DOCTYPE r [<!ENTITY e SYSTEM 'urn:blocked'>]><r>&e;</r>"; message="External XML entities and DTDs are not permitted."; break;
            default: options.AllowDtd=true; xml="<!DOCTYPE r SYSTEM 'urn:blocked'><r/>"; message="External XML entities and DTDs are not permitted."; break;
        }
        var context = new ConstructorContext(options);
        foreach (bool bytes in new[] { false, true })
        {
            using var text = new StringReader(xml); using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
            var error = Assert.Throws<XmlProcessingException>(() => { using var reader = bytes ? context.Options.CreateReader(stream) : context.Options.CreateReader(text); while(reader.Read()){} });
            Assert.Contains(message, error.Message);
            ParserErrorCode? code = policy switch { "depth" => ParserErrorCode.ElementNestingLimit, "document" => ParserErrorCode.DocumentLimit, "entity" => ParserErrorCode.EntityLimit, _ => null };
            if (code is { } quota)
            {
                var failure = Assert.IsType<ParserFailure>(error.InnerException);
                Assert.Equal(quota, failure.Code); Assert.Equal(message, failure.RawMessage);
            }
            Assert.Same(options, context.Options); Assert.True(options.IsReadOnly);
        }
    }

    private static string Execute(params string[] sources)
    {
        var (output, run) = Generate(sources); Valid(output, run);
        using var bytes = new MemoryStream(); var emitted = output.Emit(bytes); Assert.True(emitted.Success, string.Join('\n', emitted.Diagnostics)); bytes.Position=0;
        var load = new AssemblyLoadContext("stx-options-constructor-"+Guid.NewGuid().ToString("N"), isCollectible:true);
        try { return Assert.IsType<string>(load.LoadFromStream(bytes).GetType("Consumer", true)!.GetMethod("Run", BindingFlags.Public|BindingFlags.Static)!.Invoke(null,null)); }
        finally { load.Unload(); }
    }
    private static (Compilation Output, GeneratorDriverRunResult Run) Generate(params string[] sources)
    {
        var parse = new CSharpParseOptions(LanguageVersion.CSharp14);
        var trees = sources.Select((s,i) => CSharpSyntaxTree.ParseText("#nullable enable\nusing System; using System.Text.Xml; using System.Text.Xml.Serialization;\n"+s,
            parse, path:"OptionsConstructor"+i+".cs"));
        var input = CSharpCompilation.Create("OptionsConstructor_"+Guid.NewGuid().ToString("N"), trees, References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions:NullableContextOptions.Enable));
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()], parseOptions: parse);
        driver=driver.RunGeneratorsAndUpdateCompilation(input, out var output, out _); return (output,driver.GetRunResult());
    }
    private static void Valid(Compilation output, GeneratorDriverRunResult run)
    {
        Assert.Empty(run.Diagnostics); Assert.Empty(output.GetDiagnostics().Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning));
    }
    private sealed class CountingResolver : IXmlTypeInfoResolver {internal int Queries; public XmlTypeInfo? GetTypeInfo(Type type){Queries++; return null;}}
    private sealed class OffsetIntConverter : XmlConverter<int>
    {
        public override int Read(CoreXmlReader reader,XmlSerializerOptions options)=>reader.ReadElementContentAsInt()-100;
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer,int value,XmlSerializerOptions options)=>writer.WriteValue(value+100);
    }
}

[XmlRoot("wire")]
public class ConstructorModel {public int Value{get;set;} public string? Label{get;set;}}
[XmlSerializable(typeof(ConstructorModel),TypeInfoPropertyName="Entry")]
public partial class ConstructorContext : XmlSerializerContext;
public class ConstructorUnconstructedModel {public static int Constructed; public ConstructorUnconstructedModel()=>Interlocked.Increment(ref Constructed);}
[XmlSerializable(typeof(ConstructorUnconstructedModel),TypeInfoPropertyName="Entry")]
public partial class ConstructorUnconstructedContext : XmlSerializerContext;
