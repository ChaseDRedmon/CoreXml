using System.Text;
using CoreXml.Svg.Sanitizer;
using Xunit;

namespace CoreXml.Svg.Sanitizer.Tests;

public sealed class Med1SvgHardeningTests
{
    [Fact]
    public void SanitizeString_RejectsLeadingUfeff_WhileUtf8ByteBomRemainsValid()
    {
        var sanitizer = new SvgSanitizer();
        SvgSanitizationException ex = Assert.Throws<SvgSanitizationException>(() =>
            sanitizer.Sanitize("\uFEFF<svg xmlns=\"http://www.w3.org/2000/svg\"/>", out _));
        Assert.Equal(SvgSanitizationFailureKind.MalformedXml, ex.FailureKind);

        byte[] utf8Bom = [0xEF, 0xBB, 0xBF, .. "<svg xmlns=\"http://www.w3.org/2000/svg\"/>"u8];
        byte[] clean = sanitizer.Sanitize(utf8Bom, out _);
        Assert.Contains("<svg", Encoding.UTF8.GetString(clean), StringComparison.Ordinal);
    }

    [Fact]
    public void Sanitize_RejectsXml11Declaration()
    {
        var sanitizer = new SvgSanitizer();
        const string xml11Svg = "<?xml version=\"1.1\"?><svg xmlns=\"http://www.w3.org/2000/svg\"/>";

        SvgSanitizationException strEx = Assert.Throws<SvgSanitizationException>(() =>
            sanitizer.Sanitize(xml11Svg, out _));
        Assert.Equal(SvgSanitizationFailureKind.MalformedXml, strEx.FailureKind);

        SvgSanitizationException byteEx = Assert.Throws<SvgSanitizationException>(() =>
            sanitizer.Sanitize(Encoding.UTF8.GetBytes(xml11Svg), out _));
        Assert.Equal(SvgSanitizationFailureKind.MalformedXml, byteEx.FailureKind);
    }
}
