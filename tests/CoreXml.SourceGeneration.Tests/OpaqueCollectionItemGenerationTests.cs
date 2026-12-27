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
public sealed class OpaqueCollectionItemGenerationTests
{
 const string Globals="global using System;global using System.Collections.Generic;global using System.Linq;global using System.IO;global using System.Threading;global using System.Threading.Tasks;";
 static CSharpCompilation Input(IEnumerable<string>s,IEnumerable<MetadataReference>?r=null)=>CSharpCompilation.Create("EnumerableOpaque"+Guid.NewGuid().ToString("N"),s.Prepend(Globals).Select(t=>CSharpSyntaxTree.ParseText(t)),r??Refs,new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,optimizationLevel:OptimizationLevel.Release,nullableContextOptions:NullableContextOptions.Enable));
 static byte[] Emit(Compilation c){using var m=new MemoryStream();var e=c.Emit(m);e.Success.ShouldBeTrue(string.Join("\n",e.Diagnostics));e.Diagnostics.Any(d=>d.Severity>=DiagnosticSeverity.Warning).ShouldBeFalse();return m.ToArray();}
 static(Compilation,GeneratorDriverRunResult)Generate(Compilation c){GeneratorDriver d=CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);d=d.RunGeneratorsAndUpdateCompilation(c,out var o,out _);var r=d.GetRunResult();r.Results.ShouldHaveSingleItem().Exception.ShouldBeNull();return(o,r);}
 static string Fixture(string name){string? root=Environment.GetEnvironmentVariable("STX_XML_TEST_SOURCE_ROOT");if(root is null){var d=new DirectoryInfo(AppContext.BaseDirectory);while(d is not null&&!File.Exists(Path.Combine(d.FullName,"CoreXml.slnx")))d=d.Parent;root=d?.FullName??throw new Exception("source root");}return File.ReadAllText(Path.Combine(root,"tests/CoreXml.OpaqueCollectionItemDeployment",name));}
 static string Registration(string root,string mode)=>"[global::CoreXml.Serialization.XmlSourceGenerationOptions(GenerationMode=global::CoreXml.Serialization.XmlSourceGenerationMode."+mode+")][global::CoreXml.Serialization.XmlSerializable(typeof("+root+"))]public partial class C:global::CoreXml.Serialization.XmlSerializerContext{}";
 const string Healthy="public class Healthy{public int Value{get;set;}}[global::CoreXml.Serialization.XmlSerializable(typeof(Healthy))]public partial class H:global::CoreXml.Serialization.XmlSerializerContext{}";
 [Test]
 public void Actual_generated_source_and_PE_item_contexts_execute_full_public_contract()
 {
  var imported=Emit(Input([Fixture("ImportedModels.cs")]));var models=Emit(Input([Fixture("Models.cs")]));foreach(bool pe in new[]{false,true})
  {
   var references=Refs.Append(MetadataReference.CreateFromImage(imported));if(pe)references=references.Append(MetadataReference.CreateFromImage(models));var(o,run)=Generate(Input(pe?[Fixture("Program.cs")]:[Fixture("Models.cs"),Fixture("Program.cs")],references));run.Diagnostics.ShouldBeEmpty();run.Results.ShouldHaveSingleItem().GeneratedSources.Length.ShouldBe(2);
   foreach(var s in run.Results.ShouldHaveSingleItem().GeneratedSources){var text=s.SourceText.ToString();text.ShouldContain("global::System.Collections.Generic.List<global::Models.ListValue>",Shouldly.Case.Sensitive);text.ShouldContain("global::System.Collections.Generic.List<global::Models.Bag>",Shouldly.Case.Sensitive);text.ShouldContain("global::ImportedCollectionItem.Container<int>.Token<string>",Shouldly.Case.Sensitive);text.ShouldNotContain("XmlPropertyInfo.Create",Shouldly.Case.Sensitive);text.ShouldNotContain("XmlTypeInfo<global::Models.Plain",Shouldly.Case.Sensitive);text.ShouldNotContain("XmlTypeInfo<global::Models.Value<",Shouldly.Case.Sensitive);text.ShouldNotContain("XmlTypeInfo<global::Models.Argument>",Shouldly.Case.Sensitive);foreach(var node in s.SyntaxTree.GetRoot().DescendantNodes().OfType<ObjectCreationExpressionSyntax>().Where(n=> string.Equals(n.Type.ToString(), "global::CoreXml.Serialization.Metadata.XmlPropertyInfo", StringComparison.Ordinal))){var method=o.GetSemanticModel(s.SyntaxTree).GetSymbolInfo(node).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!;method.Parameters.Length.ShouldBe(11);}}
   var load=new AssemblyLoadContext("enumerable-opaque-contract",true);try{load.LoadFromStream(new MemoryStream(imported));if(pe)load.LoadFromStream(new MemoryStream(models));var a=load.LoadFromStream(new MemoryStream(Emit(o)));((int)a.GetType("Witness",true)!.GetMethod("Run")!.Invoke(null,null)!>1000).ShouldBeTrue();}finally{load.Unload();}
  }
 }
 [Test]
 public void Item_admission_preserves_excluded_profiles_roots_and_existing_families()
 {
  string[] rejected=["Attr","Text","Init","KeywordRequired","Ctor","GenericOwner<int>","OwnerContainer.Model","RefItems","BadMapping","ObsoleteMember","MultiArray","RefLike"];var models=Emit(Input([Fixture("Models.cs")]));
  foreach(bool pe in new[]{false,true})foreach(string mode in new[]{"Default","Metadata"})
  {
   foreach(string name in rejected){var(o,run)=Generate(Input(pe?[Registration("global::Models."+name,mode),Healthy]:[Fixture("Models.cs"),Registration("global::Models."+name,mode),Healthy],pe?Refs.Append(MetadataReference.CreateFromImage(models)):Refs));if(string.Equals(name, "GenericOwner<int>", StringComparison.Ordinal) || string.Equals(name, "OwnerContainer.Model", StringComparison.Ordinal)){run.Diagnostics.ShouldBeEmpty();run.Results.ShouldHaveSingleItem().GeneratedSources.Length.ShouldBe(2);Emit(o);}else{run.Diagnostics.ShouldNotBeEmpty();run.Diagnostics.ShouldAllMatch(d=>d.Id.ShouldBe("CXMLG002"));run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString().ShouldContain("partial class H",Shouldly.Case.Sensitive);}}
   foreach(int n in Enumerable.Range(0,31)){var(o,run)=Generate(Input(pe?[Registration("global::Models.Family"+n,mode),Healthy]:[Fixture("Models.cs"),Registration("global::Models.Family"+n,mode),Healthy],pe?Refs.Append(MetadataReference.CreateFromImage(models)):Refs));run.Diagnostics.ShouldBeEmpty();run.Results.ShouldHaveSingleItem().GeneratedSources.Length.ShouldBe(2);Emit(o);}
   foreach(string root in new[]{"global::Models.Plain","global::Models.Plain?","global::Models.Plain[]","global::System.Collections.Generic.List<global::Models.Plain>","global::System.Collections.Generic.Dictionary<string,global::Models.Plain>"}){var(_,run)=Generate(Input(pe?[Registration(root,mode)]:[Fixture("Models.cs"),Registration(root,mode)],pe?Refs.Append(MetadataReference.CreateFromImage(models)):Refs));run.Diagnostics.ShouldNotBeEmpty();run.Diagnostics.ShouldAllMatch(d=>d.Id.ShouldBe(root.EndsWith("[]",StringComparison.Ordinal)?"CXMLG001":"CXMLG002"));run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldBeEmpty();}
  }
 }
 [Test]
 public void Imported_item_binding_and_known_collection_preflight_are_required()
 {
  var ar=MetadataReference.CreateFromImage(Emit(Input(["namespace Args{public class Arg{}} "])));const string types="[assembly:System.Runtime.CompilerServices.InternalsVisibleTo(\"FriendNested\")]namespace Opaque{public class Outer<T>{public class Mid<U>{public struct Token<V>:System.Collections.Generic.IEnumerable<V>{public System.Collections.Generic.IEnumerator<V> GetEnumerator()=>throw new System.Exception();System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator()=>GetEnumerator();}}}}";var bytes=Emit(Input([types]));var tr=MetadataReference.CreateFromImage(bytes);
  foreach(bool nullable in new[]{false,true})foreach(string mode in new[]{"Default","Metadata"})
  {
   var owner=Emit(Input(["namespace Owners{public class Model{public global::System.Collections.Generic.List<Opaque.Outer<Args.Arg>.Mid<string>.Token<int>"+(nullable?"?":"")+"> Value=>default!;}}"],Refs.Append(ar).Append(tr)));foreach(string variant in new[]{"global","shadowouter","shadowarg","aliasouter","aliasarg","unused"})
   {
    var refs=Refs.Append(MetadataReference.CreateFromImage(owner)).Append(string.Equals(variant, "aliasouter", StringComparison.Ordinal) ? tr.WithAliases(["a"]):tr).Append(string.Equals(variant, "aliasarg", StringComparison.Ordinal) ? ar.WithAliases(["a"]):ar);string extra=variant switch{"shadowouter"=>types,"shadowarg"=>"namespace Args{public class Arg{}}",_=>"public class Unused{public struct Leaf{}}"};var c=Input([Registration("global::Owners.Model",mode),Healthy,extra],refs);var expected=c.GetTypeByMetadataName("Owners.Model")!.GetMembers("Value").OfType<IPropertySymbol>().ShouldHaveSingleItem().Type;var tree=c.SyntaxTrees.First(t=>t.ToString().Contains("partial class C",StringComparison.Ordinal));var node=tree.GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>().Single(t=> string.Equals(t.Identifier.Text, "C", StringComparison.Ordinal));var bound=c.GetSemanticModel(tree).GetSpeculativeTypeInfo(node.Identifier.SpanStart,SyntaxFactory.ParseTypeName(expected.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)),SpeculativeBindingOption.BindAsTypeOrNamespace).Type;var(o,run)=Generate(c);if(variant is "global"or"unused"){SymbolEqualityComparer.Default.Equals(expected,bound).ShouldBeTrue();run.Diagnostics.ShouldBeEmpty();Emit(o);}else{SymbolEqualityComparer.Default.Equals(expected,bound).ShouldBeFalse();if(string.Equals(variant, "shadowarg", StringComparison.Ordinal)) SymbolEqualityComparer.Default.Equals(expected.ContainingAssembly,bound!.ContainingAssembly).ShouldBeTrue();run.Diagnostics.ShouldNotBeEmpty();run.Diagnostics.ShouldAllMatch(d=>d.Id.ShouldBe("CXMLG002"));run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString().ShouldContain("partial class H",Shouldly.Case.Sensitive);}
   }
   // Compile-only visibility-bit control: not source-to-PE provenance or executed hostile metadata.
   var hidden=(byte[])bytes.Clone();using(var reader=new PEReader(new MemoryStream(bytes))){var m=reader.GetMetadataReader();var h=m.TypeDefinitions.Single(h=> string.Equals(m.GetString(m.GetTypeDefinition(h).Name), "Outer`1", StringComparison.Ordinal));int offset=reader.PEHeaders.MetadataStartOffset+m.GetTableMetadataOffset(TableIndex.TypeDef)+(MetadataTokens.GetRowNumber(h)-1)*m.GetTableRowSize(TableIndex.TypeDef);uint flags=BinaryPrimitives.ReadUInt32LittleEndian(hidden.AsSpan(offset));BinaryPrimitives.WriteUInt32LittleEndian(hidden.AsSpan(offset),(flags&~(uint)TypeAttributes.VisibilityMask)|(uint)TypeAttributes.NotPublic);}
   var friend=Input([Registration("global::Owners.Model",mode),Healthy],Refs.Append(MetadataReference.CreateFromImage(owner)).Append(ar).Append(MetadataReference.CreateFromImage(hidden))).WithAssemblyName("FriendNested");var property=friend.GetTypeByMetadataName("Owners.Model")!.GetMembers("Value").OfType<IPropertySymbol>().ShouldHaveSingleItem();var named=property.Type.ShouldBeAssignableTo<INamedTypeSymbol>()!;var item=named.TypeArguments.ShouldHaveSingleItem().ShouldBeAssignableTo<INamedTypeSymbol>()!;var leaf=nullable?item.TypeArguments.ShouldHaveSingleItem().ShouldBeAssignableTo<INamedTypeSymbol>()!:item;leaf.DeclaredAccessibility.ShouldBe(Accessibility.Public);leaf.ContainingType!.ContainingType!.DeclaredAccessibility.ShouldBe(Accessibility.Internal);var(_,blocked)=Generate(friend);blocked.Diagnostics.ShouldNotBeEmpty();blocked.Diagnostics.ShouldAllMatch(d=>d.Id.ShouldBe("CXMLG002"));blocked.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString().ShouldContain("partial class H",Shouldly.Case.Sensitive);
  }
  var duplicate=MetadataReference.CreateFromImage(Emit(Input(["namespace System.Collections.Immutable{public interface ImmutableArray<T>{}}"]))).WithAliases(["dup"]);
  foreach(bool nullable in new[]{false,true})foreach(string mode in new[]{"Default","Metadata"})
  {
   var owner=MetadataReference.CreateFromImage(Emit(Input(["namespace KnownOwners{public struct Token{}public class Model{public global::System.Collections.Generic.List<global::System.Collections.Immutable.ImmutableArray<Token>"+(nullable?"?":"")+"> Value=>default!;}}"])));
   foreach(string variant in new[]{"global","factory","concrete","duplicate"})
   {
    string extra= string.Equals(variant, "factory", StringComparison.Ordinal) ? "namespace System.Collections.Immutable{public static class ImmutableArray{}}": string.Equals(variant, "concrete", StringComparison.Ordinal) ? "namespace System.Collections.Generic{public class List<T>{}}":"";
    var refs=Refs.Append(owner);if(string.Equals(variant, "duplicate", StringComparison.Ordinal)) refs=refs.Append(duplicate);var(o,run)=Generate(Input([Registration("global::KnownOwners.Model",mode),Healthy,extra],refs));
    if(string.Equals(variant, "global", StringComparison.Ordinal)) {run.Diagnostics.ShouldBeEmpty();run.Results.ShouldHaveSingleItem().GeneratedSources.Length.ShouldBe(2);Emit(o);}else{run.Diagnostics.ShouldNotBeEmpty();run.Diagnostics.ShouldAllMatch(d=>d.Id.ShouldBe("CXMLG002"));run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString().ShouldContain("partial class H",Shouldly.Case.Sensitive);}
   }
  }

  // Preserve irrelevant spelling shadows; poison the actual concrete target, not an assumed List for dictionaries.
  foreach(string kind in new[]{"array","list","dictionary"})foreach(string mode in new[]{"Default","Metadata"})
  {
   string type= string.Equals(kind, "array", StringComparison.Ordinal) ? "Token[]": string.Equals(kind, "list", StringComparison.Ordinal) ? "global::System.Collections.Generic.List<Token>":"global::System.Collections.Generic.Dictionary<string,Token>";var owner=MetadataReference.CreateFromImage(Emit(Input(["namespace Exact{public struct Token{}public class Owner{public "+type+" Value=>default!;}}"])));
   foreach(string variant in new[]{"global","leaf","list","dictionary"})
   {
    string extra= string.Equals(variant, "leaf", StringComparison.Ordinal) ? "namespace Exact{public struct Token{}}": string.Equals(variant, "list", StringComparison.Ordinal) ? "namespace System.Collections.Generic{public class List<T>{}}": string.Equals(variant, "dictionary", StringComparison.Ordinal) ? "namespace System.Collections.Generic{public class Dictionary<K,V>{}}":"";
    var(o,run)=Generate(Input([Registration("global::Exact.Owner",mode),Healthy,extra],Refs.Append(owner)));bool blocked= string.Equals(variant, "leaf", StringComparison.Ordinal) ||  string.Equals(variant, "list", StringComparison.Ordinal) &&  string.Equals(kind, "list", StringComparison.Ordinal) ||  string.Equals(variant, "dictionary", StringComparison.Ordinal) &&  string.Equals(kind, "dictionary", StringComparison.Ordinal);
    if(blocked){run.Diagnostics.ShouldNotBeEmpty();run.Diagnostics.ShouldAllMatch(d=>d.Id.ShouldBe("CXMLG002"));run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString().ShouldContain("partial class H",Shouldly.Case.Sensitive);}else{run.Diagnostics.ShouldBeEmpty();Emit(o);}
   }
  }
  const string fake="namespace System{public struct Nullable<T>where T:struct{}}namespace Fake{public struct Token{}public class Owner{public global::System.Collections.Generic.List<global::System.Nullable<Token>> Value=>default!;}}";
  var fc=Input([fake]);using var fm=new MemoryStream();var fe=fc.Emit(fm);fe.Success.ShouldBeTrue();fe.Diagnostics.Where(d=>d.Severity>=DiagnosticSeverity.Warning).ShouldAllMatch(d=>d.Id.ShouldBe("CS0436"));foreach(bool pe in new[]{false,true}){var(_,run)=Generate(Input(pe?[Registration("global::Fake.Owner","Default"),Healthy]:[fake,Registration("global::Fake.Owner","Default"),Healthy],pe?Refs.Append(MetadataReference.CreateFromImage(fm.ToArray())):Refs));run.Diagnostics.ShouldNotBeEmpty();run.Diagnostics.ShouldAllMatch(d=>d.Id.ShouldBe("CXMLG002"));}
 }
 [Test]
 public void Unused_item_leaves_do_not_change_whole_healthy_generated_bytes()
 {
  foreach(string mode in new[]{"Default","Metadata"}){string root=Registration("Healthy",mode)+"public class Healthy{public int Value{get;set;}public global::System.Collections.Immutable.ImmutableArray<int> Known{get;set;}public global::System.Collections.Immutable.ImmutableArray<int>? Maybe{get;set;}}";var(a,ar)=Generate(Input([root]));var(b,br)=Generate(Input([root,"public class Outer<T>{public struct Value<U>:System.Collections.Generic.IEnumerable<U>{public System.Collections.Generic.IEnumerator<U> GetEnumerator()=>throw new System.Exception();System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator()=>GetEnumerator();}}public class Unused{public global::System.Collections.Generic.List<Outer<int>.Value<string>>[]? Value{get;set;}public global::System.Collections.Generic.Dictionary<string,Outer<int>.Value<string>?>? Maybe{get;set;}}"]));ar.Diagnostics.ShouldBeEmpty();br.Diagnostics.ShouldBeEmpty();br.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString().ShouldBe(ar.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString());Emit(a);Emit(b);}
 }
}
