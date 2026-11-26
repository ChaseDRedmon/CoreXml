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

The golden input/output member paths come only from original catalog bases and
attributes, never returned paths. Each returned identity must match the length
and SHA-256 of that independently located ZIP member. Returned physical paths,
effective attributes, ordered IDs and OUTPUT selection must also match. Expected
bytes are never parsed, transformed, regenerated or supplied by the candidate.

## Finite notation system identifiers

The Second Form rule in the original ZIP's `sun/cxml.html` requires the shortest
URI relative to the input document where possible. The renderer additionally
admits already-normalized paths made only of nonempty unreserved ASCII segments,
excluding `.` and `..`, when declaration origin is the document entity (ID 0,
empty parser base, not a parameter entity). The caller supplies the input file
name, not an expected-output value. A possible self-reference is excluded because
an empty URI could be shorter. No base resolution or resource dereference occurs.
Schemes, authorities, escapes, query/fragment, empty segments and other characters
are not admitted by this relative-path extension. Existing remote authority-root
support and external-entity profiles are unchanged.

The four pending IBM originals use such direct paths. Finite normalization also
accepts direct local POSIX absolute `file:/` paths, normalizing them against the
checked input document URI (not by accessing the target on disk). For unreserved
ASCII path segments it compares the segment-relative spelling with the root-relative
reference, then requires the selected reference to resolve to the exact target URI.
Input identifier and document URI are limited to 4096 characters; self-references,
ambiguous directories, authorities and escaped paths are outside this profile. The original `sa02.xml` declares notation system IDs
`file:/dev/null` and `file:/dev/tty`; its catalog input URI is distinct from its
OUTPUT member `out/sa02.xml`. The original OUTPUT retains those absolute spellings,
so canonicalizing against the absolute catalog input URI may mismatch that OUTPUT.
Keep that mismatch visible as a mismatch; do not relabel it OUTPUT3 or claim a
pass. Source facts from the pinned archive: input SHA-256
`c20fd51bcdf156016b201686e0857ca0cea3599cc3764f6a128ce6942d6cb98b` (1310 bytes),
OUTPUT SHA-256 `41ce20200a223450f8b016aa71a424b4539d9bc0e97b26c7cc754817b592f8cb`
(454 bytes), and `sun/cxml.html` SHA-256
`a75352767f0b5725b8586dff2939f795cb221ffa199398b17693e56e5d7bb8fc` (5683 bytes).
Historical baseline remains 225 pass / 1 mismatch / 1 unsupported; this source-only
contract documents a possible `sa02` mismatch, not an execution result.

The retained pre-fix P29 (`ibm29v01`) result omitted the `sound` processing
instruction: removing the first 25 bytes from its original 326-byte OUTPUT gave
the hash of the entire 301-byte actual result. The decoded canonical path now
captures real internal-subset PIs through the subset reader's existing callback,
without exposing them as XmlReader nodes. External prolog, subset and post-DTD
prolog PIs retain observation order. The published `CanonXML2 ::= DTD2? CanonXML`
grammar places the synthesized notation DOCTYPE before all of them. Thus P29 is
still expected to mismatch the unchanged original OUTPUT (PI before DOCTYPE),
but the identical PI must now occur after DOCTYPE. This is a source change, not
a newly executed corpus result.

Capture is opt-in for canonical mode and does not scan lexical subset text:
comments and quoted defaults cannot create extra PI events. Every retained
prolog PI reserves its exact UTF-8 canonical byte cost when observed, including
during subset parsing. DOCTYPE writes count against the remaining budget;
reservations transfer to output as PIs are emitted. No provisional bytes are
returned if parsing, parameter-entity policy or the output quota fails. Normal
reader surfaces, serializer routes and native DTD security are unchanged.

Coordinator gate checks should cover direct paths and relocated inputs, rejected
self-references, dot/parent/empty segments, escapes, schemes/authorities,
query/fragment, non-ASCII and parameter-entity origins; retain the historical P29 mismatch
and `sa02` exclusion, and record new exact-revision outcomes separately. Also check multiple and
empty-data subset PIs, external/subset/post-DTD ordering with and without
notations, PI-looking text in comments and quoted defaults, exact UTF-8 quota
boundaries and many tiny subset PIs, malformed input after capture, unchanged
normal-reader node surfaces, and unchanged parameter-entity rejection.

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

Behavioral tests and actual canonical corpus execution remain at the coordinator
gate. Source-only checks do not authorize execution or readiness.
