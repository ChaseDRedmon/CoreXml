using CoreXml.Publishing;
using Xunit;

namespace CoreXml.Publishing.Tests;

public sealed class High1StrictUtf8Tests
{
    [Fact]
    public void DitavalFilter_ParseStringWithUnpairedSurrogate_ThrowsPublishingInvalidXml()
    {
        PublishingException ex = Assert.Throws<PublishingException>(() => DitavalFilter.Parse("<val>bad\uD800</val>"));
        Assert.Equal(PublishingFailureKind.InvalidXml, ex.FailureKind);
    }
}
