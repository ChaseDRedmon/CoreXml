using System.Reflection;
using System.Runtime.Loader;
using System.Text;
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

[NonParallelizable]
public sealed class GeneratedOptionsConstructorTests
{
    private static readonly System.Collections.Immutable.ImmutableArray<MetadataReference> References = CoreXml.TestSupport.RoslynTestReferences.Full;

    [Test]
    public void Implicit_zero_is_preserved_and_options_constructor_is_public_nullable_and_generated()
    {
        var (output, run) = Generate("public class Model {} [XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext {}"); Valid(output, run);
        var constructors = output.GetTypeByMetadataName("Context")!.InstanceConstructors;
        constructors.Length.ShouldBe(2); constructors.ShouldAllMatch(c => c.DeclaredAccessibility.ShouldBe(Accessibility.Public));
        constructors.Where(c => c.Parameters.Length == 0).ShouldHaveSingleItem();
        var parameter = constructors.Where(c => c.Parameters.Length == 1).ShouldHaveSingleItem().Parameters[0];
        parameter.Name.ShouldBe("options"); parameter.RefKind.ShouldBe(RefKind.None); parameter.Type.NullableAnnotation.ShouldBe(NullableAnnotation.Annotated);
        parameter.Type.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString().ShouldBe("CoreXml.XmlSerializerOptions");
        constructors.ShouldAllMatch(c => c.DeclaringSyntaxReferences.ShouldHaveSingleItem().SyntaxTree.FilePath.ShouldEndWith(".XmlSerializer.g.cs",Shouldly.Case.Sensitive));
    }

    [Test]
    public void Private_zero_body_is_only_used_by_Default_not_the_generated_options_route()
    {
        Execute("""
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
            """).ShouldBe("ok");
    }
    [TestCase("public Context(XmlSerializerOptions options):base(options) {}")]
    [TestCase("public Context(XmlSerializerOptions? options):base(options) {}")]
    [TestCase("private Context(XmlSerializerOptions? config):base(config) {}")]
    [TestCase("public Context(XmlSerializerOptions? options=null):base(options) {}")]
    [TestCase("[Obsolete(\"old\")] public Context(XmlSerializerOptions? options):base(options) {}")]
    [TestCase("[Obsolete(\"old\",true)] public Context(XmlSerializerOptions? options):base(options) {}")]
    public void Existing_value_options_constructor_across_partials_is_owned_by_the_user(string declaration)
    {
        foreach (bool reverse in new[] { false, true })
        {
            string first = "public class Model {} [XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext {public Context(){}}";
            string second = "public partial class Context {" + declaration + "}";
            var (output, run) = Generate(reverse ? [second, first] : [first, second]); Valid(output, run);
            var constructors = output.GetTypeByMetadataName("Context")!.InstanceConstructors;
            constructors.Length.ShouldBe(2);
            var options = constructors.Where(c => c.Parameters.Length == 1).ShouldHaveSingleItem();
            options.DeclaringSyntaxReferences.ShouldHaveSingleItem().SyntaxTree.FilePath.ShouldNotContain(".g.cs",Shouldly.Case.Sensitive);
            options.DeclaredAccessibility.ShouldBe(declaration.StartsWith("private", StringComparison.Ordinal) ? Accessibility.Private : Accessibility.Public);
            options.Parameters[0].IsOptional.ShouldBe(declaration.Contains("=null", StringComparison.Ordinal));
        }
    }
    [TestCase("ref")] [TestCase("in")] [TestCase("out")]
    public void By_reference_constructor_does_not_suppress_the_distinct_value_constructor(string modifier)
    {
        string assign = string.Equals(modifier, "out", StringComparison.Ordinal) ? "options=new XmlSerializerOptions();" : "";
        Execute("public class Model {} [XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext {public string Mode=\"generated\"; public Context(){} public Context(" + modifier + " XmlSerializerOptions? options){" + assign + "Mode=\"user\";}}" +
            "public static class Consumer {public static string Run(){XmlSerializerOptions? options=null; var user=new Context(" + modifier + " options); var generated=new Context((XmlSerializerOptions?)null); if(user.Mode!=\"user\" || generated.Mode!=\"generated\" || !generated.Options.IsReadOnly) throw new Exception(\"route\"); return \"ok\";}}").ShouldBe("ok");
    }
    [TestCase(false)] [TestCase(true)]
    public void Zero_primary_constructor_preserves_legacy_generation_without_an_invalid_base_initializer(bool reverse)
    {
        string first = "public class Model {} [XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext {}";
        string second = "public partial class Context() {}";
        string[] ordered = reverse ? [second, first] : [first, second];
        var (output, run) = Generate(ordered); Valid(output, run);
        run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString().Split('\n').Any(l => l.Contains("public Context(", StringComparison.Ordinal)).ShouldBeFalse();
        output.GetTypeByMetadataName("Context")!.InstanceConstructors.ShouldHaveSingleItem().Parameters.ShouldBeEmpty();
        Execute([..ordered, "public static class Consumer {public static string Run()=>Context.Default.Model.Type==typeof(Model) ? \"ok\" : \"wrong\";}"]).ShouldBe("ok");
    }
    [TestCase("Options")] [TestCase("@event")]
    public void Escaped_names_and_context_named_Options_have_real_generated_options_constructors(string name)
    {
        Execute("public class Model {} [XmlSerializable(typeof(Model))] public partial class " + name + " : XmlSerializerContext {}" +
            "public static class Consumer {public static string Run(){var options=new XmlSerializerOptions(); var value=new " + name + "(options); return object.ReferenceEquals(value.Options,options) && object.ReferenceEquals(value.Model," + name + ".Default.Model) ? \"ok\" : \"wrong\";}}").ShouldBe("ok");
    }
    [TestCase("property")] [TestCase("field")]
    public void Required_members_are_not_promised_initialized_by_the_generated_options_constructor(string kind)
    {
        string member = string.Equals(kind, "property", StringComparison.Ordinal) ? "public required string State{get;set;}" : "public required string State;";
        string context = "public class Model {} [XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext {" + member + " [System.Diagnostics.CodeAnalysis.SetsRequiredMembers] private Context(){State=\"zero\";}}";
        var (output, run) = Generate(context + "public static class Consumer {public static Context Create()=>new Context(new XmlSerializerOptions());}");
        run.Diagnostics.ShouldBeEmpty(); output.GetDiagnostics().Any(d => string.Equals(d.Id, "CS9035", StringComparison.Ordinal)).ShouldBeTrue();
        var constructor = output.GetTypeByMetadataName("Context")!.InstanceConstructors.Where(c => c.Parameters.Length == 1).ShouldHaveSingleItem();
        constructor.GetAttributes().Any(a => string.Equals(a.AttributeClass?.Name, "SetsRequiredMembersAttribute", StringComparison.Ordinal)).ShouldBeFalse();
        Execute(context + "public static class Consumer {public static string Run(){var value=new Context(new XmlSerializerOptions()){State=\"provided\"}; return value.State==\"provided\" && Context.Default.State==\"zero\" ? \"ok\" : \"wrong\";}}").ShouldBe("ok");
    }

    [Test]
    public void Nullable_initialization_diagnostics_are_not_hidden_when_the_zero_body_is_bypassed()
    {
        var (output, run) = Generate("public class Model {} [XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext {public string State{get;set;} public Context(){State=\"zero\";}}");
        run.Diagnostics.ShouldBeEmpty(); output.GetDiagnostics().Any(d => string.Equals(d.Id, "CS8618", StringComparison.Ordinal)).ShouldBeTrue();
    }
    [TestCase("new Context(null)")]
    [TestCase("new Context(default)")]
    [TestCase("new Context(new())")]
    [TestCase("null-initializer")]
    public void Ambiguous_untyped_arguments_and_constructor_initializers_remain_visible_compiler_errors(string call)
    {
        string initializer = string.Equals(call, "null-initializer", StringComparison.Ordinal) ? "public Context(int ignored):this(null){}" : "";
        string consumer = string.Equals(call, "null-initializer", StringComparison.Ordinal) ? "" : "public static class Consumer {public static Context Create()=>" + call + ";}";
        var (output, run) = Generate("public class Model {} [XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext {public Context(){} public Context(string? text){}" + initializer + "}" + consumer);
        run.Diagnostics.ShouldBeEmpty(); output.GetDiagnostics().Any(d => string.Equals(d.Id, "CS0121", StringComparison.Ordinal)).ShouldBeTrue();
    }

    [Test]
    public void Typed_forms_keep_explicit_routes_while_object_and_params_calls_select_the_new_exact_overload()
    {
        Execute("""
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
            """).ShouldBe("ok");
    }

    [Test]
    public void Generated_path_binds_and_freezes_by_identity_preserves_converters_and_isolates_metadata_from_options()
    {
        var options = new XmlSerializerOptions { IgnoreNullValues = true, WriteIndented = true, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        var converter = new OffsetIntConverter(); options.Converters.Add(converter);
        var context = new ConstructorContext(options);
        context.Options.ShouldBeSameAs(options); options.TypeInfoResolver.ShouldBeSameAs(context); options.IsReadOnly.ShouldBeTrue();
        options.WriteIndented.ShouldBeTrue(); options.Converters.ShouldHaveSingleItem().ShouldBeSameAs(converter);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => options.MaxDepth = 1);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => options.Converters.Clear());
        string xml = Serializer.Serialize(new ConstructorModel { Value = 7 }, context);
        xml.ShouldContain("107",Shouldly.Case.Sensitive); xml.ShouldNotContain("nil=",Shouldly.Case.Sensitive); Serializer.Deserialize<ConstructorModel>(xml, context)!.Value.ShouldBe(7);
        ShouldlyTestExtensions.ShouldThrowExact<CoreXml.XmlProcessingException>(() => Serializer.Deserialize<ConstructorModel>("<wire><unknown/></wire>", context));
        var plain = new ConstructorContext(null); plain.Options.ShouldNotBeSameAs(options); plain.Options.TypeInfoResolver.ShouldBeSameAs(plain);
        plain.Entry.ShouldBeSameAs(context.Entry); ConstructorContext.Default.Entry.ShouldBeSameAs(context.Entry);
        Serializer.Serialize(new ConstructorModel { Value = 7 }, plain).ShouldContain("<Value>7</Value>",Shouldly.Case.Sensitive);
        Serializer.Serialize(new ConstructorModel(), plain).ShouldContain("nil=",Shouldly.Case.Sensitive);
    }

    [Test]
    public void All_eight_serializer_routes_use_the_real_generated_constructor_options_and_leave_streams_open()
    {
        var options = new XmlSerializerOptions { IgnoreNullValues = true }; options.Converters.Add(new OffsetIntConverter());
        var context = new ConstructorContext(options); var model = new ConstructorModel { Value = 7 };
        string xml = Serializer.Serialize(model, context); xml.ShouldContain("<Value>107</Value>",Shouldly.Case.Sensitive); xml.ShouldNotContain("nil=",Shouldly.Case.Sensitive);
        Serializer.Serialize(model, typeof(ConstructorModel), context).ShouldBe(xml);
        byte[] bytes = Serializer.SerializeToUtf8Bytes(model, context); Encoding.UTF8.GetString(bytes).ShouldBe(xml);
        using var output = new MemoryStream(); Serializer.Serialize(output, model, context);
        output.CanWrite.ShouldBeTrue(); output.ToArray().ShouldBe(bytes);
        Serializer.Deserialize<ConstructorModel>(xml, context)!.Value.ShouldBe(7);
        Serializer.Deserialize(xml, typeof(ConstructorModel), context).ShouldBeOfType<ConstructorModel>().Value.ShouldBe(7);
        using var input = new MemoryStream(bytes); Serializer.Deserialize<ConstructorModel>(input, context)!.Value.ShouldBe(7); input.CanRead.ShouldBeTrue();
        Serializer.Deserialize<ConstructorModel>(bytes.AsSpan(), context)!.Value.ShouldBe(7);
        context.Options.ShouldBeSameAs(options); options.TypeInfoResolver.ShouldBeSameAs(context); options.IsReadOnly.ShouldBeTrue();
    }
    [TestCase(false,true)] [TestCase(true,false)] [TestCase(true,true)]
    public void Generated_path_rejects_frozen_or_resolved_options_without_mutation_or_resolver_queries(bool frozen, bool resolved)
    {
        var resolver = new CountingResolver(); var converter = new OffsetIntConverter();
        var options = new XmlSerializerOptions { WriteIndented = true, AllowDtd = true, MaxDepth = 9, MaxCharactersInDocument = 1024,
            MaxCharactersFromEntities = 256, TypeInfoResolver = resolved ? resolver : null };
        options.Converters.Add(converter); if (frozen) options.MakeReadOnly();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => new ConstructorContext(options));
        options.IsReadOnly.ShouldBe(frozen); options.TypeInfoResolver.ShouldBeSameAs(resolved ? resolver : null); resolver.Queries.ShouldBe(0);
        options.WriteIndented.ShouldBeTrue(); options.AllowDtd.ShouldBeTrue(); options.MaxDepth.ShouldBe(9);
        options.MaxCharactersInDocument.ShouldBe(1024); options.MaxCharactersFromEntities.ShouldBe(256);
        options.Converters.ShouldHaveSingleItem().ShouldBeSameAs(converter);
    }

    [Test]
    public void Generated_construction_does_not_create_models_and_safely_published_options_support_parallel_roundtrips()
    {
        var unused = new ConstructorUnconstructedContext(new XmlSerializerOptions()); _ = unused.Entry;
        ConstructorUnconstructedModel.Constructed.ShouldBe(0);
        var context = new ConstructorContext(new XmlSerializerOptions { IgnoreNullValues = true });
        Parallel.For(0, 32, i => Serializer.Deserialize<ConstructorModel>(Serializer.Serialize(new ConstructorModel { Value = i }, context), context)!.Value.ShouldBe(i));
        (new ConstructorContext(new XmlSerializerOptions()).Entry).ShouldBeSameAs(context.Entry);
        new ConstructorContext(new XmlSerializerOptions()).Options.ShouldNotBeSameAs(context.Options);
    }
    [TestCase("dtd")] [TestCase("depth")] [TestCase("document")] [TestCase("entity")] [TestCase("external")] [TestCase("external-subset")]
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
            var error = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => { using var reader = bytes ? context.Options.CreateReader(stream) : context.Options.CreateReader(text); while(reader.Read()){} });
            error.Message.ShouldContain(message,Shouldly.Case.Sensitive);
            ParserErrorCode? code = policy switch { "depth" => ParserErrorCode.ElementNestingLimit, "document" => ParserErrorCode.DocumentLimit, "entity" => ParserErrorCode.EntityLimit, _ => null };
            if (code is { } quota)
            {
                var failure = error.InnerException.ShouldBeOfType<ParserFailure>();
                failure.Code.ShouldBe(quota); failure.RawMessage.ShouldBe(message);
            }
            context.Options.ShouldBeSameAs(options); options.IsReadOnly.ShouldBeTrue();
        }
    }

    private static string Execute(params string[] sources)
    {
        var (output, run) = Generate(sources); Valid(output, run);
        using var bytes = new MemoryStream(); var emitted = output.Emit(bytes); emitted.Success.ShouldBeTrue(string.Join('\n', emitted.Diagnostics)); bytes.Position=0;
        var load = new AssemblyLoadContext("stx-options-constructor-"+Guid.NewGuid().ToString("N"), isCollectible:true);
        try { return load.LoadFromStream(bytes).GetType("Consumer", true)!.GetMethod("Run", BindingFlags.Public|BindingFlags.Static)!.Invoke(null,null).ShouldBeOfType<string>(); }
        finally { load.Unload(); }
    }
    private static (Compilation Output, GeneratorDriverRunResult Run) Generate(params string[] sources)
    {
        var parse = new CSharpParseOptions(LanguageVersion.CSharp14);
        var trees = sources.Select((s,i) => CSharpSyntaxTree.ParseText("#nullable enable\nusing System; using CoreXml; using CoreXml.Serialization;\n"+s,
            parse, path:"OptionsConstructor"+i+".cs"));
        var input = CSharpCompilation.Create("OptionsConstructor_"+Guid.NewGuid().ToString("N"), trees, References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions:NullableContextOptions.Enable));
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()], parseOptions: parse);
        driver=driver.RunGeneratorsAndUpdateCompilation(input, out var output, out _); return (output,driver.GetRunResult());
    }
    private static void Valid(Compilation output, GeneratorDriverRunResult run)
    {
        run.Diagnostics.ShouldBeEmpty(); output.GetDiagnostics().Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning).ShouldBeEmpty();
    }
    private sealed class CountingResolver : IXmlTypeInfoResolver {internal int Queries; public XmlTypeInfo? GetTypeInfo(Type type){Queries++; return null;}}
    private sealed class OffsetIntConverter : XmlConverter<int>
    {
        public override int Read(CoreXmlReader reader,XmlSerializerOptions options)=>reader.ReadElementContentAsInt()-100;
        public override void Write(global::CoreXml.CoreXmlWriter writer,int value,XmlSerializerOptions options)=>writer.WriteValue(value+100);
    }
}

[XmlRoot("wire")]
public class ConstructorModel {public int Value{get;set;} public string? Label{get;set;}}
[XmlSerializable(typeof(ConstructorModel),TypeInfoPropertyName="Entry")]
public partial class ConstructorContext : XmlSerializerContext;
public class ConstructorUnconstructedModel {public static int Constructed; public ConstructorUnconstructedModel()=>Interlocked.Increment(ref Constructed);}
[XmlSerializable(typeof(ConstructorUnconstructedModel),TypeInfoPropertyName="Entry")]
public partial class ConstructorUnconstructedContext : XmlSerializerContext;
