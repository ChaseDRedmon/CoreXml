using System.Text;
using CoreXml.Publishing;
using Xunit;

namespace CoreXml.Publishing.Tests;

public sealed class TemporalVerticalHardeningTests
{
    [Theory]
    [InlineData("20260101")]
    [InlineData("20260101T1200Z")]
    [InlineData("20260101T120030+0200")]
    [InlineData("2026-01-01")]
    [InlineData("2026-01-01T12:00Z")]
    [InlineData("2026-01-01T12:00:30+02:00")]
    public void OnixFeedReader_AcceptsValidSentDateTimeForms(string sentDateTime)
    {
        string xml = $"<ONIXMessage release=\"3.1\" xmlns=\"http://ns.editeur.org/onix/3.1/reference\"><Header><SentDateTime>{sentDateTime}</SentDateTime></Header></ONIXMessage>";
        using var ms = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        using var reader = OnixFeedReader.Open(ms);
        _ = reader.ReadProducts().ToList();
        Assert.Equal(sentDateTime, reader.Header!.SentDateTime);
    }

    [Theory]
    [InlineData("20250229")]
    [InlineData("20260101T2500Z")]
    [InlineData("20260101T1200z")]
    [InlineData("20260101T1200+1401")]
    [InlineData("2026-02-30")]
    [InlineData("2026-01-01T12:60:00Z")]
    [InlineData("2026-01-01T12:00:00+14:01")]
    [InlineData("2026-01-01T12:00:00z")]
    public void OnixFeedReader_RejectsInvalidSentDateTime(string sentDateTime)
    {
        string xml = $"<ONIXMessage release=\"3.1\" xmlns=\"http://ns.editeur.org/onix/3.1/reference\"><Header><SentDateTime>{sentDateTime}</SentDateTime></Header></ONIXMessage>";
        using var ms = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        PublishingException ex = Assert.Throws<PublishingException>(() =>
        {
            using var reader = OnixFeedReader.Open(ms);
            _ = reader.ReadProducts().ToList();
        });
        Assert.Equal(PublishingFailureKind.InvalidProfile, ex.FailureKind);
    }
}
