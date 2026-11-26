using System.Collections.Generic;

namespace XmlConformance;

internal sealed record DiagnosticCase(string Id, string RelativePath, string Sha256, int Length,
    string AttributesSha256, string Rule, string Category, int Offset, int SpanLength, string Rationale);

// Independent source-only oracle for #4/#148; no parser observations were used.
// Original root: /home/chase/Coding/CSharp/Personal/Libraries/System.Text.Xml/corpus/w3c-20130923/xmlconf
// Manifest: xmlconf.xml. Its hash pins only the manifest, not its includes or fixtures.
// Catalog SHA256 pins:
// xmltest/xmltest.xml: f4b3f9b7a2200f53a35cf4995da12aa851e196fcd517d90d93ff00480ce89102
// oasis/oasis.xml: 9c64aa65bf4a63a19691e9eb0f0536910e8c72c366d72d77113b942574ec7638
// eduni/namespaces/errata-1e/errata1e.xml: bdc56805fdf32c03a689fa77a4d0a0b84b67d30b32044992c401470f8a4c527f
// AttributesSha256 hashes every effective attribute of the TEST element (not ancestor
// attributes): apply testcases.dtd defaults ENTITIES=none, RECOMMENDATION=XML1.0,
// NAMESPACE=yes when absent; retain every other attribute and omit absent #IMPLIED ones.
// Use XML-normalized values and namespace-expanded names (XName.ToString(): local name
// for no namespace, otherwise {namespace-uri}local). Sort names with StringComparer.Ordinal;
// concatenate name + '=' + value + '\n' per attribute, including the final LF; SHA256
// the UTF-8 bytes without BOM, rendered lowercase hex. All selected names/values are ASCII.
// These entries have exactly ENTITIES, ID, NAMESPACE, RECOMMENDATION, SECTIONS, TYPE, URI.
// The first three have RECOMMENDATION=XML1.0; the fourth has NS1.0-errata1e.
// All have TYPE=not-wf, ENTITIES=none and NAMESPACE=yes; Category is the diagnostic
// rule category, not the catalog TYPE. OASIS entries use single-quoted attributes.
// Manifest xml:base wrappers resolve URI under xmltest/, oasis/, and
// eduni/namespaces/errata-1e/ respectively; do not resolve against the external entity alone.
// Fixtures are UTF-8 (ASCII subset); preserve CRLF for the first three and LF for the fourth.
// Spans are zero-based raw byte offsets/lengths, not normalized character positions or
// required parser cursors. Normative references are XML 1.0 Fifth Edition and Namespaces
// in XML 1.0 Third Edition (incorporating NE13); no full conformance claim follows.
internal static class DiagnosticOracle
{
    internal const string ManifestSha256 = "a10d3fc409fc0de5ea1758d2e4fe6efcbc51df6d1942c80f299dbbe085b2fd52";

    internal static readonly IReadOnlyList<DiagnosticCase> Cases = System.Array.AsReadOnly(new[]
    {
        new DiagnosticCase(
            "not-wf-sa-102", "xmltest/not-wf/sa/102.xml",
            "fb4b62a170914a0971cc71cb7a75a25d26880705fe07002472c77610b4222d72", 38,
            "d5fff240125fadcf9dcb891fac7ab80968e8cf7685c811380e83dbca6b1b0d55",
            "XML 1.0 section 2.8 [26] VersionNum (https://www.w3.org/TR/2008/REC-xml-20081126/#NT-VersionNum)",
            "invalid-version-number", 18, 1,
            "Catalog SECTIONS=2.8 [26] identifies an illegal space in the version number. VersionNum is '1.' [0-9]+; the space inside the quoted value 1.0 is not permitted. The raw span is that space, not the permitted whitespace after the closing quote. No other violation identified by source inspection."),
        new DiagnosticCase(
            "o-p26fail1", "oasis/p26fail1.xml",
            "bc7d5972546842d7af7b2690b120111dd05acd2fb6e735c79c21769d496bf48b", 32,
            "39f2b627fb5f1559ff7e56a9d9bdaf4a286664afff910b6f8577252c90c65dc5",
            "XML 1.0 section 2.8 [26] VersionNum (https://www.w3.org/TR/2008/REC-xml-20081126/#NT-VersionNum)",
            "invalid-version-number", 18, 1,
            "Catalog SECTIONS=2.8 [26] identifies an illegal character in VersionNum. The question mark in the quoted value 1.0? violates '1.' [0-9]+; it is not part of the later ?> declaration terminator. No other violation identified by source inspection."),
        new DiagnosticCase(
            "o-p26fail2", "oasis/p26fail2.xml",
            "26d605e9456b1a5cd9b76e0348c9b00a30489b8754564f33fbf4e32bde220097", 32,
            "8435bfd42cfcbb00b40c9d2ad7064a12795acb77ec48faa79a21aa95511d33fb",
            "XML 1.0 section 2.8 [26] VersionNum (https://www.w3.org/TR/2008/REC-xml-20081126/#NT-VersionNum)",
            "invalid-version-number", 18, 1,
            "Catalog SECTIONS=2.8 [26] identifies an illegal character in VersionNum. The caret in the quoted value 1.0^ violates '1.' [0-9]+. No other violation identified by source inspection."),
        new DiagnosticCase(
            "rmt-ns-e1.0-13c", "eduni/namespaces/errata-1e/NE13c.xml",
            "16569bc38e866ff0c49d7c8534efac7193ff5f85dc7b0b4fde7663db8d73bcaa", 131,
            "3862d4b2661a239f062ca7ed13975d6d28d017a6f734b07dafed17f05d829258",
            "Namespaces in XML 1.0 section 3, NSC: Reserved Prefixes and Namespace Names (https://www.w3.org/TR/2009/REC-xml-names-20091208/#xmlReserved)",
            "reserved-xmlns-element-prefix", 119, 5,
            "Catalog RECOMMENDATION=NS1.0-errata1e, SECTIONS=NE13 says elements must not have prefix xmlns. Section 3 explicitly forbids that prefix on element names; the raw span is xmlns in the actual empty-element tag, not its earlier DTD declaration. The DOCTYPE name foo differs from xmlns:foo, a validity-only root type issue, not a second well-formedness error. DTD-prohibition policy can reject earlier but is not evidence of this namespace error. No required first-error ordering is asserted.")
    });
}
