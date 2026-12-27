using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Buffers.Binary;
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
public sealed class NestedOpaqueElementGenerationTests
{
 const string Globals="global using System;global using System.Collections.Generic;global using System.Linq;global using System.IO;global using System.Threading;global using System.Threading.Tasks;";
 static CSharpCompilation Input(IEnumerable<string>s,IEnumerable<MetadataReference>?r=null)=>CSharpCompilation.Create("NestedOpaque"+Guid.NewGuid().ToString("N"),s.Prepend(Globals).Select(t=>CSharpSyntaxTree.ParseText(t)),r??Refs,new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,optimizationLevel:OptimizationLevel.Release,nullableContextOptions:NullableContextOptions.Enable));
 static byte[] Emit(Compilation c){using var m=new MemoryStream();var e=c.Emit(m);e.Success.ShouldBeTrue(string.Join("\n",e.Diagnostics));e.Diagnostics.Any(d=>d.Severity>=DiagnosticSeverity.Warning).ShouldBeFalse();return m.ToArray();}
 static(Compilation,GeneratorDriverRunResult)Generate(Compilation c){GeneratorDriver d=CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);d=d.RunGeneratorsAndUpdateCompilation(c,out var o,out _);var r=d.GetRunResult();r.Results.ShouldHaveSingleItem().Exception.ShouldBeNull();return(o,r);}
 static string Fixture(string name){string? root=Environment.GetEnvironmentVariable("STX_XML_TEST_SOURCE_ROOT");if(root is null){var d=new DirectoryInfo(AppContext.BaseDirectory);while(d is not null&&!File.Exists(Path.Combine(d.FullName,"CoreXml.slnx")))d=d.Parent;root=d?.FullName??throw new Exception("source root");}return File.ReadAllText(Path.Combine(root,"tests/CoreXml.NestedOpaqueElementDeployment",name));}
 static string Registration(string root,string mode)=>"[global::CoreXml.Serialization.XmlSourceGenerationOptions(GenerationMode=global::CoreXml.Serialization.XmlSourceGenerationMode."+mode+")][global::CoreXml.Serialization.XmlSerializable(typeof("+root+"))]public partial class C:global::CoreXml.Serialization.XmlSerializerContext{}";
 const string Healthy="public class Healthy{public int Value{get;set;}}[global::CoreXml.Serialization.XmlSerializable(typeof(Healthy))]public partial class H:global::CoreXml.Serialization.XmlSerializerContext{}";
 [Test]
 public void Actual_generated_source_and_PE_nested_contexts_execute_full_public_contract()
 {
  var imported=Emit(Input([Fixture("ImportedModels.cs")]));var models=Emit(Input([Fixture("Models.cs")]));foreach(bool pe in new[]{false,true})
  {
   var references=Refs.Append(MetadataReference.CreateFromImage(imported));if(pe)references=references.Append(MetadataReference.CreateFromImage(models));var(o,run)=Generate(Input(pe?[Fixture("Program.cs")]:[Fixture("Models.cs"),Fixture("Program.cs")],references));run.Diagnostics.ShouldBeEmpty();run.Results.ShouldHaveSingleItem().GeneratedSources.Length.ShouldBe(2);
   foreach(var s in run.Results.ShouldHaveSingleItem().GeneratedSources){var text=s.SourceText.ToString();text.ShouldContain("typeof(global::Models.Plain.Value)",Shouldly.Case.Sensitive);text.ShouldContain("typeof(global::Models.Outer<int>.Mid<string>.Value<global::System.Guid>)",Shouldly.Case.Sensitive);text.ShouldContain("typeof(global::Models.RefContainer<global::System.Span<int>>.Value)",Shouldly.Case.Sensitive);text.ShouldContain("typeof(global::System.NestedContainer.Nullable<int>)",Shouldly.Case.Sensitive);text.ShouldContain("typeof(global::ImportedNestedOpaque.Container<int>.Token<string>)",Shouldly.Case.Sensitive);text.ShouldNotContain("XmlPropertyInfo.Create",Shouldly.Case.Sensitive);text.ShouldNotContain("XmlTypeInfo<global::Models.Plain",Shouldly.Case.Sensitive);text.ShouldNotContain("XmlTypeInfo<global::Models.Outer",Shouldly.Case.Sensitive);foreach(var node in s.SyntaxTree.GetRoot().DescendantNodes().OfType<ObjectCreationExpressionSyntax>().Where(n=> string.Equals(n.Type.ToString(), "global::CoreXml.Serialization.Metadata.XmlPropertyInfo", StringComparison.Ordinal))){var method=o.GetSemanticModel(s.SyntaxTree).GetSymbolInfo(node).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!;method.Parameters.Length.ShouldBe(11);}}
   var load=new AssemblyLoadContext("nested-opaque-contract",true);try{load.LoadFromStream(new MemoryStream(imported));if(pe)load.LoadFromStream(new MemoryStream(models));var a=load.LoadFromStream(new MemoryStream(Emit(o)));((int)a.GetType("Witness",true)!.GetMethod("Run")!.Invoke(null,null)!>1000).ShouldBeTrue();}finally{load.Unload();}
  }
 }
 [Test]
 public void Nested_admission_preserves_excluded_profiles_and_whole_healthy_siblings()
 {
  string[] rejected=["Attr","Text","List","Array","Dictionary","Ctor","Init","KeywordRequired","RefLike","Enumerable","OwnerContainer.Model","BadMapping","ObsoleteMember"];var models=Emit(Input([Fixture("Models.cs")]));foreach(bool pe in new[]{false,true})foreach(string mode in new[]{"Default","Metadata"})foreach(string name in rejected)
  {
   var(o,run)=Generate(Input(pe?[Registration("global::Models."+name,mode),Healthy]:[Fixture("Models.cs"),Registration("global::Models."+name,mode),Healthy],pe?Refs.Append(MetadataReference.CreateFromImage(models)):Refs));if(string.Equals(name, "Enumerable", StringComparison.Ordinal) ||  string.Equals(name, "List", StringComparison.Ordinal) ||  string.Equals(name, "Array", StringComparison.Ordinal) ||  string.Equals(name, "Dictionary", StringComparison.Ordinal) || string.Equals(name, "OwnerContainer.Model", StringComparison.Ordinal)) {run.Diagnostics.ShouldBeEmpty();run.Results.ShouldHaveSingleItem().GeneratedSources.Length.ShouldBe(2);Emit(o);}else{run.Diagnostics.ShouldNotBeEmpty();run.Diagnostics.ShouldAllMatch(d=>d.Id.ShouldBe("CXMLG002"));run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString().ShouldContain("partial class H",Shouldly.Case.Sensitive);}
  }
  foreach(string root in new[]{"global::Models.Plain.Value","global::Models.Plain.Value?","global::Models.Plain.Value[]","global::System.Collections.Generic.List<global::Models.Plain.Value>","global::System.Collections.Generic.Dictionary<string,global::Models.Plain.Value>"}){var(_,run)=Generate(Input([Fixture("Models.cs"),Registration(root,"Default")]));run.Diagnostics.ShouldNotBeEmpty();run.Diagnostics.ShouldAllMatch(d=>d.Id.ShouldBe(root.EndsWith("[]",StringComparison.Ordinal)?"CXMLG001":"CXMLG002"));run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldBeEmpty();}
 }
 [Test]
 public void Imported_enclosing_generic_identity_and_public_chain_are_required()
 {
  var ar=MetadataReference.CreateFromImage(Emit(Input(["namespace Args{public class Arg{}} "])));const string types="[assembly:System.Runtime.CompilerServices.InternalsVisibleTo(\"FriendNested\")]namespace Opaque{public class Outer<T>{public class Mid<U>{public struct Token<V>{}}}}";var bytes=Emit(Input([types]));var tr=MetadataReference.CreateFromImage(bytes);
  foreach(bool nullable in new[]{false,true})foreach(string mode in new[]{"Default","Metadata"})
  {
   var owner=Emit(Input(["namespace Owners{public class Model{public Opaque.Outer<Args.Arg>.Mid<string>.Token<int>"+(nullable?"?":"")+" Value=>default;}}"],Refs.Append(ar).Append(tr)));foreach(string variant in new[]{"global","shadowouter","shadowarg","aliasouter","aliasarg","unused"})
   {
    var refs=Refs.Append(MetadataReference.CreateFromImage(owner)).Append(string.Equals(variant, "aliasouter", StringComparison.Ordinal) ? tr.WithAliases(["a"]):tr).Append(string.Equals(variant, "aliasarg", StringComparison.Ordinal) ? ar.WithAliases(["a"]):ar);string extra=variant switch{"shadowouter"=>types,"shadowarg"=>"namespace Args{public class Arg{}}",_=>"public class Unused{public struct Leaf{}}"};var c=Input([Registration("global::Owners.Model",mode),Healthy,extra],refs);var expected=c.GetTypeByMetadataName("Owners.Model")!.GetMembers("Value").OfType<IPropertySymbol>().ShouldHaveSingleItem().Type;var tree=c.SyntaxTrees.First(t=>t.ToString().Contains("partial class C",StringComparison.Ordinal));var node=tree.GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>().Single(t=> string.Equals(t.Identifier.Text, "C", StringComparison.Ordinal));var bound=c.GetSemanticModel(tree).GetSpeculativeTypeInfo(node.Identifier.SpanStart,SyntaxFactory.ParseTypeName(expected.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)),SpeculativeBindingOption.BindAsTypeOrNamespace).Type;var(o,run)=Generate(c);if(variant is "global"or"unused"){SymbolEqualityComparer.Default.Equals(expected,bound).ShouldBeTrue();run.Diagnostics.ShouldBeEmpty();Emit(o);}else{SymbolEqualityComparer.Default.Equals(expected,bound).ShouldBeFalse();if(string.Equals(variant, "shadowarg", StringComparison.Ordinal)) SymbolEqualityComparer.Default.Equals(expected.ContainingAssembly,bound!.ContainingAssembly).ShouldBeTrue();run.Diagnostics.ShouldNotBeEmpty();run.Diagnostics.ShouldAllMatch(d=>d.Id.ShouldBe("CXMLG002"));run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString().ShouldContain("partial class H",Shouldly.Case.Sensitive);}
   }
   // Compile-only visibility-bit control: not source-to-PE provenance or executed hostile metadata.
   var hidden=(byte[])bytes.Clone();using(var reader=new PEReader(new MemoryStream(bytes))){var m=reader.GetMetadataReader();var h=m.TypeDefinitions.Single(h=> string.Equals(m.GetString(m.GetTypeDefinition(h).Name), "Outer`1", StringComparison.Ordinal));int offset=reader.PEHeaders.MetadataStartOffset+m.GetTableMetadataOffset(TableIndex.TypeDef)+(MetadataTokens.GetRowNumber(h)-1)*m.GetTableRowSize(TableIndex.TypeDef);uint flags=BinaryPrimitives.ReadUInt32LittleEndian(hidden.AsSpan(offset));BinaryPrimitives.WriteUInt32LittleEndian(hidden.AsSpan(offset),(flags&~(uint)TypeAttributes.VisibilityMask)|(uint)TypeAttributes.NotPublic);}
   var friend=Input([Registration("global::Owners.Model",mode),Healthy],Refs.Append(MetadataReference.CreateFromImage(owner)).Append(ar).Append(MetadataReference.CreateFromImage(hidden))).WithAssemblyName("FriendNested");var property=friend.GetTypeByMetadataName("Owners.Model")!.GetMembers("Value").OfType<IPropertySymbol>().ShouldHaveSingleItem();var named=property.Type.ShouldBeAssignableTo<INamedTypeSymbol>()!;var leaf=nullable?named.TypeArguments.ShouldHaveSingleItem().ShouldBeAssignableTo<INamedTypeSymbol>()!:named;leaf.DeclaredAccessibility.ShouldBe(Accessibility.Public);leaf.ContainingType!.ContainingType!.DeclaredAccessibility.ShouldBe(Accessibility.Internal);var(_,blocked)=Generate(friend);blocked.Diagnostics.ShouldNotBeEmpty();blocked.Diagnostics.ShouldAllMatch(d=>d.Id.ShouldBe("CXMLG002"));blocked.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString().ShouldContain("partial class H",Shouldly.Case.Sensitive);
  }
 }
 [Test]
 public void Unused_nested_leaves_do_not_change_whole_healthy_generated_bytes()
 {
  foreach(string mode in new[]{"Default","Metadata"}){string root=Registration("Healthy",mode)+"public class Healthy{public int Value{get;set;}}";var(a,ar)=Generate(Input([root]));var(b,br)=Generate(Input([root,"public class Outer<T>{public struct Value<U>{}}public class Unused{public Outer<int>.Value<string> Value{get;set;}public Outer<int>.Value<string>? Maybe{get;set;}}"]));ar.Diagnostics.ShouldBeEmpty();br.Diagnostics.ShouldBeEmpty();br.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString().ShouldBe(ar.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString());Emit(a);Emit(b);}
 }
}
