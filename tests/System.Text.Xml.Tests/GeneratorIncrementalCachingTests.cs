using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using System.Text.Xml.SourceGeneration;
using Xunit;

namespace System.Text.Xml.Tests;

public sealed class GeneratorIncrementalCachingTests
{
    private static MetadataReference[] CreateMetadataReferences()
    {
        string corePath = typeof(XmlSerializerOptions).Assembly.Location;
        return ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Distinct(StringComparer.Ordinal)
            .Where(p => !string.Equals(p, corePath, StringComparison.Ordinal))
            .Select(p => MetadataReference.CreateFromFile(p))
            .Append(MetadataReference.CreateFromFile(corePath))
            .ToArray();
    }

    [Fact]
    public void HealthyContext_UnrelatedEdit_CachesSourceOutputWithoutRegeneration()
    {
        var refs = CreateMetadataReferences();
        const string modelAndContextCs = """
            #nullable enable
            using System.Collections.Generic;
            using System.Text.Xml.Serialization;
            namespace IncCacheTest
            {
                [XmlRoot("item", Namespace = "urn:inc")]
                public sealed class Item
                {
                    [XmlAttribute("id")]
                    public int Id { get; set; }
                    [XmlElement("name", Namespace = "urn:inc")]
                    public string Name { get; set; } = "";
                }

                [XmlRoot("order", Namespace = "urn:inc")]
                public sealed class Order
                {
                    [XmlElement("items", Namespace = "urn:inc", IsUnwrapped = true)]
                    public List<Item> Items { get; set; } = new();
                    [XmlElement("payload", Namespace = "urn:inc")]
                    public byte[]? Payload { get; set; }
                }

                [XmlSerializable(typeof(Order))]
                public partial class OrderContext : XmlSerializerContext;
            }
            """;

        var modelTree = CSharpSyntaxTree.ParseText(modelAndContextCs, path: "Models.cs");
        var helperV1 = CSharpSyntaxTree.ParseText("public static class Helper { public static int Value() => 1; }", path: "Helper.cs");
        var helperV2 = CSharpSyntaxTree.ParseText("public static class Helper { public static int Value() => 42; }", path: "Helper.cs");

        var comp1 = CSharpCompilation.Create("IncCache", [modelTree, helperV1], refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var driverOpts = new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true);
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()], driverOptions: driverOpts);

        driver = driver.RunGenerators(comp1);
        var run1 = Assert.Single(driver.GetRunResult().Results);
        Assert.Empty(run1.Diagnostics);
        var src1 = Assert.Single(run1.GeneratedSources);

        var comp2 = comp1.ReplaceSyntaxTree(helperV1, helperV2);
        driver = driver.RunGenerators(comp2);
        var run2 = Assert.Single(driver.GetRunResult().Results);
        Assert.Empty(run2.Diagnostics);
        var src2 = Assert.Single(run2.GeneratedSources);
        Assert.Equal(src1.HintName, src2.HintName);
        Assert.Equal(src1.SourceText.ToString(), src2.SourceText.ToString());

        // Verify Roslyn's incremental source-output step hit Cached/Unchanged on the unrelated edit.
        Assert.True(run2.TrackedOutputSteps.TryGetValue(IncrementalStepNames.SourceOutput, out var outputSteps));
        Assert.NotEmpty(outputSteps);
        foreach (var step in outputSteps)
        {
            foreach (var output in step.Outputs)
            {
                Assert.True(
                    output.Reason is IncrementalStepRunReason.Cached or IncrementalStepRunReason.Unchanged,
                    $"Expected Cached or Unchanged on unrelated edit, but got {output.Reason}.");
            }
        }
    }

    [Fact]
    public void MultiContext_EditingOneModel_KeepsSiblingContextCached()
    {
        var refs = CreateMetadataReferences();
        const string alphaCsV1 = """
            #nullable enable
            using System.Text.Xml.Serialization;
            namespace MultiCtx
            {
                [XmlRoot("alpha")]
                public sealed class Alpha { public string A { get; set; } = ""; }
                [XmlSerializable(typeof(Alpha))]
                public partial class AlphaContext : XmlSerializerContext;
            }
            """;
        const string alphaCsV2 = """
            #nullable enable
            using System.Text.Xml.Serialization;
            namespace MultiCtx
            {
                [XmlRoot("alpha")]
                public sealed class Alpha { public string A { get; set; } = ""; public int B { get; set; } }
                [XmlSerializable(typeof(Alpha))]
                public partial class AlphaContext : XmlSerializerContext;
            }
            """;
        const string betaCs = """
            #nullable enable
            using System.Text.Xml.Serialization;
            namespace MultiCtx
            {
                [XmlRoot("beta")]
                public sealed class Beta { public int Count { get; set; } }
                [XmlSerializable(typeof(Beta))]
                public partial class BetaContext : XmlSerializerContext;
            }
            """;

        var alphaTreeV1 = CSharpSyntaxTree.ParseText(alphaCsV1, path: "Alpha.cs");
        var alphaTreeV2 = CSharpSyntaxTree.ParseText(alphaCsV2, path: "Alpha.cs");
        var betaTree = CSharpSyntaxTree.ParseText(betaCs, path: "Beta.cs");

        var comp1 = CSharpCompilation.Create("MultiCtxAsm", [alphaTreeV1, betaTree], refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var driverOpts = new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true);
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()], driverOptions: driverOpts);

        driver = driver.RunGenerators(comp1);
        var run1 = Assert.Single(driver.GetRunResult().Results);
        Assert.Empty(run1.Diagnostics);
        Assert.Equal(2, run1.GeneratedSources.Length);
        string betaBefore = run1.GeneratedSources.Single(s => s.SourceText.ToString().Contains("partial class BetaContext", StringComparison.Ordinal)).SourceText.ToString();

        var comp2 = comp1.ReplaceSyntaxTree(alphaTreeV1, alphaTreeV2);
        driver = driver.RunGenerators(comp2);
        var run2 = Assert.Single(driver.GetRunResult().Results);
        Assert.Empty(run2.Diagnostics);
        Assert.Equal(2, run2.GeneratedSources.Length);
        string alphaAfter = run2.GeneratedSources.Single(s => s.SourceText.ToString().Contains("partial class AlphaContext", StringComparison.Ordinal)).SourceText.ToString();
        string betaAfter = run2.GeneratedSources.Single(s => s.SourceText.ToString().Contains("partial class BetaContext", StringComparison.Ordinal)).SourceText.ToString();

        Assert.Contains("\"B\"", alphaAfter, StringComparison.Ordinal);
        Assert.Equal(betaBefore, betaAfter);

        Assert.True(run2.TrackedOutputSteps.TryGetValue(IncrementalStepNames.SourceOutput, out var outputSteps));
        var reasons = outputSteps.SelectMany(s => s.Outputs).Select(o => o.Reason).ToArray();
        Assert.Contains(IncrementalStepRunReason.Modified, reasons);
        Assert.Contains(reasons, r => r is IncrementalStepRunReason.Cached or IncrementalStepRunReason.Unchanged);
    }

    [Fact]
    public void MetadataImportedModel_ReplacedCompilation_IsNotPinnedByCaches()
    {
        var refs = CreateMetadataReferences();

        // Compile an external model assembly so its INamedTypeSymbol is a long-lived PENamedTypeSymbol
        // reused across comp1 -> comp2 by Roslyn's ReferenceManager.
        const string externalModelCs = """
            #nullable enable
            using System.Text.Xml.Serialization;
            namespace ExternalModels
            {
                [XmlRoot("ext")]
                public sealed class ExternalDto
                {
                    public int Id { get; set; }
                    public string Name { get; set; } = "";
                }
            }
            """;
        var extComp = CSharpCompilation.Create(
            "ExternalModelsAsm",
            [CSharpSyntaxTree.ParseText(externalModelCs, path: "ExternalDto.cs")],
            refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var peStream = new MemoryStream();
        var emitResult = extComp.Emit(peStream);
        Assert.True(emitResult.Success);
        MetadataReference extRef = MetadataReference.CreateFromImage(peStream.ToArray());
        var allRefs = refs.Append(extRef).ToArray();

        const string ctxCs = """
            #nullable enable
            using System.Text.Xml.Serialization;
            namespace ConsumerApp
            {
                [XmlSerializable(typeof(ExternalModels.ExternalDto))]
                public partial class ExternalContext : XmlSerializerContext;
            }
            """;
        var ctxTree = CSharpSyntaxTree.ParseText(ctxCs, path: "ExternalContext.cs");
        var helperV1 = CSharpSyntaxTree.ParseText("public static class H { public static int X => 1; }", path: "H.cs");
        var helperV2 = CSharpSyntaxTree.ParseText("public static class H { public static int X => 2; }", path: "H.cs");

        var (comp1Ref, comp2, driver) = RunTwoGenerationsNoInline(ctxTree, helperV1, helperV2, allRefs);

        for (int i = 0; i < 6 && comp1Ref.IsAlive; i++)
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
        }

        // Keep comp2 and driver alive past GC to prove shared PENamedTypeSymbol caches do not pin comp1.
        GC.KeepAlive(comp2);
        GC.KeepAlive(driver);
        Assert.False(comp1Ref.IsAlive, "Previous Compilation was unexpectedly pinned by generator caches via shared PENamedTypeSymbol.");
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static (WeakReference Comp1Ref, CSharpCompilation Comp2, GeneratorDriver Driver) RunTwoGenerationsNoInline(
        SyntaxTree ctxTree,
        SyntaxTree helperV1,
        SyntaxTree helperV2,
        MetadataReference[] allRefs)
    {
        var comp1 = CSharpCompilation.Create(
            "ConsumerAsm",
            [ctxTree, helperV1],
            allRefs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        GeneratorDriver d = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
        d = d.RunGenerators(comp1);
        Assert.Empty(Assert.Single(d.GetRunResult().Results).Diagnostics);
        Assert.Single(Assert.Single(d.GetRunResult().Results).GeneratedSources);

        var c2 = comp1.ReplaceSyntaxTree(helperV1, helperV2);
        d = d.RunGenerators(c2);
        Assert.Empty(Assert.Single(d.GetRunResult().Results).Diagnostics);
        Assert.Single(Assert.Single(d.GetRunResult().Results).GeneratedSources);

        return (new WeakReference(comp1), c2, d);
    }

    private static class IncrementalStepNames
    {
        public const string SourceOutput = "SourceOutput";
    }
}
