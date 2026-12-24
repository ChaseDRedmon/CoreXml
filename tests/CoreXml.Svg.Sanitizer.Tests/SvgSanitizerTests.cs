using System.Buffers;
using System.Globalization;
using System.Text;
using CoreXml.Svg.Sanitizer;
using System.Xml;
using Xunit;

namespace CoreXml.Svg.Sanitizer.Tests;

public sealed class SvgSanitizerTests
{
    private static readonly SvgSanitizer s_default = new();

    [Fact]
    public void ValidSvg11IconWithXLinkUseAndGradient_RoundTripsCleanly()
    {
        const string input = """
            <svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink" version="1.1" viewBox="0 0 100 100" width="100" height="100">
              <title>Sample Icon</title>
              <defs>
                <linearGradient id="grad1" x1="0%" y1="0%" x2="100%" y2="0%">
                  <stop offset="0%" stop-color="#ff0000"/>
                  <stop offset="100%" stop-color="#0000ff"/>
                </linearGradient>
                <clipPath id="clip1">
                  <circle cx="50" cy="50" r="40"/>
                </clipPath>
                <symbol id="badge" viewBox="0 0 20 20">
                  <path d="M2 10 L18 10" stroke="#333" stroke-width="2"/>
                </symbol>
              </defs>
              <rect x="5" y="5" width="90" height="90" rx="8" fill="url(#grad1)" clip-path="url(#clip1)" style="opacity:0.9;stroke:#111"/>
              <use xlink:href="#badge" x="40" y="40" width="20" height="20"/>
              <text x="50" y="85" text-anchor="middle" xml:lang="en">OK</text>
            </svg>
            """;

        string output = s_default.Sanitize(input, out SvgSanitizationReport report);

        Assert.Equal(0, report.StrippedElementCount);
        Assert.Equal(0, report.StrippedAttributeCount);
        Assert.Equal(0, report.BlockedUriCount);
        Assert.Equal(0, report.StrippedCssCount);
        Assert.Equal(1, report.ExpandedUseInstanceCount);
        Assert.Equal(1, report.MaxObservedUseDepth);
        Assert.Contains("xlink:href=\"#badge\"", output, StringComparison.Ordinal);
        Assert.Contains("fill=\"url(#grad1)\"", output, StringComparison.Ordinal);
        Assert.Contains("clip-path=\"url(#clip1)\"", output, StringComparison.Ordinal);
        Assert.Contains("xml:lang=\"en\"", output, StringComparison.Ordinal);
        AssertXmlReaderEquivalentStructure(output);
    }

    [Fact]
    public void ValidSvg2ChartWithHrefAndStyleElement_RoundTripsCleanly()
    {
        const string input = """
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 200 100">
              <style type="text/css">
                .bar { fill: #2b6cb0; stroke: #1a365d; stroke-width: 1; }
                .label { font-family: "Helvetica Neue", sans-serif; font-size: 12px; }
              </style>
              <defs>
                <rect id="unit" width="20" height="50"/>
              </defs>
              <g class="series">
                <use href="#unit" x="10" y="40" class="bar"/>
                <use href="#unit" x="40" y="20" class="bar"/>
                <text x="10" y="95" class="label">A &amp; B &lt; 10</text>
              </g>
            </svg>
            """;

        string output = s_default.Sanitize(input, out SvgSanitizationReport report);

        Assert.Equal(0, report.StrippedElementCount);
        Assert.Equal(0, report.StrippedCssCount);
        Assert.Equal(2, report.ExpandedUseInstanceCount);
        Assert.Equal(1, report.MaxObservedUseDepth);
        Assert.Contains(".bar{fill:#2b6cb0;stroke:#1a365d;stroke-width:1}", output, StringComparison.Ordinal);
        Assert.Contains("href=\"#unit\"", output, StringComparison.Ordinal);
        Assert.Contains("A &amp; B &lt; 10", output, StringComparison.Ordinal);
        AssertXmlReaderEquivalentStructure(output);
    }

    [Fact]
    public void UnnamespacedSvgRoot_NormalizedToSvgNamespace()
    {
        const string input = """<svg width="16" height="16"><circle cx="8" cy="8" r="6" fill="green"/></svg>""";
        string output = s_default.Sanitize(input, out SvgSanitizationReport report);

        Assert.Equal(0, report.StrippedElementCount);
        Assert.Contains("xmlns=\"http://www.w3.org/2000/svg\"", output, StringComparison.Ordinal);
        AssertXmlReaderEquivalentStructure(output);
    }

    [Theory]
    [InlineData("""<!DOCTYPE svg [<!ENTITY xxe SYSTEM "file:///etc/passwd">]><svg xmlns="http://www.w3.org/2000/svg"><text>&xxe;</text></svg>""")]
    [InlineData("""<!DOCTYPE svg SYSTEM "http://evil.invalid/evil.dtd"><svg xmlns="http://www.w3.org/2000/svg"/>""")]
    [InlineData("""<!DOCTYPE svg [<!ENTITY lol "lol"><!ENTITY lol2 "&lol;&lol;&lol;&lol;">]><svg xmlns="http://www.w3.org/2000/svg"><text>&lol2;</text></svg>""")]
    public void DtdAndEntityExpansion_FailClosed(string payload)
    {
        SvgSanitizationException ex = Assert.Throws<SvgSanitizationException>(() => s_default.Sanitize(payload, out _));
        Assert.Equal(SvgSanitizationFailureKind.DtdProhibited, ex.FailureKind);
    }

    [Fact]
    public void UndefinedEntityReferenceWithoutDtd_FailsClosedAsMalformed()
    {
        const string input = """<svg xmlns="http://www.w3.org/2000/svg"><text>&secret;</text></svg>""";
        SvgSanitizationException ex = Assert.Throws<SvgSanitizationException>(() => s_default.Sanitize(input, out _));
        Assert.Equal(SvgSanitizationFailureKind.MalformedXml, ex.FailureKind);
    }

    [Fact]
    public void DangerousElementsSubtrees_AreDroppedWithoutTextHoisting()
    {
        const string input = """
            <svg xmlns="http://www.w3.org/2000/svg">
              <script>alert('xss')</script>
              <script><![CDATA[alert('cdata-xss')]]></script>
              <foreignObject width="100" height="100"><div xmlns="http://www.w3.org/1999/xhtml">html-payload</div></foreignObject>
              <animate attributeName="x" from="0" to="10"/>
              <animateTransform attributeName="transform" type="rotate" from="0" to="360"/>
              <animateColor attributeName="fill" values="red;blue"/>
              <animateMotion path="M0,0 L10,10"/>
              <set attributeName="href" to="javascript:alert(1)"/>
              <unknownWidget><nestedSecret>do-not-hoist</nestedSecret></unknownWidget>
              <rect width="10" height="10" fill="navy"/>
            </svg>
            """;

        string output = s_default.Sanitize(input, out SvgSanitizationReport report);

        Assert.Equal(9, report.StrippedElementCount);
        Assert.DoesNotContain("alert", output, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("script", output, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("foreignObject", output, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("html-payload", output, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("do-not-hoist", output, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("animate", output, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("set", output, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("fill=\"navy\"", output, StringComparison.Ordinal);
        AssertXmlReaderEquivalentStructure(output);
    }

    [Fact]
    public void EventHandlerAttributesAndProcessingInstructionsAndComments_AreStripped()
    {
        const string input = """
            <?xml version="1.0" encoding="utf-8"?>
            <?xml-stylesheet type="text/xsl" href="https://evil.invalid/x.xsl"?>
            <?custom-pi foo="bar"?>
            <!-- secret comment -->
            <svg xmlns="http://www.w3.org/2000/svg" onload="alert(1)" ONERROR="alert(2)">
              <rect width="5" height="5" OnClick="alert(3)" onmouseover="alert(4)" fill="red"/>
            </svg>
            """;

        string output = s_default.Sanitize(input, out SvgSanitizationReport report);

        Assert.Equal(4, report.StrippedAttributeCount);
        Assert.Equal(2, report.StrippedProcessingInstructionCount);
        Assert.Equal(1, report.StrippedCommentCount);
        Assert.DoesNotContain("onload", output, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ONERROR", output, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("OnClick", output, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onmouseover", output, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("xml-stylesheet", output, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("custom-pi", output, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secret comment", output, StringComparison.OrdinalIgnoreCase);
        AssertXmlReaderEquivalentStructure(output);
    }

    [Fact]
    public void XmlStylesheetPi_AlwaysStrippedEvenWhenKeepPisEnabled()
    {
        var sanitizer = new SvgSanitizer(new SvgSanitizerOptions
        {
            StripProcessingInstructions = false,
            StripComments = false,
        });

        const string input = """
            <?xml-stylesheet type="text/css" href="https://evil.invalid/a.css"?>
            <?app-hint ok?>
            <!-- kept -->
            <svg xmlns="http://www.w3.org/2000/svg"><rect width="1" height="1"/></svg>
            """;

        string output = sanitizer.Sanitize(input, out SvgSanitizationReport report);

        Assert.DoesNotContain("xml-stylesheet", output, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<?app-hint ok?>", output, StringComparison.Ordinal);
        Assert.Contains("<!-- kept -->", output, StringComparison.Ordinal);
        Assert.Equal(1, report.StrippedProcessingInstructionCount);
        Assert.Equal(0, report.StrippedCommentCount);
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("JAVASCRIPT:alert(1)")]
    [InlineData("&#x6a;avascript:alert(1)")]
    [InlineData("&#106;avascript:alert(1)")]
    [InlineData("java&#x0a;script:alert(1)")]
    [InlineData("java&#x09;script:alert(1)")]
    [InlineData("  vbscript:msgbox(1)")]
    [InlineData("data:text/html,&lt;script&gt;alert(1)&lt;/script&gt;")]
    [InlineData("data:image/svg+xml;base64,PHN2Zy8+")]
    [InlineData("//evil.invalid/x.svg")]
    [InlineData("\\\\evil.invalid\\x.svg")]
    [InlineData("/\\evil.invalid/x.svg")]
    [InlineData("https://evil.invalid/ssrf.svg")]
    [InlineData("http://169.254.169.254/latest/meta-data/")]
    [InlineData("file:///etc/passwd")]
    public void UnsafeAndObfuscatedUris_AreBlockedOnHrefAndXLinkHref(string badUri)
    {
        string input = $"""
            <svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink">
              <a href="{badUri}"><text>link</text></a>
              <image xlink:href="{badUri}" width="10" height="10"/>
              <feImage href="{badUri}"/>
              <use xlink:href="{badUri}"/>
            </svg>
            """;

        string output = s_default.Sanitize(input, out SvgSanitizationReport report);

        Assert.Equal(4, report.BlockedUriCount);
        Assert.DoesNotContain("href=", output, StringComparison.OrdinalIgnoreCase);
        AssertXmlReaderEquivalentStructure(output);
    }

    [Fact]
    public void DataImageRasterUri_BlockedByDefaultAndAllowedWhenOptedIn()
    {
        const string pngUri = "data:image/png;base64,iVBORw0KGgo=";
        const string svgUri = "data:image/svg+xml;base64,PHN2Zz48L3N2Zz4=";
        string input = $"""
            <svg xmlns="http://www.w3.org/2000/svg">
              <image id="good" href="{pngUri}" width="10" height="10"/>
              <image id="bad" href="{svgUri}" width="10" height="10"/>
            </svg>
            """;

        string strictOut = s_default.Sanitize(input, out SvgSanitizationReport strictReport);
        Assert.Equal(2, strictReport.BlockedUriCount);
        Assert.DoesNotContain("data:image/", strictOut, StringComparison.OrdinalIgnoreCase);

        var allowRaster = new SvgSanitizer(new SvgSanitizerOptions { AllowDataImageRasterUris = true });
        string rasterOut = allowRaster.Sanitize(input, out SvgSanitizationReport rasterReport);
        Assert.Equal(1, rasterReport.BlockedUriCount);
        Assert.Contains(pngUri, rasterOut, StringComparison.Ordinal);
        Assert.DoesNotContain("image/svg+xml", rasterOut, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ExternalLinks_AllowedOnlyOnAnchorWhenOptedIn_StillBlockedOnUseAndImage()
    {
        const string input = """
            <svg xmlns="http://www.w3.org/2000/svg">
              <a href="https://example.invalid/docs"><text>Docs</text></a>
              <image href="https://example.invalid/img.png" width="10" height="10"/>
              <use href="https://example.invalid/sprite.svg#a"/>
            </svg>
            """;

        var allowLinks = new SvgSanitizer(new SvgSanitizerOptions { AllowExternalLinks = true });
        string output = allowLinks.Sanitize(input, out SvgSanitizationReport report);

        Assert.Equal(2, report.BlockedUriCount);
        Assert.Contains("href=\"https://example.invalid/docs\"", output, StringComparison.Ordinal);
        Assert.DoesNotContain("img.png", output, StringComparison.Ordinal);
        Assert.DoesNotContain("sprite.svg", output, StringComparison.Ordinal);
    }

    [Fact]
    public void CssSanitization_BlocksAtImportExpressionBehaviorMozBindingExternalUrlAndBackslashEscapes()
    {
        const string input = """
            <svg xmlns="http://www.w3.org/2000/svg">
              <style>
                @import url("https://evil.invalid/steal.css");
                @font-face { font-family: x; src: url("https://evil.invalid/f.woff"); }
                .bad1 { fill: url(https://evil.invalid/g); stroke: red; }
                .bad2 { fill: \75 rl(https://evil.invalid/escaped); }
                .bad3 { behavior: url(#b); -moz-binding: url(#m); width: expression(alert(1)); opacity: 0.5; }
                .ok { fill: url(#grad1); stroke-width: 2; }
              </style>
              <rect width="10" height="10" style="fill:&#x5c;75rl(https://evil.invalid/e);stroke:green"/>
              <rect width="10" height="10" style="fill:url(javascript:alert(1));opacity:0.75"/>
              <rect width="10" height="10" fill="url(https://evil.invalid/x)" stroke="url(#ok)"/>
            </svg>
            """;

        string output = s_default.Sanitize(input, out SvgSanitizationReport report);

        Assert.True(report.StrippedCssCount >= 6);
        Assert.True(report.BlockedUriCount >= 1);
        Assert.DoesNotContain("@import", output, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("@font-face", output, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("evil.invalid", output, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("expression(", output, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("behavior", output, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("-moz-binding", output, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("javascript:", output, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(".bad1{stroke:red}", output, StringComparison.Ordinal);
        Assert.Contains(".ok{fill:url(#grad1);stroke-width:2}", output, StringComparison.Ordinal);
        Assert.Contains("style=\"opacity:0.75\"", output, StringComparison.Ordinal);
        Assert.Contains("stroke=\"url(#ok)\"", output, StringComparison.Ordinal);
        AssertXmlReaderEquivalentStructure(output);
    }

    [Fact]
    public void StyleElement_DisabledOption_StripsStyleElement()
    {
        var sanitizer = new SvgSanitizer(new SvgSanitizerOptions { AllowStyleElement = false });
        const string input = """<svg xmlns="http://www.w3.org/2000/svg"><style>.a{fill:red}</style><rect class="a" width="5" height="5"/></svg>""";

        string output = sanitizer.Sanitize(input, out SvgSanitizationReport report);
        Assert.DoesNotContain("<style", output, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, report.StrippedElementCount);
    }

    [Fact]
    public void StyleElementWithCDataAndClosingTagInjection_IsEscapedSafely()
    {
        const string input = """<svg xmlns="http://www.w3.org/2000/svg"><style><![CDATA[.a { fill: blue; } /* </style><script> */]]></style><rect class="a" width="5" height="5"/></svg>""";

        string output = s_default.Sanitize(input, out _);
        Assert.Contains(".a{fill:blue}", output, StringComparison.Ordinal);
        Assert.DoesNotContain("<script>", output, StringComparison.OrdinalIgnoreCase);
        AssertXmlReaderEquivalentStructure(output);
    }

    [Fact]
    public void UseDagExponentialBomb_FailsClosed()
    {
        var sb = new StringBuilder();
        sb.Append("""<svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink"><defs>""");
        sb.Append("""<circle id="l0" r="1"/>""");
        for (int level = 1; level <= 5; level++)
        {
            sb.Append(CultureInfo.InvariantCulture, $"<g id=\"l{level}\">");
            for (int i = 0; i < 10; i++)
                sb.Append(CultureInfo.InvariantCulture, $"<use xlink:href=\"#l{level - 1}\"/>");
            sb.Append("</g>");
        }
        sb.Append("""</defs><use href="#l5"/></svg>""");

        SvgSanitizationException ex = Assert.Throws<SvgSanitizationException>(() => s_default.Sanitize(sb.ToString(), out _));
        Assert.Equal(SvgSanitizationFailureKind.UseExpansionLimitExceeded, ex.FailureKind);
    }

    [Fact]
    public void UseDepthExceeded_FailsClosed()
    {
        var sb = new StringBuilder();
        sb.Append("""<svg xmlns="http://www.w3.org/2000/svg"><defs>""");
        sb.Append("""<circle id="n0" r="1"/>""");
        for (int i = 1; i <= 10; i++)
            sb.Append(CultureInfo.InvariantCulture, $"<g id=\"n{i}\"><use href=\"#n{i - 1}\"/></g>");
        sb.Append("""</defs><use href="#n10"/></svg>""");

        SvgSanitizationException ex = Assert.Throws<SvgSanitizationException>(() => s_default.Sanitize(sb.ToString(), out _));
        Assert.Equal(SvgSanitizationFailureKind.UseExpansionLimitExceeded, ex.FailureKind);
    }

    [Fact]
    public void UseCycle_FailsClosed()
    {
        const string input = """
            <svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink">
              <defs>
                <g id="a"><use href="#b"/></g>
                <g id="b"><use xlink:href="#a"/></g>
              </defs>
              <use href="#a"/>
            </svg>
            """;

        SvgSanitizationException ex = Assert.Throws<SvgSanitizationException>(() => s_default.Sanitize(input, out _));
        Assert.Equal(SvgSanitizationFailureKind.UseCycleDetected, ex.FailureKind);
    }

    [Fact]
    public void DuplicateIdCollision_FailsClosed()
    {
        const string input = """
            <svg xmlns="http://www.w3.org/2000/svg">
              <defs>
                <circle id="dup" r="1"/>
                <rect id="dup" width="2" height="2"/>
              </defs>
              <use href="#dup"/>
            </svg>
            """;

        SvgSanitizationException ex = Assert.Throws<SvgSanitizationException>(() => s_default.Sanitize(input, out _));
        Assert.Equal(SvgSanitizationFailureKind.DuplicateId, ex.FailureKind);
    }

    [Fact]
    public void NonSvgRoot_FailsClosed()
    {
        const string htmlRoot = """<html xmlns="http://www.w3.org/1999/xhtml"><body>hi</body></html>""";
        const string wrongNsSvg = """<svg xmlns="http://example.invalid/not-svg"><rect width="1" height="1"/></svg>""";
        const string upperCaseSvg = """<SVG xmlns="http://www.w3.org/2000/svg"/>""";

        Assert.Equal(SvgSanitizationFailureKind.NonSvgRoot, Assert.Throws<SvgSanitizationException>(() => s_default.Sanitize(htmlRoot, out _)).FailureKind);
        Assert.Equal(SvgSanitizationFailureKind.NonSvgRoot, Assert.Throws<SvgSanitizationException>(() => s_default.Sanitize(wrongNsSvg, out _)).FailureKind);
        Assert.Equal(SvgSanitizationFailureKind.NonSvgRoot, Assert.Throws<SvgSanitizationException>(() => s_default.Sanitize(upperCaseSvg, out _)).FailureKind);
    }

    [Fact]
    public void InvalidUtf8AndBomContradictions_FailClosed()
    {
        byte[] invalidUtf8 = [.. Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\">"), 0xFF, 0xFE, .. Encoding.UTF8.GetBytes("</svg>")];
        byte[] invalidUtf8InSkipped = [.. Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\"><script>"), 0xFF, 0xFE, .. Encoding.UTF8.GetBytes("</script></svg>")];
        byte[] utf16Bom = [0xFF, 0xFE, (byte)'<', 0x00, (byte)'s', 0x00, (byte)'v', 0x00, (byte)'g', 0x00, (byte)'/', 0x00, (byte)'>', 0x00];
        byte[] utf32LeBom = [0xFF, 0xFE, 0x00, 0x00, (byte)'<', 0x00, 0x00, 0x00];
        byte[] ebcdic = [0x4C, 0x6F, 0xA7, 0x94, 0x40, 0x40];
        byte[] bomContradiction = [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("""<?xml version="1.0" encoding="utf-16"?><svg xmlns="http://www.w3.org/2000/svg"/>""")];

        Assert.Equal(SvgSanitizationFailureKind.InvalidEncoding, Assert.Throws<SvgSanitizationException>(() => s_default.Sanitize(invalidUtf8, out _)).FailureKind);
        Assert.Equal(SvgSanitizationFailureKind.InvalidEncoding, Assert.Throws<SvgSanitizationException>(() => s_default.Sanitize(invalidUtf8InSkipped, out _)).FailureKind);
        Assert.Equal(SvgSanitizationFailureKind.InvalidEncoding, Assert.Throws<SvgSanitizationException>(() => s_default.Sanitize(utf16Bom, out _)).FailureKind);
        Assert.Equal(SvgSanitizationFailureKind.InvalidEncoding, Assert.Throws<SvgSanitizationException>(() => s_default.Sanitize(utf32LeBom, out _)).FailureKind);
        Assert.Equal(SvgSanitizationFailureKind.InvalidEncoding, Assert.Throws<SvgSanitizationException>(() => s_default.Sanitize(ebcdic, out _)).FailureKind);
        Assert.Equal(SvgSanitizationFailureKind.InvalidEncoding, Assert.Throws<SvgSanitizationException>(() => s_default.Sanitize(bomContradiction, out _)).FailureKind);
    }

    [Fact]
    public void Quotas_InputBytesDepthAndAttributes_FailClosed()
    {
        var smallBytes = new SvgSanitizer(new SvgSanitizerOptions { MaxInputBytes = 32 });
        Assert.Equal(SvgSanitizationFailureKind.QuotaExceeded,
            Assert.Throws<SvgSanitizationException>(() => smallBytes.Sanitize("""<svg xmlns="http://www.w3.org/2000/svg"><rect width="1" height="1"/></svg>""", out _)).FailureKind);

        var shallow = new SvgSanitizer(new SvgSanitizerOptions { MaxDepth = 3 });
        Assert.Equal(SvgSanitizationFailureKind.QuotaExceeded,
            Assert.Throws<SvgSanitizationException>(() => shallow.Sanitize("""<svg xmlns="http://www.w3.org/2000/svg"><g><g><g><rect/></g></g></g></svg>""", out _)).FailureKind);

        var fewAttrs = new SvgSanitizer(new SvgSanitizerOptions { MaxAttributes = 2 });
        Assert.Equal(SvgSanitizationFailureKind.QuotaExceeded,
            Assert.Throws<SvgSanitizationException>(() => fewAttrs.Sanitize("""<svg xmlns="http://www.w3.org/2000/svg" width="1" height="1" viewBox="0 0 1 1"/>""", out _)).FailureKind);
    }

    [Theory]
    [InlineData(int.MaxValue)]
    [InlineData(int.MaxValue - 1)]
    [InlineData(int.MaxValue - 2)]
    public void Quotas_ExtremeMaxAttributes_DoesNotOverflowWriterOrNamespaceResolver(int maxAttributes)
    {
        var sanitizer = new SvgSanitizer(new SvgSanitizerOptions { MaxAttributes = maxAttributes });
        string sanitized = sanitizer.Sanitize("""<svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink" width="10"><a xlink:href="#x"><rect width="5" height="5"/></a></svg>""", out _);
        Assert.Contains("xmlns=\"http://www.w3.org/2000/svg\"", sanitized, StringComparison.Ordinal);
        Assert.Contains("xmlns:xlink=\"http://www.w3.org/1999/xlink\"", sanitized, StringComparison.Ordinal);
        AssertXmlReaderEquivalentStructure(sanitized);
    }

    [Fact]
    public void Quotas_ZeroMaxAttributes_AllowsNormalizedXmlnsViaDedicatedSubQuota_AndStillRejectsRegularAttrs()
    {
        var zeroAttrs = new SvgSanitizer(new SvgSanitizerOptions { MaxAttributes = 0 });
        string sanitized = zeroAttrs.Sanitize("<svg/>", out _);
        Assert.Equal("<svg xmlns=\"http://www.w3.org/2000/svg\"/>", sanitized);

        Assert.Equal(SvgSanitizationFailureKind.QuotaExceeded,
            Assert.Throws<SvgSanitizationException>(() => zeroAttrs.Sanitize("""<svg width="1"/>""", out _)).FailureKind);
    }

    [Fact]
    public void BufferWriterOverload_IsAtomicOnFailure()
    {
        var sb = new StringBuilder();
        sb.Append("""<svg xmlns="http://www.w3.org/2000/svg"><defs><circle id="a" r="1"/><g id="b">""");
        for (int i = 0; i < 10; i++)
            sb.Append("""<use href="#a"/>""");
        sb.Append("""</g><g id="c">""");
        for (int i = 0; i < 10; i++)
            sb.Append("""<use href="#b"/>""");
        sb.Append("""</g><g id="d">""");
        for (int i = 0; i < 10; i++)
            sb.Append("""<use href="#c"/>""");
        sb.Append("""</g></defs><use href="#d"/></svg>""");

        byte[] utf8 = Encoding.UTF8.GetBytes(sb.ToString());
        var dest = new ArrayBufferWriter<byte>();

        SvgSanitizationException ex = Assert.Throws<SvgSanitizationException>(() => s_default.Sanitize(utf8, dest, out _));
        Assert.Equal(SvgSanitizationFailureKind.UseExpansionLimitExceeded, ex.FailureKind);
        Assert.Equal(0, dest.WrittenCount);
    }

    [Fact]
    public void CustomAllowlistOverrides_RestrictAndExtendSafely()
    {
        ISet<string> elems = SvgSanitizerOptions.CreateDefaultAllowedElements();
        elems.Remove("text");
        ISet<string> attrs = SvgSanitizerOptions.CreateDefaultAllowedAttributes();
        attrs.Add("onclick"); // Must still be blocked unconditionally.

        var sanitizer = new SvgSanitizer(new SvgSanitizerOptions
        {
            AllowedElements = elems,
            AllowedAttributes = attrs,
        });

        const string input = """<svg xmlns="http://www.w3.org/2000/svg"><text>drop-me</text><rect width="10" height="10" onclick="alert(1)"/></svg>""";
        string output = sanitizer.Sanitize(input, out SvgSanitizationReport report);

        Assert.DoesNotContain("drop-me", output, StringComparison.Ordinal);
        Assert.DoesNotContain("onclick", output, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, report.StrippedElementCount);
        Assert.Equal(1, report.StrippedAttributeCount);
    }

    [Fact]
    public void ParserDifferentialCheck_NamespacePrefixedAndEscapedAttributes_ReParseCleanly()
    {
        const string input = """
            <s:svg xmlns:s="http://www.w3.org/2000/svg" xmlns:l="http://www.w3.org/1999/xlink" xmlns:evil="http://evil.invalid/ns" viewBox="0 0 10 10">
              <s:defs>
                <s:circle id="c1" r="3"/>
              </s:defs>
              <evil:script>bad()</evil:script>
              <s:use l:href="#c1" evil:attr="x"/>
              <s:rect width="1" height="1" fill="&#x75;rl(https://evil.invalid/g)"/>
            </s:svg>
            """;

        string output = s_default.Sanitize(input, out SvgSanitizationReport report);

        Assert.Equal(1, report.StrippedElementCount);
        Assert.Equal(1, report.StrippedAttributeCount);
        Assert.Equal(1, report.BlockedUriCount);
        Assert.DoesNotContain("evil", output, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("bad()", output, StringComparison.OrdinalIgnoreCase);
        AssertXmlReaderEquivalentStructure(output);
    }

    [Fact]
    public void UseSelfContainmentCycleWithDefs_FailsClosed()
    {
        const string input = """
            <svg xmlns="http://www.w3.org/2000/svg">
              <g id="outer">
                <defs><circle id="c" r="1"/></defs>
                <use href="#outer"/>
              </g>
            </svg>
            """;

        SvgSanitizationException ex = Assert.Throws<SvgSanitizationException>(() => s_default.Sanitize(input, out _));
        Assert.Equal(SvgSanitizationFailureKind.UseCycleDetected, ex.FailureKind);
    }

    [Fact]
    public void CssCommentDoesNotSpliceTokens_AndImageAndWebkitCrossFadeAreBlocked()
    {
        const string input = """
            <svg xmlns="http://www.w3.org/2000/svg">
              <style>
                .splice { fill: u/*x*/rl(#ok); }
                .imgfn { fill: image("https://evil.invalid/a.png"); opacity: 0.5; }
                .cfn { fill: -webkit-cross-fade(url(#a), url(#b), 50%); stroke: black; }
              </style>
              <rect class="splice" width="5" height="5"/>
              <rect width="5" height="5" style="fill:image('https://evil.invalid/b.png');stroke:blue"/>
            </svg>
            """;

        string output = s_default.Sanitize(input, out SvgSanitizationReport report);

        Assert.DoesNotContain("url(#ok)", output, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("u rl(", output, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("evil.invalid", output, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("image(", output, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("-webkit-cross-fade", output, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(".imgfn{opacity:0.5}", output, StringComparison.Ordinal);
        Assert.Contains(".cfn{stroke:black}", output, StringComparison.Ordinal);
        Assert.Contains("style=\"stroke:blue\"", output, StringComparison.Ordinal);
        Assert.True(report.StrippedCssCount >= 3);
        AssertXmlReaderEquivalentStructure(output);
    }

    [Fact]
    public void XLinkRoleAndArcrole_AreValidatedAsUris()
    {
        const string input = """
            <svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink">
              <defs><circle id="d" r="1"/></defs>
              <use xlink:href="#d" xlink:role="javascript:alert(1)" xlink:arcrole="https://evil.invalid/arc"/>
              <use xlink:href="#d" xlink:role="#desc" xlink:arcrole="#arc"/>
            </svg>
            """;

        string output = s_default.Sanitize(input, out SvgSanitizationReport report);

        Assert.Equal(2, report.BlockedUriCount);
        Assert.DoesNotContain("javascript:", output, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("evil.invalid", output, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("xlink:role=\"#desc\"", output, StringComparison.Ordinal);
        Assert.Contains("xlink:arcrole=\"#arc\"", output, StringComparison.Ordinal);
        AssertXmlReaderEquivalentStructure(output);
    }

    [Fact]
    public void ManyUniqueSiblingIds_CompleteWithoutQuadraticSlowdown()
    {
        const int count = 20_000;
        var sb = new StringBuilder(count * 28);
        sb.Append("""<svg xmlns="http://www.w3.org/2000/svg">""");
        for (int i = 0; i < count; i++)
            sb.Append(CultureInfo.InvariantCulture, $"<rect id=\"r{i}\" width=\"1\" height=\"1\"/>");
        sb.Append("</svg>");

        string output = s_default.Sanitize(sb.ToString(), out SvgSanitizationReport report);

        Assert.Equal(0, report.StrippedElementCount);
        Assert.Equal(0, report.ExpandedUseInstanceCount);
        Assert.Contains("id=\"r19999\"", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("stroke-width:1;fill:#2b6cb0", "style=\"stroke-width:1;fill:#2b6cb0\"", 0)]
    [InlineData(" fill: red ; stroke: blue; ", "style=\"fill:red;stroke:blue\"", 0)]
    [InlineData("fill:red;stroke:blue;", "style=\"fill:red;stroke:blue\"", 0)]
    [InlineData("fill:red;;stroke:blue", "style=\"fill:red;stroke:blue\"", 0)]
    [InlineData("fill:red;stroke:blue;behavior:url(#x)", "style=\"fill:red;stroke:blue\"", 1)]
    [InlineData("fill:red;font-family:'oops", "style=\"fill:red\"", 1)]
    [InlineData(";;  ;", "", 0)]
    public void InlineStyleNormalizationAndFastPath_PreservesExactOutput(string rawStyle, string expectedAttr, int expectedStrippedCss)
    {
        string input = $"""<svg xmlns="http://www.w3.org/2000/svg"><rect width="1" height="1" style="{rawStyle}"/></svg>""";
        string output = s_default.Sanitize(input, out SvgSanitizationReport report);

        Assert.Equal(expectedStrippedCss, report.StrippedCssCount);
        if (expectedAttr.Length > 0)
            Assert.Contains(expectedAttr, output, StringComparison.Ordinal);
        else
            Assert.DoesNotContain("style=", output, StringComparison.Ordinal);
        AssertXmlReaderEquivalentStructure(output);
    }

    [Fact]
    public void FlatUseChain20000Nodes_FailsClosedWithoutStackOverflow()
    {
        const int chainLength = 20_000;
        var sb = new StringBuilder(chainLength * 36);
        sb.Append("""<svg xmlns="http://www.w3.org/2000/svg">""");
        for (int i = 0; i < chainLength; i++)
        {
            sb.Append(CultureInfo.InvariantCulture, $"<use id=\"u{i}\" href=\"#u{i + 1}\"/>");
        }
        sb.Append(CultureInfo.InvariantCulture, $"<circle id=\"u{chainLength}\" r=\"1\"/></svg>");

        string payload = sb.ToString();

        SvgSanitizationException defaultEx = Assert.Throws<SvgSanitizationException>(() => s_default.Sanitize(payload, out _));
        Assert.Equal(SvgSanitizationFailureKind.UseExpansionLimitExceeded, defaultEx.FailureKind);

        var maxDepthSanitizer = new SvgSanitizer(new SvgSanitizerOptions { MaxUseDepth = 128 });
        SvgSanitizationException maxEx = Assert.Throws<SvgSanitizationException>(() => maxDepthSanitizer.Sanitize(payload, out _));
        Assert.Equal(SvgSanitizationFailureKind.UseExpansionLimitExceeded, maxEx.FailureKind);
    }

    [Fact]
    public void Options_MaxDepthAndMaxUseDepth_EnforceUpperClamps()
    {
        var opts = new SvgSanitizerOptions();
        opts.MaxDepth = 1;
        opts.MaxDepth = 1024;
        Assert.Throws<ArgumentOutOfRangeException>(() => opts.MaxDepth = 0);
        Assert.Throws<ArgumentOutOfRangeException>(() => opts.MaxDepth = -1);
        Assert.Throws<ArgumentOutOfRangeException>(() => opts.MaxDepth = 1025);

        opts.MaxUseDepth = 0;
        opts.MaxUseDepth = 128;
        Assert.Throws<ArgumentOutOfRangeException>(() => opts.MaxUseDepth = -1);
        Assert.Throws<ArgumentOutOfRangeException>(() => opts.MaxUseDepth = 129);
    }

    private static void AssertXmlReaderEquivalentStructure(string sanitizedSvg)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = false,
            IgnoreProcessingInstructions = false,
        };

        using var reader = XmlReader.Create(new StringReader(sanitizedSvg), settings);
        bool sawRoot = false;
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element && !sawRoot)
            {
                sawRoot = true;
                Assert.Equal("svg", reader.LocalName);
                Assert.Equal("http://www.w3.org/2000/svg", reader.NamespaceURI);
            }
            Assert.NotEqual(XmlNodeType.DocumentType, reader.NodeType);
            if (reader.NodeType == XmlNodeType.Element)
            {
                Assert.NotEqual("script", reader.LocalName, StringComparer.OrdinalIgnoreCase);
                Assert.NotEqual("foreignObject", reader.LocalName, StringComparer.OrdinalIgnoreCase);
                if (reader.HasAttributes)
                {
                    while (reader.MoveToNextAttribute())
                    {
                        Assert.False(reader.LocalName.StartsWith("on", StringComparison.OrdinalIgnoreCase),
                            $"Unexpected event handler attribute '{reader.Name}' survived sanitization.");
                    }
                    reader.MoveToElement();
                }
            }
        }
        Assert.True(sawRoot);
    }
}
