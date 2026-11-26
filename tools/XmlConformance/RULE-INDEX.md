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
eduni/misc/ht-bh.xml and oasis/oasis.xml. No namespace mapping is asserted.
A non-null mismatching matrix input hash fails closed, even if that hash occurs
elsewhere in the snapshot. Null inputs retain relevance metadata with
`InputHashMatched=false`, not an execution result. Policy/nonexecuted rows
never gain a behavioral pass or diagnostic from this mapping. Supplied matrix
observations remain separate and unchanged. No test execution is inferred from
reviewing current test source; this mapping is fixture-level relevance, not
proof of general rule conformance. Mutation checks cover mismatched hashes and
missing registry rules. Future additions require independent original-byte,
catalog and test-oracle review, not inference from numeric citations.

Productions never imply WFC, VC or NSC evidence. No rule coverage, parser
correctness, recommendation completeness, XML certification or conformance
claim follows from this report. Independent review and coordinator verification
remain separate gates. Small unit tests cover parsing, historical qualification,
input guards and engine rejection; they do not authenticate a corpus run.
