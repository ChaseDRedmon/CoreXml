using System.Collections.Concurrent;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Text.Xml.SourceGeneration;
using System.Xml;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Emit;
using Microsoft.CodeAnalysis.Text;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class ZeroPrefixInitGenerationTests
{
    private static readonly MetadataReference[] References = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Distinct()
        .Where(p => p != typeof(XmlSerializerContext).Assembly.Location).Select(p => MetadataReference.CreateFromFile(p))
        .Append(MetadataReference.CreateFromFile(typeof(XmlSerializerContext).Assembly.Location)).ToArray();
    private const string Globals = "global using System;global using System.Linq;global using System.Collections.Generic;global using System.Text.Xml;global using System.Text.Xml.Serialization;";
    private const string Healthy = "public class Good{public int Value{get;set;}}[XmlSerializable(typeof(Good))]public partial class Healthy:XmlSerializerContext{}";
    private static string Registration(string mode, string type = "Model") => "[XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode." + mode + ")][XmlSerializable(typeof(" + type + "))]public partial class C:XmlSerializerContext{}";
    private const string Model = """
        [XmlRoot("zero")]public sealed class Model:IXmlOnDeserializing,IXmlOnDeserialized{
            private bool alpha=true;private int zeta=99,ordinary=99,tail=99;private string? text="seed";
            public Model(){Trace.Add("ctor");}public Model(int unused)=>throw new Exception("unselected");
            [XmlIgnore]public List<string> Trace{get;}=new();
            [XmlElement("z",Namespace="urn:z"),XmlPropertyOrder(-20)]public int Zeta{get=>zeta;init{Trace.Add("Zeta");zeta=value;}}
            [XmlPropertyOrder(-10)]public bool Alpha{get=>alpha;init{Trace.Add("Alpha");alpha=value;}}
            [XmlElement("wire_event")]public string? @event{get=>text;init{Trace.Add("event");text=value;}}
            [XmlAttribute("ordinary")]public int Ordinary{get=>ordinary;set{Trace.Add("ordinary");ordinary=value;}}
            public int Tail{get=>tail;set{Trace.Add("tail");tail=value;}}
            public void OnDeserializing(){Trace.Add("before");ordinary=111;}public void OnDeserialized()=>Trace.Add("after");
        }
        """;

    [Fact]
    public void Source_and_flat_PE_zero_init_roots_execute_in_Default_and_Metadata_modes()
    {
        // The model and consumer images (including portable PDBs) are closed on disk before use.
        string modelImage = Emit(Input([Model]));
        foreach (bool imported in new[] { false, true }) foreach (string mode in new[] { "Default", "Metadata" })
        {
            var refs = imported ? References.Append(MetadataReference.CreateFromFile(modelImage)) : References;
            var (output, run) = Generate(Input(imported ? [Registration(mode)] : [Model, Registration(mode)], refs));
            Assert.Empty(run.Diagnostics); Bindings(output, run); string image = Emit(output);
            var load = new AssemblyLoadContext("zero-init-" + Guid.NewGuid(), true);
            try
            {
                var component = imported ? Load(load, modelImage) : null; var assembly = Load(load, image); component ??= assembly;
                Type model = component.GetType("Model", true)!;
                var options = new XmlSerializerOptions { RespectRequiredConstructorParameters = true };
                var context = (XmlSerializerContext)Activator.CreateInstance(assembly.GetType("C", true)!, [options])!;
                var info = context.GetTypeInfo(model)!; ZeroPrefixInitTests.Metadata(info);
                object read = S.Deserialize(ZeroPrefixInitTests.Wire, model, context)!; // read FIRST, not a roundtrip oracle
                Assert.Equal(4, model.GetProperty("Zeta")!.GetValue(read)); Assert.Equal("A&B", model.GetProperty("event")!.GetValue(read));
                Assert.Equal(2, model.GetProperty("Ordinary")!.GetValue(read)); Assert.Equal(3, model.GetProperty("Tail")!.GetValue(read));
                Assert.Equal(new[] { "ctor", "Alpha", "Zeta", "event", "before", "ordinary", "tail", "after" }, (IEnumerable<string>)model.GetProperty("Trace")!.GetValue(read)!);
                object absent = S.Deserialize("<zero/>", model, context)!;
                Assert.Equal(false, model.GetProperty("Alpha")!.GetValue(absent)); Assert.Equal(0, model.GetProperty("Zeta")!.GetValue(absent));
                Assert.Null(model.GetProperty("event")!.GetValue(absent)); Assert.Equal(111, model.GetProperty("Ordinary")!.GetValue(absent));
                Assert.Equal(new[] { "ctor", "Alpha", "Zeta", "event", "before", "after" }, (IEnumerable<string>)model.GetProperty("Trace")!.GetValue(absent)!);
                Assert.Equal(4, model.GetProperty("Zeta")!.GetValue(S.Deserialize(ZeroPrefixInitTests.Wire, options, info)));
                var creators = assembly.GetTypes().SelectMany(t => t.GetMethods(BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    .Where(m => Edges(m).Any(e => e.Op == OpCodes.Newobj && e.Target.DeclaringType == model)).ToArray();
                var creator = Assert.Single(creators); var edges = Edges(creator).ToArray();
                var ctor = Assert.Single(edges, e => e.Op == OpCodes.Newobj && e.Target.DeclaringType == model);
                Assert.Empty(Assert.IsAssignableFrom<ConstructorInfo>(ctor.Target).GetParameters());
                foreach (string name in new[] { "Alpha", "Zeta", "event" }) Assert.Single(edges, e => e.Target == model.GetProperty(name)!.SetMethod);
                Assert.DoesNotContain(edges, e => e.Target == model.GetProperty("Ordinary")!.SetMethod || e.Target == model.GetProperty("Tail")!.SetMethod);
            }
            finally { load.Unload(); }
        }
        // The exact retired implicit-public-init input is still positively compiled, emitted and read.
        const string implicitModel = "public class Model{public int Value{get;init;}}";
        string implicitImage = Emit(Input([implicitModel]));
        foreach (bool imported in new[] { false, true }) foreach (string mode in new[] { "Default", "Metadata" })
        {
            var (simple, result) = Generate(Input(imported ? [Registration(mode)] : [implicitModel, Registration(mode)],
                imported ? References.Append(MetadataReference.CreateFromFile(implicitImage)) : References));
            Assert.Empty(result.Diagnostics); ExecuteScalar(simple, 1, "<Model><Value>6</Value></Model>", "Value", 6, imported ? implicitImage : null);
        }
    }

    [Fact]
    public void Unsupported_zero_init_shapes_keep_healthy_siblings_and_legacy_boundaries()
    {
        string[] bodies = [
            "public class Model{public int Value{get;private init;}}",
            "public class Model{public int Value{get;init;}public int Extra{get;}}",
            "public class Model{public int Value{get;init;}public int Extra{get;private set;}}",
            "public class Model{public int Value{get;init;}public List<int> Extra{get;set;}=new();}",
            "public class B{}public class Model:B{public int Value{get;init;}}",
            "public class Model<T>{public int Value{get;init;}}",
            "public class Outer{public class Model{public int Value{get;init;}}}",
            "internal class Model{public int Value{get;init;}}",
            "public abstract class Model{public int Value{get;init;}}",
            "public struct Model{public int Value{get;init;}}",
            "public class Model{[XmlConstructor]public Model(){}public int Value{get;init;}}",
            "public class Model{public Model(){}[XmlConstructor]private Model(int value){}public int Value{get;init;}}",
            "public class Model{public required int Value{get;init;}}",
            "public class Model{[System.Diagnostics.CodeAnalysis.SetsRequiredMembers]public Model(){}public required int Value{get;init;}}",
            "public class Model{[System.Diagnostics.CodeAnalysis.SetsRequiredMembers]public Model(){}public required int Field;public int Value{get;init;}}",
            "public class Model{private int field;public ref int Extra=>ref this.field;public int Value{get;init;}}",
            "public class Child{public int Value{get;init;}}public class Model{public Child? Child{get;set;}}",
            "public class Model{[XmlAttribute(\"xmlns\")]public int Value{get;init;}}",
            "public class Model{[XmlElement(\"a:b\")]public int Value{get;init;}}",
            "public class Model{[XmlIgnore(Condition=XmlIgnoreCondition.WhenReading)]public int Value{get;init;}}",
            "public class Model{public int Alpha{get;init;}[XmlIgnore(Condition=XmlIgnoreCondition.WhenReading)]public int Zeta{get;init;}}"
        ];
        foreach (string body in bodies)
        {
            string root = body.Contains("Model<T>", StringComparison.Ordinal) ? "Model<int>" : body.Contains("class Outer", StringComparison.Ordinal) ? "Outer.Model" : "Model";
            foreach (string mode in new[] { "Default", "Metadata" }) Reject(body, mode, root);
        }
        foreach (int count in new[] { 32, 33 })
        {
            string body = "public class Model{" + string.Concat(Enumerable.Range(0, count).Select(i => "public int P" + i + "{get;init;}=99;")) + "}";
            string modelPath = Emit(Input([body]));
            var runtime = new AssemblyLoadContext("zero-bound-" + Guid.NewGuid(), true);
            try
            {
                var type = Load(runtime, modelPath).GetType("Model", true)!;
                if (count == 33) Assert.Throws<NotSupportedException>(() => S.Deserialize("<Model/>", type));
                else Assert.Equal(0, type.GetProperty("P31")!.GetValue(S.Deserialize("<Model/>", type)));
            }
            finally { runtime.Unload(); }
            foreach (string mode in new[] { "Default", "Metadata" })
            {
                if (count == 33) { Reject(body, mode); continue; }
                var (output, run) = Generate(Input([body, Registration(mode)])); Assert.Empty(run.Diagnostics);
                ExecuteScalar(output, 32, "<Model><P31>6</P31></Model>", "P31", 6);
            }
        }
        var (legacy, legacyRun) = Generate(Input(["public class Model{public int Value{get;set;}=23;}", Registration("Default")]));
        Assert.Empty(legacyRun.Diagnostics); string text = Assert.Single(Assert.Single(legacyRun.Results).GeneratedSources).SourceText.ToString();
        Assert.Contains("static () => new global::Model()", text); Assert.DoesNotContain("static __args", text); Emit(legacy);
        var (marked, markedRun) = Generate(Input(["public class Model{public Model()=>throw new Exception();[XmlConstructor]public Model(int value=7){Value=value;}public int Value{get;init;}}", Registration("Metadata")]));
        Assert.Empty(markedRun.Diagnostics); ExecuteScalar(marked, 1, "<Model/>", "Value", 7);
    }

    [Fact]
    public void Selected_zero_constructor_and_initializer_bindings_are_genuine()
    {
        foreach (string mode in new[] { "Default", "Metadata" })
        {
            foreach (string body in new[] {
                "public class Model{[Obsolete(\"bad\",true)]public int Value{get;init;}}",
                "public class Model{public int Value{[Obsolete(\"bad\",true)]get;init;}}",
                "public class Model{public int Value{get;[Obsolete(\"bad\",true)]init;}}",
                "public class Model{[Obsolete(\"bad\",true)]public Model(){}public int Value{get;init;}}",
                "namespace System{public sealed class Guid{}}public class Model{public Guid Value{get;init;}=new();}",
                "namespace System{public delegate R Func<T,R>(T input);}public class Model{public int Value{get;init;}}"
            }) Reject(body, mode);
            var core = References.Single(r => r.Display == typeof(XmlSerializerContext).Assembly.Location);
            var alias = References.Where(r => r != core).Append(core.WithProperties(core.Properties.WithAliases(["xml"])));
            var (_, hidden) = Generate(Input(["extern alias xml;public class Model{public int Value{get;init;}}[xml::System.Text.Xml.Serialization.XmlSerializable(typeof(Model))]public partial class C:xml::System.Text.Xml.Serialization.XmlSerializerContext{}"], alias));
            Assert.NotEmpty(hidden.Diagnostics); Assert.All(hidden.Diagnostics, d => Assert.Equal("STXG002", d.Id)); Assert.Empty(Assert.Single(hidden.Results).GeneratedSources);
            // Genuine scalar via extern alias, but the globally spelled initializer cast would rebound.
            string bcl = typeof(Guid).Assembly.Location;
            var scalarRefs = References.Select(r => r.Display == bcl ? r.WithProperties(r.Properties.WithAliases(["global", "bcl"])) : r);
            var (_, rebound) = Generate(Input(["extern alias bcl;namespace System{public sealed class Guid{}}public class Model{public bcl::System.Guid Value{get;init;}}", Registration(mode), Healthy], scalarRefs));
            Assert.NotEmpty(rebound.Diagnostics); Assert.All(rebound.Diagnostics, d => Assert.Equal("STXG002", d.Id)); Assert.Contains("partial class Healthy", Assert.Single(Assert.Single(rebound.Results).GeneratedSources).SourceText.ToString());
        }
    }

    [Fact]
    public void Generated_required_nullable_directional_and_supplied_option_contracts_agree()
    {
        foreach (XmlSerializerContext context in new XmlSerializerContext[] { new ZeroInitDefaultContext(), new ZeroInitMetadataContext() })
        {
            using var scope = new ZeroInitObservation();
            var info = context.GetTypeInfo(typeof(ZeroInitPacket))!; ZeroPrefixInitTests.Metadata(info);
            var legacyInfo = context.GetTypeInfo(typeof(ZeroInitLegacy))!;
            Assert.NotNull(legacyInfo.CreateObject); Assert.Null(legacyInfo.CreateObjectWithArgs);
            var legacy = S.Deserialize<ZeroInitLegacy>("<ZeroInitLegacy><Value>3</Value></ZeroInitLegacy>", context)!;
            Assert.Equal(3, legacy.Value); Assert.Equal(new[] { "ctor", "before", "set", "after" }, legacy.Trace);
            Assert.Equal(99, S.Deserialize<ZeroInitLegacy>("<ZeroInitLegacy/>", context)!.Value);
            DirectionalIgnoreTests.AssertReadRoutes<ZeroInitPacket>(ZeroPrefixInitTests.Wire, context.Options, info, context, ZeroPrefixInitTests.Packet);
            Assert.Throws<XmlException>(() => S.Deserialize<ZeroInitRequiredXml>("<ZeroInitRequiredXml/>", context));
            Assert.Equal(24, scope.Constructors); // only the 24 successful shared read routes activated Packet
            Assert.Null(S.Deserialize<ZeroInitRequiredXml>("<ZeroInitRequiredXml><Value xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></ZeroInitRequiredXml>", context)!.Value);
            var actual = new XmlSerializerOptions { RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true,
                WriteIndented = true, IndentCharacter = '\t', IndentSize = 2, NewLine = "\r\n" };
            var nn = context.GetTypeInfo(typeof(ZeroInitNonNullable))!;
            Assert.Null(((ZeroInitNonNullable)S.Deserialize("<ZeroInitNonNullable/>", actual, nn)!).Value);
            Assert.Throws<XmlException>(() => S.Deserialize("<ZeroInitNonNullable><Value xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></ZeroInitNonNullable>", actual, nn));
            Assert.Equal(0, ((InitOnlyZero)S.Deserialize("<InitOnlyZero/>", actual, context.GetTypeInfo(typeof(InitOnlyZero))!)!).Value);
            Assert.Equal(5, S.Deserialize<ZeroInitWriteIgnored>("<ZeroInitWriteIgnored><Value>5</Value></ZeroInitWriteIgnored>", context)!.Value);
            Assert.Equal("<ZeroInitWriteIgnored />", S.Serialize(new ZeroInitWriteIgnored { Value = 5 }, context));
            string xml = S.Serialize(new ZeroInitPacket(), actual, info); Assert.Contains("\r\n\t\t", xml);
            Assert.DoesNotContain("\r\n", S.Serialize(new ZeroInitPacket(), new XmlSerializerOptions(), info));
            Assert.Equal("", S.Deserialize<ZeroInitText>("<ZeroInitText/>", context)!.Value);
            Assert.Null(S.Deserialize<ZeroInitDefaults>("<ZeroInitDefaults/>", context)!.Bytes);
            var suppliedOptions = new XmlSerializerOptions { PropertyNameCaseInsensitive = true };
            suppliedOptions.Converters.Add(new Offset());
            XmlSerializerContext supplied = context is ZeroInitDefaultContext ? new ZeroInitDefaultContext(suppliedOptions) : new ZeroInitMetadataContext(suppliedOptions);
            Assert.Same(suppliedOptions, supplied.Options); Assert.False(supplied.Options.WriteIndented);
            Assert.Same(info, supplied.GetTypeInfo(typeof(ZeroInitPacket)));
            Assert.Equal(7, S.Deserialize<InitOnlyZero>("<InitOnlyZero><value>107</value></InitOnlyZero>", supplied)!.Value);
            Assert.Equal("<InitOnlyZero><Value>107</Value></InitOnlyZero>", S.Serialize(new InitOnlyZero { Value = 7 }, supplied));
        }
    }

    [Fact]
    public void Generated_faults_authority_and_operation_ownership_remain_terminal()
    {
        foreach (XmlSerializerContext context in new XmlSerializerContext[] { new ZeroInitDefaultContext(), new ZeroInitMetadataContext() })
        {
            foreach (string phase in new[] { "ctor", "Alpha", "Zeta", "event", "before", "ordinary", "tail", "after" })
            {
                using var scope = new ZeroInitObservation(phase);
                Assert.Same(scope.Failure, Assert.Throws<ApplicationException>(() => S.Deserialize<ZeroInitPacket>(ZeroPrefixInitTests.Wire, context)));
                Assert.Equal(1, scope.Constructors); var p = Assert.IsType<ZeroInitPacket>(scope.Last); Assert.False(p.Disposed);
                string[] order = ["ctor", "Alpha", "Zeta", "event", "before", "ordinary", "tail", "after"];
                Assert.Equal(order.Take(Array.IndexOf(order, phase) + 1), p.Trace);
                if (phase == "Zeta") { Assert.False(p.Alpha); Assert.Equal(99, p.Zeta); }
                if (phase == "after") { Assert.Equal(2, p.Ordinary); Assert.Equal(3, p.Tail); }
            }
            var source = context.GetTypeInfo(typeof(ZeroInitPacket))!; var arrays = new ConcurrentBag<object?[]>();
            var replacement = ZeroPrefixInitTests.Typed(source, a => { arrays.Add(a); return (ZeroInitPacket)source.CreateObjectWithArgs!(a); });
            var options = new XmlSerializerOptions(); options.MakeReadOnly();
            Parallel.For(0, 16, _ => ZeroPrefixInitTests.Packet(S.Deserialize(ZeroPrefixInitTests.Wire, options, replacement)!));
            Assert.Equal(16, arrays.Count); Assert.Equal(16, arrays.Distinct(ReferenceEqualityComparer.Instance).Count());
            Assert.All(arrays, a => Assert.Equal(new object?[] { false, 4, "A&B" }, a));
            using var failure = new ZeroInitObservation("event"); object?[]? escaped = null;
            var failing = ZeroPrefixInitTests.Typed(source, a => { escaped = a; return (ZeroInitPacket)source.CreateObjectWithArgs!(a); });
            Assert.Same(failure.Failure, Assert.Throws<ApplicationException>(() => S.Deserialize(ZeroPrefixInitTests.Wire, new XmlSerializerOptions(), failing)));
            Assert.Equal(new object?[] { false, 4, "A&B" }, escaped); Assert.All(arrays, a => Assert.NotSame(a, escaped));
            failure.Phase = null; ZeroPrefixInitTests.Packet(S.Deserialize(ZeroPrefixInitTests.Wire, new XmlSerializerOptions(), replacement)!);
            Assert.Equal(new object?[] { false, 4, "A&B" }, escaped);
            int before = failure.Constructors;
            Assert.Null(S.Deserialize<ZeroInitPacket>("<zero xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/>", context)); Assert.Equal(before, failure.Constructors);
            var manual = new XmlTypeInfo<ZeroInitPacket>("manual", () => new() { Zeta = 9 }, []);
            Assert.Equal(9, S.Deserialize("<manual/>", context.Options, manual)!.Zeta);
            Assert.Same(source, context.GetTypeInfo(typeof(ZeroInitPacket)));
            var opaque = new RootConverter(); var opaqueOptions = new XmlSerializerOptions { TypeInfoResolver = context };
            opaqueOptions.Converters.Add(opaque);
            Assert.Same(opaque.Value, S.Deserialize<ZeroInitPacket>("<ZeroInitPacket><opaque/></ZeroInitPacket>", opaqueOptions)); Assert.Equal(1, opaque.Reads);
        }
    }

    private sealed class Offset : XmlConverter<int>
    {
        public override int Read(XmlReader reader, XmlSerializerOptions options) => reader.ReadElementContentAsInt() - 100;
        public override void Write(XmlWriter writer, int value, XmlSerializerOptions options) => writer.WriteValue(value + 100);
    }
    private sealed class RootConverter : XmlConverter<ZeroInitPacket>
    {
        internal readonly ZeroInitPacket Value = new(); internal int Reads;
        public override ZeroInitPacket Read(XmlReader reader, XmlSerializerOptions options) { Reads++; reader.Skip(); return Value; }
        public override void Write(XmlWriter writer, ZeroInitPacket value, XmlSerializerOptions options) => throw new NotSupportedException();
    }

    private static void ExecuteScalar(Compilation output, int slots, string xml, string property, int expected, string? modelPath = null)
    {
        string path = Emit(output); var load = new AssemblyLoadContext("zero-scalar-" + Guid.NewGuid(), true);
        try
        {
            var component = modelPath is null ? null : Load(load, modelPath);
            var a = Load(load, path); var model = (component ?? a).GetType("Model", true)!;
            var context = (XmlSerializerContext)Activator.CreateInstance(a.GetType("C", true)!)!;
            Assert.Equal(slots, context.GetTypeInfo(model)!.ConstructorParameters.Count);
            var value = S.Deserialize(xml, model, context)!;
            Assert.Equal(expected, model.GetProperty(property)!.GetValue(value));
            if (slots == 32) Assert.Equal(0, model.GetProperty("P0")!.GetValue(value));
        }
        finally { load.Unload(); }
    }

    private static void Reject(string body, string mode, string type = "Model")
    {
        var (output, run) = Generate(Input([body, Registration(mode, type), Healthy]));
        Assert.NotEmpty(run.Diagnostics); Assert.All(run.Diagnostics, d => Assert.Equal("STXG002", d.Id));
        var source = Assert.Single(Assert.Single(run.Results).GeneratedSources).SourceText.ToString();
        Assert.Contains("partial class Healthy", source); Assert.DoesNotContain("partial class C :", source);
        // Retain the failed whole project and partial bytes, rather than claiming it emitted.
        Emit(output, success: false);
        var sibling = output.RemoveSyntaxTrees(output.SyntaxTrees.Single(t => t.ToString() == Registration(mode, type)));
        Emit(sibling, expectedWarning: "CS0436"); // genuine source-name shadow controls may warn
    }

    private static void Bindings(Compilation output, GeneratorDriverRunResult run)
    {
        var root = output.GetTypeByMetadataName("Model")!;
        var core = Assert.IsAssignableFrom<IAssemblySymbol>(output.GetAssemblyOrModuleSymbol(References.Single(r => r.Display == typeof(XmlSerializerContext).Assembly.Location)));
        foreach (var generated in Assert.Single(run.Results).GeneratedSources)
        {
            var semantic = output.GetSemanticModel(generated.SyntaxTree); var syntax = generated.SyntaxTree.GetRoot();
            var creation = Assert.Single(syntax.DescendantNodes().OfType<ObjectCreationExpressionSyntax>(), n => n.Type.ToString() == "global::Model");
            var ctor = Assert.IsAssignableFrom<IMethodSymbol>(semantic.GetSymbolInfo(creation).Symbol);
            Assert.True(SymbolEqualityComparer.Default.Equals(root, ctor.ContainingType)); Assert.Empty(ctor.Parameters); Assert.Equal(Accessibility.Public, ctor.DeclaredAccessibility);
            Assert.Equal(new[] { "Alpha", "Zeta", "event" }, creation.Initializer!.Expressions.Cast<AssignmentExpressionSyntax>().Select(a => ((IdentifierNameSyntax)a.Left).Identifier.ValueText));
            foreach (var assignment in creation.Initializer.Expressions.Cast<AssignmentExpressionSyntax>())
            {
                var member = Assert.IsAssignableFrom<IPropertySymbol>(semantic.GetSymbolInfo(assignment.Left).Symbol);
                Assert.True(SymbolEqualityComparer.Default.Equals(root, member.ContainingType)); Assert.True(member.SetMethod!.IsInitOnly);
                Assert.Equal(Accessibility.Public, member.GetMethod!.DeclaredAccessibility); Assert.Equal(Accessibility.Public, member.SetMethod.DeclaredAccessibility);
                var cast = Assert.IsType<CastExpressionSyntax>(assignment.Right);
                Assert.True(SymbolEqualityComparer.Default.Equals(member.Type, semantic.GetTypeInfo(cast.Type).Type));
            }
            var metadata = Assert.Single(syntax.DescendantNodes().OfType<ObjectCreationExpressionSyntax>(), n => n.Type.ToString().StartsWith("global::System.Text.Xml.Serialization.Metadata.XmlTypeInfo<", StringComparison.Ordinal));
            var factory = Assert.IsAssignableFrom<IMethodSymbol>(semantic.GetSymbolInfo(metadata).Symbol);
            Assert.True(SymbolEqualityComparer.Default.Equals(core, factory.ContainingAssembly)); Assert.True(SymbolEqualityComparer.Default.Equals(root, Assert.Single(factory.ContainingType.TypeArguments)));
            Assert.Equal("createObjectWithArgs", factory.Parameters[9].Name);
            Assert.Contains("@event = (string?)__args[2]!", generated.SourceText.ToString());
            Assert.DoesNotContain("ReflectionXmlTypeInfoResolver", generated.SourceText.ToString());
        }
    }

    private static CSharpCompilation Input(IEnumerable<string> sources, IEnumerable<MetadataReference>? references = null) => CSharpCompilation.Create(
        "ZeroInit_" + Guid.NewGuid().ToString("N"), sources.Prepend(Globals).Select((s, i) => CSharpSyntaxTree.ParseText(SourceText.From(s, Encoding.UTF8), path: "input-" + i + ".cs")),
        references ?? References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release, nullableContextOptions: NullableContextOptions.Enable));

    private static string DirectoryFor(string name)
    {
        string root = Environment.GetEnvironmentVariable("STX_XML_TEST_IMAGE_ROOT") ?? throw new InvalidOperationException("Set STX_XML_TEST_IMAGE_ROOT to a fresh exclusive artifact root.");
        string path = Path.Combine(root, name + "-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(path); return path;
    }
    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
    private static void Sources(Compilation input, string dir)
    {
        foreach (var (tree, index) in input.SyntaxTrees.Select((tree, index) => (tree, index))) File.WriteAllText(Path.Combine(dir, "source-" + index + ".cs"), tree.ToString(), new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(dir, "inputs.json"), JsonSerializer.Serialize(new {
            input.AssemblyName, Language = "CSharp", Pdb = "PortablePdb",
            Options = new { input.Options.OutputKind, input.Options.ModuleName, input.Options.MainTypeName,
                input.Options.OptimizationLevel, input.Options.CheckOverflow, input.Options.Platform, input.Options.GeneralDiagnosticOption,
                input.Options.WarningLevel, input.Options.ConcurrentBuild, input.Options.Deterministic, input.Options.ReportSuppressedDiagnostics,
                input.Options.MetadataImportOptions, SpecificDiagnosticOptions = input.Options.SpecificDiagnosticOptions.ToDictionary(p => p.Key, p => p.Value),
                ((CSharpCompilationOptions)input.Options).AllowUnsafe, ((CSharpCompilationOptions)input.Options).NullableContextOptions,
                Usings = ((CSharpCompilationOptions)input.Options).Usings.ToArray(),
                input.Options.CryptoKeyContainer, input.Options.CryptoKeyFile, input.Options.DelaySign, input.Options.PublicSign,
                AssemblyIdentityComparer = input.Options.AssemblyIdentityComparer.GetType().AssemblyQualifiedName,
                MetadataReferenceResolver = input.Options.MetadataReferenceResolver?.GetType().AssemblyQualifiedName,
                SourceReferenceResolver = input.Options.SourceReferenceResolver?.GetType().AssemblyQualifiedName,
                XmlReferenceResolver = input.Options.XmlReferenceResolver?.GetType().AssemblyQualifiedName,
                StrongNameProvider = input.Options.StrongNameProvider?.GetType().AssemblyQualifiedName },
            XmlInputs = new[] { ZeroPrefixInitTests.Wire, "<zero/>", "<Model/>", "<Model><Value>6</Value></Model>", "<Model><P31>6</P31></Model>" },
            References = input.References.Select(r => new { r.Display, Aliases = r.Properties.Aliases.ToArray(), r.Properties.EmbedInteropTypes,
                Sha256 = r.Display is { } p && File.Exists(p) ? Hash(p) : throw new InvalidOperationException("References must have retained whole file inputs.") }),
            Trees = input.SyntaxTrees.Select(t => new { t.FilePath, Encoding = t.Encoding?.WebName, Language = ((CSharpParseOptions)t.Options).LanguageVersion.ToString() }),
            Producers = new[] { typeof(XmlSerializerGenerator).Assembly.Location, typeof(XmlSerializerContext).Assembly.Location, typeof(CSharpCompilation).Assembly.Location, typeof(Compilation).Assembly.Location, typeof(ZeroPrefixInitGenerationTests).Assembly.Location, typeof(object).Assembly.Location }.Select(p => new { Path = p, Sha256 = Hash(p) })
        }, new JsonSerializerOptions { WriteIndented = true }));
        File.WriteAllText(Path.Combine(dir, "input-diagnostics.txt"), string.Join("\n", input.GetDiagnostics()));
    }
    private static (Compilation Output, GeneratorDriverRunResult Run) Generate(Compilation input)
    {
        string dir = DirectoryFor(input.AssemblyName! + "-generator"); Sources(input, dir);
        File.WriteAllText(Path.Combine(dir, "emit-state.txt"), "Emit not reached by this generator attempt.");
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
        try
        {
            driver = driver.RunGeneratorsAndUpdateCompilation(input, out var output, out var diagnostics); var run = driver.GetRunResult();
            foreach (var source in run.Results.SelectMany(r => r.GeneratedSources)) File.WriteAllText(Path.Combine(dir, source.HintName), source.SourceText.ToString(), new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(dir, "generator-diagnostics.txt"), string.Join("\n", run.Diagnostics.Concat(diagnostics)));
            File.WriteAllText(Path.Combine(dir, "compiler-diagnostics.txt"), string.Join("\n", output.GetDiagnostics()));
            File.WriteAllText(Path.Combine(dir, "generator-exceptions.txt"), string.Join("\n", run.Results.Select(r => r.Exception?.ToString())));
            Assert.Null(Assert.Single(run.Results).Exception); return (output, run);
        }
        catch (Exception error) { File.WriteAllText(Path.Combine(dir, "failure.txt"), error.ToString()); throw; }
    }
    private static string Emit(Compilation input, bool success = true, string? expectedWarning = null)
    {
        string dir = DirectoryFor(input.AssemblyName! + "-emit"); Sources(input, dir);
        string path = Path.Combine(dir, input.AssemblyName + ".dll");
        File.WriteAllText(Path.Combine(dir, "emit-started.txt"), "Emit about to be called; result not yet known.");
        try
        {
            EmitResult result;
            using (var pe = new FileStream(path, FileMode.CreateNew))
            using (var pdb = new FileStream(Path.ChangeExtension(path, ".pdb"), FileMode.CreateNew))
                result = input.Emit(pe, pdb, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb));
            File.WriteAllText(Path.Combine(dir, "diagnostics.txt"), string.Join("\n", result.Diagnostics));
            File.WriteAllText(Path.Combine(dir, "emit-result.txt"), "Success=" + result.Success);
            Assert.Equal(success, result.Success);
            if (success) Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error || d.Severity == DiagnosticSeverity.Warning && d.Id != expectedWarning);
            return path;
        }
        catch (Exception error) { File.WriteAllText(Path.Combine(dir, "failure.txt"), error.ToString()); throw; }
    }
    private static Assembly Load(AssemblyLoadContext load, string path)
    { using var pe = File.OpenRead(path); using var pdb = File.OpenRead(Path.ChangeExtension(path, ".pdb")); return load.LoadFromStream(pe, pdb); }
    private static IEnumerable<(OpCode Op, MethodBase Target)> Edges(MethodInfo method)
    {
        var bytes = method.GetMethodBody()?.GetILAsByteArray(); if (bytes is null) yield break;
        var codes = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.FieldType == typeof(OpCode)).Select(f => (OpCode)f.GetValue(null)!).ToDictionary(o => o.Value);
        for (int i = 0; i < bytes.Length;)
        {
            short value = bytes[i++] == 0xfe ? unchecked((short)(0xfe00 | bytes[i++])) : bytes[i - 1]; var op = codes[value];
            if (op.OperandType == OperandType.InlineMethod) yield return (op, method.Module.ResolveMethod(BitConverter.ToInt32(bytes, i), method.DeclaringType?.GetGenericArguments(), method.GetGenericArguments())!);
            i += op.OperandType switch { OperandType.InlineNone => 0, OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1, OperandType.InlineVar => 2, OperandType.InlineI8 or OperandType.InlineR => 8, OperandType.InlineSwitch => 4 + 4 * BitConverter.ToInt32(bytes, i), _ => 4 };
        }
    }
}

[XmlSourceGenerationOptions(WriteIndented = true, IndentCharacter = '\t', IndentSize = 1, NewLine = "\r\n", RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true)]
[XmlSerializable(typeof(ZeroInitPacket)), XmlSerializable(typeof(InitOnlyZero)), XmlSerializable(typeof(ZeroInitRequiredXml)), XmlSerializable(typeof(ZeroInitNonNullable)), XmlSerializable(typeof(ZeroInitWriteIgnored)), XmlSerializable(typeof(ZeroInitText)), XmlSerializable(typeof(ZeroInitDefaults)), XmlSerializable(typeof(ZeroInitLegacy))]
public partial class ZeroInitDefaultContext : XmlSerializerContext;
[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(ZeroInitPacket)), XmlSerializable(typeof(InitOnlyZero)), XmlSerializable(typeof(ZeroInitRequiredXml)), XmlSerializable(typeof(ZeroInitNonNullable)), XmlSerializable(typeof(ZeroInitWriteIgnored)), XmlSerializable(typeof(ZeroInitText)), XmlSerializable(typeof(ZeroInitDefaults)), XmlSerializable(typeof(ZeroInitLegacy))]
public partial class ZeroInitMetadataContext : XmlSerializerContext;
