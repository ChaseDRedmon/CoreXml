using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.SourceGeneration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class WriteCostVerificationRegressionTests
{
    private static readonly MetadataReference[] References = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
        .Split(Path.PathSeparator)
        .Select(p => MetadataReference.CreateFromFile(p))
        .Append(MetadataReference.CreateFromFile(typeof(XmlSerializerContext).Assembly.Location))
        .Append(MetadataReference.CreateFromFile(typeof(CSharpCompilation).Assembly.Location))
        .Append(MetadataReference.CreateFromFile(typeof(Compilation).Assembly.Location))
        .ToArray();

    [Fact]
    public void Utf8XmlWriter_omitting_Text_for_empty_string_self_closes_while_Text_empty_commits_start_tag()
    {
        var omitted = new ArrayBufferWriter<byte>();
        var w1 = new Utf8XmlWriter(omitted, maxDepth: 2, maxNameLength: 64, maxAttributes: 2, maxDocumentBytes: 1024, namespaceMode: true);
        w1.StartElement("WriteCostSample");
        w1.StartElement("Name");
        w1.EndElement();
        w1.EndElement();
        w1.Complete();
        Assert.Equal("<WriteCostSample><Name/></WriteCostSample>", Encoding.UTF8.GetString(omitted.WrittenSpan));

        var explicitText = new ArrayBufferWriter<byte>();
        var w2 = new Utf8XmlWriter(explicitText, maxDepth: 2, maxNameLength: 64, maxAttributes: 2, maxDocumentBytes: 1024, namespaceMode: true);
        w2.StartElement("WriteCostSample");
        w2.StartElement("Name");
        w2.Text("");
        w2.EndElement();
        w2.EndElement();
        w2.Complete();
        Assert.Equal("<WriteCostSample><Name></Name></WriteCostSample>", Encoding.UTF8.GetString(explicitText.WrittenSpan));
    }

    [Fact]
    public void WriteCostGenerator_empty_string_omits_Text_and_WriteString_to_self_close()
    {
        string generatorSource = File.ReadAllText(Path.Combine(FindSourceRoot(),
            "benchmarks/System.Text.Xml.Benchmarks.WriteCostGenerator/WriteCostGenerator.cs"));

        const string implicitUsings = """
            global using System;
            global using System.Collections.Generic;
            global using System.IO;
            global using System.Linq;
            """;

        var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
        var generatorCompilation = CSharpCompilation.Create("WriteCostGeneratorProbe",
            [CSharpSyntaxTree.ParseText(implicitUsings, parseOptions), CSharpSyntaxTree.ParseText(generatorSource, parseOptions)],
            References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        using var generatorPe = new MemoryStream();
        var genEmit = generatorCompilation.Emit(generatorPe);
        Assert.True(genEmit.Success, string.Join(Environment.NewLine, genEmit.Diagnostics));

        var generatorLoad = new AssemblyLoadContext("write-cost-gen-" + Guid.NewGuid(), isCollectible: true);
        try
        {
            generatorPe.Position = 0;
            Assembly genAsm = generatorLoad.LoadFromStream(generatorPe);
            Type genType = genAsm.GetType("System.Text.Xml.Benchmarks.WriteCostGenerator.WriteCostGenerator", throwOnError: true)!;
            var writeCostGenerator = (ISourceGenerator)Activator.CreateInstance(genType)!;

            const string modelAndDriver = """
                #nullable enable
                using System;
                using System.Buffers;
                using System.Text;
                using System.Text.Xml;
                using System.Text.Xml.Serialization;

                public sealed class WriteCostSample
                {
                    public int Id { get; set; }
                    public string Name { get; set; } = "";
                    public bool Enabled { get; set; }
                }

                public static class WriteCostBenchmarks { }

                [XmlSerializable(typeof(WriteCostSample))]
                public partial class WriteCostContext : XmlSerializerContext;

                public static class ProbeRunner
                {
                    public static (string Utf8, string DirectString, string MetadataString) Run(int id, string name, bool enabled)
                    {
                        var sample = new WriteCostSample { Id = id, Name = name, Enabled = enabled };
                        var sink = new ArrayBufferWriter<byte>();
                        GeneratedWriteCostHandler.WriteUtf8(sink, sample);
                        var options = new XmlSerializerOptions { TypeInfoResolver = WriteCostContext.Default };
                        return (
                            Encoding.UTF8.GetString(sink.WrittenSpan),
                            GeneratedWriteCostHandler.Serialize(sample),
                            XmlSerializer.Serialize(sample, options));
                    }
                }
                """;

            var hostCompilation = CSharpCompilation.Create("WriteCostHostProbe",
                [CSharpSyntaxTree.ParseText(modelAndDriver, parseOptions)],
                References,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

            GeneratorDriver driver = CSharpGeneratorDriver.Create(
                [writeCostGenerator, new XmlSerializerGenerator().AsSourceGenerator()],
                parseOptions: parseOptions);
            driver = driver.RunGeneratorsAndUpdateCompilation(hostCompilation, out Compilation outputCompilation, out _);
            GeneratorDriverRunResult run = driver.GetRunResult();
            Assert.Empty(run.Diagnostics);

            string generatedHandler = run.Results
                .SelectMany(r => r.GeneratedSources)
                .Single(s => string.Equals(s.HintName, "GeneratedWriteCostHandler.g.cs", StringComparison.Ordinal))
                .SourceText.ToString();
            Assert.Contains("if (member1.Length > 0)", generatedHandler);

            using var hostPe = new MemoryStream();
            var hostEmit = outputCompilation.Emit(hostPe);
            Assert.True(hostEmit.Success, string.Join(Environment.NewLine, hostEmit.Diagnostics));

            var hostLoad = new AssemblyLoadContext("write-cost-host-" + Guid.NewGuid(), isCollectible: true);
            try
            {
                hostPe.Position = 0;
                Assembly hostAsm = hostLoad.LoadFromStream(hostPe);
                MethodInfo runMethod = hostAsm.GetType("ProbeRunner", throwOnError: true)!.GetMethod("Run", BindingFlags.Public | BindingFlags.Static)!;

                // Empty string: WriteUtf8 uses public Utf8XmlWriter (_spaceBeforeEmptyClose = false) -> <Name/>,
                // while Serialize (BCL XmlWriter) and XmlSerializer.Serialize emit <Name />.
                var empty = ((string Utf8, string DirectString, string MetadataString))runMethod.Invoke(null, [int.MinValue, "", false])!;
                Assert.Equal("<WriteCostSample><Id>-2147483648</Id><Name/><Enabled>false</Enabled></WriteCostSample>", empty.Utf8);
                Assert.Equal("<WriteCostSample><Id>-2147483648</Id><Name /><Enabled>false</Enabled></WriteCostSample>", empty.DirectString);
                Assert.Equal("<WriteCostSample><Id>-2147483648</Id><Name /><Enabled>false</Enabled></WriteCostSample>", empty.MetadataString);

                // Null string: xsi:nil="true"
                var nulled = ((string Utf8, string DirectString, string MetadataString))runMethod.Invoke(null, [int.MaxValue, null!, true])!;
                Assert.Equal("<WriteCostSample><Id>2147483647</Id><Name xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"/><Enabled>true</Enabled></WriteCostSample>", nulled.Utf8);
                Assert.Equal("<WriteCostSample><Id>2147483647</Id><Name xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" /><Enabled>true</Enabled></WriteCostSample>", nulled.DirectString);
                Assert.Equal("<WriteCostSample><Id>2147483647</Id><Name xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" /><Enabled>true</Enabled></WriteCostSample>", nulled.MetadataString);

                // Non-empty escaped string
                var text = ((string Utf8, string DirectString, string MetadataString))runMethod.Invoke(null, [-42, "Ω😀 <&> \"'\r\n\t", true])!;
                const string expectedText = "<WriteCostSample><Id>-42</Id><Name>Ω😀 &lt;&amp;&gt; \"'&#xD;\n\t</Name><Enabled>true</Enabled></WriteCostSample>";
                Assert.Equal(expectedText, text.Utf8);
                Assert.Equal(expectedText, text.DirectString);
                Assert.Equal(expectedText, text.MetadataString);
            }
            finally
            {
                hostLoad.Unload();
            }
        }
        finally
        {
            generatorLoad.Unload();
        }
    }

    private static string FindSourceRoot()
    {
        string? root = Environment.GetEnvironmentVariable("STX_XML_TEST_SOURCE_ROOT");
        if (root is not null) return root;
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "System.Text.Xml.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Unable to locate repository root.");
    }
}
