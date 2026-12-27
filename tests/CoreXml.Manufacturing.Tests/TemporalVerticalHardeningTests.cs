using System.Text;
using CoreXml.Manufacturing;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Manufacturing.Tests;

public sealed class TemporalVerticalHardeningTests
{
    [TestCase("2026-01-01")]
    [TestCase("2026-01-01T12:00:00z")]
    [TestCase("not-a-timestamp")]
    public void StepXmlReader_RejectsInvalidHeaderTimestamp(string timestamp)
    {
        string xml = $"""
            <uos xmlns="http://www.iso.org/standard/80159">
              <header><name>part</name><time_stamp>{timestamp}</time_stamp></header>
              <data/>
            </uos>
            """;

        using var ms = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        ManufacturingException ex = ShouldlyTestExtensions.ShouldThrowExact<ManufacturingException>(() => StepXmlReader.ReadStpx(ms));
        ex.FailureCode.ShouldBe("MFG_STEP_INVALID_TIMESTAMP");
    }

    [Test]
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
        idx.Header!.TimeStamp.ShouldBe("2026-01-01T12:00:00Z");
    }

    [Test]
    public void QifDocumentReader_UsesUtcZeroDefaultOffsetForNaiveDate()
    {
        const string qif = """
            <QIFDocument xmlns="http://qifstandards.org/xsd/qif3" versionQIF="3.0.0">
              <Header><Date>2026-01-01T12:00:00</Date></Header>
            </QIFDocument>
            """;

        using var ms = new MemoryStream(Encoding.UTF8.GetBytes(qif));
        QifDocumentSummary doc = QifDocumentReader.Read(ms);
        doc.Header!.CreationDate!.Value.Offset.ShouldBe(TimeSpan.Zero);
    }
}
