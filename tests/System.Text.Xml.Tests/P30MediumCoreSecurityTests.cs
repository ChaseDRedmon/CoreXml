using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Mtom;
using System.Text.Xml.Serialization;
using System.Text.Xml.SourceGeneration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class P30MediumCoreSecurityTests
{
    private static readonly MetadataReference[] s_references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
        .Split(Path.PathSeparator)
        .Select(static p => MetadataReference.CreateFromFile(p))
        .Append(MetadataReference.CreateFromFile(typeof(XmlSerializerContext).Assembly.Location))
        .ToArray();

    // --- M-02 (#918): Unix spill file mode 0600 ---

    [Fact]
    public async Task M02_MtomSpillFile_UsesOwnerOnlyMode0600_OnUnix()
    {
        if (OperatingSystem.IsWindows())
            return;

        const int payloadSize = 96 * 1024;
        byte[] payload = new byte[payloadSize];
        for (int i = 0; i < payload.Length; i++)
            payload[i] = (byte)(i * 31 + 7);

        var limits = new XmlXopLimits
        {
            MaxInMemoryPartBytes = 16 * 1024,
            MaxPartBytes = 1024 * 1024,
            MaxTotalAttachmentBytes = 4 * 1024 * 1024,
        };

        var req = new P20MtomRequest
        {
            SubmissionId = "M02-MODE-CHECK",
            XdsDocument = new P20XdsDocument
            {
                Id = "urn:uuid:m02-spill",
                Content = new MemoryStream(payload, writable: false),
            },
        };

        using var wire = new MemoryStream();
        string contentType = await XmlMtomSerializer.SerializeAsync(wire, req, P20MtomGenContext.Default, limits);
        wire.Position = 0;

        string tempDir = Path.GetTempPath();
        HashSet<string> before = new(Directory.EnumerateFiles(tempDir, "stx-mtom-*.tmp"), StringComparer.Ordinal);

        await using XmlMtomDeserializationResult<P20MtomRequest> res =
            await XmlMtomSerializer.DeserializeAsync<P20MtomRequest>(wire, contentType, P20MtomGenContext.Default, limits);

        string cid = Assert.Single(res.Package.AttachmentContentIds);
        Assert.False(res.Package.Resolver.TryReadAttachmentBytes(cid, out _));

        string[] created = Directory.EnumerateFiles(tempDir, "stx-mtom-*.tmp")
            .Where(p => !before.Contains(p))
            .ToArray();

        if (created.Length == 0)
        {
            // DeleteOnClose may unlink immediately on some Unix implementations; check /proc/self/fd if present.
            // macOS does not expose /proc/self/fd, so return cleanly when unlinked immediately there.
            if (OperatingSystem.IsMacOS() && !Directory.Exists("/proc/self/fd"))
                return;
            Assert.True(Directory.Exists("/proc/self/fd"), "Expected live spill file in temp directory or /proc/self/fd.");
            bool verifiedViaFd = false;
            foreach (string fdPath in Directory.EnumerateFiles("/proc/self/fd"))
            {
                try
                {
                    FileInfo fi = new(fdPath);
                    FileSystemInfo? target = fi.ResolveLinkTarget(returnFinalTarget: false);
                    if (target is not null && target.Name.StartsWith("stx-mtom-", StringComparison.Ordinal))
                    {
                        UnixFileMode mode = File.GetUnixFileMode(fdPath);
                        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, mode);
                        verifiedViaFd = true;
                    }
                }
                catch (IOException)
                {
                    // FD closed concurrently during enumeration.
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
            Assert.True(verifiedViaFd, "Could not locate open MTOM spill file to verify Unix mode 0600.");
            return;
        }

        foreach (string spillPath in created)
        {
            UnixFileMode mode = File.GetUnixFileMode(spillPath);
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, mode);
        }
    }

    // --- M-09 (#925): XML 1.1 validation + cached scope + cumulative work budget in WriteRawUtf8 ---

    [Theory]
    [InlineData(0x7F)]
    [InlineData(0x80)]
    [InlineData(0x84)]
    [InlineData(0x86)]
    [InlineData(0x9F)]
    public void M09_WriteRawUtf8_Xml11_RejectsLiteralC1RestrictedCharacters(int scalar)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using var writer = new Utf8XmlWriter(buffer, new XmlWriterOptions { XmlVersion = XmlVersion.Xml11 });
        writer.StartElement("root");

        byte[] fragment = Encoding.UTF8.GetBytes(char.ConvertFromUtf32(scalar));
        Assert.Throws<XmlProcessingException>(() => writer.WriteRawUtf8(fragment));
        Assert.Throws<InvalidOperationException>(() => writer.EndElement());
    }

    [Fact]
    public void M09_WriteRawUtf8_Xml11_AcceptsNumericCharRefAndPrefixUndeclaration_Xml10Rejects()
    {
        var xml11Buf = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8XmlWriter(xml11Buf, new XmlWriterOptions { XmlVersion = XmlVersion.Xml11, NamespaceMode = true, LexicalMode = true }))
        {
            writer.XmlDeclaration(includeEncoding: false, standalone: null);
            writer.StartElement("root");
            writer.WriteRawUtf8("&#x1;<a xmlns:p=\"urn:1\"><b xmlns:p=\"\"/></a>"u8);
            writer.EndElement();
            writer.Complete();
        }
        string xml11Out = Encoding.UTF8.GetString(xml11Buf.WrittenSpan);
        Assert.Contains("&#x1;<a xmlns:p=\"urn:1\"><b xmlns:p=\"\"/></a>", xml11Out, StringComparison.Ordinal);

        var xml10RefBuf = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8XmlWriter(xml10RefBuf, new XmlWriterOptions { XmlVersion = XmlVersion.Xml10, NamespaceMode = true }))
        {
            writer.StartElement("root");
            Assert.Throws<XmlProcessingException>(() => writer.WriteRawUtf8("&#x1;"u8));
        }

        var xml10UndeclBuf = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8XmlWriter(xml10UndeclBuf, new XmlWriterOptions { XmlVersion = XmlVersion.Xml10, NamespaceMode = true }))
        {
            writer.StartElement("root");
            Assert.Throws<XmlProcessingException>(() => writer.WriteRawUtf8("<a xmlns:p=\"urn:1\"><b xmlns:p=\"\"/></a>"u8));
        }
    }

    [Fact]
    public void M09_WriteRawUtf8_CachesScopeWithinSameElement_AndEnforcesCumulativeWorkBudget()
    {
        // Repeated small WriteRawUtf8 calls inside a stable scope with 1,000 bindings reuse the cached resolver
        // instead of re-copying / charging all 1,000 bindings on every call.
        var stableBuf = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8XmlWriter(stableBuf, new XmlWriterOptions
        {
            NamespaceMode = true,
            MaxNamespaceDeclarations = 2_000,
            MaxDocumentBytes = 64 * 1024 * 1024,
        }))
        {
            writer.StartElement("root");
            for (int i = 0; i < 1_000; i++)
                writer.Attribute(string.Create(CultureInfo.InvariantCulture, $"xmlns:p{i}"), string.Create(CultureInfo.InvariantCulture, $"urn:test:{i:D4}"));

            // Without caching, 1,500 calls * ~17,000 binding units (~25.5M) would blow the 16M budget.
            for (int i = 0; i < 1_500; i++)
                writer.WriteRawUtf8("<x/>"u8);

            writer.EndElement();
            writer.Complete();
        }
        Assert.True(stableBuf.WrittenCount > 6_000);

        // Distinct scopes that repeatedly invalidate the resolver DO exhaust the cumulative 16M work budget.
        var budgetBuf = new ArrayBufferWriter<byte>();
        using var budgetWriter = new Utf8XmlWriter(budgetBuf, new XmlWriterOptions
        {
            NamespaceMode = true,
            MaxNamespaceDeclarations = 4_000,
            MaxAttributes = 4_000,
            MaxDocumentBytes = 64 * 1024 * 1024,
        });
        budgetWriter.StartElement("root");
        for (int i = 0; i < 1_000; i++)
            budgetWriter.Attribute(string.Create(CultureInfo.InvariantCulture, $"xmlns:p{i}"), string.Create(CultureInfo.InvariantCulture, $"urn:long-ns:{i:D4}:padding-padding-padding"));

        bool threw = false;
        for (int step = 0; step < 500; step++)
        {
            try
            {
                budgetWriter.StartElement("c");
                budgetWriter.Attribute(string.Create(CultureInfo.InvariantCulture, $"xmlns:d{step}"), "urn:dynamic");
                budgetWriter.WriteRawUtf8("x"u8);
                budgetWriter.EndElement();
            }
            catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded && ex.Message.Contains("work quota", StringComparison.OrdinalIgnoreCase))
            {
                threw = true;
                break;
            }
        }
        Assert.True(threw, "Expected cumulative raw-validation work budget to reject repeated distinct-scope WriteRawUtf8 calls.");
    }

    [Fact]
    public void M09_WriteRawUtf8_ResetBetweenXml11AndXml10_InvalidatesCachedScope()
    {
        var buf = new ArrayBufferWriter<byte>();
        using var writer = new Utf8XmlWriter(buf, new XmlWriterOptions { XmlVersion = XmlVersion.Xml11, NamespaceMode = true, LexicalMode = true });
        writer.XmlDeclaration(includeEncoding: false, standalone: null);
        writer.StartElement("root");
        writer.WriteRawUtf8("&#x1;<a xmlns:p=\"urn:1\"><b xmlns:p=\"\"/></a>"u8);
        writer.EndElement();
        writer.Complete();

        buf.Clear();
        writer.Reset(buf, new XmlWriterOptions { XmlVersion = XmlVersion.Xml10, NamespaceMode = true });
        writer.StartElement("root");
        Assert.Throws<XmlProcessingException>(() => writer.WriteRawUtf8("&#x1;"u8));

        buf.Clear();
        writer.Reset(buf, new XmlWriterOptions { XmlVersion = XmlVersion.Xml10, NamespaceMode = true });
        writer.StartElement("root");
        Assert.Throws<XmlProcessingException>(() => writer.WriteRawUtf8("<a xmlns:p=\"urn:1\"><b xmlns:p=\"\"/></a>"u8));

        buf.Clear();
        writer.Reset(buf, new XmlWriterOptions { XmlVersion = XmlVersion.Xml11, NamespaceMode = true });
        writer.StartElement("root");
        writer.WriteRawUtf8("&#x1;<a xmlns:p=\"urn:1\"><b xmlns:p=\"\"/></a>"u8);
        writer.EndElement();
        writer.Complete();
        Assert.Contains("&#x1;<a xmlns:p=\"urn:1\"><b xmlns:p=\"\"/></a>", Encoding.UTF8.GetString(buf.WrittenSpan), StringComparison.Ordinal);
    }

    // --- M-11 (#927): DataContract source generator validates TypeInfoPropertyName and emits STXG003 ---

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("a-b")]
    [InlineData("a:b")]
    [InlineData("@event")]
    [InlineData("\\u0061")]
    [InlineData("A\u200CB")]
    [InlineData("x; [System.Runtime.CompilerServices.ModuleInitializer] static void Boom() {} //")]
    [InlineData("x { }")]
    [InlineData("x\nInjected")]
    [InlineData("__xmlInfo0")]
    [InlineData("__xmlDcCtor_0")]
    [InlineData("Default")]
    [InlineData("Options")]
    [InlineData("GetTypeInfo")]
    [InlineData("get_Default")]
    [InlineData("CreateGeneratedOptions")]
    public void M11_DataContractGenerator_RejectsHostileOrReservedTypeInfoPropertyName_WithSTXG003(string name)
    {
        string source =
            "using System.Runtime.Serialization;\n" +
            "using System.Text.Xml.Serialization;\n" +
            "[DataContract] public sealed class Model { [DataMember] public int Value { get; set; } }\n" +
            "[XmlSourceGenerationOptions(UseDataContractAttributes = true)]\n" +
            "[XmlSerializable(typeof(Model), TypeInfoPropertyName = " + SymbolDisplay.FormatLiteral(name, quote: true) + ")]\n" +
            "public partial class Context : XmlSerializerContext {}\n";

        GeneratorDriverRunResult run = RunGenerator(source);
        Assert.Contains(run.Diagnostics, static d => string.Equals(d.Id, "STXG003", StringComparison.Ordinal) && d.Severity == DiagnosticSeverity.Error);
        Assert.Empty(Assert.Single(run.Results).GeneratedSources);
    }

    [Theory]
    [InlineData("public int Model;")]
    [InlineData("public object get_Model() => new();")]
    [InlineData("private int __xmlInfo0;")]
    [InlineData("public override System.Text.Xml.Serialization.Metadata.XmlTypeInfo? GetTypeInfo(System.Type type) => null;")]
    public void M11_DataContractGenerator_RejectsExistingContextMemberCollisions_WithSTXG003(string members)
    {
        string source =
            "using System.Runtime.Serialization;\n" +
            "using System.Text.Xml.Serialization;\n" +
            "[DataContract] public sealed class Model { [DataMember] public int Value { get; set; } }\n" +
            "[XmlSourceGenerationOptions(UseDataContractAttributes = true)]\n" +
            "[XmlSerializable(typeof(Model))]\n" +
            "public partial class Context : XmlSerializerContext { " + members + " }\n";

        GeneratorDriverRunResult run = RunGenerator(source);
        Assert.Contains(run.Diagnostics, static d => string.Equals(d.Id, "STXG003", StringComparison.Ordinal) && d.Severity == DiagnosticSeverity.Error);
        Assert.Empty(Assert.Single(run.Results).GeneratedSources);
    }

    [Fact]
    public void M11_DataContractGenerator_AllowsValidExplicitPropertyName_AndRejectsCrossModelCollisions()
    {
        const string validSource = """
            using System.Runtime.Serialization;
            using System.Text.Xml.Serialization;
            [DataContract] public sealed class Model { [DataMember] public int Value { get; set; } }
            [XmlSourceGenerationOptions(UseDataContractAttributes = true)]
            [XmlSerializable(typeof(Model), TypeInfoPropertyName = "Entry")]
            public partial class Context : XmlSerializerContext {}
            """;
        GeneratorDriverRunResult validRun = RunGenerator(validSource);
        Assert.Empty(validRun.Diagnostics.Where(static d => d.Severity == DiagnosticSeverity.Error));
        Assert.Single(Assert.Single(validRun.Results).GeneratedSources);

        const string collisionSource = """
            using System.Runtime.Serialization;
            using System.Text.Xml.Serialization;
            namespace A { [DataContract] public sealed class Item { [DataMember] public int X { get; set; } } }
            namespace B { [DataContract] public sealed class Item { [DataMember] public int Y { get; set; } } }
            [XmlSourceGenerationOptions(UseDataContractAttributes = true)]
            [XmlSerializable(typeof(A.Item))]
            [XmlSerializable(typeof(B.Item))]
            public partial class Context : XmlSerializerContext {}
            """;
        GeneratorDriverRunResult collisionRun = RunGenerator(collisionSource);
        Assert.Contains(collisionRun.Diagnostics, static d => string.Equals(d.Id, "STXG003", StringComparison.Ordinal) && d.Severity == DiagnosticSeverity.Error);
        Assert.Empty(Assert.Single(collisionRun.Results).GeneratedSources);
    }

    private static GeneratorDriverRunResult RunGenerator(string source)
    {
        CSharpParseOptions parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.CSharp12);
        SyntaxTree tree = CSharpSyntaxTree.ParseText(source, parseOptions);
        var compilation = CSharpCompilation.Create(
            "P30DcGenTest",
            [tree],
            s_references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()], parseOptions: parseOptions);
        return driver.RunGenerators(compilation).GetRunResult();
    }
}
