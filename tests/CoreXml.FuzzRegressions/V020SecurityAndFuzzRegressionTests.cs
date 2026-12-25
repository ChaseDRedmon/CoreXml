using System.Text;
using CoreXml.Fuzzing;
using Xunit;

namespace CoreXml.FuzzRegressions;

/// <summary>
/// Deterministic 0.2.0 security, serializer, schema/RelaxNG/XPath2, container/MTOM/OPC ZIP,
/// and encoding/temporal fuzz regressions plus bounded fixed-seed mutation sweeps.
/// </summary>
public sealed class V020SecurityAndFuzzRegressionTests
{
    public static IEnumerable<object[]> AdversarialPayloads()
    {
        static byte[] Utf8(string s) => Encoding.UTF8.GetBytes(s);

        // Encoding & BOM collision / overlong UTF-8 / XML 1.1 NCRs
        yield return ["encoding", "utf32_le_bom_collision", (byte)0x02, (byte)1, (byte)0, (byte)0,
            new byte[] { 0xFF, 0xFE, 0x00, 0x00, (byte)'<', 0, 0, 0, (byte)'r', 0, 0, 0, (byte)'/', 0, 0, 0, (byte)'>', 0, 0, 0 }];
        yield return ["encoding", "double_utf8_bom", (byte)0x02, (byte)1, (byte)0, (byte)0,
            (byte[])[0xEF, 0xBB, 0xBF, 0xEF, 0xBB, 0xBF, .. Utf8("<r/>")]];
        yield return ["encoding", "overlong_lt_c0_bc", (byte)0x00, (byte)1, (byte)0, (byte)0,
            new byte[] { 0xC0, 0xBC, (byte)'r', (byte)'/', (byte)'>' }];
        yield return ["encoding", "temporal_24h_subtick_nonzero", (byte)0x00, (byte)2, (byte)3, (byte)0,
            Utf8("2026-06-15T24:00:00.00000001Z")];
        yield return ["encoding", "temporal_year9999_offset_overflow", (byte)0x00, (byte)2, (byte)3, (byte)0,
            Utf8("9999-12-31T23:59:59-01:00")];
        yield return ["encoding", "temporal_year0001_offset_underflow", (byte)0x00, (byte)2, (byte)3, (byte)0,
            Utf8("0001-01-01T00:00:00+01:00")];
        yield return ["encoding", "dash_invalid_p2w1d", (byte)0x00, (byte)2, (byte)3, (byte)0,
            Utf8("P2W1D")];
        yield return ["encoding", "xml11_nul_ncr", (byte)0x04, (byte)1, (byte)0, (byte)0,
            Utf8("<?xml version=\"1.1\"?><r>&#x0;</r>")];

        // Serializer: xsi:nil with child/CDATA, cyclic z:Id/z:Ref, unknown xsi:type, wide flags enum
        yield return ["serializer", "xsi_nil_with_child_element", (byte)0x02, (byte)1, (byte)0, (byte)0,
            Utf8("<FuzzComplex xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"><Name xsi:nil=\"true\"><bad/></Name></FuzzComplex>")];
        yield return ["serializer", "xsi_nil_with_cdata", (byte)0x02, (byte)1, (byte)0, (byte)0,
            Utf8("<FuzzComplex xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"><Name xsi:nil=\"true\"><![CDATA[smuggled]]></Name></FuzzComplex>")];
        yield return ["serializer", "datacontract_cyclic_zref", (byte)0x02, (byte)2, (byte)1, (byte)0,
            Utf8("<FuzzDc xmlns=\"urn:fuzz:dc\" xmlns:z=\"http://schemas.microsoft.com/2003/10/Serialization/\" z:Id=\"i1\"><Label>a</Label><Next z:Ref=\"i1\"/></FuzzDc>")];
        yield return ["serializer", "datacontract_unallowlisted_xsitype", (byte)0x00, (byte)3, (byte)1, (byte)0,
            Utf8("<FuzzDc xmlns=\"urn:fuzz:dc\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:type=\"System.Object\"><Label>x</Label></FuzzDc>")];
        yield return ["serializer", "flags_enum_high_bit_roundtrip", (byte)0x00, (byte)4, (byte)3, (byte)0,
            Utf8("<FuzzComplex id=\"9\"><Permissions>Read HighBit</Permissions></FuzzComplex>")];

        // Schema / RelaxNG / XPath2 budgets, temporal edge cases, regex quantifiers
        yield return ["schema", "xsd_duration_indeterminate_and_deep", (byte)0x02, (byte)1, (byte)0, (byte)0,
            Utf8("<doc><span>P1Y</span><span>P365D</span><when>2026-06-15T24:00:00Z</when></doc>")];
        yield return ["schema", "xsd_huge_quantifier_compile", (byte)0x00, (byte)4, (byte)0, (byte)0,
            Utf8("<xs:schema xmlns:xs=\"http://www.w3.org/2001/XMLSchema\"><xs:element name=\"r\"><xs:simpleType><xs:restriction base=\"xs:string\"><xs:pattern value=\"a{1,999999}\"/></xs:restriction></xs:simpleType></xs:element></xs:schema>")];
        yield return ["schema", "rng_deep_nesting", (byte)0x00, (byte)2, (byte)1, (byte)0,
            Utf8(string.Concat(Enumerable.Repeat("<a>", 80)) + string.Concat(Enumerable.Repeat("</a>", 80)))];
        yield return ["schema", "rng_bare_undefined_define_ref", (byte)0x00, (byte)4, (byte)1, (byte)0,
            Utf8("t")];
        yield return ["schema", "xpath2_step_budget_exhaustion", (byte)0x00, (byte)4, (byte)2, (byte)0,
            Utf8("//*//*//*//*//*//*//*//*")];
        yield return ["schema", "xpath2_duration_decimal_rollover", (byte)0x00, (byte)4, (byte)2, (byte)0,
            Utf8("xs:dateTime('2026-06-15T23:59:59.999999999999999Z') + xs:dayTimeDuration('PT0.000000000000001S')")];

        // Containers: truncated ZIP LFH, bad central dir signature, malformed MTOM boundary & preamble overflow
        yield return ["container", "zip_corrupt_lfh_and_cd", (byte)0x00, (byte)4, (byte)2, (byte)0,
            new byte[] { 0x50, 0x4B, 0x03, 0x04, 0x14, 0x00, 0x00, 0x00, 0x08, 0x00, 0x00, 0x00, 0x50, 0x4B, 0x01, 0x02, 0x00, 0x00 }];
        yield return ["container", "mtom_malformed_boundary_no_close", (byte)0x02, (byte)1, (byte)1, (byte)0,
            Utf8("--fuzz-boundary-020\r\nContent-Type: application/xop+xml\r\nContent-ID: <root@corexml.invalid>\r\n\r\n<root/>")];
        yield return ["container", "multipart_header_injection", (byte)0x00, (byte)1, (byte)0, (byte)0,
            Utf8("--fuzz-boundary-020\r\nX-A: 1\r\nX-A: 2\r\n" + new string('B', 5000) + "\r\n\r\nbody\r\n--fuzz-boundary-020--")];
    }

    [Theory]
    [MemberData(nameof(AdversarialPayloads))]
    public void AdversarialPayload_SatisfiesSecurityAndParsingOracles(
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
    public void DeterministicMutationSweep_ZeroFindings(string target, string corpusFolder)
    {
        string corpusDir = FuzzArtifactRegressionTests.LocateCorpusDirectory(corpusFolder);
        string crashDir = Path.Combine(Path.GetTempPath(), $"corexml-fuzz-reg-{target}-{Guid.NewGuid():N}");
        try
        {
            InProcessFuzzer.FuzzSummary summary = InProcessFuzzer.Run(
                target,
                corpusDir,
                TimeSpan.FromMilliseconds(150),
                crashDir,
                seed: 20260200);

            Assert.True(summary.Executions > 0);
            Assert.True(
                summary.UniqueFindings == 0,
                $"Mutation sweep for target '{target}' produced {summary.UniqueFindings} finding(s): {string.Join(", ", summary.CrashFiles)}");
        }
        finally
        {
            if (Directory.Exists(crashDir))
                Directory.Delete(crashDir, recursive: true);
        }
    }
}
