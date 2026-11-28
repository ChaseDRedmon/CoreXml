# Parser extraction feasibility checkpoint

Issue [#7](https://github.com/ChaseDRedmon/System.Text.Xml/issues/7), following80416d1.
**Result: the unchanged four-file seed is not a standalone public-XmlReader implementation.**
This combined branch stages public candidate selection for decoded TextReader and strict UTF-8/UTF-16 byte input, including the bounded internal-DTD profile and DTD-prohibited asynchronous byte-reader routes (see reader PROVENANCE.md), and the ordinary synchronous output dispatch below. Explicit `UseNativeReader` input compatibility and registered-converter output retain System.Xml. These source changes are unqualified, not merged or released.

## P-DTD-public-validator-api: whole-document validity (source only)

Based on `e7faef236faca8b5257fb13ab7a3e084021b2729`, the additive
`XmlSerializerOptions.ValidateInternalDtd(Stream/TextReader)` consumes the actual
candidate event facade through clean EOF. Admission freezes the actual options
and requires `AllowDtd=true`, `UseNativeReader=false` before input. It reuses
strict UTF-8/UTF-16 byte decoding or already decoded text, bounded physical
priming, borrowed input ownership, namespaces, all existing limits and public
parser-failure normalization. It does not select a different expansion profile,
fetch resources, retry, materialize typed values or change ordinary readers and
serializer routes.

Before priming/parsing, the private consumer enables the existing lexer declaration
evidence and parser-site children-content observation. Helpers receive actual
DOCTYPE name, model and standalone provenance, actual start/content/end events,
and actual attribute segments/default flags. Empty starts close only once.
An empty subset (or a DOCTYPE with no bracketed subset) is a complete empty
model, so an undeclared root is invalid. No DOCTYPE explicitly yields incomplete.
Actual parser-site E15 observations establish `ElementValid`; actual missing
entity events establish `EntityDeclared`, never invented replacement text.
After missing content, content/attribute helper observation is suspended and
neither helper is finished: later unknown sequence completion and IDREF
reconciliation cannot create guessed errors. Parsing still continues through EOF.
Incomplete attributes are handled by the existing attribute helper, which
suppresses its own IDREF reconciliation when value evidence is unavailable.
If helper observation is suspended or incomplete, the consumer still navigates
actual attribute segments to retain definite missing-declaration events; it does
not guess lexical, fixed-value, identity or content-model validity from them.

The public result contract is `XmlDtdValidity.Valid/Invalid/Incomplete` and an
immutable `XmlDtdValidationResult` with `Validity`, `ReachedEndOfFile`,
`IsComplete`, `DocumentTypeName`, nullable `Standalone`, and nullable first
`Rule`, `Message`, `BaseUri`, `LineNumber`, `LinePosition`. It projects the existing
`SourceLocation`; anonymous URI is empty, not synthesized. Rule identifiers remove
spaces from the attribute helper's existing rule labels. First means deterministic
observation order (content/declarations, attributes, parser-site E15 per step),
not source-position sorting across entities. Valid requires complete supported
evidence through EOF; a definite Invalid may retain `IsComplete=false`.
Parser/syntax/policy/resource/I/O exceptions remain exceptions, never validity
results. Normative status is distinct from event availability and EOF.

No tests were authored/run, corpus content read, SDK/build/runtime or network
used. This is SOURCE authorship, not execution/readiness approval. Compilation,
actual EOF/event order/coordinates, empty/absent-DTD distinctions, E13/E15 and
incomplete-IDREF behavior, resource/ownership failures and unchanged ordinary
routes require fresh independent review and coordinator-authorized gates.
Existing finite oracles are unchanged; no certification or general DTD parity.

## P-E13-event-factory: bounded public event observation (source only)

Based on `d877620d85bd65bc786fb5dee04314646f95ce59`, the additive
`XmlSerializerOptions.CreateEventReader(Stream/TextReader)` selects only the
existing nonvalidating candidate. `UseNativeReader=true` rejects before input,
with no fallback, replay or resolver. Both overloads freeze the actual options,
borrow input and reuse bounded physical priming, public parser-failure normalization,
operation exclusion and the existing document/entity/depth/content-model limits.
Bytes retain strict UTF-8/UTF-16 decoding; decoded characters are not re-decoded.
`AllowDtd` is still required for the bounded internal-DTD profile. External subset,
external entity and namespace/XML-context exclusions are unchanged.

Only this explicit entry permits already representable unresolved reference events
through the facade. Existing parser eligibility (including its standalone and
parameter-reference conditions), reference names, source coordinates, pending content
ordering, explicit/default attribute segments and namespace/context processing are
unchanged. There is no new expansion, retrieval, fixture-ID exception or eligibility
rule. `Read`/`ReadAsync`, attribute navigation and `ReadAttributeValue` expose
observations, not complete replacement values. EOF is not normative DTD validation
or a general XML conformance result. The separate opt-in validator above adds
bounded normative reporting; this event-only entry remains nonvalidating and
does not establish backend adoption.

An incomplete attribute's flattened `Value`, `GetValueAsync`, all `GetAttribute`
overloads and inherited indexers reject with `NotSupportedException`. Attribute
names, metadata and individual text/reference segments remain navigable after that
refusal. Complete attributes and individual text segments retain their existing
values. No placeholder spelling is presented as a complete attribute value.
DTD-enabled value chunks remain unsupported, as before.

This bounded event-only entry also rejects composite string/object/typed content
and element-content helpers, legacy `ReadString`/`ReadElementString`, fragment
materializers and `ReadSubtree`, including their asynchronous variants, even when a
particular value would be complete. Refusal does not navigate or terminally fault
an otherwise healthy reader. This avoids inherited collectors returning a prefix
at an unresolvable reference, and prevents a subtree wrapper from reintroducing
those collectors. It does not add a second content collector or serialize missing
replacement text. Event consumers must explicitly navigate and interpret events;
ordinary skip/search helpers still deliberately skip events, not produce values.

Source review traced the retained v10.0.8 `XmlReader.cs` at
`/var/tmp/stx-p3-native-v10.0.8-materialization22/XmlReader.cs` (SHA-256
`7cb6339ea7710ffe3ba785967d91e74f42fcd94a7f030f65ea219b6d1672cf72`):
content collectors, named element overload dispatch, indexer delegation, legacy
string helpers, fragment copying and subtree wrapping. Named element-content
helpers dispatch to the guarded unnamed overrides. Binary Base64/BinHex helpers
retain the facade's inherited unsupported behavior. Async composite entry points
are explicitly refused rather than relying on inherited collection. Existing
`CreateReader` and every serializer factory still construct complete-value readers
with event observation off; their unresolved-reference rejection and native
compatibility selection are unchanged. Raw qualification defaults also remain off.

No tests were authored or run, and no build, runtime, corpus read or network access
was performed for this slice. Compilation, actual E13 event order/coordinates,
ordinary helper/attribute refusal and continued navigation, ownership/failure and
unchanged complete-value/native behavior require fresh independent review and the
coordinator-authorized execution gate. This is SOURCE authorship only, not
execution/readiness approval or general conformance.

## Public mapped Fifth Edition metadata (#7/#9/#148; source only)

N-public-metadata is based on `096e576306a82ee313cb1cfd7452110ec5dcf083`.
The actual public `XmlTypeInfo` and `XmlPropertyInfo` constructor chains now admit
XML 1.0 Fifth Edition NCNames through the existing scalar-aware `XmlNameCharacters`.
This includes explicit U+037F and U+10000 mapped roots, Elements and Attributes;
there is no private-factory requirement or alternative metadata owner. Invalid,
null and empty mapped names fall back to `XmlConvert.VerifyNCName` at the original
validation point, preserving native exception types and ordering. Text still skips
name validation. Null collaborators, enum values, namespace/reserved-name checks,
duplicates, scalar Attribute/Text, mixed content, type/activation/constructor plans,
ordering, predicates, nullability, omission, callbacks and handler invariants are
unchanged. The two unreleased internal `CreateFifthEdition` factories had no source
callers and have been consolidated into those public constructors. The private
factory witness described in NEXT-DESIGN-STAGE.md is superseded by this source slice.

Derived registration keys and incoming discriminator tokens retain native NCName
validation. Implicit CLR root names retain their existing `EncodeLocalName` paths;
this does not silently change their wire spelling. Finite XSD projection retains
its separate native name check, 256-unit bound and surrogate rejection, plus its
existing shape/namespace limits. Broader serializer metadata is not broader XSD.
The parallel generator assignment owns generated admission and the genuine public
`UseNativeReader` capability guard for older Core; this patch does not implement
or certify that guard. Shared public constructors themselves are now broader.

### Actual native residual checks, not graph preflight

Synchronous output still selects native for **any** registered converter, even an
unrelated registration or factory. Actual writer identity, not registration count
or a guessed graph, controls the binding-time checks: the emitted root NCName is
checked immediately after `RootName`, before markup or selected-root model effects;
each emitted element name is checked before its layout/start tag. Only when ordinary
object binding actually resolves a nonopaque contract are its non-Text mapped member
names checked, before callbacks/getters. Native input (`UseNativeReader`) checks the
expected root before moving to content, then actual reached object-contract member
names before object creation, constructor gathering, callbacks or member effects.
The proven private/public candidate reader skips these native checks. A native-only
name rejection is a clear `NotSupportedException` retaining the native `XmlException`
as its inner exception. Names already admitted by native retain the existing source
effect order; these added checks invoke no model or collaborator code.

These checks neither resolve dependencies early nor walk object graphs, probe
converters/resolvers, alter self/root/dependency authority, insert metadata into a
cache, retry misses/faults, or change backend selection. Opaque converter metadata
members, nil/skipped/unreached object contracts and unused nested implicit root names
are not scanned. A nested contract's `RootName` is not its emitted member/Item/Value
name. A later reached contract may still fail after earlier parent effects/output;
this is not document-wide preflight, atomicity, rollback or replay.

Public flat async candidate output now accepts Fifth-only names within the existing
1024 UTF-16-unit **and** UTF-8-byte name bounds and 4096-byte staging calculation.
Its supported scalar shapes, empty namespaces, numeric/bool-only Attributes,
string Elements, nil ordering and layout policy remain unchanged. Residual native
shapes (including Text, mapped namespaces, string Attributes, converters or exceeded
bounds) check the actual root and non-Text members before writer creation, output,
callbacks or getters. Unsupported async contracts retain their earlier admission
checks; there is no fallback after candidate/model/sink effects.

### Deferred public witnesses and approved migration

No tests are modified or run here. At the authorized gate, migrate only the obsolete
public-constructor rejection assertions in
`FifthEditionXmlWriterTests.Native_metadata_rejects_names_that_token_routes_preserve`
to positive public metadata construction and distinct native-residual rejection
witnesses with the same literal names. Retain its direct `XmlConvert`/native writer
negative controls and experimental/token positive oracles unchanged. Update the
historical private-factory witness plan to use genuine public typed/base metadata,
reflection mappings and the separately integrated generator routes; do not reintroduce
an internal factory or pretend old-Core admission is supplied by a broader constructor.

Add separate literal-wire/typed-value witnesses for mapped Fifth-only roots and
Element/Attribute members, synchronous string/Stream/byte and decoded/byte readers,
explicit root/self/dependency authority, flat async eligibility/bounds and residual
native rejection before effects. Retain invalid/null/empty exception-order and Text,
namespace/reserved/duplicate/type/constructor/callback oracles, native discriminator
controls, implicit CLR encoding and finite XSD exclusions. Verify unrelated-converter
native selection, opaque unused metadata, nested unused root names, reached nested
failures, no speculative dependency selection/cache changes and no retry. Existing
buffered-native vs incremental-candidate effect/cleanup migrations below still apply;
none is weakened by name admission.

Only scoped source inspection and diff checks accompany this change. No test,
build, runtime or network operation is authorized or performed. Fresh independent
exact-candidate review and coordinator-authorized regression then separate build
remain required. This is ordinary XML compatibility source authorship, not general
XML 1.1/name parity, conformance certification, execution/readiness or release approval.

## Public owned synchronous writer dispatch — ordinary graphs (#9; source only)

W-public-ordinary-graph broadens the bounded scalar stage at base
`54193fbac3e0d59bf53ff58e91d80501933441da`. The owner approved candidate terminal
failure semantics: **after an adapter/Core/sink fault, no later sink write or flush**.
That is an explicit difference from native buffered/error cleanup, not native parity and
not permission to delete or weaken the old native assertions.

### Selection and retained authority

`XmlSerializer.cs:CreateOwnedWriter` selects the existing candidate transport for an
actually empty frozen `options.Converters` list. All three owned synchronous output
families use it: string, borrowed Stream, and owned-byte fallback. Generic, runtime-Type,
typed/base explicit metadata and context facades still reach the same `WriteRoot`.
Null/nil, enums, memory scalars, ordinary reflected/generated metadata, nested objects,
supported collections/dictionaries, cycles and registered root polymorphism are no longer
excluded by the old scalar-only selector. This changes transport selection, not binder
admission: unsupported runtime types, contracts and values still fail where reached.

Selection reads only the count on the actual `Prepare`-frozen options, including the exact
`context.Options` or shared defaults. It does not inspect values or metadata, walk a graph,
resolve dependencies, invoke getters/callbacks/ShouldSerialize/default predicates, enumerate,
format scalars, inspect destination capabilities, or call converter `Type`, `CanConvert`
or `CreateConverter`. No catch/retry, alternate owner, pre-effect resolver miss probe or
after-effect fallback is introduced. Explicit metadata remains operation-local and authoritative
for root/self references, never cached into options; other reached types retain actual-options
resolver/converter precedence and failure caching.

The generated UTF-8 `SerializeHandler` admission, metadata lookup timing, invocation and
`Complete` are unchanged. Only its ordinary fallback writer changes. A handler failure
does not fall back. String/Stream output does not acquire that byte-only fast path.

### Opaque converter residual, selected before effects

Every nonempty registered list selects native for the entire operation, including unrelated,
nested-only and factory registrations that would miss. The count test itself is not a probe.
The source trace is `XmlSerializerOptions.Converters`/its guarded collection, copy constructor,
`InitializeConverterCache`, `FindConverter` and `ResolveConverter`, plus context
`BindOptions`/`CreateGeneratedOptions` in `Serialization/Attributes.cs`. Supplied context
options bypass generated defaults; custom generated-options hooks and copied registrations
are covered by using the actual frozen instance. Factory results originate only in that list;
a frozen empty list cannot conceal an earlier resolved factory converter.

`XmlConverter<T>.WriteCore` is dispatched by `WriteElement` at roots, members and collection/
dictionary values. `RootName`, `ValidateRootContract`, selected-polymorphic validation and
`IsDefaultMemberValue` also consult the same options converter lookup; none supplies a second
registration source. Metadata has no converter slot or converter attribute; there is no
implicit IXmlSerializable/DOM writer dispatch. Trusted executable SerializeHandler metadata is
the separate unchanged byte path above, not an XmlWriter converter. Arbitrary native helpers,
raw fragments, modal Base64, missing-binding QName declaration and DOM writer assumptions are
therefore not admitted to the public candidate through an opaque converter. This is a narrow
registration-based native residual, not graph compatibility inferred by executing user code.

### Ordinary wire, completion and concrete remaining differences

All admitted ordinary output reuses `WriteRoot`/`RootName`/`WriteElement` and the existing
candidate factory, not a second binder. The prior private source repairs below supply healthy
Close finalization, reverse automatic namespace-declaration emission after ordinary attributes,
native-style alias/history/prefix inference, spaced empty closes, full empty-text closes,
escaping/CR entitization and literal serializer-controlled layout. In particular
`xsi:nil="true" xmlns:xsi="..."` order must remain literal, not namespace-equivalent.
The shared binder still normalizes xml:space before the candidate sees it; inherited
preserve/default state suppresses layout through the existing controller. This writer
slice alone did not widen metadata name admission; the subsequent N-public-metadata
slice above broadens the actual public constructors and adds reached-native residual
checks. Generator integration is separately owned.

Concrete source differences still requiring distinct assertions:
- Native buffering can defer the first destination write until after callbacks, getters,
  predicates, enumeration and key policies. Candidate writes are incremental: a sink fault
  can stop those later effects earlier. An effect already observed is never replayed or
  rolled back. A custom memory manager invoked by Scalar.Format retains the same binder
  call site, but may now observe an already-written root prefix.
- A model/contract/depth failure outside the writer leaves a healthy candidate eligible for
  best-effort finalization of its open elements and one final flush. Cleanup cannot replace
  the primary operation exception. No serializer close-layout is synthesized during cleanup.
  A character/name/namespace/Core/sink fault inside the writer instead makes it terminal:
  Dispose adds no close bytes, flush or retry. These two failure classes must not be conflated.
- Native exact buffered prefixes, one-write/two-flush traces and character-error cleanup
  attempts are not candidate contracts. Candidate healthy Close flushes once, and a failing
  final flush is primary on an otherwise successful operation. Incremental partial bytes,
  earlier sink-failure precedence and no later sink effects are intentional, not a promise
  of the same failed prefix, delivery atomicity or full diagnostic/exception-timing parity.
- Candidate private-factory compatibility maxima are not output-byte/total-memory bounds.
  Native malformed/reserved-argument/helper generality remains outside this ordinary profile;
  ordinary mapped attributes cannot introduce xmlns declarations (metadata already rejects
  them). No additional successful ordinary binder shape requiring a separate pre-effect
  residual was identified in this source trace. Do not infer general XmlWriter parity from
  that finite observation or add effectful graph probes to seek it.

Borrowed destinations remain open at their current position. Options freeze and user/model/
collaborator effects remain observable on failure. Async output is untouched. There is no
backend readiness, performance, AOT, XML certification, merge or release approval.

### Mandatory deferred test migrations and qualification

No tests are changed in this source-only assignment. At the coordinator-authorized final
test phase, retain each old oracle and make its native provenance explicit **before** adding
separate candidate expectations:
- Preserve `WriterPrimaryFailureTests.Other_primary_failures_are_not_replaced_by_cleanup`
  including its character-error/secondary-cleanup assertions. Select native with an unrelated
  registered converter that misses every reached type, without changing metadata, payload,
  sink, exact exception/cleanup expectations or primary identity assertions. The existing
  converter-bearing route tests already remain native; retain them unchanged.
- Preserve `SafeIndentedWritingTests.AssertRoutes`' exact two-flush native assertion and
  `Reached_callback_enumerator_and_key_policy_failures_preserve_primary_without_close_layout_or_replay`'s
  exact buffered bytes, one-write/two-flush counts and trace order as native residual controls,
  likewise via unrelated nonmatching registration on the actual options before freezing.
  Shared uses from `SafeIndentedGenerationTests` need explicit native controls too, while
  separate converter-free generated Default/Metadata cases exercise actual public fallback.
  Keep converter-bearing `Borrowed_sink_prefix_IO_primary_cleanup_final_flush_and_callback_phase_do_not_claim_transactionality`
  and all its old exact native assertions; do not globally change two flushes to one.
- Add separate empty-list candidate tests, across generic/runtime-Type/context/typed/base
  metadata string/Stream/byte fallback routes, for literal graph/collection/dictionary/nil,
  namespace alias/prefix/order, empty/escaped text and compact/controlled layout bytes.
  Preserve existing `RuntimeTypeBytesTests`, `FormattingOptionsTests`,
  `ByteMemoryScalarTests` and generated-handler literal oracles. Include actual generated
  fast-path retention and fallback, explicit root/self authority, dependency misses/wrong
  types, no speculative resolver/getter/predicate/converter effects and no retry.
- Distinguish healthy model-failure Close from terminal character/namespace/Core/write/flush
  faults. Use Stream sinks observing **both** byte-array and span Write overloads; assert
  zero later sink calls after the first terminal fault, unchanged borrowed ownership,
  chronological failure identity, no later getters/callbacks after a sink failure, and no
  replay of earlier effects. Test successful one-flush completion and failing final flush
  independently; do not require the old native failed prefix from the candidate.
  Retain the original `ContextSerializerOverloadsTests.Stream_failures_leave_callers_open_and_writer_may_leave_partial_output`
  ownership/partial-output oracle and runtime stream/context primary-failure checks.

Only source inspection and diff checks are performed here: no tests authored/run, build,
runtime or network command. Fresh independent exact-candidate review precedes coordinator-
authorized differential/regression qualification and the separate build. Historical receipts
below are not evidence for this dispatch.

## Current private shared-source placement (#7; source only)

Core now explicitly links all 12 tracked reader/DTD sources from
experiments/System.Text.Xml.Reader into System.Text.Xml.Internal.Reader: CandidateXmlReader
and Navigation, DtdModel, InternalSubsetReader and Attributes/Elements/Entities/Markup/Notations,
ParserContracts, ParserInput and XmlStreamTextReader. The only C# changes select that namespace
when XML_EXPERIMENTAL_READER is absent; the original experimental project retains its define,
System.Text.Xml.Experimental.Reader namespace, helper link and reference contracts.
Core uses its existing enclosing System.Text.Xml.Internal.XmlNameCharacters, with no duplicate
source, new project reference or friend assembly. Both MIT notices/headers are preserved.
That placement introduced no public API, engine identity, factory wiring or parser behavior
changes. The explicit internal qualification seam below is a subsequent source-only change.

This is source closure/placement, not execution or readiness approval: no build, tests or
execution were run. All historical gates below concern their recorded revisions and do not
verify this Core-linked candidate. Serializer backend adoption remains separate.

## Private shared writer placement (#9/#7; source only)

Core explicitly links the existing `experiments/System.Text.Xml.Writer/FifthEditionXmlWriter.cs`
as `Internal/Writer/FifthEditionXmlWriter.cs`. With `XML_EXPERIMENTAL_WRITER` absent it declares
`System.Text.Xml.Internal.Writer`; the existing nonpackable writer project defines that symbol
and retains `System.Text.Xml.Experimental.Writer`, its Core reference, helper link and friends.
The adapter remains internal, with unchanged implementation, constructor signatures/defaults
and `XmlNameCharacters` binding. Core gains no project reference or cycle.

This is physical source closure only: no public API, factory or production wiring, name-admission
widening, or change to public token/default serializer routes. Fixture migration is deferred;
existing fixtures still reference the experimental adapter. The package source fence retains
the writer tree (excluding immediate generated `bin`/`obj`) and requires the exact linked source
and project, without a new dependency, extra DLL or notice change. No build, tests or runtime
execution accompanies this placement; it does not establish behavior adoption or readiness.

## Private synchronous writer transport qualification (#9/#7; source only)

`XmlSerializerOptions.CreateCandidateWriter(Stream|TextWriter)` now explicitly constructs
Core's shared `FifthEditionXmlWriter`. Both internal overloads reject null, freeze the actual
options instance and pass its `MaxDepth` and actual `WriterSettings()` policy after freezing.
There is no public backend selector. The internal serializer qualification routes below and
the bounded public scalar dispatch above select this factory. Other public ordinary output,
injected native-writer/converter behavior and async routes remain native. The experimental adapter's public constructor signature,
defaults and opt-in behavior remain unchanged; its namespace, source link and helper binding
are preserved. The transport factories are excluded by `XML_EXPERIMENTAL_WRITER`.

The Core-only factories enable namespace-aware ordinary element/attribute/text operations,
automatic attribute prefixes, explicit namespace declarations and the narrow literal-layout
capability described below. They use Core's internal
`Utf8XmlWriter` empty-element spacing opt-in (` />`); the public token writer and experimental
constructor retain their old spacing. Name/attribute limits are `int.MaxValue`; emitted-byte,
pending-tag, namespace-work and staging limits use `long.MaxValue`, not a new finite policy
cap or the reader-only character quotas. The adapter's private constructor accepts a long
byte bound and its shared staging counter is widened to long; the existing public constructor
still takes the same int byte quota. Active scopes/current-tag attribute staging remain;
these limits are not a resource bound or native acceptance/accounting parity claim.

### Private ordinary namespace wire ordering (#9; source only)

Only Core factory instances (the private constructor's nonnull settings snapshot) select
`Utf8XmlWriter`'s internal deferred-automatic-declaration mode. Public token constructors,
the experimental adapter and Core's default direct writer handlers retain staging-order
output. No public graph dispatch, raw input or converter fallback is added.

`Bind` still checks/records scope use and reserves the URI before staging the automatic
`xmlns` attribute in Core. Core still validates/reserves the complete escaped attribute at
that point. The pending validation list is unchanged: namespace push, reserved binding,
lexical/expanded duplicate checks and close-byte reservations still precede the first
current-tag sink callback. Only emission changes: ordinary attributes and explicit
namespace declarations follow their call order, followed by remaining automatic declarations
in reverse binding order.
Thus the single new `xsi` binding emits `xsi:nil="true" xmlns:xsi="..."`, matching the retained
literal nil oracles rather than the old candidate's reversed pair.

If an explicit declaration confirms an already staged automatic binding, the adapter first
performs its existing URI/reserved/conflict checks, then promotes that existing Core slot to
the current explicit call position. It is emitted exactly once, without a second byte/value
reservation. Inherited redundant explicit declarations still stage normally. The adapter's
explicit-name duplicate fence is unchanged. Scope publication/pop, URI-work and UTF-16
staging charges, byte/name/attribute quotas, failure/reentry fences and commit timing are
unchanged. Private per-tag index bookkeeping retains at most one entry per staged attribute;
lookup/promotion does not scan scopes, compare URIs or duplicate value strings. It is cleared
only after successful attribute emission, alongside the pending validation list.

Native ordering authority: .NET runtime v10.0.8
[`XmlWellFormedWriter.cs`, `PushNamespaceImplicit`, `PushNamespaceExplicit`, `StartElementContent`](https://github.com/dotnet/runtime/blob/v10.0.8/src/libraries/System.Private.Xml/src/System/Xml/Core/XmlWellFormedWriter.cs#L1585-L1972),
Git blob `da153709c854bdb1cc08ac115ec7df208194a96a`, SHA-256
`e0a9117f0f31c02de7dd8d074ccce7bd977dc9f6f284147ad38837c5077a9168`.
The coordinator verified that source: at element-content start, pending implicit bindings
are emitted from the namespace-stack top down, while explicit declarations mark their slots
written. This establishes source ordering, not identical native output. The private prefix
selection source repair below follows the same authority; namespace suppression/rebinding
combinations still require exact-candidate qualification.
This source repair does not address native cleanup-on-model-failure effects or unlock broad
ordinary backend adoption. Existing tests and byte oracles are untouched. No tests, build
or candidate runtime execution accompanied this change; fresh independent exact-diff review
and coordinator-authorized gates remain required.

A reusable `ArrayBufferWriter<byte>` supplies only the current committed UTF-8 run. Each
`Advance(count)` synchronously writes exactly that run to the borrowed Stream, or strictly
decodes the run with throwing UTF-8 and writes characters to the borrowed TextWriter, then
clears the buffer for reuse. Core splits runs only at scalar boundaries. There is no document
staging, BOM, seek, disposal or ownership transfer. TextWriter encoding remains the caller's
responsibility; the factory observes its Encoding once for the settings snapshot. `Flush` reaches the destination inside adapter
`Run`; settings-backed `Close` finalizes healthy attributes/elements, completes a valid root
and flushes inside the same fence, as detailed below. Experimental instances remain strict.
A terminal error prevents later flush/output, including cleanup output; prior destination
effects cannot be rolled back.
Existing `FencedSink` pre/post callback checks and primary escaping exceptions are retained.

Only private-factory instances expose `Settings`: the adapter retains a detached clone of
that frozen-options policy and returns a fresh mutable clone on every observation, cloning
`Encoding` too on input and output. Mutating either the supplied settings or an observed
settings/encoding cannot reconfigure the writer. These are policy snapshots, not native
read-only settings or stable object identity; `Settings.Clone()` is likewise mutable, not a
promise of native parity. The stream snapshot carries the existing strict BOMless UTF-8
policy; the TextWriter snapshot records its actual Encoding without changing the destination.
Experimental constructor instances still expose null settings. The internal transport factory
requires frozen XmlSerializerOptions, not arbitrary XmlWriterSettings, and derives the
existing document/check-characters/omit-declaration/no-indent/leave-open policy.
The settings snapshot does not establish support for every native setting or inherited helper.

Private `WriteStartDocument()` and both standalone values consume the initial Start-to-Prolog
transition without output under `OmitXmlDeclaration=true`. They require the valid initial
state: repeated starts and starts after whitespace/comment/PI/root are terminal rejections,
including when a sink callback catches its own reentry rejection. Flush/Settings observations
do not consume the initial state. Standalone is not emitted or enforced as a new DTD policy.
The experimental constructor's opt-in declaration operations/defaults and explicit
`WriteXml10StartDocument` lexical emission remain unchanged; the private instance additionally
rejects an explicit declaration after the omitted start transition.

### Healthy settings-backed finalization (#9; source only)

Only Core instances with a settings snapshot finalize a healthy open attribute and active
root/element stack on `Close`. `EndAttributeCore` and `EndCore` are shared with the ordinary
explicit end operations; `FinishDocumentCore` invokes them within one outer `Run`, never
through nested public calls. Attribute validation/escaping, namespace/context publication
and scope restoration, quotas and the fenced sink remain on their existing paths. Closing
uses ordinary abbreviated end elements where eligible, not a raw-output repair.

After successful finalization, Core completes exactly once if a root was started. Empty or
prolog-only disposal skips Core's root requirement and may flush the borrowed destination;
it does not fabricate a root or claim a complete document. A successful Close flushes once
and becomes closed even if completion/flush throws; later Close calls do nothing. The same
finalizer serves private `WriteEndDocument`, which still requires a root, does not flush,
and rejects repetition/later content through `Run`. Close after explicit completion only
flushes. Experimental constructor instances retain strict balanced-root completion and
open-attribute rejection for both operations, with all opt-in defaults unchanged.

Native source authority is the retained
`/var/tmp/stx-p3-native-v10.0.8-source-authority18/XmlWellFormedWriter.cs:1156–1211`:
normal end-document-on-close walks active elements before flushing and marks Closed in
finally. This finite candidate follows healthy finalization, not all native cleanup effects
or write/flush counts. It does not add arbitrary-settings support (including disabling
end-document-on-close), retry, rollback, raw XML, or general converter/DOM compatibility.

Actual `XmlSerializer.WriteRoot` (`src/System.Text.Xml/XmlSerializer.cs`) owns disposal on
success and in its catch; the catch suppresses disposal exceptions and rethrows the original
model/operation exception. Getter/callback/model errors outside adapter `Run` leave the
writer healthy: cleanup may now commit a pending valid attribute/tag, close ancestors and
flush, retaining partial model effects. Failure before a root permits borrowed flush too.
A cleanup failure cannot replace that primary exception; on success finalization/flush
failures propagate. No serializer, model admission or public scalar selection is changed.

Actual adapter errors remain terminal: failed attribute validation, lexical/character/depth
or quota rejection, sink failure and even swallowed callback reentry prevent later cleanup
writes/flushes. A finalization fault stops immediately without a flush or another attempt;
`FencedSink` checks both sides of every callback. The conflicting native character-error
flush oracle remains an owner decision, not permission to weaken this fence. All old
native/experimental oracles remain unchanged. Fresh independent exact-patch review and
coordinator-authorized differential/regression qualification remain due for healthy pending
attributes/namespaces/stacks, model-primary identity, empty/prolog-only disposal, repeated
Close/explicit completion, finalization faults, swallowed reentry and borrowed ownership.
No tests, build, runtime or network checks accompanied this source-only change; it is ordinary
compatibility authorship, not conformance certification or readiness/execution approval.

For ordinary documents, the private writer requires neither an explicit
`WriteStartDocument` nor an explicit `WriteEndDocument`: starting the root directly is allowed,
and `Close` finalizes and flushes. With an explicit omitted start,
no declaration bytes are emitted; with an explicit end, Close only flushes. The root end leaves
Content; private epilog whitespace/comments/PIs now preserve Content rather than reporting
Prolog. Before the root those operations report Prolog; inside it they report Content.
These are source corrections, not an executed native differential or wider state-machine claim.
DOCTYPE, general native converter/DOM compatibility, async and inherited XmlWriter helpers
remain unqualified. The finite private helper coverage below enables selected existing content
modes and CDATA splitting, not every experimental capability. Existing serializer/name guards
are untouched. This is not full parity, backend adoption, readiness, bounded-allocation,
performance, trimming or AOT evidence.

### Private literal element-layout capability (#9/#7; source only)

Only the Core private qualification factories opt into literal layout. In that mode the two
`WriteRaw` overloads accept only a nonempty sequence of XML S (space, tab, CR, LF), inside an
active element and with no open attribute. This supplies the primitive used by the existing
serializer `GetLayout`/`WriteLayout` controller without changing it or routing any public
serializer output to the candidate. No arbitrary raw markup, fragments, scalar tokens,
empty input, attribute data or outside-root raw whitespace is admitted by this capability.
The public adapter constructor signature/defaults and experimental `scalarRawText` disabled
and enabled behavior are unchanged; the Core-only call is conditionally excluded from the
experimental build.

Core's internal `LiteralElementWhitespace(ReadOnlySpan<char>)` requires lexical mode and an
active element, validates the entire nonempty span before closing/committing the current tag,
and emits literal UTF-8 bytes, including CR rather than `&#xD;`. Core has no open-attribute
state (attributes are whole-value operations); the adapter rejects open attributes before
calling it. The char-array overload checks null and overflow-safe slice bounds before forming
a span, then snapshots only that slice into an immutable string before any sink callbacks.
No new raw-size cap is imposed; the existing serializer controller's largest temporary layout
chunk remains 129923 UTF-16 units (`2 + 127 * 1023`), not a new adapter admission limit.
The internal span must remain stable through callbacks; both adapter paths supply immutable
strings. Normal tag validation, document-byte accounting, bounded encoding runs, callback
fences, terminal failure and primary escaping exceptions remain in effect. Invalid whitespace
cannot commit a pending tag; quota/sink failures can leave prior effects and never roll back.

This does not implement native automatic indentation or give converters a general raw API.
Private settings/declaration-transition/balanced-document support is limited to the policy
above; it does not qualify converters or general raw fragments. Base64 mode remains disabled;
finite QName and selected lexical helpers are described below. Private `WriteWhitespace`
at depth zero reuses existing
`DocumentWhitespace` for nonempty XML S (space/tab/CR/LF), emitted literally in prolog
or epilog before completion. Null normalizes to empty; private empty document whitespace
now consumes the same state transition without a Core call or destination output. It still
runs inside the adapter failure/reentry/completion fence. Inside elements and attributes the
existing ordinary text/whitespace behavior (including empty input) remains.
This is not outside-root `WriteRaw` permission: both raw overloads still require an active
element for literal layout and reject arbitrary fragments. Experimental-constructor instances
retain their old nonempty document-whitespace admission and depth-zero lexical Prolog reporting,
including in the epilog. Public token text/whitespace behavior, `DocumentWhitespace`,
default compact output, full-end tags and existing experimental raw-token limits are unchanged.
The capability is source-only, not executed layout qualification, converter parity or backend adoption.

No tests were authored or run, and no build/runtime/network command was run for this slice.
Fresh independent exact-patch source review and coordinator-authorized qualification remain
required for actual Core factories, options freezing/depth, exact bytes/characters, namespaces,
flush/close effects, borrowed ownership and sticky callback/failure behavior. Preserve all
old experimental/native oracles; historical gates do not verify this transport seam.

### Private ordinary lexical helpers (#9; source only)

Only the Core transport factory enables the existing `nameContent`, `nmTokenContent`,
`characterReferenceContent`, `predefinedEntityReferenceContent`, `binHexContent` and
`splitCDataSections` capabilities. Experimental constructor defaults, parameter positions,
opt-in semantics and old oracles are unchanged. Reference and binary helpers remain
**element-content-only**: open attributes reject. Private `WriteName` and `WriteNmToken`
now also accept ordinary attribute content through the same validated, escaped `Text` staging
path; namespace declaration values still reject. All these helpers reject prolog/post-root
content and completed documents. No reference strings are appended to attribute text
(which would escape the ampersand and change the value).

Source trace and finite coverage:

- The four `XmlSerializer.SerializeCandidate` output routes in `XmlSerializer.Candidate.cs`
  select `CreateCandidateWriter`, then the actual existing `WriteRoot`/`WriteElement` engine.
  Built-in scalars and Text members use `Scalar.Format`/`FormatDeclared` plus `WriteString`;
  attributes use `WriteAttributeString`, and serializer layout uses the narrow `WriteRaw` path.
  These helpers do not replace scalar formatting, select a generated fast path or alter public
  routes. Only an explicitly selected converter/DOM caller can exercise the added operations.
- Primitive inherited `WriteValue` calls that format through `WriteString` already reach the
  existing escaped `Text` path (including attribute staging); no typed override or new general
  object converter is added. This is not qualification of every object, list, QName, DateTimeOffset
  or inherited convenience overload, nor of exceptions occurring before virtual dispatch into `Run`.
- `WriteName` validates one NCName or exactly two NCNames separated by a colon, then calls
  `Text`; `WriteNmToken` validates nonempty Fifth Edition NameChar+ and calls `Text`.
  Neither resolves namespaces: unbound lexical prefixes are text, not new declarations.
  The pinned native `XmlWriter.WriteName` VerifyQName-to-WriteString trace and the common
  native differential test-source are recorded in [the experimental contract](FIFTH-EDITION-WRITER.md#optional-lexical-name-element-content).
  Fifth Edition-only name admission is not native grammar parity.
- `WriteCharEntity` and low-first `WriteSurrogateCharEntity` reuse Core `CharacterReference`:
  XML-legal scalars only, shortest uppercase hexadecimal `&#x...;`, with operand validation
  before tag commitment. `WriteEntityRef` reuses the exact five-name Core allowlist
  (`amp`, `lt`, `gt`, `apos`, `quot`), preserving reference spelling, never general entities/DTD.
  These do not have the same wire spelling as ordinary escaped character text.
- `WriteBinHex` validates the complete byte-array slice, then reuses bounded Core uppercase
  hex encoding for nonempty element data. There is no carry/modal state: later text/children
  remain allowed. Input must stay stable and disjoint from sink storage through callbacks.
  The existing `FifthEditionBinHexContentTests.Empty_slice_commits_start_and_matches_native_content_state`
  source explicitly records a native empty-slice difference: native can still emit `<r />`,
  whereas experimental Core text commitment forces `<r></r>`. Private empty slices therefore
  seal adapter attributes and enter Content **without** calling Core Text/BinHex or publishing
  a pending tag; end/full-end retain `<r />`/`<r></r>` respectively. The experimental empty-slice
  oracle is not migrated. Empty calls after earlier content do not remove that content.
- `WriteCData` now reuses `CDataSections`: `a]]>b` emits
  `<![CDATA[a]]]]><![CDATA[>b]]>`, preserving text rather than a single DOM node identity.
  Inputs without terminators retain the old section bytes, including an empty section for null/empty.
  Core validates the entire literal before committing the tag. Literal CR remains rejected rather
  than silently normalized; comment `--`/trailing `-`, PI `?>`/leading XML S and reserved-target
  constraints remain unchanged. No general DOM reproduction is established.

Concrete holds: the finite private QName scope is described below; it is not ordinary native
QName parity. `base64Content` stays off: its sequence fence permits only more slices or element
end (plus flush/observations), retains padding until end and rejects ordinary intervening content.
It cannot be advertised as native binary-helper sequencing. Attribute reference/binary helpers,
namespace-declaration helper values, arbitrary raw XML, DTD/general entities, automatic
close/completion, general converter/DOM handling and async remain outside this slice.
All enabled calls still pass through the existing `Run`,
Core validation/quota and borrowed-sink/reentry/failure/completion fences; no late fallback or
retry is added. Inherited helpers can validate, return or throw before virtual dispatch; no new
universal fencing guarantee is made.

This is source authorship and existing test-source comparison, not newly executed native evidence.
Fresh exact-candidate review and coordinator-authorized differential/regression checks are still
required, including private empty BinHex bytes/state/late-attribute rejection, retained attribute negatives,
name/token attribute content, CDATA split/readback, mixed helpers, namespace stability and sticky
sink/completion failures.
No tests, build or runtime checks were authored/run for this slice; prior gates do not qualify it.

### Private ordinary generated prefixes and alias selection (#9; source only)

Only nonnull-settings Core factory instances select this repair; the experimental constructor,
public token writer, default/direct-handler policy and public graph dispatch are unchanged.
Authority is the retained exact v10.0.8 `XmlWellFormedWriter.cs` at
`/var/tmp/stx-p3-native-v10.0.8-source-authority18/XmlWellFormedWriter.cs`, SHA-256
`e0a9117f0f31c02de7dd8d074ccce7bd977dc9f6f284147ad38837c5077a9168`:
`WriteStartElement` (423), `WriteStartAttribute` (599), `LookupPrefix` (1227),
`PushNamespaceImplicit` (1585), `PushNamespaceExplicit` (1665),
`LookupLocalNamespace` (1999) and `GeneratePrefix` (2011). The local hash was checked;
no network or runtime oracle was used.

The private adapter retains an ordered binding history alongside its per-element dictionaries.
Every new local implicit use, including a same-URI inherited use and an empty default use,
adds a slot. A new explicit binding also adds a slot; confirming an existing local binding
neither adds nor moves it. Element end restores the previous history length. Native special
`xml:lang`/`xml:space` calls skip the namespace push and update their contexts, but that branch
is selected from the prefix after null-prefix lookup, before empty-prefix URI inference
(native lines 654–730). An explicit empty prefix that later infers `xml` remains an ordinary
call: it records an implicit use and does not update XmlLang/XmlSpace. The private adapter
captures that branch separately from the final QName and clears it on attribute completion
or terminal failure. History shares immutable prefix/URI strings, retains only active scopes
and is not a whole-document namespace cache. Existing dictionaries still fence conflicting
uses on a tag.

Private URI-to-prefix lookup walks newest slot first. Like the pinned native implementation,
it stops at the newest URI match and returns null if that prefix has subsequently been
shadowed, rather than searching for an older alternative alias. Thus most-recent alias use,
not dictionary enumeration order, determines subsequent ordinary names. Special `xml`,
`xmlns` and initial empty-default bindings supply the native baseline slots. A namespaced
attribute uses the selected alias only if nonempty: a selected default or missing match
requires generation, even if an older nonempty alias exists. Generation starts at
`p{active-history-count}` (native `_nsTop - 2`), then tries that stem with decimal suffixes
`0`, `1`, etc. on collision with any active prefix. It is not a document-global counter;
popped child scopes do not permanently consume numbers. Explicit attribute prefixes that
conflict with an already-used local binding generate a fresh prefix; inherited-only bindings
may be rebound. Expanded-name duplicates still fail in Core before tag bytes are published.

Actual ordinary call forms were traced through `XmlSerializer.Candidate.cs` to
`XmlSerializer.cs:WriteElement`: `WriteStartElement(name, ns)`, mapped
`WriteAttributeString(p.Name, p.NamespaceUri, value)`, the same prefixless discriminator
attribute form, explicit `xsi:nil`, and ordinary `xml:space`/`xml:lang`. The private element
path distinguishes null prefix (look up an alias for a supplied URI) from explicit empty
prefix (use the default); null element URI resolves the chosen prefix, whereas explicit
empty URI does not inherit a default. Prefixless namespaced attributes infer an alias for
both null and empty prefix. Null attribute URI resolves a supplied prefix; an explicitly
empty URI leaves ordinary attributes unqualified. Reserved names/URIs remain validated.
This is not full native malformed/reserved-argument or exception-timing parity: for example,
explicit `xml:lang`/`xml:space` with an empty supplied URI still reject rather than normalize.
The existing strict lexical-value policy also remains: every resolved `xml:space`, including
an ordinary empty-prefix call, must trim to `default` or `preserve` and is emitted as that
trimmed token. Native ordinary calls do not apply that special-value validation/trimming;
this intentional stricter limit does not authorize updating the adapter's XmlSpace context.

Source trace, not new execution: `FifthEditionGeneratedPrefixTests` retains its experimental
`p1`/`p2` sequence and declaration-before-attribute bytes unchanged. Its analogous private
root-default/attributes sequence starts with one history slot, chooses `p1`, then `p2`,
reuses `p1`, and emits attributes before reverse-order automatic declarations. A child
records its element binding even when inherited, so allocation counts those uses; closing
it restores the parent's count. A root binding `p1` followed by a new-URI namespaced attribute
collides at stem `p1` and chooses `p10`, not the experimental global-counter `p2`.
For the source-derived sequence `WriteStartElement("", "r", "")`,
`WriteAttributeString("", "lang", XmlNamespace, "en")`, then
`WriteAttributeString("", "a", "urn:a", "v")`, the root records one empty-default slot;
the explicitly empty `lang` prefix infers `xml` on the ordinary branch and records the second
slot, leaving XmlLang unchanged. The last attribute therefore generates `p2`, not `p1`.
A null-prefix `lang` call with XmlNamespace instead resolves `xml` before branch selection,
skips Bind and updates XmlLang only after Core accepts the completed value. Explicit
`xmlns:xml` records a slot when no local xml use exists, but merely confirms an ordinary
local xml use without adding another slot; declarations never update language/space contexts.
Child scopes inherit contexts and bindings, record their own ordinary uses, then restore
parent history and contexts on close. Prefix clearing remains restricted to ordinary
nonreserved supplied prefixes with an empty URI; namespace-inferred `xml` is not cleared.
Invalid reserved bindings, lexical values, duplicates, quotas or Core failures remain inside
Run's sticky failure fence: attribute/branch/context state clears, and retained history cannot
be reused by a later call. Context publication still follows Core acceptance, not value staging.
`FormattingOptionsTests` still pins `xsi:nil="true" xmlns:xsi="..."`, and
`ByteMemoryScalarTests` pins `<blob xmlns="urn:bytes">AAEC/f7/</blob>`; neither oracle was
edited. The deferred Core declaration ordering and scope validation remain unchanged.

URI bounds precede comparisons; history/collision scans and comparisons charge the shared
namespace-work budget. Inferred QNames still pass complete name validation; URI staging,
attribute count/duplicates, pending escaped-byte reservations, failure/reentry fences and
borrowed-sink ownership remain in the existing paths. Private factory quotas remain the
previous compatibility maxima, not a new bounded-resource guarantee. No arbitrary raw XML,
missing-binding QName declaration, namespace suppression policy, converter/DOM generality,
additional cleanup/completion beyond the healthy finalizer above, or broader public selection
is added. Bound QName helpers use
the repaired lookup but retain their pre-existing attribute-use recording; mixed helper and
ordinary generation sequences are not claimed as native stack/byte parity.

No tests were authored or run, and no build/runtime check was run. Source authorship does
not establish native byte parity, conformance certification, readiness or execution approval.
Fresh independent exact-candidate review and coordinator-authorized differential/regression
checks remain required, including alias shadowing, inherited-use counts, collision suffixes,
null/empty forms, explicit promotion, xml contexts, duplicates and scope restoration.

### Private bound qualified-name content (#9; source only)

The Core-only transport factory now enables the existing `qualifiedNameContent` helper.
`WriteQualifiedName` shares NCName validation, URI/name/work quotas and shadow-aware
`LookupPrefixCore` with the experimental helper. It accepts element content and ordinary
attribute content only while an element is active; namespace declaration values still reject.
Private `WriteName` and `WriteNmToken` use the same context guard, retaining their existing
lexical validation without namespace resolution. The experimental constructor retains all
old defaults and opt-in semantics, including element-only helpers and its empty-namespace
lookup behavior; no experimental/native oracle was changed.

For private QName calls, null/empty namespace emits the validated local name without lookup,
even under a nonempty default namespace, matching the normal no-namespace helper operation.
This does not undeclare that default or promise no-namespace typed QName readback under it.
A nonempty namespace must already have a visible binding (including the implicit `xml`
binding or an active default). Missing bindings and the namespace-declaration URI reject
inside `Run` before content is appended. A shadowed ancestor binding is not eligible.
The private lookup now follows the pinned native history selection described above, including
its shadowed-match null result. Experimental lookup remains unchanged. Exact-candidate runtime
prefix/byte qualification is still required; the bound helper does not generate missing bindings.
Attribute QName content records its selected nonempty-URI binding with existing `Bind`, so a
later conflicting declaration on that tag rejects instead of silently changing the QName's
meaning. This records an already-visible use, not a new declaration. Name/token/QName
attribute text remains staged until `WriteEndAttribute`, which applies the existing
namespace/xml:space validation and Core whole-value escaping; no raw reference is staged.

Ordinary serializer namespace paths were traced in `XmlSerializer.Candidate.cs` and
`XmlSerializer.cs`: all four private output routes select `CreateCandidateWriter` and the same
`WriteRoot`/`RootName`/`WriteElement` engine. Root and member element namespaces reach
`WriteStartElement(name, ns)`; ordinary attributes reach `WriteAttributeString(p.Name,
p.NamespaceUri, formattedValue)`. The root discriminator uses `WriteAttributeString("type",
XmlTypeInfo.DiscriminatorNamespace, discriminator)` (`urn:system-text-xml:polymorphism:v1`),
and nil uses the explicit `xsi` prefix. The subsequent private prefix-selection repair above
changes alias inference/history, not serializer name admission: null-prefix element calls
can reuse an alias, namespaced attributes infer/reuse a nonempty prefix, and unqualified
attributes remain unqualified. Scalar/Text/member/discriminator values still use ordinary
formatted escaped strings, not QName helpers. The bound-helper slice alone did not change
those bytes; the subsequent private prefix repair remains source-only and does not broaden
generated/default/async routes or serializer name admission.

Native missing-binding attribute-value auto-declaration is not implemented: this finite helper
requires a binding rather than inventing one. Core accepts whole escaped attribute values,
not mixed raw reference events, so attribute `WriteCharEntity`, `WriteSurrogateCharEntity`
and `WriteEntityRef` remain rejected; appending their spellings as strings would change wire
and value semantics. Arbitrary raw/DTD and modal Base64 remain unsupported. All admitted
calls retain the shared completion, sticky failure/reentry, quota and borrowed-sink fences;
no fallback, rollback, broad converter/DOM compatibility or full native helper parity is claimed.

This is ordinary conformance source authorship only. No tests were authored or run; no
build/runtime/network operation was run. Fresh independent exact-patch review and later
coordinator-authorized qualification must cover bound/default/xml/empty namespace values,
ordinary attribute text, alias/shadowing/rebinding, missing-binding and declaration negatives,
unchanged serializer bytes, and terminal callback/completion behavior. Historical evidence
is not execution/readiness approval for this candidate.

## Explicit private synchronous qualification factory (#7; source only)

`XmlSerializerOptions.CreateCandidateReader(Stream|TextReader)` explicitly constructs the
Core-linked `System.Text.Xml.Internal.Reader.CandidateXmlReader` and returns the existing
`DepthLimitedXmlReader`. It validates nonnull input and freezes the actual options instance
before reading settings; it neither copies options nor selects a public backend flag.
Public `CreateReader`, default serializer reads and both asynchronous read families remain
native. Only the internal serializer qualification routes below select this seam; it does not
authorize adoption.

Both overloads map `AllowDtd` to `allowDtd`, `MaxCharactersInDocument` to `documentLimit`,
`MaxCharactersFromEntities` to `entityLimit`, and `MaxDepth` to `elementDepthLimit` AND the
wrapper depth check, without quota inflation or zero/unlimited substitution. Existing setters
admit positive character quotas and element depth 1–1024; `CharacterBudget` and the candidate
also validate them. Entity nesting and content-model nesting are separate explicit finite
ceilings of **64** (`CandidateEntityDepthLimit`/`CandidateContentModelDepthLimit`), not derived
from MaxDepth and not a claim of native acceptance/accounting parity. Buffer size remains4096,
base URI empty, XML11 and all four XML11 subprofile switches false. No input preloading,
subset observer, resolver, external retrieval or retry is installed. Existing restricted
standalone/PE and unresolved-reference policies remain candidate limitations.

Candidate provenance is established only by the typed wrapper constructor accepting the
actual private candidate, independently of `factoryNativeReader`. The original XmlReader
constructor retains injected-reader semantics, even for an injected candidate. Native
factories still pass `factoryNativeReader:true` and `trustedDtdSubset:AllowDtd`; injected
callers retain their previous defaults. Only the proven factory candidate skips the native
DTD name guard, DTD namespace correction/comparison work and declaration/BOM recheck:
`ReadDeclaration`/`XmlStreamTextReader.CompleteEncoding` and
`ReadStartElement`/`AddNamespace` already own candidate validation and normalized bindings.
The wrapper still rejects unresolved entity events (including every attribute-value segment),
checks element depth and the reserved xmlns element prefix before publishing a node, and
retains first-failure capture and typed-content/QName conversion guards.

Both factory provenances share operation exclusion around Read, Value and value chunks,
post-operation sticky-failure checks (including swallowed borrowed-input callbacks), guarded
cursor/navigation access and successful-node publication before chunks. Candidate chunks
are exposed only with DTDs OFF, just as the existing native factory contract requires;
injected readers gain no chunk capability. They copy already materialized values, not
incrementally scanned tokens, and do not establish bounded total memory or reduced peak
allocation. DTD-enabled readers keep inherited guarded collection, not direct inner chunking.
Both input overloads borrow their source: candidate Close releases parser/decoder state;
ParserInput never closes the TextReader and XmlStreamTextReader never closes the Stream.

Source trace: the seven synchronous owning serializer reads call public `CreateReader`;
`DeserializeAsync` and `ScalarAsyncEnumerator` use unchanged `ReaderSettings` plus native
`XmlReader.Create`. `ReadRoot` and converter/subtree paths retain `ThrowIfFailed` checks;
nil whitespace, discarded object text and mapped Text consumers select chunks through
`CanReadValueChunk`, not an assumed native identity. Candidate typed conversion still uses
inherited wrapper collection and the candidate's guarded QName resolver, never compound
unguarded inner reads. All original native/injected constructors and defensive checks remain.

**Deferred qualification:** no tests were authored or run, no build/runtime/network command
was run for this slice. Fresh independent exact-patch source review and coordinator-authorized
qualification must cover actual Core-linked Stream/TextReader factories, option identity and
freezing, positive quota/depth boundaries and separate64 ceilings, DTD-off chunk publication
and materialized-value behavior, DTD-on completeness/namespaces, typed/QName conversion,
borrowed ownership and sticky operation exclusion, while preserving all native/injected and
historical oracle coverage. Run final applicable regression before the separate build only
at that authorized gate; historical results below are not evidence for this seam.

## Private synchronous serializer qualification routes (#7/#9; source only)

`XmlSerializer.Candidate.cs` adds internal `SerializeCandidate` overloads for borrowed
Stream/TextWriter output and `DeserializeCandidate` overloads for borrowed Stream/TextReader
input. These are explicitly private qualification entry points, not a public backend switch.
Each transport has a runtime-Type/options route and a required-options/explicit-XmlTypeInfo
route. Typed generated definitions can be supplied as their base `XmlTypeInfo`; no generic,
context, string/span, owned-buffer or async convenience routes were added by that private
slice. Public signatures, native oracles and the generated UTF-8 fast path remain unchanged;
the subsequent bounded public scalar routing change is described above.

The source trace is the public synchronous Stream runtime-Type/metadata overloads in
`XmlSerializer.cs` -> `Prepare` -> transport creation -> `ReadRoot`/`WriteRoot`. The private
routes substitute only `CreateCandidateReader`/`CreateCandidateWriter` and reuse those same
binders, without another binding engine, graph preflight, metadata cache or transport wrapper.
Null guards precede root validation and preparation: input/output then Type for runtime-Type
routes; input/output then typeInfo then options for explicit definitions. Invalid root shapes
are rejected by `ValidateRootType` before freeze or transport creation. Null optional options
select the existing shared defaults; supplied options are the actual instance frozen by
`Prepare`, not a copy or options inferred from metadata/context. Explicit metadata declares
`typeInfo.Type`, remains authoritative for root/self references under the existing binder
rules, and is never inserted into the options cache. Other reached dependencies still use
those actual options, including configured resolver misses/wrong types and converter precedence.
There is no speculative resolver/converter probe, alternate owner, catch-and-retry or fallback
to native parsing/writing, even after partial I/O or user callbacks.

The bounded ordinary qualification contract is one complete XML 1.0 document using existing
scalar/nil binding, ordinary reflected or explicit/generated object metadata with mapped
elements/attributes/Text, namespaces, and the existing supported collection/dictionary shapes.
The common binders retain assignability, required/nullable/omission, case/unmapped-member,
construction/callback, cycle and registered root-polymorphism rules and their existing timing;
this does not extend any of those contracts. Indented element-only output uses the existing
serializer layout controller and the candidate's narrow XML-S literal-layout capability,
including effective xml:space suppression; no automatic native indentation is introduced.
These are contracts to qualify, **not executed acceptance or full native parity**.

Readers remain owned/disposed by the route while the source stays open. `ReadRoot` retains
its depth-limited-reader provenance, sticky `ThrowIfFailed` checks, root-name admission and
trailing `MoveToContent`/EOF validation before returning a result. Factory character/depth
quotas, independent entity/content-model ceilings, DTD prohibition by default, external-resource
denial and unresolved-value rejection are unchanged. Stream encoding detection and decoded
TextReader semantics are those of the candidate factories described above, not a new native
encoding-equivalence claim. Writers are owned by `WriteRoot`: successful disposal completes
and flushes the balanced candidate document without closing the destination; operation failures
retain the common best-effort disposal that cannot replace the primary exception. Final
completion/flush failures still propagate. Healthy settings-backed cleanup now finalizes
pending valid attributes/elements as described above; adapter terminal-failure fences remain
in force. No postfault flush, replay or rollback is added. Failure can freeze options,
consume input, emit partial output and retain model/collaborator effects.

Arbitrary converters (including inherited XmlReader/XmlWriter helpers), DOM/subtree fidelity,
raw fragments, binary/QName writer modes, unrestricted DTD/encoding profiles, diagnostics/state
parity and full native acceptance are not qualified. Common converter dispatch is deliberately
not bypassed or pre-scanned: unsupported adapter operations fail where reached, without retry.
Reader quotas are not output-byte or total-memory bounds; writer staging, materialized reader
values and user contracts retain their documented limits. No async/host, performance, trimming,
AOT, backend adoption or readiness approval follows from this source-only seam.

No tests were authored or run and no build/runtime/network command was run. Fresh independent
exact-candidate source review and coordinator-authorized qualification of actual routes,
options/metadata identity, admission/effect ordering, depth/EOF, layout, borrowed ownership,
flush and primary/sticky failures remain required. Historical gates below do not verify these
routes; preserve all old native/experimental oracles when adding that evidence.

## Current P3 decision update — restricted standalone EntityValue policy (#7)

Per [P3 issue decision](https://github.com/ChaseDRedmon/System.Text.Xml/issues/7#issuecomment-7178641748), superseding the earlier A3-P preference only for the restricted experimental standalone=yes profile: retain the eager final-binding check for raw syntactic general references in EntityValue before DTD publication, including unused/losing declarations. This checks names, not expansion. §4.1 expressly includes standalone=yes; §§4.4.7/4.5 require bypassed references remain unexpanded. This compatibility decision is not a definitive W3C interpretation, broader profile, certification or adoption approval. Do not rescan CharRef-generated ampersands. Actual content/CDATA/comment/PI and attribute/default inclusion remain context-sensitive. Preserve old A3-P controls as historical; verify raw versus CharRef-generated ampersands, used/unused/losing/relayed owners, attributes/defaults and buffers 1/7/64. Neither valid-sa-114 nor E13 alone decides this policy.

The E13 discovery reader already preserves unresolved content events and attribute/default segments. `DepthLimitedXmlReader` rejects unresolved values at the serializer boundary; these are not proposed new features. Neither representation nor rejection establishes production adoption.

## Historical follow-up: M23 A3-P — context-aware deferral and restricted standalone profile (#7)

Mapper [A3-P](https://github.com/ChaseDRedmon/System.Text.Xml/issues/7#issuecomment-6596755580) selects
compatibility-oriented deferral, not adoption of the eager M21/M22/M23 predicates. Raw general EntityValue
references remain bypassed until recognized by the real processing context; known-unparsed targets still
fail the retained ordered/final-first-binding check. Content, explicit attributes AND defaults still perform
strict actual lookups. No silent substitution, native retry or external access is introduced.

CandidateXmlReader explicitly excludes standalone=yes documents with successfully admitted PE references:
UnsupportedDtdProfile is raised after complete DOCTYPE syntax but before Dtd/default/DocumentType publication.
This includes empty/unrelated/nested/repeated PEs, not just relevant declarations. Earlier failures retain
precedence; prefix declaration/whitespace events are not document acceptance. Shared/preloaded-fragment
ReadModel is nonvalidating metadata, not whole-document/standalone proof. Full inclusion ancestry is NOT
implemented; the restriction prevents an unchecked success claim.

**487 focused/1835 full UNFILTERED cases passed**,0 failed/skipped; separate Release build0 warnings/errors.
The first focused run had486passes/1 stale raw-missing assertion failure; source/TRX/log preserved, original
input and bound counterpart retained in the independently reviewed correction. All1798 prior IDs remain,
37 added,0 retired,1440 Candidate/Dtd. Original valid114 now passes with unchanged bytes/hash/expectations.
Every one of7755 fresh Stream rows matches M22: perbuffer1706matches/1E13mismatch/11policy/867skips.
Versus M25 only valid114 acceptance and not-wf-sa-077 diagnostics change (three buffers each). No profile
exclusion corpus rows occurred; fixtures—not corpus outcomes—exercise the restriction. All939 decoded-name
facts remain; new Status field means the raw report differs. Accounting/matches are not certification.

[Evidence](evidence/entityvalue-context-deferral-summary.json), VERIFICATION.md checkpoint31. This is not
a normative resolution of the §4.1/bypass tension, standalone-validity waiver, E13 fix or production adoption.
The following historical M21–M23 narratives/failed evidence are preserved but superseded as current policy.

## Historical held follow-up: milestone23 — internal/no-PE binding and CDATA regression (#7)

M23 extends the missing-binding predicate to `standalone || !HasParameterEntityReferences` at completed
model publication. Initial544 focused/1726 full cases and separate clean Release build passed, but the
full Stream report comparison exposed **valid-sa-114** acceptance→rejection at all three buffers. Its
GENERAL entity contains `<![CDATA[&foo;]]>`; the unchanged valid corpus and native reader produce literal
`&foo;`, while the eager raw-EntityValue ledger rejects it at3:22 before inclusion. This is not E13 or a
PE-owner exemption problem. Corpus inputs, hashes and expectations remain untouched.

A separately reviewed pinned-original acceptance check now **fails (1 case, exit1)** after the native
oracle succeeds. M23 is NOT complete; initial passing tests were insufficient because discovery checks
accounting/buffer consistency, not zero or no-new mismatches. Independent triage found no authoritative
erratum resolving literal §4.1 versus bypass §4.4.7/§4.5/corpus/native behavior. Request mapper guidance;
do not infer a CDATA-specific shortcut or weaken external denial. Revisit M21/M22 eager standalone policy
under that same distinction. Preloaded fragments also do not establish whole-document PE-history facts.

Stream discovery now reports1705 matches/2 mismatches/11 policy/867 skips per buffer, with E13 retained;
only not-wf-sa-077 additionally changes diagnostics. Decoded-name report is byte-identical M22. Preserved
initial source/gates and current failing check: [evidence](evidence/internal-subset-entityvalue-summary.json),
VERIFICATION.md checkpoint28. No production adoption, final green gate or renewed production/seed/API/
performance/AOT/CI verification is claimed. Further mapped issue work can proceed independently.

## Historical local follow-up: milestone22 — standalone raw-EntityValue missing-binding check (#7)

M22 supersedes M21's missing-target deferral ONLY for standalone=yes recognized raw EntityValue references
outside actual PE frames, excluding the five predefined names. Completed first-GENERAL-binding lookup now
rejects a missing target at the saved opening '&'. This applies to unused/losing general or parameter owners
physically declared at root. Forward root declarations still satisfy lookup; a parameter-only or differently
spelled name does not. No replacement expansion, rescan, input access, charge, callback or new policy state.
Known-unparsed and M21 PE-origin diagnostics are unchanged. This is XML §4.1 through productions9/67/68;
bypass in §4.4.7/§4.5 leaves syntax unexpanded, not exempt from declaration checks. Declaration failure has
no UnresolvedReference record: publication cannot invent occurrence-time expansion/PE-history facts.

Initial focused **334 passed/6 failed**. The six M20 standalone=yes × Content/AttributeValue × PE-order
fixtures contain raw missing references in EntityValue; the new declaration failure correctly precedes
body use and the old expansion-record expectation. An initial review missed that interaction. Retained
failed four-file source ZIP/TRX/log/exit record and saved the actual M20 fixture before editing. Corrected
six expected phases without changing any27 theory IDs/inputs; all21 other occurrence expectations remain.
Together with two M21 same-input acceptance-to-rejection corrections, **eight prior expectations change**,
not eight retired IDs. Added four separate direct-use controls to retain post-DTD expansion-record coverage,
plus an exact consumed-cursor assertion following independent review. No behavior-source gate fix.

**31 correction/control,344 focused,1676 full opt-in cases passed**,0 failed/skipped; all1630 prior IDs
retained,46 added/0 retired,1352 candidate cases. Separate Release build0 warnings/errors. New46=44 rows
across11 theories+2 facts, including12 owner/PE-order rows ×6 TextReader/Stream/chunk/buffer configurations
(72 inner trials) and4 direct-use rows ×6 (24 trials), not additional xUnit cases. Coverage includes all
predefined names without declarations, actual PE-frame exemption, first bindings/ordinal Unicode names,
CharRef and unexpanded/non-EntityValue contexts, both publication exits/exact quotas, source failure identity,
swallowed reentry, terminal ownership/no extra I/O. Fresh four-file pre-gate diagnostics contain no errors;
not solution-wide IDE cleanliness. [Evidence](evidence/standalone-missing-entityvalue-summary.json);
VERIFICATION.md checkpoint25.31 of33 prior C# test files unchanged; only the two expectation fixtures differ.

Production/seed/API/Stream/decoded reports remain byte-identical M21. Perbuffer1706matches/1E13/11policy/
867skips is discovery, not certification or acceptance improvement. No normalization defect was established
in the inspected ATTLIST/default paths; they are unchanged. Missing raw targets still defer in non-yes and
actual PE contexts; internal-only/no-PE non-yes WFC enforcement remains incomplete. Expansion-time standalone
inclusion provenance, content AND attributes/defaults unresolved-value representation, E13/unread-PE, full
validity/declaration-order policy and adoption remain open. No production/generator/tool/project/pin/dependency
change, native differential/parity or remote mutation. Overall goal remains incomplete.

## Historical local follow-up: milestone21 — standalone raw-EntityValue declaration-origin check (#7)

For standalone=yes, recognized raw general references in EntityValue outside a PE now fail publication
if their completed first-binding target declaration came from a PE (except the five predefined names).
This implements a narrow XML §4.1 Entity Declared WFC slice, not the separate §2.9 validity constraints.
It applies even to unused/losing owners and parameter owners whose literals are physically outside a PE.
Parsed external targets are included without accessing them. Same-token unparsed errors keep precedence;
across tokens, the first offending recognized reference wins. No replacement text is expanded or rescanned.

ReadModel receives already-committed Standalone==true from the document reader and passes a local boolean
through both publication exits; no mutable policy property or duplicate declaration/encoding commitment.
The existing reference ledger gains an occurrence-frame boolean. ReadAll() retains its arity/default
non-yes context. Missing raw targets, cycles and root-declared unused external targets remain deferred.
CharRef-produced ampersands are not rescanned; references actually recognized in PE frames are exempt
from this check. This does not settle expansion-time inclusion provenance in content/attributes/defaults.

Initial focused gate **274 passed/24 failed**: all new matrix fixtures expected DOCTYPE immediately after
XML declaration, ignoring an intervening CRLF whitespace event. Retained the failed three-file source ZIP,
TRX/log/exit record. Added one positive whitespace Read/type/value assertion, preserving all XML, expected
rejections and other assertions; independent correction review clear. Corrected24 then focused298 and
full1630 passed,0 failed/skipped; all1578 prior IDs retained,52 added/0 retired,1306 candidate cases.
Separate Release build0 warnings/errors. All32 prior C# test files unchanged. New52 cases cover storage,
order, owner/duplicate kinds, first bindings, predefined exemptions, PE occurrence, both publication exits,
exact quotas, source/syntax/encoding precedence, inert identifiers and terminal ownership/no further I/O.
[Source/test/failure evidence](evidence/standalone-entityvalue-summary.json); VERIFICATION.md checkpoint24.

Initial whitespace-normalization research advice was withdrawn after tracing direct StringBuilder appends;
no change relied on it. An expansion-time current-frame guard was not approved because nested inclusion
context remains unresolved; the implemented raw-reference scope avoids that inference. Pinned native
DtdParser does look up bypassed references, but does not establish this completed-model provenance check;
no native behavioral parity claim or differential execution was made. Production/seed/API/Stream/decoded
reports remain byte-identical M20; perbuffer1706matches/1E13/11policy/867skips remains discovery. No production,
generator/tool/project/pin/dependency or remote changes. Full standalone/Entity Declared policy, E13 and
adoption remain open.

## Historical local follow-up: milestone20 — unresolved general-reference occurrence diagnostics (#7)

The shared general-reference helper now distinguishes content, explicit attributes and ATTLIST defaults
from deferred EntityValue processing. Missing bindings still throw MalformedSubset, but the retained
ParserFailure.UnresolvedReference records the exact name, use-site context, opening '&' location,
successful PE-admission history at that occurrence and current-frame PE status. Nested general expansion
inside a PE default has current-frame PE=false, not inherited declaration ancestry. Standalone remains
separate reader metadata. No WFC/validity classifier, empty substitution, permission or unread-PE policy
is added; complete declaration-order/visibility and unresolved value representation remain open.

Original E13 contains **content** &ent2; at **7:6**. The previous shared 'attribute-value' label and 7:12
cursor were misleading diagnostics, not evidence of an attribute reference. New tests pin its original
252 bytes/SHA and consume at most253 bytes for snapshot verification. E13 still rejects and remains a
mismatch. Stream discovery has identical expectations/outcomes/source hashes for all7755 rows, with only
30 Reason strings changed across10 IDs. No accounting/policy/skip outcome is promoted to conformance.

**246 focused/1578 full opt-in tests passed,0 failed/skipped**; all1521 prior IDs retained,57 added/0 retired;
1254 candidate cases. Separate Release build **0 warnings/errors**. New57 cases comprise56 non-corpus and
one opt-in real-E13 case, including27 context/standalone/PE-order rows across TextReader/Stream and actual
source chunk limits plus parser buffers1/7/64. Declaration text order is not expansion order: a PE after a
reference in deferred EntityValue runs before later document use, but a failing default cannot see future PEs.
Checks include fixed/tokenized defaults, current-frame origins, first binding, forward/bypassed/CharRef
behavior, no fabricated metadata on unrelated errors, no append/erasure/extra expansion, saved diagnostic
versus consumed position, terminal retention/no extra I/O/charging and caller ownership. No gate failed;
independent design/source/acceptance reviews completed. An unexecuted malformed sibling '/ >' fixture was
corrected to '/>' before acceptance review. [Source/test/evidence](evidence/unresolved-reference-summary.json).

Production1398/320/867/0 and unchanged seed736errors/12warnings/9hidden remain expected exit1, byte-identical
M19. API1086 NotAssessed/one forwarder and decoded-name report remain byte-identical. Candidate perbuffer
1706matches/one E13/11policy/867skips is unchanged. No production/generator/tool/project/dependency/pin changes,
performance/NativeAOT/adoption/full conformance claim or remote mutation. Later runtime/generator/API work
in milestones15–19 is recorded separately in VERIFICATION.md; it did not adopt the candidate parser.

## Historical local follow-up: milestone14 — PE-reference and explicit standalone metadata (#7)

The internal model now distinguishes unused PE declarations from successfully admitted PE references:
HasParameterEntityReferences is set only after the shared expansion gate succeeds, including empty and
nested PEs, then copied at both model-publication exits. No-subset DOCTYPE supplies false. No invocation
ledger, source rescan, new collection or permission decision is added. The internal document reader now
retains Standalone as null/true/false for omitted/yes/no. It commits only after complete declaration and
Stream encoding validation. Committed metadata survives EOF, later errors and Close like existing Dtd;
it describes parsed portions, **not full-document success**. Existing Dtd publication before DOCTYPE's
final '>' check is unchanged. Production and the local M13 public-reader bridge are untouched.

**53 focused tests passed**, then **1352 full opt-in tests passed,0 failed/skipped**, all1299 prior IDs
retained,53 added/0 retired;1197 candidate-side cases. Separate Release build **0 warnings/errors**.
Pre-execution review fixed a fixture expecting a throw instead of terminal input.Read()=-1; Rider found
two public-theory internal-enum accessibility errors, fixed with constant code names/local enum parsing.
No functional gate failed. Checks cover false positives, nested/repeated/empty PE use, first bindings,
PE/general namespaces, both publication paths, ReadAll projection, readonly metadata/no I/O/no charging,
DTD default application, standalone syntax/lifecycle/encoding atomicity, source exceptions/ownership,
exact quotas and unchanged strict missing-reference handling in content AND attributes/defaults.
[Evidence/source hashes](evidence/dtd-policy-metadata-summary.json); VERIFICATION.md checkpoint17.

This is a dependency slice, **not full PE/standalone policy or an E13 fix**. Direct XML §4.1/§5.1 reading
was used instead of inaccurate research paraphrases; policy still needs contextual declaration visibility,
unread-PE handling and coherent unresolved content/attribute/default values, not an empty fallback.
Stream/decoded reports remain byte-identical M13: perbuffer1706 matches/one E13 mismatch/11 policy/867
skips, all2585 IDs×3 accounted for—not zero-mismatch conformance. Production1398/320/867/0 and seed
736errors/12warnings/9hidden remain failing, both expected exit1. Wider API/generation/adapters/token,
coordinated names/performance/AOT/adoption remain open. No commit/push/GitHub mutation/deployment/spending.

## Historical local follow-up: milestone13 — public reader namespace/default metadata bridge (#7)

Both public XmlSerializerOptions.CreateReader factories now preserve IXmlNamespaceResolver through the
shared depth-limited wrapper: two direct native delegates, with existing LookupNamespace retained.
Inspection also found IsDefault inherited the always-false base implementation; it now forwards native
DTD-default attribute metadata. Native parsing, consuming paths, quotas, external denial and caller
ownership are unchanged. This does **not** adopt the experimental parser or fix E13/Fifth Edition names.
Only DepthLimitedXmlReader.cs changes behavior; XmlSerializerOptions.cs adds interface XML documentation.
All33 M12 candidate/source/provenance files are unchanged and their archive is preserved.

Initial focused gate: **27 passed/2 failed**. Both new document-quota fixtures wrongly expected Read()
to throw; native initialization rejected the same71-character input at the factory before any wrapper
existed. Corrected only the fixture to assert factory rejection, quota32, unchanged AllowDtd=true,
exact native message and open inputs. Failed source/TRX/log are retained; affected correction **2 passed**.
Independent review then identified potentially vacuous no-read counters. Added positive counter baselines
and reran the full gate/build; these instrument the native synchronous array-read paths, not every possible
input operation. Unsupported-inner fallback is source-reviewed only; public factories cannot inject it.

Final opt-in gate: **1299 passed,0 failed/skipped**, all1270 prior IDs retained,29 added/0 retired;
1144 candidate-side cases unchanged. Within the new fixture draft,27 IDs retained/two failed rows replaced.
Separate Release build **0 warnings/errors**. Coverage includes both factories, normalized default namespace
attributes/IsDefault, scope/lookup/navigation, detached snapshots, QName conversion, failure/close contexts,
ownership and guard/quota/external denial. Converter unused-inherited-prefix subtree behavior remains open.
[Evidence/source hashes](evidence/reader-namespace-bridge-summary.json); VERIFICATION.md checkpoint16.

Candidate Stream/decoded reports remain byte-identical M12: all2585 IDs×3 accounted for, perbuffer1706
matches/one E13 mismatch/11 policy/867 skips—not zero-mismatch conformance. Production1398/320/867/0
and seed736errors/12warnings/9hidden remain unchanged failing reports, both expected exit1. Full PE/
standalone, unresolved content AND attribute/default references, remaining API/generation/adapters/token,
performance/AOT and adoption work remain open. No commit/push/GitHub mutation/deployment/spending.

## Historical local follow-up: milestone12 — namespace resolver API (#7)

Added IXmlNamespaceResolver to the internal candidate using two direct delegates to its existing
XmlNamespaceManager—no new state, namespace parser, cache, dependency or URI/resource I/O. This enables
scope snapshots and reverse lookup for existing normalized/DTD-defaulted bindings and inherited QName
conversion. Snapshots are detached mutable dictionaries; edits cannot rebind the reader. Read-only queries
do not advance input, budgets, chunk offsets or entity frames. Candidate fault/Close intentionally clear
live context; this is not native post-error parity. Production factories remain unchanged.

Initial focused gate: **31 passed/1 failed**. The new subtree fixture incorrectly expected an unused
inherited prefix on the subtree root. Local framework inspection and then actual native/candidate traces
showed both wrappers reconstruct scope: explicit root declarations remain; inherited prefixes are
synthesized as encountered names need them. The same input now captures both complete traces before
asserting equality, with drain and early-close paths. **No parser change or corpus expectation change**
was made for this fix. Failed evidence is retained; the two affected replacement cases passed.

Final gate: **1270 tests passed,0 failed/skipped**, all1237 prior IDs retained,33 new namespace cases;
1144 candidate-side cases. Separate Release solution build **0 warnings/errors**. Independent source/
security, fixture-fix and acceptance reviews approved. Checks cover all scopes/lookup edges, detached
snapshot isolation, namespace attributes/value chunks, DTD defaults, QName/subtree integration, four
candidate-only Fifth Edition prefixes and terminal ownership/no I/O/no charging. Not full API/DOM parity.
[Evidence/source hashes](evidence/candidate-namespace-resolver-summary.json); VERIFICATION.md checkpoint15.

Stream/decoded-name reports remain byte-identical to M11; corpus perbuffer1706 matches/one E13 mismatch/
11 external-policy/867 catalog skips (all2585 IDs×3 accounted for). Accounting success is not conformance.
Production and seed remain unchanged failing baselines. E13 content/attribute/default representation,
full PE/standalone policy, remaining API/generation/adapters/token/optimization/AOT/adoption work stay open.

## Historical local follow-up: milestone11 — cached synchronous value chunks (#7)

The experimental XmlReader now implements ReadValueChunk/CanReadValueChunk for value-bearing nodes,
including attributes/value Text, text/CDATA/whitespace, comment/PI, declaration and DOCTYPE. It copies
UTF16 from existing strings with a node-local cursor; no duplicate parser, pooled lifetime or dependency.
Values are **already materialized**. This is API compatibility, not bounded-memory value streaming,
zero-copy tokenization, async support or a performance improvement.

Cached-value behavior follows the pinned .NET10.0.8 reader: native argument precedence and overflow-safe
bounds; no returned trailing high surrogate; failed navigation retains offsets while successful selection
resets them. Observing Value trims the current backing value to the unread suffix; an attribute lookup
sees that trimmed value only after Value was observed. Attribute-value Text is independent of its parent.
Too-small surrogate capacity raises terminal XmlException-derived ValueChunkCapacity; invalid arguments
are nonterminal. Shared failure cleanup preserves the old Read path and never disposes caller sources.
Chunk reads perform no input I/O, charging or entity-frame transition; source reentry remains fail-closed.

**52 focused tests passed**, then **1237 full-suite tests passed,0 failed/skipped**. All1185 prior IDs
retained,52 added (44 API/native-differential cases,8 security cases);1111 candidate-side cases. Separate
Release solution build **0 warnings/errors**. Source/security/acceptance reviews approved. Worker fixture
errors were corrected before execution; no functional gate failed. Cached-value native comparisons cover
all supported value kinds, surrogate backoff/destination writes, cursor mutation, navigation, metadata,
helpers and a subtree wrapper—not exhaustive streaming/async/binary/full API/DOM equivalence.

[Evidence/source hashes](evidence/candidate-value-chunks-summary.json); VERIFICATION.md checkpoint14.
Bounded Stream discovery and decoded-name reports remain byte-identical to M10: all2585 IDs×3 accounted
for, perbuffer1706 matches/one E13 mismatch/11 policy outcomes/867 skips. The accounting pass is not
conformance; E13 content/attribute/default unresolved-reference semantics are still open. Production
corpus and original seed remain byte-identical failing baselines. No production factory adoption,
GitHub mutations, commits/pushes, release, spending or expanded external-resource permissions.

## Historical local follow-up: milestone10 — deferred EntityValue unparsed-reference diagnostics (#7)

Implemented XML §4.4.9's EntityValue error check before publishing the nonvalidating model. Recognized
unexpanded general-reference tokens retain their opening location in a flat ledger; both EOF and bracket
publication exits check the completed first-binding general dictionary. Forward targets, losing duplicate
owners and unused general/parameter owners are covered. Unparsed targets raise terminal MalformedSubset
at the saved '&', including already-popped PE invocation locations. No model/DOCTYPE event is published.

The check does not expand entities, read input, perform URI/resolver/native I/O or charge characters again.
It does **not** scan replacement text: CharRef-created '&' is data in that pass; only a later PE invocation
parsing a complete declaration can turn it into a recognized token. A direct-token ledger suffices—no
recursive dependency graph is needed. Memory is proportional to charged declaration syntax, not fixed
or proven faster. Missing, parsed-external and unused cyclic references remain deferred; actual-use
unparsed/external/recursion guards and default DTD prohibition are unchanged.

XML calls this an **error**, not a new mandatory well-formedness/validity constraint. The original E55
fixture remains TYPE=error and catalog-skipped by the common discovery profile. A separate optional test
pins its174 original bytes/SHA256, reads at most175 bytes and verifies the candidate's chosen diagnostic
at line3,column16 through Stream input at buffers1/7/64. No catalog expectation or downloaded byte changed.

**1185 tests passed,0 failed/skipped**, including **41 new cases** (40 always-on,one optional E55 test);
all1144 prior IDs retained,1059 candidate-side cases. Focused runs40 then41 passed; separate Release
solution build **0 warnings/errors**. No functional gate failed. Independent source/security/acceptance
reviews approved; one E55 column assertion was corrected before execution. Worker PE fixtures were
corrected before testing, with the quota and syntax-precedence cases reviewed against actual flow.
[Evidence/source hashes](evidence/entity-value-references-summary.json); VERIFICATION.md checkpoint13.

E13 still requires a coherent unresolved-reference content **and attribute/default** representation,
not permissive standalone=no behavior or silent empty replacement. Bounded Stream discovery reran:
per buffer1706 matches/one E13 mismatch/11 external-policy outcomes/867 catalog skips (all2585 IDs;
7755 total rows), unchanged from M9. The discovery xUnit pass is not zero-mismatch conformance.
The313 name IDs still accept through Stream and the separate decoded probe (939 parses each).
Production and seed remain byte-identical failing baselines. Wider PE/standalone/unrestricted/canonical/
diagnostic/fuzz/API/DOM/converter/performance/AOT and coordinated-name adoption gates remain open.

## Historical local follow-up: milestone9 — bounded Stream corpus discovery and DTD error classification (#7)

Added an optional test-only accounting/discovery probe over the unchanged W3C catalog, not a claim of
full conformance. It uses the candidate Stream constructor exclusively on original bytes, with no
predecoding, native parser retry, source rewriting or changed catalog expectations. Native parsing
loads trusted catalog metadata only; the existing explicit manifest-pinned path overlay repairs nine paths.

All2585 IDs are accounted for at buffers1/7/64 (7755 report rows). Shared manifest selection skips867
cases per buffer;1718 are actually attempted. Final per-buffer results:

| Result | Cases |
|---|---:|
| Expected accept/reject matches |1706|
| Mismatch: rmt-e3e-13 |1|
| External-resource policy (not pass) |11|
| Catalog skip (not pass) |867|
| Unsupported / harness / unexpected errors |0|

The1706 matches comprise594 valid accepts,172 validity-only invalid accepts and940 not-wf rejects.
The sole mismatch is validity-only invalid E13: a missing general entity after an internal PE reference
remains a strict parser rejection. Correct nonvalidating unresolved-reference reporting requires a real
node/attribute contract, not silent empty expansion; that work is **not** hidden or completed here.
Compared by case ID,319 production mismatches match in the candidate;11 native negative passes instead
hit the candidate's stricter external-access policy. This is profile evidence, not superiority certification.

Initial discovery had1689 matches/17 unsupported/one mismatch/11 policy/867 skips per buffer.
All17 unsupported cases were inspected against source hashes and XML[28b]/[29]: conditional sections
forbidden in internal context, stray tokens or invalid declaration keywords. Three shared guards now
throw structured MalformedSubset; preserved legal-keyword-prefix EOF remains TruncatedToken. Removed
the dead generic Unsupported helper and tightened the existing malformed-document assertion. Across
all51 changed case/buffer outcomes, original source hashes/categories/expectations stayed unchanged.
All313 triaged Fifth Edition names now accept through Stream input (939 inner parses) as part of discovery.

Gate: **1144 tests passed,0 failed/skipped;1018 candidate-side cases**. All1116 prior IDs retained;
28 added (20 grammar,seven snapshot-boundary checks,one optional corpus-accounting case). Initial
accounting run8 passed; post-fix affected run281 passed; separate Release build **0 warnings/errors**.
An accounting-test pass does **not** mean all7755 rows are parser passes or zero mismatches.
Independent review found/fixed unbounded probe input loading before execution; reads now stop at16MiB
plus one detection byte. Snapshot copy/decoder/token allocations are additional bounded memory.
Unknown parser exceptions cannot be negative-test passes; catalog and candidate quota settings are
reported separately. Unset configuration skips; an explicitly invalid root deliberately fails (both checked).

[Evidence/source hashes](evidence/candidate-corpus-summary.json); VERIFICATION.md checkpoint12.
Production corpus remains1398/320/867/0 and original seed736 errors/12 warnings/9 hidden (exit1;
reports byte-identical). No src/tools wiring, commits/pushes/GitHub changes or corpus vendoring.
Remaining: E13/unresolved-entity and full PE/standalone policy, unrestricted profiles, canonical/
diagnostic/fuzz/API/DOM/converter/integration, coordinated names, performance and AOT verification.

## Historical local follow-up: milestone8 — inert external/unparsed ENTITY metadata (#7)

The experimental nonvalidating DTD model now records SYSTEM/PUBLIC parsed external entities and
NDATA unparsed entities, without creating/resolving URIs or fetching data. This changes the candidate's
previous stronger unused-declaration policy, not production factories or external-access permission.
- PUBLIC requires a whitespace-separated system literal; NDATA is general-only and whitespace-separated.
  Shared notation literal scanners retain reference text/public spacing, check XML/Pubid characters,
  normalize source EOLs and reject literal system fragments. '%23' is never URI-decoded.
- Immutable metadata appends PublicId/SystemId/NotationName and preserves opening-markup origin.
  Empty IDs remain external; empty Text is not replacement data. First binding wins across all three
  entity kinds, with separate general/PE keys; ignored duplicates still parse. All five predefined
  general entities must remain internal, including ignored duplicate declarations.
- Shared PushEntity rejects unparsed references as MalformedSubset and parsed external references as
  ExternalResource BEFORE recursion/depth/quota/invocation/frame changes. Covers content, attributes,
  defaults and PE references, including indirect and empty-ID cases. No successful empty expansion.
  DTDs remain prohibited by default; external DOCTYPE and actual external PE access remain denied.
  No skipping an unread PE or processing declarations after it is introduced.

Final gate: **1116 passed,0 failed/skipped;990 candidate cases**. Added83 dedicated cases (15 model,
68 security); six obsolete unused-declaration expectations were renamed/replaced using byte-identical
fixture strings checked against the preserved M7 archive. TestId comparison:89 added,6 retired,
1027 retained,net+83. Separate Release solution build **0 warnings/errors**.
First gate had1114 passes/2 failures: worker fixtures expected the reference error immediately after
DOCTYPE, before the intervening root start event. Added explicit root-event assertions, retained the
actual ExternalResource expectation, and reran the two affected rows then the full suite. Failed
artifacts remain preserved. No parser relaxation or input rewriting was used to fix that failure.
Independent design/source/security/acceptance and cursor-fix reviews approved within scope.

A bounded native XmlDocument PUBLIC/unparsed/notation metadata fixture makes zero GetEntity calls;
this is not general DOM integration or external-resource support. The existing decoded-name corpus
again passes313 cases/939 parses, not a new Stream/full-conformance profile. Production corpus remains
1398/320/867/0; seed audit736 errors/12 warnings/9 hidden (both exit1, reports byte-identical to M7).
[Evidence/source hashes](evidence/dtd-external-summary.json); VERIFICATION.md checkpoint11.
All work remains local/uncommitted/unpushed; no src/tools or GitHub changes.

Remaining: complete nonvalidating entity-declaration/standalone/unread-PE semantics (including E13),
declaration-time unparsed EntityValue reference diagnostics, wider Stream/corpus/canonical/diagnostic/
fuzz/API/integration gates, and coordinated whole-library names. No validation, performance or AOT claim.

## Historical local follow-up: milestone7 — strict encoding-aware Stream input (#7)

Added an internal Stream constructor and an owned, non-owning-of-source TextReader bridge. Production
factories remain unchanged; the candidate is still internal, nonpackable and referenced only by tests.
- Strict BCL decoders support UTF-8, UTF-16LE/BE, UTF-32LE/BE, ISO-8859-1 and US-ASCII. The exact
  case-insensitive declaration allowlist also includes generic UTF-16, UTF-32 and ISO-10646-UCS-4.
  Unknown names, EBCDIC and unusual UCS-4 byte orders fail explicitly; no provider registration/discovery,
  permissive replacement, native retry, external transport override or URI/resolver access.
- BOM/signature detection distinguishes UTF-32 before UTF-16. Generic UTF-16 requires a matching BOM;
  BOM-free explicit endian UTF-16 requires a matching declaration. UTF-32 requires a declaration even
  with a BOM; generic UTF-32/UCS-4 resolves to the detected order. Contradictions, including UTF-8 BOM
  plus ISO-8859-1 declaration, are fatal. This is a bounded encoding profile, not all XML encodings.
- The existing declaration parser consumes and validates its final '?>' before selecting the decoder.
  Preselection returns one scalar at a time, without decoding or reading payload beyond the declaration.
  No prefix replay, detached reparse or quota reset. Non-declarations select before large first-node
  bodies. EOF flush rejects incomplete/illegal sequences; supplementary pairs survive request size1.
- The same ParserInput charges decoded UTF16 units, including declarations and all PE/default/general
  expansions, excluding the BOM. Byte storage is bounded (4096 bytes plus two staged UTF16 units);
  normal byte read-ahead is not a byte quota. ParserInput's one-excess-character admission remains.
  Constructor/close perform no source I/O, seek or property query. Caller Stream and TextReader stay open.
  Every raw read checks callback state before another read; escaping source exceptions keep identity.

Gate: **1033 tests passed,0 failed/skipped;907 candidate cases**. All832 prior IDs retained;201 new
(127 encoding matrix/native-trace cases,74 stream input/security cases). Separate Release build
**0 warnings/errors**. Independent design/source/security/acceptance review preceded execution.
Fixed a design gap (return first scalar, not two ASCII characters across '?>'), two worker expectations,
then an editor xUnit2013 assertion error before the behavioral gate. No behavioral gate failed.
Seven canonical ASCII-name encoding traces match native parsing; Unicode/BOM/endian/quota/error cases
have explicit expectations, not a native fallback. The existing decoded-name corpus still passes
313 cases/939 inner parses; this is **not** a Stream corpus or full encoding certification.

[Evidence/source hashes](evidence/candidate-stream-summary.json); VERIFICATION.md checkpoint10.
M6's corrected21-source checkpoint remains preserved and hash-verified. Production corpus remains
1398/320/867/0; unchanged seed remains736 errors/12 warnings/9 hidden (both exit1; reports unchanged).
No src/tools changes, commits, pushes, GitHub updates or issue closure.

Next: wider Stream/candidate corpus and encoding-negative coverage, remaining nonvalidating
PE/external/standalone policy, full reader/DOM/converter/async/chunk/binary contracts and integration.
No general performance, AOT, whole-library Fifth Edition or full conformance claim.

## Historical local follow-up: milestone6 — Fifth Edition candidate names (#7)

The internal reader/DTD scanner now shares explicit XML1.0 Fifth Edition scalar intervals [4]/[4a]:
- NCNames for entities/references, PIs and notations; QNames for document/DTD element and attribute
  names; Nmtokens allow colon/continuation-only characters initially. No Unicode-category heuristics,
  normalization, native parser retry, name rewriting or generated Unicode tables.
- Supplementary names through U+EFFFF work across root refills, preserving UTF16 quota accounting.
  Lone/malformed surrogates and name-range holes reject structurally, never as unsupported exemptions.
  Entity-frame surrogate/token boundaries and source failure/reentrancy behavior remain intact.
- Twelve obsolete ASCII-only unsupported expectations were renamed/replaced by positive checks using
  the **same inputs**. Added83 name cases plus one optional corpus case:96 new test IDs,12 retired,
  net+84. Pure classification checks every integer-1..0x110000 plus min/max sentinels against a
  separately transcribed interval table. Lexical checks cover start/continuation limits, holes,
  supplementary noncharacters allowed by the grammar, namespaced/defaulted attributes and all DTD
  name paths. This is not exhaustive document-parser verification.

Gate: **832 tests passed,0 failed/skipped;706 candidate cases**. Separate Release build **0 warnings/errors**.
Independent source/security/acceptance review found no material defect in the classifier/scanner.
Coordinator fixed corpus-worker defects before execution: invalid-category acceptance, set comparison
ordering and BOM auto-detection's potential replacement fallback. No functional gate failed.

Targeted decoded W3C name profile: **313/313 cases (301 valid+12 invalid),939/939 parses** over buffers1/7/64.
Nonvalidating invalid cases are accepted, not relabeled. Pinned manifest, exact pre-existing313-ID
selection and per-case source hashes are recorded; native parsing loads catalog metadata only, never
candidate cases. Inputs are BOM-free strictUTF8 (all313 have no XML declaration).
No external resources/policy/quota/unsupported results are counted as passes. This is **not** a full
candidate corpus, Stream/encoding, canonical-output, diagnostic-reason or production conformance gate.
The probe skips explicitly without STX_XML5_CORPUS_ROOT; supplying a bad root deliberately fails.
Both configuration paths were exercised and retained separately (0pass/1skip and0pass/1expectedfail).
Final claims review caught an inaccurate312/1 encoding inventory from filename-only globbing; corrected
it to313/0 using each selected case's report hash. No source/test behavior changed.

[Evidence/source hashes](evidence/candidate-names-summary.json); VERIFICATION.md checkpoint9.
M5's18 sources/summary remain preserved in artifacts/candidate-document-source-checkpoint.zip.
Production corpus remains1398/320/867/0; unchanged seed remains736 errors/12 warnings/9 hidden
(both exit1, reports unchanged). No src/tools changes or production factory wiring.

Next: encoding-aware Stream input, remaining nonvalidating PE/external/standalone policy and full
reader/DOM/converter/corpus/fuzz gates. Native writer, DOM/helper, contract and generator name validation
still require coordinated work; reader-only names are not whole-library Fifth Edition support.
All work remains local/uncommitted; no pushes, GitHub updates or issue closure.

## Historical local follow-up: milestone5 — decoded incremental document reader (#7)

Added an internal synchronous CandidateXmlReader deriving from the **real public XmlReader**. It is
nonpackable, test-only and unwired from production; this is not complete reader/API/conformance parity.
- Emits document, namespace-aware element/end, expanded attribute/text, CDATA, whitespace, comment/PI,
  declaration and DOCTYPE events. Standard NameTable/XmlNamespaceManager handle atomization/scopes.
- Reuses the existing DTD/reference/attribute scanners on one ParserInput: bracket-aware DOCTYPE framing,
  physical-source capture excluding expanded PE text; **no detached subset reparse or budget reset**.
- Applies declared explicit-attribute normalization and default injection before namespace binding,
  rejects duplicate expanded attributes, preserves first-stored declaration/origin metadata.
- Parsed general-entity markup cannot cross invocation/element/token boundaries; eager shared document/
  entity limits and independent entity/element/content-model depths remain enforced.
- Attribute navigation, ReadAttributeValue, inherited Skip/ReadSubtree/content helpers and two native
  DOM-load fixtures are checked. Failures clear nodes/scopes, preserve source exception identity,
  terminally reject swallowed reentry and leave caller-owned input open.

Gate: **748 tests passed,0 failed/skipped** (266 new:253 document+13 navigation;622 total candidate).
Separate Release solution build **0 warnings/errors**. Independent reviews found/fixed whitespace
classification, xml:space interpretation and declaration trailing-space errors. First execution had
730 passes/15 failures:12 default QuoteChar mismatches fixed in source; three invalid-UTF16 theory rows
did not preserve their intended surrogate payload. Replaced those rows with five integer-driven cases
constructing invalid UTF16 during execution (both text/attributes, three buffers); retained failed TRX.
No existing M4 test IDs were retired. TRX comparison uses unique testId, not truncated display names.

Bounded native event traces:17 fixtures×4 buffers. Intentional native differences: accept complete
'1.'+digits versions per XML Fifth Edition, rejecting native's malformed-prefix cases; normalize lone CR
consistently in captured DTD literals as well as parsed values. The latter has a separate explicit test,
not a rewritten native expectation. Markup locations are opening '<', not exact native name/value positions.
No candidate W3C/fuzz/performance/AOT profile. Production corpus/seed reports are unchanged:
1398/320/867/0 and736 errors/12 warnings/9 hidden (both exit1).
[Evidence/source hashes](evidence/candidate-document-summary.json); VERIFICATION.md checkpoint8.
M4's14 sources and evidence remain preserved in artifacts/dtd-declarations-source-checkpoint.zip.

Fifth Edition candidate names are delivered locally by milestone6 above; strict Stream input,
remaining nonvalidating policy and production integration gates remain open.

## Historical local follow-up: milestone4 — ELEMENT/content models and NOTATIONs (#7)

Extended the local candidate without overwriting prior work; all work remains **uncommitted/unpushed**.
- Added read-only element/notation maps with first-stored declarations and PE-origin metadata.
- ELEMENT grammar handles EMPTY/ANY, mixed and children models with ordered sequence/choice/group/
  occurrence tokens. Stores normalized token strings plus content kind, not a validator/AST.
  Duplicate mixed names, nondeterminism and instance-content validity are deliberately not checked.
- Explicit nonrecursive group stack has an independent configurable depth limit (default64,max1024).
  Exact and excess depths1/64/1024, wide models and character-quota admission are tested.
- NOTATION identifiers are inert strings: SYSTEM, PUBLIC-only, PUBLIC-plus-system; strict PubidChar,
  shared XML-character/EOL handling, literal references and fragment rejection. No URI I/O/resolution.
  Public spacing is retained; matching/collapse is outside this no-resolution slice.
- Fixed review defect accepting a double quote within single-quoted public IDs; fixed editor CS0165
  for the nullable optional system ID before the execution gate. Confirmed (#PCDATA)* is valid XML [51].

Gate: **482 tests passed (111 new declaration cases,356 total candidate cases)**; separate Release build
**0 warnings/errors**. Retired one obsolete ELEMENT-unsupported case (net+110).
Three native notation-metadata fixtures observe zero resolver calls; seven native element fixtures
check syntax acceptance, not instance validation. No candidate W3C/full-reader claim.
Production corpus remains1398/320/867/0 and unchanged seed736 errors/12 warnings/9 hidden (both exit1).
[Local evidence](evidence/dtd-declarations-summary.json); VERIFICATION.md checkpoint7.
Prior milestone3's11 sources/evidence were hash-verified and retained in the gitignored
artifacts/dtd-model-source-checkpoint.zip before extending them.

The planned DOCTYPE/document/default/namespace slice is delivered locally by milestone5 above;
remaining nonvalidating DTD policy, names, Stream decoding and production adoption gates stay open.

## Historical local follow-up: milestone3 — entity/attribute model and ATTLIST defaults (#7)

Implemented locally after5d590e8; **uncommitted/unpushed**, with no GitHub modifications per current authorization.
- Added read-only entity/attribute declaration model, full ATTLIST type/default-kind syntax and
  first-declaration precedence. Enumerated/NOTATION values are read-only; QName keys are lexical ASCII,
  not namespace-bound expanded names.
- Captured declaration locations and internal-PE origins, including nested/reused invocations and
  root restoration. XML §2.9 calls these external markup declarations; that classification never
  authorizes external resources. Standalone validity checks remain outside scope.
- Default values expand declared general entities through existing eager atomic budgets and recursion/
  depth checks. Enforced quote/frame boundaries, '<' restrictions and XML §4.6 predefined declarations.
- XML §3.3.3 normalization distinguishes literal/source/entity whitespace from character references;
  non-CDATA collapses U+0020 only with linear chunk traversal. Defaults are stored in the model,
  **not yet injected into candidate document events**.

Gate: **372 tests pass (95 new model cases,246 total candidate cases)**; separate Release solution
build **0 warnings/errors**. One obsolete ATTLIST-unsupported case retired (net+94).
Review found/fixed unknown-type acceptance and mutable lists. Initial test gate had368 passes/1 failure:
truncated type keyword classified malformed. Added frame-EOF type/default guards, retained the expectation,
and added three more boundaries before the passing rerun; no parent-text fallback.
See [local evidence](evidence/dtd-model-summary.json) and VERIFICATION.md checkpoint6.
Native overlaid corpus and original seed reports are unchanged:1398/320/867/0 and736 errors/12 warnings/9 hidden
respectively (both expected exit1). No candidate conformance, performance or AOT certification.

The planned ELEMENT/content-model and notation slice is delivered locally by milestone4 above;
remaining nonvalidating DTD policy and document/Stream integration are still pending. #7 and all other open project issues remain incomplete.

## Historical follow-up: controlled adaptation milestone2 — EntityValue and markup

Extended the isolated [candidate](../experiments/System.Text.Xml.Reader/PROVENANCE.md), without changing
production reader factories:
- Decimal/hexadecimal CharRefs decode once with overflow/scalar checks; general references are retained
  verbatim, including predefined/forward references. Source CR/CRLF normalization remains distinct
  from CharRef-produced CR, including when declarations/comments/PIs are supplied by internal PEs.
- Internal-subset declarations reject PE references per XML §2.8, including declarations in internal
  PE frames. Top-level boundaries provide §4.4.8 separation for supported complete tokens without
  allocating/charging padding. Empty/nested/reused/adjacent PEs use existing budgets and cycle checks.
- Comments and PIs have real scanners, delimiter/character checks and optional callbacks after completion.
  PI targets follow the namespace-aware ASCII profile and reject case-insensitive xml.
  Apparent references are literal in comment/PI data. Source and markup callbacks share fail-closed
  reentrancy handling; ordinary callback exceptions are preserved. Events identify the opening '<'.

**Gate:278 tests passed (152 candidate cases); separate Release solution build0 warnings/errors.**
94 cases added and four obsolete unsupported expectations retired (net+90); percent references inside
values now have explicit malformed classification, not an unsupported-feature exemption.
Independent source/security and acceptance reviews found no material findings in this scope.
[Retained evidence](evidence/dtd-references-summary.json) records hashes, outcomes and limitations.
Production corpus remains **1398 pass /320 mismatch /867 not-run /0 harness-error**, exit1, all2585 results
identical; the unchanged-seed audit still fails with736 errors/12 warnings/9 hidden diagnostics.

This is not a full DTD or document reader, general-entity expansion engine, Stream decoder or new W3C
profile. Missing PEs remain strict profile errors; standalone/origin/validity distinctions are unimplemented.
The proposed entity/attribute model, declaration-origin metadata and ATTLIST normalization are now
implemented locally by milestone3 above; complete DTD grammar and document/Stream integration remain open.
Do not infer general conformance, performance or AOT safety from these lexical tests.

## Historical follow-up: controlled adaptation milestone1

Implemented an isolated [experimental input/DTD slice](../experiments/System.Text.Xml.Reader/PROVENANCE.md):
- Incremental caller-owned decoded TextReader input with bounded root buffering and a one-excess-character
  quota probe; no Stream decoder or XML encoding switching.
- Explicit entity frames/end boundaries, parent-state restoration, logical recursion checks and eager
  atomic charging of replacement syntax against both document/entity limits.
- Local structured failures using public framework XmlException, terminal fault cleanup, source-callback
  reentrancy rejection and unconditional external denial without resolver/URI I/O.
- A runnable internal-subset lexical consumer: quoted internal ENTITY declarations and top-level references
  to already declared parameter entities; first declaration wins. ASCII NCName namespace-aware profile,
  character-checked values, explicit exclusions—NOT the full DTD grammar.

**Gate:188 tests passed (62 new candidate cases); separate Release solution build0 warnings/errors.**
Independent correctness/security reviews completed; the new assembly has internal types only, is nonpackable
and is referenced only by tests. No public framework XML types or full internal adapter with stub callbacks
were imported. Adapted state/accounting concepts retain upstream MIT attribution/notice and a change log.

[Retained evidence](evidence/controlled-reader-summary.json) distinguishes this compilable component from
the unchanged four-file seed, which still fails with736 errors.
Production reader factories and AllowDtd=true behavior remain native and unchanged:
overlaid corpus **1398 pass /320 mismatch /867 not-run /0 harness-error**, exit1, identical per-case results.
The candidate is not exposed as a full XmlReader, document parser, DOM adapter or conformance profile.

The original next task (EntityValue rules and comment/PI callbacks) is delivered by milestone2 above.
The nonvalidating DTD model/ATTLIST normalization/defaults and full reader events remain pending.
Stream decoding, Fifth Edition names and remaining syntax/security gates stay open.
Do not wire this limited slice into production or silently delegate its unsupported syntax to a second parser.

## Original unchanged-seed experiment (historical)

From the repository with SDK10.0.300 and its Microsoft.NETCore.App.Ref10.0.8 pack installed:

```sh
# Set this to your installation's actual reference directory:
REFS="$DOTNET_ROOT/packs/Microsoft.NETCore.App.Ref/10.0.8/ref/net10.0"
dotnet run --project tools/XmlParserAudit -c Release -- \
  artifacts/parser-sources "$REFS" artifacts/parser-audit.json --fetch
# Later runs are offline; omit --fetch:
dotnet run --project tools/XmlParserAudit -c Release --no-build -- \
  artifacts/parser-sources "$REFS" artifacts/parser-audit-repeat.json
```

--fetch is explicit network permission for seven public raw.githubusercontent.com GETs if files are missing.
Existing sources must match their pins; the fetcher never intentionally replaces them.
Downloads reject redirects, enforce a1MiB/file ceiling, verify SHA-256 and apply a30s/file cancellation
deadline through response-body reads. Interrupted filesystem writes can leave a file that subsequent
runs reject; no automatic deletion/repair is attempted. Sources and full reports remain gitignored.

The tool parses only four unchanged C# files: XmlTextReaderImpl, its synchronous Helpers partial,
DtdParser and XmlCharType, totaling18,426 lines. License/notices/project context are hash-checked but
not compiled. It emits into a disposable memory stream and NEVER loads or executes candidate code.
No public System.Xml types, runtime-internal reflection, stubs or source transformations are used.

Source identities are pinned to runtime commit b82454cad0aaaae3db2cf18fbf2cccc36e201ccc in
[the source manifest](../tools/XmlParserAudit/source-pins.json).
All167 approved public reference DLLs and FrameworkList.xml are pinned separately in
[the reference manifest](../tools/XmlParserAudit/reference-pins.json), including markerless facades.
Extra DLLs, substituted bytes or a different pack are rejected; there is no runtime-assembly fallback.
This deliberately supports one exact installed pack, not arbitrary SDK/reference versions.
Source/reference/output directories must be trusted and stable: the tool is not a filesystem sandbox.
Reports cannot lexically reside under either input directory; symlink/hardlink races are not prevented.

Exit0 means warning-free seed emission, NOT conformance; exit1 records compiler errors/warnings;
exit2 is an input/download/usage failure and does not produce a fresh report.
Report includes every compiler/emit diagnostic reduced to ID, severity, primary location and message,
deduplicated on those fields, plus compiler hashes, reference/source pins and compilation options.
It does not collect arbitrary analyzers, additional diagnostic locations or upstream runtime-build settings.

## Observed results

[Retained summary](evidence/parser-feasibility-summary.json):
Roslyn5.6.0.0 / .NET10.0.8 / C#14 / unsafe enabled / Release / nullable enabled /
no defines, resources or transformations. Emission failed with **736 errors,12 warnings,9 hidden diagnostics**.
The fetched run and offline repeat produced JSON-identical reports and exit1.
These are cascading diagnostics, NOT736 independent required changes or a full dependency graph.

Concrete examples against public reference assemblies:

| Boundary | Pinned source location | Observed result |
|---|---|---|
| Internal base hooks | XmlTextReaderImpl:9054,9166 | CS0115: DtdInfo / NamespaceManager have no public override target. |
| Internal settings | XmlTextReaderImpl:586,851 | GetXmlResolver / ReadOnly unavailable. |
| Internal reader helpers | XmlTextReaderImpl:1620,2867 | CanReadContentAs / CalcBufferSize unavailable. |
| Exception internals | XmlTextReaderImpl:2514; DtdParser:1383 | XmlException.ResString unavailable. |
| Diagnostics | Reader/DTD methods |260 references to missing SR resource accessor. |
| DTD/schema model | Reader Helpers and DtdParser | IDtdParserAdapter, SchemaEntity, ParticleContentValidator and other helpers absent. |

The upstream project also includes async partials, platform helpers, DTD interfaces and schema machinery;
its whole file list is NOT the restricted reader's dependency closure. Its embedded XHTML resources were
not established as necessary for this profile. No blind import of the entire System.Private.Xml project.

## Whole-library names and interoperability

The executable separately probes native VerifyNCName, XmlReader, XmlWriter and this library's
root/member metadata constructors. ASCII r succeeds everywhere; invalid space/U+037E controls fail.
**All five paths reject each sampled legal Fifth Edition name**:
U+02FE, U+037F, U+200C, U+10000 and U+EFFFF.
Thus changing the reader alone will not enable whole-library Fifth Edition names.
These are representative probes, not an exhaustive Unicode proof.
The generator also calls native VerifyNCName; its broader-name support was not separately exercised here.

A new regression check confirms that the existing wrapped public-reader boundary gives both XDocument
and XmlDocument internal-DTD entity content and normalized default NMTOKENS attributes.
This establishes that narrow current behavior, not equivalence of an extracted reader or every DOM/DTD hook.

## License/provenance boundary

The four source headers and pinned root LICENSE.TXT specify the .NET Foundation MIT license.
Copying covered code requires preserving copyright/permission notices and the warranty disclaimer.
The pinned THIRD-PARTY-NOTICES.TXT additionally lists Unicode data and W3C notices; applicability to
each chosen helper/table/resource must be checked before redistribution.
This is a bounded text/provenance audit, not legal advice or clearance of the full dependency closure.
No upstream parser source or generated assembly is tracked/distributed by this checkpoint.
Downloaded W3C corpus licensing remains a separate unresolved redistribution question.

## Decision and next implementation gate

Reject the unchanged four-file drop-in route. Retain the public XmlReader factory seam; pursue a
**deliberately adapted synchronous Stream/TextReader reader plus internal-DTD implementation** in an
isolated candidate, rather than shadowing framework public XML types or replacing System.Private.Xml.
No new native package/dependency or permissive fallback is selected.

Original next task (partially delivered by milestones1–12 above): port the necessary private reader/DTD contracts and synchronous helpers, replace
internal base/settings/exception plumbing with explicit local state and public XmlException diagnostics,
and record every adaptation plus notices. A DTD-prohibited compile milestone may precede DTD support,
but MUST NOT replace today's AllowDtd=true behavior or count as that profile's implementation.
Keep URI-opening constructors, legacy compatibility, validation integration and parser contexts outside
this first candidate; retain syntax/default normalization/entity safety when the internal-DTD stage lands.

Before integration require: zero unresolved symbols/type conflicts; framework XmlReader identity;
character/document/entity/depth quota boundaries; unconditional external-resource denial (not null-resolver
empty expansion); fault state and input ownership; entity nesting and DTD normalization/defaults;
all targeted 1.x/name/encoding cases; both native DOM traces; then differential corpus/fuzz checks.
Writer and contract/generator name grammar require coordinated work before enabling broader names.
A working fork, complete source closure, full conformance and general performance remain unproven.
