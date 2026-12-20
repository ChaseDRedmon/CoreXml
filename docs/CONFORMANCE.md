# XML Conformance Status & Historical Corpus Baseline

> **Current Shipping Engine Status:**
> `XmlSerializer`, `Utf8XmlReader` / `Utf8XmlWriter` / `Utf8XmlStreamWriter`, and `System.Text.Xml.Dom.XmlDocument` now run on **`System.Text.Xml`'s owned XML engines** (zero `System.Xml` / `SignedXml` runtime delegations). Both **XML 1.0 (Fourth & Fifth Editions, `Xml10Edition`)** and **XML 1.1 / Namespaces 1.1 (`XmlVersion.Xml11`)** are supported, along with opt-in bounded external DTDs (`ExternalDtdResolver`), `EncodingProvider` encodings, `xml:id` / `xml:base`, and opt-in XInclude 1.0/1.1.
>
> Current automated conformance coverage executes in:
> - `tests/System.Text.Xml.Conformance.Tests` (**318/318** passing on `net10.0` & `net11.0`, `2020cc54`)
> - `tests/System.Text.Xml.Tests` (unfiltered **10,349/10,349** on `net10.0` and **10,391/10,391** on `net11.0` against pinned `corpus/w3c-20130923/xmlconf`, `2020cc54`)
>
> **S3 Schema & Query Companions:** Optional companion packages add a bounded W3C XPath 2.0 evaluator with opt-in XPath 3.1 subset and Schematron `xpath2`/`xpath3` query binding (`System.Text.Xml.XPath2`), ISO/IEC 19757-2 RELAX NG (`.rng`/`.rnc`) and Part 4 NVDL validation (`System.Text.Xml.RelaxNg`), and an opt-in catalog-jailed DTD Infoset adapter (`System.Text.Xml.DtdInfoset`). Core `System.Text.Xml` defaults remain `AllowDtd = false`; W3C XSD 1.1 (`#965`) remains deferred. These companions cover bounded subsets and do not imply full W3C/ISO certification or general AOT safety.
>
> **S4 Industry Vertical Companions:** Optional companion packages across eight industry verticals (`S4.1` Financial Services: `System.Text.Xml.Xbrl`, `System.Text.Xml.Fpml`; `S4.2` Gov/Legal/Tax: `System.Text.Xml.EInvoicing`, `System.Text.Xml.TaxFiling`, `System.Text.Xml.LegalDocML`, `System.Text.Xml.Niem`; `S4.3` Enterprise/B2B: `System.Text.Xml.CodeLists`, `System.Text.Xml.Wsdl`, `System.Text.Xml.ReliableMessaging`; `S4.4` Publishing/E-Books: `System.Text.Xml.Epub`, `System.Text.Xml.Publishing`; `S4.5` Aerospace/Defense/Mfg: `System.Text.Xml.S1000D`, `System.Text.Xml.Manufacturing`; `S4.6` Geospatial/Mapping: `System.Text.Xml.Geospatial.Gpx`, `System.Text.Xml.Geospatial.Kml`, `System.Text.Xml.Geospatial.Gml`, `System.Text.Xml.Geospatial.Metadata`; `S4.7` Media/Broadcast: `System.Text.Xml.Media.TimedText`, `System.Text.Xml.Media.Dash`, `System.Text.Xml.Media.Imf`, `System.Text.Xml.Media.Broadcast`; `S4.8` Build Systems/Tooling: `System.Text.Xml.BuildTools`, `System.Text.Xml.Localization` — 23 packages total) ship minimal synthetic in-repo fixtures only, with zero vendored paid or restricted specs, schemas, or regulatory assets. Opt-in verification against external SHA-256-pinned conformance suites (XII, OpenPeppol/KoSIT, EPUBCheck 5.4.0, OGC TEAM Engine, INSPIRE Validator, DASH-IF, `wpt`, `jing-trang`, and S1000D Bike) remains separate and unbundled. These bounded synthetic suites do not imply official industry certification, full standard compliance, or general AOT safety.
>
> The historical sections below document the earlier `xmlts20130923.zip` / `System.Xml` comparison baseline (`conformance-step2-summary.json`, `1398 pass / 320 mismatch / 867 not-run`) and initial parser-independence design notes prior to the owned-engine migration and XML 1.1 support.

## Historical Specification Profiles (Baseline Context)

Target research in the initial baseline focused on XML 1.0 Fifth Edition and Namespaces in XML 1.0 Third Edition, at a time when XML 1.1/Namespaces 1.1 were separate unsupported profiles prior to `XmlVersion.Xml11`.
The library's default remains a secure, nonvalidating, namespace-aware document reader.
The conformance runner opts into internal DTD processing to exercise more grammar; external access remains denied by default.

## Synchronous native value chunks (source only)

Both `XmlSerializerOptions.CreateReader(Stream)` and `CreateReader(TextReader)`
expose `CanReadValueChunk=true` and synchronous `ReadValueChunk` only when
`AllowDtd=false`. An explicit internal factory-provenance flag admits these
readers; injected wrappers retain the base unsupported behavior regardless of
inner capabilities. `AllowDtd=true` remains unsupported for chunking pending
qualification of lazy native entity expansion against the wrapper's guards.
This does not change DTD admission, resolvers or existing DTD checks.

Chunks use the same inner native cursor directly, without constructing or copying
`Value`. A successful wrapper `Read` must first publish the node after the existing
depth, attribute/entity and declaration checks. Initial, pending, EOF, closed and
failed positions cannot expose a chunk. Independently of chunk eligibility, both
native factories (including `AllowDtd=true`) hold the pending-operation guard for
`Read` and lazy `Value` materialization. Injected readers do not enter that guard.
Nested `Read`, `ReadValueChunk` (even when chunking is unsupported), `Value`,
attribute lookup/navigation, `ReadAttributeValue`, `ResolveEntity`, `Close`, and
namespace queries (`LookupNamespace`, `LookupPrefix`, `GetNamespacesInScope`)
reject before forwarding while a factory read, chunk or lazy `Value`
materialization is pending. The same guard covers the current node’s type, name
(`Name`, `LocalName`, `Prefix`, `NamespaceURI`), depth, attribute count, base URI,
`HasValue`, `IsDefault`, `IsEmptyElement`, `QuoteChar`, `XmlLang` and `XmlSpace`.
It does not guard `ReadState`, `EOF`, line information, the name table or capability
queries. Rejection records the first exception with `ExceptionDispatchInfo`; swallowing that exception inside a
borrowed input callback cannot make the outer call succeed. Later `Read` retains
its terminal false result; supported chunk calls and native-factory `Value` calls
rethrow the recorded failure. An inactive unsupported `ReadValueChunk` retains the
base unsupported behavior, including after failure.
Nonpending namespace queries, attribute navigation and cleanup still delegate to the inner reader, even after failure. This is
not thread safety. A failing native call can have partially written the caller's
buffer; buffer rollback is not promised.

Node and buffer argument checks reject before entering the native operation and
are recoverable. Failures during an admitted chunk read are terminal, including
exceptions from the borrowed input. No synthetic cursor, new
resolver or input ownership change is introduced. Outside the pending guard,
attribute navigation, cleanup and chunk continuation remain native behavior. No async or binary
capabilities, performance/allocation improvement, full DTD chunk support or broader
conformance are claimed. Tests, SDK execution and independent acceptance are
pending coordinator authorization; this section describes source only.

Pinned source observations at runtime revision
`b82454cad0aaaae3db2cf18fbf2cccc36e201ccc` (not runtime verification):
- `XmlTextReaderImpl.Value` (lines 902–920) and `FinishOtherValueIterator`
  (5791–5834) can finish partial text, so `Value` holds the same pending guard.
- `GetAttribute`/attribute navigation (1032–1190),
  `InAttributeValueIterator`/`FinishAttributeValueIterator` (2778–2808), and
  `ReadAttributeValue` (1420–1488) use cached attribute values in this DTD-disabled
  profile. `ParseAttributeValueChunk` (8562–8722) can call `ReadData` for resolved
  entity frames, and `ResolveEntity` (1491–1548) can expand entities; these DTD
  paths retain their existing admission and checks and are not given chunk
  capabilities. DTD-enabled factory `Read` and `Value` now use pending-operation
  exclusion and sticky failure settlement, without qualifying other DTD operations
  as guarded outer operations.
- BCL `XmlWriter.WriteNode(XmlReader, bool)` (`XmlWriter.cs`, lines 358–435)
  automatically chooses `ReadValueChunk`/`WriteChars` for **Text** when
  `CanReadValueChunk` is true. Whitespace, CDATA, comments and PI still use
  `Value`; advertising chunks therefore also changes ordinary BCL copy behavior.
These are bounded observations of the selected methods, not complete callback
closure, behavioral qualification or an allocation/performance claim.

## Wide-BOM declaration guard: compatibility boundary

The production Stream reader rejects a recognized encoding declaration that conflicts
with its observed wide byte order mark. This is stricter than native System.Xml:
a finite byte fixture consisting of `FF FE`, a UTF-16LE declaration
`<?xml version='1.0' encoding='utf-8'?>`, and UTF-8 bytes for
`<String>witness</String>` was fully consumed by native System.Xml on .NET 10.0.8,
returning `witness` and reaching EOF after switching decoders at the declaration.
This is an actual native acceptance witness, not separate byte-prefix and decoded-text
inputs. The new `WideBomDeclarationTests` case requires the guard-specific diagnostic
on the reader, sync serializer, async serializer and async-enumerable routes using
the same byte construction (a List/Item body for enumeration). Repository test
execution and independent review remain pending; this finite native observation
is not broader encoding conformance. Probe source, exact argv and results were retained
from the local wide-BOM verification probe (`Program.cs`, `argv-results.txt`).

The current wide-mark and no-BOM-signature width-conflict policy treats `ucs-2`
and `iso-10646-ucs-2` like generic `utf-16`, and `ucs-4` and
`iso-10646-ucs-4` like generic `utf-32` (exact ordinal-ignore-case names).
These aliases select only a width family for conflict comparison: they do not
map byte order or select a decoder. They are not looked up, and same-width
native behavior remains unchanged. This supersedes the previous policy, which
recognized only the generic UTF-16/UTF-32 names for width-family comparison.
`unicode` (including mixed case) and `unicodeFFFE` remain excluded from the wide-mark
policy entirely pending independent qualification of native decoder-switch semantics.
The additive UTF-16LE/BE tests compare native success/output or failure on all four
routes, without assuming acceptance or intended characters for swapped aliases.
Historical UTF-8 conflicts, including these names, remain unchanged. Wide-policy
case folding is bounded by the longest admitted alias, `iso_8859-1:1987`; longer
names stay native without a folded-string allocation. Declaration syntax checks
still precede either BOM policy, and UTF-8 names are scanned only once.
These are source changes, not executed test or readiness evidence.

## No-BOM wide signature declaration guard (source only)

When native System.Xml exposes an `XmlDeclaration` event, the production Stream
paths also apply the same finite wide conflict table to the exact initial bytes
`00 3C 00 3F` (UTF-16BE), `3C 00 3F 00` (UTF-16LE),
`00 00 00 3C` (UTF-32BE) and `3C 00 00 00` (UTF-32LE), the standard
XML Appendix F no-BOM layouts. The existing passive four-byte observer adds no
reads or redecoding. A contradiction reports an initial-byte-signature error,
not a byte-order-mark error. Both routes use the width-family policy above;
marked inputs retain their existing diagnostic. Neither route probes a decoder.

Absence of a BOM alone establishes no encoding constraint. ASCII-compatible,
EBCDIC, unusual byte orders, incomplete/unrecognized prefixes and unknown aliases
remain native. No declaration event means no added declaration check. Decoded
TextReader input has no transport observer and gains no byte-encoding constraint.
This is production source only: no tests, SDK execution, independent acceptance,
broader encoding conformance or readiness evidence is asserted.

## Finite native DTD declaration-name guard

The production synchronous Stream and TextReader factories explicitly enable this
check only with `AllowDtd=true`, on their own native reader's real DocumentType
event, before publishing it. Injected readers receive no new inference from their
settings or values. The guard scans only the already native-parsed internal subset
`Value` as a read-only span; it does not reread source, rewrite XML, reparse a DOM,
load URIs, expose declarations or expand replacement text. Native direct readers
and the experimental candidate are unchanged.

The admitted whole-subset grammar is deliberately narrower than XML DTD grammar:
XML S, complete native-parsed comments and PIs (opaque to the guard), internal general ENTITY
with one quoted replacement literal, external general ENTITY ([71]/[75]/[76])
with SYSTEM S quoted SystemLiteral or PUBLIC S quoted PubidLiteral S quoted
SystemLiteral, optionally followed by S NDATA S complete Name, NOTATION with
SYSTEM plus one quoted literal or PUBLIC plus one or two quoted literals,
ELEMENT with EMPTY or ANY plus the finite children/mixed recognition contract below,
and empty or nonempty ATTLIST declarations. Each
attribute definition is a native-established attribute Name, XML S, an attribute type,
XML S, and #IMPLIED,
#REQUIRED, a quoted literal, or #FIXED S quoted literal. Multiple definitions
require XML S between them. Required XML whitespace and declaration terminators
must be present, including optional S before the final `>`. Quoted literals are structurally opaque,
including embedded `>` and markup-looking text. Only internal EntityValue and
ATTLIST default AttValue contents receive the finite semantic checks below;
SYSTEM/PUBLIC literals remain opaque. Identifiers are not URI normalized or loaded.
Native parsing already establishes XML Name syntax; the guard adds no name
admission or character validation. It examines complete top-level ENTITY and
NOTATION declaration names, NDATA notation references and names in ATTLIST NOTATION lists. The pinned `DtdParser.ParseAttlistType` consumes `Token.Name` in a NOTATION list and `Token.Nmtoken` in an enumeration. Alongside CDATA and the seven tokenized attribute types, the guard recognizes both lists, with optional XML whitespace around members and separators. Under [Namespaces 1.0 Third Edition §7](https://www.w3.org/TR/2009/REC-xml-names-20091208/#Conformance), XML production [58] notation Names must be NCNames; production [59] enumeration Nmtokens need not be. A colon in an enumeration member, ordinary default text or instance value is not grounds for this NOTATION diagnostic; raw EntityRef Names in defaults have the separate check below. Native `XmlTextReaderImpl.ParsePI` already checks PI targets before publishing `DocumentType`.
Notation existence and DTD validity are not checked.

### Trusted finite ELEMENT content-model recognition (source contract, unverified)

The extension contract follows XML 1.0 Fifth Edition, W3C Recommendation
**26 November 2008**, [productions [46]–[51]](https://www.w3.org/TR/2008/REC-xml-20081126/#NT-contentspec):
contentspec, children, cp, choice, seq and Mixed. EMPTY and ANY remain admitted.
This is the implemented recognition contract, not a measured change in corpus outcomes.

Children recognition covers nested choice/sequence groups, Names and optional
`?`, `*` or `+` occurrence indicators on particles and the outer group. A seq
may contain a single child, so `(child)` and `(child*)` are included; a choice
requires at least two particles. XML S is allowed around particles and separators,
but an occurrence indicator must immediately follow its Name or closing `)`.
Each group uses commas or pipes, never both at the same level; nesting may use
a different separator. Empty groups, missing particles, trailing separators and
repeated occurrence indicators do not establish recognition.

Mixed recognition includes `(#PCDATA)`, `(#PCDATA)*`, and
`(#PCDATA | child | other)*`, with XML S in the positions allowed by [51].
The starred alternative permits zero or many Name alternatives; with any Names,
the final star is required and must be adjacent to `)`. No nested groups,
commas or per-Name occurrence indicators are admitted in Mixed.

The children recognizer is iterative and nonallocating, with a fixed cap of
**64 simultaneously nested children groups, including the outer group**.
Depth 64 is within the recognition contract; entering group 65 declines the
whole guard check, including any accumulated colon verdict. This is a guard
recognition ceiling, **not a native parser quota or a new document rejection**.
Native parsing and creation of the subset Value have already occurred and are
outside this cap. The existing 65,536-UTF-16-code-unit whole-subset limit remains.

Particle names rely on trusted native parsing for syntax. This extension adds
no namespace checks on particle names or ELEMENT declaration names, and does
not resolve prefixes, match instance content to the model, enforce determinism,
check duplicate mixed alternatives, or perform other DTD validity matching.
The existing entity/notation/NDATA/ATTLIST NOTATION diagnostics, their precedence,
event locations and sticky failure behavior remain unchanged. Any unsupported
model or depth excess delegates the entire check, not just that declaration.

Source confirmation uses pinned
[`System/Xml/Schema/DtdParser.cs`](https://github.com/dotnet/runtime/blob/b82454cad0aaaae3db2cf18fbf2cccc36e201ccc/src/libraries/System.Private.Xml/src/System/Xml/Schema/DtdParser.cs),
revision `b82454cad0aaaae3db2cf18fbf2cccc36e201ccc`:
`ParseElementDecl`, `ParseElementOnlyContent`, `ParseHowMany` and
`ParseElementMixedContent`. The native children routine uses allocating local
frames, not this guard's fixed nonallocating cap. The mixed routine consumes a
star even with no Names; [51] independently permits `(#PCDATA)*`. These are
pinned-source and dated-spec observations, not runtime test results.

Only after recognizing the entire subset does a colon in one of those tokens
produce the sticky `XmlException` diagnostic
`DTD entity and notation declaration names must not contain a colon.`
For declaration names, the reported line/position belongs to the native
DocumentType event, not the name token. If only an NDATA notation reference has a
colon, the guard instead throws
`DTD unparsed entity notation references must not contain a colon.`
A colon in an ATTLIST NOTATION member instead produces the sticky diagnostic `DTD NOTATION attribute type names must not contain a colon.` Declaration-name diagnostics take precedence over NDATA references; the new NOTATION-attribute diagnostic is checked after both existing diagnostics. All three verdicts use the native DocumentType event location, not inferred token coordinates, and are deferred until the whole subset is recognized. Subsequent Read calls return false
without consuming input; Error state and the retained failure use the existing
reader failure mechanism. The old declaration diagnostic identity is unchanged,
including for NS10 negatives rmt-ns10-043/044.

XML 1.0 Fifth Edition [§4.6](https://www.w3.org/TR/2008/REC-xml-20081126/#sec-predefined-ent)
requires declarations of `lt`, `gt`, `amp`, `apos` and `quot` to be internal. In a
fully recognized subset, an external SYSTEM or PUBLIC declaration of one of those
exact general entity names (with or without NDATA) yields `Predefined general
entities must be internal.` after all three colon diagnostics. This includes an
ignored duplicate declaration and does not resolve any identifier. The verdict uses the same DocumentType location and is
not evidence that native parsing reaches this guard for every such declaration.

For a quoted internal declaration of one of these five names, the guard decodes
raw numeric CharRefs in EntityValue exactly once and streams the resulting units.
The complete replacement must be either the single expected character (`gt`, `apos`
and `quot` only), or one lexical [66] numeric character reference to the expected
ASCII character (all five names). Each unit of that final reference may itself
come from a raw numeric CharRef. Decimal and hexadecimal forms allow arbitrary
leading zeros; hexadecimal uses lowercase `x` and either case of A–F. Full
consumption is required. General references bypass EntityValue decoding and cannot
match either allowed form; they are not looked up or expanded. There is no further
rescanning or recursive expansion.

Any nonmatching value, including an empty literal, yields the unchanged diagnostic
`Invalid literal replacement for a predefined general entity.` only after complete
subset recognition and after all four higher-priority diagnostics. Only these five
names invoke the replacement check. It uses no heap/string allocation or growing
stack, bounds numeric accumulation by ASCII 127 for raw CharRefs and by the target
for the final reference, and stops on invalid units. The existing whole-subset `%`
exclusion and trusted native capture assumption still apply. This extension is
source-only, pending independent review and coordinator-authorized execution; it
establishes no new corpus result or non-DTD behavior.

### Decoded candidate notation-use NCNames (source only)

The candidate scanner distinguishes the notation Name after NDATA (XML 1.0
Fifth [76]) from each Name in an ATTLIST NOTATION list ([58]).
Namespaces 1.0 Third [4] and §7 require NCNames at both sites.
It reports `ColonInNDataNotationName` or
`ColonInNotationAttributeMember` before consuming the offending colon.
These appended codes preserve existing code ordinals and acceptance; ordinary
[59] Nmtoken enumeration colons remain allowed. A single scanner context also
preserves the existing PI-target and declaration-name messages and precedence.
Duplicate/losing declarations still undergo the same lexical parsing.

The paired decoded edition matrix attributes these codes specifically to
namespace constraints, not XML-alone syntax or notation existence/validity.
Earlier version, policy, unresolved-reference and resource gates remain in place.
QName handling, literals/defaults and the native guard are unchanged.
No corpus oracle, case selection or execution result is added. This is source
authorship only; independent review and coordinator-authorized verification remain
pending.

### Candidate general entity reference names

In the decoded candidate, a colon in the name of a general entity reference reports
`ColonInGeneralEntityReference` at the colon, before lookup or recording a bypassed
reference. This applies in element content, attribute values, ATTLIST defaults, and
EntityValue literals when the selected profile reaches named-reference parsing.
It identifies a namespace constraint, not an undeclared entity or an XML-alone
syntax violation. Numeric references are not rescanned at decode time; normal parsing
of a subsequently used replacement is unchanged. Parameter-entity references use a
separate path. This diagnostic adds no resolver access or execution evidence.

### Candidate system identifier fragments

In entity and notation declarations, the candidate reports `SystemIdentifierFragment`
after consuming the closing quote of a system literal containing a raw `#`. The
message and location are unchanged. A `#` in a public identifier or `%23` in a
system literal does not trigger the guard. The decoded matrix reports `unverified`:
this §4.2.2 prose error does not establish malformed literal syntax, a validity
judgment, or retrieval. Production guards and catalog selection are unchanged.

### Missing prior parameter-entity binding (source only)

Only a lookup miss after consuming the semicolon in the decoded candidate's
`ExpandReference` reports `MissingPriorParameterEntityBinding`. Rejection, message
and location are unchanged, as is the history of previously admitted PE references.
No unresolved occurrence is retained and no permission, lookup, expansion or
external-resource policy changes.

XML 1.0 Fifth Edition [69] PEReference references **VC: Entity Declared**, not
the **WFC: Entity Declared** attached to [68] EntityRef. The decoded nonvalidating
edition matrix therefore reports this diagnostic as `unverified`, after the existing
XML 1.1/profile and unresolved-reference gates. Missing prior binding alone gives
neither a normative syntax pass nor a validity verdict; it does not distinguish a
forward declaration from an absent one. This does not adjudicate independent
standalone constraints or other grammar failures. Lexical colon/malformed-reference,
placement, recursion and external-resource behavior, and the native reader, are
unchanged.

One original shows why the distinction matters: `ibm-not-wf-P69-ibm69n05.xml`
(`xmlconf/ibm/not-wf/P69/ibm69n05.xml`, 259 bytes, SHA-256
`784908e8a143541fa6271f3b6475b129d6669a05281c2c37009f1d9118246d0a`)
contains `%paaa;` at byte offset 158, before its declaration. Its comment calls
this a WFC, but the catalog uses `TYPE="error"`. The source ordering does not
change the catalog selection or establish an execution or standalone verdict.

### Known unparsed general-entity references (source only)

After a complete named general reference resolves to the effective first binding,
`ReadValueReference` reports `UnparsedEntityReference` for a known unparsed target
in content, instance attribute values or attribute defaults, including references
within internal general replacements. It throws at the saved opening ampersand
location and faults the input, before the external-parsed attribute guard or
`PushEntity`. The low-level `PushEntity` unparsed defense remains unchanged.
Existing XML 1.1 policy gates, unresolved-reference uncertainty, first-binding and
standalone handling retain their ordering and behavior. Raw EntityValue references
still bypass expansion; their distinct §4.4.9 `UnparsedEntityInEntityValue` check
is not attributed to this WFC.

After existing profile and uncertainty gates, the decoded edition matrix attributes
only `UnparsedEntityReference` to XML §4.1 **WFC: Parsed Entity** (`#textent`).
External-resource refusal and bypassed references receive no blanket attribution.
This adds no resolver access, selection changes, validity checking or execution
evidence; SDK and test gates remain unrun for this source-only change.

### External parsed general entities in attribute values (source only)

After a complete named reference and effective general-entity binding resolution,
`ReadValueReference` reports `ExternalParsedEntityInAttributeValue` for an external
parsed target in AttributeValue or AttributeDefault context, before pushing a frame.
The failure uses the saved opening ampersand location and faults the input. Nested
internal general replacements retain the attribute context. Existing XML 1.1 profile
gates run first; unparsed targets retain their existing rejection precedence. Raw
EntityValue references still bypass expansion. Content references, parameter entities
and external DOCTYPE declarations retain external-resource policy. No extra binding
lookup, resolver or I/O is introduced.

The decoded edition matrix attributes only this structured code to XML §3.1 WFC
**No External Entity References** (`NoExternalRefs`), after existing profile and
uncertainty gates. This is attributed WFC rejection, not external-resource refusal,
validity checking or evidence of external replacement processing.

Case selection is unchanged: even an explicitly selected E12 must pass the existing
recommendation/version/edition, namespace, ENTITIES and expected-category filters
before evaluation. In particular, non-`none` ENTITIES remains excluded by
`Selection.SkipReason`; selecting an ID does not override that admission policy.
E12's catalog row has effective `ENTITIES="none"`: its default references a
known external entity, but no external bytes are needed to diagnose that reference.
This source mapping does not establish a matrix execution or result.

### Raw EntityRef Names in DTD literals (source only)

[Namespaces 1.0 Third Edition §7](https://www.w3.org/TR/2009/REC-xml-names-20091208/#Conformance)
requires non-element/non-attribute tokens required by XML well-formedness to match
Name to match NCName. This includes the Name in XML 1.0 Fifth Edition
[68] EntityRef (`&Name;`), reached through [67] Reference in [9] EntityValue
and [10] AttValue. The guard checks only internal general entity replacement
literals and ATTLIST quoted defaults, including #FIXED defaults.

The shared literal reader exposes an in-place content slice. A bounded forward
scan visits raw ampersand/semicolon-delimited references and records a colon only
in a nonnumeric reference Name. Numeric CharRefs are skipped as complete source
units: CharRef-produced ampersands are never decoded or rescanned by this check,
and general entity references are never replaced or resolved. Native parsing owns
reference syntax. Failure to delimit any reference declines the entire subset
scan, even if an earlier diagnostic was accumulated.

Only complete subset recognition can yield
`DTD entity reference names must not contain a colon.` This is the lowest-priority
verdict, after all existing declaration/notation and predefined-entity diagnostics,
and uses the same native DocumentType location and sticky failure behavior.
Ordinary literal colons are not errors. SYSTEM/PUBLIC literals, comments and PIs
are not scanned for references. No structural forms, PE handling, size limits,
resolver policy or trusted-factory admission change. This source-only addition
asserts no SDK/test execution, corpus result or readiness approval; independent
review and coordinator-authorized verification remain pending.

Any percent character anywhere (even opaque content), conditional section,
unknown syntax, unsupported declaration form, incomplete construct, or subset
over 65,536 UTF-16 code units declines the **entire** check: no partial verdict,
new rejection or claim of general DTD namespace conformance. Under the extension
contract, recognized finite ELEMENT children/mixed models no longer cause delegation;
unsupported models, children depth excess and unknown ATTLIST types still do,
even with a colon-bearing declaration or NDATA reference before or after them.
Any percent still delegates, including PE syntax; no PE expansion or external
subset recognition is added. The scan is linear,
bounded and nonallocating; native parsing and creation of Value precede it and
are outside that bound. Existing external resolution denial remains unchanged.
These ATTLIST and ELEMENT extensions are implemented but not yet execution-verified. The historical matrix results do not establish any change in corpus outcomes from it.

Synchronous serializer reflection, context and explicit-metadata input routes
converge on these factories (string/character spans through TextReader; bytes and
byte spans through Stream). Async scalar and async-enumerable readers continue
to reject `AllowDtd=true` before reader creation; no async DTD support is added.
On the pinned runtime source (`b82454cad0aaaae3db2cf18fbf2cccc36e201ccc`), `XmlTextReaderImpl.ParseDtd` publishes `InternalDtdSubset`. `DtdParser` captures root-buffer text between the subset brackets, stops before parsing an external subset, and suppresses capture inside replacement frames. Numeric references retain their source spelling in the saved value. This is source evidence for that revision, not a contract for arbitrary `XmlReader.Value` implementations.

`NativeDtdExternalNameTests` distinguishes the XML [76] notation token from quoted identifiers on character, byte and short-read inputs. It does not require the referenced notation to be declared: that is a validity constraint, not a namespace well-formedness check. An actual external entity reference still goes through the existing rejecting resolver.

The historical archive-backed before/after production matrix changed exactly two observations: `rmt-ns10-043` (unused entity) and `rmt-ns10-044` (unused notation) changed from acceptance to the expected rejection. The Namespaces 1.0 Third Edition row now records 48 matches, three optional, and 2,534 not applicable. The XML 1.0 Fifth Edition row was unchanged, including its 316 mismatches; the full production comparison still exits 1.

## Native DTD namespace guard: compatibility/resource boundary

The synchronous reader's normalized-namespace duplicate guard now has a cumulative
URI-content work budget. This can reject otherwise legitimate DTD-enabled documents
with corrected bindings and repeated same-local-name attributes across siblings.
The budget is the positive native `Settings.MaxCharactersInDocument`, in UTF-16
code-unit work units; absent settings or native unlimited (`0`) uses a fixed
1,048,576 units (not an unlimited-work setting and not a new public option).

Each ordinal URI hash charges its string length before hashing (including a second
hash on dictionary insertion). Each non-reference, equal-length ordinal comparison
charges the sum of both lengths before comparing, including collision probes and
normalized declaration comparisons. Reference equality, null and unequal-length
checks require no content charge. Declaration comparison charges accumulate before
a correction exists but are enforced only once a differing normalized binding is
found; documents with no corrections acquire no new rejection limit. Once enabled,
the budget remains cumulative even after corrected scopes exit. Counters saturate
without overflow. Tag-local reference hits do not rehash URI content; tag-local
caches are released between tags, with no document-history cache or NameTable writes.

Exhaustion throws the distinct sticky `XmlException` diagnostic
`XML namespace comparison resource limit exceeded.` Subsequent `Read` calls return
false without consuming more input, with Error state. The conformance classifier
maps this to `resource-limit-policy` (not-run, never a syntax/duplicate pass).

This is a deterministic bound on charged URI-content work, not a general strict
linear-time claim: native parsing, names/prefix dictionaries, tuple/reference hash
probes, allocation and other operations are outside this counter. Standard library
ordinal hashes/comparers do not guarantee collision-free or worst-case constant-time
lookup; the custom URI comparer charges every content collision comparison rather
than relying on randomized hashing or Dictionary's special string-comparer fallback.
The small legitimate sibling fixture covers below/above-budget behavior and an
uncorrected control; it is not a stress/performance test or conformance certification.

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
[Suite source](https://www.w3.org/XML/Test/) · IBM readme (`corpus/w3c-20130923/xmlconf/ibm/ibm_oasis_readme.txt`, present locally only after downloading).

## Corpus tests with isolated outputs

Corpus facts use one shared original-byte fixture per test process. For local development,
stage the unchanged W3C archive once as `artifacts/w3c-20130923.zip` before building.
It is embedded into the test assembly only (not the shipping library). The fixture is
ignored, because the downloaded corpus remains unvendored pending redistribution review.
C# authenticates the exact pinned archive and extracts it once into a fresh private
system temporary directory; no checkout-local `corpus/` directory, network or Python
is required for the tests. The extracted fixture is retained in the temporary area,
not deleted by the tests. Existing external overrides still work: set
`STX_XML5_CORPUS_ARCHIVE` alone for another pinned archive, or
`STX_XML5_CORPUS_ROOT` for an existing extraction with adjacent `original.zip`.
Missing fixture data now fails explicitly rather than silently skipping corpus checks.
For a fresh checkout, use the existing pinned downloader once (the ZIP is downloaded
from W3C, not redistributed by this repository). From the repository root, after
building the workflow CLI:

```sh
mkdir -p artifacts
fixture_root="$(mktemp -d)"
tools/stx-workflow/target/release/stx-workflow --root "$fixture_root" fetch-conformance \
  --keep-archive "$PWD/artifacts/w3c-20130923.zip"
```

The downloader authenticates and extracts into the temporary root, not the checkout.
The regular CI path similarly stages its archive and legacy audit extraction under
`RUNNER_TEMP`. Subsequent local test runs need neither a download nor a Python process.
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

## Fast in-process W3C corpus regression

For routine parser development, the same pinned corpus is tested in C# without any
external runner. With the local fixture staged as described above, select all
corpus-backed C# tests (including syntax, validity, namespace round-trip and canonical):

```sh
unset STX_XML5_CORPUS_ROOT STX_XML5_CORPUS_ARCHIVE
dotnet test tests/System.Text.Xml.Tests/System.Text.Xml.Tests.csproj -c Release --no-restore \
  --filter 'Category=Corpus'
```

For repeat runs of an unchanged build, add `--no-build`. The test uses the same
in-process edition matrix, original bytes, pinned archive and catalog correction;
no decoded string substitutions or extra corpus copies. It inventories all 2,585
catalog cases across the 12 recommendation profiles and exercises the supported
Fourth and Fifth XML 1.0/Namespaces Third nonvalidating public byte-reader routes
(1,652 and 1,718 attempts, respectively). It asserts the ordered case identities,
coverage/execution categories, consumed input hashes and structured outcomes against
frozen signatures from the independently qualified `9a98880` ordinary reports
(SHA-256 `c94d2a0013f73cb9d724c2e2911e1651eb10c69db79cf26ce94c0c0ac2048051`
and `5ffcc8ed3a126d9613c1f10aec9be6728a11328d2f19e566eafb3f6c9b9316a1`).
The signatures are SHA-256 of UTF-8 lines in catalog order, with tab-separated
ordinal, ID, status, coverage status, execution status, input hash and outcome
(null is empty), LF terminated. Full per-case reports remain available under
`CorpusRepository.ReportRoot` for diagnosis. The additional C# checks exercise 35
pinned validity originals on ordinary/capped inputs (28 supported, seven dependency
policy exclusions); ten namespace originals across 30 stream/short-read/text routes
with exact writer bytes and stream/token re-reads; and 227 Second Form original
OUTPUT comparisons (225 matches and the two known historical mismatches retained
exactly). The latter checks reuse the existing independently accepted original
oracles rather than creating replacement golden XML strings.

`DiagnosticCorpusAuditTests` additionally runs the current historical diagnostic
transport selections in-process: 54 calls, including six expected no-report
exits, 24 ordinary/short-read report pairs and 45 selected original rows.
Exact independent source, catalog and span fingerprints bind the original
bytes; the actual reports must match the old observation, identity, metadata,
transport counter and parity contracts. Known staged private inputs are removed
nonrecursively; the reports are retained. The 27 CLI input/report-integrity refusals are also C# checks. Same-length
positive documents exercise the original identity fence without manufacturing
malformed XML. Four grouped `DiagnosticAuditContractTests` facts cover the old
historical metadata selftests and archived unmarked/marked routing checks. The
live route binds current on-disk assembly hashes; archived metadata checks do
not. The historical Python diagnostic gate has been retired. The surrounding
test runner replaces the old per-call subprocess deadlines; raw reports, refusal
receipts and TRX are retained.

`PublicDiagnosticCorpusTests` runs the separate current public diagnostic routes
on the existing sixteen pinned originals. `PublicDiagnosticCorpusAudit` checks
actual archive/source definition pins, raw recursive errors, independently
recomputed policy/rule evidence, 32 capped transport counters/flags and exact
cross-report metadata. It retains a report-only comparison JSON: the producer's
historical exit 1 remains unchanged, and report consistency never supplies
normative acceptance or authenticated execution/source provenance. Seven grouped
`PublicDiagnosticAuditContractTests` facts retain the former Python comparison's
legacy exception/routing generations, report shape, inert archive identity,
recursive cause and URI comparisons, independent rule/policy evidence, and malformed
metadata controls. Routing refusals precede definition and archive access. The
public Python verifier and its migrated import/selftest callers have been retired.

Policy exclusions, optional and unsupported profiles are not counted as parser
passes. `invalid` does not mean malformed XML for a nonvalidating reader. The quick
regression covers these finite syntax/validity/round-trip/OUTPUT operations, not
unrestricted normative, diagnostic or transport certification. The independent
report/rule and other specialist audits remain separate until equivalent C# assertions
for their broader contracts are verified. They are not required for routine tests.

## Classification

The manifest, its DTD defaults, nested xml:base attributes, XML version/edition, NAMESPACE and
ENTITIES metadata drive selection. EDITION refers to XML editions even for NS recommendations.
For a nonvalidating processor, valid and invalid documents must be accepted; not-wf must be rejected.
Optional-error cases, other editions, XML1.1, namespace-disabled and external-entity profiles are not-run.
Unexpected quota/external-policy rejections are not-run, never negative-test passes.
Missing/invalid catalog data and missing test files are harness errors, never passes.
Catalog entity resolution is local-file-only, contained beneath the corpus root, with symlinks rejected.
This assumes trusted, stable local corpus files: it is NOT a race-proof filesystem sandbox.

## Opt-in experimental canonical comparison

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

## Finite DTD-aware canonical OUTPUT

Separate source-only opt-in mode (no execution or pass claim):

```sh
dotnet run --project tools/XmlConformance -c Release -- --canonical-dtd \
  corpus/w3c-20130923/xmlconf/xmlconf.xml artifacts/canonical-dtd-selected.json \
  --case valid-sa-001 OUTPUT --case valid-sa-016 OUTPUT --case valid-sa-018 OUTPUT
```

This mode retains the exact selection, snapshot, raw-byte comparison, report and exit
contracts above. `--canonical` remains the DTD-free token route. The new mode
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
This finite mode emits all internal notations, sorted by Unicode scalar ordinal name,
inside `<!DOCTYPE declared-name [\n...]>\n` **before** all prolog PIs, as required
by `CanonXML2 ::= DTD2? CanonXML` (not at the original DTD's PI-relative position).
The declared DOCTYPE name is retained. Without notations no DTD is emitted.
PUBLIC whitespace is trimmed/collapsed; absent system identifiers remain absent.
Both identifier literals use single quotes, as the actual canonical grammar requires;
a public identifier containing an apostrophe is explicitly unsupported, not XML-escaped
or silently switched to double quotes.

No input base URI is available to the emitter. System identifiers are therefore eligible
only when already-normalized ASCII absolute HTTP(S) authority-root URIs (for example
`http://www.w3.org/`), with no credentials, percent escapes, query or fragment, and
exact equality to `Uri.AbsoluteUri`. Relative identifiers, non-root paths, other schemes,
non-ASCII and noncanonical spellings are explicitly unsupported, never guessed or fetched.
Existing candidate syntax errors (including forbidden system fragments) remain unchanged.
PUBLIC-only declarations require no invented system ID. PUBLIC plus eligible SYSTEM
uses `PUBLIC 'public' 'system'`; SYSTEM-only uses `SYSTEM 'system'`.
No identifier is dereferenced. This is not complete Second Canonical Form support.

Original corpus candidate identities below were obtained by hashing local files,
not by executing the evaluator. Paths are relative to pinned v20130923 `xmlconf/`;
input is `xmltest/valid/sa/NNN.xml`, expected OUTPUT is `xmltest/valid/sa/out/NNN.xml`.

| Original ID | Input SHA-256 | Expected OUTPUT SHA-256 |
|---|---|---|
| valid-sa-001 | `de65b0aef0514bd49ec2b2a415b0cc77c5af509ae0292111bb539f008a71fa0b` | `cb80096267f115dc1bf811dc7a6297fa988cd00e80124eee3afbdf366f8be191` |
| valid-sa-016 | `5d5c7afef797d84876ee6275566f977dd87f1d1bb70be31404928041bf9f837f` | `bb34b16a5dcbfa2d7b9553cfd81c77d38c621aff73d751f38e312e1049595a84` |
| valid-sa-018 | `6439222060b97bb670285371dcbd0259c263e01eb2d37a1d766c1c0739f607e2` | `b8f9f3c5f7f3442003452390eb8233f2fa48e521dae5db0f33dcd10c2aabda80` |

Original notation samples inspected directly (input / expected bytes and SHA-256):

| ID | Bytes input / OUTPUT | Input SHA-256 | OUTPUT SHA-256 |
|---|---|---|---|
| valid-sa-069 | 93 / 62 | `66e4c40d6eda52f783783480d85929f3bc145fdb4f059d159c70a707d6b720d2` | `c1226c652433e38594c91e99c5a6106a7ac9891dbf613bad47c8a1c7c59ba007` |
| valid-sa-076 | 192 / 116 | `92e3fdfc55940f38c1fab2e5c8fa982c97d62161df38e2a708c6744df2aab738` | `4e6d5789a7013d88efe65ba0dc08c28ca2a2959d18df4c44fc3d7790cd5f5b16` |
| valid-sa-090 | 150 / 62 | `793f6032c33f4fafa13f93e20568172147c80590b74aca8f020447f47ad06804` | `c1226c652433e38594c91e99c5a6106a7ac9891dbf613bad47c8a1c7c59ba007` |
| valid-sa-091 | 181 / 78 | `c0747b2aa09bbb96d70b03bfba6a9585e32b61492a4fa2c858d5d4439f0b3278` | `ee16ad8c52f9962cba4e388546d63de7c45c6e79f12aa322b1597544822cb5a9` |

The inspected `sun/cxml.html` is 5683 bytes, SHA-256
`a75352767f0b5725b8586dff2939f795cb221ffa199398b17693e56e5d7bb8fc`.
These are file identities, not evaluator passes. Notation output uses the same byte-capped
writer as every other emitted byte (4 MiB/file and 64 MiB aggregate in the harness;
64 MiB direct-render input cap). Decoded limits remain 16 Mi document / 1 Mi entity
characters and depth 64. OUTPUT3 remains unrun and UTF8 emission (`--canonical`) is unchanged.

No SDK, test, build or candidate execution evidence is asserted here. Fresh independent
source review and coordinator-authorized verification remain required, including
unresolved content/attribute references, defaults, quotas, PI ordering, sorting,
identifier normalization and explicit unsupported identifier controls.

## Opt-in edition matrix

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

## Opt-in finite schema validation

Source-only implementation; no SDK execution or acceptance evidence is asserted:

```sh
# suite-root is an existing local extraction of w3c/xsdtests at the pin below.
dotnet run --project tools/XmlConformance -- --schema-matrix suite-root new-schema-report.json \
  --version 1.0 --edition 2 --schema addA003 addA003 \
  --schema abstract00101m abstract00101m \
  --instance abstract00101m abstract00101m1_p \
  --instance abstract00101m abstract00101m1_n
```

This is a tool-only System.Xml XSD validator, not a serializer API, schema export,
backend adoption, complete suite runner or certification. The authenticated pin is
`w3c/xsdtests@7bc3365c652a322f3d762021b3879eb92dae7e30`. Bounded HTTPS reads of
`suite.xml`, `common/introspection.testSet`, and `msMeta/Additional_w3c.xml`
established the real testSet/testGroup/schemaTest/instanceTest structure and
xlink document references. Runtime performs no network access. Exact reviewed group names map uniquely to
metadata: `addA003`/`addA005` to `msMeta/Additional_w3c.xml`, and
`abstract00101m` to `sunMeta/ElemDecl.testSet`. Metadata is authenticated and loaded
only after that mapping, so a SUN-only selection does not require MS metadata.
The MS and SUN metadata and all six selected fixture files use SHA-256
identities from the embedded `schema-suite-provenance.json`, selected by exact pinned
upstream URL. There is no separate manual hash inventory to drift. Missing/duplicate pins,
invalid digests or a different upstream commit fail closed. The four MS files were
reacquired over immutable raw HTTPS; receipts and historical comparisons were retained
from local MS acquisition and summarized in that embedded provenance record.
Arbitrary local XML or caller-supplied digests cannot impersonate pinned metadata.
This authenticates only selected files, not the entire extraction.

Only groups `addA003` (expected-invalid schema), `addA005` (valid schema and
instance), and SUN `abstract00101m` (valid schema, explicit positive and negative
instances) are reviewed and admitted. Other uniquely selected tests fail closed as
policy, not passes. Selection is exact and unique within the explicit group and
schema/instance kind. Each durable result includes Group, Kind (schemaTest or
instanceTest), and Test, including unsupported and error results; together with the
report pin/version/edition these identify the selection without schema/instance name
collisions. See [Second Edition adjudication](XSD-PROFILES.md#selected-second-edition-adjudication)
for historical expectations and actual fixture features. Every invocation requires a version and edition; only XSD
1.0 Second Edition executes. Valid version/edition combinations are 1.0/1,
1.0/2 and 1.1/1; all other combinations are command errors. XSD 1.0 First Edition
and XSD 1.1 are explicitly unsupported, never passes. Applicable expected
records must be unique, have valid/invalid validity, and be unqualified or match
the explicitly selected version/edition exactly; missing/ambiguous outcomes never
receive an invented default. More complex qualifier syntax is not interpreted.

Schemas compile independently before any instance evaluation. Expected-invalid
schema success is reported in the schema phase, never as an invalid-instance
witness. An invalid or expected-invalid schema prevents instance evaluation.
Instances receive a separate well-formedness preflight and XSD validation with
fixed `ProcessIdentityConstraints | ReportValidationWarnings` flags. Inline schemas,
instance schemaLocation fetching, DTDs and external entities are disabled. Warnings
are policy failures, not validity failures. Missing files are harness errors with a
missing-dependency diagnostic; unsupported, policy and harness-error results cannot
become negative passes. All schema documents are authenticated and preflighted before any are admitted
to the schema set. Dependency graphs (include/import/redefine) fail closed, even
local ones: no dependency bytes have been approved. A future
extension must explicitly authenticate and bound the entire local graph before
compilation, without enabling general resolver access.

System.Xml schema compilation has no reliable in-process CPU/memory deadline.
Therefore only the exact trusted, reviewed finite fixtures above execute; this is
not an arbitrary-schema sandbox. Do not broaden the approval map without complexity
review (or a separately designed isolated resource-limited worker). Files and linked
ancestors use MatrixSnapshot containment checks: no out-of-root paths or links,
4 MiB/file, 64 MiB aggregate snapshots. At most 16 unique selections are allowed;
selection names are bounded to 128 characters, edition to 32, and XML document
characters to 4 Mi. Reports are capped at 64 MiB before exclusive creation; existing
reports are never overwritten. These are not total process allocation guarantees.
Trusted stable files are required; filesystem races are not sandboxed. Exit 0 means
all selected results passed, 1 means a selected result did not pass, and 2 means
command/authentication/catalog/report failure. No schema-export, full W3C suite,
invalid-instance execution evidence or readiness claim follows from this source.
Fresh independent source review and coordinator-authorized execution remain required.

## Opt-in original selected diagnostics

Run the original seven-case diagnostic comparison against a fresh report path (the eighth and ninth, 007/008, require the explicit overlay below):

```sh
dotnet run --project tools/XmlConformance -- --diagnostics \
  corpus/w3c-20130923/xmlconf/xmlconf.xml artifacts/selected-diagnostics.json \
  --case not-wf-sa-102 --case o-p26fail1 --case o-p26fail2 --case rmt-ns-e1.0-13c \
  --case rmt-ns10-043 --case rmt-ns10-044 --case rmt-ns10-012
```

Add the standalone `--transport-parity` flag to the command above to retain the
usual MemoryStream baseline and additionally run each engine on independent,
nonseekable streams capped at 1 and 7 bytes per read. Without this flag the CLI
and report shape are unchanged. Duplicate flags are rejected.

Only selected reports add per-case `TransportParity`: four records with `Engine`,
`MaxReadSize`, `BytesDelivered`, `ReadCalls`, `Observation` (the existing schema),
and `MatchesBaseline`. Matching compares outcome, category, structured code,
exception type, line and column exactly, plus the optional `PublishedElements`
record when present, not message, HResult, source URI or entity ID. Exit 0 additionally requires every transport observation to be exactly
`normative-rejection-corroborated` and match its same-engine baseline. Matching
policy/quota/harness errors or unclassified native rejection cannot pass.
Counters include read requests (including zero-length and EOF requests) and actual
bytes delivered; rejection may stop before all bytes are consumed. The original
authenticated bytes are unchanged. Array, span and single-byte reads share the
cap; inherited read helpers cannot access an uncapped backing stream. Seeking is
unsupported and positive-length reads return zero only at actual EOF.

This is finite synchronous transport/diagnostic evidence, not genuine async I/O,
cancellation, every possible split, performance, UTF8 token API, backend adoption
or certification evidence. In the six-case run, all 24 short-read observations matched their same-engine baselines. For 043 and 044 the production guard reported line 3, column 11 (the DocumentType event); the experimental parser reported line 5, columns 11 and 13 respectively (the offending colon). These are observations, not required diagnostic positions. The compiled CLI regression also exercises overlay selection, input drift and preservation of existing reports.
Snapshot custody, bounded buffering and exclusive report creation remain unchanged.

### Opt-in original CharData cases: 025/026/029 (source only)

Select explicitly with `--case not-wf-sa-025 --case not-wf-sa-026 --case not-wf-sa-029`.
Existing cases and explicit CI lists are unchanged. XML 1.0 Fifth Edition
§2.4 [14] forbids raw `]]>` in character data; a longer bracket run pins
only its final two brackets and `>`, not the preceding bracket.

Authenticated directly from the shared primary archive
`/home/chase/Coding/CSharp/Personal/Libraries/System.Text.Xml/corpus/w3c-20130923/original.zip`:
SHA-256 `f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb`.
Catalog member `xmlconf/xmltest/xmltest.xml` SHA-256 is
`f4b3f9b7a2200f53a35cf4995da12aa851e196fcd517d90d93ff00480ce89102`.
Members below are `xmlconf/xmltest/not-wf/sa/NNN.xml`, retaining CRLF.
Explicit TEST attributes are TYPE=not-wf, ENTITIES=none,
ID=not-wf-sa-NNN, URI=not-wf/sa/NNN.xml, SECTIONS=2.4 [14];
DTD defaults add NAMESPACE=yes and RECOMMENDATION=XML1.0, with no VERSION/EDITION.

| NNN | Bytes | Input SHA-256 | Effective attribute SHA-256 | Raw offset/length |
|---|---|---|---|---|
| 025 | 16 | `4be90368f0a9acfb3b102c65ba0ea99852a6ad2a0c30769b005e42a4cc2893e4` | `7ecc2b634ca1b6e16b88ebc97b1abe6fd21a4c823c0e771ed346479302f46480` | 5/3 |
| 026 | 17 | `9db3402d9d62b52f23f83c5c87267fe965567471f00620901e5530210b6450b6` | `144874ec5061bc96cfd5fdd9279d9371d50c281a16efc56a72968518d384689c` | 6/3 |
| 029 | 23 | `20a1018ff90a2b9752b392bff19cf341516cee34836e7d85bc5c50bb52b3d5af` | `c92862ab752cf37cb3b531007f4acd12fd3e567e9ccab4fd80abffff0b24a180` | 9/3 |

The category `raw-cdata-close-in-character-data` requires candidate
MalformedDocument plus the owned message `']]>' is forbidden in character data.`.
Generic native System.Xml rejection remains unclassified and prevents exit 0;
no localized/native generic message is granted normative credit.

Only these three selected IDs automatically add the optional per-case `Utf8Span`
record. It executes the actual shipping Utf8XmlReader with defaults, one unchanged
byte span and one final Feed call. It records Engine, Outcome, actual exact
ExceptionType/Message, Consumed and BytesProcessed. Corroboration requires exact
ordinary System.FormatException (not a subclass), exact message
`Raw ]]> is forbidden.`, and both counts equal to oracle offset + 3 (8/9/12).
Unexpected success, policy/quota rejection, wrong exception/message or either
wrong count fails. This record is additional evidence only: it cannot replace
missing native corroboration. The four existing capped-stream transport records
still concern only the two stream engines and retain their baseline gates.

Only when `--transport-parity` is also supplied, these three pinned IDs add
`Utf8FeedSplits` (otherwise omitted, as for all other IDs). Every split from zero
through the authenticated byte length runs a fresh shipping default Utf8XmlReader:
17, 18 and 24 attempts respectively, 59 total when all three are selected. The
prefix is fed nonfinal; only successful consumption of the entire prefix permits
the remainder to be fed final. A failed prefix is never retried, and prefix
underconsumption cannot pass. No other feed partitions are attempted.

Each record contains `Split`, actual `FeedPhase` (`first-nonfinal` or
`second-final`), `FirstConsumed`, nullable `SecondConsumed` (null when not attempted),
absolute `TotalConsumed`, `BytesProcessed`, actual `ExceptionType`/`Message`, and
`Outcome`. Corroboration requires the same exact FormatException and message as
`Utf8Span`. With detection endpoint offset + 3 (8/9/12), splits at or beyond that
endpoint must fail in the first feed with that exact count and no second feed;
earlier splits must consume the whole prefix and fail in the second feed with
endpoint minus split bytes consumed. TotalConsumed and BytesProcessed must both
equal the endpoint. Exit 0 additionally requires all byte-length + 1 records in
split order and every outcome corroborated. These records do not replace or
relax the single-span, native/decoded baseline or capped-stream gates. This is
finite two-feed evidence, not every partition or general transport parity.

With `--transport-parity`, each of these three authenticated IDs also adds one
optional `Utf8Sequence` observation (omitted otherwise and for every other ID).
A fresh default shipping Utf8XmlReader receives one final ReadOnlySequence<byte>
feed. Its chain alternates empty and single-byte slices of the original array,
including empty start/end segments; no bytes are cloned. `Length` and
`SegmentCount` report the actual supplied sequence (33/35/47 segments for these
16/17/23-byte inputs). The record also reports nullable position-derived
`Consumed`, `BytesProcessed`, exact `ExceptionType`/`Message`, and `Outcome`.

A consumed position must reference an actual segment object in the supplied
chain with an index from zero through that segment's length. Default, foreign
(including coincident RunningIndex) and invalid-index positions yield no offset
and `invalid-position-mismatch`; offset validation is outside the parser catch
and cannot masquerade as a parser exception. Corroboration uses the same shared
exact raw-close exception predicate as the span and split observations, with
Consumed and BytesProcessed both equal to the detecting endpoint 8/9/12, not
full input consumption. Exit 0 requires this observation to be present and
corroborated whenever applicable, in addition to all previous gates. This finite
sequence shape does not establish general segmentation or backend parity.

Archive/attribute inspection is not parser execution. No SDK, tests, build,
conformance acceptance or readiness is asserted; fresh independent source review
and coordinator-authorized verification remain required.

### Opt-in tenth original: not-wf-sa-074 (source only)

Select separately with `--case not-wf-sa-074`, optionally with
`--transport-parity`; do not add it to the existing explicit CI pass lists.
The authenticated ZIP SHA-256 is
`f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb`.
Member `xmlconf/xmltest/not-wf/sa/074.xml` is 79 bytes (CRLF), SHA-256
`71c02ff05652c206803bc2d2051fae75210bcfb5921dc6be448ef32c77051c5f`.
Catalog member `xmlconf/xmltest/xmltest.xml` has SHA-256
`f4b3f9b7a2200f53a35cf4995da12aa851e196fcd517d90d93ff00480ce89102`.
Its explicit attributes are TYPE=not-wf, ENTITIES=none, ID=not-wf-sa-074,
URI=not-wf/sa/074.xml and SECTIONS=4.3.2; defaults add NAMESPACE=yes and
RECOMMENDATION=XML1.0, with no VERSION/EDITION. The effective attribute hash is
`28206d87fe9ca865bd0507b113a18be851c76fc70a3951619a814671b96aa47a`.

XML 1.0 Fifth Edition section 4.3.2 requires parsed entity replacement text to
match content. Entity `e` contains `</foo><foo>`: matching names in the combined
document do not permit closing a caller element from inside an entity invocation.
The oracle pins the leading `</foo>` at raw byte offset 29, length 6, not a parser
coordinate. Category `parsed-entity-content` requires the candidate's owned
end-element/entity guard, EntityBoundaryMismatch code, actual throw-site
`IsInGeneralEntityReplacement=true` and positive `EntityId`. Unknown evidence,
an ordinary document mismatch, policy rejection or generic native exception is
not corroboration. No native entity evidence is synthesized.

For this case the report includes nullable throw-site evidence when available;
short reads compare that evidence, source URI and entity ID as well as the usual
fields against their own engine baseline. Production EOF remains `accepted` and
therefore exit 1, even if the candidate corroborates the normative rejection.
No runtime result is asserted here: independent review, final milestone tests,
selected CLI/short-read checks and separate build remain pending coordinator gates.
The previous nine oracles and explicit CI selections are unchanged.

### Eighth original: hst-lhs-007

The pinned W3C `original.zip` archive (`corpus/w3c-20130923/original.zip`) was authenticated as SHA-256
`f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb`.
Its `xmlconf/eduni/misc/ht-bh.xml` catalog has SHA-256
`ef18c32b7867c63ab08caf6e8fd6ce7cad08939378b3fc161443b6e34ae986c3`.
Effective TEST attributes are ID=hst-lhs-007, URI=007.xml, SECTIONS=4.3.3,
TYPE=not-wf, RECOMMENDATION=XML1.0, ENTITIES=none, NAMESPACE=yes; no VERSION/EDITION.
Their oracle-format digest is `cca210e0893de76af4258a8e5d940985cd95e007a4ca9f15dfd2d6d73253d153`.
The original 51-byte `eduni/misc/007.xml` has SHA-256
`0fcc1fc486096eda1651958a907dfaa8c10c9602ba2c0e506dd4db19853d68ce`.
Raw span 33/10 pins the declaration value `iso-8859-1`, paired with the
physical initial bytes `EF BB BF`. XML 1.0 §4.3.3 supplies the contradiction rule,
not EncodingDecl syntax or an inferred diagnostic location.

The raw manifest wrongly uses `eduni/namespaces/misc/`. Selecting 007 requires
an explicitly supplied `--overlay <local-json>` through existing bounded custody,
with `FromBaseUri` = `eduni/namespaces/misc/`, `ToBaseUri` = `eduni/misc/`,
the pinned `ManifestSha256`, and a nonempty `Reason`. No implicit correction occurs.
Add `--case hst-lhs-007`; optionally add `--transport-parity` for the same two
byte-reader baselines and four capped routes. Category `encoding-bom-conflict`
requires candidate `InvalidEncoding` plus the owned phrase
`XML encoding declaration contradicts the byte-order mark or signature.`;
production requires `The XML encoding declaration conflicts with the UTF-8 byte order mark.`.
Unsupported encodings, quotas and arbitrary decoder failures cannot corroborate it.

Only the 007/008 rows add `DecodedControls` (008's decoding and expectations are specified below). For 007 these are two actual TextReader runs, independently
using strict UTF-8 decoding after verifying and skipping exactly the three BOM bytes.
Each records `Engine`, `DeclaredEncoding`, `RootName`, `Eof`, `Outcome`.
Exit 0 additionally requires observed `iso-8859-1`, `x`, true and
`accepted-decoded-control` from both runs. Mismatches/errors fail closed.
These controls retain the declaration without rewriting XML; they are reported
separately and establish neither byte parity nor corpus acceptance. The previous
seven row schemas, validation and oracles remain unchanged. In the compiled run, both byte readers rejected the original with the expected cause, while both decoded controls reported `iso-8859-1`, root `x` and EOF. Release CI runs the combined verifier against the retained original archive.

### Ninth original: hst-lhs-008

Independently inspected in the same authenticated original ZIP, catalog
`xmlconf/eduni/misc/ht-bh.xml` retains SHA-256
`ef18c32b7867c63ab08caf6e8fd6ce7cad08939378b3fc161443b6e34ae986c3`.
Effective TEST attributes are ID=hst-lhs-008, URI=008.xml, SECTIONS=4.3.3,
TYPE=not-wf, RECOMMENDATION=XML1.0, ENTITIES=none, NAMESPACE=yes; no VERSION/EDITION.
Their oracle-format digest is `7789453dd3ec42363a55e640dae4e8cec8f4c1a5925b1cd1b5b5d9de5ff10084`.
Original `eduni/misc/008.xml` is 86 bytes, SHA-256
`b79f9e33fed1756114406089b89d7dd77edd7d5e10512703c6d35cd1281f8783`.
Physical BOM `FE FF` and raw span 62/10 pin `utf-8` encoded in UTF-16BE.
XML 1.0 §4.3.3 supplies the contradiction rule, not declaration syntax.

Add `--case hst-lhs-008` with the same explicitly supplied misc overlay as 007;
there is no implicit base repair. Add `--transport-parity` to compare both engine
baselines and both 1/7-byte capped routes per engine. Candidate corroboration
requires `InvalidEncoding` plus the owned contradiction phrase specified for 007.
For 008 only, production requires exactly the owned guard phrase
`The XML encoding declaration conflicts with the byte order mark.`
The UTF-8-specific production cause remains required for 007. An unmarked
signature guard, generic decoder error, policy refusal or native short-read
failure before the owned guard cannot corroborate 008; do not infer a cause.

008 uses the same optional `DecodedControls` schema: two actual TextReader runs
strictly decode UTF-16BE after verifying and excluding exactly the two BOM bytes.
They preserve the declaration spelling `utf-8` without rewriting XML. Exit 0
additionally requires both controls to observe `utf-8`, root `x`, EOF true and
`accepted-decoded-control`. These character-only controls prove neither byte
parity nor corpus acceptance. Other rows and historical oracles remain unchanged.
On the pinned original, both byte readers reported their specific contradiction on the ordinary stream and on both capped streams. Both character-only controls reported `utf-8`, `x` and EOF. This distinguishes physical encoding from declaration metadata on this fixture only.

### Opt-in original: rmt-e2e-61 (source-only addition)

Select with `--diagnostics <manifest> <new-report.json> --case rmt-e2e-61`
(and optionally `--transport-parity`). No overlay is needed. This does not add a
case to existing CI lists. No .NET execution is claimed for this addition.

Source custody is the exact primary archive
`/home/chase/Coding/CSharp/Personal/Libraries/System.Text.Xml/corpus/w3c-20130923/original.zip`,
SHA-256 `f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb`.
Its `xmlconf/eduni/errata-2e/errata2e.xml` has SHA-256
`e0b9d33d9e7785e905c26f07ebccfc0091d92453528730c25bd9aa58e3c762ee`.
Effective TEST attributes are ENTITIES=none, ID=rmt-e2e-61, NAMESPACE=yes,
RECOMMENDATION=XML1.0-errata2e, SECTIONS=E61, TYPE=not-wf, URI=E61.xml;
no VERSION/EDITION. ENTITIES and NAMESPACE are DTD defaults, not explicit
attributes. Expanding the archived manifest with its archived DTD/entities gives
oracle-format SHA-256
`ff9a87f8a0ace5a5efa5e1768f5e8f367b8da9fd7f60fc10ba8c0a3ad07bf505`.
Archived `xmlconf/testcases.dtd` has SHA-256
`744e7883f048444f77a4b2490281a022c3e50106764d2353109bdfdd8847d2fd`.

`eduni/errata-2e/E61.xml` is 48 bytes, SHA-256
`ff6abbe1012405bf727942aacac975423362e809e4641ad38fab1d282d4cd8ea`.
The runner checks the ASCII `<?xml` byte prefix (therefore no physical BOM)
and raw offset/length 30/6 spelling `UTF-16`. XML 1.0 Fifth Edition §4.3.3
requires UTF-16 entities to begin with a BOM and bytes to match the declaration.
Category `encoding-declaration-byte-mismatch` is deliberately distinct from
`encoding-bom-conflict`: there is no physical BOM to contradict here.

Candidate attribution requires exact `InvalidEncoding` plus owned phrase
`Generic UTF-16 requires a matching byte-order mark.` (allowing only the existing
XmlException location suffix convention). Source chain: CandidateXmlReader's
declaration completion calls XmlStreamTextReader.CompleteEncoding; its generic
UTF-16 branch calls Fail, which calls ParserInput.Throw with InvalidEncoding.
The generic contradiction phrase, code alone, decoder failure or policy refusal
cannot corroborate this category. For this original only, the native byte route
records `NativeResourceTextMatch: "Xml_MissingByteOrderMark"` if a top-level
`XmlException` at 0/0 exactly matches the pinned English resource string.
See [`CheckEncoding` and `ThrowWithoutLineInfo`](https://github.com/dotnet/runtime/blob/b82454cad0aaaae3db2cf18fbf2cccc36e201ccc/src/libraries/System.Private.Xml/src/System/Xml/Core/XmlTextReaderImpl.cs)
and [`Strings.resx`](https://github.com/dotnet/runtime/blob/b82454cad0aaaae3db2cf18fbf2cccc36e201ccc/src/libraries/System.Private.Xml/src/Resources/Strings.resx).
This identifies a text match, not the resource ID or throw site of a live exception.
Different or localized wording yields no marker. The marker must agree across
capped reads but does not change the category or confer corroboration; a native
unclassified observation still prevents exit 0.

Transport parity reuses both ordinary-stream baselines and independent 1/7-byte
capped streams per engine, retaining delivery counts and actual diagnostics.
Oracle byte spans are not parser positions. There are no decoded controls for
this case, no rewritten bytes, and no decoded acceptance claim. Archive inspection
and source review establish pins and intended classification only, not executed
parser behavior, replacement-backend readiness or conformance certification.

### Explicit E27 malformed UTF-8 diagnostic (source-only addition)

Select only with `--case rmt-e2e-27` in the existing `--diagnostics` command;
optional `--transport-parity` retains ordinary and 1/7-byte capped Stream observations.
No default CI selection or decoded TextReader control is added.
The original `eduni/errata-2e/E27.xml` is 56 bytes, SHA-256
`65a9c205013317498d5c20db00c7cd9df7a00fadc442fafa72d7206648a04edb`;
effective TEST attributes SHA-256 is
`6d755e8cba262df1fda4b1baa190839129b571f92bd55cd7e318ee936fd10d19`.
Archive and errata2e catalog pins are the same as E61 above. Before execution,
the runner checks the six raw octets `ED A0 80 ED B0 80` at zero-based offset 43,
length 6, in addition to the whole-file, effective-attribute and path pins.
These surrogate-code-point triplets (CESU-style bytes) are not valid UTF-8 for
a supplementary scalar and are not replacement characters. XML 1.0 Fifth
[§4.3.3](https://www.w3.org/TR/2008/REC-xml-20081126/#charencoding) requires a
fatal error for illegal byte sequences in the determined encoding.

Category `malformed-utf8` requires the experimental Stream route, structured
`InvalidEncoding`, the owned message `Invalid or truncated XML byte sequence.`
(with only the existing XML location suffix allowance), and an immediate exact
`System.Text.DecoderFallbackException`. Code alone, generic rejection, unsupported
encoding, policy/quota refusal or a nested-but-not-immediate decoder exception
cannot corroborate it. The report adds optional `DiagnosticBasis` on that match
and `ImmediateInnerExceptionType` for E27 exceptions; parity compares both fields.
The actual message/code/type and parser-reported coordinates remain recorded.
Neither those coordinates nor a decoder buffer index is asserted to identify
byte 43: the six-byte span is independent source evidence, not parser location.
Native rejection remains `rejection-unclassified` absent independently qualified
provenance; no localized native message is promoted to category evidence.
Consequently native generic rejection prevents overall exit 0 even if candidate
corroboration and transport parity succeed. This addition claims no executed
behavior, exact diagnostic byte offset, certification or backend readiness.

An optional `--overlay <local-json>` uses a bounded, checked snapshot within the
catalog root. At most 32 unique IDs must each resolve once in both the catalog
and the separately owned `DiagnosticOracle`. The manifest digest, resolved relative
input path, original byte length/hash and oracle byte-span bounds must agree before
execution. Catalog attributes are retained verbatim and checked against the supported
negative profile (`not-wf`, namespace-aware XML 1.0 Fifth target, no required external
entities). The runner also checks the digest of the selected test's effective
attributes, including catalog DTD defaults. Included catalog entities are
bounded local snapshots, not independently authenticated corpus provenance.

Both engines consume the same immutable original-byte snapshot independently:
production secure Stream reader and decoded experimental `CandidateXmlReader`, not
the UTF8 token API. No input rewriting or synthetic diagnostic probes occur.
Results distinguish acceptance, corroborated normative rejection, wrong-category
rejection, unclassified rejection, unresolved references, policy, quota and harness
errors. Actual exception type, structured code when available, HResult, message and
reported line/column/source/entity coordinates are retained. Production exposes no
structured syntax code here; its generic XML rejection remains unclassified.
Oracle offsets/spans describe original bytes, not an invented parser location.

Category matching is deliberately narrow: the first three originals target invalid
version numbers, the fourth a reserved `xmlns` element prefix. The two added NS1.0
originals (043/044) target `colon-in-dtd-declaration-name`. Their actual ENTITY
and NOTATION declaration Names contain `a:b`: one-byte raw colon spans are 97/1
and 99/1 respectively. The 044 comment and catalog prose incorrectly say entity;
its markup is NOTATION, not an NDATA reference. Oracle pins cover original bytes
and effective TEST attributes (NS1.0, NE08, not-wf, default ENTITIES=none and
NAMESPACE=yes, no VERSION/EDITION). Existing admission filters admit both IDs.
Candidate classification requires `ColonInDtdDeclarationName`, independent of message text.
The candidate stops before consuming the colon in a general entity, parameter entity, or
notation declaration name. This identifies a namespace NCName violation, not malformed
XML in a namespace-unaware profile. It does not classify references, PI targets, or QNames.
Production classification still requires its owned declaration guard message, never a
generic native error or the distinct NDATA-reference guard. Its native DTD event
coordinates are not the declaration token location. These additions preserve the
previous four oracles and observation/report schema; no new execution is claimed.
The seventh original, `rmt-ns10-012`, is authenticated from the pinned W3C
`https://www.w3.org/XML/Test/xmlts20130923.zip` (SHA-256 above), inspected locally
from `corpus/w3c-20130923/original.zip`. Its catalog pin is
`c853f87e10180879e95bd1f924e91c9abd3d277acb654259d4479094dcb4d54e`;
effective TEST attributes are ID=rmt-ns10-012, URI=012.xml, RECOMMENDATION=NS1.0,
SECTIONS=1, TYPE=not-wf, ENTITIES=none and NAMESPACE=yes, with no VERSION/EDITION.
The original `eduni/namespaces/1.0/012.xml` is 472 bytes, SHA-256
`4dede8c9498eadf6d39dbec5f1afa489d5ef6df95b9a1bdc4d453bb99344671b`.
Its span 450/6 is the actual second attribute name `b:attr` on `bar`, not the
DTD declaration. XML 1.0 Fifth §3.3.3 normalizes the NMTOKEN `xmlns:b` value to
`urn:xyzzy`; Namespaces 1.0 Third §6.3 then forbids the duplicate expanded name.
Category is `duplicate-expanded-attribute`. Candidate classification requires
`MalformedDocument` and exactly the owned phrase `Duplicate expanded attribute name.`;
production requires `Duplicate expanded XML attribute name.`. Lexical duplicates,
invalid namespace declarations, native generic rejection and resource refusal do
not corroborate this category.

The additional original `rmt-ns10-042` targets `colon-in-pi-target`.
Its primary ZIP member `xmlconf/eduni/namespaces/1.0/042.xml` is 69 bytes,
SHA-256 `2ff7553efa457354141c5f61a7560112f22b528203ecd052d298da9eebfaa8e2`;
raw span 51/1 is the colon in `<?a:b bogus?>`. The shared primary archive
and `rmt-ns10.xml` hashes above were authenticated directly. Effective attributes
are ENTITIES=none, ID=rmt-ns10-042, NAMESPACE=yes, RECOMMENDATION=NS1.0,
SECTIONS=NE08, TYPE=not-wf, URI=042.xml (no VERSION/EDITION); their canonical
hash is `c8d9e6db27fd4ff120b9d65dcbc57eb1015bec4c37d55a069618b8297794ac9d`.
Namespaces 1.0 Third [4] NCName and §7 require PI targets to be NCNames;
this is not malformed XML-alone Name syntax. Only candidate structured code
`ColonInProcessingInstructionTarget` corroborates this category. The PI-only
lexer guard preserves the unconsumed colon location in document and subset paths,
including `xml:foo` before XML declaration dispatch. Ordinary names, PI data and
reserved `xml` handling are unchanged. Matrix classification applies only to its
existing paired namespace-aware processing profile and preserves earlier gates.
Generic native rejection remains unclassified: selecting 042 can therefore return
exit 1 despite candidate corroboration. No native attribution, new success
threshold, SDK execution or behavioral verification is claimed here.

Only 012 adds optional `Observation.PublishedElements` with `Count`, `LastName`,
`RootNamespaceA`, `RootNamespaceB` (omitted, not null, on the previous six).
Count includes only Element nodes successfully returned by Read, LastName is the
actual Name, and root values come from real GetAttribute("xmlns:a"/"xmlns:b"),
not LookupNamespace. Corroboration requires the correct category AND count=1,
LastName=foo, and both values exactly urn:xyzzy. Otherwise a matching-category
rejection is `rejection-publication-mismatch`, never a pass, even when all routes
agree. Both readers returned `foo` with both declaration values equal to `urn:xyzzy`, then rejected without returning `bar`. All 28 short-read observations across the seven originals matched their same-reader baseline. The previous six cases retain their report shape.

Only an identified
library guard message (and the matching structured code on the decoded reader)
can corroborate a category. A generic parser rejection, including unknown or
localized platform wording, does not establish which rule was enforced. Policy and quota outcomes
never count as normative rejection. This conservative report can therefore remain
unadjudicated even when both parsers reject. No W3C location or wording is assumed.

Catalog snapshots use the shared 4 MiB/file and 64 MiB aggregate limits, checked
local bases and linked-ancestor rejection. Expanded catalog cases/attribute text
are preflight-capped at 10000/1 Mi UTF-16 units; XML expansion is capped at 64 Mi
characters. Reports are capped at 64 MiB before exclusive creation. Trusted stable
files remain required; this is not a race-proof filesystem or process-memory sandbox.
Exit 0 requires every engine observation to corroborate the selected normative
category; exit 1 preserves all other observations, including unadjudicated rejection;
exit 2 means command/catalog/authentication/report failure. Existing reports are
never overwritten. Historical oracles/counts are unchanged. No certification,
readiness, backend adoption or executed-test claim follows from this source.

## Latest results (.NET 10.0.8, Linux x64)

Raw catalog: **1390 pass / 319 mismatch / 867 not-run / 9 harness-error**.
Explicit path overlay: **1398 pass / 320 mismatch / 867 not-run / 0 harness-error**.
Both exit1. Total remains2585. The extra mismatch is a previously inaccessible encoding case.

Checkpoint2 triage (historical in git history) explains the four fixed malformed cases,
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

The run exits **1**, intentionally (initial historical summary retained in git history).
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

## Experimental Stream start-tag boundary proof

The boundary test criterion
adds an independent expected-output matrix for the existing `CandidateXmlReader(Stream)` path:
complete start-element/attribute publication, literal-versus-reference whitespace normalization,
namespace rebinding/reset/restoration, malformed input, UTF-16 quotas and terminal I/O ownership.
Contiguous transport, every interior two-part byte cut and repeated one-byte reads are exercised.
A transport-helper regression ensures an upstream short read cannot consume the selected cut.
Character-reference CR followed by LF remains CRLF; it is not literal-source EOL normalization.

This is missing verification of implemented experimental code, not production parser adoption,
public Utf8XmlReader/nonfinal checkpoints or ReadOnlySequence support. No native conformance
counts above are upgraded (historical boundary evidence is preserved in git history).

## What the Historical Harness Does NOT Establish

The `XmlConformance` CLI harness (`1398 pass / 320 mismatch / 867 not-run` in `evidence/conformance-step2-summary.json`) is a historical syntax accept/reject baseline against `xmlts20130923.zip`, not full W3C XML certification:
- Full canonical OUTPUT/OUTPUT3 conformance, arbitrary external-entity DTD validity checking, and complete recommendation-rule traceability remain bounded to the documented profiles.
- **Historical Blocker Resolution:** In the initial baseline, native `System.Xml` alone could not meet the Fifth-Edition goal. That blocker was subsequently resolved by migrating `XmlSerializer`, `Utf8XmlReader`/`Writer`, and `Dom.XmlDocument` onto `System.Text.Xml`'s owned XML engines, adding `XmlVersion.Xml11`, and eliminating all `System.Xml` runtime delegations.
