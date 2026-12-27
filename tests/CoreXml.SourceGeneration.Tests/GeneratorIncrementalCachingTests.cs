using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using CoreXml.SourceGeneration;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

public sealed class GeneratorIncrementalCachingTests
{
    private static System.Collections.Immutable.ImmutableArray<MetadataReference> CreateMetadataReferences() =>
        CoreXml.TestSupport.RoslynTestReferences.Full;

    [Test]
    public void HealthyContext_UnrelatedEdit_CachesSourceOutputWithoutRegeneration()
    {
        var refs = CreateMetadataReferences();
        const string modelAndContextCs = """
            #nullable enable
            using System.Collections.Generic;
            using CoreXml.Serialization;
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
        var run1 = driver.GetRunResult().Results.ShouldHaveSingleItem();
        run1.Diagnostics.ShouldBeEmpty();
        var src1 = run1.GeneratedSources.ShouldHaveSingleItem();

        var comp2 = comp1.ReplaceSyntaxTree(helperV1, helperV2);
        driver = driver.RunGenerators(comp2);
        var run2 = driver.GetRunResult().Results.ShouldHaveSingleItem();
        run2.Diagnostics.ShouldBeEmpty();
        var src2 = run2.GeneratedSources.ShouldHaveSingleItem();
        src2.HintName.ShouldBe(src1.HintName);
        src2.SourceText.ToString().ShouldBe(src1.SourceText.ToString());

        // Verify Roslyn's incremental source-output step hit Cached/Unchanged on the unrelated edit.
        run2.TrackedOutputSteps.TryGetValue(IncrementalStepNames.SourceOutput, out var outputSteps).ShouldBeTrue();
        outputSteps.ShouldNotBeEmpty();
        foreach (var step in outputSteps)
        {
            foreach (var output in step.Outputs)
            {
                (output.Reason is IncrementalStepRunReason.Cached or IncrementalStepRunReason.Unchanged).ShouldBeTrue(                    $"Expected Cached or Unchanged on unrelated edit, but got {output.Reason}.");
            }
        }
    }

    [Test]
    public void MultiContext_EditingOneModel_KeepsSiblingContextCached()
    {
        var refs = CreateMetadataReferences();
        const string alphaCsV1 = """
            #nullable enable
            using CoreXml.Serialization;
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
            using CoreXml.Serialization;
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
            using CoreXml.Serialization;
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
        var run1 = driver.GetRunResult().Results.ShouldHaveSingleItem();
        run1.Diagnostics.ShouldBeEmpty();
        run1.GeneratedSources.Length.ShouldBe(2);
        string betaBefore = run1.GeneratedSources.Single(s => s.SourceText.ToString().Contains("partial class BetaContext", StringComparison.Ordinal)).SourceText.ToString();

        var comp2 = comp1.ReplaceSyntaxTree(alphaTreeV1, alphaTreeV2);
        driver = driver.RunGenerators(comp2);
        var run2 = driver.GetRunResult().Results.ShouldHaveSingleItem();
        run2.Diagnostics.ShouldBeEmpty();
        run2.GeneratedSources.Length.ShouldBe(2);
        string alphaAfter = run2.GeneratedSources.Single(s => s.SourceText.ToString().Contains("partial class AlphaContext", StringComparison.Ordinal)).SourceText.ToString();
        string betaAfter = run2.GeneratedSources.Single(s => s.SourceText.ToString().Contains("partial class BetaContext", StringComparison.Ordinal)).SourceText.ToString();

        alphaAfter.ShouldContain("\"B\"",Shouldly.Case.Sensitive);
        betaAfter.ShouldBe(betaBefore);

        run2.TrackedOutputSteps.TryGetValue(IncrementalStepNames.SourceOutput, out var outputSteps).ShouldBeTrue();
        var reasons = outputSteps.SelectMany(s => s.Outputs).Select(o => o.Reason).ToArray();
        reasons.ShouldContain(IncrementalStepRunReason.Modified);
        reasons.Any(r => r is IncrementalStepRunReason.Cached or IncrementalStepRunReason.Unchanged).ShouldBeTrue();
    }

    [Test]
    public void MetadataImportedModel_ReplacedCompilation_IsNotPinnedByCaches()
    {
        var refs = CreateMetadataReferences();

        // Compile an external model assembly so its INamedTypeSymbol is a long-lived PENamedTypeSymbol
        // reused across comp1 -> comp2 by Roslyn's ReferenceManager.
        const string externalModelCs = """
            #nullable enable
            using CoreXml.Serialization;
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
        emitResult.Success.ShouldBeTrue();
        MetadataReference extRef = MetadataReference.CreateFromImage(peStream.ToArray());
        var allRefs = refs.Append(extRef).ToArray();

        const string ctxCs = """
            #nullable enable
            using CoreXml.Serialization;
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
        comp1Ref.IsAlive.ShouldBeFalse("Previous Compilation was unexpectedly pinned by generator caches via shared PENamedTypeSymbol.");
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
        d.GetRunResult().Results.ShouldHaveSingleItem().Diagnostics.ShouldBeEmpty();
        d.GetRunResult().Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem();

        var c2 = comp1.ReplaceSyntaxTree(helperV1, helperV2);
        d = d.RunGenerators(c2);
        d.GetRunResult().Results.ShouldHaveSingleItem().Diagnostics.ShouldBeEmpty();
        d.GetRunResult().Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem();

        return (new WeakReference(comp1), c2, d);
    }

    private static class IncrementalStepNames
    {
        public const string SourceOutput = "SourceOutput";
    }
}
