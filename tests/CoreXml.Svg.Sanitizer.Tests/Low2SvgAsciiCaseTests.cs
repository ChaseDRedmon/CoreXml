using CoreXml.Svg.Sanitizer;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Svg.Sanitizer.Tests;

public sealed class Low2SvgAsciiCaseTests
{
    [TestCase("data:image/png;ba\u017Fe64,iVBORw0KGgo=")]
    [TestCase("data:image/png;BA\u017FE64,iVBORw0KGgo=")]
    [TestCase("data:image/jpeg;ba\u017Fe64,/9j/4AAQ")]
    [TestCase("data:image/p\u212Ang;base64,iVBORw0KGgo=")]
    [TestCase("d\u017Fta:image/png;base64,iVBORw0KGgo=")]
    public void Sanitize_RejectsNonAsciiCaseFoldedRasterDataUris(string trickyUri)
    {
        var sanitizer = new SvgSanitizer(new SvgSanitizerOptions { AllowDataImageRasterUris = true });
        string svg = $"<svg xmlns=\"http://www.w3.org/2000/svg\"><image href=\"{trickyUri}\"/></svg>";

        string outXml = sanitizer.Sanitize(svg, out SvgSanitizationReport report);

        outXml.ShouldNotContain("href=",Shouldly.Case.Sensitive);
        (report.BlockedUriCount > 0).ShouldBeTrue();
        report.Findings.Any(f => f.Kind == SvgSanitizationFindingKind.UriBlocked).ShouldBeTrue();
    }
    [TestCase("DATA:IMAGE/PNG;BASE64,iVBORw0KGgo=")]
    [TestCase("Data:Image/Gif;Base64,R0lGODlhAQABAAAAACw=")]
    [TestCase("data:image/webp;base64,UklGRh4AAABXRUJQVlA4")]
    public void Sanitize_AcceptsValidAsciiMixedCaseRasterDataUris(string validUri)
    {
        var sanitizer = new SvgSanitizer(new SvgSanitizerOptions { AllowDataImageRasterUris = true });
        string svg = $"<svg xmlns=\"http://www.w3.org/2000/svg\"><image href=\"{validUri}\"/></svg>";

        string outXml = sanitizer.Sanitize(svg, out SvgSanitizationReport report);

        outXml.ShouldContain(validUri,Shouldly.Case.Sensitive);
        report.BlockedUriCount.ShouldBe(0);
        report.StrippedAttributeCount.ShouldBe(0);
    }

    [Test]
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

        outXml.ShouldNotContain("example.com/bad",Shouldly.Case.Sensitive);
        outXml.ShouldContain("HTTPS://example.com/ok",Shouldly.Case.Sensitive);
        outXml.ShouldNotContain("fill:red",Shouldly.Case.Sensitive);
        outXml.ShouldContain("fill:blue",Shouldly.Case.Sensitive);
        report.Findings.Any(f => f.Kind == SvgSanitizationFindingKind.UriBlocked).ShouldBeTrue();
        report.Findings.Any(f => f.Kind == SvgSanitizationFindingKind.StyleElementStripped).ShouldBeTrue();
    }
}
