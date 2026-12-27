using System.Text;
using CoreXml.Svg.Sanitizer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Svg.Sanitizer.Tests;

public sealed class Med1SvgHardeningTests
{
    [Test]
    public void SanitizeString_RejectsLeadingUfeff_WhileUtf8ByteBomRemainsValid()
    {
        var sanitizer = new SvgSanitizer();
        SvgSanitizationException ex = ShouldlyTestExtensions.ShouldThrowExact<SvgSanitizationException>(() =>
            sanitizer.Sanitize("\uFEFF<svg xmlns=\"http://www.w3.org/2000/svg\"/>", out _));
        ex.FailureKind.ShouldBe(SvgSanitizationFailureKind.MalformedXml);

        byte[] utf8Bom = [0xEF, 0xBB, 0xBF, .. "<svg xmlns=\"http://www.w3.org/2000/svg\"/>"u8];
        byte[] clean = sanitizer.Sanitize(utf8Bom, out _);
        Encoding.UTF8.GetString(clean).ShouldContain("<svg",Shouldly.Case.Sensitive);
    }

    [Test]
    public void Sanitize_RejectsXml11Declaration()
    {
        var sanitizer = new SvgSanitizer();
        const string xml11Svg = "<?xml version=\"1.1\"?><svg xmlns=\"http://www.w3.org/2000/svg\"/>";

        SvgSanitizationException strEx = ShouldlyTestExtensions.ShouldThrowExact<SvgSanitizationException>(() =>
            sanitizer.Sanitize(xml11Svg, out _));
        strEx.FailureKind.ShouldBe(SvgSanitizationFailureKind.MalformedXml);

        SvgSanitizationException byteEx = ShouldlyTestExtensions.ShouldThrowExact<SvgSanitizationException>(() =>
            sanitizer.Sanitize(Encoding.UTF8.GetBytes(xml11Svg), out _));
        byteEx.FailureKind.ShouldBe(SvgSanitizationFailureKind.MalformedXml);
    }
}
