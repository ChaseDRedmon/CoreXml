using System.Text;
using CoreXml.Xbrl;
using Xunit;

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

    [Theory]
    [InlineData("\\u0000")]
    [InlineData("\\u0001")]
    [InlineData("\\u0007")]
    [InlineData("\\b")]
    [InlineData("\\u000B")]
    [InlineData("\\f")]
    [InlineData("\\u000E")]
    [InlineData("\\u001F")]
    [InlineData("\\uFFFE")]
    [InlineData("\\uFFFF")]
    public void FromJson_DisallowedXml10ControlsAndNonCharsInValue_Rejected(string escapedChar)
    {
        string json = BuildMinimalJson(factValueJson: $"\"bad{escapedChar}text\"");

        XbrlException spanEx = Assert.Throws<XbrlException>(() => OimConverter.FromJson(Encoding.UTF8.GetBytes(json)));
        Assert.Equal(XbrlFailureKind.OimError, spanEx.FailureKind);
        Assert.Equal("CXML_OIM_INVALID_XML_CHAR", spanEx.Code);

        XbrlException strEx = Assert.Throws<XbrlException>(() => OimConverter.FromJson(json));
        Assert.Equal(XbrlFailureKind.OimError, strEx.FailureKind);
        Assert.Equal("CXML_OIM_INVALID_XML_CHAR", strEx.Code);
    }

    [Fact]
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
            XbrlException ex = Assert.Throws<XbrlException>(() => OimConverter.FromJson(Encoding.UTF8.GetBytes(json)));
            Assert.Equal(XbrlFailureKind.OimError, ex.FailureKind);
            Assert.Equal("CXML_OIM_INVALID_XML_CHAR", ex.Code);
        }
    }

    [Theory]
    [InlineData("\\uD800")]
    [InlineData("\\uDC00")]
    [InlineData("\\uDC00\\uD800")]
    [InlineData("\\uD83D")]
    public void FromJson_EscapedUnpairedSurrogates_WrapInvalidOperationIntoXbrlException(string surrogateEscape)
    {
        string valueJson = BuildMinimalJson(factValueJson: $"\"bad{surrogateEscape}end\"");
        string keyJson = BuildMinimalJson(factKeyJson: $"\"f{surrogateEscape}1\"");
        string nsJson = BuildMinimalJson(nsUriJson: $"\"urn:{surrogateEscape}\"");

        foreach (string json in new[] { valueJson, keyJson, nsJson })
        {
            XbrlException spanEx = Assert.Throws<XbrlException>(() => OimConverter.FromJson(Encoding.UTF8.GetBytes(json)));
            Assert.Equal(XbrlFailureKind.OimError, spanEx.FailureKind);
            Assert.Equal("CXML_OIM_BAD_JSON", spanEx.Code);

            XbrlException strEx = Assert.Throws<XbrlException>(() => OimConverter.FromJson(json));
            Assert.Equal(XbrlFailureKind.OimError, strEx.FailureKind);
            Assert.Equal("CXML_OIM_BAD_JSON", strEx.Code);
        }
    }

    [Fact]
    public void FromJson_AllowsValidXml10WhitespaceControlsAndSurrogatePairs_AndRoundTripsToXml()
    {
        string json = BuildMinimalJson(factValueJson: "\"line1\\tcol\\r\\nline2 \\uD83D\\uDE00\"");
        XbrlInstance inst = OimConverter.FromJson(Encoding.UTF8.GetBytes(json));
        Assert.Single(inst.Facts);
        Assert.Equal("line1\tcol\r\nline2 \U0001F600", inst.Facts[0].RawValue);

        byte[] xml = XbrlInstanceWriter.ToUtf8Bytes(inst);
        XbrlInstance reparsed = XbrlInstanceReader.Parse(xml);
        Assert.Single(reparsed.Facts);
    }

    [Fact]
    public void FromCsv_RejectsDisallowedControlsAndUnpairedSurrogatesInMetadataAndTable()
    {
        XbrlCsvPackage basePkg = OimConverter.ToCsv(XbrlInstanceReader.Parse(SampleInstanceXml));
        string validMeta = Encoding.UTF8.GetString(basePkg.MetadataJson);
        string validCsv = Encoding.UTF8.GetString(basePkg.Tables["facts.csv"]);

        // 1. Metadata JSON with C0 control
        string badMetaCtrl = validMeta.Replace("http://example.com/xbrl", "http://example.com/\\u0000xbrl", StringComparison.Ordinal);
        XbrlException metaCtrlEx = Assert.Throws<XbrlException>(() => OimConverter.FromCsv(new XbrlCsvPackage(Encoding.UTF8.GetBytes(badMetaCtrl), basePkg.Tables)));
        Assert.Equal(XbrlFailureKind.OimError, metaCtrlEx.FailureKind);
        Assert.Equal("CXML_OIM_INVALID_XML_CHAR", metaCtrlEx.Code);

        // 2. Metadata JSON with escaped unpaired surrogate
        string badMetaSurr = validMeta.Replace("http://example.com/xbrl", "http://example.com/\\uD800xbrl", StringComparison.Ordinal);
        XbrlException metaSurrEx = Assert.Throws<XbrlException>(() => OimConverter.FromCsv(new XbrlCsvPackage(Encoding.UTF8.GetBytes(badMetaSurr), basePkg.Tables)));
        Assert.Equal(XbrlFailureKind.OimError, metaSurrEx.FailureKind);
        Assert.Equal("CXML_OIM_BAD_CSV_JSON", metaSurrEx.Code);

        // 3. CSV table with raw C0 control (NUL, SOH, VT) and U+FFFE/U+FFFF
        foreach (string badVal in new[] { "he\0llo", "he\u0001llo", "he\u000Bllo", "he\u001Fllo", "he\uFFFEllo", "he\uFFFFllo" })
        {
            string badCsv = validCsv.Replace("hello", badVal, StringComparison.Ordinal);
            var pkg = new XbrlCsvPackage(
                basePkg.MetadataJson,
                new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["facts.csv"] = Encoding.UTF8.GetBytes(badCsv) });

            XbrlException ex = Assert.Throws<XbrlException>(() => OimConverter.FromCsv(pkg));
            Assert.Equal(XbrlFailureKind.OimError, ex.FailureKind);
            Assert.Equal("CXML_OIM_INVALID_XML_CHAR", ex.Code);
        }

        // 4. CSV table typed dimension with percent-encoded NUL / C0 / U+FFFE
        foreach (string badPct in new[] { "LOT-%001", "LOT-%011", "LOT-%EF%BF%BE1" })
        {
            string badCsv = validCsv.Replace("LOT-1", badPct, StringComparison.Ordinal);
            var pkg = new XbrlCsvPackage(
                basePkg.MetadataJson,
                new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["facts.csv"] = Encoding.UTF8.GetBytes(badCsv) });

            XbrlException ex = Assert.Throws<XbrlException>(() => OimConverter.FromCsv(pkg));
            Assert.Equal(XbrlFailureKind.OimError, ex.FailureKind);
            Assert.Equal("CXML_OIM_INVALID_XML_CHAR", ex.Code);
        }
    }
}
