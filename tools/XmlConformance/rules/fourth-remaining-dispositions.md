# Fourth Edition remaining named-rule dispositions

Issue #4. This is a gap/disposition ledger, not new conformance evidence.
Identity is `XML10-ed4` + kind + key from [registry.json](registry.json),
with anchors in the [16 August 2006 Recommendation](https://www.w3.org/TR/2006/REC-xml-20060816/)
(SHA-256 `a520bc8c34a6ae9a6b9f80440f0edc5d017c8562f6ec259d3888f2a2a3520021`).

The positive Fourth index contains 132 links across 72 production rules. Its
50 unlinked identities comprise 12 productions, 12 WFCs and 26 VCs; the latter
have a separate [historical validity ledger](sealed-validity-453d668.json).
These tables identify exactly the other 24 identities. A disposition is not
a new fixture-rule link, a complete rule assessment, a refusal counted as a
pass, or a finding of an implementation defect. No coverage counts change.

## Productions (12)

| Key | Name | Anchor | Disposition and limit |
| --- | --- | --- | --- |
| `30` | extSubset | `NT-extSubset` | Policy-excluded external context; no external subset observation. |
| `31` | extSubsetDecl | `NT-extSubsetDecl` | Bounded structural disposition (PE decision): complete declarations, separators, admitted PE inclusions. Actual external subset and conditional-section alternatives excluded. |
| `61` | conditionalSect | `NT-conditionalSect` | Policy-excluded external grammar; internal-subset prohibition does not establish external support. |
| `62` | includeSect | `NT-includeSect` | Policy-excluded external grammar. |
| `63` | ignoreSect | `NT-ignoreSect` | Policy-excluded external grammar. |
| `64` | ignoreSectContents | `NT-ignoreSectContents` | Policy-excluded external grammar. |
| `65` | Ignore | `NT-Ignore` | Policy-excluded external grammar. |
| `69` | PEReference | `NT-PEReference` | Bounded internal PE relevance (PE decision and `pe.one-level.no`); not complete reference/replacement coverage. |
| `72` | PEDecl | `NT-PEDecl` | Bounded internal PE declaration relevance (same evidence); not every declaration alternative. |
| `74` | PEDef | `NT-PEDef` | Bounded internal EntityValue alternative (same evidence); external PE definition and comprehensive replacement correctness not assessed. |
| `77` | TextDecl | `NT-TextDecl` | Policy-excluded external context; XMLDecl is not TextDecl. |
| `78` | extParsedEnt | `NT-extParsedEnt` | Policy-excluded external context; internal replacement is not external parsed entity evidence. |

## Well-formedness constraints (12)

| Key / anchor | Name | Disposition and limit |
| --- | --- | --- |
| `wfc-PEinInternalSubset` | PEs in Internal Subset | Bounded structural, positive-only (PE decision): admitted recognized inclusions between declarations. External-context exceptions excluded. |
| `ExtSubset` | External Subset | Policy-excluded context; resource denial is not WFC satisfaction. |
| `PE-between-Decls` | PE Between Declarations | Bounded restricted structural disposition (PE decision); not complete external-context coverage. |
| `GIMatch` | Element Type Match | Historical exception observation only (`syntax.mismatched-end`); normative assessment incomplete. |
| `uniqattspec` | Unique Att Spec | Unassessed by these ledgers/decisions. |
| `NoExternalRefs` | No External Entity References | WFC unassessed by these ledgers; external expansion policy-excluded. Denial does not establish the entire constraint. |
| `CleanAttrVals` | No < in Attribute Values | Unassessed by these ledgers/decisions. |
| `wf-Legalchar` | Legal Character | Existing legal-character positive evidence in exercised contexts (Char gate); not exhaustive illegal-reference rejection or fatal detection. |
| `wf-entdeclared` | Entity Declared | Bounded existing internal declaration/origin scope; remaining WFC assessment open. Distinct from VC `vc-entdeclared` and E13's incomplete-invalid disposition. |
| `textent` | Parsed Entity | Unassessed by these ledgers/decisions. |
| `norecursion` | No Recursion | Unassessed by these ledgers/decisions. |
| `indtd` | In DTD | Unassessed by these ledgers/decisions. |

Unassessed means the listed evidence does not independently establish the rule;
it is not a finding that the parser lacks a check or fails the rule. Positive
syntax acceptance and finite validity results are not blanket WFC evidence.

## Evidence pointers and boundaries

- Positive index: `/var/tmp/stx-fourth-inert-index-8c3428b-gate01/fourth-index.json`,
  SHA-256 `df44fd14710dd506842ebc438dbc78c50b812b311b763f56275336ec9ac96822`.
  No change to the 21 cases or 132 links. The index records retained original
  observations, not exact attribution of historical catalog citations to Fourth.
- Validity ledger: `sealed-validity-453d668.json`, SHA-256
  `dc559255b103eae35013bb5c23ca9cd34b95d7845ac37bb2110a87877a47b2b6`.
  Fourth row offsets 67, 190, 313, 436 (`pe.one-level.no`) are complete Valid
  observations at the historical `453d668` implementation revision. The
  separate relevance of those rows to the admitted internal PE grammar does
  not change their recorded VC attribution or count them as new observations.
  Fourth row offsets 62, 185, 308, 431 (`syntax.mismatched-end`) report
  `System.Text.Xml.XmlProcessingException` and remain
  `ContractOnly_NotNormativePass`; no complete validity or WFC pass is claimed.
- PE decision: `/var/tmp/stx-pe-nesting-adjudication01/decision.md`, SHA-256
  `c3d1f5b5b7c624f73e47349e01953f7f9bca894089ad8d178aa5d2491ca8eaa2`,
  historical revision `1d1fda0afc98122620c26343de5ad29e03de3351`. Bounded
  internal structural evidence, including Fourth source lines 409–424 for
  `PE-between-Decls` and `NT-extSubsetDecl`; no general external/context
  nesting claim. The historical 40 positive observations are a subset of
  the existing qualified validity witness, not additional observations.
- Fatal-error decision: `/var/tmp/stx-fatal-error-adjudication01/decision.md`,
  SHA-256 `8a506357994b8c6004c1ac8b5ffec109c0dd634826c385a94ab4bdf947979ff4`.
  Finite detection/reporting and terminal-delivery evidence, not blanket
  fatal-error completeness or assessment of all WFC identities.
- Char gate: `d258e505f6fc2c4c3ca30acb918c77cffb777360`,
  [LegalXmlCharacterCoverageTests.cs](../../../tests/System.Text.Xml.Tests/LegalXmlCharacterCoverageTests.cs).
  All 1,112,033 legal scalars in exercised literal/reference content and
  attribute contexts, both editions, ordinary/event readers and UTF-8,
  UTF-16LE, UTF-16BE and decoded carriers. Prior regression seal
  `/var/tmp/stx-legal-char-d258e50-regression01/evidence-sha256.txt`, SHA-256
  `9eb752c5167cf82a63fd488332f9c7bafb6128b7ac1e06dc0ac86baec2ef9020`;
  summary SHA-256 `a98ea66f38e8ee306b0b28adbe7ea8cdfd5fff7ff50646449a4b4b0a7813cbe5`.
  This is positive delivery evidence, not every invalid case or context.
- [Edition profile limits](../../../docs/XML-EDITION-PROFILES.md#outstanding-full-processor-class-obligations-4)
  retain external-resource denial, unresolved/within-PE/relayed provenance and
  complete-value boundaries. The separate [processor ledger](processor-obligations-453d668.md)
  retains finite positive processor evidence, not full processor classes.

All 122 Fourth named identities now have a location in one of the three
rule ledgers: 72 production links, 26 historical VC dispositions and these
24 remaining dispositions. This is inventory traceability only, not 122
satisfied rules, exhaustive processor coverage, or certification. Full
processor classes, excluded grammar, unassessed constraints, unrestricted
combinations and original corpus/canonical mismatches remain open. No new
runtime observations or policy changes were made.
