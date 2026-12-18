using System.Text.Xml.Analyzers.QueryAndValidation;
using System.Text.Xml.CodeFixes.QueryAndValidation;
using Microsoft.CodeAnalysis;
using Xunit;

namespace System.Text.Xml.Analyzers.Tests.QueryAndValidation;

public sealed class XPathSchemaSchematronAnalyzerTests
{
    private static readonly MetadataReference[] s_queryRefs =
    [
        AnalyzerTestHarness.XPathXmlReference,
        AnalyzerTestHarness.SchemaXmlReference,
        AnalyzerTestHarness.SchematronXmlReference,
    ];

    [Fact]
    public async Task STX7001_EmptyNamespaceContextMutation_RewritesToNewContext()
    {
        const string source = """
            using System.Text.Xml.XPath;

            public static class Demo
            {
                public static XmlNamespaceContext Build() => XmlNamespaceContext.Empty.AddNamespace("p", "urn:x");
            }
            """;

        const string expected = """
            using System.Text.Xml.XPath;

            public static class Demo
            {
                public static XmlNamespaceContext Build() => new XmlNamespaceContext().AddNamespace("p", "urn:x");
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<XPathSchemaSchematronAnalyzer, QueryAndValidationCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("STX7001", Severity: DiagnosticSeverity.Warning)],
            additionalReferences: s_queryRefs);
    }

    [Fact]
    public async Task STX7002_And_STX7003_InvalidXPathSyntaxPrefixAndEscapingNode_ReportWarnings()
    {
        const string source = """
            using System.Text.Xml.Dom;
            using System.Text.Xml.XPath;

            public static class Demo
            {
                private static readonly XmlXPathExpression s_bad = XmlXPathExpression.Compile("//item[@id='1'");
                private static readonly XmlXPathExpression s_prefix = XmlXPathExpression.Compile("//p:item");

                public static XmlXPathNode? Escape(string xml)
                {
                    using var doc = XmlDocument.Parse(xml);
                    return doc.SelectSingleNode("//a");
                }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<XPathSchemaSchematronAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("STX7002", Severity: DiagnosticSeverity.Warning, MessageContains: "Unclosed '['"),
                new ExpectedDiagnostic("STX7002", Severity: DiagnosticSeverity.Warning, MessageContains: "p:"),
                new ExpectedDiagnostic("STX7003", Severity: DiagnosticSeverity.Warning),
            ],
            additionalReferences: s_queryRefs);
    }

    [Fact]
    public async Task STX7004_UncachedXPathCompile_HoistsToStaticReadonlyField()
    {
        const string source = """
            using System.Text.Xml.Dom;
            using System.Text.Xml.XPath;

            public sealed class QueryService
            {
                public string Query(XmlDocument doc)
                {
                    var expr = XmlXPathExpression.Compile("string(/root/name)");
                    return expr.EvaluateString(doc);
                }
            }
            """;

        const string expected = """
            using System.Text.Xml.Dom;
            using System.Text.Xml.XPath;

            public sealed class QueryService
            {
                private static readonly XmlXPathExpression s_xpath = XmlXPathExpression.Compile("string(/root/name)");
                public string Query(XmlDocument doc)
                {
                    var expr = s_xpath;
                    return expr.EvaluateString(doc);
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<XPathSchemaSchematronAnalyzer, QueryAndValidationCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("STX7004", Severity: DiagnosticSeverity.Warning)],
            additionalReferences: s_queryRefs);
    }

    [Fact]
    public async Task STX7005_EvaluateAsString_RewritesToEvaluateString()
    {
        const string source = """
            using System.Text.Xml.Dom;
            using System.Text.Xml.XPath;

            public static class Demo
            {
                public static string Get(XmlXPathExpression expr, XmlDocument doc) => expr.Evaluate(doc).AsString();
            }
            """;

        const string expected = """
            using System.Text.Xml.Dom;
            using System.Text.Xml.XPath;

            public static class Demo
            {
                public static string Get(XmlXPathExpression expr, XmlDocument doc) => expr.EvaluateString(doc);
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<XPathSchemaSchematronAnalyzer, QueryAndValidationCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("STX7005", Severity: DiagnosticSeverity.Info)],
            additionalReferences: s_queryRefs);
    }

    [Fact]
    public async Task STX7007_SchemaDiagnosticsCountZero_RewritesToIsValid()
    {
        const string source = """
            using System.Text.Xml.Schema;

            public static class Demo
            {
                public static bool Check(XmlSchemaValidationResult result) => result.Diagnostics.Count == 0;
            }
            """;

        const string expected = """
            using System.Text.Xml.Schema;

            public static class Demo
            {
                public static bool Check(XmlSchemaValidationResult result) => result.IsValid;
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<XPathSchemaSchematronAnalyzer, QueryAndValidationCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("STX7007", Severity: DiagnosticSeverity.Warning)],
            additionalReferences: s_queryRefs);
    }

    [Fact]
    public async Task STX7008_STX7009_STX7010_SchemaSecurityAndPerformance_ReportAndFixUtf8()
    {
        const string source = """
            using System.Text;
            using System.Text.Xml.Schema;

            public static class Demo
            {
                public static XmlSchemaValidationResult Validate(XmlCompiledSchema schema, byte[] utf8)
                {
                    return schema.Validate(Encoding.UTF8.GetString(utf8));
                }
            }
            """;

        const string expected = """
            using System.Text;
            using System.Text.Xml.Schema;

            public static class Demo
            {
                public static XmlSchemaValidationResult Validate(XmlCompiledSchema schema, byte[] utf8)
                {
                    return schema.Validate(utf8);
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<XPathSchemaSchematronAnalyzer, QueryAndValidationCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("STX7010", Severity: DiagnosticSeverity.Info)],
            additionalReferences: s_queryRefs);
    }

    [Fact]
    public async Task STX7013_And_STX7014_SchematronFindingsCountAndCancellationToken_ReportAndFix()
    {
        const string source = """
            using System.Text.Xml.Schematron;
            using System.Threading;

            public static class Demo
            {
                public static bool Check(SchematronSchema schema, string xml, CancellationToken ct)
                {
                    var report = schema.Validate(xml, new SchematronValidationOptions());
                    return report.Findings.Count == 0;
                }
            }
            """;

        const string expectedAfterCtFix = """
            using System.Text.Xml.Schematron;
            using System.Threading;

            public static class Demo
            {
                public static bool Check(SchematronSchema schema, string xml, CancellationToken ct)
                {
                    var report = schema.Validate(xml, new SchematronValidationOptions() { CancellationToken = ct });
                    return report.Findings.Count == 0;
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<XPathSchemaSchematronAnalyzer, QueryAndValidationCodeFixProvider>(
            source,
            expectedAfterCtFix,
            [
                new ExpectedDiagnostic("STX7014", Severity: DiagnosticSeverity.Warning),
                new ExpectedDiagnostic("STX7013", Severity: DiagnosticSeverity.Warning),
            ],
            additionalReferences: s_queryRefs);
    }

    [Fact]
    public async Task STX7006_STX7011_STX7016_LegacyBclMigration_ReportsInStandaloneMode()
    {
        const string source = """
            using System.Xml;
            using System.Xml.Schema;
            using System.Xml.XPath;
            using System.Xml.Xsl;

            public static class Legacy
            {
                public static void Run(XmlNameTable nt)
                {
                    _ = XPathExpression.Compile("//a");
                    _ = new XmlNamespaceManager(nt);
                    _ = new XmlSchemaSet();
                    _ = new XslCompiledTransform();
                }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<XPathSchemaSchematronAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("STX7006", Severity: DiagnosticSeverity.Info),
                new ExpectedDiagnostic("STX7006", Severity: DiagnosticSeverity.Info),
                new ExpectedDiagnostic("STX7011", Severity: DiagnosticSeverity.Info),
                new ExpectedDiagnostic("STX7016", Severity: DiagnosticSeverity.Info),
            ],
            includeSystemTextXml: false);
    }

    [Fact]
    public async Task STX7005_EvaluateOnXmlElementView_AsString_DoesNotReport()
    {
        const string source = """
            using System.Text.Xml;
            using System.Text.Xml.Dom;
            using System.Text.Xml.XPath;

            public static class Demo
            {
                private static readonly XmlXPathExpression s_expr = XmlXPathExpression.Compile("string(@id)");

                public static string GetId(XmlElementView view)
                    => s_expr.Evaluate(view).AsString();
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<XPathSchemaSchematronAnalyzer>(
            source,
            [],
            additionalReferences: s_queryRefs);
    }

    [Fact]
    public async Task STX7004_HoistWithStaticNamespaceContext_InsertsAfterExistingStaticField()
    {
        const string source = """
            using System.Text.Xml.Dom;
            using System.Text.Xml.XPath;

            public sealed class QueryService
            {
                private static readonly XmlNamespaceContext s_ns = new XmlNamespaceContext().AddNamespace("p", "urn:test");

                public string Query(XmlDocument doc)
                {
                    var expr = XmlXPathExpression.Compile("string(/p:root)", s_ns);
                    return expr.EvaluateString(doc);
                }
            }
            """;

        const string expected = """
            using System.Text.Xml.Dom;
            using System.Text.Xml.XPath;

            public sealed class QueryService
            {
                private static readonly XmlNamespaceContext s_ns = new XmlNamespaceContext().AddNamespace("p", "urn:test");
                private static readonly XmlXPathExpression s_xpath = XmlXPathExpression.Compile("string(/p:root)", s_ns);

                public string Query(XmlDocument doc)
                {
                    var expr = s_xpath;
                    return expr.EvaluateString(doc);
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<XPathSchemaSchematronAnalyzer, QueryAndValidationCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("STX7004", Severity: DiagnosticSeverity.Warning)],
            additionalReferences: s_queryRefs);
    }
}
