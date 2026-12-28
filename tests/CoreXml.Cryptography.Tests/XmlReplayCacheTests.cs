using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Cryptography.Tests;

public sealed class XmlReplayCacheTests
{
    [Test]
    public async Task BoundedXmlReplayCache_EnforcesReplay_ExpiryEviction_SaturationFailClosed_AndCancellation()
    {
        DateTimeOffset now = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
        var cache = new BoundedXmlReplayCache(maxEntries: 2);
        cache.MaxEntries.ShouldBe(2);

        cache.CheckAndRecord("k1", now.AddSeconds(10), now).ShouldBe(XmlReplayCheckOutcome.Accepted);
        cache.CheckAndRecord("k1", now.AddSeconds(10), now.AddSeconds(5)).ShouldBe(XmlReplayCheckOutcome.Replayed);
        (await cache.CheckAndRecordAsync("k2", now.AddSeconds(20), now)).ShouldBe(XmlReplayCheckOutcome.Accepted);
        cache.Count.ShouldBe(2);

        // Saturated while both entries are unexpired -> fail closed (Unavailable)
        cache.CheckAndRecord("k3", now.AddSeconds(30), now.AddSeconds(5)).ShouldBe(XmlReplayCheckOutcome.Unavailable);

        // Once k1 expires, k3 is accepted and k1 can be re-recorded cleanly.
        cache.CheckAndRecord("k3", now.AddSeconds(30), now.AddSeconds(11)).ShouldBe(XmlReplayCheckOutcome.Accepted);
        cache.TryCheckAndRecordSynchronously("k2", now.AddSeconds(30), now.AddSeconds(11), out XmlReplayCheckOutcome syncOutcome).ShouldBeTrue();
        syncOutcome.ShouldBe(XmlReplayCheckOutcome.Replayed);

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Should.ThrowAsync<OperationCanceledException>(async () =>
            await cache.CheckAndRecordAsync("k4", now.AddSeconds(30), now, cts.Token));
    }

    [Test]
    public void BoundedXmlReplayCache_ConcurrentAdmission_AcceptsStrictlyOnce_AndHashesDeterministically()
    {
        DateTimeOffset now = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
        var cache = new BoundedXmlReplayCache(maxEntries: 16);

        string h1 = BoundedXmlReplayCache.ComputeHashedKey("https://idp-a.example", "_id1");
        string h2 = BoundedXmlReplayCache.ComputeHashedKey("https://idp-a.example", "_id1");
        string h3 = BoundedXmlReplayCache.ComputeHashedKey("https://idp-b.example", "_id1");
        h1.ShouldBe(h2);
        string.Equals(h1, h3, StringComparison.Ordinal).ShouldBeFalse();
        h1.Length.ShouldBe(64);
        h1.ShouldNotContain("_id1", Case.Sensitive);

        // Long inputs hit ArrayPool path and return cleanly.
        string longHash = BoundedXmlReplayCache.ComputeHashedKey(new string('s', 400), new string('i', 400));
        longHash.Length.ShouldBe(64);

        int accepted = 0;
        int replayed = 0;
        Parallel.For(0, 32, _ =>
        {
            XmlReplayCheckOutcome outcome = cache.CheckAndRecord(h1, now.AddMinutes(5), now);
            if (outcome == XmlReplayCheckOutcome.Accepted)
                Interlocked.Increment(ref accepted);
            else if (outcome == XmlReplayCheckOutcome.Replayed)
                Interlocked.Increment(ref replayed);
        });

        accepted.ShouldBe(1);
        replayed.ShouldBe(31);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new BoundedXmlReplayCache(0));
    }
}
