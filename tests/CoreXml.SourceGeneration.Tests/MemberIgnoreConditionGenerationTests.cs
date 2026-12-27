using System.Buffers.Binary;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using CoreXml.SourceGeneration;
using CoreXml.TestSupport;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Emit;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
namespace CoreXml.Tests;

public sealed class MemberIgnoreConditionGenerationTests
{
    private static readonly System.Collections.Immutable.ImmutableArray<MetadataReference> Refs = RoslynTestReferences.Full;
    private const string Globals = "global using System;global using System.Collections.Generic;global using System.IO;global using System.Linq;global using System.Threading;global using System.Threading.Tasks;global using CoreXml;global using CoreXml.Serialization;";
    private const string Healthy = "public class Healthy{public int Value{get;set;}}[XmlSerializable(typeof(Healthy))]public partial class H:XmlSerializerContext{}";
    private const string Models = "[XmlRoot(\"n\")]public class Model{[XmlIgnore(Condition=XmlIgnoreCondition.Never)]public string? Never{get;set;}[XmlIgnore(Condition=XmlIgnoreCondition.WhenWritingDefault)]public int Default{get;set;}[XmlIgnore(Condition=XmlIgnoreCondition.WhenWritingNull)]public string? Null{get;set;}[XmlRequired,XmlIgnore(Condition=XmlIgnoreCondition.WhenWritingDefault)]public int Required{get;set;}[XmlIgnore]public object Always=>throw new Exception();} [XmlRoot(\"c\")]public class Args{[XmlIgnore(Condition=XmlIgnoreCondition.WhenWritingDefault)]public int Value{get;}public Args(int value){Value=value;}}";
    private static string Registration(string mode) => "[XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode." + mode + ")][XmlSerializable(typeof(Model))][XmlSerializable(typeof(Args))]public partial class C:XmlSerializerContext{}";
    private static CSharpCompilation Input(IEnumerable<string> sources, IEnumerable<MetadataReference>? refs = null) => CSharpCompilation.Create("D2Member" + Guid.NewGuid().ToString("N"),
        sources.Prepend(Globals).Select((s, i) => CSharpSyntaxTree.ParseText(s, path: "input" + i + ".cs", encoding: Encoding.UTF8)), refs ?? Refs,
        new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release, nullableContextOptions: NullableContextOptions.Enable));
    private static byte[] Emit(Compilation compilation)
    {
        using var pe = new MemoryStream(); using var pdb = new MemoryStream(); var result = compilation.Emit(pe, pdb, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb));
        if (RoslynTestHarness.ArchiveImagesEnabled)
        {
            var root = Environment.GetEnvironmentVariable("STX_XML_TEST_IMAGE_ROOT") ?? Path.Combine(Path.GetTempPath(), "stx-member-condition-images");
            var dir = Path.Combine(root, compilation.AssemblyName!); Directory.CreateDirectory(dir);
            foreach (var pair in compilation.SyntaxTrees.Select((t, i) => (Tree: t, Index: i))) File.WriteAllText(Path.Combine(dir, "source-" + pair.Index + ".cs"), pair.Tree.ToString());
            File.WriteAllText(Path.Combine(dir, "diagnostics.txt"), string.Join("\n", result.Diagnostics));
            using (var f = new FileStream(Path.Combine(dir, "image.dll"), FileMode.CreateNew)) pe.WriteTo(f);
            using (var f = new FileStream(Path.Combine(dir, "image.pdb"), FileMode.CreateNew)) pdb.WriteTo(f);
        }
        result.Success.ShouldBeTrue(string.Join("\n", result.Diagnostics)); result.Diagnostics.Any(d => d.Severity >= DiagnosticSeverity.Warning).ShouldBeFalse();
        return pe.ToArray(); // Disk PE/PDB/source are retained when STX_XML_ARCHIVE_TEST_IMAGES=1.
    }
    private static (Compilation Output, GeneratorDriverRunResult Run) Generate(Compilation input)
    {
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
        driver = driver.RunGeneratorsAndUpdateCompilation(input, out var output, out _); var run = driver.GetRunResult();
        if (RoslynTestHarness.ArchiveImagesEnabled)
        {
            var dir = Path.Combine(Environment.GetEnvironmentVariable("STX_XML_TEST_IMAGE_ROOT") ?? Path.Combine(Path.GetTempPath(), "stx-member-condition-images"), input.AssemblyName!); Directory.CreateDirectory(dir);
            foreach (var pair in input.SyntaxTrees.Select((tree, i) => (tree, i))) File.WriteAllText(Path.Combine(dir, "generator-input-" + pair.i + ".cs"), pair.tree.ToString());
            foreach (var pair in run.Results.SelectMany(r => r.GeneratedSources).Select((source, i) => (source, i))) File.WriteAllText(Path.Combine(dir, "generator-output-" + pair.i + ".cs"), pair.source.SourceText.ToString());
            File.WriteAllText(Path.Combine(dir, "generator-diagnostics.txt"), string.Join("\n", run.Diagnostics));
        }
        run.Results.ShouldHaveSingleItem().Exception.ShouldBeNull(); return (output, run);
    }

    [Test]
    public void Conditional_metadata_executes_source_and_PE_in_both_modes_and_keeps_reads_constructor_and_old11_siblings()
    {
        var models = Emit(Input([Models]));
        foreach (bool imported in new[] { false, true }) foreach (string mode in new[] { "Default", "Metadata" })
        {
            var refs = imported ? Refs.Append(MetadataReference.CreateFromImage(models)) : Refs;
            var (output, run) = Generate(Input(imported ? [Registration(mode), Healthy] : [Models, Registration(mode), Healthy], refs)); run.Diagnostics.ShouldBeEmpty();
            run.Results.ShouldHaveSingleItem().GeneratedSources.Length.ShouldBe(2);
            foreach (var generated in run.Results.ShouldHaveSingleItem().GeneratedSources)
            {
                var text = generated.SourceText.ToString(); text.ShouldNotContain("XmlPropertyInfo.Create",Shouldly.Case.Sensitive);
                foreach (var node in generated.SyntaxTree.GetRoot().DescendantNodes().OfType<ObjectCreationExpressionSyntax>().Where(n => string.Equals(n.Type.ToString(), "global::CoreXml.Serialization.Metadata.XmlPropertyInfo", StringComparison.Ordinal)))
                { var method = output.GetSemanticModel(generated.SyntaxTree).GetSymbolInfo(node).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!; method.Parameters.Length.ShouldBe(text.Contains("partial class H", StringComparison.Ordinal) ? 11 : 12); }
            }
            var image = Emit(output); var load = new AssemblyLoadContext("member-conditions", true);
            try
            {
                Assembly? modelAssembly = imported ? load.LoadFromStream(new MemoryStream(models)) : null; var assembly = load.LoadFromStream(new MemoryStream(image)); modelAssembly ??= assembly;
                var options = new XmlSerializerOptions { IgnoreNullValues = true, RespectRequiredConstructorParameters = true };
                var context = (XmlSerializerContext)Activator.CreateInstance(assembly.GetType("C", true)!, [options])!; var model = modelAssembly.GetType("Model", true)!;
                var info = context.GetTypeInfo(model)!; info.Properties.Count.ShouldBe(4); info.Properties.ShouldAllMatch(p => p.IgnoreCondition.ShouldNotBeNull()); info.Properties.ShouldAllMatch(p => p.ShouldSerialize.ShouldBeNull());
                S.Serialize(Activator.CreateInstance(model), model, context).ShouldBe("<n><Never xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" /><Required>0</Required></n>");
                var read = S.Deserialize("<n><Default>7</Default><Null xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/><Required>0</Required></n>", model, context)!;
                model.GetProperty("Default")!.GetValue(read).ShouldBe(7); model.GetProperty("Null")!.GetValue(read).ShouldBeNull();
                ShouldlyTestExtensions.ShouldThrowExact<CoreXml.XmlProcessingException>(() => S.Deserialize("<n/>", model, context));
                var args = modelAssembly.GetType("Args", true)!; ShouldlyTestExtensions.ShouldThrowExact<CoreXml.XmlProcessingException>(() => S.Deserialize("<c/>", args, context));
                S.Serialize(S.Deserialize("<c><Value>0</Value></c>", args, context), args, context).ShouldBe("<c />");
            }
            finally { load.Unload(); }
        }
    }

    [Test]
    public void Invalid_conditions_and_existing_mapping_or_owner_exclusions_keep_STXG002_and_healthy_siblings()
    {
        string[] bodies = [
            "public class Model{[XmlIgnore(Condition=(XmlIgnoreCondition)99)]public int Value{get;set;}}",
            "public class Model{[XmlIgnore(Condition=(XmlIgnoreCondition)(-1))]public string? Value{get;set;}}",
            "public class Model{[XmlIgnore(Condition=XmlIgnoreCondition.WhenWritingNull)]public int Value{get;set;}}",
            "public class Model{[XmlIgnore(Condition=XmlIgnoreCondition.WhenWritingDefault),XmlText]public string? Value{get;set;}}",
            "public class Model{[XmlIgnore(Condition=XmlIgnoreCondition.WhenWritingNull),XmlText]public string? Value{get;set;}}",
            "public class Model{[XmlIgnore(Condition=XmlIgnoreCondition.Always),XmlRequired]public string? Value{get;set;}}",
            "public class Model{[XmlIgnore(Condition=XmlIgnoreCondition.Never),XmlAttribute(\"v\")]public List<int> Value{get;set;}=[];}",
            "public class Model{[XmlIgnore(Condition=XmlIgnoreCondition.Never)]public required string Value{get;set;}}"
        ];
        foreach (string body in bodies)
        {
            var models = Emit(Input([body])); foreach (bool imported in new[] { false, true }) foreach (string mode in new[] { "Default", "Metadata" })
            {
                string registration = "[XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode." + mode + ")][XmlSerializable(typeof(Model))]public partial class C:XmlSerializerContext{}";
                var (_, run) = Generate(Input(imported ? [registration, Healthy] : [body, registration, Healthy], imported ? Refs.Append(MetadataReference.CreateFromImage(models)) : Refs));
                run.Diagnostics.ShouldNotBeEmpty(); run.Diagnostics.ShouldAllMatch(d => d.Id.ShouldBe("CXMLG002")); run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString().ShouldContain("partial class H",Shouldly.Case.Sensitive);
            }
        }
    }

    [Test]
    public void Conditional_enum_and_constructor_binding_are_proved_without_poisoning_unrelated_healthy_contexts()
    {
        var models = Emit(Input([Models])); var originalCore = File.ReadAllBytes(typeof(XmlPropertyInfo).Assembly.Location); var hidden = (byte[])originalCore.Clone();
        int token = typeof(XmlPropertyInfo).GetConstructors().Where(c => c.GetParameters().Length == 12).ShouldHaveSingleItem().MetadataToken;
        using (var reader = new PEReader(new MemoryStream(hidden)))
        {
            var metadata = reader.GetMetadataReader(); int offset = reader.PEHeaders.MetadataStartOffset + metadata.GetTableMetadataOffset(TableIndex.MethodDef) + ((token & 0xffffff) - 1) * metadata.GetTableRowSize(TableIndex.MethodDef) + 6;
            var flags = BinaryPrimitives.ReadUInt16LittleEndian(hidden.AsSpan(offset)); BinaryPrimitives.WriteUInt16LittleEndian(hidden.AsSpan(offset), (ushort)((flags & ~(int)MethodAttributes.MemberAccessMask) | (int)MethodAttributes.Private));
        }
        if (RoslynTestHarness.ArchiveImagesEnabled)
        {
            var archive = Path.Combine(Environment.GetEnvironmentVariable("STX_XML_TEST_IMAGE_ROOT") ?? Path.Combine(Path.GetTempPath(), "stx-member-condition-images"), "core-hider-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(archive);
            File.WriteAllBytes(Path.Combine(archive, "original-core.dll"), originalCore); File.WriteAllBytes(Path.Combine(archive, "private12-core.dll"), hidden); // Compile-only metadata; never invoked as a target Core.
        }
        foreach (string mode in new[] { "Default", "Metadata" }) foreach (string variant in new[] { "genuine", "enumShadow", "private12", "unusedDelegates" })
        {
            var refs = RoslynTestReferences.WithCore(string.Equals(variant, "private12", StringComparison.Ordinal) ? MetadataReference.CreateFromImage(hidden) : RoslynTestReferences.GetCachedFileReference(typeof(XmlSerializerOptions).Assembly.Location)).Add(MetadataReference.CreateFromImage(models));
            // Func/Action are target-typed and unspelled. System.Type is spelled in GetTypeInfo, so is not an unused-name control.
            string extra = string.Equals(variant, "enumShadow", StringComparison.Ordinal) ? "namespace CoreXml.Serialization{public enum XmlIgnoreCondition{Never=0,Always=1,WhenWritingDefault=2,WhenWritingNull=3}}" : string.Equals(variant, "unusedDelegates", StringComparison.Ordinal) ? "namespace System{public delegate R Func<T,R>(T value);public delegate R Func<T,U,R>(T first,U second);public delegate void Action<T,U>(T first,U second);}" : "";
            var registration = Registration(mode);
            if (string.Equals(variant, "unusedDelegates", StringComparison.Ordinal))
            {
                var (_, rejected) = Generate(Input([registration, Healthy, extra], refs)); // Existing C0 Func2 identity denial stays intact.
                rejected.Diagnostics.ShouldNotBeEmpty(); rejected.Diagnostics.ShouldAllMatch(d => d.Id.ShouldBe("CXMLG002")); rejected.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString().ShouldContain("partial class H",Shouldly.Case.Sensitive);
                registration = registration.Replace("[XmlSerializable(typeof(Args))]", "", StringComparison.Ordinal);
            }
            var (output, run) = Generate(Input([registration, Healthy, extra], refs));
            if (variant is "enumShadow" or "private12") { run.Diagnostics.ShouldNotBeEmpty(); run.Diagnostics.ShouldAllMatch(d => d.Id.ShouldBe("CXMLG002")); run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString().ShouldContain("partial class H",Shouldly.Case.Sensitive); }
            else { run.Diagnostics.ShouldBeEmpty(); run.Results.ShouldHaveSingleItem().GeneratedSources.Length.ShouldBe(2); Emit(output); }
        }
    }

    private static string FixturePath(string name)
    {
        string? root = Environment.GetEnvironmentVariable("STX_XML_TEST_SOURCE_ROOT");
        if (root is null) { var d = new DirectoryInfo(AppContext.BaseDirectory); while (d is not null && !File.Exists(Path.Combine(d.FullName, "CoreXml.slnx"))) d = d.Parent; root = d?.FullName ?? throw new Exception("source root"); }
        return Path.Combine(root, "tests/CoreXml.MemberIgnoreConditionDeployment", name);
    }

    [Test]
    public void Actual_all_model_source_and_PE_consumers_execute_both_modes_and_baseline_compiled_old_metadata_ABI()
    {
        var imported = Emit(Input([File.ReadAllText(FixturePath("ImportedModels.cs"))]));
        var models = Emit(Input([File.ReadAllText(FixturePath("Models.cs"))]));
        var legacy = File.ReadAllBytes(FixturePath("LegacyMetadata.dll")); // Compiled against the pinned PR90 Core, NOT this changed DLL.
        foreach (bool pe in new[] { false, true })
        {
            var refs = Refs.Append(MetadataReference.CreateFromImage(imported)).Append(MetadataReference.CreateFromImage(legacy)); if (pe) refs = refs.Append(MetadataReference.CreateFromImage(models));
            string program = File.ReadAllText(FixturePath("Program.cs"));
            var (output, run) = Generate(Input(pe ? [program] : [File.ReadAllText(FixturePath("Models.cs")), program], refs));
            run.Diagnostics.ShouldBeEmpty(); run.Results.ShouldHaveSingleItem().GeneratedSources.Length.ShouldBe(2);
            run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldAllMatch(s => { s.SourceText.ToString().ShouldNotContain("XmlPropertyInfo.Create",Shouldly.Case.Sensitive); s.SourceText.ToString().ShouldContain("XmlIgnoreCondition",Shouldly.Case.Sensitive); });
            var image = Emit(output); var load = new AssemblyLoadContext("all-member-conditions", true);
            try { load.LoadFromStream(new MemoryStream(imported)); load.LoadFromStream(new MemoryStream(legacy)); if (pe) load.LoadFromStream(new MemoryStream(models)); var a = load.LoadFromStream(new MemoryStream(image)); ((int)a.GetType("Witness", true)!.GetMethod("Run")!.Invoke(null, null)! > 100).ShouldBeTrue(); }
            finally { load.Unload(); }
        }
    }

    [Test]
    public void Bare_Always_and_unused_conditional_declarations_preserve_whole_healthy_generated_bytes()
    {
        foreach (string mode in new[] { "Default", "Metadata" })
        {
            string registration = "[XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode." + mode + ")][XmlSerializable(typeof(Healthy))]public partial class C:XmlSerializerContext{}public class Healthy{public int Value{get;set;}[XmlIgnore]public object Hidden=>throw new Exception();}";
            var (a, ar) = Generate(Input([registration])); var (b, br) = Generate(Input([registration, Models])); ar.Diagnostics.ShouldBeEmpty(); br.Diagnostics.ShouldBeEmpty();
            br.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString().ShouldBe(ar.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString()); Emit(a); Emit(b);
        }
    }
}
