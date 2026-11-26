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

The four pending IBM originals use such direct paths. `sa02` remains unsupported:
its absolute file URIs can be made relative to a file-based input, but the shortest
spelling depends on the physical installation base. Leaving them absolute cannot
be justified independently of that base. No IDs or expected bytes select behavior.

P29 (`ibm29v01`) is a mismatch, not just an ordering difference. Its original
326-byte OUTPUT begins with the `sound` processing instruction. Removing those
25 bytes gives the hash of the entire 301-byte actual result: the PI was omitted,
not moved. Separately, the published `CanonXML2 ::= DTD2? CanonXML` grammar
places the synthesized DOCTYPE first. Preserve both observations and the original
OUTPUT; matching the grammar alone would not establish an exact fixture match.

Coordinator gate checks should cover direct paths and relocated inputs, rejected
self-references, dot/parent/empty segments, escapes, schemes/authorities,
query/fragment, non-ASCII and parameter-entity origins; retain the P29 mismatch
and `sa02` unsupported outcome separately from passes.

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
