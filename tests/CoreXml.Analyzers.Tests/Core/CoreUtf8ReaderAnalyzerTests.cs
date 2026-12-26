using CoreXml.Analyzers.Core;
using CoreXml.CodeFixes.Core;
using Microsoft.CodeAnalysis;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Analyzers.Tests.Core;

public sealed class CoreUtf8ReaderAnalyzerTests
{
    [Test]
    public async Task STX1010_DetectsAndFixesValueSpanSequenceEqual()
    {
        const string Source = """
            using System;
            using CoreXml;

            public static class Demo
            {
                public static bool Check(ReadOnlySpan<byte> xml)
                {
                    var reader = new Utf8XmlReader(xml);
                    return reader.ValueSpan.SequenceEqual("ok"u8);
                }
            }
            """;

        const string Fixed = """
            using System;
            using CoreXml;

            public static class Demo
            {
                public static bool Check(ReadOnlySpan<byte> xml)
                {
                    var reader = new Utf8XmlReader(xml);
                    return reader.ValueTextEquals("ok"u8);
                }
            }
            """;

        ExpectedDiagnostic[] expected =
        [
            new(DiagnosticIds.UnsafeUtf8ReaderSpanAccess, Line: 9, Column: 16, MessageContains: "ValueTextEquals"),
        ];

        await AnalyzerTestHarness.VerifyCodeFixAsync<CoreUtf8ReaderAnalyzer, CoreUtf8ReaderCodeFixProvider>(Source, Fixed, expected);
    }

    [Test]
    public async Task STX1010_DetectsUnguardedSequenceSpanAccess_AndAllowsGuardedAccess()
    {
        const string Source = """
            using System.Buffers;
            using CoreXml;

            public static class Demo
            {
                public static int Bad(ReadOnlySequence<byte> seq)
                {
                    var reader = new Utf8XmlReader(seq);
                    return reader.ValueSpan.Length + reader.NameSpan.Length;
                }

                public static int Good(ReadOnlySequence<byte> seq)
                {
                    var reader = new Utf8XmlReader(seq);
                    return (reader.HasValueSequence ? (int)reader.ValueSequence.Length : reader.ValueSpan.Length)
                        + (reader.HasNameSequence ? (int)reader.NameSequence.Length : reader.NameSpan.Length);
                }
            }
            """;

        ExpectedDiagnostic[] expected =
        [
            new(DiagnosticIds.UnsafeUtf8ReaderSpanAccess, Line: 9, Column: 16, MessageContains: "HasValueSequence"),
            new(DiagnosticIds.UnsafeUtf8ReaderSpanAccess, Line: 9, Column: 42, MessageContains: "HasNameSequence"),
        ];

        await AnalyzerTestHarness.VerifyAnalyzerAsync<CoreUtf8ReaderAnalyzer>(Source, expected);
    }

    [Test]
    public async Task STX1010_DetectsXmlZipXmlPartReaderValueSpanWithoutEscapeCheck_AndSkipsGuardedOrUnrelated()
    {
        const string Source = """
            using System;
            using CoreXml.Packaging.Zip;

            namespace CoreXml.Packaging.Zip
            {
                public sealed class XmlZipXmlPartReader : IDisposable
                {
                    public bool ValueIsEscaped => false;
                    public ReadOnlySpan<byte> ValueSpan => default;
                    public string GetString() => string.Empty;
                    public void Dispose() { }
                }
            }

            namespace Unrelated
            {
                public sealed class XmlZipXmlPartReader : IDisposable
                {
                    public ReadOnlySpan<byte> ValueSpan => default;
                    public void Dispose() { }
                }
            }

            public static class Demo
            {
                public static bool BadEquals(XmlZipXmlPartReader reader)
                {
                    return reader.ValueSpan.SequenceEqual("ok"u8);
                }

                public static int BadLength(XmlZipXmlPartReader reader)
                {
                    return reader.ValueSpan.Length;
                }

                public static bool GoodGuarded(XmlZipXmlPartReader reader)
                {
                    return !reader.ValueIsEscaped && reader.ValueSpan.SequenceEqual("ok"u8);
                }

                public static string GoodGetString(XmlZipXmlPartReader reader) => reader.GetString();

                public static int UnrelatedType(Unrelated.XmlZipXmlPartReader reader) => reader.ValueSpan.Length;
            }
            """;

        ExpectedDiagnostic[] expected =
        [
            new(DiagnosticIds.UnsafeUtf8ReaderSpanAccess, Line: 28, MessageContains: "XmlZipXmlPartReader.ValueSpan"),
            new(DiagnosticIds.UnsafeUtf8ReaderSpanAccess, Line: 33, MessageContains: "XmlZipXmlPartReader.ValueSpan"),
        ];

        await AnalyzerTestHarness.VerifyAnalyzerAsync<CoreUtf8ReaderAnalyzer>(Source, expected);

        // Verify no ValueTextEquals code fix property is emitted for XmlZipXmlPartReader (it lacks ValueTextEquals).
        var diagnostics = await AnalyzerTestHarness.GetAnalyzerDiagnosticsAsync<CoreUtf8ReaderAnalyzer>(Source);
        diagnostics.ShouldAllMatch(d => d.Properties.ContainsKey(CoreUtf8ReaderAnalyzer.PatternKindProperty).ShouldBeFalse());
    }
}
