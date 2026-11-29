using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Experimental.Reader;
using System.Xml;
using System.Xml.Schema;

namespace XmlConformance;

// Tool-only finite pinned-fixture reports; the explicit production mode calls the public validator.
internal static class DtdValidationComparison
{
    private const string ArchiveHash = "f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb";
    private const int FileLimit = 4 * 1024 * 1024, TotalLimit = 32 * 1024 * 1024;
    private const int CaseLimit = 32, DependencyLimit = 128, RequestLimit = 64;
    private const int DocumentLimit = 4 * 1024 * 1024, EntityLimit = 1024 * 1024;
    private const int DepthLimit = 128, DiagnosticLimit = 16, TextLimit = 512, OutputLimit = 4 * 1024 * 1024;
    private sealed class PolicyError(string message) : IOException(message) { }
    internal sealed record Request(string Uri, string Status, int Bytes, string? Sha256);
    private sealed record Diagnostic(string Severity, string Message, int Line, int Position);
    private sealed record Result(string Id, string Expected, string Rule, string Status, string Stage,
        string Classification, bool Eof, int ValidityErrors, IReadOnlyList<Diagnostic> Diagnostics,
        IReadOnlyList<Request> Requests, string Detail, DerivedControls? Controls = null,
        ThirdFormResult? ThirdForm = null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        DefaultAttributeResult? DefaultAttribute = null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        CompoundControlResults? CompoundControls = null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        CompoundControl? OmittedControl = null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        SyntaxObservation? NonvalidatingOriginal = null);
    private sealed record SyntaxObservation(string Mode, string Id, string Expected, DtdFilePin Input,
        string Status, string Stage, string Classification, bool Eof, int ValidityErrors,
        IReadOnlyList<Diagnostic> Diagnostics, IReadOnlyList<Request> Requests, bool DependenciesComplete, string Detail);
    private sealed record CompoundControl(string Sha256, int Bytes, Result Observation);
    private sealed record CompoundControlResults(CompoundControl Syntax, CompoundControl DefaultOnly,
        CompoundControl RootOnly, CompoundControl Both);
    private static readonly (string Hash, int Bytes)[] CompoundPins =
    [
        ("dd0762f3dfc0be4c98368cdd5a5b3ad00b8bbfafe75ebd3238f9bdac9247527d", 150),
        ("1f2b08009a10393240f09647e3a42ce378b0b43826ab36ce9ad203d775e101f4", 153),
        ("fdbb1bad54c0cb533fe1d36bd0eaa9b368028f2c6912ee6c46e98cf4cd2aec0f", 174),
        ("f200f5644963565590556836827d0408ee0555201e52ba1b24ca732be5fc6b81", 177)
    ];
    private const string NotationValueCase = "ibm-invalid-P58-ibm58i01.xml";
    private const string NotationNamesCase = "ibm-invalid-P58-ibm58i02.xml";
    private static readonly (string Original, int Bytes, string Repaired, int RepairedBytes)[] NotationPins =
    [
        ("0c8573d3eb53d4f55a70744ed0dc96a94776d7898b807c52afc67931be2b615d", 560,
            "33b6dc6ed16a3be4f3dbf6d4123de32b61788e70db6718c3be4ab6e2aadd3c80", 563),
        ("33f8c0dc09df4f6119aab7183f73e5fa7103bff0b50b3ea1b03b08a033894c00", 547,
            "a10def18e01cc6ad62820f5d3727dd15b26d66e1f91890c1d850d55ec7f12be6", 613)
    ];
    private const string DuplicateEnumerationCase = "rmt-e2e-2a", DuplicateNotationCase = "rmt-e2e-2b";
    private static readonly (string Original, int Bytes, string Repaired, int RepairedBytes)[] DuplicateTokenPins =
    [
        ("8b7c9dc1fb615accc8e8af901de6714398dd2440fded8ba7e8af13a2004b974f", 84,
            "8ac1c50298328a403e2c7457fbd18905682fcef7eb9bc657775e74b18c7d27ea", 80),
        ("91a6613350270bd29faac8c40f584dec935bc738bd7fa4017a1f8cec4c821552", 137,
            "d8a0305709aefde0fafad1ebf4c107abf91d0da0f5a9370ae0b310fa0eadcf0f", 133)
    ];
    private static readonly (string Id, string Path, string Expected, string Original, int Bytes, string Repaired, int RepairedBytes)[] ChildrenPins =
    [
        ("rmt-e2e-15e", "xmlconf/eduni/errata-2e/E15e.xml", "valid",
            "05482fd04cd5644212186a938e3fa058f87fbdb98fb1026f7c454b0876820b3b", 92, "", 0),
        ("rmt-e2e-15f", "xmlconf/eduni/errata-2e/E15f.xml", "valid",
            "2d257b9c68b70e2d0447b6a3890ed034b8036da9f86e7d2cef7f6884d57b0d1e", 96, "", 0),
        ("rmt-e2e-15g", "xmlconf/eduni/errata-2e/E15g.xml", "invalid",
            "5f3a35757058984efb8d664c9d3a7d13c9fcb998d0f7968a9ea575d46bffafdc", 70, "83801d4fe936233e72a6ce4c47452dd8fc9b46fea4399bf1e68c754c7530f52b", 66),
        ("rmt-e2e-15h", "xmlconf/eduni/errata-2e/E15h.xml", "invalid",
            "a6fc844add6b6483a3108fde489e64f1f1475b69764b600a02ae81362cf32003", 100, "2d257b9c68b70e2d0447b6a3890ed034b8036da9f86e7d2cef7f6884d57b0d1e", 96)
    ];
    private const string EntityDefaultValidCase = "rmt-e2e-9a", EntityDefaultInvalidCase = "rmt-e2e-9b";
    private const string EntityDefaultValidHash = "9d506f065f8d84998201c4d1e0b0c22e85e0815bdfe352bf8c72bf540b85e7d3";
    private const string EntityDefaultInvalidHash = "ab2d9ef48f4e3d788cbb07dc48a40bb5824db19b1dc86d0c496148d236c13211";
    private const string FixedCase = "ibm-invalid-P60-ibm60i02.xml";
    private static readonly (string Hash, int Bytes)[] FixedPins =
    [
        ("b97e39541df86a9492bf34816b889dd597549f630f6d860540f6e0a19adb8cb9", 443),
        ("f7f50417d64bd4c474bbf93e40c1db5777e7a0fbb80b8c0de27d6714308be9b1", 446),
        ("cfc4f8e417b93c554f40906259b595b37f83e6d25d14a02983d45b8d7171e7e1", 423)
    ];
    private sealed record DefaultAttributeResult(string Name, string Value, bool IsDefault);
    private sealed record ThirdFormResult(string Classification, string Detail, string? Utf8Base64 = null,
        string? Sha256 = null, int? Bytes = null);
    private const string GroupCase = "ibm-invalid-P49-ibm49i01.xml";
    private const string GroupDtd = "xmlconf/ibm/invalid/P49/ibm49i01.dtd";
    private const string GroupRepairHash = "4315834c2623bb4b216d5ab58854a41d476e4c73995c02607d1a182562b4bd85";
    private const int GroupRepairLength = 241;
    private const string IdDefaultHash = "64fd94120f0f5a1551a6f06ea2bcfdde543c2dcc35ef7383b04e93d5fc36165a";
    private const string IdDefaultRepairHash = "a5d61daf084ef3c7443217adbcc6491332bbf47f85d7519eae9cebe9bd0a09f0";
    private sealed record DerivedControls(string Repair, string RepairedSha256, Result Syntax, Result Repaired,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        string? RepairedMember = null);
    internal sealed record Fixture(DtdCasePin Pin, Dictionary<string, byte[]> Files, bool RepairedDependency = false);

    private sealed record ChildrenViolation(string ParentName, SourceLocation ParentLocation,
        SourceLocation Location, string Kind);
    private sealed record ChildrenObservation(string Status, string Stage, bool Eof, string ReadState,
        string? RootName, string? RootContentKind, bool DtdDeclaredChildren, bool? HasExternalSubset,
        bool UnresolvedReferenceObserved, bool EvidenceIncomplete, ChildrenViolation? FirstLocalViolation,
        string ExpectedLocalObservation, bool RuleAgreement, bool Qualified, string Detail);
    private sealed record ChildrenAdjudication(bool Qualified, string Outcome, string NativeOutcome,
        string Basis, bool ExpectedAgreement, string Detail);
    private sealed record ChildrenResult(string Id, string Expected, string Rule, DtdFilePin Input,
        ChildrenObservation LocalRule, Result NativeValidation, SyntaxObservation NonvalidatingOriginal,
        ChildrenAdjudication Adjudication);

    private sealed record RequiredAttributeCheck(string ElementName, string AttributeName, int Line, int Position,
        bool Present, bool? IsDefault);
    private sealed record RequiredAttributeObservation(string Status, string Stage, bool Eof, string ReadState,
        bool? HasExternalSubset, bool DeclarationsComplete, bool UnresolvedReferenceObserved, bool EvidenceIncomplete,
        IReadOnlyList<RequiredAttributeCheck> Checks, RequiredAttributeCheck? FirstLocalViolation,
        string ExpectedLocalObservation, bool RuleAgreement, string Detail);
    private sealed record RequiredAttributeResult(string Id, string Expected, string Rule, DtdFilePin Input,
        RequiredAttributeObservation LocalRule, Result NativeValidation, SyntaxObservation NonvalidatingOriginal);

    internal static int Run(string[] args)
    {
        bool production = args.Length > 0 && args[0] == "--validate-production-dtd";
        bool required = args.Length == 4 && args[0] == "--validate-dtd" && args[1] == "--probe-required-attribute-rule";
        bool children = args.Length > 0 && args[0] == "--probe-children-content-rule";
        bool paired = args.Length == 4 && args[1] == "--paired-originals";
        int archiveIndex = paired || required ? 2 : 1, reportIndex = paired || required ? 3 : 2;
        if ((production && args.Length != 3) || (!paired && !required && args.Length != 3)
            || (children ? paired : !production && args[0] != "--validate-dtd")
            || string.IsNullOrWhiteSpace(args[archiveIndex]) || string.IsNullOrWhiteSpace(args[reportIndex])
            || args[archiveIndex].StartsWith("--", StringComparison.Ordinal)
            || args[reportIndex].StartsWith("--", StringComparison.Ordinal))
        {
            Console.Error.WriteLine(production
                ? "Usage: XmlConformance --validate-production-dtd <pinned-archive> <new-report.json>"
                : children
                ? "Usage: XmlConformance --probe-children-content-rule <pinned-archive> <new-report.json>"
                : required ? "Usage: XmlConformance --validate-dtd --probe-required-attribute-rule <pinned-archive> <new-report.json>"
                : "Usage: XmlConformance --validate-dtd [--paired-originals] <pinned-archive> <new-report.json>");
            return 2;
        }
        string stage = "archive-authentication";
        var results = new List<Result>();
        var productionResults = new List<ProductionResult>();
        var childrenResults = new List<ChildrenResult>();
        var requiredResults = new List<RequiredAttributeResult>();
        var authentication = new List<object>();
        string? failure = null, failureClassification = null;
        try
        {
            // Snapshot once: both hashing and ZIP parsing consume these exact bounded bytes.
            byte[] bytes;
            using (var input = File.OpenRead(args[archiveIndex]))
            {
                if (input.Length > MatrixArchiveVerification.ArchiveLimit) throw new PolicyError("Archive byte limit.");
                bytes = new byte[checked((int)input.Length)];
                input.ReadExactly(bytes);
                if (input.ReadByte() != -1) throw new IOException("Archive changed while snapshotting.");
            }
            if (Hash(bytes) != ArchiveHash) throw new InvalidDataException("Archive SHA-256 mismatch.");
            using var source = new MemoryStream(bytes, false);
            using var archive = new ZipArchive(source, ZipArchiveMode.Read);
            if (archive.Entries.Count > MatrixArchiveVerification.MemberLimit) throw new PolicyError("Archive member limit.");
            var members = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
            long expanded = 0;
            foreach (var entry in archive.Entries)
            {
                string name = entry.FullName;
                bool directory = name.EndsWith('/');
                CheckPath(directory ? name[..^1] : name);
                int kind = (entry.ExternalAttributes >> 16) & 0xf000;
                if (kind != 0 && kind != (directory ? 0x4000 : 0x8000)) throw new InvalidDataException("Nonregular ZIP member.");
                if (!members.TryAdd(name, entry)) throw new InvalidDataException("Duplicate ZIP member.");
                if (entry.Length > MatrixArchiveVerification.ExpandedLimit - expanded || (directory && entry.Length != 0))
                    throw new PolicyError("ZIP expanded layout limit.");
                expanded += entry.Length;
            }
            stage = "fixture-authentication";
            var pins = production ? DtdValidationOracle.Cases
                .Concat(DtdValidationOracle.RequiredAttributeCases.Select(p => p.Original))
                .Append(DtdValidationOracle.ProductionEntityDeclaredCase).ToArray()
                : required ? DtdValidationOracle.RequiredAttributeCases.Select(p => p.Original).ToArray() : children
                ? ChildrenPins.Select(p => DtdValidationOracle.Cases.Single(c => c.Id == p.Id)).ToArray()
                : DtdValidationOracle.Cases.ToArray();
            if (pins.Length == 0 || pins.Length > (production ? 35 : CaseLimit)
                || (production && (pins.Length != 35 || DtdValidationOracle.Cases.Count != 32
                    || DtdValidationOracle.RequiredAttributeCases.Count != 2
                    || pins.Count(p => p.Dependencies.Length != 0) != 7))
                || pins.Select(p => p.Id).Distinct(StringComparer.Ordinal).Count() != pins.Length)
                throw new InvalidDataException("Invalid finite case set.");
            int total = 0;
            var fixtures = new List<Fixture>();
            foreach (var pin in pins)
            {
                if (pin.Expected is not ("valid" or "invalid") || pin.Dependencies.Length > DependencyLimit)
                    throw new InvalidDataException("Invalid case contract.");
                var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
                foreach (var file in new[] { pin.Input }.Concat(pin.Dependencies))
                {
                    CheckPath(file.Path);
                    if (!file.Path.StartsWith("xmlconf/", StringComparison.Ordinal) || file.Length is < 0 or > FileLimit
                        || file.Length > TotalLimit - total) throw new PolicyError("Fixture path/byte limit.");
                    if (!members.TryGetValue(file.Path, out var entry) || entry.Length != file.Length)
                        throw new InvalidDataException("Missing member or length mismatch: " + file.Path);
                    using var stream = entry.Open();
                    var content = new byte[file.Length];
                    stream.ReadExactly(content);
                    if (stream.ReadByte() != -1 || !Hash(content).Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Member hash/length mismatch: " + file.Path);
                    if (!files.TryAdd(file.Path, content)) throw new InvalidDataException("Duplicate per-case member.");
                    total += content.Length;
                    authentication.Add(new { Case = pin.Id, Member = file.Path, Bytes = content.Length, Sha256 = Hash(content) });
                }
                var fixture = new Fixture(pin, files);
                if (children) QualifyChildren(fixture, false);
                if (required) QualifyRequiredAttribute(fixture);
                fixtures.Add(fixture);
            }
            // No XML reader is created until ALL case inputs and dependencies have authenticated.
            stage = "validation";
            for (int i = 0; i < fixtures.Count; i++)
            {
                if (production)
                    productionResults.Add(ValidateProduction(fixtures[i], i));
                else if (required)
                {
                    var fixture = fixtures[i];
                    requiredResults.Add(new(fixture.Pin.Id, fixture.Pin.Expected, fixture.Pin.Rule, fixture.Pin.Input,
                        ObserveRequiredAttributeRule(fixture), Validate(fixture, i), ObserveOriginalSyntax(fixture, i)));
                }
                else if (children)
                {
                    var fixture = fixtures[i];
                    var local = ObserveChildrenRule(fixture);
                    var native = Validate(fixture, i);
                    var syntax = ObserveOriginalSyntax(fixture, i);
                    childrenResults.Add(new(fixture.Pin.Id, fixture.Pin.Expected, fixture.Pin.Rule, fixture.Pin.Input,
                        local, native, syntax, AdjudicateChildren(fixture.Pin.Expected, local, native, syntax)));
                }
                else
                {
                    var result = Validate(fixtures[i], i);
                    if (paired) result = result with { NonvalidatingOriginal = ObserveOriginalSyntax(fixtures[i], i) };
                    results.Add(result);
                }
            }
            stage = "complete";
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or XmlException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            failure = Clip(e.Message);
            failureClassification = HasPolicyCause(e) ? "policy-resource" : "harness";
        }
        try
        {
            object report = new
            {
                Mode = paired ? "finite-pinned-dtd-validation-paired-originals" : "finite-pinned-dtd-validation", Stage = stage, Failure = failure, FailureClassification = failureClassification,
                Scope = "System.Xml DTD schema-validity for immutable finite fixtures only; syntax/policy/harness failures are not validity evidence. No OUTPUT3 comparison, general certification, production behavior or general resolver claim.",
                Runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
                ArchiveSha256 = ArchiveHash, Authenticated = stage is "validation" or "complete",
                Limits = new { FileLimit, TotalLimit, CaseLimit, DependencyLimit, RequestLimit, DocumentLimit,
                    EntityLimit, DepthLimit, DiagnosticLimit, TextLimit, OutputLimit,
                    ServedDependencyBytesPerCase = TotalLimit,
                    DepthScope = "Observed XML reader element depth; not a general DTD parser stack guarantee",
                    ArchiveLimit = MatrixArchiveVerification.ArchiveLimit,
                    ArchiveMemberLimit = MatrixArchiveVerification.MemberLimit,
                    ArchiveExpandedLimit = MatrixArchiveVerification.ExpandedLimit },
                Authentication = authentication, Results = results
            };
            if (children) report = new
            {
                Mode = "finite-pinned-children-content-rule", Stage = stage, Failure = failure,
                FailureClassification = failureClassification,
                Scope = "Finite combined validity adjudication on four authenticated E15 originals only: completed native DTD validation plus qualified XML 1.0 Fifth Edition Element Valid children character-content observation. A local violation can establish invalid despite a native missed error; no local violation requires actual native validity success to establish finite valid. Raw native results, expectations and failures remain unchanged. Incomplete syntax/infrastructure yields unknown, never validity credit. No general validator, certification, backend or external resolver claim.",
                Runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
                ArchiveSha256 = ArchiveHash, Authenticated = stage is "validation" or "complete",
                Limits = new { FileLimit, TotalLimit, Cases = 4, DocumentLimit, EntityLimit, DepthLimit,
                    DiagnosticLimit, TextLimit, OutputLimit, DependencyLimit = 0, RequestLimit = 0,
                    ArchiveLimit = MatrixArchiveVerification.ArchiveLimit,
                    ArchiveMemberLimit = MatrixArchiveVerification.MemberLimit,
                    ArchiveExpandedLimit = MatrixArchiveVerification.ExpandedLimit },
                Authentication = authentication, Results = childrenResults
            };
            if (required) report = new
            {
                Mode = "finite-pinned-required-attribute-rule", Stage = stage, Failure = failure,
                FailureClassification = failureClassification,
                Scope = "XML 1.0 Fifth Edition section 3.3.2 VC: Required Attribute only, on two authenticated internal-only IBM P60 originals. No local violation is not general validity. Native diagnostics/statuses are independent, not the local oracle. No general validator, certification, backend or external resolution claim.",
                Runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
                ArchiveSha256 = ArchiveHash, Authenticated = stage is "validation" or "complete",
                Limits = new { FileLimit, TotalLimit, Cases = 2, DocumentLimit, EntityLimit, DepthLimit,
                    DiagnosticLimit, TextLimit, OutputLimit, DependencyLimit = 0, RequestLimit = 0,
                    ArchiveLimit = MatrixArchiveVerification.ArchiveLimit,
                    ArchiveMemberLimit = MatrixArchiveVerification.MemberLimit,
                    ArchiveExpandedLimit = MatrixArchiveVerification.ExpandedLimit },
                Authentication = authentication, Results = requiredResults
            };
            if (production) report = new
            {
                Mode = "finite-pinned-production-internal-dtd-validation", Stage = stage,
                Failure = failure, FailureClassification = failureClassification,
                Scope = "Finite original-byte public internal-DTD validation only. Dependency-bearing originals are policy-excluded, not normative passes or implementation failures; actual denial is scored separately. E13 must retain explicit incomplete evidence with definite EntityDeclared invalidity and EOF. No certification, external support or native validity substitution.",
                Runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
                RoutingContract = MatrixEngineIdentity.RoutingContract,
                EngineIdentity = MatrixEngineIdentity.Capture("production"),
                Route = "System.Text.Xml.XmlSerializerOptions.ValidateInternalDtd(Stream)",
                Policy = new { AllowDtd = true, ReaderBackend = MatrixEngineIdentity.OwnedBackend, ExternalResolution = "denied",
                    SuppliedDependencies = 0, SuppliedResolver = false,
                    OrdinaryTransport = "original-byte-readonly-MemoryStream",
                    CappedTransport = "original-byte-nonseekable-ShortReadStream", MaximumBytesPerRead = 3 },
                ArchiveSha256 = ArchiveHash, Authenticated = stage is "validation" or "complete",
                Limits = new { FileLimit, TotalLimit, Cases = 35, SupportedCases = 28, PolicyExcludedCases = 7,
                    DependencyLimit, DocumentLimit, EntityLimit, DepthLimit, OutputLimit,
                    CandidateEntityDepthLimit = 64, CandidateContentModelDepthLimit = 64,
                    DiagnosticScope = "First actual public validity diagnostic; raw exceptions are separate and untruncated",
                    ArchiveLimit = MatrixArchiveVerification.ArchiveLimit,
                    ArchiveMemberLimit = MatrixArchiveVerification.MemberLimit,
                    ArchiveExpandedLimit = MatrixArchiveVerification.ExpandedLimit },
                Authentication = authentication, Results = productionResults,
                Summary = new { Passed = productionResults.Count(r => r.Status == "pass"),
                    Failed = productionResults.Count(r => r.Status == "fail"),
                    Excluded = productionResults.Count(r => r.Status == "policy-excluded"),
                    DenialAgreed = productionResults.Count(r => r.DenialAgreement == true),
                    DenialFailed = productionResults.Count(r => r.DenialAgreement == false) }
            };
            byte[] output = JsonSerializer.SerializeToUtf8Bytes(report, new JsonSerializerOptions { WriteIndented = true });
            if (output.Length > OutputLimit) throw new PolicyError("Report byte limit.");
            using var destination = new FileStream(args[reportIndex], FileMode.CreateNew, FileAccess.Write, FileShare.None);
            destination.Write(output);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException
            || (production && e is (JsonException or InvalidOperationException)))
        { Console.Error.WriteLine("Report failure: " + Clip(e.Message)); return 2; }
        if (production) return failure is not null || stage != "complete" || productionResults.Count != 35
            || productionResults.Count(r => r.Status == "pass") != 28
            || productionResults.Count(r => r.Status == "policy-excluded") != 7
            || productionResults.Any(r => r.Status == "fail" || r.DenialAgreement == false) ? 1 : 0;
        if (required) return failure is not null || stage != "complete" || requiredResults.Count != 2
            || requiredResults.Any(r => r.LocalRule.Status != "pass"
                || r.NonvalidatingOriginal is not { Status: "pass", Eof: true, DependenciesComplete: true }
                || r.NativeValidation is not { Stage: "complete", Classification: "schema-validity", Eof: true }
                || r.NativeValidation.Requests.Count != 0 || r.NonvalidatingOriginal.Requests.Count != 0) ? 1 : 0;
        if (children) return failure is not null || stage != "complete" || childrenResults.Count != 4
            || childrenResults.Any(r => r.LocalRule.Status != "pass"
                || r.Adjudication is not { Qualified: true, ExpectedAgreement: true }) ? 1 : 0;
        return failure is not null || results.Any(r => r.Status != "pass"
            || (paired && r.NonvalidatingOriginal is not { Status: "pass" })) ? 1 : 0;
    }

    private sealed record ProductionVerdict(string Validity, bool ReachedEndOfFile, bool IsComplete,
        string? DocumentTypeName, bool? Standalone, string? Rule, string? Message, string? BaseUri,
        int? LineNumber, int? LinePosition);
    private sealed record ProductionException(string Type, string Message, int HResult, string? SourceUri,
        int? LineNumber, int? LinePosition, string? ParserCode, string Raw, ProductionException? Inner);
    private sealed record ProductionObservation(string Status, ProductionVerdict? Validation,
        ProductionException? Exception);
    private sealed record ProductionResult(int Ordinal, string Cohort, string Id, string Expected,
        string Rule, DtdFilePin Input, DtdFilePin[] Dependencies, string Classification, string Status,
        ProductionObservation Ordinary, ProductionObservation Capped, bool TransportAgreement,
        bool Qualified, bool? ExpectedAgreement, bool? DenialAgreement);

    private static ProductionException CaptureProductionException(Exception error)
    {
        // The production parser type is internal, and distinct from the experimental assembly.
        // Inspect only its actual code, never infer policy from a localized message or case ID.
        var type = error.GetType();
        string? code = null;
        if (type.Assembly == typeof(System.Text.Xml.XmlSerializerOptions).Assembly
            && type.FullName == "System.Text.Xml.Internal.Reader.ParserFailure")
        {
            var value = type.GetProperty("Code", System.Reflection.BindingFlags.Instance
                | System.Reflection.BindingFlags.NonPublic)?.GetValue(error);
            if (value is not null && value.GetType().Assembly == type.Assembly
                && value.GetType().FullName == "System.Text.Xml.Internal.Reader.ParserErrorCode")
                code = value.ToString();
        }
        var location = Selection.XmlLocation(error);
        return new(type.FullName ?? type.Name, error.Message, error.HResult, location.SourceUri,
            location.Line, location.Position, code, error.ToString(),
            error.InnerException is { } inner ? CaptureProductionException(inner) : null);
    }

    private static ProductionObservation ObserveProduction(byte[] bytes, bool capped)
    {
        try
        {
            using Stream input = capped ? new ShortReadStream(bytes, 3) : new MemoryStream(bytes, false);
            var options = new System.Text.Xml.XmlSerializerOptions
            {
                AllowDtd = true, MaxDepth = DepthLimit,
                MaxCharactersInDocument = DocumentLimit, MaxCharactersFromEntities = EntityLimit
            };
            var result = options.ValidateInternalDtd(input);
            return new("returned", new(result.Validity.ToString(), result.ReachedEndOfFile,
                result.IsComplete, result.DocumentTypeName, result.Standalone, result.Rule,
                result.Message, result.BaseUri, result.LineNumber, result.LinePosition), null);
        }
        catch (Exception e) when (e is XmlProcessingException or XmlException or IOException or ArgumentException
            or InvalidOperationException or NotSupportedException)
        {
            return new("threw", null, CaptureProductionException(e));
        }
    }

    private static bool SameProductionException(ProductionException? left, ProductionException? right)
        => left is null ? right is null : right is not null && left.Type == right.Type
            && left.Message == right.Message && left.HResult == right.HResult
            && left.SourceUri == right.SourceUri && left.LineNumber == right.LineNumber
            && left.LinePosition == right.LinePosition && left.ParserCode == right.ParserCode
            && SameProductionException(left.Inner, right.Inner);

    private static bool ProductionDenial(ProductionObservation observation)
        => observation is { Status: "threw", Validation: null,
            Exception: { Type: "System.Text.Xml.XmlProcessingException", Inner.ParserCode: "ExternalResource" } };

    private static bool QualifiedProductionVerdict(ProductionObservation observation, bool e13)
    {
        if (observation is not { Status: "returned", Exception: null, Validation: { } result }
            || !result.ReachedEndOfFile || string.IsNullOrEmpty(result.DocumentTypeName)) return false;
        if (e13) return result is { Validity: "Invalid", IsComplete: false, Rule: "EntityDeclared",
            BaseUri: "", LineNumber: > 0, LinePosition: > 0 } && !string.IsNullOrEmpty(result.Message);
        if (!result.IsComplete) return false;
        return result.Validity == "Valid"
            ? result.Rule is null && result.Message is null && result.BaseUri is null
                && result.LineNumber is null && result.LinePosition is null
            : result is { Validity: "Invalid", BaseUri: "", LineNumber: > 0, LinePosition: > 0 }
                && !string.IsNullOrEmpty(result.Rule) && !string.IsNullOrEmpty(result.Message);
    }

    private static ProductionResult ValidateProduction(Fixture fixture, int ordinal)
    {
        // Both executions consume only original input bytes. Authenticated dependencies are inventory,
        // never supplied to this route. Observe and compare BEFORE consulting the expected verdict.
        var ordinary = ObserveProduction(fixture.Files[fixture.Pin.Input.Path], false);
        var capped = ObserveProduction(fixture.Files[fixture.Pin.Input.Path], true);
        bool parity = ordinary.Status == capped.Status && ordinary.Validation == capped.Validation
            && SameProductionException(ordinary.Exception, capped.Exception);
        bool excluded = fixture.Pin.Dependencies.Length != 0;
        bool e13 = ordinal == 34 && fixture.Pin == DtdValidationOracle.ProductionEntityDeclaredCase;
        bool qualified = !excluded && parity && QualifiedProductionVerdict(ordinary, e13)
            && QualifiedProductionVerdict(capped, e13);
        bool? denial = excluded ? parity && ProductionDenial(ordinary) && ProductionDenial(capped) : null;
        bool? agreement = excluded ? null : qualified && (ordinary.Validation!.Validity switch
        {
            "Valid" => fixture.Pin.Expected == "valid",
            "Invalid" => fixture.Pin.Expected == "invalid",
            _ => false
        });
        return new(ordinal, ordinal < 32 ? "historical32" : ordinal < 34 ? "required2" : "e13",
            fixture.Pin.Id, fixture.Pin.Expected, fixture.Pin.Rule, fixture.Pin.Input, fixture.Pin.Dependencies,
            excluded ? "policy-excluded" : "supported-internal",
            excluded ? "policy-excluded" : agreement == true ? "pass" : "fail",
            ordinary, capped, parity, qualified, agreement, denial);
    }

    private static DtdValidationOracle.RequiredAttributeRulePin QualifyRequiredAttribute(Fixture fixture)
    {
        var contract = DtdValidationOracle.RequiredAttributeCases.Single(p => p.Original.Id == fixture.Pin.Id);
        var pin = contract.Original;
        if (fixture.Pin != pin || fixture.Pin.Dependencies.Length != 0 || fixture.RepairedDependency
            || fixture.Files.Count != 1 || !fixture.Files.TryGetValue(pin.Input.Path, out var content)
            || content.Length != pin.Input.Length || Hash(content) != pin.Input.Sha256)
            throw new InvalidDataException("Required Attribute original qualification failed.");
        return contract;
    }

    // Finite declaration-shape qualification, not a declaration synthesized for the reader.
    // Missing declarations make evidence incomplete; only an observed #REQUIRED can yield a violation.
    private static bool CompleteRequiredAttributeModel(DtdModel? model) => model is not null
        && !model.HasParameterEntityReferences && model.Entities.Count == 0 && model.Notations.Count == 0
        && model.Elements.Count == 3 && model.Attributes.Count == 2
        && new[] { "Java", "one", "two" }.All(name => model.Elements.TryGetValue(name, out var d)
            && d.Name == name && !d.Origin.IsExternalMarkupDeclaration
            && d.ContentKind == (name == "Java" ? DtdContentKind.Any : DtdContentKind.Empty))
        && new[] { "one", "two" }.All(name => model.Attributes.TryGetValue((name, "chapter"), out var d)
            && d.ElementName == name && d.Name == "chapter" && d.Type == DtdAttributeType.CData
            && d.DefaultKind == DtdDefaultKind.Required && d.DefaultValue is null && d.ValueParts is null
            && d.AllowedValues.Count == 0 && !d.Origin.IsExternalMarkupDeclaration);

    private static RequiredAttributeObservation ObserveRequiredAttributeRule(Fixture fixture)
    {
        var contract = QualifyRequiredAttribute(fixture);
        var checks = new List<RequiredAttributeCheck>();
        var elements = new List<string>();
        RequiredAttributeCheck? violation = null;
        bool eof = false, unresolved = false, incomplete = true, declarationsComplete = false;
        bool? external = null;
        string stage = "reader-create", state = "Initial", detail = "";
        try
        {
            using var input = new MemoryStream(fixture.Files[fixture.Pin.Input.Path], false);
            using var reader = new CandidateXmlReader(input, allowDtd: true,
                documentLimit: DocumentLimit, entityLimit: EntityLimit, elementDepthLimit: DepthLimit);
            try
            {
                stage = "read-to-eof";
                bool missingDeclaration = false;
                while (reader.Read())
                {
                    unresolved |= reader.UnresolvedReference is not null || reader.NodeType == CoreXmlNodeType.EntityReference;
                    if (reader.NodeType != CoreXmlNodeType.Element) continue;
                    if (elements.Count == 3) throw new PolicyError("Finite Required Attribute element limit.");
                    string name = reader.Name;
                    elements.Add(name);
                    missingDeclaration |= reader.Dtd is null || !reader.Dtd.Elements.ContainsKey(name);
                    if (reader.Depth != (name == "Java" ? 0 : 1)) missingDeclaration = true;
                    int line = reader.LineNumber, position = reader.LinePosition;
                    var attributes = new Dictionary<string, bool>(StringComparer.Ordinal);
                    for (int i = 0; i < reader.AttributeCount; i++)
                    {
                        reader.MoveToAttribute(i);
                        // XML DTD names are lexical QNames, NOT namespace URI/local-name pairs.
                        attributes.Add(reader.Name, reader.IsDefault);
                        while (reader.ReadAttributeValue())
                            unresolved |= reader.UnresolvedReference is not null || reader.NodeType == CoreXmlNodeType.EntityReference;
                    }
                    reader.MoveToElement();
                    if (reader.Dtd is not { } dtd) continue;
                    foreach (var declaration in dtd.Attributes.Values.Where(d => d.ElementName == name
                        && d.DefaultKind == DtdDefaultKind.Required))
                    {
                        if (checks.Count == 2) throw new PolicyError("Finite Required Attribute check limit.");
                        bool present = attributes.TryGetValue(declaration.Name, out bool isDefault);
                        var check = new RequiredAttributeCheck(name, declaration.Name, line, position, present,
                            present ? isDefault : null);
                        checks.Add(check);
                        if (!present) violation ??= check;
                        // #REQUIRED cannot be supplied by defaulting; do not grant a false pass.
                        if (present && isDefault) missingDeclaration = true;
                    }
                }
                eof = reader.EOF && reader.ReadState == CoreXmlReadState.EndOfFile;
                declarationsComplete = CompleteRequiredAttributeModel(reader.Dtd);
                incomplete = missingDeclaration || !declarationsComplete
                    || !elements.SequenceEqual(new[] { "Java", "one", "two" }, StringComparer.Ordinal)
                    || checks.Count != 2 || checks[0].ElementName != "one" || checks[1].ElementName != "two"
                    || checks.Any(c => c.AttributeName != "chapter");
                stage = "complete";
            }
            finally
            {
                state = reader.ReadState.ToString();
                external = reader.HasExternalSubset;
            }
        }
        catch (Exception e) when (e is XmlProcessingException or XmlException or IOException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            incomplete = true;
            detail = Clip(e.Message);
        }
        bool qualified = detail.Length == 0 && stage == "complete" && eof && state == "EndOfFile"
            && external == false && !unresolved && !incomplete;
        bool agreement = qualified && (contract.ExpectedLocalObservation == "no-local-violation"
            ? violation is null && checks.All(c => c.Present && c.IsDefault == false)
            : contract.ExpectedLocalObservation == "missing:two.chapter"
                && checks[0] is { Present: true, IsDefault: false }
                && checks[1] is { Present: false, IsDefault: null }
                && violation is { ElementName: "two", AttributeName: "chapter" });
        if (detail.Length == 0 && !qualified) detail = "Missing successful EOF or complete declared internal-only evidence; not rule agreement.";
        else if (detail.Length == 0 && !agreement) detail = "Local observation differs from the source-authored Required Attribute expectation.";
        return new(agreement ? "pass" : "fail", stage, eof, state, external, declarationsComplete, unresolved, incomplete,
            checks, violation, contract.ExpectedLocalObservation, agreement, detail);
    }

    // Authority is limited to the four authenticated originals selected by the children mode.
    // Expected and local agreement/status check the derived outcome; neither supplies it.
    private static ChildrenAdjudication AdjudicateChildren(string expected, ChildrenObservation local,
        Result native, SyntaxObservation syntax)
    {
        bool nativeComplete = native is { Stage: "complete", Classification: "schema-validity", Eof: true }
            && native.Requests.Count == 0 && native.Detail.Length == 0
            && native.Diagnostics.All(d => d.Severity == "Error")
            && native.ValidityErrors == native.Diagnostics.Count;
        string nativeOutcome = !nativeComplete ? "unknown" : native.ValidityErrors == 0 ? "valid" : "invalid";
        bool syntaxComplete = syntax is { Status: "pass", Stage: "complete", Classification: "nonvalidating-syntax",
            Eof: true, ValidityErrors: 0, DependenciesComplete: true }
            && syntax.Diagnostics.Count == 0 && syntax.Requests.Count == 0;
        // Preserve the existing derived syntax/repair gates, including infrastructure failures.
        bool controlsComplete = native.Controls is null || native.Controls is
            { Syntax: { Status: "pass", Stage: "complete", Classification: "nonvalidating-syntax", Eof: true },
              Repaired: { Status: "pass", Stage: "complete", Classification: "schema-validity", Eof: true } };
        bool violation = local.FirstLocalViolation is { } first && first.ParentName == local.RootName
            && first.Kind is "NonWhitespaceLiteral" or "ReferenceCharacterData" or "CData";
        bool qualified = nativeComplete && syntaxComplete && controlsComplete && local.Qualified
            && (local.FirstLocalViolation is null || violation);
        if (!qualified) return new(false, "unknown", nativeOutcome, "none", false,
            "Complete qualified local EOF, native validating/syntax evidence and existing controls are mandatory; no adjudication.");
        string outcome = violation || nativeOutcome == "invalid" ? "invalid" : "valid";
        string basis = violation ? "local-children-content-violation"
            : nativeOutcome == "invalid" ? "native-validity-error" : "native-validity-success-and-no-local-violation";
        return new(true, outcome, nativeOutcome, basis, outcome == expected,
            "Finite combined-rule authority only; raw native status/diagnostics are not replaced.");
    }

    private static ChildrenObservation ObserveChildrenRule(Fixture fixture)
    {
        QualifyChildren(fixture, false);
        bool expectViolation = fixture.Pin.Id is "rmt-e2e-15g" or "rmt-e2e-15h";
        string expected = expectViolation ? "ReferenceCharacterData" : "no-local-violation";
        bool eof = false, declaredChildren = false, unresolved = false, incomplete = true;
        bool? external = null;
        string stage = "reader-create", state = "Initial", detail = "";
        string? rootName = null, rootKind = null;
        int roots = 0;
        ChildrenViolation? violation = null;
        try
        {
            using var input = new MemoryStream(fixture.Files[fixture.Pin.Input.Path], false);
            using var reader = new CandidateXmlReader(input, allowDtd: true,
                documentLimit: DocumentLimit, entityLimit: EntityLimit, elementDepthLimit: DepthLimit);
            try
            {
                reader.EnableChildrenContentObservation();
                stage = "read-to-eof";
                while (reader.Read())
                {
                    unresolved |= reader.UnresolvedReference is not null || reader.NodeType == CoreXmlNodeType.EntityReference;
                    if (reader.NodeType == CoreXmlNodeType.Element && reader.Depth == 0)
                    {
                        roots++;
                        rootName = reader.Name;
                        if (reader.Dtd is { } dtd && dtd.Elements.TryGetValue(reader.Name, out var declaration))
                        {
                            rootKind = declaration.ContentKind.ToString();
                            declaredChildren = declaration.ContentKind == DtdContentKind.Children;
                        }
                    }
                }
                // Capture successful completion before disposal; Error/Closed returning false is not EOF.
                eof = reader.EOF && reader.ReadState == CoreXmlReadState.EndOfFile;
                stage = "complete";
            }
            finally
            {
                state = reader.ReadState.ToString();
                external = reader.HasExternalSubset;
                incomplete = reader.ChildrenContentEvidenceIncomplete;
                if (reader.FirstChildrenContentViolation is { } first)
                    violation = new(first.ParentName, first.ParentLocation, first.Location, first.Kind.ToString());
            }
        }
        catch (Exception e) when (e is XmlProcessingException or XmlException or IOException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            detail = Clip(e.Message);
        }
        bool qualified = detail.Length == 0 && stage == "complete" && eof && roots == 1 && declaredChildren
            && external == false && !unresolved && !incomplete;
        bool agreement = qualified && (expectViolation
            ? violation is { Kind: "ReferenceCharacterData" } && violation.ParentName == rootName
            : violation is null);
        if (detail.Length == 0 && !qualified) detail = "Missing successful EOF, declared lexical Children root, or complete internal-only evidence.";
        else if (detail.Length == 0 && !agreement) detail = "Local observation differs from the independent E15 rule expectation.";
        return new(agreement ? "pass" : "fail", stage, eof, state, rootName, rootKind, declaredChildren,
            external, unresolved, incomplete, violation, expected, agreement, qualified, detail);
    }

    private static void QualifyDuplicateTokens(Fixture fixture, bool repaired, string expected)
    {
        if (fixture.Pin.Id is not (DuplicateEnumerationCase or DuplicateNotationCase)) return;
        bool enumeration = fixture.Pin.Id == DuplicateEnumerationCase;
        var pin = DuplicateTokenPins[enumeration ? 0 : 1];
        string path = enumeration ? "xmlconf/eduni/errata-2e/E2a.xml" : "xmlconf/eduni/errata-2e/E2b.xml";
        if (fixture.Pin.Input != new DtdFilePin(path, pin.Original, pin.Bytes)
            || fixture.Pin.Expected != expected || fixture.Pin.Dependencies.Length != 0
            || fixture.RepairedDependency || fixture.Files.Count != 1
            || !fixture.Files.TryGetValue(path, out var content)
            || content.Length != (repaired ? pin.RepairedBytes : pin.Bytes)
            || Hash(content) != (repaired ? pin.Repaired : pin.Original))
            throw new InvalidDataException("No Duplicate Tokens control qualification failed.");
    }

    private static void QualifyChildren(Fixture fixture, bool repaired, string? expected = null)
    {
        var pin = ChildrenPins.SingleOrDefault(p => p.Id == fixture.Pin.Id);
        if (pin.Id is null) return;
        if (fixture.Pin.Input != new DtdFilePin(pin.Path, pin.Original, pin.Bytes)
            || fixture.Pin.Expected != (expected ?? pin.Expected)
            || fixture.Pin.Dependencies.Length != 0 || fixture.RepairedDependency || fixture.Files.Count != 1
            || !fixture.Files.TryGetValue(pin.Path, out var content)
            || (repaired && pin.Repaired.Length == 0)
            || content.Length != (repaired ? pin.RepairedBytes : pin.Bytes)
            || Hash(content) != (repaired ? pin.Repaired : pin.Original))
            throw new InvalidDataException("Element Valid children control qualification failed.");
    }

    private static void QualifyEntityDefault(Fixture fixture, bool repaired, string? expected = null)
    {
        if (fixture.Pin.Id is not (EntityDefaultValidCase or EntityDefaultInvalidCase)) return;
        bool valid = fixture.Pin.Id == EntityDefaultValidCase;
        string path = "xmlconf/eduni/errata-2e/" + (valid ? "E9a.xml" : "E9b.xml");
        if (fixture.Pin.Input != new DtdFilePin(path, valid ? EntityDefaultValidHash : EntityDefaultInvalidHash, valid ? 193 : 184)
            || fixture.Pin.Expected != (expected ?? (valid ? "valid" : "invalid"))
            || fixture.Pin.Dependencies.Length != 0 || fixture.RepairedDependency || fixture.Files.Count != 1
            || !fixture.Files.TryGetValue(path, out var content) || (valid && repaired)
            || content.Length != (valid || repaired ? 193 : 184)
            || Hash(content) != (valid || repaired ? EntityDefaultValidHash : EntityDefaultInvalidHash))
            throw new InvalidDataException("Attribute Default Value Syntactically Correct qualification failed.");
    }

    private static XmlReaderSettings ReaderSettings(FixtureResolver resolver, bool validating) => new()
    {
        DtdProcessing = DtdProcessing.Parse, ValidationType = validating ? ValidationType.DTD : ValidationType.None,
        XmlResolver = resolver, MaxCharactersInDocument = DocumentLimit, MaxCharactersFromEntities = EntityLimit,
        ValidationFlags = XmlSchemaValidationFlags.ReportValidationWarnings | XmlSchemaValidationFlags.ProcessIdentityConstraints
    };

    // Separate from Validate: catalog TYPE is identity, not a syntax expectation or repair gate.
    // Fresh reader/resolver state deliberately avoids reusing derived-control observations.
    private static SyntaxObservation ObserveOriginalSyntax(Fixture fixture, int ordinal)
    {
        var diagnostics = new List<Diagnostic>();
        var resolver = new FixtureResolver(fixture, ordinal);
        bool eof = false, policyFailure = false;
        int errors = 0;
        string stage = "reader-create", classification = "nonvalidating-syntax", detail = "";
        try
        {
            QualifyDuplicateTokens(fixture, false, "invalid");
            QualifyChildren(fixture, false);
            QualifyEntityDefault(fixture, false);
            var settings = ReaderSettings(resolver, false);
            settings.ValidationEventHandler += (_, e) =>
            {
                if (diagnostics.Count == DiagnosticLimit) throw new PolicyError("Diagnostic count limit.");
                policyFailure |= HasPolicyCause(e.Exception);
                if (e.Severity == XmlSeverityType.Error) errors++;
                diagnostics.Add(new(e.Severity.ToString(), Clip(e.Message), e.Exception.LineNumber, e.Exception.LinePosition));
            };
            using var input = new MemoryStream(fixture.Files[fixture.Pin.Input.Path], false);
            using var reader = XmlReader.Create(input, settings, resolver.Origin(fixture.Pin.Input.Path).AbsoluteUri);
            stage = "read-to-eof";
            while (reader.Read())
                if (reader.Depth > DepthLimit) throw new PolicyError("XML depth limit.");
            eof = reader.EOF;
            if (!eof) throw new IOException("Reader did not reach EOF.");
            stage = "complete";
        }
        catch (Exception e) when (e is XmlException or IOException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            detail = Clip(e.Message);
            classification = resolver.Rejected || HasPolicyCause(e)
                ? "policy-resource" : e is XmlException ? "syntax" : "harness";
        }
        if (resolver.Rejected || policyFailure) classification = "policy-resource";
        if (classification == "nonvalidating-syntax" && diagnostics.Count != 0)
            classification = "nonvalidating-diagnostics";
        bool dependenciesComplete = resolver.Complete(fixture.Pin.Dependencies);
        if (classification == "nonvalidating-syntax" && !dependenciesComplete)
        {
            classification = "harness";
            detail = "Expected dependency request set/count/digests not observed.";
        }
        bool matched = eof && diagnostics.Count == 0 && dependenciesComplete && classification == "nonvalidating-syntax";
        return new("native-ValidationType.None-original", fixture.Pin.Id, fixture.Pin.Expected, fixture.Pin.Input,
            matched ? "pass" : "fail", stage, classification, eof, errors, diagnostics, resolver.Requests,
            dependenciesComplete, detail);
    }

    private static Result Validate(Fixture fixture, int ordinal, bool validating = true, bool runControls = true, int compoundForm = 0, int fixedForm = 0)
    {
        var model = validating && runControls ? ThirdFormModel(fixture) : null;
        // Only exact authenticated originals select a finite declared-content model.
        // No declaration text is interpreted by the event writer.
        ThirdFormWriter? thirdForm = model is not null ? new(model) : null;
        ThirdFormResult thirdFormResult = new(model is not null ? "pending" : "excluded",
            "Finite authenticated valid originals only; no OUTPUT3 comparison or validity effect.");
        var diagnostics = new List<Diagnostic>();
        var resolver = new FixtureResolver(fixture, ordinal);
        bool requiresDefault = validating && runControls && fixture.Pin.Id is "valid-not-sa-007" or "valid-not-sa-005";
        DefaultAttributeResult? defaultAttribute = null;
        bool fixedCase = fixture.Pin.Id == FixedCase;
        bool standaloneColor = validating && fixture.Pin.Id == "ibm-invalid-P32-ibm32i01.xml";
        bool standaloneClass = validating && fixture.Pin.Id == "ibm-invalid-P32-ibm32i03.xml";
        bool entityDefault = validating && fixture.Pin.Id is EntityDefaultValidCase or EntityDefaultInvalidCase;
        string? attributeName = entityDefault ? "bar" : requiresDefault ? "a1" : fixedCase ? "chapter"
            : standaloneColor ? "color" : standaloneClass ? "class" : null;
        string attributeElement = entityDefault ? "foo" : requiresDefault ? "doc" : fixedCase ? "one" : "animal";
        int attributeElements = 0;
        int errors = 0;
        bool eof = false, hasDtd = false, policyFailure = false;
        string classification = "schema-validity", stage = "reader-create", detail = "";
        try
        {
            QualifyDuplicateTokens(fixture, validating && !runControls, runControls ? "invalid" : "valid");
            QualifyChildren(fixture, validating && !runControls, runControls ? null : "valid");
            QualifyEntityDefault(fixture, validating && !runControls, runControls ? null : "valid");
            if (fixture.Pin.Id is NotationValueCase or NotationNamesCase)
            {
                var pin = NotationPins[fixture.Pin.Id == NotationValueCase ? 0 : 1];
                bool repaired = validating && !runControls;
                byte[] content = fixture.Files[fixture.Pin.Input.Path];
                if (fixture.Pin.Input != new DtdFilePin(
                        fixture.Pin.Id == NotationValueCase ? "xmlconf/ibm/invalid/P58/ibm58i01.xml" : "xmlconf/ibm/invalid/P58/ibm58i02.xml",
                        pin.Original, pin.Bytes)
                    || fixture.Pin.Dependencies.Length != 0 || fixture.Files.Count != 1
                    || fixture.Pin.Expected != (runControls ? "invalid" : "valid")
                    || content.Length != (repaired ? pin.RepairedBytes : pin.Bytes)
                    || Hash(content) != (repaired ? pin.Repaired : pin.Original))
                    throw new InvalidDataException("Notation Attributes control qualification failed.");
            }
            if (fixedCase)
            {
                var pin = FixedPins[fixedForm];
                byte[] content = fixture.Files[fixture.Pin.Input.Path];
                if (fixture.Pin.Input != new DtdFilePin("xmlconf/ibm/invalid/P60/ibm60i02.xml", FixedPins[0].Hash, 443)
                    || fixture.Pin.Dependencies.Length != 0 || fixture.Files.Count != 1
                    || content.Length != pin.Bytes || Hash(content) != pin.Hash
                    || fixture.Pin.Expected != (runControls ? "invalid" : "valid")
                    || (runControls && fixedForm != 0) || (!validating && fixedForm != 0))
                    throw new InvalidDataException("Fixed Attribute Default control qualification failed.");
            }
            // Qualify this declaration-only control independently of mutable oracle metadata.
            if (fixture.Pin.Id == "id05")
            {
                bool repairedControl = validating && !runControls;
                if (fixture.Pin.Input != new DtdFilePin("xmlconf/sun/invalid/id05.xml", IdDefaultHash, 182)
                    || fixture.Pin.Dependencies.Length != 0 || fixture.Files.Count != 1
                    || fixture.Pin.Expected != (runControls ? "invalid" : "valid")
                    || fixture.Files[fixture.Pin.Input.Path].Length != (repairedControl ? 178 : 182)
                    || Hash(fixture.Files[fixture.Pin.Input.Path]) != (repairedControl ? IdDefaultRepairHash : IdDefaultHash))
                    throw new InvalidDataException("ID Attribute Default control qualification failed.");
            }
            if (fixture.Pin.Id == "id04")
            {
                var pin = CompoundPins[compoundForm];
                byte[] content = fixture.Files[fixture.Pin.Input.Path];
                if (fixture.Pin.Input != new DtdFilePin("xmlconf/sun/invalid/id04.xml", CompoundPins[0].Hash, 150)
                    || fixture.Pin.Dependencies.Length != 0 || fixture.Files.Count != 1
                    || content.Length != pin.Bytes || Hash(content) != pin.Hash
                    || fixture.Pin.Expected != (!validating || compoundForm == 3 ? "valid" : "invalid")
                    || (runControls && compoundForm != 0))
                    throw new InvalidDataException("Compound ID control qualification failed.");
            }
            var settings = ReaderSettings(resolver, validating);
            settings.ValidationEventHandler += (_, e) =>
            {
                if (diagnostics.Count == DiagnosticLimit) throw new PolicyError("Diagnostic count limit.");
                policyFailure |= HasPolicyCause(e.Exception);
                if (e.Severity == XmlSeverityType.Error) errors++;
                diagnostics.Add(new(e.Severity.ToString(), Clip(e.Message), e.Exception.LineNumber, e.Exception.LinePosition));
            };
            using var input = new MemoryStream(fixture.Files[fixture.Pin.Input.Path], false);
            using var reader = XmlReader.Create(input, settings, resolver.Origin(fixture.Pin.Input.Path).AbsoluteUri);
            stage = "read-to-eof";
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.DocumentType) hasDtd = true;
                if (reader.Depth > DepthLimit) throw new PolicyError("XML depth limit.");
                if (attributeName is not null && reader.NodeType == XmlNodeType.Element
                    && reader.Depth == (fixedCase ? 1 : 0) && reader.Name == attributeElement)
                {
                    attributeElements++;
                    if (reader.MoveToAttribute(attributeName))
                    {
                        defaultAttribute = new(reader.Name, reader.Value, reader.IsDefault);
                        reader.MoveToElement();
                    }
                }
                if (thirdForm is not null)
                {
                    try
                    {
                        if (reader.NodeType == XmlNodeType.DocumentType
                            && fixture.Pin.Id is "valid-sa-091" or "ibm-valid-P54-ibm54v01.xml" or "valid-sa-069")
                            thirdForm.ObserveDeclarations(fixture.Files[fixture.Pin.Input.Path],
                                fixture.Pin.Id == "ibm-valid-P54-ibm54v01.xml", fixture.Pin.Id == "valid-sa-069");
                        thirdForm.Observe(reader);
                    }
                    catch (Exception e) when (e is XmlException or IOException or ArgumentException or InvalidOperationException or NotSupportedException)
                    {
                        thirdFormResult = new("unsupported", Clip(e.Message));
                        thirdForm = null;
                    }
                }
            }
            if (!hasDtd) throw new IOException("No DTD grammar observed; validity is not established.");
            eof = reader.EOF;
            if (!eof) throw new IOException("Reader did not reach EOF.");
            stage = "complete";
        }
        catch (Exception e) when (e is XmlException or IOException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            detail = Clip(e.Message);
            classification = resolver.Rejected || HasPolicyCause(e)
                ? "policy-resource" : e is XmlException ? "syntax" : "harness";
        }
        // Native validation may translate resolver/limit failures into events rather than throw.
        if (resolver.Rejected || policyFailure) classification = "policy-resource";
        bool dependenciesComplete = resolver.Complete(fixture.Pin.Dependencies);
        if (classification == "schema-validity" && !dependenciesComplete)
        { classification = "harness"; detail = "Expected dependency request set/count/digests not observed."; }
        if (classification == "schema-validity" && attributeName is not null
            && (attributeElements != 1 || defaultAttribute is null))
        { classification = "harness"; detail = "Exactly one actual target attribute at the required element is mandatory."; }
        if (classification == "schema-validity" && entityDefault
            && defaultAttribute != new DefaultAttributeResult("bar", "declared", false))
        { classification = "harness"; detail = "Validating root foo.bar=declared explicit provenance mismatch."; }
        if (classification == "schema-validity" && standaloneColor
            && defaultAttribute != new DefaultAttributeResult("color", "yellow", runControls))
        { classification = "harness"; detail = "Validating root animal.color value/default provenance mismatch."; }
        if (classification == "schema-validity" && standaloneClass
            && defaultAttribute != new DefaultAttributeResult("class", "NMTOKEN_with_leading_and_trailing_space", false))
        { classification = "harness"; detail = "Validating root animal.class normalization/provenance mismatch."; }
        if (classification == "schema-validity" && requiresDefault
            && defaultAttribute is not { Name: "a1", Value: "v1", IsDefault: true })
        { classification = "harness"; detail = "Validating reader default doc.a1=v1 was not observed."; }
        if (classification == "schema-validity" && fixedCase
            && (defaultAttribute is null || defaultAttribute.Name != "chapter"
                || defaultAttribute.Value != (fixedForm == 0 ? "JavaBeans" : "Introduction")
                || defaultAttribute.IsDefault != (fixedForm == 2)))
        { classification = "harness"; detail = "Exactly one actual one.chapter attribute observation required."; }
        CompoundControl? omittedControl = null;
        DerivedControls? controls = null;
        var repair = fixture.Pin.Id switch
        {
            EntityDefaultInvalidCase => (Target: "ENTITY \"7\"", Replacement: "ENTITY \"undeclared\""),
            "rmt-e2e-15g" => (Target: "&#32;", Replacement: " "),
            "rmt-e2e-15h" => (Target: "&#38;#32;", Replacement: "&#32;"),
            DuplicateEnumerationCase or DuplicateNotationCase => (Target: "(one|one)", Replacement: "(one)"),
            "o-p08fail1" => (Target: "att=\"\"", Replacement: "att=\"token\""),
            "id08" => (Target: "<root idref=\"d36d\">", Replacement: "<root id=\"d36d\" idref=\"d36d\">"),
            "id09" => (Target: "<root idrefs=\"d36 ee38\">", Replacement: "<root id=\"ee38\" idrefs=\"d36 ee38\">"),
            NotationValueCase => (Target: "<blob content-encoding = \"raw\">", Replacement: "<blob content-encoding = \"base64\">"),
            NotationNamesCase => (Target: " <!ATTLIST blob", Replacement: " <!NOTATION raw SYSTEM \"raw\">\r\n <!NOTATION ascii SYSTEM \"ascii\">\r\n <!ATTLIST blob"),
            FixedCase => (Target: "<one chapter=\"JavaBeans\">", Replacement: "<one chapter=\"Introduction\">"),
            "id05" => (Target: "#FIXED \"x23\"", Replacement: "#IMPLIED"),
            "ibm-invalid-P56-ibm56i01.xml" => (Target: "UniqueName = \"@c999\"", Replacement: "UniqueName = \"Ac999\""),
            "ibm-invalid-P56-ibm56i02.xml" => (Target: "<b attr = \"Ac999\">", Replacement: "<b attr = \"BC999\">"),
            "ibm-invalid-P32-ibm32i01.xml" => (Target: "<animal/>", Replacement: "<animal color=\"yellow\"/>"),
            "ibm-invalid-P32-ibm32i03.xml" => (Target: "class=\"   NMTOKEN_with_leading_and_trailing_space\t \"", Replacement: "class=\"NMTOKEN_with_leading_and_trailing_space\""),
            "ibm-invalid-P32-ibm32i04.xml" => (Target: "</a> <b/>\r\n<c/>\r\n\r\n</animal>", Replacement: "</a><b/><c/></animal>"),
            GroupCase => (Target: "<!ENTITY % choice1 \"(a|b\">\r\n<!ENTITY % choice2 \"|c)\">", Replacement: "<!ENTITY % choice1 \"(a|b|c)\">\r\n<!ENTITY % choice2 \"\">"),
            _ => (Target: "", Replacement: "")
        };
        if (runControls && repair.Target.Length != 0)
        {
            bool repairDependency = fixture.Pin.Id == GroupCase;
            string repairedMember = repairDependency ? GroupDtd : fixture.Pin.Input.Path;
            string original = Encoding.UTF8.GetString(fixture.Files[repairedMember]);
            string target = repair.Target;
            if (original.IndexOf(target, StringComparison.Ordinal) < 0
                || original.IndexOf(target, StringComparison.Ordinal) != original.LastIndexOf(target, StringComparison.Ordinal))
                throw new InvalidDataException("Repair target is not unique.");
            byte[] repaired = Encoding.UTF8.GetBytes(original.Replace(target, repair.Replacement, StringComparison.Ordinal));
            if (fixture.Pin.Id is "rmt-e2e-15g" or "rmt-e2e-15h")
            {
                var pin = ChildrenPins.Single(p => p.Id == fixture.Pin.Id);
                if (repaired.Length != pin.RepairedBytes || Hash(repaired) != pin.Repaired)
                    throw new InvalidDataException("Derived Element Valid children hash/length mismatch.");
            }
            if (fixture.Pin.Id == EntityDefaultInvalidCase
                && (repaired.Length != 193 || Hash(repaired) != EntityDefaultValidHash))
                throw new InvalidDataException("Derived E9b-to-E9a hash/length mismatch.");
            if (repairDependency && (repaired.Length != GroupRepairLength || Hash(repaired) != GroupRepairHash))
                throw new InvalidDataException("Derived DTD hash/length mismatch.");
            if (fixture.Pin.Id == "id05" && (repaired.Length != 178 || Hash(repaired) != IdDefaultRepairHash))
                throw new InvalidDataException("Derived ID Attribute Default hash/length mismatch.");
            if (fixture.Pin.Id is NotationValueCase or NotationNamesCase)
            {
                var pin = NotationPins[fixture.Pin.Id == NotationValueCase ? 0 : 1];
                if (repaired.Length != pin.RepairedBytes || Hash(repaired) != pin.Repaired)
                    throw new InvalidDataException("Derived Notation Attributes hash/length mismatch.");
            }
            if (fixture.Pin.Id is DuplicateEnumerationCase or DuplicateNotationCase)
            {
                var pin = DuplicateTokenPins[fixture.Pin.Id == DuplicateEnumerationCase ? 0 : 1];
                if (repaired.Length != pin.RepairedBytes || Hash(repaired) != pin.Repaired)
                    throw new InvalidDataException("Derived No Duplicate Tokens hash/length mismatch.");
            }
            var files = new Dictionary<string, byte[]>(fixture.Files, StringComparer.Ordinal)
            { [repairedMember] = repaired };
            controls = new($"Only {target} -> {repair.Replacement}; derived bytes, not a corpus member",
                Hash(repaired),
                Validate(fixture with { Pin = fixture.Pin with { Expected = "valid" } }, ordinal, false, false),
                Validate(new(fixture.Pin with { Expected = "valid" }, files, repairDependency), ordinal, true, false, fixedForm: fixedCase ? 1 : 0),
                repairDependency ? repairedMember : null);
            if (fixedCase)
            {
                byte[] omitted = Encoding.UTF8.GetBytes(original.Replace(target, "<one>", StringComparison.Ordinal));
                var omittedFiles = new Dictionary<string, byte[]>(fixture.Files, StringComparer.Ordinal)
                { [repairedMember] = omitted };
                omittedControl = new(Hash(omitted), omitted.Length,
                    Validate(new(fixture.Pin with { Expected = "valid" }, omittedFiles), ordinal, true, false, fixedForm: 2));
            }
        }
        CompoundControlResults? compoundControls = null;
        if (runControls && fixture.Pin.Id == "id04")
        {
            string original = Encoding.UTF8.GetString(fixture.Files[fixture.Pin.Input.Path]);
            const string defaultTarget = "\"x23\"", rootTarget = "<!DOCTYPE root [\n";
            foreach (string target in new[] { defaultTarget, rootTarget })
                if (original.IndexOf(target, StringComparison.Ordinal) < 0
                    || original.IndexOf(target, StringComparison.Ordinal) != original.LastIndexOf(target, StringComparison.Ordinal))
                    throw new InvalidDataException("Compound repair target is not unique.");
            CompoundControl Observe(int form)
            {
                string text = original;
                if (form is 1 or 3) text = text.Replace(defaultTarget, "#IMPLIED", StringComparison.Ordinal);
                if (form is 2 or 3) text = text.Replace(rootTarget, rootTarget + "    <!ELEMENT root ANY>\n", StringComparison.Ordinal);
                byte[] content = Encoding.UTF8.GetBytes(text);
                var pin = CompoundPins[form];
                if (content.Length != pin.Bytes || Hash(content) != pin.Hash)
                    throw new InvalidDataException("Compound derived hash/length mismatch.");
                var files = new Dictionary<string, byte[]>(fixture.Files, StringComparer.Ordinal)
                { [fixture.Pin.Input.Path] = content };
                var observation = Validate(new(fixture.Pin with { Expected = form is 0 or 3 ? "valid" : "invalid" }, files),
                    ordinal, form != 0, false, form);
                return new(Hash(content), content.Length, observation);
            }
            compoundControls = new(Observe(0), Observe(1), Observe(2), Observe(3));
        }
        // A warning is never validity-error proof. Only i04 requires three errors (one per
        // direct whitespace group); all earlier invalid controls still require exactly one.
        // Both clean syntax EOF and a successful single-rule repair are mandatory.
        int expectedErrors = fixture.Pin.Id == "ibm-invalid-P32-ibm32i04.xml" ? 3 : 1;
        bool attributed = repair.Target.Length != 0 && errors == expectedErrors
            && controls is { Syntax.Status: "pass", Repaired.Status: "pass" };
        if (fixture.Pin.Id == NotationNamesCase)
        {
            // Count alone cannot establish two independently undeclared notation names.
            var actual = diagnostics.Where(d => d.Severity == "Error").ToArray();
            attributed = repair.Target.Length != 0 && errors == 2 && actual.Length == 2
                && actual.Count(d => d.Message.Contains("'raw'", StringComparison.Ordinal)
                    && !d.Message.Contains("'ascii'", StringComparison.Ordinal)) == 1
                && actual.Count(d => d.Message.Contains("'ascii'", StringComparison.Ordinal)
                    && !d.Message.Contains("'raw'", StringComparison.Ordinal)) == 1
                && actual[0].Message != actual[1].Message
                && controls is { Syntax.Status: "pass", Repaired.Status: "pass" };
        }
        if (fixedCase) attributed &= omittedControl is { Observation.Status: "pass" };
        if (fixture.Pin.Id == "id04")
        {
            // Partial controls admit exactly one actual error only for their authenticated form.
            // Original attribution compares actual isolated diagnostics, not localized message literals.
            bool isolated = !runControls && compoundForm is 1 or 2 && errors == 1
                && diagnostics.Count == 1 && diagnostics[0].Severity == "Error"
                && diagnostics[0].Line == (compoundForm == 1 ? 11 : 4)
                && diagnostics[0].Position > 0;
            bool pair = false;
            if (compoundControls is { Syntax.Observation.Status: "pass", DefaultOnly.Observation.Status: "pass",
                RootOnly.Observation.Status: "pass", Both.Observation.Status: "pass" } cc && errors == 2)
            {
                var root = cc.DefaultOnly.Observation.Diagnostics.Single();
                var id = cc.RootOnly.Observation.Diagnostics.Single();
                pair = root.Message != id.Message
                    && diagnostics.Count(d => d.Message == root.Message && d.Line == root.Line && d.Position == root.Position) == 1
                    && diagnostics.Count(d => d.Message == id.Message && d.Line == id.Line - 1 && d.Position == id.Position) == 1;
            }
            attributed = isolated || pair;
        }
        bool matched = eof && classification == "schema-validity" && dependenciesComplete
            && diagnostics.All(d => d.Severity == "Error")
            && (fixture.Pin.Expected == "valid" ? errors == 0 : attributed);
        if (thirdForm is not null)
        {
            if (!matched || !validating || fixture.Pin.Expected != "valid")
                thirdFormResult = new("withheld", "Successful validating EOF and authenticated dependencies required.");
            else
            {
                try
                {
                    byte[] canonical = thirdForm.Finish();
                    thirdFormResult = new("actual-third-form-utf8", "Bounded finite subset only; not compared to OUTPUT3.",
                        Convert.ToBase64String(canonical), Hash(canonical), canonical.Length);
                }
                catch (Exception e) when (e is IOException or ArgumentException or InvalidOperationException or NotSupportedException)
                { thirdFormResult = new("unsupported", Clip(e.Message)); }
            }
        }
        // This profile is admitted end-to-end, not merely as a validity observation.
        if (fixture.Pin.Id == "valid-sa-069")
            matched &= model is not null && thirdFormResult.Classification == "actual-third-form-utf8";
        if (fixture.Pin.Id == "rmt-e2e-24")
            matched &= model is not null && thirdFormResult.Classification == "actual-third-form-utf8"
                && thirdFormResult.Bytes == 39
                && thirdFormResult.Sha256 == "16f7edb164ba2fc480e3fb4874a8facfefe659266865512c767a1eecb7c31c44"
                && thirdFormResult.Utf8Base64 == Convert.ToBase64String(Encoding.UTF8.GetBytes("<foo>You can use ]]&gt; or ]]&gt;</foo>"));
        return new(fixture.Pin.Id, fixture.Pin.Expected, fixture.Pin.Rule, matched ? "pass" : "fail", stage,
            !validating && classification == "schema-validity" ? "nonvalidating-syntax" : classification,
            eof, errors, diagnostics, resolver.Requests, detail, controls, thirdFormResult, defaultAttribute, compoundControls, omittedControl);
    }

    private static IReadOnlyDictionary<string, ThirdFormWriter.ContentModel>? ThirdFormModel(Fixture fixture)
    {
        // Independent exact eligibility allowlist, not an inference from Expected=valid.
        var p = fixture.Pin;
        if (p.Expected != "valid") return null;
        if (p.Id == "rmt-e2e-24")
            return p.Input.Path == "xmlconf/eduni/errata-2e/E24.xml"
                && p.Input.Length == 96
                && p.Input.Sha256 == "39682dc4e8210578ec916631d05867c0154e256f49718ab1c2ccf543cc718174"
                && p.Dependencies.Length == 0 && fixture.Files.Count == 1
                && fixture.Files[p.Input.Path].Length == 96
                && Hash(fixture.Files[p.Input.Path]) == "39682dc4e8210578ec916631d05867c0154e256f49718ab1c2ccf543cc718174"
                ? new Dictionary<string, ThirdFormWriter.ContentModel>(StringComparer.Ordinal)
                    { ["foo"] = ThirdFormWriter.ContentModel.Any }
                : null;
        if (p.Id == "valid-sa-069")
            return p.Input.Path == "xmlconf/xmltest/valid/sa/069.xml"
                && p.Dependencies.Length == 0 && fixture.Files.Count == 1
                && fixture.Files[p.Input.Path].Length == 93
                && Hash(fixture.Files[p.Input.Path]) == "66e4c40d6eda52f783783480d85929f3bc145fdb4f059d159c70a707d6b720d2"
                ? new Dictionary<string, ThirdFormWriter.ContentModel>(StringComparer.Ordinal)
                    { ["doc"] = ThirdFormWriter.ContentModel.Mixed }
                : null;
        return (p.Id, p.Input.Path, Hash(fixture.Files[p.Input.Path])) switch
        {
            ("valid-sa-078", "xmlconf/xmltest/valid/sa/078.xml",
                "7c3d10a81827dd1b76f1b03b0b0fcbcfc6a3127bd1786ad0471f76d9db8202d3") when p.Dependencies.Length == 0 =>
                new Dictionary<string, ThirdFormWriter.ContentModel>(StringComparer.Ordinal) { ["doc"] = ThirdFormWriter.ContentModel.Mixed },
            ("valid-ext-sa-001", "xmlconf/xmltest/valid/ext-sa/001.xml",
                "4844b0782236032a6232da17cd6907300b7aa94c7156b440bad41ab971d0024f") when
                p.Dependencies.Length == 1
                && p.Dependencies[0].Path == "xmlconf/xmltest/valid/ext-sa/001.ent"
                && Hash(fixture.Files[p.Dependencies[0].Path]) == "88e850796c1971e0a772e56fff14bb1bbf38bbca4278129b89eb9b51c0466142" =>
                new Dictionary<string, ThirdFormWriter.ContentModel>(StringComparer.Ordinal) { ["doc"] = ThirdFormWriter.ContentModel.Mixed },
            ("valid-not-sa-007", "xmlconf/xmltest/valid/not-sa/007.xml",
                "8d7dfd7e48e0137737b830e16c37633e1993b770fddbf0259ff8cf2514367511") when
                p.Dependencies.Length == 1
                && p.Dependencies[0].Path == "xmlconf/xmltest/valid/not-sa/007.ent"
                && Hash(fixture.Files[p.Dependencies[0].Path]) == "cf4639ae052de30278cf41f5f15f6e4f1b8f73fec3934061ddeda1ce66bdf851" =>
                new Dictionary<string, ThirdFormWriter.ContentModel>(StringComparer.Ordinal) { ["doc"] = ThirdFormWriter.ContentModel.Mixed },
            ("valid-not-sa-005", "xmlconf/xmltest/valid/not-sa/005.xml",
                "0b1a5f842a0debc4f027c3e16662a9e19a5bfa053f554ffb73ff3e92fca879a8") when
                p.Dependencies.Length == 2
                && p.Dependencies[0].Path == "xmlconf/xmltest/valid/not-sa/005-1.ent"
                && Hash(fixture.Files[p.Dependencies[0].Path]) == "40fdf576937b66e503d956146747fcac69fc7f50e23ed4af7a3a4169ae908113"
                && p.Dependencies[1].Path == "xmlconf/xmltest/valid/not-sa/005-2.ent"
                && Hash(fixture.Files[p.Dependencies[1].Path]) == "ed6b0fb3986c93740daaffb2d8a85bb8dfca17b644869d1823991dbcfaf0384b" =>
                new Dictionary<string, ThirdFormWriter.ContentModel>(StringComparer.Ordinal) { ["doc"] = ThirdFormWriter.ContentModel.ElementOnly },
            ("sa01", "xmlconf/sun/valid/sa01.xml",
                "777ee7b988f8c61b4732802c9c9537322ea92656bafafb3ec3fb0f9059a2738b") when p.Dependencies.Length == 0 =>
                new Dictionary<string, ThirdFormWriter.ContentModel>(StringComparer.Ordinal) { ["root"] = ThirdFormWriter.ContentModel.ElementOnly, ["child"] = ThirdFormWriter.ContentModel.Mixed },
            ("valid-sa-091", "xmlconf/xmltest/valid/sa/091.xml",
                "c0747b2aa09bbb96d70b03bfba6a9585e32b61492a4fa2c858d5d4439f0b3278") when p.Dependencies.Length == 0 =>
                new Dictionary<string, ThirdFormWriter.ContentModel>(StringComparer.Ordinal) { ["doc"] = ThirdFormWriter.ContentModel.Mixed },
            ("ibm-valid-P54-ibm54v01.xml", "xmlconf/ibm/valid/P54/ibm54v01.xml",
                "dec5604c178f9f1bb6be67d72c6bd3d07cf555e1fa4d0a281cd19aed32472370") when p.Dependencies.Length == 0 =>
                new Dictionary<string, ThirdFormWriter.ContentModel>(StringComparer.Ordinal)
                {
                    ["root"] = ThirdFormWriter.ContentModel.Any, ["a"] = ThirdFormWriter.ContentModel.Mixed, ["b"] = ThirdFormWriter.ContentModel.Mixed, ["c"] = ThirdFormWriter.ContentModel.Mixed,
                    ["d"] = ThirdFormWriter.ContentModel.Mixed, ["e"] = ThirdFormWriter.ContentModel.Mixed, ["f"] = ThirdFormWriter.ContentModel.Mixed, ["g"] = ThirdFormWriter.ContentModel.Mixed,
                    ["h"] = ThirdFormWriter.ContentModel.Mixed, ["i"] = ThirdFormWriter.ContentModel.Mixed, ["j"] = ThirdFormWriter.ContentModel.Mixed, ["k"] = ThirdFormWriter.ContentModel.Mixed
                },
            _ => null
        };
    }

    internal sealed class FixtureResolver : XmlResolver
    {
        private readonly Dictionary<string, byte[]> allowed = new(StringComparer.Ordinal);
        private readonly string origin;
        private readonly string inputUri;
        private readonly string[] requestOrder;
        private int servedBytes;
        private readonly bool repairedDependency;
        internal List<Request> Requests { get; } = [];
        internal bool Rejected { get; private set; }
        internal FixtureResolver(Fixture fixture, int ordinal)
        {
            origin = $"https://dtd-fixture-{ordinal}.invalid/";
            inputUri = Origin(fixture.Pin.Input.Path).AbsoluteUri;
            requestOrder = fixture.Pin.Dependencies.Select(p => Origin(p.Path).AbsoluteUri).ToArray();
            repairedDependency = fixture.RepairedDependency;
            if (repairedDependency && (fixture.Pin.Id != GroupCase || fixture.Pin.Expected != "valid"
                || fixture.Pin.Input.Path != "xmlconf/ibm/invalid/P49/ibm49i01.xml"
                || Hash(fixture.Files[fixture.Pin.Input.Path]) != "661c2dbd6832dc4af639b95173619b7e9588bf0e82520f1cc3e8b2dcf8c4aa59"
                || fixture.Pin.Dependencies.Length != 1 || fixture.Pin.Dependencies[0] != new DtdFilePin(GroupDtd,
                    "c901bd03f969cde24ceb93e67bea2cc78fba62d21ff6d345d3b818efc4c70f6a", 241)))
                throw new InvalidDataException("Derived dependency outside exact repaired control.");
            foreach (var file in fixture.Pin.Dependencies)
            {
                byte[] content = fixture.Files[file.Path];
                if (repairedDependency && (content.Length != GroupRepairLength || Hash(content) != GroupRepairHash))
                    throw new InvalidDataException("Derived dependency authentication failed before serving.");
                allowed.Add(Origin(file.Path).AbsoluteUri, content);
            }
        }
        internal bool Complete(DtdFilePin[] dependencies) => !Rejected && Requests.Count == dependencies.Length
            && dependencies.Select((pin, i) => Requests[i].Uri == Origin(pin.Path).AbsoluteUri
                && Requests[i].Status == (repairedDependency ? "served-derived-repair-bytes" : "served-authenticated-bytes")
                && Requests[i].Bytes == (repairedDependency ? GroupRepairLength : pin.Length)
                && string.Equals(Requests[i].Sha256, repairedDependency ? GroupRepairHash : pin.Sha256, StringComparison.OrdinalIgnoreCase)).All(match => match);
        internal Uri Origin(string path) => new(origin + string.Join("/", path.Split('/').Select(Uri.EscapeDataString)));
        public override ICredentials? Credentials { set { if (value is not null) throw Reject("", "Credentials forbidden."); } }
        public override Uri ResolveUri(Uri? baseUri, string? relativeUri)
        {
            if (relativeUri is null || relativeUri.Length > 2048) throw Reject("", "URI limit/null");
            if (!Uri.TryCreate(relativeUri, UriKind.Absolute, out var resolved)
                && (baseUri is null || !Uri.TryCreate(baseUri, relativeUri, out resolved)))
                throw Reject(relativeUri, "Invalid URI");
            // XmlReader also resolves the supplied input base URI during construction.
            // It is never available from GetEntity as a dependency.
            if (!(baseUri is null && resolved.AbsoluteUri == inputUri) && !allowed.ContainsKey(resolved.AbsoluteUri))
                throw Reject(resolved.AbsoluteUri, "Not allowlisted");
            return resolved;
        }
        public override object GetEntity(Uri absoluteUri, string? role, Type? ofObjectToReturn)
        {
            if (Requests.Count >= RequestLimit) throw Reject(absoluteUri.AbsoluteUri, "Request limit");
            // Enforce single-use ordered retrieval BEFORE returning any bytes, for every case.
            // This establishes served-byte order, not the caller's original URI spelling/base provenance.
            if (Rejected || Requests.Count >= requestOrder.Length || absoluteUri.AbsoluteUri != requestOrder[Requests.Count])
                throw Reject(absoluteUri.AbsoluteUri, "Unexpected dependency request order/reuse");
            if ((ofObjectToReturn is not null && ofObjectToReturn != typeof(Stream))
                || !allowed.TryGetValue(absoluteUri.AbsoluteUri, out var bytes))
                throw Reject(absoluteUri.AbsoluteUri, "Not allowlisted/type");
            if (bytes.Length > TotalLimit - servedBytes) throw Reject(absoluteUri.AbsoluteUri, "Served byte limit");
            servedBytes += bytes.Length;
            if (repairedDependency && (bytes.Length != GroupRepairLength || Hash(bytes) != GroupRepairHash))
                throw Reject(absoluteUri.AbsoluteUri, "Derived dependency changed before serving");
            Requests.Add(new(absoluteUri.AbsoluteUri, repairedDependency ? "served-derived-repair-bytes" : "served-authenticated-bytes", bytes.Length, Hash(bytes)));
            return new MemoryStream(bytes, false);
        }
        private PolicyError Reject(string uri, string reason)
        {
            Rejected = true;
            if (Requests.Count < RequestLimit) Requests.Add(new(Clip(uri), "rejected: " + reason, 0, null));
            return new PolicyError(reason);
        }
    }

    private static bool HasPolicyCause(Exception e) => e is PolicyError || Selection.PolicyReason(e) is not null || (e.InnerException is not null && HasPolicyCause(e.InnerException));
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    private static string Clip(string text) => text.Length <= TextLimit ? text : text[..TextLimit];
    private static void CheckPath(string path)
    {
        if (path.Length is 0 or > 1024 || path.Contains('\\') || path.Contains(':')
            || path.Split('/').Any(p => p.Length == 0 || p is "." or ".." || p.Any(char.IsControl)))
            throw new InvalidDataException("Unsafe member path.");
    }
}
