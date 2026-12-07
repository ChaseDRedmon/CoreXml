# Normative rule reference inventory

Issue #4 / #148. This is a reference inventory, not an implementation, coverage,
conformance or certification claim. It does not select a backend or admit XML 1.1.
The 262-entry inventory includes Fourth Edition identities, but `RuleIndexMetadataAudit`
indexes only the original Fifth Edition and Namespaces Third Edition targets
(140 rules). Adding the profile changes the registry input digest, not those reports'
rule/evidence mappings. The separate Fourth-only finite index is emitted by
`FourthMatrixAudit` after pinned archive and dual-transport checks. The former
standalone Python Fourth verifier, arbitrary output path, optional index flags
and exit codes are retired, not emulated by a new CLI.

The corpus suite now exercises the current Fourth matrix and finite positive index
in-process. `FourthMatrixAuditContractTests` retains the archived policy, input
binding, outcome and finite index metadata controls. To verify an existing genuine
historical pair without replaying its XML, supply the absolute directory containing
`fourth-ordinary.json` and `fourth-capped.json`:

```sh
STX_XML_TEST_FOURTH_REPORT_ROOT=/approved/fourth-reports \
  dotnet test tests/System.Text.Xml.Tests/System.Text.Xml.Tests.csproj \
  --filter FullyQualifiedName~FourthMatrixAuditContractTests
```

This optional lane authenticates the original archive and reprojects the report
pair, preserving its own routing generation and raw report identities. It does
not identify historical loaded binaries or establish new execution. The C# lane
validates both report hashes from the parsed bytes, checks the pinned registry
profile and finite original source-link projection, and validates the full pair
before creating bounded, exclusive summary/index outputs in a fresh directory.
Existing outputs are refused; filesystem errors may leave partial files, which
are not valid evidence. This is a trusted local test lane, not a replacement
untrusted-file launcher. The former Python selftests and live-table drift guard
were retired with the source table after independent current/archive parity and
actual invalid-archive, invalid binding, transport disagreement, invalid registry
and existing-output controls.

The output retains all 122 Fourth rules and the actual ordinary/capped records for
twenty-one independently reviewed positive originals: `document` [1], `Char` [2], `S` [3],
and five XML declaration originals linked to `XMLDecl` [23], `VersionInfo` [24],
`Eq` [25] and `VersionNum` [26]. The latter witness both quote styles and all four
presence/absence combinations of ASCII spaces around `=`, with literal version `1.0`.
The actual input spelling, not the inconsistent P25 catalog description, determines
spacing relevance. The existing P01 document also witnesses the two `element` [39]
alternatives, `STag` [40], actual `Attribute` [41], `ETag` [42], nested/text `content` [43]
and zero-attribute `EmptyElemTag` [44]. This is not evidence of every optional tag
form or content alternative. P01 also supplies literal `CharData` [14], complete
`Comment` [15], and a prolog `PI` [16] / `PITarget` [17]; P02 supplies an internal-subset
PI with the actual target `NAME_09-`. P18 supplies `CDSect` [18], `CDStart` [19],
`CData` [20] and `CDEnd` [21] with literal angle brackets in the body. These do not
prove empty CData, target-only PI, every delimiter/context, normalization or event
publication. P01/P02/P18 also supply bounded internal `prolog` [22], `Misc` [27],
`doctypedecl` [28], `DeclSep` [28a] (S only), `intSubset` [28b], and `markupdecl` [29]
(element/attribute-list declarations, Comment and PI). P01 supplies double-quoted
`standalone="yes"` (`SDDecl` [32]); no standalone validity effect is claimed.
External subsets [30–31], PEReference DeclSep, omitted/empty subsets and remaining
alternatives are not covered by these links. P01 additionally witnesses `elementdecl` [45],
`contentspec` [46], `children` [47], `cp` [48], `choice` [49] and `Mixed` [51]. Two
explicitly pinned non-IBM originals (`valid-sa-053`, `o-p46pass1`) witness singleton
and comma `seq` [50] and the latter's zero-name starred Mixed form. These links concern
declaration syntax, not validity, model determinism or every instance alternative.
P01 and three additional pinned OASIS originals also witness internal attribute
declarations [52–60]: actual StringType, all seven TokenizedType keywords, enumeration
and NOTATION branches, and the four default-declaration forms. Notation identifiers
remain inert; these are declaration-syntax links, not token-value delivery, default
insertion, fixed enforcement or validity observations. The OASIS bracket citations
remain historically edition-unspecified. Existing XMLTEST/P01/OASIS originals and
one additional P66 original give positive `EntityValue` [9], `AttValue` [10],
`CharRef` [66], `Reference` [67], `EntityRef` [68], `EntityDecl` [70], `GEDecl` [71]
and `EntityDef` [73] syntax: ordinary quoted literals, both character-reference
spellings and a simple internal general declaration/reference. No replacement
correctness, reference-containing literal, PE or external-definition claim.
P01/P02, P56v07, XMLTEST 058 and retained Appendix B positive originals also
link Fourth `NameChar` [4], `Name` [5], `Names` [6], `Nmtoken` [7], `Nmtokens` [8]
and normative character classes [84–89]. Actual historical class membership,
PI targets and typed lexical name lists are kept distinct from Fifth numbering,
delivered normalization, IDREF resolution and exhaustive name coverage.
P01/P02 also witness `EncodingDecl` [80] and `EncName` [81] with two UTF-8
casings. P57 and P76 supply inert `SystemLiteral` [11], `PubidLiteral` [12],
`PubidChar` [13], `ExternalID` [75], `NDataDecl` [76], `NotationDecl` [82] and
`PublicID` [83] spellings. P76's PUBLIC notation without system literal is not the
PUBLIC ExternalID alternative; neither unparsed entity is referenced. These are
finite declaration-syntax observations, not external access, resolver or metadata
delivery, complete encoding-family or validity evidence. There are 132 fixture-rule
links across 72 rules; 50 rules have none.
The exact input hashes, full original attributes,
archive member bytes/hash and processing policy remain separate from curated relevance.
No original `SECTIONS` citation is elevated to exact Fourth attribution; the historical
309-case applicability cohort is not citation-edition evidence. `TYPE=valid` is catalog
metadata, not a validation observation. No output is created for invalid inputs or
mismatch/harness/transport disagreement. Existing default verifier and Fifth/NS report
contracts remain unchanged.

## Separate historical internal validity evidence

[`sealed-validity-453d668.json`](sealed-validity-453d668.json) projects the sealed
package witness at revision `453d668a43e9bfb4a02110a83d2447814c0f5a92`, not a
new runtime run or a corpus citation index. It retains 984 metadata-only records
(123 fixtures, eight axes); row offsets refer to the raw `observations` array.
Per edition there are 264 complete Valid, 212 complete Invalid, 12 Incomplete
and four syntax-exception observations. All 26 dated named VCs have dispositions:
22 representative complete-invalid targets, two bounded structural dispositions
(one with a directly linked positive package fixture), one conditional-section
exclusion and one separate incomplete-invalid E13 disposition with no package row.
Deterministic content models are separately linked to normative §3.2.1 prose,
not counted as a named VC. Shared `AttributeValueType` rows are counted only once
as observations; fixture-specific links to ID, Name Token and default-value
constraints overlap. An accompanying citation alone does not establish a rule
outcome. Controls, exclusions, structural dispositions and E13 do not become
complete validity passes. No XML payloads are included. TextReader axes are
already decoded, not original-byte evidence. The positive Fourth syntax index
and Fifth/NS corpus indexes are unchanged.

`SealedValidityAuditTests` checks the pinned tracked projection, all literal
rule dispositions and metadata refusal controls in the corpus test suite. This
mandatory lane reconstructs metadata only; it does not authenticate the absent
original report/receipt or execute historical XML.

To independently reproject the exact retained `observations.json` and
`receipt.json` (both SHA-256 pinned), supply their absolute parent directory:

```sh
STX_XML_TEST_SEALED_VALIDITY_ROOT=/approved/evidence \
  dotnet test tests/System.Text.Xml.Tests/System.Text.Xml.Tests.csproj \
  --filter FullyQualifiedName~SealedValidityAuditTests
```

The optional test lane compares the full regenerated projection to the tracked
artifact and creates a separate `sealed-validity.json` in a fresh report directory
under the corpus report root. This replaces the standalone Python verifier and
its arbitrary named `--output` launcher option. Prior processor and PE-nesting
adjudication identities are retained as decision digests, not package observations.

## Bounded processor obligations

The separate [processor-obligation ledger](processor-obligations-453d668.md)
identifies 120 closure and 72 mandatory encoding observations at the qualified
historical implementation revision. It retains exact report/receipt identities,
fixture offsets, carrier distinctions and bounded normative clause relevance,
without replay or transferring qualification to current source. Of 192 matches,
146 are byte inputs and 46 are decoded controls; none establishes a complete
processor class.

## Remaining Fourth named identities

The [remaining-disposition ledger](fourth-remaining-dispositions.md) accounts for
all 12 unlinked Fourth productions and 12 WFCs without converting structural
relevance, exclusions, historical contract-only observations or unassessed
rules into passes. Together with the 72 linked production rules and 26 named
VC dispositions, all 122 Fourth identities have traceable locations. Coverage
and qualification counts are unchanged; the broader obligations remain open.

## Fifth and Namespaces Third inventory reconciliation

The [namespace-disposition ledger](namespace-third-remaining-dispositions.md)
accounts for the 14 unlinked NS Third Edition productions using three retained
positive originals and explicit profile-specific observation bindings. It also
identifies the sole unlinked Fifth VC's existing separate structural disposition.
Together with the unchanged historical index and validity ledger, all 117 Fifth
and 23 NS Third identities have traceable locations, not new normative passes
or exhaustive conformance claims.

## Pinned recommendations

| Profile | Dated W3C Recommendation | Productions | WFC | VC | NSC |
| --- | --- | ---: | ---: | ---: | ---: |
| XML10-ed5 | [XML 1.0 Fifth Edition, 26 November 2008](https://www.w3.org/TR/2008/REC-xml-20081126/) | 79 | 12 | 26 | 0 |
| NS10-ed3 | [Namespaces in XML 1.0 Third Edition, 8 December 2009](https://www.w3.org/TR/2009/REC-xml-names-20091208/) | 19 | 0 | 0 | 4 |
| XML10-ed4 | [XML 1.0 Fourth Edition, 16 August 2006](https://www.w3.org/TR/2006/REC-xml-20060816/) | 84 | 12 | 26 | 0 |

`registry.json` contains only `Profiles`; each profile contains `Id`,
`RecommendationUri`, `SourceSha256` and `Rules`. Each rule contains
`Kind`, `Key`, `Name` and `Anchor`. All values other than the two arrays
and enclosing objects are strings. `SourceSha256` is the lowercase SHA-256 of
the exact downloaded recommendation HTML bytes, not a digest of normalized text
or of the registry. No specification text is vendored.

Production keys are the published raw numbers (including `4a`, `28a` and
`28b`), not integers, ordinals or anchors from another edition.
Constraint keys are the exact definition anchors, not titles or link occurrences.
Names preserve the published production name or constraint title.
`Anchor` is a case-sensitive fragment identifier without `#`; resolve it
against that profile's `RecommendationUri`. Identity is profile + kind + key.
Every retained anchor identifies exactly one source element (matching `id`
and `name` on the same element count once). Rules follow source order.

XML editions and namespace production numbers are independent: Fourth XML [4]
is `NameChar`; Fifth XML [4] is `NameStartChar` and [4a] is `NameChar`;
NS [4] is `NCName`. Fourth Appendix B [84–89] is normative and retained.
NS productions that revise XML grammar remain NS rules, not replacements in
the XML profile. Both Entity Declared constraints remain separate (WFC
`wf-entdeclared` and VC `vc-entdeclared`).

## Deliberate omissions and limits

- Fifth Edition XML appendix B, Character Classes, explicitly says its productions are
  orphaned and no longer used to determine name characters. Omit [84] Letter,
  [85] BaseChar, [86] Ideographic, [87] CombiningChar, [88] Digit and [89]
  Extender. Appendix B explicitly states that it is non-normative; these
  historical productions are not current Fifth Edition name-character rules. The
  Fourth profile retains the independently extracted original six definitions.
- NS appendix F, Orphaned Productions (Non-Normative), retains historical [5]
  NCNameChar and [6] NCNameStartChar solely for old cross-references. Omit both.
- Do not fill XML numbering gaps [33]–[38] or [79], or reuse old-edition
  definitions. The dated recommendation publishes no current production rows
  for these keys. NS [5]–[6] are excluded as above, not renumbered.
- Non-normative appendices, examples, glossary definitions, notes, references
  and repeated constraint hyperlinks do not create additional rules.
- Normative prose is **not exhaustively captured**. Encoding detection and
  support, line-end/attribute-value normalization, processor obligations,
  error handling, namespace scoping and reserved-name semantics (among others)
  require reading the recommendations. Named constraints and grammar alone
  are not an exhaustive test plan; cross-specification references are not
  transitively imported.

## Proven section references

Sections below are the enclosing numbered headings in the dated source.
The JSON interface deliberately has no extra section field.

### XML10-ed5

| Section | Kind | Keys |
| --- | --- | --- |
| 2.1 Well-Formed XML Documents | production | `1` |
| 2.2 Characters | production | `2` |
| 2.3 Common Syntactic Constructs | production | `3`, `4`, `4a`, `5`, `6`, `7`, `8`, `9`, `10`, `11`, `12`, `13` |
| 2.4 Character Data and Markup | production | `14` |
| 2.5 Comments | production | `15` |
| 2.6 Processing Instructions | production | `16`, `17` |
| 2.7 CDATA Sections | production | `18`, `19`, `20`, `21` |
| 2.8 Prolog and Document Type Declaration | production | `22`, `23`, `24`, `25`, `26`, `27`, `28`, `28a`, `28b`, `29`, `30`, `31` |
| 2.8 Prolog and Document Type Declaration | VC | `vc-roottype`, `vc-PEinMarkupDecl` |
| 2.8 Prolog and Document Type Declaration | WFC | `wfc-PEinInternalSubset`, `ExtSubset`, `PE-between-Decls` |
| 2.9 Standalone Document Declaration | production | `32` |
| 2.9 Standalone Document Declaration | VC | `vc-check-rmd` |
| 3 Logical Structures | production | `39` |
| 3 Logical Structures | WFC | `GIMatch` |
| 3 Logical Structures | VC | `elementvalid` |
| 3.1 Start-Tags, End-Tags, and Empty-Element Tags | production | `40`, `41`, `42`, `43`, `44` |
| 3.1 Start-Tags, End-Tags, and Empty-Element Tags | WFC | `uniqattspec`, `NoExternalRefs`, `CleanAttrVals` |
| 3.1 Start-Tags, End-Tags, and Empty-Element Tags | VC | `ValueType` |
| 3.2 Element Type Declarations | production | `45`, `46` |
| 3.2 Element Type Declarations | VC | `EDUnique` |
| 3.2.1 Element Content | production | `47`, `48`, `49`, `50` |
| 3.2.1 Element Content | VC | `vc-PEinGroup` |
| 3.2.2 Mixed Content | production | `51` |
| 3.2.2 Mixed Content | VC | `vc-MixedChildrenUnique` |
| 3.3 Attribute-List Declarations | production | `52`, `53` |
| 3.3.1 Attribute Types | production | `54`, `55`, `56`, `57`, `58`, `59` |
| 3.3.1 Attribute Types | VC | `id`, `one-id-per-el`, `id-default`, `idref`, `entname`, `nmtok`, `notatn`, `OneNotationPer`, `NoNotationEmpty`, `NoDuplicateTokens`, `enum` |
| 3.3.2 Attribute Defaults | production | `60` |
| 3.3.2 Attribute Defaults | VC | `RequiredAttr`, `defattrvalid`, `FixedAttr` |
| 3.4 Conditional Sections | production | `61`, `62`, `63`, `64`, `65` |
| 3.4 Conditional Sections | VC | `condsec-nesting` |
| 4.1 Character and Entity References | production | `66`, `67`, `68`, `69` |
| 4.1 Character and Entity References | WFC | `wf-Legalchar`, `wf-entdeclared`, `textent`, `norecursion`, `indtd` |
| 4.1 Character and Entity References | VC | `vc-entdeclared` |
| 4.2 Entity Declarations | production | `70`, `71`, `72`, `73`, `74` |
| 4.2.2 External Entities | production | `75`, `76` |
| 4.2.2 External Entities | VC | `not-declared` |
| 4.3.1 The Text Declaration | production | `77` |
| 4.3.2 Well-Formed Parsed Entities | production | `78` |
| 4.3.3 Character Encoding in Entities | production | `80`, `81` |
| 4.7 Notation Declarations | production | `82`, `83` |
| 4.7 Notation Declarations | VC | `UniqueNotationName` |

### NS10-ed3

| Section | Kind | Keys |
| --- | --- | --- |
| 3 Declaring Namespaces | production | `1`, `2`, `3`, `4` |
| 3 Declaring Namespaces | NSC | `xmlReserved` |
| 4 Qualified Names | production | `7`, `8`, `9`, `10`, `11` |
| 5 Using Qualified Names | production | `12`, `13`, `14`, `15`, `16`, `17`, `18`, `19`, `20`, `21` |
| 5 Using Qualified Names | NSC | `nsc-NSDeclared`, `nsc-NoPrefixUndecl` |
| 6.3 Uniqueness of Attributes | NSC | `nsc-AttrsUnique` |

## Extraction and validation

Captured from the two public HTTPS dated sources on 2026-11-26. Parse the
downloaded XHTML, collect numbered grammar table rows and labelled constraint
definition paragraphs, exclude only the historical/non-normative cases above,
and preserve source order. Section references come from enclosing h2–h4
numbered headings, not grammar-block captions.

Validation checks exact JSON shape, source hashes, unique keys and anchors,
every anchor's source element, exact names and raw numbers, and complete
source-row/constraint-definition set equality after the explicit omissions.
Expected totals are 117 XML rules and 23 namespace rules (140 combined).
This is static inventory validation; no SDK, build, runtime or corpus gate is
required or implied. Future source refreshes must retain the dated edition
identity and review byte/hash changes rather than silently using undated URLs.
