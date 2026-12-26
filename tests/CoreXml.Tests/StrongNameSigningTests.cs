using System.Buffers.Binary;
using System.Reflection;
using System.Security.Cryptography;
using CoreXml.Serialization;
using CoreXml.SourceGeneration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace CoreXml.Tests;

public sealed class StrongNameSigningTests
{
    private const string ExpectedPublicKeyTokenHex = "cb1b1974a756f606";

    private static readonly MetadataReference[] s_consumerReferences = BuildConsumerReferences();

    private static MetadataReference[] BuildConsumerReferences()
    {
        var refs = new List<MetadataReference>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (MetadataReference reference in CoreXml.TestSupport.RoslynTestReferences.WithoutCore)
        {
            string? path = reference.Display;
            if (path is null)
                continue;

            string fileName = Path.GetFileName(path);
            if ((fileName.StartsWith("System.", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(fileName, "netstandard.dll", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(fileName, "mscorlib.dll", StringComparison.OrdinalIgnoreCase)) &&
                seen.Add(path))
            {
                refs.Add(reference);
            }
        }

        string coreXmlPath = Path.GetFullPath(CoreXml.TestSupport.RoslynTestReferences.CoreAssemblyLocation);
        if (seen.Add(coreXmlPath))
            refs.Add(CoreXml.TestSupport.RoslynTestReferences.GetCachedFileReference(coreXmlPath));

        return refs.ToArray();
    }

    [Fact]
    public void CoreXml_Assembly_HasExpectedRsa2048StrongName()
    {
        AssemblyName name = typeof(XmlSerializer).Assembly.GetName();
        byte[]? token = name.GetPublicKeyToken();
        byte[]? publicKey = name.GetPublicKey();

        Assert.NotNull(token);
        Assert.Equal(8, token.Length);
        Assert.Equal(ExpectedPublicKeyTokenHex, Convert.ToHexStringLower(token));

        Assert.NotNull(publicKey);
        Assert.Equal(288, publicKey.Length);
        Assert.True((name.Flags & AssemblyNameFlags.PublicKey) != AssemblyNameFlags.None);
    }

    [Fact]
    public void ReferencedCoreXmlAssemblies_ShareIdenticalPublicKeyToken()
    {
        byte[] expectedToken = typeof(XmlSerializer).Assembly.GetName().GetPublicKeyToken()!;
        Assert.Equal(8, expectedToken.Length);

        Assembly[] assemblies =
        [
            typeof(XmlSerializer).Assembly,
            typeof(XmlSerializerGenerator).Assembly,
        ];

        foreach (Assembly assembly in assemblies)
        {
            byte[]? token = assembly.GetName().GetPublicKeyToken();
            Assert.NotNull(token);
            Assert.Equal(expectedToken, token);
        }

        foreach (Assembly loaded in AppDomain.CurrentDomain.GetAssemblies())
        {
            AssemblyName loadedName = loaded.GetName();
            string? simpleName = loadedName.Name;
            if (simpleName is null ||
                (!string.Equals(simpleName, "CoreXml", StringComparison.Ordinal) &&
                 !simpleName.StartsWith("CoreXml.", StringComparison.Ordinal)))
            {
                continue;
            }

            byte[]? token = loadedName.GetPublicKeyToken();
            Assert.NotNull(token);
            Assert.Equal(expectedToken, token);
        }
    }

    [Fact]
    public void StrongNamedExternalConsumer_CompilesWithZeroWarningsAndSourceGen()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "corexml-sn-consumer-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string consumerKeyPath = Path.Combine(tempDir, "Consumer.snk");
            File.WriteAllBytes(consumerKeyPath, CreateTestRsa2048Snk());

            const string source = """
                #nullable enable
                using CoreXml;
                using CoreXml.Serialization;

                namespace ExternalStrongNamedConsumer;

                public sealed class OrderItem
                {
                    public int Id { get; set; }
                    public string Name { get; set; } = string.Empty;
                }

                [XmlSerializable(typeof(OrderItem))]
                public partial class OrderContext : XmlSerializerContext
                {
                }

                public static class Smoke
                {
                    public static string RoundTrip(OrderItem item)
                    {
                        string xml = XmlSerializer.Serialize(item, OrderContext.Default.Options, OrderContext.Default.OrderItem);
                        OrderItem? back = XmlSerializer.Deserialize(xml, OrderContext.Default.Options, OrderContext.Default.OrderItem);
                        return back?.Name ?? string.Empty;
                    }
                }
                """;

            var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
            var compilationOptions = new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable,
                generalDiagnosticOption: ReportDiagnostic.Error,
                cryptoKeyFile: consumerKeyPath,
                strongNameProvider: new DesktopStrongNameProvider());

            var compilation = CSharpCompilation.Create(
                "ExternalStrongNamedConsumer",
                [CSharpSyntaxTree.ParseText(source, parseOptions)],
                s_consumerReferences,
                compilationOptions);

            GeneratorDriver driver = CSharpGeneratorDriver.Create(
                [new XmlSerializerGenerator().AsSourceGenerator()],
                parseOptions: parseOptions);
            driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out Compilation output, out _);

            GeneratorDriverRunResult run = driver.GetRunResult();
            Assert.Null(Assert.Single(run.Results).Exception);
            Assert.Empty(run.Diagnostics);

            using var pe = new MemoryStream();
            Microsoft.CodeAnalysis.Emit.EmitResult emitResult = output.Emit(pe);
            Assert.True(
                emitResult.Success,
                string.Join(Environment.NewLine, emitResult.Diagnostics.Select(static d => d.ToString())));
            Assert.DoesNotContain(emitResult.Diagnostics, static d => d.Severity is DiagnosticSeverity.Warning or DiagnosticSeverity.Error);
            Assert.True(pe.Length > 0);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void UnsignedExternalConsumer_CompilesWithZeroWarningsAndSourceGen()
    {
        const string source = """
            #nullable enable
            using CoreXml;
            using CoreXml.Serialization;

            namespace ExternalUnsignedConsumer;

            public sealed class OrderItem
            {
                public int Id { get; set; }
                public string Name { get; set; } = string.Empty;
            }

            [XmlSerializable(typeof(OrderItem))]
            public partial class OrderContext : XmlSerializerContext
            {
            }

            public static class Smoke
            {
                public static string RoundTrip(OrderItem item)
                {
                    string xml = XmlSerializer.Serialize(item, OrderContext.Default.Options, OrderContext.Default.OrderItem);
                    OrderItem? back = XmlSerializer.Deserialize(xml, OrderContext.Default.Options, OrderContext.Default.OrderItem);
                    return back?.Name ?? string.Empty;
                }
            }
            """;

        var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
        var compilationOptions = new CSharpCompilationOptions(
            OutputKind.DynamicallyLinkedLibrary,
            nullableContextOptions: NullableContextOptions.Enable,
            generalDiagnosticOption: ReportDiagnostic.Error);

        var compilation = CSharpCompilation.Create(
            "ExternalUnsignedConsumer",
            [CSharpSyntaxTree.ParseText(source, parseOptions)],
            s_consumerReferences,
            compilationOptions);

        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new XmlSerializerGenerator().AsSourceGenerator()],
            parseOptions: parseOptions);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out Compilation output, out _);

        GeneratorDriverRunResult run = driver.GetRunResult();
        Assert.Null(Assert.Single(run.Results).Exception);
        Assert.Empty(run.Diagnostics);

        using var pe = new MemoryStream();
        Microsoft.CodeAnalysis.Emit.EmitResult emitResult = output.Emit(pe);
        Assert.True(
            emitResult.Success,
            string.Join(Environment.NewLine, emitResult.Diagnostics.Select(static d => d.ToString())));
        Assert.DoesNotContain(emitResult.Diagnostics, static d => d.Severity is DiagnosticSeverity.Warning or DiagnosticSeverity.Error);
        Assert.True(pe.Length > 0);
    }

    private static byte[] CreateTestRsa2048Snk()
    {
        using var rsa = RSA.Create(2048);
        RSAParameters p = rsa.ExportParameters(includePrivateParameters: true);

        byte[] blob = new byte[1172];
        Span<byte> span = blob;
        // BLOBHEADER: PRIVATEKEYBLOB (0x07), CUR_BLOB_VERSION (0x02), reserved (0), CALG_RSA_SIGN (0x00002400)
        span[0] = 0x07;
        span[1] = 0x02;
        BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(2, 2), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(4, 4), 0x00002400u);
        // RSAPUBKEY: "RSA2", bitlen = 2048, pubexp
        span[8] = (byte)'R';
        span[9] = (byte)'S';
        span[10] = (byte)'A';
        span[11] = (byte)'2';
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(12, 4), 2048u);
        uint pubExp = 0;
        foreach (byte b in p.Exponent!)
            pubExp = (pubExp << 8) | b;
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(16, 4), pubExp);

        int offset = 20;
        WriteReversedPadded(p.Modulus!, span.Slice(offset, 256)); offset += 256;
        WriteReversedPadded(p.P!, span.Slice(offset, 128)); offset += 128;
        WriteReversedPadded(p.Q!, span.Slice(offset, 128)); offset += 128;
        WriteReversedPadded(p.DP!, span.Slice(offset, 128)); offset += 128;
        WriteReversedPadded(p.DQ!, span.Slice(offset, 128)); offset += 128;
        WriteReversedPadded(p.InverseQ!, span.Slice(offset, 128)); offset += 128;
        WriteReversedPadded(p.D!, span.Slice(offset, 256));
        return blob;

        static void WriteReversedPadded(byte[] bigEndian, Span<byte> dest)
        {
            dest.Clear();
            int len = Math.Min(bigEndian.Length, dest.Length);
            for (int i = 0; i < len; i++)
                dest[i] = bigEndian[bigEndian.Length - 1 - i];
        }
    }
}
