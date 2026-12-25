using System.Text;
using CoreXml.Catalogs;
using Xunit;

namespace CoreXml.Catalogs.Tests;

public sealed class Low2CatalogIdentifierPoolHygieneTests
{
    [Fact]
    public void DeepRelativeUriNormalization_ExceedingInitial64SegmentStackBuffer_ResolvesAccurately()
    {
        // Build a base URI with > 130 segments so RemoveDotSegmentsSpan grows its rented segment arrays twice (64 -> 128 -> 256).
        var baseSb = new StringBuilder("https://example.invalid/");
        for (int i = 0; i < 135; i++)
        {
            baseSb.Append("seg").Append(i).Append('/');
        }
        baseSb.Append("catalog.xml");

        string rel = "../" + string.Concat(Enumerable.Repeat("sub/../", 10)) + "target.xsd";
        string catalogXml = $"""
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog" xml:base="{baseSb}">
              <uri name="urn:low2:deep" uri="{rel}"/>
            </catalog>
            """;

        XmlCatalog catalog = XmlCatalog.Parse(catalogXml);
        Assert.True(catalog.TryResolveUri("urn:low2:deep", out string? resolved));
        Assert.NotNull(resolved);

        // Expect 134 segments (seg0..seg133) + target.xsd because of one leading "../".
        var expectedSb = new StringBuilder("https://example.invalid/");
        for (int i = 0; i < 134; i++)
        {
            expectedSb.Append("seg").Append(i).Append('/');
        }
        expectedSb.Append("target.xsd");

        Assert.Equal(expectedSb.ToString(), resolved);

        // Repeat across multiple iterations to ensure pooled int[] buffers are returned cleanly and never cross-contaminate.
        for (int iter = 0; iter < 16; iter++)
        {
            Assert.True(catalog.TryResolveUri("urn:low2:deep", out string? iterResolved));
            Assert.Equal(expectedSb.ToString(), iterResolved);
        }
    }
}
