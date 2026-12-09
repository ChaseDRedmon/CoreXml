using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Text.Xml;
using System.Text.Xml.Internal.Reader;
using System.Xml;
using System.Xml.Linq;
using XmlTools.Shared.HistoricalNativeReader;

namespace XmlConformance;

internal static class EditionMatrix
{
    private const string PinnedArchive = "f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb";
    private const int CaseCharacters = 16 * 1024 * 1024;
    private const int ExecutionLimit = 10000;
    // Reserve the full per-case character allowance; this is not a CPU-time budget.
    private const long WorkLimit = (long)ExecutionLimit * CaseCharacters;
    private sealed record ProductionOutcome(string Outcome, string? ExceptionType,
        int? LineNumber, int? LinePosition, string? SourceUri);

    private sealed record ReferenceObservation(string NodeType, string Name, string Context, string? AttributeName,
        int? LineNumber, int? LinePosition);
    private sealed record EventOutcome(bool ReachedEof, string ReadState, int ReferenceCount,
        IReadOnlyList<ReferenceObservation> References, IReadOnlyList<ReferenceObservation> AttributeSegments,
        string Attribution);

    private sealed record Result(int Ordinal, string Id, string Status, string Reason,
        Dictionary<string, string> Attributes, string? InputSha256, string CoverageStatus, string CoverageReason)
    {
        // A hash is assigned only when Evaluate is invoked (or its result reused).
        // Coverage, optionality and exclusions are not execution outcomes.
        public string? OriginalCoverageStatus { get; init; }
        public string? OriginalCoverageReason { get; init; }
        public ProductionOutcome? ProductionEvaluation { get; init; }
        public EventOutcome? EventEvaluation { get; init; }
        public string ExecutionStatus => InputSha256 is null ? "not-run" : Status switch
        {
            "pass" => "pass",
            "fail" => "mismatch",
            "policy-excluded" => "policy-excluded",
            _ => "indeterminate"
        };
    }

    internal static int Run(string[] args)
    {
        try
        {
            if (args.Length < 3 || args[1].StartsWith("--", StringComparison.Ordinal)
                || args[2].StartsWith("--", StringComparison.Ordinal)) throw new ArgumentException(Usage);
            string manifest = Path.GetFullPath(args[1]);
            string root = Path.GetDirectoryName(manifest)!;
            string? overlayPath = null, archivePath = null, engine = null, baselinePath = null;
            var selected = new HashSet<string>(StringComparer.Ordinal);
            bool allApplicable = false, historicalEditions = false, simpleAttributes = false, contentModels = false, textEntities = false;
            bool tokenXml10VersionNumbers = false, probeOptionalEncodings = false, probeInternalDtdValidity = false;
            bool productionShortRead = false, productionStructuredOutcomes = false, productionDecodedTextReader = false;
            bool productionNativeReader = false, productionEventReader = false, productionFourthEdition = false;
            for (int i = 3; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--production-fourth-edition", StringComparison.Ordinal))
                {
                    if (productionFourthEdition) throw new ArgumentException("Duplicate --production-fourth-edition.");
                    productionFourthEdition = true; continue;
                }
                if (string.Equals(args[i], "--production-event-reader", StringComparison.Ordinal))
                {
                    if (productionEventReader) throw new ArgumentException("Duplicate --production-event-reader.");
                    productionEventReader = true; continue;
                }
                if (string.Equals(args[i], "--production-native-reader", StringComparison.Ordinal))
                {
                    if (productionNativeReader) throw new ArgumentException("Duplicate --production-native-reader.");
                    productionNativeReader = true; continue;
                }
                if (string.Equals(args[i], "--production-decoded-text-reader", StringComparison.Ordinal))
                {
                    if (productionDecodedTextReader) throw new ArgumentException("Duplicate --production-decoded-text-reader.");
                    productionDecodedTextReader = true; continue;
                }
                if (string.Equals(args[i], "--production-structured-outcomes", StringComparison.Ordinal))
                {
                    if (productionStructuredOutcomes) throw new ArgumentException("Duplicate --production-structured-outcomes.");
                    productionStructuredOutcomes = true; continue;
                }
                if (string.Equals(args[i], "--production-short-read", StringComparison.Ordinal))
                {
                    if (productionShortRead) throw new ArgumentException("Duplicate --production-short-read.");
                    productionShortRead = true; continue;
                }
                if (string.Equals(args[i], "--probe-internal-dtd-validity", StringComparison.Ordinal) && !probeInternalDtdValidity)
                { probeInternalDtdValidity = true; continue; }
                if (string.Equals(args[i], "--probe-optional-encodings", StringComparison.Ordinal) && !probeOptionalEncodings)
                { probeOptionalEncodings = true; continue; }
                if (string.Equals(args[i], "--token-xml10-version-numbers", StringComparison.Ordinal))
                {
                    if (tokenXml10VersionNumbers) throw new ArgumentException("Duplicate --token-xml10-version-numbers.");
                    tokenXml10VersionNumbers = true; continue;
                }
                if (string.Equals(args[i], "--xml11-text-entities", StringComparison.Ordinal) && !textEntities)
                { textEntities = true; continue; }
                if (string.Equals(args[i], "--xml11-content-models", StringComparison.Ordinal) && !contentModels)
                { contentModels = true; continue; }
                if (string.Equals(args[i], "--xml11-simple-attributes", StringComparison.Ordinal) && !simpleAttributes)
                { simpleAttributes = true; continue; }
                if (string.Equals(args[i], "--authenticated-historical-editions", StringComparison.Ordinal) && !historicalEditions)
                { historicalEditions = true; continue; }
                if (string.Equals(args[i], "--all-applicable", StringComparison.Ordinal) && !allApplicable)
                { allApplicable = true; continue; }
                if (i + 1 == args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                    throw new ArgumentException(Usage);
                string option = args[i];
                string value = args[++i];
                switch (option)
                {
                    case "--overlay" when overlayPath is null: overlayPath = value; break;
                    case "--baseline-report" when baselinePath is null: baselinePath = value; break;
                    case "--archive" when archivePath is null: archivePath = value; break;
                    case "--engine" when engine is null && value is "production" or "experimental" or "decoded" or "decoded-xml11": engine = value; break;
                    case "--case" when selected.Count < 32 && !string.IsNullOrWhiteSpace(value) && selected.Add(value): break;
                    default: throw new ArgumentException(Usage);
                }
            }
            if ((allApplicable && selected.Count != 0)
                || (engine is null) != (!allApplicable && selected.Count == 0))
                throw new ArgumentException("Behavior requires --engine and either --all-applicable or 1–32 unique --case IDs, never both.");
            if (productionFourthEdition && (!string.Equals(engine, "production", StringComparison.Ordinal) || archivePath is null
                || (!allApplicable && selected.Count == 0) || productionNativeReader || productionDecodedTextReader
                || productionEventReader || baselinePath is not null || probeOptionalEncodings || probeInternalDtdValidity
                || tokenXml10VersionNumbers || simpleAttributes || contentModels || textEntities))
                throw new ArgumentException("--production-fourth-edition requires --engine production, pinned --archive and --case or --all-applicable; native, decoded, event, baseline, probes and other-engine switches are incompatible; only the canonical misc overlay is admitted.");
            if (productionFourthEdition) productionStructuredOutcomes = true;
            if (productionEventReader && (!string.Equals(engine, "production", StringComparison.Ordinal) || archivePath is null
                || selected.Count == 0 || allApplicable || productionNativeReader || productionDecodedTextReader
                || baselinePath is not null || historicalEditions
                || probeOptionalEncodings || probeInternalDtdValidity || tokenXml10VersionNumbers
                || simpleAttributes || contentModels || textEntities))
                throw new ArgumentException("--production-event-reader requires production, pinned --archive and 1–32 explicit --case IDs; native, decoded, baseline, historical, all-applicable and probe/other-engine switches are incompatible; only the canonical misc overlay is admitted.");
            if (productionEventReader) productionStructuredOutcomes = true;
            if (productionNativeReader && (!string.Equals(engine, "production", StringComparison.Ordinal) || productionDecodedTextReader))
                throw new ArgumentException("--production-native-reader requires production behavior and is incompatible with the decoded observer.");
            if (productionDecodedTextReader && (!string.Equals(engine, "production", StringComparison.Ordinal) || archivePath is null
                || selected.Count == 0 || allApplicable || productionShortRead || probeOptionalEncodings
                || probeInternalDtdValidity || historicalEditions || baselinePath is not null
                || tokenXml10VersionNumbers || simpleAttributes || contentModels || textEntities))
                throw new ArgumentException("--production-decoded-text-reader requires production, pinned --archive and 1–32 explicit --case IDs; short-read, probes, historical, baseline, all-applicable and other engine switches are incompatible. Stream transport comparison is not supported.");
            // This separate route always retains actual outcomes, including decoding/policy exclusions.
            if (productionDecodedTextReader) productionStructuredOutcomes = true;
            if (productionStructuredOutcomes && (!string.Equals(engine, "production", StringComparison.Ordinal) || (!allApplicable && selected.Count == 0)))
                throw new ArgumentException("--production-structured-outcomes requires --engine production and --case or --all-applicable.");
            if (productionShortRead && (!string.Equals(engine, "production", StringComparison.Ordinal) || archivePath is null
                || (!allApplicable && selected.Count == 0) || probeOptionalEncodings || probeInternalDtdValidity
                || (historicalEditions && !productionFourthEdition) || baselinePath is not null))
                throw new ArgumentException("--production-short-read requires --engine production, pinned --archive and --case or --all-applicable; probes, historical editions and --baseline-report are incompatible (the legacy transition ledger is not comparable).");
            if (tokenXml10VersionNumbers && (!string.Equals(engine, "experimental", StringComparison.Ordinal) || (!allApplicable && selected.Count == 0)
                || simpleAttributes || contentModels || textEntities))
                throw new ArgumentException("--token-xml10-version-numbers requires --engine experimental and behavioral selection; XML 1.1 flags are incompatible.");
            if (textEntities && !string.Equals(engine, "decoded-xml11", StringComparison.Ordinal))
                throw new ArgumentException("--xml11-text-entities requires --engine decoded-xml11 and behavioral selection.");
            if (contentModels && !string.Equals(engine, "decoded-xml11", StringComparison.Ordinal))
                throw new ArgumentException("--xml11-content-models requires --engine decoded-xml11 and behavioral selection.");
            if (simpleAttributes && !string.Equals(engine, "decoded-xml11", StringComparison.Ordinal))
                throw new ArgumentException("--xml11-simple-attributes requires --engine decoded-xml11 and behavioral selection.");
            if (probeOptionalEncodings && (!string.Equals(engine, "decoded", StringComparison.Ordinal) || archivePath is null || allApplicable
                || baselinePath is not null || historicalEditions
                || selected.Count == 0 || selected.Any(id => !OptionalEncodingProbe.Supports(id))))
                throw new ArgumentException("--probe-optional-encodings requires --engine decoded, pinned --archive and explicit Japanese optional encoding --case IDs only; all-applicable, baseline and historical options are forbidden.");
            if (probeInternalDtdValidity && (!string.Equals(engine, "production", StringComparison.Ordinal) || archivePath is null
                || selected.Count == 0 || allApplicable || baselinePath is not null || historicalEditions
                || probeOptionalEncodings || tokenXml10VersionNumbers || simpleAttributes || contentModels || textEntities))
                throw new ArgumentException("--probe-internal-dtd-validity requires production, pinned --archive and 1–32 explicit --case IDs; other probe/engine, baseline, historical and all-applicable switches are forbidden.");
            if (historicalEditions && archivePath is null)
                throw new ArgumentException("--authenticated-historical-editions requires pinned --archive provenance.");
            if (string.Equals(engine, "decoded-xml11", StringComparison.Ordinal) && (archivePath is null || baselinePath is not null || historicalEditions))
                throw new ArgumentException("decoded-xml11 requires --archive and forbids baseline/historical comparison options.");
            using var archiveVerification = archivePath is null ? null
                : new MatrixArchiveVerification(archivePath, PinnedArchive);
            var snapshot = new MatrixSnapshot(root);
            byte[] manifestBytes = snapshot.Read(new Uri(manifest));
            using var source = new MemoryStream(manifestBytes, false);
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Parse, XmlResolver = snapshot,
                MaxCharactersInDocument = MatrixSnapshot.TotalLimit,
                MaxCharactersFromEntities = MatrixSnapshot.TotalLimit
            };
            // Preflight expanded element/attribute quotas before retaining an XML tree.
            using (var preflight = XmlReader.Create(source, settings, manifest))
            {
                int expandedCases = 0;
                long expandedAttributes = 0;
                while (preflight.Read())
                {
                    if (preflight.NodeType != XmlNodeType.Element) continue;
                    if (string.Equals(preflight.Name, "TEST", StringComparison.Ordinal) && ++expandedCases > 10000)
                        throw new InvalidDataException("Catalog exceeds 10000 expanded cases.");
                    if (preflight.MoveToFirstAttribute())
                    {
                        do
                        {
                            expandedAttributes += preflight.Name.Length + preflight.Value.Length;
                            if (expandedAttributes > MatrixSnapshot.AttributeLimit)
                                throw new InvalidDataException("Expanded catalog attribute text exceeds limit.");
                        } while (preflight.MoveToNextAttribute());
                        preflight.MoveToElement();
                    }
                }
            }
            source.Position = 0;
            using var reader = XmlReader.Create(source, settings, manifest);
            var document = XDocument.Load(reader);
            var cases = Catalog.Validate(document);
            if (cases.Count > 10000) throw new InvalidDataException("Catalog exceeds 10000 cases.");
            long attributeCharacters = 0;
            var attributes = cases.Select(test =>
            {
                foreach (var attribute in test.Attributes())
                {
                    attributeCharacters += attribute.Name.ToString().Length + attribute.Value.Length;
                    if (attributeCharacters > MatrixSnapshot.AttributeLimit)
                        throw new InvalidDataException("Catalog attribute text exceeds limit.");
                }
                return test.Attributes().ToDictionary(a => a.Name.ToString(), a => a.Value, StringComparer.Ordinal);
            }).ToArray();
            foreach (string id in selected)
                if (cases.Count(t => string.Equals((string?)t.Attribute("ID"), id, StringComparison.Ordinal)) != 1)
                    throw new ArgumentException("Selected ID must match exactly one TEST: " + id);
            if (overlayPath is not null)
            {
                long size = new FileInfo(overlayPath).Length;
                if (size > MatrixSnapshot.FileLimit) throw new IOException("Overlay exceeds byte limit.");
                snapshot.Charge(checked((int)size));
            }
            var overlay = overlayPath is null ? null : CatalogOverlay.Apply(document, manifest, overlayPath);
            if (probeInternalDtdValidity || productionEventReader || productionFourthEdition)
            {
                const string canonicalManifest = "a10d3fc409fc0de5ea1758d2e4fe6efcbc51df6d1942c80f299dbbe085b2fd52";
                string[] canonicalIds = { "hst-bh-001", "hst-bh-002", "hst-bh-003", "hst-bh-004", "hst-bh-005", "hst-bh-006", "hst-lhs-007", "hst-lhs-008", "hst-lhs-009" };
                if (!Hash(manifestBytes).Equals(canonicalManifest, StringComparison.OrdinalIgnoreCase)
                    || (overlay is not null && (!overlay.Correction.ManifestSha256.Equals(canonicalManifest, StringComparison.OrdinalIgnoreCase)
                        || !string.Equals(overlay.Correction.FromBaseUri, "eduni/namespaces/misc/"
, StringComparison.Ordinal) || !string.Equals(overlay.Correction.ToBaseUri, "eduni/misc/"
, StringComparison.Ordinal) || !overlay.CaseIds.SequenceEqual(canonicalIds, StringComparer.Ordinal)
                        || ((productionEventReader || productionFourthEdition) && !string.Equals(overlay.Correction.Reason, "The 20130923 root catalog points its misc TESTCASES at eduni/namespaces/misc/, but the eduni-misc entity and all nine inputs reside in eduni/misc/. Change only xml:base in memory.", StringComparison.Ordinal)))))
                    throw new InvalidDataException(productionFourthEdition
                        ? "Fourth processing requires the pinned consumed manifest and only the canonical misc correction/ordered IDs (or no overlay)."
                        : "Validity probes and event observations require the pinned consumed manifest and only the canonical misc correction/ordered IDs (or no overlay).");
                var profile = EditionProfiles.All.Single(p => string.Equals(p.Id, "XML10-ed5", StringComparison.Ordinal));
                foreach (var test in cases.Where(t => probeInternalDtdValidity && selected.Contains((string)t.Attribute("ID")!)))
                    if (!string.Equals(EditionProfiles.Classify(profile, test).Status, "applicable"
, StringComparison.Ordinal) || (string?)test.Attribute("TYPE") is not ("valid" or "invalid")
                        || !string.Equals((string?)test.Attribute("ENTITIES"), "none", StringComparison.Ordinal))
                        throw new ArgumentException("Ineligible internal DTD validity case: " + (string?)test.Attribute("ID"));
            }
            if (baselinePath is not null && overlay is not null
                && !string.Equals(overlay.Correction.ManifestSha256, Hash(manifestBytes), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Historical overlay does not match consumed manifest bytes.");
            var historicalBaseline = baselinePath is null ? null
                : HistoricalCatalogIdentity.Verify(baselinePath, snapshot, attributes, overlay);
            HashSet<XElement>? historicalCohort = null;
            if (historicalEditions)
            {
                // Retain and authenticate the cited provenance as well as all consumed catalog entities.
                snapshot.Read(new Uri(Path.Combine(root, "ibm/ibm_oasis_readme.txt")));
                snapshot.Read(new Uri(Path.Combine(root, "xmltest/readme.html")));
                archiveVerification!.Verify(root, snapshot);
                historicalCohort = HistoricalEditionAdjudication.Verify(cases);
            }
            string? archiveHash = archiveVerification?.Sha256;
            var duplicateIds = cases.GroupBy(t => (string?)t.Attribute("ID"), StringComparer.Ordinal)
                .Where(g => g.Count() > 1).Select(g => g.Key!).ToHashSet(StringComparer.Ordinal);
            // Each invocation's two execution targets share one actual selected XML edition / NS10 Third parser.
            // Cache by catalog ordinal (not URI): separate cases retain their independent expectations.
            var evaluated = new Dictionary<int, (string Status, string Reason, string Hash, ProductionOutcome? Outcome)>();
            var eventOutcomes = new Dictionary<int, EventOutcome>();
            var validityInputs = new Dictionary<string, (byte[] Input, string Hash)>(StringComparer.Ordinal);
            var validityObservations = new List<object>();
            int validityFailures = 0, validityExecutions = 0;
            // Supplementary validation gets its own reservation, in addition to syntax work.
            int validityReservedExecutions = probeInternalDtdValidity ? selected.Count : 0;
            long validityReservedWork = (long)validityReservedExecutions * CaseCharacters;
            if (validityReservedExecutions > ExecutionLimit || validityReservedWork > WorkLimit)
                throw new InvalidDataException("Internal DTD validity probe budget exhausted.");
            int executions = 0;
            long reservedWork = validityReservedWork;
            var rows = new List<object>();
            var observations = new List<Result>();
            var currentTargets = new Dictionary<string, List<Result>>(StringComparer.Ordinal);
            if (probeOptionalEncodings)
            {
                // At most six unique selected originals; reserve before executing any probe.
                if (selected.Count > ExecutionLimit || (long)selected.Count * CaseCharacters > WorkLimit)
                    throw new InvalidDataException("Optional encoding probe budget exhausted.");
                executions = selected.Count;
                reservedWork = (long)selected.Count * CaseCharacters;
            }
            var optionalObservations = probeOptionalEncodings
                ? OptionalEncodingProbe.Run(manifest, root, cases, selected, snapshot, archiveVerification!) : null;
            bool failed = optionalObservations?.Any(o => !o.ExpectedObservation) == true;
            foreach (var profile in EditionProfiles.All)
            {
                var results = new List<Result>();
                int ordinal = 0;
                foreach (var test in cases)
                {
                    ordinal++;
                    string Get(string name) => (string?)test.Attribute(name) ?? "";
                    var original = EditionProfiles.Classify(profile, test);
                    bool adjudicated = historicalCohort?.Contains(test) == true;
                    var (status, reason) = adjudicated
                        ? HistoricalEditionAdjudication.Classify(profile, test) : original;
                    if (status is not ("applicable" or "not-applicable" or "policy-excluded" or "optional" or "unresolved" or "harness-error"))
                        throw new InvalidDataException("Unknown classifier status: " + status);
                    string coverageStatus = status, coverageReason = reason;
                    string? inputHash = null;
                    ProductionOutcome? productionOutcome = null;
                    // Inventory still checks paths: an absent input is never counted as applicable success.
                    try
                    {
                        if (duplicateIds.Contains(Get("ID")))
                            throw new ArgumentException("Duplicate TEST ID: " + Get("ID"));
                        Uri basis = new(manifest);
                        snapshot.Check(basis);
                        foreach (var ancestor in test.AncestorsAndSelf().Reverse())
                            if (ancestor.Attribute(XNamespace.Xml + "base") is { } value)
                            { basis = new Uri(basis, value.Value); snapshot.Check(basis); }
                        var inputUri = new Uri(basis, Get("URI"));
                        string inputPath = snapshot.Check(inputUri);
                        if ((File.GetAttributes(inputPath) & FileAttributes.Directory) != FileAttributes.None)
                            throw new IOException("Test input must be a file.");
                        if (!probeOptionalEncodings && (allApplicable || selected.Contains(Get("ID"))) && string.Equals(status, "applicable", StringComparison.Ordinal))
                        {
                            // The legacy selector identifies the one implemented behavior target without
                            // assuming another worker's profile IDs. Other recommendations remain inventory.
                            string? skip = Selection.SkipReason(Get("TYPE"), Get("RECOMMENDATION"), Get("VERSION"),
                                Get("EDITION"), Get("NAMESPACE"), Get("ENTITIES"));
                            if (productionFourthEdition)
                                skip = Selection.FourthSkipReason(Get("TYPE"), Get("RECOMMENDATION"), Get("VERSION"),
                                    Get("EDITION"), Get("NAMESPACE"), Get("ENTITIES"), adjudicated);
                            if (string.Equals(engine, "decoded-xml11", StringComparison.Ordinal)) skip = EditionProfiles.Xml11SkipReason(test);
                            bool implementedTarget = productionFourthEdition
                                ? profile.Id is "XML10-ed4" or "NS10-ed3"
                                : string.Equals(engine, "decoded-xml11"
, StringComparison.Ordinal) ? profile.Id is "XML11-ed2" or "NS11-ed2"
                                : !string.Equals(profile.ExecutionPolicy, "inventory-only", StringComparison.Ordinal);
                            if (!implementedTarget) { status = "not-evaluated"; reason = productionFourthEdition
                                ? "Selected Fourth mode targets only XML10-ed4/NS10-ed3; other rows remain inventory-only."
                                : string.Equals(engine, "decoded-xml11"
, StringComparison.Ordinal) ? "Selected engine targets only XML11-ed2/NS11-ed2; no historical or XML 1.0 execution."
                                : profile.AvailabilityReason; }
                            else if (skip is not null) { status = "not-evaluated"; reason = skip; }
                            else
                            {
                                if (evaluated.TryGetValue(ordinal, out var previous))
                                    (status, reason, inputHash, productionOutcome) = previous;
                                else if (executions >= ExecutionLimit - validityReservedExecutions || reservedWork > WorkLimit - CaseCharacters)
                                {
                                    status = "not-evaluated"; reason = "Global execution/work reservation budget exhausted.";
                                    failed = true;
                                }
                                else
                                {
                                    byte[] input = snapshot.Read(inputUri);
                                    inputHash = Hash(input);
                                    if (probeInternalDtdValidity && selected.Contains(Get("ID")))
                                        validityInputs.Add(Get("ID"), (input, inputHash));
                                    executions++; reservedWork += CaseCharacters;
                                    if (productionEventReader)
                                    {
                                        // Authenticate the consumed catalog and original bytes before attribution.
                                        archiveVerification!.Verify(root, snapshot);
                                        bool originalE13 = string.Equals(Get("ID"), "rmt-e3e-13"
, StringComparison.Ordinal) && string.Equals(inputPath, Path.GetFullPath(Path.Combine(root, "eduni/errata-3e/E13.xml"))
, StringComparison.Ordinal) && input.Length == 252
                                            && string.Equals(inputHash, "40470ff5f2281476ed4521e066d85122e9cc240f1fa916f97bd095644540fa14", StringComparison.Ordinal);
                                        (status, reason) = EvaluateEvents(input, productionShortRead, originalE13,
                                            out productionOutcome, out var eventOutcome);
                                        eventOutcomes.Add(ordinal, eventOutcome);
                                    }
                                    else
                                        (status, reason) = EvaluateObserved(input, engine!, Get("TYPE"), out productionOutcome,
                                            simpleAttributes, contentModels, textEntities, tokenXml10VersionNumbers, productionShortRead, productionStructuredOutcomes, productionDecodedTextReader, productionNativeReader, productionFourthEdition);
                                    evaluated.Add(ordinal, (status, reason, inputHash, productionOutcome));
                                }
                            }
                        }
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or UriFormatException)
                    { status = "harness-error"; reason = e.Message; productionOutcome = null; }
                    failed |= status is "fail" or "harness-error" || string.Equals(coverageStatus, "harness-error", StringComparison.Ordinal);
                    results.Add(new(ordinal, Get("ID"), status, reason,
                        attributes[ordinal - 1], inputHash, coverageStatus, coverageReason)
                    {
                        OriginalCoverageStatus = adjudicated ? original.Status : null,
                        OriginalCoverageReason = adjudicated ? original.Reason : null,
                        ProductionEvaluation = productionOutcome,
                        EventEvaluation = productionEventReader && inputHash is not null
                            && eventOutcomes.TryGetValue(ordinal, out var retainedEvents) ? retainedEvents : null
                    });
                }
                observations.AddRange(results);
                if (profile.Id is "XML10-ed5" or "NS10-ed3") currentTargets.Add(profile.Id, results);
                rows.Add(new { Profile = productionFourthEdition ? profile.ForFourthExecution()
                    : string.Equals(engine, "decoded-xml11", StringComparison.Ordinal) && profile.Id is ("XML11-ed2" or "NS11-ed2")
                        ? profile with { Status = "experimental", Xml11EngineSelected = true } : profile,
                    Total = results.Count,
                    ReportAcceptance = Summarize(results, engine is not null),
                    Counts = results.GroupBy(r => r.Status, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal),
                    Reasons = results.GroupBy(r => (r.Status, r.Reason)).OrderBy(g => g.Key.Status, StringComparer.Ordinal)
                        .ThenBy(g => g.Key.Reason, StringComparer.Ordinal).Select(g => new { g.Key.Status, g.Key.Reason, Count = g.Count() }),
                    Results = results });
            }
            // Compare the retained bytes that parsing actually consumed, without reopening locals.
            // Verification failures are fatal input errors, not per-case behavior statuses.
            object? consumedVerification = archiveVerification?.Verify(root, snapshot);
            if (probeInternalDtdValidity)
            {
                // Authenticate ALL consumed bytes, including the exact retained originals, before
                // constructing any validating reader. Never reopen a selected input here.
                foreach (string id in selected.OrderBy(id => id, StringComparer.Ordinal))
                {
                    var syntax = currentTargets["XML10-ed5"].Single(r => string.Equals(r.Id, id, StringComparison.Ordinal));
                    if (!string.Equals(syntax.ExecutionStatus, "pass", StringComparison.Ordinal) || !validityInputs.TryGetValue(id, out var retained)
                        || !string.Equals(syntax.InputSha256, retained.Hash, StringComparison.Ordinal))
                    {
                        validityFailures++;
                        validityObservations.Add(new { Id = id, Matched = false, Status = "not-run",
                            Reason = "Independent XML10-ed5 syntax pass with retained bytes required.",
                            SyntaxStatus = syntax.ExecutionStatus, syntax.InputSha256 });
                        continue;
                    }
                    var observation = InternalDtdValidity.Observe(id, syntax.Attributes["TYPE"], retained.Input, retained.Hash);
                    validityExecutions++;
                    if (!observation.Matched) validityFailures++;
                    validityObservations.Add(observation);
                }
                failed |= validityFailures != 0;
            }
            // Remove only the opt-in fields, preserving every legacy null and default field.
            var reportResolver = new DefaultJsonTypeInfoResolver();
            if (!productionStructuredOutcomes)
                reportResolver.Modifiers.Add(info =>
                {
                    for (int i = info.Properties.Count - 1; i >= 0; i--)
                        if (info.Properties[i].Name is "ProductionStructuredOutcomes" or "ProductionEvaluation")
                            info.Properties.RemoveAt(i);
                });
            if (!productionEventReader)
                reportResolver.Modifiers.Add(info =>
                {
                    for (int i = info.Properties.Count - 1; i >= 0; i--)
                        if (info.Properties[i].Name is "EventEvaluation" or "ProductionEventPolicy")
                            info.Properties.RemoveAt(i);
                });
            if (!productionDecodedTextReader)
                reportResolver.Modifiers.Add(info =>
                {
                    for (int i = info.Properties.Count - 1; i >= 0; i--)
                        if (string.Equals(info.Properties[i].Name, "ProductionDecodedPolicy", StringComparison.Ordinal)) info.Properties.RemoveAt(i);
                });
            bool productionCandidate = string.Equals(engine, "production", StringComparison.Ordinal) && !productionNativeReader && !productionDecodedTextReader;
            if (!productionCandidate || productionEventReader)
                reportResolver.Modifiers.Add(info =>
                {
                    for (int i = info.Properties.Count - 1; i >= 0; i--)
                        if (string.Equals(info.Properties[i].Name, "ProductionPolicy", StringComparison.Ordinal)) info.Properties.RemoveAt(i);
                });
            if (!productionFourthEdition)
                reportResolver.Modifiers.Add(info =>
                {
                    for (int i = info.Properties.Count - 1; i >= 0; i--)
                        if (string.Equals(info.Properties[i].Name, "ProductionFourthEdition", StringComparison.Ordinal)) info.Properties.RemoveAt(i);
                });
            using var boundedReport = new MatrixSnapshot.BoundedReport();
            JsonSerializer.Serialize(boundedReport, new
            {
                Mode = "edition-matrix", Engine = engine ?? "none-inventory-only", Transport = engine is null ? "none" : productionEventReader ? (productionShortRead ? "Public event-reader original-byte nonseekable Stream (maximum 3 bytes/read); strict UTF8/UTF16" : "Public event-reader original-byte Stream; strict UTF8/UTF16") : string.Equals(engine, "production", StringComparison.Ordinal) ? (productionDecodedTextReader ? "Original-input fixed strict UTF8 decoded TextReader (no BOM stripping or declaration guessing)" : productionCandidate ? (productionShortRead ? "Public candidate original-byte nonseekable Stream (maximum 3 bytes/read); strict UTF8/UTF16" : "Public candidate original-byte Stream; strict UTF8/UTF16") : productionShortRead ? "Original-byte nonseekable Stream (maximum 3 bytes/read)" : "Stream") : engine is "decoded" or "decoded-xml11" ? "Original-byte Stream (BOM/encoding preserved); CandidateXmlReader" : tokenXml10VersionNumbers ? "UTF8 byte chunks (4096); XML10 VersionNum opt-in" : "UTF8 byte chunks (4096)",
                ProductionEventPolicy = !productionEventReader ? null : new {
                    Reader = "XmlSerializerOptions.CreateEventReader(Stream)",
                    Scope = "Public event-only observations; not complete-value, serializer, native or private decoded results",
                    ReferenceLimit = 1024, AttributeSegmentLimit = 1024, NameCharacterLimit = 4096,
                    Eof = "Read returned false and both EOF and ReadState.EndOfFile verified",
                    Attribution = "Only authenticated exact original E13 plus its actual single content ent2 event with positive coordinates qualifies under the existing XML 1.0 nonvalidating interpretation; no catalog TYPE scoring",
                    IdentityDerivedFacts = "For that exact original only: PE history, no external subset, standalone absent; not public-reader metadata observations",
                    ReplacementText = "not supplied", Validity = "unverified", EncodingConformance = "unverified",
                    IncompleteObservations = "unverified; policy exclusions remain exclusions"
                },
                RoutingContract = MatrixEngineIdentity.RoutingContract,
                EngineLabelSemantics = "Engine is a logical selection key. production with --production-native-reader is the nonshipping historical native control, not the shipping owned factory; EngineIdentity.Components records the actual route. Other engines retain their existing meaning.",
                ProductionFourthEdition = productionFourthEdition,
                ProductionStructuredOutcomes = productionStructuredOutcomes,
                EngineIdentity = productionEventReader ? ProductionEventIdentity() : productionDecodedTextReader ? ProductionDecodedIdentity() : MatrixEngineIdentity.Capture(engine, productionNativeReader),
                ProductionPolicy = productionCandidate && !productionEventReader ? CandidateProductionPolicy(productionFourthEdition) : null,
                ProductionDecodedPolicy = !productionDecodedTextReader ? null : new {
                    Reader = "XmlSerializerOptions.CreateReader(TextReader)", AllowDtd = false,
                    Parser = "Core decoded candidate behind public production facade; not System.Xml byte parser",
                    Decoding = "Fixed strict UTF8; invalid UTF8 is policy-excluded; no BOM stripping, encoding detection, declaration switching, normalization or reconstruction",
                    Input = "Exact retained original bytes decoded once to StringReader; original byte SHA256 retained",
                    EncodingCredit = "none; decoded-character observations only, not stream encoding conformance",
                    Expectation = "Original catalog TYPE is not scored; accepted/rejected decoded observations are unverified/indeterminate regardless of successful UTF8 decoding",
                    Scope = "1–32 selected IDs only; no expected matching, stream transport comparison, baseline or whole-matrix acceptance; report-only exit 1, errors exit 2",
                    EntityDepthLimit = 64, ContentModelDepthLimit = 64, BufferSize = 4096
                },
                ProcessingAxes = new {
                    Xml = productionFourthEdition ? "XML10-ed4" : string.Equals(engine, "decoded-xml11", StringComparison.Ordinal) ? "XML11-ed2" : "XML10-ed5", Namespaces = string.Equals(engine, "decoded-xml11", StringComparison.Ordinal) ? "NS11-ed2" : "NS10-ed3",
                    PairingAuthority = "harness-choice-not-w3c-required",
                    NamespaceProcessing = "aware", NamespaceDisabled = "not-implemented",
                    Validation = "nonvalidating", Validating = "not-implemented",
                    Dtd = productionDecodedTextReader ? "prohibited-public-decoded-text-reader" : productionCandidate ? "bounded-internal-public-candidate" : probeOptionalEncodings ? "prohibited-encoding-probe" : engine is null ? "not-run" : string.Equals(engine, "experimental", StringComparison.Ordinal) ? "prohibited-token-dtd-free" : string.Equals(engine, "decoded-xml11", StringComparison.Ordinal) ? (contentModels ? (simpleAttributes ? "element-content-models-and-simple-attribute-declarations" : "element-content-model-declarations") : (simpleAttributes ? "element-and-simple-attribute-declarations" : "element-declarations-only")) + (textEntities ? "+bounded-internal-general-text-entities" : "") : "internal-allowed",
                    ExternalResolution = "denied", Source = "retained-local-snapshot-bytes",
                    Transport = engine is null ? "none" : productionEventReader ? (productionShortRead ? "public-event-reader-original-byte-nonseekable-stream-max-3-bytes-per-read-strict-utf8-utf16" : "public-event-reader-original-byte-stream-strict-utf8-utf16") : string.Equals(engine, "experimental", StringComparison.Ordinal) ? (tokenXml10VersionNumbers ? "utf8-only-4096-byte-chunks+xml10-version-numbers" : "utf8-only-4096-byte-chunks") : productionDecodedTextReader ? "original-input-fixed-strict-utf8-text-reader-no-bom-stripping-no-declaration-guessing" : productionCandidate ? (productionShortRead ? "public-candidate-original-byte-nonseekable-stream-max-3-bytes-per-read-strict-utf8-utf16" : "public-candidate-original-byte-stream-strict-utf8-utf16") : productionShortRead ? "original-byte-nonseekable-stream-max-3-bytes-per-read-bom-and-declaration" : "original-byte-stream-bom-and-declaration",
                    SourceByteLimit = MatrixSnapshot.FileLimit,
                    DocumentCharacterLimit = engine is null || string.Equals(engine, "experimental", StringComparison.Ordinal) ? (int?)null : CaseCharacters,
                    OutputCharacterLimit = string.Equals(engine, "experimental", StringComparison.Ordinal) ? (int?)CaseCharacters : null,
                    ElementDepthLimit = engine is null ? (int?)null : string.Equals(engine, "production", StringComparison.Ordinal) ? 1024 : 64,
                    EntityCharacterLimit = engine is null || string.Equals(engine, "experimental", StringComparison.Ordinal) ? (int?)null : 1024 * 1024,
                    EntityDepthLimit = productionCandidate || productionDecodedTextReader || engine is "decoded" or "decoded-xml11" ? (int?)64 : null,
                    ContentModelDepthLimit = productionCandidate || productionDecodedTextReader || engine is "decoded" or "decoded-xml11" ? (int?)64 : null,
                    CompleteProfile = false
                },
                ReportAcceptance = Summarize(observations, engine is not null),
                DecodedPolicy = DecodedPolicy(engine, simpleAttributes, contentModels, textEntities, probeOptionalEncodings),
                Runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
                Manifest = manifest, ManifestSha256 = Hash(manifestBytes), AppliedOverlay = overlay,
                Provenance = new { Archive = archivePath, ArchiveSha256 = archiveHash,
                    MatchesPinnedArchive = archiveHash is null ? (bool?)null : string.Equals(archiveHash, PinnedArchive, StringComparison.Ordinal),
                    ExtractedCorpusVerified = false,
                    SelectedSnapshotVerified = consumedVerification is not null,
                    SelectedSnapshot = consumedVerification,
                    Detail = "With a pinned archive, only actual consumed snapshot bytes are bound to exact xmlconf/ archive members. Overlay control is intentionally excluded. Unread cases/resources, the entire extracted tree and historical identities are not verified." },
                Baseline = new { ExpectedCases = 2585, ActualCases = cases.Count, CountMatches = cases.Count == 2585,
                    IdentityVerified = historicalBaseline is not null, HistoricalIdentity = historicalBaseline?.Identity,
                    TransitionLedger = historicalBaseline is null ? null : BuildTransitionLedger(historicalBaseline, currentTargets),
                    Detail = historicalBaseline is null ? "Count comparison only; historical 1398 pass/320 mismatch/867 not-run is syntax-only and is not a matrix oracle."
                        : "Ordered effective TEST identity verified against named retained bytes; not physical input or syntax-result identity." },
                HistoricalEditionAdjudication = historicalCohort is null ? null : new {
                    CohortSha256 = XmlConformance.HistoricalEditionAdjudication.Digest, Cases = historicalCohort.Count,
                    Rationale = XmlConformance.HistoricalEditionAdjudication.Rationale,
                    Scope = "Applicability only; no historical execution mode or new passes"
                },
                BehaviorSelection = allApplicable ? "all-applicable" : engine is null ? "inventory" : "selected-ids",
                SelectedCases = selected.OrderBy(id => id, StringComparer.Ordinal),
                CaseCharacters, ExecutionLimit, WorkLimit, Executions = executions + validityExecutions, ReservedWork = reservedWork,
                MatrixSnapshot.FileLimit, MatrixSnapshot.TotalLimit, MatrixSnapshot.AttributeLimit, MatrixSnapshot.ReportLimit, SnapshotBytes = snapshot.Total,
                Limitations = (productionFourthEdition ? "Explicit public complete-value XML10 Fourth/NS10 Third original-byte observations only. Historical authentication changes applicability only, not the actual mode. Unresolved complete values, including E13, remain policy exclusions; no replacement text or event-only credit. " : "") + (productionEventReader ? "Public event-only original-byte observations, not complete-value acceptance. References retain public name, navigation context and coordinates only; no replacement text, validity or encoding conformance credit. " : "") + (productionDecodedTextReader ? "Selected public DTD-prohibited decoded TextReader observations only; original catalog TYPE is not scored. No expected matching, stream encoding credit, transport equivalence, historical comparison or whole-matrix acceptance; report-only exit 1, errors exit 2. " : "") + (productionShortRead ? "Production short-read transport observations only; no equivalence or performance claim. " : "") + (string.Equals(engine, "decoded-xml11"
, StringComparison.Ordinal) ? "Experimental bounded XML11-ed2/NS11-ed2 subset only, nonvalidating; not edition1, XML10, validity, complete namespace support or certification evidence. Profile availability describes this opt-in engine only; shared originals are not exclusively attributed to edition2. No complete validated 1.1 declaration means no syntax verdict."
                    : productionFourthEdition
                    ? "Applicability is not pass. Behavior is syntax accept/reject only, nonvalidating XML10 Fourth/NS10 Third target; not canonical, validity, diagnostic or certification evidence. Stable trusted files required, not a race-proof sandbox."
                    : "Applicability is not pass. Behavior is syntax accept/reject only, nonvalidating XML10 Fifth/NS10 Third target; not canonical, validity, diagnostic or certification evidence. Experimental engine is not production adoption. Stable trusted files required, not a race-proof sandbox."),
                OptionalEncodingProbe = optionalObservations is null ? null : new {
                    Scope = "Supplementary first-Read original-byte transport observations only; not syntax passes, row coverage, or historical acceptance. No external resolver or encoding provider IO; AllowDtd=false.",
                    AllowDtd = false, MaximumExecutions = 6, ReadsPerInput = 1,
                    DocumentCharacters = CaseCharacters, EntityCharacters = 1024 * 1024,
                    ElementDepth = 64, EntityDepth = 64, ContentModelDepth = 64, BufferSize = 4096,
                    FailedObservations = optionalObservations.Count(o => !o.ExpectedObservation),
                    Observations = optionalObservations
                },
                InternalDtdValidityProbe = !probeInternalDtdValidity ? null : new {
                    Scope = "Supplementary System.Xml internal-DTD validation only, after independent nonvalidating syntax pass; not syntax row passes, complete validity conformance or certification. No external retrieval.",
                    Method = "InternalDtdValidity.Observe on exact authenticated retained original bytes; bounded namespace-aware validating reader, external resolution denied.",
                    DocumentCharacterLimit = CaseCharacters, EntityCharacterLimit = 1024 * 1024,
                    MaximumSelectedCases = 32, ReservedExecutions = validityReservedExecutions,
                    ReservedWork = validityReservedWork, Executions = validityExecutions,
                    SyntaxExecutions = executions, NotRunObservations = validityReservedExecutions - validityExecutions,
                    FailedObservations = validityFailures, Observations = validityObservations
                },
                Rows = rows
#pragma warning disable CA1869 // One-shot CLI report using per-invocation reportResolver.
            }, new JsonSerializerOptions { WriteIndented = true, TypeInfoResolver = reportResolver });
#pragma warning restore CA1869
            boundedReport.Position = 0;
            using var report = new FileStream(args[2], FileMode.CreateNew, FileAccess.Write);
            boundedReport.CopyTo(report);
            if (productionDecodedTextReader)
                return observations.Any(r => string.Equals(r.Status, "harness-error", StringComparison.Ordinal) || string.Equals(r.CoverageStatus, "harness-error", StringComparison.Ordinal)) ? 2 : 1;
            return failed ? 1 : 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or XmlProcessingException or XmlException or JsonException or InvalidDataException or UriFormatException)
        { Console.Error.WriteLine("Edition matrix input/report error: " + e.Message); return 2; }
    }

    // One row per bound historical case, never a Cartesian product of edition rows.
    private static object BuildTransitionLedger(HistoricalCatalogIdentity.VerifiedBaseline baseline,
        IReadOnlyDictionary<string, List<Result>> targets)
    {
        var entries = baseline.Report.GetProperty("Results").EnumerateArray().Select((old, index) =>
        {
            var attributes = old.GetProperty("Attributes");
            string recommendation = attributes.GetProperty("RECOMMENDATION").GetString()!;
            string target = recommendation.StartsWith("NS", StringComparison.Ordinal) ? "NS10-ed3" : "XML10-ed5";
            var current = targets[target][index];
            string category = string.Equals(current.Status, "harness-error", StringComparison.Ordinal) || string.Equals(current.CoverageStatus, "harness-error", StringComparison.Ordinal) ? "harness-error"
                : current.InputSha256 is not null ? current.ExecutionStatus
                : string.Equals(current.Status, "policy-excluded", StringComparison.Ordinal) ? "policy-excluded"
                : string.Equals(current.CoverageStatus, "not-applicable", StringComparison.Ordinal) ? "matrix-excluded"
                : current.Status is "unresolved" or "unverified" ? "indeterminate"
                : "not-executed";
            return new {
                current.Ordinal, current.Id, Target = target,
                ExpectedType = attributes.GetProperty("TYPE").GetString(),
                HistoricalStatus = old.GetProperty("Status").GetString(),
                HistoricalDetail = old.GetProperty("Detail").GetString(),
                CurrentCategory = category, CurrentStatus = current.Status,
                current.ExecutionStatus, current.Reason, current.CoverageStatus, current.CoverageReason,
                current.OriginalCoverageStatus, current.OriginalCoverageReason, current.InputSha256,
                HistoricalInputByteIdentity = "unknown"
            };
        }).ToArray();
        int historicalAttempted = entries.Count(e => e.HistoricalStatus is "pass" or "fail");
        return new {
            SchemaVersion = 1, CountUnit = "unique-ordered-historical-case", Total = entries.Length,
            HistoricalAttempted = historicalAttempted,
            HistoricalNotRun = entries.Count(e => string.Equals(e.HistoricalStatus, "not-run", StringComparison.Ordinal)),
            HistoricalHarnessErrors = entries.Count(e => string.Equals(e.HistoricalStatus, "harness-error", StringComparison.Ordinal)),
            CurrentAttempted = entries.Count(e => e.InputSha256 is not null),
            CurrentNotExecuted = entries.Count(e => e.InputSha256 is null),
            Histogram = entries.GroupBy(e => (e.Target, e.HistoricalStatus, e.CurrentCategory))
                .OrderBy(g => g.Key.Target, StringComparer.Ordinal)
                .ThenBy(g => g.Key.HistoricalStatus, StringComparer.Ordinal)
                .ThenBy(g => g.Key.CurrentCategory, StringComparer.Ordinal)
                .Select(g => new { g.Key.Target, g.Key.HistoricalStatus, g.Key.CurrentCategory, Count = g.Count() }),
            RetainedReport = baseline.Report,
            Scope = "Observation transitions only, not outcome equivalence or historical re-execution. Identity binds ordered IDs and effective attributes, not historical input bytes. Matrix exclusions, policies, indeterminate and unexecuted cases are not agreement. Current hashes identify only current consumed bytes. Legacy HistoricalIdentity.SyntaxResultsCompared remains false: no byte-identical syntax comparison is asserted.",
            Entries = entries
        };
    }

    // Counts are recommendation-row observations, not unique physical executions.
    // This additive summary never changes the legacy exit threshold or certifies a profile.
    private static object Summarize(IReadOnlyCollection<Result> results, bool behaviorSelected)
    {
        int attempted = results.Count(r => r.InputSha256 is not null);
        int mismatch = results.Count(r => string.Equals(r.ExecutionStatus, "mismatch", StringComparison.Ordinal));
        int unverified = results.Count(r => r.Status is "unverified" or "unresolved" || string.Equals(r.ExecutionStatus, "indeterminate", StringComparison.Ordinal));
        int excluded = results.Count(r => string.Equals(r.Status, "policy-excluded", StringComparison.Ordinal));
        int notRun = results.Count(r => string.Equals(r.ExecutionStatus, "not-run", StringComparison.Ordinal));
        int harnessErrors = results.Count(r => string.Equals(r.Status, "harness-error", StringComparison.Ordinal) || string.Equals(r.CoverageStatus, "harness-error", StringComparison.Ordinal));
        return new {
            CountUnit = "recommendation-row-observations-may-share-execution",
            Total = results.Count, Attempted = attempted, Mismatch = mismatch,
            Unverified = unverified, Excluded = excluded, NotRun = notRun, HarnessErrors = harnessErrors,
            CountsOverlap = true,
            Acceptance = harnessErrors != 0 || mismatch != 0 ? "mismatch-or-harness-error"
                : !behaviorSelected || attempted == 0 ? "not-run"
                : "bounded-observations-only",
            Completeness = "unverified", CompleteProfile = false,
            ExitCodeIsAcceptance = false,
            Detail = "No complete processing profile is advertised, even with exit 0 or all attempted syntax observations passing. Exclusions, unverified results and not-run rows remain visible; no acceptance threshold is changed."
        };
    }

    private static Dictionary<string, object>? DecodedPolicy(string? engine, bool simpleAttributes, bool contentModels, bool textEntities, bool probeOptionalEncodings)
    {
        if (engine is not ("decoded" or "decoded-xml11")) return null;
        var policy = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["Reader"] = "System.Text.Xml.Internal.Reader.CandidateXmlReader",
            ["HistoricalExperimentalSemantics"] = true,
            ["ReaderContract"] = typeof(CoreXmlReader).FullName!,
            ["Input"] = "Unmodified snapshot bytes including BOM and encoding declaration",
            ["AllowDtd"] = !probeOptionalEncodings && !string.Equals(engine, "decoded-xml11", StringComparison.Ordinal), ["Resolver"] = "none", ["DocumentCharacters"] = CaseCharacters,
            ["EntityCharacters"] = 1024 * 1024, ["ElementDepth"] = 64, ["EntityDepth"] = 64,
            ["ContentModelDepth"] = 64, ["BufferSize"] = 4096,
            ["UnresolvedReferences"] = probeOptionalEncodings ? "not evaluated; first Read only" : string.Equals(engine, "decoded-xml11", StringComparison.Ordinal) ? "unverified; never a normative syntax verdict"
                : "unverified except exact original E13 bytes with one retained document-content ent2 occurrence and complete EOF/DTD facts; syntax only"
        };
        // Do not add serialized fields to legacy reports when the opt-in is absent.
        if (string.Equals(engine, "decoded-xml11", StringComparison.Ordinal)) policy["Xml11SubsetMisc"] = true;
        if (simpleAttributes)
        {
            policy["Xml11SimpleAttributes"] = true;
            policy["Xml11TokenizedNames"] = true;
        }
        if (contentModels) policy["Xml11ContentModels"] = true;
        if (textEntities)
        {
            policy["Xml11TextEntities"] = true;
            policy["TextEntityReplacementCharacterLimit"] = 1024;
        }
        return policy;
    }

    private static (string, string) Evaluate(byte[] input, string engine, string kind, bool simpleAttributes = false, bool contentModels = false, bool textEntities = false, bool tokenXml10VersionNumbers = false, bool productionShortRead = false)
        => EvaluateObserved(input, engine, kind, out _, simpleAttributes, contentModels, textEntities, tokenXml10VersionNumbers, productionShortRead);

    private static ProductionOutcome? ObserveProduction(bool enabled, string engine, string outcome, Exception? error = null)
    {
        if (!enabled || !string.Equals(engine, "production", StringComparison.Ordinal)) return null;
        var location = Selection.XmlLocation(error);
        return new(outcome, error?.GetType().FullName, location.Line, location.Position, location.SourceUri);
    }

    private static (string, string) EvaluateObserved(byte[] input, string engine, string kind,
        out ProductionOutcome? outcome, bool simpleAttributes = false, bool contentModels = false,
        bool textEntities = false, bool tokenXml10VersionNumbers = false, bool productionShortRead = false,
        bool productionStructuredOutcomes = false, bool productionDecodedTextReader = false, bool productionNativeReader = false,
        bool productionFourthEdition = false)
    {
        outcome = null;
        if (engine is "decoded" or "decoded-xml11") return EvaluateDecoded(input, kind, string.Equals(engine, "decoded-xml11", StringComparison.Ordinal), simpleAttributes, contentModels, textEntities);
        bool accepted = true;
        string detail = productionDecodedTextReader ? "Document consumed to EOF; decoded-character observation only." : "Document consumed to EOF; syntax-only expectation.";
        try
        {
            if (string.Equals(engine, "experimental", StringComparison.Ordinal))
            {
                // Invalid UTF-8 may be another XML transport, not malformed XML.
                try { _ = new System.Text.UTF8Encoding(false, true).GetCharCount(input); }
                catch (System.Text.DecoderFallbackException) { return ("policy-excluded", "Unsupported non-UTF8 or invalid UTF8 transport."); }
                if (input.Contains((byte)0)) return ("policy-excluded", "Possible UTF16/32 transport; not evaluated as UTF8.");
                var tokens = new Utf8XmlReader(new Utf8XmlReader.Limits(MaxDepth: 64,
                    MaxOutputCharacters: CaseCharacters, MaxDocumentBytes: MatrixSnapshot.FileLimit),
                    namespaceAware: true, lexicalMode: true, allowXml10VersionNumbers: tokenXml10VersionNumbers);
                for (int offset = 0; offset < input.Length; offset += 4096)
                    tokens.Feed(input.AsSpan(offset, Math.Min(4096, input.Length - offset)), false, out _);
                tokens.Feed([], true, out _);
            }
            else
            {
                var options = new XmlSerializerOptions { AllowDtd = !productionDecodedTextReader,
                    MaxDepth = 1024,
                    MaxCharactersInDocument = CaseCharacters, MaxCharactersFromEntities = 1024 * 1024 };
                if (productionFourthEdition) options.XmlEdition = Xml10Edition.Fourth;
                if (productionDecodedTextReader)
                {
                    string text;
                    try { text = new System.Text.UTF8Encoding(false, true).GetString(input); }
                    catch (System.Text.DecoderFallbackException e)
                    {
                        outcome = ObserveProduction(productionStructuredOutcomes, engine, "policy-excluded", e);
                        return ("policy-excluded", "Fixed strict UTF8 decoding failed; no XML syntax or stream encoding verdict: " + e.Message);
                    }
                    // No StreamReader, BOM removal, declaration sniffing or input reconstruction.
                    using var characters = new StringReader(text);
                    using var parser = options.CreateReader(characters);
                    while (parser.Read()) { }
                }
                else
                {
                    using Stream stream = productionShortRead ? new ShortReadStream(input, 3) : new MemoryStream(input, false);
                    using var parser = productionNativeReader ? HistoricalNativeReaderFactory.CreateReader(stream, options) : options.CreateReader(stream);
                    while (parser.Read()) { }
                    if (productionFourthEdition && (!parser.EOF || parser.ReadState != CoreXmlReadState.EndOfFile))
                    {
                        outcome = ObserveProduction(productionStructuredOutcomes, engine, "incomplete");
                        return ("unverified", "Read returned false without both EOF and EndOfFile; Fourth observation incomplete.");
                    }
                }
            }
        }
        catch (Exception e) when (e is XmlProcessingException or XmlException)
        {
            if (Selection.PolicyReason(e) is { } policy)
            {
                outcome = ObserveProduction(productionStructuredOutcomes, engine, "policy-excluded", e);
                return ("policy-excluded", policy + ": " + e.Message);
            }
            outcome = ObserveProduction(productionStructuredOutcomes, engine, "rejected", e);
            accepted = false; detail = e.Message;
        }
        catch (Utf8XmlReader.PolicyException e) { return ("policy-excluded", e.Kind + ": " + e.Message); }
        catch (FormatException e)
        { outcome = ObserveProduction(productionStructuredOutcomes, engine, "rejected", e); accepted = false; detail = e.Message; }
        // Unsupported encodings/features are not evidence that negative XML is malformed.
        catch (NotSupportedException e)
        { outcome = ObserveProduction(productionStructuredOutcomes, engine, "policy-excluded", e); return ("policy-excluded", e.Message); }
        if (accepted) outcome = ObserveProduction(productionStructuredOutcomes, engine, "accepted-to-eof");
        // Fixed UTF8 decoding does not establish original XML transport equivalence.
        // Preserve the actual outcome and reason, but never score catalog TYPE on this route.
        if (productionDecodedTextReader) return ("unverified", detail);
        return (accepted == (kind is "valid" or "invalid") ? "pass" : "fail", detail);
    }

    private static (string Status, string Reason) EvaluateEvents(byte[] input, bool shortRead, bool originalE13,
        out ProductionOutcome? outcome, out EventOutcome observation)
    {
        const int referenceLimit = 1024, nameLimit = 4096;
        var references = new List<ReferenceObservation>();
        var attributeSegments = new List<ReferenceObservation>();
        bool eof = false;
        string state = "not-created", status = "unverified";
        string attribution = "No normative syntax attribution; catalog TYPE alone is not evidence.";
        string detail = "Public event reader observation incomplete.";
        CoreXmlReader? parser = null;
        outcome = null;
        void ObserveNode(string context, string? attributeName)
        {
            bool reference = parser!.NodeType == CoreXmlNodeType.EntityReference;
            if (!reference && attributeName is null) return;
            if ((reference && references.Count == referenceLimit)
                || (attributeName is not null && attributeSegments.Count == referenceLimit)
                || parser.Name.Length > nameLimit || attributeName?.Length > nameLimit)
                throw new NotSupportedException("Event report reference/attribute-segment/name retention limit exceeded.");
            bool hasLine = parser.HasLineInfo();
            var node = new ReferenceObservation(parser.NodeType.ToString(), parser.Name, context, attributeName,
                hasLine ? parser.LineNumber : null, hasLine ? parser.LinePosition : null);
            if (reference) references.Add(node);
            if (attributeName is not null) attributeSegments.Add(node);
        }
        try
        {
            var options = new XmlSerializerOptions { AllowDtd = true,
                MaxDepth = 1024, MaxCharactersInDocument = CaseCharacters,
                MaxCharactersFromEntities = 1024 * 1024 };
            using Stream stream = shortRead ? new ShortReadStream(input, 3) : new MemoryStream(input, false);
            using var reader = options.CreateEventReader(stream);
            parser = reader;
            try
            {
                while (reader.Read())
                {
                    ObserveNode("content", null);
                    if (reader.MoveToFirstAttribute())
                    {
                        do
                        {
                            string attributeName = reader.Name;
                            // Never request composite Value/GetAttribute or resolve a reference.
                            while (reader.ReadAttributeValue())
                                ObserveNode("attribute-value", attributeName);
                        } while (reader.MoveToNextAttribute());
                        reader.MoveToElement();
                    }
                }
                eof = reader.EOF && reader.ReadState == CoreXmlReadState.EndOfFile;
            }
            finally { state = reader.ReadState.ToString(); }
            outcome = ObserveProduction(true, "production", eof ? "accepted-to-eof" : "incomplete");
            detail = eof ? "Public event reader consumed to true EOF; no complete-value verdict."
                : "Read returned false without both EOF and EndOfFile; observation unverified.";
            // Identity authenticates the previously qualified original's DTD facts, not parser metadata.
            // It never controls parser options, input, navigation, or replacement text.
            if (originalE13 && eof && references.Count == 1 && references[0] is
                { Name: "ent2", Context: "content", AttributeName: null, LineNumber: > 0, LinePosition: > 0 })
            {
                status = "pass";
                attribution = "Authenticated exact original E13 plus one actual retained content ent2 event and true EOF; "
                    + "existing XML 1.0 §4.1 nonvalidating syntax-only interpretation. "
                    + "PE history, absent external subset and absent standalone derive from exact original identity, not public metadata. "
                    + "Not validity, replacement text, complete-value, native or private-reader acceptance.";
                detail += " " + attribution;
            }
        }
        catch (Exception e) when (e is XmlProcessingException or XmlException)
        {
            string? policy = Selection.PolicyReason(e);
            status = policy is null ? "unverified" : "policy-excluded";
            outcome = ObserveProduction(true, "production", policy is null ? "rejected" : "policy-excluded", e);
            detail = (policy is null ? "Public event reader rejected; normative attribution unverified: " : policy + ": ") + e.Message;
        }
        catch (NotSupportedException e)
        {
            status = "policy-excluded";
            outcome = ObserveProduction(true, "production", "policy-excluded", e);
            detail = e.Message;
        }
        catch (FormatException e)
        {
            outcome = ObserveProduction(true, "production", "rejected", e);
            status = "unverified";
            detail = "Public event reader rejected; normative attribution unverified: " + e.Message;
        }
        if (!string.Equals(status, "pass", StringComparison.Ordinal)) attribution = "No normative syntax attribution; catalog TYPE alone is not evidence.";
        observation = new(eof, state, references.Count, references, attributeSegments, attribution);
        return (status, detail.Length > 2048 ? detail[..2048] : detail);
    }

    internal static (string Status, string Reason) EvaluateDecoded(byte[] input, string kind, bool xml11 = false, bool simpleAttributes = false, bool contentModels = false, bool textEntities = false)
    {
        using var stream = new MemoryStream(input, false);
        using var parser = new CandidateXmlReader(stream, historicalExperimentalSemantics: true, allowDtd: !xml11,
            documentLimit: CaseCharacters, entityLimit: 1024 * 1024,
            elementDepthLimit: 64, entityDepthLimit: 64, bufferSize: 4096,
            contentModelDepthLimit: 64, xml11: xml11, xml11ElementDeclarations: xml11,
            xml11SimpleAttributes: simpleAttributes, xml11ContentModels: contentModels, xml11TextEntities: textEntities);
        bool unresolved = false;
        int unresolvedOccurrences = 0;
        bool onlyE13Occurrence = true;
        void ObserveReference(bool content)
        {
            if (parser.UnresolvedReference is null && parser.NodeType != CoreXmlNodeType.EntityReference) return;
            unresolved = true;
            unresolvedOccurrences++;
            onlyE13Occurrence &= content && parser.NodeType == CoreXmlNodeType.EntityReference && string.Equals(parser.Name, "ent2"
, StringComparison.Ordinal) && parser.UnresolvedReference is
                {
                    Name: "ent2", Context: EntityReferenceContext.Content,
                    Location.EntityId: 0, HasParameterEntityReferences: true,
                    IsInParameterEntity: false, IsInParameterEntityExpansion: false
                };
        }
        string Evidence(string detail) => "CandidateXmlReader; original bytes; encoding="
            + (parser.EncodingName ?? "undetermined") + "; "
            + (detail.Length > 2048 ? detail[..2048] : detail);
        try
        {
            while (parser.Read())
            {
                ObserveReference(content: true);
                if (parser.MoveToFirstAttribute())
                {
                    do
                    {
                        // Attribute metadata and value parts both disqualify this content-only exception.
                        if (parser.UnresolvedReference is not null) ObserveReference(content: false);
                        while (parser.ReadAttributeValue()) ObserveReference(content: false);
                    } while (parser.MoveToNextAttribute());
                    parser.MoveToElement();
                }
            }
            if (xml11 && !parser.Xml11VersionEstablished)
                return ("policy-excluded", Evidence("No XML 1.1 declaration; outside the selected profile."));
            // Identify the fixture independently of its observed nodes: silently dropping ent2 must not pass.
            if (!xml11 && string.Equals(kind, "invalid", StringComparison.Ordinal) && input.Length == 252
                && string.Equals(Hash(input), "40470ff5f2281476ed4521e066d85122e9cc240f1fa916f97bd095644540fa14", StringComparison.Ordinal))
            {
                if (unresolvedOccurrences == 1 && onlyE13Occurrence
                    && parser.EOF && parser.ReadState == CoreXmlReadState.EndOfFile
                    && parser.Dtd?.HasParameterEntityReferences == true
                    && parser.HasExternalSubset == false && parser.Standalone is null)
                    return ("pass", Evidence("Original E13 consumed to EOF with exactly one retained content EntityReference ent2; "
                        + "nonvalidating XML 1.0 syntax-only acceptance, not validity, serializer or native acceptance."));
                return ("unverified", Evidence("Original E13 lacks the required retained entity occurrence or DTD evidence."));
            }
            if (unresolved) return ("unverified", Evidence("EOF reached with unresolved entity references; no normative syntax verdict."));
            return (kind is "valid" or "invalid" ? "pass" : "fail", Evidence("Document consumed to EOF; syntax-only acceptance."));
        }
        catch (ParserFailure e)
        {
            if (e.Code == ParserErrorCode.UnsupportedXml11Profile)
                return ("policy-excluded", Evidence(e.Code + ": " + e.Message));
            if (xml11 && !parser.Xml11VersionEstablished)
                return ("unverified", Evidence("Failure before complete validated XML 1.1 declaration: " + e.Code + ": " + e.Message));
            if (contentModels && e.Code == ParserErrorCode.ContentModelNestingLimit)
                return ("policy-excluded", Evidence("Resource limit: " + e.Code + ": " + e.Message));
            if (IsMissingBindingWfc(e, unresolved, parser.HasExternalSubset))
                return (kind is "valid" or "invalid" ? "fail" : "pass",
                    Evidence("Entity Declared WFC (§4.1): " + e.Code + ": " + e.Message));
            if (unresolved || e.UnresolvedReference is not null)
                return ("unverified", Evidence("Unresolved entity reference; no normative syntax verdict. " + e.Code + ": " + e.Message));
            if (e.Code == ParserErrorCode.SystemIdentifierFragment)
                return ("unverified", Evidence("XML §4.2.2 system identifier fragment; "
                    + "this report gives no normative syntax verdict. " + e.Code + ": " + e.Message));
            if (e.Code == ParserErrorCode.MissingPriorParameterEntityBinding)
                return ("unverified", Evidence("XML 1.0 Fifth Edition [69] PEReference references VC Entity Declared; "
                    + "missing prior binding alone gives no normative syntax or validity verdict. " + e.Code + ": " + e.Message));
            if (e.Code == ParserErrorCode.UnparsedEntityInEntityValue)
                return ("unverified", Evidence("XML §4.4.9 entity-value constraint; not malformed subset syntax evidence. " + e.Code + ": " + e.Message));
            if (e.Code == ParserErrorCode.InvalidXmlSpace)
                return ("unverified", Evidence("XML §2.10 permits reporting invalid xml:space values; "
                    + "this optional report gives no normative syntax verdict. " + e.Code + ": " + e.Message));
            // Require coherent saved general-entity provenance, not merely this error code.
            // Unknown/synthetic or document-frame boundary failures remain unverified.
            if (e.Code == ParserErrorCode.EntityBoundaryMismatch)
            {
                bool proven = e.IsInGeneralEntityReplacement == true && e.Location.EntityId > 0
                    && e.Location.Line > 0 && e.Location.Column > 0;
                return (proven ? (kind is "valid" or "invalid" ? "fail" : "pass") : "unverified",
                    Evidence(e.Code + ": " + e.Message));
            }
            // This reader always uses the paired namespace-aware profile. This is an
            // NCName violation, not proof that the PI is malformed under XML alone.
            if (e.Code == ParserErrorCode.ColonInProcessingInstructionTarget)
                return (kind is "valid" or "invalid" ? "fail" : "pass",
                    Evidence("Namespace-aware PI target NCName constraint ([4], §7): " + e.Code + ": " + e.Message));
            if (e.Code == ParserErrorCode.ColonInDtdDeclarationName)
                return (kind is "valid" or "invalid" ? "fail" : "pass",
                    Evidence("Namespace-aware entity or notation declaration NCName constraint: " + e.Code + ": " + e.Message));
            if (e.Code == ParserErrorCode.ColonInNDataNotationName)
                return (kind is "valid" or "invalid" ? "fail" : "pass",
                    Evidence("Namespace-aware NDATA notation Name NCName constraint ([76], Namespaces §7): "
                        + e.Code + ": " + e.Message));
            if (e.Code == ParserErrorCode.ColonInNotationAttributeMember)
                return (kind is "valid" or "invalid" ? "fail" : "pass",
                    Evidence("Namespace-aware NOTATION attribute list member NCName constraint ([58], Namespaces §7): "
                        + e.Code + ": " + e.Message));
            if (e.Code == ParserErrorCode.ColonInGeneralEntityReference)
                return (kind is "valid" or "invalid" ? "fail" : "pass",
                    Evidence("Namespace-aware EntityRef Name NCName constraint ([68], Namespaces §7): "
                        + e.Code + ": " + e.Message));
            if (e.Code == ParserErrorCode.UnparsedEntityReference)
                return (kind is "valid" or "invalid" ? "fail" : "pass",
                    Evidence("Parsed Entity WFC (§4.1, #textent): " + e.Code + ": " + e.Message));
            if (e.Code == ParserErrorCode.ExternalParsedEntityInAttributeValue)
                return (kind is "valid" or "invalid" ? "fail" : "pass",
                    Evidence("No External Entity References WFC (§3.1, NoExternalRefs): " + e.Code + ": " + e.Message));
            // Only positively identified syntax failures can adjudicate negative cases.
            // New/unknown codes fail closed rather than silently becoming syntax evidence.
            bool syntax = e.Code is ParserErrorCode.MalformedDocument or ParserErrorCode.MalformedSubset
                or ParserErrorCode.TruncatedToken or ParserErrorCode.RecursiveEntity or ParserErrorCode.InvalidEncoding;
            return (syntax ? (kind is "valid" or "invalid" ? "fail" : "pass") : "policy-excluded",
                Evidence(e.Code + ": " + e.Message));
        }
        catch (NotSupportedException e) { return ("policy-excluded", Evidence(e.Message)); }
        catch (Exception e) when (e is XmlProcessingException or XmlException) { return ("unverified", Evidence("Unclassified XML failure: " + e.Message)); }
    }

    // Content/attributes have completed DTD history. Before DTD publication only
    // direct defaults establish the declaration-before-reference WFC (§4.1);
    // indirect defaults require final history, which the occurrence cannot supply.
    internal static bool IsMissingBindingWfc(ParserFailure failure, bool priorUnresolved, bool? hasExternalSubset)
        => !priorUnresolved && hasExternalSubset == false && failure.Code == ParserErrorCode.MalformedSubset
            && failure.IsInGeneralEntityReplacement is not null
            && failure.UnresolvedReference is
            {
                HasParameterEntityReferences: false,
                IsInParameterEntity: false,
                IsInParameterEntityExpansion: false
            } reference
            && (reference.Context is EntityReferenceContext.Content or EntityReferenceContext.AttributeValue
                || reference.Context == EntityReferenceContext.AttributeDefault && failure.IsInGeneralEntityReplacement == false);

    internal static object CandidateProductionPolicy(bool fourthEdition = false)
    {
        var policy = new
        {
            Reader = "XmlSerializerOptions.CreateReader(Stream)", ReaderBackend = MatrixEngineIdentity.OwnedBackend, AllowDtd = true,
            Parser = "Core candidate behind public production facade; not System.Xml byte parser",
            Encoding = "strict-utf8-utf16-bom-and-declaration",
            Dtd = "bounded-internal-only", ExternalResolution = "denied", UnresolvedValues = "denied",
            EntityDepthLimit = 64, ContentModelDepthLimit = 64, BufferSize = 4096,
            CompleteProfile = false
        };
        if (!fourthEdition) return policy;
        var selected = JsonSerializer.SerializeToNode(policy)!;
        selected["XmlEdition"] = "Fourth";
        selected["ProcessingCombination"] = "XML10-ed4/NS10-ed3";
        selected["Scope"] = "Public complete-value original-byte route; unresolved values including E13 remain policy-excluded";
        return selected;
    }

    private static System.Text.Json.Nodes.JsonNode ProductionEventIdentity()
    {
        var identity = JsonSerializer.SerializeToNode(MatrixEngineIdentity.Capture("production"))!;
        identity["Components"]!.AsArray()
            .Single(c => string.Equals(c?["Role"]?.GetValue<string>(), "production-public-candidate-reader", StringComparison.Ordinal))!["Role"]
            = "production-public-event-reader";
        return identity;
    }

    private static System.Text.Json.Nodes.JsonNode ProductionDecodedIdentity()
    {
        // Derive from the owned route; this path never constructs a historical native reader.
        var identity = JsonSerializer.SerializeToNode(MatrixEngineIdentity.Capture("production"))!;
        identity["Components"]!.AsArray()
            .Single(c => string.Equals(c?["Role"]?.GetValue<string>(), "production-public-candidate-reader", StringComparison.Ordinal))!["Role"]
            = "production-public-decoded-reader";
        return identity;
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    private const string Usage = "--edition-matrix <manifest> <new-report.json> [--overlay <json>] [--archive <archive>] [--authenticated-historical-editions] [--probe-optional-encodings (decoded, pinned archive, Japanese optional --case IDs only)] [--probe-internal-dtd-validity (production, pinned archive, explicit eligible --case IDs only)] [--baseline-report <file>] [--production-fourth-edition (production, pinned archive, --case or --all-applicable; public complete values, canonical overlay only; optional authenticated historical cohort and short-read)] [--production-event-reader (production, pinned archive, 1–32 explicit original --case IDs; event-only, optional short-read)] [--production-native-reader (production only; whole native reader, retained historical profile)] [--production-decoded-text-reader (production, pinned archive, 1–32 explicit --case IDs only; DTD prohibited, fixed strict UTF8, no stream encoding credit or transport comparison)] [--production-short-read (production, pinned archive, --case or --all-applicable; no probes, historical editions or baseline report)] [--production-structured-outcomes (production behavior only; additive actual outcome/exception/location evidence)] [--token-xml10-version-numbers (experimental only)] [--xml11-simple-attributes (decoded-xml11 only)] [--xml11-content-models (decoded-xml11 only)] [--xml11-text-entities (decoded-xml11 only)] [--engine production|experimental|decoded|decoded-xml11 (--all-applicable | --case <exact-id> (maximum 32))]";
}
