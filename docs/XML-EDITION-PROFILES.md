# Edition registry and catalog selection (#147 / #149 / #150)

> **Current Status Note:** The registry and `System.Xml`-era notes below are retained as historical P2/P3 `XmlConformance` provenance (`eef2e37c` / `62d5b816` / `4d9d2451` / `8970856a`). `System.Text.Xml` now runs `XmlSerializer`, `Utf8XmlReader`/`Writer`, and `Dom.XmlDocument` on **owned XML engines** (`#491`) supporting both **XML 1.0 (Fourth & Fifth Editions, `Xml10Edition`)** and **XML 1.1 / Namespaces 1.1 (`XmlVersion.Xml11`, P21)**, with `System.Text.Xml.Conformance.Tests` (`318/318`) and `System.Text.Xml.Tests` (`10,349` `net10.0` / `10,391` `net11.0`) passing in P29 Gate 1. See [CONFORMANCE.md](CONFORMANCE.md).

Source-only contract, based on `eef2e37c28da35377d92a566b64d1294d2d4bfb7`.
This is not a conformance result, processor certification or execution approval.
`EditionProfiles.All` contains exactly these twelve recommendation editions, not
an XML-version × namespace-version × edition cross product. IDs are stable,
case-sensitive registry keys. Recommendation URLs are dated normative editions,
not mutable latest-edition aliases.

| ID | Normative recommendation | Registry status |
|---|---|---|
| XML10-ed1 | https://www.w3.org/TR/1998/REC-xml-19980210 | unverified |
| XML10-ed2 | https://www.w3.org/TR/2000/REC-xml-20001006 | unverified |
| XML10-ed3 | https://www.w3.org/TR/2004/REC-xml-20040204/ | unverified |
| XML10-ed4 | https://www.w3.org/TR/2006/REC-xml-20060816/ | unverified |
| XML10-ed5 | https://www.w3.org/TR/2008/REC-xml-20081126/ | unverified |
| XML11-ed1 | https://www.w3.org/TR/2004/REC-xml11-20040204/ | unsupported |
| XML11-ed2 | https://www.w3.org/TR/2006/REC-xml11-20060816/ | unsupported |
| NS10-ed1 | https://www.w3.org/TR/1999/REC-xml-names-19990114/ | unverified |
| NS10-ed2 | https://www.w3.org/TR/2006/REC-xml-names-20060816/ | unverified |
| NS10-ed3 | https://www.w3.org/TR/2009/REC-xml-names-20091208/ | unverified |
| NS11-ed1 | https://www.w3.org/TR/2004/REC-xml-names11-20040204/ | unsupported |
| NS11-ed2 | https://www.w3.org/TR/2006/REC-xml-names11-20060816/ | unsupported |

Registry status is harness capability/evidence disposition, **not catalog metadata**.
XML/Namespaces 1.1 are intentionally unsupported on the current System.Xml route.
Every XML/Namespaces 1.0 edition remains unverified as a complete edition, including
the editions named by the legacy harness banner. A recommendation's publication or
availability does not establish its implementation. Unsupported rows remain in the
registry and retain applicable cases; their status never turns rejection into a pass.
Execution scheduling must independently refuse unsupported runs and retain their
applicable/not-executed records. `Classify` does not execute or report pass/fail.

## Explicit owned XML edition selection (independence branch, source only)

`XmlSerializerOptions.XmlEdition` selects `Xml10Edition.Fourth` or `Fifth` (default).
The frozen operation options, rather than an XML declaration or a native backend,
select the repertoire. Namespaces in XML 1.0 Third Edition remains the namespace
policy for both: §3 production [4] derives NCName from the selected XML Name minus
colon; §4 constrains QNames. Its Appendix D explicitly accommodates all XML 1.0
editions. No independent namespace-edition switch is exposed.

The selected repertoire reaches owned byte/decoded/event readers, internal DTD
name and validity checks, UTF-8 token/stream APIs, owned synchronous and admitted
async writing, and generated direct handlers. Metadata definitions still admit
Fifth Edition names; reached root/member names are checked under the actual
operation edition before model dispatch. Implicit CLR-name escaping retains the
Fourth repertoire. Generated `XmlSourceGenerationOptionsAttribute.XmlEdition`
sets defaults only; non-null supplied options win. New token/stream constructor
overloads take `Xml10Edition` explicitly; old signatures retain their previous
behavior, including the token VersionNum opt-in. The explicit reader overload
requires a `limits` argument (null selects defaults), and its stream counterpart
requires `bufferSize`, to preserve existing single-argument construction.

Fourth's [26] admits exactly `1.0`; explicit Fifth admits `1.[0-9]+`, without
XML 1.1 body semantics. Default writing emits `1.0`. Existing native reader
selection and native-only writer paths are not a selected-edition implementation:
Fourth refuses those paths rather than silently substituting an engine. Existing
Fifth compatibility paths remain separately qualified. The external-resource
denial and all bounded profile limitations remain unchanged. In particular the
Fifth §4.3.3 external-entity leading-U+FEFF BOM obligation is not established by
this bounded internal-entity mode. Char and end-of-line productions are shared;
non-name edition differences and post-publication errata require independent
adjudication. This source change does not certify either complete edition, and
does not update the historical harness rows or their recorded results below.

## Explicit production Fourth corpus mode (I-fourth-corpus-mode, source only)

Authored against `62d5b8164ed34417498f2065883a60301a48a469`:

```text
--edition-matrix <manifest> <new-report.json> --engine production --archive <pinned-original.zip> --production-fourth-edition --case <exact-id>
--edition-matrix <manifest> <new-report.json> --engine production --archive <pinned-original.zip> --production-fourth-edition --all-applicable
```

This single-use flag requires explicit production behavior, the existing pinned
archive, and either 1–32 unique IDs or all-applicable, never both. It rejects
native, decoded TextReader, event-reader, baseline, probes, token and XML1.1
switches and every other engine. It is a matrix-only mode; the ordinary runner
is unchanged. Optional `--production-short-read` uses the same original bytes
through the existing nonseekable maximum-three-byte Stream. Optional
`--authenticated-historical-editions` also works with Fourth short-read; the old
short-read restrictions remain unchanged when Fourth is absent.

The actual public `XmlSerializerOptions.CreateReader(Stream)` receives
`XmlEdition=Xml10Edition.Fourth`, `UseNativeReader=false`, `AllowDtd=true` and the
existing quotas. It consumes complete values and verifies EOF plus EndOfFile
before acceptance, not event-only or private parser observations, with no fallback,
decoding/reconstruction or input rewrite.
Strict UTF8/UTF16, external-resource denial, unresolved-value denial, snapshots,
budgets, archive authentication, hashes, exclusive bounded reports and original
TYPE expectations are unchanged. Actual structured outcomes are always included.
E13 unresolved complete values remain policy-excluded, not passes or replacement
text. This is standard corpus conformance only, not vulnerability reproduction.

Only XML10-ed4 and NS10-ed3 execute. An invocation-local profile projection labels
that pairing and marks all other rows inventory-only, including XML10-ed5.
`EditionProfiles.All` and `Classify` are not modified. Original coverage remains
separate from the Fourth execution selector. Explicit VERSION including `1.0`
and EDITION including `4` take precedence over XML provenance, admitting
`rmt-014`, `rmt-016` and `rmt-019` despite their XML1.1 provenance. Absent VERSION
with XML1.1 provenance is ineligible; NS1.1, namespace-disabled, external-entity,
optional and unresolved-edition exclusions remain. No arbitrary VERSION default
is supplied. Only the authenticated, exact pinned 309-record historical cohort
may resolve its existing absent-VERSION edition attribution for applicability;
it never selects the execution mode or changes the catalog.

The pinned-metadata acceptance contract is 1,295 eligible XML records by default,
or 1,604 with the 309-record authenticated cohort, and 48 NS records. These counts
are deferred verification obligations, not observations from this source handoff.
They are metadata eligibility counts, not expected passes, executed counts or
complete-profile evidence. Missing inputs remain visible path/harness errors.
The only optional overlay is the existing canonical nine-ID misc correction,
including its exact reason, manifest pin and ordered IDs; no overlay is also
allowed. Only its existing in-memory xml:base correction is applied; original
TEST attributes, expectations, corpus bytes and goldens remain untouched.

Fourth reports alone add `ProductionFourthEdition=true` and selected-edition
policy metadata; `ProcessingAxes.Xml` is `XML10-ed4`, with NS10-ed3 unchanged.
Profile processing combinations and limitations describe the actual Fourth mode,
not historical compatibility or certification. With the flag absent, default
Fifth/native flags, serialized fields (including nulls), schema and exit semantics
remain unchanged. Fourth retains existing mismatch/harness-error exits and never
turns exclusions or exit zero into full acceptance.

No tests, build, runtime, network or fixtures were run/authored in this handoff.
Fresh independent source review and coordinator-authorized verification remain
pending, including exact metadata counts, CLI incompatibilities/order/duplicates,
both transports with/without historical authentication, original bytes and overlay
identity, E13 policy, structured outcomes, limits, and legacy report/oracle/exit
regression. Source authorship is not execution readiness or acceptance.

The current corpus suite now reuses `FastCorpusRegressionTests`' authenticated
ordinary Fourth report and executes the existing three-byte short-read profile.
`FourthMatrixAudit` independently checks all twelve original catalog inventories,
applicability/structured outcomes, exact selected-snapshot members and ordinary /
capped agreement. The finite positive index binds the 21 reviewed originals and
132 rule links from `rules/fourth-positive-fixtures.json` to the exact dated
registry and both actual reports. These are bounded syntax observations and
reviewed fixture relevance, not exact original citation attribution, validity or
complete edition conformance. The standalone Fourth verifier/index CLI and its
metadata/negative preflight tests remain; a metadata-only live-table guard checks
the frozen C# fixture projection while that tool is retained.

## Machine-readable support and compatibility disposition (#149 / #150)

The table below describes the unchanged registry/default invocation. The explicit
Fourth invocation above projects availability without mutating that registry.

`Profile.Status` is retained unchanged for compatibility. New serialized profile
fields separate `Availability`, `AvailabilityReason`, `CompleteConformance`,
`ExecutionPolicy` and nullable `ProcessingCombination`. Complete conformance is
`unverified` for all twelve rows, including unsupported rows: no complete-edition
proof is claimed. Availability is not suite coverage; `Classify` is unchanged.

| ID | Availability | ExecutionPolicy | ProcessingCombination | Rationale |
|---|---|---|---|---|
| XML10-ed1 | historical-no-selectable-mode | inventory-only | null | No First Edition processing selector or compatibility proof. |
| XML10-ed2 | historical-no-selectable-mode | inventory-only | null | No Second Edition processing selector or compatibility proof. |
| XML10-ed3 | historical-no-selectable-mode | inventory-only | null | No Third Edition processing selector or compatibility proof. |
| XML10-ed4 | historical-no-selectable-mode | inventory-only | null | No Fourth Edition processing selector; pre-Fifth name rules are not simulated. |
| XML10-ed5 | supported-processing-combination | explicit-selection-and-legacy-policy-only | XML10-ed5/NS10-ed3 | Existing bounded nonvalidating syntax target, not complete conformance. |
| XML11-ed1 | unsupported-deferred | inventory-only | null | First Edition XML 1.1 processing/version handling and integration are deferred. |
| XML11-ed2 | unsupported-deferred | inventory-only | null | Second Edition XML 1.1 processing/version handling and integration are deferred. |
| NS10-ed1 | historical-no-selectable-mode | inventory-only | null | No First Edition namespace mode; shared cases do not prove historical compatibility. |
| NS10-ed2 | historical-no-selectable-mode | inventory-only | null | No Second Edition namespace mode; XML EDITION does not select it. |
| NS10-ed3 | supported-processing-combination | explicit-selection-and-legacy-policy-only | XML10-ed5/NS10-ed3 | Existing namespace-aware target paired only with XML10-ed5. |
| NS11-ed1 | unsupported-deferred | inventory-only | null | First Edition NS 1.1 processing and a compatible XML 1.1 integration are deferred. |
| NS11-ed2 | unsupported-deferred | inventory-only | null | Second Edition NS 1.1 processing and a compatible XML 1.1 integration are deferred. |

The paired target identifies the harness's existing intended processing semantics,
not a selectable runtime edition switch or an assertion that every engine implements
every rule. XML 1.1 differs in character/reference rules, line-end normalization and
version handling; NS 1.1 includes prefixed namespace undeclaration. Accepting a
`1.x` declaration lexically does **not** implement those semantics. No opt-in parser
switch is added by this registry and defaults, resource restrictions and historical evidence remain
unchanged. The separate internal `CandidateXmlReader(xml11: true)` selection is a
finite DTD-off experimental profile requiring an initial XML 1.1 declaration;
it does not change these matrix rows, their execution policy or shipping support.
XML10 numeric `1.*` declaration acceptance retains XML10 content semantics; it
is not automatic selection of that internal profile. In the internal NS11 profile,
a named-prefix undeclaration makes the prefix semantically absent (null lookup,
absent scope dictionary entry and no reverse lookup to the old URI), until the
parent scope is restored. Historical rows are not declared normatively inapplicable or superseded
merely because no dedicated mode exists.

Each result additionally serializes `ExecutionStatus`: `not-run` when no evaluator
was invoked, `pass` or `mismatch` for actual syntax outcomes, `policy-excluded` for
an attempted evaluation blocked by policy, or `indeterminate` for other attempted
outcomes. Cached outcomes retain actual evaluation status. `CoverageStatus` remains
the independent suite applicability/optional/exclusion/unresolved axis. Thus an
inventory entry can be applicable or optional yet `not-run`; unsupported/historical
rows never become passing or mismatching solely through selection. Existing
`Status`/`Reason` and counts retain their meanings. Path/metadata failures remain
harness errors, not parser mismatches. No catalog IDs or attributes are rewritten;
the existing 309 unresolved attributions remain unresolved without new evidence.

## Public event-reader observation (P-E13-event-report, source only)

Against base `4d9d24510a23889ec8c9b0c7df8907ef6edb38b4`, opt in with:

```text
--edition-matrix <manifest> <new-report.json> --engine production --archive <pinned-zip> --production-event-reader --case <exact-original-id>
```

Select 1–32 unique original IDs; optionally add `--production-short-read` for
nonseekable original-byte input capped at three bytes per read. Ordinary input is
a read-only MemoryStream. Both call the actual public
`XmlSerializerOptions.CreateEventReader(Stream)` with bounded internal DTDs,
strict UTF8/UTF16, no native fallback and no external resolver. No fixture identity
changes parser options, bytes or navigation. An explicit `--overlay` may name only
the existing canonical nine-path misc correction: pinned manifest, exact from/to
bases, reason and ordered IDs, applied through the existing bounded `CatalogOverlay`.
It changes only in-memory catalog path resolution, never XML, attributes,
expectations or applicability. Baseline, historical, all-applicable, native/decoded
and probe/other-engine switches remain rejected.

The existing twelve-row applicability, legacy selection, ordinal cache, execution
reservations, archive/snapshot/resource guards, report bound and exclusive output
creation remain in force. Before event evaluation, consumed catalog/input bytes
are authenticated against the pinned archive. No content is reconstructed.
`ProductionStructuredOutcomes` is enabled automatically. `EventEvaluation` retains
actual reference nodes and all attribute-value segments as node type, name,
navigation context (`content` or `attribute-value`), owning attribute name and
nullable public IXmlLineInfo coordinates. It never reads composite attribute Value,
resolves references, supplies replacement text or retains text values. Each list
is capped at 1,024 observations and names at 4,096 characters; exhaustion is a
policy exclusion. True EOF requires Read returning false, EOF=true and
ReadState.EndOfFile. Failures retain earlier observations and actual structured
exception outcomes; error detail is capped at 2,048 characters.

Only exact archive-bound ID `rmt-e3e-13`, member
`xmlconf/eduni/errata-3e/E13.xml`, 252 bytes, SHA-256
`40470ff5f2281476ed4521e066d85122e9cc240f1fa916f97bd095644540fa14`
is eligible for the existing qualified XML 1.0 nonvalidating syntax interpretation (historical `E13` conformance triage note).
It additionally requires true EOF and exactly one actual content EntityReference
named `ent2`, no attribute reference or other reference, and positive observed
line/position. Missing/dropped events cannot earn credit. PE history, absent
external subset and absent standalone are facts of that authenticated exact
original, **not** metadata observed through the public facade. Catalog TYPE alone
is never scored. Other EOF/rejection/incomplete observations remain `unverified`;
positively identified policy failures remain `policy-excluded`. No replacement,
validity, encoding-conformance, complete-value, serializer, native/private-reader
or broad conformance credit follows.

The opt-in report has `ProductionEventPolicy`, distinct transport/engine role and
per-result `EventEvaluation`; it deliberately omits complete-value
`ProductionPolicy`. Without this flag these fields are removed and existing
complete-value, native and private decoded report schemas/behavior are unchanged.
No golden, expectation or historical oracle changes are made. The failed ordinary
report at `/var/tmp/stx-p3-final-0edd78b-normative01/production/e13-ordinary.json`
retains one actual XML10-ed5 E13 pass at true EOF; NS10-ed3 is not applicable.
Its omitted overlay caused nine unrelated catalog path errors in each of twelve
rows (108 total), not event-parser failures. The launcher now supplies the fixed
tracked overlay and independently requires its exact byte pin and `AppliedOverlay`;
it requires exactly that single XML observation and no harness errors elsewhere.
Archive binding, ordered catalog fingerprint and ordinary/capped event equality
remain required. This correction is SOURCE ONLY: retained report scalar inspection
is not a corrected execution result. No corpus/payload content access, test authorship,
SDK/build/test/verifier execution or network use was performed for this correction.
Coordinator-authorized verification and fresh independent review remain required.

## Public production routing (#4 / #148, source only)

This routing update is authored against `8970856adb3ffe364be5765dc97d34c71a268b07`
and depends on the sibling Core change adding public `UseNativeReader` (default
false), selecting the whole native reader when true on Stream and TextReader,
and admitting bounded internal DTDs on the default candidate. It is not usable
or qualified independently of that change. Older native-production descriptions
below describe retained historical observations, not the new default parser.

`--engine production` uses the actual public
`XmlSerializerOptions.CreateReader(Stream)` with `AllowDtd=true`,
`UseNativeReader=false`, and the unchanged full EOF loop over original bytes.
`--production-native-reader` explicitly sets `UseNativeReader=true`; it is
single-use, requires production behavior and rejects the decoded observer.
It works with ordinary and `--production-short-read` byte transports. Neither
mode retries or substitutes a parser after failure. Original TYPE, applicability,
selection, caches, snapshot/archive authentication and baseline controls are not
rewritten. A baseline transition ledger remains observation-only, not an oracle
for the candidate. Use the explicit native flag to retain the historical parser
control; no earlier native outcomes are relabeled as candidate evidence.

The default candidate reports `ProductionPolicy` with strict UTF8/UTF16
BOM/declaration handling, bounded internal DTDs, denied external resolution and
unresolved values, entity/content-model depth ceilings 64 and buffer 4096.
ProcessingAxes retains element depth 1024, document characters 16 MiB, expanded
entity characters 1 MiB and source bytes 4 MiB; its Dtd is
`bounded-internal-public-candidate` and both independent depth ceilings are 64.
The ordinary transport label is `Public candidate original-byte Stream; strict UTF8/UTF16`;
the short-read label is `Public candidate original-byte nonseekable Stream (maximum 3 bytes/read); strict UTF8/UTF16`.
Their axis labels are `public-candidate-original-byte-stream-strict-utf8-utf16`
and `public-candidate-original-byte-nonseekable-stream-max-3-bytes-per-read-strict-utf8-utf16`.
Core's identity role is `production-public-candidate-reader`; System.Xml is
`System.Xml-support-not-production-parser`. These remain observed on-disk hashes,
not authenticated source/binary provenance or evidence of complete conformance.

Explicit native reports omit `ProductionPolicy` and preserve the old schema,
transport/axis values (`Stream` / original-byte short-read, `internal-allowed`,
null entity/content-model depth ceilings) and component roles
`production-secure-wrapper` / `System.Xml-parser`. Retained historical report
pairs therefore remain comparable without modification. The comparator admits
exact matching candidate pairs and exact matching native pairs in both strict
and status-location modes; cross-profile pairs and decoded observations are
invalid (exit 2). Strict raw-reason comparison, status/location evidence rules,
policy-reason equality, archive binding and authenticated coverage checks remain.

The ordinary two-positional-argument corpus runner in `Program.cs` also calls
the public DTD-enabled Stream factory with `UseNativeReader=false` by default.
Its candidate report adds actual engine identity, transport and ProductionPolicy;
`--production-native-reader` preserves its historical profile/report shape.
Catalog loading remains the separate local System.Xml catalog resolver, not the
case parser. Policy-blocked cases remain `not-run` there, not negative-case passes.

Known unresolved-value and unresolved namespace/XML-context diagnostics, plus
the bounded standalone/PE binding exclusion diagnostic, are policy exclusions.
They match exact raw or coordinate-rendered diagnostics, not generic DTD or
unsupported substrings. Existing external/encoding/quota exclusions remain;
malformed syntax and unknown diagnostics gain no new policy classification.
No replacement text, external retrieval, fixture rewrite or invented outcome is
provided. The selected decoded TextReader observer remains DTD-prohibited,
`unverified`/indeterminate for accepted/rejected observations, with no TYPE score
or stream-encoding credit, and is incompatible with the native flag.

No tests, build, runtime, network or fixtures were executed/authored for this
source handoff. After sibling integration and fresh independent review, deferred
fixtures/gates must cover both candidate transports, both explicit native
transports and retained historical native pairs; exact policy/roles/depth/encoding
fields; cross-profile and decoded refusal in both comparator modes; exact policy
versus malformed/unknown diagnostics; raw reasons and locations; pinned archive,
coverage and baseline/original-oracle preservation. Source authorship is not
execution readiness or acceptance.

## Offline production transport comparison

`ProductionTransportAudit` compares an ordinary production edition-matrix report
with the corresponding `--production-short-read` report (nonseekable original
bytes, at most three bytes per read). The current corpus tests build these reports
in-process; `ProductionTransportArchiveTests` optionally verifies two explicitly
supplied retained reports without replaying the readers (see the archived-report
command below).

This bounded test-only comparator uses independent catalog/archive pins and the
shared duplicate-key rejecting report loader. It never opens paths or URIs supplied
inside reports or loads report-selected code. Stable trusted local directories are
required; this is not an untrusted-file CLI or a race-proof sandbox. The former
standalone Python arbitrary-output/exit and regular-file/no-final-symlink loader
contract is retired, not emulated. The C# test lane accepts bounded producer
reports (64 MiB) and caps comparison output at 32 MiB. Outputs use fresh report
directories and exclusive creation; existing evidence is never overwritten.

The supported pair requires production XML10-ed5/NS10-ed3 nonvalidating,
namespace-aware, internal-DTD-only semantics, pinned archive/manifest assertions,
matching overlay, consumed-member inventory, runtime and observed component
identities, selection and limits. Inventory-only runs, historical adjudication,
baseline transition ledgers, decoded/token engines and supplementary probes are
not supported. All twelve ordered profile rows and each row's 2,585 ordered
IDs/full effective attributes must match the pinned catalog fingerprint. Ordinals,
input hashes and profile identities must agree. Actual execution must be
nonempty, selected, confined to the supported pair and consistent with statuses,
execution counts, work reservation and acceptance summaries.

Differences retain the original `Status`, `ExecutionStatus`, `CoverageStatus`,
`CoverageReason` and `Reason`, ordered by profile then case ordinal and keyed by
profile plus case ID. Compact status counts retain preexisting failures and harness
errors; equal failing observations do not become successful ones. The result's
`Agreement` is a comparison disposition, not a test or producer exit meaning.
Invalid/uncomparable reports fail validation before output creation; exclusive
creation refuses existing evidence. As before a filesystem write failure may leave
an invalid partial file. The archive-bound lane independently binds attempted
catalog-selected input member identities in both reports to the pinned archive.
The retained-report test first validates metadata and ordered matching identities,
then binds both reports before output. The comparison proves matching input
identities, not matching outcomes. The canonical overlay remains required. The bounded `ArchiveBinding` summary reports archive SHA-256
and bound input counts per supported profile. It makes no static-fixture or retrieval
claim and does not authenticate loaded binaries or runtime behavior. Both reports may
share failures or differ in outcomes.

In strict unbound comparison, provenance verification flags are report assertions only. The comparator does not authenticate source revision, build
custody or loaded images: component hashes describe observed on-disk files only.
It does not reproduce classification, parser execution, all diagnostic checks or
canonical/validity oracles. Agreement, including agreement on failures, is neither
a pass threshold nor conformance, certification or milestone closure evidence.
Source authorship is not execution/readiness approval; independent review and the
coordinator-authorized verification gate remain required.

### Production policy classification (#4 / #7 / #148, source only)

`Selection.PolicyReason(XmlException)` also recognizes the finite diagnostics
emitted by the decoded candidate behind public `CreateReader(TextReader)` with
`AllowDtd=false`. Core's internal `ParserFailure` is not accessible to this tool;
the public facade wraps its raw diagnostic and original line/position in an
ordinary `XmlException`. No public API, reflection or friend access is added.

Exact known diagnostics cover document/expanded-entity character quotas,
element/entity/content-model nesting, entity invocation identifier exhaustion,
and line/column counter exhaustion (`resource-limit-policy`), and DTD prohibition
(`dtd-prohibited-policy`). Matching accepts only the exact raw diagnostic or its
standard `XmlException` rendering with the actual exception coordinates. Unknown
messages and malformed syntax are not newly classified as policy; recursion,
malformed DTDs and entity-boundary violations are not resource-limit synonyms.
Existing native external-resource, quota, namespace-work and depth rules remain.

The classifier does not rewrite `Message`, `Reason`, or exception coordinates.
The production matrix applies it before recording `ProductionEvaluation`, so a
recognized policy yields `policy-excluded`, never a syntax rejection/pass. The
structured schema and strict/status-location comparison rules below are unchanged;
policy agreement still requires exact raw Reason equality and is not syntax success.
At introduction this classifier did not reroute the native original-byte Stream
engine. The public production routing update above now distinguishes the actual
default candidate from the explicitly selected native control; experimental token
and decoded axes and their independent typed-failure paths remain distinct.

Source authorship only: no tests, build, runtime or corpus qualification was run;
no expectations, accepted counts or historical evidence are changed. Deferred
coordinator qualification must exercise actual public decoded normalized quota,
depth and DTD failures versus malformed/unknown diagnostics, retain raw messages
and locations, and verify unchanged native/default/strict reports and the separate
status-location policy comparison. Fresh independent review and authorized
regression/corpus execution remain required before acceptance.

### Opt-in status/location equivalence (#148, source only)

Add `--production-structured-outcomes` to **both** production matrix invocations:

```text
--edition-matrix <manifest> <new-ordinary.json> --engine production --archive <pinned-archive.zip> --overlay <canonical-overlay.json> --all-applicable --production-structured-outcomes
--edition-matrix <manifest> <new-short-read.json> --engine production --archive <pinned-archive.zip> --overlay <canonical-overlay.json> --all-applicable --production-short-read --production-structured-outcomes
```

The single-use flag requires production behavior (`--case` or `--all-applicable`),
regardless of option order. It changes evidence only, not the reader, policy,
selection, EOF loop, raw `Reason`, old statuses, counts, budgets or exit threshold.
It can accompany otherwise admissible production options; comparison still refuses
probes, historical adjudication and baseline ledgers. The evidence flag itself does
not require an archive; the equivalence comparator below does.

Opted-in reports add top-level `ProductionStructuredOutcomes: true` and a
`ProductionEvaluation` on every result. Without the flag, **both new fields are
omitted**, leaving the default report schema unchanged. An actual production
observation contains exactly:

- `Outcome`: `accepted-to-eof`, `rejected`, or `policy-excluded`, independently of
  whether the catalog expectation passed or mismatched.
- `ExceptionType`: actual exception runtime full type name, or null at EOF.
- `LineNumber`, `LinePosition`, `SourceUri`: direct `XmlException` properties;
  null for EOF or a non-XML exception. Zero coordinates and empty source URIs
  remain exactly as supplied; nothing is inferred from diagnostic text.

The whole immutable observation is cached with status, reason and input hash by
catalog ordinal and reused coherently across supported rows. Unexecuted results
and harness failures carry null, never invented acceptance/rejection/location.
No new message parsing or normalization is introduced; existing policy attribution
and all old oracles remain unchanged. The existing private `Evaluate` signature
and tuple return, and the internal decoded evaluator APIs, are retained.

Strict comparison retains schema version 1 and raw-Reason-sensitive `Agreement`.
Status/location comparison requires both opt-in markers, the structured fields and
actual pinned archive binding through the canonical-overlay/catalog-member
authentication. Missing/invalid fields or archive authentication fail validation
without a comparison report. All existing input, schema, catalog, profile, selection, status, count,
runtime/component and provenance checks remain; structured outcomes are additionally
checked against expectation/status and cached-row coherence.

Status/location comparison first validates the exact supported original-byte
policies and equal ordered case rows, then independently calls `index.bind_archive`
before awarding any agreement. Each executed observation must join the returned
real binding on exact `(profile, ordinal, ID, input SHA-256)`, not merely find its
hash somewhere in the snapshot. Equal report provenance assertions alone are
insufficient. Both reports are bound independently and their validated snapshots,
profiles and ordered case identities must agree.

Comparison retains exact `Status`, `ExecutionStatus`, `CoverageStatus` and
`CoverageReason` comparisons and compares the entire structured observation exactly,
including outcome, exception type and unmodified source URI. A rejection can agree
only with positive integer line/position and an observed string SourceUri, or an
actual null SourceUri for that exact archive-bound, base-less original-byte
XML10-ed5/NS10-ed3 processing profile. The admitted candidate and explicit native
Stream factories supply no base URI. This narrow exception addresses the retained
950 null-source rejected observation pairs; it does not authorize a decoded-text,
unknown or unbound profile. Null, empty string and nonempty string remain distinct;
no URI is fabricated from a catalog or archive member, and no report or producer
schema is changed. Unknown, zero or absent rejection coordinates, missing/wrong
binding identities, attempted indeterminate outcomes and harness failures (including
before input hashing) cannot earn agreement: insufficient evidence makes
`Agreement=false` even if both sides lack the same evidence. Archive/identity
validation failures instead fail the test before output. Unexecuted records require exact raw Reason
correspondence and are excluded from outcome agreement counts. Policy agreement
requires exact raw Reason equality and is reported separately from EOF acceptance
and syntax rejection, not as syntax success.

Schema version 2 adds `Equivalence`, `ExecutedObservationCount`,
`NotExecutedObservationCount`, `OutcomeAgreementCounts`,
`EqualExpectationMismatchCount`, and `RawReasonDifferenceCount`/
`RawReasonDifferences`. Counts are recommendation-row observations, not unique
physical executions. Raw Reason differences retain both complete original strings
in profile/ordinal order, separately from `Differences`. Only comparable executed
structured EOF/rejection observations can agree despite different raw Reasons; all other
Reason differences remain in `Differences`. No message is parsed, scrubbed,
normalized or discarded.
Equal expectation failures remain failures in both original status histograms and
the explicit equal-mismatch count; agreement is never acceptance or certification.
Archive binding authenticates inputs, not the observations, source build or loaded
images. Equal coordinates prove only reported coordinate agreement on the same
original input under the admitted policies, not that the diagnostic identifies the
correct normative error or location. Identical exceptions can be identically wrong.
Existing bounded I/O, exclusive output creation and limitations still apply.

The current corpus suite now reuses the authenticated Fifth ordinary report and
executes the existing three-byte short-read profile. A distinct historical native
pair exercises the actual nonshipping native reader rather than a synthesized
negative control. `ProductionTransportAudit` validates both bounded original
matrices and their same-member input bindings, and emits both strict and
status/location comparison results with raw report hashes. Native expectation
failures and insufficient-location/raw-reason differences remain observations,
not public-profile acceptance. The C# audit also exercises actual selected
original reports with and without structured outcomes; strict metadata-only
comparison emits no authenticated archive binding and status/location requires
both authentication and explicit structured opt-ins.

For retained archived reports, supply the two absolute report paths to the
metadata audit without replaying either reader:

```sh
STX_XML_TEST_TRANSPORT_ORDINARY=/approved/ordinary.json \
STX_XML_TEST_TRANSPORT_CAPPED=/approved/capped.json \
  dotnet test tests/System.Text.Xml.Tests/System.Text.Xml.Tests.csproj \
  --filter FullyQualifiedName~ProductionTransportArchiveTests.Archived_production_transport_metadata
```

This verifies the reports' own unmarked/v1/v2 identity generation, same-member
original binding and both permitted comparison modes. It never authenticates
historical loaded binaries. `ProductionTransportContractTests` retains all 22
former metadata methods, including actual invalid binding before output and
exclusive creation controls. The standalone Python comparator and its selftests
were retired after independent actual and archived report parity; the old mocked
CLI preflight is not claimed as live-process acceptance. Its shared synthetic
matrix metadata fixture remains for the live rule-index API tests.

### Remaining actual E13 and encoding scope

The actual original E13 (`rmt-e3e-13`, `eduni/errata-3e/E13.xml`) remains an explicit
**unresolved complete-value policy exclusion** on the public production candidate,
not a silently skipped or accepted case. Its catalog TYPE is `invalid`: with the
internal PE reference and no standalone=yes, Entity Declared is a validity
constraint (VC), not a well-formedness constraint (WFC). Nonvalidating syntax
expectation therefore does not require rejection. That distinction does not supply
replacement text for undeclared `ent2` or authorize a serializer to lose content.
The retained private decoded E13 syntax observation is a distinct, byte-pinned,
application-observed unresolved-node exception described in the historical `E13` conformance triage note;
it does not establish public complete-value acceptance. Policy exclusion and any
equal expectation mismatch stay visible without acceptance credit; this comparator
change neither implements nor adjudicates E13 handling.

`hst-lhs-007` was previously masked by the catalog's wrong misc base path; the
explicit nine-case overlay made its UTF-8 BOM / iso-8859-1 declaration mismatch
runnable. Retain that historical mismatch and the old oracle, not a silent skip or
retroactive pass. Current public candidate byte-policy scope is strict UTF8/UTF16
BOM/declaration handling, not arbitrary encodings; explicit native observations
remain separately identified. Decoded TextReader observations cannot certify
original-byte encoding consistency and are not admitted here. Transport agreement
alone proves neither the correct encoding verdict for 007 nor broader encoding,
XML edition or complete-profile support.

Source only: this location fix adds no test authorship, CLI/parser execution, SDK,
build or behavioral verification and makes no claim that the retained 950 pairs
have passed the revised comparator. Fresh review and authorized execution remain
pending. Deferred coordinator gates: flag duplicates/order and engine/selection
admission; default schema/raw Reason/status/count/oracle regression;
EOF acceptance and expectation mismatch versus located rejection and policy; direct
exception fields including exact bound null/null URI agreement, null versus
empty/nonempty URI disagreement, zero/unknown/non-XML locations; unexecuted,
indeterminate and harness-null evidence; cross-row cache coherence; strict comparator
schema/exit regression; opt-ins/required-field failures; exact outcome/type/location
and URI differences; raw-Reason-only divergence; equal failures without acceptance;
missing/wrong archive and catalog/member/overlay authentication; binding before
credit and exact profile/ordinal/ID/hash joins (including a hash present under the
wrong member/identity); unchanged policy and unexecuted raw Reasons; bounded
exclusive output. Retain actual E13 policy exclusion/private-observation separation,
007 and strict UTF8/UTF16 scope in the coordinator's corpus assessment. Fresh
independent candidate review and authorized verification remain required.

## Pinned catalog authority

Inspected local inputs:
`/home/chase/Coding/CSharp/Personal/Libraries/System.Text.Xml/corpus/w3c-20130923/xmlconf/testcases.dtd`,
`xmlconf.xml`, and the component catalogs referenced there, notably
`eduni/xml-1.1/xml11.xml`, `eduni/errata-2e/errata2e.xml`,
`eduni/errata-4e/errata4e.xml`, and the Namespaces catalogs.
The pinned DTD, not directory names or descriptive `PROFILE` text, defines selection:

- `RECOMMENDATION` is a declared recommendation/provenance category. Its allowed
  values are `XML1.0`, `XML1.1`, `NS1.0`, `NS1.1`, `XML1.0-errata2e`,
  `XML1.0-errata3e`, `XML1.0-errata4e`, and `NS1.0-errata1e`.
  Its actual DTD default is `XML1.0`.
- `VERSION` lists **XML versions** to which the test applies. Absent means all
  versions; multiple XML-whitespace-separated tokens mean shared applicability.
  It is not inferred from `RECOMMENDATION`.
- `EDITION` lists **XML editions**, not Namespaces editions. Absent means all
  editions. The DTD says VERSION *should* have a single value when EDITION is
  present; actual catalog entries omit VERSION with `EDITION="1 2 3 4"`.
  Such cases are `unresolved` for matching recommendation-family rows, not
  applicable across versions. No VERSION is invented. Multiple VERSION values
  with EDITION are likewise unresolved: edition numbers need one explicit version.
- Other actual defaults used here are `ENTITIES="none"` and `NAMESPACE="yes"`.
  The attribute name is singular `NAMESPACE`; the prose's `NAMESPACES` spelling
  is not a second attribute. There are no ancestor VERSION/EDITION/RECOMMENDATION
  defaults. `TESTCASES`/`TESTSUITE` PROFILE descriptions are not inherited selectors.
  `xml:base` resolution belongs to the catalog loader, not this classifier.

Examples demonstrating why recommendation and version cannot be conflated:
`rmt-014`, `rmt-016`, and `rmt-019` declare `RECOMMENDATION="XML1.1"` but
`VERSION="1.0" EDITION="1 2 3 4"`; they target XML 1.0 editions 1–4, not XML 1.1.
`rmt-e2e-50` declares `XML1.0-errata2e` with `VERSION="1.1"`.
Errata labels are preserved provenance, not fabricated minimum-edition thresholds.
The suite's descriptive title still says Second Edition despite containing later
edition and XML 1.1 cases; it cannot supply a global edition default.

## Classification contract

`Classify(EditionProfile, XElement)` returns `(Status, Reason)` and never changes
catalog attributes. It accepts registry rows only (record equality includes URI
and status). Invalid element, unknown recommendation or unsupported selector tokens,
empty declared VERSION/EDITION, and invalid TYPE/ENTITIES/NAMESPACE yield
`harness-error`. VERSION tokens are `1.0`/`1.1`; EDITION tokens are `1`–`5`.
Required ID/URI/SECTIONS and catalog structure remain the loader's responsibility;
this helper does not replace catalog validation or path/resource checks.

Selection order after metadata validation:

1. Separate XML and Namespaces recommendation families. XML rows adjudicate XML
   recommendation cases, including XML errata; Namespaces rows adjudicate NS cases.
   Different family is `not-applicable`, not a parser result.
2. For XML rows, EDITION without exactly one VERSION is `unresolved` before
   edition intersection: there is no cross-version edition assumption. Otherwise
   intersect the selectors with the row. Absent selectors are shared only when
   EDITION does not require version attribution. RECOMMENDATION does not override VERSION.
3. For NS rows, match the declared NS recommendation version (including NS1.0
   errata), except the three verified shared NE13 cases below. Do **not** compare XML EDITION with the NS edition number or invent an
   XML/NS edition pairing. The catalog has no namespace-edition selector: cases
   are shared across the matching namespace recommendation's editions. Their XML
   VERSION/EDITION constraints remain independent execution constraints; an
   applicable result is conditional on a compatible XML processing configuration.
4. Under the existing namespace-aware, internal-DTD-only harness policy,
   `NAMESPACE="no"` and external ENTITIES declarations are `policy-excluded`.
   These are not normative non-applicability or successful parser rejections.
5. Remaining `TYPE="error"` cases are `optional`: the DTD does not require their
   reporting. Others are `applicable`. This includes unsupported registry rows.

A case excluded by a selector is `not-applicable` before processing policy is
considered. A policy-excluded optional case remains policy-excluded. Unknown
metadata is not silently dropped as an irrelevant case. Reasons distinguish these
outcomes; none is a behavioral pass. Actual runtime resource/quota rejections and
missing-input/path errors must be recorded by the execution layer, not inferred here.

### Exact shared namespace errata

The pinned archive `https://www.w3.org/XML/Test/xmlts20130923.zip` (SHA-256
`f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb`),
member `xmlconf/eduni/namespaces/errata-1e/errata1e.xml`, explicitly states:
“These tests are for the erratum to Namespaces in XML 1.0 and 1.1 first edition.
The erratum is the same for both 1.0 and 1.1.” Only `rmt-ns-e1.0-13a`,
`rmt-ns-e1.0-13b`, and `rmt-ns-e1.0-13c` are shared with NS1.1 rows.
The classifier requires the original `RECOMMENDATION=NS1.0-errata1e`,
`SECTIONS=NE13`, `TYPE=not-wf`, corresponding `URI=NE13a.xml`/`NE13b.xml`/
`NE13c.xml`, and absent VERSION/EDITION. It does not rewrite any attributes
or generalize all NS1.0 errata to NS1.1. Archive digest and member metadata
were independently read for this fix; source review is not execution evidence.

## Independent processing and evidence axes

Edition applicability does not choose validating versus nonvalidating processing,
DTD enablement, external entity access, namespace enablement, quotas, reader versus
writer coverage, canonical output or a backend. The present policy is
namespace-aware and nonvalidating with internal DTDs only and bounded resources.
A nonvalidating processor accepts well-formed `invalid` cases; a validating one
has a different expectation. External-entity-dependent negative cases cannot be
counted as passes merely because policy prevents reading their resources.
OUTPUT/OUTPUT3 and canonical comparison remain separate obligations.

For Namespaces rows especially, record the independently chosen XML version/edition
and verify its compatibility before execution; this registry supplies no default
pairing and does not authorize a cross-product claim. Shared cases do not establish
edition-specific rule coverage. Missing rules, unresolved oracle attribution,
unsupported profiles, skipped cases and absent execution evidence remain visible
limits, never inferred successes. Existing legacy selection and old oracles are
unchanged by this new helper; integration is a separate owned change.

## Outstanding full processor-class obligations (#4)

Current merged contract at `0b3501b4`: the identified ordinary positive work for the
admitted internal-only profile is complete. This is neither certification of either
edition nor closure of #4/#7. DTD admission, external-resource denial and finite
resource limits are unchanged. The following clause anchors refer to the dated
[Fourth Edition](https://www.w3.org/TR/2006/REC-xml-20060816/) and
[Fifth Edition](https://www.w3.org/TR/2008/REC-xml-20081126/) Recommendations.

| Obligation | Remaining scope |
|---|---|
| Full validating processing, §5.1 `#proc-types`, `#dt-validating`; §4.4.3 `#include-if-valid` | `ValidateInternalDtd` reports bounded internal-profile validity, not full validating processor status. The class requires processing the entire DTD and all referenced external parsed entities, and reporting declaration constraints and validity violations at the user's option. External retrieval remains denied; #259 requires a separate approved contract. |
| Full nonvalidating processing, §5.1 `#proc-types`, `#dt-use-mdecl`; §5.2 `#safe-behavior` | Well-formedness checking and actual declarations read for normalization, internal replacement and defaults have bounded evidence. Unread-PE continuation has distinct declaration-processing rules, including the standalone exception. Terminal policy refusal is not continuation or a pass. |
| Recognized but unread external parsed entities, §4.4.3 `#include-if-valid` | A nonvalidating processor may omit external replacement text but must notify the application when it recognizes and does not read the entity. Denial is not a qualified skip-and-notify implementation. |
| Conditional sections, §3.4 `#sec-condition-sect`, VC `#condsec-nesting` | INCLUDE/IGNORE, nesting, PE-derived keywords and Proper Conditional Section/PE Nesting remain excluded external grammar. Internal-subset prohibition does not establish external support. |
| Unresolved references and provenance, §4.1 `#wf-entdeclared`, `#vc-entdeclared`; §2.9 `#sec-rmd`, `#vc-check-rmd`; §§4.4–4.5 `#entproc`, `#inliteral`, `#as-PE`, `#intern-replacement` | Admitted internal first-binding and origin cases are bounded. Comprehensive within-PE/relayed provenance and unrestricted replacement contexts remain unqualified. Event evidence supplies neither replacement text nor complete values; complete-value refusal and incomplete validity remain visible. |
| Namespace-disabled processing, §2.3 `#sec-common-syn` | An unsupported processing axis, not a requirement for a namespace-disable switch. XML Name grammar and namespace-aware QName policy differ. `NAMESPACE="no"` corpus exclusions are not normative inapplicability or successful rejections. |
| Encoding and external contexts, §2.2 `#charsets`; §4.3.1 `#sec-TextDecl`; §4.3.3 `#charencoding` | Mandatory UTF-8/UTF-16 have finite original-byte evidence. Other encodings are optional (#249/#250); the document-byte options opt-in `AllowLatin1AndWindows1252` selects the fixed ISO-8859-1 and Windows-1252 codecs only. The admitted declaration names are `iso-8859-1`, `latin1`, `windows-1252`, `cp1252` (case-insensitive); default UTF-8/UTF-16 policy, token APIs, decoded text, writing and historical profiles are unchanged. Unsupported-encoding reporting is distinct from decoding; no arbitrary provider support is implied. External TextDecl, transport encoding context and Fifth's external replacement-leading-U+FEFF BOM requirement remain outside the admitted profile. TextReader supplies no original-byte evidence. |
| Complete normative evidence, §1.2 `#dt-fatal`; §5.1 `#proc-types` | Fourth's 122 and Fifth's 117 named productions/WFC/VC entries inventory rules, not all processor prose or proof. Representative validity dispositions, finite observations and structural invariants do not establish every combination, exhaustive fatal detection or full processor-class compliance. Preserve corpus/canonical mismatches and exclusions. |

`XmlDtdValidationResult` keeps validity, EOF and evidence completeness distinct;
`EntityUses` and `ElementContentWhitespace` have independent completeness flags.
`XmlDtdMetadata` is inert declaration and PI information, not resolved resources
or a validity verdict. These contracts do not relax any admission policy.

## Optional document-byte encodings — bounded qualification (#249 / #4)

The runtime-only `XmlSerializerOptions.AllowLatin1AndWindows1252` setting is
false by default, copied and frozen with operation options. Its finite admission
is `iso-8859-1`, `latin1`, `windows-1252` and `cp1252` (case-insensitive), using
fixed .NET codecs without global provider registration or another NuGet
package. It does not select XML 1.1, change the writer or UTF-8 token APIs,
re-decode a TextReader, permit arbitrary providers, retrieve external resources
or change quotas. This is source/observed behavior for the following exact
candidates, not general optional-encoding or processor-class certification.

### Actual local and hosted observations

- `01a43d8e70750b64133052bd44583f5141b8f438`, tree
  `8e3370f64d3d36d8887b7783f7d42899e8468d98`: eight positive codec rows (both
  editions, four names) and 40 public reader/event/stream/span/awaited scalar
  routes, with independent literal payload bytes and expected Unicode values,
  the actual option copy/freeze contract and borrowed ownership. Local full
  7,583 tests per configuration, separate clean builds; [PR301](https://github.com/ChaseDRedmon/System.Text.Xml/pull/301)
  integrated on `5c28a525` after [hosted verification](https://github.com/ChaseDRedmon/System.Text.Xml/actions/runs/47278054015).
  The preceding `08d99d8` regression remains red (7,582 pass and one failure
  per configuration: the existing frozen-options test lacked the new setter
  action). The correction tested the actual setter, not a reduced oracle.
- Matching local Release packages, a separate generated package-only consumer
  and three actual Linux-x64 profiles with SDK 10.0.300/runtime 10.0.8: **40
  JIT + 40 fulltrim + 40 NativeAOT** observations across the two codecs, both
  editions and four declaration names. The original JIT execution passed; its
  old revision-pinned metadata auditor failed with exit 2. A guard/message-only
  auditor correction reused the same JIT image without re-execution, then the
  first trimmed and AOT images executed successfully. Raw warning diagnostics
  were 0/14/28 (trim: IL2026×12, IL2104×2; AOT: additionally IL3050×12,
  IL3053×2). The JIT summary's one warning record was an empty line, not a
  diagnostic. These are finite warning-bearing observations, not a strict
  warning-clean or general AOT claim. The actual managed JIT static closure
  has 18 nodes/52 edges, the fixed CodePages framework dependency, no framework
  XML findings and exact packaged/app Core PE equality. The separate framework
  peer is XML-positive. Static metadata and disk hashes are not loaded-image
  or arbitrary dynamic-dependency authentication.
- `b2c90486c96f2923b4541db18859bf487b5ac2d3`, tree
  `c9087b74ffa3b76e2aa4b99c98794fbb1469ba3f`: four positive fixed CDATA default
  rows (both editions, canonical codec names), 24 ordinary/event/validation
  routes. Literal encoded characters and a tab normalize to `é ñ` or `“ €”`;
  explicit direct character references independently represent the same value.
  Default provenance, complete Valid/no diagnostic, EOF and borrowed ownership
  are checked. A genuine separate framework-only reader matched the same two
  positive wires in nonvalidating and DTD-validating modes (four observations,
  zero diagnostics); no framework edition-selector claim. It references
  framework XML directly, not the owned library; its graph is 52 nodes/259
  edges. No shipping changes or earlier owned-producer replay. Local full
  7,587 tests per configuration, separate clean builds; [PR302](https://github.com/ChaseDRedmon/System.Text.Xml/pull/302)
  integrated on `318f291` after [hosted verification](https://github.com/ChaseDRedmon/System.Text.Xml/actions/runs/47284321578).

The coordinator's retained evidence is identified below by root under
`/var/tmp/` and manifest SHA-256. These are historical local evidence references,
not published artifacts. All were independently reviewed in their stated scope.

| Evidence root | Members | Manifest SHA-256 |
|---|---:|---|
| `stx-optional-encoding-08d99d8-regression01` (red) | 42,210 | `ea97679d5e103e0343d87f50d7b0c8d9480f79ab539dc3daf733c02a34b79ce9` |
| `stx-optional-encoding-01a43d8-regression01` | 42,302 | `80491be292ff506b60ee2296cebb84a3020230dc4a7290d0f38e9a5e2d0f4c69` |
| `stx-optional-encoding-01a43d8-packages01` | 1,117 | `5f20dc9fe7816d016e741f0f5c84ff7afd58a845cab3e13c653557fcf91a298b` |
| `stx-optional-encoding-01a43d8-deployment01` (red wrapper) | 85 | `56339995c863711fd37e5adb181f439be530d062377c3db71d1f550f9063a61a` |
| `stx-optional-encoding-01a43d8-deployment02` | 2,012 | `a89583b89b7e102089e5ad7dbbafc39f7d8168dab818fbe31e6086d3a5006628` |
| `stx-optional-encoding-01a43d8-deployment-audit02` | 4 | `2e97b429ef0cc5ceca70275d75d8ff1431d4df80b6563cbe6e2842e202b33f8f` |
| `stx-codec-fixed-default-b2c9048-regression01` | 42,302 | `70cb3455c030de1440e932ceda4f54a8d956041b9415e798a60f8ee74c152a21` |
| `stx-codec-fixed-default-b2c9048-native01` | 57 | `452c21525449640bfdf3407273fdc5ca4b8b619c3b04e2ea4bf738dfe543812d` |

### Original-corpus selection and remaining scope

The authenticated original ZIP `f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb`
and historical strict default Fourth/Fifth reports at `453d668` select all
`TYPE=valid`, `ENTITIES=none`, applicable XML 1.0 namespace-aware records with
actual accepted-to-EOF results. Their report SHA-256s are
`105b9713a81f382c9a6c2cf391abfcc0ff996f1eb1dc735c43a290e48ac0b9a2`
and `2a27f314e8254c0bbc684e8ae9a2f42fa30f0c927ffe995c303f5c7f4bfb002f`.
The new metadata observation hashes the exact 587 selected unique members and
inspects at most 1,024 initial bytes for declaration labels; no test document
is parsed. Fourth is a subset of Fifth, so the 869 historical profile records
are not 869 different files.

| Prefix / encoding declaration label | Fourth | Fifth |
|---|---:|---:|
| ASCII-compatible / absent | 258 | 563 |
| ASCII-compatible / UTF-8 | 20 | 20 |
| UTF-16LE BOM / absent | 3 | 3 |
| UTF-8 BOM / absent | 1 | 1 |
| **Total** | **282** | **587** |

No optional codec label occurs in this finite admitted positive population.
Other original cases and policy-excluded contexts are unassessed; this is not
corpus-wide absence, a new parser result or a claim that optional codec
originals passed. The three-member evidence at
`/var/tmp/stx-optional-original-selection01` has manifest SHA-256
`2dfe3966c5993694a7b0387e4d183cd0afff2e03475c1e779e2d3a91160ee83c`
and `observations.json` SHA-256
`be000408e8e9b0551bcbb40343cbac9992823e130539354d5000e76353b28d23`.

Follow-up qualification under #249 (`OptionalByteEncodingQualificationTests`)
now covers the four admitted case-insensitive declaration names (`iso-8859-1`,
`latin1`, `windows-1252`, `cp1252`) across public reader, event, serializer,
async enumerable and internal-DTD validation routes; declaration/BOM/signature
consistency and unsupported-alias boundaries (`AllowLatin1AndWindows1252 = false`
and `true`); full 256-byte XML 1.0 §2.2 character legality and Windows-1252
`0x80`–`0x9F` (including `0x81`/`0x8D`/`0x8F`/`0x90`/`0x9D`) differential
parity against `System.Xml.XmlReader`; 1-byte/3-byte split declarations,
multi-chunk buffering (>4 KiB), exact fault locations and terminal diagnostic
stability; Fourth vs Fifth Edition name/version rules; non-seekable borrowed
stream ownership; and unchanged default UTF-8/UTF-16 policy. Other/custom
encodings (#250), external-context processor requirements (#259) and the
unrestricted processor classes above remain open.
The historical XML 1.1/Namespaces 1.1 checklist item is separate: the public
options and factories select only XML 1.0 Fourth/Fifth with Namespaces 1.0 Third
Edition, the internal XML 1.1 research profile is finite, and the owned writer
uses XML 1.0. A distinct public XML 1.1 edition/API contract and matching reader,
writer and conformance qualification are still required; no reinterpretation
of a Fifth Edition declaration or complete XML 1.1 support is implied.

## Bounded all-applicable behavior (#147)

Source change atop `aa3e8b4a783d540a1e6cf09bcfc8f2fdfcefc3d2`:

```text
--edition-matrix <manifest> <new-report.json> --engine production --all-applicable
--edition-matrix <manifest> <new-report.json> --engine experimental --all-applicable
```

The explicit flag is mutually exclusive with the existing 1–32 `--case` IDs.
Omitting both engine and selection remains inventory-only. Exactly one engine is
selected per invocation: production uses the actual production Stream reader;
experimental feeds the actual `Utf8XmlReader` UTF8 chunks, not a System.Xml
substitute. Neither changes the serializer backend.

All twelve rows and every catalog ordinal/ID/attribute record remain in the
report. `CoverageStatus`/`CoverageReason` retain classifier disposition even when
`Status`/`Reason` contain behavior, missing-file, duplicate-ID or URI errors.
Only XML10-ed5 and NS10-ed3 may execute, under the existing independent XML10
Fifth / NS10 Third semantics and legacy selector. Historical/unsupported rows
stay inventory-only (`not-evaluated` for requested applicable entries); no
historical semantics are simulated. Other coverage categories remain visible.
One invocation caches behavior by case ordinal under its single engine and
implemented semantics; distinct IDs sharing a URI retain distinct expectations.
No case is parsed again for another row with identical semantics.

Limits are finite, not wall-clock guarantees: 4 MiB per snapshot file, 64 MiB
aggregate retained input/metadata, 1 MiB catalog attribute text, 10,000 catalog
cases and executions, 64 MiB serialized report. Each execution reserves 16 MiB
of character allowance against a global 167,772,160,000-character allowance.
This permits all 2,585 corpus cases without an artificial 32-ID selection cap.
Production retains its 16 MiB document/1 MiB entity-character and depth-1024
quotas. Experimental retains depth 64, 256 attributes, 1,024 name characters,
1,048,576 token scalars/tokens and 16 MiB output characters, with an explicit
4 MiB document-byte ceiling. Snapshot limits fail as harness errors; global
reservation exhaustion records `not-evaluated` and makes the exit nonzero.
Parser quota/unsupported-policy results remain `policy-excluded` with their
specific reason, never negative-case passes. Aggregate input exhaustion remains
visible for subsequent uncached inputs; existing cached results are reusable.

Duplicate IDs, invalid metadata, missing inputs and malformed/unsafe URIs remain
errors, including on otherwise irrelevant rows. Mismatches/errors exit nonzero;
input/report failure exits 2. Reports use exclusive creation. Syntax expectations
are nonvalidating: well-formed `invalid` cases expect acceptance. No validity,
canonical-output, rejection-diagnostic, edition-certification or adoption claim.
The historical 1,398/320/867 oracle is unchanged and is not a matrix oracle.

Acceptance still requires coordinator-authorized compilation, full pinned-corpus
runs for both engines, exact 2,585 identities/attributes and all-row coverage
comparison, duplicate/metadata/URI and budget-exhaustion controls, old-oracle
regression and fresh independent review. This source handoff runs no SDK or tests;
corpus budget suitability is not yet execution evidence.

## Retained historical catalog identity (#147)

Opt in with `--baseline-report <file>` on `--edition-matrix`. Only these two
named retained artifacts are admitted (SHA-256 over exact bytes):

| Artifact | Bytes | SHA-256 |
|---|---:|---|
| conformance-next-raw.json | 1098131 | e9067604d2eb6277c66ec725108ec2a9c863a6f773271b408756bfc190094ee6 |
| conformance-next-overlay.json | 1097749 | 0054ebf2fd13167a980611c8646d4b26a88a611d5b1d4ca0c9247d0f37953beb |

Inspected 2026-11-26 in the original local `artifacts/` directory under
`/home/chase/Coding/CSharp/Personal/Libraries/System.Text.Xml`. Filesystem mtimes
were 2026-11-02 19:29:52 UTC; neither report contains a run timestamp or source
commit. Both declare .NET 10.0.8 and the XML10 Fifth / NS10 Third nonvalidating,
internal-DTD profile. These pins identify the bytes retained now, not a signature,
proof of original execution, or retroactive chain-of-custody authentication.

[Tracked step-2 summary](evidence/conformance-step2-summary.json) corroborates
2,585 cases, raw counts 1390 pass/319 fail/867 not-run/9 harness-error and overlay
counts 1398 pass/320 fail/867 not-run (zero harness-error). The entire overlay
correction and nine ordered IDs also match. The earlier
initial historical conformance summary (`conformance-summary.json`) is a different stage, not
this oracle. The tracked suite source is
[xmlts20130923.zip](https://www.w3.org/XML/Test/xmlts20130923.zip); the retained
report's absolute Manifest path is metadata only, never an instruction to read it.

The comparator reads at most 4 MiB once, charges aggregate snapshot bytes, hashes
and parses the same private bytes, and rejects every other digest. Thus all report
metadata, including profile, outcome Status/Detail, and conditional overlay fields,
is pinned exactly, not merely accepted by shape. It compares every ordered ID and
the complete effective TEST attribute dictionaries (including DTD defaults) from
the current parsed catalog; additions, removals and value drift fail closed.
Raw requires no overlay; corrected requires the exact correction and ordered IDs,
with its manifest digest matching consumed manifest bytes. No old parser is rerun.

Without opt-in, baseline count reporting is unchanged and identity stays false.
On success `Baseline.IdentityVerified` is true and `HistoricalIdentity` reports
the retained digest/name, profile/runtime, historical counts, ordered-ID and
effective-attribute verification. It explicitly leaves `PhysicalBaseUrisVerified`
and `SyntaxResultsCompared` false. With no baseline, `HistoricalIdentity` is null;
input/digest/scenario/identity failures exit 2 before report creation.
Case identity does not establish inherited physical base URIs, case input bytes,
whole-tree identity, or agreement with new syntax results. Archive snapshot
verification remains a separate, consumed-files-only claim. Fresh independent
review and coordinator-authorized behavioral tests remain required; this addition
has not run an SDK/build/test gate.

## Historical observation transition ledger (#147)

The existing `--baseline-report` option additionally writes
`Baseline.TransitionLedger` (schema version 1); there is no second tracker or
execution mode. Without that option the ledger is null. The retained byte pin,
ordered IDs, complete effective attributes and exact raw/overlay scenario must
all verify before the ledger is constructed. Existing fields and exit thresholds
are unchanged. `HistoricalIdentity.SyntaxResultsCompared` remains false: it is
not an assertion of byte-identical historical syntax comparison.

Each historical case appears exactly once, in retained catalog order. An NS
RECOMMENDATION maps to NS10-ed3; every XML RECOMMENDATION maps to XML10-ed5,
including XML/NS 1.1 cases that the current target excludes. This selects the
appropriate target family, not evidence of support for another version. The
2,585 entries partition into 2,526 XML and 59 namespace targets, not twelve
copies of each historical outcome. Each entry retains the historical status and
detail, expected TYPE, current status/reason, execution and coverage dispositions,
original coverage adjudication (where present), and current input hash.

Current categories distinguish pass, mismatch, policy-excluded, indeterminate,
harness-error, matrix-excluded and not-executed. A harness error before input
hashing has execution status `not-run`; one after hashing has execution status
`indeterminate`. Both belong to the `harness-error` histogram bucket, but only
the hashed observation counts as attempted. No matching statuses are labeled agreement;
in particular matrix exclusions, optionality, unresolved metadata, selection
skips and inventory-only cases never become agreement or passes. Entry reasons
retain the concrete parser, coverage or nonexecution explanation. A sorted
histogram partitions entries by target, historical status and current category;
its counts sum to Total. CurrentAttempted + CurrentNotExecuted also equals Total.

HistoricalAttempted counts retained pass + fail, not harness errors. For the raw
artifact, 1,390 pass + 319 fail = 1,709 attempted, plus 867 not-run and 9 harness
errors = 2,585. For overlay, 1,398 pass + 320 fail = 1,718 attempted, plus 867
not-run = 2,585, with zero harness errors. These are historical observations,
not requirements that current counts match. `RetainedReport` embeds all original
metadata/results without following any embedded path; the original report hash
remains in HistoricalIdentity. Historical input byte identity stays unknown even
when a current consumed-input hash exists. Neither equivalent outcomes, old
execution authentication, physical base identity, full corpus identity nor
certification follows from this ledger.

Ordering is deterministic for identical inputs; historical input retains its
pinned order and histogram keys use ordinal sorting. The existing 4 MiB baseline
input and 64 MiB total report bounds remain enforced; output uses exclusive
creation only after successful bounded serialization. Source-only handoff:
pinned artifact hashes/counts and family partition were checked with Python;
no SDK, build, test or engine execution was performed. Coordinator gates must
cover both scenarios, inventory and selected/all-applicable runs, histogram and
attempt reconciliation, wrong scenario/ID/attribute rejection, old-field/oracle
regressions, and unchanged limits before execution acceptance.

## Archive-bound consumed snapshot provenance (#147)

`--edition-matrix ... --archive <xmlts20130923.zip>` now requires the pinned
SHA-256 above before constructing a ZIP reader. The archive is read once into a
private buffer (64 MiB maximum); hashing and ZIP reads use that same buffer.
Nothing is extracted, and the archive path is never reopened for verification.
The ZIP layout is checked for duplicate exact member names, unsafe paths,
non-regular entries and file/directory conflicts, with at most 100,000 members
and 256 MiB aggregate declared expanded bytes. Selected decompression is bounded
by each retained snapshot length and an EOF check.

Before report creation, every file actually retained by `MatrixSnapshot` is
compared byte-for-byte with the exact ordinal archive member
`xmlconf/<path relative to the manifest directory>`. This covers the original
manifest, all catalog entities read by its resolver, and each case actually
read for execution. It uses the original cached bytes, not a second local read.
Missing members, changed bytes/lengths, malformed ZIPs and layout/bounds failures
are fatal input errors (exit 2); they do not reclassify parser behavior.

`Provenance.SelectedSnapshotVerified` is true only after that comparison;
`SelectedSnapshot` reports scope, exact member names, per-member byte lengths
and SHA-256, verified file/byte counts, archive member count and bounds.
Without `--archive`, this field is false and the selected snapshot metadata is
null. `ExtractedCorpusVerified` remains false. Baseline `IdentityVerified` is
independent and remains false unless the opt-in comparison below succeeds.
Inventory-only runs authenticate catalog inputs, not unread test cases. External
case resources not consumed by the existing engine are not authenticated either.
The overlay JSON is an intentionally excluded local control (reported separately
as `AppliedOverlay`), not a pinned archive input. This does not establish the
entire extracted tree, historical identity, certification or broader engine scope.

Coordinator gate controls (not executed in this source handoff): unchanged pinned
archive and catalog with selected/all-applicable cases must report exact consumed
member hashes/counts; changing a catalog entity or selected case must exit 2 even
if parsing would otherwise succeed. Missing members, wrong archive digest,
truncated/oversized archives and unsafe/duplicate layouts must fail closed.
An unselected case mutation must not be presented as verified: it is outside the
reported consumed scope. Overlay changes remain separately attributed, and old
behavior/status and historical oracle regressions must remain unchanged.

## Separate decoded engine (#4 / #7 / #147)

Source addition at `f1726be161fc4f221986fff43c319da803c758df`:

```text
--edition-matrix <manifest> <new-report.json> --engine decoded --all-applicable
--edition-matrix <manifest> <new-report.json> --engine decoded --case <exact-id>
```

`decoded` is the experimental `CandidateXmlReader` Stream constructor, not the
production reader or the existing experimental UTF8 token engine. Both existing
engine names and implementations remain unchanged. The input is the original
bounded snapshot byte array, including any BOM and encoding declaration, wrapped
in a read-only MemoryStream. No decoding/re-encoding, normalization, reconstruction
or System.Xml substitute is used by this engine. The candidate owns decoding.
The report identifies the reader, original-byte transport, detected encoding in
each executed result reason (or `undetermined`), input hash and explicit budgets.

The existing applicability, legacy selector, two executable rows, ordinal cache,
input/report limits and execution reservations are unchanged. Decoded processing
is nonvalidating, namespace-aware, internal-DTD-enabled with no resolver: 16 MiB
document characters, 1 MiB entity characters, element/entity/content-model depths
64 and a 4096-character parser buffer. Reads continue to EOF, including trailing
content. Content and attribute-value navigation both inspect unresolved entity
references; their presence, or a ParserFailure carrying unresolved-reference
metadata, normally yields `unverified`, never normative acceptance or rejection.
The missing-binding exception below applies to failures. At successful EOF, the exact `E13` original (historical conformance triage note) is eligible for XML 1.0 syntax-only acceptance only if the application actually observed its single unresolved `ent2` content node and the required internal-subset facts. If the node is missing, the result stays `unverified`. Neither path supplies replacement text or establishes validity.

`MalformedDocument`, `MalformedSubset`, `TruncatedToken`, `RecursiveEntity` and `InvalidEncoding` are syntax rejections after the unresolved-reference checks. `EntityBoundaryMismatch` additionally requires saved general-entity provenance, a positive invocation ID and positive source coordinates; otherwise it is `unverified`. Quota, external
resource, prohibited DTD, unsupported encoding/profile, navigation/capacity and
unknown future codes are `policy-excluded`, not negative-case passes. An otherwise
unclassified XmlException is `unverified`. Decoded exception detail is capped at
2048 characters plus the short transport/encoding prefix. The existing bounded
report remains authoritative. `unverified` does not by itself make the exit
nonzero; it must be inspected separately from pass counts.

No SDK/build/test was run for this source addition. Coordinator gates must cover
original UTF8/UTF16 BOM and declaration bytes, unsupported and malformed encodings,
trailing malformed content, positive and negative syntax, every quota/policy code,
and unresolved references in content and attribute values (including later errors).
Run the pinned corpus and old-engine regression independently; this source change
is not execution approval, certification, backend adoption or XML 1.1 support.

## Decoded missing-binding attribution (#148)

Only `MalformedSubset` with an attached missing-reference occurrence can establish
this rejection: no earlier unresolved observation, no PE-reference history at the
occurrence, neither occurrence nor expansion in a PE, a positively known absent
external subset, and Content, AttributeValue or direct AttributeDefault context. IDs,
messages and final DTD history are not attribution evidence. The nine direct
cases are those three contexts with standalone absent, `no`, or `yes`.

XML §4.1 Entity Declared makes missing bindings a WFC in a document without an
external subset or PE references (and separately for standalone=yes). Attribute
default references additionally require the entity declaration to precede the
reference. That direct declaration-order WFC supports the default rejection even
before subset completion; it does not pretend later PE history was known then.
The parser failure records nullable throw-site evidence of whether it is inside a
general entity replacement; unknown evidence fails closed. The original unresolved
occurrence record and returned events are unchanged. Indirect
attribute defaults remain unverified even without PE history so far: §4.1's VC
explicitly includes indirect references, while the declaration-order WFC's direct
wording does not establish that rejection before final history is available.
After-publication content/attribute attribution is unchanged.
EntityValue bypass, deferred/final-history inferences, PE-origin/expansion and
unknown evidence remain outside this exception, including unresolved E13 cases.
The rule intentionally does not broaden standalone=yes attribution through PE
history. A normative rejection passes not-wf cases and fails valid/invalid cases;
nonvalidating processing does not turn invalid into an expected rejection.

`CandidateXmlReader.HasExternalSubset` is a header fact independent of published
`Dtd`: initially false for no DOCTYPE, unknown while reading its header, true
when an external identifier is encountered, and false after the header proves
only `[` or `>` follows. Thus a direct default failure before Dtd publication
has actual no-external-subset evidence, not an inference from null Dtd. External
identifiers still trigger the same resource denial. No parser acceptance changes.

Dedicated `DecodedMissingBindingAttributionTests.cs` specifies nine positives,
PE-history and bypass negatives, declaration-order controls, each missing-evidence
guard and external denial. Source-only: no SDK/build/test execution; fresh review,
corpus/E13 comparison and unchanged old-oracle regression remain coordinator gates.

## Exact authenticated historical attribution (#147 / #149)

```text
--edition-matrix <manifest> <new-report.json> --archive <xmlts20130923.zip> --authenticated-historical-editions
```

This explicit corpus-specific option requires the pinned archive above. There is
no general historical mode. Without the flag, classifier defaults are unchanged.
The original TEST attributes (including absent VERSION) are never rewritten.
Before adjudication, the retained catalog/DTD/entity bytes and cited IBM/XMLTEST
README bytes are compared with that archive. The final consumed-snapshot check
still runs before exclusive report creation. Missing provenance fails with exit 2.

The [W3C release page](https://www.w3.org/XML/Test/) explains that the 2008
releases added EDITION for XML 1.0 Fifth Edition changes, distinguishing older
cases with `EDITION="1 2 3 4"` from new `EDITION="5"` cases. The pinned archive's
`xmlconf/ibm/ibm_oasis_readme.txt` identifies its tests as based on XML 1.0;
`xmlconf/xmltest/readme.html` identifies XML Test Cases version 1998-11-18.
These are corpus provenance, not a universal inference from RECOMMENDATION,
the suite title, or absent VERSION. The live release page is explanatory evidence,
not an archive member or a cryptographically authenticated historical web page.

The exact exception is frozen to 309 cases: two XMLTEST and 307 IBM P85–P89
cases with absent VERSION and EDITION exactly `1 2 3 4`. Candidate selection alone
is insufficient: the complete cohort must match SHA-256
`14e0293032c394d0a9da3d8efa8db8c3e5b46b14cab4793f92f8daa2e1cc9d93`.
The digest representation is explicitly defined: sort cases by ordinal ID; for
each case emit its root-to-TEST element count, then each element's expanded XName,
attribute count, and all effective attributes sorted ordinally by expanded XName.
Emit names and values as UTF-8 without BOM, prefixed by signed 32-bit big-endian
byte lengths; counts use the same 32-bit encoding. No separators, trailing data,
or Unicode normalization are added. XML names use LINQ expanded-name notation
(`{namespace-uri}local-name`, or the unqualified local name). DTD defaults are
included. Thus missing/added IDs, attribute changes, and ancestor-path ambiguity
fail closed, as do globally duplicate TEST IDs. The digest was independently
computed from the pinned archive using Python Expat with external entities and
DTD defaults enabled, not from an unverified local extraction.

For those exact cases only, classification uses a private copy with VERSION 1.0.
This designates applicability to XML 1.0 editions 1–4 and excludes XML 1.0 Fifth
and both XML 1.1 rows. Namespace rows remain a different family. Existing policy
and TYPE=error optionality filters are retained. `OriginalCoverageStatus` and
`OriginalCoverageReason` preserve the prior disposition on every adjudicated
result (XML rows were unresolved); top-level `HistoricalEditionAdjudication`
records the cohort digest, count, rationale, and applicability-only scope.
Historical rows remain inventory-only, with no selectable historical semantics.
Unavailable historical processing is never an execution or pass; input hashes
remain null. Existing goldens, policy, optional filters and syntax oracles are
not replaced or mutated.

Source-only checks: independent archive digest/cohort reconstruction and diff
whitespace checks. No SDK or behavioral test was run. Coordinator gates must
exercise opt-in versus default, missing/wrong archive and README, cohort ID,
metadata and ancestor drift, duplicate IDs, preserved policy/optional outcomes,
all twelve original/adjudicated coverage rows, and unchanged old oracles. Fresh
independent source review and authorized execution remain required.

## Offline hosted CI smoke (#147)

The manual workflow runs `CorpusEditionAuditTests` as part of the C# regression.
Run the same check locally after staging the pinned original fixture and building:

```sh
dotnet test tests/System.Text.Xml.Tests/System.Text.Xml.Tests.csproj -c Release --no-build \
  --filter FullyQualifiedName~CorpusEditionAuditTests
```

It invokes the existing edition matrix directly in the test process, retaining
both reports under a fresh `CorpusRepository.ReportRoot/edition-matrix-ci-*` directory.
Two bounded invocations (inventory and seven selected production IDs) retain the
existing matrix budgets. They are now governed by the surrounding test run rather
than a separate 120-second subprocess timeout. Selection
uses fixed IDs: `valid-sa-001`, `not-wf-sa-001`, the three
`rmt-ns-e1.0-13a/b/c` NE13 negatives, `not-wf-sa-140` (unresolved), and
`not-wf-sa-081` (declared external, policy-excluded). Expected coverage and
execution dispositions are fixed independently of actual results. Exactly two
XML10-ed5 and three NS10-ed3 results must execute and pass; all other results
remain unexecuted. Every row retains all 2,585 ordered identities and effective
TEST attributes and must match the independent historical SHA-256 pin
`378392b2f3210b545c266c0f45321b945713aaaa721fd8d4f94573b805979da8`.
The pin was computed independently from retained raw/overlay reports as
`hashlib.sha256(json.dumps([{'Id': x['Id'], 'Attributes': x['Attributes']} for x in results], sort_keys=True, separators=(',', ':')).encode()).hexdigest()`.
No local catalog resolver or result-driven representative selection is used.
Exit status or aggregate counts alone are never acceptance.

The current fetcher validates and retains the pinned ZIP. This smoke deliberately
omits the archive argument and therefore explicitly verifies **local catalog scope**,
not archive-bound consumed bytes. The historical pin verifies ordered IDs and
effective attributes only; it does not authenticate physical input bytes.
Execution hashes describe local consumed bytes. No historical report is needed
on hosted runners, and the CLI's own baseline identity and archive-verification
flags remain false. Archive verification and the authenticated historical adjudication mode remain separate
checks requiring the retained archive; this smoke does not claim those gates,
all-applicable engine parity, unresolved-reference behavior, or certification.

## Selected internal-DTD validity probe (source only)

```text
--edition-matrix <manifest> <new-report.json> --engine production --archive <xmlts20130923.zip> --case <exact-id> --probe-internal-dtd-validity
```

This single-use opt-in requires 1–32 unique explicit IDs, all applicable to
XML10-ed5 with TYPE valid/invalid and ENTITIES none. Namespace-only cases and
external-entity profiles are ineligible. Every ID must qualify before any probe.
Baseline, historical, all-applicable, optional-encoding and other engine feature
switches are forbidden. The consumed manifest SHA-256 must be
`a10d3fc409fc0de5ea1758d2e4fe6efcbc51df6d1942c80f299dbbe085b2fd52`.
An overlay is optional; if supplied, only the existing misc base correction
(`eduni/namespaces/misc/` to `eduni/misc/`) with its exact nine ordered IDs is
allowed. Arbitrary redirects are rejected.

The existing independent nonvalidating syntax executions, row verdicts, counts
and evidence remain intact. Selected original bytes and hashes are retained at
the syntax execution point, not reopened. All consumed snapshot bytes, including
those originals and catalog entities, must match the pinned archive before any
validating reader runs. A missing, excluded or failed independent XML10-ed5 syntax
pass prevents that case's probe and makes the command non-successful.

`InternalDtdValidityProbe` is a separate supplementary report of
`InternalDtdValidity.Observe(id, expected, input, sha256)` results. It reserves one
additional execution and 16 Mi characters of work per selected case, separately
from syntax work. Top-level `Executions` counts syntax and validity attempts, not unused
reservations. `NotRunObservations` counts selected validity probes skipped before validation;
these also count toward `FailedObservations` and do not release reserved work.
The method is bounded namespace-aware System.Xml internal-DTD validation on the
unchanged bytes, with external retrieval denied; it does not establish complete
validity support, historical behavior or certification. Failed or unrun probe
observations affect exit success, never syntax verdicts. Reports distinguish
this supplementary evidence from recommendation-row syntax counts.

This is source authorship only; no CLI, SDK, test or build execution is claimed.
Fresh independent review and coordinator-authorized verification remain required.

## Token XML 1.0 VersionNum opt-in (source only)

```text
--edition-matrix <manifest> <new-report.json> --engine experimental --case x-rmt-008b --token-xml10-version-numbers
--edition-matrix <manifest> <new-report.json> --engine experimental --all-applicable --token-xml10-version-numbers
```

The edition-matrix CLI reserves tokens beginning with `--` for options, not operands. Use `./--name` (or an absolute path) for a filename beginning with `--`.

`--token-xml10-version-numbers` is a single-use boolean option requiring explicit
`--engine experimental` and behavioral selection (`--case` or `--all-applicable`).
Duplicate use, inventory, missing/wrong engine, and any XML 1.1 feature flag are
input errors before report creation. It passes `allowXml10VersionNumbers: true`
to the actual lexical, namespace-aware `Utf8XmlReader`, admitting VersionNum
`1.[0-9]+` under XML 1.0 Fifth Edition §2.8 without enabling XML 1.1 semantics.
Original snapshot bytes are neither rewritten nor re-encoded. DTD prohibition,
UTF8 transport/encoding restrictions, namespaces, chunking and quotas are unchanged.
Policy failures remain `policy-excluded`, never syntax passes. No expectation or
case-ID special handling is added; production and decoded calls are unchanged.

Opted-in reports use Transport `UTF8 byte chunks (4096); XML10 VersionNum opt-in`
and ProcessingAxes.Transport `utf8-only-4096-byte-chunks+xml10-version-numbers`.
Absent the flag, all legacy values and the report schema remain unchanged.

For the coordinator-authorized comparison, retain the existing original
`x-rmt-008b` evidence (its declaration is `1.7`), and use four fresh report paths
with the same manifest, original case bytes and provenance options: production,
experimental without the flag, experimental with the flag, and decoded. Select
`--case x-rmt-008b` in each; do not edit the fixture to remove its DTD or change
its declaration. Compare consumed input hashes, coverage, execution status,
reason, engine identity and both transport fields, not just counts or exits.
These are four engine/profile combinations, not four distinct engine names.
The token opt-in does not remove the original's DTD: expected DTD policy exclusion
must remain exclusion, not be claimed as successful VersionNum syntax coverage.
Retain any earlier version-policy rejection in the default token profile and the
native production version rejection as distinct observations; decoded has its own
internal-DTD/VersionNum behavior, which must be observed rather than inferred from
the token flag. A separate DTD-free VersionNum witness is needed to demonstrate
acceptance; the original alone cannot establish it. Preserve the original E13,
missing-binding, historical and old-engine oracles and evidence unchanged.

This is source authorship only. No comparison, test, SDK/build or engine execution
was performed for this addition; fresh independent review and authorized gates
remain pending. No conformance or execution-readiness claim follows.

## Production short-read transport opt-in (source only)

```text
--edition-matrix <manifest> <new-report.json> --engine production --archive <pinned-archive.zip> --case <exact-id> --production-short-read
--edition-matrix <manifest> <new-report.json> --production-short-read --archive <pinned-archive.zip> --all-applicable --engine production
```

`--production-short-read` is a single-use boolean option. It requires production
behavior, the pinned `--archive`, and either 1–32 unique `--case` IDs or
`--all-applicable`. Inventory, other engines, both probes,
`--authenticated-historical-editions` and `--baseline-report` are incompatible.
The legacy transition ledger is not comparable to this transport profile.
Option order does not affect admission. Invalid combinations and duplicate flags
are rejected before archive/corpus access or report creation; archive pin and
consumed-snapshot verification still apply to admitted invocations.

Only the production input wrapper changes: retained original bytes are supplied
through the existing nonseekable `ShortReadStream(input, 3)`, capped at three bytes
per read, instead of the default read-only MemoryStream. BOM and declaration bytes
are preserved. The production reader factory, options, full EOF loop, status and
policy mapping, row counts, ordinal cache, resolver denial and all budgets remain
unchanged. This is not incremental corpus loading or asynchronous I/O.

Selected reports identify Transport as
`Original-byte nonseekable Stream (maximum 3 bytes/read)` and
ProcessingAxes.Transport as
`original-byte-nonseekable-stream-max-3-bytes-per-read-bom-and-declaration`.
Limitations explicitly restrict these to transport observations without an
equivalence or performance claim. Without the flag, existing report fields and
values remain unchanged. No complete profile or broader conformance follows.

Source authorship only: no SDK, test, harness or engine execution was performed.
Fresh independent review and coordinator-authorized verification remain pending.

## Public production decoded TextReader opt-in (#4 / #7 / #148, source only)

```text
--edition-matrix <manifest> <new-report.json> --engine production --archive <pinned-archive.zip> --case <exact-id> --production-decoded-text-reader
```

This separate single-use flag requires production, the pinned archive, and 1–32
unique explicit IDs. It rejects inventory, `--all-applicable`, short-read, both
probes, baseline/historical comparison and other engine feature switches before
input access. Existing applicability/legacy selection and inventory-only rows
remain unchanged: selecting an excluded or unresolved case does not execute it.
There is no whole-matrix decoded production mode.

At the existing execution point, exact retained original bytes are decoded once
with `UTF8Encoding(false, true)` and supplied through `StringReader` to the actual
public `XmlSerializerOptions.CreateReader(TextReader)` with `AllowDtd=false`.
No fixture is synthesized, stripped or reconstructed. Decoding is fixed UTF8,
not XML encoding detection: no BOM stripping (a UTF8 BOM remains U+FEFF), no
UTF16/32 detection, no declaration-based codec switching and no normalization.
A declaration cannot change this decoding. Invalid UTF8 is `policy-excluded`
with actual DecoderFallbackException evidence, never an XML rejection/pass.
Successful fixed UTF8 decoding does not establish original transport equivalence:
a UTF8 BOM becomes U+FEFF, UTF16/32 ASCII bytes can decode to NUL-containing text,
and a non-UTF8 declaration does not select its codec. Thus **no selected decoded
execution is scored against original catalog TYPE**, even if decoding or parsing
succeeds. There is no expected matching or stream encoding conformance credit.

The public facade's DTD-prohibited Core decoded parser, not the native System.Xml
byte parser or experimental decoded Stream route, consumes through EOF. DTD
prohibition and known quotas use existing `Selection.PolicyReason` classification:
`policy-excluded`, not a successful negative syntax case. Actual accepted-to-EOF
and rejected decoded executions are `unverified` with ExecutionStatus
`indeterminate`, never TYPE-based pass/fail. The existing status classification,
ordinal cache and structured outcomes are reused. Structured evidence is
automatically enabled for this route; an explicit single
`--production-structured-outcomes` is also allowed. ProductionEvaluation.Outcome
retains the actual `accepted-to-eof`, `rejected` or `policy-excluded` observation.
Reason retains the actual parser exception message or EOF observation, and
exception types and coordinates remain intact, not inferred from IDs or rewritten.
Decoding failures remain policy exclusions, not XML syntax rejections.

The report uses distinct top-level and ProcessingAxes transport labels and
`Dtd=prohibited-public-decoded-text-reader`. Opt-in-only `ProductionDecodedPolicy`
records the public factory, fixed decoding, `AllowDtd=false`, no encoding credit
and bounded selected-only scope. Component identity retains observed assembly
metadata/hashes but labels Core `production-public-decoded-reader` and System.Xml
`System.Xml-support-not-production-parser`; these are not authenticated loaded
images. Limits are 4 MiB original bytes, 16 MiB document characters, 1 MiB entity
characters, element depth 1024, entity/content-model depths 64 and buffer 4096.
Existing snapshot/report/global work bounds, pinned archive verification and
original byte hashes remain in force. This explicit opt-in returns **exit 1 for
report-only/nonacceptance**, including accepted decoded observations, exclusions
and no executions; **exit 2 for errors**, including reported harness errors.
It never returns exit 0 or claims whole-matrix acceptance. Default byte-production,
token and decoded engines, exit thresholds and serialized schemas remain unchanged
when this flag is absent.

For the historical native profile, `ProductionTransportAudit` admits
only `Stream` versus original-byte short-read, `Dtd=internal-allowed` and their
exact processing axes. The default candidate has its own exact byte profile above. Both strict and status/location modes therefore reject this
route as invalid/uncomparable rather than claiming equivalence. The
routing update also admits exact candidate byte pairs, never this observer.
Admitting decoded-versus-byte
comparison would require a separately authorized change to the audit with an
explicit different-policy contract; this source addition does not authorize it.

Source authorship only: no synthetic fixtures, tests, build, harness/runtime or
network execution. Fresh independent source review and coordinator-authorized
qualification remain required: fixed UTF8/BOM/declaration behavior (including
UTF16/32 NUL-containing decoded text and non-UTF8 declarations), invalid UTF8,
positive/negative EOF observations across valid/invalid/not-wf catalog TYPEs
without any pass/fail scoring, retained raw Outcome/Reason and exception locations,
DTD/quota exclusions, report-only exit 1 (including no executions) versus error
exit 2, incompatible CLI combinations, archive/member identity, exact component
roles, comparator refusal and unchanged default schemas, exits and old oracles.
This is ordinary bounded conformance observation tooling, not certification,
backend adoption, broader encoding support or execution/readiness approval.

## Selected public-candidate diagnostics (#4 / #7 / #148, source only)

```text
--diagnostics <manifest> <new-report.json> --case <exact-original-id> [--overlay <local-json> | --canonical-overlay] --public-candidate [--transport-parity]
```

`--public-candidate` is a single-use additive observation flag. Existing selected
IDs, manifest/attribute/path/byte pins, overlay requirements, bounded snapshots,
report creation and original-byte oracles are unchanged. No original is rewritten.
The historical `production-secure` Stream and decoded TextReader controls now
explicitly set `UseNativeReader=true`; experimental, token/span/sequence/feed-split
controls retain their exact old paths and predicates. Without the flag, the old
mode, schema, statuses and 0/1/2 exit contract are unchanged.

With the flag, Mode is `selected-original-diagnostics-with-public-candidate` and
each result adds `PublicCandidate`, separate from historical `Observations` and
`TransportParity`. Its ordinary observation uses the actual public
`XmlSerializerOptions.CreateReader(Stream)` default `UseNativeReader=false`,
`AllowDtd=true`, strict UTF8/UTF16 bytes, bounded internal DTDs, denied external
resolution, element depth 64, 16 Mi document characters and 1 Mi expanded entity
characters (Core entity/content-model depths remain independently 64). It reads
the same authenticated original byte array to EOF, not decoded/re-encoded input.
There is no fallback to System.Xml and no broader encoding or DTD parity claim.

`Observation` retains actual `Outcome` (`accepted-to-eof`, `rejected`,
`policy-excluded`, or `harness-error`), `PolicyReason`, nullable `Category` and
`DiagnosticBasis`, plus `Error`. Error recursively retains actual runtime type,
HResult, unmodified Message, direct XmlException Line/Column/SourceUri and Cause.
Thus the normalized outer XmlException and private cause type/message/coordinates
remain distinguishable. No Core-private code, entity ID or boundary discriminator
is accessed, reconstructed or copied from experimental observations or expected
categories. Zero coordinates and empty URIs are retained as supplied.

Policy classification uses the existing `Selection.PolicyReason` first, including
strict encoding exclusions, unresolved values/context, bounded standalone/PE DTD
exclusions and quotas. Exposed unresolved EntityReference nodes are also policy
exclusions, never EOF acceptance. Unsupported families #249/#250 and unresolved
DTD policy do not earn syntax credit. Unknown diagnostics remain unclassified.
A category is recorded only for a finite exact owned rule message, either raw or
its standard XmlException rendering with the actual coordinates. No prefix or
expected-ID matching establishes a category. Generic byte-decoder failures and
parsed-entity boundary failures retain raw evidence but no category where the
public evidence does not establish the required rule distinction.

`--transport-parity` additionally observes the public candidate on the unchanged
bytes through nonseekable 1-byte and 7-byte capped streams, retaining caps, actual
read calls/bytes and complete observations. `MatchesOutcomeLocation` compares
actual outcomes/policy reasons and exception/cause types, HResults and locations,
**independently of wording**; `MatchesWording` separately compares exact messages
through the cause chain. Neither compares to historical native/experimental
observations or treats the oracle byte span as a parser coordinate.

`Gate` is explicitly `report-only-*`: it distinguishes actual policy exclusions,
noncorroborating outcomes, missing rule evidence, wrong categories, finite rule
corroboration and transport outcome/location mismatch. `MissingEvidence` always
retains the independent-review/runtime qualification requirement, and identifies
missing rule or capped-transport evidence and policy noncredit as applicable.
These additions do not alter historical success predicates or exits, **even when
opted in**: exit 0 is not public-candidate acceptance. Inspect the separate gate
and evidence; no supported parity or readiness follows from a historical pass.

Source authorship only. No tests, build, runtime, network or corpus qualification
was run. Fresh independent exact-diff review and coordinator-authorized default
schema/oracle/exit controls, public normalized diagnostics, policy exclusions and
independent wording-versus-outcome/location transport checks remain required.

## Explicit canonical diagnostics overlay (S-overlay-fix, source only)

`--diagnostics` additionally accepts the standalone, single-use
`--canonical-overlay` flag, with no path argument. It is independent of
`--public-candidate` and `--transport-parity`. It is mutually exclusive with
`--overlay <local-json>` in either order; duplicate overlay options and unknown
arguments are rejected before any catalog read. Without either option, raw
catalog behavior is unchanged.

The flag reads only the embedded resource
`XmlConformance.overlays.w3c-20130923-paths.json`, built from the existing tracked
`tools/XmlConformance/overlays/w3c-20130923-paths.json`: exactly **359 bytes**,
SHA-256 `c541968b9b80dbc2619cfc2daf6bb550b0d0fecfe7e11d9db136fe25f97df53f`.
It charges the existing aggregate snapshot budget, reads exactly that length,
requires EOF and verifies the hash before JSON parsing. Missing, truncated,
extended or changed resource bytes fail closed, with no external-file fallback.
The same existing overlay metadata validation and in-memory application then
check the manifest, reason, relative directories, unique catalog target and
root-confined destination. No corpus files are copied or rewritten.

This adds no path trust: legacy `--overlay` still uses the identical bounded,
root-confined snapshot read and does not admit a repository-external control
path. Resolver, link, ownership and path policies remain unchanged. Existing
`Overlay`/`OverlaySha256` report fields, raw statuses, exits and limits are
unchanged; no additional report fields are introduced.

Required coordinator fixture follow-through (not authored or executed here):
cover canonical overlay diagnostics for the original `hst-lhs-007` and
`hst-lhs-008` bytes; exact overlay metadata/hash and unchanged report shape;
no-option raw behavior and root-local legacy-overlay equivalence; duplicate
canonical/legacy options, both mixed orders and a path after the standalone flag
rejected before catalog reads; missing/truncated/extended/wrong-hash resources
failing before JSON parsing; aggregate snapshot accounting; and unchanged
root/path/link confinement, limits, old statuses and historical oracles. Fresh
independent exact-candidate review and coordinator-authorized regression/build
remain required. Source only: no tests, fixtures, build, tool runtime, network or
exploit reproduction were performed; this is not execution/readiness approval.

## Ordinary candidate rule-index admission (S-rule-index-fix, source only)

Authored against `8cda060b92a40435e0b9886f61fdc2a4fa90aea1`. The inspected
`/var/tmp/stx-p3-final-8cda060-corpus01/ordinary.json` has exact-byte SHA-256
`f344b03cc3af0823ba6943603c5b2614065a690d45be4b51b550b47cab0edacb`.
It is an edition-matrix report, not the two-positional-argument runner's schema.
This pin identifies the inspected report only; it does not authenticate its run.

The former Python index admitted the full `all-applicable` public candidate
ordinary original-byte Stream profile described above, requiring the report's
explicit `ProductionStructuredOutcomes=true`. Short-read/capped, decoded,
selected-ID, inventory, mixed-policy/role/axis and supplementary-probe profiles
are not admitted by this branch. Exact policy, processing axes, source, manifest,
budgets, twelve ordered profiles and all 2,585 ordered ordinals/IDs/effective
attribute dictionaries are checked. Only XML10-ed5 and NS10-ed3 may have hashed
executions; shared ordinal observations must agree.

The C# `RuleIndexMetadataAudit.Build` and trusted local file audit require the real
pinned archive for this candidate branch, preserving the former API/CLI's report
shape and binding expectations. Before returning an index or creating
an output file, the existing archive/catalog helper binds each non-null input
to its exact catalog-selected member/hash/length and selected-snapshot record,
with only the existing nine-case overlay. Every supplied selected-snapshot
member is additionally matched to archive bytes, including the pinned manifest;
counts, byte totals and bounds are checked. Report-supplied filesystem paths
are never opened. This binds supplied records, not proof that a process consumed
them, unread resources, the whole extracted tree or historical input identity.
Static registry, curated mapping, companion and opt-in OUTPUT assertions remain
unchanged; no original fixture or historical oracle is migrated.

Candidate-only additive output retains the actual `ProductionPolicy`,
`ProductionStructuredOutcomes`, `Baseline` and per-case raw `ProductionEvaluation`
(including null `SourceUri`), plus mandatory `ArchiveBinding` and its supplied
snapshot records. Historical `IdentityVerified=false`, null `HistoricalIdentity`
and null `TransitionLedger` remain unchanged, not promoted to verified identity.
Structured outcome/status/TYPE/hash and exception type/location consistency are
checked without inferring evidence from messages: EOF has no exception; rejection
scores only nonvalidating syntax; policy exclusions never earn syntax or validity
credit. These are supplied observations, not authenticated execution or provenance.
The old native ordinary branch retains its prior historical-identity requirement,
schema/output and optional archive binding; native observations are not relabeled.

The subsequent C# corpus migration independently verifies current ordinary and
genuine archived complete index reports, the old legacy assertion-only branch,
three synthetic observations with real original member binding, and metadata and
actual file refusal controls in `RuleIndexValidationContractTests` and
`RuleIndexFileContractTests`. The old standalone Python index and smoke launcher
were retired after actual CLI and independent semantic parity. The local test
lane is not an arbitrary-file CLI or process supervisor; no historical execution,
source/binary authentication, certification or conformance claim follows.

## Source handoff evidence

On 2026-11-26, all twelve dated W3C URLs returned HTTP 200 and their document titles
were inspected (the 1998 document required Latin-1 decoding rather than UTF-8).
Pinned DTD and catalog metadata were inspected directly. No SDK, build, test or
processor run was performed for this source handoff. Compilation, integration,
behavioral classification checks and fresh independent review remain coordinator gates.

## Async byte admission

For [#611](https://github.com/ChaseDRedmon/System.Text.Xml/issues/611) the public
document byte profile applies to owned synchronous reads and asynchronous
`Stream` and `PipeReader` reads, including generated contexts and explicit
metadata. It follows the physical signatures in [XML 1.0 Appendix F](https://www.w3.org/TR/xml/#sec-guessing)
and the encoding rules in [section 4.3.3](https://www.w3.org/TR/xml/#charencoding).
The accepted names are deliberately a subset of the
[IANA registry](https://www.iana.org/assignments/character-sets/character-sets.xhtml).

|Input|Declaration names, case-insensitive|
|---|---|
|Default UTF-8, with or without BOM|Omit or use `UTF-8`|
|UTF-16 with BOM|Omit or use `UTF-16` or a matching endian-specific name|
|BOM-less UTF-16 with an initial encoded `<?xml`|Require `UTF-16LE` or `UTF-16BE` matching the byte order|
|No BOM, `AllowLatin1AndWindows1252 = true`|Declare `ISO-8859-1`, `latin1`, `windows-1252` or `cp1252` to select that decoder|
|UTF-32, unusual UCS-4 orders and EBCDIC signatures|Unsupported|

The public UTF-8 token reader accepts only `UTF-8`. The former acceptance of
`utf8` without the hyphen in a declaration has been removed. `US-ASCII` and
`ascii` declarations remain outside the public byte profile even for an
ASCII-only document. HTTP MIME labels have their own policy. `charset=utf8`
selects the ordinary UTF-8 path with its declaration checks. Explicit
`charset=us-ascii` and `charset=ascii` select strict ASCII transport decoding.
Already decoded characters do not trigger another code-page selection.

Streaming object reads and pipes select a strict decoder before binding.
The optional code pages require a real declaration at the beginning.
The original markup stays intact for validation and quota accounting.
A single-byte decoder can pass an ASCII block through directly. Otherwise
pooled byte and character blocks convert input to UTF-8 incrementally. The
adapter does not close the input. Default UTF-8 stays on the original path.
The incremental decoder has fixed staging space. The parser can retain an
incomplete token or declaration. Union replay, resulting strings and the
destination graph remain separately sized. The existing scalar stream and
scalar enumeration reader already supports the same optional code pages.

See `MemoryBackedStreamsTests.Encoding.cs` and `ByteDeclarationProfileTests.cs`
for split input, physical order, declaration grammar, decoder failure,
cancellation, ownership, option and transport coverage.
