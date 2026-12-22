using System.Text.Xml.Analyzers.SvgAndTrivia;
using System.Text.Xml.CodeFixes.SvgAndTrivia;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace System.Text.Xml.Analyzers.Tests.SvgAndTrivia;

public sealed class SvgSanitizerAnalyzerTests
{
    private static readonly MetadataReference[] s_svgRefs =
    [
        AnalyzerTestHarness.SvgSanitizerXmlReference,
    ];

    [Fact]
    public async Task STX8010_WeakenedOptionsAndAllowlists_ReportWarnings()
    {
        const string source = """
            using System.Collections.Generic;
            using System.Text.Xml.Svg.Sanitizer;

            public static class Demo
            {
                public static SvgSanitizerOptions Build()
                {
                    var opts = new SvgSanitizerOptions
                    {
                        AllowStyleElement = true,
                        AllowExternalLinks = true,
                        AllowDataImageRasterUris = true,
                        StripComments = false,
                        StripProcessingInstructions = false,
                        AllowedElements = new HashSet<string> { "svg", "script", "foreignObject", "animateTransform" },
                        AllowedAttributes = new HashSet<string> { "id", "onclick" },
                    };

                    HashSet<string> exprElements = ["iframe", "object", "embed", "set"];
                    opts.AllowedElements = exprElements;
                    opts.AllowedElements?.Add("animate");
                    opts.AllowedAttributes?.Add("onLoad");

                    var defaultElements = SvgSanitizerOptions.CreateDefaultAllowedElements();
                    defaultElements.Add("script");

                    var defaultAttributes = SvgSanitizerOptions.CreateDefaultAllowedAttributes();
                    defaultAttributes.Add("onerror");

                    var localElements = new HashSet<string> { "svg", "script" };
                    opts.AllowedElements = localElements;

                    var initOpts = new SvgSanitizerOptions
                    {
                        AllowedElements = { "script" },
                    };

                    return initOpts;
                }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<SvgSanitizerAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("STX8010", Severity: DiagnosticSeverity.Warning, MessageContains: "AllowStyleElement"),
                new ExpectedDiagnostic("STX8010", Severity: DiagnosticSeverity.Warning, MessageContains: "AllowExternalLinks"),
                new ExpectedDiagnostic("STX8010", Severity: DiagnosticSeverity.Warning, MessageContains: "AllowDataImageRasterUris"),
                new ExpectedDiagnostic("STX8010", Severity: DiagnosticSeverity.Warning, MessageContains: "StripComments"),
                new ExpectedDiagnostic("STX8010", Severity: DiagnosticSeverity.Warning, MessageContains: "StripProcessingInstructions"),
                new ExpectedDiagnostic("STX8010", Severity: DiagnosticSeverity.Warning, MessageContains: "script"),
                new ExpectedDiagnostic("STX8010", Severity: DiagnosticSeverity.Warning, MessageContains: "foreignObject"),
                new ExpectedDiagnostic("STX8010", Severity: DiagnosticSeverity.Warning, MessageContains: "animateTransform"),
                new ExpectedDiagnostic("STX8010", Severity: DiagnosticSeverity.Warning, MessageContains: "onclick"),
                new ExpectedDiagnostic("STX8010", Severity: DiagnosticSeverity.Warning, MessageContains: "iframe"),
                new ExpectedDiagnostic("STX8010", Severity: DiagnosticSeverity.Warning, MessageContains: "object"),
                new ExpectedDiagnostic("STX8010", Severity: DiagnosticSeverity.Warning, MessageContains: "embed"),
                new ExpectedDiagnostic("STX8010", Severity: DiagnosticSeverity.Warning, MessageContains: "set"),
                new ExpectedDiagnostic("STX8010", Severity: DiagnosticSeverity.Warning, MessageContains: "animate"),
                new ExpectedDiagnostic("STX8010", Severity: DiagnosticSeverity.Warning, MessageContains: "onLoad"),
                new ExpectedDiagnostic("STX8010", Severity: DiagnosticSeverity.Warning, MessageContains: "script"),
                new ExpectedDiagnostic("STX8010", Severity: DiagnosticSeverity.Warning, MessageContains: "onerror"),
                new ExpectedDiagnostic("STX8010", Severity: DiagnosticSeverity.Warning, MessageContains: "script"),
                new ExpectedDiagnostic("STX8010", Severity: DiagnosticSeverity.Warning, MessageContains: "script"),
            ],
            additionalReferences: s_svgRefs);
    }

    [Fact]
    public async Task STX8010_StrictAndDefaultOptions_ReportNothing()
    {
        const string source = """
            using System.Collections.Generic;
            using System.Text.Xml.Svg.Sanitizer;

            public static class Demo
            {
                public static SvgSanitizerOptions BuildStrict()
                {
                    var defaults = new SvgSanitizerOptions();
                    var strict = new SvgSanitizerOptions
                    {
                        AllowStyleElement = false,
                        AllowExternalLinks = false,
                        AllowDataImageRasterUris = false,
                        StripComments = true,
                        StripProcessingInstructions = true,
                        AllowedElements = new HashSet<string> { "svg", "rect", "path" },
                        AllowedAttributes = new HashSet<string> { "id", "fill", "on" },
                    };

                    var unrelated = new HashSet<string>();
                    unrelated.Add("script");
                    _ = defaults;
                    return strict;
                }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<SvgSanitizerAnalyzer>(
            source,
            [],
            additionalReferences: s_svgRefs);
    }

    [Fact]
    public async Task STX8011_UncachedSanitizerInLoop_HoistsToStaticReadonlyField()
    {
        const string source = """
            using System.Text.Xml.Svg.Sanitizer;

            public sealed class BatchSanitizer
            {
                public void CleanAll(string[] items)
                {
                    foreach (string item in items)
                    {
                        var sanitizer = new SvgSanitizer();
                        sanitizer.Sanitize(item, out _);
                    }
                }
            }
            """;

        const string expected = """
            using System.Text.Xml.Svg.Sanitizer;

            public sealed class BatchSanitizer
            {
                private static readonly SvgSanitizer s_sanitizer = new SvgSanitizer();
                public void CleanAll(string[] items)
                {
                    foreach (string item in items)
                    {
                        var sanitizer = s_sanitizer;
                        sanitizer.Sanitize(item, out _);
                    }
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<SvgSanitizerAnalyzer, SvgAndTriviaCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("STX8011", Severity: DiagnosticSeverity.Warning)],
            additionalReferences: s_svgRefs);
    }

    [Fact]
    public async Task STX8011_UncachedSanitizerInRequestHandlers_ReportsWarnings()
    {
        const string source = """
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Http;
            using Microsoft.AspNetCore.Mvc;
            using System.Text.Xml.Svg.Sanitizer;

            public sealed class UploadController : ControllerBase
            {
                public void Post(byte[] svgBytes)
                {
                    var sanitizer = new SvgSanitizer();
                    sanitizer.Sanitize(svgBytes, out _);
                }
            }

            public static class Endpoints
            {
                public static void Map(WebApplication app)
                {
                    app.MapPost("/svg", (byte[] body) =>
                    {
                        var sanitizer = new SvgSanitizer(new SvgSanitizerOptions { MaxDepth = 16 });
                        sanitizer.Sanitize(body, out _);
                    });
                }

                public static void Handle(HttpContext context, byte[] body)
                {
                    var sanitizer = new SvgSanitizer();
                    sanitizer.Sanitize(body, out _);
                }

                private static readonly SvgSanitizer s_cached = new SvgSanitizer();

                public static void Cached(HttpContext context, byte[] body)
                {
                    s_cached.Sanitize(body, out _);
                }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<SvgSanitizerAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("STX8011", Line: 10, Severity: DiagnosticSeverity.Warning),
                new ExpectedDiagnostic("STX8011", Line: 21, Severity: DiagnosticSeverity.Warning),
                new ExpectedDiagnostic("STX8011", Line: 28, Severity: DiagnosticSeverity.Warning),
            ],
            additionalReferences: s_svgRefs);
    }

    [Fact]
    public async Task STX8011_Utf8GetStringBeforeSanitize_RemovesDecode()
    {
        const string source = """
            using System.Text;
            using System.Text.Xml.Svg.Sanitizer;

            public static class Demo
            {
                private static readonly SvgSanitizer s_sanitizer = new SvgSanitizer();

                public static void Clean(byte[] utf8Svg)
                {
                    s_sanitizer.Sanitize(svg: Encoding.UTF8.GetString(utf8Svg), out _);
                }
            }
            """;

        const string expected = """
            using System.Text;
            using System.Text.Xml.Svg.Sanitizer;

            public static class Demo
            {
                private static readonly SvgSanitizer s_sanitizer = new SvgSanitizer();

                public static void Clean(byte[] utf8Svg)
                {
                    s_sanitizer.Sanitize(utf8Svg: utf8Svg, out _);
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<SvgSanitizerAnalyzer, SvgAndTriviaCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("STX8011", Severity: DiagnosticSeverity.Warning)],
            additionalReferences: s_svgRefs);

        const string stringReturnSource = """
            using System.Text;
            using System.Text.Xml.Svg.Sanitizer;

            public static class Demo
            {
                private static readonly SvgSanitizer s_sanitizer = new SvgSanitizer();

                public static string Clean(byte[] utf8Svg) =>
                    s_sanitizer.Sanitize(Encoding.UTF8.GetString(utf8Svg), out _);
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<SvgSanitizerAnalyzer>(
            stringReturnSource,
            [new ExpectedDiagnostic("STX8011", Severity: DiagnosticSeverity.Warning)],
            additionalReferences: s_svgRefs);
    }

    [Fact]
    public async Task STX8011_WithoutSvgSanitizerReference_ReportsNothing()
    {
        const string source = """
            public sealed class Plain
            {
                public string Run(string s) => s;
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<SvgSanitizerAnalyzer>(
            source,
            [],
            includeSystemTextXml: false);
    }

    [Fact]
    public async Task STX8011_SameTypeStaticOptions_AndLengthReturn_DoNotOfferUnsafeCodeFix()
    {
        const string source = """
            using System.Text;
            using System.Text.Xml.Svg.Sanitizer;

            public static class Demo
            {
                private static readonly SvgSanitizerOptions s_opts = new SvgSanitizerOptions();

                public static int CleanLength(byte[] utf8Svg)
                {
                    for (int i = 0; i < 1; i++)
                    {
                        var sanitizer = new SvgSanitizer(s_opts);
                        var cleaned = sanitizer.Sanitize(Encoding.UTF8.GetString(utf8Svg), out _);
                        return cleaned.Length;
                    }

                    return 0;
                }
            }
            """;

        using var workspace = new Microsoft.CodeAnalysis.AdhocWorkspace();
        var projectId = Microsoft.CodeAnalysis.ProjectId.CreateNewId();
        Microsoft.CodeAnalysis.Solution solution = workspace.CurrentSolution
            .AddProject(projectId, "T", "T", Microsoft.CodeAnalysis.LanguageNames.CSharp)
            .WithProjectParseOptions(projectId, Microsoft.CodeAnalysis.CSharp.CSharpParseOptions.Default.WithLanguageVersion(Microsoft.CodeAnalysis.CSharp.LanguageVersion.Preview))
            .WithProjectCompilationOptions(projectId, new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: Microsoft.CodeAnalysis.NullableContextOptions.Enable))
            .AddMetadataReferences(projectId, AnalyzerTestHarness.GetReferences(includeSystemTextXml: true, s_svgRefs));
        var docId = Microsoft.CodeAnalysis.DocumentId.CreateNewId(projectId);
        solution = solution.AddDocument(docId, "Test0.cs", Microsoft.CodeAnalysis.Text.SourceText.From(source));
        Microsoft.CodeAnalysis.Document doc = solution.GetDocument(docId)!;
        Microsoft.CodeAnalysis.Compilation compilation = (await doc.Project.GetCompilationAsync())!;
        Microsoft.CodeAnalysis.Diagnostics.CompilationWithAnalyzers cwa = compilation.WithAnalyzers([new SvgSanitizerAnalyzer()]);
        System.Collections.Immutable.ImmutableArray<Microsoft.CodeAnalysis.Diagnostic> diagnostics = await cwa.GetAnalyzerDiagnosticsAsync();
        Assert.Equal(2, diagnostics.Length);
        var provider = new SvgAndTriviaCodeFixProvider();
        foreach (Microsoft.CodeAnalysis.Diagnostic diag in diagnostics)
        {
            var actions = new List<Microsoft.CodeAnalysis.CodeActions.CodeAction>();
            var ctx = new Microsoft.CodeAnalysis.CodeFixes.CodeFixContext(doc, diag, (a, _) => actions.Add(a), CancellationToken.None);
            await provider.RegisterCodeFixesAsync(ctx);
            Assert.Empty(actions);
        }
    }
}
