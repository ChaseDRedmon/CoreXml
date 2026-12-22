using System.Text.Xml.Analyzers.QueryAndValidation;
using System.Text.Xml.CodeFixes.QueryAndValidation;
using Microsoft.CodeAnalysis;
using Xunit;

namespace System.Text.Xml.Analyzers.Tests.QueryAndValidation;

public sealed class XPath2AndRelaxNgAnalyzerTests
{
    private static readonly MetadataReference[] s_xpathRefs =
    [
        AnalyzerTestHarness.XPathXmlReference,
    ];

    private const string XPath2Stubs = """
        namespace System.Text.Xml.XPath2
        {
            public sealed record XmlXPath2Options
            {
                public static XmlXPath2Options Default { get; } = new();
                public int MaxExpressionLength { get; init; } = 16384;
                public int MaxAstDepth { get; init; } = 64;
                public int MaxEvaluationDepth { get; init; } = 64;
                public int MaxEvaluationSteps { get; init; } = 200000;
                public int MaxSequenceLength { get; init; } = 65536;
                public int MaxStringLength { get; init; } = 1048576;
                public long MaxTotalStringChars { get; init; } = 16777216;
                public int MaxRegexPatternLength { get; init; } = 1024;
                public System.TimeSpan RegexMatchTimeout { get; init; } = System.TimeSpan.FromMilliseconds(250);
                public bool EnableXPath3Subset { get; init; } = true;
            }

            public interface IXmlXPath2DocumentResolver
            {
                System.Text.Xml.XPath.XmlXPathDocument? ResolveDocument(string uri, string? baseUri);
            }

            public sealed class DictionaryXmlXPath2DocumentResolver : IXmlXPath2DocumentResolver
            {
                public System.Text.Xml.XPath.XmlXPathDocument? ResolveDocument(string uri, string? baseUri) => null;
            }

            public sealed class XmlXPath2Context
            {
                public static XmlXPath2Context Default { get; } = new();
                public XmlXPath2Options Options { get; init; } = XmlXPath2Options.Default;
                public IXmlXPath2DocumentResolver? DocumentResolver { get; init; }
            }

            public readonly struct XdmItem
            {
                public string StringValue => "";
                public decimal AsDecimal() => 0m;
                public double AsDouble() => 0d;
                public bool AsBoolean() => false;
            }

            public readonly struct XdmSequence
            {
                public static XdmSequence Empty => default;
                public int Count => 0;
                public XdmItem this[int index] => default;
                public bool EffectiveBooleanValue() => false;
                public System.Collections.Generic.IReadOnlyList<System.Text.Xml.XPath.XmlXPathNode> AsNodes() => [];
            }

            public sealed class XmlXPath2Expression
            {
                public string Expression => "";
                public static XmlXPath2Expression Compile(string expression, System.Text.Xml.XPath.XmlNamespaceContext? namespaces = null, XmlXPath2Options? options = null) => new();
                public XdmSequence Evaluate(System.Text.Xml.Dom.XmlDocument document, XmlXPath2Context? context = null) => default;
                public XdmSequence Evaluate(System.Text.Xml.Dom.XmlElementView contextElement, XmlXPath2Context? context = null) => default;
                public XdmSequence Evaluate(System.Text.Xml.XPath.XmlXPathNode contextNode, XmlXPath2Context? context = null) => default;
                public bool EvaluateBoolean(System.Text.Xml.Dom.XmlDocument document, XmlXPath2Context? context = null) => false;
                public bool EvaluateBoolean(System.Text.Xml.XPath.XmlXPathNode contextNode, XmlXPath2Context? context = null) => false;
                public decimal EvaluateDecimal(System.Text.Xml.Dom.XmlDocument document, XmlXPath2Context? context = null) => 0m;
                public decimal EvaluateDecimal(System.Text.Xml.XPath.XmlXPathNode contextNode, XmlXPath2Context? context = null) => 0m;
                public double EvaluateDouble(System.Text.Xml.Dom.XmlDocument document, XmlXPath2Context? context = null) => 0d;
                public double EvaluateDouble(System.Text.Xml.XPath.XmlXPathNode contextNode, XmlXPath2Context? context = null) => 0d;
                public string EvaluateString(System.Text.Xml.Dom.XmlDocument document, XmlXPath2Context? context = null) => "";
                public string EvaluateString(System.Text.Xml.XPath.XmlXPathNode contextNode, XmlXPath2Context? context = null) => "";
                public System.Collections.Generic.IReadOnlyList<System.Text.Xml.XPath.XmlXPathNode> EvaluateNodes(System.Text.Xml.Dom.XmlDocument document, XmlXPath2Context? context = null) => [];
                public System.Collections.Generic.IReadOnlyList<System.Text.Xml.XPath.XmlXPathNode> EvaluateNodes(System.Text.Xml.XPath.XmlXPathNode contextNode, XmlXPath2Context? context = null) => [];
            }

            public static class XmlDocumentXPath2Extensions
            {
                public static XdmSequence EvaluateXPath2(this System.Text.Xml.Dom.XmlDocument document, string expression, System.Text.Xml.XPath.XmlNamespaceContext? namespaces = null, XmlXPath2Context? context = null) => default;
                public static XdmSequence EvaluateXPath2(this System.Text.Xml.Dom.XmlElementView element, string expression, System.Text.Xml.XPath.XmlNamespaceContext? namespaces = null, XmlXPath2Context? context = null) => default;
                public static System.Collections.Generic.IReadOnlyList<System.Text.Xml.XPath.XmlXPathNode> SelectNodesXPath2(this System.Text.Xml.Dom.XmlDocument document, string expression, System.Text.Xml.XPath.XmlNamespaceContext? namespaces = null, XmlXPath2Context? context = null) => [];
                public static System.Collections.Generic.IReadOnlyList<System.Text.Xml.XPath.XmlXPathNode> SelectNodesXPath2(this System.Text.Xml.Dom.XmlElementView element, string expression, System.Text.Xml.XPath.XmlNamespaceContext? namespaces = null, XmlXPath2Context? context = null) => [];
                public static System.Text.Xml.XPath.XmlXPathNode? SelectSingleNodeXPath2(this System.Text.Xml.Dom.XmlDocument document, string expression, System.Text.Xml.XPath.XmlNamespaceContext? namespaces = null, XmlXPath2Context? context = null) => null;
                public static System.Text.Xml.XPath.XmlXPathNode? SelectSingleNodeXPath2(this System.Text.Xml.Dom.XmlElementView element, string expression, System.Text.Xml.XPath.XmlNamespaceContext? namespaces = null, XmlXPath2Context? context = null) => null;
            }
        }
        """;

    private const string RelaxNgStubs = """
        namespace System.Text.Xml.RelaxNg
        {
            public enum RelaxNgSyntax { Auto = 0, Xml = 1, Compact = 2 }
            public enum RelaxNgSeverity { Error = 0, Warning = 1 }

            public interface IRelaxNgResourceResolver
            {
                System.ReadOnlyMemory<byte>? ResolveResource(string href, string? baseUri);
            }

            public sealed class DictionaryRelaxNgResourceResolver : IRelaxNgResourceResolver
            {
                public System.ReadOnlyMemory<byte>? ResolveResource(string href, string? baseUri) => null;
            }

            public sealed class RelaxNgDiagnostic
            {
                public RelaxNgSeverity Severity { get; }
                public string Message { get; } = "";
            }

            public sealed class RelaxNgValidationResult
            {
                public static RelaxNgValidationResult Valid { get; } = new();
                public bool IsValid { get; }
                public bool Truncated { get; }
                public System.Collections.Generic.IReadOnlyList<RelaxNgDiagnostic> Diagnostics { get; } = [];
            }

            public sealed class RelaxNgCompilationOptions
            {
                public IRelaxNgResourceResolver? ResourceResolver { get; set; }
                public long MaxSchemaBytes { get; set; } = 16777216;
                public int MaxIncludeDepth { get; set; } = 16;
                public int MaxIncludeDocuments { get; set; } = 64;
                public int MaxPatterns { get; set; } = 32768;
                public int MaxRecursionDepth { get; set; } = 64;
                public int MaxPatternExpansionSteps { get; set; } = 200000;
                public int MaxRegexPatternLength { get; set; } = 1024;
                public System.TimeSpan RegexMatchTimeout { get; set; } = System.TimeSpan.FromMilliseconds(250);
                public bool DetectAmbiguity { get; set; } = true;
            }

            public sealed class RelaxNgValidationOptions
            {
                public long MaxDocumentBytes { get; set; } = 67108864;
                public int MaxDepth { get; set; } = 256;
                public int MaxDiagnostics { get; set; } = 64;
                public int MaxActiveDerivativeStates { get; set; } = 1024;
                public int MaxDerivativeSteps { get; set; } = 500000;
                public int MaxElementTextChars { get; set; } = 4194304;
                public System.Threading.CancellationToken CancellationToken { get; set; }
            }

            public sealed class RelaxNgSchema
            {
                public static RelaxNgSchema Compile(string schema, RelaxNgSyntax syntax = RelaxNgSyntax.Auto, RelaxNgCompilationOptions? options = null) => new();
                public static RelaxNgSchema Compile(System.ReadOnlySpan<byte> utf8Schema, RelaxNgSyntax syntax = RelaxNgSyntax.Auto, RelaxNgCompilationOptions? options = null) => new();
                public static RelaxNgSchema CompileXml(string schemaXml, RelaxNgCompilationOptions? options = null) => new();
                public static RelaxNgSchema CompileXml(System.ReadOnlySpan<byte> utf8SchemaXml, RelaxNgCompilationOptions? options = null) => new();
                public static RelaxNgSchema CompileCompact(string schemaCompact, RelaxNgCompilationOptions? options = null) => new();
                public static RelaxNgSchema CompileCompact(System.ReadOnlySpan<byte> utf8SchemaCompact, RelaxNgCompilationOptions? options = null) => new();
                public RelaxNgValidationResult Validate(System.ReadOnlySpan<byte> utf8Xml, RelaxNgValidationOptions? options = null) => new();
                public RelaxNgValidationResult Validate(System.ReadOnlyMemory<byte> utf8Xml, RelaxNgValidationOptions? options = null) => new();
                public RelaxNgValidationResult Validate(string xml, RelaxNgValidationOptions? options = null) => new();
                public RelaxNgValidationResult Validate(System.IO.Stream utf8Xml, RelaxNgValidationOptions? options = null) => new();
                public RelaxNgValidationResult Validate(ref System.Text.Xml.Utf8XmlReader reader, RelaxNgValidationOptions? options = null) => new();
                public System.Threading.Tasks.ValueTask<RelaxNgValidationResult> ValidateAsync(System.IO.Stream utf8Xml, RelaxNgValidationOptions? options = null, System.Threading.CancellationToken cancellationToken = default) => default;
                public System.Threading.Tasks.ValueTask<RelaxNgValidationResult> ValidateAsync(System.IO.Pipelines.PipeReader utf8Xml, RelaxNgValidationOptions? options = null, System.Threading.CancellationToken cancellationToken = default) => default;
            }
        }

        namespace System.Text.Xml.RelaxNg.Nvdl
        {
            public sealed class NvdlDiagnostic
            {
                public System.Text.Xml.RelaxNg.RelaxNgSeverity Severity { get; }
                public string Message { get; } = "";
            }

            public sealed class NvdlValidationResult
            {
                public static NvdlValidationResult Valid { get; } = new();
                public bool IsValid { get; }
                public bool Truncated { get; }
                public int SectionsValidated { get; }
                public System.Collections.Generic.IReadOnlyList<NvdlDiagnostic> Diagnostics { get; } = [];
            }

            public sealed class NvdlCompilationOptions
            {
                public System.Text.Xml.RelaxNg.IRelaxNgResourceResolver? ResourceResolver { get; set; }
                public System.Text.Xml.RelaxNg.RelaxNgCompilationOptions RelaxNgOptions { get; set; } = new();
                public int MaxModes { get; set; } = 128;
                public int MaxRules { get; set; } = 1024;
                public long MaxSchemaBytes { get; set; } = 16777216;
            }

            public sealed class NvdlValidationOptions
            {
                public long MaxDocumentBytes { get; set; } = 67108864;
                public int MaxDepth { get; set; } = 256;
                public int MaxSections { get; set; } = 4096;
                public int MaxDiagnostics { get; set; } = 64;
                public System.Threading.CancellationToken CancellationToken { get; set; }
            }

            public sealed class NvdlSchema
            {
                public static NvdlSchema Compile(string nvdlXml, NvdlCompilationOptions? options = null) => new();
                public static NvdlSchema Compile(System.ReadOnlySpan<byte> utf8NvdlXml, NvdlCompilationOptions? options = null) => new();
                public NvdlValidationResult Validate(System.ReadOnlySpan<byte> utf8Xml, NvdlValidationOptions? options = null) => new();
                public NvdlValidationResult Validate(System.ReadOnlyMemory<byte> utf8Xml, NvdlValidationOptions? options = null) => new();
                public NvdlValidationResult Validate(string xml, NvdlValidationOptions? options = null) => new();
                public NvdlValidationResult Validate(System.IO.Stream utf8Xml, NvdlValidationOptions? options = null) => new();
                public System.Threading.Tasks.ValueTask<NvdlValidationResult> ValidateAsync(System.IO.Stream utf8Xml, NvdlValidationOptions? options = null, System.Threading.CancellationToken cancellationToken = default) => default;
                public System.Threading.Tasks.ValueTask<NvdlValidationResult> ValidateAsync(System.IO.Pipelines.PipeReader utf8Xml, NvdlValidationOptions? options = null, System.Threading.CancellationToken cancellationToken = default) => default;
            }

            public static class NvdlDispatcher
            {
                public static NvdlValidationResult Validate(NvdlSchema schema, System.ReadOnlySpan<byte> utf8Xml, NvdlValidationOptions? options = null) => new();
                public static NvdlValidationResult Validate(NvdlSchema schema, string xml, NvdlValidationOptions? options = null) => new();
                public static NvdlValidationResult Validate(NvdlSchema schema, System.IO.Stream utf8Xml, NvdlValidationOptions? options = null) => new();
                public static System.Threading.Tasks.ValueTask<NvdlValidationResult> ValidateAsync(NvdlSchema schema, System.IO.Stream utf8Xml, NvdlValidationOptions? options = null, System.Threading.CancellationToken cancellationToken = default) => default;
                public static System.Threading.Tasks.ValueTask<NvdlValidationResult> ValidateAsync(NvdlSchema schema, System.IO.Pipelines.PipeReader utf8Xml, NvdlValidationOptions? options = null, System.Threading.CancellationToken cancellationToken = default) => default;
            }
        }
        """;

    [Fact]
    public async Task CompilationGating_WithoutXPath2OrRelaxNgReferences_EmitsNoDiagnostics()
    {
        const string source = """
            using System.Text.Xml.Dom;

            public static class PlainUser
            {
                public static string ReadRoot(string xml)
                {
                    using var doc = XmlDocument.Parse(xml);
                    return doc.RootElement.LocalName;
                }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<XPath2AndRelaxNgAnalyzer>(source, []);
    }

    [Fact]
    public async Task STX7020_UncachedXPath2Compile_HoistsToStaticReadonlyField()
    {
        string source = $$"""
            using System.Text.Xml.Dom;
            using System.Text.Xml.XPath2;

            public sealed class XPath2Service
            {
                public bool HasItems(XmlDocument doc)
                {
                    var expr = XmlXPath2Expression.Compile("//item");
                    return expr.EvaluateBoolean(doc);
                }
            }

            {{XPath2Stubs}}
            """;

        string expected = $$"""
            using System.Text.Xml.Dom;
            using System.Text.Xml.XPath2;

            public sealed class XPath2Service
            {
                private static readonly XmlXPath2Expression s_xpath2 = XmlXPath2Expression.Compile("//item");
                public bool HasItems(XmlDocument doc)
                {
                    var expr = s_xpath2;
                    return expr.EvaluateBoolean(doc);
                }
            }

            {{XPath2Stubs}}
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<XPath2AndRelaxNgAnalyzer, XPath2AndRelaxNgCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("STX7020", Line: 8, Severity: DiagnosticSeverity.Warning)],
            additionalReferences: s_xpathRefs);
    }

    [Fact]
    public async Task STX7020_ExtensionCallsAndDynamicCompileInsideLoops_ReportAndFix()
    {
        string source = $$"""
            using System.Text.Xml.Dom;
            using System.Text.Xml.XPath;
            using System.Text.Xml.XPath2;

            public sealed class LoopQueries
            {
                private static readonly XmlXPath2Expression s_cached = XmlXPath2Expression.Compile("//ok");
                private static readonly XmlNamespaceContext s_ns = new XmlNamespaceContext().AddNamespace("p", "urn:x");

                public void OutsideLoop(XmlDocument doc, string dynamicExpr)
                {
                    _ = doc.EvaluateXPath2("//single");
                    _ = doc.SelectNodesXPath2("//single");
                    _ = doc.SelectSingleNodeXPath2("//single");
                    _ = XmlXPath2Expression.Compile(dynamicExpr);
                    _ = s_cached.EvaluateBoolean(doc);
                }

                public void InsideLoops(XmlDocument[] docs, XmlElementView view, string dynamicExpr, XmlXPath2Context ctx)
                {
                    foreach (XmlDocument doc in docs)
                    {
                        _ = doc.EvaluateXPath2("//a");
                        _ = doc.SelectNodesXPath2("//p:b", s_ns);
                        _ = doc.SelectSingleNodeXPath2("//c");
                        _ = doc.EvaluateXPath2("//d", context: ctx);
                        _ = view.SelectNodesXPath2("//e");
                        _ = XmlXPath2Expression.Compile(dynamicExpr);
                    }
                }
            }

            {{XPath2Stubs}}
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<XPath2AndRelaxNgAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("STX7020", Line: 23, Severity: DiagnosticSeverity.Warning, MessageContains: "EvaluateXPath2"),
                new ExpectedDiagnostic("STX7020", Line: 24, Severity: DiagnosticSeverity.Warning, MessageContains: "SelectNodesXPath2"),
                new ExpectedDiagnostic("STX7020", Line: 25, Severity: DiagnosticSeverity.Warning, MessageContains: "SelectSingleNodeXPath2"),
                new ExpectedDiagnostic("STX7020", Line: 26, Severity: DiagnosticSeverity.Warning, MessageContains: "EvaluateXPath2"),
                new ExpectedDiagnostic("STX7020", Line: 27, Severity: DiagnosticSeverity.Warning, MessageContains: "SelectNodesXPath2"),
                new ExpectedDiagnostic("STX7020", Line: 28, Severity: DiagnosticSeverity.Warning, MessageContains: "loop"),
            ],
            additionalReferences: s_xpathRefs);

        string fixSource = $$"""
            using System.Text.Xml.Dom;
            using System.Text.Xml.XPath2;

            public sealed class LoopFix
            {
                public void Scan(XmlDocument[] docs)
                {
                    foreach (XmlDocument doc in docs)
                    {
                        _ = doc.SelectNodesXPath2("//item");
                    }
                }
            }

            {{XPath2Stubs}}
            """;

        string fixExpected = $$"""
            using System.Text.Xml.Dom;
            using System.Text.Xml.XPath2;

            public sealed class LoopFix
            {
                private static readonly XmlXPath2Expression s_xpath2 = XmlXPath2Expression.Compile("//item");
                public void Scan(XmlDocument[] docs)
                {
                    foreach (XmlDocument doc in docs)
                    {
                        _ = s_xpath2.EvaluateNodes(doc);
                    }
                }
            }

            {{XPath2Stubs}}
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<XPath2AndRelaxNgAnalyzer, XPath2AndRelaxNgCodeFixProvider>(
            fixSource,
            fixExpected,
            [new ExpectedDiagnostic("STX7020", Line: 10, Severity: DiagnosticSeverity.Warning)],
            additionalReferences: s_xpathRefs);

        string elemFixSource = $$"""
            using System.Text.Xml.Dom;
            using System.Text.Xml.XPath2;

            public sealed class ElementViewLoopFix
            {
                public void Scan(XmlElementView[] views)
                {
                    foreach (XmlElementView view in views)
                    {
                        _ = view.SelectNodesXPath2("//item");
                    }
                }
            }

            {{XPath2Stubs}}
            """;

        string elemFixExpected = $$"""
            using System.Text.Xml.Dom;
            using System.Text.Xml.XPath2;

            public sealed class ElementViewLoopFix
            {
                private static readonly XmlXPath2Expression s_xpath2 = XmlXPath2Expression.Compile("//item");
                public void Scan(XmlElementView[] views)
                {
                    foreach (XmlElementView view in views)
                    {
                        _ = s_xpath2.Evaluate(view).AsNodes();
                    }
                }
            }

            {{XPath2Stubs}}
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<XPath2AndRelaxNgAnalyzer, XPath2AndRelaxNgCodeFixProvider>(
            elemFixSource,
            elemFixExpected,
            [new ExpectedDiagnostic("STX7020", Line: 10, Severity: DiagnosticSeverity.Warning)],
            additionalReferences: s_xpathRefs);
    }

    [Fact]
    public async Task STX7021_TypedXPath2Evaluation_ReportsAndFixesSafely()
    {
        string boolSource = $$"""
            using System.Text.Xml.Dom;
            using System.Text.Xml.XPath2;

            public static class Demo
            {
                public static bool Check(XmlXPath2Expression expr, XmlDocument doc) => expr.Evaluate(doc).EffectiveBooleanValue();
            }

            {{XPath2Stubs}}
            """;

        string boolExpected = $$"""
            using System.Text.Xml.Dom;
            using System.Text.Xml.XPath2;

            public static class Demo
            {
                public static bool Check(XmlXPath2Expression expr, XmlDocument doc) => expr.EvaluateBoolean(doc);
            }

            {{XPath2Stubs}}
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<XPath2AndRelaxNgAnalyzer, XPath2AndRelaxNgCodeFixProvider>(
            boolSource,
            boolExpected,
            [new ExpectedDiagnostic("STX7021", Line: 6, Severity: DiagnosticSeverity.Info)],
            additionalReferences: s_xpathRefs);

        string nodesSource = $$"""
            using System.Collections.Generic;
            using System.Text.Xml.Dom;
            using System.Text.Xml.XPath;
            using System.Text.Xml.XPath2;

            public static class Demo
            {
                public static IReadOnlyList<XmlXPathNode> Nodes(XmlXPath2Expression expr, XmlDocument doc, XmlXPath2Context ctx)
                    => expr.Evaluate(doc, ctx).AsNodes();
            }

            {{XPath2Stubs}}
            """;

        string nodesExpected = $$"""
            using System.Collections.Generic;
            using System.Text.Xml.Dom;
            using System.Text.Xml.XPath;
            using System.Text.Xml.XPath2;

            public static class Demo
            {
                public static IReadOnlyList<XmlXPathNode> Nodes(XmlXPath2Expression expr, XmlDocument doc, XmlXPath2Context ctx)
                    => expr.EvaluateNodes(doc, ctx);
            }

            {{XPath2Stubs}}
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<XPath2AndRelaxNgAnalyzer, XPath2AndRelaxNgCodeFixProvider>(
            nodesSource,
            nodesExpected,
            [new ExpectedDiagnostic("STX7021", Line: 9, Severity: DiagnosticSeverity.Info)],
            additionalReferences: s_xpathRefs);

        string edgeSource = $$"""
            using System.Text.Xml.Dom;
            using System.Text.Xml.XPath2;

            public static class EdgeDemo
            {
                public static bool OnElementView(XmlXPath2Expression expr, XmlElementView view)
                    => expr.Evaluate(view).EffectiveBooleanValue();

                public static decimal DecimalIdx(XmlXPath2Expression expr, XmlDocument doc)
                    => expr.Evaluate(doc)[0].AsDecimal();

                public static double DoubleIdx(XmlXPath2Expression expr, XmlDocument doc)
                    => expr.Evaluate(doc)[0].AsDouble();

                public static string StringIdx(XmlXPath2Expression expr, XmlDocument doc)
                    => expr.Evaluate(doc)[0].StringValue;

                public static object ExtAsNodes(XmlDocument doc)
                    => doc.EvaluateXPath2("//item").AsNodes();
            }

            {{XPath2Stubs}}
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<XPath2AndRelaxNgAnalyzer>(
            edgeSource,
            [
                new ExpectedDiagnostic("STX7021", Line: 10, Severity: DiagnosticSeverity.Info, MessageContains: "EvaluateDecimal"),
                new ExpectedDiagnostic("STX7021", Line: 13, Severity: DiagnosticSeverity.Info, MessageContains: "EvaluateDouble"),
                new ExpectedDiagnostic("STX7021", Line: 16, Severity: DiagnosticSeverity.Info, MessageContains: "EvaluateString"),
                new ExpectedDiagnostic("STX7021", Line: 19, Severity: DiagnosticSeverity.Info, MessageContains: "SelectNodesXPath2"),
            ],
            additionalReferences: s_xpathRefs);
    }

    [Fact]
    public async Task STX7022_UnsafeRegexTimeoutAndUnjailedResolvers_ReportWarnings()
    {
        string source = $$"""
            using System;
            using System.IO;
            using System.Net.Http;
            using System.Text.RegularExpressions;
            using System.Text.Xml.RelaxNg;
            using System.Text.Xml.XPath;
            using System.Text.Xml.XPath2;
            using System.Threading;

            public static class TimeoutDemo
            {
                public static void Configure(XmlXPath2Options existing)
                {
                    _ = new XmlXPath2Options { RegexMatchTimeout = Timeout.InfiniteTimeSpan };
                    _ = existing with { RegexMatchTimeout = Regex.InfiniteMatchTimeout };
                    _ = new XmlXPath2Options { RegexMatchTimeout = TimeSpan.Zero };
                    _ = new XmlXPath2Options { RegexMatchTimeout = TimeSpan.FromMilliseconds(-10) };
                    _ = new XmlXPath2Options { RegexMatchTimeout = TimeSpan.FromMilliseconds(250) };

                    var rng = new RelaxNgCompilationOptions { RegexMatchTimeout = Timeout.InfiniteTimeSpan };
                    rng.RegexMatchTimeout = default;
                    rng.RegexMatchTimeout = -TimeSpan.FromSeconds(1);
                    rng.RegexMatchTimeout = TimeSpan.FromMilliseconds(100);
                }
            }

            public sealed class UnsafeXPath2Resolver : IXmlXPath2DocumentResolver
            {
                private readonly HttpClient _http = new();

                public XmlXPathDocument? ResolveDocument(string uri, string? baseUri)
                {
                    _ = File.ReadAllText(uri);
                    _ = _http.GetStringAsync(uri);
                    return null;
                }
            }

            public sealed class UnsafeRelaxNgResolver : IRelaxNgResourceResolver
            {
                private readonly HttpClient _http = new();

                ReadOnlyMemory<byte>? IRelaxNgResourceResolver.ResolveResource(string href, string? baseUri)
                {
                    _ = _http.GetByteArrayAsync(href);
                    return File.ReadAllBytes(href);
                }
            }

            public sealed class SafeInMemoryResolver : IRelaxNgResourceResolver
            {
                public ReadOnlyMemory<byte>? ResolveResource(string href, string? baseUri) => null;
            }

            {{XPath2Stubs}}
            {{RelaxNgStubs}}
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<XPath2AndRelaxNgAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("STX7022", Line: 14, Severity: DiagnosticSeverity.Warning, MessageContains: "InfiniteTimeSpan"),
                new ExpectedDiagnostic("STX7022", Line: 15, Severity: DiagnosticSeverity.Warning, MessageContains: "InfiniteMatchTimeout"),
                new ExpectedDiagnostic("STX7022", Line: 16, Severity: DiagnosticSeverity.Warning, MessageContains: "TimeSpan.Zero"),
                new ExpectedDiagnostic("STX7022", Line: 17, Severity: DiagnosticSeverity.Warning, MessageContains: "TimeSpan.Zero"),
                new ExpectedDiagnostic("STX7022", Line: 20, Severity: DiagnosticSeverity.Warning, MessageContains: "InfiniteTimeSpan"),
                new ExpectedDiagnostic("STX7022", Line: 21, Severity: DiagnosticSeverity.Warning, MessageContains: "TimeSpan.Zero"),
                new ExpectedDiagnostic("STX7022", Line: 22, Severity: DiagnosticSeverity.Warning, MessageContains: "TimeSpan.Zero"),
                new ExpectedDiagnostic("STX7022", Line: 33, Severity: DiagnosticSeverity.Warning, MessageContains: "DictionaryXmlXPath2DocumentResolver"),
                new ExpectedDiagnostic("STX7022", Line: 34, Severity: DiagnosticSeverity.Warning, MessageContains: "DictionaryXmlXPath2DocumentResolver"),
                new ExpectedDiagnostic("STX7022", Line: 45, Severity: DiagnosticSeverity.Warning, MessageContains: "CatalogRelaxNgResourceResolver"),
                new ExpectedDiagnostic("STX7022", Line: 46, Severity: DiagnosticSeverity.Warning, MessageContains: "CatalogRelaxNgResourceResolver"),
            ],
            additionalReferences: s_xpathRefs);
    }

    [Fact]
    public async Task STX7023_RelaxNgAndNvdlResultChecksAndOptions_ReportAndFix()
    {
        string rngSource = $$"""
            using System.Text.Xml.RelaxNg;

            public static class Demo
            {
                public static bool Check(RelaxNgValidationResult result) => result.Diagnostics.Count == 0;
            }

            {{RelaxNgStubs}}
            """;

        string rngExpected = $$"""
            using System.Text.Xml.RelaxNg;

            public static class Demo
            {
                public static bool Check(RelaxNgValidationResult result) => result.IsValid;
            }

            {{RelaxNgStubs}}
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<XPath2AndRelaxNgAnalyzer, XPath2AndRelaxNgCodeFixProvider>(
            rngSource,
            rngExpected,
            [new ExpectedDiagnostic("STX7023", Line: 5, Severity: DiagnosticSeverity.Warning)],
            additionalReferences: s_xpathRefs);

        string nvdlSource = $$"""
            using System.Text.Xml.RelaxNg.Nvdl;

            public static class Demo
            {
                public static bool HasErrors(NvdlValidationResult result) => result.Diagnostics.Count > 0;
            }

            {{RelaxNgStubs}}
            """;

        string nvdlExpected = $$"""
            using System.Text.Xml.RelaxNg.Nvdl;

            public static class Demo
            {
                public static bool HasErrors(NvdlValidationResult result) => !result.IsValid;
            }

            {{RelaxNgStubs}}
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<XPath2AndRelaxNgAnalyzer, XPath2AndRelaxNgCodeFixProvider>(
            nvdlSource,
            nvdlExpected,
            [new ExpectedDiagnostic("STX7023", Line: 5, Severity: DiagnosticSeverity.Warning)],
            additionalReferences: s_xpathRefs);

        string moreSource = $$"""
            using System;
            using System.Text.Xml.RelaxNg;
            using System.Text.Xml.RelaxNg.Nvdl;

            public static class MoreChecks
            {
                public static void Cases(RelaxNgSchema rng, NvdlSchema nvdl, ReadOnlySpan<byte> utf8)
                {
                    rng.Validate(utf8);
                    _ = new RelaxNgCompilationOptions { MaxIncludeDepth = 0 };
                    _ = new RelaxNgCompilationOptions { MaxIncludeDepth = -1, MaxPatterns = 0 };
                    _ = new NvdlValidationOptions { MaxSections = 0 };

                    var local = nvdl.Validate(utf8);
                    foreach (var d in local.Diagnostics)
                    {
                        _ = d.Message;
                    }

                    var checkedLocal = rng.Validate(utf8);
                    if (checkedLocal.IsValid)
                    {
                        _ = checkedLocal.Diagnostics.Count;
                    }

                    var truncatedLocal = rng.Validate(utf8);
                    if (!truncatedLocal.Truncated)
                    {
                        _ = truncatedLocal.Diagnostics.Count;
                    }
                }
            }

            {{RelaxNgStubs}}
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<XPath2AndRelaxNgAnalyzer>(
            moreSource,
            [
                new ExpectedDiagnostic("STX7023", Line: 9, Severity: DiagnosticSeverity.Warning, MessageContains: "RelaxNgValidationResult"),
                new ExpectedDiagnostic("STX7023", Line: 11, Severity: DiagnosticSeverity.Warning, MessageContains: "MaxIncludeDepth"),
                new ExpectedDiagnostic("STX7023", Line: 11, Severity: DiagnosticSeverity.Warning, MessageContains: "MaxPatterns"),
                new ExpectedDiagnostic("STX7023", Line: 12, Severity: DiagnosticSeverity.Warning, MessageContains: "MaxSections"),
                new ExpectedDiagnostic("STX7023", Line: 15, Severity: DiagnosticSeverity.Warning, MessageContains: "Truncated"),
            ],
            additionalReferences: s_xpathRefs);
    }

    [Fact]
    public async Task STX7024_CompileHoist_Utf8Bytes_And_ValidateAsync_ReportAndFix()
    {
        string compileSource = $$"""
            using System.Text.Xml.RelaxNg;

            public sealed class RelaxNgService
            {
                public bool Check(System.ReadOnlySpan<byte> utf8)
                {
                    var schema = RelaxNgSchema.CompileCompact("element root { text }");
                    return schema.Validate(utf8).IsValid;
                }
            }

            {{RelaxNgStubs}}
            """;

        string compileExpected = $$"""
            using System.Text.Xml.RelaxNg;

            public sealed class RelaxNgService
            {
                private static readonly RelaxNgSchema s_relaxNg = RelaxNgSchema.CompileCompact("element root { text }");
                public bool Check(System.ReadOnlySpan<byte> utf8)
                {
                    var schema = s_relaxNg;
                    return schema.Validate(utf8).IsValid;
                }
            }

            {{RelaxNgStubs}}
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<XPath2AndRelaxNgAnalyzer, XPath2AndRelaxNgCodeFixProvider>(
            compileSource,
            compileExpected,
            [new ExpectedDiagnostic("STX7024", Line: 7, Severity: DiagnosticSeverity.Warning)],
            additionalReferences: s_xpathRefs);

        string utf8Source = $$"""
            using System.Text;
            using System.Text.Xml.RelaxNg;

            public static class Utf8Demo
            {
                public static bool Check(RelaxNgSchema schema, byte[] bytes)
                    => schema.Validate(Encoding.UTF8.GetString(bytes)).IsValid;
            }

            {{RelaxNgStubs}}
            """;

        string utf8Expected = $$"""
            using System.Text;
            using System.Text.Xml.RelaxNg;

            public static class Utf8Demo
            {
                public static bool Check(RelaxNgSchema schema, byte[] bytes)
                    => schema.Validate(bytes).IsValid;
            }

            {{RelaxNgStubs}}
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<XPath2AndRelaxNgAnalyzer, XPath2AndRelaxNgCodeFixProvider>(
            utf8Source,
            utf8Expected,
            [new ExpectedDiagnostic("STX7024", Line: 7, Severity: DiagnosticSeverity.Warning)],
            additionalReferences: s_xpathRefs);

        string asyncSource = $$"""
            using System.IO;
            using System.Text.Xml.RelaxNg.Nvdl;
            using System.Threading.Tasks;

            public static class AsyncDemo
            {
                public static async Task<bool> CheckAsync(NvdlSchema schema, Stream stream)
                    => schema.Validate(stream).IsValid;
            }

            {{RelaxNgStubs}}
            """;

        string asyncExpected = $$"""
            using System.IO;
            using System.Text.Xml.RelaxNg.Nvdl;
            using System.Threading.Tasks;

            public static class AsyncDemo
            {
                public static async Task<bool> CheckAsync(NvdlSchema schema, Stream stream)
                    => (await schema.ValidateAsync(stream)).IsValid;
            }

            {{RelaxNgStubs}}
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<XPath2AndRelaxNgAnalyzer, XPath2AndRelaxNgCodeFixProvider>(
            asyncSource,
            asyncExpected,
            [new ExpectedDiagnostic("STX7024", Line: 8, Severity: DiagnosticSeverity.Warning)],
            additionalReferences: s_xpathRefs);

        string matrixSource = $$"""
            using System;
            using System.IO;
            using System.IO.Pipelines;
            using System.Text;
            using System.Text.Xml.RelaxNg;
            using System.Text.Xml.RelaxNg.Nvdl;
            using System.Threading.Tasks;

            public sealed class MatrixDemo
            {
                private static readonly RelaxNgSchema s_rng = RelaxNgSchema.CompileXml("<element xmlns='http://relaxng.org/ns/structure/1.0' name='a'><text/></element>");
                private static readonly NvdlSchema s_nvdl = NvdlSchema.Compile("<rules xmlns='http://purl.oclc.org/dsdl/nvdl/ns/structure/1.0'/>");

                public static bool SyncStreamOk(Stream stream)
                    => s_rng.Validate(stream).IsValid && NvdlDispatcher.Validate(s_nvdl, stream).IsValid;

                public static async Task<bool> PipeReaderAndStringAsync(PipeReader reader, string xml, ReadOnlyMemory<byte> mem, byte[] bytes, string dynamicSchema)
                {
                    bool a = (await s_rng.ValidateAsync(reader)).IsValid;
                    bool b = (await NvdlDispatcher.ValidateAsync(s_nvdl, reader)).IsValid;
                    bool c = s_rng.Validate(xml).IsValid;
                    bool d = NvdlDispatcher.Validate(s_nvdl, Encoding.UTF8.GetString(mem.Span)).IsValid;
                    bool e = NvdlDispatcher.Validate(s_nvdl, Encoding.UTF8.GetString(bytes)).IsValid;
                    for (int i = 0; i < 2; i++)
                    {
                        _ = NvdlSchema.Compile(dynamicSchema);
                        _ = RelaxNgSchema.Compile(dynamicSchema);
                    }
                    return a && b && c && d && e;
                }
            }

            {{RelaxNgStubs}}
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<XPath2AndRelaxNgAnalyzer>(
            matrixSource,
            [
                new ExpectedDiagnostic("STX7024", Line: 21, Severity: DiagnosticSeverity.Warning, MessageContains: "Validate(string)"),
                new ExpectedDiagnostic("STX7024", Line: 22, Severity: DiagnosticSeverity.Warning, MessageContains: "Encoding.UTF8.GetString"),
                new ExpectedDiagnostic("STX7024", Line: 23, Severity: DiagnosticSeverity.Warning, MessageContains: "Encoding.UTF8.GetString"),
                new ExpectedDiagnostic("STX7024", Line: 26, Severity: DiagnosticSeverity.Warning, MessageContains: "NvdlSchema"),
                new ExpectedDiagnostic("STX7024", Line: 27, Severity: DiagnosticSeverity.Warning, MessageContains: "RelaxNgSchema"),
            ],
            additionalReferences: s_xpathRefs);
    }

    [Fact]
    public async Task Round1Regressions_StaticExtMethod_UnsafeHoist_AndMemberAccessZeroCountFix()
    {
        string unsafeHoistAndStaticExt = $$"""
            using System.IO;
            using System.Text.Xml.Dom;
            using System.Text.Xml.RelaxNg;
            using System.Text.Xml.XPath;
            using System.Text.Xml.XPath2;

            public sealed class UnsafeHoistDemo
            {
                private static readonly XmlNamespaceContext s_ctorNs;
                private static XmlNamespaceContext s_mutableNs = new();
                private static RelaxNgCompilationOptions s_mutableOpts = new();

                static UnsafeHoistDemo()
                {
                    s_ctorNs = new XmlNamespaceContext().AddNamespace("p", "urn:x");
                }

                private static XmlXPath2Options LoadOptions() => new();

                public void Run(XmlDocument doc)
                {
                    for (int i = 0; i < 2; i++)
                    {
                        _ = XmlDocumentXPath2Extensions.SelectNodesXPath2(doc, "//item");
                        _ = XmlXPath2Expression.Compile("//item", s_ctorNs);
                        _ = XmlXPath2Expression.Compile("//item", s_mutableNs);
                        _ = XmlXPath2Expression.Compile("//item", null, LoadOptions());
                        _ = RelaxNgSchema.CompileXml("<grammar/>", s_mutableOpts);
                        _ = RelaxNgSchema.CompileXml("<grammar/>", new RelaxNgCompilationOptions { MaxSchemaBytes = File.ReadAllText("x").Length });
                    }
                }
            }

            {{XPath2Stubs}}
            {{RelaxNgStubs}}
            """;

        System.Collections.Immutable.ImmutableArray<Diagnostic> diags = await AnalyzerTestHarness.GetAnalyzerDiagnosticsAsync<XPath2AndRelaxNgAnalyzer>(
            unsafeHoistAndStaticExt,
            additionalReferences: s_xpathRefs);
        Assert.Equal(6, diags.Length);
        Assert.All(diags, static d =>
        {
            Assert.True(d.Id is "STX7020" or "STX7024");
            Assert.False(d.Properties.ContainsKey(XPath2AndRelaxNgAnalyzer.FixKindProperty));
        });

        string zeroMemberSource = $$"""
            using System.Text.Xml.RelaxNg;

            public static class Holder
            {
                public static class Nested
                {
                    public const int Zero = 0;
                }
            }

            public static class CheckDemo
            {
                public static bool Check(RelaxNgValidationResult result) =>
                    Holder.Nested.Zero == result.Diagnostics.Count;
            }

            {{RelaxNgStubs}}
            """;

        string zeroMemberExpected = $$"""
            using System.Text.Xml.RelaxNg;

            public static class Holder
            {
                public static class Nested
                {
                    public const int Zero = 0;
                }
            }

            public static class CheckDemo
            {
                public static bool Check(RelaxNgValidationResult result) =>
                    result.IsValid;
            }

            {{RelaxNgStubs}}
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<XPath2AndRelaxNgAnalyzer, XPath2AndRelaxNgCodeFixProvider>(
            zeroMemberSource,
            zeroMemberExpected,
            [new ExpectedDiagnostic("STX7023", Line: 14, Severity: DiagnosticSeverity.Warning)],
            additionalReferences: s_xpathRefs);
    }
}
