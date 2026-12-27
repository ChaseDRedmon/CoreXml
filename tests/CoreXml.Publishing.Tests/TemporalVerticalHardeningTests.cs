using System.Text;
using CoreXml.Publishing;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Publishing.Tests;

public sealed class TemporalVerticalHardeningTests
{
    [TestCase("20260101")]
    [TestCase("20260101T1200Z")]
    [TestCase("20260101T120030+0200")]
    [TestCase("2026-01-01")]
    [TestCase("2026-01-01T12:00Z")]
    [TestCase("2026-01-01T12:00:30+02:00")]
    public void OnixFeedReader_AcceptsValidSentDateTimeForms(string sentDateTime)
    {
        string xml = $"<ONIXMessage release=\"3.1\" xmlns=\"http://ns.editeur.org/onix/3.1/reference\"><Header><SentDateTime>{sentDateTime}</SentDateTime></Header></ONIXMessage>";
        using var ms = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        using var reader = OnixFeedReader.Open(ms);
        _ = reader.ReadProducts().ToList();
        reader.Header!.SentDateTime.ShouldBe(sentDateTime);
    }
    [TestCase("20250229")]
    [TestCase("20260101T2500Z")]
    [TestCase("20260101T1200z")]
    [TestCase("20260101T1200+1401")]
    [TestCase("2026-02-30")]
    [TestCase("2026-01-01T12:60:00Z")]
    [TestCase("2026-01-01T12:00:00+14:01")]
    [TestCase("2026-01-01T12:00:00z")]
    public void OnixFeedReader_RejectsInvalidSentDateTime(string sentDateTime)
    {
        string xml = $"<ONIXMessage release=\"3.1\" xmlns=\"http://ns.editeur.org/onix/3.1/reference\"><Header><SentDateTime>{sentDateTime}</SentDateTime></Header></ONIXMessage>";
        using var ms = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        PublishingException ex = ShouldlyTestExtensions.ShouldThrowExact<PublishingException>(() =>
        {
            using var reader = OnixFeedReader.Open(ms);
            _ = reader.ReadProducts().ToList();
        });
        ex.FailureKind.ShouldBe(PublishingFailureKind.InvalidProfile);
    }
}
