using System.Text.Xml.Analyzers.Core;
using System.Text.Xml.CodeFixes.Core;
using Microsoft.CodeAnalysis;
using Xunit;

namespace System.Text.Xml.Analyzers.Tests.Core;

public sealed class CoreUtf8ReaderAnalyzerTests
{
    [Fact]
    public async Task STX1010_DetectsAndFixesValueSpanSequenceEqual()
    {
        const string Source = """
            using System;
            using System.Text.Xml;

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
            using System.Text.Xml;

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

    [Fact]
    public async Task STX1010_DetectsUnguardedSequenceSpanAccess_AndAllowsGuardedAccess()
    {
        const string Source = """
            using System.Buffers;
            using System.Text.Xml;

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
}
