using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Xunit;
using Xunit.Abstractions;
using XmlConformance;
using static SystemTextXml.Tests.CorpusEditionAuditTests;
using static SystemTextXml.Tests.ProductionDtdCorpusAudit;

namespace SystemTextXml.Tests;

// Finite native comparison, not a production validator or XML certification.
// Authentication, counts and Third Form hashes come from the independent Python
// oracle, not the current producer output. Derived controls are audited separately.
public sealed class NativeDtdCorpusAuditTests(ITestOutputHelper output)
{
    private const string ArchiveHash = "f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb";
    private static readonly int[] Errors = [0, 1, 0, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 1, 1, 3, 1, 1, 2, 1, 1, 2, 0, 0, 1, 1, 0, 0, 1, 1, 0, 1];
    private static readonly (string Member, int Bytes, string Sha256)[] Catalogs =
    [
        ("xmlconf/xmlconf.xml", 3505, "a10d3fc409fc0de5ea1758d2e4fe6efcbc51df6d1942c80f299dbbe085b2fd52"),
        ("xmlconf/testcases.dtd", 5834, "744e7883f048444f77a4b2490281a022c3e50106764d2353109bdfdd8847d2fd"),
        ("xmlconf/xmltest/xmltest.xml", 80073, "f4b3f9b7a2200f53a35cf4995da12aa851e196fcd517d90d93ff00480ce89102"),
        ("xmlconf/oasis/oasis.xml", 51553, "9c64aa65bf4a63a19691e9eb0f0536910e8c72c366d72d77113b942574ec7638"),
        ("xmlconf/ibm/ibm_oasis_invalid.xml", 18805, "1ea2a220ad9c1ffdb54bdc95d7857c3f0138d46a9cf1615cd91197f8b036399b"),
        ("xmlconf/ibm/ibm_oasis_valid.xml", 42070, "821680178f03a3e74ca5488a512c5c758e7a74086637fe85d4b58a9461f5183f"),
        ("xmlconf/sun/sun-valid.xml", 6144, "b6cc3e8f8d074b866118fa8ec539f125730ae5a6c577c28ae653421e1f2ca819"),
        ("xmlconf/sun/valid/out/sa01.xml", 156, "2dcda68d49c95653c74161aa6f51a71e1a24f63b99dfd8aef18665e369607bb4"),
        ("xmlconf/xmltest/valid/sa/out/091.xml", 78, "ee16ad8c52f9962cba4e388546d63de7c45c6e79f12aa322b1597544822cb5a9"),
        ("xmlconf/ibm/valid/P54/out/ibm54v01.xml", 660, "1ebe45f5fb5036e72f31ae46d67ca23b4d60c2a4de6b2bfad2b1a8354584a004"),
        ("xmlconf/xmltest/valid/not-sa/out/007.xml", 19, "47a1224f5d7888088f53628f25cccd6256a573b000e4fa78fd89aea6cbe15078"),
        ("xmlconf/xmltest/valid/not-sa/out/005.xml", 19, "47a1224f5d7888088f53628f25cccd6256a573b000e4fa78fd89aea6cbe15078"),
        ("xmlconf/eduni/errata-2e/errata2e.xml", 8543, "e0b9d33d9e7785e905c26f07ebccfc0091d92453528730c25bd9aa58e3c762ee"),
        ("xmlconf/xmltest/valid/sa/out/069.xml", 62, "c1226c652433e38594c91e99c5a6106a7ac9891dbf613bad47c8a1c7c59ba007"),
        ("xmlconf/sun/sun-invalid.xml", 15563, "4aa482d6450add2c8fc9e8dbf7dae7e479894ca02e9c148540e518f4243ef132")
    ];
    private static readonly Dictionary<int, (int Length, string Sha)> Forms = new()
    {
        [0] = (17, "7c3555c6e03c044543f3edef4db41e5e322b18ff1b13dcf6037e751cd38ca7f5"),
        [2] = (20, "592375cafd0333dce30d2590ac50ec5c0c5706ae3faff51449e35d0e0488617c"),
        [8] = (142, "d33762b05aad88ddbaaf484d06deb25975e74f9af19be91fe48b92d7f9049b02"),
        [9] = (126, "04830e20373a9658bdbb0a8c351b19dbcec2150d8d96724fa50b00a9b6b6686d"),
        [10] = (758, "afc9652595b27166c290006baaa61fb1dba1f77db335fa07f1f68d1680609586"),
        [11] = (19, "47a1224f5d7888088f53628f25cccd6256a573b000e4fa78fd89aea6cbe15078"),
        [12] = (19, "47a1224f5d7888088f53628f25cccd6256a573b000e4fa78fd89aea6cbe15078"),
        [22] = (62, "c1226c652433e38594c91e99c5a6106a7ac9891dbf613bad47c8a1c7c59ba007"),
        [23] = (39, "16f7edb164ba2fc480e3fb4874a8facfefe659266865512c767a1eecb7c31c44")
    };

    [CorpusFact, Trait("Category", "Corpus")]
    public void Native_DTD_original_and_paired_reports_preserve_independent_oracle()
    {
        string directory = Path.Combine(CorpusRepository.ReportRoot, $"native-dtd-audit-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory); output.WriteLine($"Native DTD reports: {directory}");
        string archive = CorpusRepository.ArchivePath;
        var pins = DtdValidationOracle.Cases.ToArray(); Assert.Equal(32, pins.Length);
        var auth = Authentication(pins);
        byte[] bytes = ReadBounded(archive, 1574648); Assert.Equal(1574648, bytes.Length); Assert.Equal(ArchiveHash, Hash(bytes));
        using (var zip = new ZipArchive(new MemoryStream(bytes, false), ZipArchiveMode.Read))
        {
            foreach (var pin in Catalogs) CheckMember(pin.Member, pin.Bytes, pin.Sha256);
            foreach (var pin in auth.EnumerateArray()) CheckMember(Get(pin, "Member"), pin.GetProperty("Bytes").GetInt32(), Get(pin, "Sha256"));
            NativeDtdDerivedAudit.AuthenticateSources(zip, pins);
            void CheckMember(string member, int length, string hash)
            { Assert.Single(zip.Entries, e => string.Equals(e.FullName, member, StringComparison.Ordinal)); VerifyMember(zip, member, length, hash); }
        }
        string ordinary = Path.Combine(directory, "validation.json"), paired = Path.Combine(directory, "paired-originals.json");
        int ordinaryExit = DtdValidationComparison.Run(["--validate-dtd", archive, ordinary]);
        using var a = ReadReport(ordinary, 4194304);
        string[] misses = CheckOriginals(a.RootElement, pins, auth, nativeComparison: true);
        NativeDtdDerivedAudit.CheckControls(a.RootElement, pins);
        Assert.Equal(misses.Length == 0 ? 0 : 1, ordinaryExit);
        int pairedExit = DtdValidationComparison.Run(["--validate-dtd", "--paired-originals", archive, paired]);
        using var b = ReadReport(paired, 4194304);
        CheckPaired(b.RootElement, a.RootElement, pins); Assert.Equal(ordinaryExit, pairedExit);
        int metadataRefusals = NativeDtdAuditContractTests.CheckComparisonAndPairedMetadata(a.RootElement, b.RootElement, pins, auth);
        output.WriteLine($"{metadataRefusals} grouped strict metadata mutations rejected.");
        // Agreement alone cannot validate either report. Change report metadata,
        // not any XML inputs: matching request omissions, false Third Form hash,
        // or an unexpected edit to the validating portion must be refused.
        var altered = JsonNode.Parse(a.RootElement.GetRawText())!;
        altered["Results"]![2]!["Requests"] = new JsonArray();
        var matchingPair = JsonNode.Parse(b.RootElement.GetRawText())!;
        matchingPair["Results"]![2]!["Requests"] = new JsonArray();
        matchingPair["Results"]![2]!["NonvalidatingOriginal"]!["Requests"] = new JsonArray();
        CheckPaired(JsonSerializer.SerializeToElement(matchingPair), JsonSerializer.SerializeToElement(altered), pins);
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => CheckOriginals(JsonSerializer.SerializeToElement(altered), pins, auth, true));
        altered = JsonNode.Parse(a.RootElement.GetRawText())!;
        altered["Results"]![0]!["ThirdForm"]!["Sha256"] = new string('0', 64);
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => CheckOriginals(JsonSerializer.SerializeToElement(altered), pins, auth, true));
        var wrongPair = JsonNode.Parse(b.RootElement.GetRawText())!;
        wrongPair["Results"]![0]!["Detail"] = "different report metadata";
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => CheckPaired(JsonSerializer.SerializeToElement(wrongPair), a.RootElement, pins));
        // Metadata-only controls isolate repaired-source receipts, compound
        // diagnostic linkage and actual default provenance from the original result.
        foreach (Action<JsonNode> change in new Action<JsonNode>[]
        {
            r => r["Results"]![16]!["Controls"]!["Repaired"]!["Requests"]![0]!["Sha256"] = pins[16].Dependencies[0].Sha256,
            r => { var error = r["Results"]![18]!["CompoundControls"]!["RootOnly"]!["Observation"]!["Diagnostics"]![0]!;
                error["Position"] = error["Position"]!.GetValue<int>() == 1 ? 2 : 1; },
            r => r["Results"]![19]!["OmittedControl"]!["Observation"]!["DefaultAttribute"]!["IsDefault"] = false
        })
        {
            altered = JsonNode.Parse(a.RootElement.GetRawText())!; change(altered);
            var metadata = JsonSerializer.SerializeToElement(altered); CheckOriginals(metadata, pins, auth, true);
            Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => NativeDtdDerivedAudit.CheckControls(metadata, pins));
        }
        output.WriteLine($"32 original rows, 32 paired syntax observations, 41 derived controls; native misses: {string.Join(", ", misses)}; comparison only.");
    }

    internal static JsonElement Authentication(DtdCasePin[] pins)
    {
        var value = JsonSerializer.SerializeToElement(pins.SelectMany(p => new[] { p.Input }.Concat(p.Dependencies).Select(f => new { Case = p.Id, Member = f.Path, Bytes = f.Length, f.Sha256 })));
        Assert.Equal(40, value.GetArrayLength());
        Assert.Equal("d67491240e7e5c09350f4e546ea8020296a68e0861e6cd9ac7d6abe192eb362b", CanonicalHash(value));
        return value;
    }

    internal static string[] CheckOriginals(JsonElement report, DtdCasePin[] pins, JsonElement authentication, bool nativeComparison)
    {
        Expect(report, "Mode", "finite-pinned-dtd-validation"); Expect(report, "Stage", "complete"); Null(report, "Failure", "FailureClassification");
        Expect(report, "Authenticated", true); Expect(report, "ArchiveSha256", ArchiveHash); Equal(authentication, report.GetProperty("Authentication"));
        NoPairedFields(report);
        var rows = report.GetProperty("Results").EnumerateArray().ToArray(); Assert.Equal(32, rows.Length); Assert.Equal(32, pins.Length);
        // Exact independent original identity/order is bound by Authentication's
        // 40 file-pin signature; errors and rule labels are separately pinned.
        var rules = rows.Skip(17).ToDictionary(r => Get(r, "Id"), r => Get(r, "Rule"), StringComparer.Ordinal);
        Assert.Equal("2866cfb6ca65a5073c32a7096bfa9bb116269b68ce051c642e2419cc84db8788", CanonicalHash(JsonSerializer.SerializeToElement(rules)));
        var misses = new List<string>();
        for (int i = 0; i < rows.Length; i++)
        {
            var row = rows[i]; var pin = pins[i];
            bool miss = nativeComparison && pin.Id is "rmt-e2e-15g" or "rmt-e2e-15h" && string.Equals(Get(row, "Status"), "fail", StringComparison.Ordinal);
            if (miss) misses.Add(pin.Id);
            CheckResult(row, pin.Id, Errors[i] == 0 ? "valid" : "invalid", miss ? 0 : Errors[i], "schema-validity", miss ? "fail" : "pass", nativeComparison);
            Expect(row, "Requests", pin.Dependencies.Select(f => new { Uri = $"https://dtd-fixture-{i}.invalid/{f.Path}", Status = "served-authenticated-bytes", Bytes = f.Length, f.Sha256 }));
            bool hasRepair = Errors[i] != 0 && i != 18;
            if (!hasRepair) Null(row, "Controls"); else Assert.Equal(JsonValueKind.Object, row.GetProperty("Controls").ValueKind);
            // Observation of actual defaulting is not a normative acceptance shortcut.
            object? attribute = i switch
            {
                11 or 12 => new { Name = "a1", Value = "v1", IsDefault = true },
                13 => new { Name = "color", Value = "yellow", IsDefault = true },
                14 => new { Name = "class", Value = "NMTOKEN_with_leading_and_trailing_space", IsDefault = false },
                19 => new { Name = "chapter", Value = "JavaBeans", IsDefault = false },
                30 or 31 => new { Name = "bar", Value = "declared", IsDefault = false },
                _ => null
            };
            if (attribute is not null) Expect(row, "DefaultAttribute", attribute);
            else if (row.TryGetProperty("DefaultAttribute", out var absent)) Assert.Equal(JsonValueKind.Null, absent.ValueKind);
            if (i != 18 && row.TryGetProperty("CompoundControls", out var compound)) Assert.Equal(JsonValueKind.Null, compound.ValueKind);
            if (i != 19 && row.TryGetProperty("OmittedControl", out var omitted)) Assert.Equal(JsonValueKind.Null, omitted.ValueKind);
            CheckThirdForm(row, i);
            if (i == 21)
            {
                string[] messages = row.GetProperty("Diagnostics").EnumerateArray().Select(d => Get(d, "Message")).ToArray();
                Assert.Equal(2, messages.Distinct(StringComparer.Ordinal).Count());
                string[] names = ["raw", "ascii"];
                static bool Names(string message, string name) => Regex.IsMatch(message, "['\"]" + name + "['\"]", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
                foreach (string name in names) Assert.Single(messages, m => Names(m, name));
                Assert.All(messages, m => { Assert.Single(names, n => Names(m, n)); Assert.Contains("notation", m, StringComparison.OrdinalIgnoreCase);
                    Assert.True(m.Contains("undeclared", StringComparison.OrdinalIgnoreCase) || m.Contains("not declared", StringComparison.OrdinalIgnoreCase)); });
            }
        }
        return misses.ToArray();
    }

    internal static void CheckResult(JsonElement row, string id, string expected, int errors, string classification, string status = "pass", bool nativeComparison = false)
    {
        Expect(row, "Id", id); Expect(row, "Expected", expected); Expect(row, "Status", status); Expect(row, "Stage", "complete");
        Expect(row, "Classification", classification); Expect(row, "Eof", true); Expect(row, "ValidityErrors", errors); Expect(row, "Detail", "");
        var diagnostics = row.GetProperty("Diagnostics").EnumerateArray().ToArray(); Assert.Equal(errors, diagnostics.Length);
        foreach (var d in diagnostics)
        {
            Expect(d, "Severity", "Error"); Nonempty(d, "Message"); int line = d.GetProperty("Line").GetInt32(), column = d.GetProperty("Position").GetInt32();
            if (nativeComparison && string.Equals(id, "rmt-e2e-9b", StringComparison.Ordinal) && errors == 1 && line == 0 && column == 0)
                Equal(JsonSerializer.SerializeToElement(new { Severity = "Error", Message = "The default value of 'bar' attribute is invalid according to its datatype.", Line = 0, Position = 0 }), d);
            else Assert.True(line > 0 && column > 0, id);
        }
    }

    internal static void CheckThirdForm(JsonElement row, int ordinal)
    {
        var form = row.GetProperty("ThirdForm"); Fields(form, "Classification", "Detail", "Utf8Base64", "Sha256", "Bytes");
        if (!Forms.TryGetValue(ordinal, out var expected))
        {
            Expect(form, "Classification", "excluded"); Expect(form, "Detail", "Finite authenticated valid originals only; no OUTPUT3 comparison or validity effect.");
            Null(form, "Utf8Base64", "Sha256", "Bytes"); return;
        }
        Expect(form, "Classification", "actual-third-form-utf8"); Expect(form, "Detail", "Bounded finite subset only; not compared to OUTPUT3.");
        byte[] actual = Convert.FromBase64String(Get(form, "Utf8Base64")); Assert.Equal(expected.Length, actual.Length); Assert.Equal(expected.Sha, Hash(actual));
        Expect(form, "Utf8Base64", Convert.ToBase64String(actual)); Expect(form, "Bytes", expected.Length); Expect(form, "Sha256", expected.Sha);
    }

    internal static void CheckPaired(JsonElement paired, JsonElement ordinary, DtdCasePin[] pins)
    {
        Expect(paired, "Mode", "finite-pinned-dtd-validation-paired-originals");
        var a = ordinary.GetProperty("Results").EnumerateArray().ToArray(); var b = paired.GetProperty("Results").EnumerateArray().ToArray(); Assert.Equal(32, a.Length); Assert.Equal(a.Length, b.Length);
        var stripped = new List<JsonElement>();
        for (int i = 0; i < b.Length; i++)
        {
            var syntax = b[i].GetProperty("NonvalidatingOriginal");
            Fields(syntax, "Mode", "Id", "Expected", "Input", "Status", "Stage", "Classification", "Eof", "ValidityErrors", "Diagnostics", "Requests", "DependenciesComplete", "Detail");
            Expect(syntax, "Mode", "native-ValidationType.None-original"); Expect(syntax, "Input", pins[i].Input); Expect(syntax, "DependenciesComplete", true);
            Equal(a[i].GetProperty("Requests"), syntax.GetProperty("Requests"));
            CheckResult(syntax, pins[i].Id, Get(a[i], "Expected"), 0, "nonvalidating-syntax");
            stripped.Add(JsonSerializer.SerializeToElement(b[i].EnumerateObject().Where(p => !string.Equals(p.Name, "NonvalidatingOriginal", StringComparison.Ordinal)).ToDictionary(p => p.Name, p => p.Value, StringComparer.Ordinal)));
        }
        var report = paired.EnumerateObject().ToDictionary(p => p.Name, p => p.Value, StringComparer.Ordinal); report["Mode"] = JsonSerializer.SerializeToElement("finite-pinned-dtd-validation"); report["Results"] = JsonSerializer.SerializeToElement(stripped);
        Equal(ordinary, JsonSerializer.SerializeToElement(report));
    }

    private static void NoPairedFields(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in value.EnumerateObject()) { Assert.NotEqual("NonvalidatingOriginal", p.Name, StringComparer.Ordinal); NoPairedFields(p.Value); }
        }
        else if (value.ValueKind == JsonValueKind.Array) foreach (var child in value.EnumerateArray()) NoPairedFields(child);
    }
}
