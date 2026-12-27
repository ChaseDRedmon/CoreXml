using System.Globalization;
using System.Runtime.Loader;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using CoreXml.SourceGeneration;
using CoreXml.Serialization;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed partial class GeneratorTests
{
    [TestCase("public class Model { [XmlIgnore,XmlRequired] public string? Value {get;set;} }","Model")]
    [TestCase("public class Base { [XmlIgnore,XmlRequired] public string? Value {get;set;} } public class Model:Base {}","Model")]
    [TestCase("public class Base { [XmlIgnore,XmlRequired] public virtual string? Value {get;set;} } public class Model:Base { public override string? Value {get;set;} }","Model")]
    [TestCase("public class Base { [XmlIgnore] public virtual string? Value {get;set;} } public class Model:Base { [XmlRequired] public override string? Value {get;set;} }","Model")]
    [TestCase("public class Base { [XmlRequired] public virtual string? Value {get;set;} } public class Model:Base { [XmlIgnore] public override string? Value {get;set;} }","Model")]
    [TestCase("public class Base { [XmlRequired] public virtual string? Value {get;set;} } public class Model:Base { [XmlIgnore,XmlRequired] public override string? Value {get;set;} }","Model")]
    [TestCase("public class Model { [XmlIgnore,XmlRequired] public object? Value {get;init;} }","Model")]
    [TestCase("public class Model { [XmlIgnore,XmlRequired] public string? Value => throw new Exception(\"getter\"); }","Model")]
    [TestCase("public class Model { public Bad? Child {get;set;} } public class Bad { [XmlIgnore,XmlRequired] public string? Value {get;set;} }","Bad")]
    public void Ignore_required_conflicts_diagnose_before_filtering_and_good_sibling_executes(string model, string badType)
    {
        model = "#nullable enable\nusing System; using CoreXml.Serialization; " + model.Replace("public class Model", "public partial class Model", StringComparison.Ordinal) +
            " public static class Probe { public static int Calls; } public partial class Model { public Model(){Probe.Calls++;} } public class GoodModel { [XmlRequired] public string? Value {get;set;} }";
        const string badContext = "using CoreXml.Serialization; [XmlSerializable(typeof(Model))] public partial class BadContext:XmlSerializerContext {}";
        const string goodContext = "using CoreXml.Serialization; [XmlSerializable(typeof(GoodModel))] public partial class GoodContext:XmlSerializerContext {}";
        string consumer = "using System; using CoreXml; using CoreXml.Serialization.Metadata; public static class Consumer { public static string Run() { if(Probe.Calls!=0) throw new Exception(\"construction\"); try {ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(" + badType + ")); throw new Exception(\"missing reflection rejection\");} catch(InvalidOperationException e){if(e.Message!=\"Conflicting XmlIgnore and XmlRequired on property 'Value'.\") throw;} if(Probe.Calls!=0) throw new Exception(\"factory\"); var context=GoodContext.Default; var value=new GoodModel {Value=\"ok\"}; if(XmlSerializer.Deserialize<GoodModel>(XmlSerializer.Serialize(value,context),context)?.Value!=\"ok\") throw new Exception(\"sibling roundtrip\"); return \"ok\"; } }";
        foreach (bool reverse in new[] { false, true })
        {
            string[] sources = [model, badContext, goodContext, consumer];
            var (output, run) = GenerateSources(reverse ? sources.Reverse().ToArray() : sources);
            run.Results.ShouldHaveSingleItem().Exception.ShouldBeNull();
            run.Diagnostics.Any(d => string.Equals(d.Id, "CXMLG002", StringComparison.Ordinal) && d.Severity == DiagnosticSeverity.Error && d.GetMessage(CultureInfo.InvariantCulture).Contains("property 'Value' has conflicting XmlIgnore and XmlRequired attributes", StringComparison.Ordinal)).ShouldBeTrue();
            run.Diagnostics.Any(d => !string.Equals(d.Id, "CXMLG002", StringComparison.Ordinal)).ShouldBeFalse();
            run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString().ShouldContain("partial class GoodContext",Shouldly.Case.Sensitive);
            output.GetDiagnostics().Any(d => string.Equals(d.Id, "CS0534", StringComparison.Ordinal)).ShouldBeTrue(); // rejected BadContext has no generated abstract-method implementation.
            // Assert the negative project first. Only remove its rejected declaration to execute the independently emitted sibling.
            var sibling = output.RemoveSyntaxTrees(output.SyntaxTrees.Single(t => string.Equals(t.ToString(), badContext, StringComparison.Ordinal)));
            EmitHintConsumer(sibling).ShouldBe("ok");
        }
    }
    [TestCase("direct")] [TestCase("inherited")] [TestCase("hiding")] [TestCase("excluded")]
    public void Ordinary_ignore_required_and_effective_admission_execute_in_public_generated_consumers(string shape)
    {
        const string required = "[XmlElement(\"required\",Namespace=\"urn:member\"),XmlRequired] public virtual string? Value {get;set;}";
        string model = shape switch {
            "inherited" => "public class Base {" + required + "} public partial class Model:Base { public override string? Value {get;set;} }",
            "hiding" => "public class Base { [XmlRequired] public string? Secret {get;set;} } public partial class Model:Base {" + required + "[XmlIgnore] public new string? Secret {get=>throw new Exception(\"ignored hidden\");set=>throw new Exception(\"ignored hidden\");} }",
            "excluded" => "public partial class Model {" + required + "[XmlIgnore,XmlRequired] public static int Static {get=>throw new Exception();set=>throw new Exception();} [XmlIgnore,XmlRequired] public int this[int i] {get=>throw new Exception();set=>throw new Exception();} [XmlIgnore,XmlRequired] public string? PrivateGetter {private get=>throw new Exception();set=>throw new Exception();} [XmlIgnore,XmlRequired] private string? Private {get=>throw new Exception();set=>throw new Exception();} }",
            _ => "public partial class Model {" + required + "}"
        };
        model = "#nullable enable\nusing System; using System.Collections.Generic; using CoreXml.Serialization; " + model + """
            public static class Probe { public static int Calls; }
            [XmlRoot("wire",Namespace="urn:root")] public partial class Model {
                public Model(){Probe.Calls++;}
                [XmlIgnore] public object? Unsupported {get=>throw new Exception("ignored");init=>throw new Exception("ignored");}
                [XmlIgnore] public Dictionary<int,object>? BadDictionary {get=>throw new Exception("ignored");set=>throw new Exception("ignored");}
                [XmlIgnore] public int[,]? Matrix {get=>throw new Exception("ignored");set=>throw new Exception("ignored");}
                [XmlIgnore,XmlElement("bad:name"),XmlAttribute("xmlns")] public object? BadMapping {get=>throw new Exception("ignored");set=>throw new Exception("ignored");}
            }
            """;
        const string context = "using CoreXml.Serialization; [XmlSerializable(typeof(Model))] public partial class Context:XmlSerializerContext {}";
        foreach (bool reverse in new[] { false, true })
        {
            string[] sources = [model, context, IgnoreRequiredConsumer];
            var (output, run) = GenerateSources(reverse ? sources.Reverse().ToArray() : sources);
            run.Diagnostics.ShouldBeEmpty(); run.Results.ShouldHaveSingleItem().Exception.ShouldBeNull();
            string source = run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString();
            source.ShouldNotContain("BadDictionary",Shouldly.Case.Sensitive); source.ShouldNotContain("BadMapping",Shouldly.Case.Sensitive); source.ShouldNotContain("Unsupported",Shouldly.Case.Sensitive);
            EmitHintConsumer(output).ShouldBe("ok");
        }
    }

    [Test]
    public void CSharp_required_rejection_precedes_XML_ignore_required_conflict()
    {
        var (_, run) = Generate("public class Model { [XmlIgnore,XmlRequired] public required string Value {get;set;} }");
        var diagnostic = run.Diagnostics.ShouldHaveSingleItem();
        diagnostic.Id.ShouldBe("CXMLG002"); diagnostic.GetMessage(CultureInfo.InvariantCulture).ShouldContain("required member 'Value'",Shouldly.Case.Sensitive);
        diagnostic.Severity.ShouldBe(DiagnosticSeverity.Error); diagnostic.Descriptor.Category.ShouldBe("CoreXml");
        diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture).ShouldBe("Type 'Model' is unsupported: required member 'Value' prevents generated construction");
        diagnostic.Location.IsInSource.ShouldBeTrue(); diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan).ShouldBe("Model");
        run.Results.ShouldHaveSingleItem().Exception.ShouldBeNull();
        diagnostic.GetMessage(CultureInfo.InvariantCulture).ShouldNotContain("conflicting XmlIgnore",Shouldly.Case.Sensitive); run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldBeEmpty();
    }

    private const string IgnoreRequiredConsumer = """
        #nullable enable
        using System; using System.IO; using System.Text; using CoreXml; using CoreXml.Serialization; using CoreXml.Serialization.Metadata;
        public static class Consumer {
            public static string Run() {
                var generated=Context.Default.Model; var reflected=ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(Model))!;
                if(Probe.Calls!=0 || generated.Properties.Count!=1 || reflected.Properties.Count!=1 || !generated.Properties[0].IsRequired || !reflected.Properties[0].IsRequired || generated.Properties[0].Name!="required" || reflected.Properties[0].Name!="required" || generated.Properties[0].NamespaceUri!="urn:member" || reflected.Properties[0].NamespaceUri!="urn:member") throw new Exception("metadata/factory");
                for(int profile=0;profile<3;profile++) {
                    var options=new XmlSerializerOptions {IgnoreNullValues=true}; XmlSerializerContext? context=null;
                    if(profile==1) options.TypeInfoResolver=Context.Default; else if(profile==2) context=new Context(options);
                    var value=new Model {Value="ok"};
                    string xml=context is null?XmlSerializer.Serialize(value,options):XmlSerializer.Serialize(value,context);
                    string runtime=context is null?XmlSerializer.Serialize(value,typeof(Model),options):XmlSerializer.Serialize(value,typeof(Model),context);
                    byte[] bytes=context is null?XmlSerializer.SerializeToUtf8Bytes(value,options):XmlSerializer.SerializeToUtf8Bytes(value,context);
                    using(var output=new MemoryStream()) {if(context is null) XmlSerializer.Serialize(output,value,options);else XmlSerializer.Serialize(output,value,context);if(!output.CanWrite || Encoding.UTF8.GetString(output.ToArray())!=xml) throw new Exception("write ownership");}
                    if(runtime!=xml || Encoding.UTF8.GetString(bytes)!=xml) throw new Exception("wire");
                    Check(context is null?XmlSerializer.Deserialize<Model>(xml,options):XmlSerializer.Deserialize<Model>(xml,context),"ok");
                    Check((Model?)(context is null?XmlSerializer.Deserialize(xml,typeof(Model),options):XmlSerializer.Deserialize(xml,typeof(Model),context)),"ok");
                    using(var input=new MemoryStream(bytes)){Check(context is null?XmlSerializer.Deserialize<Model>(input,options):XmlSerializer.Deserialize<Model>(input,context),"ok");if(!input.CanRead) throw new Exception("read ownership");}
                    Check(context is null?XmlSerializer.Deserialize<Model>(bytes.AsSpan(),options):XmlSerializer.Deserialize<Model>(bytes.AsSpan(),context),"ok");
                    value.Value=null; string nil=context is null?XmlSerializer.Serialize(value,options):XmlSerializer.Serialize(value,context);
                    if(!nil.Contains("nil=\"true\"")) throw new Exception("required omitted");
                    Check(context is null?XmlSerializer.Deserialize<Model>(nil,options):XmlSerializer.Deserialize<Model>(nil,context),null);
                    try {if(context is null) XmlSerializer.Deserialize<Model>("<wire xmlns='urn:root'/>",options);else XmlSerializer.Deserialize<Model>("<wire xmlns='urn:root'/>",context);throw new Exception("required missing accepted");}catch(CoreXml.XmlProcessingException){}
                    if(!options.IsReadOnly || !object.ReferenceEquals(generated,Context.Default.Model)) throw new Exception("ownership");
                }
                return "ok";
            }
            private static void Check(Model? value,string? expected){if(value is null || value.Value!=expected) throw new Exception("roundtrip");}
        }
        """;
    [TestCase(false)] [TestCase(true)]
    public void Manual_default_factory_works_in_generated_partials_without_settings_and_with_mode_only(bool modeAttribute)
    {
        const string model = "#nullable enable\n[CoreXml.Serialization.XmlRoot(\"wire\")] public class Model {public int Value{get;set;} public string? Label{get;set;}}";
        const string declaration = "using CoreXml.Serialization; [XmlSerializable(typeof(Model),TypeInfoPropertyName=\"Entry\")] public partial class Context:XmlSerializerContext {}";
        string implementation = "#nullable enable\nusing System; using CoreXml; using CoreXml.Serialization; " + (modeAttribute ? "[XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode.Metadata)] " : "") + """
            public partial class Context {
                public static int Constructed, Factories;
                public Context(){Constructed++;}
                protected override XmlSerializerOptions? CreateGeneratedOptions(){
                    System.Threading.Interlocked.Increment(ref Factories);
                    var options=new XmlSerializerOptions {WriteIndented=true,IgnoreNullValues=true,MaxDepth=5}; options.Converters.Add(new Offset(100)); return options;
                }
            }
            public sealed class Offset(int offset):XmlConverter<int> {
                public override int Read(CoreXmlReader reader,XmlSerializerOptions options)=>reader.ReadElementContentAsInt()-offset;
                public override void Write(CoreXmlWriter writer,int value,XmlSerializerOptions options)=>writer.WriteValue(value+offset);
            }
            """;
        foreach (bool reverse in new[] { false, true }) {
            string[] inputs = [model, declaration, implementation, DefaultFactoryConsumer];
            var (output, run) = GenerateSources(reverse ? inputs.Reverse().ToArray() : inputs);
            run.Diagnostics.ShouldBeEmpty(); run.Results.ShouldHaveSingleItem().Exception.ShouldBeNull();
            string generated = run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString();
            generated.ShouldNotContain("CreateGeneratedOptions",Shouldly.Case.Sensitive); generated.ShouldNotContain("ReflectionXmlTypeInfoResolver",Shouldly.Case.Sensitive);
            EmitHintConsumer(output).ShouldBe("ok");
        }
    }
    [TestCase(false)] [TestCase(true)]
    public void Factory_method_name_is_reserved_for_metadata_by_existing_inherited_member_checks(bool implicitName)
    {
        string name = implicitName ? "CreateGeneratedOptions" : "Model";
        string model = "[CoreXml.Serialization.XmlRoot(\"wire\")] public class " + name + " {}";
        string bad = "using CoreXml.Serialization; [XmlSerializable(typeof(" + name + ")" + (implicitName ? "" : ",TypeInfoPropertyName=\"CreateGeneratedOptions\"") + ")] public partial class Bad:XmlSerializerContext {}";
        string good = "using CoreXml.Serialization; [XmlSerializable(typeof(" + name + "),TypeInfoPropertyName=\"Entry\")] public partial class Good:XmlSerializerContext {} public static class Consumer {public static string Run()=>Good.Default.Entry.RootName.Name;}";
        foreach (bool reverse in new[] { false, true }) {
            string[] inputs = [model, bad, good]; var (output, run) = GenerateSources(reverse ? inputs.Reverse().ToArray() : inputs);
            var diagnostic = run.Diagnostics.ShouldHaveSingleItem(); diagnostic.Id.ShouldBe("CXMLG003"); diagnostic.Location.IsInSource.ShouldBeTrue();
            diagnostic.Severity.ShouldBe(DiagnosticSeverity.Error); diagnostic.Descriptor.Category.ShouldBe("CoreXml");
            diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture).ShouldBe("Generated property 'CreateGeneratedOptions' or its getter conflicts with another context member. Set TypeInfoPropertyName explicitly.");
            diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan).ShouldBe("Bad"); diagnostic.Location.SourceTree!.ToString().ShouldBe(bad);
            run.Results.ShouldHaveSingleItem().Exception.ShouldBeNull();
            diagnostic.GetMessage(CultureInfo.InvariantCulture).ShouldContain("CreateGeneratedOptions",Shouldly.Case.Sensitive); run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem();
            output.GetDiagnostics().Any(d => string.Equals(d.Id, "CS0534", StringComparison.Ordinal) && d.Severity == DiagnosticSeverity.Error).ShouldBeTrue();
            var sibling = output.RemoveSyntaxTrees(output.SyntaxTrees.Single(t => string.Equals(t.ToString(), bad, StringComparison.Ordinal)));
            EmitHintConsumer(sibling).ShouldBe("wire");
        }
    }
    [TestCase("")] [TestCase("new ")]
    public void Existing_hidden_factory_method_needs_explicit_new_and_is_not_an_override(string modifier)
    {
        string context = "#nullable enable\nusing CoreXml; using CoreXml.Serialization; [XmlSerializable(typeof(Model))] public partial class Context:XmlSerializerContext {protected " + modifier + "XmlSerializerOptions? CreateGeneratedOptions()=>throw new System.Exception(\"hidden must not run\");}";
        const string model = "public class Model {} public static class Consumer {public static string Run()=>Context.Default.Options.WriteIndented?\"wrong\":\"ok\";}";
        foreach (bool reverse in new[] { false, true }) {
            string[] inputs = [model, context]; var (output, run) = GenerateSources(reverse ? inputs.Reverse().ToArray() : inputs);
            run.Diagnostics.ShouldBeEmpty();
            if (modifier.Length != 0) EmitHintConsumer(output).ShouldBe("ok");
            else {
                output.GetDiagnostics().Any(d => string.Equals(d.Id, "CS0114", StringComparison.Ordinal) && d.Severity == DiagnosticSeverity.Warning).ShouldBeTrue();
                var strict = ((CSharpCompilation)output).WithOptions(((CSharpCompilationOptions)output.Options).WithGeneralDiagnosticOption(ReportDiagnostic.Error));
                using var bytes = new MemoryStream(); var emit = strict.Emit(bytes); emit.Success.ShouldBeFalse();
                emit.Diagnostics.Any(d => string.Equals(d.Id, "CS0114", StringComparison.Ordinal) && d.IsWarningAsError).ShouldBeTrue();
            }
        }
    }

    [Test]
    public void Context_named_factory_and_metadata_named_get_prefix_are_not_falsely_reserved()
    {
        const string context = "using CoreXml.Serialization; [XmlSerializable(typeof(Model),TypeInfoPropertyName=\"get_CreateGeneratedOptions\")] public partial class CreateGeneratedOptions:XmlSerializerContext {}";
        const string model = "[CoreXml.Serialization.XmlRoot(\"wire\")] public class Model {} public static class Consumer {public static string Run(){var context=CreateGeneratedOptions.Default; if(!object.ReferenceEquals(context,context.Options.TypeInfoResolver)) throw new System.Exception();return context.get_CreateGeneratedOptions.RootName.Name;}}";
        foreach (bool reverse in new[] { false, true }) {
            string[] inputs = [model, context]; var (output, run) = GenerateSources(reverse ? inputs.Reverse().ToArray() : inputs);
            run.Diagnostics.ShouldBeEmpty(); EmitHintConsumer(output).ShouldBe("wire");
        }
    }

    private const string DefaultFactoryConsumer = """
        #nullable enable
        using System; using System.IO; using System.Text; using CoreXml; using CoreXml.Serialization;
        public static class Consumer {
            public static string Run() {
                var a=Context.Default;var b=new Context();var c=new Context((XmlSerializerOptions?)null);
                var supplied=new XmlSerializerOptions();supplied.Converters.Add(new Offset(200));var d=new Context(supplied);
                if(Context.Constructed!=2 || Context.Factories!=0 || !supplied.IsReadOnly || !object.ReferenceEquals(d,supplied.TypeInfoResolver))throw new Exception("construction");
                var metadata=a.Entry;if(!object.ReferenceEquals(metadata,b.Entry)||!object.ReferenceEquals(metadata,c.Entry)||!object.ReferenceEquals(metadata,d.Entry)||Context.Factories!=0)throw new Exception("shared metadata");
                var external=new XmlSerializerOptions {TypeInfoResolver=a}; string plain=XmlSerializer.Serialize(new Model{Value=7},external);
                if(!plain.Contains("<Value>7</Value>")||!plain.Contains("nil=")||Context.Factories!=0)throw new Exception("external defaults");
                foreach(var context in new[]{a,b,c,d}) {
                    bool provided=object.ReferenceEquals(context,d); var value=new Model{Value=7};
                    string xml=XmlSerializer.Serialize(value,context),runtime=XmlSerializer.Serialize(value,typeof(Model),context);byte[] bytes=XmlSerializer.SerializeToUtf8Bytes(value,context);
                    if(runtime!=xml||Encoding.UTF8.GetString(bytes)!=xml||!xml.Contains(provided?"<Value>207</Value>":"<Value>107</Value>")||xml.Contains("nil=")!=provided||xml.Contains('\n')==provided)throw new Exception("defaults wire");
                    using(var output=new MemoryStream()){XmlSerializer.Serialize(output,value,context);if(!output.CanWrite||Encoding.UTF8.GetString(output.ToArray())!=xml)throw new Exception("write ownership");}
                    Check(XmlSerializer.Deserialize<Model>(xml,context));Check((Model?)XmlSerializer.Deserialize(xml,typeof(Model),context));
                    using(var input=new MemoryStream(bytes)){Check(XmlSerializer.Deserialize<Model>(input,context));if(!input.CanRead)throw new Exception("read ownership");}
                    Check(XmlSerializer.Deserialize<Model>(bytes.AsSpan(),context));
                    if(!context.Options.IsReadOnly||!object.ReferenceEquals(context,context.Options.TypeInfoResolver)||!object.ReferenceEquals(metadata,context.Entry)||context.Options.MaxDepth!=(provided?64:5))throw new Exception("owner");
                }
                if(Context.Factories!=3 || !object.ReferenceEquals(supplied,d.Options) || object.ReferenceEquals(a.Options,b.Options) || !object.ReferenceEquals(a,Context.Default))throw new Exception("publication");
                return "ok";
            }
            private static void Check(Model? model){if(model is null||model.Value!=7||model.Label is not null)throw new Exception("roundtrip");}
        }
        """;
    [TestCase("","")]
    [TestCase("GenerationMode=XmlSourceGenerationMode.Metadata","")]
    [TestCase("WriteIndented=true","WriteIndented = true")]
    [TestCase("WriteIndented=false","WriteIndented = false")]
    [TestCase("IgnoreNullValues=true","IgnoreNullValues = true")]
    [TestCase("IgnoreNullValues=false","IgnoreNullValues = false")]
    [TestCase("AllowDtd=true","AllowDtd = true")]
    [TestCase("AllowDtd=false","AllowDtd = false")]
    [TestCase("PropertyNameCaseInsensitive=true","PropertyNameCaseInsensitive = true")]
    [TestCase("PropertyNameCaseInsensitive=false","PropertyNameCaseInsensitive = false")]
    [TestCase("MaxDepth=1","MaxDepth = 1")]
    [TestCase("MaxDepth=64","MaxDepth = 64")]
    [TestCase("MaxDepth=1024","MaxDepth = 1024")]
    [TestCase("MaxCharactersInDocument=1","MaxCharactersInDocument = 1L")]
    [TestCase("MaxCharactersInDocument=16777216","MaxCharactersInDocument = 16777216L")]
    [TestCase("MaxCharactersInDocument=long.MaxValue","MaxCharactersInDocument = 9223372036854775807L")]
    [TestCase("MaxCharactersFromEntities=1","MaxCharactersFromEntities = 1L")]
    [TestCase("MaxCharactersFromEntities=1048576","MaxCharactersFromEntities = 1048576L")]
    [TestCase("MaxCharactersFromEntities=long.MaxValue","MaxCharactersFromEntities = 9223372036854775807L")]
    [TestCase("UnmappedMemberHandling=XmlUnmappedMemberHandling.Skip","UnmappedMemberHandling = global::CoreXml.XmlUnmappedMemberHandling.Skip")]
    [TestCase("UnmappedMemberHandling=XmlUnmappedMemberHandling.Disallow","UnmappedMemberHandling = global::CoreXml.XmlUnmappedMemberHandling.Disallow")]
    [TestCase("WriteIndented=true,IgnoreNullValues=true,AllowDtd=true,MaxDepth=8,MaxCharactersInDocument=4096,MaxCharactersFromEntities=64,UnmappedMemberHandling=XmlUnmappedMemberHandling.Disallow","WriteIndented = true, IgnoreNullValues = true, AllowDtd = true, MaxDepth = 8, MaxCharactersInDocument = 4096L, MaxCharactersFromEntities = 64L, UnmappedMemberHandling = global::CoreXml.XmlUnmappedMemberHandling.Disallow")]
    [TestCase("PropertyNameCaseInsensitive=true,WriteIndented=true","WriteIndented = true, PropertyNameCaseInsensitive = true")]
    public void Explicit_runtime_settings_are_present_only_canonical_invariant_fresh_and_bypassed_by_supplied_options(string arguments, string assignments)
    {
        string? baseline = null; var culture = System.Globalization.CultureInfo.CurrentCulture;
        try {
            foreach (bool reverse in new[] { false, true }) {
                System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo(reverse ? "ar-SA" : "en-US");
                string requested = reverse ? string.Join(",", arguments.Split(',').Reverse()) : arguments;
                const string body = "public static int Constructors; public Context(){Constructors++;} public XmlSerializerOptions? ProbeFactory()=>CreateGeneratedOptions();";
                string runtime = string.Join(",", arguments.Split(',').Where(a => !a.StartsWith("GenerationMode", StringComparison.Ordinal)));
                string consumer = SettingsValuesConsumer.Replace("__EXPECTED__", runtime, StringComparison.Ordinal).Replace("__HAS__", assignments.Length != 0 ? "true" : "false", StringComparison.Ordinal);
                string[] inputs = [SettingsModel, SettingsContext(requested, members: body), consumer];
                var (output, run) = GenerateSources(reverse ? inputs.Reverse().ToArray() : inputs);
                run.Diagnostics.ShouldBeEmpty(); run.Results.ShouldHaveSingleItem().Exception.ShouldBeNull();
                string generated = run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString();
                if (baseline is null) baseline = generated; else generated.ShouldBe(baseline);
                if (assignments.Length == 0) generated.ShouldNotContain("CreateGeneratedOptions",Shouldly.Case.Sensitive);
                else
                {
                    var optionsMethod = CSharpSyntaxTree.ParseText(generated).GetRoot()
                        .DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax>()
                        .Where(m => string.Equals(m.Identifier.ValueText, "CreateGeneratedOptions", StringComparison.Ordinal) && m.ParameterList.Parameters.Count == 0)
                        .ShouldHaveSingleItem();
                    var optionsCreation = optionsMethod.ExpressionBody!.Expression.ShouldBeOfType<Microsoft.CodeAnalysis.CSharp.Syntax.ObjectCreationExpressionSyntax>();
                    optionsCreation.Type.ToString().ShouldBe("global::CoreXml.XmlSerializerOptions");
                    optionsCreation.Initializer.ShouldNotBeNull();
                    string actualAssignments = string.Join(", ", optionsCreation.Initializer!.Expressions.Select(e =>
                    {
                        var assign = e.ShouldBeOfType<Microsoft.CodeAnalysis.CSharp.Syntax.AssignmentExpressionSyntax>();
                        return $"{assign.Left} = {assign.Right}";
                    }));
                    actualAssignments.ShouldBe(assignments);
                }
                EmitHintConsumer(output).ShouldBe("ok");
            }
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = culture; }
    }
    [TestCase("MaxDepth=0")] [TestCase("MaxDepth=-1")] [TestCase("MaxDepth=1025")] [TestCase("MaxDepth=int.MinValue")] [TestCase("MaxDepth=int.MaxValue")]
    [TestCase("MaxCharactersInDocument=0")] [TestCase("MaxCharactersInDocument=-1")] [TestCase("MaxCharactersInDocument=long.MinValue")]
    [TestCase("MaxCharactersFromEntities=0")] [TestCase("MaxCharactersFromEntities=-1")] [TestCase("MaxCharactersFromEntities=long.MinValue")]
    [TestCase("UnmappedMemberHandling=(XmlUnmappedMemberHandling)(-1)")] [TestCase("UnmappedMemberHandling=(XmlUnmappedMemberHandling)2")] [TestCase("UnmappedMemberHandling=(XmlUnmappedMemberHandling)int.MinValue")]
    public void Invalid_runtime_settings_diagnose_the_argument_with_or_without_roots_and_preserve_a_valid_sibling(string setting)
    {
        string message = setting[..setting.IndexOf('=')] switch {
            "MaxDepth" => "'MaxDepth' must be an integer constant from 1 through 1024.",
            "MaxCharactersInDocument" => "'MaxCharactersInDocument' must be an integer constant from 1 through 9223372036854775807.",
            "MaxCharactersFromEntities" => "'MaxCharactersFromEntities' must be an integer constant from 1 through 9223372036854775807.",
            "UnmappedMemberHandling" => "'UnmappedMemberHandling' must be Skip (0) or Disallow (1).",
            _ => throw new InvalidOperationException("Unexpected invalid-setting fixture.")
        };
        foreach (bool reverse in new[] { false, true }) {
            string bad = SettingsContext(setting, "Bad"), plain = SettingsContext(setting, "Plain", roots: false);
            string[] inputs = [SettingsModel, bad, plain, SettingsGood];
            var (output, run) = GenerateSources(reverse ? inputs.Reverse().ToArray() : inputs);
            run.Results.ShouldHaveSingleItem().Exception.ShouldBeNull(); run.Diagnostics.Length.ShouldBe(2);
            run.Diagnostics.ShouldAllMatch(d => { d.Id.ShouldBe("CXMLG005"); d.Severity.ShouldBe(DiagnosticSeverity.Error); d.Location.IsInSource.ShouldBeTrue(); d.Location.SourceTree!.GetText().ToString(d.Location.SourceSpan).ShouldBe(setting);
                d.Descriptor.Category.ShouldBe("CoreXml"); d.GetMessage(System.Globalization.CultureInfo.InvariantCulture).ShouldBe(message); });
            run.Diagnostics.Select(d => d.Location.SourceTree!.ToString()).Order(StringComparer.Ordinal).ShouldBe(new[] { bad, plain }.Order(StringComparer.Ordinal));
            run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem(); output.GetDiagnostics().Any(d => string.Equals(d.Id, "CS0534", StringComparison.Ordinal)).ShouldBeTrue();
            var rejected = output.SyntaxTrees.Where(t => string.Equals(t.ToString(), bad, StringComparison.Ordinal) || string.Equals(t.ToString(), plain, StringComparison.Ordinal)).ToArray();
            EmitHintConsumer(output.RemoveSyntaxTrees(rejected)).ShouldBe("wire");
        }
    }

    [Test]
    public void Duplicate_settings_and_bad_modes_do_not_mask_any_runtime_errors_before_structural_checks()
    {
        const string bad = "using CoreXml; using CoreXml.Serialization; [XmlSerializable(typeof(Model),GenerationMode=(XmlSourceGenerationMode)3)] [XmlSourceGenerationOptions(GenerationMode=(XmlSourceGenerationMode)2,MaxDepth=0,MaxCharactersInDocument=0,MaxCharactersFromEntities=0,UnmappedMemberHandling=(XmlUnmappedMemberHandling)2)] public class Broken {}";
        const string later = "using CoreXml.Serialization; [XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode.Metadata,MaxDepth=64)] public partial class Broken {}";
        foreach (bool reverse in new[] { false, true }) {
            string[] inputs = [SettingsModel, bad, later, SettingsGood]; var (output, run) = GenerateSources(reverse ? inputs.Reverse().ToArray() : inputs);
            run.Results.ShouldHaveSingleItem().Exception.ShouldBeNull(); run.Diagnostics.Length.ShouldBe(7);
            run.Diagnostics.Count(d => string.Equals(d.Id, "CXMLG004", StringComparison.Ordinal)).ShouldBe(3); run.Diagnostics.Count(d => string.Equals(d.Id, "CXMLG005", StringComparison.Ordinal)).ShouldBe(4);
            run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem();
            EmitHintConsumer(output.RemoveSyntaxTrees(output.SyntaxTrees.Where(t => string.Equals(t.ToString(), bad, StringComparison.Ordinal) || string.Equals(t.ToString(), later, StringComparison.Ordinal)).ToArray())).ShouldBe("wire");
        }
    }
    [TestCase("null")] [TestCase("new int[]{1}")] [TestCase("typeof(string)")] [TestCase("Missing")]
    public void Malformed_runtime_values_and_unknown_properties_never_crash_or_successfully_emit(string expression)
    {
        foreach (string name in new[] { "WriteIndented", "IgnoreNullValues", "AllowDtd", "MaxDepth", "MaxCharactersInDocument", "MaxCharactersFromEntities", "UnmappedMemberHandling", "PropertyNameCaseInsensitive" }) {
            var (output, run) = GenerateSources(SettingsModel, SettingsContext(name + "=" + expression));
            run.Results.ShouldHaveSingleItem().Exception.ShouldBeNull(); output.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error && !string.Equals(d.Id, "CS0534", StringComparison.Ordinal)).ShouldBeTrue();
            using var bytes = new MemoryStream(); output.Emit(bytes).Success.ShouldBeFalse();
        }
        var (unknown, result) = GenerateSources(SettingsModel, SettingsContext("WriteIndented=true,DefinitelyUnknown=true"));
        result.Results.ShouldHaveSingleItem().Exception.ShouldBeNull(); unknown.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error && !string.Equals(d.Id, "CS0534", StringComparison.Ordinal)).ShouldBeTrue();
        using var pe = new MemoryStream(); unknown.Emit(pe).Success.ShouldBeFalse();
    }
    [TestCase("protected override XmlSerializerOptions? CreateGeneratedOptions()=>null;")]
    [TestCase("protected new XmlSerializerOptions? CreateGeneratedOptions()=>null;")]
    [TestCase("private int CreateGeneratedOptions;")]
    [TestCase("public object CreateGeneratedOptions(int value)=>new();")]
    [TestCase("public new object CreateGeneratedOptions=>new();")]
    [TestCase("public new class CreateGeneratedOptions {}")]
    public void Runtime_settings_reject_own_factory_members_across_partials_instead_of_ignoring_requests(string member)
    {
        string declaration = SettingsContext("WriteIndented=false", "Bad");
        string implementation = "#nullable enable\nusing CoreXml; public partial class Bad {" + member + "}";
        foreach (bool reverse in new[] { false, true }) {
            string[] inputs = [SettingsModel, declaration, implementation, SettingsGood]; var (output, run) = GenerateSources(reverse ? inputs.Reverse().ToArray() : inputs);
            var diagnostic = run.Diagnostics.ShouldHaveSingleItem(); diagnostic.Id.ShouldBe("CXMLG003"); diagnostic.GetMessage(CultureInfo.InvariantCulture).ShouldContain("CreateGeneratedOptions",Shouldly.Case.Sensitive);
            output.GetDiagnostics().Any(d => string.Equals(d.Id, "CS0534", StringComparison.Ordinal)).ShouldBeTrue(); run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem();
            EmitHintConsumer(output.RemoveSyntaxTrees(output.SyntaxTrees.Where(t => string.Equals(t.ToString(), declaration, StringComparison.Ordinal) || string.Equals(t.ToString(), implementation, StringComparison.Ordinal)).ToArray())).ShouldBe("wire");
        }
    }
    [TestCase(false)] [TestCase(true)]
    public void Factory_context_name_is_rejected_only_when_an_override_would_be_emitted(bool explicitSetting)
    {
        string declaration = SettingsContext(explicitSetting ? "WriteIndented=false" : "", "CreateGeneratedOptions");
        string consumer = "public static class Consumer {public static string Run()=>CreateGeneratedOptions.Default.Entry.RootName.Name;}";
        foreach (bool reverse in new[] { false, true }) {
            string[] inputs = [SettingsModel, declaration, consumer]; var (output, run) = GenerateSources(reverse ? inputs.Reverse().ToArray() : inputs);
            if (explicitSetting) { run.Diagnostics.ShouldHaveSingleItem().Id.ShouldBe("CXMLG003"); run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldBeEmpty(); }
            else { run.Diagnostics.ShouldBeEmpty(); EmitHintConsumer(output).ShouldBe("wire"); }
        }
    }

    [Test]
    public void Generated_factory_has_no_getter_reservation_and_settings_alone_do_not_register_types()
    {
        string declaration = SettingsContext("WriteIndented=true", members: "public int get_CreateGeneratedOptions()=>42;");
        const string consumer = "public static class Consumer {public static string Run(){var c=Context.Default;if(!c.Options.WriteIndented||c.get_CreateGeneratedOptions()!=42)throw new System.Exception();return c.Entry.RootName.Name;}}";
        foreach (bool reverse in new[] { false, true }) {
            string[] inputs = [SettingsModel, declaration, consumer, SettingsContext("AllowDtd=true", "Plain", roots: false)];
            var (output, run) = GenerateSources(reverse ? inputs.Reverse().ToArray() : inputs);
            run.Diagnostics.ShouldBeEmpty(); run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem(); EmitHintConsumer(output).ShouldBe("wire");
        }
        var (inherited, result) = GenerateSources("using CoreXml.Serialization; [XmlSourceGenerationOptions(WriteIndented=true)] public class Base {} public class Derived:Base {} public static class Consumer {public static string Run()=>typeof(Derived).GetCustomAttributes(typeof(XmlSourceGenerationOptionsAttribute),true).Length.ToString();}");
        result.Diagnostics.ShouldBeEmpty(); result.Results.ShouldHaveSingleItem().GeneratedSources.ShouldBeEmpty(); EmitHintConsumer(inherited).ShouldBe("0");
    }

    [Test]
    public void Generated_settings_preserve_primary_and_user_owned_constructor_authority()
    {
        const string contexts = """
            #nullable enable
            using CoreXml; using CoreXml.Serialization;
            [XmlSourceGenerationOptions(WriteIndented=true)] [XmlSerializable(typeof(Model),TypeInfoPropertyName="Entry")]
            public partial class Primary(XmlSerializerOptions? options):XmlSerializerContext(options) {public Primary():this(null){}}
            [XmlSourceGenerationOptions(WriteIndented=true)] [XmlSerializable(typeof(Model),TypeInfoPropertyName="Entry")]
            public partial class User:XmlSerializerContext {
                public User():base(new XmlSerializerOptions {WriteIndented=false}){}
                public User(XmlSerializerOptions? options):this(){}
            }
            public static class Consumer {public static string Run(){
                var supplied=new XmlSerializerOptions();var primary=new Primary(supplied);
                if(!Primary.Default.Options.WriteIndented||!new Primary(null).Options.WriteIndented||primary.Options.WriteIndented||!object.ReferenceEquals(supplied,primary.Options))throw new System.Exception("primary");
                var ignored=new XmlSerializerOptions {WriteIndented=true};var user=new User(ignored);
                if(User.Default.Options.WriteIndented||new User(null).Options.WriteIndented||user.Options.WriteIndented||ignored.IsReadOnly||ignored.TypeInfoResolver is not null)throw new System.Exception("user authority");
                return "ok";
            }}
            """;
        foreach (bool reverse in new[] { false, true }) {
            string[] inputs = [SettingsModel, contexts]; var (output, run) = GenerateSources(reverse ? inputs.Reverse().ToArray() : inputs);
            run.Diagnostics.ShouldBeEmpty(); run.Results.ShouldHaveSingleItem().GeneratedSources.Length.ShouldBe(2); EmitHintConsumer(output).ShouldBe("ok");
        }
    }

    [Test]
    public void Explicit_false_case_setting_still_participates_in_factory_name_collision_checks()
    {
        var (output, run) = GenerateSources(SettingsModel, SettingsContext("PropertyNameCaseInsensitive=false", "CreateGeneratedOptions"));
        run.Diagnostics.ShouldHaveSingleItem().Id.ShouldBe("CXMLG003");
        run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldBeEmpty();
        output.GetDiagnostics().Any(d => string.Equals(d.Id, "CS0534", StringComparison.Ordinal)).ShouldBeTrue();
    }

    private const string SettingsModel = "#nullable enable\n[CoreXml.Serialization.XmlRoot(\"wire\")] public class Model {public static int Created;public Model(){Created++;}public int Value{get;set;}public string? Label{get;set;}}";
    private const string SettingsGood = "using CoreXml.Serialization; [XmlSerializable(typeof(Model),TypeInfoPropertyName=\"Entry\")] public partial class Good:XmlSerializerContext {} public static class Consumer {public static string Run()=>Good.Default.Entry.RootName.Name;}";
    private static string SettingsContext(string arguments, string name = "Context", string members = "", bool roots = true) =>
        "#nullable enable\nusing System; using CoreXml; using CoreXml.Serialization; [XmlSourceGenerationOptions(" + arguments + ")] " +
        (roots ? "[XmlSerializable(typeof(Model),TypeInfoPropertyName=\"Entry\")] public partial class " + name + ":XmlSerializerContext" : "public class " + name) + " {" + members + "}";
    private const string SettingsValuesConsumer = """
        #nullable enable
        using System; using CoreXml;
        public static class Consumer {
            public static string Run() {
                var expected=new XmlSerializerOptions {__EXPECTED__};var a=Context.Default;var b=new Context();var c=new Context((XmlSerializerOptions?)null);
                var supplied=new XmlSerializerOptions {WriteIndented=!expected.WriteIndented,IgnoreNullValues=!expected.IgnoreNullValues,AllowDtd=!expected.AllowDtd,PropertyNameCaseInsensitive=!expected.PropertyNameCaseInsensitive,
                    MaxDepth=expected.MaxDepth==1?2:1,MaxCharactersInDocument=expected.MaxCharactersInDocument==1?2:1,MaxCharactersFromEntities=expected.MaxCharactersFromEntities==1?2:1,
                    UnmappedMemberHandling=expected.UnmappedMemberHandling==XmlUnmappedMemberHandling.Skip?XmlUnmappedMemberHandling.Disallow:XmlUnmappedMemberHandling.Skip};
                var d=new Context(supplied);var metadata=a.Entry;
                if(Model.Created!=0||Context.Constructors!=2||!object.ReferenceEquals(metadata,b.Entry)||!object.ReferenceEquals(metadata,c.Entry)||!object.ReferenceEquals(metadata,d.Entry))throw new Exception("construction/metadata");
                var raw1=a.ProbeFactory();var raw2=a.ProbeFactory();
                bool has=__HAS__;if(has){if(raw1 is null||raw2 is null||object.ReferenceEquals(raw1,raw2)||raw1.IsReadOnly||raw2.IsReadOnly||raw1.TypeInfoResolver is not null||raw2.TypeInfoResolver is not null)throw new Exception("fresh factory");Check(expected,raw1);Check(expected,raw2);}
                else if(raw1 is not null||raw2 is not null)throw new Exception("unexpected override");
                foreach(var context in new[]{a,b,c}) {var actual=context.Options;Check(expected,actual);if(!actual.IsReadOnly||!object.ReferenceEquals(context,actual.TypeInfoResolver)||!object.ReferenceEquals(actual,context.Options))throw new Exception("owner");}
                Check(supplied,d.Options);if(!object.ReferenceEquals(supplied,d.Options)||!supplied.IsReadOnly||!object.ReferenceEquals(d,supplied.TypeInfoResolver)||object.ReferenceEquals(a.Options,b.Options)||Model.Created!=0)throw new Exception("supplied/isolation");
                if(supplied.WriteIndented==expected.WriteIndented||supplied.IgnoreNullValues==expected.IgnoreNullValues||supplied.AllowDtd==expected.AllowDtd||supplied.PropertyNameCaseInsensitive==expected.PropertyNameCaseInsensitive||supplied.MaxDepth==expected.MaxDepth||supplied.MaxCharactersInDocument==expected.MaxCharactersInDocument||supplied.MaxCharactersFromEntities==expected.MaxCharactersFromEntities||supplied.UnmappedMemberHandling==expected.UnmappedMemberHandling)throw new Exception("supplied settings merged");
                return "ok";
            }
            private static void Check(XmlSerializerOptions e,XmlSerializerOptions a){if(e.WriteIndented!=a.WriteIndented||e.IgnoreNullValues!=a.IgnoreNullValues||e.AllowDtd!=a.AllowDtd||e.PropertyNameCaseInsensitive!=a.PropertyNameCaseInsensitive||e.MaxDepth!=a.MaxDepth||e.MaxCharactersInDocument!=a.MaxCharactersInDocument||e.MaxCharactersFromEntities!=a.MaxCharactersFromEntities||e.UnmappedMemberHandling!=a.UnmappedMemberHandling||a.Converters.Count!=0)throw new Exception("settings");}
        }
        """;
    [TestCase(false)] [TestCase(true)]
    public void Typed_string_consumers_use_explicit_options_not_metadata_context_ownership(bool reverse)
    {
        const string models = """
            #nullable enable
            using System;
            using CoreXml;
            using CoreXml.Serialization;
            [XmlRoot("wire", Namespace="urn:wire")] public class Model { public int Value {get;set;} public string? Label {get;set;} }
            [XmlSerializable(typeof(Model), TypeInfoPropertyName="Entry")]
            [XmlSourceGenerationOptions(WriteIndented=true, IgnoreNullValues=true)]
            public partial class Context : XmlSerializerContext { }
            [XmlSerializable(typeof(Model), TypeInfoPropertyName="Entry")]
            public partial class UnusedOwner : XmlSerializerContext {
                public static int Calls;
                protected override XmlSerializerOptions? CreateGeneratedOptions() { Calls++; throw new Exception("owner factory"); }
            }
            """;
        const string consumer = """
            #nullable enable
            using System;
            using CoreXml;
            using CoreXml.Serialization;
            using CoreXml.Serialization.Metadata;
            using S=CoreXml.XmlSerializer;
            public class Offset : XmlConverter<int> {
                readonly int amount; public Offset(int value) {amount=value;}
                public override int Read(CoreXmlReader reader, XmlSerializerOptions options) => reader.ReadElementContentAsInt()-amount;
                public override void Write(CoreXmlWriter writer,int value,XmlSerializerOptions options) => writer.WriteValue(value+amount);
            }
            public static class Consumer {
                public static string Run() {
                    var ao=new XmlSerializerOptions{IgnoreNullValues=true};ao.Converters.Add(new Offset(100));
                    var bo=new XmlSerializerOptions{WriteIndented=true};bo.Converters.Add(new Offset(200));
                    var a=new Context(ao);var b=new Context(bo);var info=a.Entry;var value=new Model{Value=7};
                    if(!ReferenceEquals(info,b.Entry)||!ReferenceEquals(info,a.GetTypeInfo(typeof(Model))))throw new Exception("definition identity");
                    string ax=S.Serialize(value,ao,info),bx=S.Serialize(value,bo,info);
                    if(!ax.Contains(">107<")||ax.Contains("Label")||!bx.Contains(">207<")||!bx.Contains("nil=")||!bx.Contains("\n"))throw new Exception("options isolation");
                    if(S.Deserialize(ax,ao,info)!.Value!=7||S.Deserialize(bx,bo,info)!.Value!=7)throw new Exception("roundtrip");
                    var external=new XmlSerializerOptions{TypeInfoResolver=a};external.Converters.Add(new Offset(300));
                    var foreignInfo=UnusedOwner.Default.Entry;
                    string ex=S.Serialize(value,external,foreignInfo);
                    if(!ex.Contains(">307<")||S.Deserialize(ex,external,foreignInfo)!.Value!=7||UnusedOwner.Calls!=0)throw new Exception("external owner");
                    var manual=new XmlTypeInfo<Model>("manual",()=>new Model(),info.Properties,"urn:manual");
                    string mx=S.Serialize(value,ao,manual);
                    if(!mx.Contains("<manual")||!mx.Contains("urn:manual")||S.Deserialize(mx,ao,manual)!.Value!=7)throw new Exception("manual root");
                    if(S.Serialize(value,ao)!=ax||!ReferenceEquals(a.Entry,info)||!ReferenceEquals(ao.TypeInfoResolver,a))throw new Exception("cache or owner mutation");
                    return "ok";
                }
            }
            """;
        var (output, run) = GenerateSources(reverse ? new[] { consumer, models } : new[] { models, consumer });
        run.Diagnostics.ShouldBeEmpty(); run.Results.ShouldHaveSingleItem().GeneratedSources.Length.ShouldBe(2);
        EmitHintConsumer(output).ShouldBe("ok");
    }
    [TestCase("S.Serialize(model, info)")]
    [TestCase("S.Deserialize<Model>(\"<wire/>\", info)")]
    [TestCase("S.Serialize(model, info, options)")]
    [TestCase("S.Deserialize<Model>(\"<wire/>\", info, options)")]
    [TestCase("S.Serialize(model, options, wrong)")]
    [TestCase("S.Deserialize<Model>(\"<wire/>\", options, wrong)")]
    public void Typed_string_metadata_requires_correct_definition_and_explicit_options(string expression)
    {
        var (output, run) = GenerateSources(TypedStringProbe(expression));
        run.Diagnostics.ShouldBeEmpty();
        // Preserve the original call: base metadata now admits it, with value compatibility checked at runtime.
        if (string.Equals(expression, "S.Serialize(model, options, wrong)", StringComparison.Ordinal)) {
            output.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error).ShouldBeFalse();
            var call = output.SyntaxTrees.ShouldHaveSingleItem().GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>().Single();
            var method = output.GetSemanticModel(call.SyntaxTree).GetSymbolInfo(call).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!;
            method.IsGenericMethod.ShouldBeFalse(); method.Parameters[^1].Type.Name.ShouldBe("XmlTypeInfo");
            EmitHintConsumer(output).ShouldBe("ok"); return;
        }
        output.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error).ShouldBeTrue();
        using var pe = new MemoryStream(); output.Emit(pe).Success.ShouldBeFalse();
    }
    [TestCase("S.Serialize(model, options, info)",true)]
    [TestCase("S.Deserialize(\"<wire/>\", options, info)",true)]
    [TestCase("S.Serialize(value:model, typeInfo:info, options:options)",true)]
    [TestCase("S.Deserialize<Model>(typeInfo:info, options:options, xml:\"<wire/>\")",true)]
    [TestCase("S.Serialize(model, null, options)",false)]
    [TestCase("S.Serialize(model, (System.Type)null, options)",false)]
    [TestCase("S.Serialize<object>(stream, null, options)",false)]
    [TestCase("S.Serialize<System.IO.Stream>(stream, null, options)",false)]
    [TestCase("S.Serialize(stream, options, (XmlSerializerOptions)null)",false)]
    [TestCase("S.Deserialize(\"<wire/>\", (System.Type)null, options)",false)]
    public void Typed_string_and_legacy_consumer_symbols_are_explicit(string expression, bool typed)
    {
        var (output, run) = GenerateSources(TypedStringProbe(expression)); run.Diagnostics.ShouldBeEmpty();
        var syntax = output.SyntaxTrees.ShouldHaveSingleItem().GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>().Single();
        var method = output.GetSemanticModel(syntax.SyntaxTree).GetSymbolInfo(syntax).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!;
        string.Equals(method.Parameters[^1].Name, "typeInfo", StringComparison.Ordinal).ShouldBe(typed);
        if (typed) { method.Parameters[1].Name.ShouldBe("options"); method.Parameters.ShouldAllMatch(p => p.IsOptional.ShouldBeFalse()); }
        EmitHintConsumer(output).ShouldBe("ok");
    }
    [TestCase("S.Serialize(model, null, info)")]
    [TestCase("S.Serialize(model, options, null)")]
    [TestCase("S.Deserialize<Model>(\"<wire/>\", null, info)")]
    [TestCase("S.Deserialize<Model>(\"<wire/>\", options, null)")]
    [TestCase("S.Deserialize<Model>(null, options, info)")]
    public void Typed_string_required_reference_arguments_expose_nullable_warnings(string expression)
    {
        var (output, run) = GenerateSources("#nullable enable\n" + TypedStringProbe(expression).Replace("#nullable disable", ""));
        run.Diagnostics.ShouldBeEmpty();
        // Keep the original null-input row: string/Stream typed routes now require an explicit source type.
        if (string.Equals(expression, "S.Deserialize<Model>(null, options, info)", StringComparison.Ordinal)) {
            output.GetDiagnostics().Any(d => string.Equals(d.Id, "CS0121", StringComparison.Ordinal)).ShouldBeTrue();
            using var failed = new MemoryStream(); output.Emit(failed).Success.ShouldBeFalse(); return;
        }
        output.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error).ShouldBeFalse();
        output.GetDiagnostics().Any(d => string.Equals(d.Id, "CS8625", StringComparison.Ordinal)).ShouldBeTrue();
        using var pe = new MemoryStream(); output.Emit(pe).Success.ShouldBeTrue();
    }

    private static string TypedStringProbe(string expression) => """
        #nullable disable
        using CoreXml;
        using CoreXml.Serialization.Metadata;
        using S=CoreXml.XmlSerializer;
        public class Model { public int Value {get;set;} }
        public static class Consumer {
            public static string Run()=>"ok";
            public static void CompileOnly(Model model,System.IO.Stream stream,XmlSerializerOptions options,XmlTypeInfo<Model> info,XmlTypeInfo<string> wrong) {
        """ + expression + ";}}";
    [TestCase(false)] [TestCase(true)]
    public void Generated_typed_IO_consumers_keep_actual_options_and_root_authority(bool reverse)
    {
        const string models = """
            #nullable enable
            using System;
            using CoreXml;
            using CoreXml.Serialization;
            [XmlRoot("wire",Namespace="urn:wire")] public class Model {public int Value{get;set;} public string? Label{get;set;}}
            [XmlSerializable(typeof(Model),TypeInfoPropertyName="Entry")]
            [XmlSourceGenerationOptions(WriteIndented=true,IgnoreNullValues=true)]
            public partial class Context : XmlSerializerContext { }
            [XmlSerializable(typeof(Model),TypeInfoPropertyName="Entry")]
            public partial class UnusedOwner : XmlSerializerContext {
                public static int Calls;
                protected override XmlSerializerOptions? CreateGeneratedOptions(){Calls++;throw new Exception("owner hook");}
            }
            """;
        const string consumer = """
            #nullable enable
            using System;
            using System.IO;
            using System.Text;
            using CoreXml;
            using CoreXml.Serialization;
            using CoreXml.Serialization.Metadata;
            using S=CoreXml.XmlSerializer;
            public class Offset : XmlConverter<int> {
                readonly int amount; public Offset(int value){amount=value;}
                public override int Read(CoreXmlReader reader,XmlSerializerOptions options)=>reader.ReadElementContentAsInt()-amount;
                public override void Write(CoreXmlWriter writer,int value,XmlSerializerOptions options)=>writer.WriteValue(value+amount);
            }
            public static class Consumer {
                public static string Run(){
                    var custom=new XmlSerializerOptions();custom.Converters.Add(new Offset(100));var context=new Context(custom);
                    var external=new XmlSerializerOptions{TypeInfoResolver=context,IgnoreNullValues=true};external.Converters.Add(new Offset(200));
                    var value=new Model{Value=7,Label="é😀<&\r\n"};var shared=context.Entry;
                    foreach(var options in new[]{Context.Default.Options,custom,external}){
                        foreach(var info in new[]{shared,UnusedOwner.Default.Entry,new XmlTypeInfo<Model>("manual",()=>new Model(),shared.Properties,"urn:manual")}){
                            string expected=S.Serialize(value,options,info);byte[] bytes=S.SerializeToUtf8Bytes(value,options,info);
                            if(!bytes.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(expected))||bytes[0]!=60)throw new Exception("UTF8 wire");
                            using var output=new MemoryStream();S.Serialize(output,value,options,info);
                            if(!output.CanWrite||!output.ToArray().AsSpan().SequenceEqual(bytes))throw new Exception("write ownership");
                            using var input=new MemoryStream(bytes);var a=S.Deserialize(input,options,info);var b=S.Deserialize(bytes.AsSpan(),options,info);
                            if(!input.CanRead||a is null||b is null||a.Value!=7||b.Value!=7||a.Label!=value.Label||b.Label!=value.Label)throw new Exception("read owner/value");
                        }
                    }
                    if(UnusedOwner.Calls!=0||!ReferenceEquals(shared,context.GetTypeInfo(typeof(Model))))throw new Exception("definition owner");
                    return "ok";
                }
            }
            """;
        var (output, run) = GenerateSources(reverse ? new[] { consumer, models } : new[] { models, consumer });
        run.Diagnostics.ShouldBeEmpty(); EmitHintConsumer(output).ShouldBe("ok");
    }
    [TestCase("S.SerializeToUtf8Bytes(model, options, info)")]
    [TestCase("S.Serialize(stream, model, options, info)")]
    [TestCase("S.Deserialize(stream, options, info)")]
    [TestCase("S.Deserialize(default(System.ReadOnlySpan<byte>), options, info)")]
    [TestCase("S.SerializeToUtf8Bytes(value:model, typeInfo:info, options:options)")]
    [TestCase("S.Serialize(utf8Xml:stream, value:model, typeInfo:info, options:options)")]
    [TestCase("S.Deserialize<Model>(xml:stream, typeInfo:info, options:options)")]
    [TestCase("S.Deserialize<Model>(utf8Xml:default(System.ReadOnlySpan<byte>), typeInfo:info, options:options)")]
    public void Typed_IO_compile_only_probes_select_required_metadata_last_methods(string expression)
    {
        var (output, run) = GenerateSources(TypedStringProbe(expression)); run.Diagnostics.ShouldBeEmpty();
        var syntax = output.SyntaxTrees.ShouldHaveSingleItem().GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>().Single();
        var method = output.GetSemanticModel(syntax.SyntaxTree).GetSymbolInfo(syntax).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!;
        method.Parameters[^1].Name.ShouldBe("typeInfo"); method.Parameters[^2].Name.ShouldBe("options"); method.Parameters.ShouldAllMatch(p => p.IsOptional.ShouldBeFalse());
        EmitHintConsumer(output).ShouldBe("ok");
    }
    [TestCase("S.SerializeToUtf8Bytes(model, info)")]
    [TestCase("S.Serialize(stream, model, info)")]
    [TestCase("S.Deserialize<Model>(stream, info)")]
    [TestCase("S.Deserialize<Model>(default(System.ReadOnlySpan<byte>), info)")]
    [TestCase("S.SerializeToUtf8Bytes(model, options, wrong)")]
    [TestCase("S.Serialize(stream, model, options, wrong)")]
    [TestCase("S.Deserialize<Model>(stream, options, wrong)")]
    [TestCase("S.Deserialize<Model>(default(System.ReadOnlySpan<byte>), options, wrong)")]
    public void Typed_IO_requires_options_and_matching_typed_metadata(string expression)
    {
        var (output, run) = GenerateSources(TypedStringProbe(expression)); run.Diagnostics.ShouldBeEmpty();
        // Keep both original wrong-write rows: base metadata now binds, with runtime value checks.
        if (expression is "S.SerializeToUtf8Bytes(model, options, wrong)" or "S.Serialize(stream, model, options, wrong)") {
            output.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error).ShouldBeFalse();
            var call = output.SyntaxTrees.ShouldHaveSingleItem().GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>().Single();
            var method = output.GetSemanticModel(call.SyntaxTree).GetSymbolInfo(call).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!;
            method.IsGenericMethod.ShouldBeFalse(); method.Parameters[^1].Type.Name.ShouldBe("XmlTypeInfo");
            EmitHintConsumer(output).ShouldBe("ok"); return;
        }
        output.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error).ShouldBeTrue();
        using var pe = new MemoryStream(); output.Emit(pe).Success.ShouldBeFalse();
    }
    [TestCase("S.Deserialize<Model>(null, options, info)")]
    [TestCase("S.Deserialize<Model>(default, options, info)")]
    [TestCase("S.Deserialize<Model>(xml:null, options:options, typeInfo:info)")]
    public void Typed_IO_exposes_null_input_overload_migration_without_rewriting_old_calls(string expression)
    {
        var (output, run) = GenerateSources(TypedStringProbe(expression)); run.Diagnostics.ShouldBeEmpty();
        output.GetDiagnostics().Any(d => string.Equals(d.Id, "CS0121", StringComparison.Ordinal)).ShouldBeTrue();
        using var pe = new MemoryStream(); output.Emit(pe).Success.ShouldBeFalse();
    }
    [TestCase("S.Deserialize<Model>((string?)null, options, info)")]
    [TestCase("S.Deserialize<Model>((System.IO.Stream?)null, options, info)")]
    public void Typed_IO_typed_null_migration_still_reports_nonnull_source_warning(string expression)
    {
        var (output, run) = GenerateSources("#nullable enable\n" + TypedStringProbe(expression).Replace("#nullable disable", ""));
        run.Diagnostics.ShouldBeEmpty(); output.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error).ShouldBeFalse();
        output.GetDiagnostics().Any(d => string.Equals(d.Id, "CS8625", StringComparison.Ordinal)).ShouldBeTrue();
        using var pe = new MemoryStream(); output.Emit(pe).Success.ShouldBeTrue();
    }
    [TestCase(false)] [TestCase(true)]
    public void Generated_base_metadata_strings_keep_actual_owner_and_definition(bool reverse)
    {
        const string models = """
            #nullable enable
            using System;using CoreXml;using CoreXml.Serialization;
            [XmlRoot("generated")] public class Model {public int Value{get;set;}public Model? Next{get;set;}}
            [XmlSerializable(typeof(Model),TypeInfoPropertyName="Entry")] public partial class Context:XmlSerializerContext{}
            [XmlSerializable(typeof(Model),TypeInfoPropertyName="Entry")] public partial class Origin:XmlSerializerContext{
                public static int Calls;protected override XmlSerializerOptions? CreateGeneratedOptions(){Calls++;throw new Exception("origin options");}
            }
            """;
        const string consumer = """
            #nullable enable
            using System;using CoreXml;using CoreXml.Serialization;using CoreXml.Serialization.Metadata;using S=CoreXml.XmlSerializer;
            public class Offset:XmlConverter<int>{readonly int amount;public Offset(int a){amount=a;}public override int Read(CoreXmlReader r,XmlSerializerOptions o)=>r.ReadElementContentAsInt()-amount;public override void Write(CoreXmlWriter w,int v,XmlSerializerOptions o)=>w.WriteValue(v+amount);}
            public static class Consumer{public static string Run(){
                var supplied=new XmlSerializerOptions();supplied.Converters.Add(new Offset(10));var context=new Context(supplied);
                var external=new XmlSerializerOptions{TypeInfoResolver=context};external.Converters.Add(new Offset(20));
                var second=new Context(new XmlSerializerOptions());object value=new Model{Value=7,Next=new Model{Value=8}};
                XmlTypeInfo original=context.Entry;XmlTypeInfo origin=Origin.Default.Entry;
                XmlTypeInfo manual=new XmlTypeInfo(typeof(Model),"manual",()=>new Model(),original.Properties);
                foreach(var options in new[]{context.Options,second.Options,external})foreach(var info in new[]{original,origin,manual}){
                    string xml=S.Serialize(value,options,info);var copy=(Model?)S.Deserialize(xml,options,info);
                    if(copy?.Value!=7||copy.Next?.Value!=8||!xml.StartsWith("<"+info.RootName.Name,StringComparison.Ordinal))throw new Exception("owner/root/self");
                    if(info!=manual&&xml!=S.Serialize((Model)value,options,context.Entry))throw new Exception("generic discrepancy");
                }
                if(Origin.Calls!=0||!ReferenceEquals(original,context.GetTypeInfo(typeof(Model))))throw new Exception("metadata owner");return "ok";
            }}
            """;
        var (output, run) = GenerateSources(reverse ? new[] { consumer, models } : new[] { models, consumer });
        run.Diagnostics.ShouldBeEmpty(); EmitHintConsumer(output).ShouldBe("ok");
    }
    [TestCase("S.Serialize(boxed, options, info)",false,"String")]
    [TestCase("S.Serialize(model, options, info)",false,"String")]
    [TestCase("S.Deserialize(\"<m/>\", options, info)",false,"Object")]
    [TestCase("S.Serialize(value:boxed, typeInfo:info, options:options)",false,"String")]
    [TestCase("S.Deserialize(xml:\"<m/>\", typeInfo:info, options:options)",false,"Object")]
    [TestCase("S.Serialize(model, options, typed)",true,"String")]
    [TestCase("S.Deserialize(\"<m/>\", options, typed)",true,"Model")]
    [TestCase("S.Serialize(boxed, options, typed)",false,"String")]
    [TestCase("S.Serialize(model, options, (XmlTypeInfo)null)",false,"String")]
    [TestCase("S.Deserialize(\"<m/>\", options, (XmlTypeInfo)null)",false,"Object")]
    [TestCase("S.Serialize(model, options, (XmlTypeInfo<Model>)null)",true,"String")]
    [TestCase("S.Deserialize(\"<m/>\", options, (XmlTypeInfo<Model>)null)",true,"Model")]
    [TestCase("S.Serialize(model, options, null)",true,"String")]
    [TestCase("S.Serialize(model, options, wrong)",false,"String")]
    public void Base_metadata_compile_only_symbols_distinguish_generic_and_runtime_roots(string expression, bool generic, string result)
    {
        var (output, run) = GenerateSources(UntypedStringProbe(expression)); run.Diagnostics.ShouldBeEmpty();
        var call = output.SyntaxTrees.ShouldHaveSingleItem().GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>().Single();
        var method = output.GetSemanticModel(call.SyntaxTree).GetSymbolInfo(call).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!;
        method.IsGenericMethod.ShouldBe(generic); method.ReturnType.Name.ShouldBe(result);
        method.Parameters[1].Name.ShouldBe("options"); method.Parameters[2].Name.ShouldBe("typeInfo");
        method.Parameters[1].Type.ToDisplayString().ShouldBe("CoreXml.XmlSerializerOptions");
        ((INamedTypeSymbol)method.Parameters[2].Type).IsGenericType.ShouldBe(generic); method.Parameters.ShouldAllMatch(p => p.IsOptional.ShouldBeFalse());
        EmitHintConsumer(output).ShouldBe("ok");
    }
    [TestCase("S.Serialize(boxed, info)")]
    [TestCase("S.Deserialize(\"<m/>\", info)")]
    [TestCase("S.Serialize(boxed, info, options)")]
    [TestCase("S.Deserialize(\"<m/>\", info, options)")]
    [TestCase("S.Serialize<Model>(model, options, wrong)")]
    [TestCase("S.Deserialize<Model>(\"<m/>\", options, info)")]
    public void Base_metadata_does_not_invent_owner_or_erase_explicit_generic_type_checks(string expression)
    {
        var (output, run) = GenerateSources(UntypedStringProbe(expression)); run.Diagnostics.ShouldBeEmpty();
        output.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error).ShouldBeTrue();
        using var pe = new MemoryStream(); output.Emit(pe).Success.ShouldBeFalse();
    }

    [Test]
    public void Function_pointer_root_is_rejected_before_nil_or_preparation()
    {
        const string source = """
            #nullable enable
            using System;using CoreXml;using CoreXml.Serialization.Metadata;using S=CoreXml.XmlSerializer;
            public static class Consumer{public static unsafe string Run(){
                var info=new XmlTypeInfo(typeof(delegate*<void>),"f",null,Array.Empty<XmlPropertyInfo>());var options=new XmlSerializerOptions();
                foreach(bool write in new[]{true,false}){try{if(write)S.Serialize(null,options,info);else S.Deserialize("<f xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>",options,info);throw new Exception("accepted pointer");}catch(NotSupportedException ex){if(!ex.Message.Contains("XML metadata root",StringComparison.Ordinal)||options.IsReadOnly)throw;}}
                return "ok";
            }}
            """;
        var (output, run) = GenerateSources(source); run.Diagnostics.ShouldBeEmpty();
        output = output.WithOptions(((CSharpCompilationOptions)output.Options).WithAllowUnsafe(true));
        EmitHintConsumer(output).ShouldBe("ok");
    }

    private static string UntypedStringProbe(string expression) => """
        #nullable disable
        using CoreXml;using CoreXml.Serialization.Metadata;using S=CoreXml.XmlSerializer;
        public class Model{public int Value{get;set;}}
        public static class Consumer{public static string Run()=>"ok";
        public static void CompileOnly(object boxed,Model model,System.IO.Stream stream,XmlSerializerOptions options,XmlTypeInfo info,XmlTypeInfo<Model> typed,XmlTypeInfo<string> wrong){
        """ + expression + ";}}";
    [TestCase(false)] [TestCase(true)]
    public void Generated_base_metadata_IO_keeps_actual_owner_and_operation_local_roots(bool reverse)
    {
        const string models = """
            #nullable enable
            using System;using System.Collections.Generic;using CoreXml;using CoreXml.Serialization;
            [XmlRoot("generated")]public class Model{public int Value{get;set;}public Model? Next{get;set;}public List<Model>? Items{get;set;}public Dictionary<string,Model>? Map{get;set;}}
            [XmlSerializable(typeof(Model),TypeInfoPropertyName="Entry")]public partial class Context:XmlSerializerContext{}
            [XmlSerializable(typeof(Model),TypeInfoPropertyName="Entry")]public partial class Origin:XmlSerializerContext{public static int Calls;protected override XmlSerializerOptions? CreateGeneratedOptions(){Calls++;throw new Exception("origin");}}
            """;
        const string consumer = """
            #nullable enable
            using System;using System.IO;using System.Text;using CoreXml;using CoreXml.Serialization;using CoreXml.Serialization.Metadata;using S=CoreXml.XmlSerializer;
            public class Offset:XmlConverter<int>{readonly int n;public Offset(int value){n=value;}public override int Read(CoreXmlReader r,XmlSerializerOptions o)=>r.ReadElementContentAsInt()-n;public override void Write(CoreXmlWriter w,int v,XmlSerializerOptions o)=>w.WriteValue(v+n);}
            public static class Consumer{public static string Run(){
                var custom=new XmlSerializerOptions();custom.Converters.Add(new Offset(10));var context=new Context(custom);
                var external=new XmlSerializerOptions{TypeInfoResolver=context};external.Converters.Add(new Offset(20));
                object value=new Model{Value=7,Next=new Model{Value=8},Items=new(){new Model{Value=9}},Map=new(){["k"]=new Model{Value=10}}};
                XmlTypeInfo shared=context.Entry;XmlTypeInfo origin=Origin.Default.Entry;XmlTypeInfo manual=new XmlTypeInfo(typeof(Model),"manual",()=>new Model(),shared.Properties);
                foreach(var options in new[]{Context.Default.Options,custom,external})foreach(var info in new[]{shared,origin,manual}){
                    string xml=S.Serialize(value,options,info);byte[] bytes=S.SerializeToUtf8Bytes(value,options,info);
                    if(!bytes.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(xml))||bytes[0]!=60)throw new Exception("wire");
                    using var output=new MemoryStream();S.Serialize(output,value,options,info);if(!output.CanWrite||!output.ToArray().AsSpan().SequenceEqual(bytes))throw new Exception("output");
                    using var input=new MemoryStream(bytes);Check((Model?)S.Deserialize(input,options,info));Check((Model?)S.Deserialize(bytes.AsSpan(),options,info));if(!input.CanRead)throw new Exception("input ownership");
                }
                if(Origin.Calls!=0||!ReferenceEquals(shared,context.GetTypeInfo(typeof(Model))))throw new Exception("definition owner");return "ok";
            }
            static void Check(Model? m){if(m is null||m.Value!=7||m.Next?.Value!=8||m.Items?[0].Value!=9||m.Map?["k"].Value!=10)throw new Exception("root/self/owner");}}
            """;
        var (output, run) = GenerateSources(reverse ? new[] { consumer, models } : new[] { models, consumer });
        run.Diagnostics.ShouldBeEmpty(); EmitHintConsumer(output).ShouldBe("ok");
    }
    [TestCase("S.SerializeToUtf8Bytes(boxed,options,info)",false)]
    [TestCase("S.Serialize(stream,boxed,options,info)",false)]
    [TestCase("S.Deserialize(stream,options,info)",false)]
    [TestCase("S.Deserialize(default(System.ReadOnlySpan<byte>),options,info)",false)]
    [TestCase("S.SerializeToUtf8Bytes(value:boxed,typeInfo:info,options:options)",false)]
    [TestCase("S.Serialize(utf8Xml:stream,value:boxed,typeInfo:info,options:options)",false)]
    [TestCase("S.Deserialize(xml:stream,typeInfo:info,options:options)",false)]
    [TestCase("S.Deserialize(utf8Xml:default(System.ReadOnlySpan<byte>),typeInfo:info,options:options)",false)]
    [TestCase("S.SerializeToUtf8Bytes(model,options,typed)",true)]
    [TestCase("S.Serialize(stream,model,options,typed)",true)]
    [TestCase("S.Deserialize(stream,options,typed)",true)]
    [TestCase("S.Deserialize(default(System.ReadOnlySpan<byte>),options,typed)",true)]
    public void Base_IO_compile_only_symbols_distinguish_generic_and_runtime_metadata(string expression, bool generic)
    {
        var (output, run) = GenerateSources(UntypedStringProbe(expression)); run.Diagnostics.ShouldBeEmpty();
        var call = output.SyntaxTrees.ShouldHaveSingleItem().GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>().Single();
        var method = output.GetSemanticModel(call.SyntaxTree).GetSymbolInfo(call).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!;
        method.IsGenericMethod.ShouldBe(generic); ((INamedTypeSymbol)method.Parameters[^1].Type).IsGenericType.ShouldBe(generic);
        method.Parameters[^1].Name.ShouldBe("typeInfo"); method.Parameters[^2].Name.ShouldBe("options"); method.Parameters.ShouldAllMatch(p => p.IsOptional.ShouldBeFalse());
        if (string.Equals(method.Name, "SerializeToUtf8Bytes", StringComparison.Ordinal)) method.ReturnType.ShouldBeAssignableTo<IArrayTypeSymbol>()!.ElementType.SpecialType.ShouldBe(SpecialType.System_Byte);
        else if (string.Equals(method.Name, "Serialize", StringComparison.Ordinal)) method.ReturnsVoid.ShouldBeTrue();
        else method.ReturnType.Name.ShouldBe(generic ? "Model" : "Object");
        EmitHintConsumer(output).ShouldBe("ok");
    }
    [TestCase("S.SerializeToUtf8Bytes<Model>(model, options, wrong)")]
    [TestCase("S.Serialize<Model>(stream, model, options, wrong)")]
    [TestCase("S.SerializeToUtf8Bytes(boxed, info)")]
    [TestCase("S.Serialize(stream, boxed, info)")]
    [TestCase("S.Deserialize(stream, info)")]
    [TestCase("S.Deserialize(default(System.ReadOnlySpan<byte>), info)")]
    public void Base_IO_does_not_guess_owner_or_erase_explicit_generic_checks(string expression)
    {
        var (output, run) = GenerateSources(UntypedStringProbe(expression)); run.Diagnostics.ShouldBeEmpty();
        output.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error).ShouldBeTrue();
        using var pe = new MemoryStream(); output.Emit(pe).Success.ShouldBeFalse();
    }
    [TestCase("S.Deserialize(null, options, info)")]
    [TestCase("S.Deserialize(default, options, info)")]
    [TestCase("S.Deserialize(xml:null, options:options, typeInfo:info)")]
    public void Base_IO_preserves_original_null_default_calls_as_explicit_source_migrations(string expression)
    {
        var (output, run) = GenerateSources(UntypedStringProbe(expression)); run.Diagnostics.ShouldBeEmpty();
        output.GetDiagnostics().Any(d => string.Equals(d.Id, "CS0121", StringComparison.Ordinal)).ShouldBeTrue();
        using var pe = new MemoryStream(); output.Emit(pe).Success.ShouldBeFalse();
    }

    [Test]
    public void Function_pointer_root_cannot_enter_IO_or_nil_bypasses()
    {
        const string source = """
            #nullable enable
            using System;using System.IO;using System.Text;using CoreXml;using CoreXml.Serialization.Metadata;using S=CoreXml.XmlSerializer;
            public static class Consumer{public static unsafe string Run(){
                var info=new XmlTypeInfo(typeof(delegate*<void>),"f",null,Array.Empty<XmlPropertyInfo>());var options=new XmlSerializerOptions();byte[] bytes=Encoding.UTF8.GetBytes("<f xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>");
                using var input=new MemoryStream(bytes);using var output=new MemoryStream();
                for(int route=0;route<4;route++){try{if(route==0)S.SerializeToUtf8Bytes(null,options,info);else if(route==1)S.Serialize(output,null,options,info);else if(route==2)S.Deserialize(input,options,info);else S.Deserialize(bytes.AsSpan(),options,info);throw new Exception("accepted pointer");}catch(NotSupportedException ex){if(!ex.Message.Contains("XML metadata root",StringComparison.Ordinal)||options.IsReadOnly||input.Position!=0||output.Length!=0)throw;}}
                return "ok";
            }}
            """;
        var (output, run) = GenerateSources(source); run.Diagnostics.ShouldBeEmpty();
        output = output.WithOptions(((CSharpCompilationOptions)output.Options).WithAllowUnsafe(true));
        EmitHintConsumer(output).ShouldBe("ok");
    }
    [TestCase(false)] [TestCase(true)]
    public void Runtime_function_pointer_root_precedes_generated_context_options(bool reverse)
    {
        const string model = "public class Model { public int Value { get; set; } }";
        const string source = """
            #nullable enable
            using System;using CoreXml;using CoreXml.Serialization;using S=CoreXml.XmlSerializer;
            [XmlSerializable(typeof(Model))] public partial class C : XmlSerializerContext {
                public int FactoryCalls;public XmlSerializerOptions Produced {get;}=new();
                protected override XmlSerializerOptions? CreateGeneratedOptions(){FactoryCalls++;return Produced;}
            }
            public static class Consumer {public static unsafe string Run(){
                Type type=typeof(delegate*<void>);var options=new XmlSerializerOptions();var context=new C();
                for(int route=0;route<4;route++){
                    try{if(route==0)S.Serialize((object?)null,type,options);else if(route==1)S.Deserialize("<malformed",type,options);else if(route==2)S.Serialize((object?)null,type,context);else S.Deserialize("<malformed",type,context);throw new Exception("accepted pointer");}
                    catch(NotSupportedException ex){if(ex.Message!=$"'{type}' cannot be used as an XML metadata root."||options.IsReadOnly||context.Produced.IsReadOnly||context.FactoryCalls!=0)throw;}
                }
                string xml=S.Serialize(new Model{Value=7},typeof(Model),context);
                if(((Model?)S.Deserialize(xml,typeof(Model),context))?.Value!=7||context.FactoryCalls!=1||!ReferenceEquals(context.Options,context.Produced))throw new Exception("valid generated owner");
                return "ok";
            }}
            """;
        var (output, run) = GenerateSources(reverse ? [model, source] : [source, model]); run.Diagnostics.ShouldBeEmpty();
        output = output.WithOptions(((CSharpCompilationOptions)output.Options).WithAllowUnsafe(true));
        var tree = output.SyntaxTrees.Single(t => string.Equals(t.GetText().ToString(), source, StringComparison.Ordinal));
        var calls = tree.GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>()
            .Where(n => n.Expression.ToString() is "S.Serialize" or "S.Deserialize").ToArray();
        calls.Length.ShouldBe(6);
        foreach (var call in calls)
        {
            var method = output.GetSemanticModel(tree).GetSymbolInfo(call).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!;
            method.IsGenericMethod.ShouldBeFalse(); method.Parameters[1].Type.ToDisplayString().ShouldBe("System.Type");
        }
        EmitHintConsumer(output).ShouldBe("ok");
    }
}
