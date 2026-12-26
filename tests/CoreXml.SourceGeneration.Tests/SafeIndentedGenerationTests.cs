using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using CoreXml.SourceGeneration;
using CoreXml.TestSupport;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using Xunit;
using S = CoreXml.XmlSerializer;

namespace CoreXml.Tests;

public sealed class SafeIndentedGenerationTests
{
    private static readonly string N = Environment.NewLine;
    private static readonly System.Collections.Immutable.ImmutableArray<MetadataReference> Refs = RoslynTestReferences.Full;
    private const string Globals = "global using System;global using System.Collections.Generic;global using CoreXml;global using CoreXml.Serialization;";
    // Registered roots are ordinary public nonnested nongeneric classes, never standalone dictionaries/scalars.
    private const string Models = """
        [XmlRoot("r")]
        public class LayoutModel
        {
            [XmlAttribute("space", Namespace="http://www.w3.org/XML/1998/namespace")] public string? Space { get; set; }
            public int A { get; set; } = 1;
            public Dictionary<string,int> Map { get; set; } = new() { ["k"] = 7 };
            public LayoutPayload C { get; set; } = new();
        }
        public class LayoutPayload { public int Value { get; set; } = 2; }
        """;
    private static string Registration(string mode) => "[XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode." + mode + ",WriteIndented=true)][XmlSerializable(typeof(LayoutModel))]public partial class LayoutContext:XmlSerializerContext{}";

    [Fact]
    public void Source_and_imported_PE_both_modes_execute_all_eighteen_routes_defaults_supplied_options_and_opaque_preserve()
    {
        EmittedImage models = Emit(Input([Models])); // In-memory by default; closed whole-source/PE/PDB archive when STX_XML_ARCHIVE_TEST_IMAGES=1.
        foreach (bool imported in new[] { false, true }) foreach (string mode in new[] { "Default", "Metadata" })
        {
            var input = Input(imported ? [Registration(mode)] : [Models, Registration(mode)], imported ? Refs.Append(models.ToReference()) : Refs);
            var (output, run) = Generate(input); Assert.Empty(run.Diagnostics);
            string generated = Assert.Single(Assert.Single(run.Results).GeneratedSources).SourceText.ToString();
            Assert.Contains("WriteIndented = true", generated); Assert.Contains("XmlTypeInfo<global::LayoutModel>", generated);
            EmittedImage image = Emit(output); var load = new AssemblyLoadContext("safe-layout-" + mode, true);
            try
            {
                Assembly? modelAssembly = imported ? Load(load, models) : null;
                var assembly = Load(load, image); modelAssembly ??= assembly;
                var contextType = assembly.GetType("LayoutContext", true)!;
                var model = modelAssembly.GetType("LayoutModel", true)!; var payload = modelAssembly.GetType("LayoutPayload", true)!;
                var value = Activator.CreateInstance(model)!;
                var defaults = (XmlSerializerContext)contextType.GetProperty("Default")!.GetValue(null)!;
                var definition = defaults.GetTypeInfo(model)!;
                Assert.True(defaults.Options.WriteIndented); Assert.True(defaults.Options.IsReadOnly); Assert.Same(defaults, defaults.Options.TypeInfoResolver);
                Routes(model, value, defaults.Options, definition, defaults, Wire(true, false, false));
                foreach (object?[] args in new object?[][] { [], [null] })
                {
                    var lazyDefaults = (XmlSerializerContext)Activator.CreateInstance(contextType, args)!;
                    Assert.True(lazyDefaults.Options.WriteIndented); Assert.Same(definition, lazyDefaults.GetTypeInfo(model));
                }
                foreach (bool indented in new[] { false, true }) foreach (bool opaque in new[] { false, true }) foreach (bool preserve in new[] { false, true })
                {
                    model.GetProperty("Space")!.SetValue(value, preserve ? "preserve" : null);
                    var options = new XmlSerializerOptions { WriteIndented = indented };
                    var converter = new PayloadConverter(payload); if (opaque) options.Converters.Add(converter);
                    var supplied = (XmlSerializerContext)Activator.CreateInstance(contextType, [options])!;
                    Assert.Same(options, supplied.Options); Assert.True(options.IsReadOnly); Assert.Equal(indented, options.WriteIndented);
                    Assert.Same(definition, supplied.GetTypeInfo(model)); Assert.Same(supplied, options.TypeInfoResolver);
                    string expected = Wire(indented, opaque, preserve);
                    string actual = Routes(model, value, options, definition, supplied, expected);
                    if (opaque) { Assert.Equal(18, converter.Writes); Assert.All(converter.Options, o => Assert.Same(options, o)); }
                    else Assert.Equal(0, converter.Writes);
                    var tree = XElement.Parse(actual, LoadOptions.PreserveWhitespace);
                    Assert.Equal(new[] { "A", "Map", "C" }, tree.Elements().Select(e => e.Name.LocalName), StringComparer.Ordinal);
                    Assert.Equal("7", tree.Element("Map")!.Element("Entry")!.Element("Value")!.Value);
                    Assert.Equal("k", tree.Element("Map")!.Element("Entry")!.Attribute("key")!.Value);
                    if (opaque)
                    {
                        var nodes = tree.Element("C")!.Nodes().ToArray(); Assert.Equal(2, nodes.Length);
                        Assert.Equal("e", Assert.IsType<XElement>(nodes[0]).Name.LocalName); Assert.Equal("tail", Assert.IsType<XText>(nodes[1]).Value);
                    }
                    if (preserve) Assert.All(tree.Nodes(), n => Assert.IsType<XElement>(n));
                    Assert.True(defaults.Options.WriteIndented); Assert.Empty(defaults.Options.Converters);
                }
                model.GetProperty("Space")!.SetValue(value, null);
                // Definition has no options owner: opposite operation options win, even using default context metadata/resolver.
                foreach (bool indented in new[] { false, true })
                {
                    var operation = new XmlSerializerOptions { WriteIndented = indented, TypeInfoResolver = defaults };
                    Assert.Equal(Wire(indented, false, false), S.Serialize(value, operation, definition));
                    Assert.Equal(Encoding.UTF8.GetBytes(Wire(indented, false, false)), S.SerializeToUtf8Bytes(value, operation, definition));
                    Assert.Same(defaults, operation.TypeInfoResolver); Assert.True(defaults.Options.WriteIndented);
                    Assert.Same(definition, operation.GetTypeInfo(model));
                    var copy = new XmlSerializerOptions(operation); Assert.False(copy.IsReadOnly); Assert.Same(defaults, copy.TypeInfoResolver);
                    var rejection = Assert.Throws<TargetInvocationException>(() => Activator.CreateInstance(contextType, [copy]));
                    Assert.IsType<InvalidOperationException>(rejection.InnerException); Assert.False(copy.IsReadOnly);
                }
            }
            finally { load.Unload(); }
        }
    }

    [Fact]
    public void Whole_generated_text_is_stable_with_unused_models_and_failed_emits_are_retained_before_any_correction()
    {
        foreach (string mode in new[] { "Default", "Metadata" })
        {
            var (a, ar) = Generate(Input([Models, Registration(mode)]));
            var (b, br) = Generate(Input([Models, Registration(mode), "public class UnusedLayout { public int Other { get; set; } }"]));
            Assert.Empty(ar.Diagnostics); Assert.Empty(br.Diagnostics);
            Assert.Equal(Encoding.UTF8.GetBytes(Assert.Single(Assert.Single(ar.Results).GeneratedSources).SourceText.ToString()),
                Encoding.UTF8.GetBytes(Assert.Single(Assert.Single(br.Results).GeneratedSources).SourceText.ToString()));
            Emit(a); Emit(b);
            // Deliberately invalid compilation is archived whole, including its failed PE/PDB, with no salvage overwrite.
            var (failed, run) = Generate(Input([Models, Registration(mode), "public class BrokenLayout { public MissingLayoutType Value { get; set; } }"]));
            Assert.Empty(run.Diagnostics); Emit(failed, success: false);
        }
    }

    private static string Wire(bool indented, bool opaque, bool preserve)
    {
        string c = opaque ? "<C><e />tail</C>" : indented && !preserve ? "<C>" + N + "    <Value>2</Value>" + N + "  </C>" : "<C><Value>2</Value></C>";
        if (preserve || !indented) return "<r" + (preserve ? " xml:space=\"preserve\"" : "") + "><A>1</A><Map><Entry key=\"k\"><Value>7</Value></Entry></Map>" + c + "</r>";
        return "<r>" + N + "  <A>1</A>" + N + "  <Map>" + N + "    <Entry key=\"k\">" + N + "      <Value>7</Value>" + N + "    </Entry>" + N + "  </Map>" + N + "  " + c + N + "</r>";
    }
    private static string Routes(Type model, object value, XmlSerializerOptions options, XmlTypeInfo definition, XmlSerializerContext context, string expected)
    {
        // The generic parameter is the actual source/PE model type, not object or a stand-in wrapper.
        return (string)typeof(SafeIndentedWritingTests).GetMethod(nameof(SafeIndentedWritingTests.AssertRoutes))!.MakeGenericMethod(model)
            .Invoke(null, [value, options, definition, context, expected])!;
    }
    private static CSharpCompilation Input(IEnumerable<string> sources, IEnumerable<MetadataReference>? references = null) => CSharpCompilation.Create("SafeLayout" + Guid.NewGuid().ToString("N"),
        sources.Prepend(Globals).Select((s, i) => CSharpSyntaxTree.ParseText(s, path: "input" + i + ".cs", encoding: Encoding.UTF8)), references ?? Refs,
        new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release, nullableContextOptions: NullableContextOptions.Enable));
    private static string DirectoryFor(string name)
    {
        string root = Environment.GetEnvironmentVariable("STX_XML_TEST_IMAGE_ROOT") ?? throw new InvalidOperationException("Set STX_XML_TEST_IMAGE_ROOT to a fresh exclusive artifact root.");
        string dir = Path.Combine(root, name + "-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir); return dir;
    }
    private static void Sources(Compilation compilation, string dir)
    {
        foreach (var pair in compilation.SyntaxTrees.Select((tree, i) => (tree, i)))
            File.WriteAllText(Path.Combine(dir, "source-" + pair.i + ".cs"), pair.tree.ToString(), new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(dir, "references.txt"), string.Join("\n", compilation.References.Select(r => r.Display)));
        File.WriteAllText(Path.Combine(dir, "options.txt"), "OptimizationLevel=Release; NullableContextOptions=Enable; DebugInformationFormat=PortablePdb");
    }
    private readonly record struct EmittedImage(byte[] PeBytes, byte[] PdbBytes, string? Path)
    {
        public MetadataReference ToReference() =>
            Path is not null ? MetadataReference.CreateFromFile(Path) : MetadataReference.CreateFromImage(PeBytes);
    }
    private static (Compilation Output, GeneratorDriverRunResult Run) Generate(Compilation input)
    {
        string? dir = RoslynTestHarness.ArchiveImagesEnabled ? DirectoryFor(input.AssemblyName! + "-generator") : null;
        if (dir is not null) Sources(input, dir);
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
        driver = driver.RunGeneratorsAndUpdateCompilation(input, out var output, out _); var run = driver.GetRunResult();
        if (dir is not null)
        {
            foreach (var source in Assert.Single(run.Results).GeneratedSources)
                File.WriteAllText(System.IO.Path.Combine(dir, source.HintName), source.SourceText.ToString(), new UTF8Encoding(false));
            File.WriteAllText(System.IO.Path.Combine(dir, "diagnostics.txt"), string.Join("\n", run.Diagnostics));
        }
        Assert.Null(Assert.Single(run.Results).Exception); return (output, run);
    }
    private static EmittedImage Emit(Compilation compilation, bool success = true)
    {
        if (!RoslynTestHarness.ArchiveImagesEnabled)
        {
            using var pe = new MemoryStream();
            using var pdb = new MemoryStream();
            EmitResult memResult = compilation.Emit(pe, pdb, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb));
            Assert.Equal(success, memResult.Success);
            if (success) Assert.DoesNotContain(memResult.Diagnostics, d => d.Severity >= DiagnosticSeverity.Warning);
            return new EmittedImage(pe.ToArray(), pdb.ToArray(), Path: null);
        }
        string dir = DirectoryFor(compilation.AssemblyName! + "-emit"); Sources(compilation, dir);
        string path = Path.Combine(dir, compilation.AssemblyName + ".dll");
        EmitResult result;
        using (var pe = new FileStream(path, FileMode.CreateNew))
        using (var pdb = new FileStream(Path.ChangeExtension(path, ".pdb"), FileMode.CreateNew))
            result = compilation.Emit(pe, pdb, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb));
        File.WriteAllText(Path.Combine(dir, "diagnostics.txt"), string.Join("\n", result.Diagnostics));
        Assert.Equal(success, result.Success);
        if (success) Assert.DoesNotContain(result.Diagnostics, d => d.Severity >= DiagnosticSeverity.Warning);
        return new EmittedImage([], [], path); // No metadata reference, load or invocation precedes closed source/generated-text/PE/PDB files.
    }
    private static Assembly Load(AssemblyLoadContext load, EmittedImage image)
    {
        if (image.Path is not null)
        {
            using var pe = File.OpenRead(image.Path); using var pdb = File.OpenRead(Path.ChangeExtension(image.Path, ".pdb"));
            return load.LoadFromStream(pe, pdb);
        }
        using var peMem = new MemoryStream(image.PeBytes, writable: false);
        using var pdbMem = new MemoryStream(image.PdbBytes, writable: false);
        return load.LoadFromStream(peMem, pdbMem);
    }
    private sealed class PayloadConverter(Type payload) : XmlConverter
    {
        public int Writes; public readonly List<XmlSerializerOptions> Options = [];
        public override Type Type => payload;
        internal override object? ReadCore(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) => throw new NotSupportedException();
        internal override bool IsDefaultValue(object value) => throw new Exception("Unexpected default comparison");
        internal override void WriteCore(global::CoreXml.CoreXmlWriter writer, object value, XmlSerializerOptions options)
        {
            Writes++; Options.Add(options); Assert.False(writer.Settings!.Indent);
            writer.WriteStartElement("e"); writer.WriteEndElement(); writer.WriteString("tail");
        }
    }
}
