using System.Reflection;using System.Runtime.Loader;using System.Text.Xml;using System.Text.Xml.SourceGeneration;using Microsoft.CodeAnalysis;using Microsoft.CodeAnalysis.CSharp;using Xunit;
namespace SystemTextXml.Tests;
public sealed class OpaqueElementGenerationTests
{
 static readonly MetadataReference[] Refs=((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Distinct().Where(p=>p!=typeof(XmlSerializerOptions).Assembly.Location).Select(p=>MetadataReference.CreateFromFile(p)).Append(MetadataReference.CreateFromFile(typeof(XmlSerializerOptions).Assembly.Location)).ToArray();
 const string Globals="global using System;global using System.Collections.Generic;global using System.Linq;global using System.IO;global using System.Threading;global using System.Threading.Tasks;";
 static CSharpCompilation Input(IEnumerable<string>s,IEnumerable<MetadataReference>?r=null)=>CSharpCompilation.Create("Opaque"+Guid.NewGuid().ToString("N"),s.Prepend(Globals).Select(t=>CSharpSyntaxTree.ParseText(t)),r??Refs,new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,optimizationLevel:OptimizationLevel.Release,nullableContextOptions:NullableContextOptions.Enable));
 static byte[] Emit(Compilation c){using var m=new MemoryStream();var e=c.Emit(m);Assert.True(e.Success,string.Join("\n",e.Diagnostics));Assert.DoesNotContain(e.Diagnostics,d=>d.Severity>=DiagnosticSeverity.Warning);return m.ToArray();}
 static(Compilation,GeneratorDriverRunResult)Generate(Compilation c){GeneratorDriver d=CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);d=d.RunGeneratorsAndUpdateCompilation(c,out var o,out _);var r=d.GetRunResult();Assert.Null(Assert.Single(r.Results).Exception);return(o,r);}
 static string Fixture(string name){string? root=Environment.GetEnvironmentVariable("STX_XML_TEST_SOURCE_ROOT");if(root is null){var d=new DirectoryInfo(AppContext.BaseDirectory);while(d is not null&&!File.Exists(Path.Combine(d.FullName,"System.Text.Xml.slnx")))d=d.Parent;root=d?.FullName??throw new Exception("source root");}return File.ReadAllText(Path.Combine(root,"tests/System.Text.Xml.OpaqueElementDeployment",name));}
 [Fact]
 public void Actual_generated_source_and_PE_leaf_contexts_execute_full_public_contract()
 {
  var imported=Emit(Input([Fixture("ImportedModels.cs")]));var(o,run)=Generate(Input([Fixture("Models.cs"),Fixture("Program.cs")],Refs.Append(MetadataReference.CreateFromImage(imported))));Assert.Empty(run.Diagnostics);Assert.Equal(2,Assert.Single(run.Results).GeneratedSources.Length);
  foreach(var s in Assert.Single(run.Results).GeneratedSources){var text=s.SourceText.ToString();Assert.Contains("typeof(global::OpaqueDeployment.Value)",text);Assert.Contains("typeof(global::ImportedOpaque.Token)",text);Assert.DoesNotContain("XmlPropertyInfo.Create",text);Assert.DoesNotContain("XmlTypeInfo<global::OpaqueDeployment.Value>",text);}
  var load=new AssemblyLoadContext("opaque-contract",true);try{load.LoadFromStream(new MemoryStream(imported));var a=load.LoadFromStream(new MemoryStream(Emit(o)));Assert.True((int)a.GetType("Witness",true)!.GetMethod("Run")!.Invoke(null,null)!>100);}finally{load.Unload();}
 }
 [Fact]
 public void Excluded_shapes_keep_STXG002_and_healthy_siblings_in_source_and_PE()
 {
  const string header="using System;using System.Collections;using System.Collections.Generic;using System.Text.Xml.Serialization;";const string healthy="public class Healthy{public int Value{get;set;}}[XmlSerializable(typeof(Healthy))]public partial class H:XmlSerializerContext{}";
  string[] bodies=["public class Model{[XmlAttribute(\"v\")]public Token Value{get;set;}}","public class Model{[XmlText]public Token Value{get;set;}}","public class Model{public Token? Value{get;set;}}","public class Model{public Token[] Value{get;set;}=[];}","public class Model{public List<Token> Value{get;set;}=new();}","public class Model{public Dictionary<string,Token> Value{get;set;}=new();}","public struct Generic<T>{}public class Model{public Generic<int> Value{get;set;}}","public class Outer{public struct Nested{}}public class Model{public Outer.Nested Value{get;set;}}","public ref struct Ref{}public class Model{public Ref Value=>default;}","public struct En:IEnumerable{public IEnumerator GetEnumerator()=>throw new Exception();}public class Model{public En Value{get;set;}}","public class Model{public Token Value{get;}[XmlConstructor]public Model(Token value){Value=value;}}","public class Model{public Token Value{get;init;}}","public class Model{public required Token Value{get;set;}}","public class Model{[XmlElement(\"v\"),XmlAttribute(\"v\")]public Token Value{get;set;}}","public class Model{[Obsolete(\"no\",true)]public Token Value{get;set;}}","public struct Model{public int Value{get;set;}}"];
  foreach(string body in bodies)
  {
   string model=header+"public struct Token{public int N;}"+body;byte[] pe=Emit(Input([model]));foreach(bool imported in new[]{false,true})foreach(string mode in new[]{"Default","Metadata"}){string ctx=header+"[XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode."+mode+")][XmlSerializable(typeof(Model))]public partial class C:XmlSerializerContext{}"+healthy;var(o,run)=Generate(Input(imported?[ctx]:[model,ctx],imported?Refs.Append(MetadataReference.CreateFromImage(pe)):Refs));if(body=="public class Model{public Token? Value{get;set;}}"||body=="public struct Generic<T>{}public class Model{public Generic<int> Value{get;set;}}"||body=="public class Outer{public struct Nested{}}public class Model{public Outer.Nested Value{get;set;}}"){Assert.Empty(run.Diagnostics);Assert.Equal(2,Assert.Single(run.Results).GeneratedSources.Length);Emit(o);}else{Assert.NotEmpty(run.Diagnostics);Assert.All(run.Diagnostics,d=>Assert.Equal("STXG002",d.Id));Assert.Contains("partial class H",Assert.Single(Assert.Single(run.Results).GeneratedSources).SourceText.ToString());}}
  }
 }
 [Fact]
 public void Imported_member_type_global_binding_denies_hiders_and_alias_only_references()
 {
  byte[] types=Emit(Input(["namespace OpaqueTypes{public struct Token{}}"]));var tr=MetadataReference.CreateFromImage(types);byte[] owner=Emit(Input(["namespace Owners{public class Model{public OpaqueTypes.Token Value=>default;}public class Healthy{public int Value{get;set;}}}"],Refs.Append(tr)));
  const string contexts="[global::System.Text.Xml.Serialization.XmlSerializable(typeof(Owners.Model))]public partial class C:global::System.Text.Xml.Serialization.XmlSerializerContext{}[global::System.Text.Xml.Serialization.XmlSerializable(typeof(Owners.Healthy))]public partial class H:global::System.Text.Xml.Serialization.XmlSerializerContext{}";
  foreach(string variant in new[]{"global","shadow","alias"}){var refs=Refs.Append(MetadataReference.CreateFromImage(owner)).Append(variant=="alias"?tr.WithAliases(["t"]):tr);var(o,run)=Generate(Input([contexts,variant=="shadow"?"namespace OpaqueTypes{public struct Token{}}":""],refs));if(variant=="global"){Assert.Empty(run.Diagnostics);Emit(o);}else{Assert.All(run.Diagnostics,d=>Assert.Equal("STXG002",d.Id));Assert.NotEmpty(run.Diagnostics);Assert.Contains("partial class H",Assert.Single(Assert.Single(run.Results).GeneratedSources).SourceText.ToString());}}
 }
 [Fact]
 public void Unused_opaque_types_do_not_change_healthy_scalar_generated_bytes()
 {
  const string healthy="public class Healthy{public int Value{get;set;}}[global::System.Text.Xml.Serialization.XmlSerializable(typeof(Healthy))]public partial class C:global::System.Text.Xml.Serialization.XmlSerializerContext{}";var(a,ar)=Generate(Input([healthy]));var(b,br)=Generate(Input([healthy,"public struct Token{}public class Unused{public Token Value{get;set;}}"]));Assert.Empty(ar.Diagnostics);Assert.Empty(br.Diagnostics);Assert.Equal(Assert.Single(Assert.Single(ar.Results).GeneratedSources).SourceText.ToString(),Assert.Single(Assert.Single(br.Results).GeneratedSources).SourceText.ToString());Emit(a);Emit(b);
 }
}
