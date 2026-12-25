using System.Text;
using CoreXml.Xbrl;
using Xunit;

namespace CoreXml.Xbrl.Tests;

public sealed class Med1OimCsvUtf8BomTests
{
    private const string SampleInstanceXml = """
        <xbrli:xbrl xmlns:xbrli="http://www.xbrl.org/2003/instance"
                    xmlns:eg="http://example.com/xbrl">
          <xbrli:context id="c1">
            <xbrli:entity><xbrli:identifier scheme="http://example.com">001</xbrli:identifier></xbrli:entity>
            <xbrli:period><xbrli:instant>2025-12-31</xbrli:instant></xbrli:period>
          </xbrli:context>
          <eg:Note id="f1" contextRef="c1">hello</eg:Note>
        </xbrli:xbrl>
        """;

    [Fact]
    public void FromCsv_MalformedUtf8Bytes_ThrowsXbrlExceptionOimBadCsv()
    {
        XbrlCsvPackage basePkg = OimConverter.ToCsv(XbrlInstanceReader.Parse(SampleInstanceXml));
        byte[] validCsv = basePkg.Tables["facts.csv"];

        byte[][] badPayloads =
        [
            [.. validCsv, 0xFF],
            [.. validCsv, 0xC0, 0xAF],
            [.. validCsv, 0xE2, 0x82],
        ];

        foreach (byte[] badCsv in badPayloads)
        {
            var pkg = new XbrlCsvPackage(
                basePkg.MetadataJson,
                new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["facts.csv"] = badCsv });

            XbrlException ex = Assert.Throws<XbrlException>(() => OimConverter.FromCsv(pkg));
            Assert.Equal(XbrlFailureKind.OimError, ex.FailureKind);
            Assert.Equal("CXML_OIM_BAD_CSV", ex.Code);
            Assert.IsType<DecoderFallbackException>(ex.InnerException);
        }
    }

    [Fact]
    public void FromCsv_SingleLeadingUtf8Bom_StrippedCleanly_DoubleLeadingBom_Rejected()
    {
        XbrlCsvPackage basePkg = OimConverter.ToCsv(XbrlInstanceReader.Parse(SampleInstanceXml));
        byte[] validCsv = basePkg.Tables["facts.csv"];

        // Single leading BOM on unquoted header
        byte[] singleBom = [0xEF, 0xBB, 0xBF, .. validCsv];
        var singleBomPkg = new XbrlCsvPackage(
            basePkg.MetadataJson,
            new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["facts.csv"] = singleBom });
        XbrlInstance parsed = OimConverter.FromCsv(singleBomPkg);
        Assert.Single(parsed.Facts);
        Assert.Equal("hello", parsed.Facts[0].RawValue);

        // Single leading BOM on quoted first header column (would fail RFC 4180 quote parsing if BOM wasn't stripped!)
        string csvText = Encoding.UTF8.GetString(validCsv);
        int firstComma = csvText.IndexOf(',', StringComparison.Ordinal);
        string quotedFirstCol = "\"" + csvText[..firstComma] + "\"" + csvText[firstComma..];
        byte[] singleBomQuoted = [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(quotedFirstCol)];
        var quotedPkg = new XbrlCsvPackage(
            basePkg.MetadataJson,
            new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["facts.csv"] = singleBomQuoted });
        XbrlInstance parsedQuoted = OimConverter.FromCsv(quotedPkg);
        Assert.Single(parsedQuoted.Facts);
        Assert.Equal("hello", parsedQuoted.Facts[0].RawValue);

        // Double leading UTF-8 BOM must be rejected fail-closed.
        byte[] doubleBom = [0xEF, 0xBB, 0xBF, 0xEF, 0xBB, 0xBF, .. validCsv];
        var doubleBomPkg = new XbrlCsvPackage(
            basePkg.MetadataJson,
            new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["facts.csv"] = doubleBom });
        XbrlException ex = Assert.Throws<XbrlException>(() => OimConverter.FromCsv(doubleBomPkg));
        Assert.Equal(XbrlFailureKind.OimError, ex.FailureKind);
        Assert.Equal("CXML_OIM_BAD_CSV", ex.Code);
    }
}
