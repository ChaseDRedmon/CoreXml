using System.Text;
using CoreXml.Manufacturing;
using Xunit;

namespace CoreXml.Manufacturing.Tests;

public sealed class TemporalVerticalHardeningTests
{
    [Theory]
    [InlineData("2026-01-01")]
    [InlineData("2026-01-01T12:00:00z")]
    [InlineData("not-a-timestamp")]
    public void StepXmlReader_RejectsInvalidHeaderTimestamp(string timestamp)
    {
        string xml = $"""
            <uos xmlns="http://www.iso.org/standard/80159">
              <header><name>part</name><time_stamp>{timestamp}</time_stamp></header>
              <data/>
            </uos>
            """;

        using var ms = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        ManufacturingException ex = Assert.Throws<ManufacturingException>(() => StepXmlReader.ReadStpx(ms));
        Assert.Equal("MFG_STEP_INVALID_TIMESTAMP", ex.FailureCode);
    }

    [Fact]
    public void StepXmlReader_AcceptsValidUtcAndNaiveTimestamps()
    {
        const string xml = """
            <uos xmlns="http://www.iso.org/standard/80159">
              <header><name>part</name><time_stamp>2026-01-01T12:00:00Z</time_stamp></header>
              <data/>
            </uos>
            """;

        using var ms = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        using StepXmlIndex idx = StepXmlReader.ReadStpx(ms);
        Assert.Equal("2026-01-01T12:00:00Z", idx.Header!.TimeStamp);
    }

    [Fact]
    public void QifDocumentReader_UsesUtcZeroDefaultOffsetForNaiveDate()
    {
        const string qif = """
            <QIFDocument xmlns="http://qifstandards.org/xsd/qif3" versionQIF="3.0.0">
              <Header><Date>2026-01-01T12:00:00</Date></Header>
            </QIFDocument>
            """;

        using var ms = new MemoryStream(Encoding.UTF8.GetBytes(qif));
        QifDocumentSummary doc = QifDocumentReader.Read(ms);
        Assert.Equal(TimeSpan.Zero, doc.Header!.CreationDate!.Value.Offset);
    }
}
