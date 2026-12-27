using CoreXml.Publishing;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Publishing.Tests;

public sealed class High1StrictUtf8Tests
{
    [Test]
    public void DitavalFilter_ParseStringWithUnpairedSurrogate_ThrowsPublishingInvalidXml()
    {
        PublishingException ex = ShouldlyTestExtensions.ShouldThrowExact<PublishingException>(() => DitavalFilter.Parse("<val>bad\uD800</val>"));
        ex.FailureKind.ShouldBe(PublishingFailureKind.InvalidXml);
    }
}
