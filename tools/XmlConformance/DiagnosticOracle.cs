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
// eduni/namespaces/1.0/rmt-ns10.xml: c853f87e10180879e95bd1f924e91c9abd3d277acb654259d4479094dcb4d54e
// AttributesSha256 hashes every effective attribute of the TEST element (not ancestor
// attributes): apply testcases.dtd defaults ENTITIES=none, RECOMMENDATION=XML1.0,
// NAMESPACE=yes when absent; retain every other attribute and omit absent #IMPLIED ones.
// Use XML-normalized values and namespace-expanded names (XName.ToString(): local name
// for no namespace, otherwise {namespace-uri}local). Sort names with StringComparer.Ordinal;
// concatenate name + '=' + value + '\n' per attribute, including the final LF; SHA256
// the UTF-8 bytes without BOM, rendered lowercase hex. All selected names/values are ASCII.
// These entries have exactly ENTITIES, ID, NAMESPACE, RECOMMENDATION, SECTIONS, TYPE, URI.
// Seventh original 012 authenticated directly from W3C xmlts20130923.zip
// (https://www.w3.org/XML/Test/xmlts20130923.zip), SHA256
// f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb.
// Catalog pin above: rmt-ns10.xml. 012 has NS1.0, SECTIONS=1, URI=012.xml,
// TYPE=not-wf, default ENTITIES=none/NAMESPACE=yes, no VERSION/EDITION.
// The original three version cases have RECOMMENDATION=XML1.0; the reserved-prefix
// case has NS1.0-errata1e. The two declaration-name cases have NS1.0 (SECTIONS=NE08),
// no VERSION/EDITION, and LF bytes; their wrapper resolves under eduni/namespaces/1.0/.
// All have TYPE=not-wf, ENTITIES=none and NAMESPACE=yes; Category is the diagnostic
// rule category, not the catalog TYPE. OASIS entries use single-quoted attributes.
// Manifest xml:base wrappers resolve URI under xmltest/, oasis/, and
// eduni/namespaces/errata-1e/ respectively; do not resolve against the external entity alone.
// Fixtures are UTF-8 (ASCII subset); preserve CRLF for the three version cases
// and LF for the namespace cases.
// Spans are zero-based raw byte offsets/lengths, not normalized character positions or
// required parser cursors. Normative references are XML 1.0 Fifth Edition and Namespaces
// in XML 1.0 Third Edition (incorporating NE13); no full conformance claim follows.
internal static class DiagnosticOracle
{
    internal const string ManifestSha256 = "a10d3fc409fc0de5ea1758d2e4fe6efcbc51df6d1942c80f299dbbe085b2fd52";

    internal static readonly IReadOnlyList<DiagnosticCase> Cases = System.Array.AsReadOnly(new[]
    {
        // Original primary ZIP and xmltest.xml pins above; CRLF retained.
        // Effective SECTIONS=2.4 [14], TYPE=not-wf, ENTITIES=none;
        // defaults NAMESPACE=yes, RECOMMENDATION=XML1.0; no VERSION/EDITION.
        new DiagnosticCase(
            "not-wf-sa-025", "xmltest/not-wf/sa/025.xml",
            "4be90368f0a9acfb3b102c65ba0ea99852a6ad2a0c30769b005e42a4cc2893e4", 16,
            "7ecc2b634ca1b6e16b88ebc97b1abe6fd21a4c823c0e771ed346479302f46480",
            "XML 1.0 section 2.4 [14] CharData (https://www.w3.org/TR/2008/REC-xml-20081126/#NT-CharData)",
            "raw-cdata-close-in-character-data", 5, 3,
            "Original character data contains raw ]]>. The span pins the final two brackets and greater-than sign, not any preceding bracket or parser cursor. Candidate corroboration requires MalformedDocument and its owned character-data guard; generic native rejection is not credited. The separate shipping UTF8 span observation cannot replace native corroboration."),
        new DiagnosticCase(
            "not-wf-sa-026", "xmltest/not-wf/sa/026.xml",
            "9db3402d9d62b52f23f83c5c87267fe965567471f00620901e5530210b6450b6", 17,
            "144874ec5061bc96cfd5fdd9279d9371d50c281a16efc56a72968518d384689c",
            "XML 1.0 section 2.4 [14] CharData (https://www.w3.org/TR/2008/REC-xml-20081126/#NT-CharData)",
            "raw-cdata-close-in-character-data", 6, 3,
            "Original character data contains raw ]]>. The span pins the final two brackets and greater-than sign, not any preceding bracket or parser cursor. Candidate corroboration requires MalformedDocument and its owned character-data guard; generic native rejection is not credited. The separate shipping UTF8 span observation cannot replace native corroboration."),
        new DiagnosticCase(
            "not-wf-sa-029", "xmltest/not-wf/sa/029.xml",
            "20a1018ff90a2b9752b392bff19cf341516cee34836e7d85bc5c50bb52b3d5af", 23,
            "c92862ab752cf37cb3b531007f4acd12fd3e567e9ccab4fd80abffff0b24a180",
            "XML 1.0 section 2.4 [14] CharData (https://www.w3.org/TR/2008/REC-xml-20081126/#NT-CharData)",
            "raw-cdata-close-in-character-data", 9, 3,
            "Original character data contains raw ]]>. The span pins the final two brackets and greater-than sign, not any preceding bracket or parser cursor. Candidate corroboration requires MalformedDocument and its owned character-data guard; generic native rejection is not credited. The separate shipping UTF8 span observation cannot replace native corroboration."),
        // Original archive/catalog pins are shared with E61 below; no decoded control.
        new DiagnosticCase(
            "rmt-e2e-27", "eduni/errata-2e/E27.xml",
            "65a9c205013317498d5c20db00c7cd9df7a00fadc442fafa72d7206648a04edb", 56,
            "6d755e8cba262df1fda4b1baa190839129b571f92bd55cd7e318ee936fd10d19",
            "XML 1.0 section 4.3.3 (https://www.w3.org/TR/2008/REC-xml-20081126/#charencoding)",
            "malformed-utf8", 43, 6,
            "Original E27 contains ED A0 80 ED B0 80: two surrogate-code-point triplets, not valid UTF-8 for a supplementary scalar and not replacement characters. Section 4.3.3 requires a fatal error for illegal byte sequences in the determined encoding. The raw source span is not a decoder or parser error offset. Only the experimental owned decoder guard with InvalidEncoding and an immediate DecoderFallbackException corroborates this category; native generic rejection remains unclassified."),
        // Authenticated from the primary original.zip (archive SHA256 below).
        // eduni/errata-2e/errata2e.xml SHA256:
        // e0b9d33d9e7785e905c26f07ebccfc0091d92453528730c25bd9aa58e3c762ee.
        // Explicit ID/URI/SECTIONS/TYPE/RECOMMENDATION; DTD defaults ENTITIES=none,
        // NAMESPACE=yes; no VERSION/EDITION. ASCII prefix, no physical BOM.
        new DiagnosticCase(
            "rmt-e2e-61", "eduni/errata-2e/E61.xml",
            "ff6abbe1012405bf727942aacac975423362e809e4641ad38fab1d282d4cd8ea", 48,
            "ff9a87f8a0ace5a5efa5e1768f5e8f367b8da9fd7f60fc10ba8c0a3ad07bf505",
            "XML 1.0 section 4.3.3 (https://www.w3.org/TR/2008/REC-xml-20081126/#charencoding)",
            "encoding-declaration-byte-mismatch", 30, 6,
            "Catalog XML1.0-errata2e E61: ASCII bytes beginning <?xml declare generic UTF-16 without a physical BOM. The actual bytes are not in the declared encoding; UTF-16 entities require a BOM. The raw span pins UTF-16, not parser coordinates. This is not a physical BOM contradiction. No decoded acceptance control or native generic-message attribution is inferred."),
        // Original ZIP SHA256 f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb.
        // Authenticated member xmlconf/xmltest/not-wf/sa/074.xml; catalog xmltest.xml
        // has the pin above. Explicit ENTITIES=none, ID/URI/SECTIONS/TYPE below;
        // defaults NAMESPACE=yes and RECOMMENDATION=XML1.0; no VERSION/EDITION.
        new DiagnosticCase(
            "not-wf-sa-074", "xmltest/not-wf/sa/074.xml",
            "71c02ff05652c206803bc2d2051fae75210bcfb5921dc6be448ef32c77051c5f", 79,
            "28206d87fe9ca865bd0507b113a18be851c76fc70a3951619a814671b96aa47a",
            "XML 1.0 section 4.3.2 (https://www.w3.org/TR/2008/REC-xml-20081126/#wf-entities)",
            "parsed-entity-content", 29, 6,
            "Internal parsed entity e has replacement text </foo><foo>, which cannot match content: its leading end tag closes an element opened outside this entity invocation. The raw span is </foo> in the declaration, not the reference or a required parser cursor. Matching names and balanced combined document text do not satisfy the entity well-formedness constraint. Production acceptance is not corroboration; candidate classification requires actual throw-site general-entity evidence and a positive invocation ID.") ,
        // ht-bh.xml SHA256 ef18c32b7867c63ab08caf6e8fd6ce7cad08939378b3fc161443b6e34ae986c3.
        // Effective defaults: ENTITIES=none, NAMESPACE=yes, RECOMMENDATION=XML1.0;
        // explicit ID/URI/SECTIONS/TYPE below, no VERSION/EDITION. Physical BOM EF BB BF.
        // Raw manifest base eduni/namespaces/misc/ is wrong; explicit custody overlay required.
        // Ninth original shares the authenticated ht-bh.xml catalog and explicit overlay.
        // Effective attributes: ID=hst-lhs-008, URI=008.xml, SECTIONS=4.3.3,
        // TYPE=not-wf, defaults above, no VERSION/EDITION. Physical BOM FE FF;
        // declaration value is UTF-16BE, not UTF-8 bytes or an unmarked signature.
        new DiagnosticCase(
            "hst-lhs-008", "eduni/misc/008.xml",
            "b79f9e33fed1756114406089b89d7dd77edd7d5e10512703c6d35cd1281f8783", 86,
            "7789453dd3ec42363a55e640dae4e8cec8f4c1a5925b1cd1b5b5d9de5ff10084",
            "XML 1.0 section 4.3.3 (https://www.w3.org/TR/2008/REC-xml-20081126/#charencoding)",
            "encoding-bom-conflict", 62, 10,
            "Catalog XML1.0 SECTIONS=4.3.3 TYPE=not-wf URI=008.xml: physical UTF-16BE BOM FE FF contradicts the declared encoding value utf-8 encoded in UTF-16BE. The span pins that value, not declaration grammar or parser coordinates. Strict UTF-16BE TextReader controls exclude exactly the two BOM bytes and cannot establish byte parity or corpus acceptance."),
        new DiagnosticCase(
            "hst-lhs-007", "eduni/misc/007.xml",
            "0fcc1fc486096eda1651958a907dfaa8c10c9602ba2c0e506dd4db19853d68ce", 51,
            "cca210e0893de76af4258a8e5d940985cd95e007a4ca9f15dfd2d6d73253d153",
            "XML 1.0 section 4.3.3 (https://www.w3.org/TR/2008/REC-xml-20081126/#charencoding)",
            "encoding-bom-conflict", 33, 10,
            "Catalog XML1.0 SECTIONS=4.3.3 TYPE=not-wf URI=007.xml: physical UTF-8 BOM EF BB BF contradicts the declared encoding value iso-8859-1. The span pins that value, not encoding declaration grammar or parser coordinates. Decoded TextReader controls cannot establish byte parity or corpus acceptance."),
        new DiagnosticCase(
            "rmt-ns10-012", "eduni/namespaces/1.0/012.xml",
            "4dede8c9498eadf6d39dbec5f1afa489d5ef6df95b9a1bdc4d453bb99344671b", 472,
            "4a86c6f2d0afb15e6f7ae883ff5608971daaf59ad57782ef126a13b7e0997054",
            "XML 1.0 section 3.3.3 (https://www.w3.org/TR/2008/REC-xml-20081126/#AVNormalize); Namespaces in XML 1.0 section 6.3 (https://www.w3.org/TR/2009/REC-xml-names-20091208/#uniqAttrs)",
            "duplicate-expanded-attribute", 450, 6,
            "Catalog NS1.0 section 1: xmlns:b is declared NMTOKEN, so attribute-value normalization strips its surrounding spaces, making both root namespace declaration values urn:xyzzy. The distinct lexical names a:attr and b:attr on bar therefore have the same expanded name. The raw span is the second attribute name b:attr in the bar start tag, not its DTD declaration. Only foo may be published before rejection; actual root GetAttribute values must both be urn:xyzzy. This is namespace attribute uniqueness, not validity checking or an ordinary lexical duplicate."),
        new DiagnosticCase(
            "rmt-ns10-042", "eduni/namespaces/1.0/042.xml",
            "2ff7553efa457354141c5f61a7560112f22b528203ecd052d298da9eebfaa8e2", 69,
            "c8d9e6db27fd4ff120b9d65dcbc57eb1015bec4c37d55a069618b8297794ac9d",
            "Namespaces in XML 1.0 Third Edition [4] NCName and section 7 (https://www.w3.org/TR/2009/REC-xml-names-20091208/#Conformance)",
            "colon-in-pi-target", 51, 1,
            "Original primary ZIP member xmlconf/eduni/namespaces/1.0/042.xml, authenticated with rmt-ns10.xml above. Effective attributes: ENTITIES=none, ID=rmt-ns10-042, NAMESPACE=yes, RECOMMENDATION=NS1.0, SECTIONS=NE08, TYPE=not-wf, URI=042.xml; no VERSION/EDITION. The span is the colon in PI target a:b, not its data. XML permits a colon in Name; namespace-aware PI targets must be NCNames. No XML-alone malformed syntax, native cause, validity or required parser cursor is inferred."),
        new DiagnosticCase(
            "rmt-ns10-043", "eduni/namespaces/1.0/043.xml",
            "8adddafc4435c4303a3e0a6b823cc6aeffa9f6e1a4983a228f0a94ffb0734bc7", 119,
            "61f893bef9dc440368c7471f04e73bf63f678ea6e1ed4e6e9332b4f6eea0714b",
            "Namespaces in XML 1.0 section 6.1 (https://www.w3.org/TR/2009/REC-xml-names-20091208/#Conformance)",
            "colon-in-dtd-declaration-name", 97, 1,
            "Catalog NS1.0 NE08: the colon in ENTITY declaration Name a:b violates the namespace constraint on entity names. The one-byte raw span is in the declaration, not a reference; the entity is unused. No validity credit or parser cursor is inferred."),
        new DiagnosticCase(
            "rmt-ns10-044", "eduni/namespaces/1.0/044.xml",
            "47555bc24bcb1b73f0c01d060614b4d994296ef9d225860ab8261748a7511ed2", 131,
            "77ca7c77171de30bac2c4c8523921419169f3d3a60d4dae9fbf7d64da43247ef",
            "Namespaces in XML 1.0 section 6.1 (https://www.w3.org/TR/2009/REC-xml-names-20091208/#Conformance)",
            "colon-in-dtd-declaration-name", 99, 1,
            "Catalog NS1.0 NE08 and the fixture comment say entity, but actual markup is NOTATION a:b. The one-byte raw span is the colon in that declaration Name, not an NDATA reference. The unused notation violates the namespace constraint on notation names. No external resource is required, and no validity credit or parser cursor is inferred."),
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
