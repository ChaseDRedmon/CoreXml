# XML conformance: measured, incomplete

## Specification profiles

Target research: XML 1.0 Fifth Edition and Namespaces in XML 1.0 Third Edition.
XML1.1/Namespaces1.1 are separate unsupported profiles, not implicitly covered.
The library's default is a secure, nonvalidating, namespace-aware document reader.
The conformance runner opts into internal DTD processing to exercise more grammar; external access is still denied.

## Reproduce

From the repository directory:

```sh
cargo build --locked --release --manifest-path tools/stx-workflow/Cargo.toml
tools/stx-workflow/target/release/stx-workflow fetch-conformance --self-test
tools/stx-workflow/target/release/stx-workflow fetch-conformance
dotnet build System.Text.Xml.slnx -c Release
mkdir -p artifacts
dotnet run --project tools/XmlConformance -c Release --no-build -- \
  corpus/w3c-20130923/xmlconf/xmlconf.xml artifacts/conformance.json
# Optional explicit path correction; never modifies downloaded files:
dotnet run --project tools/XmlConformance -c Release --no-build -- \\
  corpus/w3c-20130923/xmlconf/xmlconf.xml artifacts/conformance-overlay.json \\
  --overlay tools/XmlConformance/overlays/w3c-20130923-paths.json
```

The Rust fetcher uses the installed `curl` for the bounded HTTPS download. It refuses existing destinations,
verifies the pinned SHA-256, and rejects unsafe archive names,
symlinks and excessive declared extraction size. It never deletes or overwrites an existing corpus.
Current pinned digest: f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb.
This download is the W3C 20130923 archive, not a claim of an exhaustive modern XML test oracle.

Corpus files retain contributor notices (including Sun/OASIS/IBM/James Clark/Edinburgh material).
Archive inspection found all-rights-reserved notices and collection-specific terms; no blanket
redistribution permission is asserted. The corpus is deliberately gitignored, not vendored.
[Suite source](https://www.w3.org/XML/Test/) · [IBM readme source in archive](../corpus/w3c-20130923/xmlconf/ibm/ibm_oasis_readme.txt)
(the latter exists only after downloading).

## Corpus tests with isolated outputs

Opt-in corpus facts use `STX_XML5_CORPUS_ROOT` for the unchanged pinned corpus directory.
Their source evidence/overlay/report root is separate. In-tree binaries discover that source root
through binary ancestors. For external bin/obj output, set `STX_XML_TEST_SOURCE_ROOT` to the
absolute checkout matching the tested source; both tracked evidence and overlay markers must exist.
An invalid configured root fails without fallback. No current-directory, corpus-directory or baked
source-path fallback is used. Configure the environment before launching; do not mutate it mid-run.
Reports remain exclusively created under that selected checkout's ignored `artifacts/` directory.
Trusted stable local paths are assumed; marker checks do not authenticate a checkout or sandbox I/O.

For example, from the checkout with an existing corpus and a fresh external artifacts directory:

```sh
STX_XML5_CORPUS_ROOT=/absolute/xmlconf STX_XML_TEST_SOURCE_ROOT=/absolute/checkout \
  dotnet test tests/System.Text.Xml.Tests/System.Text.Xml.Tests.csproj -c Release \
  -p:UseArtifactsOutput=true -p:ArtifactsPath=/absolute/fresh/test-artifacts
```

The SDK partitions external intermediates/binaries by project. Root selection does not change corpus
expectations, enable missing corpus input, turn lookup errors into skips, or establish conformance.

## Classification

The manifest, its DTD defaults, nested xml:base attributes, XML version/edition, NAMESPACE and
ENTITIES metadata drive selection. EDITION refers to XML editions even for NS recommendations.
For a nonvalidating processor, valid and invalid documents must be accepted; not-wf must be rejected.
Optional-error cases, other editions, XML1.1, namespace-disabled and external-entity profiles are not-run.
Unexpected quota/external-policy rejections are not-run, never negative-test passes.
Missing/invalid catalog data and missing test files are harness errors, never passes.
Catalog entity resolution is local-file-only, contained beneath the corpus root, with symlinks rejected.
This assumes trusted, stable local corpus files: it is NOT a race-proof filesystem sandbox.

## Opt-in experimental canonical comparison (#153)

The separate CLI mode requires exact catalog ID/output-attribute pairs; it never scans for
eligible cases or substitutes OUTPUT for OUTPUT3. Existing syntax-runner invocations and
historical results below are unchanged. Example (source implementation; SDK gates pending):

```sh
dotnet run --project tools/XmlConformance -c Release -- --canonical \
  corpus/w3c-20130923/xmlconf/xmlconf.xml artifacts/canonical-selected.json \
  --case valid-sa-001 OUTPUT --case valid-sa-002 OUTPUT
```

Repeat `--case <exact-id> <OUTPUT|OUTPUT3>` at most 32 times, with no duplicate pair.
Each ID must identify exactly one TEST. Optional `--overlay <paths.json>` uses the existing
explicit overlay contract. Selected input and expected paths use the same overlay-aware
base. Every intermediate base, the manifest, catalog entities and selected paths must be
existing contained local paths without queries, fragments, UNC paths or symlinks (including
corpus-root ancestors). No silent path repair, eligibility retry or alternate backend is used.

Per-file snapshots and generated output are capped at 4 MiB; unique catalog/input/expected
snapshots, overlay size and all generated outputs share a 64 MiB aggregate limit. Catalog
entity expansion also has a 64 Mi-character limit. Files are snapshotted before evaluation;
expected output is compared as raw bytes, never parsed, decoded or normalized. Reports include
selected attributes and paths, manifest/input/expected/actual SHA-256 and byte lengths, and the
zero-based first differing byte (including a differing EOF). Reports are exclusively created,
not overwritten. Stable trusted local files are required; these checks are not a race-proof sandbox.

The pinned v20130923 `testcases.dtd` defines OUTPUT as Second Canonical Form, including
NOTATION declarations, and OUTPUT3 as validating Third Form, additionally including unparsed
entities and removing ignorable whitespace. This evaluator only calls the experimental token
emitter for XML1.0, namespace-aware, DTD-free UTF-8 OUTPUT cases with explicit TYPE=valid.
TYPE=invalid, missing TYPE and other categories are never counted as valid comparisons. DTDs and other
unsupported input are not retried with the catalog resolver or a validating reader.
OUTPUT3 is explicitly `output3-not-evaluated`, never a Second Form pass.
A case-sensitive lexical `<!DOCTYPE` keyword followed by XML whitespace produces
`unsupported`; this recognizes the keyword, not the validity of the unparsed DTD.
Malformed declaration openers and DOCTYPE substrings inside comments/CDATA do not trigger
that category. Syntactically complete XML declarations with version `1.[0-9]+` other
than 1.0 or a valid encoding name other than UTF-8 also produce `unsupported`.
Declaration grammar is checked before reporting those unsupported values. Non-UTF-8
transport signatures are not identified by this UTF-8-only reader; their decoding failures
do not establish that the document is malformed XML in its intended encoding.
Candidate policy errors subclass FormatException, retain exact prior messages, and expose
resource-limit versus unsupported kinds. Snapshot, generated-output and candidate parser
quotas report `resource-limit`, not malformed XML or invalid input; catalog-level quota
failures print that category and exit 2 without a per-case report.

`unsupported`, `resource-limit`, `invalid-selection`, `invalid-input`, `parse-error` and `mismatch` are distinct
non-success outcomes. Exit 0 requires every selected comparison to pass; per-case non-success
returns 1 and command/catalog/report errors return 2. Missing expected attributes/files never pass.

This tool-only experiment reference does not change the production backend or establish
canonical certification, validating-profile support or parser adoption. Independent source review,
hand-pinned golden/traversal/quota controls and coordinator-authorized execution remain required.

## Finite DTD-aware canonical OUTPUT (#148)

Separate source-only opt-in mode (no execution or pass claim):

```sh
dotnet run --project tools/XmlConformance -c Release -- --canonical-dtd \
  corpus/w3c-20130923/xmlconf/xmlconf.xml artifacts/canonical-dtd-selected.json \
  --case valid-sa-001 OUTPUT --case valid-sa-016 OUTPUT --case valid-sa-018 OUTPUT
```

This mode retains the exact selection, snapshot, raw-byte comparison, report and exit
contracts above. `--canonical` (#153) remains the DTD-free token route. The new mode
uses the actual experimental `CandidateXmlReader(Stream)` decoder, not System.Xml
for candidate input. Only the catalog uses the existing contained local resolver;
candidate DTD/entity processing has no external resolver or external I/O.
Internal declarations, internal general entity expansion, character references,
normalized tokenized attributes and supplied default attributes use candidate APIs.
Document/entity character limits are 16 Mi/1 Mi; element/entity/content-model depth
limits are 64. Existing file/aggregate/output byte caps still apply. Output stays
private until successful EOF. No unsupported/skipped selection counts as a match.

Before flattening each attribute (including ordinary attributes such as `key`), all
`ReadAttributeValue` segments are inspected for unresolved references. Content
references are likewise rejected, with name, context and location in the diagnostic.
Parameter-entity-reference documents are conservatively unsupported because declaration
and default-attribute completeness is not established. External-resource attempts and
unsupported candidate profiles/encodings report unsupported; quota failures report
resource-limit, not a match. This is nonvalidating and does not compare OUTPUT3.

The shared emitter supplies lexical Unicode-sorted attributes, explicit end tags,
UTF-8 text/reference escaping, PI separators and comment/declaration omission.
The pinned `sun/cxml.html` requires **all** notation declarations, normalized public IDs,
relative/absolute URI normalization, fragment removal and non-ASCII URI escaping.
This finite mode deliberately rejects every notation-bearing DTD with an explicit
unsupported diagnostic rather than silently omitting declarations or guessing URIs.
It therefore does not claim complete Second Canonical Form support.

Original corpus candidate identities below were obtained by hashing local files,
not by executing the evaluator. Paths are relative to pinned v20130923 `xmlconf/`;
input is `xmltest/valid/sa/NNN.xml`, expected OUTPUT is `xmltest/valid/sa/out/NNN.xml`.

| Original ID | Input SHA-256 | Expected OUTPUT SHA-256 |
|---|---|---|
| valid-sa-001 | `de65b0aef0514bd49ec2b2a415b0cc77c5af509ae0292111bb539f008a71fa0b` | `cb80096267f115dc1bf811dc7a6297fa988cd00e80124eee3afbdf366f8be191` |
| valid-sa-016 | `5d5c7afef797d84876ee6275566f977dd87f1d1bb70be31404928041bf9f837f` | `bb34b16a5dcbfa2d7b9553cfd81c77d38c621aff73d751f38e312e1049595a84` |
| valid-sa-018 | `6439222060b97bb670285371dcbd0259c263e01eb2d37a1d766c1c0739f607e2` | `b8f9f3c5f7f3442003452390eb8233f2fa48e521dae5db0f33dcd10c2aabda80` |

No SDK, test, build or candidate execution evidence is asserted here. Fresh independent
source review and coordinator-authorized verification remain required, including
unresolved content/attribute references, defaults, quotas and notation rejection.

## Opt-in edition matrix (#147)

Source-only CLI (execution gates pending):

```sh
# Inventory, no parser passes:
dotnet run --project tools/XmlConformance -- --edition-matrix \
  corpus/w3c-20130923/xmlconf/xmlconf.xml artifacts/edition-inventory.json \
  --overlay tools/XmlConformance/overlays/w3c-20130923-paths.json
# Bounded actual syntax evaluation, at most 32 unique exact IDs:
dotnet run --project tools/XmlConformance -- --edition-matrix \
  corpus/w3c-20130923/xmlconf/xmlconf.xml artifacts/edition-selected.json \
  --engine production --case valid-sa-001
```

`--engine experimental` selects the real public experimental UTF8 token parser, with
namespace and lexical modes, 4096-byte feeds and final EOF. It is not CandidateXmlReader
(the decoded reader remains internal), not the production factory, and not backend adoption.
The production engine uses the existing secure Stream factory with internal DTDs enabled.
Behavior is restricted to the XML10 Fifth/NS10 Third recommendation rows; other rows remain
inventory. Only explicit selected applicable cases receive syntax pass/fail. Optional, excluded,
not-applicable, unresolved and unselected cases never become passes.
`unresolved` has its own per-row count/reason, not an applicable or excluded count;
VERSION-less (or multi-VERSION) EDITION cannot imply cross-version applicability. Unsupported candidate transport/features
and quotas are policy-excluded, not negative-test passes. Reasons are parser observations, not
certified rejection diagnostics. No canonical output or validity comparison occurs.

Every profile has exactly one result per manifest case, with original ID, ordinal, attributes,
status, reason, counts and reason totals. Missing inputs and directories used as inputs are
harness errors even during inventory. Duplicate catalog IDs are preserved by ordinal; selected
IDs must resolve uniquely. Reports use exclusive creation. Exit 1 indicates any fail/harness-error;
exit 2 indicates command/catalog/report errors. Exit 0 for inventory means no harness errors,
not conformance. Case order is catalog order; no timestamps are emitted.

Catalog snapshots use contained local paths, reject linked ancestors and intermediate bases,
and cap each file at 4 MiB and aggregate snapshots plus overlay size at 64 MiB. Expansion is
capped at 64 Mi characters; expanded catalogs are capped at 10000 cases (120000
matrix records). A streaming preflight caps expanded element attribute names plus values
at 1 Mi UTF-16 code units before retaining the XML tree; case attributes are also checked
before dictionary retention. One attribute dictionary per case is shared across
rows. Serialized UTF-8 reports are capped at 64 MiB in memory before exclusive creation
of the destination. These are bounded snapshot/catalog/report scopes, not a total RAM
or parser-allocation guarantee: XML trees, expansion, serializer buffers and object overhead
remain additional allocations. These checks assume trusted stable files, not a race-proof
filesystem sandbox. `--archive <file>` hashes at most 64 MiB and fails closed with exit 2
before report creation if it differs from the pinned digest. Absence is explicitly not
authenticated (`MatchesPinnedArchive=null`). Even a matching archive does **not** bind extracted files
to that archive. Manifest/overlay hash agreement alone does not verify included entities or corpus
provenance. `ExtractedCorpusVerified` remains false. The 2585 baseline comparison is explicitly
count-only, separate from historical syntax outcomes; a matching count is not identity verification.

## Latest results (.NET 10.0.8, Linux x64)

Raw catalog: **1390 pass / 319 mismatch / 867 not-run / 9 harness-error**.
Explicit path overlay: **1398 pass / 320 mismatch / 867 not-run / 0 harness-error**.
Both exit1. Total remains2585. The extra mismatch is a previously inaccessible encoding case.

[Checkpoint2 triage and source citations](CONFORMANCE-TRIAGE.md) explains the four fixed malformed cases,
seven remaining behavior groups and backend decision gate.
[Current retained summary](evidence/conformance-step2-summary.json) lists all remaining failed IDs.
The overlay checks the root catalog SHA-256, requires one matching TESTCASES base, rejects
unknown/duplicate JSON properties, and confines the replacement to an existing local corpus directory.
It changes only in-memory xml:base, not inputs/expectations; reports record the correction and affected IDs.
The hash is not authentication of every included entity file or an arbitrary caller-supplied XDocument;
trusted, stable corpus files remain required.

## Initial results at cf44593 (historical)

| Outcome | Count |
|---|---:|
| Manifest cases | 2,585 |
| Pass (accept/reject expectation only) | 1,386 |
| Expectation mismatch | 323 |
| Not run | 867 |
| Harness errors | 9 |

The run exits **1**, intentionally. [Retained summary and failed IDs](evidence/conformance-summary.json).
The complete per-case report is regenerated under artifacts/ (gitignored).
314 mismatches are XML1.0-errata4e valid/invalid cases, predominantly Fifth-Edition name rules.
Examples include invalid-sa-140, invalid-sa-141 and x-rmt-008b (version 1.7).
Eight not-wf cases are accepted; they require specification/diagnostic triage.
There is also an invalid errata3e case rejected for an undeclared entity.
These are initial harness observations, not 323 independently confirmed new-library bugs.

Not-run categories: 310 different edition, 274 unsupported version, 265 external-entity,
9 namespace-disabled, 9 optional-error.
The 9 harness errors come from upstream xmlconf.xml's eduni/namespaces/misc/ xml:base versus actual
eduni/misc/ files. No silent path repair was applied. The later opt-in overlay above resolves these paths explicitly.
A supplemental run against eduni/misc/ht-bh.xml resolves those files directly:
**8 pass, 1 mismatch**. It is separate evidence, not added to the primary counts.

## Experimental Stream start-tag boundary proof (#9)

The [loop-11 criterion](https://github.com/ChaseDRedmon/System.Text.Xml/issues/9#issuecomment-6932764990)
adds an independent expected-output matrix for the existing `CandidateXmlReader(Stream)` path:
complete start-element/attribute publication, literal-versus-reference whitespace normalization,
namespace rebinding/reset/restoration, malformed input, UTF-16 quotas and terminal I/O ownership.
Contiguous transport, every interior two-part byte cut and repeated one-byte reads are exercised.
A transport-helper regression ensures an upstream short read cannot consume the selected cut.
Character-reference CR followed by LF remains CRLF; it is not literal-source EOL normalization.

This is missing verification of implemented experimental code, not production parser adoption,
public Utf8XmlReader/nonfinal checkpoints or ReadOnlySequence support. No native conformance
counts above are upgraded. See the [evidence registry](evidence/reader-start-tag-boundaries-summary.json)
for executed author results, retained attempts, source hashes and independent acceptance status.

## What this does NOT establish

This is a syntax accept/reject harness, not full XML certification.
Full canonical OUTPUT/OUTPUT3 conformance (the bounded opt-in evaluator above is not certification),
DTD validity checking, external-entity conformance, complete
encoding coverage, namespace-disabled parsing, XML1.1 and full recommendation-rule traceability remain open.
A negative rejection can still be for the wrong syntax reason; diagnostics need individual triage.
Focused xUnit tests cover binding/security behavior and the harness itself, not the entire specification.

[Blocker #7](https://github.com/ChaseDRedmon/System.Text.Xml/issues/7):
native System.Xml alone does not meet the Fifth-Edition goal. Rewriting names/text before parsing would
hide semantics and is not an acceptable fix. A conforming parser/dependency strategy is required.
