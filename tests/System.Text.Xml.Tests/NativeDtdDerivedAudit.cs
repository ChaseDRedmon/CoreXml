using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;
using XmlConformance;
using static SystemTextXml.Tests.CorpusEditionAuditTests;
using static SystemTextXml.Tests.ProductionDtdCorpusAudit;
using static SystemTextXml.Tests.NativeDtdCorpusAuditTests;

namespace SystemTextXml.Tests;

// The historical independent verifier's exact existing control identities.
// Source transformations below are only in-memory hash oracles for the already
// approved finite repairs; never write or submit another parser input.
internal static class NativeDtdDerivedAudit
{
    private static readonly Dictionary<int, (string Target, string Replacement, string Hash)> Repairs = new()
    {
        [1] = ("att=\"\"", "att=\"token\"", "19a5e70db8020198da7b0be2882eda285e0d8a57c99ee6371eadc4e45ff9d579"),
        [3] = ("<root idref=\"d36d\">", "<root id=\"d36d\" idref=\"d36d\">", "525710673d6d002cb04bed2050f517404a21196097017f6698ad0183db41c6cf"),
        [4] = ("<root idrefs=\"d36 ee38\">", "<root id=\"ee38\" idrefs=\"d36 ee38\">", "77dbfa6e1a4b9ae55a416dfd56883231a77069c855d1c372796dff9042e36426"),
        [5] = ("UniqueName = \"@c999\"", "UniqueName = \"Ac999\"", "d5169ef34ded5ec528cbb9b9576d9b9c4d9ca175f4db439bc60ca9592cdf02fd"),
        [6] = ("<b attr = \"Ac999\">", "<b attr = \"BC999\">", "1369b317405ae4ae329d747deb0c8167db189b582b03c69a65a7ff29b8cef38e"),
        [13] = ("<animal/>", "<animal color=\"yellow\"/>", "2efaa789fec3c848a70b3bc596644815dc35f73a6287db387d0c85db7e8b8e40"),
        [14] = ("class=\"   NMTOKEN_with_leading_and_trailing_space\t \"", "class=\"NMTOKEN_with_leading_and_trailing_space\"", "bf91c1f16c19996489649da304a4844c45c7fc1e4753ce5d4727129fc784fca7"),
        [15] = ("</a> <b/>\r\n<c/>\r\n\r\n</animal>", "</a><b/><c/></animal>", "e2b034fda7aa64e810445050cad6bbbb4a8cf1fa0333506aba005925eec4f020"),
        [16] = ("<!ENTITY % choice1 \"(a|b\">\r\n<!ENTITY % choice2 \"|c)\">", "<!ENTITY % choice1 \"(a|b|c)\">\r\n<!ENTITY % choice2 \"\">", "4315834c2623bb4b216d5ab58854a41d476e4c73995c02607d1a182562b4bd85"),
        [17] = ("#FIXED \"x23\"", "#IMPLIED", "a5d61daf084ef3c7443217adbcc6491332bbf47f85d7519eae9cebe9bd0a09f0"),
        [19] = ("<one chapter=\"JavaBeans\">", "<one chapter=\"Introduction\">", "f7f50417d64bd4c474bbf93e40c1db5777e7a0fbb80b8c0de27d6714308be9b1"),
        [20] = ("<blob content-encoding = \"raw\">", "<blob content-encoding = \"base64\">", "33b6dc6ed16a3be4f3dbf6d4123de32b61788e70db6718c3be4ab6e2aadd3c80"),
        [21] = (" <!ATTLIST blob", " <!NOTATION raw SYSTEM \"raw\">\r\n <!NOTATION ascii SYSTEM \"ascii\">\r\n <!ATTLIST blob", "a10def18e01cc6ad62820f5d3727dd15b26d66e1f91890c1d850d55ec7f12be6"),
        [24] = ("(one|one)", "(one)", "8ac1c50298328a403e2c7457fbd18905682fcef7eb9bc657775e74b18c7d27ea"),
        [25] = ("(one|one)", "(one)", "d8a0305709aefde0fafad1ebf4c107abf91d0da0f5a9370ae0b310fa0eadcf0f"),
        [28] = ("&#32;", " ", "83801d4fe936233e72a6ce4c47452dd8fc9b46fea4399bf1e68c754c7530f52b"),
        [29] = ("&#38;#32;", "&#32;", "2d257b9c68b70e2d0447b6a3890ed034b8036da9f86e7d2cef7f6884d57b0d1e"),
        [31] = ("ENTITY \"7\"", "ENTITY \"undeclared\"", "9d506f065f8d84998201c4d1e0b0c22e85e0815bdfe352bf8c72bf540b85e7d3")
    };
    private static readonly Dictionary<string, (int Bytes, string Hash)> Compound = new(StringComparer.Ordinal)
    {
        ["Syntax"] = (150, "dd0762f3dfc0be4c98368cdd5a5b3ad00b8bbfafe75ebd3238f9bdac9247527d"),
        ["DefaultOnly"] = (153, "1f2b08009a10393240f09647e3a42ce378b0b43826ab36ce9ad203d775e101f4"),
        ["RootOnly"] = (174, "fdbb1bad54c0cb533fe1d36bd0eaa9b368028f2c6912ee6c46e98cf4cd2aec0f"),
        ["Both"] = (177, "f200f5644963565590556836827d0408ee0555201e52ba1b24ca732be5fc6b81")
    };
    private static readonly (int Bytes, string Hash) Omitted = (423, "cfc4f8e417b93c554f40906259b595b37f83e6d25d14a02983d45b8d7171e7e1");

    internal static void AuthenticateSources(ZipArchive archive, DtdCasePin[] pins)
    {
        // Latin-1 is a reversible byte projection; no decoding/normalization of
        // original XML. The archive and every member have already been pinned.
        string Read(string member)
        {
            var entry = Assert.Single(archive.Entries, e => string.Equals(e.FullName, member, StringComparison.Ordinal));
            Assert.InRange(entry.Length, 0, 4194304);
            using var stream = entry.Open(); var bytes = new byte[checked((int)entry.Length)]; stream.ReadExactly(bytes); Assert.Equal(-1, stream.ReadByte());
            return Encoding.Latin1.GetString(bytes);
        }
        foreach (var (ordinal, repair) in Repairs)
        {
            string member = ordinal == 16 ? Assert.Single(pins[ordinal].Dependencies).Path : pins[ordinal].Input.Path;
            string original = Read(member); string repaired = ReplaceOnce(original, repair.Target, repair.Replacement);
            Assert.Equal(repair.Hash, Hash(Encoding.Latin1.GetBytes(repaired)));
            // Independently retained byte/length and unchanged-source assertions
            // from the former standalone metadata selftests.
            if (ordinal is 13 or 14 or 15) Assert.Contains(ordinal == 15 ? "standalone='yes'" : "standalone=\"yes\"", repaired, StringComparison.Ordinal);
            if (ordinal == 15)
            {
                Assert.Contains("<a>This is a \r\n\r\nyellow tiger</a>", repaired, StringComparison.Ordinal);
                Assert.Contains("xml:space (default|preserve) 'preserve'", repaired, StringComparison.Ordinal);
            }
            if (ordinal == 16) Assert.Contains("<!ELEMENT child1 %choice1;%choice2; >", repaired, StringComparison.Ordinal);
            if (ordinal == 17)
            {
                Assert.Equal(178, repaired.Length); Assert.Contains("<!ELEMENT root ANY>", repaired, StringComparison.Ordinal);
                Assert.Contains("id2\tID\t#IMPLIED", repaired, StringComparison.Ordinal); Assert.EndsWith("<root/>\n\n\n", repaired, StringComparison.Ordinal);
            }
            if (ordinal == 19)
            {
                Assert.Equal(446, repaired.Length);
                string omitted = ReplaceOnce(original, repair.Target, "<one>"); CheckPin(omitted, Omitted);
                foreach (var (variant, replacement) in new[] { (repaired, repair.Replacement), (omitted, "<one>") })
                {
                    Assert.Contains("<!ATTLIST one chapter CDATA #FIXED \"Introduction\">", variant, StringComparison.Ordinal);
                    Assert.Equal(original, ReplaceOnce(variant, replacement, repair.Target));
                }
            }
            int? derivedLength = ordinal switch { 20 => 563, 21 => 613, 24 => 80, 25 => 133, 28 => 66, 29 => 96, 31 => 193, _ => null };
            if (derivedLength is int length) Assert.Equal(length, repaired.Length);
            if (ordinal == 21)
            {
                Assert.Contains("<blob content-encoding = \"raw\">", repaired, StringComparison.Ordinal);
                Assert.Contains("(base64|uuencode|raw|ascii)", repaired, StringComparison.Ordinal);
            }
            if (ordinal is 29 or 31)
            {
                string other = Read(pins[ordinal == 29 ? 27 : 30].Input.Path);
                Assert.NotEqual(original, other, StringComparer.Ordinal); Assert.Equal(other, repaired);
            }
        }
        // Independent digest of the ten transcribed original byte literals from
        // the old selftest (not derived from the producer's observed results).
        var transcribed = pins.Skip(22).Select(p => { byte[] bytes = Encoding.Latin1.GetBytes(Read(p.Input.Path)); return new { p.Id, Length = bytes.Length, Sha256 = Hash(bytes) }; });
        Assert.Equal("5fdfe026e47e7bc4e22c4cd2a85c715cbea9d13a550018b1e49e21dacf88430c", CanonicalHash(JsonSerializer.SerializeToElement(transcribed)));
        // Real authenticated historical OUTPUT is not Third Form. These raw
        // bytes are report metadata only, never passed to an XML parser here.
        foreach (var (ordinal, member) in new[] { (8, "xmlconf/sun/valid/out/sa01.xml"), (9, "xmlconf/xmltest/valid/sa/out/091.xml"), (10, "xmlconf/ibm/valid/P54/out/ibm54v01.xml") })
        {
            byte[] wire = Encoding.Latin1.GetBytes(Read(member));
            var form = JsonSerializer.SerializeToElement(new { ThirdForm = new { Classification = "actual-third-form-utf8", Detail = "Bounded finite subset only; not compared to OUTPUT3.", Utf8Base64 = Convert.ToBase64String(wire), Sha256 = Hash(wire), Bytes = wire.Length } });
            NativeDtdAuditContractTests.Reject(() => CheckThirdForm(form, ordinal));
        }
        string compound = Read(pins[18].Input.Path);
        Assert.DoesNotContain("<!ELEMENT root", compound, StringComparison.Ordinal);
        string rootOnly = ReplaceOnce(compound, "<!DOCTYPE root [\n", "<!DOCTYPE root [\n    <!ELEMENT root ANY>\n");
        CheckPin(compound, Compound["Syntax"]);
        CheckPin(ReplaceOnce(compound, "\"x23\"", "#IMPLIED"), Compound["DefaultOnly"]);
        CheckPin(rootOnly, Compound["RootOnly"]);
        CheckPin(ReplaceOnce(rootOnly, "\"x23\"", "#IMPLIED"), Compound["Both"]);

        // Exact old catalog entries, not producer-generated expectations or
        // inferred native verdicts. Whole catalog hashes were verified first.
        string xmltest = Read("xmlconf/xmltest/xmltest.xml");
        Unique(xmltest, "<TEST TYPE=\"valid\" ENTITIES=\"none\" ID=\"valid-sa-091\"\n\tURI=\"valid/sa/091.xml\" SECTIONS=\"3.3.1\"\n\tOUTPUT=\"valid/sa/out/091.xml\">");
        Unique(xmltest, "<TEST TYPE=\"valid\" ENTITIES=\"none\" ID=\"valid-sa-069\"\n\tURI=\"valid/sa/069.xml\" SECTIONS=\"4.7\"\n\tOUTPUT=\"valid/sa/out/069.xml\">");
        foreach (var (number, section) in new[] { ("007", "3.3 [52]"), ("005", "4.1 [69]") })
            Unique(xmltest, $"<TEST TYPE=\"valid\" ENTITIES=\"both\" ID=\"valid-not-sa-{number}\"\n\tURI=\"valid/not-sa/{number}.xml\" SECTIONS=\"{section}\"\n\tOUTPUT=\"valid/not-sa/out/{number}.xml\">");
        string sunInvalid = Read("xmlconf/sun/sun-invalid.xml");
        foreach (string id in new[] { "id08", "id09", "id05", "id04" })
            Unique(sunInvalid, $"<TEST URI=\"invalid/{id}.xml\" ID=\"{id}\" SECTIONS=\"3.3.1\" TYPE=\"invalid\">");
        string defaults = Read("xmlconf/testcases.dtd");
        Assert.Contains("ENTITIES    \t(both|none|parameter|general)   \"none\"", defaults, StringComparison.Ordinal);
        Assert.Contains("\"XML1.0\"", defaults, StringComparison.Ordinal);
        Unique(Read("xmlconf/sun/sun-valid.xml"), "<TEST URI=\"valid/sa01.xml\" ID=\"sa01\" TYPE=\"valid\" SECTIONS=\"2.9 [32]\"\n\tOUTPUT=\"valid/out/sa01.xml\">");
        string ibmValid = Read("xmlconf/ibm/ibm_oasis_valid.xml"), ibmInvalid = Read("xmlconf/ibm/ibm_oasis_invalid.xml");
        foreach (int ordinal in new[] { 5, 6, 7 })
        {
            var pin = pins[ordinal]; string kind = ordinal == 7 ? "valid" : "invalid";
            Unique(ordinal == 7 ? ibmValid : ibmInvalid, $"<TEST URI=\"{pin.Input.Path["xmlconf/ibm/".Length..]}\" TYPE=\"{kind}\" ID=\"{pin.Id}\" ENTITIES=\"none\" SECTIONS=\"3.3.1\" OUTPUT=\"{kind}/P56/out/{Path.GetFileName(pin.Input.Path)}\">");
        }
        Unique(ibmValid, "<TEST URI=\"valid/P54/ibm54v01.xml\" TYPE=\"valid\" ID=\"ibm-valid-P54-ibm54v01.xml\" ENTITIES=\"none\" SECTIONS=\"3.3.1\">");
        foreach (string number in new[] { "01", "03", "04" })
            Unique(ibmInvalid, $"<TEST URI=\"invalid/P32/ibm32i{number}.xml\" TYPE=\"invalid\" ID=\"ibm-invalid-P32-ibm32i{number}.xml\" ENTITIES=\"parameter\" SECTIONS=\"2.9\" OUTPUT=\"invalid/P32/out/ibm32i{number}.xml\">");
        Unique(ibmInvalid, "<TEST URI=\"invalid/P49/ibm49i01.xml\" TYPE=\"invalid\" ID=\"ibm-invalid-P49-ibm49i01.xml\" ENTITIES=\"parameter\" SECTIONS=\"3.2.1\" OUTPUT=\"invalid/P49/out/ibm49i01.xml\">");
        Unique(ibmInvalid, "<TEST URI=\"invalid/P60/ibm60i02.xml\" TYPE=\"invalid\" ID=\"ibm-invalid-P60-ibm60i02.xml\" ENTITIES=\"none\" SECTIONS=\"3.3.2\" OUTPUT=\"invalid/P60/out/ibm60i02.xml\">");
        foreach (string number in new[] { "01", "02" })
            Unique(ibmInvalid, $"<TEST URI=\"invalid/P58/ibm58i{number}.xml\" TYPE=\"invalid\" ID=\"ibm-invalid-P58-ibm58i{number}.xml\" ENTITIES=\"none\" SECTIONS=\"3.3.1\" OUTPUT=\"invalid/P58/out/ibm58i{number}.xml\">");
        string errata = Read("xmlconf/eduni/errata-2e/errata2e.xml");
        for (int i = 23; i < pins.Length; i++)
        {
            string suffix = Path.GetFileName(pins[i].Input.Path); string section = Regex.Match(suffix, "^E[0-9]+", RegexOptions.None, TimeSpan.FromSeconds(1)).Value;
            Unique(errata, $"<TEST RECOMMENDATION=\"XML1.0-errata2e\" SECTIONS=\"{section}\" URI=\"{suffix}\" ID=\"{pins[i].Id}\" TYPE=\"{(Repairs.ContainsKey(i) ? "invalid" : "valid")}\">");
        }
    }

    private static void Unique(string source, string value)
    {
        int first = source.IndexOf(value, StringComparison.Ordinal); Assert.True(first >= 0, value);
        Assert.Equal(first, source.LastIndexOf(value, StringComparison.Ordinal));
    }
    private static string ReplaceOnce(string source, string target, string replacement)
    { Unique(source, target); return source.Replace(target, replacement, StringComparison.Ordinal); }
    private static void CheckPin(string value, (int Bytes, string Hash) pin)
    { byte[] bytes = Encoding.Latin1.GetBytes(value); Assert.Equal(pin.Bytes, bytes.Length); Assert.Equal(pin.Hash, Hash(bytes)); }

    internal static void CheckControls(JsonElement report, DtdCasePin[] pins)
    {
        var rows = report.GetProperty("Results").EnumerateArray().ToArray(); Assert.Equal(32, rows.Length);
        foreach (var (i, repair) in Repairs)
        {
            var row = rows[i]; var controls = row.GetProperty("Controls");
            Fields(controls, i == 16 ? ["Repair", "RepairedSha256", "Syntax", "Repaired", "RepairedMember"] : ["Repair", "RepairedSha256", "Syntax", "Repaired"]);
            Expect(controls, "Repair", $"Only {repair.Target} -> {repair.Replacement}; derived bytes, not a corpus member");
            Expect(controls, "RepairedSha256", repair.Hash);
            var syntax = controls.GetProperty("Syntax"); var repaired = controls.GetProperty("Repaired");
            CheckWitness(syntax, row, "valid", 0, "nonvalidating-syntax", i >= 17);
            CheckWitness(repaired, row, "valid", 0, "schema-validity", i >= 17);
            if (i == 16)
            {
                var dep = Assert.Single(pins[i].Dependencies); Expect(controls, "RepairedMember", dep.Path);
                Equal(row.GetProperty("Requests"), syntax.GetProperty("Requests"));
                Expect(repaired, "Requests", new[] { new { Uri = $"https://dtd-fixture-16.invalid/{dep.Path}", Status = "served-derived-repair-bytes", Bytes = 241, Sha256 = repair.Hash } });
            }
            else
            {
                Equal(row.GetProperty("Requests"), syntax.GetProperty("Requests")); Equal(row.GetProperty("Requests"), repaired.GetProperty("Requests"));
            }
            CheckAttribute(syntax, i == 19 ? new { Name = "chapter", Value = "JavaBeans", IsDefault = false } : null);
            object? attribute = i switch
            {
                13 => new { Name = "color", Value = "yellow", IsDefault = false },
                14 => new { Name = "class", Value = "NMTOKEN_with_leading_and_trailing_space", IsDefault = false },
                19 => new { Name = "chapter", Value = "Introduction", IsDefault = false },
                31 => new { Name = "bar", Value = "declared", IsDefault = false },
                _ => null
            };
            CheckAttribute(repaired, attribute);
        }
        var id04 = rows[18]; var compound = id04.GetProperty("CompoundControls"); Fields(compound, Compound.Keys.ToArray());
        foreach (var (name, pin) in Compound)
        {
            var proof = compound.GetProperty(name); CheckProof(proof, pin);
            int errors = name is "DefaultOnly" or "RootOnly" ? 1 : 0;
            var observation = proof.GetProperty("Observation"); CheckWitness(observation, id04, errors == 0 ? "valid" : "invalid", errors, string.Equals(name, "Syntax", StringComparison.Ordinal) ? "nonvalidating-syntax" : "schema-validity", true);
            Expect(observation, "Requests", Array.Empty<object>()); CheckAttribute(observation, null);
        }
        var idError = Assert.Single(compound.GetProperty("RootOnly").GetProperty("Observation").GetProperty("Diagnostics").EnumerateArray());
        var rootError = Assert.Single(compound.GetProperty("DefaultOnly").GetProperty("Observation").GetProperty("Diagnostics").EnumerateArray());
        Expect(idError, "Line", 4); Expect(rootError, "Line", 11); Assert.NotEqual(Get(idError, "Message"), Get(rootError, "Message"), StringComparer.Ordinal);
        var shifted = idError.EnumerateObject().ToDictionary(p => p.Name, p => p.Value, StringComparer.Ordinal); shifted["Line"] = JsonSerializer.SerializeToElement(3);
        var diagnostics = id04.GetProperty("Diagnostics").EnumerateArray().ToArray();
        Assert.Contains(diagnostics, d => Equivalent(d, rootError)); Assert.Contains(diagnostics, d => Equivalent(d, JsonSerializer.SerializeToElement(shifted)));

        var fixedRow = rows[19]; var omitted = fixedRow.GetProperty("OmittedControl"); CheckProof(omitted, Omitted);
        var witness = omitted.GetProperty("Observation"); CheckWitness(witness, fixedRow, "valid", 0, "schema-validity", true);
        Expect(witness, "Requests", Array.Empty<object>()); CheckAttribute(witness, new { Name = "chapter", Value = "Introduction", IsDefault = true });
    }

    private static void CheckProof(JsonElement proof, (int Bytes, string Hash) pin)
    { Fields(proof, "Sha256", "Bytes", "Observation"); Expect(proof, "Sha256", pin.Hash); Expect(proof, "Bytes", pin.Bytes); }
    private static void CheckWitness(JsonElement witness, JsonElement row, string expected, int errors, string classification, bool checkRule)
    {
        CheckResult(witness, Get(row, "Id"), expected, errors, classification);
        if (checkRule) Expect(witness, "Rule", Get(row, "Rule"));
        Null(witness, "Controls"); OptionalNull(witness, "CompoundControls"); OptionalNull(witness, "OmittedControl"); CheckThirdForm(witness, -1);
    }
    private static void CheckAttribute(JsonElement witness, object? attribute)
    { if (attribute is null) OptionalNull(witness, "DefaultAttribute"); else Expect(witness, "DefaultAttribute", attribute); }
    private static void OptionalNull(JsonElement witness, string field)
    { if (witness.TryGetProperty(field, out var value)) Assert.Equal(JsonValueKind.Null, value.ValueKind); }
}
