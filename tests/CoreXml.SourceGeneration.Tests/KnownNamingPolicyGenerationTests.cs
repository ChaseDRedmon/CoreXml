using System.Buffers.Binary;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.SourceGeneration;
using CoreXml.TestSupport;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

public sealed class KnownNamingPolicyGenerationTests
{
    private static readonly string Core = typeof(XmlSerializerOptions).Assembly.Location;
    private static readonly System.Collections.Immutable.ImmutableArray<MetadataReference> Refs = RoslynTestReferences.Full;
    private const string Globals = "global using System;global using System.Collections.Generic;global using CoreXml;global using CoreXml.Serialization;";
    private const string Models = "[XmlRoot(\"model\")]public class Model{[XmlAttribute(\"id\")]public int Id{get;set;}[XmlElement(\"MyMap\")]public Dictionary<string,int> Map{get;set;}=new();}";
    private const string Healthy = "public class HealthyModel{public int Value{get;set;}}[XmlSerializable(typeof(HealthyModel))]public partial class H:XmlSerializerContext{}";
    private static readonly string[] Names = ["Unspecified", "CamelCase", "SnakeCaseLower", "SnakeCaseUpper", "KebabCaseLower", "KebabCaseUpper", "PascalCase"];
    private static readonly XmlNamingPolicy[] Policies = [XmlNamingPolicy.CamelCase, XmlNamingPolicy.SnakeCaseLower, XmlNamingPolicy.SnakeCaseUpper, XmlNamingPolicy.KebabCaseLower, XmlNamingPolicy.KebabCaseUpper, XmlNamingPolicy.PascalCase];
    private static string Registration(string mode, string? value) => "[XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode." + mode + (value is null ? "" : ",DictionaryKeyPolicy=" + value) + ")][XmlSerializable(typeof(Model))]public partial class C:XmlSerializerContext{}";
    private static CSharpCompilation Input(IEnumerable<string> sources, IEnumerable<MetadataReference>? refs = null, string globals = Globals) => CSharpCompilation.Create("KnownPolicy" + Guid.NewGuid().ToString("N"),
        sources.Prepend(globals).Select((s, i) => CSharpSyntaxTree.ParseText(s, path: "input" + i + ".cs", encoding: Encoding.UTF8)), refs ?? Refs,
        new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release, nullableContextOptions: NullableContextOptions.Enable));

    // One coordinator-owned, exclusive epoch root; never silently reuse historical evidence directories.
    private static string DirectoryFor(string name)
    {
        string root = Environment.GetEnvironmentVariable("STX_XML_TEST_IMAGE_ROOT") ?? throw new InvalidOperationException("Set STX_XML_TEST_IMAGE_ROOT to a fresh exclusive artifact root.");
        string dir = Path.Combine(root, name + "-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir); return dir;
    }
    private static void Sources(Compilation input, string dir)
    {
        foreach (var pair in input.SyntaxTrees.Select((tree, i) => (tree, i))) File.WriteAllText(Path.Combine(dir, "source-" + pair.i + ".cs"), pair.tree.ToString(), new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(dir, "references.txt"), string.Join("\n", input.References.Select(r => r.Display)));
        File.WriteAllText(Path.Combine(dir, "options.txt"), "OptimizationLevel=Release; DebugInformationFormat=PortablePdb");
    }
    private readonly record struct EmittedImage(byte[] PeBytes, byte[] PdbBytes, string? Path)
    {
        public MetadataReference ToReference(MetadataReferenceProperties properties = default) =>
            Path is not null ? MetadataReference.CreateFromFile(Path, properties) : MetadataReference.CreateFromImage(PeBytes, properties);
    }
    private static EmittedImage Emit(Compilation compilation, bool success = true)
    {
        if (!RoslynTestHarness.ArchiveImagesEnabled)
        {
            using var pe = new MemoryStream();
            using var pdb = new MemoryStream();
            Microsoft.CodeAnalysis.Emit.EmitResult memResult = compilation.Emit(pe, pdb, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb));
            memResult.Success.ShouldBe(success);
            if (success) memResult.Diagnostics.Any(d => d.Severity >= DiagnosticSeverity.Warning).ShouldBeFalse();
            return new EmittedImage(pe.ToArray(), pdb.ToArray(), Path: null);
        }
        string dir = DirectoryFor(compilation.AssemblyName!); Sources(compilation, dir);
        string path = Path.Combine(dir, compilation.AssemblyName + ".dll");
        Microsoft.CodeAnalysis.Emit.EmitResult result;
        using (var pe = new FileStream(path, FileMode.CreateNew))
        using (var pdb = new FileStream(Path.ChangeExtension(path, ".pdb"), FileMode.CreateNew))
            result = compilation.Emit(pe, pdb, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb));
        File.WriteAllText(Path.Combine(dir, "diagnostics.txt"), string.Join("\n", result.Diagnostics));
        result.Success.ShouldBe(success);
        if (success) result.Diagnostics.Any(d => d.Severity >= DiagnosticSeverity.Warning).ShouldBeFalse();
        return new EmittedImage([], [], path); // Complete source, PE and portable PDB are closed on disk before reference creation/loading.
    }
    private static (Compilation Output, GeneratorDriverRunResult Run) Generate(Compilation input)
    {
        string? dir = RoslynTestHarness.ArchiveImagesEnabled ? DirectoryFor(input.AssemblyName! + "-generator") : null;
        if (dir is not null) Sources(input, dir);
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
        driver = driver.RunGeneratorsAndUpdateCompilation(input, out var output, out _); var run = driver.GetRunResult();
        if (dir is not null)
        {
            foreach (var source in run.Results.ShouldHaveSingleItem().GeneratedSources) File.WriteAllText(Path.Combine(dir, source.HintName), source.SourceText.ToString(), new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(dir, "diagnostics.txt"), string.Join("\n", run.Diagnostics));
        }
        run.Results.ShouldHaveSingleItem().Exception.ShouldBeNull(); return (output, run);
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

    [Test]
    public void Known_policy_API_has_native_numbers_default_zero_and_existing_attribute_ABI()
    {
        Enum.GetUnderlyingType(typeof(XmlKnownNamingPolicy)).ShouldBe(typeof(int));
        Enum.GetNames<XmlKnownNamingPolicy>().ShouldBe(Names);
        Enum.GetValues<XmlKnownNamingPolicy>().Select(v => (int)v).ShouldBe(Enumerable.Range(0, 7));
        Attribute.GetCustomAttribute(typeof(XmlKnownNamingPolicy), typeof(FlagsAttribute)).ShouldBeNull();
        var attribute = new XmlSourceGenerationOptionsAttribute(); attribute.DictionaryKeyPolicy.ShouldBe(XmlKnownNamingPolicy.Unspecified);
        var property = typeof(XmlSourceGenerationOptionsAttribute).GetProperty("DictionaryKeyPolicy")!;
        property.PropertyType.ShouldBe(typeof(XmlKnownNamingPolicy)); property.GetMethod!.IsPublic.ShouldBeTrue(); property.SetMethod!.IsPublic.ShouldBeTrue();
        attribute.DictionaryKeyPolicy = XmlKnownNamingPolicy.KebabCaseUpper; attribute.DictionaryKeyPolicy.ShouldBe(XmlKnownNamingPolicy.KebabCaseUpper);
        typeof(XmlSourceGenerationOptionsAttribute).GetConstructors().ShouldHaveSingleItem().GetParameters().ShouldBeEmpty();
        var usage = Attribute.GetCustomAttribute(typeof(XmlSourceGenerationOptionsAttribute), typeof(AttributeUsageAttribute)).ShouldBeOfType<AttributeUsageAttribute>();
        usage.ValidOn.ShouldBe(AttributeTargets.Class); usage.AllowMultiple.ShouldBeFalse(); usage.Inherited.ShouldBeFalse();
        attribute.GenerationMode.ShouldBe(XmlSourceGenerationMode.Default); attribute.MaxDepth.ShouldBe(64);
        attribute.MaxCharactersInDocument.ShouldBe(16L * 1024 * 1024); attribute.MaxCharactersFromEntities.ShouldBe(1024L * 1024);
        attribute.WriteIndented.ShouldBeFalse(); attribute.IgnoreNullValues.ShouldBeFalse(); attribute.AllowDtd.ShouldBeFalse();
        attribute.PropertyNameCaseInsensitive.ShouldBeFalse(); attribute.RespectNullableAnnotations.ShouldBeFalse(); attribute.RespectRequiredConstructorParameters.ShouldBeFalse();
        attribute.DefaultIgnoreCondition.ShouldBe(XmlIgnoreCondition.Never); attribute.UnmappedMemberHandling.ShouldBe(XmlUnmappedMemberHandling.Skip);
    }

    [Test]
    public void Omitted_and_explicit_zero_preserve_whole_generated_bytes_and_null_defaults_in_both_modes()
    {
        foreach (string mode in new[] { "Default", "Metadata" })
        {
            byte[]? baseline = null;
            foreach (string? setting in new string?[] { null, "XmlKnownNamingPolicy.Unspecified", "(XmlKnownNamingPolicy)0" })
            {
                var (output, run) = Generate(Input([Models, Registration(mode, setting)])); run.Diagnostics.ShouldBeEmpty();
                string source = run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString();
                var bytes = Encoding.UTF8.GetBytes(source); if (baseline is null) baseline = bytes; else bytes.ShouldBe(baseline);
                source.ShouldNotContain("DictionaryKeyPolicy =",Shouldly.Case.Sensitive); source.ShouldNotContain("CreateGeneratedOptions",Shouldly.Case.Sensitive);
                EmittedImage image = Emit(output); var load = new AssemblyLoadContext("zero-policy", true);
                try { var a = Load(load, image); var context = (XmlSerializerContext)Activator.CreateInstance(a.GetType("C", true)!)!; context.Options.DictionaryKeyPolicy.ShouldBeNull(); }
                finally { load.Unload(); }
            }
        }
    }

    [Test]
    public void Five_singletons_execute_source_and_PE_metadata_in_both_modes_with_actual_options_and_independent_wire()
    {
        EmittedImage models = Emit(Input([Models]));
        // Expected strings are independent of ConvertName; root/member/attribute names stay untouched.
        string[] keys = ["myKey", "my_key", "MY_KEY", "my-key", "MY-KEY", "MyKey"];
        foreach (bool imported in new[] { false, true }) foreach (string mode in new[] { "Default", "Metadata" }) for (int i = 0; i < Policies.Length; i++)
        {
            var (output, run) = Generate(Input(imported ? [Registration(mode, "XmlKnownNamingPolicy." + Names[i + 1])] : [Models, Registration(mode, "XmlKnownNamingPolicy." + Names[i + 1])], imported ? Refs.Append(models.ToReference()) : Refs));
            run.Diagnostics.ShouldBeEmpty();
            run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString().ShouldContain("DictionaryKeyPolicy = global::CoreXml.XmlNamingPolicy." + Names[i + 1],Shouldly.Case.Sensitive);
            EmittedImage image = Emit(output); var load = new AssemblyLoadContext("named-policy", true);
            try
            {
                Assembly? modelAssembly = imported ? Load(load, models) : null; var a = Load(load, image); modelAssembly ??= a;
                var type = a.GetType("C", true)!; var model = modelAssembly.GetType("Model", true)!;
                var context = (XmlSerializerContext)type.GetProperty("Default")!.GetValue(null)!;
                context.Options.DictionaryKeyPolicy.ShouldBeSameAs(Policies[i]); context.Options.IsReadOnly.ShouldBeTrue(); context.Options.TypeInfoResolver.ShouldBeSameAs(context);
                foreach (object?[] args in new object?[][] { [], [null] }) ((XmlSerializerContext)Activator.CreateInstance(type, args)!).Options.DictionaryKeyPolicy.ShouldBeSameAs(Policies[i]);
                object value = Activator.CreateInstance(model)!; model.GetProperty("Id")!.SetValue(value, 7);
                model.GetProperty("Map")!.SetValue(value, new Dictionary<string, int>(StringComparer.Ordinal) { ["MyKey"] = 17 });
                string wire = "<model id=\"7\"><MyMap><Entry key=\"" + keys[i] + "\"><Value>17</Value></Entry></MyMap></model>";
                S.Serialize(value, model, context).ShouldBe(wire);
                object read = S.Deserialize(wire, model, context)!;
                ((Dictionary<string, int>)model.GetProperty("Map")!.GetValue(read)!)[keys[i]].ShouldBe(17);
                var definition = context.GetTypeInfo(model)!; definition.Properties.Count.ShouldBe(2);
                foreach (XmlNamingPolicy? operationPolicy in new XmlNamingPolicy?[] { null, XmlNamingPolicy.CamelCase })
                {
                    var operation = new XmlSerializerOptions { DictionaryKeyPolicy = operationPolicy, TypeInfoResolver = context };
                    string operationKey = operationPolicy is null ? "MyKey" : "myKey";
                    S.Serialize(value, operation, definition).ShouldBe(wire.Replace(keys[i], operationKey, StringComparison.Ordinal));
                    operation.TypeInfoResolver.ShouldBeSameAs(context); context.Options.DictionaryKeyPolicy.ShouldBeSameAs(Policies[i]);
                    ((Dictionary<string, int>)model.GetProperty("Map")!.GetValue(S.Deserialize(wire, operation, definition))!)[keys[i]].ShouldBe(17);
                }
                foreach (XmlNamingPolicy? suppliedPolicy in new XmlNamingPolicy?[] { null, XmlNamingPolicy.CamelCase })
                {
                    var options = new XmlSerializerOptions { DictionaryKeyPolicy = suppliedPolicy }; var supplied = (XmlSerializerContext)Activator.CreateInstance(type, [options])!;
                    supplied.Options.ShouldBeSameAs(options); options.IsReadOnly.ShouldBeTrue(); options.TypeInfoResolver.ShouldBeSameAs(supplied); options.DictionaryKeyPolicy.ShouldBeSameAs(suppliedPolicy);
                    supplied.GetTypeInfo(model).ShouldBeSameAs(definition);
                    string actualKey = suppliedPolicy is null ? "MyKey" : "myKey";
                    S.Serialize(value, model, supplied).ShouldBe(wire.Replace(keys[i], actualKey, StringComparison.Ordinal));
                    var copy = new XmlSerializerOptions(options); copy.IsReadOnly.ShouldBeFalse(); copy.DictionaryKeyPolicy.ShouldBeSameAs(suppliedPolicy); copy.TypeInfoResolver.ShouldBeSameAs(supplied);
                    copy.DictionaryKeyPolicy = XmlNamingPolicy.KebabCaseUpper;
                    ShouldlyTestExtensions.ShouldThrowExact<TargetInvocationException>(() => Activator.CreateInstance(type, [copy])).InnerException.ShouldBeOfType<InvalidOperationException>();
                    copy.IsReadOnly.ShouldBeFalse(); copy.TypeInfoResolver.ShouldBeSameAs(supplied);
                    copy.GetTypeInfo(model).ShouldBeSameAs(definition); copy.TypeInfoResolver.ShouldBeSameAs(supplied);
                    S.Serialize(value, copy, definition).ShouldBe(wire.Replace(keys[i], "MY-KEY", StringComparison.Ordinal));
                    options.DictionaryKeyPolicy.ShouldBeSameAs(suppliedPolicy);
                }
                var probe = new ProbePolicy(); var probeOptions = new XmlSerializerOptions { DictionaryKeyPolicy = probe };
                var probed = (XmlSerializerContext)Activator.CreateInstance(type, [probeOptions])!; _ = probed.GetTypeInfo(model); probe.Calls.ShouldBe(0);
                model.GetProperty("Map")!.SetValue(value, new Dictionary<string, int>(StringComparer.Ordinal));
                S.Serialize(value, model, probed).ShouldBe("<model id=\"7\"><MyMap /></model>"); probe.Calls.ShouldBe(0);
                var converter = new OpaqueDictionary(); var opaqueOptions = new XmlSerializerOptions { DictionaryKeyPolicy = probe }; opaqueOptions.Converters.Add(converter);
                var opaque = (XmlSerializerContext)Activator.CreateInstance(type, [opaqueOptions])!;
                opaque.GetTypeInfo(model).ShouldBeSameAs(definition); opaque.GetTypeInfo(typeof(Dictionary<string, int>)).ShouldBeNull(); converter.Writes.ShouldBe(0); probe.Calls.ShouldBe(0);
                S.Serialize(new Dictionary<string, int>(StringComparer.Ordinal) { ["MyKey"] = 17 }, opaque).ShouldBe("<Dictionary>opaque</Dictionary>"); probe.Calls.ShouldBe(0); converter.Writes.ShouldBe(1);
            }
            finally { load.Unload(); }
        }
    }

    [Test]
    public void Invalid_and_malformed_settings_archive_failed_emits_and_preserve_healthy_contexts()
    {
        foreach (string mode in new[] { "Default", "Metadata" }) foreach (string setting in new[] { "(XmlKnownNamingPolicy)99", "(XmlKnownNamingPolicy)(-1)", "null", "Missing", "typeof(string)" })
        {
            var (output, run) = Generate(Input([Models, Registration(mode, setting), Healthy]));
            run.Diagnostics.ShouldNotBeEmpty(); run.Diagnostics.ShouldAllMatch(d => d.Id.ShouldBe("CXMLG005"));
            run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString().ShouldContain("partial class H",Shouldly.Case.Sensitive); Emit(output, success: false);
            EmittedImage healthyImage = Emit(output.RemoveSyntaxTrees(output.SyntaxTrees.Where(t => string.Equals(t.ToString(), Registration(mode, setting), StringComparison.Ordinal)).ToArray()));
            var load = new AssemblyLoadContext("healthy-policy-sibling", true);
            try
            {
                var a = Load(load, healthyImage); var h = (XmlSerializerContext)Activator.CreateInstance(a.GetType("H", true)!)!;
                var model = a.GetType("HealthyModel", true)!; object value = Activator.CreateInstance(model)!; model.GetProperty("Value")!.SetValue(value, 7);
                h.GetTypeInfo(model).ShouldNotBeNull(); h.Options.DictionaryKeyPolicy.ShouldBeNull();
                S.Serialize(value, model, h).ShouldBe("<HealthyModel><Value>7</Value></HealthyModel>");
            }
            finally { load.Unload(); }
        }
    }

    // Compile-only mutation of the actual Core, not a lookalike assembly or arbitrary static code.
    private static MetadataReference MutatedCore(string variant)
    {
        byte[] bytes = File.ReadAllBytes(Core); using var pe = new PEReader(new MemoryStream(bytes)); var md = pe.GetMetadataReader();
        if (string.Equals(variant, "enum", StringComparison.Ordinal))
        {
            var field = md.GetFieldDefinition(MetadataTokens.FieldDefinitionHandle(typeof(XmlKnownNamingPolicy).GetField("SnakeCaseLower")!.MetadataToken & 0xffffff));
            var constant = md.GetConstant(field.GetDefaultValue()); int blob = pe.PEHeaders.MetadataStartOffset + md.GetHeapMetadataOffset(HeapIndex.Blob) + MetadataTokens.GetHeapOffset(constant.Value);
            bytes[blob].ShouldBe((byte)4); BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(blob + 1, 4), 99);
        }
        else
        {
            var method = string.Equals(variant, "setter", StringComparison.Ordinal) ? typeof(XmlSerializerOptions).GetProperty("DictionaryKeyPolicy")!.SetMethod! : typeof(XmlNamingPolicy).GetProperty(string.Equals(variant, "unused", StringComparison.Ordinal) ? "CamelCase" : "SnakeCaseLower")!.GetMethod!;
            int offset = pe.PEHeaders.MetadataStartOffset + md.GetTableMetadataOffset(TableIndex.MethodDef) + ((method.MetadataToken & 0xffffff) - 1) * md.GetTableRowSize(TableIndex.MethodDef) + 6;
            ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset));
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(offset), (ushort)((flags & ~(int)MethodAttributes.MemberAccessMask) | (int)MethodAttributes.Private));
        }
        if (!RoslynTestHarness.ArchiveImagesEnabled)
            return MetadataReference.CreateFromImage(bytes);
        string dir = DirectoryFor("core-" + variant); File.WriteAllBytes(Path.Combine(dir, "original-core.dll"), File.ReadAllBytes(Core));
        File.WriteAllText(Path.Combine(dir, "mutation.txt"), variant + ": compile-only Core metadata mutation; original portable PDB retained; never load this Core.");
        string path = Path.Combine(dir, Path.GetFileName(Core)); File.WriteAllBytes(path, bytes); File.WriteAllBytes(Path.ChangeExtension(path, ".pdb"), File.ReadAllBytes(Path.ChangeExtension(Core, ".pdb"))); return MetadataReference.CreateFromFile(path);
    }

    [Test]
    public void Genuine_Core_binding_checks_selected_getter_enum_and_setter_but_not_unused_getter()
    {
        foreach (string variant in new[] { "selected", "unused", "setter", "enum" })
        {
            MetadataReference core = MutatedCore(variant);
            foreach (string mode in new[] { "Default", "Metadata" })
            {
                var refs = RoslynTestReferences.WithCore(core);
                var (output, run) = Generate(Input([Models, Registration(mode, string.Equals(variant, "enum", StringComparison.Ordinal) ? "(XmlKnownNamingPolicy)2" : "XmlKnownNamingPolicy.SnakeCaseLower"), Healthy], refs));
                if (string.Equals(variant, "unused", StringComparison.Ordinal)) { run.Diagnostics.ShouldBeEmpty(); run.Results.ShouldHaveSingleItem().GeneratedSources.Length.ShouldBe(2); Emit(output); }
                else { run.Diagnostics.ShouldHaveSingleItem().Id.ShouldBe("CXMLG001"); run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString().ShouldContain("partial class H",Shouldly.Case.Sensitive); Emit(output, success: false); }
            }
        }
    }

    [Test]
    public void Source_hiders_and_alias_only_Core_fail_closed_while_same_Core_extra_alias_executes()
    {
        foreach (string mode in new[] { "Default", "Metadata" }) foreach (string variant in new[] { "extraAlias", "policyShadow", "enumShadow", "aliasOnly" })
        {
            var core = RoslynTestReferences.GetCachedFileReference(Core).WithProperties(MetadataReferenceProperties.Assembly.WithAliases(["core"]));
            var refs = (string.Equals(variant, "aliasOnly", StringComparison.Ordinal) ? RoslynTestReferences.WithoutCore : Refs).Append(core);
            string registration = Registration(mode, "XmlKnownNamingPolicy.SnakeCaseLower");
            string extra = string.Equals(variant, "policyShadow", StringComparison.Ordinal) ? "namespace CoreXml{public abstract class XmlNamingPolicy{public static XmlNamingPolicy SnakeCaseLower=>throw new Exception();}}" : string.Equals(variant, "enumShadow", StringComparison.Ordinal) ? "namespace CoreXml.Serialization{public enum XmlKnownNamingPolicy{Unspecified,CamelCase,SnakeCaseLower,SnakeCaseUpper,KebabCaseLower,KebabCaseUpper}}" : "";
            if (variant is "enumShadow" or "aliasOnly") registration = "extern alias core;" + registration.Replace("XmlKnownNamingPolicy.SnakeCaseLower", "core::CoreXml.Serialization.XmlKnownNamingPolicy.SnakeCaseLower", StringComparison.Ordinal);
            if (string.Equals(variant, "aliasOnly", StringComparison.Ordinal)) registration = "extern alias core;[core::CoreXml.Serialization.XmlSourceGenerationOptions(GenerationMode=core::CoreXml.Serialization.XmlSourceGenerationMode." + mode + ",DictionaryKeyPolicy=core::CoreXml.Serialization.XmlKnownNamingPolicy.SnakeCaseLower)][core::CoreXml.Serialization.XmlSerializable(typeof(AliasModel))]public partial class C:core::CoreXml.Serialization.XmlSerializerContext{}public class AliasModel{public int Value{get;set;}}";
            var input = string.Equals(variant, "aliasOnly", StringComparison.Ordinal) ? Input([registration], refs, "global using System;") : Input([Models, registration, extra, Healthy], refs);
            var (output, run) = Generate(input);
            if (string.Equals(variant, "extraAlias", StringComparison.Ordinal))
            {
                run.Diagnostics.ShouldBeEmpty(); EmittedImage image = Emit(output); var load = new AssemblyLoadContext("same-core-alias", true);
                try { var a = Load(load, image); var c = (XmlSerializerContext)Activator.CreateInstance(a.GetType("C", true)!)!; c.Options.DictionaryKeyPolicy.ShouldBeSameAs(XmlNamingPolicy.SnakeCaseLower); }
                finally { load.Unload(); }
            }
            else
            {
                run.Diagnostics.ShouldNotBeEmpty(); run.Diagnostics.ShouldAllMatch(d => d.Id.ShouldBe(string.Equals(variant, "aliasOnly", StringComparison.Ordinal) ? "CXMLG002" : "CXMLG001"));
                if (!string.Equals(variant, "aliasOnly", StringComparison.Ordinal)) run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString().ShouldContain("partial class H",Shouldly.Case.Sensitive);
                else
                {
                    run.Diagnostics.ShouldHaveSingleItem().GetMessage(System.Globalization.CultureInfo.InvariantCulture).ShouldBe("Type 'AliasModel' is unsupported: model metadata cannot be emitted with the expected globally bound identities");
                    run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldBeEmpty();
                }
                Emit(output, success: false);
            }
        }
    }

    [Test]
    public void Distinct_defining_Core_anchor_prevents_generation_instead_of_selecting_by_spelling()
    {
        EmittedImage other = Emit(Input(["namespace CoreXml{public class XmlSerializer{}}"]));
        var refs = Refs.Append(other.ToReference(MetadataReferenceProperties.Assembly.WithAliases(["other"])));
        foreach (string mode in new[] { "Default", "Metadata" })
        {
            var (output, run) = Generate(Input([Models, Registration(mode, "XmlKnownNamingPolicy.SnakeCaseLower"), Healthy], refs));
            run.Diagnostics.ShouldBeEmpty(); run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldBeEmpty(); Emit(output, success: false);
        }
    }

    private sealed class ProbePolicy : XmlNamingPolicy
    { public int Calls; public override string ConvertName(string name) { Calls++; throw new InvalidOperationException("Unexpected policy probe"); } }
    private sealed class OpaqueDictionary : XmlConverter<Dictionary<string, int>>
    {
        public override Dictionary<string, int> Read(CoreXmlReader reader, XmlSerializerOptions options) => throw new NotSupportedException();
        public int Writes;
        public override void Write(global::CoreXml.CoreXmlWriter writer, Dictionary<string, int> value, XmlSerializerOptions options) { Writes++; writer.WriteString("opaque"); }
    }
}
