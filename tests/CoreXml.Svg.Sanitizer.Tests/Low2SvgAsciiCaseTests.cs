using CoreXml.Svg.Sanitizer;
using Xunit;

namespace CoreXml.Svg.Sanitizer.Tests;

public sealed class Low2SvgAsciiCaseTests
{
    [Theory]
    [InlineData("data:image/png;ba\u017Fe64,iVBORw0KGgo=")]
    [InlineData("data:image/png;BA\u017FE64,iVBORw0KGgo=")]
    [InlineData("data:image/jpeg;ba\u017Fe64,/9j/4AAQ")]
    [InlineData("data:image/p\u212Ang;base64,iVBORw0KGgo=")]
    [InlineData("d\u017Fta:image/png;base64,iVBORw0KGgo=")]
    public void Sanitize_RejectsNonAsciiCaseFoldedRasterDataUris(string trickyUri)
    {
        var sanitizer = new SvgSanitizer(new SvgSanitizerOptions { AllowDataImageRasterUris = true });
        string svg = $"<svg xmlns=\"http://www.w3.org/2000/svg\"><image href=\"{trickyUri}\"/></svg>";

        string outXml = sanitizer.Sanitize(svg, out SvgSanitizationReport report);

        Assert.DoesNotContain("href=", outXml, StringComparison.Ordinal);
        Assert.True(report.BlockedUriCount > 0);
        Assert.Contains(report.Findings, f => f.Kind == SvgSanitizationFindingKind.UriBlocked);
    }

    [Theory]
    [InlineData("DATA:IMAGE/PNG;BASE64,iVBORw0KGgo=")]
    [InlineData("Data:Image/Gif;Base64,R0lGODlhAQABAAAAACw=")]
    [InlineData("data:image/webp;base64,UklGRh4AAABXRUJQVlA4")]
    public void Sanitize_AcceptsValidAsciiMixedCaseRasterDataUris(string validUri)
    {
        var sanitizer = new SvgSanitizer(new SvgSanitizerOptions { AllowDataImageRasterUris = true });
        string svg = $"<svg xmlns=\"http://www.w3.org/2000/svg\"><image href=\"{validUri}\"/></svg>";

        string outXml = sanitizer.Sanitize(svg, out SvgSanitizationReport report);

        Assert.Contains(validUri, outXml, StringComparison.Ordinal);
        Assert.Equal(0, report.BlockedUriCount);
        Assert.Equal(0, report.StrippedAttributeCount);
    }

    [Fact]
    public void Sanitize_RejectsNonAsciiCaseFoldedHttpSchemeAndStyleType()
    {
        var sanitizer = new SvgSanitizer(new SvgSanitizerOptions
        {
            AllowExternalLinks = true,
            AllowStyleElement = true,
        });

        string svg =
            "<svg xmlns=\"http://www.w3.org/2000/svg\">" +
            "<a href=\"http\u017F://example.com/bad\"><rect/></a>" +
            "<a href=\"HTTPS://example.com/ok\"><rect/></a>" +
            "<style type=\"text/c\u017F\u017F\">rect{fill:red}</style>" +
            "<style type=\"TEXT/CSS\">circle{fill:blue}</style>" +
            "</svg>";

        string outXml = sanitizer.Sanitize(svg, out SvgSanitizationReport report);

        Assert.DoesNotContain("example.com/bad", outXml, StringComparison.Ordinal);
        Assert.Contains("HTTPS://example.com/ok", outXml, StringComparison.Ordinal);
        Assert.DoesNotContain("fill:red", outXml, StringComparison.Ordinal);
        Assert.Contains("fill:blue", outXml, StringComparison.Ordinal);
        Assert.Contains(report.Findings, f => f.Kind == SvgSanitizationFindingKind.UriBlocked);
        Assert.Contains(report.Findings, f => f.Kind == SvgSanitizationFindingKind.StyleElementStripped);
    }
}
