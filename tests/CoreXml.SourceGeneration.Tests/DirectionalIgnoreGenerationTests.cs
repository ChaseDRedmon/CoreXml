using System.Buffers.Binary;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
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

public sealed class DirectionalIgnoreGenerationTests
{
    private static readonly string Core = typeof(XmlPropertyInfo).Assembly.Location;
    private static readonly System.Collections.Immutable.ImmutableArray<MetadataReference> Refs = RoslynTestReferences.Full;
    private const string Globals = "global using System;global using System.Collections.Generic;global using System.IO;global using System.Linq;global using System.Threading;global using System.Threading.Tasks;global using CoreXml;global using CoreXml.Serialization;";
    private const string Healthy = "public class Healthy{public int Value{get;set;}}[XmlSerializable(typeof(Healthy))]public partial class H:XmlSerializerContext{}";
    private static readonly string[] Names = ["Never", "Always", "WhenWritingDefault", "WhenWritingNull", "WhenWriting", "WhenReading"];
    private static readonly JsonSerializerOptions s_indentedJson = new() { WriteIndented = true };
    private static string Registration(string mode, string settings = "") =>
        "[XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode." + mode + settings + ")][XmlSerializable(typeof(Model))]public partial class C:XmlSerializerContext{}";

    [Test]
    public void Exact_reclassified_original_inputs_execute_source_and_separate_PE_in_Default_and_Metadata()
    {
        // These are the two exact old CXMLG002 body strings, not rewritten equivalents.
        string[] bodies = [
            "public class Model{[XmlIgnore(Condition=(XmlIgnoreCondition)4)]public string? Value{get;set;}}",
            "public class Model{[XmlIgnore(Condition=(XmlIgnoreCondition)5)]public string? Value{get;set;}}"
        ];
        for (int direction = 0; direction < bodies.Length; direction++)
        {
            string body = bodies[direction]; EmittedImage modelImage = Emit(Input([body]));
            foreach (bool imported in new[] { false, true }) foreach (string mode in new[] { "Default", "Metadata" })
            {
                var references = imported ? Refs.Append(modelImage.ToReference()) : Refs;
                var (output, run) = Generate(Input(imported ? [Registration(mode), Healthy] : [body, Registration(mode), Healthy], references));
                run.Diagnostics.ShouldBeEmpty(); run.Results.ShouldHaveSingleItem().GeneratedSources.Length.ShouldBe(2);
                AssertGenuineDomain(output, run);
                var source = run.Results.ShouldHaveSingleItem().GeneratedSources.Where(s => s.SourceText.ToString().Contains("partial class C", StringComparison.Ordinal)).ShouldHaveSingleItem();
                source.SourceText.ToString().ShouldContain("global::CoreXml.Serialization.XmlIgnoreCondition." + (direction == 0 ? "WhenWriting" : "WhenReading"),Shouldly.Case.Sensitive);
                AssertConditionalLiterals(output, source.SyntaxTree, direction == 0 ? "WhenWriting" : "WhenReading");
                EmittedImage image = Emit(output); var load = new AssemblyLoadContext("directional-original-inputs", true);
                try
                {
                    Assembly? models = imported ? Load(load, modelImage) : null; var assembly = Load(load, image); models ??= assembly;
                    Type model = models.GetType("Model", true)!; var value = Activator.CreateInstance(model)!; model.GetProperty("Value")!.SetValue(value, "wire");
                    var options = new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull };
                    var context = (XmlSerializerContext)Activator.CreateInstance(assembly.GetType("C", true)!, [options])!;
                    var definition = context.GetTypeInfo(model)!;
                    definition.Properties.ShouldHaveSingleItem().IgnoreCondition.ShouldBe(direction == 0 ? XmlIgnoreCondition.WhenWriting : XmlIgnoreCondition.WhenReading);
                    // Literal expected output and read-first input are independent; a roundtrip cannot hide paired defects.
                    string expected = direction == 0 ? "<Model />" : "<Model><Value>wire</Value></Model>";
                    WriterRoutes(model, value, options, definition, context, expected);
                    var read = S.Deserialize("<Model><Value>read-first</Value></Model>", model, context)!;
                    model.GetProperty("Value")!.GetValue(read).ShouldBe(direction == 0 ? "read-first" : null);
                    typeof(DirectionalIgnoreGenerationTests).GetMethod(nameof(CheckReadRoutes), BindingFlags.Static | BindingFlags.NonPublic)!.MakeGenericMethod(model)
                        .Invoke(null, [options, definition, context, direction == 0 ? "read-first" : null]);
                    if (direction == 1) S.Deserialize("<Model><Value><not-a-string/></Value></Model>", model, context).ShouldNotBeNull();
                }
                finally { load.Unload(); }
            }
        }
    }

    [Test]
    public void Excluded_Text_required_all_creator_slots_and_old_admission_still_report_STXG002_with_healthy_siblings()
    {
        string[] bodies = [
            "public class Model{[XmlText,XmlIgnore(Condition=XmlIgnoreCondition.WhenWriting)]public string? Value{get;set;}}",
            "public class Model{[XmlText,XmlIgnore(Condition=XmlIgnoreCondition.WhenReading)]public string? Value{get;set;}}",
            "public class Model{[XmlRequired,XmlIgnore(Condition=XmlIgnoreCondition.WhenReading)]public int Value{get;set;}}",
            "public class Model(int value){[XmlIgnore(Condition=XmlIgnoreCondition.WhenReading)]public int Value{get;}=value;}",
            "public class Model(int value=7){[XmlIgnore(Condition=XmlIgnoreCondition.WhenReading)]public int Value{get;}=value;}",
            "public class Model(int id){public int Id{get;}=id;[XmlIgnore(Condition=XmlIgnoreCondition.WhenReading)]public int Value{get;init;}}",
            "public class Model(int id=7){public int Id{get;}=id;[XmlIgnore(Condition=XmlIgnoreCondition.WhenReading)]public int Value{get;init;}}",
            "public class Model(int id){public int Id{get;}=id;[XmlIgnore(Condition=XmlIgnoreCondition.WhenReading)]public required string? Value{get;init;}}",
            "public class Model(int id){public int Id{get;}=id;[XmlIgnore(Condition=XmlIgnoreCondition.WhenReading)]public required string? Value{get;set;}}",
            "public class Model{[XmlAttribute(\"v\"),XmlIgnore(Condition=XmlIgnoreCondition.WhenWriting)]public List<int> Value{get;set;}=[];}",
            "public class Model{[XmlAttribute(\"v\"),XmlIgnore(Condition=XmlIgnoreCondition.WhenReading)]public List<int> Value{get;set;}=[];}",
            "public class Model{[XmlIgnore(Condition=XmlIgnoreCondition.WhenWriting)]public global::System.IO.TextReader? Value{get;set;}}",
            "public class Model{[XmlIgnore(Condition=XmlIgnoreCondition.WhenReading)]public global::System.IO.TextReader? Value{get;set;}}",
            "public class Model{[XmlElement(\"v\"),XmlAttribute(\"v\"),XmlIgnore(Condition=XmlIgnoreCondition.WhenReading)]public int Value{get;set;}}"
        ];
        foreach (string body in bodies)
        {
            EmittedImage models = Emit(Input([body]));
            foreach (bool imported in new[] { false, true }) foreach (string mode in new[] { "Default", "Metadata" })
            {
                var (_, run) = Generate(Input(imported ? [Registration(mode), Healthy] : [body, Registration(mode), Healthy],
                    imported ? Refs.Append(models.ToReference()) : Refs));
                AssertRejected(run, "CXMLG002");
            }
        }
    }

    [Test]
    public void Genuine_Core_six_field_binding_rejects_each_bad_value_visibility_static_const_and_type_without_poisoning_healthy_contexts()
    {
        const string body = "public class Model{[XmlIgnore(Condition=(XmlIgnoreCondition)4)]public int Value{get;set;}}";
        EmittedImage models = Emit(Input([body]));
        // Compile-only altered copies of the actual Core. No counterfeit enum-shadow is treated as a genuine domain.
        foreach (string field in Names) foreach (string mutation in new[] { "value", "private", "instance", "nonconst" })
        {
            MetadataReference altered = MutateCore(field, mutation);
            foreach (bool imported in new[] { false, true }) foreach (string mode in new[] { "Default", "Metadata" })
            {
                var references = RoslynTestReferences.WithCore(altered);
                if (imported) references = references.Add(models.ToReference());
                var (_, run) = Generate(Input(imported ? [Registration(mode), Healthy] : [body, Registration(mode), Healthy], references));
                AssertRejected(run, "CXMLG002");
            }
        }
        // Enum literal signatures share one blob; replacing its declared type changes all six, not just spelling/values.
        MetadataReference wrongType = MutateCore("WhenWriting", "type");
        foreach (bool imported in new[] { false, true }) foreach (string mode in new[] { "Default", "Metadata" })
        {
            var references = RoslynTestReferences.WithCore(wrongType);
            if (imported) references = references.Add(models.ToReference());
            var (_, run) = Generate(Input(imported ? [Registration(mode), Healthy] : [body, Registration(mode), Healthy], references));
            AssertRejected(run, "CXMLG002");
        }
    }

    [Test]
    public void Genuine_all_six_identities_global_literals_and_unsupported_modes_keep_selected_binding_scope()
    {
        const string body = "public class Model{[XmlIgnore(Condition=XmlIgnoreCondition.Never)]public string? A{get;set;}[XmlIgnore(Condition=XmlIgnoreCondition.WhenWritingDefault)]public int B{get;set;}[XmlIgnore(Condition=XmlIgnoreCondition.WhenWritingNull)]public string? C{get;set;}[XmlIgnore(Condition=XmlIgnoreCondition.WhenWriting)]public int D{get;set;}[XmlIgnore(Condition=XmlIgnoreCondition.WhenReading)]public string? E{get;set;}[XmlIgnore]public object Hidden=>throw new Exception();}";
        EmittedImage models = Emit(Input([body]));
        foreach (bool imported in new[] { false, true }) foreach (string mode in new[] { "Default", "Metadata" })
        {
            foreach (string global in new[] { "Never", "WhenWritingDefault", "WhenWritingNull" })
            {
                var (output, run) = Generate(Input(imported ? [Registration(mode, ",DefaultIgnoreCondition=XmlIgnoreCondition." + global), Healthy] : [body, Registration(mode, ",DefaultIgnoreCondition=XmlIgnoreCondition." + global), Healthy],
                    imported ? Refs.Append(models.ToReference()) : Refs));
                run.Diagnostics.ShouldBeEmpty(); AssertGenuineDomain(output, run);
                var source = run.Results.ShouldHaveSingleItem().GeneratedSources.Where(s => s.SourceText.ToString().Contains("partial class C", StringComparison.Ordinal)).ShouldHaveSingleItem();
                AssertConditionalLiterals(output, source.SyntaxTree, "Never", "WhenWritingDefault", "WhenWritingNull", "WhenWriting", "WhenReading");
                source.SourceText.ToString().ShouldContain("DefaultIgnoreCondition = global::CoreXml.Serialization.XmlIgnoreCondition." + global,Shouldly.Case.Sensitive);
                source.SourceText.ToString().ShouldNotContain("o).Hidden",Shouldly.Case.Sensitive); Emit(output);
            }
            foreach (string global in new[] { "WhenWriting", "WhenReading" })
            {
                var (_, run) = Generate(Input(imported ? [Registration(mode, ",DefaultIgnoreCondition=XmlIgnoreCondition." + global), Healthy] : [body, Registration(mode, ",DefaultIgnoreCondition=XmlIgnoreCondition." + global), Healthy],
                    imported ? Refs.Append(models.ToReference()) : Refs));
                AssertRejected(run, "CXMLG005");
            }
        }
        foreach (bool imported in new[] { false, true })
        {
            var (_, run) = Generate(Input(imported ? [Registration("Serialization"), Healthy] : [body, Registration("Serialization"), Healthy],
                imported ? Refs.Append(models.ToReference()) : Refs));
            AssertRejected(run, "CXMLG004");
        }
    }

    [Test]
    public void Source_and_PE_generated_effects_actual_options_read_first_and_required_suffix_distinction_execute_in_both_modes()
    {
        const string body = """
            [XmlRoot("r")]public class Model:IXmlOnDeserializing,IXmlOnDeserialized{
              [XmlIgnore(Condition=XmlIgnoreCondition.WhenWriting)]public int Drop{get;set;}=7;
              [XmlIgnore(Condition=XmlIgnoreCondition.WhenReading)]public string? Skip{get;set;}="seed";
              public int Keep{get;set;}=8;
              [XmlIgnore]public int Before{get;private set;}[XmlIgnore]public int After{get;private set;}
              public void OnDeserializing(){Before++;}public void OnDeserialized(){After++;}
            }
            public class WritePlan(int id){
              [XmlIgnore(Condition=XmlIgnoreCondition.WhenWriting)]public int Id{get;}=id;
              [XmlIgnore(Condition=XmlIgnoreCondition.WhenWriting)]public int Init{get;init;}
              [XmlIgnore(Condition=XmlIgnoreCondition.WhenWriting)]public required string? Value{get;set;}
            }
            public class Args{
              [System.Diagnostics.CodeAnalysis.SetsRequiredMembers]public Args(int id=7){Id=id;value="seed";}
              public int Id{get;}private string? value;
              [XmlIgnore(Condition=XmlIgnoreCondition.WhenReading)]public required string? Value{get=>value;set{Sets++;this.value=value;}}
              [XmlIgnore]public int Sets{get;private set;}
            }
            """;
        // NoSets required-SET is source-only; the imported peer keeps Value whole-XML-required.
        string importedBody = body.Replace("public required string? Value{get;set;}", "[XmlRequired]public string? Value{get;set;}", StringComparison.Ordinal);
        EmittedImage models = Emit(Input([importedBody]));
        foreach (bool imported in new[] { false, true }) foreach (string mode in new[] { "Default", "Metadata" })
        {
            string registration = Registration(mode, ",DefaultIgnoreCondition=XmlIgnoreCondition.WhenWritingDefault")
                .Replace("[XmlSerializable(typeof(Model))]", "[XmlSerializable(typeof(Model))][XmlSerializable(typeof(Args))][XmlSerializable(typeof(WritePlan))]", StringComparison.Ordinal);
            var (output, run) = Generate(Input(imported ? [registration] : [body, registration], imported ? Refs.Append(models.ToReference()) : Refs));
            run.Diagnostics.ShouldBeEmpty(); EmittedImage image = Emit(output); var load = new AssemblyLoadContext("directional-producers", true);
            try
            {
                Assembly? modelAssembly = imported ? Load(load, models) : null; var assembly = Load(load, image); modelAssembly ??= assembly;
                Type model = modelAssembly.GetType("Model", true)!;
                var options = new XmlSerializerOptions { IgnoreNullValues = true, RespectNullableAnnotations = true, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
                var context = (XmlSerializerContext)Activator.CreateInstance(assembly.GetType("C", true)!, [options])!;
                var definition = context.GetTypeInfo(model)!;
                WriterRoutes(model, Activator.CreateInstance(model)!, options, definition, context, "<r><Skip>seed</Skip><Keep>8</Keep></r>");
                var read = S.Deserialize("<r><Drop>9</Drop><Skip><unmapped/></Skip><Keep>11</Keep></r>", model, context)!;
                model.GetProperty("Drop")!.GetValue(read).ShouldBe(9); model.GetProperty("Skip")!.GetValue(read).ShouldBe("seed"); model.GetProperty("Keep")!.GetValue(read).ShouldBe(11);
                model.GetProperty("Before")!.GetValue(read).ShouldBe(1); model.GetProperty("After")!.GetValue(read).ShouldBe(1);
                ShouldlyTestExtensions.ShouldThrowExact<CoreXml.XmlProcessingException>(() => S.Deserialize("<r><Skip/><Skip/></r>", model, context));
                ShouldlyTestExtensions.ShouldThrowExact<CoreXml.XmlProcessingException>(() => S.Deserialize("<r><Skip/><unknown/></r>", model, context));
                Type plan = modelAssembly.GetType("WritePlan", true)!; var planInfo = context.GetTypeInfo(plan)!;
                NUnit.Framework.Assert.That(planInfo.ConstructorParameters.Select(p => p.Name), Is.EqualTo(imported ? new[] { "Id", "Init" } : new[] { "Id", "Init", "Value" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
                planInfo.RequiredConstructorParameters.ShouldHaveSingleItem().Name.ShouldBe("Id");
                var written = S.Deserialize("<WritePlan><Id>9</Id><Init>5</Init><Value>kept</Value></WritePlan>", plan, context)!;
                plan.GetProperty("Id")!.GetValue(written).ShouldBe(9); plan.GetProperty("Init")!.GetValue(written).ShouldBe(5);
                plan.GetProperty("Value")!.GetValue(written).ShouldBe("kept");
                S.Serialize(written, plan, context).ShouldBe("<WritePlan><Value>kept</Value></WritePlan>");
                Type args = modelAssembly.GetType("Args", true)!; var argumentInfo = context.GetTypeInfo(args)!;
                argumentInfo.ConstructorParameters.ShouldHaveSingleItem().Name.ShouldBe("Id");
                var created = S.Deserialize("<Args><Value>ignored</Value></Args>", args, context)!;
                args.GetProperty("Id")!.GetValue(created).ShouldBe(7); args.GetProperty("Value")!.GetValue(created).ShouldBe("seed"); args.GetProperty("Sets")!.GetValue(created).ShouldBe(0);
            }
            finally { load.Unload(); }
        }
    }

    private static void CheckReadRoutes<T>(XmlSerializerOptions options, XmlTypeInfo definition, XmlSerializerContext context, object? expected) =>
        DirectionalIgnoreTests.AssertReadRoutes("<Model><Value>read-first</Value></Model>", options, definition, context,
            (T value) => typeof(T).GetProperty("Value")!.GetValue(value).ShouldBe(expected));

    private static void AssertRejected(GeneratorDriverRunResult run, string id)
    {
        run.Diagnostics.ShouldNotBeEmpty(); run.Diagnostics.ShouldAllMatch(d => d.Id.ShouldBe(id));
        run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString().ShouldContain("partial class H",Shouldly.Case.Sensitive);
    }
    private static void AssertGenuineDomain(Compilation output, GeneratorDriverRunResult run)
    {
        var core = output.GetAssemblyOrModuleSymbol(output.References.Where(r => string.Equals(r.Display, Core, StringComparison.Ordinal)).ShouldHaveSingleItem()).ShouldBeAssignableTo<IAssemblySymbol>()!;
        var domain = core.GetTypeByMetadataName("CoreXml.Serialization.XmlIgnoreCondition")!;
        domain.TypeKind.ShouldBe(TypeKind.Enum);
        var input = output.SyntaxTrees.First(t => t.ToString().Contains("partial class C", StringComparison.Ordinal) && !run.GeneratedTrees.Contains(t));
        int position = input.GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>().Single(c => string.Equals(c.Identifier.ValueText, "C", StringComparison.Ordinal)).OpenBraceToken.Span.End;
        var semantic = output.GetSemanticModel(input);
        for (int value = 0; value < Names.Length; value++)
        {
            var literal = SyntaxFactory.ParseExpression("global::CoreXml.Serialization.XmlIgnoreCondition." + Names[value]);
            var field = semantic.GetSpeculativeSymbolInfo(position, literal, SpeculativeBindingOption.BindAsExpression).Symbol.ShouldBeAssignableTo<IFieldSymbol>()!;
            SymbolEqualityComparer.Default.Equals(domain, field.ContainingType).ShouldBeTrue();
            SymbolEqualityComparer.Default.Equals(domain, field.Type).ShouldBeTrue();
            SymbolEqualityComparer.Default.Equals(core, field.ContainingAssembly).ShouldBeTrue();
            field.DeclaredAccessibility.ShouldBe(Accessibility.Public); field.IsStatic.ShouldBeTrue(); field.IsConst.ShouldBeTrue(); field.HasConstantValue.ShouldBeTrue();
            field.ConstantValue.ShouldBeOfType<int>().ShouldBe(value);
            SymbolEqualityComparer.Default.Equals(domain.GetMembers(Names[value]).ShouldHaveSingleItem(), field).ShouldBeTrue();
        }
    }
    private static void AssertConditionalLiterals(Compilation output, SyntaxTree tree, params string[] names)
    {
        var semantic = output.GetSemanticModel(tree);
        var literals = tree.GetRoot().DescendantNodes().OfType<MemberAccessExpressionSyntax>()
            .Where(n => string.Equals(n.Expression.ToString(), "global::CoreXml.Serialization.XmlIgnoreCondition", StringComparison.Ordinal)).ToArray();
        foreach (string name in names)
        {
            var selected = literals.Where(n => string.Equals(n.Name.Identifier.ValueText, name, StringComparison.Ordinal)).ToArray(); selected.ShouldNotBeEmpty();
            foreach (var literal in selected)
            {
                var field = semantic.GetSymbolInfo(literal).Symbol.ShouldBeAssignableTo<IFieldSymbol>()!;
                field.ContainingAssembly.Identity.Name.ShouldBe("CoreXml");
                field.ContainingType.ToDisplayString().ShouldBe("CoreXml.Serialization.XmlIgnoreCondition");
                SymbolEqualityComparer.Default.Equals(field.Type, field.ContainingType).ShouldBeTrue();
                field.ConstantValue.ShouldBeOfType<int>().ShouldBe(Array.IndexOf(Names, name));
            }
        }
        foreach (var node in tree.GetRoot().DescendantNodes().OfType<ObjectCreationExpressionSyntax>()
            .Where(n => string.Equals(n.Type.ToString(), "global::CoreXml.Serialization.Metadata.XmlPropertyInfo", StringComparison.Ordinal)))
            semantic.GetSymbolInfo(node).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!.Parameters.Length.ShouldBe(12);
    }
    private static MetadataReference MutateCore(string fieldName, string mutation)
    {
        bool archive = RoslynTestHarness.ArchiveImagesEnabled;
        string? dir = archive ? DirectoryFor("core-" + fieldName + "-" + mutation) : null;
        byte[] original = File.ReadAllBytes(Core); byte[] image = (byte[])original.Clone();
        string originalPdb = Path.ChangeExtension(Core, ".pdb");
        if (dir is not null)
        {
            File.WriteAllBytes(Path.Combine(dir, "original-core.dll"), original);
            File.Exists(originalPdb).ShouldBeTrue(); File.Copy(originalPdb, Path.Combine(dir, "original-core.pdb"));
        }
        using (var pe = new PEReader(new MemoryStream(image)))
        {
            var md = pe.GetMetadataReader(); int start = pe.PEHeaders.MetadataStartOffset;
            var type = md.TypeDefinitions.Where(h => string.Equals(md.GetString(md.GetTypeDefinition(h).Namespace), "CoreXml.Serialization", StringComparison.Ordinal) && string.Equals(md.GetString(md.GetTypeDefinition(h).Name), "XmlIgnoreCondition", StringComparison.Ordinal)).ShouldHaveSingleItem();
            var handle = md.GetTypeDefinition(type).GetFields().Where(h => string.Equals(md.GetString(md.GetFieldDefinition(h).Name), fieldName, StringComparison.Ordinal)).ShouldHaveSingleItem();
            var field = md.GetFieldDefinition(handle);
            if (string.Equals(mutation, "value", StringComparison.Ordinal))
            {
                var constant = md.GetConstant(field.GetDefaultValue()); constant.TypeCode.ShouldBe(ConstantTypeCode.Int32);
                var other = md.GetTypeDefinition(type).GetFields().Where(h => string.Equals(md.GetString(md.GetFieldDefinition(h).Name), string.Equals(fieldName, "Never", StringComparison.Ordinal) ? "WhenReading" : "Never", StringComparison.Ordinal)).ShouldHaveSingleItem();
                int replacement = MetadataTokens.GetHeapOffset(md.GetConstant(md.GetFieldDefinition(other).GetDefaultValue()).Value);
                int width = md.GetHeapSize(HeapIndex.Blob) > ushort.MaxValue ? 4 : 2;
                int offset = start + md.GetTableMetadataOffset(TableIndex.Constant) + MetadataTokens.GetRowNumber(field.GetDefaultValue()) * md.GetTableRowSize(TableIndex.Constant) - width;
                // Redirect just this Constant row; mutating a shared zero blob would also corrupt mode/default enums.
                if (width == 2) BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(offset), checked((ushort)replacement));
                else BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(offset), replacement);
            }
            else if (string.Equals(mutation, "type", StringComparison.Ordinal))
            {
                int blob = start + md.GetHeapMetadataOffset(HeapIndex.Blob) + MetadataTokens.GetHeapOffset(field.Signature);
                image[blob].ShouldBeInRange((byte)3,(byte)127); image[blob + 1].ShouldBe((byte)0x06); image[blob + 2].ShouldBe((byte)0x11);
                // A two-byte FIELD/I4 signature. The leftover old blob payload is unreachable, not consumed as signature.
                image[blob] = 2; image[blob + 1] = 0x06; image[blob + 2] = 0x08;
            }
            else
            {
                int offset = start + md.GetTableMetadataOffset(TableIndex.Field) + (MetadataTokens.GetRowNumber(handle) - 1) * md.GetTableRowSize(TableIndex.Field);
                var flags = (FieldAttributes)BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(offset));
                flags = mutation switch {
                    "private" => (flags & ~FieldAttributes.FieldAccessMask) | FieldAttributes.Private,
                    "instance" => flags & ~FieldAttributes.Static,
                    "nonconst" => flags & ~FieldAttributes.Literal,
                    _ => throw new ArgumentOutOfRangeException(nameof(mutation)) };
                BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(offset), (ushort)flags);
            }
        }
        if (dir is null)
            return MetadataReference.CreateFromImage(image);
        string path = Path.Combine(dir, "altered-core.dll"); File.WriteAllBytes(path, image);
        File.Copy(originalPdb, Path.ChangeExtension(path, ".pdb")); // Metadata-only mutation; retained original portable symbols, never target-loaded.
        File.WriteAllText(Path.Combine(dir, "mutation.txt"), fieldName + ":" + mutation + "\noriginal=" + Hash(Core) + "\naltered=" + Hash(path));
        return MetadataReference.CreateFromFile(path); // All altered bytes and symbols precede MetadataReference creation.
    }
    private static void WriterRoutes(Type model, object value, XmlSerializerOptions options, XmlTypeInfo definition, XmlSerializerContext context, string expected) =>
        typeof(SafeIndentedWritingTests).GetMethod(nameof(SafeIndentedWritingTests.AssertRoutes))!.MakeGenericMethod(model).Invoke(null, [value, options, definition, context, expected]);
    private static CSharpCompilation Input(IEnumerable<string> sources, IEnumerable<MetadataReference>? references = null) => CSharpCompilation.Create("Directional" + Guid.NewGuid().ToString("N"),
        sources.Prepend(Globals).Select((s, i) => CSharpSyntaxTree.ParseText(s, path: "input" + i + ".cs", encoding: Encoding.UTF8)), references ?? Refs,
        new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release, nullableContextOptions: NullableContextOptions.Enable));
    private static string DirectoryFor(string name)
    {
        string root = Environment.GetEnvironmentVariable("STX_XML_TEST_IMAGE_ROOT") ?? throw new InvalidOperationException("Set STX_XML_TEST_IMAGE_ROOT to a fresh exclusive artifact root.");
        string dir = Path.Combine(root, name + "-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir); return dir;
    }
    private readonly record struct EmittedImage(byte[] PeBytes, byte[] PdbBytes, string? Path)
    {
        public MetadataReference ToReference() =>
            Path is not null ? MetadataReference.CreateFromFile(Path) : MetadataReference.CreateFromImage(PeBytes);
    }
    private static string Hash(string path) => RoslynTestReferences.GetCachedSha256(path);
    private static void Sources(Compilation compilation, string dir)
    {
        foreach (var pair in compilation.SyntaxTrees.Select((tree, i) => (tree, i)))
            File.WriteAllText(Path.Combine(dir, "source-" + pair.i + ".cs"), pair.tree.ToString(), new UTF8Encoding(false));
        var options = (CSharpCompilationOptions)compilation.Options;
        File.WriteAllText(Path.Combine(dir, "compiler-inputs.json"), JsonSerializer.Serialize(new {
            compilation.AssemblyName, Language = "CSharp", Pdb = "PortablePdb",
            Options = new { options.OutputKind, options.ModuleName, options.MainTypeName, options.ScriptClassName, Usings = options.Usings.ToArray(),
                options.OptimizationLevel, options.CheckOverflow, options.AllowUnsafe, options.Platform, options.GeneralDiagnosticOption, options.WarningLevel,
                options.ConcurrentBuild, options.Deterministic, options.ReportSuppressedDiagnostics, options.MetadataImportOptions, options.NullableContextOptions,
                SpecificDiagnosticOptions = options.SpecificDiagnosticOptions.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal),
                options.CryptoKeyContainer, options.CryptoKeyFile, CryptoPublicKey = options.CryptoPublicKey.IsDefault ? Array.Empty<byte>() : options.CryptoPublicKey.ToArray(), options.DelaySign, options.PublicSign,
                AssemblyIdentityComparer = options.AssemblyIdentityComparer.GetType().AssemblyQualifiedName,
                MetadataReferenceResolver = options.MetadataReferenceResolver?.GetType().AssemblyQualifiedName,
                SourceReferenceResolver = options.SourceReferenceResolver?.GetType().AssemblyQualifiedName,
                XmlReferenceResolver = options.XmlReferenceResolver?.GetType().AssemblyQualifiedName,
                StrongNameProvider = options.StrongNameProvider?.GetType().AssemblyQualifiedName },
            References = compilation.References.Select(r => new { r.Display, Aliases = r.Properties.Aliases.ToArray(), r.Properties.EmbedInteropTypes,
                Sha256 = r.Display is { } path && File.Exists(path) ? Hash(path) : throw new InvalidOperationException("Only retained file references are allowed.") }).ToArray(),
            Producers = new[] { typeof(XmlPropertyInfo).Assembly.Location, typeof(XmlSerializerGenerator).Assembly.Location, typeof(CSharpCompilation).Assembly.Location, typeof(Compilation).Assembly.Location, typeof(DirectionalIgnoreGenerationTests).Assembly.Location, typeof(object).Assembly.Location }
                .Select(p => new { Path = p, Sha256 = Hash(p) }).ToArray(),
            ParseOptions = compilation.SyntaxTrees.Select(t => new { t.FilePath, Encoding = t.Encoding?.WebName,
                LanguageVersion = ((CSharpParseOptions)t.Options).LanguageVersion.ToString(), t.Options.Kind, t.Options.DocumentationMode,
                Symbols = ((CSharpParseOptions)t.Options).PreprocessorSymbolNames.ToArray() }).ToArray()
        }, s_indentedJson));
        File.WriteAllText(Path.Combine(dir, "input-diagnostics.txt"), string.Join("\n", compilation.GetDiagnostics()));
    }
    private static (Compilation Output, GeneratorDriverRunResult Run) Generate(Compilation input)
    {
        string? dir = RoslynTestHarness.ArchiveImagesEnabled ? DirectoryFor(input.AssemblyName! + "-generator") : null;
        if (dir is not null) Sources(input, dir);
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
        try
        {
            driver = driver.RunGeneratorsAndUpdateCompilation(input, out var output, out var diagnostics); var run = driver.GetRunResult();
            if (dir is not null)
            {
                foreach (var source in run.Results.SelectMany(r => r.GeneratedSources))
                    File.WriteAllText(Path.Combine(dir, source.HintName), source.SourceText.ToString(), new UTF8Encoding(false));
                File.WriteAllText(Path.Combine(dir, "generator-diagnostics.txt"), string.Join("\n", run.Diagnostics.Concat(diagnostics)));
                File.WriteAllText(Path.Combine(dir, "compiler-diagnostics.txt"), string.Join("\n", output.GetDiagnostics()));
                File.WriteAllText(Path.Combine(dir, "generator-exceptions.txt"), string.Join("\n", run.Results.Select(r => r.Exception?.ToString())));
            }
            run.Results.ShouldHaveSingleItem().Exception.ShouldBeNull(); return (output, run);
        }
        catch (Exception error) { if (dir is not null) File.WriteAllText(Path.Combine(dir, "failure.txt"), error.ToString()); throw; }
    }
    private static EmittedImage Emit(Compilation compilation)
    {
        if (!RoslynTestHarness.ArchiveImagesEnabled)
        {
            using var pe = new MemoryStream();
            using var pdb = new MemoryStream();
            EmitResult memResult = compilation.Emit(pe, pdb, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb));
            memResult.Success.ShouldBeTrue(string.Join("\n", memResult.Diagnostics)); memResult.Diagnostics.Any(d => d.Severity >= DiagnosticSeverity.Warning).ShouldBeFalse();
            return new EmittedImage(pe.ToArray(), pdb.ToArray(), Path: null);
        }
        string dir = DirectoryFor(compilation.AssemblyName! + "-emit"); Sources(compilation, dir);
        string path = Path.Combine(dir, compilation.AssemblyName + ".dll");
        try
        {
            EmitResult result;
            using (var pe = new FileStream(path, FileMode.CreateNew))
            using (var pdb = new FileStream(Path.ChangeExtension(path, ".pdb"), FileMode.CreateNew))
                result = compilation.Emit(pe, pdb, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb));
            File.WriteAllText(Path.Combine(dir, "diagnostics.txt"), string.Join("\n", result.Diagnostics));
            File.WriteAllText(Path.Combine(dir, "outputs.txt"), "PE=" + Hash(path) + "\nPDB=" + Hash(Path.ChangeExtension(path, ".pdb")));
            result.Success.ShouldBeTrue(string.Join("\n", result.Diagnostics)); result.Diagnostics.Any(d => d.Severity >= DiagnosticSeverity.Warning).ShouldBeFalse();
            return new EmittedImage([], [], path);
        }
        catch (Exception error) { File.WriteAllText(Path.Combine(dir, "failure.txt"), error.ToString()); throw; }
    }
    private static Assembly Load(AssemblyLoadContext load, EmittedImage image)
    {
        if (image.Path is not null)
        {
            using var pe = File.OpenRead(image.Path); using var pdb = File.OpenRead(Path.ChangeExtension(image.Path, ".pdb")); return load.LoadFromStream(pe, pdb);
        }
        using var peMem = new MemoryStream(image.PeBytes, writable: false);
        using var pdbMem = new MemoryStream(image.PdbBytes, writable: false);
        return load.LoadFromStream(peMem, pdbMem);
    }
}
