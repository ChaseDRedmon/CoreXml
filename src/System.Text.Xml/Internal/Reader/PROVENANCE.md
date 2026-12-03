# Controlled reader/DTD adaptation: encoded input, DTD model and document-reader milestones

## Current placement: one owned Core reader

All thirteen previously linked implementation files now live in `src/System.Text.Xml/Internal/Reader` and compile once into Core. The separate experimental Reader project and `XML_EXPERIMENTAL_READER` compilation are retired. `XmlNameCharacters` remains one Core implementation. An internal construction-time historical-profile distinction preserves existing raw reader controls; the public factories keep their existing Core semantics. XML 1.1 research flags remain internal, not new public support. The original reader MIT notice and pinned provenance are retained here; the package root retains the byte-identical Core notice. Earlier placement and routing descriptions below are historical.

## Historical shared-source placement

The DTD/document-reader candidate is now shared source: Core explicitly links the 12 tracked
reader/DTD .cs files under System.Text.Xml.Internal.Reader. The original nonpackable experimental
project still compiles them under System.Text.Xml.Experimental.Reader with XML_EXPERIMENTAL_READER;
tests and conformance tooling retain their original assembly references. Both placements remain
internal. The source-only public decoded-text and strict byte selections below supersede
historical statements that every public/default reader route remains native.
The standalone UTF-8 token reader/writer and stream wrappers have moved to Core as public
System.Text.Xml.Utf8XmlReader, Utf8XmlWriter, Utf8XmlStreamReader and Utf8XmlStreamWriter.
Their XmlNamespaceScope helper also moved; XmlNameCharacters is maintained in Core and
source-linked here under the experimental namespace. This is not complete serializer backend
adoption or a complete XmlReader/DTD implementation. The original DOTNET-LICENSE.txt remains here;
Core carries a byte-identical copy for source-subset packing. Core's XmlNamingPolicy separately
adapts the .NET Foundation JsonCamelCaseNamingPolicy and JsonSeparatorNamingPolicy algorithms
under that MIT notice; the XML name intervals come from the XML specification as noted below.

## Public bounded internal-DTD selection (#7/#148, R-public-internal-dtd; source only)

Base: `8970856adb3ffe364be5765dc97d34c71a268b07`. This section supersedes the
routing claims in the earlier public byte, decoded and initial-fill sections below;
those sections retain their historical scope and evidence, not current selection.

The single runtime-only public option is now `UseNativeReader` (default false),
renaming the unreleased branch-only `UseNativeByteReader` without an alias. It selects
the **whole native parser for both Stream and TextReader input**, before any input.
Its mutability-first setter, options copy, shared Default=false and exact supplied
context-options binding/freezing are retained; there is no generated-default DTO or
attribute. Existing synchronous byte/character span, string, metadata and context
binders inherit their existing factory selection. No automatic fallback, seek,
replay, second decode or second parser is introduced, including on profile rejection.

With `UseNativeReader=false`, both public factories now use the actual Core candidate
also when `AllowDtd=true`, passing the same frozen document/entity quotas, MaxDepth
and independent entity/content-model depth ceilings (64 each). Byte input still uses
only the strict UTF-8/UTF-16 policy below, including with DTDs enabled. TextReader
encoding declarations remain grammar, not authority to change caller decoding.
`AllowDtd=false` still prohibits DTDs. This adopts only the existing XML 1.0 bounded
internal-subset profile, not opt-in XML 1.1, general DTD/native parity or validation.

Residual policy, unchanged from the existing Core candidate and facade:

- Internal declarations, defaults, tokenized normalization and context-sensitive
  general/parameter inclusion use the existing first-binding, grammar, reference,
  recursion, entity-boundary, aggregate character and depth guards. This change adds
  no expansion capability or permission. External DOCTYPEs and actual external
  entity/PE use remain denied before resolution; inert external declaration metadata
  is not a fetch permission. The native route retains RejectingXmlResolver and its
  original declaration/name/namespace/encoding guards.
- The Core standalone=yes PE profile still permits only empty actual PE inclusions;
  unused nonempty internal bindings do not themselves exclude it, but actual nonempty
  inclusion and effective external PE metadata with admitted PE history retain their
  UnsupportedDtdProfile gates. Raw EntityValue final-binding checks, unused/losing
  declaration checks, generated-ampersand non-rescanning and all other unsupported
  cases remain unchanged. This is not a standalone-validity classifier.
- Raw preceding-PE unresolved-reference representation remains unchanged, including
  namespace/xml-context exclusions. The public facade still rejects EntityReference
  nodes in content and every attribute/default value before publishing an element;
  unresolved spellings cannot silently become complete serializer values. Private
  qualification and the raw experiment retain their own original failure contracts.
- Candidate declaration parsing is reference-driven, not native eager validation of
  every unused entity replacement as document content. Native original DTD, eager
  failure timing/messages, old provider/encoding and DOM/materialization controls must
  explicitly select `UseNativeReader=true`; they are not candidate parity oracles.
  The inherited native materializer/name and PI ceilings documented below remain.
- Public candidate ParserFailure normalization stays exact XmlException with the
  original failure/cause/location, one location suffix and sticky first identity.
  Arbitrary transport/user failures are not translated. No diagnostic is rewritten
  to imitate native messages. Native construction and correction paths are unchanged.

Synchronous DTD-enabled candidate construction now uses the same bounded forward-only
physical fill as DTD-prohibited construction, without parsing a declaration/subset,
consuming characters, normalizing EOLs or publishing a node. The facade explicitly
opts its initial-fill hook into DTD-enabled admission under the existing operation and
normalization fences; the raw/default hook admission and lazy private factories are
unchanged. Text input requests at most min(4096, remaining document quota + 1) once;
byte bootstrap and first-scalar bounds remain as documented below. Input stays borrowed.
This does not promise native read-ahead, quota timing, cursor context or failure timing.

Actual public async scalar and List-scalar entry points use `!UseNativeReader` for
candidate selection from their frozen options and retain lazy/no-sync-I/O construction.
Both still reject AllowDtd=true before transport work, including with native selected.
Their original cancellation/settlement, EOF, cold/single-use and no-drain behavior and
private/raw selection are unchanged.

Exact deferred coordinator-owned API/test migrations (not performed here):

- Replace every branch-only UseNativeByteReader API/snapshot/fixture reference with
  UseNativeReader, without retaining both public names. Extend ApiInventoryTests,
  OptionsCopyTests, DefaultOptionsTests, ContextOptionsTests,
  ContextDefaultFactoryTests and GeneratedOptionsConstructorTests for false default,
  both values, copy/freeze and exact context ownership on both input kinds. No new
  generated-default property is authorized.
- The coordinated production matrix must explicitly set UseNativeReader=true for
  native and false for candidate, with AllowDtd=true on both internal-DTD profiles.
  Preserve original corpus bytes, expected outcomes, native exact diagnostics and
  private/raw ParserFailure oracles. Qualify policy exclusions separately from syntax
  results; tools/XmlConformance/Program.cs diagnostic classification is a separate
  migration, not permission to relabel unsupported cases as conformance passes.
- Preserve original native DTD/eager/name/namespace controls in NativeDtdVisibilityTests,
  NativeDtdExternalNameTests, NativeEntityFrameCapabilityTests,
  P3PublicNativeClosureTests and PublicReaderNamespaceTests by explicit native selection
  before freezing/input, including its exact initial-quota native message control.
  Preserve old provider/encoding controls in WideBomDeclarationTests and
  tools/XmlConformance/OptionalEncodingProbe.cs, and existing native DOM/materializer
  controls; add distinct candidate witnesses, never replace or weaken old assertions.
- Keep exact XmlException assertions in ReaderConformanceTests, ConformanceTests,
  ConverterTerminalFailureTests and context tests. Native-message comparisons must
  explicitly select native; candidate expectations need separately approved exact
  messages, location/cause/sticky identity and candidate Error-context expectations.
  Add public DTD-enabled Stream/TextReader and inherited string/span/metadata/context
  witnesses for defaults/entities, PE/profile/unresolved exclusions, external denial,
  quotas/depth, bounded initial fill, no fallback/extra I/O and borrowed lifetime.
  Preserve strict byte-profile witnesses with DTDs enabled. Add actual async selection
  witnesses and effect-free DTD rejection for both values of UseNativeReader.
- Source/PE/public API, warning, package, finite deployment and final regression/build
  gates must qualify the integrated routing. No prior native-only receipt qualifies
  this candidate, and no general AOT, backend readiness or certification is claimed.

Only source inspection and diff whitespace/scope checks accompany this assignment.
No tests authored/run, SDK/build/runtime/network, commits or publication. Fresh
independent exact-candidate review and coordinator-authorized gates remain due.
This is SOURCE authorship, not execution/readiness approval.

## Public strict byte profile (#7/#148, R-public-byte-profile; historical source only)

Base: `54193fbac3e0d59bf53ff58e91d80501933441da`. The actual public
`XmlSerializerOptions.CreateReader(Stream)` now selects the existing guarded Core
candidate when the actual frozen options have `AllowDtd=false` and
`UseNativeByteReader=false`. Existing synchronous Stream and copying byte-span
serializer routes (including explicit metadata/context routes) already call this
factory. Decoded TextReader/string/character-span selection is unchanged.

`UseNativeByteReader` is a runtime-only public options property, false by default,
with the existing mutability-first setter and configuration-copy semantics. Shared
Default therefore uses the candidate; a mutable copy can select native compatibility.
A context binds/freezes the exact supplied options, retaining this setting; a copied
context resolver is not rebound. No generated-default attribute/DTO is added. The
option selects the **whole native byte reader/parser**, not just a decoder. Selection
occurs before input; unsupported encoding, malformed XML or any other candidate
failure never triggers native retry, seek, replay, re-decoding or a second parser.
AllowDtd=true always retains the original native Stream/TextReader routes, including
current eager DTD/default/entity behavior and existing PE/profile limits. This does
not migrate the reference-driven candidate DTD subset into public DTD-enabled use.

Public strict byte policy (encoding names compare ordinally ignoring case):

- UTF-8, with or without its matching BOM, is the no-signature default. An absent
  encoding declaration or `utf-8` is accepted; mismatched UTF-16 declarations fail.
- UTF-16LE/BE BOMs select their actual byte order. An absent encoding declaration,
  matching explicit `utf-16le`/`utf-16be`, or generic `utf-16` is accepted. Generic
  `utf-16` requires the matching UTF-16 BOM; it never guesses an order.
- Without a BOM, the existing `00 3C 00 3F` / `3C 00 3F 00` signatures select
  UTF-16BE/LE and require the matching explicit endian declaration. Generic UTF-16
  and absent encoding fail. Opposite byte-order declarations always fail.
- Only the four declaration names above are admitted. UCS-2, historical Unicode
  aliases, UTF-32/UCS-4, Latin-1, ASCII and every other named family are explicitly
  excluded before payload decoding. A declaration recognized by the existing bounded
  name-to-kind table that contradicts an actual BOM or detected wide signature fails
  `InvalidEncoding` before the unsupported-declaration policy. Unknown names, and
  excluded names without an authoritative conflicting signature, retain
  `UnsupportedEncoding` with the exact reason `The public byte reader supports only
  UTF-8 and UTF-16 encoding declarations.` This is a diagnostic choice, not a claim
  that XML prescribes diagnostic priority. Recognized UTF-32/UCS-4/order and EBCDIC byte
  signatures reject before decoder creation/character publication. Unrecognized
  input is strict UTF-8, not encoding detection or permission to switch families.
- Existing throwing UTF-8/UTF-16 decoders retain valid-prefix publication, saved
  decoding failure and physical-EOF flush. Declaration bytes alone are decoded
  under the detected UTF family until its final `>` is consumed; CompleteEncoding
  validates before any payload peek. No non-UTF decoder is selected on this route.
  The private full finite alias/family profile and original experimental profile
  remain selected by their unchanged false default, not by public policy.
- The controlled conformance harness recognizes exact public unsupported-declaration
  and unsupported-signature diagnostics as `encoding-profile-policy`, retaining raw
  messages and locations. They do not earn syntax-rejection credit; malformed UTF
  and signature contradictions retain their distinct existing failure outcomes.

Synchronous factory admission reuses the facade's guarded initial Peek hook (its
historical name remains PrimeDecodedInput). For byte input it bootstraps at most four
raw bytes and reads only enough additional bytes to publish the first scalar (at
most three more for BOM-prefixed UTF-8), or establish EOF/failure. It does not parse
XML grammar, consume characters, normalize EOLs or publish a node. Short bootstrap
reads may require several bounded source calls. ParserInput retains its existing
character quota/count/state checks. Successful construction leaves Initial/None,
including empty input; first Read still diagnoses an empty document. This is not
native initialization read-count, read-ahead, quota-timing or cursor-state parity.

Actual public scalar and List-scalar async entry points now make the same selection
from their actual prepared/frozen options. Their lazy public candidate factory does
**no physical prime or synchronous transport**, including during construction. They
reuse ReadAsyncNode's existing typed, token-bearing DepthLimitedXmlReader dispatch,
not XmlReader's tokenless base dispatch or a sync navigation helper. The facade still
owns quotas, publication, pending-operation exclusion, namespace/value/navigation
checks, terminal state and sticky first failure. Public ParserFailure normalization
is exact XmlException with the original failure/cause/location retained, once;
private candidate async entry points still select the full finite profile and raw
ParserFailure. Native compatibility async construction/settings/transport and node
checks retain their original logic. DTD-enabled async admission remains unsupported.
The original cold/single-use enumeration, cancellation linking and settlement,
no-overlap, EOF-on-completion, no-drain early disposal and borrowed-stream ownership
logic is unchanged. No pending read is raced/abandoned on cancellation.

Deferred coordinator-owned migrations and gates (no old oracle edited here):

- Add actual public byte sync/async witnesses for the policy matrix above, split
  bootstrap/declaration/payload/EOF, malformed/truncated UTF, initial admission,
  quota/depth, exact failure/cause/location/sticky identity, no retry/extra I/O,
  borrowed lifetime, cold enumeration, cancellation/late transport faults and
  first-failure settlement. Preserve private/raw and experimental witnesses.
- Preserve original native encoding/BOM/signature/alias/corpus and namespace/error
  controls by explicitly selecting UseNativeByteReader=true before freezing/input;
  keep DTD-enabled native eager/default/entity/PE controls unchanged. Do not replace
  old native assertions with candidate assertions or weaken exact exception types.
  Extend the already documented public decoded diagnostic/context migrations to
  corresponding byte cases, adding distinct candidate expectations/witnesses.
- Reconcile the new public option with the public API inventory/snapshots and actual
  copy/default/freeze/context binding controls. W1/source/PE/package/finite deployment
  and final regression/build evidence must qualify the final integrated routing;
  old native-only receipts do not qualify this candidate. No warning annotation was
  removed and no general trim/AOT, host, backend or conformance claim is made.
- Inherited materialization/PI output limits below remain; #249/#250 are outside P3.
  Neither wider native encoding parity nor public DTD migration is delivered here.

Only source inspection and git diff whitespace/scope checks were performed. No tests
were authored or run; no build, SDK, parser runtime, network, commit or publication
was performed. Fresh independent exact-patch review and coordinator-authorized gates
remain due. This is SOURCE authorship, not execution/readiness approval. Historical
sections below retain their own revision-scoped claims and evidence.

## Public candidate materialization review (#7, R-materialization; source only)

Reviewed exact base `fcea52311c82b39a9ad1b11122f8a5c30bfce807` against the
retained v10.0.8 sources explicitly supplied at
`/var/tmp/stx-p3-native-v10.0.8-materialization22`:

- `XmlReader.cs`, SHA-256
  `7cb6339ea7710ffe3ba785967d91e74f42fcd94a7f030f65ea219b6d1672cf72`.
- `XmlTextWriter.cs`, SHA-256
  `4f5229c0f4bd74182a8b65df8d57d98b4e6d694a51ec0b19403a28a36914ed56`.

`DepthLimitedXmlReader` overrides neither ReadInnerXml nor ReadOuterXml. The actual
public DTD-prohibited TextReader candidate therefore inherits XmlReader's legacy
materializers, not the candidate writer. Native Stream/DTD-enabled readers and
private candidate qualification retain their existing paths.

The retained XmlReader.cs ReadInnerXml/WriteNode/WriteAttributeValue/ReadOuterXml
and writer creation (1103–1256) establish the following boundaries:

- Noninteractive calls return empty; non-element/non-attribute calls advance once
  and return empty. Inner element copying consumes descendants and the enclosing
  end tag, then advances; outer element copying calls the writer's WriteNode.
- Inner attributes set the writer's QuoteChar from the reader, copy attribute-value
  events and restore the named attribute. Outer attributes start an attribute on
  the default writer without that quote assignment. These are distinct contracts.
- Both create a concrete XmlTextWriter through a private factory; the inner copy
  and attribute-value helpers are also private. There is no overridable writer
  injection or isolated PI-output hook on this inherited path.

XmlTextWriter.cs WriteStartElement (480–553) and WriteStartAttribute (570–714)
write prefix/local names without ValidateName. Its comment at 1682–1686 explicitly
confirms this legacy behavior. Do not infer a general element/attribute name
materialization failure merely from native XmlConvert/name-validation limits.
The concrete remaining boundary is PI output: WriteProcessingInstruction
(782–804) calls InternalWriteProcessingInstruction (1588–1601), which calls
ValidateName (1687–1739), including ValidateNames.ParseNCName. Candidate target
scanning instead uses the shared Fifth Edition scalar intervals, including
supplementary names. Thus copying PI targets still crosses the legacy validator;
this review does not claim an executed rejection or complete name equivalence.
The native PI emitter also writes a separator even for empty data.

Reusing FifthEditionXmlWriter/Utf8XmlWriter is not a drop-in correction: their
copy path would still require replacing these materializers. Utf8XmlWriter permits
one document root, requires an element for attributes and uses double-quoted
attributes; it has no general fragment/standalone-attribute mode or quote selector.
Its PI emitter omits the separator for empty data. Inner XML can be text-only or
contain sibling elements, so replacing the writer would change ordinary accepted
results as well as fragment/quote behavior. No stringify/reparse/retry, synthetic
wrapper, arbitrary raw output or general fragment parser is introduced to hide
these differences.

Decision: leave DepthLimitedXmlReader unchanged under this assignment's explicit
rewrite/raw-bypass stop condition. The PI materialization gap remains open. All
consumption continues through the existing facade/navigation/value guards; no
first-failure, quota, pending-operation, borrowed-input ownership or native/private
control is changed. No tests/oracles were edited and no tests, build, runtime or
network operation was run. This is a source finding and bounded no-change decision,
not materialization acceptance, DOM parity, backend readiness or conformance credit.
Fresh independent review and any execution gate remain coordinator-owned.

## Public candidate PI fragment projection (#7, R-public-pi-materialization; source only)

Exact base: `312782ed2721c72453a32aba409c8e562cb11a6f`.
This follow-up supersedes the earlier R-materialization no-change decision only
for element ReadInnerXml/ReadOuterXml on the actual public candidate facade
(the typed candidate seam plus public parser-failure normalization). Native,
injected and private qualification wrappers, attributes, non-elements and
noninteractive calls retain their inherited paths. No factory selection changes.

The retained v10.0.8 XmlReader.cs and XmlTextWriter.cs at
`/var/tmp/stx-p3-native-v10.0.8-materialization22` were inspected and rehashed:
SHA-256 `7cb6339ea7710ffe3ba785967d91e74f42fcd94a7f030f65ea219b6d1672cf72`
and `4f5229c0f4bd74182a8b65df8d57d98b4e6d694a51ec0b19403a28a36914ed56`,
respectively. XmlReader.cs 1103–1256 supplies the inner descendant loop,
quote assignment, attribute-default exclusion, explicit/empty end-tag behavior
and final cursor advance. Outer copying still uses native WriteNode(this, false).
The private fragment writer remains an XmlTextWriter with its original defaults;
ordinary element/attribute names, namespace synthesis, escaping and fragments
are not routed through Utf8XmlWriter's single-root document model.

Only the private writer's typed WriteProcessingInstruction hook changes output.
Candidate PI targets are already colon-free NCNames (InternalSubsetReader's
ProcessingInstructionTarget context). A side-effect-free XmlConvert.VerifyNCName
check selects legacy-compatible targets for the unchanged native PI write.
A name-check XmlException selects the Fifth Edition projection before any native
PI output; no native write is caught and retried. Utf8XmlWriter.ProcessingInstruction
validates the entire target and value into a fresh private ArrayBufferWriter.
Only after that call succeeds are its generated UTF-8 bytes decoded and composed
with native WriteRaw. No source/caller markup, partial generated bytes, arbitrary
raw input, synthetic root, reparse or new general parser enters this path.
For empty PI data only, a fixed space is inserted before the generated closing
terminator to preserve native's unconditional separator. Invalid names/data do
not reach composition. The existing candidate lexer removes separator whitespace
before publishing PI data; its emitted value therefore fits the typed emitter.

XmlTextWriter.cs 1203–1323 shows that RawData closes a pending start tag and enters
content state. Unlike PI it marks content mixed, but this private writer always
retains Formatting.None; no indentation customization is exposed. Thus this
internal state difference does not intentionally change fragment formatting.
Sibling/text-only fragments remain native. All source navigation, attribute-event
inspection and value access still use this facade: parser/depth/entity guards,
first-source-failure identity/normalization, terminal behavior and borrowed-source
ownership are unchanged. There is no retry or transport read in the PI projection.
Materialization still allocates its returned string and a per-Fifth-only-PI byte
buffer; no new bounded-memory or complete native-helper-equivalence claim is made.

Checks were source inspection, caller/API tracing, retained-authority SHA-256 and
git diff --check only. No tests/oracles changed; no tests, build, SDK/runtime,
network or commits ran. Coordinator-owned fresh independent exact-candidate review
and authorized regression/build gates remain required, including literal empty/nonempty
Fifth-only PI bytes, ordinary native PI controls, inner/outer cursor and quote/empty
behavior, source failures and terminal/borrowed-input controls. This is SOURCE
only, not compilation, behavioral acceptance, readiness, DOM parity, certification
or general backend approval.

## Staged public decoded-text selection (#7, R-public-decoded; source only)

`XmlSerializerOptions.CreateReader(TextReader)` now selects Core's existing guarded
CandidateXmlReader only when the actual frozen options have `AllowDtd=false`.
The synchronous string and copying character-span binders already call that factory;
reflection, explicit metadata and context routes therefore inherit selection without
new signatures, warning changes, a switch or exception-driven fallback. Both public
Stream cases and decoded `AllowDtd=true` retain named native construction: the former
still needs concrete encoding/decoder-switch qualification beyond the candidate's finite
families (including optional Japanese encodings; the private wide aliases below do not
qualify native decoder switching), and the latter
retains eager DTD validation, defaults and entity behavior that the candidate's
reference-driven DTD subset does not replace. For example, unused entity replacement
markup is not parsed as document content merely because its declaration was read. This is ordinary XML 1.0
with the existing namespace policy, not adoption of opt-in XML 1.1 profiles.

The same candidate construction supplies the actual document/entity quotas and depth,
with the existing independent entity/content-model ceilings. Its typed facade still owns
published-node admission, value chunks, pending-operation exclusion, sticky first failure,
terminal reads, namespace/QName navigation and borrowed-input lifetime. No parser guard,
quota, ownership rule or native DTD namespace correction is relaxed. Candidate failures
continue to clear candidate context; native failures keep native context. No all-route
native cursor-state equivalence, asynchronous host safety or general thread safety is promised.

Only this actual public candidate facade converts internal ParserFailure to an exact
System.Xml.XmlException before recording the sticky failure. ParserFailure retains its raw
constructor message so the new exception appends line/column once, not twice. Its inner
exception is the original ParserFailure, preserving code, source/entity location, structured
occurrence/boundary evidence and any original cause chain. Read, chunk, Value, terminal
typed-conversion and resolver-navigation fence failures use that boundary; a swallowed
resolver rejection cannot replace the first normalized failure. Arbitrary source, transport,
converter and resolver exception types are not translated. Private CreateCandidateReader
qualification and the raw experimental reader retain ParserFailure identity and behavior.

Required test migration/verification is NOT performed by this source assignment:

- Preserve exact `Assert.Throws<XmlException>` public oracles, including
  ReaderConformanceTests, ConformanceTests, ConverterTerminalFailureTests,
  ContextOptionsTests and ContextDefaultFactoryTests. Add public decoded witnesses for
  exact type, one location suffix, line/column, retained ParserFailure/cause evidence,
  sticky identity after swallowed errors, transport/user exception identity and no extra I/O.
  Retain private/raw ParserFailure oracles separately; do not weaken exact public types.
- ReaderConformanceTests' reserved-prefix substring and ConverterTerminalFailureTests'
  reserved-prefix/depth substrings currently name native/facade diagnostics. The candidate
  reports `The xmlns prefix cannot name an element.` and `XML element nesting limit exceeded.`
  before wrapper publication; those decoded expectations need explicit approved migration,
  not message rewriting in the normalization boundary. ConformanceTests' policy classifier
  in tools/XmlConformance/Program.cs currently recognizes native setting/depth wording,
  not the candidate's `XML document character limit exceeded.` or element-nesting message;
  its decoded policy expectations need migration before any conformance credit.
- PublicReaderNamespaceTests' decoded depth-failure expectations of `urn:child` and its
  native syntax-failure scope comparison require candidate Error-state context expectations;
  retain the existing native Stream and DTD-enabled witnesses. Ordinary in-scope snapshots,
  attribute navigation, QName conversion and borrowed-source ownership still need actual
  public candidate witnesses, not just private candidate coverage.
- Preserve native byte encoding/BOM/signature, eager-DTD/default/entity and original corpus
  oracles. Add actual public decoded Fifth Edition name, malformed input, terminal/guard,
  quota, namespace and string/span/context/metadata binder witnesses. Reconcile source/PE,
  warning and finite deployment evidence against the final integrated candidate before reuse.

No tests were authored or executed; no SDK, build, runtime, network or publication operation
was performed for this change. This is SOURCE authorship only, not conformance credit,
acceptance, readiness or permission to replace the remaining native routes. Fresh independent
exact-candidate review and coordinator-authorized matching verification remain outstanding.
Historical placement/qualification sections below describe their own revisions.

## Initial public decoded physical fill (#7, R-decoded-prime; source only)

On base `d4596c806c2e464c8517fcc1fb3253aa91d9089b`, the actual public
DTD-prohibited TextReader factory now primes its guarded candidate before returning it.
The facade uses its existing pending-operation and first-failure normalization boundary;
CandidateXmlReader holds its navigation fence and faults on admission failure. The call
uses the existing ParserInput.Peek path in XML 1.0 mode, where Peek directly returns
RawPeek's result without EOL normalization. It performs one existing synchronous
TextReader.Read into ParserInput's sole physical buffer, requesting at most
`min(4096, remaining document quota + 1)` characters. Short reads are accepted without
trying to fill the buffer or probing EOF again. The existing callback fence, active-frame
and count checks, and quota charge occur before buffer publication. At most one excess
code unit is admitted for quota detection; an over-limit initial fill fails at creation.
No grammar is parsed, no character is consumed or replayed, and no wrapper buffer,
seek, source Peek, ReadToEnd or second parser is introduced.

Successful creation leaves the public cursor Initial with NodeType.None and EOF=false,
including when the physical fill returned zero. Empty-document rejection still belongs
to the first Read, which needs no second source read after that zero result. Source
location, namespace scope and normalization remain untouched until grammar consumption.
A genuine ParserFailure is normalized to exact XmlException with the original failure
as its inner exception; other source exceptions retain their object identity. Failure
and Close never close the borrowed TextReader. Private CreateCandidateReader and raw
experimental construction remain lazy; public Stream and AllowDtd=true remain native.

Retained native authority inspected:
`/var/tmp/stx-p3-native-v10.0.8-source-authority18/XmlTextReaderImpl.cs`, SHA-256
`5766642f85ee315ab84d36552b5184fe5c5d2b85411a27575fda6aae4df4d3f1`.
Its synchronous TextReader constructor calls FinishInitTextReader (756–794), then
InitTextReaderInput calls ReadData (2910–2941); the TextReader branch reads physical
characters and RegisterConsumedCharacters charges them (3462–3482). This establishes
an eager physical-admission predecessor, not grammar parsing at creation or equality
of native/candidate read counts, request sizes, messages or whole-parser timing.
PublicReaderNamespaceTests.Native_document_quota_can_reject_during_factory_initialization_without_closing_input
explicitly uses AllowDtd=true; preserve both its native Stream and TextReader cases and
exact message comparison unchanged. This prime does not migrate DTD behavior.

Deferred test authorship/migration must add actual public AllowDtd=false factory cases
for bounded initial admission/short reads, creation-time quota rejection, exact-limit
EOF, arbitrary source-error identity, exact normalized parser-error type/cause/location,
Initial/empty state, buffered-prefix continuity/normalization and borrowed lifetime.
Keep private lazy and native Stream/AllowDtd=true controls, old oracles and the separately
listed diagnostic/context migrations above. Expectations that this public decoded route
performs zero creation-time I/O or defers an initial quota/source failure to Read need
explicit migration; do not replace them with native read-count or message equality.
No tests, builds, runtime or network checks were performed. Independent exact-candidate
review and coordinator-authorized verification remain required; this is SOURCE only.

## Private shared-source placement (#7; historical source only)

The source closure is CandidateXmlReader.cs + CandidateXmlReader.Navigation.cs, DtdModel.cs,
InternalSubsetReader.cs + its Attributes/Elements/Entities/Markup/Notations partials,
ParserContracts.cs, ParserInput.cs and XmlStreamTextReader.cs. Core's project lists all 12
Compile Include links explicitly (no glob or experimental assembly reference). Unqualified
XmlNameCharacters resolves to Core's existing enclosing System.Text.Xml.Internal helper;
the experimental project retains its existing helper link and define. No source duplication,
new friend assembly, public API, engine identity, factory wiring or parser behavior change.
Both MIT notices and all source headers remain unchanged.

This is source placement only: no build, tests or execution were run for this candidate.
Historical evidence below describes its original revisions/experimental placement, not
verification of this Core-linked closure or approval for backend adoption.

## Private same-family compatibility aliases (#7, R-encoding-compat; source only)

Alias identity authority is .NET runtime v10.0.8
[`src/libraries/System.Private.CoreLib/src/System/Text/EncodingData.cs`, lines 20–61](https://github.com/dotnet/runtime/blob/v10.0.8/src/libraries/System.Private.CoreLib/src/System/Text/EncodingData.cs#L20-L61),
Git blob `e076da60c5e61e9d5168ac08a610661349b66274`, whole-file SHA-256
`52bd4b6e950b8fd8157488093b87a0abf219435cfdb9c8a1f96d339b34642f98`.
The parent retrieved and verified this public GitHub source; this bounded revision
uses the supplied verified table, without a new retrieval or independent rehash.
The table maps these XML-legal EncNames to the existing decoder families:

- ASCII (20127): `ansi_x3.4-1968`, `ansi_x3.4-1986`, `ascii`, `cp367`,
  `csascii`, `ibm367`, `iso-ir-6`, `iso646-us`, `us`, `us-ascii`.
- Latin-1 (28591): `cp819`, `csisolatin1`, `ibm819`, `iso-8859-1`,
  `iso-ir-100`, `iso8859-1`, `iso_8859-1`, `l1`, `latin1`.
- UTF-8 (65001): `unicode-1-1-utf-8`, `unicode-2-0-utf-8`, `utf-8`,
  `x-unicode-1-1-utf-8`, `x-unicode-2-0-utf-8`.

Only the Core-linked placement (`!XML_EXPERIMENTAL_READER`) gains the missing
same-family aliases, through conditional switch cases and the existing strict
decoders, not a provider lookup. The colon-bearing Latin-1 alias
`iso_8859-1:1987` is illegal under XML 1.0 Fifth Edition §4.3.3 [81] and remains
excluded. The original experimental finite table, tests and refusal behavior are
unchanged. EncodingData establishes alias/code-page identity, not native XML
acceptance, BOM handling or decoder-switch behavior. The existing production
`Utf8BomDeclarationTests.Other_names_match_native_on_identical_bytes` includes
`unicode-1-1-utf-8`, with and without BOM, on all four native-backed routes; that
test compares native success OR failure and is not unconditional acceptance proof.
No native acceptance check was run for any alias in this revision.

Case-insensitive selection uses bounded invariant folding: the private limit is
19 ASCII characters, the exact length of `x-unicode-1-1-utf-8` and
`x-unicode-2-0-utf-8`; the experimental limit remains 15. Arbitrarily long names
are rejected without allocating a folded copy. The declaration node retains its
original spelling and `EncodingName` remains the decoder's WebName. Both sync and
async byte drivers still share the same incremental decoder and declaration-completion
boundary. UTF-8 aliases keep matching-BOM/BOMless behavior; ASCII/Latin-1 aliases
keep BOMless selection from the initial UTF-8 decoder only. The unchanged
InvalidEncoding guard rejects contradictory BOMs/signatures, including UTF-8 BOMs
with ASCII/Latin-1 declarations. No payload is decoded early, replayed or retried;
borrowed-source ownership, 4096-byte raw buffer, two-character staging and
failure/settlement rules are unchanged.

The native wide-conflict table in `BomObservingStream` recognizes UCS width-family
aliases but explicitly does not define their decoder byte order. This earlier
same-family slice held `unicode` and `unicodeFFFE` for native decoder-switch
qualification; the later R-wide-alias section below adds only signature-consistent
private wide aliases. This earlier slice adds neither those wide aliases nor UTF-7,
Windows/code-page, Japanese optional encodings, unusual UCS-4 orders, EBCDIC or an
external transport override. Generic UTF-16 still requires its
matching BOM; UTF-32 still requires a declaration. Native decoder switching across
contradictory signatures is not compatibility authority for this strict bridge.

The mandatory corpus discovery contract remains 2585 IDs at buffers 1/7/64, using
original bytes and separating unsupported/policy outcomes from syntax verdicts.
The pinned transport oracle for `hst-lhs-007` (UTF-8 BOM versus Latin-1 declaration)
and all prior encoding oracles are unchanged. `OptionalEncodingProbe`'s six pinned
Japanese originals still expect UnsupportedEncoding and gain no support or credit.
No corpus archive is present in this worktree; this comparison used tracked corpus
contracts/evidence, not a new inspection or execution of the pinned originals.
No tests, builds, SDK/runtime probes or network operations were run. Coordinator-owned
verification must establish same-family alias selection, UTF-8 success with/without
BOM, ASCII/Latin-1 BOM conflicts, exact strict decoding (including high-byte controls),
case/chunk/buffer boundaries, wide-signature rejection, terminal failure and borrowed
sync/async behavior, while retaining the original experimental refusals. Fresh
independent review and authorized final-candidate gates remain required; this source
change is neither conformance/readiness approval nor default-backend adoption.

## Strict BOM/declaration conflict precedence (S-bom-precedence; source only)

Base: `e6b7fdd07cf263a6b3b0d0ca8c1699a0ceb4b335`. The strict declaration allowlist
previously masked the existing `InvalidEncoding` conflict for the actual
`hst-lhs-007` UTF-8 BOM / Latin-1 declaration. `CompleteEncoding` now reuses its
bounded name-to-kind switch before applying that policy, without selecting an
excluded decoder or reading/decoding payload. An actual BOM or detected wide
signature is authoritative; the default BOMless UTF-8 kind alone is not. Unknown
names keep the exact public unsupported-declaration reason even with a BOM.
Known excluded generic wide names without an authoritative signature also keep
that reason, rather than becoming signature contradictions. Matching excluded
aliases remain unsupported; this does not enlarge the strict UTF-8/UTF-16 profile.

The private and experimental name tables, folding bounds and admission behavior
are unchanged. Supported explicit/generic UTF-16 and BOM behavior, early unsupported
UTF-32 signature rejection, bounded reads, failure/settlement and borrowed ownership
controls are unchanged. No normative diagnostic-priority claim is made. #249/#250
remain deferred and are not addressed by this source change.

Coordinator-owned ordinary fixture work must retain the original `hst-lhs-007`
path/length/hash/rule and experimental `InvalidEncoding` pin, and assert the strict
public route's conflict rather than treating it as encoding-profile policy. Cover
known BOM/wide-signature conflicts, matching excluded aliases, unknown/overlong
names with and without BOM, and BOMless excluded declarations with the exact policy
reason. Retain supported UTF-16 and early UTF-32 rejection controls and the old
private/experimental oracles. No fixture or test changes, tests, builds, runtime
checks or network operations accompany this source-only implementation; independent
review and coordinator-authorized verification remain required.

## Private wide-family aliases (#7, R-wide-alias; source only)

This bounded change starts at `2b5bab119c9419c1dd95acac8cc159c69c276531`.
The parent verified .NET runtime v10.0.8
[`XmlTextReaderImpl.cs`, CheckEncoding lines 3219–3281](https://github.com/dotnet/runtime/blob/v10.0.8/src/libraries/System.Private.Xml/src/System/Xml/Core/XmlTextReaderImpl.cs#L3219-L3281),
Git blob `b169310c64c0c67559c08ca9df2d037db4b1aa03`, whole-file SHA-256
`5766642f85ee315ab84d36552b5184fe5c5d2b85411a27575fda6aae4df4d3f1`.
That source groups `ucs-2` / `iso-10646-ucs-2` / `utf-16` with detected native
UTF-16 and special-cases `ucs-4`. The EncodingData pin above independently maps
`unicode` to UTF-16LE (1200) and `unicodeFFFE` to UTF-16BE (1201). These are
parent-supplied source authorities, not a fresh retrieval, rehash or native probe.

Only Core's `!XML_EXPERIMENTAL_READER` placement gains five aliases:

- `ucs-2` and `iso-10646-ucs-2` retain detected UTF-16LE/BE, with a matching BOM
  or the existing standard no-BOM XML declaration signature. They reuse the strict
  UTF-16 decoder, including surrogate-pair handling, not a new UCS-2 scalar cutoff.
- `ucs-4` joins existing `utf-32` / `iso-10646-ucs-4`, retaining detected standard
  UTF-32LE/BE, with or without BOM. All UTF-32 input still requires a declaration.
- `unicode` selects LE and `unicodeFFFE` selects BE, exactly like the existing
  explicit-endian UTF-16 labels. Matching BOM or matching no-BOM declaration
  signature is required; opposite-order or wrong-width bytes fail InvalidEncoding.

Generic `utf-16` deliberately still requires a matching BOM, including in Core.
Native CheckEncoding's detected-UTF-16 grouping is not permission to weaken that
existing bridge rule. UCS-2 aliases use the detected-order semantics above; they
are not routed through the generic UTF-16 BOM requirement. UTF-8/ASCII/Latin-1
bytes carrying any newly admitted wide label fail InvalidEncoding, not a switch
into wide decoding. There is no reinterpretation of contradictory BOMs/signatures,
no decoder replay and no native-style switch to a contradictory payload encoding.
Case folding remains bounded at 19 characters; declaration spelling and decoder
WebName reporting, strict fallback, declaration commit, quotas and borrowed sync/
async transport lifetime are unchanged. Experimental placement retains its old table.

Source tracing covered all CompleteEncoding callers in CandidateXmlReader, the
four-byte signature selection and shared sync/async decoder path, BomObservingStream's
width-family classification and deliberate unicode/unicodeFFFE nonclassification,
and WideBomDeclarationTests' native-output comparisons (which can admit swapped
native decoding). Those public native-route oracles remain unchanged and are not
unconditional alias success or permission to reinterpret bytes in this bridge.
CandidateStreamEncodingTests and CandidateStreamInputTests retain the original
experimental table, generic UTF-16 no-BOM rejection, required UTF-32 declaration,
strict malformed/truncated decoding, unusual UCS-4 refusal and no-early-payload checks.
No public byte-route selection, test migration or optional-encoding support is added.
Unusual UCS-4 orders, EBCDIC, UTF-7, optional Japanese/code-page and arbitrary
registered-provider encodings remain unsupported. All original corpus bytes,
mandatory signature consistency and the `hst-lhs-007` transport oracle are preserved.

No tests were authored or run; no build, SDK/runtime, network or commit operation
was performed. Coordinator-owned verification remains due for both detected orders,
BOM/no-BOM and mixed-case labels, wrong-width/opposite-order/UTF-8 contradictions,
strict malformed/truncated units, supplementary characters, chunk boundaries,
terminal failure/no extra I/O and borrowed sync/async ownership. Preserve generic
UTF-16 BOM-required and original experimental refusal oracles. This is SOURCE only,
not acceptance, readiness, native decoder-switch parity or public byte-route approval;
fresh independent exact-candidate review and authorized gates remain outstanding.

## Private candidate settings observation (#7, R-reader-settings; source only)

Exact base: `bd235a99294c4ac18122f3a56aa093482209735b`.
Both private CreateCandidateReader factories freeze their actual options before constructing
CandidateXmlReader and pass that same options instance to the typed DepthLimitedXmlReader
constructor. The seam still requires the actual internal candidate type; neither settings
nor an arbitrary XmlReader can confer candidate provenance. The general wrapper constructor
and its injected-reader callers are unchanged.

Only this private factory wrapper exposes Settings. It captures document/entity character
limits and DTD Parse/Prohibit from those frozen options, with Document conformance,
CheckCharacters=true and CloseInput=false (borrowed Stream/TextReader). Async=true describes
the existing ReadAsync/token-bearing read path and completed-value GetValueAsync and
ReadValueChunkAsync adapters; synchronous Read remains supported. It is not a promise that
every inherited async/compound helper is implemented. DTD-on value chunks remain excluded;
the private async serializer routes still require DTD-off and their existing finite contracts.
Each Settings access returns a fresh mutable Clone, including during pending operations or
terminal states. Mutating it cannot reconfigure the parser, guards, ownership or later snapshots;
observation performs no source reads and does not alter pending/first-failure handling.

MaxDepth still comes from the same options and is enforced by both parser and wrapper;
XmlReaderSettings has no element-depth property. Independent entity/content-model depth
ceilings remain 64. Character accounting, encoding support, restricted internal DTD handling,
external-resource denial and all parser limitations are unchanged: these observations do not
claim native quota-boundary, DTD, helper or backend parity. No native resolver is installed
or advertised as the candidate's resolver; candidate external denial remains intrinsic.
The remaining framework defaults on the detached settings object are not new configurable
candidate features. Arbitrary XmlReaderSettings input is not accepted.

Source tracing found two public native factory wrapper calls and two private typed candidate
factory calls, plus general-constructor injection in tests. Before this change the wrapper
inherited XmlReader.Settings (null), rather than forwarding inner.Settings. Native and injected
wrappers retain that exact null behavior even if the inner reader exposes native settings;
raw Core/experimental CandidateXmlReader still inherits null. Native ReaderSettings creation
and direct native async serializer settings are unchanged. No tests, build, SDK/runtime,
network or exploit reproduction was run. This is source authorship only; fresh independent
exact-candidate review and coordinator-authorized verification remain required.

## Private awaited serializer qualification (#7, R-private-async-route; source only)

Exact base: `45689de2cdec1236cf49fdee0f9f2a63425640db`.
The typed candidate-factory DepthLimitedXmlReader now forwards token-bearing
ReadAsync directly to CandidateXmlReader.ReadAsync(token). Sync and candidate
async reads share one guard/publication core, including element depth, complete
attribute-event inspection, entity-reference rejection and sticky first failure.
The synchronous adapter requires completed work and never waits. The operation
fence stays acquired through awaited parser settlement and publication checks;
cooperative cancellation is checked after settlement, without replacing an earlier
guarded or escaping transport failure. Native declaration/DTD namespace corrections
remain excluded for the proven candidate. Injected readers do not gain provenance.
Native/injected async wrapper behavior remains inherited; their synchronous route
retains its existing checks.

Only the proven candidate gets GetValueAsync and ReadValueChunkAsync adapters:
completed Tasks carry the actual guarded Value/chunk result from already-materialized
content, without transport reads. Chunk admission still requires DTD-off, a published
interactive node and a value. No inherited synchronous I/O is advertised as async.

Internal DeserializeCandidateAsync<T> and DeserializeCandidateAsyncEnumerable<T>
explicitly select the existing candidate factory. Each shares the public route's
admission and binder, actual prepared options, root and typed conversion. Public
entries select native before admission/effects; there is no catch/retry/backend
fallback. ReadAsyncNode recognizes only the proven wrapper and directly forwards
the operation token, bypassing native correction logic and AsyncReadStream. The
list route retains cold single-use acquisition, linked method/enumerator tokens,
overlap exclusion and cleanup only after the awaited move settles. Borrowed streams
remain open; early disposal does not validate the unread tail.

Finite limits: built-in scalars and List scalar items only, no custom converters,
DTD prohibited and positive finite character quotas as on the public async routes.
Values remain materialized; character quotas are not byte or total-memory bounds.
The candidate factory's independent parser ceilings and existing encoding/profile
limits still apply. This is not thread safety, public backend adoption, general
async XmlReader helper support, host readiness, conformance or trim/AOT approval.
The factory's older synchronous-only comment predates this explicit internal route;
no public/default factory selection changes here.

Source inspection and git diff checks only: no tests authored or run, SDK/build,
runtime, network, exploit reproduction or old-oracle changes. Fresh independent
exact-candidate review and coordinator-authorized behavioral/compilation gates
remain required; historical evidence below does not verify this candidate.

## Retained awaited document graph (#7, R-document-await; source only)

Exact base: `b03df8441ff91a4c7c2798b3f4c5bb2098fec4a8`.
The existing document grammar in CandidateXmlReader.cs now has one maintained
mode/token ValueTask graph: ReadCore, EnsureContent, text, start/end elements,
DOCTYPE/internal subset, PI/XML declaration (including its local ReadField),
CDATA, whitespace and both Expect overloads. Children-content observations and
unresolved-reference publication remain in their original order. The only
InternalSubsetReader.cs change is private-to-internal accessibility of the
existing mode-aware ReadXmlCharacterAsync; its body is unchanged.

Entry and failure structure:

- The old synchronous Read signature completes ReadCoreAsync(false, default)
  through ParserInput.Complete, which rejects incomplete operations rather than
  waiting. False mode selects the existing synchronous lexer wrappers; their
  maintained cores and ParserInput false mode have completed-only awaits.
- The genuine public override Task<bool> ReadAsync() on this internal class
  adapts the internal ValueTask<bool> ReadAsync(CancellationToken) with AsTask.
  The token-bearing entry checks pre-cancellation before navigation, terminal
  admission, guard acquisition, node reset or input effects. It then selects
  ReadCoreAsync(true, token); it does not call synchronous Read.
- ReadCore retains the original GuardNavigation/terminal-state checks and sets
  _reading before any node/context mutation or await. The same try/catch/finally
  spans every suspension: FaultReader clears terminal parser/decoder/context
  state and the bare rethrow preserves the escaping failure; only finally
  releases _reading. No cancellation race abandons a pending operation.
  Existing namespace-resolver first-failure and input callback fences are
  unchanged. This is operation exclusion, not a new thread-safety guarantee.
- The unchanged ParserInput.RefillAsync awaits actual TextReader settlement,
  checks cancellation before commit and faults on failure. XmlStreamTextReader
  similarly retains its byte-read settlement/decoder boundary. Thus cancellation
  does not release the operation guard or borrowed refill storage early, and
  a late escaping transport failure is not replaced by an eager cancellation
  result. No new catch translates exceptions or retries a grammar operation.

Static compile/API trace (not compiler evidence):

| Document edge | Existing selected API |
|---|---|
| Character acquisition | ParserInput.PeekAsync/ReadAsync(bool, CancellationToken), returning ValueTask<int> |
| Name/QName/PI target | ReadNameAsync/ReadQNameAsync/ReadProcessingInstructionTargetAsync(token), returning ValueTask<string>; false branch uses the original string-returning wrapper |
| Content reference | ReadValueReferenceAsync(builder, Content, token), returning ValueTask<UnresolvedEntityReference?>; false branch uses the original wrapper |
| Attribute literal | ReadAttributeLiteralAsync(tokenized, AttributeValue, cancellationToken: token), returning ValueTask<(string Value, IReadOnlyList<AttributeValuePart>? Parts)>; false branch retains the out-parts wrapper |
| Comment/PI | ReadCommentAsync(origin, observer, token) / ReadProcessingInstructionAsync(origin, observer, target, token), returning ValueTask; false branch retains each original void wrapper |
| External identifier | ReadRequiredExternalIdentifierAsync(keyword, retain: false, cancellationToken: token), returning ValueTask<(string? PublicId, string SystemId)>; false branch retains its original wrapper |
| Internal subset | ReadModelAsync(stopAtEndBracket: true, retainEntityValueReferences: Standalone == true, cancellationToken: token), returning ValueTask<DtdModel>; false branch retains its original wrapper |
| XML characters | Existing ReadXmlCharacterAsync(builder, mode, token), returning ValueTask, now internally accessible |

Both source placements target net10.0 with latest language and implicit usings;
CandidateXmlReader.Navigation.cs retains the XmlReader base and synchronous
navigation/typed-helper implementation. The public override returns Task<bool>;
only its internal overload exposes cancellation. There is no claim that inherited
or existing typed/content/navigation helpers now perform genuine async I/O.
The declaration's local ReadFieldAsync returns ValueTask and captures the same
mode/token. Ref-like text-whitespace scanning is extracted unchanged into the
nonawaiting IsXmlWhitespace helper. Other span expressions (xml:space/version)
remain confined to nonawaiting expressions; no ref-like local crosses an await.

Structural inspection of this candidate found zero direct _input.Peek()/Read()
calls in CandidateXmlReader.cs and 92 awaits, all with ConfigureAwait(false).
Every document helper forwards the selected mode/token. Each lexer sync call is
only the false arm of an explicit mode selection; the true arm selects the
existing awaited API. No duplicate grammar, true-mode synchronous fallback,
blocking, task scheduling, replay, extra input copy or whole-document buffer was
introduced. The text whitespace helper retains the same four-character set and
chunk scan. Dispatch, declaration encoding-commit/no-extra-peek boundary,
entity-boundary checks, namespace processing, DTD policy/limits, observations,
node publication and error messages retain their original decisions/order.

Exact normal patch: `git diff b03df8441ff91a4c7c2798b3f4c5bb2098fec4a8 -- experiments/System.Text.Xml.Reader/CandidateXmlReader.cs experiments/System.Text.Xml.Reader/InternalSubsetReader.cs experiments/System.Text.Xml.Reader/PROVENANCE.md`.
Source checks only: exact base/clean admission, owned-path diff inspection,
API/caller tracing, await/transport-mode scan and git diff --check. No test
sources/oracles were edited, and no tests, build, runtime, network or external
resource access were run. No factory, serializer routing, policy, diagnostics,
namespace or decoder changes. No public serializer async/backend readiness,
conformance, compilation or behavior-equivalence acceptance is established;
coordinator-authorized verification and fresh independent review remain due.

## Retained awaited DTD grammar closure (#7, R-dtd-await; source only)

Based on `413b3b9b0ad060cd2dec340f9e2c399ff4a2eb38`, the remaining existing subset
orchestration and declaration grammar now use single maintained mode/token ValueTask cores:
ReadModel, declaration dispatch/ENTITY values, parameter-entity references, ATTLIST/type/default/
enumerations, ELEMENT/mixed/children/occurrence models, NOTATION/external literals and required
external identifiers/external ENTITY declarations. They await the retained lexical, QName,
comment, PI, reference and attribute-value cores directly; no synchronous grammar is replayed.
ReadAll and every existing internal synchronous signature/default/tuple remain unchanged.
ReadModel and ReadRequiredExternalIdentifier use Complete with false/default; new internal
ReadModelAsync and ReadRequiredExternalIdentifierAsync pass true/the supplied token for a
future document dispatcher. CandidateXmlReader and actual root wiring are untouched.

Structural proof (source inspection, not compilation or execution evidence):

- All 14 converted grammar bodies match their base bodies after explicitly normalizing awaited
  calls/mode-token forwarding, Name/Nmtoken adapters, PI's default null target and the attribute
  literal out-parts adapter to its existing tuple core. All 14 contain no synchronous acquisition
  or grammar calls. Each await forwards the same mode/token and uses ConfigureAwait(false).
- The call graph ends at the unchanged ParserInput PeekAsync/ReadAsync and RawPeekAsync.
  RawPeekAsync selects synchronous acquisition before any RefillAsync call when mode is false.
  Thus each false-mode leaf and, inductively, each enclosing grammar ValueTask is completed,
  including faults. Complete checks IsCompleted before GetResult; no incomplete task is blocked
  on, no task is scheduled and no true-mode transport can be reached from a false-mode call.
- True mode follows that same grammar to awaited refill, retaining subset entity identity,
  saved markup/declaration/value origins, quote/name/keyword progress, first-binding/retention
  decisions, builders, enumeration members, model frames/separators/particle state and pending
  tuple results across suspension. No source, quota, decoder or frame ownership changes.
- ReadModel's one-shot active-input admission, preloaded-frame profile rejection, top-level PE
  pop/separator behavior, nonconsuming closing bracket and both PublishModel sites retain their
  order. PublishModel and standalone/reference postchecks remain synchronous and unchanged.
  Entity lookup/PushEntity/PopEntity, PE-history assignment, profile/limit checks, predefined
  validation, token normalization, dictionary insertion and all pure operations stay synchronous.
- Losing declarations still fully parse without retaining unused replacement/default/model/
  enumeration/identifier text. First binding, reference retention, forward-unparsed checks,
  declaration diagnostics, XML11 policy/depth/replacement bounds and external denial are unchanged.
  NOTATION PUBLIC still permits an optional system literal; required PUBLIC still requires it.
  Identifiers remain inert syntax/metadata, not resolution or expansion permission.
- Comment/PI observer selection and invocation remain at the same grammar points, after complete
  delimiters through the unchanged callback fence. Already-canceled async admission does no
  grammar/I/O work or faulting; escaping failures after admission fault input. The unchanged
  transport awaits settlement, observes late failures and retains its pending-read lifetime fence.

Deferred dependencies: fresh independent exact-patch review; coordinator-authorized compiler and
full synchronous regression; dedicated genuine split-refill, callback/publication, cancellation/
late-fault, retained-origin/first-binding and allocation witnesses. No tests were authored or run;
no .NET, build, parser runtime, network or external-resolution gate was executed. Existing oracles
are untouched. Async document/root dispatch, public wiring, serializer/host adoption, general
concurrency safety and conformance/deployment approval remain outside this SOURCE assignment.

## Retained awaited reference/attribute slice (#7, R-reference-attribute-await; source only)

Based on `b91597b2e42a9f7fdd1d06c1867435e219e782b3`, ReadValueReference and
ReadAttributeLiteral now each have one maintained mode/token ValueTask core. Existing synchronous
signatures and defaults remain: Complete receives false/default, and the attribute adapter sets
its out parts to null before invoking the core, publishing the returned tuple's parts only on
success. Internal ReadValueReferenceAsync and tuple-returning ReadAttributeLiteralAsync provide
true-mode awaited entries for a later dispatcher; no root dispatch or public wiring changes.

Source invariants (not compilation or execution evidence):

- Every peek/read, Expect, context-specific name scan and XML-character scan in these cores
  awaits the existing mode/token helpers. The attribute core awaits the reference core directly.
  False mode is structurally completed through the retained synchronous acquisition branch and
  unchanged Complete checks; no incomplete operation is blocked on. True mode reaches existing
  awaited refill without replay, Task.Run or whole-document buffering.
- The reference location is saved before Expect('&'). Numeric radix/digit/overflow/scalar checks,
  semicolon ordering, unrescanned character results, general-reference name context, predefined
  decoding, EntityValue bypass/reference retention and unresolved-reference provenance are unchanged.
  Profile guards, entity lookup, unparsed/external policy and PushEntity remain synchronous in
  their original positions. No entity policy, limits or attack inputs are added or weakened.
- Attribute quote/opening entity identity, nullable retention sink, unresolved offsets/parts,
  closing-delimiter publication, '<' rejection, EOL/whitespace handling and character validation
  retain their order. PopEntity and pure tokenized normalization remain synchronous at their
  original points. Saved locations, scalar/digit progress, quote/frame identity, builders and
  reference lists survive suspension; no grammar is rescanned or normalized twice.
- Async entries reject already-canceled tokens before grammar/I/O work or input faulting.
  After admission, escaping failure/cancellation faults input. All acquisitions receive the same
  token; the unchanged refill awaits transport settlement and observes late failures before
  releasing its pending-operation fence. No pending read is abandoned.

No tests were authored or executed; no .NET, build, runtime or network gate was run. Fresh
independent exact-patch review and coordinator-authorized verification remain outstanding.
Existing oracles and other grammar/dispatch are untouched. This is source authorship only,
not whole-reader async readiness, concurrency safety, backend adoption or conformance approval.

## Retained awaited name/PI slice (#7, R-name-PI-await; source only)

Based on `7f54bff17f816e558476899a81f3a48ac3bbdef0`, this slice moves the existing
Name/NCName/Nmtoken scanner, shared QName helper and processing-instruction grammar into
single maintained ValueTask cores. Shared RequireWhitespace and SkipWhitespace now carry the
same explicit mode/token. All old synchronous signatures remain and use the unchanged
ParserInput.Complete adapters (IsCompleted before GetAwaiter().GetResult()). Internal
ReadNameAsync, ReadProcessingInstructionTargetAsync, ReadQNameAsync and
ReadProcessingInstructionAsync provide awaited entries for a later actual root dispatcher;
CandidateXmlReader and all existing dispatch remain synchronous and unchanged.

Source invariants (not compiler, runtime or allocation evidence):

- The shared cores propagate mode/token through every peek/read, content-model guard, Expect
  and XML-character scan. False mode reaches only the existing synchronous acquisition branch;
  its awaits are structurally completed, including faults. True mode reaches the retained
  ParserInput awaited acquisition, without blocking, replay, Task.Run or document buffering.
- Name context diagnostics, colon handling, Nmtoken colon admission, NCName start/continuation
  predicates and surrogate consumption/validation order are unchanged. The name builder,
  consumed high surrogate and QName prefix/local progress survive actual refills. No entity
  is popped by these scanners. EOF and error locations still come from the same acquisition
  and consumption sequence; the existing Complete implementation is untouched.
- PI target acquisition still occurs only when target is null. The existing explicit-target
  path is retained without rescanning or adding target validation; reserved case-insensitive
  xml rejection remains before data scanning. Immediate ?>, required/stripped separator
  whitespace, question marks in data, character/EOL validation and unterminated-input errors
  follow the same order. The saved origin and nullable builder survive suspension. Publication
  remains after the full closing delimiter, through the unchanged callback fence. A null
  observer still allocates no PI data builder/string or publication closure/delegate.
- Already-canceled internal async admission performs no grammar/I/O work or input faulting.
  Once admitted, escaping failures/cancellation fault input. Every acquisition receives the
  same token; the existing transport still settles before cancellation/commit, observes late
  failures and retains its memory/source lifetime and pending-operation fences unchanged.

No tests were authored or executed; no .NET, build, runtime or network gate was run. Fresh
independent exact-patch source review and coordinator-authorized compilation, synchronous
regression, split-refill/name/PI/callback/cancellation/late-fault and allocation witnesses remain
outstanding. Other DTD/document grammar, CandidateXmlReader.ReadAsync, public wiring, backend
adoption, host acceptance and conformance/deployment claims remain outside this source slice.
This is not general concurrent grammar safety or execution/readiness approval.

## Retained awaited comment slice (#7, R-comment-await; source only)

Based on `2018bb8cb61d19a26c5ab6ca79c6754e102786f1`, this slice moves, rather than copies,
ReadComment, ReadXmlCharacter and Expect (including its content-model parameter-reference guard)
into shared ValueTask grammar cores. Existing synchronous signatures remain. The internal
ReadCommentAsync entry awaits the same comment core with `asynchronous: true`; its compiler-retained
continuation keeps the origin, nullable builder, delimiter progress and surrogate/EOL progress
across actual physical refills. It starts at the two comment-opening hyphens, as the synchronous
entry does; callers still own recognition of `<!` and the saved opening location.

Source invariant proof (not compilation or execution evidence):

- Every synchronous adapter passes false/default and consumes its ValueTask only through Complete.
  Both Complete overloads check IsCompleted before GetAwaiter().GetResult(), including completed
  faults. No incomplete operation is waited on. From the shared grammar, all character operations
  carry the same explicit mode/token through ReadAsync, PeekAsync and RawPeekAsync. The only
  potentially suspending leaf is RefillAsync, guarded by `if (asynchronous)`; false mode executes
  the original bounded TextReader.Read request/callback/commit block instead. Thus, inductively,
  every false-mode await sees a completed ValueTask, including faults, and cannot register a
  continuation or reach async transport. ConfigureAwait(false) does not schedule completed awaits.
- Raw acquisition still returns buffered characters first, does not pop entities and uses the
  existing physical quotas and frame/state/count checks. Normalized Peek awaits RawPeek again
  after suppressing an XML11 CR tail: a one-character LF/NEL tail can require a second refill.
  Read alone advances location/capture/CR state, using the unchanged update block. Entity EOF,
  replacement normalization and invocation provenance remain unchanged.
- Expect retains the parameter-reference check before its actual-character check. Character
  validation still consumes XML10 CRLF and split surrogate pairs via the same scanner; XML11
  physical normalization and restricted-control provenance retain their existing conditions.
  Comment syntax/errors and the nullable observer-dependent builder are shared, not cloned.
  Publication occurs only after both closing hyphens and Expect('>') complete. Only an observed
  comment enters InvokeComment, so discarded values allocate no builder, value string or callback
  closure/delegate. Value conversion and callback remain inside InvokeCallback's fault fence.
- Already-canceled ReadCommentAsync admission performs no grammar/I/O work and leaves input alone.
  Once admitted, escaping failures/cancellation fault input. Tokens reach each raw peek and actual
  refill; RefillAsync still awaits transport settlement before cancellation/commit and retains
  late transport exception identity. Its existing pending-operation/callback fences and borrowed
  memory/source lifetime rules are unchanged. No cancellation race abandons a pending read.

Deferred dependencies: fresh independent exact-patch source review, coordinator-authorized compiler
and synchronous regression gates, and dedicated split-refill/cancellation/late-fault/comment
publication/allocation witnesses. None were authored or executed here. This is an internal,
single-owner comment slice, not whole-grammar concurrency safety or a public async reader.
CandidateXmlReader.ReadAsync, async document/DTD dispatch, remaining grammar continuations,
serializer/host adoption and deployment/conformance evidence remain separate work. No replay,
whole-document buffer, blocking wait, Task.Run, external resolution or guard relaxation is added.

## Bounded awaited transport prerequisite (#7, R-await-refill; historical source only)

XmlStreamTextReader explicitly overrides ReadAsync(Memory<char>, CancellationToken). Its awaited
Stream.ReadAsync driver and synchronous Read driver share the same Span-based, no-await
TryReadBuffered stage and bounded raw request/commit helpers. Bootstrap, strict valid-prefix
publication, saved decoder errors, one-byte preselection, encoding selection, two-character staging
and physical-EOF flush remain shared; no declaration or grammar is replayed or consumed by refill.
The caller still commits encoding only after the synchronous declaration parser consumes its end.

ParserInput.RefillAsync is an internal, explicit refill only for an exhausted, nonterminal physical
frame. It uses the existing remaining-quota-plus-one bounded request and count/state/frame/quota
commit with TextReader.ReadAsync(Memory<char>, token). Entity frames and buffered physical frames
reject and fault; terminal input rejects admission. Refill never pops an entity, consumes a character,
normalizes EOLs, changes location or captures text. A zero count records physical document EOF. At this
prerequisite revision no grammar caller invoked it; the retained comment slice above now does so
through its shared character cores, without restarting synchronous Read.

Tokens are checked at admission and after awaited transport settlement, before publishing a read.
There is no cancellation race/abandonment: a noncooperative source can delay completion indefinitely,
and a late transport exception is observed and remains primary over cancellation or guard failures.
Admitted refill/transport exceptions and observed post-admission cancellation terminally fault input;
already-canceled admission performs no I/O and leaves state unchanged. A TextReader supplied by the
caller may implement its async API using synchronous work; only this byte bridge explicitly awaits
Stream.ReadAsync, and this is not proof of the underlying source's implementation or host safety.

ParserInput's callback fence spans the await, with an atomic pending-refill admission guard; ordinary
read/push/pop/callback/capture/dispose operations reject while pending, even if the source swallows the
reentry failure. Fault releases frame registrations without clearing its fixed character buffer or
disposing the borrowed source. The awaited operation retains its frame and memory until settlement
and cannot commit after terminal failure. The byte bridge separately excludes overlapping reads,
encoding commit, attach and disposal while reading. Such reentry marks failure immediately, but byte/
character buffer clearing and decoder release are deferred until the active driver exits after
settlement. Source exceptions escape unchanged; borrowed streams/readers are never disposed. These
are single-owner operation fences, not general thread safety for grammar/state observations.

No public factory wiring, CandidateXmlReader async grammar, async XmlReader claim, async host
acceptance, external resolution, sync-over-async, Task.Run, replay or document buffering is added.
No tests were authored or run, and no build, runtime or network verification was performed for this
SOURCE candidate; independent exact-candidate review and coordinator-authorized gates remain outstanding.

## Synchronous refill seams (#7, R-refill; historical source-only extraction)

ParserInput now separates the I/O-free bounded physical-character request and commit from
RawPeek's existing TextReader.Read callback. The request is still buffer size or remaining
quota plus one; commit still checks active state and frame identity, then count, then quota
before publishing the buffer/physical EOF. The callback fence and enclosing fault boundary
stay in RawPeek. Refill does not advance location, normalize text, capture characters or pop
entities; entity exhaustion remains distinct from document EOF.

XmlStreamTextReader.Read now drives one I/O-free TryReadBuffered stage. False means raw input
is needed with zero output; true completes that character read, including zero at physical EOF.
Signature selection runs there only after four bootstrap bytes or EOF. Only the synchronous
driver calls ReadRaw: bootstrap still requests the missing portion of four bytes, then reads
one byte before encoding commit or up to the existing 4096-byte buffer afterward. ReadRaw's
post-callback state/count/EOF checks and CompleteEncoding's declaration commit are unchanged.
The stage drains staged characters first, checks a saved decoding error before requesting input,
and returns any produced prefix before another acquisition. Conversion still offers at most
one byte, uses the same two-character staging/flush/progress rules and catches only decoder
fallback; valid-prefix publication and failure ordering are not batched or replayed.

At that extraction revision these were private synchronous seams, not asynchronous APIs or a
resumable grammar. The bounded awaited transport prerequisite above supersedes only its lack of an
awaited refill driver and pending-operation lifetime policy. It does not establish grammar continuation,
serializer wiring, ownership transfer or async host compatibility. No tests, builds or runtime
verification were performed for the extraction; its historical evidence is not current acceptance.

## Guarded QName conversion seam (#7, R-qname; source only)

The candidate's existing exact QName/QName[] conversion now accepts a private-assembly
content collector. Its direct override still uses its own inherited ReadContentAs;
DepthLimitedXmlReader selects the seam only when its immediate inner reader is Core's
actual sealed Internal.Reader.CandidateXmlReader and the requested type is exactly
XmlQualifiedName or XmlQualifiedName[]. The wrapper collects once through its own
base.ReadContentAs(string/string[]), retaining wrapper Read/Value/attribute checks rather
than delegating compound navigation to the inner reader. Non-QName candidate conversions
retain inherited collection/conversion with the same candidate fence and guarded failure
checks. Native and injected noncandidate readers retain the original inherited base path. The public factory
remains native; no flag, new public API or general backend adoption is introduced.

The same ParseQName and framework XML-list splitting retain XML-S scalar trimming,
Fifth Edition NCNames, namespace lookup and cursor/scope timing. Null/candidate-self
resolvers remain self lookups; an explicit wrapper-self resolver is mapped to candidate
self for conversion only. Other explicit resolvers remain unchanged. The existing
candidate resolver-navigation fence is checked before any typed-content dispatch,
including inherited non-QName conversion, and still surrounds only caller LookupNamespace
callbacks; no navigation guard or fault bypass is added.
Collection remains outside the typed lexical-error catch. The wrapper rethrows its first
recorded failure before accepting a result or a replacement exception, and records a
terminal candidate error (including resolver-navigation failure) without making ordinary
lexical/conversion errors sticky. A resolver cannot publish success after swallowing a
recorded fence failure. This preserves synchronous failure identity, not recovery,
rollback, thread safety or a guard for every inherited compound helper.

Placement is finite: only the existing typed ReadContentAs dispatch and nonempty
ReadElementContentAs dispatch reaching it participate. Empty-element nondispatch,
other compound APIs, native behavior and experimental assembly identity are not widened.
The pinned XmlReader source cited below (hash rechecked) collects through virtual
Read/ReadAttributeValue/Value and dispatches element conversion before leaving scope.
No tests, builds, runtime or network operations were run for this change. This is SOURCE
authorship only; independent exact-candidate review and coordinator-authorized behavioral
verification remain due. The exact final tracked diff digest is supplied in the worker
receipt (not embedded here, which would make it self-referential).

## QName resolver callback fence (source candidate; verification pending)

Scalar and list QName conversion share ParseQName. Only a caller-supplied resolver's
LookupNamespace callback is fenced; null/self resolution and inherited content collection
remain outside the fence. During that callback, Read, Close, attribute Move* navigation,
ReadAttributeValue, ReadValueChunk, ResolveEntity and nested ReadContentAs reject before
mutation. Value also rejects before materializing a nonzero chunk offset; passive properties
and namespace lookups remain available. Rejection records ReentrantOperation and immediately
uses FaultReader to clear reader context and fault parser/stream input. The outer callback
boundary rethrows the recorded failure even if the resolver swallows it or throws something
else, so conversion cannot succeed or invoke later list callbacks. Ordinary resolver exceptions
without reentry retain existing conversion mapping and reader state. This is a synchronous
callback fence, not thread safety, an external-resource resolver policy change, or a guard
around every inherited XmlReader helper. Existing _reading semantics are unchanged.
No SDK commands or tests were run; independent review and behavioral verification remain due.

## Duplicate ATTLIST definitions (source candidate; verification pending)

The first lexical (element QName, attribute QName) binding retains its definition, order,
value, value parts, allowed values and origin. Losing definitions still parse every type,
enumeration token (Name for NOTATION, Nmtoken otherwise), default and reference, but do not
create an allowed-values list, literal value builder, normalized value/segments or definition.
ReadAttributeLiteral defaults to retaining values for instance callers; its nullable sink
still consumes characters and references and expands/pops known entities. Predefined references
accept that null sink. Existing malformed/external/unparsed entity, quota, unresolved-reference
and XML 1.1 checks remain on the parsing path; losing values do not record part offsets.
This is not an allocation-free or changed-quota claim. No SDK commands or tests were run;
behavior and stable errors require independent verification.

## Duplicate external entity declarations (source candidate; verification pending)

External entity identifiers on duplicate declarations are parsed into the existing nullable
literal sink: XML grammar, NDATA, whitespace, fragment, quotas and closing checks still run,
and predefined general-entity misuse is still reported after `>` even for duplicates.
Only the first binding allocates and stores `EntityDefinition` metadata. Internal entity values,
standalone/reference history and eligibility are unchanged. No tests or SDK checks were run.

## XML 1.0 DOCTYPE external identifier prefix (source only; verification pending)

Only `allowDtd:true` (necessarily XML 1.0) now reads the required external identifier
using the ENTITY [75] reader before applying external-resource denial. SYSTEM requires
one system literal; PUBLIC requires a PubidChar literal, XML S and a system literal.
The shared literal scanner retains quote, XML character/EOL and fragment checks.
NOTATION's PUBLIC-only alternative remains separate and unchanged. After optional XML S,
the next character must be `[` or `>` before `HasExternalSubset` becomes true and
`RejectExternal` runs. Neither delimiter nor internal subset is consumed on this path;
no URI is constructed, resolution/fetch attempted, or DTD/DocumentType published.
Malformed or incomplete prefixes leave the header fact unknown. Viable EOF prefixes
use `TruncatedToken`; invalid characters/separators and trailing header junk remain
syntax errors, not evidence of a denied well-formed external request. No-ID behavior
is unchanged apart from typed viable header EOF. DTD-disabled readers do not scan
these literals. In XML 1.0, after consuming the `DOCTYPE` keyword in element content
or the epilog, the reader reports `MalformedDocument` even when DTDs are prohibited:
placement already violates the document grammar. In the prolog it still reports
`DtdProhibited` immediately after the keyword without checking for following XML S;
that refusal is not a syntax verdict. No additional input lookahead is required.
All XML 1.1 profiles retain their historical diagnostic ordering.

Ignored DOCTYPE literals use the same scanner with retention disabled: its StringBuilder
is cleared after each validated XML scalar (at most two UTF-16 units of content), with
only a fragment flag retained until the closing quote. No caller-sized literal string
is copied or kept on this path. ENTITY/NOTATION metadata still uses quota-bound strings.
This is not a constant-total-memory claim: existing source buffers, Name scans and
physical document quotas/read-ahead remain unchanged. All reads still use ParserInput;
borrowed-source ownership, quota, reentry and terminal failure handling are untouched.

Source inspection used `/var/tmp/stx-p3-corpuszip01/original.zip` originals:
IBM not-wf P11 ibm11n01–04 (premature closing quotes/trailing junk and unterminated
system literals), valid P11 ibm11v01–04 (empty ENTITY IDs and external DOCTYPEs),
and OASIS p11fail1/2 and p11pass1 (NOTATION literals). These motivate source expectations,
not new corpus matches or pass claims. No tests, SDK, build or runtime execution was run;
fresh independent review and coordinator-authorized verification remain required.

## Reserved xml:space diagnostic (source candidate; verification pending)

`ParserErrorCode.InvalidXmlSpace` is appended after existing codes without changing
numeric identities. Only the existing reserved XML-namespace `space` invalid-value
guard uses it. Exact case-sensitive `default`/`preserve` admission after XML-S span
trimming, stored attribute values, ordinary malformed-attribute diagnostics, message,
current input location, inherited context and terminal fault cleanup are unchanged.
The former single-use generic failure factory is inlined at this guard.

The decoded edition matrix classifies this known optional report as `unverified`:
XML §2.10 permits reporting invalid xml:space values, which supplies no normative
syntax verdict. It is neither malformed-document pass/fail credit nor an external
policy exclusion. Earlier XML 1.1 and unresolved-reference gates retain precedence;
TYPE=error selection, execution eligibility and resource budgets are unchanged.
This is source-only authorship, not executed verification or readiness approval.

## Content entity boundary diagnostic (source candidate; verification pending)

The internal `ParserErrorCode.EntityBoundaryMismatch` is appended after existing codes,
retaining their numeric identities. It distinguishes proven content entity nesting violations
of XML 1.0 §4.3.2 from ordinary malformed tags; it changes no document acceptance policy.
`ReadEndElement` first retains generic `MalformedDocument` for a mismatched name. Only a
matching name with a different saved opening/closing entity invocation ID gets the owned
code, via `ParserInput.Throw` at the saved closing-token origin before any end node is published.
`EnsureContent` retains generic failure for absent boundary bookkeeping or a different
invocation ID. Only exhausted content in the matching tracked invocation with a different
element depth gets the owned code, at that entity's EOF before either stack/frame is popped.

`ParserFailure.EntityBoundaryReason` adds nullable internal throw-site evidence, independently
of the existing code and general-entity occurrence evidence. The two existing proven paths
set `MatchingEndTagCrossesEntity` and `ReplacementEndsWithUnclosedElement`, respectively.
Existing constructor/Throw calls remain source-compatible and default the reason to null;
no error-code ordinal, message, location, guard order, cleanup or acceptance changes.
The reason is a nullable enum, with no extra per-failure object or per-case parser logic.
SelectedDiagnostics' original `not-wf-sa-074` classification now requires the matching-end-tag
reason instead of message text, AND the existing boundary code, actual general-entity evidence
and positive invocation ID. Its observation/report shape and native no-category behavior
remain unchanged; this is not broader entity-boundary adjudication or runtime verification.

Source tracing covers both constructors' shared Read path, ReadText reference admission and
boundary pushes (including empty and nested invocations), deferred empty/end-element pops,
start-frame origin IDs, and both EnsureContent callers (Read and ReadText). Attribute/default
expansion and subset parsing retain their separate frame handling; no unused declaration is
newly inspected. ParserInput.Throw captures the failure before faulting input; Read's catch
still faults the stream bridge and clears nodes, pending references, element/boundary stacks
and namespace context. Quota, recursion, external-resource and profile checks are unchanged.

At milestone end recheck both constructors and buffers 1/7/64: balanced/empty/nested entities
still accept; cross-entity matching closes and unclosed markup at matching entity EOF reject
with the new code and exact saved-origin/EOF locations and invocation IDs; ordinary name
mismatches (including cross-entity ones), truncated tokens and missing/wrong bookkeeping
retain generic/previous diagnostics. Recheck quota/policy precedence, sticky Error reads,
cleared navigation/state, namespace restoration and all old acceptance/oracles. No native
workaround, test, build, SDK execution or acceptance migration accompanies this source change;
fresh independent review and coordinator-authorized milestone verification remain required.

## XML 1.1 content models (source candidate; verification pending)

Both internal `CandidateXmlReader` constructors append `bool xml11ContentModels = false`.
It requires `xml11:true`, `xml11ElementDeclarations:true`, `allowDtd:false` before reads.
It independently refines the element profile using the existing iterative bounded
EMPTY/ANY/Children/Mixed grammar; it may coexist with simple attributes. No DTD-wide
switch, instance validation or new validity checks are enabled. First declarations,
model publication and source/ownership/quota behavior are retained. Model PE tokens
fail UnsupportedDtdProfile before lookup, not as normative syntax evidence. ENTITY,
external resources remain excluded; subset comments/PIs are admitted; defaults still require
the separate simple-attribute flag. Without this flag all previous profiles retain
their grammar. Source review and coordinator-authorized behavioral verification are
still required; no SDK execution or corpus result is asserted here.

## XML 1.1 simple attributes (source candidate; verification pending)

Both internal `CandidateXmlReader` constructors append `bool xml11SimpleAttributes = false`.
It requires `xml11:true`, `xml11ElementDeclarations:true` and `allowDtd:false`, checked before
source reads. Leaving it false preserves the element-only profile. The refinement admits
`ATTLIST` with QName element/attribute names, CDATA/ID/IDREF/IDREFS/NMTOKEN/NMTOKENS, #IMPLIED, #REQUIRED,
quoted defaults and #FIXED quoted defaults through the existing `ReadAttlistDeclaration`.
Enumeration/group openers and all other named types (including NOTATION) fail at type dispatch,
before their bodies. Unsupported definitions fail even when an earlier binding would win.
ENTITY, PE, externals and element content groups remain excluded; subset comments/PIs are admitted.

The existing bounded literal reader handles numeric/predefined references; other general references
fail UnsupportedDtdProfile before lookup or expansion, including preloaded bindings. Physical XML 1.1
CRLF/CRNEL/CR/NEL/LS normalization remains in ParserInput; literal attribute whitespace becomes
space. Reference results bypass physical/literal normalization: referenced tabs, CR, NEL, LS and
RestrictedChar retain their scalar values (literal RestrictedChar fails). Every admitted non-CDATA type collapses/trims
only spaces after this pass. Already-normalized defaults are inserted without re-normalization.
Document quotas, sticky failures and closing-DOCTYPE model-publication guards are unchanged.

Existing first lexical bindings win; explicit attributes suppress defaults by lexical QName.
Defaults enter the existing namespace pass before element/attribute prefix resolution. Default
namespace declarations affect unprefixed elements, not unprefixed attributes; expanded-name
attribute collisions still fail even across distinct lexical aliases or explicit/defaulted pairs.
No required-presence, fixed-value, token membership, name/token lexical validity, single-token
cardinality, ID uniqueness, IDREF lookup, ID-default restriction or other validity enforcement is added. No model is published for a failed subset, including unsupported losing declarations.

Source tracing covered these paths, not execution. Coordinator-owned fixtures should exercise
both constructors and invalid flag combinations without reads; buffers 1/7/64; default/explicit
CDATA and all admitted named token types; numeric versus literal whitespace/restricted characters; namespace defaults,
alias collisions and explicit suppression; unsupported types/declarations/references (including
losing declarations); quotas and terminal no-publication behavior. No SDK/build/test was run here;
fresh independent source review and coordinator-authorized verification remain required. This is
not XML certification, general DTD support, publication or serializer backend adoption.

## Inert XML 1.1 element declarations (source candidate; verification pending)

Both internal `CandidateXmlReader` constructors append `bool xml11ElementDeclarations = false`.
Selection requires `xml11:true` and `allowDtd:false`; invalid combinations throw before source reads.
This does not enable or fall back to the full DTD profile. The existing DOCTYPE dispatcher and
single-pass internal-subset parser accept an absent, empty or whitespace-only subset, or a sequence
of `<!ELEMENT QName ANY>` and `<!ELEMENT QName EMPTY>` declarations, comments and processing instructions with optional intervening XML whitespace.
The existing XML 1.1 physical EOL normalization applies. No subset copy is reparsed.

All explicitly selected XML 1.1 element-declaration refinements admit subset Misc without a new flag.
Comments and PIs use ReadComment/ReadProcessingInstruction: NCName PITarget, case-insensitive xml
reservation, restricted literal control rejection and physical EOL normalization are unchanged.
References in their data remain literal. Subset comments never become document nodes; subset PIs
are likewise suppressed as nodes and reach only the opt-in InternalSubsetProcessingInstruction callback.
The DTD-free profile is unchanged. No resolver or additional resource access is enabled.

Comment capture is observer-dependent: `ReadComment(origin, observer)` creates its value builder
and string only when an observer is supplied, and delivers it through `ParserInput.InvokeCallback`.
Subset parsing retains the optional comment observer API; `CandidateXmlReader` supplies none for
subset comments and uses a cached publication callback for document comments. The nullable character
sink still consumes both supplementary UTF-16 units and performs the same validation, quota and EOL
processing. Raw `DocumentType.Value` capture and PI paths are unchanged. This source-only change has
not been SDK/build/test verified and makes no global allocation or performance claim.

Dispatch rejects other declaration kinds before reading their bodies;
conditional sections are rejected before their readers/callbacks, parameter references before
name lookup/expansion, and model groups/mixed content before entering their parsers. Malformed
syntax still fails through existing grammar guards. External DOCTYPE identifiers remain unconditionally
denied by the existing external-resource guard, without reading identifier literals or fetching.
Existing bounded source buffering/read-ahead is unchanged; these are grammar/effect boundaries,
not a promise that the underlying source never buffers bytes after a rejected token.

Element declarations remain nonvalidating: ANY/EMPTY do not constrain instance content, QName
bindings or root-name matching, and duplicate names keep the first declaration. Existing encounter
order, origins, quotas, borrowed input ownership and DocumentType subset capture are reused.
`Dtd` is published only after the closing DOCTYPE grammar and existing publication gates succeed;
a failed subset publishes no partial model. No public API, conformance matrix routing, corpus
expectation, serializer backend or old oracle changes are included. SDK/build/test execution and
fresh independent review remain coordinator gates; source authorship is not readiness approval.

## Bounded XML declaration fields (source candidate; verification pending)

`CandidateXmlReader.ReadDeclaration` follows XML 1.0 Fifth Edition productions [23]–[26],
[32] and [80]–[81]: required version, optional encoding, optional standalone, then optional
XML S and `?>`. Known field names use the existing bounded `Expect(string)` scanner,
not an arbitrary Name scan or an unbounded pseudoattribute list. At most three fields are
built; empty, repeated, out-of-order, unseparated or unknown fields fail before an extra
field/value is built. Impossible syntax intentionally fails earlier than the old list scan;
EOF on a viable partial keyword, separator, quoted value or terminator remains TruncatedToken.
Valid values and declaration capture remain quota-bound, not constant-total-memory storage.

Accepted pseudoattribute names, values, quotes and locations retain their existing form.
For XML 1.0, declaration-node `Value` converts retained physical CRLF and lone CR to LF
before publication (§2.11), including whitespace around `=` and between fields. This matches
the pinned native `ParseXmlDeclaration` / `EatWhitespaces` normalization path. Only the
published string changes; physical input accounting and `DocumentType` capture do not.
VersionNum (`1.` plus ASCII digits), EncName and yes/no validation all precede XML 1.1 profile
and Stream encoding policy. Decoder selection, Standalone metadata and declaration publication
remain after complete `?>`, with no payload peek after that delimiter. This changes no global
name grammar, encoding policy, backend or other reader. P23 examples are source motivation,
not new corpus matches or execution evidence. No tests/build/SDK verification has run for this
source change; independent review and coordinator-authorized verification remain pending.

## Explicit XML 1.1 selection (source candidate; verification pending)

`CandidateXmlReader` offers `bool xml11 = false` on both constructors. Explicit selection
implements a narrow, by-default DTD-free XML 1.1 Second Edition / Namespaces 1.1 subset, not all of
either specification. `allowDtd && xml11` fails before source reads. Selection requires a
leading XML declaration with exactly version `1.1`; absent declarations and version `1.0`
fail. The default XML 1.0-compatible path, including its existing version policy, is unchanged.

After the complete declaration and encoding selection, XML 1.1 §2.11 physical CRLF and CRNEL
pairs become one LF; lone CR, NEL and LS become LF in ParserInput before grammar decisions
in markup, attributes, text, comments, PIs and CDATA. Bootstrap accepts only XML 1.0 whitespace
in the declaration (CR and CRLF are handled, including successive CRs). NEL/LS are rejected
before and anywhere inside the declaration, even after version recognition. This is an explicit
conservative profile limitation: §2.11 says these characters cannot be reliably recognized until
the declaration has been read. Completion performs no payload peek; the stream decoder retains
its existing one-scalar bootstrap until CompleteEncoding commits the declaration's encoding. Numeric reference results bypass this normalization. Physical
decoded UTF-16 document quotas still charge both members of collapsed pairs. Locations use
normalized line/column coordinates. The existing strict, borrowed-stream encoding bridge is
unchanged: no predecoder, fetch, resolver or ownership transfer was added. Declaration values
retain their existing ASCII lexical restrictions; EOLs in quoted declaration values are not
admitted as value characters.

XML 1.1 §2.2 RestrictedChar intervals are accepted through numeric references only; NUL,
unpaired surrogates and out-of-range references fail. Supplementary scalar pairs remain valid.
Names use the existing specification-derived shared name intervals. Reserved namespace bindings
remain forbidden. Namespaces 1.1 named undeclarations (`xmlns:p=''`) are supported only in
this selected profile. An empty XmlNamespaceManager binding masks the inherited named binding;
prefixed element/attribute use then fails. LookupNamespace reports null for the absent named
binding, scoped dictionaries (Local/ExcludeXml/All) omit it, and LookupPrefix never reports an
undeclared named prefix for the empty namespace (only an unbound default prefix can match).
The actual manager PushScope/PopScope retains the mask on start/end/empty-element nodes and
restores the outer binding on the following Read. Default undeclaration and reserved xml/xmlns
rules remain unchanged; this is not full Namespaces 1.1 support.

These changes are repository-authored specification adaptations, not a new upstream runtime
import. The redundant untracked `Xml11ProfileChecks.cs` self-test was removed; actual tests are
owned separately by the coordinator. These changes have not been compiled or executed at this
source stage. Fresh independent review and coordinator-authorized SDK verification remain required,
including buffer 1/7/64 bootstrap/encoding boundaries and namespace resolver/restoration coverage.
No conformance certification, public API promotion, serializer adoption or DTD support is implied.

## Current P3 standalone decision (restricted experimental profile)

Per [#7 P3 decision](https://github.com/ChaseDRedmon/System.Text.Xml/issues/7#issuecomment-7178641748), retain eager final-binding checks for raw syntactic general references in EntityValue in the restricted standalone=yes profile, including unused/losing declarations. Name checking is not expansion: §4.1 includes standalone=yes; §§4.4.7/4.5 leave bypassed references unexpanded. This is a compatibility decision, not a definitive W3C ruling or certification. CharRef-generated ampersands are not rescanned as raw references. Actual content inclusion (including CDATA/comment/PI recognition) and explicit attribute/default inclusion remain context-sensitive. Keep the empty-internal-PE-only profile and external denial. Historical A3-P controls remain historical; distinguish raw from generated ampersands and retain used/unused/losing/relayed, attribute/default and buffer 1/7/64 checks. E13 and valid-sa-114 do not decide this policy.

## Current preceding-PE unresolved-reference profile

The whole-document candidate now preserves an absent general binding only when standalone is omitted
or `no` **and an internal parameter-entity reference has already been successfully admitted**. Direct
`InternalSubsetReader` use remains strict by default. A later PE cannot authorize an earlier default;
a later general declaration cannot retroactively replace its preserved unresolved identity.

Content exposes `XmlNodeType.EntityReference`, Name/LocalName and saved occurrence metadata/location,
with empty Value, HasValue=false and CanResolveEntity=false; ResolveEntity remains unsupported.
Explicit attributes and defaults retain literal `&name;` spelling plus immutable value segments.
ReadAttributeValue traverses text/reference segments, restarting that immutable representation on
attribute reselection even after Value trims the cached string remainder. Escaped literal spellings
remain text, not references. Text-fragment locations retain the existing normalized-coordinate ceiling.
Unresolved namespace, xml:lang and xml:space values explicitly fail UnsupportedDtdProfile before binding.

Known bindings still use unchanged external/unparsed/recursion/depth/atomic-quota checks. Missing
references create no replacement frame, resolver access or replacement charge. Standalone=yes with
admitted PEs is limited to the closed empty-binding profile below; full inclusion provenance,
unread-PE/validity classification and late-PE cases are not resolved. Earlier strict-lookup/profile
statements below describe their historical scopes; these current sections supersede them only for the
specified profiles. Production remains native System.Xml; the candidate is internal, nonpackable and unwired.

Unresolved occurrences separately record `IsInParameterEntityExpansion`: whether any logically active
entity frame is a PE, including suspended parents. This differs from the current-frame
`IsInParameterEntity`, prior-admission `HasParameterEntityReferences`, and declaration origin. A
PE-declared GE used later in root content has no active PE inclusion; a root-declared GE invoked by a
PE-supplied default does. The existing active Name/Kind set supplies the observation in O(entity depth)
on missing bindings, without a new cache or permission predicate. A preloaded PE can yield true while
prior-admission history is false and strict lexical use still fails. Captured scalar facts survive
fault/close; live inclusion clears with the existing Pop/Fault/Dispose lifecycle. This observation is
not full inclusion provenance or a standalone/validity classifier and changes no acceptance policy.

### Closed standalone=yes empty-PE profile

After successful subset parsing, standalone=yes may publish a DTD with admitted PE references only
when every effective first-wins parameter binding is internal and has empty replacement text. Every
successful PE lookup uses those retained bindings, so none can supply an external markup declaration
in the XML §2.9 sense. Root declarations can still supply defaults, normalization and ordinary bindings.
The conservative scan also excludes unused nonempty/whitespace/external effective PE bindings when
PE history exists; without PE history the previous behavior is unchanged. Losing declarations remain
scanned and first binding wins. No new inclusion cache, permission flag or public API is introduced.

Actual-use missing references remain fatal for standalone=yes in content, explicit attributes and
defaults, with saved occurrence metadata. Raw EntityValue declaration checking for standalone=yes is
specified below; other bypass policies retain their documented §4.1 tension. Internal-subset grammar,
known-unparsed validation, external-resource,
recursion, depth, atomic quotas and borrowed-source lifecycle retain their shared guards. This closed
profile is not a general standalone/validity classifier, full inclusion provenance or production adoption.

### Core-only unused internal PE binding correction (R-inert-pe-inclusion, #7)

At base `9ceefecfd37a74cee5e1e0e36305cc7da9ece1b7`, the Core-linked reader narrows
only the unused-nonempty-internal-binding exclusion above. With standalone=yes and admitted
PE history, unused nonempty internal first bindings no longer exclude a document when every
actually admitted PE replacement was empty. The `XML_EXPERIMENTAL_READER` build retains the
original conservative scan and all old experimental/raw expectations unchanged.

`ExpandReferenceAsync` looks up the retained first binding, calls `PushEntity`, then records
nonempty inclusion. `PushEntity` rejects external targets, recursion and depth/identifier limits
and atomically charges the replacement before publishing its frame. Failed admission records no
new evidence; successful empty admission still sets the existing `_hasParameterEntityReferences`.
The new Core-only monotonic fact is neither declaration origin nor active-frame ancestry.
Under XML §2.9, an ordinary unused root internal PE declaration does not itself supply markup
from a PE. Empty-only admitted replacements cannot supply such declarations, regardless of other
unused internal replacement text. No broader standalone/validity classification is claimed.

Any actual nonempty admission still triggers the original first offending effective-binding scan,
including an earlier unused nonempty binding and its saved declaration location. External effective
PE metadata remains excluded whenever PE history exists, even when unused or its identifier is empty;
external DOCTYPE/actual entity denial is unchanged. Declaration origin (`IsFromParameterEntity` /
`IsExternalMarkupDeclaration`), raw known-unparsed checks, final-first-general-binding raw checks
(including unused/losing owners and forward targets), generated-ampersand non-rescanning, grammar,
quotas, limits, fault precedence and publication ordering are unchanged. This adds no PE expansion
semantics or permission, and does not adopt a replacement serializer backend.

Source evidence selected: `InternalSubsetReader.ExpandReferenceAsync`, `ReadDeclarationAsync`,
`PublishModel`, `RequireDeclaredEntityValueReferences`; `ParserInput.PushEntity`;
`ParserContracts.DeclarationOrigin`; `CandidateXmlReader.ReadDoctypeAsync`; and the existing
`DtdPolicyMetadataTests.Standalone_empty_parameter_bindings_admit_only_the_closed_profile` and
`DtdStandaloneEntityValueTests` controls. Historical verification summaries are not execution
evidence for this candidate. No tests, builds, runtime probes or network access were performed.

Deferred coordinator witnesses (not authored or run here): Core empty-only admission plus unused
nonempty/whitespace internal bindings; first-empty/losing-nonempty bindings; actual nonempty admission
with and without an earlier unused nonempty binding (same diagnostic selection/location); unused
external metadata and actual external denial; raw missing/forward/losing/known-unparsed and generated
ampersand controls; quota/depth/admission failures and terminal/publication behavior. Cover synchronous
and asynchronous text/byte routes at buffers 1/7/64, and retain the experimental closed-profile/raw
oracles without relaxation. Fresh independent review and authorized final verification remain deferred.

### Standalone=yes raw EntityValue declaration checking

For the admitted whole-document standalone=yes profiles, XML §4.1 Entity Declared now also checks raw
general references in unused and losing EntityValue declarations. Bypass (§4.4.7/§4.5) still leaves the
replacement spelling unexpanded. After closing DOCTYPE grammar and the existing PE profile gate,
before publishing Dtd/defaults/DocumentType, the reader checks saved raw names against final first-wins
**general** bindings or predefined names. Later declarations are permitted; attribute-default visibility
still uses its encounter-time rules. A root-declared parameter owner is not an occurrence inside a PE.

Only original raw references are checked: CharRef-produced ampersands and replacement markup are
not rescanned. Failure is MalformedSubset at the saved ampersand location, without an expansion-time
UnresolvedReference record, replacement frame, charge or I/O. Existing known-unparsed validation runs
first; grammar, quota, source/reentry and unsupported nonempty-PE failures retain precedence over this
new check. The temporary ledger clears after validation; unsupported faults can retain budget-bounded
managed tuples until the reader is collected (the configurable character quota is not a total-memory cap).

Direct ReadModel/ReadAll and non-yes bypass behavior remain unchanged. Original valid-sa-114 has no
standalone declaration and remains outside this correction. Broader §4.1/non-yes policy, unused cycles,
full inclusion provenance, validity, native parity and production adoption remain unclaimed. Historical
sections below describe their original scopes; this section supersedes their standalone=yes bypass only.

Local Loop40 final gates recorded 117 focused and 3349 unfiltered tests in each Release/Debug build,
3344 retained identities, five added and none retired; separate builds had zero warnings/errors.
The first full Release run retained two stale-fixture failures before their reviewed correction.
The original 252-byte E13 fixture now produces the preserved ent2 reference at 7:6 at buffers1/7/64.
Both Stream reports change exactly those three rows to accept/pass; all other rows and input hashes
are unchanged, and decoded-name reports remain byte-identical. This is bounded nonvalidating-profile
evidence, not full XML conformance or general DOM/helper compatibility. Local receipts and reviews:
[Loop40 evidence](../../artifacts/loop40-discovery-20261109T011635Z/).

## Pinned upstream basis

dotnet/runtime v10.0.8, commit b82454cad0aaaae3db2cf18fbf2cccc36e201ccc:
- XmlTextReaderImpl.cs, SHA2565766642f85ee315ab84d36552b5184fe5c5d2b85411a27575fda6aae4df4d3f1:
  ReadData (around3330–3485), PushInternalEntity/RegisterEntity (8031–8088),
  RegisterConsumedCharacters (9518–9557); PI scanners (6189–6446), comment scanners (6447 onward),
  ParseNumericCharRefInline (7211 onward), DTD comment/PI bridge (2473–2513).
  Candidate document/navigation contracts were checked against public-reader members (882–1491),
  XML declaration (3584–3830), namespace/xml:space binding (4969–5078), text (5388–5670),
  DOCTYPE (6710–6726) and whitespace classification (7856–7885). Public reference API docs were
  independently inspected; this is selective source coverage, not an exhaustive upstream audit.
- XmlTextReaderImplHelpers.cs, SHA25657eb268fb6c17e9cedbdbba476173783d88742e89b8c2f56ef03e45703c4b9c3:
  ParsingState (around24–115).
- DtdParser.cs, SHA2565cc771d9e587680eb9ef9aa699b28459636e4da73dc702f76cf5b46f8b9424e8:
  ParseEntityDecl, ScanLiteral (2391 onward), HandleEntityReference (3242 onward),
  comment/PI dispatch (1366–1410), ParseAttlistDecl/Type/Default (644–933), names and
  top-level parameter-entity expansion. Attribute data/normalization are rewritten without SchemaAttDef,
  SchemaElementDecl, DtdValidator or other private schema dependencies.
  Element/group/mixed routines (928–1205) and notation/external-ID routines (1302–1350,1466–1551)
  inform the new grammar scanners, without ParticleContentValidator or SchemaNotation imports.

Original files are locally hash-pinned by tools/XmlParserAudit/source-pins.json, not copied wholesale here.
The state/accounting/grammar concepts were rewritten into a deliberately smaller contract.
The upstream MIT notice/permission/disclaimer is preserved in DOTNET-LICENSE.txt.
No upstream generated Unicode tables, SR diagnostic resources, schema validators, XHTML resources or
corpus files are imported. XmlNameCharacters uses the explicit scalar intervals in XML Fifth Edition
productions[4]/[4a], not native XmlCharType tables or Unicode-category approximations. Their dependencies/notices require a fresh review if a later milestone imports them.
This is bounded provenance documentation, not legal assurance for a future full fork.

## Explicit adaptation decisions

- One caller-owned decoded TextReader, or an owned byte bridge over a caller-owned Stream, feeds the
  same fixed-size ParserInput refill buffer. Root text is charged on refill, with at most one excess
  UTF16 unit admitted to detect the quota boundary; rejected characters are not published. Byte read-ahead
  is independently bounded, not a byte quota; the BOM is not counted as document characters.
- XmlStreamTextReader uses strict public BCL Decoder.Convert, retaining partial byte sequences until
  completion and flushing at physical EOF. It supports UTF8/UTF16LEBE/UTF32LEBE/Latin1/ASCII only.
  Encoding names are case-insensitive, exact allowlist: utf-8,utf-16,utf-16le,utf-16be,utf-32,utf-32le,
  utf-32be,iso-10646-ucs-4; Latin-1: iso-8859-1, iso_8859-1, latin1, l1, ibm819, cp819, csisolatin1;
  ASCII: us-ascii, ascii. Aliases select the same strict decoder after a complete declaration;
  `EncodingName` describes the selected encoding, not the spelling in the declaration.
  No arbitrary provider discovery/registration, code-page dependency, permissive replacement or parser retry.
  The alias extension is source-only; it does not make malformed IBM P23 declarations well formed.
  Unknown names and unusual UCS4/EBCDIC signatures fail UnsupportedEncoding; malformed bytes and
  BOM/signature/declaration contradictions fail InvalidEncoding (both real public XmlException-derived).
- Initial four-byte detection distinguishes UTF32 BOMs before UTF16. Generic UTF16 requires a matching
  BOM; related explicit endian UTF16 can omit it with a matching declaration. UTF32 always requires
  an encoding declaration, including with BOM; generic UTF32/UCS4 follows detected order. No external
  transport encoding override exists. UTF8 defaults without a declaration; BOM-qualified UTF16 may
  omit the declaration. XML §4.3.3 is normative; Appendix F detection guidance is non-normative.
- The document parser alone validates the XML declaration; byte preselection returns its first scalar
  immediately, offering only one queued byte per conversion. After its final '?>', the same parser
  selects the definitive decoder before peeking/publishing payload, without replaying input or resetting
  quotas. Non-declarations select before first-node bodies. Preselection's byte-at-a-time source I/O
  is a known performance ceiling; bounded raw read-ahead is an upgrade if profiling warrants it.
  Normal input uses a4096-byte buffer and at most two staged UTF16 units for request-size1 pairs.
  These are bridge buffers, not total parser/header memory: existing document quota bounds token capture.
- Stream construction/close never reads/seeks/queries/disposes the source. The wrapper is owned and
  cleared on failure/close; the caller Stream/TextReader is not. After EACH successful raw read, attached
  ParserInput state is checked before more I/O, including probe reads with swallowed reentry. Only
  decoder-origin fallback exceptions are wrapped; arbitrary source exceptions retain identity.
- Replacement text is immutable memory, charged eagerly and atomically against document AND entity
  limits. Frame and invocation metadata remain operation-local; no per-expansion copy of replacement text.
- Parent buffer/cursor, CR state, line origin, base URI, normalization flag and invocation ID are restored.
  Entity exhaustion is explicit: Peek/Read return-1 without consuming the parent; PopEntity is mandatory.
- Active names are keyed by name plus general/parameter kind, preventing recursion through freshly
  allocated equivalent definitions while allowing later reuse. Entity-depth policy is separate from
  element depth; CandidateXmlReader independently bounds open elements (default64,valid1–1024).
- Structured ParserFailure derives from the real framework XmlException using its public constructor.
  No framework public types are copied and no internal settings/base/exception hooks are referenced.
- External-reference operations fail without resolver or URI I/O. Errors terminally release frames and
  active registrations; close is idempotent and leaves caller input open.
- Input is synchronous and single-owner, not concurrently thread-safe. Source-read and markup callbacks
  cannot reenter peek/read/push/pop/close or callback dispatch; detected reentrancy terminally faults even
  if the callback swallows it. Escaping callback exceptions retain identity and terminally fault input.
- InternalSubsetReader is a real lexical consumer: whitespace, quoted internal and inert external/
  unparsed ENTITY declarations and top-level references to previously declared parameter entities, plus comments, PIs, ATTLISTs,
  ELEMENTs and NOTATIONs. First stored declaration wins; duplicates still parse for well-formedness.
  Duplicate element declarations parse all particles, occurrence indicators and delimiters under
  the same nesting limit without building another content-model string or replacing the first origin.
  Duplicate notation declarations consume and check their PUBLIC/SYSTEM literals without building
  identifier strings or replacing the original metadata. This is not a notation-uniqueness validity check.
  No token/declaration/literal can span a popped entity boundary. Top-level entry/exit is an implicit
  separating boundary equivalent to §4.4.8 padding for this complete-token grammar; spaces are not
  materialized or charged. This does not implement external-PE/declaration-internal padding behavior.
  Missing parameter declarations remain strict profile errors, not nonvalidating validity classification.
- One shared scalar name scanner now handles XML Fifth Edition [4]/[4a] through U+EFFFF, including
  supplementary UTF16 pairs split across refills. NCName contexts exclude colon (entities/references,
  notation names and PI targets, per Namespaces1.0 §7); QName permits one NCName separator and Nmtoken
  permits all NameChars including colon at any position. Values above the name ceiling can still be
  legal XML characters. No normalization/case folding, Unicode categories, or native name fallback.
  Surrogate pairs cannot join entity frames; budgets continue to count UTF16 units, not scalars.
  Literal values/comments/PI data share
  XML-character and surrogate checks, normalizing source CR/CRLF but not already-normalized PE text.
- EntityValue decodes decimal/lowercase-x hexadecimal CharRefs once, checking Unicode overflow and
  XML character legality. Decoded delimiters are data, not rescanned in the same declaration.
  General references, including predefined and forward references, remain textual for later expansion.
  PE references within internal-subset declarations (including declarations in internal PE frames) are
  malformed per §2.8; no external-entity context exists. CharRef-produced CR survives later internal-PE use.
- Comment/PI scanners validate complete delimiters and emit optional callbacks only after token completion.
  PI targets cannot be case-insensitive xml; data requires delimiter whitespace unless empty.
  References inside comments/PIs remain literal. Callback locations identify the opening '<', not
  framework XmlReader value positions. Callbacks stream prefixes; later failure does not retract events.
  Omitting a handler discards that markup value in standalone subset use. Document comment/PI
  observers are supplied separately from subset observers; CandidateXmlReader does not publish subset
  markup as document nodes. Unobserved PI data uses no StringBuilder or value ToString, but still runs
  the shared nullable ReadXmlCharacter scanner for character/surrogate/EOL validation and input quotas.
  Raw physical subset capture remains independent of observation. The direct subset constructor retains
  its optional PI callback with the opening SourceLocation. CandidateXmlReader's optional two-string
  subset registration can be enabled, replaced or disabled between PIs, including by a callback. Each
  PI snapshots its observer at dispatch: changes during that PI apply to the next PI. Registration
  adapts the callback once, not per PI; only actual invocation creates a capturing dispatch delegate,
  still guarded by ParserInput.InvokeCallback. Document targets remain pre-read for XML-declaration
  dispatch, with the existing atomization and depth at publication. These are source-only changes,
  not allocation measurements or execution evidence.
- ReadModel publishes read-only entity/attribute/element/notation dictionaries and read-only enumeration/
  NOTATION-type value lists.
  ReadAll retains the earlier entity-table projection; both are single-use entry points.
- ATTLIST supports every attribute type and default kind with lexical Fifth Edition QNames (the model
  does not perform namespace binding; the candidate document reader does).
  Defaults expand already-declared general entities through the same atomic quota/depth/recursion frames.
  Entity quotes do not close the parent value; partial references/surrogates cannot consume parent text.
  Literal '<' is rejected; numeric/predefined references producing '<' are allowed. Percent is literal
  in AttValue. Predefined general-entity declarations are checked against XML §4.6 before first-wins storage.
- Attribute normalization follows XML §3.3.3: literal whitespace maps to spaces (source CRLF once,
  already-normalized entity CRLF twice), CharRef whitespace survives, non-CDATA collapses U+0020 only.
  StringBuilder.GetChunks traversal avoids quadratic indexed access for large tokenized defaults.
- Declaration records retain opening-token locations and parameter-entity origin. Internal PEs
  count as external markup declarations under XML §2.9, NOT as external-resource access. Synthetic
  input definitions may have unknown/null origin. No standalone validity enforcement is claimed.
- ELEMENT handles EMPTY/ANY, mixed content and nested sequence/choice particles with occurrences.
  It stores a validated grammar token string and content kind, not a validator/AST. Whitespace formatting
  is not retained. Duplicate mixed names, deterministic models and instance-content constraints are not
  validated. XML [51] permits (#PCDATA)* with zero names as well as (#PCDATA).
- Content groups use an explicit stack, bounded independently from entity depth by contentModelDepthLimit
  (default64, valid1–1024); no CLR-stack recursion or per-particle AST allocation. Character quotas still
  bound raw/replacement admission and token-string growth.
- NOTATION accepts SYSTEM, PUBLIC-only and PUBLIC-plus-system IDs as inert strings, without URI creation,
  escaping, matching, resolution or I/O. Shared XML-character/EOL checks apply, references remain literal.
  Public IDs enforce PubidChar (no TAB/double quote); PublicId retains parsed literal spacing
  (after shared EOL handling). NormalizedPublicId is a computed companion on notation and entity
  definitions: null stays null; only #x20/#xD/#xA are trimmed/collapsed to one ASCII space, with
  empty/all-Pubid-whitespace values becoming empty. Tabs and non-XML whitespace are not normalized;
  this helper does not validate synthetic values. One shared linear helper returns already-normalized
  strings unchanged, without per-word Split arrays or permanently retaining a second value.
  Canonical Second Form notation output uses NormalizedPublicId and still refuses apostrophes.
  The original p12pass1 public-ID spacing example motivates this literal-versus-normalized distinction;
  normalizing that identifier does not imply whole-original-document canonical eligibility. Existing
  finite canonical-profile limits, character validation, system IDs, resolver and standalone policy
  remain unchanged; matching/resolution is not implemented.
  Both system-bearing paths reject literal '#' fragments. Public '#' and system '%23' remain literal.
- CandidateXmlReader derives from the real public XmlReader/IXmlLineInfo; its implementation type stays
  internal/nonpackable. It emits synchronous decoded-document nodes (elements/end elements, attributes/
  expanded attribute-value text, text/whitespace, CDATA, comments, PIs, declaration and DOCTYPE).
  Scope-aware names use NameTable/XmlNamespaceManager; prefixes/default namespaces are bound after
  injecting defaults and normalizing explicit attributes. Duplicate expanded names are rejected.
  xml:lang and whitespace-trimmed xml:space interpretation inherit with element scopes; stored values
  remain unchanged. Deferred scope popping keeps end/empty-element context visible until the next Read.
- DOCTYPE parsing uses the SAME ParserInput and DTD scanner; top-level closing ']' terminates only in
  the opening frame, never inside quoted/comment/PI/PE text. Physical root-source subset capture excludes
  PE replacement text, closing bracket and read-ahead. No candidate-side detached reparse or quota reset.
  Capture applies XML §2.11 CRLF/CR-to-LF normalization, preserving other formatting/reference spellings.
  Intentional native difference: native DtdParser.ScanLiteral can retain a lone CR in its captured
  internal-subset Value despite normalizing its parsed entity; candidate normalizes both consistently.
- DTD processing is prohibited unless explicitly enabled. Default injection uses pre-normalized model
  values; explicit values use the same frame-aware attribute/reference scanner and declared token type.
  Default attribute nodes report IsDefault and QuoteCharNUL (no document delimiter); explicit attributes
  retain their quotes. XmlDeclaration values preserve internal spacing/quotes but omit surrounding space.
- Parsed general entities reuse the eager shared budgets/recursion/depth checks. Markup must be properly
  nested wholly within an invocation; no partial token/reference/surrogate may consume parent text.
  Direct CharRefs remain data; parsed entity markup emits document events. No resolver/URI access exists.
- Document failure clears exposed nodes/scopes, terminally faults input, preserves escaping source
  exception identity and refuses later reads; Close is idempotent and never owns the caller TextReader.
  Source callbacks cannot reenter reader read/navigation/close/ResolveEntity, even if errors are swallowed.
  Existing base Skip, ReadSubtree and element-content helpers are exercised, not replaced by no-ops.
- XML declaration policy deliberately accepts complete '1.' followed by ASCII digits (XML Fifth Edition
  [26]), not native's legacy '1.0' prefix check. TextReader encoding names are syntax-only metadata;
  Stream input instead enforces the supported byte-decoding/BOM/declaration consistency profile.
  Markup line locations identify opening '<',
  not native's exact name/value character positions.
- External ENTITY declarations now store immutable PublicId/SystemId/NotationName metadata, with
  empty Text rather than replacement data. Empty strings remain external by nullness. SYSTEM and
  PUBLIC (which requires a system literal) and general-only whitespace-separated NDATA reuse the
  notation literal/fragment scanners. Identifiers remain literal strings: no URI creation, escaping,
  resolution, matching or I/O. PublicId literal spacing is retained; NormalizedPublicId supplies the
  computed companion described above. Literal '#' in system IDs is rejected,
  while '%23' stays literal. General/parameter namespaces are separate; first binding wins across
  internal/parsed-external/unparsed kinds, but ignored duplicates still parse completely. All five
  predefined general entities must be internal even on duplicates; same-named PEs are unaffected.
- Inert declarations retain opening-markup DeclarationOrigin/BaseUri/Line/Column; internal entity
  replacement locations keep their earlier value-origin semantics. Nested/reused PE metadata retains
  the first declaration invocation, not a later ignored duplicate. Origin never authorizes resource access.
- ParserInput.PushEntity is the shared authorization gate: unparsed references fail MalformedSubset
  (parsed-entity well-formedness), otherwise external references fail ExternalResource. Checks precede
  recursion/depth/budget/invocation/frame changes, including empty IDs/nonempty synthetic Text. This
  covers PE expansion, content, explicit attributes and default expansion; no empty successful expansion.
  Unused external/unparsed declarations are allowed only when DTD processing is explicitly enabled.
  Default DTD prohibition and external-DOCTYPE denial remain unchanged. An external PE reference still
  terminates; no unread-PE continuation state is entered. Full nonvalidating/standalone policy is pending.
- XML [28b]/[29] enumerate all internal-subset dispatches: element/attribute/entity/notation
  declarations, PI/comment, whitespace and top-level PE references. Stray tokens, unknown/case-wrong/
  unseparated declaration keywords and conditional-section openers are MalformedSubset, not unsupported
  features. Conditional sections require external context; external PE expansion is denied before a frame
  exists. Legal keyword prefixes cut at entity EOF remain TruncatedToken and cannot join parent text.
  The obsolete generic ParserInput.Unsupported path was removed after its three callers were corrected.
- XML §4.4.9 EntityValue diagnostics use a flat ledger of general-reference tokens actually recognized
  during declaration parsing, including ignored duplicates and unused GE/PE owners. Both model-publication
  exits resolve each target against the completed first-binding GENERAL dictionary. An unparsed target
  raises terminal MalformedSubset at the saved opening '&' (base/line/UTF16 column/invocation ID), even
  after root EOF or PE pop. This section calls it an error, not a new mandatory WFC or validity check;
  the candidate chooses to report it fatally. E55 remains TYPE=error in the unchanged catalog.
  CharRef-produced '&' is not rescanned in the same pass; a later top-level PE invocation may recognize
  new syntax. No replacement-text scan or dependency graph: direct recognized edges suffice. Lookup
  neither expands nor reads nor charges quotas; memory is proportional to charged reference syntax,
  not a fixed total memory cap. Missing/parsed-external/cyclic unused references stay deferred. Actual
  expansion keeps the existing shared unparsed/external/recursion guards. No notation-existence or
  ENTITY-typed membership validation, full PE/standalone policy or E13 fix is implied.

Normative basis: [XML1.0 Fifth Edition](https://www.w3.org/TR/2008/REC-xml-20081126/) productions
[4]–[7], [9]–[13], [15]–[17], [22]–[28], [39]–[43], [45]–[60], [66]–[76], [82]–[83],
§2.8–2.9/§2.11/§3.2–3.3/§4.1/§4.2.2/§4.4.7–9/§4.5–4.7/§5.1; and
[Namespaces1.0 Third Edition §7](https://www.w3.org/TR/2009/REC-xml-names-20091208/#Conformance).

## Parsed DTD/document policy metadata (historical foundation)

DtdModel.HasParameterEntityReferences records whether the internal-subset scanner successfully admitted
at least one top-level PE reference (including nested replacement frames and empty PEs). It is set only
after shared PushEntity succeeds, not by an unused PE declaration, a general-entity expansion, or percent
text in comments/PIs/identifiers/defaults/unused replacement values. Both model-publication exits retain
it; a DOCTYPE without a subset supplies false. No invocation list, positions/history, extra scanning or
permission decision is added. Failed model publication returns no model.

CandidateXmlReader.Standalone is nullable explicit XML-declaration metadata: null when omitted, true for
yes, false for no. It commits only after complete declaration validation and successful Stream encoding
selection. It is not an inferred standalone status or standalone-validity check. Like the existing Dtd
property, committed metadata survives EOF, later errors and Close; live namespace/navigation state does
not. Metadata describes successfully parsed portions, not a successfully completed document. Existing
Dtd assignment before the enclosing DOCTYPE's final '>' check is unchanged.

These scalar facts are dependencies for XML §4.1/§5.1 work, not an E13 fix. Missing entities in content,
explicit attributes and defaults remain strict failures; missing/external PEs still terminate. No unread-PE
continuation, successful unresolved-value representation, declaration-order classification or external access is added.
Future policy must preserve reference/context/visibility and handle attributes/default normalization as
well as content; neither a standalone=no shortcut nor silent empty replacement is correct.

## Unresolved general-reference diagnostics (local milestone20)

ReadValueReference now has explicit EntityValue/Content/AttributeValue/AttributeDefault contexts instead
of a boolean that mislabeled content failures as attribute values. EntityValue retains its existing bypass
ledger; other contexts still fail closed on absent general bindings. ParserFailure.UnresolvedReference
retains immutable Name, Context, opening SourceLocation, HasParameterEntityReferences and
IsInParameterEntity. The PE history is successful admissions **before this expansion occurrence**, not
future source text; the second boolean describes only the current input frame, not declaration ancestry.
Standalone remains separately available on the reader. These facts are not a WFC/validity classifier.

A complete named reference must fail lookup before metadata is attached. Predefined/character references,
syntax/truncation errors, missing PEs, external/unparsed bindings, quotas/recursion, decoding/source errors
and deferred unparsed-target checks keep their own paths. Saved-location Throw constructs the exception
before existing terminal cleanup. The exception points at '&'; the consumed cursor is not rewound.
Inspecting the retained record does not read, expand, charge, resolve resources or revive the reader.
Nested expansions keep their use-site context. Replacement-frame coordinates are still normalized-value
origin coordinates with invocation IDs, **not a complete physical source map**.

Original E13 is a content reference, not an attribute reference: ent2 at 7:6. The old shared message and
post-reference position did not establish its actual context. It still fails MalformedSubset and remains
an acceptance mismatch; no empty substitution, EntityReference value API, unread-PE continuation, external
permission, complete declaration-order/standalone policy or production integration is introduced.
See [source/test/evidence](../../docs/evidence/unresolved-reference-summary.json) and
[verification checkpoint23](../../docs/VERIFICATION.md) for checks.

## EntityValue policy: M23 A3-P context-aware deferral and restricted profile

Mapper [A3-P](https://github.com/ChaseDRedmon/System.Text.Xml/issues/7#issuecomment-6596755580) supersedes
the historical eager M21/M22/M23 missing-binding and PE-origin predicates together. General references
bypassed in EntityValue are not looked up for those decisions at completed-model publication. The existing
ordered known-unparsed check remains, including forward targets and losing declarations. Actual content,
explicit-attribute and default lookups remain strict, preserve saved locations/occurrence diagnostics and
share existing quotas/frames. This is neither empty replacement nor external-resource permission.

ReadModel(bool stopAtEndBracket = false) now exposes nonvalidating declaration metadata without a standalone
argument. Preloaded fragments do not establish document PE history or standalone acceptance. Candidate's
whole-document boundary keeps the model local through closing DOCTYPE syntax, then raises the explicit
UnsupportedDtdProfile for standalone=yes with any successfully admitted PE reference before Dtd/default/
DocumentType publication. Empty, unrelated, nested or repeated PE admissions also exclude the profile.
Earlier lexical/default/unparsed/source/encoding/quota/policy errors keep precedence. Prefix events before
the exclusion are not acceptance. Full inclusion ancestry is not implemented; physical frame status cannot
stand in for it. This is a conservative supported-profile restriction, not XML standalone validity support.

The unchanged original valid114 accepts entity-supplied CDATA with literal &foo;. New native differential
controls cover entity-supplied CDATA/comments/PIs for omitted/no/yes standalone; expanding raw, CharRef,
relay, attribute/default, ordinal-name and temporal-default controls retain strictness. Full UNFILTERED
1835 cases pass, with1798 prior IDs/37 added/0 retired; separate Release build0 warnings/errors.
One stale forward/self-reference fixture assertion failed the first focused gate (486pass/1fail);
original source/log/TRX remains, and only that obsolete phase assertion was corrected before487 focused
passes. All historical XML/data/IDs remain, including eight M22 expectation migrations.

All7755 Stream rows/fields equal M22, including unchanged E13 mismatch; no new unsupported corpus rows.
All939 decoded-name facts remain, with an added Status field, not byte-identical reports. These checks
are not unrestricted conformance, a normative §4.1-versus-bypass ruling, E13/standalone-provenance completion
or production adoption. See [evidence](../../docs/evidence/entityvalue-context-deferral-summary.json),
VERIFICATION.md checkpoint31. Historical policies and failures below are preserved, not current approval.

## Historical held internal-subset binding policy (local milestone23)

The M23 WIP predicate `standalone || !_hasParameterEntityReferences` extends publication-time missing
raw-EntityValue binding rejection to internal subsets without admitted PE references. Only missing-target
scope changes; first-general binding, known-unparsed/M21 origin guards, saved-location terminal cleanup,
no-rescan/expansion/read/charge/callback behavior remain. Complete-subset callers must admit references
through the lexer; preloaded input fragments do not establish whole-document PE history.

**This policy is not accepted:** full discovery comparison reveals new rejection of original valid-sa-114
at buffers1/7/64. Its general entity supplies `<![CDATA[&foo;]]>`; native/corpus behavior yields literal
`&foo;`, but M23's raw ledger rejects `foo` at3:22 before CDATA parsing. Initial544/1726 green tests and clean
build did not catch this accounting-only discovery gap. A pinned-original acceptance check now fails.
No corpus expectation/input rewrite or CDATA/PE-owner shortcut is justified. Literal §4.1 versus bypass
§4.4.7/§4.5 remains an unresolved interpretation; pinned native ScanLiteral calls reference verification
with `mustBeDeclared:false`, which establishes behavior, not normative authority. M21/M22 eager standalone
checks also need review under the same distinction. Hold M23 for mapper decision, retaining all prior
snapshots and failures. See [evidence](../../docs/evidence/internal-subset-entityvalue-summary.json) and
VERIFICATION.md checkpoint28. No production integration or complete-WFC/conformance claim.

## Historical standalone raw-EntityValue missing bindings (local milestone22)

M22 adds only the missing-target branch to the completed-model check. For standalone=yes, recognized raw
EntityValue references outside PE frames require a general binding unless predefined. Missing targets fail
MalformedSubset at the saved opening '&', even in unused/losing root general or parameter owners. Lookup
against final first bindings allows forward root declarations; parameter namespace, case folding and Unicode
normalization cannot supply a different binding. Both existing publication exits and committed-Standalone
plumbing are reused. Known-unparsed/M21 PE-origin diagnostics and same-token/ledger-order precedence stay.

The declaration check does not expand, rescan, charge, read or call application code. It does not attach an
UnresolvedReference record: those facts describe actual expanding-reference lookup, not a later publication
check with no saved occurrence-time PE history. Raw EntityValue follows productions9/67/68 and §4.1; bypass
in §4.4.7/§4.5 is unexpanded syntax, not permission to ignore the WFC. Existing budgets/terminal cleanup and
external-resource denial remain. No new data collection or mutable policy state is added.

M21 missing-target deferral is superseded only in this exact scope. Two M21 and six M20 expectations now
require declaration-time failure with original inputs and IDs preserved; historical archives/results remain.
Six M20 interactions surfaced in the first focused run, not initial review; that failure is retained. Four
new direct-use controls retain content/attribute occurrence-record coverage after successful DTD publication.
Non-yes/actual-PE-frame deferral, unused cycles/root external declarations and CharRef no-rescan remain;
this does not complete Entity Declared WFC, standalone validity or expansion-time inclusion provenance.
No E13 acceptance, native comparison/parity or production integration. See
[evidence](../../docs/evidence/standalone-missing-entityvalue-summary.json) and
[verification checkpoint25](../../docs/VERIFICATION.md).

## Historical standalone raw-EntityValue binding check (local milestone21)

XML productions [9]/[67]/[68] attach §4.1 Entity Declared to raw general references in EntityValue;
§4.4.7/§4.5 bypass leaves syntax unexpanded but does not prohibit lookup. At both model-publication exits,
standalone=yes now rejects a recognized non-predefined reference outside a PE if its final first-bound
GENERAL declaration originates in a PE. Unused and ignored duplicate owners are still read; a parameter
owner's literal in the root subset is not itself inside a PE. Internal-PE declaration origin is independent
of whether the target is parsed internal or external; this check never accesses replacement resources.

The existing token ledger now saves occurrence PE-frame status as well as name/location. ReadModel's
optional standalone argument is operation-local; Candidate passes its already-validated/encoding-committed
Standalone==true. ReadAll() keeps its existing arity/default context. Lookup neither expands nor rescans,
charges nor reads; memory remains proportional to recognized charged tokens, with one added Boolean per
entry—not fixed total memory. Unparsed-target diagnostics precede this check for the same token; otherwise
the first offending recognized token wins. Failure uses the saved opening '&' and existing terminal cleanup.

This is not complete WFC, standalone-validity, declaration-order or expanding-reference enforcement.
Missing raw targets, unused cycles and root-declared unused external targets retain current deferral.
CharRef-produced '&' is not syntax in that pass, and raw references actually recognized inside PE frames
are exempt. No expansion-time current-frame guard is added: relayed general-in-PE inclusion context needs
reviewed provenance handling across content AND explicit attributes/defaults. Native source bypass does
perform name lookup, but is not proof of parity with this completed-model check. No native differential
execution or production integration is claimed. See [evidence](../../docs/evidence/standalone-entityvalue-summary.json)
and [verification checkpoint24](../../docs/VERIFICATION.md).

## Cached value-chunk contract

CandidateXmlReader now reports CanReadValueChunk=true and implements synchronous ReadValueChunk over
already materialized strings. This is API compatibility, not incremental token scanning or lower peak memory.
The pinned runtime's cached-value behavior guides validation order, UTF16 cursor, high-surrogate backoff,
Value getter trimming of the current backing node/attribute/value-Text, and successful versus failed navigation.
GetAttribute sees the whole stored attribute until Value commits a trimmed remainder; trimming value Text
leaves its parent attribute unchanged. ReadAttributeValue success resets chunk offset, while false retains it.
A one-character destination at a supplementary scalar raises XmlException-derived ValueChunkCapacity,
terminally clearing scopes/input/owned decoder buffers, not mislabeling valid XML as malformed syntax.
Invalid arguments are nonterminal, overflow-safe, and do not consume the cursor. Chunk calls neither read
sources nor charge quotas nor change entity frames. Callers retain their Stream/TextReader ownership.
The source-commented materialization ceiling and existing single-owner/reentry boundary remain explicit.
Native differential checks cover cached values only, not the native partial-text streaming machinery,
exact diagnostic columns, async/binary interoperation or exhaustive full XmlReader compatibility.

## Namespace resolver contract

CandidateXmlReader implements IXmlNamespaceResolver using its existing XmlNamespaceManager:
GetNamespacesInScope and LookupPrefix delegate directly; the existing LookupNamespace remains the
forward lookup with its existing null guard. This adds no namespace cache/stack or resource resolution.
Scope results are detached mutable dictionaries; caller edits cannot rebind the reader. DTD-defaulted
namespace attributes are already normalized/bound before publication; cached attribute Value trimming
likewise does not alter bindings. Empty/end-node context survives until the next Read. Queries perform
no source reads, charging or entity/cursor transitions. Fault/Close reset the live manager by existing
candidate policy; detached snapshots survive. This is not native post-fault/Close-state parity.
The existing bounded native differential checks cover active scopes, aliases,
undeclarations, common QName conversion and framework subtree reconstruction.
The candidate now handles exact `ReadContentAs(typeof(XmlQualifiedName), resolver)`
and `ReadContentAs(typeof(XmlQualifiedName[]), resolver)` using a shared ParseQName
helper with its XML 1.0 Fifth Edition NCName predicate for both prefix and local name.
The scalar path trims only XML S at the edges (not the pinned native converter’s Unicode
`Trim()`) using a span, then materializes prefix/local strings without a whole trimmed string
or temporary character array. Unprefixed, untrimmed names retain the original string.
`xml:space` likewise compares an XML-S-trimmed span without materializing a trimmed string.
These are source-level changes, not measured performance claims. The array path calls `base.ReadContentAs(typeof(string[]), namespaceResolver)`
for one content collection and framework XML-list splitting; individual tokens are not
trimmed. Each item resolves its prefix with the supplied resolver or, if null, the reader.
A resolver returning the empty URI for a **named** prefix does not establish a binding:
`p:item` must not become an unnamespaced `item`. Unlike the pinned native typed converter,
the candidate rejects this result just like a missing binding, without echoing input in
the error. An empty URI for the default prefix still denotes an unnamespaced QName.
The result array stays local until every item converts. Base content reads stay outside
the conversion catch, preserving source/node failures and cursor timing; only QName
FormatException/InvalidCastException conversion failures receive the existing XmlException wrapper.
Nonempty element-content conversion dispatches here before leaving scope; empty-element
non-dispatch conversion, unrelated types and native defaults remain inherited.

Pinned framework source references (dotnet/runtime v10.0.8,
`b82454cad0aaaae3db2cf18fbf2cccc36e201ccc`):
- `/tmp/stx-qname-XmlReader.cs`, lines318–343 and530–539: base content collection,
  conversion wrapping and element-content dispatch/non-dispatch.
  SHA-256 `7cb6339ea7710ffe3ba785967d91e74f42fcd94a7f030f65ea219b6d1672cf72`.
- `/tmp/stx-qname-XmlValueConverter.cs`, XmlUntypedConverter.ChangeListType
  (lines2484–2502) permits string-to-list conversion; XmlListConverter.ChangeListType
  (lines2943–3002) and StringAsList (lines3091–3094) supply the existing string-array
  conversion and `XmlConvert.SplitString` XML-list tokenization.
  SHA-256 `7213918cd634114a565bbc99a686f3ad8a835610b650143022b4920978ad4139`.

This is source-only scope, not new runtime evidence
or a change to native DOM, generated contracts or the production reader. A framework XmlSubtreeReader does not copy all unused inherited
bindings: it preserves explicit root declarations and synthesizes inherited bindings as visited names
need them. Drain and early-close traces match; no ReadSubtree override or parser workaround was added.
Candidate-only Fifth Edition prefix samples do not establish native helper/DOM name compatibility.

## Losing internal entity replacement output (source only)

InternalSubsetReader determines first binding by (name, parameter kind) before reading an
internal replacement value. Losing declarations without lexical postchecks use a null output
builder: no replacement builder/string or EntityDefinition is materialized. Winners, losing
predefined general declarations (XML §4.6), and every XML 1.1 text-profile declaration retain
their text. The text-profile length/last-scalar checks remain inside the parse loop and its
`]]>` check and predefined validation remain after the closing `>`; only winners add metadata.

Discarding output does not skip input reads, percent rejection, surrogate/EOL handling or
numeric syntax/range/XML-character validation. Each syntactically recognized named EntityValue
reference still records its name and opening location, even on duplicates; numeric-produced
ampersands are not rescanned. Other reference contexts, final-binding diagnostics, standalone
and PE policy are unchanged. This source-only allocation change has no test/SDK execution or
measured allocation evidence; coordinator verification and independent review remain due.

## Still outside this milestone

Full nonvalidating DTD/PE policy, declaration validation/determinism/instance matching,
public-ID matching/resolution, external resource access (policy denied), complete EntityValue reference diagnostics,
standalone validity rules, external-PE contexts, additional encodings/aliases/transport overrides,
coordinated production writer/contract/generator Fifth Edition names,
full XmlReader/API/diagnostic-position equivalence, incremental value scanning/binary/async APIs, general DOM/converter
integration and production factory wiring. Two bounded native DOM fixtures pass, not general DOM
compatibility; native DOM consumers may perform their own DTD parsing and native writer/DOM/helper
name validation can still reject Fifth Edition names. The decoded-name probe still passes313 cases
at three refill sizes. A separate bounded Stream discovery now accounts for all2585 catalog IDs at
buffers1/7/64, selecting1718 cases:1707 match per buffer, zero E13 mismatches,11 policy/quota outcomes,
867 catalog skips. Loop40 changed only the three E13 outcome rows; prior discovery reports are retained. Policy/skips are not passes. All313 previously triaged name cases also accept through
actual byte Stream input. The accounting test does not assert zero conformance mismatches; it checks
coverage, no harness/unexpected failures and buffer-outcome consistency, persisting all results first.
Original bytes are loaded through a bounded16MiB-plus-one-probe snapshot and hashed once; this bounds
source consumption, not total memory. Trusted catalog metadata alone uses native parsing and the explicit
path-only overlay. Manifest pin does not authenticate includes/cases; trusted stable files are required.
No unrestricted external/validation/XML1.1, canonical-output/diagnostic-reason/differential-fuzz,
performance or AOT conformance gate has run. The unchanged four-file seed audit remains a separate failing baseline.
A passing lexical example cannot be reported as a W3C parser/conformance pass.
