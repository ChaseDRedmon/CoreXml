using CoreXml.Mtom;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests.Mtom;

[TestFixture]
public sealed class XmlMultipartContentTypeTests
{
    [Test]
    public void Parse_QuotedStringWithEmbeddedSemicolonAndEscapes_ExtractsAllParameters()
    {
        const string header =
            "multipart/related; type=\"application/soap+xml; charset=utf-8\"; start=\"<root@as4.example>\"; boundary=\"bnd-123\"; start-info=\"text/xml; action=\\\"urn:test\\\\path\\\"\"";

        XmlMultipartContentType parsed = XmlMultipartContentType.Parse(header);

        parsed.MediaType.ShouldBe("multipart/related");
        parsed.Boundary.ShouldBe("bnd-123");
        parsed.Type.ShouldBe("application/soap+xml; charset=utf-8");
        parsed.Start.ShouldBe("<root@as4.example>");
        parsed.StartInfo.ShouldBe("text/xml; action=\"urn:test\\path\"");
        parsed.TryGetNormalizedStartContentId(out string? cid).ShouldBeTrue();
        cid.ShouldBe("root@as4.example");
        parsed.Parameters.Count.ShouldBe(4);
    }

    [Test]
    public void Parse_DuplicateParameters_RejectedByDefaultAndAllowedWhenOptedOut()
    {
        const string duplicateBoundary = "multipart/related; boundary=\"b1\"; boundary=\"b2\"; type=\"application/xop+xml\"";

        Should.Throw<XmlProcessingException>(() => XmlMultipartContentType.Parse(duplicateBoundary));
        XmlMultipartContentType.TryParse(duplicateBoundary, out _).ShouldBeFalse();

        XmlMultipartContentType allowed = XmlMultipartContentType.Parse(duplicateBoundary, rejectDuplicateParameters: false);
        allowed.Boundary.ShouldBe("b2");
    }

    [Test]
    public void Parse_NonRelatedMultipart_RejectedByDefaultAndAllowedWhenNotRequired()
    {
        const string mixed = "multipart/mixed; boundary=mix-1";

        Should.Throw<XmlProcessingException>(() => XmlMultipartContentType.Parse(mixed));
        XmlMultipartContentType.TryParse(mixed, out _).ShouldBeFalse();

        XmlMultipartContentType parsed = XmlMultipartContentType.Parse(mixed, requireMultipartRelated: false);
        parsed.MediaType.ShouldBe("multipart/mixed");
        parsed.Boundary.ShouldBe("mix-1");
    }

    [TestCase("")]
    [TestCase("   ")]
    [TestCase("application/xml; boundary=b1")]
    [TestCase("multipart/related")]
    [TestCase("multipart/related; boundary=\"unterminated")]
    [TestCase("multipart/related; boundary=\"b1\"trailing")]
    [TestCase("multipart/related; boundary=\"b1\\")]
    [TestCase("multipart/related; boundary=b1\r\nX-Evil: 1")]
    [TestCase("multipart/related; boundary=b1\0")]
    [TestCase("multipart/related; =value; boundary=b1")]
    [TestCase("multipart/related; boundary=")]
    public void Parse_InvalidHeaders_FailClosed(string invalidHeader)
    {
        XmlMultipartContentType.TryParse(invalidHeader, out _).ShouldBeFalse();
        Should.Throw<XmlProcessingException>(() => XmlMultipartContentType.Parse(invalidHeader));
    }

    [Test]
    public void FormatMultipartRelated_And_CreateBoundary_RoundTripCleanly()
    {
        string b1 = XmlMultipartContentType.CreateBoundary("stx-test");
        string b2 = XmlMultipartContentType.CreateBoundary("stx-test");

        string.Equals(b1, b2, StringComparison.Ordinal).ShouldBeFalse();
        b1.ShouldStartWith("stx-test-", Shouldly.Case.Sensitive);
        (b1.Length <= 70).ShouldBeTrue();
        XmlMultipartContentType.IsValidBoundary(b1).ShouldBeTrue();

        string formatted = XmlMultipartContentType.FormatMultipartRelated(
            b1,
            type: "application/xop+xml",
            startContentId: "<root@example.invalid>",
            startInfo: "application/soap+xml");

        formatted.ShouldBe($"multipart/related; type=\"application/xop+xml\"; start=\"<root@example.invalid>\"; boundary=\"{b1}\"; start-info=\"application/soap+xml\"");

        XmlMultipartContentType reparsed = XmlMultipartContentType.Parse(formatted);
        reparsed.Boundary.ShouldBe(b1);
        reparsed.Type.ShouldBe("application/xop+xml");
        reparsed.Start.ShouldBe("<root@example.invalid>");
        reparsed.StartInfo.ShouldBe("application/soap+xml");
        reparsed.TryGetNormalizedStartContentId(out string? cid).ShouldBeTrue();
        cid.ShouldBe("root@example.invalid");
    }

    [Test]
    public void IsValidBoundary_EnforcesStrictRfc2046LengthAndCharset()
    {
        XmlMultipartContentType.IsValidBoundary(null).ShouldBeFalse();
        XmlMultipartContentType.IsValidBoundary(string.Empty).ShouldBeFalse();
        XmlMultipartContentType.IsValidBoundary(new string('a', 70)).ShouldBeTrue();
        XmlMultipartContentType.IsValidBoundary(new string('a', 71)).ShouldBeFalse();
        XmlMultipartContentType.IsValidBoundary("bad space").ShouldBeFalse();
        XmlMultipartContentType.IsValidBoundary("bad\"quote").ShouldBeFalse();
        XmlMultipartContentType.IsValidBoundary("bad\r\nline").ShouldBeFalse();

        Should.Throw<ArgumentException>(() => XmlMultipartContentType.CreateBoundary(new string('x', 30)));
        Should.Throw<ArgumentException>(() => XmlMultipartContentType.FormatMultipartRelated("bad\r\nbnd"));
    }
}
