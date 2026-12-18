using System.Text.Xml.Analyzers.Core;
using System.Text.Xml.CodeFixes.Core;
using Microsoft.CodeAnalysis;
using Xunit;

namespace System.Text.Xml.Analyzers.Tests.Core;

public sealed class CoreLifetimeAnalyzerTests
{
    [Fact]
    public async Task STX1007_DetectsAndFixesUndisposedDomXmlDocument()
    {
        const string Source = """
            using System.Text.Xml.Dom;

            public static class Demo
            {
                public static string ReadRoot(string xml)
                {
                    var doc = XmlDocument.Parse(xml);
                    return doc.RootElement.LocalName;
                }
            }
            """;

        const string Fixed = """
            using System.Text.Xml.Dom;

            public static class Demo
            {
                public static string ReadRoot(string xml)
                {
                    using var doc = XmlDocument.Parse(xml);
                    return doc.RootElement.LocalName;
                }
            }
            """;

        ExpectedDiagnostic[] expected =
        [
            new(DiagnosticIds.UndisposedXmlResource, Line: 7, Column: 13, MessageContains: "doc"),
        ];

        await AnalyzerTestHarness.VerifyCodeFixAsync<CoreLifetimeAnalyzer, CoreLifetimeCodeFixProvider>(Source, Fixed, expected);
    }

    [Fact]
    public async Task STX1008_DetectsAndFixesEscapingXmlElementView()
    {
        const string Source = """
            using System.Text.Xml.Dom;

            public static class Demo
            {
                public static object Escape(string xml)
                {
                    using var doc = XmlDocument.Parse(xml);
                    return doc.RootElement;
                }
            }
            """;

        const string Fixed = """
            using System.Text.Xml.Dom;

            public static class Demo
            {
                public static object Escape(string xml)
                {
                    using var doc = XmlDocument.Parse(xml);
                    return doc.RootElement.ToElementNode();
                }
            }
            """;

        ExpectedDiagnostic[] expected =
        [
            new(DiagnosticIds.EscapingDomView, Line: 8, Column: 16, MessageContains: "XmlElementView"),
        ];

        await AnalyzerTestHarness.VerifyCodeFixAsync<CoreLifetimeAnalyzer, CoreLifetimeCodeFixProvider>(Source, Fixed, expected);
    }

    [Fact]
    public async Task STX1009_DetectsAndFixesMissingUtf8XmlWriterComplete()
    {
        const string Source = """
            using System.Buffers;
            using System.Text.Xml;

            public static class Demo
            {
                public static void Write(ArrayBufferWriter<byte> buffer)
                {
                    using var writer = new Utf8XmlWriter(buffer);
                    writer.StartElement("Root");
                    writer.EndElement();
                }
            }
            """;

        const string Fixed = """
            using System.Buffers;
            using System.Text.Xml;

            public static class Demo
            {
                public static void Write(ArrayBufferWriter<byte> buffer)
                {
                    using var writer = new Utf8XmlWriter(buffer);
                    writer.StartElement("Root");
                    writer.EndElement();
                    writer.Complete();
                }
            }
            """;

        ExpectedDiagnostic[] expected =
        [
            new(DiagnosticIds.MissingWriterCompletion, Line: 8, Column: 19, MessageContains: "Complete()"),
        ];

        await AnalyzerTestHarness.VerifyCodeFixAsync<CoreLifetimeAnalyzer, CoreLifetimeCodeFixProvider>(Source, Fixed, expected);
    }

    [Fact]
    public async Task STX1011_DetectsMultipleAsyncEnumerableEnumeration()
    {
        const string Source = """
            using System.IO;
            using System.Text.Xml;
            using System.Threading.Tasks;

            public static class Demo
            {
                public static async Task ReadTwiceAsync(Stream s)
                {
                    var items = XmlSerializer.DeserializeAsyncEnumerable<string>(s);
                    await foreach (string _ in items) { }
                    await foreach (string _ in items) { }
                }
            }
            """;

        ExpectedDiagnostic[] expected =
        [
            new(DiagnosticIds.MultipleAsyncEnumerableEnumeration, Line: 11, Column: 36, MessageContains: "items"),
        ];

        await AnalyzerTestHarness.VerifyAnalyzerAsync<CoreLifetimeAnalyzer>(Source, expected);
    }

    [Fact]
    public async Task STX1007_And_STX1011_NoFalsePositivesForUsingStatementOrExclusiveBranches()
    {
        const string Source = """
            using System.IO;
            using System.Text.Xml;
            using System.Text.Xml.Dom;
            using System.Threading.Tasks;

            public static class Demo
            {
                public static string UsingStatement(string xml)
                {
                    var doc = XmlDocument.Parse(xml);
                    using (doc)
                    {
                        return doc.RootElement.LocalName;
                    }
                }

                public static async Task ExclusiveBranchesAsync(Stream s, bool fast)
                {
                    var items = XmlSerializer.DeserializeAsyncEnumerable<string>(s);
                    if (fast)
                    {
                        await foreach (string _ in items) { }
                    }
                    else
                    {
                        await foreach (string _ in items) { }
                    }
                }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<CoreLifetimeAnalyzer>(Source, []);
    }

    [Fact]
    public async Task STX1009_InsertsCompleteBeforeExplicitDispose()
    {
        const string Source = """
            using System.Buffers;
            using System.Text.Xml;

            public static class Demo
            {
                public static void Write(ArrayBufferWriter<byte> buffer)
                {
                    var writer = new Utf8XmlWriter(buffer);
                    writer.StartElement("Root");
                    writer.EndElement();
                    writer.Dispose();
                }
            }
            """;

        const string Fixed = """
            using System.Buffers;
            using System.Text.Xml;

            public static class Demo
            {
                public static void Write(ArrayBufferWriter<byte> buffer)
                {
                    var writer = new Utf8XmlWriter(buffer);
                    writer.StartElement("Root");
                    writer.EndElement();
                    writer.Complete();
                    writer.Dispose();
                }
            }
            """;

        ExpectedDiagnostic[] expected =
        [
            new(DiagnosticIds.MissingWriterCompletion, Line: 8, Column: 13, MessageContains: "Complete()"),
        ];

        await AnalyzerTestHarness.VerifyCodeFixAsync<CoreLifetimeAnalyzer, CoreLifetimeCodeFixProvider>(Source, Fixed, expected);
    }
}
