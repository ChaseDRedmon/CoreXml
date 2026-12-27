using System.Runtime.Loader;
using CoreXml.SourceGeneration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static CoreXml.Tests.OpaqueGeneratorReferences;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;
namespace CoreXml.Tests;
public sealed class GenericOpaqueElementGenerationTests
{
 const string Globals="global using System;global using System.Collections.Generic;global using System.Linq;global using System.IO;global using System.Threading;global using System.Threading.Tasks;";
 static CSharpCompilation Input(IEnumerable<string>s,IEnumerable<MetadataReference>?r=null)=>CSharpCompilation.Create("GenericOpaque"+Guid.NewGuid().ToString("N"),s.Prepend(Globals).Select(t=>CSharpSyntaxTree.ParseText(t)),r??Refs,new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,optimizationLevel:OptimizationLevel.Release,nullableContextOptions:NullableContextOptions.Enable));
 static byte[] Emit(Compilation c,bool conflict=false){using var m=new MemoryStream();var e=c.Emit(m);e.Success.ShouldBeTrue(string.Join("\n",e.Diagnostics));if(conflict)e.Diagnostics.Where(d=>d.Severity>=DiagnosticSeverity.Warning).ShouldAllMatch(d=>d.Id.ShouldBe("CS0436"));else e.Diagnostics.Any(d=>d.Severity>=DiagnosticSeverity.Warning).ShouldBeFalse();return m.ToArray();}
 static(Compilation,GeneratorDriverRunResult)Generate(Compilation c){GeneratorDriver d=CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);d=d.RunGeneratorsAndUpdateCompilation(c,out var o,out _);var r=d.GetRunResult();r.Results.ShouldHaveSingleItem().Exception.ShouldBeNull();return(o,r);}
 static string Fixture(string name){string? root=Environment.GetEnvironmentVariable("STX_XML_TEST_SOURCE_ROOT");if(root is null){var d=new DirectoryInfo(AppContext.BaseDirectory);while(d is not null&&!File.Exists(Path.Combine(d.FullName,"CoreXml.slnx")))d=d.Parent;root=d?.FullName??throw new Exception("source root");}return File.ReadAllText(Path.Combine(root,"tests/CoreXml.GenericOpaqueElementDeployment",name));}
 static string Registration(string root,string mode)=>"[global::CoreXml.Serialization.XmlSourceGenerationOptions(GenerationMode=global::CoreXml.Serialization.XmlSourceGenerationMode."+mode+")][global::CoreXml.Serialization.XmlSerializable(typeof("+root+"))]public partial class C:global::CoreXml.Serialization.XmlSerializerContext{}";
 const string Healthy="public class Healthy{public int Value{get;set;}}[global::CoreXml.Serialization.XmlSerializable(typeof(Healthy))]public partial class H:global::CoreXml.Serialization.XmlSerializerContext{}";
 [Test]
 public void Actual_generated_source_and_PE_closed_generic_contexts_execute_full_public_contract()
 {
  var imported=Emit(Input([Fixture("ImportedModels.cs")]));var models=Emit(Input([Fixture("Models.cs")]));foreach(bool pe in new[]{false,true})
  {
   var references=Refs.Append(MetadataReference.CreateFromImage(imported));if(pe)references=references.Append(MetadataReference.CreateFromImage(models));var(o,run)=Generate(Input(pe?[Fixture("Program.cs")]:[Fixture("Models.cs"),Fixture("Program.cs")],references));run.Diagnostics.ShouldBeEmpty();run.Results.ShouldHaveSingleItem().GeneratedSources.Length.ShouldBe(2);
   foreach(var s in run.Results.ShouldHaveSingleItem().GeneratedSources){var text=s.SourceText.ToString();text.ShouldContain("typeof(global::Models.Token<int>)",Shouldly.Case.Sensitive);text.ShouldContain("typeof(global::Models.Token<string>)",Shouldly.Case.Sensitive);text.ShouldContain("typeof(global::Models.Phantom<",Shouldly.Case.Sensitive);text.ShouldContain("typeof(global::ImportedGenericOpaque.Token<int>)",Shouldly.Case.Sensitive);text.ShouldNotContain("XmlPropertyInfo.Create",Shouldly.Case.Sensitive);text.ShouldNotContain("XmlTypeInfo<global::Models.Token<",Shouldly.Case.Sensitive);text.ShouldNotContain("XmlTypeInfo<global::Models.Phantom<",Shouldly.Case.Sensitive);foreach(var node in s.SyntaxTree.GetRoot().DescendantNodes().OfType<ObjectCreationExpressionSyntax>().Where(n=> string.Equals(n.Type.ToString(), "global::CoreXml.Serialization.Metadata.XmlPropertyInfo", StringComparison.Ordinal))){var method=o.GetSemanticModel(s.SyntaxTree).GetSymbolInfo(node).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!;method.Parameters.Length.ShouldBe(11);}}
   var load=new AssemblyLoadContext("generic-opaque-contract",true);try{load.LoadFromStream(new MemoryStream(imported));if(pe)load.LoadFromStream(new MemoryStream(models));var a=load.LoadFromStream(new MemoryStream(Emit(o)));((int)a.GetType("Witness",true)!.GetMethod("Run")!.Invoke(null,null)!>1000).ShouldBeTrue();}finally{load.Unload();}
  }
 }
 [Test]
 public void Closed_generic_admission_preserves_excluded_profiles_and_healthy_siblings()
 {
  string[] rejected=["Attr","Text","List","Array","Dictionary","Nested","Enumerable","RefLike","Ctor","Init","KeywordRequired","GenericOwner<int>","Token<int>"];var models=Emit(Input([Fixture("Models.cs")]));foreach(bool pe in new[]{false,true})foreach(string mode in new[]{"Default","Metadata"})foreach(string name in rejected)
  {
   var(o,run)=Generate(Input(pe?[Registration("global::Models."+name,mode),Healthy]:[Fixture("Models.cs"),Registration("global::Models."+name,mode),Healthy],pe?Refs.Append(MetadataReference.CreateFromImage(models)):Refs));if(string.Equals(name, "Nested", StringComparison.Ordinal) ||  string.Equals(name, "Enumerable", StringComparison.Ordinal) ||  string.Equals(name, "List", StringComparison.Ordinal) ||  string.Equals(name, "Array", StringComparison.Ordinal) ||  string.Equals(name, "Dictionary", StringComparison.Ordinal) || string.Equals(name, "GenericOwner<int>", StringComparison.Ordinal)) {run.Diagnostics.ShouldBeEmpty();run.Results.ShouldHaveSingleItem().GeneratedSources.Length.ShouldBe(2);Emit(o);}else{run.Diagnostics.ShouldNotBeEmpty();run.Diagnostics.ShouldAllMatch(d=>d.Id.ShouldBe("CXMLG002"));run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString().ShouldContain("partial class H",Shouldly.Case.Sensitive);}
  }
  foreach(string root in new[]{"global::Models.Token<int>?","global::Models.Token<int>[]","global::System.Collections.Generic.List<global::Models.Token<int>>","global::System.Collections.Generic.Dictionary<string,global::Models.Token<int>>"}){var(_,run)=Generate(Input([Fixture("Models.cs"),Registration(root,"Default")]));run.Diagnostics.ShouldNotBeEmpty();run.Diagnostics.ShouldAllMatch(d=>d.Id.ShouldBe(root.EndsWith("[]",StringComparison.Ordinal)?"CXMLG001":"CXMLG002"));run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldBeEmpty();}
 }
 [Test]
 public void Imported_constructed_member_identity_includes_definition_and_arguments()
 {
  var arg=MetadataReference.CreateFromImage(Emit(Input(["namespace Args{public class Arg{}}"])));var types=MetadataReference.CreateFromImage(Emit(Input(["namespace Opaque{public struct Token<T>{}}"])));
  foreach(bool nullable in new[]{false,true})foreach(string mode in new[]{"Default","Metadata"})
  {
   var owner=Emit(Input(["namespace Owners{public class Model{public Opaque.Token<Args.Arg>"+(nullable?"?":"")+" Value=>default;}}"],Refs.Append(arg).Append(types)));foreach(string variant in new[]{"global","shadowdef","shadowarg","aliasdef","aliasarg","unusedNullable"})
   {
    var refs=Refs.Append(MetadataReference.CreateFromImage(owner)).Append(string.Equals(variant, "aliasdef", StringComparison.Ordinal) ? types.WithAliases(["a"]):types).Append(string.Equals(variant, "aliasarg", StringComparison.Ordinal) ? arg.WithAliases(["a"]):arg);string shadow=variant switch{"shadowdef"=>"namespace Opaque{public struct Token<T>{}}","shadowarg"=>"namespace Args{public class Arg{}}","unusedNullable"=>"namespace System{public struct Nullable<T>where T:struct{}}",_=>""};var input=Input([Registration("global::Owners.Model",mode),Healthy,shadow],refs);var expected=input.GetTypeByMetadataName("Owners.Model")!.GetMembers("Value").OfType<IPropertySymbol>().ShouldHaveSingleItem().Type;var tree=input.SyntaxTrees.First(t=>t.ToString().Contains("partial class C",StringComparison.Ordinal));var node=tree.GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>().Single(c=> string.Equals(c.Identifier.Text, "C", StringComparison.Ordinal));var bound=input.GetSemanticModel(tree).GetSpeculativeTypeInfo(node.Identifier.SpanStart,SyntaxFactory.ParseTypeName(expected.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)),SpeculativeBindingOption.BindAsTypeOrNamespace).Type;var(o,run)=Generate(input);if(variant is "global"or"unusedNullable"){SymbolEqualityComparer.Default.Equals(expected,bound).ShouldBeTrue();run.Diagnostics.ShouldBeEmpty();Emit(o);}else{SymbolEqualityComparer.Default.Equals(expected,bound).ShouldBeFalse();if(string.Equals(variant, "shadowarg", StringComparison.Ordinal)) SymbolEqualityComparer.Default.Equals(expected.ContainingAssembly,bound!.ContainingAssembly).ShouldBeTrue();run.Diagnostics.ShouldNotBeEmpty();run.Diagnostics.ShouldAllMatch(d=>d.Id.ShouldBe("CXMLG002"));run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString().ShouldContain("partial class H",Shouldly.Case.Sensitive);}
   }
   const string fake="namespace System{public struct Nullable<T>where T:struct{}}namespace Fake{public class Model{public global::System.Nullable<Opaque.Token<Args.Arg>> Value=>default;}}";var fpe=Emit(Input([fake],Refs.Append(arg).Append(types)),true);foreach(bool pe in new[]{false,true}){var(_,run)=Generate(Input(pe?[Registration("global::Fake.Model",mode),Healthy]:[fake,Registration("global::Fake.Model",mode),Healthy],Refs.Append(arg).Append(types).Concat(pe?new[]{MetadataReference.CreateFromImage(fpe)}:Array.Empty<PortableExecutableReference>())));run.Diagnostics.ShouldNotBeEmpty();run.Diagnostics.ShouldAllMatch(d=>d.Id.ShouldBe("CXMLG002"));run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString().ShouldContain("partial class H",Shouldly.Case.Sensitive);}
  }
 }
 [Test]
 public void Unused_closed_generic_leaves_do_not_change_whole_healthy_generated_bytes()
 {
  foreach(string mode in new[]{"Default","Metadata"}){string root=Registration("Healthy",mode)+"public class Healthy{public int Value{get;set;}}";var(a,ar)=Generate(Input([root]));var(b,br)=Generate(Input([root,"public struct Token<T>{}public class Unused{public Token<int> Value{get;set;}public Token<string>? Maybe{get;set;}}"]));ar.Diagnostics.ShouldBeEmpty();br.Diagnostics.ShouldBeEmpty();br.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString().ShouldBe(ar.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString());Emit(a);Emit(b);}
 }
}
