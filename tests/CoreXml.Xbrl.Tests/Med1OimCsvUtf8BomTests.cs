using System.Text;
using CoreXml.Xbrl;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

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

    [Test]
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

            XbrlException ex = ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() => OimConverter.FromCsv(pkg));
            ex.FailureKind.ShouldBe(XbrlFailureKind.OimError);
            ex.Code.ShouldBe("CXML_OIM_BAD_CSV");
            ex.InnerException.ShouldBeOfType<DecoderFallbackException>();
        }
    }

    [Test]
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
        parsed.Facts.ShouldHaveSingleItem();
        parsed.Facts[0].RawValue.ShouldBe("hello");

        // Single leading BOM on quoted first header column (would fail RFC 4180 quote parsing if BOM wasn't stripped!)
        string csvText = Encoding.UTF8.GetString(validCsv);
        int firstComma = csvText.IndexOf(',', StringComparison.Ordinal);
        string quotedFirstCol = "\"" + csvText[..firstComma] + "\"" + csvText[firstComma..];
        byte[] singleBomQuoted = [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(quotedFirstCol)];
        var quotedPkg = new XbrlCsvPackage(
            basePkg.MetadataJson,
            new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["facts.csv"] = singleBomQuoted });
        XbrlInstance parsedQuoted = OimConverter.FromCsv(quotedPkg);
        parsedQuoted.Facts.ShouldHaveSingleItem();
        parsedQuoted.Facts[0].RawValue.ShouldBe("hello");

        // Double leading UTF-8 BOM must be rejected fail-closed.
        byte[] doubleBom = [0xEF, 0xBB, 0xBF, 0xEF, 0xBB, 0xBF, .. validCsv];
        var doubleBomPkg = new XbrlCsvPackage(
            basePkg.MetadataJson,
            new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["facts.csv"] = doubleBom });
        XbrlException ex = ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() => OimConverter.FromCsv(doubleBomPkg));
        ex.FailureKind.ShouldBe(XbrlFailureKind.OimError);
        ex.Code.ShouldBe("CXML_OIM_BAD_CSV");
    }
}
