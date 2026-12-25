using System.Text;
using CoreXml.Fuzzing;
using Xunit;

namespace CoreXml.FuzzRegressions;

/// <summary>
/// Permanent regression suite replaying framed fuzz artifacts (4-byte control header + payload),
/// all checked-in seed corpora, synthetic bombs/malformed frames, and XSW/SOAP/C14N invariants.
/// </summary>
public sealed class FuzzArtifactRegressionTests
{
    public static IEnumerable<object[]> EmbeddedRegressionArtifacts()
    {
        // Format: (target, name, flags, chunkHint, mutationSelector, secondarySelector, payloadBytes)

        // --- Reader & DTD / Entity / Encoding / Depth Regressions ---
        yield return ["reader", "billion_laughs_allow_dtd", (byte)0x01, (byte)1, (byte)0x08, (byte)0x00,
            Encoding.UTF8.GetBytes("<!DOCTYPE lolz [<!ENTITY a \"aaaaaaaaaa\"><!ENTITY b \"&a;&a;&a;&a;&a;&a;&a;&a;&a;&a;\"><!ENTITY c \"&b;&b;&b;&b;&b;&b;&b;&b;&b;&b;\"><!ENTITY d \"&c;&c;&c;&c;&c;&c;&c;&c;&c;&c;\">]><lolz>&d;</lolz>")];
        yield return ["reader", "external_xxe_refused_even_when_allow_dtd", (byte)0x01, (byte)3, (byte)0x08, (byte)0x00,
            Encoding.UTF8.GetBytes("<!DOCTYPE foo SYSTEM \"file:///etc/passwd\" [<!ENTITY xxe SYSTEM \"http://127.0.0.1/secret\">]><foo>&xxe;</foo>")];
        yield return ["reader", "deep_nesting_past_max_depth", (byte)0x02, (byte)1, (byte)0x10, (byte)0x01,
            Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("<a>", 100)) + string.Concat(Enumerable.Repeat("</a>", 100)))];
        yield return ["reader", "utf8_surrogate_and_overlong", (byte)0x02, (byte)1, (byte)0x00, (byte)0x00,
            new byte[] { (byte)'<', (byte)'r', (byte)'>', 0xED, 0xA0, 0x80, 0xC0, 0xAF, (byte)'<', (byte)'/', (byte)'r', (byte)'>' }];
        yield return ["reader", "nul_and_c0_control_bytes", (byte)0x00, (byte)2, (byte)0x00, (byte)0x00,
            new byte[] { (byte)'<', (byte)'r', (byte)'>', 0x00, 0x01, 0x0B, 0x0C, (byte)'<', (byte)'/', (byte)'r', (byte)'>' }];
        yield return ["reader", "wide_bom_decl_conflict", (byte)0x00, (byte)1, (byte)0x00, (byte)0x00,
            (byte[])[0xFF, 0xFE, .. Encoding.Unicode.GetBytes("<?xml version=\"1.0\" encoding=\"utf-8\"?><r/>")]];
        yield return ["reader", "xml10_fourth_vs_fifth_astral", (byte)0x08, (byte)1, (byte)0x00, (byte)0x00,
            Encoding.UTF8.GetBytes("<\u0370root a=\"1\">ok</\u0370root>")];
        yield return ["reader", "xml11_c0_charref", (byte)0x04, (byte)2, (byte)0x10, (byte)0x00,
            Encoding.UTF8.GetBytes("<?xml version=\"1.1\"?><r>&#x1;&#x1F;</r>")];

        // --- Pipe & Incremental Resume Parity Regressions ---
        // Exact minimized artifact from initial pipe campaign: UTF-8 BOM + PI + empty attr + split text
        yield return ["pipe", "bom_pi_attr_split_text_1byte", (byte)0x02, (byte)1, (byte)0x00, (byte)0x00,
            (byte[])[0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("<?x?><root a=\"\">t;</root>")]];
        yield return ["pipe", "truncated_element_1byte", (byte)0x02, (byte)1, (byte)0x00, (byte)0x00,
            Encoding.UTF8.GetBytes("<FuzzEnvelopeDto><Title>partial")];
        yield return ["pipe", "rs_framed_sequence_truncated", (byte)0x22, (byte)1, (byte)0x00, (byte)0x00,
            (byte[])[0x1E, .. Encoding.UTF8.GetBytes("<String>ok</String>"), 0x1E, .. Encoding.UTF8.GetBytes("<String>cut")]];

        // --- C14N Idempotency & Multi-Segment Regressions ---
        yield return ["c14n", "exc_c14n_shadowed_prefix_1byte", (byte)0x13, (byte)1, (byte)0x00, (byte)0x00,
            Encoding.UTF8.GetBytes("<a:R xmlns:a=\"urn:1\" xmlns:b=\"urn:unused\" xmlns=\"urn:d\"><a:C xmlns=\"\" xmlns:a=\"urn:2\" z=\"1\" a=\"2\"><!--c--><Leaf/></a:C></a:R>")];
        yield return ["c14n", "exc_c14n_with_comments_prefixlist", (byte)0x13, (byte)2, (byte)0x01, (byte)0x02,
            Encoding.UTF8.GetBytes("<a:R xmlns:a=\"urn:1\" xmlns:b=\"urn:2\"><!--keep--><b:Sub xml:space=\"preserve\">  hi  </b:Sub></a:R>")];
        yield return ["c14n", "inclusive_c14n10_1byte", (byte)0x02, (byte)1, (byte)0x02, (byte)0x00,
            Encoding.UTF8.GetBytes("<R xmlns:p=\"urn:p\" xml:lang=\"en\"><C b=\"2\" a=\"1\">text &amp; &#xD;</C></R>")];
        yield return ["c14n", "inclusive_c14n11_xml_base", (byte)0x02, (byte)3, (byte)0x03, (byte)0x00,
            Encoding.UTF8.GetBytes("<doc xml:base=\"http://example.invalid/a/b/c\"><sub xml:base=\"../d/e.xml\" xml:id=\"i1\">v</sub></doc>")];

        // --- XMLDSig / XSW Security Invariant Regressions ---
        for (byte m = 0; m <= 9; m++)
        {
            yield return ["xsw", $"xsw_mutation_mode_{m}", (byte)0x00, (byte)4, m, (byte)(m & 1),
                Encoding.UTF8.GetBytes("<forged/>")];
        }

        // --- SOAP 1.1/1.2, WS-Security 1.1.1 & IHE XUA SAML 2.0 Regressions ---
        for (byte m = 0; m <= 11; m++)
        {
            yield return ["soap", $"soap_security_mutation_{m}", (byte)0x01, (byte)4, m, (byte)0,
                Encoding.UTF8.GetBytes("<!DOCTYPE s:Envelope><s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\"><s:Body/></s:Envelope>")];
        }

        // --- XML <-> JSON & FHIR R4 Regressions ---
        yield return ["json", "convention_xml_to_json_1byte", (byte)0x02, (byte)1, (byte)0, (byte)0,
            Encoding.UTF8.GetBytes("<root id=\"1\"><item>a</item><item>b</item></root>")];
        yield return ["json", "convention_json_to_xml_malformed", (byte)0x06, (byte)1, (byte)0, (byte)0,
            Encoding.UTF8.GetBytes("{\"root\":{\"@id\":null,\"#text\":{\"bad\":1}}}")];
        yield return ["json", "fhir_xml_malformed_root", (byte)0x02, (byte)1, (byte)1, (byte)0,
            Encoding.UTF8.GetBytes("<Patient xmlns=\"http://hl7.org/fhir\"><id value=\"1\"/></Patient>")];
        yield return ["json", "fhir_xml_malformed_numeric_nan", (byte)0x02, (byte)1, (byte)1, (byte)0,
            Encoding.UTF8.GetBytes("<Location xmlns=\"http://hl7.org/fhir\"><position><longitude value=\"NaN\"/></position></Location>")];
        yield return ["json", "fhir_json_truncated_bundle", (byte)0x06, (byte)1, (byte)1, (byte)0,
            Encoding.UTF8.GetBytes("{\"resourceType\":\"Bundle\",\"type\":\"searchset\",\"entry\":[{\"resource\":{\"resourceType\":\"Organization\"")];
        yield return ["json", "schema_json_to_xml_1byte", (byte)0x06, (byte)1, (byte)2, (byte)0,
            Encoding.UTF8.GetBytes("{\"Name\":\"ok\",\"Count\":42,\"Active\":true,\"Amount\":1.25,\"Tags\":[\"a\",\"b\"]}")];
    }

    [Theory]
    [MemberData(nameof(EmbeddedRegressionArtifacts))]
    public void EmbeddedArtifact_SatisfiesSecurityAndParsingOracles(
        string target,
        string name,
        byte flags,
        byte chunkHint,
        byte mutationSelector,
        byte secondarySelector,
        byte[] payload)
    {
        _ = name;
        byte[] framed = FuzzInput.Frame(flags, chunkHint, mutationSelector, secondarySelector, payload);
        FuzzTargetRunner.Run(target, framed);
    }

    [Theory]
    [InlineData("reader", "corpus_xml")]
    [InlineData("pipe", "corpus_xml")]
    [InlineData("c14n", "corpus_xml")]
    [InlineData("xsw", "corpus_xml")]
    [InlineData("soap", "corpus_soap")]
    [InlineData("json", "corpus_json")]
    [InlineData("serializer", "corpus_serializer")]
    [InlineData("schema", "corpus_schema")]
    [InlineData("container", "corpus_container")]
    [InlineData("encoding", "corpus_encoding")]
    public void CheckedInSeedCorpus_ReplaysCleanly(string target, string corpusFolder)
    {
        string corpusDir = LocateCorpusDirectory(corpusFolder);
        string[] files = Directory.EnumerateFiles(corpusDir)
            .Where(static f => !f.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
            .OrderBy(static f => f, StringComparer.Ordinal)
            .ToArray();

        Assert.NotEmpty(files);
        foreach (string file in files)
        {
            byte[] data = File.ReadAllBytes(file);
            FuzzTargetRunner.Run(target, data);
        }
    }

    internal static string LocateCorpusDirectory(string corpusFolder)
    {
        string? dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            string candidate = Path.Combine(dir, "tools", "CoreXml.Fuzzing", "corpora", corpusFolder);
            if (Directory.Exists(candidate))
                return candidate;
            dir = Directory.GetParent(dir)?.FullName;
        }

        throw new DirectoryNotFoundException($"Could not locate seed corpus directory 'tools/CoreXml.Fuzzing/corpora/{corpusFolder}'.");
    }
}
