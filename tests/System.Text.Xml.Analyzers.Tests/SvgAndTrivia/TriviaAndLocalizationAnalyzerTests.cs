using System.Text.Xml.Analyzers.SvgAndTrivia;
using System.Text.Xml.CodeFixes.SvgAndTrivia;
using Microsoft.CodeAnalysis;
using Xunit;

namespace System.Text.Xml.Analyzers.Tests.SvgAndTrivia;

public sealed class TriviaAndLocalizationAnalyzerTests
{
    private static readonly MetadataReference[] s_triviaAndLocRefs =
    [
        AnalyzerTestHarness.TriviaXmlReference,
        AnalyzerTestHarness.LocalizationXmlReference,
    ];

    [Fact]
    public async Task STX8020_InsertElementAfterInterpolated_RewritesToUtf8XmlWriter()
    {
        const string source = """
            using System.Text.Xml.Trivia;

            public static class Demo
            {
                public static string Insert(XmlTriviaDocument doc, string userText)
                {
                    var patcher = new XmlSpanPatcher(doc);
                    var anchor = doc.Root.Element("a")!;
                    patcher.InsertElementAfter(anchor, rawXmlFragment: $"<item>{userText}</item>");
                    return patcher.ToXmlString();
                }
            }
            """;

        const string expected = """
            using System.Text.Xml.Trivia;

            public static class Demo
            {
                public static string Insert(XmlTriviaDocument doc, string userText)
                {
                    var patcher = new XmlSpanPatcher(doc);
                    var anchor = doc.Root.Element("a")!;
                    patcher.InsertElementAfter(anchor, writeFragment: writer => { writer.StartElement("item"); writer.Text(userText); writer.FullEndElement(); });
                    return patcher.ToXmlString();
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<TriviaAndLocalizationAnalyzer, SvgAndTriviaCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("STX8020", Severity: DiagnosticSeverity.Warning)],
            additionalReferences: s_triviaAndLocRefs);
    }

    [Fact]
    public async Task STX8020_InsertElementBeforeConcatValueType_RewritesToUtf8XmlWriter()
    {
        const string source = """
            using System.Text.Xml.Trivia;

            public static class Demo
            {
                public static string Insert(XmlTriviaDocument doc, int count)
                {
                    var patcher = new XmlSpanPatcher(doc);
                    var anchor = doc.Root.Element("a")!;
                    patcher.InsertElementBefore(anchor, "<count>" + count + "</count>");
                    return patcher.ToXmlString();
                }
            }
            """;

        const string expected = """
            using System.Text.Xml.Trivia;

            public static class Demo
            {
                public static string Insert(XmlTriviaDocument doc, int count)
                {
                    var patcher = new XmlSpanPatcher(doc);
                    var anchor = doc.Root.Element("a")!;
                    patcher.InsertElementBefore(anchor, writer => { writer.StartElement("count"); writer.Text((count).ToString()); writer.FullEndElement(); });
                    return patcher.ToXmlString();
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<TriviaAndLocalizationAnalyzer, SvgAndTriviaCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("STX8020", Severity: DiagnosticSeverity.Warning)],
            additionalReferences: s_triviaAndLocRefs);
    }

    [Fact]
    public async Task STX8020_XliffAndAndroidFixes_RewriteSafely()
    {
        const string xliff12Source = """
            using System.Text.Xml.Localization;

            public static class Demo
            {
                public static string Update(Xliff12Document doc, string text) =>
                    doc.SetTargetRawXml("u1", targetInnerXml: text).ToXmlString();
            }
            """;

        const string xliff12Expected = """
            using System.Text.Xml.Localization;

            public static class Demo
            {
                public static string Update(Xliff12Document doc, string text) =>
                    doc.SetTargetText("u1", targetText: text).ToXmlString();
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<TriviaAndLocalizationAnalyzer, SvgAndTriviaCodeFixProvider>(
            xliff12Source,
            xliff12Expected,
            [new ExpectedDiagnostic("STX8020", Severity: DiagnosticSeverity.Warning)],
            additionalReferences: s_triviaAndLocRefs);

        const string xliff2Source = """
            using System.Text.Xml.Localization;

            public static class Demo
            {
                public static string Update(Xliff2Document doc, string text) =>
                    doc.SetTargetRawXml("u1", "s1", $"<b>{text}</b>").ToXmlString();
            }
            """;

        const string xliff2Expected = """
            using System.Text.Xml.Localization;

            public static class Demo
            {
                public static string Update(Xliff2Document doc, string text) =>
                    doc.SetTargetText("u1", "s1", $"<b>{text}</b>").ToXmlString();
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<TriviaAndLocalizationAnalyzer, SvgAndTriviaCodeFixProvider>(
            xliff2Source,
            xliff2Expected,
            [new ExpectedDiagnostic("STX8020", Severity: DiagnosticSeverity.Warning)],
            additionalReferences: s_triviaAndLocRefs);

        const string androidPlaceholderSource = """
            using System.Text.Xml.Localization;

            public static class Demo
            {
                public static string Update(AndroidResourceXmlEditor editor, string text) =>
                    editor.SetStringWithPlaceholders("greeting", text, false).ToXmlString();
            }
            """;

        const string androidPlaceholderExpected = """
            using System.Text.Xml.Localization;

            public static class Demo
            {
                public static string Update(AndroidResourceXmlEditor editor, string text) =>
                    editor.SetString("greeting", text, translatable: false).ToXmlString();
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<TriviaAndLocalizationAnalyzer, SvgAndTriviaCodeFixProvider>(
            androidPlaceholderSource,
            androidPlaceholderExpected,
            [new ExpectedDiagnostic("STX8020", Severity: DiagnosticSeverity.Warning)],
            additionalReferences: s_triviaAndLocRefs);

        const string androidEscapeSource = """
            using System.Text.Xml.Localization;

            public static class Demo
            {
                public static string Update(AndroidResourceXmlEditor editor, string text)
                {
                    editor.AddString("a", text, escape: false);
                    editor.SetString("b", text, false);
                    return editor.ToXmlString();
                }
            }
            """;

        const string androidEscapeExpected = """
            using System.Text.Xml.Localization;

            public static class Demo
            {
                public static string Update(AndroidResourceXmlEditor editor, string text)
                {
                    editor.AddString("a", text, escape: true);
                    editor.SetString("b", text, true);
                    return editor.ToXmlString();
                }
            }
            """;

        await AnalyzerTestHarness.VerifyFixAllAsync<TriviaAndLocalizationAnalyzer, SvgAndTriviaCodeFixProvider>(
            androidEscapeSource,
            androidEscapeExpected,
            [
                new ExpectedDiagnostic("STX8020", Line: 7, Severity: DiagnosticSeverity.Warning),
                new ExpectedDiagnostic("STX8020", Line: 8, Severity: DiagnosticSeverity.Warning),
            ],
            additionalReferences: s_triviaAndLocRefs);
    }

    [Fact]
    public async Task STX8020_ConstantRawXmlAndSafeCalls_ReportNothing()
    {
        const string source = """
            using System.Text.Xml.Localization;
            using System.Text.Xml.Trivia;

            public static class Demo
            {
                private const string ConstFragment = "<item/>";

                public static void Safe(
                    XmlTriviaDocument doc,
                    Xliff12Document x12,
                    Xliff2Document x2,
                    AndroidResourceXmlEditor android,
                    string userText)
                {
                    var patcher = new XmlSpanPatcher(doc);
                    var anchor = doc.Root.Element("a")!;
                    patcher.InsertElementAfter(anchor, "<item/>");
                    patcher.InsertElementBefore(anchor, ConstFragment);
                    patcher.InsertElementAfter(anchor, $"<item/>");
                    patcher.InsertElementAfter(anchor, writer => { writer.StartElement("item"); writer.Text(userText); writer.FullEndElement(); });
                    _ = patcher.ToXmlString();

                    x12.SetTargetRawXml("u1", "<ph id='1'/>");
                    x12.SetTargetText("u1", userText);
                    x2.SetTargetRawXml("u1", "s1", "<ph id='1'/>");
                    x2.SetTargetText("u1", "s1", userText);
                    android.SetStringWithPlaceholders("k", "<xliff:g id='1'>x</xliff:g>");
                    android.AddString("a", userText, escape: true);
                    android.SetString("b", userText);
                }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<TriviaAndLocalizationAnalyzer>(
            source,
            [],
            additionalReferences: s_triviaAndLocRefs);
    }

    [Fact]
    public async Task STX8021_SavedOriginalOrDiscardedPatcher_ReportsWarnings()
    {
        const string source = """
            using System.Buffers;
            using System.Text.Xml.Trivia;

            public static class Demo
            {
                public static string SavedOriginal(XmlTriviaDocument doc)
                {
                    var patcher = new XmlSpanPatcher(doc);
                    patcher.SetAttribute(doc.Root, "version", "2.0");
                    return doc.ToXmlString();
                }

                public static byte[] SavedPatcherDocument(XmlTriviaDocument doc)
                {
                    var patcher = new XmlSpanPatcher(doc);
                    patcher.RemoveElement(doc.Root.Element("a")!);
                    return patcher.Document.ToUtf8Bytes();
                }

                public static void DiscardedLocal(XmlTriviaDocument doc)
                {
                    var patcher = new XmlSpanPatcher(doc);
                    patcher.ReplaceElementText(doc.Root, "hello");
                }

                public static void DiscardedChain(XmlTriviaDocument doc)
                {
                    new XmlSpanPatcher(doc).SetAttribute(doc.Root, "x", "y");
                }

                public static void DiscardedVarChain(XmlTriviaDocument doc)
                {
                    var patcher = new XmlSpanPatcher(doc).SetAttribute(doc.Root, "x", "y");
                    _ = patcher.EditCount;
                }

                public static string GoodPatcherOutput(XmlTriviaDocument doc)
                {
                    var patcher = new XmlSpanPatcher(doc);
                    var before = doc.ToXmlString();
                    patcher.SetAttribute(doc.Root, "version", "2.0");
                    _ = before;
                    return patcher.ToXmlString();
                }

                public static string GoodFluentVarChain(XmlTriviaDocument doc)
                {
                    var patcher = new XmlSpanPatcher(doc).SetAttribute(doc.Root, "a", "1");
                    return patcher.ToXmlString();
                }

                public static XmlSpanPatcher GoodEscaped(XmlTriviaDocument doc)
                {
                    var patcher = new XmlSpanPatcher(doc);
                    patcher.SetAttribute(doc.Root, "a", "1");
                    return patcher;
                }

                public static void GoodParameter(XmlSpanPatcher patcher)
                {
                    patcher.SetAttribute(patcher.Document.Root, "a", "1");
                }

                public static void GoodSaveMinimalDiff(XmlTriviaDocument doc, IBufferWriter<byte> writer)
                {
                    var patcher = new XmlSpanPatcher(doc);
                    patcher.SetAttribute(doc.Root, "a", "1");
                    patcher.SaveMinimalDiff(writer);
                }

                public static string GoodUnmutated(XmlTriviaDocument doc)
                {
                    var patcher = new XmlSpanPatcher(doc);
                    _ = patcher.EditCount;
                    return doc.ToXmlString();
                }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<TriviaAndLocalizationAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("STX8021", Line: 10, Severity: DiagnosticSeverity.Warning, MessageContains: "ToXmlString"),
                new ExpectedDiagnostic("STX8021", Line: 17, Severity: DiagnosticSeverity.Warning, MessageContains: "ToUtf8Bytes"),
                new ExpectedDiagnostic("STX8021", Line: 23, Severity: DiagnosticSeverity.Warning, MessageContains: "discarded"),
                new ExpectedDiagnostic("STX8021", Line: 28, Severity: DiagnosticSeverity.Warning, MessageContains: "discarded"),
                new ExpectedDiagnostic("STX8021", Line: 33, Severity: DiagnosticSeverity.Warning, MessageContains: "discarded"),
            ],
            additionalReferences: s_triviaAndLocRefs);
    }

    [Fact]
    public async Task STX8022_Utf8ParseAndLoopGetAttribute_FixBoth()
    {
        const string parseSource = """
            using System.Text;
            using System.Text.Xml.Trivia;

            public static class Demo
            {
                public static XmlTriviaDocument Read(byte[] utf8Xml) =>
                    XmlTriviaDocument.Parse(xml: Encoding.UTF8.GetString(utf8Xml));
            }
            """;

        const string parseExpected = """
            using System.Text;
            using System.Text.Xml.Trivia;

            public static class Demo
            {
                public static XmlTriviaDocument Read(byte[] utf8Xml) =>
                    XmlTriviaDocument.Parse(utf8Xml: utf8Xml);
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<TriviaAndLocalizationAnalyzer, SvgAndTriviaCodeFixProvider>(
            parseSource,
            parseExpected,
            [new ExpectedDiagnostic("STX8022", Severity: DiagnosticSeverity.Info)],
            additionalReferences: s_triviaAndLocRefs);

        const string attrSource = """
            using System.Text.Xml.Trivia;

            public static class Demo
            {
                public static void Read(XmlTriviaDocument doc)
                {
                    foreach (var elem in doc.Root.Elements())
                    {
                        _ = elem.GetAttribute(name: "id");
                        _ = elem.GetAttribute("class");
                        _ = elem.GetAttribute("caf\u00e9");
                    }

                    _ = doc.Root.GetAttribute("id");
                }
            }
            """;

        const string attrExpected = """
            using System.Text.Xml.Trivia;

            public static class Demo
            {
                public static void Read(XmlTriviaDocument doc)
                {
                    foreach (var elem in doc.Root.Elements())
                    {
                        _ = elem.GetAttribute(utf8Name: "id"u8);
                        _ = elem.GetAttribute("class"u8);
                        _ = elem.GetAttribute("caf\u00e9");
                    }

                    _ = doc.Root.GetAttribute("id");
                }
            }
            """;

        await AnalyzerTestHarness.VerifyFixAllAsync<TriviaAndLocalizationAnalyzer, SvgAndTriviaCodeFixProvider>(
            attrSource,
            attrExpected,
            [
                new ExpectedDiagnostic("STX8022", Line: 9, Severity: DiagnosticSeverity.Info),
                new ExpectedDiagnostic("STX8022", Line: 10, Severity: DiagnosticSeverity.Info),
            ],
            additionalReferences: s_triviaAndLocRefs);
    }

    [Fact]
    public async Task STX8022_WithoutTriviaOrLocalizationReference_ReportsNothing()
    {
        const string source = """
            public sealed class Plain
            {
                public string Run(string s) => s;
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<TriviaAndLocalizationAnalyzer>(
            source,
            [],
            includeSystemTextXml: false);
    }

    [Fact]
    public async Task STX8020_NullableString_NullCoalesce_AndWriterShadowing_ProduceSafeCodeFix()
    {
        const string source = """
            using System.Text.Xml.Trivia;

            public static class Demo
            {
                public static string Insert(XmlTriviaDocument doc, string? userText, string? writer)
                {
                    var patcher = new XmlSpanPatcher(doc);
                    var anchor = doc.Root.Element("a")!;
                    patcher.InsertElementAfter(anchor, $"<item>{userText ?? writer}</item>");
                    return patcher.ToXmlString();
                }
            }
            """;

        const string expected = """
            using System.Text.Xml.Trivia;

            public static class Demo
            {
                public static string Insert(XmlTriviaDocument doc, string? userText, string? writer)
                {
                    var patcher = new XmlSpanPatcher(doc);
                    var anchor = doc.Root.Element("a")!;
                    patcher.InsertElementAfter(anchor, xmlWriter => { xmlWriter.StartElement("item"); xmlWriter.Text(((userText ?? writer) ?? string.Empty)); xmlWriter.FullEndElement(); });
                    return patcher.ToXmlString();
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<TriviaAndLocalizationAnalyzer, SvgAndTriviaCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("STX8020", Severity: DiagnosticSeverity.Warning)],
            additionalReferences: s_triviaAndLocRefs);

        const string objCoalesceSource = """
            using System.Text.Xml.Trivia;

            public static class DemoObj
            {
                public static string Insert(XmlTriviaDocument doc, object? a, object? b)
                {
                    var patcher = new XmlSpanPatcher(doc);
                    var anchor = doc.Root.Element("a")!;
                    patcher.InsertElementAfter(anchor, $"<item>{a ?? b}</item>");
                    return patcher.ToXmlString();
                }
            }
            """;

        const string objCoalesceExpected = """
            using System.Text.Xml.Trivia;

            public static class DemoObj
            {
                public static string Insert(XmlTriviaDocument doc, object? a, object? b)
                {
                    var patcher = new XmlSpanPatcher(doc);
                    var anchor = doc.Root.Element("a")!;
                    patcher.InsertElementAfter(anchor, writer => { writer.StartElement("item"); writer.Text(((a ?? b)?.ToString() ?? string.Empty)); writer.FullEndElement(); });
                    return patcher.ToXmlString();
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<TriviaAndLocalizationAnalyzer, SvgAndTriviaCodeFixProvider>(
            objCoalesceSource,
            objCoalesceExpected,
            [new ExpectedDiagnostic("STX8020", Severity: DiagnosticSeverity.Warning)],
            additionalReferences: s_triviaAndLocRefs);
    }

    [Fact]
    public async Task STX8021_SequentialPatcherReassignment_ReportsDiscardedFirstPatcher()
    {
        const string source = """
            using System.Text.Xml.Trivia;

            public static class Demo
            {
                public static string Reassign(XmlTriviaDocument doc)
                {
                    var patcher = new XmlSpanPatcher(doc);
                    patcher.SetAttribute(doc.Root, "a", "1");
                    patcher = new XmlSpanPatcher(doc);
                    return patcher.ToXmlString();
                }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<TriviaAndLocalizationAnalyzer>(
            source,
            [new ExpectedDiagnostic("STX8021", Line: 8, Severity: DiagnosticSeverity.Warning, MessageContains: "discarded")],
            additionalReferences: s_triviaAndLocRefs);
    }

    [Fact]
    public async Task STX8021_BranchingInitializationAndConditionalReassignment_HandledAccurately()
    {
        const string safeBranchingSource = """
            using System.Text.Xml.Trivia;

            public static class Demo
            {
                public static string IfElseInit(XmlTriviaDocument doc, bool cond)
                {
                    XmlSpanPatcher patcher;
                    if (cond)
                    {
                        patcher = new XmlSpanPatcher(doc);
                        patcher.SetAttribute(doc.Root, "a", "1");
                    }
                    else
                    {
                        patcher = new XmlSpanPatcher(doc);
                        patcher.SetAttribute(doc.Root, "b", "2");
                    }

                    return patcher.ToXmlString();
                }

                public static string ConditionalReassign(XmlTriviaDocument doc, bool cond)
                {
                    var patcher = new XmlSpanPatcher(doc);
                    patcher.SetAttribute(doc.Root, "a", "1");
                    if (cond)
                    {
                        patcher = new XmlSpanPatcher(doc);
                        patcher.SetAttribute(doc.Root, "b", "2");
                    }

                    return patcher.ToXmlString();
                }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<TriviaAndLocalizationAnalyzer>(
            safeBranchingSource,
            [],
            additionalReferences: s_triviaAndLocRefs);

        const string ifElseDiscardSource = """
            using System.Text.Xml.Trivia;

            public static class DemoDiscard
            {
                public static string IfElseDiscard(XmlTriviaDocument doc, bool cond)
                {
                    XmlSpanPatcher patcher;
                    if (cond)
                    {
                        patcher = new XmlSpanPatcher(doc);
                        patcher.SetAttribute(doc.Root, "a", "1");
                    }
                    else
                    {
                        patcher = new XmlSpanPatcher(doc);
                        return patcher.ToXmlString();
                    }

                    return string.Empty;
                }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<TriviaAndLocalizationAnalyzer>(
            ifElseDiscardSource,
            [new ExpectedDiagnostic("STX8021", Line: 11, Severity: DiagnosticSeverity.Warning, MessageContains: "discarded")],
            additionalReferences: s_triviaAndLocRefs);

        const string switchGotoAndTryCatchSource = """
            using System;
            using System.Text.Xml.Trivia;

            public static class DemoControlFlow
            {
                public static string SwitchGotoCase(XmlTriviaDocument doc, int mode)
                {
                    var patcher = new XmlSpanPatcher(doc);
                    switch (mode)
                    {
                        case 1:
                            patcher = new XmlSpanPatcher(doc);
                            patcher.SetAttribute(doc.Root, "a", "1");
                            goto case 2;
                        case 2:
                            return patcher.ToXmlString();
                    }

                    return string.Empty;
                }

                public static string TryCatchInit(XmlTriviaDocument doc)
                {
                    XmlSpanPatcher patcher;
                    try
                    {
                        patcher = new XmlSpanPatcher(doc);
                        patcher.SetAttribute(doc.Root, "a", "1");
                    }
                    catch (InvalidOperationException)
                    {
                        patcher = new XmlSpanPatcher(doc);
                        patcher.SetAttribute(doc.Root, "b", "2");
                    }

                    return patcher.ToXmlString();
                }

                public static string ReassignFromHelper(XmlTriviaDocument doc)
                {
                    var patcher = new XmlSpanPatcher(doc);
                    patcher.SetAttribute(doc.Root, "a", "1");
                    patcher = new XmlSpanPatcher(Helper(patcher));
                    return patcher.ToXmlString();
                }

                private static XmlTriviaDocument Helper(XmlSpanPatcher p) => p.Document;
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<TriviaAndLocalizationAnalyzer>(
            switchGotoAndTryCatchSource,
            [],
            additionalReferences: s_triviaAndLocRefs);
    }
}
