#if DEBUG
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Internal.Conformance;
using System.Text.Xml.Internal.Reader;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class ConformanceAdaptersTests
{
    private sealed class RecordingWriter : IXmlWriter
    {
        public List<string> Events { get; } = new();

        public void StartElement(string name) => Events.Add($"Start:{name}");
        public void Attribute(string name, string value) => Events.Add($"Attr:{name}={value}");
        public void Text(string value) => Events.Add($"Text:{value}");
        public void EndElement(string name) => Events.Add($"End:{name}");
    }

    [Fact]
    public void CandidateEventReader_projects_exact_attribute_names_and_values()
    {
        const string xml = "<root xmlns:p=\"urn:test\" id=\"42\" p:kind=\"alpha\" empty=\"\"><child flag=\"yes\">hello</child></root>";
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        var writer = new RecordingWriter();
        using var reader = new CandidateEventReader(stream, writer);

        IXmlReader.AdvanceToEnd(reader);

        Assert.Equal(
            [
                "Start:root",
                "Attr:xmlns:p=urn:test",
                "Attr:id=42",
                "Attr:p:kind=alpha",
                "Attr:empty=",
                "Start:child",
                "Attr:flag=yes",
                "Text:hello",
                "End:child",
                "End:root",
            ],
            writer.Events);
    }

    [Theory]
    [InlineData("not-wf")]
    [InlineData("error")]
    [InlineData("valid")]
    [InlineData("invalid")]
    public void ClassifyWalkFailure_unwraps_XmlProcessingException_wrapping_ParserFailure(string kind)
    {
        var inner = new ParserFailure(ParserErrorCode.MalformedDocument, "bad syntax", new("", 1, 5, 0));
        var wrapped = new XmlProcessingException("bad syntax", inner, 1, 5);

        string expectedStatus = kind is "not-wf" or "error" ? "pass" : "mismatch";
        var expectedDisposition = kind is "not-wf" or "error"
            ? W3cCorpusReaderConformanceTests.WalkFailureDisposition.Rejected
            : W3cCorpusReaderConformanceTests.WalkFailureDisposition.Divergence;

        Assert.Equal(("reject", expectedStatus), W3cCorpusReaderConformanceTests.ClassifyWalkFailure(wrapped, kind, "options"));
        Assert.Equal((expectedDisposition, expectedStatus), W3cCorpusReaderConformanceTests.EvaluateWalkFailure(wrapped, kind, "options"));
    }

    [Theory]
    [InlineData("not-wf")]
    [InlineData("error")]
    [InlineData("valid")]
    [InlineData("invalid")]
    public void EvaluateWalkFailure_never_counts_unexpected_exceptions_as_rejected(string kind)
    {
        Exception[] unexpected =
        [
            new NullReferenceException("boom"),
            new NotSupportedException("unsupported"),
            new InvalidOperationException("bad state"),
            new XmlProcessingException("non-parser processing failure"),
            new ParserFailure(ParserErrorCode.ReentrantOperation, "reentrant", new("", 1, 1, 0)),
        ];

        foreach (var ex in unexpected)
        {
            Assert.Equal(("unexpected-error", "unexpected-error"), W3cCorpusReaderConformanceTests.ClassifyWalkFailure(ex, kind));
            var (disposition, status) = W3cCorpusReaderConformanceTests.EvaluateWalkFailure(ex, kind);
            Assert.Equal(W3cCorpusReaderConformanceTests.WalkFailureDisposition.Divergence, disposition);
            Assert.Equal("unexpected-error", status);
        }
    }

    [Fact]
    public void EvaluateWalkFailure_does_not_count_optional_report_as_rejected()
    {
        var optionalReport = new ParserFailure(ParserErrorCode.InvalidXmlSpace, "invalid xml:space", new("", 1, 1, 0));
        var (disposition, status) = W3cCorpusReaderConformanceTests.EvaluateWalkFailure(optionalReport, "not-wf");
        Assert.Equal(W3cCorpusReaderConformanceTests.WalkFailureDisposition.Unverified, disposition);
        Assert.Equal("optional-report", status);
    }
}
#endif
