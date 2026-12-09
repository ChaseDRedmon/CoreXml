using System.Runtime.Loader;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Text.Xml.SourceGeneration;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class IgnoreConditionGenerationTests
{
    private static readonly PortableExecutableReference Core = MetadataReference.CreateFromFile(typeof(XmlSerializerContext).Assembly.Location,
        MetadataReferenceProperties.Assembly.WithAliases(["global", "xml"]));
    private static readonly MetadataReference[] References = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
        .Where(p => !string.Equals(p, Core.FilePath, StringComparison.Ordinal)).Select(p => MetadataReference.CreateFromFile(p)).Append(Core).ToArray();
    private const string Header = "extern alias xml;using System;using XS=xml::System.Text.Xml.Serialization;";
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
        var run = driver.GetRunResult(); Assert.Null(Assert.Single(run.Results).Exception); return (output, run);
    }
    private static byte[] Emit(Compilation output)
    {
        using var pe = new MemoryStream(); var result = output.Emit(pe); Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity >= DiagnosticSeverity.Warning); return pe.ToArray();
    }

    [Fact]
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
                Assert.NotEmpty(run.Diagnostics); Assert.All(run.Diagnostics, d => Assert.Equal("STXG005", d.Id));
                var text = Assert.Single(Assert.Single(run.Results).GeneratedSources).SourceText.ToString();
                Assert.Contains("partial class Healthy", text); Assert.DoesNotContain("partial class C ", text);
            }
            foreach (string setting in new[] { "DefaultIgnoreCondition=XS.XmlIgnoreCondition.Never,IgnoreNullValues=true",
                "IgnoreNullValues=false,DefaultIgnoreCondition=XS.XmlIgnoreCondition.WhenWritingDefault", "DefaultIgnoreCondition=XS.XmlIgnoreCondition.WhenWritingNull" })
            {
                var (output, run) = Generate(Header + Model + Context(setting, mode)); Assert.Empty(run.Diagnostics); Emit(output);
                Assert.Contains("DefaultIgnoreCondition = global::System.Text.Xml.Serialization.XmlIgnoreCondition.", Assert.Single(Assert.Single(run.Results).GeneratedSources).SourceText.ToString());
            }
        }
    }

    [Fact]
    public void Only_used_genuine_enum_literals_require_global_identity_in_source_and_PE_reference_graphs()
    {
        const string hider = "namespace System.Text.Xml.Serialization{public enum XmlIgnoreCondition{Never,WhenWritingDefault=2,WhenWritingNull=3}}";
        byte[] image = Emit(Input(hider));
        foreach (string mode in new[] { "Default", "Metadata" })
            foreach (bool imported in new[] { false, true })
            {
                var references = imported ? References.Append(MetadataReference.CreateFromImage(image)) : References;
                string source = Header + Model + (imported ? "" : hider);
                var (healthy, unused) = Generate(source + Context("", mode), references); Assert.Empty(unused.Diagnostics); Emit(healthy);
                foreach (string condition in new[] { "Never", "WhenWritingDefault", "WhenWritingNull" })
                {
                    var (_, used) = Generate(source + Context("DefaultIgnoreCondition=XS.XmlIgnoreCondition." + condition, mode) + Good, references);
                    Assert.Equal("STXG001", Assert.Single(used.Diagnostics).Id);
                    Assert.Contains("partial class Healthy", Assert.Single(Assert.Single(used.Results).GeneratedSources).SourceText.ToString());
                }
                var aliased = References.Append(MetadataReference.CreateFromImage(image, MetadataReferenceProperties.Assembly.WithAliases(["foreign"])));
                var (allowed, run) = Generate(Header + Model + Context("DefaultIgnoreCondition=XS.XmlIgnoreCondition.WhenWritingDefault", mode), aliased);
                Assert.Empty(run.Diagnostics); Emit(allowed);
            }
    }

    [Fact]
    public void Source_and_PE_metadata_execute_declared_omission_with_lazy_zero_null_defaults_and_actual_options_authority()
    {
        byte[] component = Emit(Input(Header + Model));
        foreach (bool imported in new[] { false, true })
        {
            string source = Header + (imported ? "" : Model) + Context("DefaultIgnoreCondition=XS.XmlIgnoreCondition.WhenWritingDefault") + Context("DefaultIgnoreCondition=XS.XmlIgnoreCondition.WhenWritingDefault", "Metadata", "D");
            var (output, run) = Generate(source, imported ? References.Append(MetadataReference.CreateFromImage(component)) : References); Assert.Empty(run.Diagnostics);
            var load = new AssemblyLoadContext("ignore-conditions", true);
            try
            {
                var models = imported ? load.LoadFromStream(new MemoryStream(component)) : null;
                var assembly = load.LoadFromStream(new MemoryStream(Emit(output))); var type = (models ?? assembly).GetType("Model", true)!;
                var value = Activator.CreateInstance(type)!;
                var reflected = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(type)!;
                Assert.Equal("<Model><Maybe>0</Maybe></Model>", S.Serialize(value, new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault }, reflected));
                foreach (string cn in new[] { "C", "D" })
                {
                    var ct = assembly.GetType(cn, true)!;
                    foreach (var context in new[] { (XmlSerializerContext)Activator.CreateInstance(ct)!, (XmlSerializerContext)Activator.CreateInstance(ct, new object?[] { null })!, (XmlSerializerContext)ct.GetProperty("Default")!.GetValue(null)! })
                    {
                        Assert.Equal(XmlIgnoreCondition.WhenWritingDefault, context.Options.DefaultIgnoreCondition); Assert.True(context.Options.IsReadOnly);
                        Assert.Equal("<Model><Maybe>0</Maybe></Model>", S.Serialize(value, type, context));
                        var info = context.GetTypeInfo(type)!; Assert.All(info.Properties, p => Assert.False(p.IsRequired));
                        var op = new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull };
                        var xml = XElement.Parse(S.Serialize(value, op, info)); Assert.NotNull(xml.Element("Zero")); Assert.NotNull(xml.Element("Buffer")); Assert.Null(xml.Element("Name"));
                    }
                    var supplied = new XmlSerializerOptions(); var owner = (XmlSerializerContext)Activator.CreateInstance(ct, supplied)!;
                    Assert.Same(supplied, owner.Options); Assert.True(supplied.IsReadOnly); Assert.Equal(XmlIgnoreCondition.Never, supplied.DefaultIgnoreCondition);
                    Assert.NotNull(XElement.Parse(S.Serialize(value, type, owner)).Element("Name"));
                    var incoming = S.Deserialize("<Model><Zero>0</Zero><Name xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></Model>", type, owner)!;
                    Assert.Null(type.GetProperty("Name")!.GetValue(incoming)); Assert.Equal(0, type.GetProperty("Zero")!.GetValue(incoming));
                }
            }
            finally { load.Unload(); }
        }
    }

    [Fact]
    public void Incremental_setting_changes_revalidate_and_omission_restores_identical_source()
    {
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]); string? original = null;
        foreach (string setting in new[] { "", "DefaultIgnoreCondition=XS.XmlIgnoreCondition.Never", "DefaultIgnoreCondition=XS.XmlIgnoreCondition.WhenWritingDefault", "DefaultIgnoreCondition=(XS.XmlIgnoreCondition)1", "" })
        {
            var input = Input(Header + Model + Context(setting)); driver = driver.RunGeneratorsAndUpdateCompilation(input, out var output, out _);
            var run = driver.GetRunResult(); Assert.Null(Assert.Single(run.Results).Exception);
            if (setting.EndsWith(")1", StringComparison.Ordinal)) { Assert.Equal("STXG005", Assert.Single(run.Diagnostics).Id); Assert.Empty(Assert.Single(run.Results).GeneratedSources); continue; }
            Assert.Empty(run.Diagnostics); string source = Assert.Single(Assert.Single(run.Results).GeneratedSources).SourceText.ToString(); Emit(output);
            if (setting.Length == 0) { if (original is null) original = source; else Assert.Equal(original, source); Assert.DoesNotContain("DefaultIgnoreCondition", source); }
            else Assert.Contains("DefaultIgnoreCondition = global::System.Text.Xml.Serialization.XmlIgnoreCondition.", source);
        }
    }
}
