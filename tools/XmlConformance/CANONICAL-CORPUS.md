# Opt-in original canonical OUTPUT coverage (#148)

`verify-canonical-corpus.py` is an offline companion to the existing exact-ID
`--canonical-dtd` CLI. It does not change #153 selection, the parser, default
conformance runs, or Third Canonical Form support. It never builds, downloads,
extracts, retries, or normalizes golden bytes.

After coordinator-authorized build and review, invoke with an already-built tool:

```sh
python3 tools/XmlConformance/verify-canonical-corpus.py \
  --archive /approved/original.zip \
  --baseline-report /approved/conformance-next-overlay.json \
  --overlay tools/XmlConformance/overlays/w3c-20130923-paths.json \
  --manifest /approved/xmlconf/xmlconf.xml \
  --tool tools/XmlConformance/bin/Release/net10.0/XmlConformance.dll \
  --output /approved/new-canonical-evidence
```

Inputs must remain stable and trusted throughout execution, as with the existing
CLI. The output directory must not exist. Do not point it at sealed evidence.
Linux only. Children must be trusted local CLI processes whose descendants remain
in the inherited process group; deliberate session escape is outside this contract.
This is not a sandbox for malicious code, arbitrary process memory, or a mutable
corpus tree.

## Selection and oracle

The driver snapshots the ZIP (64 MiB maximum), verifies SHA-256
`f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb`,
and requires its actual 3,697-entry layout. Only those authenticated bytes are
parsed with stdlib Expat. Catalog external entities resolve exclusively inside
the ZIP; DTD defaults and the original ancestor `xml:base` chain are retained.
There is no generic untrusted ZIP extraction or network resolver.

Source inspection of that archive found 2,585 original TEST IDs, 366 valid IDs
with OUTPUT (330 XML1.0, 34 XML1.1, two XML1.0-errata2e). All 366 input and
OUTPUT member paths exist. The existing authenticated XML10-ed5 reference
at `/var/tmp/stx-p3-bomgate02/production.json` gives **227 applicable targets**;
this is selection research, not canonical execution evidence. The ordered IDs
are independently pinned as SHA-256 of UTF-8 IDs, each followed by LF:
`3ab9ed015507911a0f8af59635dbfcfa3a154ed30ba562227f5f7829d295d310`.
Every run requires exactly 227 targets and accounts for all 366 valid OUTPUT IDs;
unknown coverage statuses or any selected-set drift fail before canonical batches.

Every invocation generates its own reference edition inventory using explicit
`--archive`, `--baseline-report` and overlay. Historical report bytes are pinned;
the overlay scenario requires the retained overlay report. The reference must
confirm historical identity and consumed-snapshot archive verification. Ordered
IDs and all effective TEST attributes must equal the independently parsed
original archive inventory. Eligibility requires original TYPE=valid, nonempty
original OUTPUT and actual XML10-ed5 CoverageStatus=applicable, not merely a
recommendation label. All other originals remain in the inventory with reasons;
OUTPUT3 is explicitly not evaluated.

### Original OUTPUT3 disposition (#4)

An independent metadata-only inspection of all 2,585 TEST records in the
same authenticated archive found **zero OUTPUT3 attribute assignments, zero
nonempty OUTPUT3 values and zero valid OUTPUT3 targets**. The 366 valid OUTPUT
records and their selection remain unchanged. The three-member evidence at
`/var/tmp/stx-output3-original-disposition01` has manifest SHA-256
`1ae369f1b2d263797a238300e42a6893334aa5bcb101e480a1d34ee554ae8f61`
and `observations.json` SHA-256
`221f0702c68382488ca29fbd6a937f95388baba8092d96af9a87819f11f83775`.
No test document or canonical producer was executed for this disposition.

The original `xmlconf/testcases.dtd` (5,834 bytes, SHA-256
`744e7883f048444f77a4b2490281a022c3e50106764d2353109bdfdd8847d2fd`)
describes OUTPUT3 as the output of a validating parser in Third Form. The
historical DRAFT 1 `xmlconf/sun/cxml.html` (5,683 bytes, SHA-256
`a75352767f0b5725b8586dff2939f795cb221ffa199398b17693e56e5d7bb8fc`)
defines Third Form as Second Form except for omission of ignorable
whitespace in element content and lexicographic declarations of **all**
declared unparsed entities after notations. This is not arbitrary trimming
of Second Form bytes, not a referenced-only entity list and not the later
W3C Canonical XML Recommendation. Third Form remains unimplemented and
unevaluated; a future separate tool-only operation would need an independent
oracle. An empty original target population is not a Third Form pass. The
original OUTPUT comparisons remain 225 pass / 2 mismatch; neither mismatch
is an OUTPUT3 result, and neither original golden is rewritten.

The golden input/output member paths come only from original catalog bases and
attributes, never returned paths. Each returned identity must match the length
and SHA-256 of that independently located ZIP member. Returned physical paths,
effective attributes, ordered IDs and OUTPUT selection must also match. Expected
bytes are never parsed, transformed, regenerated or supplied by the candidate.

## Finite notation system identifiers

The Second Form rule in the original ZIP's `sun/cxml.html` (historical **DRAFT 1**,
not the W3C Canonical XML Recommendation) requires the shortest
URI relative to the input document where possible. The renderer additionally
admits already-normalized paths made only of nonempty unreserved ASCII segments,
excluding `.` and `..`, when declaration origin is the document entity (ID 0,
empty parser base, not a parameter entity). The caller supplies the input file
name, not an expected-output value. A possible self-reference is excluded because
an empty URI could be shorter. No base resolution or resource dereference occurs.
Schemes, authorities, escapes, query/fragment, empty segments and other characters
are not admitted by this relative-path extension. Existing remote authority-root
support and external-entity profiles are unchanged.

The four IBM originals use such direct paths. Finite normalization also
accepts direct local POSIX absolute `file:/` paths, normalizing them against the
checked input document URI (not by accessing the target on disk). For unreserved
ASCII path segments it compares the segment-relative spelling with the root-relative
reference, then requires the selected reference to resolve to the exact target URI.
Input identifier and document URI are limited to 4096 characters; self-references,
ambiguous directories, authorities and escaped paths are outside this profile. The original `sa02.xml` declares notation system IDs
`file:/dev/null` and `file:/dev/tty`; its catalog input URI is distinct from its
OUTPUT member `out/sa02.xml`. The original OUTPUT retains those absolute spellings,
so the retained f4c0c42 result below mismatches that OUTPUT when canonicalizing
against the absolute catalog input URI.
Keep that mismatch visible as a mismatch; do not relabel it OUTPUT3 or claim a
pass. Source facts from the pinned archive: input SHA-256
`c20fd51bcdf156016b201686e0857ca0cea3599cc3764f6a128ce6942d6cb98b` (1310 bytes),
OUTPUT SHA-256 `41ce20200a223450f8b016aa71a424b4539d9bc0e97b26c7cc754817b592f8cb`
(454 bytes), and `sun/cxml.html` SHA-256
`a75352767f0b5725b8586dff2939f795cb221ffa199398b17693e56e5d7bb8fc` (5683 bytes).
Historical baseline remains 225 pass / 1 mismatch / 1 unsupported; the earlier
source-only contract documented a possible `sa02` mismatch, not an execution result.
The retained f4c0c42 outcome is recorded separately below.

The retained pre-fix P29 (`ibm29v01`) result omitted the `sound` processing
instruction: removing the first 25 bytes from its original 326-byte OUTPUT gave
the hash of the entire 301-byte actual result. The decoded canonical path now
captures real internal-subset PIs through the subset reader's existing callback,
without exposing them as XmlReader nodes. External prolog, subset and post-DTD
prolog PIs retain observation order. The published `CanonXML2 ::= DTD2? CanonXML`
grammar places the synthesized notation DOCTYPE before all of them. The original
source-only change therefore predicted a P29 mismatch against the unchanged
OUTPUT (PI before DOCTYPE), with the identical PI after DOCTYPE. That prediction
was not execution evidence; the retained f4c0c42 result below confirms the ordering.

Capture is opt-in for canonical mode and does not scan lexical subset text:
comments and quoted defaults cannot create extra PI events. Every retained
prolog PI reserves its exact UTF-8 canonical byte cost when observed, including
during subset parsing. DOCTYPE writes count against the remaining budget;
reservations transfer to output as PIs are emitted. No provisional bytes are
returned if parsing, parameter-entity policy or the output quota fails. Normal
reader surfaces, serializer routes and native DTD security are unchanged.

Coordinator gate checks should cover direct paths and relocated inputs, rejected
self-references, dot/parent/empty segments, escapes, schemes/authorities,
query/fragment, non-ASCII and parameter-entity origins; preserve the historical P29
mismatch and earlier `sa02` exclusion as history, not current selection. Both are
selected mismatches in the retained f4c0c42 results below. Also check multiple and
empty-data subset PIs, external/subset/post-DTD ordering with and without
notations, PI-looking text in comments and quoted defaults, exact UTF-8 quota
boundaries and many tiny subset PIs, malformed input after capture, unchanged
normal-reader node surfaces, and unchanged parameter-entity rejection.

## Retained f4c0c42 adjudication (#148/#4)

Read-only inspection of `/var/tmp/stx-p3-final-f4c0c42-specialists01/canonical/`
for revision `f4c0c429d222754c04fbd28d5540acca853b19bf` finds **227 selected:
225 pass / 2 mismatch / 0 unsupported / 0 errors**, with 2,358 originals not
evaluated. `summary.json` SHA-256 is
`6f9507eab2ab36f8fc108c3a4dfc036095d7437b8df2f57cde8205a772e52ac7`.
All 227 selected input/expected length/hash identities match the pinned ZIP;
summary statuses match the eight batch reports and the ordered-ID pin above.

- **P29** (`ibm-valid-P29-ibm29v01.xml`, `batch-0005.json`, exit 1):
  expected 326 bytes, SHA-256
  `d0b12b8b1d1813f4fe901abad6c90e2e81050a6eae1681dc675e5236bd4ef4b9`;
  actual 326 bytes, SHA-256
  `70bb1d8fccce8f9a32a0697775d3763f80a28a045081af2d0f44717a9b31c57b`;
  first differing byte offset 1 (zero-based). Moving only the original leading
  25-byte `<?sound "This is a PI" ?>` after the 69-byte synthesized notation
  DOCTYPE reproduces the reported actual hash. The PI is retained, not omitted;
  the draft's `DTD2? CanonXML` ordering explains the mismatch.
- **sa02** (`batch-0003.json`, exit 1): expected 454 bytes with the OUTPUT hash
  above; actual 439 bytes, SHA-256
  `64d3358312a240c31565208a6c38823c661dc4fdb851e56d96d43630c5e6dc2b`;
  first differing byte offset 46 (zero-based). Replacing only the three notation
  system-ID spellings `file:/dev/tty` and `file:/dev/null` with `/dev/tty` and
  `/dev/null` reproduces the reported actual hash. These shorter root-relative
  references resolve to the same targets against the catalog input file URI;
  the draft's shortest-relative-URI rule explains the mismatch.

These in-memory byte reconstructions independently explain retained identities;
no actual-byte payload is retained in these batch reports. They are not new CLI
execution or transformations used for acceptance. Original OUTPUT bytes remain
immutable, and both statuses remain **mismatch**. These are two all-golden-pass
blockers despite draft-consistent implementation for these cases, not OUTPUT3,
exclusions, accepted passes, W3C C14N conformance or closure of #148/#4. This
source-only documentation adjudication runs no tests, runtime or build and
confers no execution/readiness approval.

## Separate finite draft-rule observations (historical source contract)

`CanonicalComparison --canonical-dtd` additionally accepts
`--actual-bytes <new-json>` for only `ibm-valid-P29-ibm29v01.xml` and/or `sa02`,
with original `OUTPUT`. This writes a **separate** capture containing base64 of
exact successful `CandidateCanonicalOutput.Render` return bytes and the length /
SHA-256 of the completed ordinary comparison report. A failed/unsupported render
has null payload; no provisional or reconstructed output is exposed. At most two
4 MiB outputs are captured. Both files use create-new semantics; a capture-write
failure is an input/IO error, not a successful observation. Keep both artifacts.
Without this option the ordinary report schema, statuses and exit are unchanged.
With it the ordinary comparison still uses raw original OUTPUT and retains its
original pass/mismatch/unsupported status and exit (including exit 1 for a
mismatch), independently of any subsequent rule observation.

After separate coordinator authorization, using the shared extraction and an
already-built candidate, a future capture/observation invocation is:

```sh
dotnet /approved/XmlConformance.dll --canonical-dtd \
  /approved/xmlconf/xmlconf.xml /approved/new-original-comparison.json \
  --actual-bytes /approved/new-actual-bytes.json \
  --case ibm-valid-P29-ibm29v01.xml OUTPUT --case sa02 OUTPUT
# Preserve the comparison's exit, even when it is 1; do not relabel it success.
python3 tools/XmlConformance/verify-canonical-draft-rules.py \
  --archive /approved/original.zip \
  --report /approved/new-original-comparison.json \
  --actual-bytes /approved/new-actual-bytes.json \
  --output /approved/new-draft-observations.json
```

The Python observer never invokes the CLI, builds, extracts, downloads or resolves
external resources. It reuses the existing pinned archive inventory traversal and
comparison-integrity checks. Archive/layout, `sun/cxml.html`, both inputs and both
original OUTPUT length/hash pins are mandatory and unchanged. Effective target
attributes, original catalog member paths and report input/OUTPUT identities must
match. The capture must bind to the exact comparison report; decoded payloads
must match its Actual identity **and** reproduce its original OUTPUT status and
first differing byte. Trusted stable local inputs/CLI are required, as for the
existing driver; hashes do not authenticate arbitrary producers or source-to-binary
identity. Missing capture is allowed only as explicit `missing-evidence`, never a
rule match. Unsupported actual sa02 is reported as `unsupported`, with the actual
renderer detail and no invented bytes. Other render failures are `not-evaluated`.

Expectations are full, visible, source-authored finite projections, **not** golden
OUTPUT edits or copied candidate hashes. P29 projects the input's notation, actual
subset PI, internal `forcat` replacement, significant LF/indentation and empty end
tags using `CanonXML2 ::= DTD2? CanonXML` and Datachar rules. sa02 projects its three
notations, normalized/defaulted attributes and explicit end tag; URI arithmetic
compares segment-relative and root-relative spellings for `/dev/null` and
`/dev/tty` against the authenticated catalog **input** URI, checking identical
resolution without opening either target. Only unreserved ASCII local input paths
up to 4096 characters are supported by that finite calculation. This is not a
general canonical parser or a new URI-resolution profile. Pin drift rejects before
observation; it does not silently expand these two source-authored expectations.

The separate JSON records rule-source identity, input/original OUTPUT identities,
input URI, comparison/capture identities, historical status/detail/offset and,
where actual bytes permit comparison, the independently derived expected bytes
(base64 plus identity), rule status and first difference. Exit 0 means **only**
that both finite rule comparisons match actual payloads; missing evidence,
unsupported or mismatching rules return 1. Original OUTPUT mismatches remain
mismatches even when the rule result is `match`. No all-golden-pass, W3C C14N,
Third Form, certification, issue closure or execution/readiness approval follows.
When this contract was authored, the addition had not been run, tested or built.
The retained f4c0c42 identities above are historical adjudication, not payloads
accepted by the observer. Subsequent actual execution is recorded below.

## Retained actual draft-rule qualification at 453d668

The consolidated shipping implementation at
`453d668a43e9bfb4a02110a83d2447814c0f5a92` (tree
`a1498a2635d936215a5e8fe79a15875e2cb94354`) was independently qualified with
the original archive and unchanged OUTPUT oracle. Evidence root:
`/var/tmp/stx-reader-consolidation-453d668-canonical-xml1101`; its 220-member
`evidence-sha256.txt` SHA-256 is
`3c92e37fd37f361a85d1e8bc2ab5ee392c62fd679333a333fb7b32fb1fe4a21f`.
The original receipt's review field remains `pending`; the subsequent actual
independent review cleared the bounded canonical/adjacent matrix gate, as recorded
in the coordinator checkpoint. No original receipt was rewritten.

| Retained file | SHA-256 |
| --- | --- |
| `draft-originals.json` | `3b14cd081e4e58d4df2587fc8f0e4afcc1fcf139225ecfc882185ecdb016df35` |
| `draft-actual.json` | `177a5addd1d0e24fa1ddd2a9b974c6f108079fb3eab385586429ece5e1a9c04c` |
| `draft-observations.json` | `3d4986a5371b67ec4f98102538e5b1eb33be2f51821147daa94bb123b17f2ab2` |
| `qualification.json` | `cfd06192d317a1c437f08bbefae800bd02c99d4a570918983ec42462919824b1` |
| `execution.json` | `a9270e68a422a7fd6c46372281d98c60c64b6222a74b6ae678886eaa4eca2fbd` |

The full ordinary corpus run retained **225 pass / 2 mismatch / 2,358 not
evaluated / 0 errors**. Both original comparison invocations exited 1; the
separate actual-bytes rule observer exited 0. Its bound comparison and capture
identities match the three exact retained report files, which are also byte-identical
to the corresponding earlier `2f24a26` specialist artifacts.

| Original ID | Original OUTPUT status / first difference | Actual length | Separate draft-rule status |
| --- | --- | ---: | --- |
| `ibm-valid-P29-ibm29v01.xml` | mismatch / 1 | 326 | match (DOCTYPE/PI ordering) |
| `sa02` | mismatch / 46 | 439 | match (shortest relative notation identifiers) |

Both actual identities equal their independent rule expectation identities, with
no rule first difference. This is actual finite evidence for those two draft
rules, distinct from the immutable historical OUTPUT comparisons. The mismatch
statuses and original bytes remain unchanged. No rule match is promoted to a
corpus pass, W3C Canonical XML Recommendation conformance or all-golden-pass
closure. Resolving the latter would require an explicit oracle/scope decision,
not another implementation change based solely on these differences. No current
build, parser replay, resource access or new output capture was performed for
this documentation reconciliation.

## Bounds and outcomes

Canonical batches contain 1–32 explicit `--case ID OUTPUT` triples; default 32.
`--batch-size` may reduce this. Each subprocess has a default 120-second timeout
(`--timeout` accepts 1–600), with SIGKILL of the process group on completion or
timeout. Linux RLIMIT_FSIZE caps each child-created file (including reports and
redirected stdout/stderr) at 64 MiB or less. Combined child reports/stdout/stderr
have a 256 MiB cumulative budget; each next invocation receives at most one third
of the remaining budget per file. At most 228 invocations are possible. These
limits assume the trusted CLI writes only its report and redirected streams;
they are not an arbitrary filesystem or memory sandbox.
The existing evaluator retains its 4 MiB/file and
64 MiB aggregate snapshot/output bounds. No failed batch is retried. Input,
identity, process and timeout failures stop the driver; already captured artifacts
remain, without a successful summary. This is deliberately fail-closed.

`inventory.json` is written before canonical execution and preserves every
original. Each subprocess retains argv, stdout, stderr, exit and JSON report.
`summary.json` adds per-original outcomes, counts, and separate errors,
mismatches and non-evaluated totals. Exit 0 requires every selected target to
pass; zero-target success is impossible. Report profile, manifest identity,
overlay and historical overlay scenario are checked. Pass requires exact
Expected/Actual identity equality and no first difference; mismatch requires
unequal identities and a valid first-difference offset. Inconsistent metadata
is an error, not an accepted outcome. Exit 1 means at least one selected non-pass. Unsupported/resource-limit
results are not passes. Exceptions also terminate unsuccessfully. No full XML,
validity, Third Form, certification or backend-adoption claim follows.

Any subsequent behavioral change requires the applicable coordinator gate.
The retained executions above qualify only their stated revisions and finite
scope; source-only checks do not authorize execution or readiness.
