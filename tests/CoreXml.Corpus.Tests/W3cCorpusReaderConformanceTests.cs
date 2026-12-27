#if DEBUG
// Debug-only conformance seam for issue #287 (whole file excluded from Release by the csproj
// guard). Walks the pinned W3C corpus catalog through injected readers using the repo's existing
// conformance pipeline: CatalogOverlay path correction, Selection.SkipReason profile scoping, and
// ParserErrorCode-based failure classification identical to CandidateStreamCorpusTests. The seam's
// only new capability is reader injection (IXmlReader adapters in the core's Internal/Conformance
// folder, Debug-only). Development aids: STX_CONFORMANCE_AUDIT=1 collects every divergence in one
// walk instead of failing at the first; STX_CONFORMANCE_READER=candidate|options|token selects the
// injected reader route; known core gaps are pinned in the registry below.

using System.Security.Cryptography;
using System.Text;
using CoreXml;
using CoreXml.Internal.Conformance;
using CoreXml.Internal.Reader;
using System.Xml;
using System.Xml.Linq;
using XmlConformance;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

public sealed class W3cCorpusReaderConformanceTests
{
    private const string ManifestHash = "a10d3fc409fc0de5ea1758d2e4fe6efcbc51df6d1942c80f299dbbe085b2fd52";
    private const long MaxInputBytes = 16 * 1024 * 1024;

    // Development knob: "candidate" = internal event reader (the established corpus profile);
    // "options" = public CreateReader(Stream); "token" = public byte/token reader. Switch via
    // STX_CONFORMANCE_READER for local debugging; the Release build excludes this whole file.
    private static readonly string ReaderSelection =
        Environment.GetEnvironmentVariable("STX_CONFORMANCE_READER") is { Length: > 0 } selection
            ? selection
            : "candidate";

    // Audit mode collects every divergence in one walk instead of failing at the first; use it to
    // build the known-gap registry, then run in gate mode (unset) for pass/fail.
    private static readonly bool AuditMode = string.Equals(Environment.GetEnvironmentVariable("STX_CONFORMANCE_AUDIT"), "1", StringComparison.Ordinal);

    internal enum WalkFailureDisposition
    {
        PolicyQuota,
        Unsupported,
        Unverified,
        Rejected,
        Divergence,
    }

    [CorpusFact, Category("Corpus")]
    public void Corpus_catalog_cases_walk_through_injected_readers()
    {
        string repository = CorpusRepository.Root;
        string root = CorpusRepository.CorpusRoot;
        string manifest = Path.Combine(root, "xmlconf.xml");
        File.Exists(manifest).ShouldBeTrue($"Missing corpus manifest: {manifest}");

        byte[] manifestBytes;
        using (var input = File.OpenRead(manifest))
            manifestBytes = ReadBoundedSnapshot(input, MaxInputBytes) ?? throw new InvalidDataException("Oversized catalog manifest.");
        Convert.ToHexString(SHA256.HashData(manifestBytes)).ToLowerInvariant().ShouldBe(ManifestHash);

        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Parse,
            XmlResolver = new LocalCatalogResolver(root),
            MaxCharactersInDocument = 32 * 1024 * 1024,
            MaxCharactersFromEntities = 16 * 1024 * 1024,
        };
        XDocument catalog;
        using (var reader = XmlReader.Create(manifest, settings)) catalog = XDocument.Load(reader);
        CatalogOverlay.Apply(catalog, manifest, Path.Combine(repository, "tools/XmlConformance/overlays/w3c-20130923-paths.json"));
        var all = Catalog.Validate(catalog);

        // Known core gaps pinned as baseline evidence within the scored scope (each names its
        // tracking issue). Recorded instead of failing; when the tracked fix lands, flip the
        // expectation and shrink this. Never add entries without a filed issue. Empty at present:
        // #366's not-wf-sa-140 is EDITION="1 2 3 4" and outside this fifth-edition namespace
        // profile's scope (Selection.SkipReason), so it is inventory, not a pinned gap here.
        var knownGaps = new Dictionary<string, string>(StringComparer.Ordinal);

        int accepted = 0, rejected = 0, skippedProfile = 0, policyQuota = 0, unsupported = 0, unverified = 0;
        var exercisedGaps = new HashSet<string>(StringComparer.Ordinal);
        var divergences = new List<string>();

        foreach (var test in all)
        {
            string id = (string)test.Attribute("ID")!;
            string kind = (string)test.Attribute("TYPE")!;

            // Profile scoping identical to the established corpus gates: fifth-edition namespace
            // profile only. Catalog-driven skips are not-run, never divergences.
            string? skip = Selection.SkipReason(kind,
                (string?)test.Attribute("RECOMMENDATION") ?? "",
                (string?)test.Attribute("VERSION") ?? "",
                (string?)test.Attribute("EDITION") ?? "",
                (string?)test.Attribute("NAMESPACE") ?? "",
                (string?)test.Attribute("ENTITIES") ?? "");
            if (skip is not null) { skippedProfile++; continue; }

            byte[] bytes;
            try
            {
                Uri baseUri = Catalog.ResolveBaseUri(manifest, test.AncestorsAndSelf().Reverse());
                string path = LocalCatalogResolver.CheckedPath(root, new Uri(baseUri, (string)test.Attribute("URI")!));
                using var fileInput = File.OpenRead(path);
                bytes = ReadBoundedSnapshot(fileInput, MaxInputBytes)
                    ?? throw new InvalidDataException("physical input exceeds 16 MiB");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidDataException)
            {
                divergences.Add($"{id} ({kind}): harness error reading case: {e.GetType().Name}: {e.Message}");
                if (!AuditMode) throw new ShouldAssertException($"{id}: harness error: {e.Message}", e);
                global::NUnit.Framework.TestContext.Out.WriteLine("DIVERGENCE " + $"{id} ({kind}): harness error: {e.Message}");
                continue;
            }

            try
            {
                using IXmlReader injected = ReaderSelection switch
                {
                    "candidate" => new CandidateEventReader(new MemoryStream(bytes)),
                    "options" => new CoreXmlReaderAdapter(CreateOptionsReader(bytes)),
                    "token" => new Utf8TokenWalker(bytes, new StringBuilder()),
                    _ => throw new InvalidOperationException($"Unknown reader selection '{ReaderSelection}'."),
                };
                IXmlReader.AdvanceToEnd(injected);
            }
            catch (Exception e) when (e is not ShouldAssertException)
            {
                var (disposition, status) = EvaluateWalkFailure(e, kind, ReaderSelection);
                switch (disposition)
                {
                    case WalkFailureDisposition.PolicyQuota: policyQuota++; break;
                    case WalkFailureDisposition.Unsupported: unsupported++; break;
                    case WalkFailureDisposition.Unverified: unverified++; break;
                    case WalkFailureDisposition.Rejected: rejected++; break;
                    default:
                        string reason = status is "mismatch" or "namespace-mismatch"
                            ? $"reader rejected a well-formed/validity-acceptable case ({status})"
                            : $"reader threw unexpected error ({status})";
                        divergences.Add($"{id} ({kind}): {reason}: {e.GetType().Name}: {FirstLine(e.Message)}");
                        if (!AuditMode) throw new ShouldAssertException(divergences[^1], e);
                        global::NUnit.Framework.TestContext.Out.WriteLine("DIVERGENCE " + divergences[^1]);
                        continue;
                }
                continue;
            }

            // Walk succeeded (accept).
            if (kind is "not-wf" or "error")
            {
                if (knownGaps.TryGetValue(id, out string? gap))
                {
                    exercisedGaps.Add(id);
                    global::NUnit.Framework.TestContext.Out.WriteLine($"PINNED GAP {id} ({gap}): reader accepted a malformed case; baseline recorded.");
                    continue;
                }
                divergences.Add($"{id} ({kind}): reader accepted a malformed case");
                if (!AuditMode) throw new ShouldAssertException(divergences[^1]);
                global::NUnit.Framework.TestContext.Out.WriteLine("DIVERGENCE " + divergences[^1]);
                continue;
            }
            accepted++;
        }

        // No stale registry entries: every pinned gap must actually occur in the walk.
        exercisedGaps.SetEquals(knownGaps.Keys).ShouldBeTrue(            $"Pinned-gap registry drift: exercised [{string.Join(", ", exercisedGaps)}] vs registry [{string.Join(", ", knownGaps.Keys)}]");

        global::NUnit.Framework.TestContext.Out.WriteLine($"CORPUS-WALK-RESULT Corpus conformance walk ({ReaderSelection}): {all.Count} catalog cases, {accepted} accepted, {rejected} rejected, {skippedProfile} profile-skipped, " +
            $"{policyQuota} policy/quota, {unsupported} unsupported, {unverified} unverified, divergences {divergences.Count}.");

        if (AuditMode)
        {
            // Audit mode never fails the suite; it prints the complete divergence list for triage.
            global::NUnit.Framework.TestContext.Out.WriteLine($"AUDIT COMPLETE: {divergences.Count} divergences.");
            foreach (string d in divergences) global::NUnit.Framework.TestContext.Out.WriteLine("AUDIT " + d);
            return;
        }

        // Gate mode: zero divergences outside the pinned registry and non-scoring classifications.
        divergences.ShouldBeEmpty();
    }

    private static CoreXmlReader CreateOptionsReader(byte[] bytes)
    {
        var options = new XmlSerializerOptions { AllowDtd = true, MaxDepth = 1024 };
        return options.CreateReader(new MemoryStream(bytes));
    }

    internal static (WalkFailureDisposition Disposition, string Status) EvaluateWalkFailure(
        Exception error, string kind, string readerSelection = "candidate")
    {
        var (_, status) = ClassifyWalkFailure(error, kind, readerSelection);
        var disposition = status switch
        {
            "policy/quota" => WalkFailureDisposition.PolicyQuota,
            "unsupported" => WalkFailureDisposition.Unsupported,
            "unverified" or "optional-report" => WalkFailureDisposition.Unverified,
            "pass" or "namespace-pass" => WalkFailureDisposition.Rejected,
            _ => WalkFailureDisposition.Divergence,
        };
        return (disposition, status);
    }

    /// <summary>Walk-failure classification mirroring CandidateStreamCorpusTests.ClassifyFailure,
    /// also unwrapping XmlProcessingException wrappers from public CreateReader facades.</summary>
    internal static (string Outcome, string Status) ClassifyWalkFailure(
        Exception error, string kind, string readerSelection = "candidate")
    {
        while (error is XmlProcessingException processing and not ParserFailure && processing.InnerException is not null)
            error = processing.InnerException;

        if (string.Equals(readerSelection, "token", StringComparison.Ordinal))
        {
            if (error is InvalidOperationException ||
                error is XmlProcessingException { FailureKind: XmlProcessingFailureKind.MaxDepthExceeded or XmlProcessingFailureKind.MaxAttributesExceeded or XmlProcessingFailureKind.MaxNameLengthExceeded or XmlProcessingFailureKind.MaxSizeExceeded or XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded })
                return ("not-run", "policy/quota");
            if (error is NotSupportedException ||
                error is XmlProcessingException { FailureKind: XmlProcessingFailureKind.DtdProhibited })
                return ("not-run", "unsupported");
            if (error is FormatException)
                return ("reject", kind is "not-wf" or "error" ? "pass" : "mismatch");
        }

        if (error is not ParserFailure failure) return ("unexpected-error", "unexpected-error");
        string result = kind is "not-wf" or "error" ? "pass" : "mismatch";
        return failure.Code switch
        {
            ParserErrorCode.InvalidXmlSpace => ("unverified", "optional-report"),
            ParserErrorCode.UnparsedEntityInEntityValue or ParserErrorCode.MissingPriorParameterEntityBinding or
                ParserErrorCode.SystemIdentifierFragment => ("unverified", "unverified"),
            ParserErrorCode.ColonInProcessingInstructionTarget or ParserErrorCode.ColonInDtdDeclarationName or
                ParserErrorCode.ColonInNDataNotationName or ParserErrorCode.ColonInNotationAttributeMember or
                ParserErrorCode.ColonInGeneralEntityReference => ("reject", "namespace-" + result),
            ParserErrorCode.EntityBoundaryMismatch => failure.IsInGeneralEntityReplacement == true &&
                    failure.Location.EntityId > 0 && failure.Location.Line > 0 && failure.Location.Column > 0
                ? ("reject", result) : ("unverified", "unverified"),
            ParserErrorCode.UnparsedEntityReference or ParserErrorCode.ExternalParsedEntityInAttributeValue or
                ParserErrorCode.MalformedSubset or ParserErrorCode.MalformedDocument or ParserErrorCode.TruncatedToken or
                ParserErrorCode.InvalidEncoding or ParserErrorCode.RecursiveEntity => ("reject", result),
            ParserErrorCode.DocumentLimit or ParserErrorCode.EntityLimit or ParserErrorCode.EntityNestingLimit or
                ParserErrorCode.ElementNestingLimit or ParserErrorCode.ContentModelNestingLimit or ParserErrorCode.ExternalResource or
                ParserErrorCode.DtdProhibited or ParserErrorCode.LocationLimit => ("not-run", "policy/quota"),
            ParserErrorCode.UnsupportedDtdProfile or ParserErrorCode.UnsupportedXml11Profile or
                ParserErrorCode.UnsupportedEncoding => ("not-run", "unsupported"),
            _ => ("unexpected-error", "unexpected-error"),
        };
    }

    private static string FirstLine(string message)
    {
        int index = message.IndexOfAny(['\r', '\n']);
        return index < 0 ? message : message[..index];
    }

    private static byte[]? ReadBoundedSnapshot(Stream input, long limit)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        using var snapshot = new MemoryStream();
        byte[] buffer = new byte[4096];
        while (true)
        {
            int request = (int)Math.Min(buffer.Length, limit + 1 - snapshot.Length);
            int count = input.Read(buffer, 0, request);
            if (count == 0) return snapshot.ToArray();
            if (snapshot.Length + count > limit) return null;
            snapshot.Write(buffer, 0, count);
        }
    }
}
#endif
