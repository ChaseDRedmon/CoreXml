# Finite original-name report verifier

## Namespace-copy public reader profile (#7 / #9 / #148)

```text
XmlConformance --namespace-copy <absolute-corpus-xmlconf-root> <new-report.json> [--public-reader] [--stream-output [--sync-token-reread]]
```

Without `--public-reader`, the existing `namespace-copy-v1` schema, omitted
optional fields and exit semantics are preserved. Its source Stream,
nonseekable short-read Stream and strictly decoded TextReader factories, baseline
output reread and optional stream-output reread select the nonshipping
`HistoricalNativeReaderFactory`: these remain genuine native controls despite
the changed public default. The independent async/sync token rereads remain token controls.

The standalone `--public-reader` option needs no other flag. It selects
`namespace-copy-public-v1` with `Profile="public-default-reader"`, and can precede
the existing stream-output/sync-token-reread sequence. Unknown, repeated, valued,
reordered or otherwise combined options are refused with exit 2. Public source
and both output rereads use fresh actual default public factory options, without
setting `UseNativeReader`, using the same limits, DTD policy and rejecting
resolver policy. There is no native retry, fallback, tree load or source-byte
substitution. TextReader uses strict UTF-8 decoding, not stream-decoder evidence.

Both profiles authenticate the same catalog and ten original length/SHA-256
pins before parsing. The source-only internal subsets for 047/048 remain omitted
from the root projection; output DTDs remain prohibited. Every source and output
must independently match the unchanged ordered namespace event oracle through
EOF, including lexical/expanded names, declarations, scope lookups, attributes,
whitespace and normalized empty-element ends. Writer byte counters and optional
async/sync token sequences, expanded names, terminal null, preamble and read-byte
counters retain their exact expectations. Any required mismatch still exits 1;
validation/I/O refusals exit 2 and success exits 0. Existing destinations are
never overwritten.

The former offline Python verifier is replaced by the in-process
`NamespaceCopyCorpusAudit`, the namespace-copy facts in `CorpusRoundTripTests`,
and `NamespaceCopyAuditContractTests`. The tests bind the approved original ZIP
and extracted fixture explicitly. They require the explicitly requested
schema/profile, not a profile
inferred from outcomes. Public reports require the exact top-level, row, route,
stream and token-record shape for the selected options; historical v1 rejects a
public `Profile` claim and retains its existing oracle rules. Public verification
reuses the same independently resolved original/wire event checks and counters,
not source/output agreement alone. It authenticates retained data consistency,
not producer execution or provenance. Public results earn no native-control or
tree credit; they do not add writer coverage beyond these same ten originals.

The C# tests retain all historical v1 cases and mutation checks, cover all six
profile/option combinations, exact public shapes, cross-schema rejection,
unmarked/marked archived metadata, bounded reads and actual producer argument
refusals. The retired Python CLI's report/`--archive`/`--corpus` argument syntax
is no longer an executable test interface. Raw current reports and private
refusal evidence are retained; archived metadata copies do not assert current
file hashes. This remains finite conformance regression work, not backend
readiness or XML certification.

## Current public-name evidence

```text
XmlConformance --name-event-roundtrip <original.zip> <pins.json> <new-report.json> --public-name-evidence
```

This single standalone positional flag selects `name-event-roundtrip-public-v1`.
Combinations, repeated/valued flags and existing output destinations are refused.
Use only the designated pinned archive; no new corpus copy is required. All 313
original IDs, member hashes, pin/archive hashes, the frozen Python lexical oracle,
raw experimental source/output events, witnesses and experimental output bytes
retain their original identities and checks. No historical report is rewritten.

The public default now admits mapped names. This mode adds current observations;
it does not manufacture historical constructor rejection or call a default
candidate reader native. In this schema:

- `DependencyPaths.ProductionReader` and `ProductionTextReader` use the actual
  default public factories (`UseNativeReader=false`) on authenticated originals.
  Both must accept, retain the literal root identity and reach document EOF.
  The text path strictly decodes UTF-8; it is not stream-decoder evidence.
- `DomViaProductionReader`/`LinqViaProductionReader` feed fresh public-default
  root subtrees to the actual framework `XmlDocument`/`XDocument` loaders.
  `ViaCandidateReader` paths instead use the raw experimental reader. Each tree
  acceptance requires subtree EOF, actual root identity and source EOF. Rejection
  is a pipeline observation, not proof of parser-only or tree-only rejection.
  LINQ preserves expanded names, not lexical prefixes. DTD/prolog trees and full
  document fidelity are not claimed.
- Nested `DependencyPaths.NativeControls` repeats the route shape with explicit
  `UseNativeReader=true` for the public factories, preserving true native
  parser/DOM/LINQ controls. Its `ViaCandidateReader` fields still mean raw
  experimental-reader pipelines, not native parser passes. These duplicated
  independent routes are labeled by their reader, not inferred from outcomes.
- `MetadataPaths` and `RootMetadata` require actual accepted public constructors
  and exact member/root expanded identities. The root object constructor alone
  is not typed deserialization. `ScalarRoundtrip` separately serializes a typed
  string using the actual observed root identity. `MemberRoundtrip` separately
  uses real getter/setter members on a neutral `probe` object. Both must inspect
  the fresh bounded sentinel wire through EOF and independently deserialize to
  the exact sentinel. The scalar inspector rejects extra attributes, elements
  and text. New `WireBase64` retains canonical actual bytes (including partial
  writes on failure); length/hash and existing failure evidence remain intact.
- `ProductionOutputReread` and `ProductionOutputTextReader` independently consume
  the exact completed experimental output, with DTDs prohibited, using fresh
  public-default readers. Both must match the full ordered source projection
  through EOF. `NativeOutputReread` separately observes that same output using
  explicit `UseNativeReader=true`; actual native rejection never earns public
  success. No original-byte substitution or renamed-name projection is used.
- Ordered distinct `NativeNameControls` execute actual `XmlConvert.VerifyName`
  and actual `System.Xml.XmlWriter` PI/element/attribute writes, with bounded
  output and real exception types/details. Public metadata is never used as a
  native negative control. Native-compatible names remain positive controls. The
  frozen inventory contains no QName/prefix, namespace-binding or attribute-name
  witnesses; these convenience-overload controls do not qualify those broader
  name forms. Keep their separate native and namespace corpus controls.

Exit 1 includes any baseline failure, missing/error evidence, public literal or
output rejection, metadata rejection or unmatched typed scalar/member roundtrip.
Tree and native parser rejections remain observations, never public pass credit;
native name controls must agree with each other. The verifier independently binds
those name controls to the frozen finite name oracle. Its current-schema branch
also requires all public matches, exact opt-in fields/routes, literal scalar/member
wire bytes, hashes, sentinel identities, ordered events and terminal EOF. Historical
schemas retain their previous verifier rules, including genuine observed constructor
rejections where present; successful current construction is not relabeled rejection.

`NameEventCorpusAuditTests` now runs the public profile in-process in the corpus
suite. `tools/XmlConformance/rules/original-name-events.json` freezes the independent
five-template lexical oracle's exact ordered source identities, name/event and
witness records, wire lengths/SHA-256 and native capture boundaries. The audit
checks the pinned archive and all original bytes before execution, exact output
payload identities, literal typed sentinel wires, live historical component-file
hashes and all owned/native routes. This preserves native rejections as
observations only. The same suite now executes all twelve remaining producer
schemas in-process and checks their exact opt-in fields, historical native routes,
root/member/scalar identity and shipping-writer completion evidence. The frozen
oracle includes independent shipping wire lengths, hashes and capture boundaries
separate from the direct-copy baseline (two original cases have different wires).
`NameEventAuditContractTests` retains the former fifteen metadata tests and all
five source-only wire self-test samples. Its finite string projection also checks
every authenticated original's baseline wire identity. Optional archived report
verification checks unmarked, v1-marked and v2-marked routing metadata without
asserting current component-file identity or historical execution.

Legacy dependency and output-reread modes now explicitly select native readers to
preserve their native control meaning despite the changed public default. Historical
metadata modes still invoke the actual constructors and report actual outcomes.
New fields are omitted outside this mode. The historical sections below describe
source-era boundaries; their verifier limitations are superseded by the independent
C# audit of all thirteen exact schemas and the archived metadata contracts.
The separate Python verifier and its selftests have been retired after independent
actual report and metadata parity. Scope is finite
literal public reader admission, explicit metadata/sentinel roundtrips and output
reread separation; no original-document typed binding, broader generator adoption,
DOM fidelity, async transport, backend readiness or XML certification is claimed.

## Optional dependency-path observations (v2, source only)

The existing command accepts exactly three positional paths, optionally followed
by the single trailing flag `--dependency-paths`:

```text
XmlConformance --name-event-roundtrip <original.zip> <pins.json> <new-report.json> [--dependency-paths]
```

Unknown, repeated, misplaced or valued options, missing/extra arguments, empty
paths and option-like positional paths are refused with exit 2 before reading
inputs or creating output. Use a relative `./` prefix for filenames beginning
with `-`. Existing destinations remain refused with exclusive creation.

Without the flag, the schema remains `name-event-roundtrip-v1`, with the original
fields and status semantics; null `DependencyPaths` is omitted. With the flag,
the explicit schema is `name-event-roundtrip-v2`. Every one of the 313 rows adds
`DependencyPaths`, the report returned by `NameDependencyPaths.Observe(byte[]
original)`. All archive/member identities and size bounds are authenticated
before any observation. The helper receives the same pinned original byte array
used by the writer experiment, never `OutputBase64` or projected output, and is
called even for rows whose projection subsequently fails.

The helper owns three independent observations: direct production reader,
`System.Xml.XmlDocument` loaded over the production reader's root subtree, and
`System.Xml.XmlDocument` loaded over the candidate reader's root subtree. Each reader starts with the original document; only the bounded source reader sees the DTD. The DOM does not reparse the internal subset or load prolog nodes. Subtree EOF and a DOM root are required before the source reader checks the remainder through document EOF. A recognized native policy message is weaker attribution than a structured candidate error code. Their outcomes are
not additional writer passes. Existing `Status`, witnesses, event equality and
wire evidence retain their original meanings. A helper's observation must not
be used to infer why a native parser or DOM rejected an input. Acceptance does
not prove DOM fidelity or faithful full-document roundtripping.

A `harness-error` classification on any of the three routes forces overall exit 1 even when every writer row passes. A name or exception message is not a status. Acceptance on a route requires an observed document root and EOF; missing evidence cannot establish acceptance. Archive and report-file refusals continue to use exit 2.

This is implementation source, not executed evidence.
The unchanged v1 Python verifier below intentionally rejects v2. A distinct v2
verifier and matching execution/review belong to the coordinator-authorized
final gate; no SDK, test, build or CI run is implied here. These finite paths do
not establish backend adoption, production readiness or XML certification.

## Optional LINQ dependency paths (v3, source only)

The only additional accepted form appends `--linq-paths` after `--dependency-paths`:

```text
XmlConformance --name-event-roundtrip <original.zip> <pins.json> <new-report.json> --dependency-paths --linq-paths
```

This selects `name-event-roundtrip-v3`. Every row must contain both
`DependencyPaths.LinqViaProductionReader` and `DependencyPaths.LinqViaCandidateReader`;
missing routes or any new `harness-error` force exit 1. Rejections remain observational
and earn no writer pass credit. Without `--linq-paths`, v1/v2 fields, omission and
status semantics remain unchanged; the two LINQ properties are omitted in v2.

Each additional route opens a fresh reader over the authenticated original bytes,
using the same source-reader limits, external-resource denial and policy/error
classification as the existing routes. After `MoveToContent` verifies a depth-zero
Element, `XDocument.Load(subtree, LoadOptions.PreserveWhitespace)` receives only
that root subtree, never a DocumentType or its internal subset. Acceptance requires
subtree EOF, a nonnull XElement root and full source EOF after the subtree.
Failures retain stage attribution, including `load-root-subtree-linq-pipeline`.
LINQ root observations contain the expanded `LocalName` and `NamespaceUri` only:
`Name` and `Prefix` are null, not reconstructed lexical QNames or inferred prefixes.

This adds no whole-document fidelity claim, backend promotion or executed evidence.
The existing v1 verifier does not validate v3; matching verification and independent
review remain coordinator-owned. No SDK, tests, build or harness execution is implied.

## Optional original TextReader dependency path (v4, source only)

```text
XmlConformance --name-event-roundtrip <original.zip> <pins.json> <new-report.json> --dependency-paths --text-reader
```

Only this exact positional pair selects `name-event-roundtrip-v4`. It is distinct
from `--production-output-reread --text-reader` (completed writer output) and
mutually exclusive with `--linq-paths` and other modes. Reordered, repeated,
valued or combined flags are refused with exit 2 before I/O. Legacy schemas,
fields and semantics are unchanged; `ProductionTextReader` is omitted there.

Every row retains all three v2 routes and adds
`DependencyPaths.ProductionTextReader`: strict `UTF8Encoding(false, true)`
decoding of the authenticated original bytes, followed by a fresh public
`XmlSerializerOptions.CreateReader(TextReader)` over a StringReader. Static
inventory of the pinned archive and all 313 member hashes confirmed 313/313
strict UTF-8 inputs, no leading BOM and no `<?xml` anywhere (thus no XMLDecl).
No BOM stripping, encoding guessing or declaration rewriting is performed.
Decoder failures are hard `harness-error` observations at `decode-original-utf8`,
not XML rejections or stream encoding credit.

The new direct route shares the stream route's DTD-enabled options, rejecting
resolver, 1 MiB document/entity character limits and depth 128. It uses the same
direct root observation, document EOF requirement, policy classification and
partial root/EOF/error capture. There are no TextReader DOM or LINQ routes.

Missing evidence, harness errors or unequal direct stream/TextReader
classifications force exit 1. Paired `accepted` requires both EOF values true
and exact nonnull Root equality (Name, LocalName, Prefix, NamespaceUri).
Paired `policy-excluded` requires equal nonnull policy reasons. Paired
`rejected` remains observational: exception causes, locations and partial roots
need not match and earn no pass credit. All existing dependency-route and
baseline failures continue to force exit 1 independently.

This is source authorship plus static input inventory, not executed C# evidence.
The v1 verifier does not validate v4. Matching verification and fresh independent
review remain coordinator-owned; no SDK, tests or build were run.

## Optional metadata-member paths (source only)

A separate single trailing flag selects `name-event-roundtrip-metadata-v1`:

```text
XmlConformance --name-event-roundtrip <original.zip> <pins.json> <new-report.json> --metadata-paths
```

It is mutually exclusive with both dependency flags. Repeated, valued or misplaced
flags are refused with exit 2 before input/output access. Without this option,
v1/v2/v3 JSON fields and semantics remain unchanged; `MetadataPaths` is omitted.

After the authenticated candidate source reaches EOF, and before writer copy,
each row probes the actual public
`XmlPropertyInfo(localName, typeof(string), static _ => null, null, kind, namespaceUri)`
constructor once per distinct `(kind, localName, namespace URI)` in first-observed
source order. Only element and attribute events participate. PI, end and text
events and explicit XMLNS attributes are skipped. The root is an **element-member
probe**, not root metadata. No lexical witness, getter invocation or object value
is invented; metadata observations do not add to `ObservedLocations`.

`MetadataPaths` is an ordered array containing `Kind`, `LocalName`, `NamespaceUri`,
`Classification`, `ExceptionType` and `Detail`. `accepted` requires the returned
member's actual Name, Kind and NamespaceUri to match. `XmlException` and exact
`ArgumentException` rejections are distinguished as `xml-exception-rejection` and
`argument-exception-rejection`; exception messages are capped at 512 characters.
Unexpected non-OOM exceptions or identity mismatches are `harness-error` and force exit 1.
Out-of-memory failures propagate rather than becoming metadata observations.
Missing or empty opt-in evidence also forces exit 1. Partial source observations
receive no metadata credit: the property remains absent if source EOF was not
reached. Completed metadata observations survive subsequent writer/copy failures.
Acceptance and rejection earn no writer pass credit and do not alter writer status.

This is constructor-only source work, not serialization or generator adoption,
root-contract validation, executed evidence or backend readiness. No tests, SDK
or harness run is implied; matching verification and independent review remain
coordinator-owned. The existing v1 verifier does not validate this schema.

## Optional root metadata (source only)

The only additional metadata form appends `--root-metadata` after `--metadata-paths`:

```text
XmlConformance --name-event-roundtrip <original.zip> <pins.json> <new-report.json> --metadata-paths --root-metadata
```

This selects `name-event-roundtrip-metadata-v2`. Lone, repeated, reordered,
valued or dependency-combined root flags are refused with exit 2 before I/O.
All previous CLI forms and report shapes, including metadata-v1, stay unchanged;
`RootMetadata` is omitted without the new flag.

After authenticated candidate source EOF and before copying, exactly one
observed `element` event at depth zero is required. Its expanded identity is
passed to the actual public constructor
`new XmlTypeInfo(typeof(object), localName, null, Array.Empty<XmlPropertyInfo>(), namespaceUri)`.
There is no activation. `accepted` requires the returned `Type` to equal
`typeof(object)` and actual `RootName.Name` and `RootName.Namespace` to match
exactly. This observation is separate from the root's existing element-member
probe, name witnesses and writer outcomes.

Each row's `RootMetadata` contains `InputLocalName`, `InputNamespaceUri`,
`ObservedLocalName`, `ObservedNamespaceUri`, `Classification`, `ExceptionType`
and `Detail`. Observed identity comes from the constructed metadata, not from
expected-name guesses; constructor failures leave it null. `XmlException` and
exact ordinary `ArgumentException` use `xml-exception-rejection` and
`argument-exception-rejection`. Unexpected non-OOM exceptions and identity
mismatches use `harness-error`; exception detail is capped at 512 characters.
OOM propagates. Missing/duplicate source roots fail the row; missing required
root evidence or `harness-error` forces exit 1. Partial source observation does
not earn a probe. Completed root evidence survives handled later copy failures.
Neither constructor acceptance nor rejection earns writer pass credit.

This is constructor-only source work, not serialization, options, reflection or
generator validation, backend readiness or executed evidence. Matching verification
and fresh independent review remain coordinator-owned; no SDK, tests or harness
execution is implied. The existing v1 verifier does not validate this schema.

## Optional explicit-metadata scalar roundtrip (source only)

The only new accepted form is the strict trailing sequence:

```text
XmlConformance --name-event-roundtrip <original.zip> <pins.json> <new-report.json> --metadata-paths --root-metadata --scalar-roundtrip
```

This selects `name-event-roundtrip-scalar-v1`. Lone, reordered, repeated, valued
or otherwise combined scalar flags are refused with exit 2 before I/O. All old
forms, baseline statuses, witnesses and observations remain unchanged.
`ScalarRoundtrip` is omitted unless requested.

After authenticated candidate source EOF, exactly one depth-zero element is
required. Its actual local name and namespace URI alone are used with
`new XmlTypeInfo(typeof(string), localName, null, Array.Empty<XmlPropertyInfo>(), namespaceUri)`.
Only actual constructor `XmlException` or exact `ArgumentException` earns
`xml-exception-rejection` or `argument-exception-rejection`. Unexpected constructor
failures are `harness-error`; successful construction alone earns no success.
The existing separate object-root and member observations are retained.

After checking constructed metadata identity, public explicit metadata
`System.Text.Xml.XmlSerializer.Serialize(Stream, object, options, info)` writes
the fixed string `scalar <&> "quoted" 'apostrophe' — Ω` to a writable,
non-expandable 64 KiB MemoryStream. No per-row wire array is retained. Options
prohibit DTDs, with depth 128, document characters 4194304 and entity characters
1048576. A freshly rewound public production `options.CreateReader(Stream)`
checks the depth-zero root expanded identity, reads scalar text, and consumes
through document EOF before requiring exact sentinel equality. Independently,
a second rewind calls public `XmlSerializer.Deserialize(Stream, options, info)`
and requires an actual string equal to the sentinel. This second route is still
attempted after a handled wire-inspection failure.

`ScalarRoundtrip` records `Classification`, `Stage`, `WireLength`, `WireSha256`,
`WireReachedEof`, `ValueMatched`, `WireClassification`,
`DeserializeClassification`, `ExceptionType` and capped (512-character) `Detail`.
Wire length/hash include partial output on serialization failure and survive all
handled post-write failures; full bytes are never included in this observation.
`matched` requires both independent routes. All non-OOM failures after the
constructor, including mismatches, are `harness-error`, never metadata rejection.
OOM propagates. Missing evidence, `not-reached`, mismatches and subsequent failures
force exit 1. Completed observations survive later handled baseline failures;
no scalar outcome adds writer pass or name-witness credit.

This is a fresh scalar document, not original-document or namespace-prefix
fidelity, generator coverage, backend readiness or executed evidence. No SDK,
tests or harness execution accompanies this source change. Matching verification
and fresh independent review remain coordinator-owned; the v1 verifier does not
validate this schema.

## Optional explicit-metadata member roundtrip (source only)

The strict trailing sequence `--metadata-paths --member-roundtrip` selects
`name-event-roundtrip-member-v1`. It cannot be combined with root/scalar,
dependency or standalone options. Reordered, repeated and valued flags are
refused before I/O. Old schemas and omitted fields are unchanged.

After authenticated candidate source EOF, `MemberRoundtrip` records one entry
per distinct observed `(Kind, LocalName, NamespaceUri)` element/attribute identity,
in first-observed order, excluding XMLNS declarations. The source root is also
an element-member identity. Each entry contains these identities and `Roundtrip`,
using the scalar observation fields/stages/classifications. Existing constructor-only
`MetadataPaths` observations remain separate.

Each actual `XmlPropertyInfo` has a real getter/setter on a small probe object.
Explicit `XmlTypeInfo` uses the no-namespace `probe` root and exactly that member.
Public Stream Serialize writes the existing ScalarSentinel into a fixed,
non-expandable 64 KiB buffer reused across names. Length/hash cover actual partial
output even on serialization failure; no member wire bytes are retained.

A fresh DTD-prohibited bounded production reader independently consumes the
actual emitted document through EOF. It requires one neutral root, exactly one
member of the requested kind, depth and expanded identity, exact sentinel value,
and no extra non-namespace attributes, elements or text. XMLNS declarations,
XML declaration, comments, PIs and grammar-level outside-root whitespace alone
are ignored: they carry no scalar member value. A separate rewind calls public
Stream Deserialize with the same explicit metadata and requires the probe's
actual setter-populated value. Deserialization is attempted even after handled
wire inspection failure. Prefix fidelity is not claimed.

Only XmlException or exact ArgumentException from the member constructor earns
observational rejection. All subsequent non-OOM failures are hard harness errors;
OOM propagates. Missing/empty evidence or any outcome other than matched or these
constructor rejections forces exit 1, as do existing baseline failures. Completed
and partial per-member results survive handled later baseline failures. These
observations earn no writer or name-witness credit. No SDK, tests, build or
execution is implied; matching verification and fresh independent review remain
coordinator-owned. The existing v1 verifier does not validate this schema.

## Optional production output reread (source only)

A standalone option selects `name-event-roundtrip-production-output-v1`:

```text
XmlConformance --name-event-roundtrip <original.zip> <pins.json> <new-report.json> --production-output-reread
```

It cannot be combined with any existing flag. Repeated, valued, reordered or
combined options are refused with exit 2 before I/O. Existing 4/5/6-argument
forms, schemas, output fields, exclusions and baseline candidate pass criteria
are unchanged. `ProductionOutputReread` is omitted unless requested.

After authenticated source EOF, actual writer copy EOF, flush and the bounded
output byte array exist, a fresh read-only `MemoryStream` over that exact array
is independently read via public `XmlSerializerOptions.CreateReader(Stream)`.
`AllowDtd=false`, `MaxDepth=128`, `MaxCharactersInDocument=4194304` and
`MaxCharactersFromEntities=1048576`; the public factory prohibits DTDs and uses
no resolver. No original-byte substitution, name rewriting or witness fabrication
is performed. The shared `Capture` projection records all ordered events and
compares them to **source** events only after terminal native EOF, not merely
to the candidate output reread. This retains the existing projection exclusions
(comments, DTD declarations and outside-root whitespace); it is not full XML fidelity.

Each observation records `OutputSha256`, `ObservedEventCount`, `ObservedEvents`,
`SuccessfulReads`, `ReachedEof`, `Stage`, `ExceptionType` and capped `Detail`.
Partial events and successful-read progress survive rejection. Classifications:

- `matched`: native EOF and full ordered projected source equality.
- `xml-exception-rejection`: actual native `XmlException`, not attribution to
  names, not a writer pass, and not closure or production readiness.
- `projection-mismatch`: native EOF but unequal full ordered projection.
- `harness-error`: other non-OOM exception or missing terminal EOF.
- `not-reached`: bounded copier output was not obtained; hash is null and no
  native observations are claimed. OOM propagates rather than earning evidence.

The observation is retained eagerly **before** candidate output reread. A later
handled candidate reread/comparison failure retains this observation and its
output hash even though the existing baseline failure row still has null
`OutputSha256`/`OutputBase64`. Native evidence never adds name witnesses or
changes baseline row status.

Baseline failed rows, missing requested evidence, `not-reached`,
`projection-mismatch` or `harness-error` force exit 1. Ordinary native XML
rejection alone does not force nonzero. Thus exit 0 means no baseline failures
or required-observation errors, **not** that every native reread matched or
that all rows passed. Exit 2 retains bounded validation/I/O refusal semantics.
The v1 verifier does not validate this distinct schema. This is source-only;
SDK, tests, build, executable verification and fresh independent review remain
coordinator-owned and unrun here.

## Optional paired production TextReader reread (source only)

The only new form is the strict positional sequence:

```text
XmlConformance --name-event-roundtrip <original.zip> <pins.json> <new-report.json> --production-output-reread --text-reader
```

It selects `name-event-roundtrip-production-output-v2`. Lone, reordered, repeated,
valued or otherwise combined `--text-reader` options are refused with exit 2
before I/O. All legacy forms, schemas, baseline criteria and observations remain
unchanged. The separate optional `Result.ProductionOutputTextReader` property is
omitted unless this form is selected; `ProductionOutputReread` remains the stream
observation.

Both routes independently consume the same completed, bounded emitted `byte[]`
after source/copy EOF and writer flush. The text route strictly decodes UTF-8
with throwing fallback, then supplies a fresh owned `StringReader` to the actual
public `XmlSerializerOptions.CreateReader(TextReader)` overload. It does not use
StreamReader, replacement fallback, UTF-16 sniffing or original input bytes.
This experimental writer route emits UTF-8 without a transport preamble, so no
leading character or byte sequence is stripped. TextReader evidence is decoded
character evidence, not production stream-decoder coverage. Fresh options/readers
retain the same DTD prohibition, resolver policy and depth/character limits.

The routes share the capture/read/compare loop but retain independent hashes of
the full emitted bytes, successful-read counts, partial ordered events, EOF,
stage, exception type and capped detail. Each requires native EOF and exact
source projection for `matched`; an actual `XmlException` is observational
`xml-exception-rejection`. Decoder failures (`decode-utf8`) and other non-OOM
harness failures are hard errors, not XML rejection. OOM propagates. The second
route is attempted even after a handled first-route failure. Both observations
are retained before the candidate output reread, including on later handled
baseline failure. Before completed bounded output exists, each requested route
has explicit `not-reached` evidence with null hash and no reads/events.

Exit 0 requires both classifications to be `matched` or both to be
`xml-exception-rejection`, in addition to all existing baseline requirements.
Missing evidence, not-reached, projection mismatch, harness error or classification
disagreement forces exit 1; a matched/rejected pair is a hard failure. Two
rejections do **not** establish the same rejection cause. No existing failure is
suppressed, no native rejection earns writer pass/name credit, and exit 0 is
not backend readiness. No SDK, tests, build or executable verification accompanies
this source change; matching verification and fresh independent review remain
coordinator-owned. The existing v1 verifier does not validate this schema.

## Optional shipping UTF-8 writer roundtrip (source only)

A standalone flag selects `name-event-roundtrip-utf8-writer-v1`:

```text
XmlConformance --name-event-roundtrip <original.zip> <pins.json> <new-report.json> --utf8-writer-roundtrip
```

Except for the paired stream option below, no combinations, repeated, valued or
misplaced flags are accepted. All existing forms remain unchanged;
`Utf8WriterRoundtrip` is omitted unless requested.
After the first authenticated candidate source EOF, before experimental copying,
only the captured ordered element, attribute, text, PI and end events are replayed
through shipping `System.Text.Xml.Utf8XmlWriter`. Qualified names and explicit
xmlns attributes are passed unchanged, with namespace and lexical modes enabled.
The fresh `ArrayBufferWriter<byte>` uses the existing limits: depth 128, name
length 4096, 256 attributes and at most 4 MiB output. `Complete()` and equality
of `BytesWritten` and `WrittenCount` are required.

The exact completed bytes are independently reread by the existing production
observer and a fresh candidate reader with `allowDtd:false`. Candidate `Capture`
through EOF must equal the full source sequence. No source-byte substitution,
raw XML emission, inferred witnesses or redundant retained wire copy is used.
The original experimental baseline still runs and retains all its pass criteria.

`Utf8WriterRoundtrip` records classification, output SHA-256, both actual byte
counts, candidate EOF/event count, stage and capped exception detail, plus the
existing `ProductionOutputReread` observation over shipping bytes. It retains
no extra Base64 or candidate event array. Completed hash/count/native observations
survive a later candidate failure or handled experimental baseline failure.
Classifications distinguish `writer-failure`, `candidate-failure`,
`candidate-projection-mismatch`, `harness-error`, `not-reached` and `matched`.
Only actual completion and exact candidate projection yield `matched`.

Missing evidence, any shipping classification other than `matched`, baseline
failure, or native missing/not-reached/mismatch/harness-error forces exit 1.
Native `xml-exception-rejection` remains observational: it is not name attribution,
a shipping pass or production readiness. Exit 0 can include such rejections.
OOM propagates. The existing v1 verifier does not validate this schema.
No SDK, tests, build or executable verification was run for this source work;
matching verification and fresh independent review remain coordinator-owned.

## Optional paired shipping stream writer (v2, source only)

```text
XmlConformance --name-event-roundtrip <original.zip> <pins.json> <new-report.json> --utf8-writer-roundtrip --stream-writer
```

Only this positional extension selects `name-event-roundtrip-utf8-writer-v2`.
Standalone, reordered, repeated, valued or combined stream flags refuse with
exit 2 before I/O. Legacy schemas and behavior are unchanged.

After authenticated source EOF, the same captured event list is independently
replayed through public `System.Text.Xml.Utf8XmlStreamWriter` on a fresh,
non-expandable `MemoryStream` with 4 MiB backing storage and initial length zero.
Depth/name/attribute/document limits and namespace/lexical modes match the
IBufferWriter route above; the per-operation staging budget is 1 MiB.
`StartElementAsync`, `AttributeAsync`, `TextAsync`,
`ProcessingInstructionAsync` and `EndElementAsync` are sequentially awaited,
then `CompleteAsync` and `FlushAsync` are separately awaited. The synchronous
CLI waits for this async observer to settle; no operations overlap.

`StreamWriterRoundtrip` adds `Classification`, `Stage`, `BytesWritten`,
`CompletedWriteBytes`, `ActualLength`, `OutputSha256`, `WrittenEventCount`,
`SourceEventCount`, `Completed`, `Flushed`, nullable `ExactBytesEqual`,
`ExceptionType` and capped `Detail`. Hash/length include any partial output;
they do not imply completion. The pair compares actual arrays, not hashes.
`matched` requires completion and flush, both counters equal actual length,
exact equality to completed IBufferWriter bytes, and the baseline's independent
candidate EOF and full event equality plus a qualified production observation.
Equal bytes bind those existing reread results to the stream output; no parser
or redundant reread is added. Native rejection remains observation only.

`missing` means source EOF or completed baseline bytes are unavailable;
`partial` means stream replay/completion/flush failed before all settled
successfully; `mismatch` means completed bytes differ; `failed` means count
verification or baseline semantic qualification failed (or a later observer
error). Stage and error fields distinguish failures. Stream observations are
retained even when the IBufferWriter route or later experimental copy fails.
Every unqualified pair forces exit 1, as do existing baseline failures. Shared
failure or equal prefixes never qualify. The property is omitted in legacy modes.

Existing dependency observations remain separate: original Stream/TextReader
production readers, DOM/LINQ subtree routes, public metadata and serializer
roundtrips, and helper/generator native-name validation controls do not acquire
stream-writer credit. Generated direct-write adoption remains held. These finite
memory-transport observations establish neither asynchronous transport timing
nor production adoption, fidelity, performance or backend readiness. Tests and
.NET/build execution remain deferred to coordinator-authorized verification.

## Archived report verifier

The default corpus tests exercise all thirteen current producer schemas and the
metadata-only historical contracts. To independently verify the genuine retained
historical report inventory, provide the absolute directory containing the thirteen
named reports:

```sh
STX_XML_TEST_NAME_EVENT_REPORT_ROOT=/approved/name-reports \
  dotnet test tests/System.Text.Xml.Tests/System.Text.Xml.Tests.csproj \
  --filter FullyQualifiedName~NameEventAuditContractTests
```

Expected filenames (each with `.json`) are `public-v1`, `v1`, `dependency-v2`,
`dependency-v3-linq`, `dependency-v4-text`, `metadata-v1`, `metadata-v2-root`,
`scalar-v1`, `member-v1`, `production-output-v1`, `production-output-v2-text`,
`utf8-writer-v1` and `utf8-writer-v2-stream`. This replaces the old standalone
Python arbitrary-report launcher syntax; parser and writer execution is not
replayed in the archived lane. Missing or insufficient reports fail. Complete
ordered `Results`, `SourceEvents`, `OutputEvents` and `ObservedLocations` must
match the independently pinned original projection, not merely one another.

Do not substitute the 313 `not-wf/P85`–`not-wf/P89` rows from the IBM XML 1.0 catalog for this probe. Comparing those rows with `docs/evidence/candidate-name-corpus-pins.json` yields **zero shared case IDs and zero shared input SHA-256 values**. Of the IBM rows, 307 specify editions 1–4; the remaining six omit `EDITION`. Equal counts do not establish equal inputs or Fifth Edition outcomes.

The 313 ID-ordered pin rows and original archive retain their immutable SHA256
identities. Each ZIP member and report row identity is checked. The independent
finite lexical derivation is frozen by SHA256
`a4600bafaffe7de45b32fb5eccbcffe03c24892a13d7056b93f422997dd83093`:
canonical JSON of the full ordered oracle rows, ASCII escaped, sorted object keys,
compact separators, UTF8, no trailing newline. This includes pin identities,
cohorts, ordered roles, locations, literal targets and code points. The compact
`tools/XmlConformance/rules/original-name-events.json` retains that independent
projection and wire/capture identities, not redistributed source XML inputs.

Both event streams must independently equal literal PI targets, XML end-of-line
normalized PI data, element/end names, depths and other projected event fields.
The bulk fixture includes native-compatible controls. Actual observed locations
must match roles, order and multiplicity. End events participate in stream comparison, not the count of observed names. Native classification is finite:
the bulk legacy NameChar controls are explicitly identified, not inferred from
non-ASCII spelling. The two equal-byte pins remain separate identities.

Cohorts: 300 internal-subset PIs (ASCII `animal` root), seven prolog PI/element
pairs, two entity-replacement elements, one ordered bulk element fixture, and
three single elements. Entity numeric references are expanded independently.
The lexical method accepts only authenticated finite templates; it is not a
general XML parser. DTD declarations are checked in the original oracle but are
**not projected events**. Subset PIs are lifted to the prolog in this projection;
this is not faithful full-document or canonical roundtrip verification.

Archive, manifest and report snapshots are bounded at 64 MiB, 1 MiB and 32 MiB;
selected ZIP members are bounded at 1 MiB. Duplicate members, identity drift,
oracle drift, malformed data and event/role tampering fail the C# test. The current
facts retain raw reports and compact summaries. The audit decodes retained
`OutputBase64`, checks `OutputSha256`, and compares the wire identity against the
independently derived finite projection. Hashes prove
consistency, not upstream authenticity or execution provenance. No backend
adoption, XML certification, production readiness or independent review follows
from this finite check.

## Output DTD policy

The two authenticated source passes explicitly allow DTD processing, preserving
their existing source semantics and internal-subset PI handling. The emitted-byte
reread explicitly disallows DTD processing. A DOCTYPE in projected output is a
row failure even if omitting it from the event list would leave the lists equal.
This check uses parser state, not a substring search in comments or PI data.
