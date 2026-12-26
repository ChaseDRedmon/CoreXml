using System.Collections.Immutable;
using CoreXml.Analyzers.CatalogsAndLinking;
using CoreXml.CodeFixes.CatalogsAndLinking;
using Microsoft.CodeAnalysis;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Analyzers.Tests.CatalogsAndLinking;

public sealed class CatalogsLinkingDtdAnalyzerTests
{
    private const string Stubs = """
        namespace CoreXml.Catalogs
        {
            public enum CatalogResolutionStatus
            {
                NotMapped = 0,
                MappedNotFound = 1,
                Resolved = 2,
            }

            public sealed class XmlCatalogOptions
            {
                public bool PrivacySafeDiagnostics { get; set; }
            }

            public sealed class XmlCatalog
            {
                public static XmlCatalog LoadFromDirectory(
                    string rootDirectory,
                    string catalogRelativePath = "catalog.xml",
                    XmlCatalogOptions? options = null) => new();

                public static XmlCatalog Parse(
                    System.ReadOnlySpan<byte> utf8Xml,
                    XmlCatalogOptions? options = null,
                    string? baseUri = null) => new();

                public static XmlCatalog Parse(
                    System.ReadOnlySpan<byte> utf8Xml,
                    XmlCatalogOptions? options,
                    string? baseUri,
                    System.Func<string, System.ReadOnlyMemory<byte>?>? externalCatalogLoader) => new();

                public static XmlCatalog Parse(
                    string xml,
                    XmlCatalogOptions? options = null,
                    string? baseUri = null) => new();

                public static XmlCatalog Parse(
                    System.IO.Stream utf8Xml,
                    XmlCatalogOptions? options = null,
                    string? baseUri = null) => new();
            }

            public sealed class CatalogRestrictedResolver
            {
                public CatalogResolutionStatus ResolveUriBytes(string uri, out System.ReadOnlyMemory<byte> bytes, out string? resolvedUri)
                { bytes = default; resolvedUri = null; return CatalogResolutionStatus.NotMapped; }

                public CatalogResolutionStatus ResolveSystemBytes(string systemId, out System.ReadOnlyMemory<byte> bytes, out string? resolvedUri)
                { bytes = default; resolvedUri = null; return CatalogResolutionStatus.NotMapped; }

                public CatalogResolutionStatus ResolveUriOrSystemBytes(string uri, out System.ReadOnlyMemory<byte> bytes, out string? resolvedUri)
                { bytes = default; resolvedUri = null; return CatalogResolutionStatus.NotMapped; }

                public CatalogResolutionStatus ResolveExternalBytes(string? publicId, string? systemId, out System.ReadOnlyMemory<byte> bytes, out string? resolvedUri)
                { bytes = default; resolvedUri = null; return CatalogResolutionStatus.NotMapped; }
            }

            public sealed class CatalogExternalResourceResolver : CoreXml.IXmlExternalResourceResolver
            {
                public CoreXml.XmlExternalResource? Resolve(CoreXml.XmlExternalResourceRequest request) => null;
                public System.Threading.Tasks.ValueTask<CoreXml.XmlExternalResource?> ResolveAsync(
                    CoreXml.XmlExternalResourceRequest request,
                    System.Threading.CancellationToken cancellationToken = default) => default;
            }
        }

        namespace CoreXml.Linking
        {
            public interface IXmlLinkResolver { }

            public sealed class DenyAllLinkResolver : IXmlLinkResolver
            {
                public static DenyAllLinkResolver Instance { get; } = new();
            }

            public readonly record struct XmlIpNetwork
            {
                public static XmlIpNetwork Parse(string cidr) => default;
            }

            public sealed class AllowlistedLinkResolverPolicy : IXmlLinkResolver, System.IDisposable
            {
                public AllowlistedLinkResolverPolicy(
                    System.Collections.Generic.IEnumerable<string>? allowedSchemes = null,
                    System.Collections.Generic.IEnumerable<string>? allowedHosts = null,
                    System.Collections.Generic.IEnumerable<XmlIpNetwork>? allowedNetworks = null,
                    bool allowLoopback = false,
                    bool allowPrivateNetworks = false,
                    bool allowLinkLocal = false,
                    bool allowMulticast = false,
                    bool allowUnspecified = false,
                    int maxRedirects = 3,
                    System.TimeSpan? timeout = null,
                    long maxResponseBytes = 4 * 1024 * 1024,
                    System.Net.Http.HttpMessageHandler? httpMessageHandler = null) { }

                public void Dispose() { }
            }

            public sealed record XmlLinkOptions
            {
                public bool RejectDuplicateIds { get; init; } = true;
                public bool AllowExternalLinks { get; init; }
                public IXmlLinkResolver? LinkResolver { get; init; }
            }

            public sealed class XLinkGraph
            {
                public static XLinkGraph Parse(System.ReadOnlySpan<byte> utf8Xml, XmlLinkOptions? options = null) => new();
                public static XLinkGraph Parse(CoreXml.Dom.XmlDocument document, XmlLinkOptions? options = null) => new();
            }
        }

        namespace CoreXml.DtdInfoset
        {
            public sealed class CatalogJailedDtdResolver : CoreXml.IXmlExternalResourceResolver
            {
                public static CatalogJailedDtdResolver FromCatalog(
                    CoreXml.Catalogs.CatalogExternalResourceResolver resolver) => new();

                public static CatalogJailedDtdResolver FromCatalog(
                    CoreXml.Catalogs.XmlCatalog catalog,
                    string jailRootDirectory,
                    CoreXml.Catalogs.XmlCatalogOptions? options = null,
                    bool redactFilePaths = true) => new();

                public static CatalogJailedDtdResolver FromCatalog(
                    CoreXml.Catalogs.XmlCatalog catalog,
                    System.Func<string, System.ReadOnlyMemory<byte>?> resourceProvider,
                    CoreXml.Catalogs.XmlCatalogOptions? options = null) => new();

                public static CatalogJailedDtdResolver FromCatalogFile(
                    string jailRootDirectory,
                    string catalogRelativePath = "catalog.xml",
                    CoreXml.Catalogs.XmlCatalogOptions? options = null,
                    bool redactFilePaths = true) => new();

                public static CatalogJailedDtdResolver FromDirectory(
                    string jailRootDirectory,
                    System.Collections.Generic.IEnumerable<System.Collections.Generic.KeyValuePair<string, string>>? systemMappings = null,
                    System.Collections.Generic.IEnumerable<System.Collections.Generic.KeyValuePair<string, string>>? publicMappings = null,
                    CoreXml.Catalogs.XmlCatalogOptions? options = null,
                    bool redactFilePaths = true) => new();

                public CoreXml.XmlExternalResource? Resolve(CoreXml.XmlExternalResourceRequest request) => null;
                public System.Threading.Tasks.ValueTask<CoreXml.XmlExternalResource?> ResolveAsync(
                    CoreXml.XmlExternalResourceRequest request,
                    System.Threading.CancellationToken cancellationToken = default) => default;
            }

            public sealed class DtdInfosetDocument { }

            public sealed class DtdInfosetOptions
            {
                public CoreXml.IXmlExternalResourceResolver? ExternalDtdResolver { get; init; }
                public bool AllowInternalSubset { get; init; } = true;
                public bool AllowLatin1AndWindows1252 { get; init; }
            }

            public static class DtdInfosetReader
            {
                public static DtdInfosetDocument Parse(System.ReadOnlySpan<byte> utf8Xml, DtdInfosetOptions options) => new();
                public static DtdInfosetDocument Parse(string xml, DtdInfosetOptions options) => new();
            }
        }
        """;

    [Test]
    public async Task Gating_NoDiagnosticsWhenPackagesNotReferenced()
    {
        const string Source = """
            using System.IO;
            using System.Text;

            public sealed class Sample
            {
                public byte[] Read(string path) => File.ReadAllBytes(path);
                public string Decode(byte[] bytes) => Encoding.UTF8.GetString(bytes);
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<CatalogsLinkingDtdAnalyzer>(
            Source,
            [],
            includeSystemTextXml: false);
    }

    [Test]
    public async Task STX8030_AllowlistedLinkResolverPolicy_FlagsUnsafeFlagsSchemeAndHosts()
    {
        string source = """
            using System;
            using CoreXml.Linking;

            public sealed class Sample
            {
                public void Run(string[] dynamicHosts)
                {
                    _ = new AllowlistedLinkResolverPolicy(
                        allowedSchemes: ["http"],
                        allowedHosts: ["*"],
                        allowLoopback: true,
                        allowPrivateNetworks: true,
                        allowLinkLocal: true,
                        allowMulticast: true,
                        allowUnspecified: true);

                    _ = new AllowlistedLinkResolverPolicy(allowedHosts: Array.Empty<string>());
                    _ = new AllowlistedLinkResolverPolicy();

                    // Compliant cases
                    _ = new AllowlistedLinkResolverPolicy(allowedHosts: ["schemas.example.com"]);
                    _ = new AllowlistedLinkResolverPolicy(allowedSchemes: ["https"], allowedHosts: dynamicHosts);
                    _ = new AllowlistedLinkResolverPolicy(allowedNetworks: [XmlIpNetwork.Parse("203.0.113.0/24")]);
                }
            }
            """ + "\n" + Stubs;

        ImmutableArray<Diagnostic> diagnostics = await AnalyzerTestHarness.GetAnalyzerDiagnosticsAsync<CatalogsLinkingDtdAnalyzer>(source);
        diagnostics.Length.ShouldBe(9);
        diagnostics.ShouldAllMatch(static d =>
        {
            d.Id.ShouldBe("CXML8030");
            d.Severity.ShouldBe(DiagnosticSeverity.Warning);
        });
    }

    [Test]
    public async Task STX8030_XmlLinkOptions_DtdInfosetOptions_AndCatalogPathDisclosure()
    {
        string source = """
            using CoreXml;
            using CoreXml.Catalogs;
            using CoreXml.DtdInfoset;
            using CoreXml.Linking;
            using System.Threading;
            using System.Threading.Tasks;

            public sealed class CustomLinkResolver : IXmlLinkResolver { }

            public sealed class CustomDtdResolver : IXmlExternalResourceResolver
            {
                public XmlExternalResource? Resolve(XmlExternalResourceRequest request) => null;
                public ValueTask<XmlExternalResource?> ResolveAsync(XmlExternalResourceRequest request, CancellationToken ct = default) => default;
            }

            public sealed class Sample
            {
                public void Unsafe(XmlCatalog catalog, string root)
                {
                    _ = new XmlLinkOptions
                    {
                        AllowExternalLinks = true,
                        LinkResolver = new CustomLinkResolver(),
                        RejectDuplicateIds = false,
                    };

                    var baseOpts = new XmlLinkOptions();
                    _ = baseOpts with
                    {
                        AllowExternalLinks = true,
                        LinkResolver = new CustomLinkResolver(),
                    };

                    _ = new DtdInfosetOptions
                    {
                        AllowInternalSubset = true,
                        AllowLatin1AndWindows1252 = true,
                        ExternalDtdResolver = new CustomDtdResolver(),
                    };

                    var catOpts = new XmlCatalogOptions { PrivacySafeDiagnostics = false };
                    catOpts.PrivacySafeDiagnostics = false;

                    _ = CatalogJailedDtdResolver.FromCatalog(catalog, root, redactFilePaths: false);
                    _ = CatalogJailedDtdResolver.FromCatalogFile(root, redactFilePaths: false);
                    _ = CatalogJailedDtdResolver.FromDirectory(root, redactFilePaths: false);

                    // Compliant cases
                    IXmlLinkResolver safeLinkResolver = new AllowlistedLinkResolverPolicy(allowedHosts: ["schemas.example.com"]);
                    _ = new XmlLinkOptions { AllowExternalLinks = true, LinkResolver = safeLinkResolver, RejectDuplicateIds = true };
                    _ = new XmlLinkOptions { AllowExternalLinks = true, LinkResolver = DenyAllLinkResolver.Instance };
                    _ = new XmlLinkOptions { AllowExternalLinks = true };
                    _ = new XmlLinkOptions();

                    IXmlExternalResourceResolver safeDtdResolver = CatalogJailedDtdResolver.FromCatalogFile(root);
                    _ = new DtdInfosetOptions { AllowInternalSubset = false, AllowLatin1AndWindows1252 = false, ExternalDtdResolver = safeDtdResolver };
                    _ = new DtdInfosetOptions();
                    _ = new XmlCatalogOptions();
                    _ = new XmlCatalogOptions { PrivacySafeDiagnostics = true };
                    _ = CatalogJailedDtdResolver.FromCatalog(catalog, root);
                    _ = CatalogJailedDtdResolver.FromDirectory(root);
                }
            }
            """ + "\n" + Stubs;

        ImmutableArray<Diagnostic> diagnostics = await AnalyzerTestHarness.GetAnalyzerDiagnosticsAsync<CatalogsLinkingDtdAnalyzer>(source);
        diagnostics.Length.ShouldBe(11);
        diagnostics.ShouldAllMatch(static d => d.Id.ShouldBe("CXML8030"));
    }

    [Test]
    public async Task STX8031_FlagsMappedNotFoundFallbackAndUnjailedExternalCatalogLoader()
    {
        string source = """
            using System;
            using System.Collections.Generic;
            using System.IO;
            using System.Net.Http;
            using CoreXml.Catalogs;

            public sealed class Sample
            {
                public ReadOnlyMemory<byte>? BadIfNotResolved(CatalogRestrictedResolver resolver, string id)
                {
                    var status = resolver.ResolveSystemBytes(id, out var bytes, out _);
                    if (status != CatalogResolutionStatus.Resolved)
                    {
                        return File.ReadAllBytes(id);
                    }

                    return bytes;
                }

                public ReadOnlyMemory<byte>? BadSwitchDefault(CatalogRestrictedResolver resolver, string uri)
                {
                    var status = resolver.ResolveUriBytes(uri, out var bytes, out _);
                    switch (status)
                    {
                        case CatalogResolutionStatus.Resolved:
                            return bytes;
                        default:
                            return File.ReadAllBytes(uri);
                    }
                }

                public ReadOnlyMemory<byte>? BadLogOnlyGuard(CatalogRestrictedResolver resolver, string uri)
                {
                    var status = resolver.ResolveUriOrSystemBytes(uri, out var bytes, out _);
                    if (status == CatalogResolutionStatus.MappedNotFound)
                    {
                        Console.WriteLine("missing");
                    }

                    return File.ReadAllBytes(uri);
                }

                public ReadOnlyMemory<byte>? SafeNotMappedOnly(CatalogRestrictedResolver resolver, string id)
                {
                    var status = resolver.ResolveExternalBytes(null, id, out var bytes, out _);
                    if (status == CatalogResolutionStatus.NotMapped)
                    {
                        return File.ReadAllBytes(id);
                    }

                    return status == CatalogResolutionStatus.Resolved ? bytes : null;
                }

                public ReadOnlyMemory<byte>? SafeMappedNotFoundEarlyExit(CatalogRestrictedResolver resolver, string id)
                {
                    var status = resolver.ResolveSystemBytes(id, out var bytes, out _);
                    if (status == CatalogResolutionStatus.MappedNotFound)
                    {
                        return null;
                    }

                    if (status == CatalogResolutionStatus.Resolved)
                    {
                        return bytes;
                    }

                    return File.ReadAllBytes(id);
                }

                public ReadOnlyMemory<byte>? SafeSwitchSeparateCase(CatalogRestrictedResolver resolver, string uri)
                {
                    return resolver.ResolveUriBytes(uri, out var bytes, out _) switch
                    {
                        CatalogResolutionStatus.Resolved => bytes,
                        CatalogResolutionStatus.MappedNotFound => null,
                        _ => File.ReadAllBytes(uri),
                    };
                }

                public XmlCatalog BadExternalLoader(byte[] utf8, HttpClient http)
                {
                    _ = XmlCatalog.Parse(utf8, null, null, path => File.ReadAllBytes(path));
                    _ = XmlCatalog.Parse(utf8, null, null, path => http.GetByteArrayAsync(path).GetAwaiter().GetResult());
                    return XmlCatalog.Parse(utf8, null, null, _ => null);
                }

                public XmlCatalog SafeInMemoryLoader(byte[] utf8, Dictionary<string, ReadOnlyMemory<byte>> map)
                {
                    return XmlCatalog.Parse(utf8, null, null, key => map.TryGetValue(key, out var val) ? val : null);
                }
            }
            """ + "\n" + Stubs;

        ImmutableArray<Diagnostic> diagnostics = await AnalyzerTestHarness.GetAnalyzerDiagnosticsAsync<CatalogsLinkingDtdAnalyzer>(source);
        diagnostics.Length.ShouldBe(5);
        diagnostics.ShouldAllMatch(static d => d.Id.ShouldBe("CXML8031"));
    }

    [Test]
    public async Task STX8032_DetectsLoopRequestHandlerXLinkDomAndUtf8Decode()
    {
        string source = """
            using System;
            using System.Text;
            using System.Threading.Tasks;
            using CoreXml.Catalogs;
            using CoreXml.Dom;
            using CoreXml.DtdInfoset;
            using CoreXml.Linking;

            namespace Microsoft.AspNetCore.Http
            {
                public sealed class HttpContext { }
            }

            public sealed class Sample
            {
                private static readonly byte[] s_catalogBytes = "<catalog/>"u8.ToArray();

                public void LoopAndHandler(string rootDir, Microsoft.AspNetCore.Http.HttpContext ctx)
                {
                    for (int i = 0; i < 3; i++)
                    {
                        _ = XmlCatalog.LoadFromDirectory(rootDir);
                        _ = XmlCatalog.Parse(s_catalogBytes);
                    }

                    _ = XmlCatalog.LoadFromDirectory("/etc/xml");
                    _ = ctx;
                }

                public Task BackgroundWork(string rootDir) =>
                    Task.Run(() => XmlCatalog.LoadFromDirectory(rootDir));

                public XLinkGraph XLinkCalls(byte[] utf8Bytes, ReadOnlyMemory<byte> mem, XmlDocument sharedDoc)
                {
                    _ = XLinkGraph.Parse(XmlDocument.Parse(utf8Bytes));
                    _ = XLinkGraph.Parse(XmlDocument.Parse(mem));

                    using var usedElsewhere = XmlDocument.Parse(utf8Bytes);
                    _ = usedElsewhere.RowCount;
                    _ = XLinkGraph.Parse(usedElsewhere);

                    return XLinkGraph.Parse(sharedDoc);
                }

                public void DecodeCalls(byte[] utf8Bytes, DtdInfosetOptions dtdOpts)
                {
                    _ = XmlCatalog.Parse(Encoding.UTF8.GetString(utf8Bytes));
                    _ = DtdInfosetReader.Parse(Encoding.UTF8.GetString(utf8Bytes), dtdOpts);
                }
            }
            """ + "\n" + Stubs;

        ImmutableArray<Diagnostic> diagnostics = await AnalyzerTestHarness.GetAnalyzerDiagnosticsAsync<CatalogsLinkingDtdAnalyzer>(source);
        diagnostics.Length.ShouldBe(8);
        diagnostics.ShouldAllMatch(static d =>
        {
            d.Id.ShouldBe("CXML8032");
            d.Severity.ShouldBe(DiagnosticSeverity.Warning);
        });
    }

    [Test]
    public async Task STX8032_CodeFix_HoistsConstantCatalogLoad()
    {
        string source = """
            using CoreXml.Catalogs;

            public sealed class Sample
            {
                private static readonly byte[] s_bytes = "<catalog/>"u8.ToArray();

                public void Run()
                {
                    for (int i = 0; i < 2; i++)
                    {
                        _ = XmlCatalog.Parse(s_bytes);
                    }
                }
            }
            """ + "\n" + Stubs;

        string expected = """
            using CoreXml.Catalogs;

            public sealed class Sample
            {
                private static readonly byte[] s_bytes = "<catalog/>"u8.ToArray();
                private static readonly XmlCatalog s_catalog = XmlCatalog.Parse(s_bytes);

                public void Run()
                {
                    for (int i = 0; i < 2; i++)
                    {
                        _ = s_catalog;
                    }
                }
            }
            """ + "\n" + Stubs;

        await AnalyzerTestHarness.VerifyCodeFixAsync<CatalogsLinkingDtdAnalyzer, CatalogsLinkingDtdCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("CXML8032", Line: 11, Column: 17)],
            equivalenceKey: "HoistXmlCatalog");
    }

    [Test]
    public async Task STX8032_CodeFix_UnwrapsXLinkXmlDocumentParse_AndFixAllUtf8Bytes()
    {
        string source = """
            using System;
            using System.Text;
            using CoreXml.Catalogs;
            using CoreXml.Dom;
            using CoreXml.DtdInfoset;
            using CoreXml.Linking;

            public sealed class Sample
            {
                public XLinkGraph ParseSpan(byte[] bytes) =>
                    XLinkGraph.Parse(XmlDocument.Parse(bytes));

                public XLinkGraph ParseMemory(ReadOnlyMemory<byte> memory) =>
                    XLinkGraph.Parse(XmlDocument.Parse(memory));

                public void ParseUtf8(byte[] bytes, DtdInfosetOptions dtdOpts)
                {
                    _ = XmlCatalog.Parse(xml: Encoding.UTF8.GetString(bytes));
                    _ = DtdInfosetReader.Parse(Encoding.UTF8.GetString(bytes), dtdOpts);
                }
            }
            """ + "\n" + Stubs;

        string fixedUnwrapSingle = """
            using System;
            using System.Text;
            using CoreXml.Catalogs;
            using CoreXml.Dom;
            using CoreXml.DtdInfoset;
            using CoreXml.Linking;

            public sealed class Sample
            {
                public XLinkGraph ParseSpan(byte[] bytes) =>
                    XLinkGraph.Parse(bytes);

                public XLinkGraph ParseMemory(ReadOnlyMemory<byte> memory) =>
                    XLinkGraph.Parse(XmlDocument.Parse(memory));

                public void ParseUtf8(byte[] bytes, DtdInfosetOptions dtdOpts)
                {
                    _ = XmlCatalog.Parse(xml: Encoding.UTF8.GetString(bytes));
                    _ = DtdInfosetReader.Parse(Encoding.UTF8.GetString(bytes), dtdOpts);
                }
            }
            """ + "\n" + Stubs;

        string fixedAllUtf8 = """
            using System;
            using System.Text;
            using CoreXml.Catalogs;
            using CoreXml.Dom;
            using CoreXml.DtdInfoset;
            using CoreXml.Linking;

            public sealed class Sample
            {
                public XLinkGraph ParseSpan(byte[] bytes) =>
                    XLinkGraph.Parse(XmlDocument.Parse(bytes));

                public XLinkGraph ParseMemory(ReadOnlyMemory<byte> memory) =>
                    XLinkGraph.Parse(XmlDocument.Parse(memory));

                public void ParseUtf8(byte[] bytes, DtdInfosetOptions dtdOpts)
                {
                    _ = XmlCatalog.Parse(utf8Xml: bytes);
                    _ = DtdInfosetReader.Parse(bytes, dtdOpts);
                }
            }
            """ + "\n" + Stubs;

        ExpectedDiagnostic[] expected =
        [
            new("CXML8032", Line: 11, Column: 9),
            new("CXML8032", Line: 14, Column: 9),
            new("CXML8032", Line: 18, Column: 35),
            new("CXML8032", Line: 19, Column: 36),
        ];

        await AnalyzerTestHarness.VerifyCodeFixAsync<CatalogsLinkingDtdAnalyzer, CatalogsLinkingDtdCodeFixProvider>(
            source,
            fixedUnwrapSingle,
            expected,
            equivalenceKey: "UnwrapXLinkXmlDocumentParse");

        await AnalyzerTestHarness.VerifyFixAllAsync<CatalogsLinkingDtdAnalyzer, CatalogsLinkingDtdCodeFixProvider>(
            source,
            fixedAllUtf8,
            expected,
            equivalenceKey: "PassUtf8BytesDirectly");

        string memoryOnlySource = """
            using System;
            using CoreXml.Dom;
            using CoreXml.Linking;

            public sealed class Sample
            {
                public XLinkGraph ParseMemory(ReadOnlyMemory<byte> memory) =>
                    XLinkGraph.Parse(XmlDocument.Parse(memory));
            }
            """ + "\n" + Stubs;

        string memoryOnlyFixed = """
            using System;
            using CoreXml.Dom;
            using CoreXml.Linking;

            public sealed class Sample
            {
                public XLinkGraph ParseMemory(ReadOnlyMemory<byte> memory) =>
                    XLinkGraph.Parse(memory.Span);
            }
            """ + "\n" + Stubs;

        await AnalyzerTestHarness.VerifyCodeFixAsync<CatalogsLinkingDtdAnalyzer, CatalogsLinkingDtdCodeFixProvider>(
            memoryOnlySource,
            memoryOnlyFixed,
            [new ExpectedDiagnostic("CXML8032", Line: 8, Column: 9)],
            equivalenceKey: "UnwrapXLinkXmlDocumentParse");
    }

    [Test]
    public async Task STX8031_SwitchBreak_WhenGuard_UnrelatedSubject_AndElseIfChain()
    {
        string source = """
            using System;
            using System.IO;
            using CoreXml.Catalogs;

            public sealed class Sample
            {
                public ReadOnlyMemory<byte> BreakFallsThrough(CatalogRestrictedResolver resolver, string id)
                {
                    var status = resolver.ResolveSystemBytes(id, out var bytes, out _);
                    switch (status)
                    {
                        case CatalogResolutionStatus.Resolved:
                            return bytes;
                        case CatalogResolutionStatus.MappedNotFound:
                            Console.WriteLine("missing");
                            break;
                    }
                    return File.ReadAllBytes(id);
                }

                public ReadOnlyMemory<byte> GuardedSwitchExpr(CatalogRestrictedResolver resolver, string id, bool cond)
                {
                    var status = resolver.ResolveSystemBytes(id, out var bytes, out _);
                    return status switch
                    {
                        CatalogResolutionStatus.Resolved => bytes,
                        CatalogResolutionStatus.MappedNotFound when cond => ReadOnlyMemory<byte>.Empty,
                        _ => File.ReadAllBytes(id),
                    };
                }

                public ReadOnlyMemory<byte> UnrelatedSubject(CatalogRestrictedResolver resolver, string id, CatalogResolutionStatus other)
                {
                    _ = resolver.ResolveSystemBytes(id, out _, out _);
                    return other switch
                    {
                        CatalogResolutionStatus.NotMapped => File.ReadAllBytes(id),
                        _ => ReadOnlyMemory<byte>.Empty,
                    };
                }

                public ReadOnlyMemory<byte> SafeElseIf(CatalogRestrictedResolver resolver, string id)
                {
                    var status = resolver.ResolveSystemBytes(id, out var bytes, out _);
                    if (status == CatalogResolutionStatus.Resolved)
                    {
                        return bytes;
                    }
                    else if (status == CatalogResolutionStatus.MappedNotFound)
                    {
                        return ReadOnlyMemory<byte>.Empty;
                    }

                    return File.ReadAllBytes(id);
                }
            }
            """ + "\n" + Stubs;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<CatalogsLinkingDtdAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("CXML8031", Line: 18, Severity: DiagnosticSeverity.Warning),
                new ExpectedDiagnostic("CXML8031", Line: 28, Severity: DiagnosticSeverity.Warning),
                new ExpectedDiagnostic("CXML8031", Line: 37, Severity: DiagnosticSeverity.Warning),
            ]);
    }

    [Test]
    public async Task STX8032_HoistFix_SuppressedForLoadFromDirectory_StaticCtorField_AndStackalloc()
    {
        string source = """
            using System;
            using CoreXml.Catalogs;

            public sealed class Sample
            {
                private static readonly byte[] s_ctorBytes;
                private static byte[] s_mutable = "<catalog/>"u8.ToArray();

                static Sample()
                {
                    s_ctorBytes = "<catalog/>"u8.ToArray();
                }

                public void Run()
                {
                    for (int i = 0; i < 2; i++)
                    {
                        _ = XmlCatalog.LoadFromDirectory("/etc/xml");
                        _ = XmlCatalog.Parse(s_ctorBytes);
                        _ = XmlCatalog.Parse(s_mutable);
                        _ = XmlCatalog.Parse(stackalloc byte[] { 60, 97, 47, 62 });
                    }
                }
            }
            """ + "\n" + Stubs;

        System.Collections.Immutable.ImmutableArray<Diagnostic> diags = await AnalyzerTestHarness.GetAnalyzerDiagnosticsAsync<CatalogsLinkingDtdAnalyzer>(source);
        diags.Length.ShouldBe(4);
        diags.ShouldAllMatch(static d =>
        {
            d.Id.ShouldBe("CXML8032");
            d.Properties.ContainsKey(CatalogsLinkingDtdAnalyzer.FixKindProperty).ShouldBeFalse();
        });
    }
}
