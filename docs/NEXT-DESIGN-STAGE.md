# Next design stage: source generation, hosting and UTF-8 token APIs

Status: **partial implementation; remaining APIs are design/backlog, not approved as final APIs**.
This stage precedes new public API/adapter implementation; it does not reset the existing conformance blocker.
GitHub issues remain the authoritative implementation tracker, not this document.
Local milestones16–19 and24 implement the independently reviewed named/typed metadata, lazy Default,
context-owned Options, context-taking serializer and bounded generated-constructor slices in section1; remaining proposed context,
adapter and token APIs are not implemented or approved.

| Workstream | Tracker | Outcome of design review |
|---|---|---|
| Like-for-like source-generation attributes/context | [#3](https://github.com/ChaseDRedmon/System.Text.Xml/issues/3), API inventory [#1](https://github.com/ChaseDRedmon/System.Text.Xml/issues/1) | Reviewed XML counterpart API, compatibility/migration rules and runnable consumer acceptance cases. |
| ASP.NET Core and CoreWCF integration | [#8](https://github.com/ChaseDRedmon/System.Text.Xml/issues/8) | Supported host/contract matrix, verified extension points and opt-in adapter design. |
| Utf8XmlWriter and Utf8XmlReader | [#9](https://github.com/ChaseDRedmon/System.Text.Xml/issues/9), performance parent [#5](https://github.com/ChaseDRedmon/System.Text.Xml/issues/5) | XML-native token/state API, parser interoperability/security contract and measurable performance targets. |

## Generic context decoded character-span input (#6, XML-only convenience)

The [loop-9 criterion](https://github.com/ChaseDRedmon/System.Text.Xml/issues/6#issuecomment-6931683559)
adds `T? Deserialize<T>([StringSyntax("Xml")] ReadOnlySpan<char> xml, XmlSerializerContext context)`
by delegating to the existing runtime-Type/context route with `typeof(T)`. It is an XML-only façade,
not a new upstream declaration or inventory assessment. Earlier checkpoint statements below remain
historical scopes. The context is required; its actual frozen options initialize before the owned
UTF-16 copy. Resolver/model work follows that copy; native grammar, quotas, DTD/external-denial,
metadata selection and final-document checks are unchanged. RUC/RDC warnings remain required.

**Source compatibility:** generic span calls with untyped `null`, `default` or `new()` as the second
argument become ambiguous between options and context. Omit the optional options argument, or use
an explicit `XmlSerializerOptions?`/`XmlSerializerContext` variable or cast. Saved parent binaries
are a separate finite gate, not proof of universal source/ABI compatibility. Operator integration and
independent committed-SHA acceptance remain separate from implementation and author checks.

No parser, zero-copy, allocation bound, rollback, public resumable-reader, AOT or performance claim.
The evidence registry is [generic-context-char-span-summary.json](evidence/generic-context-char-span-summary.json).

## Declared read-only dictionary interface (#6, A33)

The [loop-10 criterion](https://github.com/ChaseDRedmon/System.Text.Xml/issues/6#issuecomment-6932070786)
and [duplicate-order refinement](https://github.com/ChaseDRedmon/System.Text.Xml/issues/6#issuecomment-6932171997)
admit exactly the genuine declared `IReadOnlyDictionary<string,T>` interface. Reads create an
assignable `Dictionary<string,T>` through the existing shape factory. The legacy `Entry`/`key`/`Value`
wire, namespaces, key policy, nil/empty values and native reader limits remain shared.
The original profile required a non-generic `IDictionary` backing value. The separately admitted
[generic-only write profile](evidence/generic-dictionary-writing-summary.json) retains that native
branch and adds typed `IEnumerable<KeyValuePair<string,T>>` fallback for already-supported declared
interfaces, without Count/lookup/materialization or custom concrete construction. Generic Current is
read once; null keys reject before policy/Entry, legacy IDictionary invalid-key behavior is unchanged.
Source acquisition/callback failures and partial output remain observable, not output atomicity.

**Behavioral compatibility:** all dictionary reads now check the actual constructed dictionary's
membership after Entry attribute validation and before advancing into Value. Duplicate keys reject
before repeated-value converter/model effects; previously these could run before rejection.
First-value effects remain, and an ordinary member is assigned only after its complete dictionary
has been read. Native failures encountered before the duplicate header is exposed can still win.
There is no rollback or atomic Contains/Add guarantee for custom/concurrently mutated containers.

Generated object members recursively discover value contracts and retain the genuine concrete
Dictionary constructor through existing symbol/global-binding checks. Explicit generic-interface
root registration remains unsupported. Non-string keys, arbitrary derived read-only interfaces and
declared concrete read-only/immutable types gain no support; existing IDictionary concrete rules
are unchanged. Both IReadOnlyDictionary generic parameters are invariant.

This is a bounded continuation, not adoption of all A33 async/adapter rules, a metadata-service API,
new public setting, global reflection-disable/AOT, performance or parser/conformance claim.
[Evidence](evidence/readonly-dictionary-interface-summary.json) distinguishes author checks from
independent committed-SHA acceptance and operator integration.

## Standalone separator string policies (#6, A8-P014/P015/P017/P018)

CP84 separately admits four get-only `XmlNamingPolicy` singletons: `KebabCaseLower`,
`KebabCaseUpper`, `SnakeCaseLower` and `SnakeCaseUpper`. They transform direct strings or existing
`DictionaryKeyPolicy` attribute values only. Each private sealed implementation has readonly
configuration and an invocation-local `StringBuilder`; no shared conversion state or pooling is added.
The existing CamelCase implementation remains byte-identical.

The adapted pinned .NET category/state algorithm uses invariant UTF-16 `char` casing and acronym/digit
boundaries. Unicode `SpaceSeparator` characters trim/coalesce at word boundaries; tabs/newlines,
punctuation, combining marks, titlecase/uncased categories and surrogate code units pass through and
reset word state. There is no normalization, supplementary-scalar casing or XML-name validation.
Null deliberately throws `ArgumentNullException` for `name`. Invocation-local storage scales with
input and produced output; this is not allocation/performance or huge-input exception-timing equivalence to
the upstream pooled implementation. MIT attribution and the existing packaged root notice remain.

Dictionary keys remain escaped attribute values with native character checks, literal reads,
ordinal transformed-key collisions and actual-options authority. Existing effects are not rolled
back; neither options freezing nor these immutable built-ins synchronize arbitrary custom policies.
No PascalCase, `PropertyNamingPolicy`, implicit member/root/item/attribute-name binding, generated
policy emission, profile, General/Web substitute or production JSON dependency is introduced.
Eight generated settings and modes 0/1, Serializer/Options rows 41/44 and 29 exported names remain
unchanged. The policy retains its three previous metadata rows and adds exactly eight property/getter
rows. Earlier CP82/CP83 restrictions remain historical checkpoint scopes, not retroactive admissions.

[Checkpoint 84](VERIFICATION.md#checkpoint-84-standalone-separator-policies-6-a8-p014p015p017p018)
records observed verification and the unrepaired gate-after-failed-board-preflight ordering deviation.
At this documentation/comparison snapshot, final diagnostics and integrated acceptance are pending;
the [as-of registry](evidence/separator-case-policies-summary.json) and later receipts are separate
evidence, not automatic acceptance. A46's reviewed body adds no overlapping CP84 change and does not
establish linked-source closure. A44 publication remains held; all 1,086 declarations remain NotAssessed.

## Standalone CamelCase string policy (#6, A8-P013)

CP83 separately admits only get-only `XmlNamingPolicy.CamelCase`, an immutable singleton with a
private stateless implementation. Direct string conversion or existing `DictionaryKeyPolicy` use
requires no metadata ownership or generator change. The pinned .NET uppercase-prefix/acronym
algorithm uses invariant UTF-16 `char` casing, including its literal-space exception. Supplementary
letters remain uncased; no normalization, trimming, scalar-aware casing or XML-name repair occurs.
Unlike upstream runtime-null passthrough, this XML built-in rejects null with
`ArgumentNullException` for `name`. Already-unchanged inputs retain their string reference.

This is not NCName/QName validation or implicit property/root/item/attribute naming. Dictionary keys
remain escaped attribute values with existing native character checks, ordinal collision rejection,
literal reads, actual-options authority and no rollback. The MIT adaptation retains attribution;
the runtime package carries the existing .NET notice as root `DOTNET-LICENSE.txt`. This does not
settle whole-project licensing or release readiness.

Options/Serializer selected API rows remain 44/41 and exported names remain 29; only the policy's
CamelCase property/getter are added. Eight generated scalar settings and modes 0/1 remain unchanged.
No other five built-ins, `PropertyNamingPolicy`, generated policy emission, profile or General/Web
preset is admitted. In particular, the current board explicitly forbids the rejected General-only
substitute. A45 constants/lifecycle source mapping does not widen this admission or authorize A44
publication recovery. All 1,086 baseline declarations remain NotAssessed.

[Checkpoint 83](VERIFICATION.md#checkpoint-83-standalone-camelcase-policy-6-a8-p013) records executed
checks and preserved failed diagnostics. At that execution/comparison snapshot, final diagnostics,
the planned [registry output](evidence/camel-case-policy-summary.json), and integrated delivery remain
pending; the link itself is not evidence. Their later actual receipts are separate acceptance gates.

## Custom dictionary-key value policy (#6, A4-O12/O012)

CP82 admits only an XML-owned abstract `XmlNamingPolicy.ConvertName(string)` and nullable
`XmlSerializerOptions.DictionaryKeyPolicy`. It transforms logical string dictionary keys as escaped
`Entry` `key` attribute **values** during serialization; it does not name XML elements/properties. The
policy is read from the operation's actual options, independent of metadata/context ownership. Options
copies shallow-share the policy reference; arbitrary policy mutation/thread-safety is unsupported.
The eight scalar/generated settings remain eight; this collaborator is not a generated setting.

For each reached built-in `IDictionary`, the serializer snapshots the policy once. Null policy makes
zero calls, allocates no collision set, and preserves legacy malformed-key cast timing after Entry
start. With a policy, each key is transformed once after the Entry-depth check and before Entry start
or child dispatch. Null input throws `ArgumentNullException` for `key`; null output throws the exact
`InvalidOperationException`; ordinal transformed-value collisions throw `XmlException` before the
second Entry/child. Configuration, copying, queries and reads never invoke the policy; null/empty
and converter-owned dictionaries bypass it. Attribute output remains escaped and accepts empty/non-NCName/
Unicode values subject to native XML character checks. Reads do not invert or normalize keys; repeated
serialization can transform again. Earlier output/effects are not rolled back, disposal can mask prior
failures, and memory is O(n) retained keys per active dictionary plus key-length/string/hash costs.

No presets, property/root/item naming, ninth generated setting, non-string keys/new collections,
metadata ownership, mapped generic-context span, parity, AOT, performance or hosted acceptance is
implied. [Checkpoint 82](VERIFICATION.md#checkpoint-82-custom-dictionary-key-value-policy-6-a4-o12o012)
records the corrected focused/full Release/Debug runs, preserved failed epoch, actual composed compiler/
API reviews, local package profiles, selected-byte comparator and fresh final diagnostics. The selected
[evidence registry](evidence/dictionary-key-policy-summary.json) distinguishes as-of execution evidence
from later document/acceptance/commit/publication receipts. A42/A43 source maps do not admit policy
emission, another backend, public enum formatter or broader dependency/host/source closure.

## Typed metadata decoded character-span input (#6, A4-S049)

Separately admitted A4-S049/D3/MT adds only
`T? Deserialize<T>([StringSyntax("Xml")] ReadOnlySpan<char> xml, XmlSerializerOptions options,
XmlTypeInfo<T> typeInfo)`. The seven-line addition forwards through an explicit base-metadata cast to
checkpoint80's route. Sealed typed metadata has immutable `Type=typeof(T)`; metadata-null, options-null,
the unchanged root guards and owned UTF-16 copy precede the existing native string/reader engine.
Both explicit and inferred T are supported. Metadata is required and LAST; options are the complete
actual nonnull configuration, never owner-inferred or merged with defaults.

Selected definitions/factories, self-recursive root reuse, reached dependencies, converter order and
cached success/miss/wrong-type/fault identities remain unchanged. No cache repair, CLR rediscovery,
graph prevalidation, owner-bound two-argument/middle/redundant-Type API, setting, generator or parser.
Copying precedes model/resolver/converter effects but not caller argument evaluation. Concurrent-copy
atomicity, zero-copy, total-memory bounds and rollback are not promised. Completion callbacks are
not final-EOF, transaction, delivery or durability receipts.

[Checkpoint 81](VERIFICATION.md#checkpoint-81-typed-metadata-decoded-character-span-input-6-a4-s049)
records twelve Facts, 40 exact retained selected API rows plus one, and finite compiler/saved-PE
controls against actual CP80. Base-metadata span calls already exist on that parent: inferred
object-return sources may be positive on both but rebind more specifically now. Explicit-T three-
argument typed-metadata calls become positive; owner-bound two-argument calls stay negative.
Retained typed parent PEs cover string/Stream, not typed byte-input PEs; separate base-metadata
PEs cover string/Stream/byte input. Saved PEs and finite probes are not universal compatibility.
Generic-context character spans remain separately unadmitted. Fourteen explicit-metadata routes
(seven generic/seven non-generic), fourteen options/thirteen context forms, eight settings and
all1,086 NotAssessed declarations retain their separate scope and broader holds.

## Non-generic metadata decoded character-span input (#6, A4-S008)

Separately admitted A4-S008/D3/MT adds only
`object? Deserialize([StringSyntax("Xml")] ReadOnlySpan<char> xml, XmlSerializerOptions options,
XmlTypeInfo typeInfo)`. Base metadata is last; typed metadata may convert to that base parameter,
but at checkpoint80 typed-return A4-S049 and generic-context character spans remained separately unadmitted.
Checkpoint81 separately admits S049 above; generic-context character spans remain unadmitted.

Metadata-null, options-null and the unchanged six root predicates precede the owned decoded UTF-16
string copy. The existing string/base-metadata/native-reader engine then uses `typeInfo.Type`,
the exact complete options and selected immutable definition/factory. Explicit metadata stays
operation-local; self recursion reuses it, reached other types use actual options, and cached success,
miss, wrong-type and fault state is neither replaced nor repaired. No owner inference, CLR rediscovery,
graph prevalidation, settings/generator change or new parser.

The selected slice is copied before model/converter/resolver effects. Caller argument evaluation
precedes entry; concurrent source mutation while copying is unsupported. Copy allocation precedes
native quotas: no zero-copy, total-memory bound, atomic-entry snapshot, rollback or trim/AOT promise.
Native security/UTF-16 quotas/depth/EOF and partial effects remain unchanged. An empty/default span
is not a null string. Completion callbacks are not final-EOF, transaction or durability receipts.

[Checkpoint 80](VERIFICATION.md#checkpoint-80-non-generic-metadata-decoded-character-span-input-6-a4-s008)
records eleven cases and 39 unchanged selected API rows plus one. The guard fixture's all-null call
required two explicit casts to select this route; its original uncast source remains a strict CS0121
negative against both Cores. Saved parent PEs and finite source probes do not establish universal
compatibility. Eight settings, metadata-LAST, complete options and matching-generator rules remain;
all1,086 declarations stay NotAssessed. Existing E13/provenance/host/async/ownership/adoption/release,
performance and AOT holds remain.

## Generic decoded character-span input (#6, A4-S048)

Separately admitted A4-S048/D3/MO adds only
`T? Deserialize<T>([StringSyntax("Xml")] ReadOnlySpan<char> xml, XmlSerializerOptions? options = null)`.
The unconstrained generic wrapper forwards declared `typeof(T)` and actual options to the existing
runtime-Type/options character-span route: unchanged root validation, one owned decoded UTF-16 copy,
then the string/native-reader engine. No generic context or owner-bound/explicit-metadata span API,
new parser, setting, owner inference, graph prevalidation or generator change is admitted.

Null options select the existing shared frozen defaults; nonnull options remain the complete actual
configuration. Selected immutable definitions, base factory identity, per-options caches and converters
remain authoritative. Copying precedes resolver/model effects, but caller argument evaluation precedes
entry. No concurrent-copy atomic snapshot, zero-copy, total-memory bound, rollback or trim/AOT promise.
Native DTD/external/character/quota/depth/root/member/EOF policy remains unchanged.

[Checkpoint 79](VERIFICATION.md#checkpoint-79-generic-decoded-character-span-input-6-a4-s048)
records 29 new cases, 38 unchanged selected API rows plus one, and finite parent/current compiler and
saved-PE controls. The first focused run failed one overstrong completion-timing assertion; its source,
XML, IDs and raw TRX remain. The same three EOF cases now independently test string and native-reader
timing: trailing text can fault during advancement before the after-read callback; the other two
suffixes complete binding before final document rejection. Earlier effects are not rolled back.
These controls are not extra xUnit cases or universal compatibility/conformance/performance evidence.

At checkpoint79, generic context and explicit-options metadata A4-S008/S049 remained separately unadmitted.
Checkpoint80 separately admitted only base-metadata S008; checkpoint81 adds typed S049 above, while generic context remains deferred. Metadata-LAST,
`typeInfo.Type`, complete options, eight settings and matching-generator rules remain. All1,086 pinned
declarations remain NotAssessed; E13/provenance/host/async/ownership/adoption/release/AOT holds remain.

## Runtime-Type context decoded character-span input (#6, A4-S010)

Separately admitted A4-S010/D3/MC adds only
`object? Deserialize([StringSyntax("Xml")] ReadOnlySpan<char> xml, Type returnType,
XmlSerializerContext context)`. Type-null, context-null and the unchanged six invalid-root predicates
precede lazy `context.Options`; its exact complete options then reach the existing copying character-span
options route and native string/reader engine. No direct context lookup, owner inference, metadata
rediscovery, byte transcoding, new parser or graph prevalidation.

**Initialization precedes copying.** A lazy options factory can change selected backing characters
before the owned UTF-16 string is made. Separate resolver and model-factory mutation controls establish
finite later-copy isolation, not an entry-time or concurrent-copy atomic snapshot. Copy allocation
precedes native quotas; no zero-copy, source/total-memory bound or rollback promise. Supplied nonnull
options are the exact frozen complete configuration, not merged defaults. Declared Type, selected
immutable metadata/factories, per-options caches, converters and native DTD/external/quota/depth/EOF
policies remain authoritative. Completion is not a transaction or durability receipt.

[Checkpoint 78](VERIFICATION.md#checkpoint-78-runtime-type-context-decoded-character-span-input-6-a4-s010)
records 24 new cases and 37 exact selected old API rows plus one new row. Six span/array calls with
Type and third null/default/initialized target-typed new are newly ambiguous; explicit options/context
arguments migrate them. Their six parent-compiled PEs retain binding over both Core DLLs. Existing
ambiguity negatives and old fixture IDs remain; no old-positive call rewrite was admitted. These are
finite source/metadata/saved-PE controls, not universal compatibility or trim/AOT acceptance.

This separately admitted the context route deferred at checkpoint77. Generic options A4-S048 is
now separately admitted at checkpoint79 and base-metadata A4-S008 at checkpoint80; typed A4-S049 still needs admission. Eight settings, matching-generator rules,
metadata-LAST and actual complete options remain unchanged. All1,086 pinned declarations remain
NotAssessed; E13/provenance, host/async/ownership/conformance/adoption/release/performance holds remain.

## Runtime-Type decoded character-span input (#6, A4-S009)

Separately admitted A4-S009/D3/MO adds only
`object? Deserialize([StringSyntax("Xml")] ReadOnlySpan<char> xml, Type returnType,
XmlSerializerOptions? options = null)`, with the existing nested-contract RUC/RDC warnings.
Type-null and the unchanged six root predicates precede `xml.ToString()`, then the existing
string/options route handles the owned decoded UTF-16 text. Actual complete options, declared Type,
immutable definitions/cache/converters and native DTD/external/quota/depth/EOF policies remain
authoritative. Encoding declarations do not re-decode characters. No second reader engine, byte
transcoding, owner guessing, producer migration or graph prevalidation is introduced.

The selected span is copied before options preparation/resolver/converter/model effects; a finite
resolver-mutation control proves post-copy isolation, not an entry-time atomic snapshot under concurrent
mutation, zero-copy or a source/total-memory bound. The copy precedes reader quotas and can fail before
options freeze. Complete-document EOF is success, not a transaction: model effects can precede later
errors, and cleanup can mask a primary failure. UTF-16 quota controls include supplementary characters
(two code units) and distinct literal EOL versus character-reference normalization.

[Checkpoint 77](VERIFICATION.md#checkpoint-77-runtime-type-decoded-character-span-input-6-a4-s009)
records 33 new cases, strict finite compiler/API/retained-PE controls and four package profiles.
All previously positive selected string/context/metadata/byte forms retain their paired compilation
results; span/array missing-API and custom span method-group controls become positive. Existing
null/default/target-typed ambiguities remain strict negatives; no old-positive fixture rewrite was
admitted. The exact thirteenth-options partition restores the whole previous twelve-options block;
all twelve context forms remain unchanged. API36old+one=37 is not universal source/ABI compatibility.

A39's two internal plain-enumerable drivers are source mapping, not collection-surface or runtime
adoption approval. K/index were read fully; H scope/rules/reuse/holds only, not canonical ledger/matrix/
integrity tables. Actual metadata ownership/options/metadata-LAST, existing materialization distinctions,
finite dependencies, continuation/cleanup/budget/async holds remain. Character-span context, generic and
explicit-options metadata routes require separate admission; all1,086 declarations remain NotAssessed.
No push, hosted CI, trim/AOT, unrestricted conformance, release or performance acceptance follows.

## Runtime-Type context byte-span input (#6, A4-S007)

Separately admitted A4-S007/D2/MC adds only
`object? Deserialize(ReadOnlySpan<byte> utf8Xml, Type returnType, XmlSerializerContext context)`.
Type-null, context-null and the unchanged six root predicates precede lazy context.Options and copying.
The wrapper passes actual complete context options to the existing runtime-Type/options span route,
which copies the selected bytes to an owned nonwritable stream and uses the existing native reader.
Repeated guards are intentional. Declared Type, immutable definitions/caches/converters retain authority;
no direct context lookup, generic-object detour, owner/producer/fallback migration or second engine.

**Copy timing matters:** lazy CreateGeneratedOptions runs before copying and can mutate the original
backing array. This is not an entry-time snapshot. A finite two-stage control observes its11→17 change,
then a later model factory overwrites the original array while the completed owned copy still parses
200,000 trailing whitespace characters. This proves that finite post-copy isolation, not concurrent-copy
safety, zero-copy, source-byte/total-memory bounds or allocation/side-effect rollback.
Native BOM/declaration encodings, DTD/external denial, character quotas/depth and complete-document
EOF remain unchanged. Model/options effects may precede later errors; RUC/RDC does not prove AOT.

Actual paired compiles show new CS0121 for typed-span and byte-array input with actual Type and third
null/default/initialized target-typed new. Six saved parent PEs retain their old options bindings over both
Core DLLs. Typed-span/array metadata-shaped null/null or default/default and first null!/default! with
Type/context were already ambiguous. Explicit options/metadata migrations retain typeInfo-first guards,
unfrozen options and unchanged input. One exact old positive null-options cast is separately admitted;
removing it restores its whole parent file, assertions and test identity. Original uncast source remains
an actual parent-positive/current-strict-negative control before any xUnit. Exact twelfth-symbol
subtraction retains the whole eleven-context block/twelve options forms. API35old+one=36 is finite,
not universal source/ABI or new-feature PE over old Core acceptance.

[Checkpoint 76](VERIFICATION.md#checkpoint-76-runtime-type-context-byte-span-input-6-a4-s007) preserves the
original blocked WIP and its subsequent explicitly authorized recovery. The47cases and compiler/runtime/
API/full-test/build/four-package gates passed after clean pre-execution diagnostics. Later standalone
fragment diagnostics, language-server failures and the incomplete serial retry remain saved failures.
The new collector persisted115responses in23serial five-request batches: **0errors/0warnings/678info/
276hints**. All114scope pins and42original gate-input pins remained unchanged; no executable edits,
.NET/bootstrap/test/build/package reruns or dependency changes were needed. Final integrated-review
acceptance is recorded in the selected summary, not inferred from the historical WIP or mapping comments.
A34's one async owner/39targets×9 conditional assessments arrived after these gates; H/K/index were
read fully and reconciled before documentation/integration. It is source mapping, not CP76 adoption or
execution/ABI approval. Async capability, buffered interface reads and genuine incremental input remain
separate; Current-once/ValueTask-once/backpressure/quiescent detached release and primary preservation
remain future adoption gates. No async state/converter mirror, synthesized metadata root, Span across
await, public owner API or new dependency is admitted. A3/A4/A28–A34/E13/generic identity/host/CI/
trim/AOT/release/performance holds and all1,086 NotAssessed entries remain.
Later A35array/list, A36generic-memory and A37collection/set source maps were reconciled by a bounded
relevance review: no new CP76 recovery blocker or implicit implementation/adoption authority. All six
K/index comments were read fully; only bounded H scope/rules/reuse/hold sections, not full canonical
ledgers/matrices/integrity, were read. Their capability/lifetime/continuation/cleanup/ABI/host/AOT gates
remain separate future adoption work.

## Runtime-Type context stream input (#6, A4-S004)

Separately admitted A4-S004/D1/MC adds only
`object? Deserialize(Stream xml, Type returnType, XmlSerializerContext context)`.
Input-null, Type-null, context-null and unchanged six root predicates run before lazy context.Options
or any source access, then delegate to the existing runtime-Type/options Stream reader.
Actual complete supplied options or existing lazy defaults, selected immutable definitions/cache/
converters and declared Type remain authoritative. Repeated root guards are intentional; no direct
context lookup, generic-object detour, owner/producer/fallback migration, new engine or setting.

Native BOM/declaration encoding includes UTF-16 and Latin-1. Borrowed input remains open/current-offset;
short reads, read-ahead, DTD/external denial, depth/UTF-16-character quotas and complete-document EOF
remain native. No predecode/retry/whole-input buffer/source-byte or total-memory bound. Factories,
setters, hooks, option initialization and consumption may precede later failure; no rollback or universal
exception identity/timing/collaborator-safety/async guarantee. RUC/RDC is not reflection-disabled/AOT proof.

Actual Type with third null/default/initialized target-typed new newly yields options/context CS0121.
Null-forgiven null/default first input with actual Type/context newly becomes string/Stream CS0121.
Saved parent PEs retain their options/string bindings over both Core DLLs. Typed Stream with two null/
default tails was already ambiguous; no negative PE is executed. Explicit options/metadata migrations
retain typeInfo-first guards and unfrozen options. Exact eleven-context partition preserves all older
symbols/assertions/twelve-options forms; one independently admitted old null-options positive uses
an exact cast, original ID/assertions and uncast compiler source retained. API34exactold+one=35 is
finite evidence, not universal ABI or new-feature execution over old Core.

[Checkpoint 75](VERIFICATION.md#checkpoint-75-runtime-type-context-stream-input-6-a4-s004) records59cases,
two actual IDE fixture errors missed by static review, their preserved original source and a narrow
reviewed typed-tuple correction. No .NET ran before fresh corrected diagnostics0errors/warnings.
Other context span/char/ref-reader/async/owner/generic-identity APIs require separate admission.
A33 is a bounded dictionary-adapter map, not implementation approval; all1,086 NotAssessed,
A3/A4/A28–A33/E13/conformance/host/CI/trim/AOT/release/performance holds persist.

## Runtime-Type context stream output (#6, A4-S062)

Separately admitted A4-S062/W1/MC adds only
`void Serialize(Stream utf8Xml, object? value, Type inputType, XmlSerializerContext context)`.
Stream-null, Type-null, context-null and unchanged six root predicates run before lazy context.Options
or any destination access. Direct delegation to existing runtime-Type/options Stream serialization
preserves actual whole options, declared Type, selected immutable definitions/cache/converters and
one writer/engine. Repeated guards are intentional; no generic-object detour, direct context lookup,
reflection fallback, owner/producer migration or setting change. Conservative new-only RUC/RDC
warnings do not establish reflection-disabled/trim/AOT acceptance.

Borrowed output stays open/current-offset; write-only nonseekable sinks retain native support.
Strict BOMless UTF-8, writer disposal/flush and existing errors remain native. Context freezing,
model effects, partial output or cleanup masking can precede failure; hooks are not transport/durability
receipts. No output cap, rollback, mandatory whole-document buffer, shared-destination safety or async.

Actual Type with fourth null/default/initialized target-typed new now yields options/context CS0121.
Explicit options/context preserve intent; saved parent PEs retain original default/new-options binding.
Raw strongly typed two-null/default metadata calls retain strict CS8625 on both versions; separate
null-forgiven controls retain typeInfo-first guards through paired source and saved PEs. Object-valued
two-null/default CS0121 already existed. One old null-options positive has an independently admitted
exact cast, all original assertions/IDs and uncast compiler source preserved. API33exactold+one=34 is
finite compatibility evidence, not universal ABI or a new-feature PE running on old Core.

[Checkpoint 74](VERIFICATION.md#checkpoint-74-runtime-type-context-stream-output-6-a4-s062) records29cases,
the first compiler-plan CS8625 stop, original negatives and independently reviewed correction/fresh
diagnostics before remaining gates. Earlier Core-only final compatibility build was not rerun or
mistaken for either separate final solution build. Other context read/char/ref-reader/async/owner and
generic-definition identity/A3/A4/A28–A32/E13/host/CI/trim/AOT/release/performance holds remain;
all1,086 declarations stay NotAssessed. Architecture maps do not admit neighboring implementation.

## Runtime-Type context byte output (#6, A4-S100)

Separately admitted A4-S100/W2/MC adds only
`byte[] SerializeToUtf8Bytes(object? value, Type inputType, XmlSerializerContext context)`.
Type-null, context-null and unchanged six root predicates precede lazy context.Options selection;
then existing runtime-Type/options byte serialization owns the buffer and disposes its writer before
return. Repeated guards are intentional. Actual context options remain the complete configuration,
selected immutable definitions/caches/converters and declared Type retain authority. No direct context
lookup, generic-object detour, reflection fallback, owner/producer migration or second engine.

The new ninth context route retains all eight older symbols and twelve optional-options forms.
Its conservative nested-contract RUC/RDC warnings are XML-specific, not reflection-disabled/trim/AOT
acceptance. UTF-8 stays strict/BOMless; full-buffer allocation is not an output cap. Valid-Type failures
can initialize/freeze context options and retain model effects; no rollback, delivery guarantee or
new cleanup-exception policy is promised.

Actual Type with third untyped null/default is now options/context CS0121. Explicit options/context
casts preserve intent; saved parent PEs retain null-options defaults on both Core DLLs. Strongly typed
two-null/default calls retain generic metadata binding; object-valued two-null/default ambiguities
already existed. One old null-options positive required a separately admitted exact cast, retaining its
identity/bytes/assertions and original uncast source in compiler controls. Selected API32old+one=33
is finite compatibility evidence, not universal ABI.

[Checkpoint 73](VERIFICATION.md#checkpoint-73-runtime-type-context-byte-output-6-a4-s100) records28cases,
the preserved unaccepted first execution after an active fixture hold, corrected nonempty-ID validator
and fresh independently reviewed diagnostics/tests/builds/compiler/packages. This recovery is not
retroactive review-before-first-execution. Neighboring context Stream/read methods, generic query
identity and A3/A4/A28–A31/E13/host/CI/trim/AOT/release/performance holds remain; all1,086 NotAssessed.

## Runtime-Type byte-span input (#6, A4-S006)

Separate source-reading design admission selects only A4-S006/D2/MO:
`object? Deserialize(ReadOnlySpan<byte> utf8Xml, Type returnType, XmlSerializerOptions? options = null)`.
Type-null and unchanged six root predicates precede copying/preparation. The selected bytes are copied
into an owned nonwritable MemoryStream, then delegated to the existing runtime-Type Stream method.
Its repeated guards are intentional. Actual options/shared defaults, declared Type, selected definitions,
caches, native encoding/DTD/external/character/depth policies and complete-document EOF remain unchanged.

The parameter name does not restrict physical XML to UTF-8: BOM UTF-16LE/BE and declared Latin-1
remain supported. This is an owned-copy convenience, not zero-copy or total-memory/source-byte bounding;
copy allocation can fail before options freezing. Caller storage is neither mutated nor retained.
Post-copy original-array mutation cannot affect the copied input; concurrent mutation during copying
has no guarantee. Model effects can precede a later document failure; no rollback, universal native
read-ahead schedule, exception identity or encoding-independent exact quota-bootstrap promise.
Only the new method receives conservative nested-contract RUC/RDC warnings, not AOT acceptance.

Actual paired compiler checks find new CS0121 for typed-span and byte-array metadata calls with
null/null or default/default tails. Explicit options/metadata casts preserve intent. Four saved parent
PEs retain their typeInfo-first guards over both Core DLLs; typed migrations preserve unfrozen options.
Default-first/Type/options, null-first/Type/options and all-null calls were already ambiguous.
The selected 31 prior Serializer API rows remain exact plus one new nullable-return row, not universal ABI.

[Checkpoint 72](VERIFICATION.md#checkpoint-72-runtime-type-byte-span-input-6-a4-s006) records 40 new cases,
the retained CS1729 pre-.NET stop/correction, full tests, strict compiler negatives and four actual package
profiles. No context/async/char/ref-reader/owner/producer migration or second engine is admitted.
Generic-query identity, A3/A4/A28–A31/E13/host/CI/trim/AOT/release/performance holds remain; all1,086
declarations stay NotAssessed. Architecture mapping does not admit neighboring implementation.

## Runtime-Type stream input (#6, A4-S003)

After separate source-reading design admission, A4-S003/D1/MO adds only
`object? Deserialize(Stream xml, Type returnType, XmlSerializerOptions? options = null)`.
Input-null, Type-null and the unchanged six root predicates precede preparation/stream effects. Actual
options/shared defaults create the existing native secured reader, and declared returnType goes directly
to existing ReadRoot. Only the reader is owned/disposed; the caller stream remains open. No generic
T=object detour, input copy, predecode, replay, retry, alternate parser, context/span/async companion,
owner/producer migration or settings change.

Native BOM/XML-declaration decoding remains encoding-aware, not UTF-8-only. Default DTD denial,
rejecting external resolution when enabled, document/entity character limits, consumed-node depth and
native character validation remain authoritative. Final MoveToContent/EOF is required before success;
it is not transactional preflight. Native buffering/read-ahead and already executed factories, setters,
converters and read hooks can precede later document failure. No rollback, fixed failure-to-hook timing,
universal exception identity, node/total-memory bound or encoding-independent exact bootstrap quota is
promised. Only the new method has the existing conservative nested-contract RUC/RDC warnings; no
reflection-disabled/linker/AOT acceptance.

Actual paired source checks observe two ambiguities: old untyped-null input with Type and explicit
options now competes between string and Stream; old Stream/null/null metadata calls now compete with
the runtime-Type route. Use explicitly typed string/Stream input and metadata/options to preserve intent.
Saved parent PEs retain string-null and metadata/typeInfo guards across both Core versions. All-null
source was already ambiguous. These finite observations do not establish universal source/ABI compatibility.

[Checkpoint 71](VERIFICATION.md#checkpoint-71-runtime-type-stream-input-6-a4-s003) records 46 cases,
the pre-execution review finding and stronger same-byte depth/UTF-16 quota controls, exact additive
old-API preservation, compiler/runtime/package acceptance, full-document and borrowed-input effects.
Generic typed-query identity and A3/A4/A28–A31/E13/host/CI/AOT/release/performance holds remain; all
1,086 declarations are still NotAssessed. No linked architecture map admits neighboring implementation.

## Runtime-Type stream output (#6, A4-S061)

After separate source-reading design admission, A4-S061/W1/MO adds only
`void Serialize(Stream utf8Xml, object? value, Type inputType, XmlSerializerOptions? options = null)`.
Stream-null, Type-null and the unchanged six root predicates reject before preparation or destination
access. Valid calls prepare actual options/shared defaults, create the existing strict BOM-less UTF-8
writer and call WriteRoot directly with inputType. Only the writer is owned/disposed; the caller's
stream stays open, at its current output position. No mandatory whole-document buffer or second engine.

Actual options, selected untyped immutable definitions, caches, converters and declared Type retain
authority. Native writer policies/capability/I/O failures are not translated. Failure may freeze options,
invoke collaborators and leave partial bytes; writer cleanup can flush/finalize output or mask a primary
error. Completed model hooks are not successful flush, delivery or durability evidence. No rollback,
universal exception identity, output cap, concurrent-destination, async, context/read companion,
producer/owner migration or settings change is admitted. Only this new method receives the existing
conservative nested-contract RUC/RDC warnings; no reflection-disabled/linker/AOT acceptance.

Pinned source checks observe a new ambiguity for the four-argument call with object-valued second
argument and two untyped nulls. Strongly typed four-argument source still selects metadata; saved parent
PEs preserve metadata/typeInfo guard binding against both Core versions. Explicit options/metadata
argument types preserve that route, or use an actual Type for this new route. Object-valued three-argument
and null-first three-argument null calls were already ambiguous between options and context; they are
retained negative controls, not new regressions. No universal source/ABI compatibility is claimed.

[Checkpoint 70](VERIFICATION.md#checkpoint-70-runtime-type-stream-output-6-a4-s061) records 29 new
cases, exact additive preservation of the CP69/old eight-options/eight-context inventory, first compiler
expectation failure and corrected matrix, four actual package profiles and bounded ownership/fault
observations. Generic query identity and A3/A4/A28–A31 continuation/owner/converter/construction/async/
host/AOT holds remain; architecture mapping and all 1,086 NotAssessed declarations are not admission.

## Runtime-Type UTF-8 byte output (#6, A4-S099)

After fresh design admission, one new overload implements A4-S099/W2/MO:
`byte[] SerializeToUtf8Bytes(object? value, Type inputType, XmlSerializerOptions? options = null)`.
Null Type and the unchanged six root predicates reject before options preparation. Valid calls prepare
the actual options (null uses shared defaults), write with the existing strict BOM-less UTF-8 writer and
shared WriteRoot using inputType, dispose the writer, then return the owned bytes. No generic T=object
detour, second engine, output-size bound, transactional buffer guarantee or new borrowed-output promise.

Declared Type, selected converter, immutable definition and actual options retain authority. Root
discovery/converter-Type access can happen before incompatible-value rejection; no new whole-graph
prevalidation or rollback. Ordinary derived objects still require an explicit converter. Default,
manual base-definition and generated context.Options paths use existing caches/definitions without
owner guessing or metadata producer migration. Eight context and twelve explicit metadata routes remain;
that byte-only checkpoint added no Type+context byte method or runtime-Type stream/read overload.
The separately admitted CP70 stream-output checkpoint above adds no context/read axis. Eight runtime/eight generated
settings stay unchanged. Only the new method receives the existing conservative nested-contract RUC/RDC
messages; this is not reflection-disabled/linker/trim/NativeAOT acceptance.

Actual pinned compiler checks distinguish source forms: the strongly typed three-null call retains its
metadata binding; an **object-typed first argument with two untyped null arguments** compiles against
the parent but is ambiguous (CS0121) against current Core. Saved parent PEs retain the old metadata call
and typeInfo guard on both Core versions. Explicitly type metadata/options arguments to preserve that
route, or supply an actual Type and options for the new route. Existing two-argument null/default/new()
ambiguities persist. These are finite source/PE observations, not universal source/ABI compatibility.

Generic Get/Try queries remain held: reflection and custom resolvers legitimately return base
XmlTypeInfo, so a generic cast would fail and false would misreport found metadata as absence. No wrapper,
identity-changing adaptation or typed-producer migration is admitted here.

[Checkpoint 69](VERIFICATION.md#checkpoint-69-runtime-type-utf-8-byte-output-6-a4-s099) records the
22 added cases, preserved failures, additive exact old-API fixture evolution, compiler/runtime/package
checks and unresolved A31 collection/continuation/ownership/async/host/AOT gates. A31 H/K/index were read;
its canonical ledger is saved but not newly fully reviewed. Its CP68 reports remain historical, not
approval of this new API or implementation of collection continuation.

## Generated case-insensitive defaults (#3, A5-P045)

`XmlSourceGenerationOptionsAttribute.PropertyNameCaseInsensitive` is an additive public bool,
default false. After fresh design admission against the verified runtime binding, the generator now
accepts this eighth setting through its existing Boolean parser and fresh-default factory. Omission
adds no assignment or source delta; explicit false is retained and still participates in factory-name
collision checks. Boolean errors use the existing diagnostic path; malformed constants cannot produce
a successful consumer. No generator-time object-binding prevalidation is introduced.

Default, zero and explicit-null construction use lazy generated defaults. Non-null supplied options
remain the exact complete configuration, bind/freeze as before and override the attribute wholesale;
they are not merged. Fresh factory outputs stay mutable/unbound until selected context binding.
Definitions remain immutable/shared within each generated context type and owner-independent.
External options and explicit metadata routes do not adopt the metadata source's generated defaults.

**Use the matching current generator.** The saved older generator can compile against the new Core
but ignores this attribute property, leaving its generated option false. That mismatch was executed
as an unsupported-feature control, not accepted feature behavior. New-setting source against the
saved parent Core rejects at the missing named attribute argument (actual compiler CS0246).
The previous seven-setting output is byte-identical across selected old/current generator cases;
the selected new-setting output differs only by the Boolean assignment. These are finite pairings,
not version negotiation, whole-assembly ABI or a supported compiler/host/TFM matrix.

[Checkpoint 59](VERIFICATION.md#checkpoint-59-generated-case-insensitive-defaults-3-a5-p045) records
two Python checks, 1,119 focused and 2,833 full unfiltered tests, separate Release build and corrected
external/package/verify-only gates. The added runtime fixture covers four context read and four write
overloads; the external matrix separately exercises 14 public read routes. Its package app was separate from the
built-Core feature app. [Checkpoint 60](VERIFICATION.md#checkpoint-60-generated-case-defaults-in-the-packed-consumer-3)
now exercises this flag in the actual local PackageReference consumer: four context alias reads,
one enabled explicit-metadata alias read, contrary supplied/explicit options, unchanged writes and DTD
denial. This closes that finite combined profile, not arbitrary package-feature combinations or a
compiler/IDE/host/TFM matrix. No direct handlers, new presets, owner/cache migration, parser/security
changes, conformance, trimming, NativeAOT or performance approval.

## Case-insensitive ordinary-member binding (#6, A4-O22/O024)

`XmlSerializerOptions.PropertyNameCaseInsensitive` is a runtime bool, default false, copied into
fresh options and guarded by the existing freeze boundary. It implements rule A4-O22's declaration
A4-O024, not XML case-insensitivity or a naming policy. Enabled ordinary-object reads use
OrdinalIgnoreCase for member local names; namespace URIs remain ordinal and member kinds exact.
The selected immutable definition and its property indexes remain authoritative.

Only the enabled ReadObject path requests the immutable definition's lazily built folded map.
Folded same-kind/same-namespace contract collisions throw InvalidOperationException before this
object's factory and read hooks,
including an otherwise valid empty object host and either unmapped policy. Resolver/discovery,
root/document processing, enclosing factories/hooks and prior assignments may already have effects.
This is not whole-graph prevalidation or rollback. Alias inputs resolving to the same property retain
the existing duplicate guards: a second element is rejected before another child read; attribute
scalar parsing still precedes assignment's duplicate check. Required and unmapped policies remain.

Disabled reads reuse the original map. Enabled binding lazily builds the O(n) map per actual
definition; only a complete successful map is atomically published, so cold racing readers may
build privately but all successful readers reuse the winner. Ambiguity failures are not cached.
Definitions remain immutable and are not owner-bound; no Type-only or global policy cache is added.
This removes repeated map construction by design; the P4 final campaign must establish measured
costs, including the retained map and nullable slot per definition, before performance acceptance. Exact root/parser/end-tag/namespace checks, Item/Entry/
Value/key and nil structural rules do not inherit this flag. Writes keep original names, including
case-distinct contracts that enabled ordinary-object reads reject. Nil/converter/scalar/collection
paths do not force unselected object binding or collision preflight. Text retains index dispatch,
including legacy null text-member names.

Reflection, generated and explicit metadata routes use this one engine. Actual context Options stay
authoritative; options copies do not rebind contexts, and explicit root/self metadata still bypasses
rather than warms or repairs the query cache. There are now **eight runtime and eight generated
settings**: the [A5-P045 companion](#generated-case-insensitive-defaults-3-a5-p045) adds the generated
Boolean declaration and assignment without changing this runtime binding. Checkpoint 58 itself was
runtime-only, with seven generated settings.

[Checkpoint 58](VERIFICATION.md#checkpoint-58-verified-case-insensitive-member-binding-6-a4-o22o024)
records the resumed checks after checkpoint 57's preserved WIP and explicit IDE-bootstrap exception.
Its finite compiler/runtime/API/generated-output checks are separate from the existing package
profile; they do not establish a combined package-feature consumer, compiler/IDE/host/TFM matrix,
universal ABI/source compatibility, trimming, NativeAOT, conformance or performance approval.

## Explicit reflection freeze (#6, A4-O36/O044)

After separate lifecycle/annotation admission, `MakeReadOnly(bool populateMissingResolver)` exposes a
required-bool explicit configuration operation. **False delegates to the existing parameterless method**;
that original method's body/metadata and no-resolver-required behavior remain unchanged. True on mutable
options with no resolver installs the existing reflection singleton and freezes under the existing gate.
True with an existing resolver preserves that exact collaborator without querying it, whether mutable or
already frozen. No discovery, model/converter invocation, cache fill or graph validation occurs at freeze.

**True on frozen options with a null resolver throws the existing read-only error, without retrofit.**
This includes `XmlSerializerOptions.Default`, parameterless/false-frozen options and first-use instances
that retained implicit reflection. The explicit overload does not migrate their configuration or cached
definitions. Copies remain fresh mutable configuration with empty caches and shallow collaborator identity;
context-owned options retain their actual context resolver and owner. Concurrent mutation/configuration
versus freeze remains unsupported. Post-publication idempotent calls do not certify collaborator safety.

Only the new overload has conservative method-level RUC/RDC warnings, on both argument values:
“Populating an unconfigured XML type-info resolver may reflect over members removed by trimming.” /
“Populating an unconfigured XML type-info resolver may require runtime code generation.”
These describe potential later use, not actual reflection during freeze, a reflection-disabled switch,
upstream lifecycle parity or trimming/NativeAOT acceptance.

Adding an instance overload can shadow a same-signature extension on recompilation; previously compiled
static-extension PEs retain their binding. Name-only reflection over overloaded methods can also become
ambiguous. Prefer explicit parameter types when selecting an overload. The selected old Options API rows
remain identical with one added method; this is not universal source/reflection/ABI compatibility.

[Checkpoint 65](VERIFICATION.md#checkpoint-65-explicit-reflection-freeze-6-a4-o36o044) records 25 new cases,
1,144 focused Release and 2,858 full unfiltered tests in each of Release/Debug, separate builds, six pinned
compiler probes/eight runtime processes, and this API's actual behavior in all four package/consumer
configuration pairings. Those extra configurations/compiler processes are not additional xUnit cases.
No generic queries, owner-bound metadata, mutable chains, presets, formatting, collection/factory,
parser/security-policy, reflection-disabled or AOT profile is admitted.

## Try definition query (#6, A4-O37/O045)

`public bool TryGetTypeInfo(Type type, [NotNullWhen(true)] out XmlTypeInfo? typeInfo)` is the
bounded non-generic definition-query addition. Null and the unchanged six invalid-root predicates reject
before freeze/cache/resolver effects. Valid lookups freeze options before selected resolution. Only a
normal resolver null result represents absence and returns false with null output. Wrong-Type metadata,
user exceptions (including NotSupportedException), reflection/discovery and modifier errors still throw;
Try does not catch or relabel them. Default reflection still rejects scalar metadata even though ordinary
scalar serialization can bypass metadata. Explicit misses never add reflection fallback.

Try, Get and serializer lookups use one per-options Lazy cache, not parallel caches. Its private tuple
distinguishes found definitions, normal absence and real Lazy faults. A miss creates the same legacy
NotSupportedException type/message once, even for a Try-only miss, so later throwing lookups retain that
object's identity. Requested-Type message formatting runs at first resolution; a formatting exception is
a cached fault, not false. Missing exceptions now throw outside Lazy: exact stack-trace shape and first-
throw timing are not compatibility promises. This is not an allocation or performance improvement claim.

True-return flow guarantees non-null output; false assigns null. Exception paths promise no out value.
RUC/RDC messages deliberately match Get because reflection remains possible, unlike the unannotated
mapped upstream declaration. This does not establish trimming or NativeAOT support. Lookup does not
dispatch model-operation delegates, approve converter/binding/dependency strategies, or bind an owner.
Selected resolver/modifier/discovery code may execute arbitrary effects; freezing does not synchronize
collaborator captures. Callback cycles and concurrent configuration remain unsupported.

Copies retain fresh caches and shared collaborators. A retained context still owns its original Options.
Operation-local explicit metadata, including self recursion, bypasses rather than warms or repairs cached
absence or faults. Adding this instance method can also change binding of same-name extensions when
recompiled; existing extension PEs retain static calls. Invoke the extension class explicitly to retain
that behavior, e.g. `Extensions.TryGetTypeInfo(options, type, out info)`.

[Checkpoint 56](VERIFICATION.md#checkpoint-56-try-definition-query-6-a4-o37o045) records the reviewed runtime,
compiler-flow, binary/source-binding and package evidence. Only O045 is admitted here under A7-T's
immutable Type-only model. Generic Get/Try, GetConverter, owner migration, mutable chains, presets,
richer construction and all host/trim/AOT gates remain separate.

## Public definition query (#6, A4-O34/O041)

`public XmlTypeInfo GetTypeInfo(Type type)` returns the exact selected immutable definition. Null
(`ArgumentNullException`, parameter `type`) and the existing six unrepresentable-root categories reject
before freezing or lookup: void, by-ref, pointer, by-ref-like, function pointer and open-generic roots.
Valid queries freeze these options before invoking the selected resolver. Query and serializer share the
same per-options Lazy success/failure cache. Missing definitions, wrong-Type results and user exceptions
throw and remain cached; an explicit resolver miss never falls back to reflection. A copied options
instance has its own fresh cache, not a repaired or inherited source cache.

A null resolver retains the existing reflection-discovery profile. This does not synthesize all-kind
metadata: a built-in scalar can serialize even when reflection metadata lookup rejects it. Lookup is not
converter/binding, construction, dependency, security or conformance approval. The engine does not dispatch
model factories/getters/setters/predicates/lifecycle/converter operations during lookup; selected resolver,
modifier or attribute-discovery code can itself perform arbitrary user effects. Frozen options and shared
immutable definitions do not synchronize collaborator captures.

Definitions acquire no owner. A retained context still owns its original `Options`; external options may
cache the same context definition. Explicit metadata remains operation-local and does not populate or
replace this cache. The serializer's two internal lookups still use Core directly. The Try slice above models absence in
that same cache, preserving nested-resolution timing rather than adding graph-wide validation. The
shared root guard remains unchanged after checkpoint 55's accessibility-only change.

The XML method deliberately carries the existing conservative RUC/RDC messages because default lookup
may reflect; the mapped upstream A4-O041 declaration is unannotated. Neither annotations nor generated
metadata establish trim/AOT acceptance. A new instance method can shadow an existing same-name extension
when source is recompiled. Parent-compiled extension calls retain their static binding; callers needing
that behavior should invoke their extension class explicitly, such as `Extensions.GetTypeInfo(options, type)`.
The external gate records both binary retention and the changed source binding, not universal compatibility.

The original slice admitted only non-generic Get under A7-T's compatible immutable/Type-only model.
Non-generic Try is now recorded above; generic queries, GetConverter, mutable chains, owner migration
and presets remain separate. [Checkpoint 55](VERIFICATION.md#checkpoint-55-public-definition-query-6-a4-o34o041)
records the runtime/compiler/package evidence and preserved failed compiler epoch; all broader gates remain open.

## Mutable configuration copies (#6, A4-O03)

`XmlSerializerOptions(XmlSerializerOptions options)` rejects null with parameter name `options` and
copies all eight runtime settings (the original seven plus PropertyNameCaseInsensitive) and the exact resolver reference. Converter references retain their
order and duplicates in a separately owned collection. The destination is mutable even when the source
is frozen, default, or context-associated. Its gate, freeze state, contract cache and collection cache are
fresh; successful and failed source lookups are not copied. Construction does not freeze, prepare, query,
or repair the source, execute model callbacks, or discover metadata.

This is a shallow configuration copy. Collaborators are not cloned, deep-frozen or synchronized;
concurrent mutation of mutable source configuration is unsupported, not an atomic-snapshot promise.
A retained context resolver still belongs to its original context: `context.Options` remains the original
options. Passing the copy to a new context still rejects its non-null resolver unless the caller explicitly
clears it first. Copying does not silently clear registrations or rebind a context.

A4's dependency is resolved only for this compatible slice by A7-T's existing option-independent immutable
definitions and Type-only resolver. The twelve explicit metadata routes still require actual non-null
options with metadata last; non-generic root authority remains `typeInfo.Type`. No owner-bound metadata,
public query API, mutable resolver chain, presets, or richer construction migration is admitted here.
This supersedes only the copy-constructor portion of earlier pending lists, not their wider holds.

[Checkpoint 54](VERIFICATION.md#checkpoint-54-mutable-configuration-copies-6-a4-o03) records 35 new runtime
cases, selected external source/binary/API checks and the local package rerun. Those checks do not approve
a compiler/IDE/TFM matrix, full assembly ABI, package publication, trimming or NativeAOT.

## 1. Like-for-like source-generation attributes and context

Adopt the System.Text.Json developer model: attribute-register types on a partial context deriving from
a serializer-context base; expose generated metadata and context-based serializer entry points.
For XML the counterparts are **XmlSerializableAttribute and XmlSerializerContext**, in
System.Text.Xml.Serialization. These already exist as a minimal foundation; extend them rather than
create a second generator or registration mechanism.

“Like-for-like” means XML-named counterparts with equivalent applicable semantics. It does **not**
mean aliasing the actual JsonSerializableAttribute, deriving XmlSerializerContext from the framework's
JsonSerializerContext, or routing XML through JSON metadata/serialization. XML namespaces, attributes,
text and document-order rules remain XML-specific.

### Existing foundation versus target

| JSON pattern | XML target | Current state / design work |
|---|---|---|
| JsonSerializableAttribute(Type), multiple registrations | XmlSerializableAttribute(Type) | Exists, plus an XML Type getter; preserve compatibility and inventory deliberate surface differences. |
| TypeInfoPropertyName and GenerationMode | Corresponding XML attribute properties / generation-mode enum | TypeInfoPropertyName names CLR metadata properties only; Default/Metadata modes implemented, optimized Serialization requests diagnose. |
| JsonSourceGenerationOptionsAttribute | XmlSourceGenerationOptionsAttribute | GenerationMode plus eight runtime settings and fresh-default emission implemented; presets remain pending. No invented XML trailing-comma/number-handling semantics. |
| JsonSerializerContext.Options, constructors and generated default options | XmlSerializerContext options ownership and generated options | M18 adds frozen Options and protected base constructors; M24 generates public nullable-options constructors for eligible ordinary contexts, preserving user-owned constructors and legacy primary contexts. Mutable/no-resolver options bind by identity; optional CreateGeneratedOptions factory supports manual defaults and generated explicit runtime settings. Presets remain missing. |
| Generated Context.Default and JsonTypeInfo<T> properties | Generated Context.Default and XmlTypeInfo<T> properties | Typed properties implemented in local M16; lazy Default implemented in M17, with context-owned Options added in M18. Existing XmlTypeInfo is now nonsealed with unchanged constructor/nonvirtual getters; sealed XmlTypeInfo<T> binds typeof(T) and a typed constructor factory. |
| Context/type-info serializer overloads | XML context/typed-metadata Serialize/Deserialize overloads | Local M19 supplies eight context-taking overloads using context.Options and existing engines; generic context convenience is XML-specific, not an exact STJ surface copy. Two required-options, metadata-last generic string routes are implemented; other typed-metadata routes remain pending. |

Historical local M16 scope and migration ([evidence](evidence/generated-metadata-summary.json)); M17 addition follows:
- Every supported root/transitive model gets a typed property, defaulting to the model's simple CLR name.
  TypeInfoPropertyName null uses that default; raw C# keywords are escaped in emitted code. No XML wire rename.
- Explicit child registrations override implicit transitive naming in either order. Duplicate explicit
  registrations collapse only when their effective names match; conflicts report STXG003.
- Metadata-property/get_ accessor names are reserved **by name**, including method overloads. Context/user/
  accessible inherited/generated members, Default/Options and their getters, and the __xmlInfo property
  prefix are unavailable. Invalid identifiers, supplied @/backslash escapes and Format characters fail.
  No auto-suffix or silent omission: previously accepted colliding models now require explicit names.
- Properties and GetTypeInfo share option-independent static Lazy metadata within one context type;
  different context types have separate instances. Base metadata construction remains supported, with
  typed association/factory binding only—not full JsonTypeInfo<T> surface/typed mutable factories.
- Integration still uses XmlSerializerOptions.TypeInfoResolver. No generated Default, options ownership,
  modes, typed serializer overloads, analyzer-package consumer, trimming/AOT or optimized-handler claim.

Historical local M17 Default scope and migration ([evidence](evidence/generated-default-summary.json)); M18 addition follows:
- Public static getter-only Context.Default publishes one lazy context construction attempt per context
  type. The published Lazy caches ordinary constructor failure/reentry exceptions. Losing racing Lazy
  wrappers may be allocated; their context factories are not run. This is not arbitrary user-state safety.
- The nullable cache has no field initializer: early user partial static initialization can capture Default
  without a null cache or later cache overwrite. Existing metadata access from an early user static
  initializer/constructor still has its separate initialization-order limitation; no general cycle/deadlock guarantee.
- Registered contexts must now be concrete with exactly one actual zero-parameter instance constructor
  (implicit or any accessibility). Optional/params-only contexts must add one; no constructors are synthesized.
  Unsatisfied required members without SetsRequiredMembers and Obsolete(error:true) constructors report STXG001.
  Other compiler construction diagnostics remain visible; no exhaustive constructor-validity claim.
- Own Default/get_Default/__xmlInfoDefault members or matching context names report STXG003, including
  overload names. Existing M16 model-name reservations still apply. These are explicit source-migration rules.
- Use XmlSerializerOptions.TypeInfoResolver = YourContext.Default with existing serializer overloads.
  Metadata sharing and per-options behavior are unchanged; no context Options, generated defaults/modes,
  typed serializer overloads, packaged consumer, trimming/AOT or performance claim.

Historical local M18 context-options scope and migration ([evidence](evidence/context-options-summary.json)); M19 addition follows:
- Public instance getter-only/nonvirtual Options lazily publishes frozen defaults with this context as
  resolver. Distinct context instances have distinct options; immutable generated metadata stays shared
  per context type. Racing first reads may allocate discarded private candidates, not a single-allocation claim.
- The protected zero constructor remains supported. A user-authored options constructor can call
  base(options): null defers creation; a mutable/no-resolver instance is retained, bound and frozen without
  cloning. Read-only or already-resolved inputs throw InvalidOperationException without changing those inputs.
  Rejecting an existing resolver, rather than replacing it, is a deliberate difference from pinned STJ.
- Binding is not transactional: a later derived-constructor failure can leave caller options frozen and
  referencing the partially constructed context. Do not configure/bind/use options concurrently with
  construction; no rollback, atomic construction or arbitrary user-state guarantee. Converter instances
  are not frozen; collaborators must support concurrent use. Freeze does not serialize racing setters.
- Registered contexts declaring own Options/get_Options members (including new/overloads/partials) now
  report STXG003. A context merely named Options is legal; manual nonregistered subclasses retain C# hiding rules.
- Use existing serializer overloads with YourContext.Default.Options. Existing independent external options
  whose resolver is that context still work; no STJ-style options-identity metadata compatibility restriction.
  Reader DTD/depth/document/entity policies remain native options behavior; character quotas are not universal output limits.
- No public options constructors are generated, so user zero-constructor semantics are never bypassed.
  Generated settings/options attribute/modes, typed serializer overloads, packaging, AOT and performance remain pending.

Local M19 context-taking serializer scope and migration ([evidence](evidence/context-overloads-summary.json)):
- Eight required-context overloads mirror the existing entry points: generic/runtime-type string serialize,
  generic UTF-8 bytes/Stream serialize, generic/runtime-type string deserialize, and generic Stream/byte-span
  deserialize. Each uses context.Options through the existing corresponding engine; no new pipeline/preflight.
- Generic string calls retain typeof(T) through runtime-type context overloads. Existing direct-input null
  validation precedes context/Options access; null context throws ArgumentNullException(nameof(context)).
- **Source migration:** explicit null/default and target-typed new option arguments become ambiguous with
  context overloads (CS0121). Preserve default-options behavior with (XmlSerializerOptions?)null or a typed
  options variable; replace new() with new XmlSerializerOptions. A typed null context instead throws.
  Omitting the optional options argument still selects the old defaults. Four existing depth-test calls
  required only that explicit options type; their XML, limits, types and assertions are unchanged.
- Built-ins and supported unregistered collection containers remain supported without eager resolver
  preflight; missing object/member/reached-item metadata and wrong metadata types still fail explicitly.
  Options/converters/names/nil, reader quotas/external denial, caller stream ownership, partial failed output
  and the existing span copy remain unchanged. No zero-copy, universal output-quota or new no-I/O instrumentation claim.
- A public emitted consumer executes every route with both generated-concrete and base-typed contexts.
  Generic context conveniences are XML-specific, not exact STJ signature parity. No typed-metadata serializer
  overloads, runtime-type stream variants, public generated options constructors/settings/modes, package/AOT
  or performance claim. DTD/E13 behavior is not advanced by this slice.

Local M24 generated options-constructor scope and migration ([evidence](evidence/generated-options-constructor-summary.json)):
- An eligible ordinary context gets `public Context(XmlSerializerOptions? options) : base(options) { }`.
  The existing implicit public zero constructor is preserved explicitly when that new declaration removes
  C#'s implicit constructor. Every explicit zero constructor keeps its accessibility/body/attributes;
  Default still calls it. M17's actual-zero/required/obsolete checks still happen before generation.
- An existing single by-value options constructor remains user-owned, regardless of nullable annotation,
  accessibility, optionality, obsolete attributes or body. It suppresses automatic emission, not compiler
  restrictions on its use. Ref/in/out constructors are distinct and do not suppress the value overload.
- Primary-constructor contexts retain legacy output: C# requires secondary constructors to use `this(...)`,
  which cannot pass different supplied options to the base. No invalid `base(options)` or ignored-options
  shim is generated. Use an ordinary-constructor declaration for automatic options binding.
- The generated path reuses M18 binding/freeze/null-lazy behavior unchanged. It does NOT call a user zero
  constructor's body. Initialize common state in field/property initializers or write an options constructor.
  Nullable initialization diagnostics such as CS8618 remain visible; no suppression or copied assignments.
  SetsRequiredMembers on the zero constructor is NOT copied; options callers must supply required members
  (CS9035 otherwise). Normal instance initializers and their failure semantics still apply.
- **Constructor source migration:** new overloads can change object/params overload selection and make
  untyped null/default/target-typed new ambiguous with user overloads, including `this(null)` initializers.
  Cast to `(XmlSerializerOptions?)null`, `(string?)null` or `(object?)null`, or pass explicitly typed arguments,
  to choose the intended route. A user-written exact options constructor remains authoritative. This does
  not change M19's serializer overload migration or create a blanket source-compatibility guarantee.
- All eight existing context serializer routes are checked through an actually generated options constructor;
  converter/null/wire behavior, freeze/identity/rejection, metadata/options isolation, concurrent use and
  native reader security policies are covered. Emitted public consumers are not package/trim/AOT proof.
  At M24 settings/options attributes, generation modes, typed-metadata overloads and optimized handlers remained open.
  The later mode-only S2 slice below supports Default/Metadata; runtime generated defaults/settings remain open.
  At M24 the full opt-in suite still failed the separate M23 corpus acceptance case; M24 was not a whole-project green gate.
  The subsequent M23 A3-P correction passes it within an explicitly restricted candidate profile (VERIFICATION.md checkpoint31).

Compilable context pattern with an application Order model and supported generated contract:
```csharp
[XmlSerializable(typeof(Order))]
public partial class OrderContext : XmlSerializerContext { }

string xml = XmlSerializer.Serialize(order, OrderContext.Default);
Order? copy = XmlSerializer.Deserialize<Order>(xml, OrderContext.Default);
var configured = new OrderContext(new XmlSerializerOptions { IgnoreNullValues = true });
```

Full proposed usage shape below — **still not compilable** (typed-metadata
serializer overloads remain missing; the mode-only attributes now compile; Order is an application model):

```csharp
[XmlSerializable(typeof(Order), TypeInfoPropertyName = "Order")]
[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
public partial class OrderContext : XmlSerializerContext;

string xml = XmlSerializer.Serialize(order, OrderContext.Default.Order);
Order? copy = XmlSerializer.Deserialize(xml, OrderContext.Default.Order);
```

Design exit requirements:
- Complete the applicable .NET10 attribute/context/serializer-overload inventory under #1/#3; record
  supported, XML-specific, inapplicable and deferred members. Decide context declaration shapes and
  migration from the existing public/nonnested/nongeneric M1 restriction.
- Specify generated Default/typed properties/constructors/options binding, metadata publication and
  immutability. Do not reuse options-specific contracts across incompatible contexts or silently
  introduce reflection fallback when an explicit context lacks a type.
- Define metadata/serialization/default generation modes, diagnostics and unsupported-setting behavior.
  Generated direct handlers must honor the same converters, names, namespaces, nulls and quotas as
  metadata-driven serialization; fallback is explicit and cannot silently ignore options.
- Keep XML wire names/mappings separate from generated C# member names. Diagnose property-name
  collisions and cover inherited, nullable, collection and transitive contracts without claiming
  currently unsupported required/init/constructor semantics are solved.
- Approve consumer/API snapshots and behavioral tests for default/custom options, overload selection,
  missing registrations, concurrency, collisions and reflection/generated equivalence.
- Require an external analyzer-package consumer and real trimmed/NativeAOT publish/run evidence before
  advertising those capabilities. Current reflection-backed collections are still a limitation.

## Typed-metadata string routes (#3 / #6, A7-T explicit-options slice)

```csharp
string xml = XmlSerializer.Serialize(value, options, context.Entry);
var copy = XmlSerializer.Deserialize(xml, options, context.Entry);
```

The two generic string methods require **value/xml, non-null options, typed metadata**, in that order.
Metadata is last deliberately: this reduces collisions with existing runtime-Type and stream overloads.
This is an XML-specific API, not STJ's owner-bound two-argument shape or the mapper's illustrative
metadata-middle ordering. No two-argument metadata overload/default-options guess was added.

- Metadata remains a reusable, immutable, option-independent definition. Its root expanded name is
  authoritative, even for scalar/converter/collection payloads. Those payloads retain their existing
  dispatch; a collection definition does not introduce new factory/member/shape semantics.
- Object binding uses the supplied definition at every reached EXACT declared root Type, including
  self-recursion through another object, list or dictionary. Member namespaces/names and fixed Item/
  Entry/Value hosts stay unchanged; root names are not baked into child hosts. Other types follow the
  actual options' existing resolver/cache policy. No explicit member-dependency field currently exists.
- The reference travels only through this operation's shared payload engine; it is NOT inserted into
  the options Type cache or stored on shared metadata. Existing nested-contract/collection cache activity
  remains. Multiple definitions of one Type can use the same frozen options independently. A previous
  cached resolver failure is neither repaired nor overwritten. Converter callbacks receive the exact
  caller options; public calls made by a callback start independent operations.
- Options do not come from the metadata's generating context. Two contexts' shared definitions work
  with different explicit owners; external options need not invoke/adopt the originating context's
  defaults hook. No copying/merging, mutable metadata, owner-bound views, resolver-interface migration,
  global cache/registry/AsyncLocal or deep-freeze/callback synchronization was added.
- Serialize rejects null typeInfo then options; Deserialize rejects null xml then typeInfo then options,
  before freezing the caller options or engine callbacks. The payload may be null. Typed metadata is
  sealed and fixes typeof(T); wrong typed metadata is a compiler error, not a fake runtime Type check.
  Explicit named arguments can disambiguate all-null calls. No whole-graph preflight/CLR reinspection.
- Native string readers/writers, XML namespaces, DTD/external denial, UTF16 quotas, nil, required and
  unmapped policy, converter subtree consumption, cycle/depth checks and trailing-content checks are
  reused. Factory calls are per reached payload, not cached; failures retain partial user effects.
  New methods conservatively carry RUC/RDC for reachable nested/collection/collaborator behavior; no
  linker/NativeAOT guarantee or global annotation repair is implied.

Checkpoint41 / [evidence](evidence/typed-root-string-summary.json):464 corrected focused/2163 full
UNFILTERED passes, separate clean Release build, verify-only/no timings. All2115 parent IDs+48 retained;
25 runtime and23 driver cases. Real emitted consumers exercise supplied owner differences/manual root;
compile-only positive symbol probes do not execute their expressions. All167 pinned reference DLLs/
FrameworkList verified;40 actual parent/candidate compilations matched finite expected outcomes, with
18 successes and22 deliberate negative failures, no warnings. Sixteen old routes compiled against the
actual saved parent ran against the candidate. This is not exhaustive source/binary/package/host proof.
The first gate failed at compilation with four fixture errors/no TRX; unexecuted worker defects, review
misses and the IDE-before-command batch mistake remain recorded. Typed stream/UTF8 routes were still
open at checkpoint41; checkpoint42 below now delivers the four generic byte/stream/span routes.
Runtime-Type/ref-reader routes, owner-bound migration/copy/query/chain, richer member dependencies,
handlers and package/trim/AOT remain separate gates.

## Typed-metadata byte/stream/span routes (#3 / #6, A7-T follow-on)

```csharp
byte[] bytes = XmlSerializer.SerializeToUtf8Bytes(value, options, context.Entry);
XmlSerializer.Serialize(outputStream, value, options, context.Entry);
var fromStream = XmlSerializer.Deserialize(inputStream, options, context.Entry);
var fromSpan = XmlSerializer.Deserialize(bytes.AsSpan(), options, context.Entry);
```

All four generic synchronous routes require actual non-null options and typed metadata LAST, with no
optional arguments. They reuse the operation-local authority described above; no private payload engine,
old public method, options, metadata, attribute or generator implementation changes. The four methods
carry the same conservative RUC/RDC annotations. Non-generic metadata routes were still open at
checkpoint42; checkpoint43 below now delivers the two string routes. Other transports/ref-reader remain open.

- Stream guards run stream/typeInfo/options before freezing options or touching the stream. Byte/span
  wrappers guard typeInfo/options before allocating/copying. Serialization writes UTF8 without BOM;
  the temporary writer flushes/disposes before owned byte output is extracted. Borrowed streams stay
  open on success/failure. Output/user effects are not rolled back; transport exceptions may be wrapped
  by native XML reading, so no blanket exception-identity guarantee is made.
- Stream AND span input retain native XML BOM/declaration encoding detection, including UTF16 and
  Latin1—not UTF8-only admission despite `utf8Xml` naming. The span is COPIED into an owned MemoryStream,
  not borrowed or zero-copy; decoder/character quotas are not total-memory/input-byte bounds. Empty or
  default span is empty invalid XML, not a nullable source. Existing native UTF8 quota-bootstrap behavior
  remains unchanged. DTD defaults/opt-in internal expansion, external denial and all budgets stay intact.
- **New source migration:** adding stream/span typed reads makes `Deserialize<Model>(null, options,
  info)`, `Deserialize<Model>(default, options, info)` and named `xml: null` ambiguous (CS0121). Cast the
  intended input, e.g. `(string)null!` or `(Stream)null!`; named `xml` alone does not distinguish string
  from Stream. Typed nulls without suppression still warn (these exact constant-cast probes emit CS8625).
  Existing signatures/binary routes remain, but unchanged signatures do NOT imply source compatibility.
  Original compiler-row inputs/IDs were retained with expected ambiguity; one runtime guard adds only
  the string cast, retaining the null source and `ArgumentNullException("xml")` assertion.

Checkpoint42 / [evidence](evidence/typed-root-io-summary.json):503 corrected focused/2217 full UNFILTERED
passes, separate Release build0warnings/errors, benchmark verify-only0/no timings. All2163 parent IDs
retained+54/0retired:31 runtime/23 driver cases. Generated consumers execute both source orders with
three actual owners and three definitions; eight positive symbol probes are CompileOnly, not executed
payload calls. Security rows preserve inputs and include valid relaxed-policy counterparts; external
access is never relaxed. Shared-options parallel loops/cache failures do not prove arbitrary collaborators
thread-safe or forced contention. Five local ZIPs retain parent/unexecuted/failed/corrected/refpack bytes.

First focused503=501passed/2failed: fixture guessed CS8604 for two typed-null casts, but real Roslyn emitted
CS8625. Corrected that ONE assertion only after review; expressions/data/IDs/production stayed unchanged.
The prior fixture review missed that expectation. Fresh file diagnostics were explicitly inspected before
both command epochs; clean IDE queries do not validate diagnostic-ID string assertions.52 real pinned
parent/candidate compilations (26 expressions) yield25 successes/27 deliberate negatives, no csc warnings;
three original typed-string null/default forms change success to CS0121. Parent-compiled consumer runs
all18 previous routes against the candidate on .NET10.0.8. These are finite probes, not full ABI/source,
package/other-host/trim/AOT proof. A14 mapping was reread: no server APIs, async lease/host acceptance or
A12 client upload-hold resolution follows from these synchronous Core routes.

## Non-generic metadata string routes (#3 / #6, A7-T metadata.Type slice)

```csharp
XmlTypeInfo definition = context.Entry; // shared definition, not an options owner
object? value = GetValue();
string xml = XmlSerializer.Serialize(value, options, definition);
object? copy = XmlSerializer.Deserialize(xml, options, definition);
```

Exactly two NON-GENERIC string methods require value/xml, non-null options, base XmlTypeInfo, in that
order. The declared root is **definition.Type**, not object or value.GetType(); no redundant Type argument,
owner-bound overload or implicit root rediscovery. Both carry conservative RUC/RDC and reuse the same
operation-local root/self override and other-Type lookup described above. No new engine/cache/owner.

- Null guard order stays typeInfo/options for write, xml/typeInfo/options for read. A shared boundary
  helper then rejects void, by-ref, pointer, byref-like, function-pointer and types containing generic
  parameters with NotSupportedException BEFORE Prepare/freeze/resources/payload callbacks. This rejects
  invalid roots even with null/nil input. It does not reject representable object/interface/abstract/
  nonpublic roots generally or scan member graphs. At checkpoint43, metadata constructors and OLDER
  runtime-Type/options routes were unchanged; checkpoint45 below later closes the older entry-point
  gap only. Metadata constructors stay unchanged. Caller-supplied Type objects and collaborators remain
  trusted, not deeply validated/frozen.
- Compatible values retain scalar/converter/collection/object dispatch. Wrong values fail assignability;
  null cannot represent a nonnullable value root. These checks still occur AFTER options freeze/writer
  start, before payload converter/member callbacks—not a new pre-output or rollback guarantee. String
  output is privately owned and not returned on failure. Nullable boxing, converter-supported derived
  values, assignable interface collections and assignable derived read-factory results remain valid;
  ordinary derived/base or Model/object-root writes do not silently truncate/promote types.
- **Compiler migration:** the original `Serialize(model, options, wrong)` where wrong is
  XmlTypeInfo<string> formerly failed generic inference; it now selects the non-generic method and
  rejects the Model at runtime. The exact original row/input/ID is preserved with symbol/emit assertions
  and a runtime counterpart. Use `Serialize<Model>(model, options, wrong)` when a compile-time requested
  type relationship is intended; that still fails compilation. Typed metadata/model pairs still select
  the generic routes; boxed values/base definitions can select the runtime route. No blanket source/
  overload/ABI compatibility claim. Prior typed-read null/default ambiguities remain.

Checkpoint43 / [evidence](evidence/untyped-root-string-summary.json): first551focused/2265full UNFILTERED
passes, separate clean Release build, benchmark verify-only0/no timings. All2217parent IDs retained+48,
0retired:25runtime/23driver,45old sources44byte-identical, one exact assertion migration/insertion, new
fixture=>46. Generated consumers execute both source orders with3actual owners/3definitions;14 symbol
probes are CompileOnly, six expected negatives and one actual unsafe function-pointer consumer are
separate expectations. New root guards/payload compatibility/recursion/factories/native policy controls/
converter reentry+nil+consumption/32parallel cached-success-and-failure profiles are tested; no arbitrary
collaborator safety or forced-contention claim. Worker fixture defects were caught before execution and
retained as an unexecuted archive; no failed .NET gate is hidden or invented.

Actual pinned167reference hashes/FrameworkList:32expressions x real parent/candidate=64compilations,
33success/31deliberate negatives,0csc warnings. Parent-compiled consumer executes all22prior routes on
candidate/.NET10.0.8;199refpack files archived. Finite evidence, not package/other-host/trim/AOT approval.
Complete candidate corpus bytes/114/E13/standalone profile/1086NotAssessed unchanged. Untyped I/O was
still open at checkpoint43; checkpoint44 below now adds the four byte/stream/span routes. Ref-reader/
owner-bound/copy/query/chain/member dependencies/handlers/DOM/schema/adapters stay separate gates;
A12 upload and A13–A15 host/async/lease/DI/package/metadata factory HOLDs are not resolved.

## Non-generic metadata byte/stream/span routes (#3 / #6, A7-T I/O follow-on)

```csharp
XmlTypeInfo definition = context.Entry;
byte[] bytes = XmlSerializer.SerializeToUtf8Bytes(value, options, definition);
XmlSerializer.Serialize(outputStream, value, options, definition);
object? fromStream = XmlSerializer.Deserialize(inputStream, options, definition);
object? fromSpan = XmlSerializer.Deserialize(bytes.AsSpan(), options, definition);
```

Four NON-GENERIC synchronous routes now extend the metadata.Type string pair. All arguments required,
metadata LAST/actual non-null options, same conservative RUC/RDC. Root Type is metadata.Type, not the
value's static object type or runtime rediscovery. At checkpoint44, all24 previous methods and
MetadataRootType through EOF stayed unchanged; checkpoint45 below later changes boundary validation
only. No second engine, root cache insertion, owner association, graph preflight or new transport/profile
semantics.

- Stream guards run stream/typeInfo/options, existing root guard, then preparation/resources/payload.
  Byte/span wrappers guard typeInfo/options/root before owned allocation/copy, then delegate to the new
  stream method, intentionally repeating root validation. Ordinary runtime Type metadata is stable;
  custom Type implementations and collaborators stay trusted. There is no validation-once guarantee.
- UTF8/no-BOM output writer completes/disposes before owned byte extraction. Borrowed streams stay open,
  including faults; failures may freeze options, consume input, emit partial output or retain user
  effects. Native read exceptions may wrap transport errors. No rollback, async/cancellation, deep
  collaborator synchronization or transport exception-identity guarantee.
- Both stream/span input retain native XML BOM/declaration decoding, including UTF16 and Latin1 despite
  `utf8Xml` naming. Span input COPIES into an owned MemoryStream; not zero-copy, UTF8-only, total-memory
  or byte-budget admission. Existing native character quotas/bootstrap behavior/DTD opt-in/external
  denial remain. Root validation protects these six new non-generic metadata routes collectively.
  At checkpoint44 older runtime-Type/options routes were unchanged; checkpoint45 below adds their
  preparation-boundary guard. Metadata constructors remain unchanged.
- **Two source migrations:** implicit wrong-typed metadata writes to SerializeToUtf8Bytes and stream
  Serialize now select non-generic methods and fail value compatibility at runtime, not compilation.
  Original expressions/theory IDs are preserved with symbol/emit assertions and executed counterparts;
  explicit `<Model>` mismatches still fail compilation. Adding non-generic Stream/span reads also makes
  previous `Deserialize(null/default, options, baseInfo)` and named `xml:null` ambiguous (CS0121). Cast
  the intended source; named xml alone is not sufficient. The old string guard adds only `(string)` to
  its null input, preserving identity/ANE xml. Existing generic null-input ambiguities remain.

Checkpoint44 / [evidence](evidence/untyped-root-io-summary.json): FIRST613focused/2327full UNFILTERED
passes, separate Release build0warnings/errors, benchmark verify-only0/Trials=[]/no timings. All2265
parent IDs retained+62/0retired:38runtime/24driver,46old sources44byte-identical/two exact migrations,
new fixture=>47. Generated consumers execute both source orders x3owners x3definitions x4routes, root
self through direct/list/dict and converter offsets/origin hook0.12symbol probes are CompileOnly, six
expected negatives, three ambiguity rows and one actual unsafe function-pointer I/O consumer are
separate expectations. Shared-options parallel loops are not forced contention/collaborator proof.

Pinned167DLL/FrameworkList evidence:33expressions x actual parent/candidate=66compilations,31successes/
35expected negatives,0csc warnings; three old untyped null/default reads become CS0121, two wrong writes
become runtime-bound. Parent-compiled consumer runs all24prior routes against candidate/.NET10.0.8;
202refpack files archived. Finite source/binary checks, not full ABI/package/host/AOT. Original114/complete
corpus bytes/E13/profile/provenance/1086NotAssessed unchanged. One initial GitHub GraphQL504 was retained
as failed observation, followed by complete successful REST reads; no stale data credited. Ref-reader,
owner-bound/copy/query/chain/richer definitions/handlers/DOM/schema/async/token/adapter/package gates and
A12 upload/A13–A15 server admission HOLDs remain.

## Runtime-Type root validation (#6, A7-T1)

The four existing runtime-Type string options/context routes now use the same representable-root guard
as the six non-generic metadata routes. No public signature or annotation changes.

```csharp
// The cast selects object/Type serialization, not Stream<T>(Stream, T, owner).
XmlSerializer.Serialize((object?)null, typeof(List<>), options); // NotSupportedException
XmlSerializer.Deserialize("<malformed", typeof(List<>), context); // rejects Type before context.Options
```

After the existing null guards, void/by-ref/pointer/byref-like/function-pointer/open-generic roots
reject with the existing metadata-root NotSupportedException text BEFORE preparation/freezing, context
defaults factory/binding, resolver/collection-cache/native-reader work. Null/nil/malformed input cannot
bypass it. Context-null still wins over a non-null unsupported Type; xml-null remains first on reads.
Generic string wrappers already delegate through these routes with their declared typeof(T).

This is ROOT validation, not recursive contract/member inspection or a metadata-constructor restriction.
Representable object/interface/abstract/nonpublic/nullable/collection roots retain their existing manual
metadata/converter capabilities; assignment/polymorphism/value-null checks stay in payload dispatch.
No owner guessing/cache repair/extra engine or rollback of caller effects. Context delegation and owned
metadata I/O wrappers can revalidate; custom Type implementations remain trusted, not sandboxed/frozen.

Checkpoint45 / [evidence](evidence/root-type-validation-summary.json): first490focused/2370full UNFILTERED,
separate Release build0warnings/errors and verify-only0/Trials=[]; 43newcases, all2327oldIDs retained,
0retired, complete corpus/114/E13/profile unchanged. Initial fixture review missed literal-null writes
binding Stream<T>; TEN CS8625 IDE errors stopped execution. Three unexecuted inputs retained, object?
casts and six selected-symbol assertions per generated consumer corrected it; fresh diagnostics clear.
No failed .NET epoch. Null/default read and wrong-metadata source migrations from checkpoints41-44 remain.

Actual167pinned refs/FrameworkList/four successful csc compiles: two28route consumers without warnings,
two deliberate literal-null probes with2CS8625 warnings each. Parent-compiled consumer runs all28routes
on both actual assemblies; seven invalid categories x4legacy operations change parent20acceptances/
28prepared owners to candidate28exact root errors/0preparation. Configured-resolver/lazy-context finite
observations are not all-source/ABI/package/other-host/trim/AOT proof; this adds no async/token/adapter or
callback support. Latest A16-K/K2/I remain source/architecture coordination, not implementation admission.

## Property-only output ordering (#6 / #3, A8-P047/P048)

```csharp
[XmlPropertyOrder(-10)]
public string First { get; set; } = "";
```

XmlPropertyOrderAttribute has one int constructor and getter-only Order. All signed values are valid;
omitted order is0. PROPERTY-only usage is intentional: fields and mutable metadata setters remain
deferred, not accepted-but-ignored. Existing reflection and generator admission rules still apply.

Checkpoint46 initially sorted producer definitions and preserved manual sequences without changing
member metadata. Checkpoint47 below supersedes that implementation boundary: producers supply immutable
Order values; XmlTypeInfo sorts its owned snapshot. Equal keys retain definition-list order. Legacy manual
definitions default to0 and keep their sequence; explicit nonzero metadata can reorder that sequence.
This is not an owner-dependent setting or an engine scan of CLR annotations. Converter paths stay opaque;
no serializer API change.

The existing writer always writes attributes before content, regardless of numeric order. Within each
phase the sorted sequence controls wire/getter order; ordinary getters execute once. Opted-in order can
change which getter/required failure happens first. Cross-member validation errors on annotated invalid
contracts may also change precedence. No rollback, input-order enforcement, XSD sequence, canonical XML
or signature stability. Any-order expanded-name reads, security/quotas/required/nil rules stay in place.

Effective inherited order uses the existing lookup: nearest override annotation wins INCLUDING0, then
base fallback. Hidden new properties and implemented interfaces do not import markers. This does not
redesign older hidden/indexer admission differences between reflection/Roslyn. Sort only emitted members:
transitive model discovery, metadata-property names and reserved-member/validation behavior stay intact.

Checkpoint46 / [evidence](evidence/property-order-summary.json): FIRST419focused/2400full UNFILTERED
passes, separate Release build0warnings/errors and benchmark verify-only0/Trials=[];30newcases,
all2370parentIDs retained/0retired. Both generated source orders, two contexts/three actual owners,
phase/getter traces, manual authority, inherited0 and reached Graph child contracts checked. Review
caught missing Graph wire coverage and loose-consumer default-value false positives BEFORE those
executions; unexecuted inputs retained. Five fresh file diagnostics0errors/warnings before first .NET.

Pinned167ref/FrameworkList evidence:15externalcsc compiles (4success/11intentionalnegatives/0warnings),
parent-compiled28route consumer on both real Core assemblies. Separate12generator emit/run rows use
checkpoint46 Core with its prior/current generator DLLs: four plain/zero source/hint/wire comparisons byte-equal;
two ordered outputs change C,B,A to B,A,C without model-discovery reorder. These finite checks and ALC
unload requests are not full ABI/package/host/trim/AOT/unload proof or fresh performance evidence.
Full corpus/114/E13/profile/1086NotAssessed unchanged. A17-H/K/index are architecture-only coordination;
async body-binding/owner/outcome/lease/registration/host/RDG and earlier HOLDs remain separate.

## Immutable member output order (#6 / #3, A7-P111/P2)

XmlPropertyInfo now has getter-only int Order and a new eight-REQUIRED-argument constructor:
`(name, propertyType, get, set, kind, namespaceUri, isRequired, order)`. The original seven-parameter
constructor, optional defaults, nullability and validation body remain unchanged; it yields Order0.
The new overload delegates to it, then stores any signed int. This is the mapped immutable-definition
adaptation, not upstream's mutable setter/owner-bound contract. Fields remain deferred.

XmlTypeInfo uses stable OrderBy into owned storage BEFORE validation/index construction. Null member
keys sort as0 then encounter the existing ArgumentException guard, not NullReferenceException. Lookup,
TextIndex, duplicate/scalar/text/mixed-content validation use that same sorted array. Caller storage is
not sorted in place; equal-order member identities and delegate references survive. Trusted source
enumeration and its failures are not sandboxed. Legacy equal-zero null/duplicate precedence is retained;
nonzero order can change first cross-member failure. No model getter is called to sort metadata.

Reflection now supplies captured order instead of sorting tuples; generated definitions retain discovery
order and emit an invariant signed literal (INCLUDING0) as argument8. Existing override0/admission rules
are unchanged. Reflection's order-attribute read now precedes member-constructor validation; exact
attribute-introspection exception timing is not promised. No writer/reader/options/collection/attribute
implementation change: attributes still precede content, getters execute once per phase, arbitrary-order
expanded-name input remains valid. Manual/replacement definitions now supply actual Order; their sequence
is the tie-breaker, not authority over nonzero keys. No CLR inspection of manual replacements or converter
suppression. No rollback, input-sequence/XSD/C14N/signature or universal reflection/generated parity claim.

Checkpoint47 / [evidence](evidence/member-order-summary.json): FIRST601focused/2440full UNFILTERED
passes, separate Release build0warnings/errors, benchmark verify-only0/Trials=[] (no timing).40newcases,
all2400parentIDs retained/0retired. Initial fixture reviews missed two Record-shadowing CS0117 errors;
fresh diagnostics stopped execution BEFORE .NET. Five unexecuted inputs retained; only two calls were
qualified Xunit.Record.Exception. Narrow review and five fresh corrected diagnostics0errors/warnings
preceded first .NET. A codemode parse failure made no tool calls; a Python helper parse failure made no
file writes/.NET calls. Both recovered; neither was a product failure. Independent design/production/security/concurrency/fixture/external/integrated reviews apply
only to their source/stored-evidence scopes, not witnessed execution or authentication.

ActualSDK10.0.300/167pinned refs:10csc compiles,5success/5intentionalnegatives/0warnings. New API absent on
parent, immutable setter/wrong-order misuse rejects. Parent-compiled28route consumer and legacy4arity
consumer execute on both actual Core DLLs. Generator driver:18successful emit/run rows across P/P,P/C,C/C
(generator/Core);6C/P intentional compiler-negative rows require CS1729+failed emit, no fallback. Six
parent-generator/parent-Core compiled DLLs also execute on both Core versions (12binary runs). All six
profile/source-order comparisons retain wire/hints; old generator source is byte-equal across Core, NEW
source intentionally changes in ALL profiles because of argument8 and emission order. New generator
requires matching Core. These are finite checks, not general ABI/package/host/trim/AOT/unload acceptance.
Runtime sorting adds generated-contract construction cost versus checkpoint46's generator-side sort;
Lazy publication is not a speedup or allocation gate. Full corpus/114/E13/profile/1086NotAssessed and
A12–A17 HOLDs remain unchanged. Complete late thread refresh had no body/comment architecture delta.

## Declared unmapped attribute discovery (#6 / #3, A8-P054/P055/A4)

Sealed `XmlUnmappedMemberHandlingAttribute(XmlUnmappedMemberHandling unmappedMemberHandling)`
has one required root-namespace enum argument and getter-only property. Class-only, single-use,
Inherited=false; constructor rejects undefined values with ArgumentOutOfRangeException(unmappedMemberHandling).
This is an XML ordinary-class profile, not upstream struct/all-host parity.

Reflection requests only the actual attribute type with inherit:false, after existing property/callback
discovery, into checkpoint51's existing metadata constructor. Invalid attribute construction may have
reflection wrappers; no wrapper/earlier-discovery timing guarantee. Generator resolves the actual attribute
from the context base's Core assembly and compares symbols, using only the model's declared attributes.
No base/interface policy or same-fullname lookalike. Invalid enum constants/reachable unsupported annotated
contracts produce STXG002; ordinary compiler errors remain. No-attribute definitions retain old4 arguments,
callback-only definitions old8, and attributed definitions use existing9 with all four callback/null slots.
New annotations require the current generator; old emitted definitions do not rediscover CLR attributes.

Metadata remains authoritative: legacy/manual replacements default null, modifiers may clear/replace the
policy, other contracts select their own policy/options, and no parent cascade or cache insertion occurs.
Engine/options/metadata/collection code is unchanged. Nil/scalar/collection/structural hosts retain GLOBAL
options; Entry nil rejection and exactly-one-Value grammar remain unconditional. Importantly, annotated
collections reject on direct reflection metadata requests or generated registered-model discovery, but
normal collection/converter strategy selection does not force object metadata and can execute despite
the annotation. Unselected invalid annotations are not eagerly constructed. Explicit selected
policy/converter conflicts keep checkpoint51's guards, including nil/null; normal write callbacks remain.

Checkpoint52 / [evidence](evidence/unmapped-attribute-summary.json): corrected825focused/2664full UNFILTERED
corpus-opt-in pass;2617retained+47 (32runtime/15driver),0retired. All54 prior test sources except the exact
Gen insertion remain byte-identical, now55 sources. Runtime12methods=3Facts+29rows/nineTheories;
Gen5methods=15cases/27driver calls, not extra xUnit cases. Both source orders/two contexts/three owners,
14 selected real constructor symbols (4old4/2old8/8new9), nondefault setters, exact callback/setter/getter
traces, immutable replacements/cache isolation, actual-Core vs lookalike identity, declared-only/inert-base,
collection-bypass boundary, nil/global hosts, converters and skipped-subtree security.

Retained pre-execution fixture mistakes: two field-only XmlIgnore applications removed; independent
callback-order gap strengthened; fresh xUnit2031 stopped before.NET and predicate overload fixed.
First focused823pass/2fail retained: original negative enum-cast source spellings/values/test IDs now
assert observed CS0075+CS0534; separate parenthesized legal constants prove STXG002 without CS0075.
First external script stopped on actual parent CS0616 (short attribute binds existing enum), not planned
CS0246; exact API input unchanged and fresh output directory used after expected-ID correction.
An unavailable earlier production-review result receives no credit; actual independent production/API/
security/concurrency review was recaptured CLEAR and unchanged gate bytes independently reconciled.

Separate Release build0warnings/errors; benchmark verify-only0/Trials=[]/no timing. Final11actual pinned-ref
csc invocations=6success/5intentional negatives/0warnings.21externalprocesses TOTAL INCLUDING12saved47
generated-DLL runs and4matrix drivers containing24internal runtime-TPA emit/run rows, not24extra processes
or pinned-ref compiles. Parent-compiled28-route/legacy metadata consumers run both actual Cores; both
options owners stay mutable across28invalid-root observations/Core with zero preparation effects.
No-attribute PP/PC/CP/CC matrix preserves source bytes/hints/exact wires in six profiles/orders; this does
NOT admit new attributes with old generators. Saved binaries copied after archive verification, not regenerated.

Full corpus bytes/1440CandidateDtd/original114threepasses/E13three mismatches/profile and1086NotAssessed
unchanged. Complete late REST saved A22; H/K/index fully read, P/G/D saved but not all fully read.
Native OpenAPI seams, JSON-derived schema prerequisites, actual XML owner/direction, versioned projection,
dependency/host/compiler/trim/AOT and all earlier transport/provenance/async/startup/rewrite HOLDs persist.
No adapter, documentation projection, owner migration, source/ABI/performance/conformance approval.

## Immutable object-binding unmapped policy (#6 / #3, A7-P153/T1/P4)

Getter-only nullable `XmlTypeInfo.UnmappedMemberHandling` uses the EXISTING root-namespace enum:
Skip=0, Disallow=1, null inherits the ACTUAL options. New base10/typed9 constructors append
`XmlUnmappedMemberHandling? unmappedMemberHandling` after the four existing actions; ALL arguments
required. They delegate through old base9/base5 validation and snapshotting; the exact old base5/9 and
typed4/8 signatures/defaults/NRT/bodies remain unchanged and leave the new property null. All four actions
retain identity. Invalid defined-value checks throw ArgumentOutOfRangeException(unmappedMemberHandling);
legacy argument/member/callback failures still precede the new validation.

This is the first ORDINARY-OBJECT BINDING profile, not whole-type/all-host parity. Non-null policy requires
a class that is neither built-in scalar nor IEnumerable, otherwise NotSupportedException:
`Unmapped-member handling requires a non-scalar, non-enumerable class contract.`
Null preserves legacy kind admission. Nonpublic/manual and abstract compatible read factories remain
supported. Reflection/generator/attributes/options/collection sources do not change; existing producers
leave it null. No source attribute/discovery, mutable setter, owner field, member-level condition,
extension capture, second engine or whole-graph preflight is delivered.

Only the selected ReadObject's unknown ordinary attributes/elements use definition ?? options. Other
contracts choose their OWN definition/options, never the parent's override; exact-Type supplied metadata
still follows self/direct/foreign/list/dictionary recursion without insertion into the normal options
cache. Parser names remain ordinal expanded names. Known duplicates, required presence, unexpected object
text, XML namespace/protocol rules, skipped-subtree syntax/DTD/external denial/depth/shared character
budgets and native final-document validation remain authoritative. Skip is not conversion/DTD permission.

**Nil/scalar/collection/structural hosts retain GLOBAL options**, including unknown collection children
and dictionary Entry attributes. Entry still rejects xsi:nil and requires exactly one Value child regardless
of policy. True nil returns before ordinary object
binding/factory/hooks/child metadata: even a metadata-known ordinary attribute on nil is NOT bound or
consumed, so its admission uses global host policy. No forced nested-nil metadata resolution to discover
an override. This boundary is explicit, not a claim that the metadata flag controls every host or that
A8's future per-type attribute is complete. Overrides must not become silent options/policy relaxation.

Both shared root routines reject EXPLICIT non-null override plus an actual selected opaque converter,
including nil reads/null writes, before payload effects:
`Unmapped-member handling cannot be combined with an opaque converter.`
Callback-bearing roots retain their older callback-conflict error first. Options/native resources may
already prepare; trusted uncached converter Type getters may run. Default converter-first selection does
not query unselected object metadata merely to discover a policy. No converter suppression/cache
contamination/retry/rollback/exception-identity-at-disposal guarantee. The read policy does not suppress
normal write callbacks; object-local callback timing remains checkpoints49/50's.

Checkpoint51 / [evidence](evidence/unmapped-metadata-summary.json): FIRST778focused/2617full UNFILTERED
corpus-opt-in pass;2569retained+48 (46runtime/2driver),0retired. Separate Release build0warnings/errors,
verify-only0/Trials=[]/no timing. Seven Facts+39rows/eight Theories across15runtime methods; both Gen source
orders, two contexts/three owner paths, actual default4/callback8 constructor symbols and immutable9arg
replacement binding/nondefault values/callback preservation/cache isolation. Two LifecycleTests inventory
expectations add the new arities; removing exact Gen insertion restores its parent.

Workers' incorrect unexecuted fixtures retained, then coordinator rewrote before execution: omitted old
constructors, enum-first precedence, mutable options/metadata, incorrect child/nil/write-callback rules
and wrong generated ctor assertion were NOT credited. Independent production and rewritten-fixture
reviews CLEAR. Fresh IDE caught THREE CS8620 in nullable test-write inference after fixture review;
STOP before .NET, six inputs archived, three calls use existing explicit<Model>(value!) pattern with
same null inputs/routes; correction reviewed. External review added both-owner mutable-options proof.
Five fresh corrected project-file diagnostics0errors/warnings before first .NET. No failed .NET epoch.

Actual SDK10.0.300/167pins/FrameworkList:10csc=5success/5intentionalnegative/0warnings;17external processes
TOTAL includes12 archive-verified saved47-generated-DLL runs (six inputs, both actual Core versions), not
17+12. Parent-compiled28route/legacy5/9/typed4/8 API consumers run on both actual Core; all28invalid-root
observations each retain both owners mutable and zero hooks/resolver/factory effects. New API checks exact
constructor types/defaults/read-only nullable policy, four delegate identities and factory/get/set once.
The legacy external consumer narrowly adapts exact constructor INVENTORY counts2->3 when the additive
property exists; no old constructor signature/default or binary call changes. Finite compatibility only,
not blanket ABI/package/host/trim/AOT/forced unloading. Runtime nullable-fallback/guard work is not a
speedup or performance acceptance.

Complete late refresh saved A21; full H/K/index read. Native error handlers/suppression/results/metrics
do not prove XML provenance/body delivery/redaction; native clear/reroute/developer UI is not rollback or
an admitted XML host model. Actual-owner/protocol/provenance/async/lease/startup/rewriting/version/AOT HOLDs
remain separate. Documentation XML/OpenAPI source cohorts are not payload XML parity. M23 correction,
full corpus/114pass/E13three mismatches/profile/1086NotAssessed unchanged. Raw evidence local/ignored;
no push/body edits/closure/host execution/spending. Whole goal remains open.

## Object lifecycle interface discovery (#6 / #3, A8-C1)

Four public IXmlOnSerializing/IXmlOnSerialized/IXmlOnDeserializing/IXmlOnDeserialized interfaces expose
matching parameterless void methods. Reflection and generation discover them ONLY for supported ordinary
class metadata, assigning checkpoint49's immutable actions. At checkpoint50, engine, metadata constructors,
options and collection-shape code were byte-identical49; checkpoint51 separately extends metadata/read policy. No runtime interface rediscovery or duplicate interface-plus-
delegate/base/derived invocation. One interface cast follows CLR inherited/virtual/explicit/reimplemented
dispatch; public same-named methods without the real interface do nothing.

Reflection uses actual Type assignability; generation resolves the real interface from the context base's
Core assembly and uses SymbolEqualityComparer, NOT full-name matching. A source-owned same-fullname
lookalike must not map; its intentional CS0436 warning is asserted, not suppressed (test collision with
this project's interface, not a framework shadow to obtain green behavior). Generated metadata emits
the existing eight-required-argument constructor only when a slot maps; absent slots are null. No mapped
interface retains the exact four-argument expression/hint for unchanged inputs. Existing custom-enumerable
root validation is not tightened: scalar/enumerable discovery is disabled, including unsupported generic
and nongeneric enumerables. Default structs remain rejected. Collection/dictionary/struct hooks require
later admission, not claimed incompatible with upstream's broader collection behavior.

Metadata is the authority: old base5/typed4 replacements disable discovery; caller-supplied actions run
alone, never automatically composed with an interface method. Default converter-first paths perform no
metadata discovery; explicit discovered callback-bearing root metadata plus converter still rejects even
null/nil through49's guard. No source inspection of replacements, owner/cache insertion, graph preflight,
retry/rollback/global lock or new handler. Object-local timing, trusted closure/model synchronization,
partial effects and no flush/document-completion guarantees remain49's. Bounded scalar public reentry and
parallel isolated instances do not prove arbitrary collaborator/callback-cycle safety or performance.

Checkpoint50 / [evidence](evidence/interface-callback-summary.json):730focused/2569full UNFILTERED corpus-
opt-in pass;2523retained+46 (41runtime/5driver),0retired. Separate Release build0warnings/errors, verify-
only0/Trials=[]/no timing. Original first focused729pass/1fail retained: struct correctly gets STXG002/no
output, ordinary concrete context also gets CS0534; only incorrect no-errors assertion changed to require
that exact single error, with source/inputID unchanged. Production unchanged through this correction.

Independent review caught warning-helper contradiction and weak converter-read proof before execution;
three original inputs retained. Helper strict by default; ONLY two collision rows accept exactly one
asserted CS0436, all unexpected warnings/errors still fail. Converter result trace/receiver prove no read
hooks. Fresh IDE gate then stopped on TWO errors for a new test context; four inputs preserved, no .NET.
Reuse existing generated TestContext via two extra partial registrations and public GetTypeInfo, not a
stub/fallback/handwritten metadata. No cache-root-cause claim. Five fresh corrected checks clear before
first .NET; another five clear after the assertion fix. Existing Models.cs unchanged.

Runtime41cases across12methods (2Facts+39rows/10Theories), real reflection/generated owners and transports,
single-slot/CLR dispatch, factory/receiver/nondefault binding, legacy/custom replacement authority, nil/
converter boundaries, OCE/IO identity, required presence, direct/list/dictionary children, reentry and
32parallel operations per owner. Driver five cases cover both source orders, two contexts/three owners,
24selected producer constructors (18extended8/sixlegacy4), namespace boundaries, slot parity and the exact
real-Core-vs-lookalike distinction; struct negative retains normal compiler rejection.

Actual SDK10.0.300/167pins:11csc=6success/5intentionalnegative/0warnings;21external PROCESS runs TOTAL
(includes12saved47generated-DLL runs and four matrix-driver processes). Matrix contains24 internal emit/run
rows across PP/PC/CP/CC, six identical no-interface profile/order source/hint/wire comparisons per pairing;
not24 extra processes or xUnit cases. Six older DLLs are archive-verified/copied unchanged, not regenerated.
Parent-compiled28route and49metadata API consumers run on both actual Core assemblies; new interface API/
replacement binding and misuse checks pass. Static external review corrected two qualified-name expected
CS0246 IDs to CS0234 BEFORE that compiler script ran; original script retained. Finite compatibility only,
not blanket ABI/package/host/trim/AOT/forced unload. No new performance measurement.

Late complete refresh read A20-H/K/index in full: MVC error/status-page/ProblemDetails/OpenAPI/public-bridge/
provenance/rewrite/trueasync/lease/startup/version/AOT HOLDs remain separate, no host API approved. A20's
attributed49 phrase17runs+12 does NOT increase49's count:17TOTAL included12saved runs;50has21TOTAL as above.
M23/corpus/original114pass/E13mismatch/profile/1086NotAssessed unchanged. Raw evidence local/ignored;
no push/bodyedit/closure/workflow/package/deployment/publication/spending. Entire goal remains open.

## Immutable object lifecycle metadata (#6 / #3, A7-P139–P142/T3)

XmlTypeInfo adds getter-only nullable Action<object> OnSerializing, OnSerialized, OnDeserializing and
OnDeserialized. NEW base nine-REQUIRED-argument constructor:
`(type, rootName, createObject, properties, namespaceUri, onSerializing, onSerialized, onDeserializing, onDeserialized)`.
NEW typed eight-REQUIRED-argument constructor omits Type and uses Func<T>. Exact old base5/typed4
signatures/defaults/nullability/bodies remain; they leave all slots null. Delegates are retained by identity.
New base construction delegates through old validation/snapshotting first; new typed construction forwards
to the new base overload. No mutable setter, owner field, second engine or graph preflight.

Initial non-null callback profile is a class that is neither Scalar.IsSupported nor IEnumerable. Every
other kind throws NotSupportedException: `Lifecycle callbacks require a non-scalar, non-enumerable class contract.`
All-null new constructors retain legacy admission. Nonpublic/manual and abstract class read factories
remain usable; factory compatibility and exact-runtime-type write checks remain authoritative. Structs,
interface-typed and collection callbacks remain deferred, not silently stored/no-op. At checkpoint49,
interface APIs/discovery were NOT implemented: producers remained default-null. Checkpoint50 below adds
ordinary-class interface discovery into these same slots. Explicit definitions and immutable modifier
replacements remain authoritative; legacy constructors do not discover interfaces.

Explicit callback-bearing root metadata combined with the ACTUAL options' opaque converter rejects in
both shared root routines, including null/nil, before payload converter/factory/member/callback execution:
`Lifecycle callbacks cannot be combined with an opaque converter.` Options/native resources can already
be prepared. Converter Type getters are trusted and uncached; no zero-collaborator-effect promise. Ordinary
converter-first paths do not force metadata discovery: definitions behind unselected object strategies
are not combined contracts. No converter suppression, owner inference, foreign cache insertion or retry.

OnSerializing runs once per reached compatible ordinary object before getters; its changes affect the
subsequent single member getter/predicate sequence. OnSerialized follows BOTH successful attribute/content
loops, BEFORE host end-tag/flush/disposal/document completion. OnDeserializing follows one non-null,
compatible factory result before assignments. OnDeserialized follows text assignment and required checks.
Native ReadStartElement/ReadEndElement can prefetch a failure before it; later EOF/trailing checks can fail
after it. Nil has no instance hooks. Failed construction/access/assignment/required validation does not
run after-hooks; none is in finally. No retry, rollback, callback-result cache, captured-state deep-freeze,
global callback lock, same-writer/cross-callback-cycle or disposal-time exception-identity guarantee.
Public bounded reentry and isolated parallel operations do not prove arbitrary collaborator safety.

Checkpoint49 / [evidence](evidence/lifecycle-summary.json): FIRST684focused/2523full UNFILTERED corpus-
opt-in pass, separate Release build0warnings/errors, verify-only0/Trials=[]/no timing. All2481parentIDs
retained+42 (40runtime/2driver),0retired;51old test sources50byte-identical, exact Gen insertion removal
restores parent. Four fresh project-file diagnostics inspected0errors/warnings before .NET. Independent
fixture review caught an internal-only API call before execution; retained original, public negative-cache
probes corrected/re-reviewed. Four external fixture weaknesses were strengthened before compilation;
originals retained. No failed .NET epoch. Runtime covers all12explicit routes, class-kind/null/converter
boundaries, member/predicate/factory/text/fault ordering, self/foreign/list/dictionary propagation, private/
abstract factories, native prefetch/trailing/flush boundaries, modifier isolation and32parallel operations.
Generator driver uses both source orders/two contexts/three actual owner paths and typed/base replacements;
default producer slots remain null, real nondefault bound values/receivers and normal-cache isolation checked.
Actual167pinned-ref/SDK10 checks:10csc=5success/5intentionalnegative/0warnings,17external runs. Parent-compiled
28route and old5/4constructor consumers run on both actual Core assemblies; new API checks all signatures/
delegates/once-only factory/binding. Six saved checkpoint47 generated DLLs execute both hosts unchanged
(12binary runs), not regenerated. Finite evidence, not blanket ABI/package/host/trim/AOT/performance proof.

Complete late refresh read A19-H/K/index in full: MVC formatter/probe purity, native IResult dispatch and
actual owner/metadata.Type authority remain separate architecture; core hooks do not admit host callbacks,
formatter APIs, provenance/leases/trueasync/startup/package/AOT closure. M23/E13/profile/corpus/1086NotAssessed
and earlier A12–A18 HOLDs persist. Overall goal remains open; no push/body edits/closure/host execution.

## Immutable member write predicates (#6 / #3, A7-P114/P2)

XmlPropertyInfo adds getter-only `Func<object, object?, bool>? ShouldSerialize` and a new nine-REQUIRED-
argument constructor `(name, propertyType, get, set, kind, namespaceUri, isRequired, order, shouldSerialize)`.
The old seven/eight constructors, defaults/nullability/validation bodies remain unchanged and leave it
null. New construction delegates through both; explicit null is valid. No mutable setter, new source
attribute, ShouldSerializeFoo convention, owner/option property, field or nullable-getter admission.
Reflection and generation still emit eight arguments; their default predicates remain null. Immutable
WithAddedModifier and explicit operation-local metadata can supply replacement definitions carrying it.

For each reached ordinary object member: existing getter ONCE, then optional predicate ONCE with the
same containing object/captured value, then existing null/ignore/write rules when true or absent. False
omits optional attributes/elements/text. False required ALWAYS throws XmlException:
`Required member '{name}' cannot be suppressed by ShouldSerialize.` This happens before existing null/
nil/IgnoreNullValues handling, even when nil would otherwise be legal. No required presence disappears
silently. Predicate decisions never affect reads: setters, required/duplicate/unmapped/DTD/EOF validation
remain authoritative. Order and attribute-before-content phases remain unchanged. Failed getters prevent
their predicate; false still requires the getter. No retry/refetch or predicate-result cache.

Current-contract metadata validation still precedes member access; this is NOT whole-graph preflight.
False optional can avoid an unreached element dependency, converter, cycle/depth check or null-text
write failure; it cannot legalize malformed attribute/text/mixed metadata. Root nil/scalar/collection/
converter dispatch stays opaque. A callback can replace a property without changing its already captured
value; referenced mutable values are NOT deep-frozen. Closures/callbacks are trusted and need caller
synchronization. Bounded new public-operation reentry is exercised, not same-writer/resolver/modifier
cycle support. Options/output/user effects may be partial; no rollback, writer/transport-disposal exception
identity, model thread-safety, performance or global-cycle guarantee. Member predicates are not HTTP
endpoint filters, host admission or generated-graph closure.

Checkpoint48 / [evidence](evidence/should-serialize-summary.json): FIRST642focused/2481full UNFILTERED
passes, separate Release build0warnings/errors, benchmark verify-only0/Trials=[]/no timing.41newcases
(39runtime/2driver), all2440parentIDs retained/0retired. One prior constructor-count assertion2->3 changed,
preserving its five signed-order rows; removing exact Gen insertion restores its parent. External review
found weak owner identity and missing stored MaxValue assertions BEFORE execution; two original inputs
archived, corrected and narrowly re-reviewed. Five fresh project-file diagnostics0errors/warnings before
first .NET. No failed .NET epoch; one codemode quoting parse error made no tool calls and was recovered.

ActualSDK10.0.300/167pinned references/FrameworkList:10csc compiles,5success/5intentionalnegative/0warnings;
17external process runs. Parent-compiled28route and eight-argument order consumers execute both actual
Core versions;28invalid-root observations each unchanged. New API consumer checks exact owner/value,
omission, read binding and required rejection. Six actual checkpoint47 compiled generated DLLs (verified
against its saved archive, NOT regenerated) execute on both versions (12binary runs). Generated producer
source remains unchanged. Finite source/binary checks, not full ABI/package/host/trim/AOT/unload acceptance.
Complete939name/7755stream reports/original114 unchanged; E13 STILL has expected-accept/actual-reject
undefined ent2 at7:6 in all3buffers, not an acceptance pass.1086declared inventory rows remainNotAssessed.
Late A18-H/K/index read in full: native RDG/default JSON startup/filter/owner/async/lease/registration/
actual-host/package/AOT HOLDs are separate source-architecture work, not approval of core or host APIs.

## Lazy context defaults factory (#3, A5-P S1 runtime slice)

The independently reviewed optional hook is an XML-specific **factory method**, not upstream's
protected abstract GeneratedSerializerOptions prototype property:

```csharp
protected override XmlSerializerOptions? CreateGeneratedOptions() =>
    new XmlSerializerOptions { WriteIndented = true };
```

- The base protected virtual nullable method returns null by default. Existing contexts need no new
  override. Without an override, zero/null construction still uses General defaults. A manual override
  is a separate explicit opt-in when no generated runtime-settings override is needed. At checkpoint39
  the generator emitted no overrides; checkpoint40 below now emits the seven explicit runtime settings,
  not presets. A manual factory and explicit runtime settings conflict rather than silently merging.
- On first Options access without non-null supplied options, the factory may return null (General) or
  fresh mutable options with no resolver. The exact returned instance is bound to this context and
  frozen, **not cloned, overlaid or treated as a shared prototype**. Read-only/resolver-bearing returns
  reject before binding mutation; their validation failure is cached. Sequential sharing rejects after
  the first binding; concurrent configuration/binding of shared options is unsupported, not atomic.
- Non-null constructor options bind/freeze eagerly by identity and bypass the hook completely, on all
  later Options reads too. Neither base constructor calls virtual code. User Default/zero-constructor
  bodies and generated options-constructor bypass rules remain unchanged. Later derived failure still
  leaves supplied options bound/frozen; user effects are not rolled back.
- One per-context Lazy is published before its factory executes. Safely published concurrent readers
  share one factory attempt/result; losing wrappers may allocate. Uncaught factory/binding errors and
  uncaught same-thread recursive Options access are cached. Standard Lazy semantics apply: an override
  that catches a nested recursion exception can still return valid options. This is not parser-style
  terminal poisoning or a solution to arbitrary cross-thread callback cycles/deadlocks. Collaborator
  thread safety/deep freezing, use during construction and racing configuration are not guaranteed.
- Metadata/GetTypeInfo and independent external options do not invoke/adopt the defaults factory.
  Static generated definitions remain option-independent/shared. No bound metadata, resolver/key/cache
  migration, typed-metadata routes or reflection discovery was added. Factory construction itself needs
  no new RUC/RDC warning; this does not certify user callbacks/serialization as trim/AOT safe.
- **Source migration:** existing methods hiding the new virtual name may now warn CS0114 and fail a
  warnings-as-errors build. Explicit new preserves hiding (the hook stays base/null); override opts into
  the factory contract. Metadata named CreateGeneratedOptions now reports STXG003 through the EXISTING
  inherited-member check; use TypeInfoPropertyName="Entry". A context class named CreateGeneratedOptions
  remains legal when no runtime-settings override is needed; metadata named get_CreateGeneratedOptions
  remains legal. A method has no phantom getter reservation.

Runtime21 cases plus7 real-driver cases execute the new contract, including both partial orders,
all8 routes×four context profiles, negative compiler/sibling boundaries, cached failures/recursion,
synchronized cold entry and native reader security/encoding/ownership. Cold entry is not forced-monitor
contention or single-allocation/performance evidence. VERIFICATION checkpoint39 and
[evidence](evidence/context-default-factory-summary.json):359 focused/2044 full unfiltered passes,
separate clean Release build. That checkpoint delivered only the runtime factory/publication gate;
checkpoint40 below separately delivers attribute settings and generated-default emission/collisions. No exact STJ
P019 signature/API-parity, package/compiler-host/trim/AOT or parser-adoption claim.

## Generated runtime settings (#3, A5-P S1 follow-on)

Eligible registered contexts now emit the optional fresh-options factory for explicitly present runtime
settings on XmlSourceGenerationOptionsAttribute:

| Property | General default | Accepted explicit values |
|---|---|---|
| WriteIndented | false | false/true |
| IgnoreNullValues | false | false/true |
| AllowDtd | false | false/true; never authorizes external resources |
| MaxDepth | 64 | 1–1024 |
| MaxCharactersInDocument | 16777216 | 1–long.MaxValue |
| MaxCharactersFromEntities | 1048576 | 1–long.MaxValue |
| UnmappedMemberHandling | Skip | Skip/Disallow |

- The sealed class-only/noninherited attribute now has these seven DTO properties plus GenerationMode.
  Its ordinary getters expose General defaults; setters do not perform runtime validation. The generator
  validates explicitly represented named arguments. STXG005 rejects bad numeric bounds/enum constants
  at the named argument, alongside independent STXG004 mode/duplicate diagnostics. Validation occurs
  before no-root/structural early exits. Unknown/malformed arguments retain compiler errors; Roslyn may
  omit them, so not every erroneous expression can have a separate generator diagnostic.
- Presence matters: explicit false, Skip and values equal to General still emit an assignment and
  require the generated override. Omitted properties are not emitted; fresh options supply General
  defaults. Fixed property ordering, invariant integer/long literals and qualified enum members avoid
  source-order/culture drift. There are no presets, converter lists, naming policies or ignored settings.
- No runtime settings (including empty/mode-only attributes) means no generated factory. Valid settings
  alone do not register types or generate an empty context. Base runtime code does not reflect over the
  attribute. Manual factories remain authoritative when no generated override is needed. If an override
  is needed, any own CreateGeneratedOptions member/overload/override or a context class with that name
  reports STXG003; it is not silently merged/overwritten. There is no phantom get_CreateGeneratedOptions
  reservation. Noninherited settings, ordinary user constructor authority and legacy primary-context
  constructor behavior remain.
- Each generated hook call creates fresh mutable options; the existing per-context lazy publication,
  validation, self-binding and freezing are unchanged. Non-null supplied options completely bypass the
  hook/settings, with no copying or merging. Metadata definitions remain shared/option-independent;
  external options do not adopt generated settings. Required/nil/converter behavior and all eight
  context routes still use the existing engine. WriteIndented/IgnoreNullValues affect writing, not
  reader-only quotas; writing keeps existing depth checks.
- Character quotas configure the native reader, not an output/UTF8-byte quota or total-memory bound.
  A preserved boundary failure exposed native UTF8 bootstrap accounting: for BOM-less UTF8 <r>😀</r>,
  the final document has9 UTF16 units but native provisional SafeAscii decoding can exceed quota9/10
  before re-decoding. On the tested .NET10.0.8 runtime it needs11; TextReader and BOM UTF16 need9.
  The original XML, generated quota9, supplied quota8 and encodings remain in the corrected runnable
  fact, alongside an independent supplied11 counterpart and one native/own read per fresh source.
  This is a recorded native limitation, not quota inflation, retry, permissive decoding or a new byte
  contract. Both text/stream ownership checks run outside captured reader failures.

Checkpoint40 / [evidence](evidence/generated-settings-summary.json):71 added cases (49 driver/22 runtime),
all2044 parent IDs retained,421 corrected focused/2115 full unfiltered passes, separate clean Release
build and benchmark verify-only with no timing. The first focused gate was420pass/1fail; its source,
TRX/log and the24-row native control (including CS2023 compiler warning) are retained. These settings
and emission are delivered; presets, optimized/mixed handlers, bound/typed metadata routes, broader
compiler-host/package/trim/AOT and independent API-parity admission remain open.

## Metadata-mode generation requests (#3, A5-P S2 slice)

`XmlSourceGenerationMode` is a Flags enum: Default=0, Metadata=1, Serialization=2. Checkpoint33 introduced
the then mode-only XmlSourceGenerationOptionsAttribute; checkpoint40 adds seven real runtime settings
above. It remains sealed, parameterless, class-only/noninherited. Modes control own-class registrations,
including partial declarations; the attribute does not register types or generate an empty context.

- Both accepted modes currently emit the same immutable metadata used by the shared read AND write
  engine. Default retains intent for opportunistic compatible direct writing when implemented, not a
  current fast-path claim. No generated deserialization path is implied.
- Omitted/explicit registration Default inherits class mode. A class Default remains logical0; Metadata1.
  Duplicate registrations must agree on effective logical intent and metadata name. Thus registration0/1
  conflicts under class0 despite identical present output, but agrees under class1. Normalize before graph
  traversal; existing supported recursive/shared-child/container metadata remains.
- Every explicit Serialization(2), combination3, unknown or negative request produces STXG004 at its
  attribute, even when a per-registration override would mask it or there are no registrations. Multiple
  settings attributes and conflicting duplicate modes also diagnose. Invalid candidates emit no source;
  valid siblings continue. Ordinary malformed-expression/unknown-property compiler errors are not no-ops;
  Roslyn may omit malformed arguments, so a separate STXG004 is not always possible.
- That S2 slice added no options hook/abstract member or runtime option mutation. The optional S1 runtime
  factory and the seven runtime settings/default emission are delivered by their separate gates above.
  Presets, A4-C bound metadata, converter/choice metadata, mixed modes and optimized handlers remain
  separate review/acceptance gates. Metadata identity, missing contracts and native
  reader/ownership policies are unchanged.

Full UNFILTERED1877 tests and separate clean Release build: VERIFICATION.md checkpoint33 and
[evidence](evidence/generation-mode-summary.json). Real emitted consumers exercise all8 routes, not
package/trim/AOT/other compiler-host proof. No .NET10 NotAssessed API inventory reclassification.

## Generated-source hint identity (#11)

The internal generated-source filename now encodes every namespace-qualified context-name UTF16 unit
as four invariant uppercase hex digits. This preserves separator/underscore, case, escaped-keyword and
Unicode distinctions without changing generated public properties, context/options behavior or XML names.
Same-context partial registrations remain deduplicated. Forward/reversed generator-driver runs emit and
execute public consumers; full unfiltered1841 tests and separate clean Release build are recorded in
VERIFICATION.md checkpoint32 and [evidence](evidence/source-hint-summary.json).

Filenames are observable and intentionally change; update consumers that assumed old generated paths.
The simple reversible encoding grows filenames to4×qualified-name UTF16 units+19 ASCII bytes:
59 units fit a255-byte component,60 do not. Compact encoding is deferred until long physical generated-file
paths are required. This is not a disk-emission/path-limit/package/other compiler-host guarantee. No new
public options, settings/modes/handlers, mutable metadata ownership, parser adoption or AOT claim.

## Shared runtime default options (#6, A4-O08)

`XmlSerializerOptions.Default` exposes the exact frozen owner already used for omitted/typed-null
serializer options, not a second singleton or cache. The existing private serializer field becomes
internal readonly so the getter can return it; initialization, freezing, Prepare and all eight options
routes are unchanged. Explicit Default calls now intentionally share implicit serialization's existing
per-options contract successes/failures and collection cache. No global equivalent-options registry,
cache copy, metadata mutation or new process-wide configuration is introduced.

Defaults remain WriteIndented/IgnoreNullValues/AllowDtd=false, MaxDepth64, document16MiB,
entities1MiB, UnmappedMemberHandling.Skip, empty converters and null resolver (the existing implicit
reflection path). The getter performs no metadata lookup/reflection/I/O; it may initialize the existing
owner earlier. Configuration setters and actual converter-list mutations reject changes. Existing
Collection<T> IsReadOnly reporting and absent-item Remove no-ops are not changed or advertised as uniform
read-only-list semantics. Default/long-lived caches may retain Types; no eviction/unload guarantee.

Getter-level RequiresUnreferencedCode/RequiresDynamicCode are a conservative API warning policy for
subsequent reflection-capable serialization. Corresponding analyzers can warn even when Default is only
retrieved or used to create a reader. Attribute placement is tested; actual ILLink diagnostics, package,
trimming and NativeAOT are not verified, and existing unannotated engine paths are not thereby repaired.
Use a fresh `new XmlSerializerOptions()` for configuration; no copy constructor or preset is added.
Context-owned options stay distinct/self-resolving. Passing frozen Default into an options-taking context
constructor still rejects it; use mutable unbound options instead.

Independent design/functional/acceptance review and public-assembly checks cover all eight options
routes, cached-failure identity, ownership, native decoding, DTD prohibition and default quotas. The64
parallel iterations are warm checks, not cold-publication contention or a performance claim.
Full unfiltered1892 tests and a separate zero-warning/error Release build are recorded in checkpoint34
and [evidence](evidence/options-default-summary.json). New A7-T/A7-H proposals were observed during work;
they do not change O08, nor admit generated-default hooks, copy/query/chain migration, typed-metadata
routes or modifiers. Those retain their separate design/compiler/runtime gates; the following checkpoint
implements only the reviewed immutable replacement-modifier candidate.

## Ignore/required contract conflicts (#12)

Reflection and generator admission now reject effective XmlIgnore+XmlRequired on an otherwise
admitted public-instance/public-getter/nonindexer property, before ordinary ignore filtering.
Reflection throws property-specific InvalidOperationException; generation reports STXG002 and
emits no source for that invalid context. Inherited and split override markers in either direction
count together using existing reflection/Find semantics, without a new inheritance helper.
Previously required could silently disappear; this is an intentional configuration rejection.

Plain ignore still excludes unsupported types, init-only/throwing accessors and invalid mappings
without graph discovery/type validation/emission. Static/private-getter/indexer/private properties
remain outside admission. Earlier type/constructor/C# required-member rejection retains precedence;
XmlRequired remains a presence marker, not non-nullability, C# required or a new ignore-condition API.

Rejection is contract-local: no factory/member accessor/member-converter Read/Write for the invalid
admitted contract. Runtime parent construction/previous operations can precede nested admission,
and nested null/nil can bypass it. Generated closure validation rejects reachable invalid types
before emission. Existing root converters and explicit resolver/replacement metadata remain
authoritative; this is not CLR-source inspection of overrides or whole-graph runtime prevalidation.
Converter selection still uses converter.Type (not a CanConvert API); no new selection-side-effect
or rollback guarantee. Existing per-options/type Lazy success/failure caching is unchanged.

New29 cases:15 runtime and14 driver cases. Nine negative driver rows in both source orders assert
STXG002 and ordinary CS0534 on rejected BadContext; only that original syntax tree is then removed,
without regeneration, to execute the independently emitted good sibling. This is not an ordinary
successful build of an invalid project. Four positive rows in both orders execute reflection/generated
metadata equivalence, ordinary ignore/required/nil and all8 API routes x3profiles. The reused collectible
ALC requests unload only; no package/compiler-host/forced-GC/trim/AOT claim. One C# required driver
fact is separate. Twenty-seven driver invocations and26 emitted consumers per run are not extra cases.

First351 focused and2016 full UNFILTERED passed; separate Release build0 warnings/errors. All1987
prior IDs retained+29/0 retired;39 of40 prior test sources identical, only GeneratorTests expanded.
Fresh candidate report bytes match checkpoint36. See checkpoint37 and
[evidence](evidence/ignore-required-summary.json). S1 defaults/hooks, typed-metadata ownership and
other #3/#6/conformance gates remain open. New A9 DOM maps do not implement or reopen this slice.

## Host-specific protocol attributes (#13)

The serializer's shared attribute validator now requires independent explicit key/nil admission
flags at all four callers. Value hosts allow nil only after ReadElement has parsed its XML Boolean;
the structural dictionary Entry path forbids exact `{http://www.w3.org/2001/XMLSchema-instance}nil`.
Entry nil now throws XmlException in **both Skip and Disallow**, including false/0 and malformed
lexicals. Previously these were silently ignored on Entry; this is an intentional compatibility
correction, not a new interpretation of nullable entries or generic schema validation. Put nil on
Value (or another supported value host), never on structural Entry.

True/false/1/0 and malformed-Boolean FormatException behavior remain unchanged on supported value
hosts, as do nullability/content, required presence, namespace declarations, unqualified Entry key,
duplicate keys and ordinary Skip/Disallow policy. Prefix aliases are irrelevant: wrong-namespace,
unqualified or uppercase Nil remains an ordinary attribute. Other xsi:* names are not automatically
protocol metadata. Object contracts can still map ordinary attributes; converter-owned content and
skipped unknown subtrees are not globally control-scanned.

The guard runs before that Entry's Value resolver/factory/converter/setter and dictionary Add.
It is not before container construction or previous-entry effects, and does not roll them back.
Missing key, earlier unknown attributes under Disallow, or native parser failures may win first.
The object attribute loop and converter subtree handling are unchanged; converters still see the
raw attribute after a false value-host nil is parsed, while true nil bypasses the converter.
No public API, metadata, parser adoption, I/O permission or cache changes.

New65 cases (4facts+61rows/8methods) exercise reflection options, generated-resolver external options
and bound-context overloads over generic string, runtime-Type string, Stream and byte-span input.
The Entry matrix has960 inner rejections; the seven-value-host matrix has840 inner exercises.
These are loops, not extra discovered tests. Stream ownership is checked on success/failure.
First270 focused and1987 full UNFILTERED passed; separate Release build0 warnings/errors.
All1922 prior IDs and39 prior test sources retained unchanged. Candidate reports are byte-identical
to checkpoint35; broader conformance/API/trim/AOT gates are not renewed.
See checkpoint36 and [evidence](evidence/entry-nil-summary.json). The subsequent #12 correction is above.

## Immutable contract replacement modifiers (#6, A7-T1)

```csharp
public static IXmlTypeInfoResolver WithAddedModifier(
    this IXmlTypeInfoResolver resolver, Func<XmlTypeInfo, XmlTypeInfo> modifier);
```

This is intentionally NOT JSON's Action/mutable-metadata API. A callback returns a complete definition
using existing constructors; it may return its input or another correct-Type untyped definition. No builder,
setters, TypeInfo.Options owner, typed-metadata serializer route or second discovery/serialization engine.
Generated typed-property/GetTypeInfo identities and complete-definition constructors remain unchanged.

- Registration checks resolver then modifier, without querying/invoking user code. Each append snapshots
  a new owned delegate array, leaving earlier wrappers untouched. Only contiguous own modifier wrappers
  flatten; modifiers never move across Combine boundaries. Appending n registrations costs O(n²) total
  configuration work; query iteration is linear without that wrapper-depth recursion. Persistent registration
  is deferred until genuinely large configuration chains require it; no payload performance claim.
- A query rejects null Type first, calls the source once and skips callbacks on a miss. Wrong-Type source
  metadata throws BEFORE callbacks (stricter than raw Combine's direct first-hit return); it cannot be repaired.
  Each exact callback result becomes the next input. Null/wrong-Type replacement throws before later work,
  never another miss/fallback. Source/callback/constructor exceptions propagate without retry/rollback.
  Structural checks belong to existing complete constructors; query does not invoke model factories/accessors.
  Arbitrary factory-result errors still occur at operation time, not an eager usability probe.
- Direct queries repeat transformations. Existing per-options/type Lazy caches resolution successes AND
  failures; repairing captures does not repair an old options failure. Fresh options can retry. Root/self
  recursion through that resolver uses its ordinary cached replacement; no manual root override/cache key
  migration is introduced. Same-entry/different-Type reentry retains existing Lazy behavior. No global lock,
  callback-cycle detector, collaborator/capture immutability or arbitrary concurrent-collaborator guarantee.
- Use the wrapper on separate external options, not a context's already-bound/frozen Options. Explicit source
  misses/errors never gain implicit reflection. Reflection is available only when explicitly chosen in that
  resolver graph; existing default reflection semantics elsewhere remain. Scalar/converter/container paths
  can bypass metadata and are not overridden by this API. No wrapper RUC/RDC is needed for interface/delegate
  calls alone; that is not a trim/AOT guarantee for collaborators or the engine.

Thirty new cases cover API/guards, branching/intermediate identity/order,2048 callbacks, Combine boundaries,
miss/error/type/factory behavior, failure repair/cache ownership, two generated contexts/same Type, untyped
renamed root/member namespaces, all8 options routes/finite self-recursion/required/nil, reentry and64 parallel
iterations over cold entries then warm use. No forced contention/performance proof. Existing six security rows
retain XML/IDs while adding decorated/undecorated Stream/TextReader trials (24 inner trials, not new cases).
Four positive compiler rows run both source orders (8 emitted/executed public consumers, each all8 routes);
three negative rows reject Action observers. Collectible unload is requested, not forced-GC/unload proof.

Separate SDK10.0.300 csc checks use all167 SHA-verified .NET10.0.8 reference DLLs/FrameworkList plus the
actual built XML assembly: Func static/extension calls compile; Action rejects with expected CS1503.
Those standalone libraries are NOT executed/package/compiler-host-matrix/ABI/trim/AOT proof. First focused299
and full unfiltered1922 pass; separate Release build0 warnings/errors. Initial IDE xUnit2031 was corrected to
an equivalent Assert.Single predicate overload before first .NET;17 generated-member IDE errors remain.
See checkpoint35 and [evidence](evidence/resolver-modifier-summary.json). A7 typed-route/manual-root/factory
and mutable metadata gates remain open. Newly mapped #12 required/ignore and #13 Entry-nil defects were
not fixed or accepted by that modifier gate; the separate #13 correction above is now delivered.
The subsequent #12 correction above is separately reviewed and verified, not part of that modifier gate.

## Runtime contract follow-up: resolver composition (#6, M25)

Local M25 implements the Combine slice of mapper A1's XmlTypeInfoResolver row, not modifiers or
advanced contract parity ([evidence](evidence/resolver-combine-summary.json)):
- `System.Text.Xml.Serialization.Metadata.XmlTypeInfoResolver.Combine` accepts either a params array
  or params ReadOnlySpan of nullable IXmlTypeInfoResolver registrations. A null array throws with
  parameter resolvers; null entries are ignored; zero/all-null registrations return an empty resolver.
- Composition snapshots registrations without querying children, retaining order and duplicates. Own
  combined chains are flattened, not arbitrary wrappers. Later caller-array/span-backing mutation has no
  effect; concurrent mutation during composition is unsupported. Children are not copied/frozen/synchronized.
- A query rejects null type, then returns the exact first non-null metadata. Exceptions stop the chain
  unchanged; all misses return null. No composition cache, retries, reflection fallback or I/O is added.
  The existing Type-only interface remains a deliberate STJ signature difference. A wrapper is always
  returned; native single-child identity optimizations and exact null-type behavior are not promised.
- Install composition on **separate external options**, not a context's already-bound/frozen Options:
  `new XmlSerializerOptions { TypeInfoResolver = XmlTypeInfoResolver.Combine(firstContext, secondContext) }`.
  Context-taking overloads still use that context's own options. Put ReflectionXmlTypeInfoResolver.Instance
  last only when reflection fallback is explicitly wanted. Its unsupported-type exceptions are not misses.
  Scalar/converter/container paths may bypass metadata lookup; composition is not a reflection-free/AOT engine.
- Direct queries call children each time. Existing per-options/type Lazy caches successes AND failures
  (child exceptions, all-miss rejection and wrong-type rejection); repairing a child does not repair a cached
  options failure. Separate options query independently. Wrong-type non-null metadata is not a fallback signal:
  direct composition returns it; the shared serializer validation rejects it. Wrong factory results also fail.
- Safely published/frozen options support concurrent use only with thread-safe collaborators. Flattening
  prevents own structural nesting-stack growth, NOT callback cycles. Same-options/type initialization reentry
  reaches existing Lazy recursion failure; acyclic different-type reentry is supported. Arbitrary direct
  callback cycles/cross-thread initialization cycles remain unsupported; no cycle detector/deadlock guarantee.
- Both overloads and first-hit ordering have bounded .NET10 native differential checks, separately from the
  mapper's .NET11-preview map. The 1086-row declared inventory remains NotAssessed; no ABI/parity reclassification.
  At M25 modifiers were deferred; the immutable Func replacement slice above is a later delivery, not mutable
  metadata. Options-chain mutation, packages/trim/AOT and advanced contracts remain open.
  At M25 M23 was still held; that regression gate excluded exactly its known valid-sa-114 failure, not a green full suite.
  The subsequent M23 A3-P correction has an unfiltered1835-case gate and explicit standalone/PE restriction (checkpoint31).

## 2. ASP.NET Core and CoreWCF integration

Implement opt-in platform adapters so both platforms can use System.Text.Xml methods and generated
contracts. Keep hosting dependencies outside the core serializer; proposed package/project boundaries
are subject to review. Do not silently replace default JSON handling or claim compatibility with the
BCL XmlSerializer/DataContractSerializer attribute and wire contracts.

Design/research outputs, followed by implementation acceptance in #8:
- Pin supported ASP.NET Core/CoreWCF versions and TFMs; inspect authoritative source/docs for supported
  extension points before naming concrete adapter APIs.
- ASP.NET Core: DI/options registration, MVC XML input/output formatters, and Minimal API XML request
  binding/results. Specify generated-context/metadata selection, media types, charset/encoding,
  content negotiation and configured 400/415/406 behavior.
- CoreWCF: choose supported SOAP body-serialization extension points. Define bindings/SOAP versions,
  actions, headers, operation wrappers, namespaces, faults and WSDL/XSD contract mapping. Explicitly
  classify MTOM/binary XML and unsupported contracts; preserve platform message/security validation.
- Preserve asynchronous streaming, cancellation/backpressure and host-owned stream lifetimes.
  Use the async work in #6; do not enable synchronous host I/O or disguise blocking calls with Task.Run.
- Apply both host/message quotas and serializer limits, secure DTD defaults and external-resource
  denial; no adapter-specific escape hatch. Avoid leaking stack traces/internal payloads in errors.
- Test reflection and generated contexts in real in-process hosts, concurrent services/options,
  cancellation and hostile/oversized inputs. CoreWCF acceptance needs representative external SOAP-client
  interoperability, not only serialization self-round-trips.

Design can proceed now; asynchronous implementation and broader contract support depend on #6.
All version/extension-point and wire-compatibility claims need evidence before integration is called complete.

## 3. Utf8XmlWriter and Utf8XmlReader

Deliver **System.Text.Xml.Utf8XmlWriter and Utf8XmlReader**, inspired by Utf8JsonWriter/Utf8JsonReader,
with XML-native operations rather than renamed JSON tokens. Evaluate suitable existing implementations
first; reuse/adapt/build is an explicit licensing, correctness and performance decision.

Design/research outputs, followed by implementation acceptance in #9:
- Writer: direct UTF-8 output to IBufferWriter<byte> and stream adapters; buffering, flush/disposal,
  ownership and async adapters. Avoid whole-document UTF-16 intermediates; validate actual allocations.
- Reader: ReadOnlySpan<byte>/ReadOnlySequence<byte>, resumable state, final-block and consumed-position
  semantics, token/input lifetimes and bounded carry buffers/pools. Decide ref-struct/class shape and
  supporting state/options types during API review, not by assuming a JSON reader is a class.
- Define start/end elements, attributes, namespace/prefix scopes, text, comments, CDATA, PIs and
  declarations; XML name/character validation, escaping and line-ending/attribute normalization.
  No unvalidated raw-output bypass by default.
- Define UTF-8/BOM/declaration consistency. Preserve the existing general stream APIs' non-UTF-8
  behavior through an explicit bounded compatibility strategy; never silently misdecode bytes or
  retry parsers after syntax errors to improve corpus counts.
- Coordinate with the parser boundary in #7, not a second untracked parser implementation. Preserve
  document/entity/depth quotas, DTD policy and external-resource denial. Label supported profiles;
  a DTD-prohibited milestone is not implementation of the current internal-DTD profile.
- Plan serializer/generated-direct-handler integration and compatibility with existing native
  XmlReader/XmlWriter converters and DOM consumers. No silent wire/grammar/ownership changes.
- Test representative inputs at every byte split (UTF-8 scalars, names, references and markup),
  incomplete final input, namespace scopes and malicious UTF-8/entity/depth cases. Run relevant
  W3C, differential and fuzz checks with failures and policy exclusions visible.
- Establish throughput/allocation targets before optimization; benchmark equivalent XML bytes/contracts
  across sizes/Unicode/collections against the existing paths. JSON performance is an architecture
  reference, not an equivalent-wire benchmark. Zero-copy, speedup and AOT claims require measurements.

The finite experimental `CandidateUtf8XmlTokenReader` (#141) consumes an optional
UTF-8 BOM only at byte zero, including when its bytes span feeds. Any later U+FEFF
is an ordinary XML scalar: legal as NameStart/name content, text and attribute
values, but not XML whitespace before or after the root. Numeric references retain
U+FEFF as character data. This source contract is not verification or approval of
the public token APIs or a replacement backend.

The #9/#3 generated direct-handler source slice optionally uses the existing five-argument
`XmlTypeInfo<T>(root, Func<T>?, members, namespaceUri, Action<Utf8XmlWriter,T>)`
carrier for explicitly registered, normalized Default=0 requests only. Metadata requests
and graph-discovered unregistered types retain the existing metadata emitter. Its finite
profile is a public sealed top-level nongeneric ordinary direct-object non-enumerable
class with an ordinary public zero-argument creator, no mapped fields, callbacks,
unmapped override, constructor plans, required/init construction, creation policies or
omission predicates, and at least one empty-namespace int/bool/string Element or Attribute
(nonnullable int/bool, ordinary string or string?); local Never is harmless.
Root namespace must also be empty. The P4 attribute extension writes attributes before
content, using stable ascending metadata Order (discovery order on ties) within each group,
evaluating each getter once before writing its member. Integers use invariant formatting,
booleans use `true`/`false`, and null attributes are omitted. Nonnull string elements call
`Text` even when empty, preserving full end tags. Null string elements call
`Attribute("xsi:nil", "true")`, then
`Attribute("xmlns:xsi", "http://www.w3.org/2001/XMLSchema-instance")`, then `EndElement`,
preserving native attribute order and the spaced empty close. It does not call `Complete`.
The selected Core constructor, writer operations (including exact `Attribute(string,string)`
when strings or attributes are present), framework delegate and formatter identities must bind semantically;
attribute handlers additionally require the actual referenced Core's public constant
`XmlTypeInfo.SupportsDirectAttributeHandlers` to be true, because the previous constructor
signature admitted elements only. Missing, ambiguous or shadowed optional capabilities
(including older Core without the handler constructor) silently retain metadata, without weakening existing admission/binding
diagnostics or STXG004. Mixing the string-capable generator with the unpublished int/bool-only
intermediate carrier of this milestone is unsupported; that same-signature intermediate
capability is not version-negotiated.

The carrier is trusted executable metadata, not a proof of getter/handler equivalence.
The serializer uses the actually selected metadata and frozen operation options, only for
owned synchronous byte output with a nonnull exact-type root, no converters, compact layout,
default omission/cycle policy and MaxDepth at least two. If the selected metadata contains any
string members, `RespectNullableAnnotations` must be false: ordinary `ShouldWriteMember` may
otherwise reject a null getter result. Int/bool-only eligibility is unchanged. No getter pre-scan
or retry is permitted. String-capable dispatch enables namespace mode. The per-element attribute
capacity is the larger of the root attribute count and the two declarations/attributes needed
by a nil string element. The name limit comes from root/member names and, for string contracts,
at least `"xmlns:xsi".Length`. Both document and pending-tag byte limits are `long.MaxValue`;
the spaced-empty-close flag is enabled for string or attribute contracts. These are compatibility settings, not new arbitrary output limits or a bounded-memory
promise. Public token-writer defaults and string/stream/async routes are unchanged. Other member
types, mapped namespaces, omission/predicates, callbacks, construction plans and broader profiles
remain excluded. Wrapping metadata does not inherit the handler. Runtime dispatch guards remain
authoritative; this source-only slice is not execution, deployment, backend or performance approval.

### Public flat async candidate selection (#9)

The two existing public `SerializeAsync<T>` Stream overloads now select the bounded
`Utf8XmlStreamWriter` for a finite subset of their already admitted flat metadata.
`Prepare(options)` and `PrepareAsyncWrite` still run once, with the actual frozen
operation options and authoritative explicit root metadata where supplied. Selection
inside the existing `WriteFlatRootAsync` binder reads only that metadata and options:
no registered converters (`Converters.Count == 0`), empty root/member namespaces,
Element string/int/bool/nullable int/bool members and Attribute int/bool/nullable
int/bool members. Root/member NCNames must pass the existing scalar-aware
`XmlNameCharacters.IsNCName` predicate, fit 1024 UTF-8 bytes and remain admitted
by native `XmlConvert.VerifyNCName`. Public metadata admission is unchanged; private
Fifth Edition metadata does not widen this public selection. Empty member lists,
null roots and controlled `WriteIndented` layout are supported. No getter, callback,
ShouldSerialize/default predicate, converter, resolver or destination capability is
probed to select the candidate.

String Attributes, Text members, mapped namespaces, names outside that subset,
contracts exceeding the metadata-derived operation bound below and any
registered converter (even unrelated to the root or members) retain the native
asynchronous XmlWriter route **before model/output effects**. Converter exclusion
reads the frozen collection count only: admission's existing converter checks remain
unchanged and selection makes no additional converter probes. Previously unsupported
contracts still reject in admission. There is no candidate attempt followed by native
retry, output replay, new residual output cap, or inferred context/default options.
The earlier generated synchronous handler selection above remains independent; this
async path does not invoke or trust a generated direct handler.

The single existing binder retains getter-once, callback, ShouldWriteMember, null,
required, runtime-root/member-type and MaxDepth checks in their existing positions,
including cancellation checks around model effects. Local operation branches await
actual candidate StartElement/Attribute/Text/EndElement operations. Nil emits
`xsi:nil="true"` before `xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance"`,
with native ` />` empty-close spelling, for both a nil root and nil child. The spaced
close is an internal stream-writer constructor setting only; public token-writer
constructors/defaults are unchanged. Namespace-free bounded scalar Attributes use
that same awaited candidate Attribute operation after the unchanged declared scalar
formatter/type checks. String values have no arbitrary length cap. After existing declared scalar formatting
and type checks, the shared Core character validator scans the complete immutable
value before any value emission or pending-tag commit; a later invalid XML character
or unpaired surrogate cannot allow an earlier range of that value to escape. Earlier
document output can still be partial. Only the existing validator's internal visibility
changes; XML character rules and escaping remain shared with the token writer.

Text uses awaited `TextAsync(value,index,count)` operations of at most 512 UTF-16
units, shortening a range by one when needed to keep a surrogate pair together.
Each unit costs at most five escaped UTF-8 bytes (`&amp;` or `&#xD;`); non-ASCII
scalars cost less. A text operation can also commit its ordinary pending start tag:
`512 * 5 + 1024 + 2 = 3586 < 4096`. A non-null text value never follows the fixed
nil attributes. Empty strings still execute one empty text range, sealing the start
tag and producing an explicit end tag; null values retain xsi:nil and ` />`.
Core escaping preserves CR as `&#xD;`, escapes ampersand/less-than/greater-than
(including `]]>` across ranges), and leaves LF/tab and text quotes literal.
The fixed 4096-byte stage also fits name/end-tag operations and the two fixed nil
attributes (less than 128 bytes together). Checked selection bounds each root
Attribute at `4 + UTF8(name) + 11` bytes for int or `+ 5` for bool, summing every
mapped Attribute regardless of suppression or nullability. The worst root tag is
`1 + UTF8(root) + max(attributeSum, nilAttributeBytes) + 3`, including the spaced
short close. With indentation enabled, that bound plus `NewLine.Length + IndentSize`
must fit 4096. In namespace mode a following StartElement commits only the pending
parent tag, not the new child tag; each child's nonnil pending tag plus a 512-unit
text chunk and each nil tag plus its short close are also checked. End tags fit the
1024-byte name bound. Contracts that cannot prove these bounds remain native,
without evaluating or imposing a cap on actual values. `maxAttributes` is the larger
of the mapped Attribute count and two (nil's attribute/declaration pair); nil roots
never also write mapped Attributes, and children have only the nil pair.

Candidate layout calls the existing shared `GetLayout` policy with namespace-free
`XmlSpace.None` and the original depths, then awaits the internal stream-writer
`LiteralElementWhitespaceAsync` operation. That operation uses the existing model's
validated literal XML S primitive through the same exclusion, staging, terminal and
settled-transport path as all other operations. It preserves literal CRLF rather than
entitizing CR. The native helper still consults the real writer's effective XmlSpace;
xml:space contracts remain residual. No raw entry point or second binder is added.
No whole-value encoding, substring copy or whole-document buffer is introduced.
Document bytes use `long.MaxValue`, not a new payload quota; bounded operation
staging is not a total-memory/output-size promise.

After closing the root the candidate awaits `CompleteAsync` and then explicit
`FlushAsync`. Every transport operation is awaited to settlement, including
non-cooperative cancellation; transport faults win over cancellation noticed after
that await. Partial output is not rolled back, and candidate operation-sized writes
are not a promise of native buffering/write-boundary equivalence. Neither route
closes/disposes the borrowed destination. Candidate failure has no implicit flush or
close; native success/failure still sets the existing facade's Discard flag before
native disposal, preserving cleanup-output suppression and primary failures.
No Task.Run, blocking bridge, second binder or whole-document buffer is introduced.

Source migration revision **W-public-async-string #9**, based on
`6dad7ec3716cb642e35d40e87fc31b5e4c3d1588`: retain
`AsyncStreamContractTests.Caller_flush_fault_is_preserved_without_retry_or_close`
as a native residual witness by registering an unrelated converter in its actual
options (without changing admission's existing checks). Keep its int metadata/getter
returning `1`, or migrate to string metadata/getter returning `"1"`; either must
preserve exact `<root><value>1</value></root>` bytes, the same flush exception,
one write/one flush, zero active work and the borrowed-open assertion. Short strings
alone no longer select native output. Do not weaken the one-write oracle to fit
candidate operation boundaries; qualify candidate flush-fault behavior separately.
Also retain `AsyncStreamContractTests.Getter_failure_preserves_primary_fault_and_discards_buffered_tail`
as a native residual witness with an unrelated converter and its exact zero-write,
empty-output, primary-fault and open-stream assertions. The admitted candidate string
route instead completes three submissions (`<root>`, `<first>buffered`, `</first>`)
before the failing getter; qualify that exact partial UTF-8 prefix, fault identity,
settlement and absence of later cleanup effects as a separate witness. Do not remove
or relax the original buffered-native oracle.
These are required test migrations, not test authorship or execution.

Source extension **W-public-async-layout #9**, based on
`0a15a009237d11e6cd66975362dae469e0fbae52`: the two exact native effect witnesses
above still need the unrelated-converter residual control; `WriteIndented = true`
or an accented admitted name is no longer a residual control. No additional existing
source oracle needs relaxation or migration for this extension:
`AsyncStreamContractTests.Actual_options_and_explicit_metadata_control_attribute_phase_order_and_layout`
and `Callbacks_getters_and_predicates_have_exact_order_and_primary_fault` retain a
string Attribute, so remain native with all literal/order/zero-write assertions intact.
`Xml_space_controls_layout`, `Invalid_xml_space_fails_before_later_getter_or_output`
and `P3PublicNativeClosureTests.Flat_layout_has_literal_wire_for_both_engines_and_xml_space_tokens`
retain mapped XML namespace Attributes and remain native. The newly selected
int/bool Attribute cases in `XmlSchemaProjectionTests` retain their literal/schema,
declared-type, null, required and borrowed-stream oracles unchanged; they do not
assert native submission boundaries. Add separate candidate layout/bounded-Attribute
witnesses, not edits weakening any of these existing native oracles. A native effect
comparison for newly authored selected-profile cases must explicitly register an
unrelated converter in the actual options, preserving the same metadata and values.
This is ordinary compatibility source authorship only; no execution was authorized.

Qualification remains **UNRUN** pending fresh independent source review and the
coordinator-authorized gates. Preserve existing async literal/effect/ownership and
token staging oracles; add finite public dispatch, boundary-name, nil-order/spelling,
callback/predicate/type/depth, cancellation/late-fault/pending-settlement, async-only
transport, final-flush and residual-native witnesses. W1 retains both existing public
warning annotations and route-44/45 DocIDs and entry anchors in
`tests/System.Text.Xml.WarningConsumers/route-policy.json`:
`Prepare(options)`, `PrepareAsyncWrite(typeof(T),options,null/typeInfo)` and
`WriteFlatRootAsync(utf8Xml,value,options,info,cancellationToken)`.
`tests/System.Text.Xml.Tests/WarningConsumerBindingTests.cs` uses a source identity /
forward-binding overlay for those entries; those anchors alone do not bind or execute
the candidate's internal operation branches, prove runtime compilation, warning-free
use, hosted/client adoption, trim/AOT, broader conformance or performance. Retain its
old oracles and qualify any later fixture extensions separately. This source candidate
is not execution/readiness approval or a general asynchronous object backend.

### Private explicit Fifth Edition metadata witness (#7 / #9)

Internal `XmlTypeInfo.CreateFifthEdition` and `XmlPropertyInfo.CreateFifthEdition`
construct explicit root and Element/Attribute metadata using the existing
`XmlNameCharacters.IsNCName` XML 1.0 Fifth Edition predicate. They share the basic
constructors' validation and initialization; only mapped-name admission changes.
Text still skips name verification. Null/empty mapped names, invalid kinds,
reserved xmlns namespaces/names and xsi:nil attributes, null collaborators,
duplicate members, scalar-only Attribute/Text and mixed-content restrictions
retain their guards. Existing public constructor chains still call native
`XmlConvert.VerifyNCName` at the same validation point and in the same exception
order. Derived registrations and discriminator tokens retain native checks.

The finite intended witness is an ordinary parameterless object root with
explicit scalar Element/Attribute members, testing U+037F and U+10000 in each
mapped-name position alongside native-compatible controls. Pass these objects
directly to the existing internal synchronous `SerializeCandidate` and
`DeserializeCandidate` Stream/TextWriter/TextReader explicit-metadata overloads;
they use the common `WriteRoot`/`ReadRoot` binders with operation-local metadata,
not a new resolver, cache or payload engine. These basic factories add no
callback/constructor-plan/handler configuration. They neither modify nor select
the generated owned-byte handler carrier, nor widen the schema profile.

Qualification still requires fresh independent source review and authorized
actual execution: literal UTF-8/character output and typed input values through
those private synchronous routes; preserved root/member spelling and namespaces;
invalid/empty/colon/lone-surrogate rejection, reserved-name and duplicate guards,
Text special cases, and native public-constructor rejection/exception-order
controls. Authored source is not that evidence. Public constructors, reflection,
generator diagnostics, public/default serializer routing and native reader/writer
behavior are unchanged; passing private metadata to a public native route does
not promise Fifth Edition support. This is ordinary conformance work, not backend
adoption, certification, whole-library name parity, deployment or performance
approval.

### Conditional generated Fifth Edition mapped names (#7 / #9 / #148)

Source-only **G-fifth-names**, based on
`096e576306a82ee313cb1cfd7452110ec5dcf083`, conditionally widens the actual
`XmlSerializerGenerator` admission for explicit Root, property Element/Attribute
and supported field Element names through the already linked
`XmlNameCharacters.IsNCName`. It depends on the sibling public `XmlTypeInfo` /
`XmlPropertyInfo` constructor expansion: that grammar and the branch's public
`XmlSerializerOptions.UseNativeReader` Boolean property must ship together.
This generator patch alone does not make the base Core constructors accept
these names. No new public marker, metadata factory or generated API is added.

The capability requires the options class from the already selected Core assembly,
its globally bound type identity, and one public instance nonindexed non-ref bool
property with public ordinary getter/setter and matching member binding. Shadow,
ambiguous, wrong-type, static, inaccessible, init-only or obsolete-error shapes do
not enable it. Referenced dependencies remain trusted inputs, not authenticated
publishers. Missing capability retains the old native admission and exact Fifth-only
STXG002 reason, rather than generating metadata an older Core cannot construct.
Native-compatible names remain admitted with or without the capability.

Implicit roots deliberately retain both raw CLR spelling and old native-only
admission, including rejection of newly Fifth-only CLR roots. Reflection uses
`XmlConvert.EncodeLocalName(type.Name)`; emitting a newly admitted raw implicit
root would disagree with that wire spelling. No encoding change is made to existing
valid implicit names (including escape-looking CLR names). An explicit XmlRoot
is required to opt such a root into the wider grammar. Native discriminator-token
validation is unchanged. Invalid-name reasons, genuine attribute/type/member
identity checks, reserved xmlns/xsi:nil, duplicate expanded names, Text special
cases, structural-struct restrictions and all other model policies remain intact.
The generated direct owned-byte handler eligibility, native formatter proofs,
Default/Metadata distinction and metadata fallback are unchanged; wider names
can reach the existing eligible handler, not a new dispatch or serialization engine.

**Deferred oracles; no test edits or execution in this source assignment:**

- Preserve `GeneratorTests.Native_contract_name_admission_reports_diagnostics_without_generator_failure`
  and its full four-position matrix. With the matching expanded Core, qualify U+037F
  and U+10000 as generated-source/compile/emit positives in Default and Metadata,
  then literal root/member spelling, typed reads and eligible owned-byte handler
  versus metadata fallback. Preserve native ASCII/accented positives unchanged.
- Keep colon, empty and escaped lone-surrogate negatives as STXG002, with the same
  root/property/field reason, severity/category, no native-boundary wording, no
  generated contract, no generator exception/CS8785 and failed emit. Empty field
  names retain the earlier `invalid XmlElement payload` reason. Retain all reserved,
  duplicate, Text, symbol-identity and structural-policy negatives without relaxation.
- Retain the old Fifth-only rejection matrix against an actual older Core lacking
  UseNativeReader: exact `valid XML 1.0 Fifth Edition NCName` / `native XML backend`
  STXG002 wording, no source/CS8785 and failed emit, with native-name positives.
  Add wrong/shadow capability controls and implicit-root old-admission controls;
  valid existing implicit wire spellings must remain byte-for-byte unchanged.
- In `FifthEditionXmlWriterTests.Native_metadata_rejects_names_that_token_routes_preserve`,
  only the public metadata constructor expectations migrate to acceptance with the
  sibling expansion. Preserve the same actual native XmlConvert and XmlWriter
  element/attribute rejection assertions and literal candidate/token-reader positives.
  `Native_rejection_is_a_negative_control_not_the_name_oracle` stays unchanged.

Fresh independent exact-candidate source review and coordinator-authorized regression,
then the separate build and applicable generated-consumer gates remain due. This is
ordinary conformance source authorship, not execution/readiness approval, general
backend/name parity, certification, deployment or performance evidence. The preceding
private-witness section records its earlier boundary; only the coordinated public
constructor/generator work supersedes that boundary, not historical evidence.

Current UTF-8 stream output and copying span deserialization do not implement these token APIs.
[Parser feasibility](PARSER-FEASIBILITY.md) already shows reader-only changes cannot provide whole-library
Fifth Edition name support; native writers and metadata validation also need coordinated work.

## Stage review and delivery boundary

Review the API inventory, options/security/concurrency/stream-lifetime rules, version/wire compatibility,
performance measurement plan and acceptance tests before implementing each workstream.
Research and design may run in parallel; this is not a promise that all three implementations ship together.
Implementation retains independent review → behavioral tests → separate Release build, and the existing
conformance blocker remains open. This document/backlog update changes no runtime APIs, adds no packages,
runs no hosted workflows and authorizes no publication or paid resources.

### Pinned source references

Comparison baseline: dotnet/runtime v10.0.8, b82454cad0aaaae3db2cf18fbf2cccc36e201ccc.
These inspected files establish the attribute/context baseline, not an exhaustive API inventory:
- [JsonSerializableAttribute](https://github.com/dotnet/runtime/blob/b82454cad0aaaae3db2cf18fbf2cccc36e201ccc/src/libraries/System.Text.Json/Common/JsonSerializableAttribute.cs)
- [JsonSourceGenerationOptionsAttribute](https://github.com/dotnet/runtime/blob/b82454cad0aaaae3db2cf18fbf2cccc36e201ccc/src/libraries/System.Text.Json/Common/JsonSourceGenerationOptionsAttribute.cs)
- [JsonSerializerContext](https://github.com/dotnet/runtime/blob/b82454cad0aaaae3db2cf18fbf2cccc36e201ccc/src/libraries/System.Text.Json/src/System/Text/Json/Serialization/JsonSerializerContext.cs)

Current implementation: [attributes/context](../src/System.Text.Xml/Serialization/Attributes.cs),
[generator](../src/System.Text.Xml.SourceGeneration/XmlSerializerGenerator.cs),
[metadata](../src/System.Text.Xml/Serialization/Metadata/XmlTypeInfo.cs) and
[M1 implementation contract](implementation-contract.md).

## Local runtime/analyzer package consumption (#3 / #6)

Checkpoint 53 implements the bounded local package-consumer gate, not public distribution or a
compiler/IDE/TFM compatibility matrix. Both projects retain `net10.0`; SDK Roslyn references and
runtime/generator C# behavior are unchanged. The runtime package provides `lib/net10.0`; the separate
source-generation package contains its DLL only at `analyzers/dotnet/cs/`, with no package dependency
or Roslyn payload. Applications explicitly reference both, with generator `PrivateAssets="all"`.

`tools/verify-packages.py` packs existing outputs (Release by default) using verification-only version
`0.0.0-local`, restores outside the checkout into a fresh cache from one explicit local feed, and
retains all evidence. It disables SDK-injected library-pack/fallback sources as well as audit access;
this changes the test consumer's restore setup, not production reader or serializer policy.

The actual package-reference consumer checks generated source, exact ordered Unicode wire,
reflection equivalence, supplied options/resolver/metadata identity, actual read values and one
factory call, lifecycle order/values, borrowed streams, ordinary-object policy, internal DTD success,
default DTD denial, and the owned external-resolution error. Missing-analyzer and invalid-setting
compiler controls fail intentionally. Checkpoint 60 adds generated-case defaults, contrary supplied and
explicit options, and selected alias reads in this same app, not a separate built-Core feature app.

[Checkpoint 61](VERIFICATION.md#checkpoint-61-native-package-readmes-3) uses native `PackageReadmeFile`
metadata and explicitly packs the existing root README into both packages. The helper requires one
direct `README.md` metadata value, one canonical root entry and raw-byte equality with the reviewed
repository README, whose bytes are frozen before verification because they are now package payload.
Both previously observed missing-readme notices are absent in the fresh pack logs. Three standard-library
Python methods cover the original failure evidence/external-directory checks and four new mock-pack ZIP
variants (missing/wrong metadata, missing payload, wrong bytes); these are not actual MSBuild negatives.
[Checkpoint 62](VERIFICATION.md#checkpoint-62-descriptive-package-metadata-3) adds the canonical HTTPS
repository URL to both projects and a meaningful generator description; the helper checks one direct
repository/type/URL and one exact description per package. These are descriptive labels, not provenance:
SDK-generated commit metadata is opaque and can name a commit preceding uncommitted package changes.
Generator Description also changes SDK-generated AssemblyDescription metadata; no identical-assembly-
attributes or cross-build byte claim follows. Four Python methods now retain the original three plus
four new mock-pack metadata-rejection variants. Readme rendering/links/images, complete release
metadata/license provenance and publication remain open. Runtime IndentSize is held by A4 O19/A3's
safe XML formatting prerequisite, not silently mapped onto native IndentChars.

[Checkpoint 63](VERIFICATION.md#checkpoint-63-release-and-debug-package-inputs-3) adds native argparse
`--configuration` choices Release/Debug, default Release. This selects the **existing package input
DLLs**, not the external consumer, which stays Release. Pack still uses no-build/no-restore and compares
against the selected output only, without fallback. Separate final Release and Debug solution builds
and two isolated nine-command profiles passed: 18 commands, four intentional negatives, two Release
consumers. Five Python methods retain the original four plus two mock configuration-selection iterations;
one separate invalid CLI invocation rejects before evidence creation. No Debug xUnit or Debug-consumer
execution, broader compiler/host/IDE/TFM matrix, custom output layout, AOT or performance acceptance.

[Checkpoint 64](VERIFICATION.md#checkpoint-64-independent-release-and-debug-consumers-3) adds independent
`--consumer-configuration Release|Debug`, default Release. Package selection remains independent and
unchanged; the selected consumer configuration controls all three builds, the positive analyzer-leak
check, executed DLL path and result label. Existing two invocations retain their prior behavior. The new
Python method uses two valid mock-pack ZIPs and a mocked local restore, then retains the first consumer
build timeout; it tests forwarding/failure evidence, not compilation or positive-path execution. Five
prior method ASTs remain unchanged; six methods total.

Actual four isolated package/consumer combinations (Release/Release, Release/Debug, Debug/Release,
Debug/Debug) pass the unchanged nine-command profile: **36 commands, eight intentional negative builds,
four positive consumers (two per configuration)**. Full unfiltered corpus-opt-in Release and Debug
runs each pass the same **2,833 parent test IDs**, zero added/retired; this is not 2,833 new cases.
Separate final builds pass in both configurations. The same selected generated source is byte-identical
across four profiles. No production/generator C# source, API, package project, dependency or security
policy change. Late A29 H/K/index were read; L1/L2 saved, not newly fully reviewed. Its collection factory,
direction/closed construction, owner, async, compiler and AOT mapping is not implementation admission.

### Native package runner (#3)

[Checkpoint 66](VERIFICATION.md#checkpoint-66-native-package-runner-without-rtk-3) removes the undocumented
RTK executable dependency from the helper's shared process boundary: `dotnet` is invoked directly,
without a shell, wrapper option, fallback or new dependency. Existing arguments, attempt schema,
180-second timeout and all acceptance guards remain unchanged. Agent-side RTK usage is not a product
prerequisite. README now declares Python standard-library and pinned-SDK requirements; its changed
package bytes were frozen before all gates.

The original helper was actually run with only the RTK directory removed from PATH. It failed at
process creation with `FileNotFoundError: 'rtk'`, before any .NET command, retaining one unexecuted
pack attempt with null exit and no result. The same RTK-free PATH then passed all four actual native
package/consumer profiles: 36 commands, eight intentional compiler negatives, four positive consumers
with all three existing markers. No executable was removed or replaced. This is a selected local
PATH control, not a pristine-host, hostile-PATH/race-proof isolation or hosted-CI guarantee.

All six Python method names remain; two method ASTs are unchanged and four change only native argv
prefix assertions/indexes. Existing ZIP/negative/timeout controls and both embedded C# inputs remain
unchanged. All 61 C# files and all 2,858 parent full-test IDs remain; both full configurations and
separate builds pass. The workflow remains unchanged and manual-dispatch only; CI integration,
compiler-host/IDE/TFM/layout, trim/AOT, release and performance gates remain open.

### Manual package verification workflow (#3)

[Checkpoint 67](VERIFICATION.md#checkpoint-67-manual-package-workflow-and-verification-runtime-pins-3)
configures the existing workflow with a native Release/Debug package-build/test matrix, six Python
checks and two explicit package steps per job selecting Release/Debug consumers. It remains manual
`workflow_dispatch` only, uses `contents: read`, disables persisted checkout credentials, and sets
`fail-fast: false`. The unchanged setup-dotnet v4 action installs under a runner-temp private root.
The selected action source exports that root but installs latest-LTS runtime before the pinned SDK;
private SDK installation alone is **not** an application-runtime pin. Existing mutable action tags
remain; neither action provisioning nor hosted/Ubuntu/concurrent-matrix behavior was executed.

The helper now writes native `RuntimeFrameworkVersion=10.0.8` and `RollForward=Disable` only into
its three verification applications. This makes the existing actual-runtime assertion explicit,
without changing package users' runtime policy, library/generator C#, public API or consumer C#.
One existing two-row Python method gains two exact XML assertions; all six method names and every
old assertion remain. Local replay executes all twelve configured run-step commands with only fresh
evidence operands/TRX arguments and local corpus opt-in differences. Four actual package profiles
verify twelve project pin pairs and four positive runtimeconfigs. Separate derivative copies request
missing 10.0.0: Disable rejects before app code, while default fallback selects installed 10.0.8 and
passes all three markers. Original outputs/DLL/dependency bytes remain unchanged. These are finite
local controls, not a future-patch or hostile-environment guarantee. No new tool/dependency/action,
cache/upload, automatic trigger, dispatch or package publication; real CI and wider host gates stay open.

[Checkpoint 68](VERIFICATION.md#checkpoint-68-emitted-consumer-runtime-policy-guard-3) validates the
selected positive app's emitted runtimeconfig immediately after its successful build, before generated-
source inspection/application execution. It requires object-shaped root/options, the exact single
Microsoft.NETCore.App/10.0.8 framework, exact Disable policy and absence of an alternate frameworks key.
Missing/malformed files remain terminal native errors, without retry/fallback/rewrite. This is a finite
SDK-output policy check on trusted stable storage, not tool authentication or filesystem-race isolation.
Seven Python methods retain all six prior ASTs; the new method has sixteen mock rejection rows across
both configurations, not sixteen compiled negatives. Four actual package profiles pass the new guard.
An unchanged CP67 unpinned derivative still runs on 10.0.8: actual runtime alone does not prove requested
policy. No library-user runtime policy, C# API/engine, CLI, workflow, project or README change.

See [verification checkpoint 53](VERIFICATION.md) and the [selected evidence summary](evidence/package-consumer-summary.json).
Only SDK 10.0.300 / .NET 10.0.8 / Linux x64 was exercised. Do not infer an older-host floor, IDE support,
other SDK/compiler/TFM/custom output layouts, package publication readiness, package versioning guarantees,
trimming/NativeAOT, or direct-handler/performance acceptance. The wider #3/#6 and A23–A29 gates stay open.
