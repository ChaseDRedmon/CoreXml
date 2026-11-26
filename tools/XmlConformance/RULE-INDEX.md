# Offline rule citation index (#4 / #148)

```
python3 tools/XmlConformance/rule-index.py --matrix /explicit/production.json \
  --registry /explicit/rules/registry.json --output /new/rule-index.json
python3 -B -m unittest discover -s tools/XmlConformance -p test_rule_index.py
```

Python standard library only. No SDK invocation, network, subprocess, XML parser,
archive extraction or following paths/URLs from reports. Only the two explicit
input files are opened. Each must be a regular non-symlink file, at most 128 MiB;
output is at most 32 MiB and created exclusively. Existing output is never
replaced. Parent directories must exist. JSON duplicate keys are rejected.
Bounds limit serialized bytes, not Python heap usage or CPU time. An interrupted
write can leave a partial output; preserve it and choose a new output path.

## Inputs and trust

The registry contract is `Profiles:[{Id,RecommendationUri,SourceSha256,Rules:
[{Kind,Key,Name,Anchor}]}]`. Kinds are `production`, `WFC`, `VC`, `NSC`.
Production keys are raw numbers with optional lowercase suffix (`4a`, not
`[4a]` or `NT-Name`); named constraint keys equal their actual anchors.
The independent registry owner authenticates recommendation bytes. This tool
checks registry shape and target recommendation URIs, not the source digest
against remotely fetched bytes. Registry and matrix file hashes identify the
actual supplied inputs; neither is a signature or execution authentication.

Only XML10-ed5 / NS10-ed3 rows of the production Stream edition matrix are
indexed. Both require exactly 2,585 unique, ordered IDs and the pinned full
attribute fingerprint (canonical ASCII JSON of `[Id,Attributes]` pairs, sorted
object keys, compact separators, SHA-256). This includes every original
attribute, not just SECTIONS. Other matrix rows are not indexed. Matrix engine,
processing axes, baseline identity assertions, manifest/archive pins, selected
snapshot assertion and member/hash shape are checked. Observed input hashes
must occur in that snapshot assertion. Engine component hashes remain
**observed on disk, not verified loaded images**. Supplied provenance assertions
are not an independently authenticated execution or clean-source build.
No arbitrary report-level `pass` or exit code is used as acceptance evidence.

## Citation versus observation

Every target registry rule is emitted, including rules with an empty
`ExplicitCitationIds`. Every corpus ID retains all attributes, raw SECTIONS,
status, execution status, input hash, coverage classification and reasons.
A null hash means not-run; non-null hashes use EditionMatrix's execution
mapping (`pass`, `fail` -> `mismatch`, `policy-excluded`, otherwise
`indeterminate`). Shared parser observations are not independent rule tests.

Authentic metadata includes adjacent brackets (`[48][49]`), comma lists
(`[77, 78]`), section-only forms (`B.`, `2.2,4.1`), and erratum brackets
(`[E2]`). Only whole numeric production brackets are accepted, never ranges,
partial matches, errata or arbitrary anchor strings. Malformed groups make the
citation ambiguous. Section numbers alone never become production references.
Multiple productions remain qualified, not exact one-rule evidence.

RECOMMENDATION is provenance, not an edition override. VERSION 1.1,
other recommendation families, historical editions and missing/unspecific
EDITION do not yield exact target links. EDITION is target test applicability,
not authentication of the original SECTIONS citation edition. Even an exact
RECOMMENDATION token (`XML1.0` or `NS1.0`) and EDITION matching the target
cannot authenticate that citation. No original citation-edition authority is
available here, so this catalog yields no exact production links. Tokens with
suffixes are not accepted as the target recommendation. In particular,
`invalid-sa-140/141` cite `XML1.0-errata4e` [4]/[5] with EDITION=5;
both remain qualified, never silently linked to fifth-edition productions.
Original XML productions **84–89** mean **Letter, BaseChar, Ideographic,
CombiningChar, Digit, Extender**; later editions renumbered these. Original
names are shown as historical context, never silently linked by number to a
later edition. XML1.0 corpus citations with no edition remain qualified even
when a number looks unchanged. This intentionally underclaims exact evidence.

## Separate curated fixture evidence

`CuratedFixtureEvidence` and rule-level `CuratedFixtureIds` are a finite manual
mapping, not original exact SECTIONS. Five transport witnesses were checked
against the pinned original.zip (archive SHA-256 above/in the tool) and current
`tests/System.Text.Xml.Tests/CorpusTransportAgreementTests.cs`:

| ID | XML10-ed5 production | Archived original member | Rationale |
| --- | --- | --- | --- |
| element00 | 42 ETag | sun/not-wf/element00.xml | Truncated end tag |
| element01 | 42 ETag | sun/not-wf/element01.xml | Missing final > |
| encoding01 | 81 EncName | sun/not-wf/encoding01.xml | Leading space |
| hst-lhs-007 | 80 EncodingDecl (related grammar only) | eduni/misc/007.xml | BOM/declaration conflict is 4.3.3 prose, not production 80 syntax |
| o-p01pass1 | 1 document | oasis/p01pass1.xml | Optional prolog; nonvalidating ordered-event fixture |

The exact ID/SHA-256 tuples are frozen in `CURATED_TRANSPORT` and emitted as
`PinnedInputSha256`. Original catalog entries are in sun/sun-not-wf.xml,
eduni/misc/ht-bh.xml and oasis/oasis.xml. These transport links remain unchanged; named constraints below are separate.
A non-null mismatching matrix input hash fails closed, even if that hash occurs
elsewhere in the snapshot. Null inputs retain relevance metadata with
`InputHashMatched=false`, not an execution result. Policy/nonexecuted rows
never gain a behavioral pass or diagnostic from this mapping. Supplied matrix
observations remain separate and unchanged. No test execution is inferred from
reviewing current test source; this mapping is fixture-level relevance, not
proof of general rule conformance. Mutation checks cover mismatched hashes and
missing registry rules. Future additions require independent original-byte,
catalog and test-oracle review, not inference from numeric citations.

## Named-constraint adjudication (original bytes, not diagnostics)

The additional finite `CURATED_NAMED` pins retain original catalog attributes,
archive member path, ID and original-byte SHA-256. Effective matrix attributes
must contain every pinned original attribute unchanged; inherited attributes
remain untouched. Non-null wrong hashes, wrong metadata and missing **kind +
key** registry entries fail closed. Same titles or keys in WFC and VC do not
alias: rule-level IDs are joined by both kind and key, never title alone.

The exact dated REC snapshots reviewed were
`/var/tmp/stx-rule-registry-evidence-20261126T051046Z/{xml,ns}.html`:
XML SHA-256 `f58a4b9e1e5b8bac13fb55c4e5c7c8c5e2c176aa45ee68e2f1ab2498511927ec`;
NS SHA-256 `b4a649e5fdab9852d68eca21442481599164949bcdee5549f2ec7e38fb3cd3a8`.
Named mappings require those registry source hashes (still input assertions,
not independent authentication). Recommendation URIs and case observations
are unchanged. No exception message, aggregate result or existing test name
is used to allocate named-rule credit.

Nine XML10-ed5 **WFC wf-entdeclared** witnesses are the six xmltest originals
072/073/076/077/078/180 and IBM P68 04/05/07. Direct byte review shows missing
or case-mismatched general entities, indirect missing references, or entity
use before declaration in an attribute default. Each has no external subset
or parameter references, so the WFC applies. Catalog descriptions alone are
not authoritative: IBM 05 actually references the entity in content, although
its description says attribute. WFC and VC Entity Declared are distinct
anchors (`wf-entdeclared` / `vc-entdeclared`); no VC Entity Declared claim is made.

NS10-ed3 **NSC nsc-AttrsUnique**: 035 repeats the identical attribute;
036 uses distinct prefixes bound to the same URI and the same local name.
037 is the positive control: same local name but different URIs is allowed.
**NSC xmlReserved**: 029 binds xml to an incorrect URI, an actual violation.
034's xml2 reserved-prefix prose is not a fatal namespace constraint witness;
047/048 use xml names legally. All three remain unmapped negative controls,
not invented NSCs or production credits.

XML10-ed5 **VC entname**: IBM invalid P56 12 gives an ENTITY attribute the
value notimage, with no matching unparsed entity declaration. This is genuine
validity-only relevance; the fixture also lacks the gif notation declaration,
another VC, so it is not an isolated one-rule oracle. No external retrieval is
needed to inspect that attribute constraint. `RequiresValidation=true` is
explicit: a nonvalidating syntax pass cannot prove this expectation, and no
validating execution was run or inferred. Catalog TYPE remains invalid.

| ID | Original ZIP member | Original byte SHA-256 |
| --- | --- | --- |
| rmt-ns10-029 | xmlconf/eduni/namespaces/1.0/029.xml | `4290b4117adcee0ae6c0d68bd0f0d0e023a33c4146e9efade4b2de80c5b1c5c9` |
| rmt-ns10-035 | xmlconf/eduni/namespaces/1.0/035.xml | `2cadfe2a5630e4ba7fe6a01ac33c1315bbabe801c79f87f81d93313f21941175` |
| rmt-ns10-036 | xmlconf/eduni/namespaces/1.0/036.xml | `5709143331c580c18181173d9581976545a85fd861dbef5eeeebd23309ac2b2a` |
| rmt-ns10-037 | xmlconf/eduni/namespaces/1.0/037.xml | `43e727c68d00f8f7f69bb0809e5c1a4a02a1bb0dfea4c3d4b641f60fe8924c9f` |
| ibm-invalid-P56-ibm56i12.xml | xmlconf/ibm/invalid/P56/ibm56i12.xml | `eb4d5036a4a3f13a1a1e3a685b9ae932427375cc3f12404fbe1a692632974702` |
| ibm-not-wf-P68-ibm68n04.xml | xmlconf/ibm/not-wf/P68/ibm68n04.xml | `ee4199c5f500da9e7b9ea58c1f5118fad418bec73f3b40eb0ff175e49fc602bf` |
| ibm-not-wf-P68-ibm68n05.xml | xmlconf/ibm/not-wf/P68/ibm68n05.xml | `c8745c3cce99c967601fbe2e1a84db74dbcc30b30681e972607bd90df74e60b5` |
| ibm-not-wf-P68-ibm68n07.xml | xmlconf/ibm/not-wf/P68/ibm68n07.xml | `f94ef66da341326af15331a6d0ebd26cacbdfd40d340c0d5fcf34f3857b72025` |
| not-wf-sa-072 | xmlconf/xmltest/not-wf/sa/072.xml | `f60dea67fd4e9ca6e320e0d56daeda0fc4612b301478910972d3d85fadc2a8d5` |
| not-wf-sa-073 | xmlconf/xmltest/not-wf/sa/073.xml | `7bf6c2dd7d68c8a98dc2d5e9325839861596ec2b476224cb7f012cd0a307006c` |
| not-wf-sa-076 | xmlconf/xmltest/not-wf/sa/076.xml | `caa48e307322b74dcebe20cbd28314a36bb989d7c6f9e0f1b9bc543b1842033c` |
| not-wf-sa-077 | xmlconf/xmltest/not-wf/sa/077.xml | `fe4d6c42168ae093b85d0445a76f79e71900fa50e5e9477d9c17829c12befb21` |
| not-wf-sa-078 | xmlconf/xmltest/not-wf/sa/078.xml | `e8cbbda56fcd2eca08b813c3166e7b63cf73b4c9b27a50719cb2b71526168007` |
| not-wf-sa-180 | xmlconf/xmltest/not-wf/sa/180.xml | `7336ca347c971ae9adadfd1deffde9e53fb25b01b977fff19f8d0e26924eac86` |

Catalog paths and all original TEST attributes are embedded beside these
hashes in the source and emitted as inert metadata. Unit controls exercise
all pins with pass/fail/policy-excluded/not-run observations without changing
those observations, wrong hashes, wrong kinds sharing a key/title, metadata
mutation, cross-profile exclusion and reserved-prose nonmapping. The optional
original-ZIP check independently reads member bytes and catalog TEST tags;
it skips explicitly if that supplied archive is absent. No parser, validator,
SDK or network execution is part of these Python checks.

Productions never imply WFC, VC or NSC evidence. No rule coverage, parser
correctness, recommendation completeness, XML certification or conformance
claim follows from this report. Independent review and coordinator verification
remain separate gates. Small unit tests cover parsing, historical qualification,
input guards and engine rejection; they do not authenticate a corpus run.
