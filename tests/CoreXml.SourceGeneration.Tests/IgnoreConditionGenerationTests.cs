using System.Runtime.Loader;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using CoreXml.SourceGeneration;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class IgnoreConditionGenerationTests
{
    private static readonly PortableExecutableReference Core = ((PortableExecutableReference)CoreXml.TestSupport.RoslynTestReferences.GetCachedFileReference(typeof(XmlSerializerContext).Assembly.Location))
        .WithAliases(["global", "xml"]);
    private static readonly System.Collections.Immutable.ImmutableArray<MetadataReference> References = CoreXml.TestSupport.RoslynTestReferences.WithCore(Core);
    private const string Header = "extern alias xml;using System;using XS=xml::CoreXml.Serialization;";
    private const string Model = "public class Model{public int Zero{get;set;}public int? Maybe{get;set;}=0;public string? Name{get;set;}public Memory<byte> Buffer{get;set;}}";
    private const string Good = "public class HealthyModel{}[XS.XmlSerializable(typeof(HealthyModel))]public partial class Healthy:XS.XmlSerializerContext{}";
    private static string Context(string settings, string mode = "Default", string name = "C") =>
        "[XS.XmlSourceGenerationOptions(GenerationMode=XS.XmlSourceGenerationMode." + mode + (settings.Length == 0 ? "" : "," + settings) + ")][XS.XmlSerializable(typeof(Model))]public partial class " + name + ":XS.XmlSerializerContext{}";
    private static CSharpCompilation Input(string source, IEnumerable<MetadataReference>? references = null) => CSharpCompilation.Create("IgnoreProbe" + Guid.NewGuid().ToString("N"),
        [CSharpSyntaxTree.ParseText(source)], references ?? References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
    private static (Compilation Output, GeneratorDriverRunResult Run) Generate(string source, IEnumerable<MetadataReference>? references = null)
    {
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
        driver = driver.RunGeneratorsAndUpdateCompilation(Input(source, references), out var output, out _);
        var run = driver.GetRunResult(); run.Results.ShouldHaveSingleItem().Exception.ShouldBeNull(); return (output, run);
    }
    private static byte[] Emit(Compilation output)
    {
        using var pe = new MemoryStream(); var result = output.Emit(pe); result.Success.ShouldBeTrue(string.Join("\n", result.Diagnostics));
        result.Diagnostics.Any(d => d.Severity >= DiagnosticSeverity.Warning).ShouldBeFalse(); return pe.ToArray();
    }

    [Test]
    public void Invalid_and_conflicting_settings_report_STXG005_without_poisoning_healthy_siblings()
    {
        foreach (string mode in new[] { "Default", "Metadata" })
        {
            foreach (string setting in new[] { "DefaultIgnoreCondition=(XS.XmlIgnoreCondition)(-1)", "DefaultIgnoreCondition=(XS.XmlIgnoreCondition)1",
                "DefaultIgnoreCondition=(XS.XmlIgnoreCondition)4", "DefaultIgnoreCondition=(XS.XmlIgnoreCondition)5", "DefaultIgnoreCondition=(XS.XmlIgnoreCondition)99",
                "DefaultIgnoreCondition=(XS.XmlIgnoreCondition)Missing", "IgnoreNullValues=true,DefaultIgnoreCondition=XS.XmlIgnoreCondition.WhenWritingDefault",
                "DefaultIgnoreCondition=XS.XmlIgnoreCondition.WhenWritingNull,IgnoreNullValues=true" })
            {
                var (_, run) = Generate(Header + Model + Context(setting, mode) + Good);
                run.Diagnostics.ShouldNotBeEmpty(); run.Diagnostics.ShouldAllMatch(d => d.Id.ShouldBe("CXMLG005"));
                var text = run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString();
                text.ShouldContain("partial class Healthy",Shouldly.Case.Sensitive); text.ShouldNotContain("partial class C ",Shouldly.Case.Sensitive);
            }
            foreach (string setting in new[] { "DefaultIgnoreCondition=XS.XmlIgnoreCondition.Never,IgnoreNullValues=true",
                "IgnoreNullValues=false,DefaultIgnoreCondition=XS.XmlIgnoreCondition.WhenWritingDefault", "DefaultIgnoreCondition=XS.XmlIgnoreCondition.WhenWritingNull" })
            {
                var (output, run) = Generate(Header + Model + Context(setting, mode)); run.Diagnostics.ShouldBeEmpty(); Emit(output);
                run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString().ShouldContain("DefaultIgnoreCondition = global::CoreXml.Serialization.XmlIgnoreCondition.",Shouldly.Case.Sensitive);
            }
        }
    }

    [Test]
    public void Only_used_genuine_enum_literals_require_global_identity_in_source_and_PE_reference_graphs()
    {
        const string hider = "namespace CoreXml.Serialization{public enum XmlIgnoreCondition{Never,WhenWritingDefault=2,WhenWritingNull=3}}";
        byte[] image = Emit(Input(hider));
        foreach (string mode in new[] { "Default", "Metadata" })
            foreach (bool imported in new[] { false, true })
            {
                var references = imported ? References.Append(MetadataReference.CreateFromImage(image)) : References;
                string source = Header + Model + (imported ? "" : hider);
                var (healthy, unused) = Generate(source + Context("", mode), references); unused.Diagnostics.ShouldBeEmpty(); Emit(healthy);
                foreach (string condition in new[] { "Never", "WhenWritingDefault", "WhenWritingNull" })
                {
                    var (_, used) = Generate(source + Context("DefaultIgnoreCondition=XS.XmlIgnoreCondition." + condition, mode) + Good, references);
                    used.Diagnostics.ShouldHaveSingleItem().Id.ShouldBe("CXMLG001");
                    used.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString().ShouldContain("partial class Healthy",Shouldly.Case.Sensitive);
                }
                var aliased = References.Append(MetadataReference.CreateFromImage(image, MetadataReferenceProperties.Assembly.WithAliases(["foreign"])));
                var (allowed, run) = Generate(Header + Model + Context("DefaultIgnoreCondition=XS.XmlIgnoreCondition.WhenWritingDefault", mode), aliased);
                run.Diagnostics.ShouldBeEmpty(); Emit(allowed);
            }
    }

    [Test]
    public void Source_and_PE_metadata_execute_declared_omission_with_lazy_zero_null_defaults_and_actual_options_authority()
    {
        byte[] component = Emit(Input(Header + Model));
        foreach (bool imported in new[] { false, true })
        {
            string source = Header + (imported ? "" : Model) + Context("DefaultIgnoreCondition=XS.XmlIgnoreCondition.WhenWritingDefault") + Context("DefaultIgnoreCondition=XS.XmlIgnoreCondition.WhenWritingDefault", "Metadata", "D");
            var (output, run) = Generate(source, imported ? References.Append(MetadataReference.CreateFromImage(component)) : References); run.Diagnostics.ShouldBeEmpty();
            var load = new AssemblyLoadContext("ignore-conditions", true);
            try
            {
                var models = imported ? load.LoadFromStream(new MemoryStream(component)) : null;
                var assembly = load.LoadFromStream(new MemoryStream(Emit(output))); var type = (models ?? assembly).GetType("Model", true)!;
                var value = Activator.CreateInstance(type)!;
                var reflected = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(type)!;
                S.Serialize(value, new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault }, reflected).ShouldBe("<Model><Maybe>0</Maybe></Model>");
                foreach (string cn in new[] { "C", "D" })
                {
                    var ct = assembly.GetType(cn, true)!;
                    foreach (var context in new[] { (XmlSerializerContext)Activator.CreateInstance(ct)!, (XmlSerializerContext)Activator.CreateInstance(ct, new object?[] { null })!, (XmlSerializerContext)ct.GetProperty("Default")!.GetValue(null)! })
                    {
                        context.Options.DefaultIgnoreCondition.ShouldBe(XmlIgnoreCondition.WhenWritingDefault); context.Options.IsReadOnly.ShouldBeTrue();
                        S.Serialize(value, type, context).ShouldBe("<Model><Maybe>0</Maybe></Model>");
                        var info = context.GetTypeInfo(type)!; info.Properties.ShouldAllMatch(p => p.IsRequired.ShouldBeFalse());
                        var op = new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull };
                        var xml = XElement.Parse(S.Serialize(value, op, info)); xml.Element("Zero").ShouldNotBeNull(); xml.Element("Buffer").ShouldNotBeNull(); xml.Element("Name").ShouldBeNull();
                    }
                    var supplied = new XmlSerializerOptions(); var owner = (XmlSerializerContext)Activator.CreateInstance(ct, supplied)!;
                    owner.Options.ShouldBeSameAs(supplied); supplied.IsReadOnly.ShouldBeTrue(); supplied.DefaultIgnoreCondition.ShouldBe(XmlIgnoreCondition.Never);
                    XElement.Parse(S.Serialize(value, type, owner)).Element("Name").ShouldNotBeNull();
                    var incoming = S.Deserialize("<Model><Zero>0</Zero><Name xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></Model>", type, owner)!;
                    type.GetProperty("Name")!.GetValue(incoming).ShouldBeNull(); type.GetProperty("Zero")!.GetValue(incoming).ShouldBe(0);
                }
            }
            finally { load.Unload(); }
        }
    }

    [Test]
    public void Incremental_setting_changes_revalidate_and_omission_restores_identical_source()
    {
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]); string? original = null;
        foreach (string setting in new[] { "", "DefaultIgnoreCondition=XS.XmlIgnoreCondition.Never", "DefaultIgnoreCondition=XS.XmlIgnoreCondition.WhenWritingDefault", "DefaultIgnoreCondition=(XS.XmlIgnoreCondition)1", "" })
        {
            var input = Input(Header + Model + Context(setting)); driver = driver.RunGeneratorsAndUpdateCompilation(input, out var output, out _);
            var run = driver.GetRunResult(); run.Results.ShouldHaveSingleItem().Exception.ShouldBeNull();
            if (setting.EndsWith(")1", StringComparison.Ordinal)) { run.Diagnostics.ShouldHaveSingleItem().Id.ShouldBe("CXMLG005"); run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldBeEmpty(); continue; }
            run.Diagnostics.ShouldBeEmpty(); string source = run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString(); Emit(output);
            if (setting.Length == 0) { if (original is null) original = source; else source.ShouldBe(original); source.ShouldNotContain("DefaultIgnoreCondition = ",Shouldly.Case.Sensitive); source.ShouldNotContain("CreateGeneratedOptions",Shouldly.Case.Sensitive); }
            else source.ShouldContain("DefaultIgnoreCondition = global::CoreXml.Serialization.XmlIgnoreCondition.",Shouldly.Case.Sensitive);
        }
    }
}
