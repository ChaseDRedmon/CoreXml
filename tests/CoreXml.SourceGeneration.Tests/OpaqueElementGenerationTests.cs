using System.Runtime.Loader;
using CoreXml.SourceGeneration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using static CoreXml.Tests.OpaqueGeneratorReferences;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;
namespace CoreXml.Tests;
public sealed class OpaqueElementGenerationTests
{
 const string Globals="global using System;global using System.Collections.Generic;global using System.Linq;global using System.IO;global using System.Threading;global using System.Threading.Tasks;";
 static CSharpCompilation Input(IEnumerable<string>s,IEnumerable<MetadataReference>?r=null)=>CSharpCompilation.Create("Opaque"+Guid.NewGuid().ToString("N"),s.Prepend(Globals).Select(t=>CSharpSyntaxTree.ParseText(t)),r??Refs,new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,optimizationLevel:OptimizationLevel.Release,nullableContextOptions:NullableContextOptions.Enable));
 static byte[] Emit(Compilation c){using var m=new MemoryStream();var e=c.Emit(m);e.Success.ShouldBeTrue(string.Join("\n",e.Diagnostics));e.Diagnostics.Any(d=>d.Severity>=DiagnosticSeverity.Warning).ShouldBeFalse();return m.ToArray();}
 static(Compilation,GeneratorDriverRunResult)Generate(Compilation c){GeneratorDriver d=CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);d=d.RunGeneratorsAndUpdateCompilation(c,out var o,out _);var r=d.GetRunResult();r.Results.ShouldHaveSingleItem().Exception.ShouldBeNull();return(o,r);}
 static string Fixture(string name){string? root=Environment.GetEnvironmentVariable("STX_XML_TEST_SOURCE_ROOT");if(root is null){var d=new DirectoryInfo(AppContext.BaseDirectory);while(d is not null&&!File.Exists(Path.Combine(d.FullName,"CoreXml.slnx")))d=d.Parent;root=d?.FullName??throw new Exception("source root");}return File.ReadAllText(Path.Combine(root,"tests/CoreXml.OpaqueElementDeployment",name));}
 [Test]
 public void Actual_generated_source_and_PE_leaf_contexts_execute_full_public_contract()
 {
  var imported=Emit(Input([Fixture("ImportedModels.cs")]));var(o,run)=Generate(Input([Fixture("Models.cs"),Fixture("Program.cs")],Refs.Append(MetadataReference.CreateFromImage(imported))));run.Diagnostics.ShouldBeEmpty();run.Results.ShouldHaveSingleItem().GeneratedSources.Length.ShouldBe(2);
  foreach(var s in run.Results.ShouldHaveSingleItem().GeneratedSources){var text=s.SourceText.ToString();text.ShouldContain("typeof(global::OpaqueDeployment.Value)",Shouldly.Case.Sensitive);text.ShouldContain("typeof(global::ImportedOpaque.Token)",Shouldly.Case.Sensitive);text.ShouldNotContain("XmlPropertyInfo.Create",Shouldly.Case.Sensitive);text.ShouldNotContain("XmlTypeInfo<global::OpaqueDeployment.Value>",Shouldly.Case.Sensitive);}
  var load=new AssemblyLoadContext("opaque-contract",true);try{load.LoadFromStream(new MemoryStream(imported));var a=load.LoadFromStream(new MemoryStream(Emit(o)));((int)a.GetType("Witness",true)!.GetMethod("Run")!.Invoke(null,null)!>100).ShouldBeTrue();}finally{load.Unload();}
 }
 [Test]
 public void Excluded_shapes_keep_STXG002_and_healthy_siblings_in_source_and_PE()
 {
  const string header="using System;using System.Collections;using System.Collections.Generic;using CoreXml.Serialization;";const string healthy="public class Healthy{public int Value{get;set;}}[XmlSerializable(typeof(Healthy))]public partial class H:XmlSerializerContext{}";
  string[] bodies=["public class Model{[XmlAttribute(\"v\")]public Token Value{get;set;}}","public class Model{[XmlText]public Token Value{get;set;}}","public class Model{public Token? Value{get;set;}}","public class Model{public Token[] Value{get;set;}=[];}","public class Model{public List<Token> Value{get;set;}=new();}","public class Model{public Dictionary<string,Token> Value{get;set;}=new();}","public struct Generic<T>{}public class Model{public Generic<int> Value{get;set;}}","public class Outer{public struct Nested{}}public class Model{public Outer.Nested Value{get;set;}}","public ref struct Ref{}public class Model{public Ref Value=>default;}","public struct En:IEnumerable{public IEnumerator GetEnumerator()=>throw new Exception();}public class Model{public En Value{get;set;}}","public class Model{public Token Value{get;}[XmlConstructor]public Model(Token value){Value=value;}}","public class Model{public Token Value{get;init;}}","public class Model{public required Token Value{get;set;}}","public class Model{[XmlElement(\"v\"),XmlAttribute(\"v\")]public Token Value{get;set;}}","public class Model{[Obsolete(\"no\",true)]public Token Value{get;set;}}","public struct Model{public int Value{get;set;}}"];
  foreach(string body in bodies)
  {
   string model=header+"public struct Token{public int N;}"+body;byte[] pe=Emit(Input([model]));foreach(bool imported in new[]{false,true})foreach(string mode in new[]{"Default","Metadata"}){string ctx=header+"[XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode."+mode+")][XmlSerializable(typeof(Model))]public partial class C:XmlSerializerContext{}"+healthy;var(o,run)=Generate(Input(imported?[ctx]:[model,ctx],imported?Refs.Append(MetadataReference.CreateFromImage(pe)):Refs));if(string.Equals(body, "public class Model{public Token? Value{get;set;}}", StringComparison.Ordinal) ||  string.Equals(body, "public struct Generic<T>{}public class Model{public Generic<int> Value{get;set;}}", StringComparison.Ordinal) ||  string.Equals(body, "public class Outer{public struct Nested{}}public class Model{public Outer.Nested Value{get;set;}}", StringComparison.Ordinal) ||  string.Equals(body, "public struct En:IEnumerable{public IEnumerator GetEnumerator()=>throw new Exception();}public class Model{public En Value{get;set;}}", StringComparison.Ordinal) ||  string.Equals(body, "public class Model{public Token[] Value{get;set;}=[];}", StringComparison.Ordinal) ||  string.Equals(body, "public class Model{public List<Token> Value{get;set;}=new();}", StringComparison.Ordinal) ||  string.Equals(body, "public class Model{public Dictionary<string,Token> Value{get;set;}=new();}", StringComparison.Ordinal) ||  string.Equals(body, "public struct Model{public int Value{get;set;}}", StringComparison.Ordinal)) {run.Diagnostics.ShouldBeEmpty();run.Results.ShouldHaveSingleItem().GeneratedSources.Length.ShouldBe(2);Emit(o);}else{run.Diagnostics.ShouldNotBeEmpty();run.Diagnostics.ShouldAllMatch(d=>d.Id.ShouldBe("CXMLG002"));run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString().ShouldContain("partial class H",Shouldly.Case.Sensitive);}}
  }
 }
 [Test]
 public void Imported_member_type_global_binding_denies_hiders_and_alias_only_references()
 {
  byte[] types=Emit(Input(["namespace OpaqueTypes{public struct Token{}}"]));var tr=MetadataReference.CreateFromImage(types);byte[] owner=Emit(Input(["namespace Owners{public class Model{public OpaqueTypes.Token Value=>default;}public class Healthy{public int Value{get;set;}}}"],Refs.Append(tr)));
  const string contexts="[global::CoreXml.Serialization.XmlSerializable(typeof(Owners.Model))]public partial class C:global::CoreXml.Serialization.XmlSerializerContext{}[global::CoreXml.Serialization.XmlSerializable(typeof(Owners.Healthy))]public partial class H:global::CoreXml.Serialization.XmlSerializerContext{}";
  foreach(string variant in new[]{"global","shadow","alias"}){var refs=Refs.Append(MetadataReference.CreateFromImage(owner)).Append(string.Equals(variant, "alias", StringComparison.Ordinal) ? tr.WithAliases(["t"]):tr);var(o,run)=Generate(Input([contexts, string.Equals(variant, "shadow", StringComparison.Ordinal) ? "namespace OpaqueTypes{public struct Token{}}":""],refs));if(string.Equals(variant, "global", StringComparison.Ordinal)) {run.Diagnostics.ShouldBeEmpty();Emit(o);}else{run.Diagnostics.ShouldAllMatch(d=>d.Id.ShouldBe("CXMLG002"));run.Diagnostics.ShouldNotBeEmpty();run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString().ShouldContain("partial class H",Shouldly.Case.Sensitive);}}
 }
 [Test]
 public void Unused_opaque_types_do_not_change_healthy_scalar_generated_bytes()
 {
  const string healthy="public class Healthy{public int Value{get;set;}}[global::CoreXml.Serialization.XmlSerializable(typeof(Healthy))]public partial class C:global::CoreXml.Serialization.XmlSerializerContext{}";var(a,ar)=Generate(Input([healthy]));var(b,br)=Generate(Input([healthy,"public struct Token{}public class Unused{public Token Value{get;set;}}"]));ar.Diagnostics.ShouldBeEmpty();br.Diagnostics.ShouldBeEmpty();br.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString().ShouldBe(ar.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString());Emit(a);Emit(b);
 }
}
