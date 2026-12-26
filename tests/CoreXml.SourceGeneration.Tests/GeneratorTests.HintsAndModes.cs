using System.Globalization;
using System.Runtime.Loader;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using CoreXml.SourceGeneration;
using CoreXml.Serialization;
using Xunit;

namespace CoreXml.Tests;

public sealed partial class GeneratorTests
{
    [Fact]
    public void Nullable_URI_scalar_classification_preserves_emitted_annotations()
    {
        const string preamble = "#nullable enable\nusing System;\nusing System.Collections.Generic;\nusing CoreXml;\nusing CoreXml.Serialization;\nusing CoreXml.Serialization.Metadata;\nusing U = System.Uri;\n";
        const string registration = "[XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext { }\n";
        const string directConsumer = """
            public static class Consumer
            {
                public static string Run()
                {
                    var context = (XmlSerializerContext)typeof(Context).GetProperty("Default")!.GetValue(null)!;
                    var generated = (XmlTypeInfo<Model>)typeof(Context).GetProperty("Model")!.GetValue(context)!;
                    var reflected = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(Model))!;
                    if (context.GetTypeInfo(typeof(Uri)) is not null || generated.Properties.Count != 1 || reflected.Properties.Count != 1)
                        throw new Exception("Unexpected URI object contract or property count.");
                    var p = generated.Properties[0]; var q = reflected.Properties[0]; string kind = p.Kind.ToString();
                    if (generated.RootName.Name != "wire" || p.PropertyType != typeof(Uri) || kind != "__KIND__" ||
                        p.Name != "Value" || p.Name != q.Name || p.PropertyType != q.PropertyType || p.Kind != q.Kind ||
                        p.NamespaceUri != q.NamespaceUri || p.IsRequired != q.IsRequired || p.Order != q.Order || p.Set is null || q.Set is null)
                        throw new Exception("Generated/reflection URI metadata mismatch.");
                    var created = generated.CreateObject!();
                    p.Set(created, new Uri("factory", UriKind.Relative));
                    if (((Uri)p.Get(created)!).OriginalString != "factory") throw new Exception("Generated URI accessors.");
                    var generatedOptions = new XmlSerializerOptions { TypeInfoResolver = context };
                    foreach (var options in new[] { generatedOptions, new XmlSerializerOptions { TypeInfoResolver = new ReflectionXmlTypeInfoResolver() } })
                    {
                        foreach (string lexical in new[] { "part?a=1&b=2", "https://example.test/p?a=1&b=2" })
                        {
                            string escaped = lexical.Replace("&", "&amp;");
                            string wire = kind switch
                            {
                                "Element" => "<wire><Value>" + escaped + "</Value></wire>",
                                "Attribute" => "<wire Value=\"" + escaped + "\" />",
                                _ => "<wire>" + escaped + "</wire>"
                            };
                            var value = new Model { Value = new Uri(lexical, UriKind.RelativeOrAbsolute) };
                            if (XmlSerializer.Serialize(value, options) != wire) throw new Exception("URI exact wire.");
                            var read = XmlSerializer.Deserialize<Model>(wire, options)!;
                            if (read.Value!.OriginalString != lexical || XmlSerializer.Serialize(read, options) != wire)
                                throw new Exception("URI original-string/read/rewrite.");
                        }
                        var empty = new Model { Value = null! };
                        if (kind == "Text")
                        {
                            try { XmlSerializer.Serialize(empty, options); throw new Exception("Null URI Text accepted."); }
                            catch (CoreXml.XmlProcessingException error) when (error.Message == "Null text 'Value' has no unambiguous XML representation; use an element member.") { }
                        }
                        else
                        {
                            string wire = XmlSerializer.Serialize(empty, options);
                            if (kind == "Attribute" && wire != "<wire />") throw new Exception("Null URI attribute not omitted.");
                            if (kind == "Element")
                            {
                                var node = System.Xml.Linq.XElement.Parse(wire).Element("Value")!;
                                if ((string?)node.Attribute(System.Xml.Linq.XName.Get("nil", "http://www.w3.org/2001/XMLSchema-instance")) != "true")
                                    throw new Exception("Null URI element lacks nil marker.");
                            }
                            if (XmlSerializer.Deserialize<Model>(wire, options)!.Value is not null) throw new Exception("Null URI roundtrip.");
                        }
                    }
                    if (kind == "Element" && XmlSerializer.Serialize(new Model { Value = null! },
                        new XmlSerializerOptions { TypeInfoResolver = context, IgnoreNullValues = true }) != "<wire />")
                        throw new Exception("Optional URI nil omission.");
                    return "nullable-uri";
                }
            }
            """;
        foreach (string kind in new[] { "Element", "Attribute", "Text" })
        foreach (bool nullable in new[] { false, true })
        {
            string marker = string.Equals(kind, "Text", StringComparison.Ordinal) ? "[XmlText]" : "[Xml" + kind + "(\"Value\")]";
            string source = preamble + "[XmlRoot(\"wire\")] public class Model { " + marker + " public U" +
                (nullable ? "?" : "") + " Value { get; set; } = null!; }\n" + registration + directConsumer.Replace("__KIND__", kind, StringComparison.Ordinal);
            var (output, run) = GenerateSources(source);
            Assert.Empty(run.Diagnostics); Assert.Null(Assert.Single(run.Results).Exception);
            var property = Assert.Single(output.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>());
            Assert.Equal(nullable ? NullableAnnotation.Annotated : NullableAnnotation.NotAnnotated, property.Type.NullableAnnotation);
            Assert.Equal(nullable ? "System.Uri?" : "System.Uri", property.Type.ToDisplayString());
            string generated = Assert.Single(Assert.Single(run.Results).GeneratedSources).SourceText.ToString();
            Assert.DoesNotContain("XmlTypeInfo<global::System.Uri", generated);
            Assert.Contains(nullable ? "(global::System.Uri?)v!" : "(global::System.Uri)v!", generated);
            Assert.Equal("nullable-uri", EmitHintConsumer(output));
        }
        {
            string source = preamble + "public class Base { [XmlAttribute(\"Value\")] public U? Value { get; set; } } " +
                "[XmlRoot(\"wire\")] public class Model : Base { }\n" + registration + directConsumer.Replace("__KIND__", "Attribute", StringComparison.Ordinal);
            var (output, run) = GenerateSources(source); Assert.Empty(run.Diagnostics); Assert.Null(Assert.Single(run.Results).Exception);
            string generated = Assert.Single(Assert.Single(run.Results).GeneratedSources).SourceText.ToString();
            Assert.Contains("((global::Base)o).Value = (global::System.Uri?)v!", generated);
            Assert.DoesNotContain("XmlTypeInfo<global::System.Uri", generated);
            Assert.Equal("nullable-uri", EmitHintConsumer(output));
        }
        {
            const string model = "[XmlRoot(\"wire\")] public class Model { public Uri?[] Array { get; set; } = []; public List<Uri?> Items { get; set; } = []; public Dictionary<string, Uri?> Map { get; set; } = []; }\n";
            const string consumer = """
                public static class Consumer
                {
                    public static string Run()
                    {
                        var context = (XmlSerializerContext)typeof(Context).GetProperty("Default")!.GetValue(null)!;
                        var info = (XmlTypeInfo<Model>)typeof(Context).GetProperty("Model")!.GetValue(context)!;
                        if (context.GetTypeInfo(typeof(Uri)) is not null || info.Properties.Count != 3) throw new Exception("URI graph metadata.");
                        const string wire = "<wire><Array><Item>relative</Item><Item xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" /></Array><Items><Item>https://example.test/?a=1&amp;b=2</Item></Items><Map><Entry key=\"key\"><Value>part</Value></Entry></Map></wire>";
                        foreach (var options in new[] { new XmlSerializerOptions { TypeInfoResolver = context },
                            new XmlSerializerOptions { TypeInfoResolver = new ReflectionXmlTypeInfoResolver() } })
                        {
                            var read = XmlSerializer.Deserialize<Model>(wire, options)!;
                            if (read.Array.Length != 2 || read.Array[0]!.OriginalString != "relative" || read.Array[1] is not null ||
                                read.Items.Count != 1 || read.Items[0]!.OriginalString != "https://example.test/?a=1&b=2" ||
                                read.Map.Count != 1 || read.Map["key"]!.OriginalString != "part" || XmlSerializer.Serialize(read, options) != wire)
                                throw new Exception("URI graph exact read-first/wire.");
                        }
                        return "nullable-uri";
                    }
                }
                """;
            var (output, run) = GenerateSources(preamble + model + registration + consumer);
            Assert.Empty(run.Diagnostics); Assert.Null(Assert.Single(run.Results).Exception);
            string generated = Assert.Single(Assert.Single(run.Results).GeneratedSources).SourceText.ToString();
            Assert.DoesNotContain("XmlTypeInfo<global::System.Uri", generated);
            Assert.Contains("(global::System.Uri?[])v!", generated);
            Assert.Contains("(global::System.Collections.Generic.List<global::System.Uri?>)v!", generated);
            Assert.Contains("new global::System.Collections.Generic.List<global::System.Uri>();", generated);
            Assert.Contains("new global::System.Collections.Generic.Dictionary<string, global::System.Uri>();", generated);
            Assert.Equal("nullable-uri", EmitHintConsumer(output));
        }
        {
            var (output, run) = GenerateSources(preamble + """
                namespace Other { public class Uri { public int Number { get; set; } } }
                [XmlRoot("wire")] public class Model { public Other.Uri? Value { get; set; } }
                """ + registration + """
                public static class Consumer { public static string Run() {
                    var context = Context.Default;
                    if (context.GetTypeInfo(typeof(Other.Uri)) is null) throw new Exception("Ordinary nullable class lost metadata.");
                    const string wire = "<wire><Value><Number>7</Number></Value></wire>";
                    var value = XmlSerializer.Deserialize<Model>(wire, context)!;
                    if (value.Value!.Number != 7 || XmlSerializer.Serialize(value, context) != wire) throw new Exception("Ordinary nullable class wire.");
                    return "nullable-uri";
                } }
                """);
            Assert.Empty(run.Diagnostics); Assert.Null(Assert.Single(run.Results).Exception);
            Assert.Equal("nullable-uri", EmitHintConsumer(output));
        }
        static void Reject(string model, string reason)
        {
            var (output, run) = Generate(model);
            var result = Assert.Single(run.Results); Assert.Null(result.Exception); Assert.Empty(result.GeneratedSources);
            var diagnostic = Assert.Single(run.Diagnostics);
            Assert.Equal("CXMLG002", diagnostic.Id); Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
            Assert.Equal("CoreXml", diagnostic.Descriptor.Category);
            Assert.Equal("Type 'Model' is unsupported: " + reason, diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture));
            Assert.True(diagnostic.Location.IsInSource);
            string text = diagnostic.Location.SourceTree!.GetText().ToString();
            Assert.Equal("Model", text.Substring(diagnostic.Location.SourceSpan.Start, diagnostic.Location.SourceSpan.Length));
            Assert.Equal(text.IndexOf("public class Model", StringComparison.Ordinal) + "public class ".Length, diagnostic.Location.SourceSpan.Start);
            Assert.Equal(new[] { "CS0534" }, output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), StringComparer.Ordinal);
            Assert.Empty(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning));
            using var pe = new MemoryStream(); var emitted = output.Emit(pe);
            Assert.False(emitted.Success); Assert.Equal(0, pe.Length);
            Assert.Equal(new[] { "CS0534" }, emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), StringComparer.Ordinal);
        }
        foreach (string kind in new[] { "Attribute", "Text" })
            Reject("namespace Other { public class Uri { } } public class Model { [Xml" + kind + (string.Equals(kind, "Attribute", StringComparison.Ordinal) ? "(\"Value\")" : "") + "] public Other.Uri? Value { get; set; } }",
                "property 'Value' maps a non-scalar type as " + kind);
        Reject("public class Model { [XmlAttribute(\"Value\"), XmlElement(\"Value\")] public Uri? Value { get; set; } }", "property 'Value' has conflicting mapping attributes");
        Reject("public class Model { [XmlAttribute(\"a:b\")] public Uri? Value { get; set; } }", "property 'Value' has invalid XML name 'a:b'");
        Reject("public class Model { [XmlAttribute(\"xmlns\")] public Uri? Value { get; set; } }", "property 'Value' uses a reserved XML name or namespace");
        Reject("public class Model { [XmlAttribute(\"dup\")] public Uri? Value { get; set; } [XmlAttribute(\"dup\")] public Uri? Other { get; set; } }", "duplicate Attribute mapping '{}dup'");
        Reject("public class Model { [XmlText] public Uri? Value { get; set; } [XmlText] public Uri? Other { get; set; } }", "only one text-mapped property is supported");
        Reject("public class Model { [XmlText] public Uri? Value { get; set; } public int Other { get; set; } }", "text and element mappings cannot be combined");
        Reject("public class Model { private Model() { } public Uri? Value { get; set; } }", "a public parameterless constructor is required");
    }

    [Fact]
    public void Constructor_obsolete_null_messages_remain_warning_only()
    {
        string[] shapes = ["direct", "property", "list", "dictionary", "array"];
        string Root(string shape) => shape switch
        {
            "direct" => "",
            "property" => "[XmlRoot(\"outer\")] public class Model { public Bad? Value { get; set; } }",
            "list" => "[XmlRoot(\"outer\")] public class Model { public List<Bad> Value { get; set; } = null!; }",
            "dictionary" => "[XmlRoot(\"outer\")] public class Model { public Dictionary<string, Bad> Value { get; set; } = null!; }",
            "array" => "[XmlRoot(\"outer\")] public class Model { public Bad[] Value { get; set; } = null!; }",
            _ => throw new ArgumentOutOfRangeException(nameof(shape))
        };
        foreach (var (annotation, shape) in shapes.Select(s => ("[Obsolete(null, true)]", s)).Concat(new[]
        {
            ("[Obsolete((string?)null, true)]", "direct"), ("[Obsolete(null, false)]", "direct"),
            ("[Obsolete]", "direct"), ("[Obsolete(\"soft\", false)]", "direct")
        }))
        {
            string rootType = string.Equals(shape, "direct", StringComparison.Ordinal) ? "Bad" : "Model";
            string value = shape switch
            {
                "direct" => "", "property" => "root.Value = bad;",
                "list" => "root.Value = new List<Bad> { bad };",
                "dictionary" => "root.Value = new Dictionary<string, Bad> { [\"key\"] = bad };",
                _ => "root.Value = new[] { bad };"
            };
            string readValue = shape switch
            {
                "direct" => "read.Value", "property" => "read.Value!.Value",
                "dictionary" => "read.Value[\"key\"].Value", _ => "read.Value[0].Value"
            };
            string wire = shape switch
            {
                "direct" => "<wire><Value>7</Value></wire>",
                "property" => "<outer><Value><Value>7</Value></Value></outer>",
                "dictionary" => "<outer><Value><Entry key=\"key\"><Value><Value>7</Value></Value></Entry></Value></outer>",
                _ => "<outer><Value><Item><Value>7</Value></Item></Value></outer>"
            };
            var (output, run) = Generate($$"""
                [XmlRoot("wire")] public class Bad {
                    public static int Calls, Other;
                    {{annotation}} public Bad() { Calls++; }
                    [Obsolete("unused", true)] public Bad(int unused) { Other++; }
                    public int Value { get; set; }
                }
                {{Root(shape)}}
                public static class Consumer {
                    public static string Run() {
                        var context = Context.Default;
                        if(context.Bad.Type != typeof(Bad) || context.Bad.CreateObject == null ||
                           !object.ReferenceEquals(context.Bad, context.GetTypeInfo(typeof(Bad)))) throw new Exception("metadata");
                        var bad = (Bad)context.Bad.CreateObject!(); bad.Value = 7;
                        {{(string.Equals(shape, "direct", StringComparison.Ordinal) ? "var root = bad;" : "var root = (Model)context.Model.CreateObject!();")}}
                        {{value}}
                        string xml = global::CoreXml.XmlSerializer.Serialize(root, context);
                        var read = global::CoreXml.XmlSerializer.Deserialize<{{rootType}}>(xml, context)!;
                        if({{readValue}} != 7 || Bad.Calls != 2 || Bad.Other != 0 ||
                           global::CoreXml.XmlSerializer.Serialize(read, context) != xml) throw new Exception("constructor graph");
                        return xml;
                    }
                }
                """, rootType);
            Positive(output, run, annotation.Contains("soft", StringComparison.Ordinal) ? "CS0618" : "CS0612", wire);
        }
        foreach (string access in new[] { "public", "private" })
            foreach (string annotation in new[] { "[Obsolete(null, true)]", "[Obsolete(null, false)]", "[Obsolete]", "[Obsolete(\"soft\", false)]" })
            {
                var (output, run) = GenerateSources($$"""
                    #nullable enable
                    using System; using CoreXml; using CoreXml.Serialization;
                    [XmlRoot("wire")] public class Model { public int Value { get; set; } }
                    [XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext {
                        public static int Calls;
                        {{annotation}} {{access}} Context() { Calls++; }
                    }
                    public static class Consumer {
                        public static string Run() {
                            var options = new XmlSerializerOptions(); var supplied = new Context(options);
                            if(Context.Calls != 0 || !object.ReferenceEquals(supplied.Options, options) || !options.IsReadOnly ||
                               !object.ReferenceEquals(options.TypeInfoResolver, supplied)) throw new Exception("options constructor");
                            var context = Context.Default;
                            if(Context.Calls != 1 || !object.ReferenceEquals(context, Context.Default) ||
                               !object.ReferenceEquals(context.Model, supplied.Model) ||
                               !object.ReferenceEquals(context.Model, context.GetTypeInfo(typeof(Model)))) throw new Exception("Default");
                            var model = (Model)context.Model.CreateObject!(); model.Value = 7;
                            string xml = XmlSerializer.Serialize(model, context);
                            var read = XmlSerializer.Deserialize<Model>(xml, context)!;
                            if(read.Value != 7 || Context.Calls != 1 || XmlSerializer.Serialize(read, context) != xml) throw new Exception("read");
                            return xml;
                        }
                    }
                    """);
                Positive(output, run, annotation.Contains("soft", StringComparison.Ordinal) ? "CS0618" : "CS0612", "<wire><Value>7</Value></wire>");
            }
        foreach (string shape in shapes)
        {
            var (output, run) = Generate("public class Bad { [Obsolete(\"\", true)] public Bad() {} }" + Root(shape), string.Equals(shape, "direct", StringComparison.Ordinal) ? "Bad" : "Model");
            string name = string.Equals(shape, "property", StringComparison.Ordinal) ? "Bad?" : "Bad";
            var expected = string.Equals(shape, "direct", StringComparison.Ordinal) ? new[] { ("Bad", $"Type '{name}' is unsupported: a public parameterless constructor not marked Obsolete(error: true) is required") } :
                new[] { ("Bad", $"Type '{name}' is unsupported: a public parameterless constructor not marked Obsolete(error: true) is required"), ("Model", "Type 'Model' is unsupported: property 'Value': ") };
            Rejected(output, run, "CXMLG002", expected);
        }
        var (hardOutput, hardRun) = Generate("public class Bad { [Obsolete(\"hard\", true)] public Bad() {} }", "Bad");
        Rejected(hardOutput, hardRun, "CXMLG002", [("Bad", "Type 'Bad' is unsupported: a public parameterless constructor not marked Obsolete(error: true) is required")]);
        foreach (string access in new[] { "public", "private" })
        {
            var (output, run) = GenerateSources("using System; using CoreXml.Serialization; public class Model {} [XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext { [Obsolete(\"\", true)] " + access + " Context() {} }");
            Rejected(output, run, "CXMLG001", [("Context", "'Context' Default requires a zero-parameter constructor that satisfies required members and is not marked Obsolete(error: true).")]);
        }

        static void Positive(Compilation output, GeneratorDriverRunResult run, string warning, string wire)
        {
            Assert.Empty(run.Diagnostics); Assert.Null(Assert.Single(run.Results).Exception); Assert.Single(Assert.Single(run.Results).GeneratedSources);
            var diagnostic = Assert.Single(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning));
            Assert.Equal(warning, diagnostic.Id); Assert.EndsWith(".XmlSerializer.g.cs", diagnostic.Location.SourceTree!.FilePath);
            Assert.Equal(wire, EmitHintConsumer(output, warning));
            var strict = output.WithOptions(((CSharpCompilationOptions)output.Options).WithGeneralDiagnosticOption(ReportDiagnostic.Error));
            using var pe = new MemoryStream(); var emitted = strict.Emit(pe);
            Assert.False(emitted.Success); Assert.Equal(0, pe.Length);
            Assert.Equal(warning, Assert.Single(emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)).Id);
        }
        static void Rejected(Compilation output, GeneratorDriverRunResult run, string id, (string Name, string Message)[] expected)
        {
            Assert.Equal(expected, run.Diagnostics.Select(d => (Name: d.Location.SourceTree!.GetText().ToString(d.Location.SourceSpan), Message: d.GetMessage(System.Globalization.CultureInfo.InvariantCulture))).OrderBy(d => d.Name, StringComparer.Ordinal).ToArray());
            Assert.All(run.Diagnostics, d =>
            {
                Assert.Equal(id, d.Id); Assert.Equal(DiagnosticSeverity.Error, d.Severity); Assert.Equal("CoreXml", d.Descriptor.Category);
                string text = d.Location.SourceTree!.GetText().ToString(), name = text.Substring(d.Location.SourceSpan.Start, d.Location.SourceSpan.Length);
                Assert.Equal(text.IndexOf("public " + (string.Equals(name, "Context", StringComparison.Ordinal) ? "partial " : "") + "class " + name, StringComparison.Ordinal) + ("public " + (string.Equals(name, "Context", StringComparison.Ordinal) ? "partial " : "") + "class ").Length, d.Location.SourceSpan.Start);
            });
            Assert.Null(Assert.Single(run.Results).Exception); Assert.Empty(Assert.Single(run.Results).GeneratedSources);
            Assert.Empty(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning));
            Assert.Equal("CS0534", Assert.Single(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).Id);
            using var pe = new MemoryStream(); var emitted = output.Emit(pe);
            Assert.False(emitted.Success); Assert.Equal(0, pe.Length);
            Assert.Equal("CS0534", Assert.Single(emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)).Id);
        }
    }

    [Theory]
    [InlineData("public class Context : XmlSerializerContext")]
    [InlineData("public partial class Context")]
    public void Invalid_context_reports_diagnostic(string context)
    {
        var (_, run) = Generate("public class Model { }", contextDeclaration: context);
        Assert.Contains(run.Diagnostics, d => string.Equals(d.Id, "CXMLG001", StringComparison.Ordinal));
        var diagnostic = Assert.Single(run.Diagnostics);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity); Assert.Equal("CoreXml", diagnostic.Descriptor.Category);
        Assert.Equal("'Context' must be a public, concrete, partial, nonnested, nongeneric class explicitly deriving from XmlSerializerContext with an actual zero-parameter instance constructor.", diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture));
        Assert.True(diagnostic.Location.IsInSource); Assert.Equal("Context", diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan));
        Assert.Null(Assert.Single(run.Results).Exception); Assert.Empty(Assert.Single(run.Results).GeneratedSources);
    }

    [Fact]
    public void Array_registration_accepts_sz_array_and_rejects_multidimensional_array()
    {
        var (szOutput, szRun) = Generate("public class Model { }", "Model[]");
        Assert.Empty(szRun.Diagnostics);
        using (var pe = new MemoryStream())
        {
            var emitted = szOutput.Emit(pe);
            Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics));
        }

        var (_, run) = Generate("public class Model { }", "Model[,]");
        Assert.Contains(run.Diagnostics, d => string.Equals(d.Id, "CXMLG001", StringComparison.Ordinal));
        var diagnostic = Assert.Single(run.Diagnostics);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity); Assert.Equal("CoreXml", diagnostic.Descriptor.Category);
        Assert.Equal("XmlSerializable requires a supported model type.", diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture));
        Assert.True(diagnostic.Location.IsInSource); Assert.Equal("Context", diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan));
        Assert.Null(Assert.Single(run.Results).Exception); Assert.Empty(Assert.Single(run.Results).GeneratedSources);
    }

    [Theory]
    [InlineData("A", "B_Context", "A_B", "Context")]
    [InlineData("A", "Context", "a", "Context")]
    [InlineData("A_", "B", "A", "_B")]
    [InlineData("@class", "@event", "_class", "_event")]
    [InlineData("\u00C5", "Context", "A\u030A", "Context")]
    public void Distinct_context_hints_are_reversible_and_order_independent(string firstNs, string firstName, string secondNs, string secondName)
    {
        string first = "global::" + firstNs + "." + firstName, second = "global::" + secondNs + "." + secondName;
        string consumer = $$"""
            public static class Consumer {
                public static string Run() {
                    var a={{first}}.Default; var b={{second}}.Default;
                    if(!object.ReferenceEquals(a.Entry,a.GetTypeInfo(typeof(Model))) ||
                       !object.ReferenceEquals(b.Entry,b.GetTypeInfo(typeof(Model))) ||
                       object.ReferenceEquals(a.Entry,b.Entry)) throw new System.Exception("metadata identity");
                    var options=new CoreXml.XmlSerializerOptions {WriteIndented=true};
                    var custom=new {{first}}(options);
                    if(!object.ReferenceEquals(custom.Options,options) || !options.IsReadOnly ||
                       !object.ReferenceEquals(options.TypeInfoResolver,custom) ||
                       !object.ReferenceEquals(custom.Entry,a.Entry)) throw new System.Exception("options");
                    var model=new Model {Value=7};
                    string x=CoreXml.XmlSerializer.Serialize(model,a), y=CoreXml.XmlSerializer.Serialize(model,b);
                    if(CoreXml.XmlSerializer.Deserialize<Model>(x,a)!.Value!=7 ||
                       CoreXml.XmlSerializer.Deserialize<Model>(y,b)!.Value!=7) throw new System.Exception("roundtrip");
                    return x+"|"+y;
                }
            }
            """;
        string[] sources = [HintModel, HintContext(firstNs, firstName), HintContext(secondNs, secondName), consumer];
        Dictionary<string, string>? prior = null;
        foreach (bool reverse in new[] { false, true })
        {
            var (output, run) = GenerateSources(reverse ? sources.Reverse().ToArray() : sources);
            Assert.Empty(run.Diagnostics);
            var result = Assert.Single(run.Results); Assert.Null(result.Exception); Assert.Equal(2, result.GeneratedSources.Length);
            var mapping = result.GeneratedSources.ToDictionary(s => s.HintName, s => s.SourceText.ToString(), StringComparer.Ordinal);
            Assert.Equal(2, mapping.Keys.Distinct(StringComparer.OrdinalIgnoreCase).Count());
            string[] decoded = mapping.Keys.Select(h => {
                const string suffix = ".XmlSerializer.g.cs";
                Assert.EndsWith(suffix, h); string stem = h[..^suffix.Length];
                Assert.Equal(0, stem.Length % 4); Assert.All(stem, c => Assert.True(c is >= '0' and <= '9' or >= 'A' and <= 'F'));
                return Encoding.BigEndianUnicode.GetString(Convert.FromHexString(stem));
            }).OrderBy(s => s, StringComparer.Ordinal).ToArray();
            Assert.Equal(new[] { firstNs + "." + firstName, secondNs + "." + secondName }.OrderBy(s => s, StringComparer.Ordinal), decoded, StringComparer.Ordinal);
            if (prior is not null) Assert.Equal(prior.OrderBy(p => p.Key, StringComparer.Ordinal), mapping.OrderBy(p => p.Key, StringComparer.Ordinal));
            prior = mapping;
            Assert.Equal("<wire><Value>7</Value></wire>|<wire><Value>7</Value></wire>", EmitHintConsumer(output));
        }
    }

    [Fact]
    public void Context_hint_at_the_filename_limit_keeps_the_original_encoding()
    {
        string ns = new string('N', 57);
        var (_, run) = GenerateSources(HintModel, HintContext(ns, "C"), HintContext(ns, "CC"));
        Assert.Empty(run.Diagnostics);
        var names = Assert.Single(run.Results).GeneratedSources.Select(s => s.HintName).ToArray();
        string exact = Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(ns + ".C")) + ".XmlSerializer.g.cs";
        Assert.Equal(255, exact.Length);
        Assert.Contains(exact, names, StringComparer.Ordinal);
        Assert.Matches("^H[0-9A-F]{64}\\.XmlSerializer\\.g\\.cs$", Assert.Single(names, name => !string.Equals(name, exact, StringComparison.Ordinal)));
    }

    [Fact]
    public void Long_hints_distinguish_case_and_qualified_name_boundaries_in_both_input_orders()
    {
        string ns = "Directory." + new string('X', 256);
        string consumer = $$"""
            public static class Consumer {
                public static string Run() {
                    var a = {{ns}}.A.B_Context.Default;
                    var b = {{ns}}.A_B.Context.Default;
                    var c = {{ns}}.A_B.ConText.Default;
                    string wire = CoreXml.XmlSerializer.Serialize(new Model { Value = 7 }, a);
                    var copy = CoreXml.XmlSerializer.Deserialize<Model>(wire, b)!;
                    return CoreXml.XmlSerializer.Serialize(copy, c);
                }
            }
            """;
        string[] input = [HintModel, HintContext(ns + ".A", "B_Context"),
            HintContext(ns + ".A_B", "Context"), HintContext(ns + ".A_B", "ConText"), consumer];
        Dictionary<string, string>? expected = null;
        foreach (bool reverse in new[] { false, true })
        {
            var (output, run) = GenerateSources(reverse ? input.Reverse().ToArray() : input);
            Assert.Empty(run.Diagnostics);
            var result = Assert.Single(run.Results);
            Assert.Null(result.Exception);
            var files = result.GeneratedSources.ToDictionary(s => s.HintName, s => s.SourceText.ToString(), StringComparer.OrdinalIgnoreCase);
            Assert.Equal(3, files.Count);
            Assert.All(files.Keys, name => Assert.Matches("^H[0-9A-F]{64}\\.XmlSerializer\\.g\\.cs$", name));
            if (expected is not null)
                Assert.Equal(expected.OrderBy(p => p.Key, StringComparer.Ordinal), files.OrderBy(p => p.Key, StringComparer.Ordinal));
            expected = files;
            Assert.Equal("<wire><Value>7</Value></wire>", EmitHintConsumer(output));
        }
    }

    [Fact]
    public void Same_context_partial_registrations_still_emit_one_source_in_either_order()
    {
        const string duplicate = "namespace A { [CoreXml.Serialization.XmlSerializable(typeof(Model),TypeInfoPropertyName=\"Entry\")] public partial class Context { } }";
        const string consumer = "public static class Consumer { public static string Run() => A.Context.Default.Entry.RootName.Name; }";
        string[] sources = [HintModel, HintContext("A", "Context"), duplicate, consumer];
        string? hint = null, generated = null;
        foreach (bool reverse in new[] { false, true })
        {
            var (output, run) = GenerateSources(reverse ? sources.Reverse().ToArray() : sources);
            Assert.Empty(run.Diagnostics); var result = Assert.Single(run.Results); Assert.Null(result.Exception);
            var source = Assert.Single(result.GeneratedSources);
            Assert.Single(output.GetTypeByMetadataName("A.Context")!.GetMembers("Entry").OfType<IPropertySymbol>());
            if (hint is not null) { Assert.Equal(hint, source.HintName); Assert.Equal(generated, source.SourceText.ToString()); }
            hint = source.HintName; generated = source.SourceText.ToString(); Assert.Equal("wire", EmitHintConsumer(output));
        }
    }

    private const string HintModel = "#nullable enable\n[CoreXml.Serialization.XmlRoot(\"wire\")] public class Model { public int Value {get;set;} }";
    private static string HintContext(string ns, string name) => "namespace " + ns + " { [CoreXml.Serialization.XmlSerializable(typeof(global::Model),TypeInfoPropertyName=\"Entry\")] public partial class " + name + " : CoreXml.Serialization.XmlSerializerContext { } }";
    private static string EmitHintConsumer(Compilation output, string? expectedWarning = null, string consumerType = "Consumer", int expectedWarningCount = 1)
    {
        var diagnostics = output.GetDiagnostics();
        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error || (d.Severity == DiagnosticSeverity.Warning && !string.Equals(d.Id, expectedWarning, StringComparison.Ordinal)));
        if (expectedWarning is not null) Assert.Equal(expectedWarningCount, diagnostics.Count(d => d.Severity == DiagnosticSeverity.Warning && string.Equals(d.Id, expectedWarning, StringComparison.Ordinal)));
        using var pe = new MemoryStream(); var emitted = output.Emit(pe);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics)); pe.Position = 0;
        var context = new AssemblyLoadContext("SourceHintProbe", isCollectible: true);
        context.Resolving += (_, name) => string.Equals(name.Name, typeof(XmlSerializerContext).Assembly.GetName().Name, StringComparison.Ordinal) ? typeof(XmlSerializerContext).Assembly : null;
        try { return (string)context.LoadFromStream(pe).GetType(consumerType)!.GetMethod("Run")!.Invoke(null, null)!; }
        finally { context.Unload(); }
    }

    [Fact]
    public void Mode_API_is_additive_and_does_not_expose_unimplemented_runtime_settings()
    {
        Assert.Equal(new[] { 0, 1, 2 }, Enum.GetValues<XmlSourceGenerationMode>().Select(v => (int)v));
        Assert.NotNull(Attribute.GetCustomAttribute(typeof(XmlSourceGenerationMode), typeof(FlagsAttribute)));
        Assert.Equal(XmlSourceGenerationMode.Default, new XmlSerializableAttribute(typeof(object)).GenerationMode);
        Assert.Equal(XmlSourceGenerationMode.Default, new XmlSourceGenerationOptionsAttribute().GenerationMode);
        var usage = Assert.IsType<AttributeUsageAttribute>(Attribute.GetCustomAttribute(typeof(XmlSourceGenerationOptionsAttribute), typeof(AttributeUsageAttribute)));
        Assert.Equal(AttributeTargets.Class, usage.ValidOn); Assert.False(usage.AllowMultiple); Assert.False(usage.Inherited);
        Assert.True(typeof(XmlSourceGenerationOptionsAttribute).IsSealed);
        Assert.Empty(Assert.Single(typeof(XmlSourceGenerationOptionsAttribute).GetConstructors()).GetParameters());
        Assert.Equal(new[] { "AllowDtd", "ApplyDefaultValuesOnRead", "DefaultIgnoreCondition", "DictionaryKeyPolicy", "GenerationMode", "IgnoreNullValues", "IndentCharacter", "IndentSize", "InferClosedTypePolymorphism", "MaxCharactersFromEntities", "MaxCharactersInDocument", "MaxDepth", "NewLine", "PreserveInitOnlyPropertyDefaults", "PreserveObjectReferences", "PropertyNameCaseInsensitive", "PropertyNamingPolicy", "RespectNullableAnnotations", "RespectRequiredConstructorParameters", "UnmappedMemberHandling", "UseDataContractAttributes", "WriteIndented", "XmlEdition", "XmlVersion" },
            typeof(XmlSourceGenerationOptionsAttribute).GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly).Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal), StringComparer.Ordinal);
        Assert.Empty(typeof(ModeDerived).GetCustomAttributes(typeof(XmlSourceGenerationOptionsAttribute), inherit: true));
    }

    [XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
    private class ModeBase;
    private sealed class ModeDerived : ModeBase;

    [Theory]
    [InlineData(null, null)] [InlineData(null, "0")] [InlineData(null, "1")]
    [InlineData("0", null)] [InlineData("0", "0")] [InlineData("0", "1")]
    [InlineData("1", null)] [InlineData("1", "0")] [InlineData("1", "1")]
    public void Metadata_mode_uses_unchanged_read_write_graph_options_and_all_context_routes(string? classMode, string? registrationMode)
    {
        bool effectiveMetadata = string.Equals(classMode, "1", StringComparison.Ordinal) || string.Equals(registrationMode, "1", StringComparison.Ordinal);
        var (_, baseline) = effectiveMetadata
            ? GenerateSources(ModeModels, ModeRegistration("1"), ModeSettings("1"))
            : GenerateSources(ModeModels, ModeRegistration(null), ModeSettings(null));
        string expected = Assert.Single(Assert.Single(baseline.Results).GeneratedSources).SourceText.ToString();
        if (effectiveMetadata)
        {
            Assert.DoesNotContain("SupportsFastDeserialize", expected, StringComparison.Ordinal);
            Assert.DoesNotContain("TryDeserialize(", expected, StringComparison.Ordinal);
            Assert.DoesNotContain("TrySerialize(", expected, StringComparison.Ordinal);
            Assert.DoesNotContain("Pending", expected, StringComparison.Ordinal);
        }
        else
        {
            Assert.Contains("Pendingglobal_003A_003AModel", expected, StringComparison.Ordinal);
        }
        string[] sources = [ModeModels, ModeRegistration(registrationMode), ModeSettings(classMode), ModeConsumer];
        foreach (bool reverse in new[] { false, true })
        {
            var (output, run) = GenerateSources(reverse ? sources.Reverse().ToArray() : sources);
            Assert.Empty(run.Diagnostics); Assert.Null(Assert.Single(run.Results).Exception);
            Assert.Equal(expected, Assert.Single(Assert.Single(run.Results).GeneratedSources).SourceText.ToString());
            Assert.Equal("ok", EmitHintConsumer(output));
        }
    }

    [Theory]
    [InlineData(2)] [InlineData(3)] [InlineData(4)] [InlineData(5)]
    [InlineData(-1)] [InlineData(int.MinValue)] [InlineData(int.MaxValue)]
    public void Unsupported_modes_diagnose_each_attribute_even_when_masked_or_without_registrations(int mode)
    {
        string value = mode.ToString(System.Globalization.CultureInfo.InvariantCulture);
        const string message = "GenerationMode must be Default or Metadata. Optimized Serialization and unknown modes are not supported.";
        foreach (bool atClass in new[] { false, true })
        {
            string[] sources = [ModeModels, ModeRegistration(atClass ? "1" : value), ModeSettings(atClass ? value : "1"), ModeGood];
            var (_, run) = GenerateSources(sources); AssertModeErrors(run, 1);
            var diagnostic = Assert.Single(run.Diagnostics);
            Assert.Equal(message, diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture));
            Assert.Equal(sources[atClass ? 2 : 1], diagnostic.Location.SourceTree!.ToString());
            Assert.Contains("partial class Good", Assert.Single(Assert.Single(run.Results).GeneratedSources).SourceText.ToString());
        }
        // A class without roots still validates its own mode; the good sibling can emit and execute.
        var (output, alone) = GenerateSources(ModeModels, ModeSettings(value, "Plain"), ModeGood,
            "public static class Consumer { public static string Run() => Good.Default.Entry.RootName.Name; }");
        AssertModeErrors(alone, 1); Assert.Equal("wire", EmitHintConsumer(output));
        var rootless = Assert.Single(alone.Diagnostics);
        Assert.Equal(message, rootless.GetMessage(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(ModeSettings(value, "Plain"), rootless.Location.SourceTree!.ToString());
    }

    [Theory]
    [InlineData(null, null, null, true)] [InlineData(null, null, "0", true)]
    [InlineData(null, "0", "1", false)] [InlineData("0", null, "1", false)]
    [InlineData("1", null, "1", true)] [InlineData("1", "0", "1", true)]
    [InlineData("1", "1", "1", true)] [InlineData(null, "1", "1", true)] [InlineData("1", "0", "0", true)]
    public void Duplicate_registrations_compare_inherited_logical_intent_not_just_current_output(string? classMode, string? first, string? second, bool accepted)
    {
        string[] roots = [ModeRegistration(first), ModeRegistration(second, declaration: false)];
        foreach (bool reverse in new[] { false, true })
        {
            var (_, run) = GenerateSources(ModeModels, ModeSettings(classMode), roots[reverse ? 1 : 0], roots[reverse ? 0 : 1]);
            if (accepted) { Assert.Empty(run.Diagnostics); Assert.Single(Assert.Single(run.Results).GeneratedSources); }
            else { AssertModeErrors(run, 1); Assert.Empty(Assert.Single(run.Results).GeneratedSources); }
        }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Three_registration_mode_conflicts_cannot_be_cleared_by_later_dictionary_overwrite(bool metadataContext)
    {
        foreach (bool reverse in new[] { false, true })
        {
            string[] registrations = [ModeRegistration("0"), ModeRegistration("1", false), ModeRegistration("0", false)];
            var (_, run) = GenerateSources(new[] { ModeModels, ModeSettings(metadataContext ? "1" : null) }.Concat(reverse ? registrations.Reverse() : registrations).ToArray());
            if (metadataContext) { Assert.Empty(run.Diagnostics); Assert.Single(Assert.Single(run.Results).GeneratedSources); }
            else { AssertModeErrors(run, 2); Assert.Empty(Assert.Single(run.Results).GeneratedSources); }
        }
    }

    [Fact]
    public void All_bad_requests_and_duplicate_settings_are_reported_before_structural_validation()
    {
        var (_, run) = GenerateSources(ModeModels, "using CoreXml.Serialization; [XmlSourceGenerationOptions(GenerationMode=(XmlSourceGenerationMode)2)] [XmlSerializable(typeof(Model),GenerationMode=(XmlSourceGenerationMode)3)] public class Broken {}",
            "using CoreXml.Serialization; [XmlSourceGenerationOptions(GenerationMode=(XmlSourceGenerationMode)4)] public partial class Broken {}");
        AssertModeErrors(run, 4); Assert.Empty(Assert.Single(run.Results).GeneratedSources);
        var (_, equal) = GenerateSources(ModeModels, ModeRegistration("1"), ModeSettings("1"), ModeSettings("1"));
        AssertModeErrors(equal, 1); Assert.Empty(Assert.Single(equal.Results).GeneratedSources);
    }

    [Theory]
    [InlineData("Missing")] [InlineData("null")] [InlineData("1.5")] [InlineData("\"Metadata\"")] [InlineData("Compute()")]
    public void Invalid_mode_expressions_and_unknown_settings_never_crash_or_successfully_compile(string expression)
    {
        foreach (bool atClass in new[] { false, true })
        {
            string cast = "(CoreXml.Serialization.XmlSourceGenerationMode)(" + expression + ")";
            var (output, run) = GenerateSources(ModeModels, ModeRegistration(atClass ? "1" : expression).Replace(cast, expression, StringComparison.Ordinal), ModeSettings(atClass ? expression : "1").Replace(cast, expression, StringComparison.Ordinal));
            Assert.Null(Assert.Single(run.Results).Exception);
            Assert.Contains(output.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
        }
        var (unknown, result) = GenerateSources(ModeModels, ModeRegistration("1"), "using CoreXml.Serialization; [XmlSourceGenerationOptions(WriteIndented=true)] public partial class Context {}");
        // The original WriteIndented fixture is now admitted; keep its input and all five theory IDs.
        Assert.Null(Assert.Single(result.Results).Exception); Assert.Empty(result.Diagnostics);
        Assert.DoesNotContain(unknown.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains("WriteIndented = true", Assert.Single(Assert.Single(result.Results).GeneratedSources).SourceText.ToString());
        var (stillUnknown, rejected) = GenerateSources(ModeModels, ModeRegistration("1"), "using CoreXml.Serialization; [XmlSourceGenerationOptions(DefinitelyUnknown=true)] public partial class Context {}");
        Assert.Null(Assert.Single(rejected.Results).Exception); Assert.Contains(stillUnknown.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Settings_alone_do_not_register_or_inherit_or_create_an_empty_context()
    {
        var (output, run) = GenerateSources("using CoreXml.Serialization; [XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode.Metadata)] public class Base {} public class Derived:Base {} public static class Consumer {public static string Run()=>typeof(Derived).GetCustomAttributes(typeof(XmlSourceGenerationOptionsAttribute),true).Length.ToString();}");
        Assert.Empty(run.Diagnostics); Assert.Empty(Assert.Single(run.Results).GeneratedSources); Assert.Equal("0", EmitHintConsumer(output));
    }

    [Fact]
    public void Mode_validation_preserves_registration_shape_naming_and_explicit_transitive_names()
    {
        var (_, wrong) = GenerateSources(ModeModels, ModeRegistration("1").Replace("typeof(Model)", "typeof(Model[,])", StringComparison.Ordinal));
        Assert.Contains(wrong.Diagnostics, d => string.Equals(d.Id, "CXMLG001", StringComparison.Ordinal)); Assert.Null(Assert.Single(wrong.Results).Exception);
        var (_, conflicting) = GenerateSources(ModeModels, ModeSettings("1"), ModeRegistration("0"), ModeRegistration("1", false).Replace("Entry", "Other", StringComparison.Ordinal));
        Assert.Contains(conflicting.Diagnostics, d => string.Equals(d.Id, "CXMLG003", StringComparison.Ordinal)); Assert.Empty(Assert.Single(conflicting.Results).GeneratedSources);
        string child = "using CoreXml.Serialization; [XmlSerializable(typeof(Leaf),GenerationMode=XmlSourceGenerationMode.Default,TypeInfoPropertyName=\"ChildInfo\")] public partial class Context {}";
        foreach (bool reverse in new[] { false, true })
        {
            string[] roots = [ModeRegistration("1"), child];
            string consumer = ModeConsumer.Replace("var info=a.Entry;", "var info=a.Entry; if(!object.ReferenceEquals(a.ChildInfo,a.GetTypeInfo(typeof(Leaf)))) throw new Exception(\"child metadata\");", StringComparison.Ordinal);
            var (output, run) = GenerateSources(ModeModels, ModeSettings("1"), roots[reverse ? 1 : 0], roots[reverse ? 0 : 1], consumer);
            Assert.Empty(run.Diagnostics); Assert.Single(output.GetTypeByMetadataName("Context")!.GetMembers("ChildInfo"));
            Assert.DoesNotContain(output.GetTypeByMetadataName("Context")!.GetMembers(), m => string.Equals(m.Name, "Leaf", StringComparison.Ordinal));
            Assert.Equal("ok", EmitHintConsumer(output));
        }
    }

    [Theory]
    [InlineData("extension-lambda")] [InlineData("static-func")]
    [InlineData("extension-func")] [InlineData("extension-method-group")]
    public void Immutable_modifier_external_generated_consumers_compile_and_execute(string shape)
    {
        string call = shape switch {
            "extension-lambda" => "a.WithAddedModifier(i => Transform(i))",
            "static-func" => "XmlTypeInfoResolver.WithAddedModifier(a, modifier)",
            "extension-func" => "a.WithAddedModifier(modifier)",
            _ => "a.WithAddedModifier(Transform)"
        };
        const string models = "using CoreXml.Serialization; [XmlRoot(\"wire\",Namespace=\"urn:original\")] public class Model {public static int Calls; public Model(){Calls++;} [XmlRequired] public int Value{get;set;} public Model? Next{get;set;}} public class Missing {}";
        const string contexts = "using CoreXml.Serialization; [XmlSerializable(typeof(Model),TypeInfoPropertyName=\"Entry\")] public partial class A:XmlSerializerContext {} [XmlSerializable(typeof(Model),TypeInfoPropertyName=\"Entry\")] public partial class B:XmlSerializerContext {}";
        string consumer = ModifierConsumer.Replace("__CALL__", call, StringComparison.Ordinal);
        foreach (bool reverse in new[] { false, true })
        {
            string[] sources = [models, contexts, consumer];
            var (output, run) = GenerateSources(reverse ? sources.Reverse().ToArray() : sources);
            Assert.Empty(run.Diagnostics); Assert.Null(Assert.Single(run.Results).Exception);
            Assert.Equal(2, Assert.Single(run.Results).GeneratedSources.Length);
            Assert.Equal("ok", EmitHintConsumer(output));
        }
    }

    [Theory]
    [InlineData("a.WithAddedModifier(observer)", "CS1503")]
    [InlineData("XmlTypeInfoResolver.WithAddedModifier(a, observer)", "CS1503")]
    [InlineData("a.WithAddedModifier(i => {})", "CS1643")]
    public void Immutable_modifier_does_not_admit_Action_observers(string call, string error)
    {
        string source = "using System; using CoreXml.Serialization; using CoreXml.Serialization.Metadata; public class Model {} [XmlSerializable(typeof(Model))] public partial class Context:XmlSerializerContext {} public static class Consumer {public static void Run(){var a=Context.Default; Action<XmlTypeInfo> observer=_=>{}; var rejected=" + call + ";}}";
        var (output, run) = GenerateSources(source);
        Assert.Empty(run.Diagnostics); Assert.Null(Assert.Single(run.Results).Exception);
        Assert.Contains(output.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error && string.Equals(d.Id, error, StringComparison.Ordinal));
    }

    private const string ModifierConsumer = """
        #nullable enable
        using System;
        using System.IO;
        using System.Linq;
        using System.Text;
        using CoreXml;
        using CoreXml.Serialization.Metadata;
        public static class Consumer {
            private static int Calls;
            public static XmlTypeInfo Transform(XmlTypeInfo info) {
                Calls++;
                return new XmlTypeInfo(info.Type,"changed",info.CreateObject,info.Properties.Select(p =>
                    p.Name=="Value" ? new XmlPropertyInfo("code",p.PropertyType,p.Get,p.Set,XmlMemberKind.Attribute,"urn:code",p.IsRequired) : p),"urn:changed");
            }
            public static string Run() {
                var a=A.Default; var b=B.Default; var original=a.Entry;
                Func<XmlTypeInfo,XmlTypeInfo> modifier=Transform;
                var resolver=__CALL__;
                if(Calls!=0 || Model.Calls!=0) throw new Exception("eager user code");
                var info=resolver.GetTypeInfo(typeof(Model));
                if(info is null || info is XmlTypeInfo<Model> || info.RootName.Name!="changed" || Model.Calls!=0 || Calls!=1) throw new Exception("replacement");
                var options=new XmlSerializerOptions {TypeInfoResolver=resolver};
                var value=new Model {Value=7,Next=new Model{Value=8}};
                string xml=XmlSerializer.Serialize(value,options);
                if(System.Xml.Linq.XElement.Parse(xml).Name!=System.Xml.Linq.XName.Get("changed","urn:changed") || !xml.Contains("code=")) throw new Exception("wire");
                if(xml!=XmlSerializer.Serialize(value,typeof(Model),options)) throw new Exception("runtime route");
                byte[] bytes=XmlSerializer.SerializeToUtf8Bytes(value,options);
                if(!bytes.SequenceEqual(Encoding.UTF8.GetBytes(xml))) throw new Exception("encoding");
                using var output=new MemoryStream(); XmlSerializer.Serialize(output,value,options);
                if(!output.CanWrite || !bytes.SequenceEqual(output.ToArray())) throw new Exception("output");
                Check(XmlSerializer.Deserialize<Model>(xml,options));
                Check((Model?)XmlSerializer.Deserialize(xml,typeof(Model),options));
                using var input=new MemoryStream(bytes); Check(XmlSerializer.Deserialize<Model>(input,options));
                if(!input.CanRead) throw new Exception("input");
                Check(XmlSerializer.Deserialize<Model>(new ReadOnlySpan<byte>(bytes),options));
                if(Calls!=2 || !options.IsReadOnly || !object.ReferenceEquals(original,a.Entry) || !object.ReferenceEquals(original,a.GetTypeInfo(typeof(Model))) || object.ReferenceEquals(original,b.Entry) || !object.ReferenceEquals(a,a.Options.TypeInfoResolver) || object.ReferenceEquals(options,a.Options)) throw new Exception("ownership/cache");
                if(resolver.GetTypeInfo(typeof(Missing))!=null) throw new Exception("missing");
                try {XmlSerializer.Serialize(new Missing(),options); throw new Exception("reflection fallback");} catch(NotSupportedException){}
                if(System.Xml.Linq.XElement.Parse(XmlSerializer.Serialize(value,a)).Name.LocalName!="wire") throw new Exception("original mutation");
                return "ok";
            }
            private static void Check(Model? value) {if(value is null || value.Value!=7 || value.Next is not {Value:8,Next:null}) throw new Exception("roundtrip");}
        }
        """;

    private static void AssertModeErrors(GeneratorDriverRunResult run, int count)
    {
        Assert.Null(Assert.Single(run.Results).Exception); Assert.Equal(count, run.Diagnostics.Length);
        Assert.All(run.Diagnostics, d => {
            Assert.Equal("CXMLG004", d.Id); Assert.Equal(DiagnosticSeverity.Error, d.Severity); Assert.True(d.Location.IsInSource);
            Assert.Equal("CoreXml", d.Descriptor.Category);
            var attribute = d.Location.SourceTree!.GetRoot().FindNode(d.Location.SourceSpan);
            Assert.IsType<Microsoft.CodeAnalysis.CSharp.Syntax.AttributeSyntax>(attribute);
            Assert.Contains("Xml", attribute.ToString());
        });
    }
    private static string ModeValue(string? mode) => mode is null ? "" : ",GenerationMode=(CoreXml.Serialization.XmlSourceGenerationMode)(" + mode + ")";
    private static string ModeRegistration(string? mode, bool declaration = true) => "[CoreXml.Serialization.XmlSerializable(typeof(Model),TypeInfoPropertyName=\"Entry\"" + ModeValue(mode) + ")] public partial class Context" + (declaration ? ":CoreXml.Serialization.XmlSerializerContext { public static int Calls; public Context(){Calls++;} }" : "{}");
    private static string ModeSettings(string? mode, string name = "Context") => (mode is null ? "" : "[CoreXml.Serialization.XmlSourceGenerationOptions(GenerationMode=(CoreXml.Serialization.XmlSourceGenerationMode)(" + mode + "))]") + " public partial class " + name + " {}";
    private const string ModeGood = "[CoreXml.Serialization.XmlSerializable(typeof(Model),TypeInfoPropertyName=\"Entry\")] public partial class Good:CoreXml.Serialization.XmlSerializerContext {}";
    private const string ModeModels = """
        #nullable enable
        using System.Collections.Generic;
        using CoreXml.Serialization;
        [XmlRoot("wire",Namespace="urn:wire")] public class Model {
            public static int Calls; public Model(){System.Threading.Interlocked.Increment(ref Calls);}
            [XmlElement("n")] public int Value {get;set;}
            public Leaf? First {get;set;} public List<Leaf> Items {get;set;} = new(); public Model? Next {get;set;}
        }
        public class Leaf {public int Value{get;set;} public Leaf? Next{get;set;}}
        public class Missing {}
        """;
    private const string ModeConsumer = """
        #nullable enable
        using System;
        using System.IO;
        using CoreXml;
        using CoreXml.Serialization;
        public sealed class Offset : XmlConverter<int> {
            public override int Read(CoreXmlReader r,XmlSerializerOptions o)=>r.ReadElementContentAsInt()-100;
            public override void Write(CoreXmlWriter w,int v,XmlSerializerOptions o)=>w.WriteValue(v+100);
        }
        public static class Consumer {
            public static string Run() {
                if(Context.Calls!=0 || Model.Calls!=0) throw new Exception("eager user code");
                var a=Context.Default; var info=a.Entry;
                if(Context.Calls!=1 || Model.Calls!=0 || !object.ReferenceEquals(info,a.GetTypeInfo(typeof(Model))) || a.GetTypeInfo(typeof(Leaf))==null) throw new Exception("metadata");
                var zero=new Context(); var empty=new Context((XmlSerializerOptions?)null);
                if(Context.Calls!=2 || !object.ReferenceEquals(zero.Entry,info) || !object.ReferenceEquals(empty.Entry,info)) throw new Exception("constructors");
                if(a.Options.MaxDepth!=64 || a.Options.MaxCharactersInDocument!=16*1024*1024 || a.Options.MaxCharactersFromEntities!=1024*1024 || a.Options.AllowDtd || a.Options.WriteIndented || a.Options.IgnoreNullValues || !a.Options.IsReadOnly) throw new Exception("default runtime settings");
                var options=new XmlSerializerOptions {IgnoreNullValues=true,WriteIndented=true,MaxDepth=20}; options.Converters.Add(new Offset());
                var custom=new Context(options);
                if(!object.ReferenceEquals(custom.Options,options) || !object.ReferenceEquals(options.TypeInfoResolver,custom) || !options.IsReadOnly || !object.ReferenceEquals(custom.Entry,info)) throw new Exception("provided options");
                var leaf=new Leaf {Value=8,Next=new Leaf{Value=9}};
                var value=new Model {Value=7,First=leaf,Items=new(){leaf},Next=new Model{Value=10}};
                foreach(XmlSerializerContext context in new XmlSerializerContext[]{a,zero,empty,custom}) {
                    string xml=XmlSerializer.Serialize(value,context);
                    if(System.Xml.Linq.XDocument.Parse(xml).Root!.Name!=System.Xml.Linq.XName.Get("wire","urn:wire")) throw new Exception("wire name");
                    Check(XmlSerializer.Deserialize<Model>(xml,context));
                    Check((Model?)XmlSerializer.Deserialize(XmlSerializer.Serialize(value,typeof(Model),context),typeof(Model),context));
                    Check(XmlSerializer.Deserialize<Model>(new ReadOnlySpan<byte>(XmlSerializer.SerializeToUtf8Bytes(value,context)),context));
                    using var stream=new MemoryStream(); XmlSerializer.Serialize(stream,value,context); stream.Position=0;
                    Check(XmlSerializer.Deserialize<Model>(stream,context)); if(!stream.CanRead) throw new Exception("ownership");
                }
                if(!XmlSerializer.Serialize(value,custom).Contains(">107<")) throw new Exception("converter");
                if(a.GetTypeInfo(typeof(Missing))!=null) throw new Exception("missing metadata");
                try {XmlSerializer.Serialize(new Missing(),a);throw new Exception("reflection fallback");}catch(NotSupportedException){}
                try {using var reader=a.Options.CreateReader(new StringReader("<!DOCTYPE wire [<!ENTITY e 'bad'>]><wire/>"));while(reader.Read()){}throw new Exception("DTD default");}catch(CoreXml.XmlProcessingException){}
                System.Threading.Tasks.Parallel.For(0,16,_=>{Check(XmlSerializer.Deserialize<Model>(XmlSerializer.Serialize(value,a),a));});
                return "ok";
            }
            private static void Check(Model? value) {if(value is null || value.Value!=7 || value.First is null || value.First.Value!=8 || value.First.Next?.Value!=9 || value.Items.Count!=1 || value.Items[0].Value!=8 || value.Items[0].Next?.Value!=9 || value.Next?.Value!=10) throw new Exception("roundtrip");}
        }
        """;
}
