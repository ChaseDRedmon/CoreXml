using System.Collections.Immutable;
using System.Reflection;
using System.Runtime.Loader;
using System.Runtime.Serialization;
using System.Text;
using CoreXml.Serialization;
using CoreXml.SourceGeneration;
using CoreXml.TestSupport;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Emit;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

public sealed class PerModelTryDeserializeFrameTests
{
    private const string NoInliningAttr = "global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.NoInlining)";

    private static (CSharpCompilation Output, string GeneratedSource, IEnumerable<MethodDeclarationSyntax> Methods) RunGenerator(string source)
    {
        SyntaxTree tree = CSharpSyntaxTree.ParseText(source, CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Latest));
        var references = new List<MetadataReference>(RoslynTestReferences.Full);
        var seen = new HashSet<string>(references.Select(static r => r.Display!).Where(static d => d is not null), StringComparer.OrdinalIgnoreCase);

        void AddAsm(Assembly asm)
        {
            if (!string.IsNullOrEmpty(asm.Location) && seen.Add(Path.GetFullPath(asm.Location)))
                references.Add(RoslynTestReferences.GetCachedFileReference(asm.Location));
        }

        AddAsm(typeof(DataContractAttribute).Assembly);
        AddAsm(typeof(ImmutableArray<>).Assembly);

        var compilation = CSharpCompilation.Create(
            "PerModelFrameGenTest",
            [tree],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        GeneratorDriver driver = CSharpGeneratorDriver.Create(new XmlSerializerGenerator());
        driver.RunGeneratorsAndUpdateCompilation(compilation, out Compilation outCompilation, out ImmutableArray<Diagnostic> genDiags);
        genDiags.Where(static d => d.Severity == DiagnosticSeverity.Error).ShouldBeEmpty();

        var csharpOut = (CSharpCompilation)outCompilation;
        csharpOut.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error).ShouldBeEmpty();

        var sb = new StringBuilder();
        var methods = new List<MethodDeclarationSyntax>();
        foreach (SyntaxTree st in csharpOut.SyntaxTrees.Skip(1))
        {
            sb.AppendLine(st.ToString());
            methods.AddRange(st.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>());
        }

        return (csharpOut, sb.ToString(), methods);
    }

    private static byte[] EmitAssembly(CSharpCompilation compilation)
    {
        using var ms = new MemoryStream();
        EmitResult emit = compilation.Emit(ms);
        emit.Success.ShouldBeTrue(string.Join(Environment.NewLine, emit.Diagnostics.Where(static d => d.Severity == DiagnosticSeverity.Error)));
        return ms.ToArray();
    }

    private static MethodDeclarationSyntax FindSpanTryDeserialize(IEnumerable<MethodDeclarationSyntax> methods)
    {
        return methods
            .Where(static m =>
                m.ExplicitInterfaceSpecifier is null &&
                string.Equals(m.Identifier.Text, "TryDeserialize", StringComparison.Ordinal) &&
                m.ParameterList.Parameters.Count == 3 &&
                m.ParameterList.Parameters[1].Type is { } t &&
                t.ToString().Contains("ReadOnlySpan", StringComparison.Ordinal))
            .ShouldHaveSingleItem();
    }

    private static bool HasNoInliningAttribute(MethodDeclarationSyntax method)
    {
        return method.AttributeLists
            .SelectMany(static list => list.Attributes)
            .Any(static attr => attr.ToString().Contains("MethodImplOptions.NoInlining", StringComparison.Ordinal));
    }

    [Test]
    public void MultiModelContext_ExtractsNoInliningPerModelReadFrames_AndRoundTrips()
    {
        const string src = """
            #nullable enable
            using System.Collections.Generic;
            using CoreXml.Serialization;

            public sealed class AlphaDto
            {
                public int Id { get; set; }
                public string Name { get; set; } = "";
            }

            public sealed class BetaDto
            {
                public long Code { get; set; }
                public bool Active { get; set; }
            }

            public struct PointDto
            {
                public int X { get; set; }
                public int Y { get; set; }
            }

            [XmlSerializable(typeof(AlphaDto))]
            [XmlSerializable(typeof(BetaDto))]
            [XmlSerializable(typeof(PointDto))]
            [XmlSerializable(typeof(List<int>))]
            public partial class MultiModelCtx : XmlSerializerContext;
            """;

        (CSharpCompilation output, string generated, IEnumerable<MethodDeclarationSyntax> methods) = RunGenerator(src);
        var methodList = methods.ToList();

        generated.ShouldContain(NoInliningAttr, Shouldly.Case.Sensitive);

        MethodDeclarationSyntax tryDeserialize = FindSpanTryDeserialize(methodList);
        tryDeserialize.Body!.ToString().ShouldNotContain("new global::CoreXml.Internal.FastXmlReader", Shouldly.Case.Sensitive);

        var modelHelpers = methodList.Where(static m => m.Identifier.Text.StartsWith("__TryDeserializeModel_", StringComparison.Ordinal)).ToList();
        modelHelpers.Count.ShouldBe(2);
        modelHelpers.ShouldAllBe(m => HasNoInliningAttribute(m));

        var rootHelpers = methodList.Where(static m => m.Identifier.Text.StartsWith("__TryDeserializeRoot_", StringComparison.Ordinal)).ToList();
        rootHelpers.Count.ShouldBe(1);
        rootHelpers.ShouldAllBe(m => HasNoInliningAttribute(m));

        var typedHelpers = methodList.Where(static m => m.Identifier.Text.StartsWith("__TryDeserializeTyped_", StringComparison.Ordinal) || m.Identifier.Text.StartsWith("__TryDeserializeTypedNull_", StringComparison.Ordinal)).ToList();
        typedHelpers.Count.ShouldBe(2);
        typedHelpers.ShouldAllBe(m => HasNoInliningAttribute(m));

        byte[] pe = EmitAssembly(output);
        var alc = new AssemblyLoadContext("per-model-frames-multi", isCollectible: true);
        try
        {
            Assembly asm = alc.LoadFromStream(new MemoryStream(pe));
            Type ctxType = asm.GetType("MultiModelCtx", throwOnError: true)!;
            var ctx = (XmlSerializerContext)ctxType.GetProperty("Default")!.GetValue(null)!;

            Type alphaType = asm.GetType("AlphaDto", throwOnError: true)!;
            object alpha = Activator.CreateInstance(alphaType)!;
            alphaType.GetProperty("Id")!.SetValue(alpha, 42);
            alphaType.GetProperty("Name")!.SetValue(alpha, "hello");
            byte[] alphaXml = XmlSerializer.SerializeToUtf8Bytes(alpha, alphaType, ctx);
            ctx.TryDeserialize(alphaType, alphaXml, out object? alphaBack).ShouldBeTrue();
            alphaType.GetProperty("Id")!.GetValue(alphaBack).ShouldBe(42);
            alphaType.GetProperty("Name")!.GetValue(alphaBack).ShouldBe("hello");

            Type betaType = asm.GetType("BetaDto", throwOnError: true)!;
            object beta = Activator.CreateInstance(betaType)!;
            betaType.GetProperty("Code")!.SetValue(beta, 9999L);
            betaType.GetProperty("Active")!.SetValue(beta, true);
            byte[] betaXml = XmlSerializer.SerializeToUtf8Bytes(beta, betaType, ctx);
            ctx.TryDeserialize(betaType, betaXml, out object? betaBack).ShouldBeTrue();
            betaType.GetProperty("Code")!.GetValue(betaBack).ShouldBe(9999L);
            betaType.GetProperty("Active")!.GetValue(betaBack).ShouldBe(true);

            Type pointType = asm.GetType("PointDto", throwOnError: true)!;
            object point = Activator.CreateInstance(pointType)!;
            pointType.GetProperty("X")!.SetValue(point, 7);
            pointType.GetProperty("Y")!.SetValue(point, -3);
            byte[] pointXml = XmlSerializer.SerializeToUtf8Bytes(point, pointType, ctx);
            ctx.TryDeserialize(pointType, pointXml, out object? pointBack).ShouldBeTrue();
            pointType.GetProperty("X")!.GetValue(pointBack).ShouldBe(7);
            pointType.GetProperty("Y")!.GetValue(pointBack).ShouldBe(-3);

            var list = new List<int> { 1, 2, 3 };
            byte[] listXml = XmlSerializer.SerializeToUtf8Bytes(list, typeof(List<int>), ctx);
            ctx.TryDeserialize(typeof(List<int>), listXml, out object? listBack).ShouldBeTrue();
            listBack.ShouldBeOfType<List<int>>().ShouldBe([1, 2, 3]);
        }
        finally
        {
            alc.Unload();
        }
    }

    [Test]
    public void SingleModelContext_KeepsInlineTryDeserializeFrame()
    {
        const string src = """
            #nullable enable
            using CoreXml.Serialization;

            public sealed class SoloDto
            {
                public int Id { get; set; }
                public string Name { get; set; } = "";
            }

            [XmlSerializable(typeof(SoloDto))]
            public partial class SoloModelCtx : XmlSerializerContext;
            """;

        (_, string generated, IEnumerable<MethodDeclarationSyntax> methods) = RunGenerator(src);
        var methodList = methods.ToList();

        generated.ShouldNotContain("__TryDeserializeModel_", Shouldly.Case.Sensitive);
        MethodDeclarationSyntax tryDeserialize = FindSpanTryDeserialize(methodList);
        tryDeserialize.Body!.ToString().ShouldContain("new global::CoreXml.Internal.FastXmlReader", Shouldly.Case.Sensitive);
    }

    [Test]
    public void DataContractMultiModelContext_ExtractsNoInliningPerModelReadFrames_AndRoundTrips()
    {
        const string src = """
            #nullable enable
            using System.Runtime.Serialization;
            using CoreXml.Serialization;

            [DataContract(Namespace = "urn:dc:frames")]
            public sealed class DcAlpha
            {
                [DataMember(Order = 0)] public int Id { get; set; }
                [DataMember(Order = 1)] public string? Label { get; set; }
            }

            [DataContract(Namespace = "urn:dc:frames")]
            public sealed class DcBeta
            {
                [DataMember(Order = 0)] public long Count { get; set; }
                [DataMember(Order = 1)] public bool Enabled { get; set; }
            }

            [DataContract(Namespace = "urn:dc:frames")]
            public struct DcPoint
            {
                [DataMember(Order = 0)] public int X { get; set; }
                [DataMember(Order = 1)] public int Y { get; set; }
            }

            [XmlSourceGenerationOptions(UseDataContractAttributes = true)]
            [XmlSerializable(typeof(DcAlpha))]
            [XmlSerializable(typeof(DcBeta))]
            [XmlSerializable(typeof(DcPoint))]
            public partial class DcMultiModelCtx : XmlSerializerContext;
            """;

        (CSharpCompilation output, string generated, IEnumerable<MethodDeclarationSyntax> methods) = RunGenerator(src);
        var methodList = methods.ToList();

        generated.ShouldContain(NoInliningAttr, Shouldly.Case.Sensitive);

        MethodDeclarationSyntax tryDeserialize = FindSpanTryDeserialize(methodList);
        tryDeserialize.Body!.ToString().ShouldNotContain("new global::CoreXml.Internal.FastXmlReader", Shouldly.Case.Sensitive);

        var modelHelpers = methodList.Where(static m => m.Identifier.Text.StartsWith("__xmlDcTryDeserializeModel_", StringComparison.Ordinal)).ToList();
        modelHelpers.Count.ShouldBe(2);
        modelHelpers.ShouldAllBe(m => HasNoInliningAttribute(m));

        var typedHelpers = methodList.Where(static m => m.Identifier.Text.StartsWith("__xmlDcTryDeserializeTyped_", StringComparison.Ordinal) || m.Identifier.Text.StartsWith("__xmlDcTryDeserializeTypedNull_", StringComparison.Ordinal)).ToList();
        typedHelpers.Count.ShouldBe(2);
        typedHelpers.ShouldAllBe(m => HasNoInliningAttribute(m));

        byte[] pe = EmitAssembly(output);
        var alc = new AssemblyLoadContext("per-model-frames-dc-multi", isCollectible: true);
        try
        {
            Assembly asm = alc.LoadFromStream(new MemoryStream(pe));
            Type ctxType = asm.GetType("DcMultiModelCtx", throwOnError: true)!;
            var ctx = (XmlSerializerContext)ctxType.GetProperty("Default")!.GetValue(null)!;

            Type alphaType = asm.GetType("DcAlpha", throwOnError: true)!;
            object alpha = Activator.CreateInstance(alphaType)!;
            alphaType.GetProperty("Id")!.SetValue(alpha, 11);
            alphaType.GetProperty("Label")!.SetValue(alpha, "dc-alpha");
            byte[] alphaXml = XmlSerializer.SerializeToUtf8Bytes(alpha, alphaType, ctx);
            ctx.TryDeserialize(alphaType, alphaXml, out object? alphaBack).ShouldBeTrue();
            alphaType.GetProperty("Id")!.GetValue(alphaBack).ShouldBe(11);
            alphaType.GetProperty("Label")!.GetValue(alphaBack).ShouldBe("dc-alpha");

            Type betaType = asm.GetType("DcBeta", throwOnError: true)!;
            object beta = Activator.CreateInstance(betaType)!;
            betaType.GetProperty("Count")!.SetValue(beta, 777L);
            betaType.GetProperty("Enabled")!.SetValue(beta, true);
            byte[] betaXml = XmlSerializer.SerializeToUtf8Bytes(beta, betaType, ctx);
            ctx.TryDeserialize(betaType, betaXml, out object? betaBack).ShouldBeTrue();
            betaType.GetProperty("Count")!.GetValue(betaBack).ShouldBe(777L);
            betaType.GetProperty("Enabled")!.GetValue(betaBack).ShouldBe(true);
        }
        finally
        {
            alc.Unload();
        }
    }

    [Test]
    public void DataContractSingleModelContext_KeepsInlineTryDeserializeFrame()
    {
        const string src = """
            #nullable enable
            using System.Runtime.Serialization;
            using CoreXml.Serialization;

            [DataContract(Namespace = "urn:dc:frames")]
            public sealed class DcSolo
            {
                [DataMember(Order = 0)] public int Id { get; set; }
            }

            [XmlSourceGenerationOptions(UseDataContractAttributes = true)]
            [XmlSerializable(typeof(DcSolo))]
            public partial class DcSoloCtx : XmlSerializerContext;
            """;

        (_, string generated, IEnumerable<MethodDeclarationSyntax> methods) = RunGenerator(src);
        var methodList = methods.ToList();

        generated.ShouldNotContain("__xmlDcTryDeserializeModel_", Shouldly.Case.Sensitive);
        MethodDeclarationSyntax tryDeserialize = FindSpanTryDeserialize(methodList);
        tryDeserialize.Body!.ToString().ShouldContain("new global::CoreXml.Internal.FastXmlReader", Shouldly.Case.Sensitive);
    }
}
