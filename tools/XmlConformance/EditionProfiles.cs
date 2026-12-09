using System.Xml.Linq;

namespace XmlConformance;

internal sealed record EditionProfile(string Id, string RecommendationUri, string Status)
{
    [System.Text.Json.Serialization.JsonIgnore]
    internal bool Xml11EngineSelected { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    internal bool FourthEngineSelected { get; init; }
    private bool FourthTarget => Id is "XML10-ed4" or "NS10-ed3";
    // Invocation-only projection; All and Classify always retain registry semantics.
    internal EditionProfile ForFourthExecution() => this with { FourthEngineSelected = true };
    // Availability describes selectable processing, not suite applicability or certification.
    public string Availability => FourthEngineSelected
        ? (FourthTarget ? "supported-processing-combination" : "inventory-only-in-fourth-mode")
        : Xml11EngineSelected ? "experimental-bounded-subset" : Id switch
    {
        "XML10-ed5" or "NS10-ed3" => "supported-processing-combination",
        "XML11-ed1" or "XML11-ed2" or "NS11-ed1" or "NS11-ed2" => "unsupported-deferred",
        _ => "historical-no-selectable-mode"
    };
    public string AvailabilityReason => FourthEngineSelected
        ? (FourthTarget
            ? "Opt-in public complete-value original-byte XML 1.0 Fourth / Namespaces 1.0 Third processing; complete edition conformance is unverified."
            : "Fourth invocation executes only XML10-ed4/NS10-ed3; this row remains inventory-only.")
        : Availability switch
    {
        "experimental-bounded-subset" => "Opt-in XML11-ed2/NS11-ed2 original-byte syntax subset only; not complete conformance or exclusive edition attribution.",
        "supported-processing-combination" => "Bounded syntax execution targets XML 1.0 Fifth / Namespaces 1.0 Third together; complete edition conformance is unverified.",
        "unsupported-deferred" => "XML 1.1 / Namespaces 1.1 processing is not implemented; separate opt-in version handling and integration evidence are deferred. Existing 1.x lexical acceptance is not XML 1.1 support.",
        _ => "Historical compatibility is not established: no selectable historical edition semantics exist. Shared suite cases or current-mode results do not prove this edition."
    };
    // Recommendation inventory and harness configuration are independent axes.
    // In particular, a normative XML reference is not a required edition pairing.
    public string RecommendationFamily => Id.StartsWith("NS", StringComparison.Ordinal) ? "namespaces" : "xml";
    public string Version => Id.Contains("10", StringComparison.Ordinal) ? "1.0" : "1.1";
    public string Edition => Id[^1..];
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "Serialized as JSON report property.")]
    public string PairingAuthority => "harness-choice-not-w3c-required";
    public IReadOnlyList<string> NormativeXmlReferences => Id switch
    {
        "NS10-ed1" => new[] { "XML10-ed1" },
        "NS10-ed2" => new[] { "XML10-ed4" },
        // Third Edition cites the rolling XML 1.0 Recommendation, not an edition mandate.
        "NS10-ed3" => new[] { "XML1.0-edition-unspecified" },
        "NS11-ed1" => new[] { "XML10-ed3", "XML11-ed1" },
        "NS11-ed2" => new[] { "XML10-ed4", "XML11-ed2" },
        _ => Array.Empty<string>()
    };
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "Serialized as JSON report property.")]
    public string HistoricalBinarySupport => "unverified";
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "Serialized as JSON report property.")]
    public string CompleteConformance => "unverified";
    public string ExecutionPolicy => FourthEngineSelected
        ? (FourthTarget ? "explicit-selection-and-fourth-policy-only" : "inventory-only")
        : Xml11EngineSelected ? "explicit-selection-bounded-xml11-subset" : string.Equals(Availability, "supported-processing-combination"
, StringComparison.Ordinal) ? "explicit-selection-and-legacy-policy-only" : "inventory-only";
    public string? ProcessingCombination => FourthEngineSelected
        ? (FourthTarget ? "XML10-ed4/NS10-ed3" : null)
        : Xml11EngineSelected ? "XML11-ed2/NS11-ed2" : string.Equals(Availability, "supported-processing-combination"
, StringComparison.Ordinal) ? "XML10-ed5/NS10-ed3" : null;
}

internal static class EditionProfiles
{
    internal static IReadOnlyList<EditionProfile> All { get; } = Array.AsReadOnly(new[]
    {
        new EditionProfile("XML10-ed1", "https://www.w3.org/TR/1998/REC-xml-19980210", "unverified"),
        new EditionProfile("XML10-ed2", "https://www.w3.org/TR/2000/REC-xml-20001006", "unverified"),
        new EditionProfile("XML10-ed3", "https://www.w3.org/TR/2004/REC-xml-20040204/", "unverified"),
        new EditionProfile("XML10-ed4", "https://www.w3.org/TR/2006/REC-xml-20060816/", "unverified"),
        new EditionProfile("XML10-ed5", "https://www.w3.org/TR/2008/REC-xml-20081126/", "unverified"),
        new EditionProfile("XML11-ed1", "https://www.w3.org/TR/2004/REC-xml11-20040204/", "unsupported"),
        new EditionProfile("XML11-ed2", "https://www.w3.org/TR/2006/REC-xml11-20060816/", "unsupported"),
        new EditionProfile("NS10-ed1", "https://www.w3.org/TR/1999/REC-xml-names-19990114/", "unverified"),
        new EditionProfile("NS10-ed2", "https://www.w3.org/TR/2006/REC-xml-names-20060816/", "unverified"),
        new EditionProfile("NS10-ed3", "https://www.w3.org/TR/2009/REC-xml-names-20091208/", "unverified"),
        new EditionProfile("NS11-ed1", "https://www.w3.org/TR/2004/REC-xml-names11-20040204/", "unsupported"),
        new EditionProfile("NS11-ed2", "https://www.w3.org/TR/2006/REC-xml-names11-20060816/", "unsupported")
    });

    // Conservative execution subset; applicability inventory remains unchanged.
    internal static string? Xml11SkipReason(XElement test)
    {
        string Get(string name) => (string?)test.Attribute(name) ?? "";
        // Classify is authoritative for edition applicability; provenance is a separate gate.
        if (!All.Where(p => p.Id is "XML11-ed2" or "NS11-ed2")
            .Any(p => string.Equals(Classify(p, test).Status, "applicable", StringComparison.Ordinal)))
            return "No applicable XML11-ed2/NS11-ed2 classification.";
        if (Get("RECOMMENDATION") is not ("XML1.1" or "NS1.1" or "XML1.0-errata2e"))
            return "XML 1.1 execution requires known XML11/NS11 or XML1.0-errata2e provenance.";
        if (!string.Equals(Get("VERSION"), "1.1", StringComparison.Ordinal))
            return "XML 1.1 execution requires unambiguous VERSION=1.1 metadata; XML 1.0 documents are ineligible.";
        if (string.Equals(Get("NAMESPACE"), "no", StringComparison.Ordinal)) return "Namespace-disabled processing is unavailable.";
        if (Get("ENTITIES") is not ("" or "none")) return "External entity profile is unavailable.";
        if (string.Equals(Get("TYPE"), "error", StringComparison.Ordinal)) return "Optional error case is not executed.";
        return null;
    }

    internal static (string Status, string Reason) Classify(EditionProfile profile, XElement test)
    {
        if (!All.Contains(profile)) return ("harness-error", "Unknown or altered edition profile.");
        if (test.Name != "TEST") return ("harness-error", "Expected a catalog TEST element.");
        string? Get(string name) => (string?)test.Attribute(name);
        // These are TEST attribute defaults in the pinned DTD, not ancestor attributes.
        string recommendation = Get("RECOMMENDATION") ?? "XML1.0";
        string entities = Get("ENTITIES") ?? "none";
        string namespaces = Get("NAMESPACE") ?? "yes";
        string[] Tokens(string name) => (Get(name) ?? "").Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        var versions = Tokens("VERSION");
        var editions = Tokens("EDITION");
        if (recommendation is not ("XML1.0" or "XML1.1" or "NS1.0" or "NS1.1"
            or "XML1.0-errata2e" or "XML1.0-errata3e" or "XML1.0-errata4e" or "NS1.0-errata1e"))
            return ("harness-error", "Unknown RECOMMENDATION.");
        if ((Get("VERSION") is not null && versions.Length == 0)
            || versions.Any(v => v is not ("1.0" or "1.1"))
            || (Get("EDITION") is not null && editions.Length == 0)
            || editions.Any(e => e is not ("1" or "2" or "3" or "4" or "5")))
            return ("harness-error", "Invalid or unsupported VERSION/EDITION metadata.");
        if (Get("TYPE") is not ("valid" or "invalid" or "not-wf" or "error")
            || entities is not ("none" or "both" or "parameter" or "general")
            || namespaces is not ("yes" or "no"))
            return ("harness-error", "Invalid TYPE, ENTITIES or NAMESPACE metadata.");

        bool namespaceProfile = profile.Id.StartsWith("NS", StringComparison.Ordinal);
        if (namespaceProfile != recommendation.StartsWith("NS", StringComparison.Ordinal))
            return ("not-applicable", "Different recommendation family (XML versus Namespaces).");
        if (namespaceProfile)
        {
            // EDITION is an XML edition, never a Namespaces edition. Do not invent a pairing.
            // The pinned errata-1e catalog explicitly shares these three NE13 cases.
            bool sharedErratum = string.Equals(recommendation, "NS1.0-errata1e"
, StringComparison.Ordinal) && Get("ID") is "rmt-ns-e1.0-13a" or "rmt-ns-e1.0-13b" or "rmt-ns-e1.0-13c"
                && string.Equals(Get("SECTIONS"), "NE13", StringComparison.Ordinal) && string.Equals(Get("TYPE"), "not-wf"
, StringComparison.Ordinal) && string.Equals(Get("URI"), "NE13" + Get("ID")![^1] + ".xml"
, StringComparison.Ordinal) && Get("VERSION") is null && Get("EDITION") is null;
            bool ns11 = string.Equals(recommendation, "NS1.1", StringComparison.Ordinal);
            if (!sharedErratum && ns11 != profile.Id.StartsWith("NS11", StringComparison.Ordinal))
                return ("not-applicable", "Different Namespaces recommendation version.");
        }
        else
        {
            if (editions.Length != 0 && versions.Length != 1)
                return ("unresolved", "EDITION requires one explicit XML VERSION for unambiguous edition attribution; no cross-version assumption is made.");
            string version = profile.Id.StartsWith("XML10", StringComparison.Ordinal) ? "1.0" : "1.1";
            if (versions.Length != 0 && !versions.Contains(version))
                return ("not-applicable", "VERSION excludes this XML version.");
            if (editions.Length != 0 && !editions.Contains(profile.Id[^1..]))
                return ("not-applicable", "EDITION excludes this XML edition.");
        }
        if (namespaceProfile && editions.Length != 0 && versions.Length != 1)
            return ("unresolved", "XML EDITION lacks one explicit XML VERSION; execution compatibility is unresolved.");
        if (string.Equals(namespaces, "no", StringComparison.Ordinal))
            return ("policy-excluded", "Namespace-disabled processing is outside the namespace-aware harness policy.");
        if (!string.Equals(entities, "none", StringComparison.Ordinal))
            return ("policy-excluded", "Declared external entities are outside the internal-DTD-only harness policy.");
        if (string.Equals(Get("TYPE"), "error", StringComparison.Ordinal))
            return ("optional", "Catalog TYPE=error is outside mandatory syntax outcomes; individual cases may still require a fatal error when an encoding is unsupported.");
        return ("applicable", namespaceProfile
            ? "Namespaces family matches; XML VERSION/EDITION remain independent processing constraints, not namespace edition selectors. No namespace edition metadata is declared."
            : "XML VERSION/EDITION include this row (absence means shared); RECOMMENDATION is provenance, not a version override.");
    }
}
