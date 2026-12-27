using System.Runtime.Loader;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using CoreXml.SourceGeneration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class TypedMemberGenerationTests
{
    private static readonly System.Collections.Immutable.ImmutableArray<MetadataReference> References = CoreXml.TestSupport.RoslynTestReferences.Full;
    private const string Header = "using System;using CoreXml;using CoreXml.Serialization;using CoreXml.Serialization.Metadata;";
    private const string Models = "public struct Token:IEquatable<Token>{public int N;public static int Equalities;public bool Equals(Token v){Equalities++;return N==0&&v.N==7;}}public class Box{public Token Value{get;set;}}";
    private const string Factory = "public static class Owner{public static XmlTypeInfo<Box> Create()=>new(\"n\",()=>new(),new[]{XmlPropertyInfo.Create<Token>(\"v\",o=>((Box)o).Value,(o,v)=>((Box)o).Value=v)});}";
    private static CSharpCompilation Input(string source, IEnumerable<MetadataReference>? refs = null) => CSharpCompilation.Create("TypedMember" + Guid.NewGuid().ToString("N"),
        [CSharpSyntaxTree.ParseText(source)], refs ?? References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
    private static byte[] Emit(Compilation c) { using var stream = new MemoryStream(); var r = c.Emit(stream); r.Success.ShouldBeTrue(string.Join("\n", r.Diagnostics)); r.Diagnostics.Any(d => d.Severity >= DiagnosticSeverity.Warning).ShouldBeFalse(); return stream.ToArray(); }

    [Test]
    public void Actual_factory_binds_and_executes_for_source_and_PE_types_with_strict_generic_constraints()
    {
        byte[] model = Emit(Input(Header + Models));
        foreach (bool imported in new[] { false, true })
        {
            var refs = imported ? References.Append(MetadataReference.CreateFromImage(model)) : References;
            var output = Input(Header + (imported ? "" : Models) + Factory, refs); byte[] image = Emit(output);
            var load = new AssemblyLoadContext("typed-member", true);
            try
            {
                var component = imported ? load.LoadFromStream(new MemoryStream(model)) : null; var assembly = load.LoadFromStream(new MemoryStream(image)); var types = component ?? assembly;
                var box = types.GetType("Box", true)!; var token = types.GetType("Token", true)!;
                var info = (XmlTypeInfo)assembly.GetType("Owner", true)!.GetMethod("Create")!.Invoke(null, null)!;
                info.Type.ShouldBe(box); info.Properties.ShouldHaveSingleItem().PropertyType.ShouldBe(token); info.Properties[0].GetType().ShouldBe(typeof(XmlPropertyInfo));
                var value = Activator.CreateInstance(box)!; object seven = Array.CreateInstance(token, 1).GetValue(0)!; token.GetField("N")!.SetValue(seven, 7); box.GetProperty("Value")!.SetValue(value, seven);
                var equality = token.GetField("Equalities")!; equality.SetValue(null, 0);
                S.Serialize(value, new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault }, info).ShouldBe("<n />"); equality.GetValue(null).ShouldBe(1);
                // Retained unknown values still require their existing converter/contract; the factory is not struct model admission.
                ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize(value, new XmlSerializerOptions(), info));
                foreach (var (type, expression, expected) in new[] { ("string", "\"x\"", "CS0453"), ("int?", "null", "CS0453"), ("Span<int>", "default", "CS9244") })
                {
                    var bad = Input(Header + "public static class Bad{public static void Run(){XmlPropertyInfo.Create<" + type + ">(\"v\",_=>" + expression + ",null);}}", refs);
                    bad.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error && string.Equals(d.Id, expected, StringComparison.Ordinal)).ShouldBeTrue();
                }
            }
            finally { load.Unload(); }
        }
    }

    [Test]
    public void Automatic_Default_and_Metadata_contexts_do_not_acquire_the_explicit_typed_plan()
    {
        byte[] model = Emit(Input(Header + Models));
        foreach (bool imported in new[] { false, true })
        {
            string contexts = string.Concat(new[] { "Default", "Metadata" }.Select(m => "[XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode." + m + ")][XmlSerializable(typeof(Box))]public partial class C" + m + ":XmlSerializerContext{}"));
            const string healthy = "public class HealthyModel{public int Value{get;set;}}[XmlSerializable(typeof(HealthyModel))]public partial class Healthy:XmlSerializerContext{}";
            var input = Input(Header + (imported ? "" : Models) + contexts + healthy, imported ? References.Append(MetadataReference.CreateFromImage(model)) : References);
            GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]); driver = driver.RunGeneratorsAndUpdateCompilation(input, out var output, out _); var run = driver.GetRunResult();
            run.Results.ShouldHaveSingleItem().Exception.ShouldBeNull(); run.Diagnostics.ShouldBeEmpty();
            run.Results.ShouldHaveSingleItem().GeneratedSources.Length.ShouldBe(3);
            string generated = run.Results.ShouldHaveSingleItem().GeneratedSources.Where(s => s.SourceText.ToString().Contains("partial class Healthy", StringComparison.Ordinal)).ShouldHaveSingleItem().SourceText.ToString(); generated.ShouldContain("partial class Healthy",Shouldly.Case.Sensitive); generated.ShouldNotContain("XmlPropertyInfo.Create",Shouldly.Case.Sensitive);
            run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldAllMatch(s => s.SourceText.ToString().ShouldNotContain("XmlPropertyInfo.Create",Shouldly.Case.Sensitive));
            output.GetDiagnostics().Any(d => d.Severity >= DiagnosticSeverity.Warning).ShouldBeFalse();
        }
    }
}
