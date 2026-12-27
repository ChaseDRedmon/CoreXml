using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.SourceGeneration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

public sealed class WriteCostVerificationRegressionTests
{
    private static readonly System.Collections.Immutable.ImmutableArray<MetadataReference> References =
        CoreXml.TestSupport.RoslynTestReferences.WithExtra(
            CoreXml.TestSupport.RoslynTestReferences.GetCachedFileReference(typeof(CSharpCompilation).Assembly.Location),
            CoreXml.TestSupport.RoslynTestReferences.GetCachedFileReference(typeof(Compilation).Assembly.Location));

    [Test]
    public void Utf8XmlWriter_omitting_Text_for_empty_string_self_closes_while_Text_empty_commits_start_tag()
    {
        var omitted = new ArrayBufferWriter<byte>();
        var w1 = new Utf8XmlWriter(omitted, maxDepth: 2, maxNameLength: 64, maxAttributes: 2, maxDocumentBytes: 1024, namespaceMode: true);
        w1.StartElement("WriteCostSample");
        w1.StartElement("Name");
        w1.EndElement();
        w1.EndElement();
        w1.Complete();
        Encoding.UTF8.GetString(omitted.WrittenSpan).ShouldBe("<WriteCostSample><Name/></WriteCostSample>");

        var explicitText = new ArrayBufferWriter<byte>();
        var w2 = new Utf8XmlWriter(explicitText, maxDepth: 2, maxNameLength: 64, maxAttributes: 2, maxDocumentBytes: 1024, namespaceMode: true);
        w2.StartElement("WriteCostSample");
        w2.StartElement("Name");
        w2.Text("");
        w2.EndElement();
        w2.EndElement();
        w2.Complete();
        Encoding.UTF8.GetString(explicitText.WrittenSpan).ShouldBe("<WriteCostSample><Name></Name></WriteCostSample>");
    }

    [Test]
    public void WriteCostGenerator_empty_string_omits_Text_and_WriteString_to_self_close()
    {
        string generatorSource = File.ReadAllText(Path.Combine(FindSourceRoot(),
            "benchmarks/CoreXml.Benchmarks.WriteCostGenerator/WriteCostGenerator.cs"));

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
        genEmit.Success.ShouldBeTrue(string.Join(Environment.NewLine, genEmit.Diagnostics));

        var generatorLoad = new AssemblyLoadContext("write-cost-gen-" + Guid.NewGuid(), isCollectible: true);
        try
        {
            generatorPe.Position = 0;
            Assembly genAsm = generatorLoad.LoadFromStream(generatorPe);
            Type genType = genAsm.GetType("CoreXml.Benchmarks.WriteCostGenerator.WriteCostGenerator", throwOnError: true)!;
            var writeCostGenerator = (ISourceGenerator)Activator.CreateInstance(genType)!;

            const string modelAndDriver = """
                #nullable enable
                using System;
                using System.Buffers;
                using System.Text;
                using CoreXml;
                using CoreXml.Serialization;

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
            run.Diagnostics.ShouldBeEmpty();

            string generatedHandler = run.Results
                .SelectMany(r => r.GeneratedSources)
                .Single(s => string.Equals(s.HintName, "GeneratedWriteCostHandler.g.cs", StringComparison.Ordinal))
                .SourceText.ToString();
            SyntaxNode handlerRoot = CSharpSyntaxTree.ParseText(generatedHandler).GetRoot();
            handlerRoot.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.IfStatementSyntax>()
                .Any(ifs => ifs.Condition is Microsoft.CodeAnalysis.CSharp.Syntax.BinaryExpressionSyntax bin &&
                            bin.IsKind(SyntaxKind.GreaterThanExpression) &&
                            string.Equals(bin.Left.ToString(), "member1.Length", StringComparison.Ordinal) &&
                            string.Equals(bin.Right.ToString(), "0", StringComparison.Ordinal))
                .ShouldBeTrue();

            using var hostPe = new MemoryStream();
            var hostEmit = outputCompilation.Emit(hostPe);
            hostEmit.Success.ShouldBeTrue(string.Join(Environment.NewLine, hostEmit.Diagnostics));

            var hostLoad = new AssemblyLoadContext("write-cost-host-" + Guid.NewGuid(), isCollectible: true);
            try
            {
                hostPe.Position = 0;
                Assembly hostAsm = hostLoad.LoadFromStream(hostPe);
                MethodInfo runMethod = hostAsm.GetType("ProbeRunner", throwOnError: true)!.GetMethod("Run", BindingFlags.Public | BindingFlags.Static)!;

                // Empty string: WriteUtf8 uses public Utf8XmlWriter (_spaceBeforeEmptyClose = false) -> <Name/>,
                // while Serialize (BCL XmlWriter) and XmlSerializer.Serialize emit <Name />.
                var empty = ((string Utf8, string DirectString, string MetadataString))runMethod.Invoke(null, [int.MinValue, "", false])!;
                empty.Utf8.ShouldBe("<WriteCostSample><Id>-2147483648</Id><Name/><Enabled>false</Enabled></WriteCostSample>");
                empty.DirectString.ShouldBe("<WriteCostSample><Id>-2147483648</Id><Name /><Enabled>false</Enabled></WriteCostSample>");
                empty.MetadataString.ShouldBe("<WriteCostSample><Id>-2147483648</Id><Name /><Enabled>false</Enabled></WriteCostSample>");

                // Null string: xsi:nil="true"
                var nulled = ((string Utf8, string DirectString, string MetadataString))runMethod.Invoke(null, [int.MaxValue, null!, true])!;
                nulled.Utf8.ShouldBe("<WriteCostSample><Id>2147483647</Id><Name xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"/><Enabled>true</Enabled></WriteCostSample>");
                nulled.DirectString.ShouldBe("<WriteCostSample><Id>2147483647</Id><Name xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" /><Enabled>true</Enabled></WriteCostSample>");
                nulled.MetadataString.ShouldBe("<WriteCostSample><Id>2147483647</Id><Name xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" /><Enabled>true</Enabled></WriteCostSample>");

                // Non-empty escaped string
                var text = ((string Utf8, string DirectString, string MetadataString))runMethod.Invoke(null, [-42, "Ω😀 <&> \"'\r\n\t", true])!;
                const string expectedText = "<WriteCostSample><Id>-42</Id><Name>Ω😀 &lt;&amp;&gt; \"'&#xD;\n\t</Name><Enabled>true</Enabled></WriteCostSample>";
                text.Utf8.ShouldBe(expectedText);
                text.DirectString.ShouldBe(expectedText);
                text.MetadataString.ShouldBe(expectedText);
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
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "CoreXml.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Unable to locate repository root.");
    }
}
