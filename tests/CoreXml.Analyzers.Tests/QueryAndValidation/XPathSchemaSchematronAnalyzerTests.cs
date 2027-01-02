using CoreXml.Analyzers.QueryAndValidation;
using CoreXml.CodeFixes.QueryAndValidation;
using Microsoft.CodeAnalysis;
using NUnit.Framework;

namespace CoreXml.Analyzers.Tests.QueryAndValidation;

public sealed class XPathSchemaSchematronAnalyzerTests
{
    private static readonly MetadataReference[] s_queryRefs =
    [
        AnalyzerTestHarness.XPathXmlReference,
        AnalyzerTestHarness.SchemaXmlReference,
        AnalyzerTestHarness.SchematronXmlReference,
    ];

    [Test]
    public async Task STX7001_EmptyNamespaceContextMutation_RewritesToNewContext()
    {
        const string source = """
            using CoreXml.XPath;

            public static class Demo
            {
                public static XmlNamespaceContext Build() => XmlNamespaceContext.Empty.AddNamespace("p", "urn:x");
            }
            """;

        const string expected = """
            using CoreXml.XPath;

            public static class Demo
            {
                public static XmlNamespaceContext Build() => new XmlNamespaceContext().AddNamespace("p", "urn:x");
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<XPathSchemaSchematronAnalyzer, QueryAndValidationCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("CXML7001", Severity: DiagnosticSeverity.Warning)],
            additionalReferences: s_queryRefs);
    }

    [Test]
    public async Task STX7002_And_STX7003_InvalidXPathSyntaxPrefixAndEscapingNode_ReportWarnings()
    {
        const string source = """
            using CoreXml.Dom;
            using CoreXml.XPath;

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
                new ExpectedDiagnostic("CXML7002", Severity: DiagnosticSeverity.Warning, MessageContains: "Unclosed '['"),
                new ExpectedDiagnostic("CXML7002", Severity: DiagnosticSeverity.Warning, MessageContains: "p:"),
                new ExpectedDiagnostic("CXML7003", Severity: DiagnosticSeverity.Warning),
            ],
            additionalReferences: s_queryRefs);
    }

    [Test]
    public async Task STX7004_UncachedXPathCompile_HoistsToStaticReadonlyField()
    {
        const string source = """
            using CoreXml.Dom;
            using CoreXml.XPath;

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
            using CoreXml.Dom;
            using CoreXml.XPath;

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
            [new ExpectedDiagnostic("CXML7004", Severity: DiagnosticSeverity.Warning)],
            additionalReferences: s_queryRefs);
    }

    [Test]
    public async Task STX7005_EvaluateAsString_RewritesToEvaluateString()
    {
        const string source = """
            using CoreXml.Dom;
            using CoreXml.XPath;

            public static class Demo
            {
                public static string Get(XmlXPathExpression expr, XmlDocument doc) => expr.Evaluate(doc).AsString();
            }
            """;

        const string expected = """
            using CoreXml.Dom;
            using CoreXml.XPath;

            public static class Demo
            {
                public static string Get(XmlXPathExpression expr, XmlDocument doc) => expr.EvaluateString(doc);
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<XPathSchemaSchematronAnalyzer, QueryAndValidationCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("CXML7005", Severity: DiagnosticSeverity.Info)],
            additionalReferences: s_queryRefs);
    }

    [Test]
    public async Task STX7007_SchemaDiagnosticsCountZero_RewritesToIsValid()
    {
        const string source = """
            using CoreXml.Schema;

            public static class Demo
            {
                public static bool Check(XmlSchemaValidationResult result) => result.Diagnostics.Count == 0;
            }
            """;

        const string expected = """
            using CoreXml.Schema;

            public static class Demo
            {
                public static bool Check(XmlSchemaValidationResult result) => result.IsValid;
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<XPathSchemaSchematronAnalyzer, QueryAndValidationCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("CXML7007", Severity: DiagnosticSeverity.Warning)],
            additionalReferences: s_queryRefs);
    }

    [Test]
    public async Task STX7008_STX7009_STX7010_SchemaSecurityAndPerformance_ReportAndFixUtf8()
    {
        const string source = """
            using System.Text;
            using CoreXml.Schema;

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
            using CoreXml.Schema;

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
            [new ExpectedDiagnostic("CXML7010", Severity: DiagnosticSeverity.Info)],
            additionalReferences: s_queryRefs);
    }

    [Test]
    public async Task STX7013_And_STX7014_SchematronFindingsCountAndCancellationToken_ReportAndFix()
    {
        const string source = """
            using CoreXml.Schematron;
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
            using CoreXml.Schematron;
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
                new ExpectedDiagnostic("CXML7014", Severity: DiagnosticSeverity.Warning),
                new ExpectedDiagnostic("CXML7013", Severity: DiagnosticSeverity.Warning),
            ],
            additionalReferences: s_queryRefs);
    }

    [Test]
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
                new ExpectedDiagnostic("CXML7006", Severity: DiagnosticSeverity.Info),
                new ExpectedDiagnostic("CXML7006", Severity: DiagnosticSeverity.Info),
                new ExpectedDiagnostic("CXML7011", Severity: DiagnosticSeverity.Info),
                new ExpectedDiagnostic("CXML7016", Severity: DiagnosticSeverity.Info),
            ],
            includeSystemTextXml: false);
    }

    [Test]
    public async Task STX7005_EvaluateOnXmlElementView_AsString_DoesNotReport()
    {
        const string source = """
            using CoreXml;
            using CoreXml.Dom;
            using CoreXml.XPath;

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

    [Test]
    public async Task STX7004_HoistWithStaticNamespaceContext_InsertsAfterExistingStaticField()
    {
        const string source = """
            using CoreXml.Dom;
            using CoreXml.XPath;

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
            using CoreXml.Dom;
            using CoreXml.XPath;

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
            [new ExpectedDiagnostic("CXML7004", Severity: DiagnosticSeverity.Warning)],
            additionalReferences: s_queryRefs);
    }

    [Test]
    public async Task STX7008_And_STX7009_XmlSchemaRegexCompile_TimeoutAndLoopChecks()
    {
        const string source = """
            using System;
            using System.Text.RegularExpressions;
            using CoreXml.Schema;
            using System.Threading;

            public sealed class RegexDemo
            {
                private static readonly Regex s_ok = XmlSchemaRegex.Compile("[a-z]+");
                private static readonly Regex s_okTimeout = XmlSchemaRegex.Compile("[a-z]+", matchTimeout: TimeSpan.FromMilliseconds(250));
                private static readonly Regex s_okNull = XmlSchemaRegex.Compile("[a-z]+", matchTimeout: null);
                private static readonly Regex s_inf = XmlSchemaRegex.Compile("[a-z]+", matchTimeout: Timeout.InfiniteTimeSpan);
                private static readonly Regex s_regexInf = XmlSchemaRegex.Compile("[a-z]+", matchTimeout: Regex.InfiniteMatchTimeout);
                private static readonly Regex s_zero = XmlSchemaRegex.Compile("[a-z]+", matchTimeout: TimeSpan.Zero);
                private static readonly Regex s_neg = XmlSchemaRegex.Compile("[a-z]+", matchTimeout: TimeSpan.FromMilliseconds(-5));
                private static readonly Regex s_default = XmlSchemaRegex.Compile("[a-z]+", matchTimeout: default(TimeSpan));
                private static readonly Regex s_negUnary = XmlSchemaRegex.Compile("[a-z]+", matchTimeout: -TimeSpan.FromSeconds(1));

                public void Loop(string dynamicPattern, int count)
                {
                    for (int i = 0; i < count; i++)
                    {
                        _ = XmlSchemaRegex.Compile("[0-9]+");
                        _ = XmlSchemaRegex.Compile(dynamicPattern);
                    }
                }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<XPathSchemaSchematronAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("CXML7008", Line: 11, Severity: DiagnosticSeverity.Warning, MessageContains: "InfiniteTimeSpan"),
                new ExpectedDiagnostic("CXML7008", Line: 12, Severity: DiagnosticSeverity.Warning, MessageContains: "InfiniteMatchTimeout"),
                new ExpectedDiagnostic("CXML7008", Line: 13, Severity: DiagnosticSeverity.Warning, MessageContains: "TimeSpan.Zero"),
                new ExpectedDiagnostic("CXML7008", Line: 14, Severity: DiagnosticSeverity.Warning, MessageContains: "TimeSpan.Zero"),
                new ExpectedDiagnostic("CXML7008", Line: 15, Severity: DiagnosticSeverity.Warning, MessageContains: "TimeSpan.Zero"),
                new ExpectedDiagnostic("CXML7008", Line: 16, Severity: DiagnosticSeverity.Warning, MessageContains: "TimeSpan.Zero"),
                new ExpectedDiagnostic("CXML7009", Line: 22, Severity: DiagnosticSeverity.Warning, MessageContains: "XmlSchemaRegex"),
                new ExpectedDiagnostic("CXML7009", Line: 23, Severity: DiagnosticSeverity.Warning, MessageContains: "XmlSchemaRegex"),
            ],
            additionalReferences: s_queryRefs);

        const string fixSource = """
            using System.Text.RegularExpressions;
            using CoreXml.Schema;

            public sealed class RegexLoop
            {
                public bool MatchAll(string[] values)
                {
                    foreach (string v in values)
                    {
                        if (!XmlSchemaRegex.Compile("[0-9]+").IsMatch(v)) return false;
                    }
                    return true;
                }
            }
            """;

        const string fixExpected = """
            using System.Text.RegularExpressions;
            using CoreXml.Schema;

            public sealed class RegexLoop
            {
                private static readonly Regex s_compiled = XmlSchemaRegex.Compile("[0-9]+");
                public bool MatchAll(string[] values)
                {
                    foreach (string v in values)
                    {
                        if (!s_compiled.IsMatch(v)) return false;
                    }
                    return true;
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<XPathSchemaSchematronAnalyzer, QueryAndValidationCodeFixProvider>(
            fixSource,
            fixExpected,
            [new ExpectedDiagnostic("CXML7009", Line: 10, Severity: DiagnosticSeverity.Warning)],
            additionalReferences: s_queryRefs);
    }

    [Test]
    public async Task STX7003_DetectsEscapingNodeBearingXdmValues_AndAllowsOwnedAtomics()
    {
        const string source = """
            using System;
            using System.Collections;
            using System.Collections.Generic;
            using CoreXml.Dom;
            using CoreXml.XPath;
            using CoreXml.XPath2;

            namespace CoreXml.XPath2
            {
                public readonly struct XdmItem
                {
                    public static XdmItem FromNode(XmlXPathNode node) => default;
                    public static XdmItem FromString(string value) => default;
                    public static XdmItem FromInteger(long value) => default;
                    public XdmItem Atomize() => default;
                }

                public readonly struct XdmSequence : IReadOnlyList<XdmItem>
                {
                    public static XdmSequence Empty => default;
                    public static XdmSequence FromNodes(IReadOnlyList<XmlXPathNode> nodes) => default;
                    public static XdmSequence Singleton(XdmItem item) => default;
                    public static XdmSequence Create(ReadOnlySpan<XdmItem> items) => default;
                    public XdmSequence Atomize() => default;
                    public int Count => 0;
                    public XdmItem this[int index] => default;
                    public IEnumerator<XdmItem> GetEnumerator() => throw new NotSupportedException();
                    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
                }

                public sealed class XmlXPath2Expression
                {
                    public XdmSequence Evaluate(XmlDocument doc) => default;
                    public XdmSequence Evaluate(XmlElementView elem) => default;
                }

                public static class XmlDocumentXPath2Extensions
                {
                    public static XdmSequence EvaluateXPath2(this XmlDocument doc, string expr) => default;
                    public static XdmSequence EvaluateXPath2(this XmlElementView elem, string expr) => default;
                }
            }

            public static class Demo
            {
                public static XdmSequence EscapeEval(string xml)
                {
                    using var doc = XmlDocument.Parse(xml);
                    return doc.EvaluateXPath2("//item");
                }

                public static XdmSequence EscapeCompiledEval(string xml, XmlXPath2Expression expr)
                {
                    using var doc = XmlDocument.Parse(xml);
                    var root = doc.RootElement;
                    return expr.Evaluate(root);
                }

                public static XdmItem EscapeIndexedItem(string xml)
                {
                    using var doc = XmlDocument.Parse(xml);
                    var seq = doc.EvaluateXPath2("//item");
                    return seq[0];
                }

                public static XdmItem EscapeFromNode(string xml)
                {
                    using var doc = XmlDocument.Parse(xml);
                    var node = doc.SelectSingleNode("//item");
                    return XdmItem.FromNode(node!.Value);
                }

                public static XdmSequence EscapeFromNodes(string xml)
                {
                    using var doc = XmlDocument.Parse(xml);
                    var nodes = doc.SelectNodes("//item");
                    return XdmSequence.FromNodes(nodes);
                }

                public static XdmItem EscapeForeachItem(string xml)
                {
                    using var doc = XmlDocument.Parse(xml);
                    foreach (XdmItem item in doc.EvaluateXPath2("//item"))
                    {
                        return item;
                    }
                    return default;
                }

                public static XdmItem SafeAtomicCopy(string xml)
                {
                    using var doc = XmlDocument.Parse(xml);
                    return XdmItem.FromString(doc.RootElement.LocalName);
                }

                public static XdmSequence SafeAtomized(string xml)
                {
                    using var doc = XmlDocument.Parse(xml);
                    return doc.EvaluateXPath2("//item").Atomize();
                }

                public static XdmSequence SafeScalarCount(string xml)
                {
                    using var doc = XmlDocument.Parse(xml);
                    return doc.EvaluateXPath2("count(//item)");
                }

                public static XdmSequence SafeEmpty(string xml)
                {
                    using var doc = XmlDocument.Parse(xml);
                    _ = doc;
                    return XdmSequence.Empty;
                }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<XPathSchemaSchematronAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("CXML7003", Line: 49, Severity: DiagnosticSeverity.Warning, MessageContains: "XdmSequence"),
                new ExpectedDiagnostic("CXML7003", Line: 56, Severity: DiagnosticSeverity.Warning, MessageContains: "XdmSequence"),
                new ExpectedDiagnostic("CXML7003", Line: 63, Severity: DiagnosticSeverity.Warning, MessageContains: "XdmItem"),
                new ExpectedDiagnostic("CXML7003", Line: 70, Severity: DiagnosticSeverity.Warning, MessageContains: "XdmItem"),
                new ExpectedDiagnostic("CXML7003", Line: 77, Severity: DiagnosticSeverity.Warning, MessageContains: "XdmSequence"),
                new ExpectedDiagnostic("CXML7003", Line: 85, Severity: DiagnosticSeverity.Warning, MessageContains: "XdmItem"),
            ],
            additionalReferences: s_queryRefs);
    }

    [Test]
    public async Task CXML7009_And_CXML7015_StaticLazyAndPrivateHelper_Suppressed_WhilePerCallReports()
    {
        const string source = """
            using System;
            using CoreXml.Schema;
            using CoreXml.Schematron;

            public sealed class CacheDemo
            {
                private static readonly Lazy<XmlCompiledSchema> s_xsdLazy =
                    new(() => XmlCompiledSchema.Compile("<xs:schema xmlns:xs='http://www.w3.org/2001/XMLSchema'/>"));

                private static readonly Lazy<SchematronSchema> s_schLazy =
                    new(() => SchematronSchema.Compile("<schema xmlns='http://purl.oclc.org/dsdl/schematron'/>"));

                private static readonly SchematronSchema s_schHelper = BuildSchematron();

                private static SchematronSchema BuildSchematron() =>
                    SchematronSchema.Compile("<schema xmlns='http://purl.oclc.org/dsdl/schematron'/>");

                public static XmlCompiledSchema UncachedXsd() =>
                    XmlCompiledSchema.Compile("<xs:schema xmlns:xs='http://www.w3.org/2001/XMLSchema'/>");

                public static SchematronSchema UncachedSch() =>
                    SchematronSchema.Compile("<schema xmlns='http://purl.oclc.org/dsdl/schematron'/>");

                public static void Touch() => _ = (s_xsdLazy.Value, s_schLazy.Value, s_schHelper);
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<XPathSchemaSchematronAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("CXML7009", Line: 19, Severity: DiagnosticSeverity.Warning),
                new ExpectedDiagnostic("CXML7015", Line: 22, Severity: DiagnosticSeverity.Warning),
            ],
            additionalReferences: s_queryRefs);
    }
}
