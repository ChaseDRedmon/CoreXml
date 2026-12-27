using System.Text;
using CoreXml.Xbrl;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Xbrl.Tests;

public sealed class Low2OimControlAndSurrogateTests
{
    private const string SampleInstanceXml = """
        <xbrli:xbrl xmlns:xbrli="http://www.xbrl.org/2003/instance"
                    xmlns:xbrldi="http://xbrl.org/2006/xbrldi"
                    xmlns:eg="http://example.com/xbrl">
          <xbrli:context id="c1">
            <xbrli:entity>
              <xbrli:identifier scheme="http://example.com">001</xbrli:identifier>
            </xbrli:entity>
            <xbrli:period><xbrli:instant>2025-12-31</xbrli:instant></xbrli:period>
            <xbrli:scenario>
              <xbrldi:typedMember dimension="eg:LotAxis"><eg:lot>LOT-1</eg:lot></xbrldi:typedMember>
            </xbrli:scenario>
          </xbrli:context>
          <eg:Note id="f1" contextRef="c1">hello</eg:Note>
        </xbrli:xbrl>
        """;

    private static string BuildMinimalJson(
        string? factValueJson = "\"hello\"",
        string? factKeyJson = "\"f1\"",
        string? nsPrefixJson = "\"eg\"",
        string? nsUriJson = "\"http://example.com/xbrl\"",
        string? entityJson = "\"http://example.com|001\"",
        string? extraFeatureJson = "",
        string? extraDimJson = "")
    {
        return $$"""
            {
              "documentInfo": {
                "documentType": "https://xbrl.org/2021/xbrl-json",
                "namespaces": { {{nsPrefixJson}}: {{nsUriJson}} },
                "taxonomy": [],
                "features": { "xbrl:canonicalValues": false{{extraFeatureJson}} }
              },
              "facts": {
                {{factKeyJson}}: {
                  "value": {{factValueJson}},
                  "dimensions": {
                    "concept": "eg:Note",
                    "entity": {{entityJson}},
                    "period": "2025-12-31"{{extraDimJson}}
                  }
                }
              }
            }
            """;
    }
    [TestCase("\\u0000")]
    [TestCase("\\u0001")]
    [TestCase("\\u0007")]
    [TestCase("\\b")]
    [TestCase("\\u000B")]
    [TestCase("\\f")]
    [TestCase("\\u000E")]
    [TestCase("\\u001F")]
    [TestCase("\\uFFFE")]
    [TestCase("\\uFFFF")]
    public void FromJson_DisallowedXml10ControlsAndNonCharsInValue_Rejected(string escapedChar)
    {
        string json = BuildMinimalJson(factValueJson: $"\"bad{escapedChar}text\"");

        XbrlException spanEx = ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() => OimConverter.FromJson(Encoding.UTF8.GetBytes(json)));
        spanEx.FailureKind.ShouldBe(XbrlFailureKind.OimError);
        spanEx.Code.ShouldBe("CXML_OIM_INVALID_XML_CHAR");

        XbrlException strEx = ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() => OimConverter.FromJson(json));
        strEx.FailureKind.ShouldBe(XbrlFailureKind.OimError);
        strEx.Code.ShouldBe("CXML_OIM_INVALID_XML_CHAR");
    }

    [Test]
    public void FromJson_DisallowedControlsInAllMetadataAndDimensionFields_Rejected()
    {
        string[] payloads =
        [
            BuildMinimalJson(factKeyJson: "\"f\\u00001\""),
            BuildMinimalJson(nsPrefixJson: "\"e\\u0001g\""),
            BuildMinimalJson(nsUriJson: "\"http://example.com/\\u0000xbrl\""),
            BuildMinimalJson(entityJson: "\"http://example.com|00\\u001F1\""),
            BuildMinimalJson(extraFeatureJson: ", \"bad\\u0000feature\": true"),
            BuildMinimalJson(extraDimJson: ", \"language\": \"en\\u0007\""),
            BuildMinimalJson(extraDimJson: ", \"eg:Typed\": { \"element\": \"el\", \"namespace\": \"urn:ns\", \"value\": \"v\\uFFFE\" }"),
        ];

        foreach (string json in payloads)
        {
            XbrlException ex = ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() => OimConverter.FromJson(Encoding.UTF8.GetBytes(json)));
            ex.FailureKind.ShouldBe(XbrlFailureKind.OimError);
            ex.Code.ShouldBe("CXML_OIM_INVALID_XML_CHAR");
        }
    }
    [TestCase("\\uD800")]
    [TestCase("\\uDC00")]
    [TestCase("\\uDC00\\uD800")]
    [TestCase("\\uD83D")]
    public void FromJson_EscapedUnpairedSurrogates_WrapInvalidOperationIntoXbrlException(string surrogateEscape)
    {
        string valueJson = BuildMinimalJson(factValueJson: $"\"bad{surrogateEscape}end\"");
        string keyJson = BuildMinimalJson(factKeyJson: $"\"f{surrogateEscape}1\"");
        string nsJson = BuildMinimalJson(nsUriJson: $"\"urn:{surrogateEscape}\"");

        foreach (string json in new[] { valueJson, keyJson, nsJson })
        {
            XbrlException spanEx = ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() => OimConverter.FromJson(Encoding.UTF8.GetBytes(json)));
            spanEx.FailureKind.ShouldBe(XbrlFailureKind.OimError);
            spanEx.Code.ShouldBe("CXML_OIM_BAD_JSON");

            XbrlException strEx = ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() => OimConverter.FromJson(json));
            strEx.FailureKind.ShouldBe(XbrlFailureKind.OimError);
            strEx.Code.ShouldBe("CXML_OIM_BAD_JSON");
        }
    }

    [Test]
    public void FromJson_AllowsValidXml10WhitespaceControlsAndSurrogatePairs_AndRoundTripsToXml()
    {
        string json = BuildMinimalJson(factValueJson: "\"line1\\tcol\\r\\nline2 \\uD83D\\uDE00\"");
        XbrlInstance inst = OimConverter.FromJson(Encoding.UTF8.GetBytes(json));
        inst.Facts.ShouldHaveSingleItem();
        inst.Facts[0].RawValue.ShouldBe("line1\tcol\r\nline2 \U0001F600");

        byte[] xml = XbrlInstanceWriter.ToUtf8Bytes(inst);
        XbrlInstance reparsed = XbrlInstanceReader.Parse(xml);
        reparsed.Facts.ShouldHaveSingleItem();
    }

    [Test]
    public void FromCsv_RejectsDisallowedControlsAndUnpairedSurrogatesInMetadataAndTable()
    {
        XbrlCsvPackage basePkg = OimConverter.ToCsv(XbrlInstanceReader.Parse(SampleInstanceXml));
        string validMeta = Encoding.UTF8.GetString(basePkg.MetadataJson);
        string validCsv = Encoding.UTF8.GetString(basePkg.Tables["facts.csv"]);

        // 1. Metadata JSON with C0 control
        string badMetaCtrl = validMeta.Replace("http://example.com/xbrl", "http://example.com/\\u0000xbrl", StringComparison.Ordinal);
        XbrlException metaCtrlEx = ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() => OimConverter.FromCsv(new XbrlCsvPackage(Encoding.UTF8.GetBytes(badMetaCtrl), basePkg.Tables)));
        metaCtrlEx.FailureKind.ShouldBe(XbrlFailureKind.OimError);
        metaCtrlEx.Code.ShouldBe("CXML_OIM_INVALID_XML_CHAR");

        // 2. Metadata JSON with escaped unpaired surrogate
        string badMetaSurr = validMeta.Replace("http://example.com/xbrl", "http://example.com/\\uD800xbrl", StringComparison.Ordinal);
        XbrlException metaSurrEx = ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() => OimConverter.FromCsv(new XbrlCsvPackage(Encoding.UTF8.GetBytes(badMetaSurr), basePkg.Tables)));
        metaSurrEx.FailureKind.ShouldBe(XbrlFailureKind.OimError);
        metaSurrEx.Code.ShouldBe("CXML_OIM_BAD_CSV_JSON");

        // 3. CSV table with raw C0 control (NUL, SOH, VT) and U+FFFE/U+FFFF
        foreach (string badVal in new[] { "he\0llo", "he\u0001llo", "he\u000Bllo", "he\u001Fllo", "he\uFFFEllo", "he\uFFFFllo" })
        {
            string badCsv = validCsv.Replace("hello", badVal, StringComparison.Ordinal);
            var pkg = new XbrlCsvPackage(
                basePkg.MetadataJson,
                new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["facts.csv"] = Encoding.UTF8.GetBytes(badCsv) });

            XbrlException ex = ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() => OimConverter.FromCsv(pkg));
            ex.FailureKind.ShouldBe(XbrlFailureKind.OimError);
            ex.Code.ShouldBe("CXML_OIM_INVALID_XML_CHAR");
        }

        // 4. CSV table typed dimension with percent-encoded NUL / C0 / U+FFFE
        foreach (string badPct in new[] { "LOT-%001", "LOT-%011", "LOT-%EF%BF%BE1" })
        {
            string badCsv = validCsv.Replace("LOT-1", badPct, StringComparison.Ordinal);
            var pkg = new XbrlCsvPackage(
                basePkg.MetadataJson,
                new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["facts.csv"] = Encoding.UTF8.GetBytes(badCsv) });

            XbrlException ex = ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() => OimConverter.FromCsv(pkg));
            ex.FailureKind.ShouldBe(XbrlFailureKind.OimError);
            ex.Code.ShouldBe("CXML_OIM_INVALID_XML_CHAR");
        }
    }
}
