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
    public void Nonenumerable_generic_interface_names_do_not_obstruct_ordinary_contracts()
    {
        // Inspect the genuine definitions from the actual referenced BCL assembly before the loop.
        var baseline = CSharpCompilation.Create("BclInterfaceInheritance", references: References);
        var genericEnumerable = baseline.GetSpecialType(SpecialType.System_Collections_Generic_IEnumerable_T);
        var coreEnumerable = genericEnumerable.ContainingAssembly;
        var contracts = new[] {
            ("ICollection`1", "System.Collections.Generic.ICollection<T>"),
            ("IList`1", "System.Collections.Generic.IList<T>"),
            ("IReadOnlyList`1", "System.Collections.Generic.IReadOnlyList<T>"),
            ("IReadOnlyCollection`1", "System.Collections.Generic.IReadOnlyCollection<T>"),
            ("IReadOnlyDictionary`2", "System.Collections.Generic.IReadOnlyDictionary<TKey, TValue>"),
            ("IDictionary`2", "System.Collections.Generic.IDictionary<TKey, TValue>")
        };
        foreach (var (metadataName, displayName) in contracts)
        {
            var definition = coreEnumerable.GetTypeByMetadataName("System.Collections.Generic." + metadataName)!;
            Assert.Equal(displayName, definition.ToDisplayString());
            Assert.Contains(definition.AllInterfaces, i => SymbolEqualityComparer.Default.Equals(i.OriginalDefinition, genericEnumerable));
        }

        var cases = new[] {
            ("ICollection`1", "ICollection<int>"), ("IList`1", "IList<int>"),
            ("IReadOnlyList`1", "IReadOnlyList<int>"), ("IReadOnlyCollection`1", "IReadOnlyCollection<int>"),
            ("IReadOnlyDictionary`2", "IReadOnlyDictionary<string,int>"), ("IDictionary`2", "IDictionary<string,int>")
        };
        foreach (var (metadataName, fakeUse) in cases)
        {
            string fakeType = metadataName.EndsWith("`2", StringComparison.Ordinal) ? "<TKey,TValue>" : "<T>";
            string fakeDeclaration = "namespace System.Collections.Generic { public interface " + metadataName[..metadataName.IndexOf('`')] + fakeType + " {} }";
            string source = $$"""
                #nullable enable
                using System;
                using System.Collections.Generic;
                using System.Linq;
                using CoreXml;
                using CoreXml.Serialization;
                using CoreXml.Serialization.Metadata;
                using S = CoreXml.XmlSerializer;
                {{fakeDeclaration}}
                public class Leaf { public string Name {get;set;} = ""; }
                [global::CoreXml.Serialization.XmlUnmappedMemberHandling(global::CoreXml.XmlUnmappedMemberHandling.Disallow)]
                public class Ordinary : global::System.Collections.Generic.{{fakeUse}}, IXmlOnSerializing, IXmlOnSerialized, IXmlOnDeserializing, IXmlOnDeserialized {
                    public static int Created, Serializing, Serialized, Deserializing, Deserialized;
                    public Ordinary(){Created++;}
                    public int Value {get;set;}
                    public Leaf? Leaf {get;set;}
                    public void OnSerializing()=>Serializing++;
                    public void OnSerialized()=>Serialized++;
                    public void OnDeserializing()=>Deserializing++;
                    public void OnDeserialized()=>Deserialized++;
                }
                public class Plain : global::System.Collections.Generic.{{fakeUse}}, IXmlOnSerializing, IXmlOnSerialized, IXmlOnDeserializing, IXmlOnDeserialized {
                    public static int Calls;
                    public int Value {get;set;}
                    public void OnSerializing()=>Calls++;
                    public void OnSerialized()=>Calls++;
                    public void OnDeserializing()=>Calls++;
                    public void OnDeserialized()=>Calls++;
                }
                public class Model { public Ordinary? Item {get;set;} public Plain? Plain {get;set;} public Ordinary[]? Array {get;set;} public List<Ordinary>? List {get;set;} public Dictionary<string,Ordinary>? Map {get;set;} }
                [XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext {}
                public static class Consumer {
                    public static string Run(){
                        var realEnumerable=typeof(int[]).GetInterfaces().Single(t=>t.IsGenericType&&t.GetGenericTypeDefinition().FullName=="System.Collections.Generic.IEnumerable`1");
                        var symbol=Context.Default.GetTypeInfo(typeof(Ordinary));
                        if(symbol is null || Context.Default.GetTypeInfo(typeof(Leaf)) is null)throw new Exception("transitive discovery");
                        var ordinary=typeof(Ordinary);
                        if(realEnumerable.IsAssignableFrom(ordinary))throw new Exception("fake runtime interface");
                        if(Ordinary.Created+Ordinary.Serializing+Ordinary.Serialized+Ordinary.Deserializing+Ordinary.Deserialized!=0)throw new Exception("metadata invoked callbacks");
                        string xml="<Model><Item><Value>7</Value><Leaf><Name>x</Name></Leaf></Item><Plain><Value>4</Value></Plain><Array><Item><Value>8</Value></Item></Array><List><Item><Value>9</Value></Item></List><Map><Entry key=\"k\"><Value><Value>10</Value></Value></Entry></Map></Model>";
                        if(symbol.Type!=typeof(Ordinary)||symbol.Properties.Count!=2||symbol.CreateObject is null||symbol.OnSerializing is null||symbol.OnSerialized is null||symbol.OnDeserializing is null||symbol.OnDeserialized is null||symbol.UnmappedMemberHandling!=XmlUnmappedMemberHandling.Disallow)throw new Exception("metadata identity/slots");
                        var options=new XmlSerializerOptions{TypeInfoResolver=Context.Default,IgnoreNullValues=true};
                        var value=S.Deserialize<Model>(xml,options)!;
                        if(value.Item?.Value!=7||value.Item.Leaf?.Name!="x"||value.Array?[0].Value!=8||value.List?[0].Value!=9||value.Map?["k"].Value!=10||value.Plain?.Value!=4)throw new Exception("deserialize");
                        if(Ordinary.Deserializing!=4||Ordinary.Deserialized!=4||Plain.Calls!=2)throw new Exception("deserialize callbacks");
                        if(S.Serialize(value,options)!=xml||Ordinary.Serializing!=4||Ordinary.Serialized!=4||Plain.Calls!=4)throw new Exception("serialize callbacks/rewrite");
                        Ordinary.Serializing=Ordinary.Serialized=Ordinary.Deserializing=Ordinary.Deserialized=0; Plain.Calls=0;
                        var reflected=new XmlSerializerOptions{TypeInfoResolver=ReflectionXmlTypeInfoResolver.Instance,IgnoreNullValues=true};
                        if(S.Serialize(S.Deserialize<Model>(xml,reflected)!,reflected)!=xml||Plain.Calls!=4||Ordinary.Serializing!=4||Ordinary.Serialized!=4||Ordinary.Deserializing!=4||Ordinary.Deserialized!=4)throw new Exception("reflection sibling");
                        bool rejected=false;try{S.Deserialize<Model>("<Model><Item><Unknown /></Item></Model>",options);}catch(global::CoreXml.XmlProcessingException ex) when(ex.Message.Contains("Unmapped XML member",StringComparison.Ordinal)){rejected=true;}
                        if(!rejected)throw new Exception("unmapped disallow");
                        return "nonenumerable-interface-identity";
                    }
                }
                """;
            var (output, run) = GenerateSources(source);
            Assert.Empty(run.Diagnostics);
            var result = Assert.Single(run.Results); Assert.Null(result.Exception);
            string generated = Assert.Single(result.GeneratedSources).SourceText.ToString();
            var fake = output.GetTypeByMetadataName("System.Collections.Generic." + metadataName)!;
            Assert.Equal(SpecialType.None, fake.SpecialType);
            Assert.Equal("System.Collections.Generic." + metadataName[..metadataName.IndexOf('`')] + (string.Equals(fakeType, "<T>", StringComparison.Ordinal) ? "<T>" : "<TKey, TValue>"), fake.ToDisplayString());
            var ordinarySymbol = output.GetTypeByMetadataName("Ordinary")!;
            Assert.Contains(ordinarySymbol.AllInterfaces, i => SymbolEqualityComparer.Default.Equals(i.OriginalDefinition, fake));
            Assert.DoesNotContain(ordinarySymbol.AllInterfaces, i => SymbolEqualityComparer.Default.Equals(i.OriginalDefinition, output.GetSpecialType(SpecialType.System_Collections_Generic_IEnumerable_T)));
            Assert.DoesNotContain(ordinarySymbol.AllInterfaces, i => i.SpecialType == SpecialType.System_Collections_IEnumerable);
            Assert.Contains("global::Ordinary", generated); Assert.Contains("global::Leaf", generated);
            Assert.DoesNotContain("typeof(global::System.Collections.Generic." + fakeUse.Replace(",", ", ") + ")", generated);
            var warnings = output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning).ToArray();
            Assert.Equal(2, warnings.Length); Assert.All(warnings, d => Assert.Equal("CS0436", d.Id));
            Assert.Equal("nonenumerable-interface-identity", EmitHintConsumer(output, "CS0436", expectedWarningCount: 2));

            string unique = metadataName.Replace('`', '_');
            string metadataModel = "using System.Collections.Generic; using CoreXml.Serialization; namespace System.Collections.Generic { public interface " + metadataName[..metadataName.IndexOf('`')] + fakeType + " {} } public class Leaf { public int Value {get;set;} } [CoreXml.Serialization.XmlUnmappedMemberHandling(global::CoreXml.XmlUnmappedMemberHandling.Disallow)] public class Ordinary : " + fakeUse + ", CoreXml.Serialization.IXmlOnSerialized { public Leaf? Child {get;set;} public void OnSerialized(){} } public class Parent { public Ordinary? Item {get;set;} }";
            var library = CSharpCompilation.Create("FakeInterfaceMetadata_" + unique, [CSharpSyntaxTree.ParseText(metadataModel)], References,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
            using var pe = new MemoryStream(); var emitted = library.Emit(pe);
            Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics)); Assert.NotEqual(0, pe.Length);
            Assert.Equal("CS0436", Assert.Single(emitted.Diagnostics, d => d.Severity == DiagnosticSeverity.Warning).Id);
            var reference = MetadataReference.CreateFromImage(pe.ToArray());
            string consumerSource = "using CoreXml.Serialization; [XmlSerializable(typeof(Parent))] public partial class ConsumerContext : XmlSerializerContext {}";
            var input = CSharpCompilation.Create("FakeInterfaceConsumer_" + unique, [CSharpSyntaxTree.ParseText(consumerSource)], References.Append(reference),
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
            var metadataAssembly = (IAssemblySymbol)input.GetAssemblyOrModuleSymbol(reference)!;
            var metadataFake = metadataAssembly.GetTypeByMetadataName("System.Collections.Generic." + metadataName)!;
            Assert.Equal(SpecialType.None, metadataFake.SpecialType);
            Assert.Equal(fake.ToDisplayString(), metadataFake.ToDisplayString());
            var metadataOrdinary = metadataAssembly.GetTypeByMetadataName("Ordinary")!;
            Assert.Contains(metadataOrdinary.AllInterfaces, i => SymbolEqualityComparer.Default.Equals(i.OriginalDefinition, metadataFake));
            Assert.DoesNotContain(metadataOrdinary.AllInterfaces, i => SymbolEqualityComparer.Default.Equals(i.OriginalDefinition, input.GetSpecialType(SpecialType.System_Collections_Generic_IEnumerable_T)));
            Assert.DoesNotContain(metadataOrdinary.AllInterfaces, i => i.SpecialType == SpecialType.System_Collections_IEnumerable);
            Assert.Equal("System.Collections.Generic." + metadataName[..metadataName.IndexOf('`')] + (string.Equals(fakeType, "<T>", StringComparison.Ordinal) ? "<T>" : "<TKey, TValue>"), metadataFake.ToDisplayString());
            GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
            driver = driver.RunGeneratorsAndUpdateCompilation(input, out var metadataOutput, out _);
            var metadataRun = driver.GetRunResult(); Assert.Empty(metadataRun.Diagnostics);
            Assert.Null(Assert.Single(metadataRun.Results).Exception);
            string metadataGenerated = Assert.Single(Assert.Single(metadataRun.Results).GeneratedSources).SourceText.ToString();
            Assert.Contains("global::Parent", metadataGenerated); Assert.Contains("global::Ordinary", metadataGenerated); Assert.Contains("global::Leaf", metadataGenerated);
            Assert.DoesNotContain("typeof(global::System.Collections.Generic." + fakeUse.Replace(",", ", ") + ")", metadataGenerated);
            Assert.Empty(metadataOutput.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning));
            using var metadataConsumerPe = new MemoryStream(); Assert.True(metadataOutput.Emit(metadataConsumerPe).Success);
            Assert.NotEqual(0, metadataConsumerPe.Length);
        }

        const string fakeDictionary = "namespace System.Collections.Generic { public interface IDictionary<TKey,TValue> {} } public class Real : IDictionary<string,int>, global::System.Collections.Generic.IEnumerable<int> { global::System.Collections.Generic.IEnumerator<int> global::System.Collections.Generic.IEnumerable<int>.GetEnumerator() => throw new global::System.NotSupportedException(); global::System.Collections.IEnumerator global::System.Collections.IEnumerable.GetEnumerator() => throw new global::System.NotSupportedException(); } public class Model { public Real? Item {get;set;} }";
        var (dictionaryOutput, dictionaryRun) = Generate(fakeDictionary);
        var dictionaryDiagnostic = Assert.Single(dictionaryRun.Diagnostics);
        Assert.Equal("CXMLG002", dictionaryDiagnostic.Id); Assert.Equal(DiagnosticSeverity.Error, dictionaryDiagnostic.Severity);
        Assert.Equal("CoreXml", dictionaryDiagnostic.Descriptor.Category);
        Assert.Equal(dictionaryOutput.GetTypeByMetadataName("Model")!.Locations.Single(), dictionaryDiagnostic.Location);
        Assert.Null(Assert.Single(dictionaryRun.Results).Exception);
        Assert.Equal("Type 'Model' is unsupported: property 'Item': unsupported collection type 'Real?'", dictionaryDiagnostic.GetMessage(CultureInfo.InvariantCulture));
        Assert.Equal("CS0436", Assert.Single(dictionaryOutput.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Warning).Id);
        Assert.Equal("CS0534", Assert.Single(dictionaryOutput.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error).Id);
        Assert.Empty(Assert.Single(dictionaryRun.Results).GeneratedSources);
        using var dictionaryPe = new MemoryStream(); Assert.False(dictionaryOutput.Emit(dictionaryPe).Success); Assert.Equal(0, dictionaryPe.Length);

    }

    [Fact]
    public void Generic_enumerable_obstruction_requires_runtime_interface_identity()
    {
        const string source = """
            #nullable enable
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using CoreXml;
            using CoreXml.Serialization;
            using CoreXml.Serialization.Metadata;
            using S = CoreXml.XmlSerializer;
            namespace System.Collections.Generic { public interface IEnumerable<T> {} }
            public class Leaf { public string Name {get;set;} = ""; }
            [global::CoreXml.Serialization.XmlUnmappedMemberHandling(global::CoreXml.XmlUnmappedMemberHandling.Disallow)]
            public class Ordinary : global::System.Collections.Generic.IEnumerable<int>, IXmlOnSerializing, IXmlOnSerialized, IXmlOnDeserializing, IXmlOnDeserialized {
                public static int Created, Serializing, Serialized, Deserializing, Deserialized;
                public Ordinary(){Created++;}
                public int Value {get;set;}
                public Leaf? Leaf {get;set;}
                public void OnSerializing()=>Serializing++;
                public void OnSerialized()=>Serialized++;
                public void OnDeserializing()=>Deserializing++;
                public void OnDeserialized()=>Deserialized++;
            }
            public class Plain : global::System.Collections.Generic.IEnumerable<int>, IXmlOnSerializing, IXmlOnSerialized, IXmlOnDeserializing, IXmlOnDeserialized {
                public static int Calls;
                public int Value {get;set;}
                public void OnSerializing()=>Calls++;
                public void OnSerialized()=>Calls++;
                public void OnDeserializing()=>Calls++;
                public void OnDeserialized()=>Calls++;
            }
            public class Model { public Ordinary? Item {get;set;} public Plain? Plain {get;set;} public Ordinary[]? Array {get;set;} public List<Ordinary>? List {get;set;} public Dictionary<string,Ordinary>? Map {get;set;} }
            [XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext {}
            public static class Consumer {
                public static string Run(){
                    var realEnumerable=typeof(global::System.Collections.Generic.IList<int>).GetInterfaces().Single(t=>t.IsGenericType&&t.GetGenericTypeDefinition().FullName=="System.Collections.Generic.IEnumerable`1");
                    var symbol=Context.Default.GetTypeInfo(typeof(Ordinary));
                    if(symbol is null || Context.Default.GetTypeInfo(typeof(Leaf)) is null)throw new Exception("transitive discovery");
                    var ordinary=typeof(Ordinary);
                    if(realEnumerable.IsAssignableFrom(ordinary))throw new Exception("fake runtime interface");
                    if(Ordinary.Created+Ordinary.Serializing+Ordinary.Serialized+Ordinary.Deserializing+Ordinary.Deserialized!=0)throw new Exception("metadata invoked callbacks");
                    string xml="<Model><Item><Value>7</Value><Leaf><Name>x</Name></Leaf></Item><Plain><Value>4</Value></Plain><Array><Item><Value>8</Value></Item></Array><List><Item><Value>9</Value></Item></List><Map><Entry key=\"k\"><Value><Value>10</Value></Value></Entry></Map></Model>";
                    if(symbol.Type!=typeof(Ordinary)||symbol.Properties.Count!=2||symbol.CreateObject is null||symbol.OnSerializing is null||symbol.OnSerialized is null||symbol.OnDeserializing is null||symbol.OnDeserialized is null||symbol.UnmappedMemberHandling!=XmlUnmappedMemberHandling.Disallow)throw new Exception("metadata identity/slots");
                    var options=new XmlSerializerOptions{TypeInfoResolver=Context.Default,IgnoreNullValues=true};
                    var value=S.Deserialize<Model>(xml,options)!;
                    if(value.Item?.Value!=7||value.Item.Leaf?.Name!="x"||value.Array?[0].Value!=8||value.List?[0].Value!=9||value.Map?["k"].Value!=10||value.Plain?.Value!=4)throw new Exception("deserialize");
                    if(Ordinary.Deserializing!=4||Ordinary.Deserialized!=4||Plain.Calls!=2)throw new Exception("deserialize callbacks");
                    if(S.Serialize(value,options)!=xml||Ordinary.Serializing!=4||Ordinary.Serialized!=4||Plain.Calls!=4)throw new Exception("serialize callbacks/rewrite");
                    Ordinary.Serializing=Ordinary.Serialized=Ordinary.Deserializing=Ordinary.Deserialized=0; Plain.Calls=0;
                    var reflected=new XmlSerializerOptions{TypeInfoResolver=ReflectionXmlTypeInfoResolver.Instance,IgnoreNullValues=true};
                    if(S.Serialize(S.Deserialize<Model>(xml,reflected)!,reflected)!=xml||Plain.Calls!=4||Ordinary.Serializing!=4||Ordinary.Serialized!=4||Ordinary.Deserializing!=4||Ordinary.Deserialized!=4)throw new Exception("reflection sibling");
                    bool rejected=false;try{S.Deserialize<Model>("<Model><Item><Unknown /></Item></Model>",options);}catch(global::CoreXml.XmlProcessingException ex) when(ex.Message.Contains("Unmapped XML member",StringComparison.Ordinal)){rejected=true;}
                    if(!rejected)throw new Exception("unmapped disallow");
                    return "generic-enumerable-identity";
                }
            }
            """;
        var (output, run) = GenerateSources(source);
        Assert.Empty(run.Diagnostics);
        var result = Assert.Single(run.Results); Assert.Null(result.Exception);
        string generated = Assert.Single(result.GeneratedSources).SourceText.ToString();
        var fake = output.GetTypeByMetadataName("System.Collections.Generic.IEnumerable`1")!;
        Assert.Equal(SpecialType.None, fake.SpecialType);
        var coreEnumerable = output.GetSpecialType(SpecialType.System_Collections_Generic_IEnumerable_T);
        Assert.DoesNotContain(output.GetTypeByMetadataName("Ordinary")!.AllInterfaces, i => SymbolEqualityComparer.Default.Equals(i.OriginalDefinition, coreEnumerable));
        Assert.Contains("global::Ordinary", generated); Assert.Contains("global::Leaf", generated);
        Assert.DoesNotContain("typeof(global::System.Collections.Generic.IEnumerable<int>)", generated);
        var warnings = output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning).ToArray();
        Assert.Equal(2, warnings.Length); Assert.All(warnings, d => Assert.Equal("CS0436", d.Id));
        Assert.Equal("generic-enumerable-identity", EmitHintConsumer(output, "CS0436", expectedWarningCount: 2));

        const string metadataModel = "using System.Collections.Generic; using CoreXml.Serialization; namespace System.Collections.Generic { public interface IEnumerable<T> {} } public class Leaf { public int Value {get;set;} } [CoreXml.Serialization.XmlUnmappedMemberHandling(global::CoreXml.XmlUnmappedMemberHandling.Disallow)] public class Ordinary : IEnumerable<int>, CoreXml.Serialization.IXmlOnSerialized { public Leaf? Child {get;set;} public void OnSerialized(){} } public class Parent { public Ordinary? Item {get;set;} }";
        var library = CSharpCompilation.Create("FakeGenericEnumerableMetadata", [CSharpSyntaxTree.ParseText(metadataModel)], References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        using var pe = new MemoryStream(); var emitted = library.Emit(pe);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics));
        Assert.Equal("CS0436", Assert.Single(emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Warning)).Id);
        var reference = MetadataReference.CreateFromImage(pe.ToArray());
        var consumerSource = "using CoreXml.Serialization; [XmlSerializable(typeof(Parent))] public partial class ConsumerContext : XmlSerializerContext {}";
        var input = CSharpCompilation.Create("MetadataGenericEnumerableConsumer", [CSharpSyntaxTree.ParseText(consumerSource)], References.Append(reference),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var metadataAssembly = (IAssemblySymbol)input.GetAssemblyOrModuleSymbol(reference)!;
        var metadataFake = metadataAssembly.GetTypeByMetadataName("System.Collections.Generic.IEnumerable`1")!;
        Assert.Equal(SpecialType.None, metadataFake.SpecialType);
        Assert.Equal("System.Collections.Generic.IEnumerable<T>", metadataFake.ToDisplayString());
        Assert.DoesNotContain(metadataAssembly.GetTypeByMetadataName("Ordinary")!.AllInterfaces, i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T);
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
        driver = driver.RunGeneratorsAndUpdateCompilation(input, out var metadataOutput, out _);
        var metadataRun = driver.GetRunResult(); Assert.Empty(metadataRun.Diagnostics);
        Assert.Null(Assert.Single(metadataRun.Results).Exception);
        string metadataGenerated = Assert.Single(Assert.Single(metadataRun.Results).GeneratedSources).SourceText.ToString();
        Assert.Contains("global::Parent", metadataGenerated); Assert.Contains("global::Ordinary", metadataGenerated); Assert.Contains("global::Leaf", metadataGenerated);
        Assert.DoesNotContain("global::System.Collections.Generic.IEnumerable<int>", metadataGenerated);
        Assert.Empty(metadataOutput.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning));
        using var metadataConsumerPe = new MemoryStream(); Assert.True(metadataOutput.Emit(metadataConsumerPe).Success);
        Assert.NotEqual(0, metadataConsumerPe.Length);

        foreach (string body in new[] {
            "public class Real : System.Collections.Generic.IEnumerable<int> { public System.Collections.Generic.IEnumerator<int> GetEnumerator()=>throw new System.NotImplementedException(); System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator()=>GetEnumerator(); }",
            "public class Base : System.Collections.Generic.IEnumerable<int> { public System.Collections.Generic.IEnumerator<int> GetEnumerator()=>throw new System.NotImplementedException(); System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator()=>GetEnumerator(); } public class Real : Base {}"
        }) {
            var (rejected, rejectedRun) = Generate(body + " public class Model { public Real? Item {get;set;} }");
            var diagnostic = Assert.Single(rejectedRun.Diagnostics);
            Assert.Equal("CXMLG002", diagnostic.Id); Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
            Assert.Equal("CoreXml", diagnostic.Descriptor.Category);
            Assert.Equal("Type 'Model' is unsupported: property 'Item': unsupported collection type 'Real?'", diagnostic.GetMessage(CultureInfo.InvariantCulture));
            Assert.Equal(rejected.GetTypeByMetadataName("Model")!.Locations.Single(), diagnostic.Location);
            Assert.Null(Assert.Single(rejectedRun.Results).Exception); Assert.Empty(Assert.Single(rejectedRun.Results).GeneratedSources);
            Assert.Empty(rejected.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning));
            Assert.Equal("CS0534", Assert.Single(rejected.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).Id);
            using var rejectedPe = new MemoryStream(); Assert.False(rejected.Emit(rejectedPe).Success); Assert.Equal(0, rejectedPe.Length);
        }
        const string realCallback = "public class Real : System.Collections.Generic.IEnumerable<int>, IXmlOnSerialized { public System.Collections.Generic.IEnumerator<int> GetEnumerator()=>throw new System.NotImplementedException(); System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator()=>GetEnumerator(); public void OnSerialized(){} }";
        var (realOutput, realRun) = Generate(realCallback, "Real");
        Assert.Empty(realRun.Diagnostics); Assert.Null(Assert.Single(realRun.Results).Exception);
        string realGenerated = Assert.Single(Assert.Single(realRun.Results).GeneratedSources).SourceText.ToString();
        Assert.DoesNotContain("IXmlOnSerialized", realGenerated);
        Assert.DoesNotContain(realOutput.GetDiagnostics(), d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning);
        using var realPe = new MemoryStream(); Assert.True(realOutput.Emit(realPe).Success); Assert.NotEqual(0, realPe.Length);
        var (policyOutput, policyRun) = Generate("[XmlUnmappedMemberHandling(global::CoreXml.XmlUnmappedMemberHandling.Disallow)]" + realCallback, "Real");
        var policyDiagnostic = Assert.Single(policyRun.Diagnostics);
        Assert.Equal("CXMLG002", policyDiagnostic.Id); Assert.Equal(DiagnosticSeverity.Error, policyDiagnostic.Severity);
        Assert.Equal("CoreXml", policyDiagnostic.Descriptor.Category);
        Assert.Equal("Type 'Real' is unsupported: XmlUnmappedMemberHandling requires Skip (0) or Disallow (1) on a supported non-enumerable ordinary class.", policyDiagnostic.GetMessage(CultureInfo.InvariantCulture));
        Assert.Null(Assert.Single(policyRun.Results).Exception); Assert.Empty(Assert.Single(policyRun.Results).GeneratedSources);
        Assert.Empty(policyOutput.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning));
        Assert.Equal("CS0534", Assert.Single(policyOutput.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).Id);
        using var policyPe = new MemoryStream(); Assert.False(policyOutput.Emit(policyPe).Success); Assert.Equal(0, policyPe.Length);
    }

    [Fact]
    public void Nongeneric_enumerable_classification_requires_runtime_interface_identity()
    {
        const string source = """
            #nullable enable
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using CoreXml;
            using CoreXml.Serialization;
            using CoreXml.Serialization.Metadata;
            using S = CoreXml.XmlSerializer;
            namespace System.Collections { public interface IEnumerable {} }
            public class Leaf { public string Name {get;set;} = ""; }
            [global::CoreXml.Serialization.XmlUnmappedMemberHandling(global::CoreXml.XmlUnmappedMemberHandling.Disallow)]
            public class Ordinary : global::System.Collections.IEnumerable, IXmlOnSerializing, IXmlOnSerialized, IXmlOnDeserializing, IXmlOnDeserialized {
                public static int Created, Serializing, Serialized, Deserializing, Deserialized;
                public Ordinary(){Created++;}
                public int Value {get;set;}
                public Leaf? Leaf {get;set;}
                public void OnSerializing()=>Serializing++;
                public void OnSerialized()=>Serialized++;
                public void OnDeserializing()=>Deserializing++;
                public void OnDeserialized()=>Deserialized++;
            }
            public class Plain : global::System.Collections.IEnumerable, IXmlOnSerializing, IXmlOnSerialized, IXmlOnDeserializing, IXmlOnDeserialized {
                public static int Calls;
                public int Value {get;set;}
                public void OnSerializing()=>Calls++;
                public void OnSerialized()=>Calls++;
                public void OnDeserializing()=>Calls++;
                public void OnDeserialized()=>Calls++;
            }
            public class Model { public Ordinary? Item {get;set;} public Plain? Plain {get;set;} public Ordinary[]? Array {get;set;} public List<Ordinary>? List {get;set;} public Dictionary<string,Ordinary>? Map {get;set;} }
            [XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext {}
            public static class Consumer {
                public static string Run(){
                    var realEnumerable=typeof(global::System.Collections.IList).GetInterfaces().Single(t=>t.FullName=="System.Collections.IEnumerable");
                    var symbol=Context.Default.GetTypeInfo(typeof(Ordinary));
                    if(symbol is null || Context.Default.GetTypeInfo(typeof(Leaf)) is null)throw new Exception("transitive discovery");
                    var ordinary=typeof(Ordinary);
                    if(realEnumerable.IsAssignableFrom(ordinary))throw new Exception("fake runtime interface");
                    if(Ordinary.Created+Ordinary.Serializing+Ordinary.Serialized+Ordinary.Deserializing+Ordinary.Deserialized!=0)throw new Exception("metadata invoked callbacks");
                    string xml="<Model><Item><Value>7</Value><Leaf><Name>x</Name></Leaf></Item><Plain><Value>4</Value></Plain><Array><Item><Value>8</Value></Item></Array><List><Item><Value>9</Value></Item></List><Map><Entry key=\"k\"><Value><Value>10</Value></Value></Entry></Map></Model>";
                    if(symbol.Type!=typeof(Ordinary)||symbol.Properties.Count!=2||symbol.CreateObject is null||symbol.OnSerializing is null||symbol.OnSerialized is null||symbol.OnDeserializing is null||symbol.OnDeserialized is null||symbol.UnmappedMemberHandling!=XmlUnmappedMemberHandling.Disallow)throw new Exception("metadata identity/slots");
                    var options=new XmlSerializerOptions{TypeInfoResolver=Context.Default,IgnoreNullValues=true};
                    var value=S.Deserialize<Model>(xml,options)!;
                    if(value.Item?.Value!=7||value.Item.Leaf?.Name!="x"||value.Array?[0].Value!=8||value.List?[0].Value!=9||value.Map?["k"].Value!=10||value.Plain?.Value!=4)throw new Exception("deserialize");
                    if(Ordinary.Deserializing!=4||Ordinary.Deserialized!=4||Plain.Calls!=2)throw new Exception("deserialize callbacks");
                    if(S.Serialize(value,options)!=xml||Ordinary.Serializing!=4||Ordinary.Serialized!=4||Plain.Calls!=4)throw new Exception("serialize callbacks/rewrite");
                    Ordinary.Serializing=Ordinary.Serialized=Ordinary.Deserializing=Ordinary.Deserialized=0; Plain.Calls=0;
                    var reflected=new XmlSerializerOptions{TypeInfoResolver=ReflectionXmlTypeInfoResolver.Instance,IgnoreNullValues=true};
                    if(S.Serialize(S.Deserialize<Model>(xml,reflected)!,reflected)!=xml||Plain.Calls!=4||Ordinary.Serializing!=4||Ordinary.Serialized!=4||Ordinary.Deserializing!=4||Ordinary.Deserialized!=4)throw new Exception("reflection sibling");
                    bool rejected=false;try{S.Deserialize<Model>("<Model><Item><Unknown /></Item></Model>",options);}catch(global::CoreXml.XmlProcessingException ex) when(ex.Message.Contains("Unmapped XML member",StringComparison.Ordinal)){rejected=true;}
                    if(!rejected)throw new Exception("unmapped disallow");
                    return "nongeneric-identity";
                }
            }
            """;
        var (output, run) = GenerateSources(source);
        Assert.Empty(run.Diagnostics);
        var result = Assert.Single(run.Results); Assert.Null(result.Exception);
        string generated = Assert.Single(result.GeneratedSources).SourceText.ToString();
        var fake = output.GetTypeByMetadataName("System.Collections.IEnumerable")!;
        Assert.Equal(SpecialType.None, fake.SpecialType);
        var coreEnumerable = output.GetSpecialType(SpecialType.System_Collections_IEnumerable);
        Assert.DoesNotContain(output.GetTypeByMetadataName("Ordinary")!.AllInterfaces, i => SymbolEqualityComparer.Default.Equals(i, coreEnumerable));
        Assert.Contains("global::Ordinary", generated); Assert.Contains("global::Leaf", generated);
        Assert.DoesNotContain("typeof(global::System.Collections.IEnumerable)", generated);
        var warnings = output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning).ToArray();
        Assert.Equal(2, warnings.Length); Assert.All(warnings, d => Assert.Equal("CS0436", d.Id));
        Assert.Equal("nongeneric-identity", EmitHintConsumer(output, "CS0436", expectedWarningCount: 2));

        const string metadataModel = "using System.Collections; using CoreXml.Serialization; namespace System.Collections { public interface IEnumerable {} } public class Leaf { public int Value {get;set;} } [CoreXml.Serialization.XmlUnmappedMemberHandling(global::CoreXml.XmlUnmappedMemberHandling.Disallow)] public class Ordinary : IEnumerable, CoreXml.Serialization.IXmlOnSerialized { public Leaf? Child {get;set;} public void OnSerialized(){} } public class Parent { public Ordinary? Item {get;set;} }";
        var library = CSharpCompilation.Create("FakeEnumerableMetadata", [CSharpSyntaxTree.ParseText(metadataModel)], References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        using var pe = new MemoryStream(); var emitted = library.Emit(pe);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics));
        Assert.Equal("CS0436", Assert.Single(emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Warning)).Id);
        var reference = MetadataReference.CreateFromImage(pe.ToArray());
        var consumerSource = "using CoreXml.Serialization; [XmlSerializable(typeof(Parent))] public partial class ConsumerContext : XmlSerializerContext {}";
        var input = CSharpCompilation.Create("MetadataEnumerableConsumer", [CSharpSyntaxTree.ParseText(consumerSource)], References.Append(reference),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var metadataAssembly = (IAssemblySymbol)input.GetAssemblyOrModuleSymbol(reference)!;
        var metadataFake = metadataAssembly.GetTypeByMetadataName("System.Collections.IEnumerable")!;
        Assert.Equal(SpecialType.None, metadataFake.SpecialType);
        Assert.Equal("System.Collections.IEnumerable", metadataFake.ToDisplayString());
        Assert.DoesNotContain(metadataAssembly.GetTypeByMetadataName("Ordinary")!.AllInterfaces, i => i.SpecialType == SpecialType.System_Collections_IEnumerable);
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
        driver = driver.RunGeneratorsAndUpdateCompilation(input, out var metadataOutput, out _);
        var metadataRun = driver.GetRunResult(); Assert.Empty(metadataRun.Diagnostics);
        Assert.Null(Assert.Single(metadataRun.Results).Exception);
        string metadataGenerated = Assert.Single(Assert.Single(metadataRun.Results).GeneratedSources).SourceText.ToString();
        Assert.Contains("global::Parent", metadataGenerated); Assert.Contains("global::Ordinary", metadataGenerated); Assert.Contains("global::Leaf", metadataGenerated);
        Assert.DoesNotContain("global::System.Collections.IEnumerable", metadataGenerated);
        Assert.Empty(metadataOutput.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning));
        using var metadataConsumerPe = new MemoryStream(); Assert.True(metadataOutput.Emit(metadataConsumerPe).Success);
        Assert.NotEqual(0, metadataConsumerPe.Length);

        foreach (string body in new[] {
            "public class Real : System.Collections.IEnumerable { public System.Collections.IEnumerator GetEnumerator()=>throw new System.NotImplementedException(); }",
            "public class Base : System.Collections.IEnumerable { public System.Collections.IEnumerator GetEnumerator()=>throw new System.NotImplementedException(); } public class Real : Base {}"
        }) {
            var (rejected, rejectedRun) = Generate(body + " public class Model { public Real? Item {get;set;} }");
            var diagnostic = Assert.Single(rejectedRun.Diagnostics);
            Assert.Equal("CXMLG002", diagnostic.Id); Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
            Assert.Equal("CoreXml", diagnostic.Descriptor.Category);
            Assert.Equal("Type 'Model' is unsupported: property 'Item': unsupported collection type 'Real?'", diagnostic.GetMessage(CultureInfo.InvariantCulture));
            Assert.Equal(rejected.GetTypeByMetadataName("Model")!.Locations.Single(), diagnostic.Location);
            Assert.Null(Assert.Single(rejectedRun.Results).Exception); Assert.Empty(Assert.Single(rejectedRun.Results).GeneratedSources);
            Assert.Empty(rejected.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning));
            Assert.Equal("CS0534", Assert.Single(rejected.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).Id);
            using var rejectedPe = new MemoryStream(); Assert.False(rejected.Emit(rejectedPe).Success); Assert.Equal(0, rejectedPe.Length);
        }
        const string realCallback = "public class Real : System.Collections.IEnumerable, IXmlOnSerialized { public System.Collections.IEnumerator GetEnumerator()=>throw new System.NotImplementedException(); public void OnSerialized(){} }";
        var (realOutput, realRun) = Generate(realCallback, "Real");
        Assert.Empty(realRun.Diagnostics); Assert.Null(Assert.Single(realRun.Results).Exception);
        string realGenerated = Assert.Single(Assert.Single(realRun.Results).GeneratedSources).SourceText.ToString();
        Assert.DoesNotContain("IXmlOnSerialized", realGenerated);
        Assert.DoesNotContain(realOutput.GetDiagnostics(), d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning);
        using var realPe = new MemoryStream(); Assert.True(realOutput.Emit(realPe).Success); Assert.NotEqual(0, realPe.Length);
        var (policyOutput, policyRun) = Generate("[XmlUnmappedMemberHandling(global::CoreXml.XmlUnmappedMemberHandling.Disallow)]" + realCallback, "Real");
        var policyDiagnostic = Assert.Single(policyRun.Diagnostics);
        Assert.Equal("CXMLG002", policyDiagnostic.Id); Assert.Equal(DiagnosticSeverity.Error, policyDiagnostic.Severity);
        Assert.Equal("CoreXml", policyDiagnostic.Descriptor.Category);
        Assert.Equal("Type 'Real' is unsupported: XmlUnmappedMemberHandling requires Skip (0) or Disallow (1) on a supported non-enumerable ordinary class.", policyDiagnostic.GetMessage(CultureInfo.InvariantCulture));
        Assert.Null(Assert.Single(policyRun.Results).Exception); Assert.Empty(Assert.Single(policyRun.Results).GeneratedSources);
        Assert.Empty(policyOutput.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning));
        Assert.Equal("CS0534", Assert.Single(policyOutput.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).Id);
        using var policyPe = new MemoryStream(); Assert.False(policyOutput.Emit(policyPe).Success); Assert.Equal(0, policyPe.Length);
    }

    [Fact]
    public void Named_scalar_classification_requires_runtime_symbol_identity()
    {
        string[] names = ["DateTime", "DateTimeOffset", "TimeSpan", "Guid", "Uri", "DateOnly", "TimeOnly"];
        string declarations = string.Join("\n", names.Select(n =>
            $"namespace System {{ [global::CoreXml.Serialization.XmlUnmappedMemberHandling(global::CoreXml.XmlUnmappedMemberHandling.Disallow)] public class {n} : global::CoreXml.Serialization.IXmlOnSerialized {{ public static int Calls; public {n}(){{Calls++;}} public int Number {{get;set;}} public Leaf? Leaf {{get;set;}} public void OnSerialized(){{}} }} }}")) +
            "\npublic class Leaf { public string Name {get;set;} = \"\"; }";
        const string fakeTemplate = """
            #nullable enable
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using CoreXml;
            using CoreXml.Serialization;
            using CoreXml.Serialization.Metadata;
            using S = CoreXml.XmlSerializer;
            DECLARATIONS
            [XmlRoot("wire")]
            public class Model {
            PROPERTIES
                public global::System.Uri[]? Array {get;set;}
                public List<global::System.Guid>? List {get;set;}
                public IDictionary<string,global::System.TimeSpan>? Map {get;set;}
            }
            [XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext {}
            public static class Consumer {
                public static string Run(){
                    var c=Context.Default;
                    Type[] types=[TYPES];
                    foreach(var type in types){
                        var item=c.GetTypeInfo(type);
                        if(item is null)throw new Exception("Transitive named-scalar contract is missing.");
                        if(item.Type!=type||item.Properties.Count!=2||item.CreateObject is null||item.OnSerialized is null||item.OnSerializing is not null||item.OnDeserializing is not null||item.OnDeserialized is not null||item.UnmappedMemberHandling!=XmlUnmappedMemberHandling.Disallow)throw new Exception("fake metadata");
                    }
                    if(c.Model.Properties.Count!=10||c.GetTypeInfo(typeof(Leaf))?.Properties.Count!=1||CALLS!=0)throw new Exception("dormancy/root");
                    const string wire="WIRE";
                    int round=0;
                    foreach(var resolver in new IXmlTypeInfoResolver[]{c,ReflectionXmlTypeInfoResolver.Instance}){
                        var options=new XmlSerializerOptions{TypeInfoResolver=resolver,IgnoreNullValues=true};
                        var a=S.Deserialize<Model>(wire,options)!;
                        if(CALLS!=10*++round||a.Array?.Length!=1||a.Array[0].Number!=8||a.List?.Count!=1||a.List[0].Number!=9||a.Map?["k"].Number!=10||S.Serialize(a,options)!=wire)throw new Exception("read-first/collections/wire");
                        for(int i=0;i<types.Length;i++){
                            var item=c.Model.Properties[i].Get(a)!;
                            var info=c.GetTypeInfo(types[i])!;
                            var reflected=ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(types[i])!;
                            var number=info.Properties.Single(p=>p.Name=="Number");
                            var other=reflected.Properties.Single(p=>p.Name=="Number");
                            if(item.GetType()!=types[i]||(int)number.Get(item)! !=7||((Leaf)info.Properties.Single(p=>p.Name=="Leaf").Get(item)!).Name!="x")throw new Exception("graph identity");
                            number.Set!(item,11);if((int)other.Get(item)! !=11)throw new Exception("setter");
                            other.Set!(item,7);if((int)number.Get(item)! !=7)throw new Exception("getter");
                        }
                        var reflectedModel=ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(Model))!;
                        if(S.Serialize(a,options,c.Model)!=wire||S.Serialize(a,options,reflectedModel)!=wire||S.Serialize(c.Model.CreateObject!(),options,c.Model)!="<wire />")throw new Exception("rewrite/null parity");
                    }
                    foreach(var type in types)if(c.GetTypeInfo(type)!.CreateObject!().GetType()!=type)throw new Exception("factory identity");
                    if(CALLS!=27)throw new Exception("factory count");
                    return "named-scalars";
                }
            }
            """;
        string wire = "<wire>" + string.Concat(names.Select(n => $"<{n}><Number>7</Number><Leaf><Name>x</Name></Leaf></{n}>")) +
            "<Array><Item><Number>8</Number></Item></Array><List><Item><Number>9</Number></Item></List><Map><Entry key=\"k\"><Value><Number>10</Number></Value></Entry></Map></wire>";
        string source = fakeTemplate.Replace("DECLARATIONS", declarations)
            .Replace("PROPERTIES", string.Join("\n", names.Select(n => $"    public global::System.{n}? {n} {{get;set;}}")))
            .Replace("TYPES", string.Join(",", names.Select(n => $"typeof(global::System.{n})")))
            .Replace("CALLS", "(" + string.Join("+", names.Select(n => $"global::System.{n}.Calls")) + ")")
            .Replace("\"WIRE\"", SymbolDisplay.FormatLiteral(wire, true));
        var (output, run) = GenerateSources(source);
        Assert.Empty(run.Diagnostics);
        Assert.Null(Assert.Single(run.Results).Exception);
        string generated = Assert.Single(Assert.Single(run.Results).GeneratedSources).SourceText.ToString();
        var core = output.GetTypeByMetadataName("Context")!.BaseType!.ContainingAssembly;
        foreach (string name in names)
        {
            var fake = output.GetTypeByMetadataName("System." + name)!;
            Assert.Equal(SpecialType.None, fake.SpecialType);
            Assert.Equal(TypeKind.Class, fake.TypeKind);
            Assert.True(SymbolEqualityComparer.Default.Equals(output.Assembly, fake.ContainingAssembly));
            Assert.DoesNotContain(core.Modules.SelectMany(m => m.ReferencedAssemblySymbols), a =>
                SymbolEqualityComparer.Default.Equals(fake, a.GetTypeByMetadataName("System." + name) ?? a.ResolveForwardedType("System." + name)));
        }
        string[] roots = CSharpSyntaxTree.ParseText(generated).GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.AttributeSyntax>()
            .Where(a => a.Name.ToString().EndsWith(".DynamicDependency", StringComparison.Ordinal))
            .SelectMany(a => a.ArgumentList!.Arguments.Select(x => x.Expression).OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>())
            .Select(x => x.Type.ToString()).OrderBy(x => x, StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { "global::System.Collections.Generic.Dictionary<string, global::System.TimeSpan>", "global::System.Collections.Generic.List<global::System.Guid>" }, roots);
        var warnings = output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning).ToArray();
        Assert.NotEmpty(warnings);
        Assert.All(warnings, d => Assert.Equal("CS0436", d.Id));
        Assert.Equal("named-scalars", EmitHintConsumer(output, "CS0436", expectedWarningCount: warnings.Length));

        static (Compilation Output, GeneratorDriverRunResult Run) Run(CSharpCompilation input)
        {
            GeneratorDriver driver = CSharpGeneratorDriver.Create(new XmlSerializerGenerator().AsSourceGenerator());
            driver = driver.RunGeneratorsAndUpdateCompilation(input, out var result, out _);
            return (result, driver.GetRunResult());
        }
        static void Reject(Compilation rejected, GeneratorDriverRunResult result, string reason, bool sourceLocation)
        {
            var d = Assert.Single(result.Diagnostics);
            Assert.Equal("CXMLG002", d.Id); Assert.Equal(DiagnosticSeverity.Error, d.Severity);
            Assert.Equal("CoreXml", d.Descriptor.Category);
            Assert.Equal("Type 'Model' is unsupported: property 'Value' maps a non-scalar type as " + reason, d.GetMessage(CultureInfo.InvariantCulture));
            Assert.Equal(sourceLocation, d.Location.IsInSource);
            if (sourceLocation)
                Assert.Equal("Model", d.Location.SourceTree!.GetText().ToString(d.Location.SourceSpan));
            else
            {
                Assert.Equal(rejected.GetTypeByMetadataName("Model")!.Locations.Single(), d.Location);
                Assert.Equal(LocationKind.MetadataFile, d.Location.Kind);
                Assert.True(d.Location.IsInMetadata);
                Assert.False(d.Location.IsInSource);
                Assert.Null(d.Location.SourceTree);
            }
            var generator = Assert.Single(result.Results);
            Assert.Null(generator.Exception); Assert.Empty(generator.GeneratedSources);
            var error = Assert.Single(rejected.GetDiagnostics().Where(x => x.Severity == DiagnosticSeverity.Error));
            Assert.Equal("CS0534", error.Id);
            Assert.Equal("'Context' does not implement inherited abstract member 'XmlSerializerContext.GetTypeInfo(Type)'", error.GetMessage(CultureInfo.InvariantCulture));
            using var pe = new MemoryStream();
            Assert.False(rejected.Emit(pe).Success); Assert.Equal(0, pe.Length);
        }
        MetadataReference? unrelated = null;
        foreach (string name in names)
            foreach (string kind in new[] { "Attribute", "Text" })
            {
                string mapping = string.Equals(kind, "Attribute", StringComparison.Ordinal) ? "[XmlAttribute(\"Value\")]" : "[XmlText]";
                string model = "#nullable enable\nusing CoreXml.Serialization;\n" + declarations +
                    $"\npublic class Model {{ {mapping} public global::System.{name}? Value {{get;set;}} }}";
                const string context = "using CoreXml.Serialization; [XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext {}";
                var (sourceRejected, sourceRun) = GenerateSources(model, context);
                Reject(sourceRejected, sourceRun, kind, true);
                Assert.Equal("CS0436", Assert.Single(sourceRejected.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning)).Id);

                // Metadata lookalikes are inspected by Roslyn only: their PE is never runtime-loaded or executed.
                var library = CSharpCompilation.Create("NamedScalarLookalikes" + name + kind, [CSharpSyntaxTree.ParseText(model)], References,
                    new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
                using var metadataPe = new MemoryStream();
                var emitted = library.Emit(metadataPe);
                Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics));
                Assert.Equal("CS0436", Assert.Single(emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Warning)).Id);
                var reference = MetadataReference.CreateFromImage(metadataPe.ToArray());
                unrelated ??= reference.WithAliases(["impostor"]);
                var input = CSharpCompilation.Create("MetadataNamedScalarProbe", [CSharpSyntaxTree.ParseText(context)], References.Append(reference),
                    new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
                var metadataAssembly = (IAssemblySymbol)input.GetAssemblyOrModuleSymbol(reference)!;
                var fake = metadataAssembly.GetTypeByMetadataName("System." + name)!;
                Assert.Equal(SpecialType.None, fake.SpecialType); Assert.False(fake.Locations.Any(l => l.IsInSource));
                var (metadataRejected, metadataRun) = Run(input);
                Reject(metadataRejected, metadataRun, kind, false);
                Assert.Empty(metadataRejected.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning));
            }

        const string realTemplate = """
            #nullable enable
            using System;
            using CoreXml;
            using CoreXml.Serialization;
            using CoreXml.Serialization.Metadata;
            using S = CoreXml.XmlSerializer;
            [XmlRoot("wire")] public class Model { MAPPING public TYPEOPTIONAL Value {get;set;} = EXPRESSION; }
            [XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext {}
            public static class Consumer {
                public static string Run(){
                    var c=Context.Default;var p=c.Model.Properties[0];
                    var reflected=ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(Model))!;
                    var q=reflected.Properties[0];
                    if(c.Model.Properties.Count!=1||reflected.Properties.Count!=1||(Nullable.GetUnderlyingType(p.PropertyType)??p.PropertyType)!=typeof(TYPE)||p.PropertyType!=q.PropertyType||p.Kind!=q.Kind||p.Name!=q.Name||c.GetTypeInfo(typeof(TYPE))!=null)throw new Exception("real metadata");
                    var created=c.Model.CreateObject!();object? other=typeof(TYPE).IsValueType?Activator.CreateInstance(typeof(TYPE)):null;
                    p.Set!(created,other);if(!Equals(p.Get(created),other))throw new Exception("real setter mutation");
                    p.Set!(created,EXPRESSION);
                    if(!Equals(p.Get(created),EXPRESSION))throw new Exception("real delegates");
                    string wire="WIRE";bool optional=ISOPTIONAL;
                    foreach(var resolver in new IXmlTypeInfoResolver[]{c,ReflectionXmlTypeInfoResolver.Instance}){
                        var options=new XmlSerializerOptions{TypeInfoResolver=resolver};
                        var a=S.Deserialize<Model>(wire,options)!;
                        if(!Equals(p.Get(a),EXPRESSION)||S.Serialize(a,options)!=wire||S.Serialize(a,options,c.Model)!=wire)throw new Exception("real read-first/wire");
                        if(optional&&p.Kind!=XmlMemberKind.Text){
                            p.Set!(a,null);
                            string empty=S.Serialize(a,options);
                            if(p.Kind==XmlMemberKind.Attribute&&empty!="<wire />")throw new Exception("null attribute");
                            if(!Equals(p.Get(S.Deserialize<Model>(empty,options)!),p.Kind==XmlMemberKind.Attribute?(object)EXPRESSION:null))throw new Exception("null/absent roundtrip");
                            if(S.Serialize(a,new XmlSerializerOptions{TypeInfoResolver=resolver,IgnoreNullValues=true})!="<wire />")throw new Exception("null omission");
                        }
                    }
                    return "real-named-scalars";
                }
            }
            """;
        (string Name, string Expression, string Lexical)[] values = [
            ("DateTime", "new DateTime(2020,1,2,3,4,5,DateTimeKind.Utc)", "2020-01-02T03:04:05Z"),
            ("DateTimeOffset", "new DateTimeOffset(2020,1,2,3,4,5,TimeSpan.FromMinutes(330))", "2020-01-02T03:04:05+05:30"),
            ("TimeSpan", "TimeSpan.FromSeconds(7)", "PT7S"),
            ("Guid", "Guid.Parse(\"00112233-4455-6677-8899-aabbccddeeff\")", "00112233-4455-6677-8899-aabbccddeeff"),
            ("Uri", "new Uri(\"https://example.test/a?x=1&y=2\")", "https://example.test/a?x=1&amp;y=2"),
            ("DateOnly", "new DateOnly(2020,1,2)", "2020-01-02"),
            ("TimeOnly", "new TimeOnly(3,4,5)", "03:04:05.0000000")
        ];
        string? baselineUri = null, uriSource = null;
        foreach (var value in values)
            foreach (string kind in new[] { "Element", "Attribute", "Text" })
                foreach (bool nullable in new[] { false, true })
                {
                    string mapping = string.Equals(kind, "Text", StringComparison.Ordinal) ? "[XmlText]" : $"[Xml{kind}(\"Value\")]";
                    string expected = kind switch {
                        "Element" => $"<wire><Value>{value.Lexical}</Value></wire>",
                        "Attribute" => $"<wire Value=\"{value.Lexical}\" />",
                        _ => $"<wire>{value.Lexical}</wire>"
                    };
                    string sample = realTemplate.Replace("MAPPING", mapping)
                        .Replace("TYPEOPTIONAL", "global::System." + value.Name + (nullable ? "?" : ""))
                        .Replace("TYPE", "global::System." + value.Name).Replace("EXPRESSION", value.Expression)
                        .Replace("ISOPTIONAL", nullable ? "true" : "false").Replace("\"WIRE\"", SymbolDisplay.FormatLiteral(expected, true));
                    var (actual, actualRun) = GenerateSources(sample);
                    Assert.Empty(actualRun.Diagnostics); Assert.Null(Assert.Single(actualRun.Results).Exception);
                    Assert.Empty(actual.GetDiagnostics().Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning));
                    string text = Assert.Single(Assert.Single(actualRun.Results).GeneratedSources).SourceText.ToString();
                    Assert.Contains("typeof(global::System." + value.Name + (nullable && !string.Equals(value.Name, "Uri", StringComparison.Ordinal) ? "?" : "") + ")", text);
                    var modelType = ((IPropertySymbol)actual.GetTypeByMetadataName("Model")!.GetMembers("Value").Single()).Type;
                    if (modelType is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } wrapped)
                        modelType = wrapped.TypeArguments[0];
                    var actualCore = actual.GetTypeByMetadataName("Context")!.BaseType!.ContainingAssembly;
                    var facade = Assert.Single(actualCore.Modules.SelectMany(m => m.ReferencedAssemblySymbols), a => string.Equals(a.Identity.Name, "System.Runtime", StringComparison.Ordinal));
                    Assert.Null(facade.GetTypeByMetadataName("System." + value.Name));
                    Assert.True(SymbolEqualityComparer.Default.Equals(modelType, facade.ResolveForwardedType("System." + value.Name)));
                    Assert.Equal("real-named-scalars", EmitHintConsumer(actual));
                    if (string.Equals(value.Name, "Uri", StringComparison.Ordinal) && string.Equals(kind, "Element", StringComparison.Ordinal) && !nullable) { baselineUri = text; uriSource = sample; }
                }
        Assert.NotNull(baselineUri); Assert.NotNull(uriSource); Assert.NotNull(unrelated);
        foreach (var references in new[] { References.Prepend(unrelated), References.Append(unrelated) })
        {
            var input = CSharpCompilation.Create("GeneratorProbe", [CSharpSyntaxTree.ParseText(uriSource)], references,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
            var (actual, actualRun) = Run(input);
            Assert.Empty(actualRun.Diagnostics); Assert.Null(Assert.Single(actualRun.Results).Exception);
            Assert.Empty(actual.GetDiagnostics().Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning));
            Assert.Equal(baselineUri, Assert.Single(Assert.Single(actualRun.Results).GeneratedSources).SourceText.ToString());
        }
    }

    [Fact]
    public void Byte_array_scalar_classification_requires_builtin_element_identity()
    {
        const string fakeSource = """
            #nullable enable
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using CoreXml;
            using CoreXml.Serialization;
            using CoreXml.Serialization.Metadata;
            using FakeByte = System.Byte;
            using S = CoreXml.XmlSerializer;
            namespace System {
                public class Byte {
                    public static int Calls;
                    public Byte(){Calls++;}
                    public int Value {get;set;}
                    public Leaf? Leaf {get;set;}
                }
            }
            public class Leaf { public string Name {get;set;} = ""; }
            [XmlRoot("wire")]
            public class Model {
                public FakeByte[]? Items {get;set;}
                public FakeByte[][]? Nested {get;set;}
                public List<FakeByte[]>? Lists {get;set;}
                public IDictionary<string,FakeByte[]>? Map {get;set;}
                public byte[] Real {get;set;} = [];
            }
            [XmlSerializable(typeof(Model))]
            public partial class Context : XmlSerializerContext {}
            public static class Consumer {
                public static string Run(){
                    var c=Context.Default;
                    var item=c.GetTypeInfo(typeof(FakeByte));
                    if(item is null)throw new Exception("Transitive fake-byte contract is missing.");
                    var leaf=c.GetTypeInfo(typeof(Leaf));
                    if(item.Type!=typeof(FakeByte)||item.Properties.Count!=2||leaf is null||leaf.Type!=typeof(Leaf)||leaf.Properties.Count!=1||
                       c.Model.Properties.Count!=5||c.GetTypeInfo(typeof(byte))!=null||c.GetTypeInfo(typeof(byte[]))!=null||
                       typeof(FakeByte)==typeof(byte)||!typeof(FakeByte).IsClass||FakeByte.Calls!=0)throw new Exception("contract identity/dormancy");
                    var reflected=ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(FakeByte))!;
                    var value=item.Properties.Single(p=>p.Name=="Value");
                    var reflectedValue=reflected.Properties.Single(p=>p.Name=="Value");
                    var options=new XmlSerializerOptions{TypeInfoResolver=c,IgnoreNullValues=true};
                    const string first="<wire><Items><Item><Value>7</Value><Leaf><Name>x</Name></Leaf></Item></Items><Real>AQID</Real></wire>";
                    var a=S.Deserialize<Model>(first,options,c.Model)!;
                    if(a.Items?.Length!=1||a.Items[0].GetType()!=typeof(FakeByte)||a.Items[0].Value!=7||a.Items[0].Leaf?.Name!="x"||
                       !a.Real.SequenceEqual(new byte[]{1,2,3})||FakeByte.Calls!=1||S.Serialize(a,options,c.Model)!=first)throw new Exception("read-first");
                    value.Set!(a.Items[0],11);
                    if((int)reflectedValue.Get(a.Items[0])! !=11)throw new Exception("generated setter");
                    reflectedValue.Set!(a.Items[0],7);
                    if((int)value.Get(a.Items[0])! !=7)throw new Exception("generated getter");
                    a.Nested=[a.Items];a.Lists=[a.Items];a.Map=new Dictionary<string,FakeByte[]>{{"k",a.Items}};
                    string xml=S.Serialize(a,options,c.Model);
                    var reflectedModel=ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(Model))!;
                    if(S.Serialize(a,options,reflectedModel)!=xml)throw new Exception("reflection parity");
                    var b=S.Deserialize<Model>(xml,options,c.Model)!;
                    if(b.Nested?[0][0].Value!=7||b.Lists?[0][0].Leaf?.Name!="x"||b.Map?["k"][0].Value!=7||
                       S.Serialize(b,options,c.Model)!=xml)throw new Exception("nested/list/dictionary rewrite");
                    b.Items=null;b.Nested=null;b.Lists=null;b.Map=null;b.Real=[0,255];
                    if(S.Serialize(b,options,c.Model)!="<wire><Real>AP8=</Real></wire>")throw new Exception("null/builtin base64");
                    return "fake-byte-array";
                }
            }

            """;
        var (output, run) = GenerateSources(fakeSource);
        Assert.Empty(run.Diagnostics);
        var result = Assert.Single(run.Results);
        Assert.Null(result.Exception);
        var generated = Assert.Single(result.GeneratedSources).SourceText.ToString();
        var sourceByte = output.GetTypeByMetadataName("System.Byte")!;
        Assert.Equal(TypeKind.Class, sourceByte.TypeKind);
        Assert.Equal(SpecialType.None, sourceByte.SpecialType);
        Assert.True(SymbolEqualityComparer.Default.Equals(output.Assembly, sourceByte.ContainingAssembly));
        var model = output.GetTypeByMetadataName("Model")!;
        var fakeArray = Assert.IsAssignableFrom<IArrayTypeSymbol>(Assert.Single(model.GetMembers("Items").OfType<IPropertySymbol>()).Type);
        var realArray = Assert.IsAssignableFrom<IArrayTypeSymbol>(Assert.Single(model.GetMembers("Real").OfType<IPropertySymbol>()).Type);
        Assert.Equal("System.Byte[]", fakeArray.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString());
        Assert.True(SymbolEqualityComparer.Default.Equals(sourceByte, fakeArray.ElementType));
        Assert.Equal(SpecialType.System_Byte, realArray.ElementType.SpecialType);
        Assert.False(SymbolEqualityComparer.Default.Equals(sourceByte, realArray.ElementType));
        Assert.Equal(1, fakeArray.Rank); Assert.True(fakeArray.IsSZArray);
        var context = output.GetTypeByMetadataName("Context")!;
        Assert.Single(context.GetMembers("Byte").OfType<IPropertySymbol>());
        Assert.Single(context.GetMembers("Leaf").OfType<IPropertySymbol>());
        Assert.Contains("new global::System.Collections.Generic.List<global::System.Byte[]>();", generated);
        Assert.Contains("new global::System.Collections.Generic.Dictionary<string, global::System.Byte[]>();", generated);
        Assert.DoesNotContain("new global::System.Collections.Generic.List<global::System.Byte>();", generated);
        var warnings = output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning).ToArray();
        Assert.NotEmpty(warnings); Assert.All(warnings, d => Assert.Equal("CS0436", d.Id));
        Assert.Contains(warnings, d => string.Equals(d.Location.SourceTree!.ToString(), fakeSource, StringComparison.Ordinal));
        Assert.Contains(warnings, d => string.Equals(d.Location.SourceTree!.ToString(), generated, StringComparison.Ordinal));
        Assert.Equal("fake-byte-array", EmitHintConsumer(output, "CS0436", expectedWarningCount: warnings.Length));

        const string realTemplate = """
            #nullable enable
            using System;
            using System.Linq;
            using CoreXml;
            using CoreXml.Serialization;
            using S = CoreXml.XmlSerializer;
            [XmlRoot("wire")]
            public class Model { MAPPING public byte[]NULLABLE Value {get;set;} = [1,2,3]; }
            [XmlSerializable(typeof(Model))]
            public partial class Context : XmlSerializerContext {}
            public static class Consumer {
                public static string Run(){
                    var c=Context.Default;var info=c.Model;
                    if(info.Properties.Count!=1||info.Properties[0].PropertyType!=typeof(byte[])||
                       c.GetTypeInfo(typeof(byte))!=null)throw new Exception("builtin metadata");
                    var options=new XmlSerializerOptions{TypeInfoResolver=c};
                    string xml=S.Serialize(new Model(),options,info);
                    var root=System.Xml.Linq.XElement.Parse(xml);
                    string? text=KIND==1?root.Attribute("Value")?.Value:KIND==2?root.Value:root.Element("Value")?.Value;
                    if(text!="AQID"||!S.Deserialize<Model>(xml,options,info)!.Value.SequenceEqual(new byte[]{1,2,3})||
                       S.Serialize(S.Deserialize<Model>(xml,options,info)!,options,info)!=xml)throw new Exception("builtin base64");
                    return "real-byte-array";
                }
            }

            """;
        foreach (var (mapping, kind) in new[] { ("[XmlElement(\"Value\")]", 0), ("[XmlAttribute(\"Value\")]", 1), ("[XmlText]", 2) })
            foreach (string nullable in new[] { "", "?" })
            {
                string source = realTemplate.Replace("MAPPING", mapping).Replace("NULLABLE", nullable)
                    .Replace("KIND", kind.ToString(global::System.Globalization.CultureInfo.InvariantCulture));
                var (realOutput, realRun) = GenerateSources(source);
                Assert.Empty(realRun.Diagnostics); Assert.Null(Assert.Single(realRun.Results).Exception);
                Assert.DoesNotContain("XmlTypeInfo<byte>", Assert.Single(Assert.Single(realRun.Results).GeneratedSources).SourceText.ToString());
                Assert.Equal("real-byte-array", EmitHintConsumer(realOutput));
            }

        foreach (var (type, mapping, reason) in new[] {
            ("FakeByte[]", "[XmlAttribute(\"Value\")]", "property 'Value' maps a non-scalar type as Attribute"),
            ("FakeByte[]", "[XmlText]", "property 'Value' maps a non-scalar type as Text"),
            ("FakeByte[,]", "", ""),
            ("byte[,]", "", "")
        })
        {
            string source = "#nullable enable\nusing System;\nusing CoreXml.Serialization;\nusing FakeByte = System.Byte;\n" +
                "namespace System { public class Byte { public int Value {get;set;} } }\n" +
                $"public class Model {{ {mapping} public {type} Value {{get;set;}} = null!; }}\n" +
                "[XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext {}";
            var (rejected, rejectedRun) = GenerateSources(source);
            var rejectedResult = Assert.Single(rejectedRun.Results);
            Assert.Null(rejectedResult.Exception); Assert.Empty(rejectedResult.GeneratedSources);
            var diagnostic = Assert.Single(rejectedRun.Diagnostics);
            Assert.Equal("CXMLG002", diagnostic.Id); Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
            Assert.Equal("CoreXml", diagnostic.Descriptor.Category);
            var propertyType = Assert.Single(rejected.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>()).Type;
            string detail = reason.Length != 0 ? reason : $"property 'Value': unsupported array type '{propertyType}'";
            Assert.Equal("Type 'Model' is unsupported: " + detail, diagnostic.GetMessage(CultureInfo.InvariantCulture));
            Assert.Equal("Model", diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan));
            Assert.Equal(source.IndexOf("class Model", StringComparison.Ordinal) + "class ".Length, diagnostic.Location.SourceSpan.Start);
            var errors = rejected.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
            Assert.Equal("CS0534", Assert.Single(errors).Id);
            var conflict = Assert.Single(rejected.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Warning);
            Assert.Equal("CS0436", conflict.Id);
            using var pe = new MemoryStream(); var emitted = rejected.Emit(pe);
            Assert.False(emitted.Success); Assert.Equal(0, pe.Length);
            Assert.Equal("CS0534", Assert.Single(emitted.Diagnostics, d => d.Severity == DiagnosticSeverity.Error).Id);
        }
        var md = new global::System.Reflection.Metadata.Ecma335.MetadataBuilder();
        md.AddModule(0, md.GetOrAddString("NonSzMetadata.dll"), md.GetOrAddGuid(Guid.NewGuid()), default, default);
        md.AddAssembly(md.GetOrAddString("NonSzMetadata"), new Version(1, 0, 0, 0), default, default, default(global::System.Reflection.AssemblyFlags), global::System.Reflection.AssemblyHashAlgorithm.None);
        var coreName = typeof(object).Assembly.GetName();
        var core = md.AddAssemblyReference(md.GetOrAddString(coreName.Name!), coreName.Version!, default,
            md.GetOrAddBlob(coreName.GetPublicKeyToken()!), default(global::System.Reflection.AssemblyFlags), default);
        var objectType = md.AddTypeReference(core, md.GetOrAddString("System"), md.GetOrAddString("Object"));
        md.AddTypeDefinition(global::System.Reflection.TypeAttributes.NotPublic, default, md.GetOrAddString("<Module>"), default,
            global::System.Reflection.Metadata.Ecma335.MetadataTokens.FieldDefinitionHandle(1),
            global::System.Reflection.Metadata.Ecma335.MetadataTokens.MethodDefinitionHandle(1));
        var modelType = md.AddTypeDefinition(global::System.Reflection.TypeAttributes.Public, default, md.GetOrAddString("NonSzModel"), objectType,
            global::System.Reflection.Metadata.Ecma335.MetadataTokens.FieldDefinitionHandle(1),
            global::System.Reflection.Metadata.Ecma335.MetadataTokens.MethodDefinitionHandle(1));
        var ctorSig = new global::System.Reflection.Metadata.BlobBuilder();
        new global::System.Reflection.Metadata.Ecma335.BlobEncoder(ctorSig).MethodSignature(isInstanceMethod: true)
            .Parameters(0, r => r.Void(), _ => { });
        md.AddMethodDefinition(global::System.Reflection.MethodAttributes.Public | global::System.Reflection.MethodAttributes.SpecialName |
            global::System.Reflection.MethodAttributes.RTSpecialName, global::System.Reflection.MethodImplAttributes.Runtime,
            md.GetOrAddString(".ctor"), md.GetOrAddBlob(ctorSig), -1, global::System.Reflection.Metadata.Ecma335.MetadataTokens.ParameterHandle(1));
        static void NonSzReturn(global::System.Reflection.Metadata.Ecma335.ReturnTypeEncoder r) =>
            r.Type().Array(t => t.Byte(), shape => shape.Shape(1, [], [0]));
        var getterSig = new global::System.Reflection.Metadata.BlobBuilder();
        new global::System.Reflection.Metadata.Ecma335.BlobEncoder(getterSig).MethodSignature(isInstanceMethod: true)
            .Parameters(0, NonSzReturn, _ => { });
        var getter = md.AddMethodDefinition(global::System.Reflection.MethodAttributes.Public | global::System.Reflection.MethodAttributes.SpecialName |
            global::System.Reflection.MethodAttributes.HideBySig, global::System.Reflection.MethodImplAttributes.Runtime,
            md.GetOrAddString("get_Value"), md.GetOrAddBlob(getterSig), -1, global::System.Reflection.Metadata.Ecma335.MetadataTokens.ParameterHandle(1));
        var propertySig = new global::System.Reflection.Metadata.BlobBuilder();
        new global::System.Reflection.Metadata.Ecma335.BlobEncoder(propertySig).PropertySignature(isInstanceProperty: true)
            .Parameters(0, NonSzReturn, _ => { });
        var property = md.AddProperty(global::System.Reflection.PropertyAttributes.None, md.GetOrAddString("Value"), md.GetOrAddBlob(propertySig));
        md.AddPropertyMap(modelType, property); md.AddMethodSemantics(property, global::System.Reflection.MethodSemanticsAttributes.Getter, getter);
        var metadata = new global::System.Reflection.Metadata.BlobBuilder();
        new global::System.Reflection.PortableExecutable.ManagedPEBuilder(
            new global::System.Reflection.PortableExecutable.PEHeaderBuilder(imageCharacteristics:
                global::System.Reflection.PortableExecutable.Characteristics.ExecutableImage | global::System.Reflection.PortableExecutable.Characteristics.Dll),
            new global::System.Reflection.Metadata.Ecma335.MetadataRootBuilder(md), new global::System.Reflection.Metadata.BlobBuilder()).Serialize(metadata);
        var parse = new CSharpParseOptions(LanguageVersion.Latest);
        var nonSz = CSharpCompilation.Create("NonSzProbe",
            [CSharpSyntaxTree.ParseText("using CoreXml.Serialization; [XmlSerializable(typeof(NonSzModel))] public partial class Context : XmlSerializerContext {}", parse)],
            References.Append(MetadataReference.CreateFromImage(metadata.ToArray())), new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var array = Assert.IsAssignableFrom<IArrayTypeSymbol>(Assert.Single(nonSz.GetTypeByMetadataName("NonSzModel")!.GetMembers("Value").OfType<IPropertySymbol>()).Type);
        Assert.Equal(1, array.Rank); Assert.False(array.IsSZArray); Assert.Equal(SpecialType.System_Byte, array.ElementType.SpecialType);
        GeneratorDriver nonSzDriver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()], parseOptions: parse);
        nonSzDriver = nonSzDriver.RunGeneratorsAndUpdateCompilation(nonSz, out var nonSzOutput, out _);
        var nonSzRun = nonSzDriver.GetRunResult(); var nonSzResult = Assert.Single(nonSzRun.Results);
        Assert.Null(nonSzResult.Exception); Assert.Empty(nonSzResult.GeneratedSources);
        var nonSzDiagnostic = Assert.Single(nonSzRun.Diagnostics);
        Assert.Equal("CXMLG002", nonSzDiagnostic.Id); Assert.Equal(DiagnosticSeverity.Error, nonSzDiagnostic.Severity);
        Assert.Equal($"Type 'NonSzModel' is unsupported: property 'Value': unsupported array type '{array}'", nonSzDiagnostic.GetMessage(CultureInfo.InvariantCulture));
        Assert.False(nonSzDiagnostic.Location.IsInSource);
        Assert.Empty(nonSzOutput.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning));
        Assert.Equal("CS0534", Assert.Single(nonSzOutput.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error).Id);
        using var nonSzPe = new MemoryStream(); Assert.False(nonSzOutput.Emit(nonSzPe).Success); Assert.Equal(0, nonSzPe.Length);
    }
}
