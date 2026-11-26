# Conformance checkpoint 2: strict node guards and catalog correction

Scope: issues #4/#7, following cf44593. This is not a parser replacement or a full-spec certification.
Primary evidence: [step-2 summary](evidence/conformance-step2-summary.json), including all remaining failed IDs.
All counts below use .NET10.0.8 and the same XML1.0 edition5 / namespace-aware internal-DTD-only profile.

## Changes with verified behavior

1. The shared reader checks the *whole* XML declaration version token against XML1.0
   [VersionNum [26]](https://www.w3.org/TR/2008/REC-xml-20081126/#NT-VersionNum),
   not only the native reader's accepted prefix. This rejects malformed suffixes/whitespace/non-ASCII digits.
   Fixed corpus IDs: not-wf-sa-102, o-p26fail1, o-p26fail2.
2. Element tokens with the exact prefix xmlns fail the
   [Reserved Prefixes constraint](https://www.w3.org/TR/2009/REC-xml-names-20091208/#xmlReserved).
   Fixed ID: rmt-ns-e1.0-13c. An unprefixed xmlns element and nonfatal other xml* prefixes remain legal.
3. Guard, quota and native-parser exceptions leave the wrapper in ReadState.Error; later Read calls do
   not advance. Close still produces ReadState.Closed. Serializer, public reader, Skip and converter
   subtree paths share the guards. Inputs are not rewritten.
4. An explicit optional JSON overlay changes one TESTCASES xml:base in memory from
   eduni/namespaces/misc/ to eduni/misc/. It is pinned to the root catalog SHA-256 and reported with nine
   affected case IDs. Files and expected outcomes do not change. No overlay is implicit.
   Eight cases pass; hst-lhs-007 exposes an additional existing encoding mismatch.

## Current results

| Run | Pass | Mismatch | Not run | Harness errors |
|---|---:|---:|---:|---:|
| Initial cf44593 raw | 1,386 | 323 | 867 | 9 |
| Current raw | 1,390 | 319 | 867 | 9 |
| Current explicit path overlay | 1,398 | 320 | 867 | 0 |

Each catalog has 2,585 cases; both current runs exit1. The extra overlaid mismatch is newly runnable,
not a runtime regression. The supplemental misc-only run remains 8 pass / 1 mismatch.

## Triage of the 320 overlaid mismatches

| Group | Count | Evidence and normative rule | Disposition |
|---|---:|---|---|
| Fifth Edition name rules | 313 | 301 valid and 12 invalid name-focused inputs; native name diagnostics identify code points legal under XML1.0 [NameStartChar/NameChar [4]/[4a]](https://www.w3.org/TR/2008/REC-xml-20081126/#NT-NameStartChar). 312 diagnostics expose hex; the remaining case identifies U+02FE in its token. | Native lexical/DTD machinery must change; no name-rewriting workaround. |
| Other 1.x version | 1 | x-rmt-008b declares 1.7; XML1.0 [§2.8](https://www.w3.org/TR/2008/REC-xml-20081126/#sec-prolog-dtd) says process a 1.x declaration as 1.0 if it uses no newer features. Native reader rejects before our guard. | New backend/fork needed to broaden acceptance correctly. |
| Entity boundary nesting | 1 | not-wf-sa-074: an internal entity closes and reopens an enclosing element. XML1.0 [§4.3.2](https://www.w3.org/TR/2008/REC-xml-20081126/#wf-entities) requires each replacement text to match content. | Native expansion boundary handling remains open. |
| Typed attribute normalization | 1 | rmt-ns10-012: NMTOKEN namespace declaration spaces must collapse under XML1.0 [§3.3.3](https://www.w3.org/TR/2008/REC-xml-20081126/#AVNormalize), making two attributes' expanded names duplicate. | Fix DTD normalization before namespace binding, not a local trim of namespace URIs. |
| DTD colon names | 2 | rmt-ns10-043 entity / rmt-ns10-044 notation: [Namespaces §7](https://www.w3.org/TR/2009/REC-xml-names-20091208/#Conformance) forbids colons in entity/notation/PI names. | DTD parser must enforce NCName; unused declarations must also be checked. |
| Undeclared entity with internal PE | 1 | rmt-e3e-13 uses an internal parameter entity, no standalone=yes. XML1.0 [Entity Declared](https://www.w3.org/TR/2008/REC-xml-20081126/#wf-entdeclared) distinguishes this validity error from a well-formedness error. Nonvalidating profile expects acceptance, native reader rejects. | Keep mismatch visible. Serializer must not silently drop unresolved content to make this pass. |
| BOM/declaration mismatch | 1 | hst-lhs-007: UTF-8 BOM with iso-8859-1 declaration. XML1.0 [§4.3.3](https://www.w3.org/TR/2008/REC-xml-20081126/#charencoding) / encoding detection. | Stream decoder needs explicit encoding-consistency handling. TextReader cannot certify original bytes. |

This groups every observed mismatch against the selected edition. It does not independently certify every
diagnostic or canonical output; the 313 repetitive name cases were grouped using catalog metadata,
diagnostics, representative inputs and a code-point range check against the normative productions.
No category or expected result was changed to suppress a failure.

## E13 decoded XML 1.0 attribution (implementation only)

The historical native mismatch above remains unchanged. `EditionMatrix.EvaluateDecoded`
now admits a single byte-pinned exception for nonvalidating syntax observation, not
validity, serializer, native-reader acceptance or general unresolved-entity support.
Independent local ZIP inspection (Python hashlib/zipfile, no SDK or network) found:

- `/var/tmp/stx-p3-corpuszip01/original.zip`: 1,574,648 bytes, SHA-256
  `f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb`, matching the existing archive pin.
- Exactly one `xmlconf/eduni/errata-3e/E13.xml`: 252 bytes, SHA-256
  `40470ff5f2281476ed4521e066d85122e9cc240f1fa916f97bd095644540fa14`.
  Original bytes declare and reference internal `%pe;`, declare `ent1`, and retain
  undeclared `&ent2;` in document content; no standalone declaration or external subset.

The exception requires kind `invalid`, XML 1.0 decoding, true reader EOF, exactly
one application-observed `EntityReference` named `ent2`, matching unresolved name
and Content context, document occurrence EntityId 0, PE-history true, neither PE
occurrence nor PE-expansion ancestry, published DTD PE-history true, external subset
explicitly false and standalone absent. Every other unresolved node or attribute
occurrence disqualifies it. At EOF the fixture is identified by byte length and digest independently of observed nodes: silently dropping `ent2` cannot yield ordinary syntax credit. Existing report input hashing is unchanged. Nothing synthesizes
replacement text or changes parser routing, signature, callers or XML 1.1 policy.

Source tracing confirms ParserInput initializes the document frame with EntityId 0
and increments IDs before pushing entity frames. ReadText retains a ReferenceNode
(or pending node) from missing-binding occurrence metadata; the matrix observes it
before attribute navigation. Attribute metadata/value parts are separately screened.
Read returns false with EndOfFile only after complete-root and entity-boundary checks.
The matrix dispatcher and per-ordinal reuse retain existing syntax-only expectations.

EntityBoundaryMismatch now gives a syntax rejection only with positive saved
general-entity provenance, positive entity ID and positive line/column. Missing or
incoherent evidence (including document-frame failures) remains unverified. Earlier
missing-binding, prior-unresolved, policy and XML 1.1 declaration checks retain priority;
the earlier syntax-code allowlist is unchanged for all other codes.

Final gate still requires fresh independent review, test authorship and authorized
execution. No tests were authored or run here. In particular, compile/runtime delivery
of the exact single occurrence and mutation/unknown-evidence rejection remain unverified;
source tracing is not execution evidence. Document-frame boundary failures deliberately
receive no syntax credit, even if a future richer proof could establish them.

## Parser direction and remaining decision gate

Follow-up: [the reproducible feasibility audit](PARSER-FEASIBILITY.md) confirms that the unchanged
four-file seed cannot compile against public System.Xml references. It also measures writer/metadata
name limitations; no replacement was adopted. The initial direction below is historical context.

Pinned .NET10 source confirms that reader implementation is internal sealed:
[XmlTextReaderImpl](https://github.com/dotnet/runtime/blob/b82454cad0aaaae3db2cf18fbf2cccc36e201ccc/src/libraries/System.Private.Xml/src/System/Xml/Core/XmlTextReaderImpl.cs).
Its declaration parser tests StartsWith("1.0") around line3784; document/DTD name predicates consult
[XmlCharType](https://github.com/dotnet/runtime/blob/b82454cad0aaaae3db2cf18fbf2cccc36e201ccc/src/libraries/System.Private.Xml/src/System/Xml/XmlCharType.cs) /
[DtdParser](https://github.com/dotnet/runtime/blob/b82454cad0aaaae3db2cf18fbf2cccc36e201ccc/src/libraries/System.Private.Xml/src/System/Xml/Schema/DtdParser.cs).
No public setting/override point identified in those paths provides Fifth Edition grammar.

Next feasibility direction: isolate the smallest managed reader/DTD fork retaining the XmlReader contract
and this library's quotas/external-denial boundary. Audit runtime-internal dependencies and MIT notices
before vendoring; compare its name/version/DTD cases with stock System.Xml. This is a selected
investigation direction, NOT an implemented or proven conforming backend.
A fresh parser would duplicate encoding/entity/namespace machinery; a native dependency adds deployment
and ownership complexity. Neither is silently added in this checkpoint. No independently verified
managed alternative was established by the bounded research.

A reader fork alone would not establish whole-library Fifth Edition support: contract name validation
currently uses XmlConvert.VerifyNCName and output uses the native XmlWriter. Their name tables and
round-trip behavior also require audit/replacement before broader names can be advertised.
