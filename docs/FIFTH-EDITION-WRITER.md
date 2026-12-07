# Finite Fifth Edition writer bridge

## Current placement: one owned Core writer

The retained implementation is `src/System.Text.Xml/Internal/Writer/FifthEditionXmlWriter.cs`, compiled only into `System.Text.Xml` with the existing `CoreXmlWriter` ABI. The settings-null direct constructor retains the original bounded opt-in behavior for fixtures and the conformance tool; ordinary serializer factories continue to select their existing owned production profile. The separate experimental Writer project and compile-time branch are retired. The original experiment description and recorded contracts below are historical evidence, not current producer identity.

## Historical original experiment

`System.Text.Xml.Experimental.Writer.FifthEditionXmlWriter` is an internal,
synchronous, namespace-free `System.Xml.XmlWriter` bridge over a borrowed
`IBufferWriter<byte>`. It lives in the nonpackable
`experiments/System.Text.Xml.Writer` project, which references Core and exposes
internals only to the test assembly. The Reader experiment remains independent
of Core. The linked name helper uses its default `System.Text.Xml.Internal`
namespace (the writer does not define `XML_EXPERIMENTAL_READER`):

```csharp
new FifthEditionXmlWriter(sink,
    maxDepth: 64, maxNameLength: 256, maxAttributes: 64,
    maxDocumentBytes: 1048576);
```

The assigned finite contract admits Fifth Edition NCNames, including additional
BMP and supplementary name characters, for elements and attributes. Spelling is
preserved, without normalization or case folding. This is not native
`XmlConvert` name validation: native rejection of a supplementary name is a
negative control, not an oracle that the name is invalid XML.

## NCName and QName validation (source-only update)

The adapter's namespace-aware NCName paths and lexical `WriteName` components
use the shared source-linked `XmlNameCharacters.IsNCName(ReadOnlySpan<char>)`
validator after the existing null and UTF-16 length gates. String paths retain
parameter-specific `ArgumentNullException`; empty or over-bound components retain
`ArgumentException("A bounded NCName is required.")`. Invalid components,
including malformed surrogate sequences, now consistently throw ordinary
`ArgumentException("Invalid NCName.")`, rather than exposing native
`char.ConvertToUtf32` exception details. `WriteName` validates colon-separated
halves as spans without allocating component strings.

Namespace names, declaration names and `WriteQualifiedName` share an overflow-safe
`long` complete-QName UTF-16 length calculation, including the colon only for a
nonempty prefix. Declaration validation does not concatenate a QName solely to
measure it. URI checks, binding inference, work/sink fences, state priority and
all option defaults are unchanged. The unqualified attribute-name loop and
`WriteNmToken` are unchanged. This update has not been compiled or executed;
coordinator-authorized verification and independent review remain pending.

## Exercised surface

- Start elements, ordinary end elements and explicit full end elements; one root.
- Attributes, including multiple `WriteString` fragments between
  `WriteStartAttribute` and `WriteEndAttribute`; character data via `WriteString`.
- UTF-8 bytes without a BOM, escaped markup, and character references preserving
  carriage returns and attribute whitespace. Invalid XML characters and malformed
  UTF-16 are rejected, not replaced.
- Empty prefixes/namespaces only. Nonempty prefixes or namespace URIs, colonized
  local names, namespace declarations and namespaced qualified names reject.
  Raw XML is not an escape hatch.
- Finite depth, name length, attribute-count and emitted-document-byte budgets.
  Constructor arguments must be positive and the sink non-null. Byte accounting
  includes UTF-8 multibyte output and markup, not just input character counts.
- Terminal error/closed write states; no subsequent output after a rejected
  operation. `Flush` and `Close` do not dispose the borrowed sink. Repeated flush
  of a completed document does not duplicate bytes; close is idempotent.

`tests/System.Text.Xml.Tests/FifthEditionXmlWriterTests.cs` specifies literal
wire bytes independently of any writer implementation. It parses the actual
output using `CandidateXmlReader` with one-character buffering and
`Utf8XmlReader` at every byte split, checking element/attribute spelling and
values. Empty and full end tags have separate literal expectations. Negative
cases cover names, values, namespace misuse, raw writes, structural errors and
budget excess.

## Optional namespace-aware contract

The additive `namespaceAware: true` constructor option targets automatic
namespace declarations at first use. Callers supply prefix/local-name/URI
triples, not `xmlns` attributes. The omitted option and explicit `false` retain
the namespace-free contract above; existing tests and oracles remain unchanged.

```csharp
using var writer = new FifthEditionXmlWriter(sink, namespaceAware: true);
writer.WriteStartElement("p", "root", "urn:example");
writer.WriteAttributeString("p", "id", "urn:example", "42");
writer.WriteEndElement();
// <p:root xmlns:p="urn:example" p:id="42"/>
```

Ordinary attributes are submitted to Core at `WriteEndAttribute` in caller order.
Generated declarations are submitted at first use, immediately before their
requesting attribute (or after the element start), and are reused in children.
Core namespace mode stages the entire tag; there is no second adapter attribute queue.
Child shadow mappings disappear on scope exit. Unprefixed elements bind the
default namespace, including `xmlns=""` resets; unprefixed attributes remain
in no namespace. With `autoAttributePrefixes` omitted or false, namespaced
attributes require a supplied nonempty prefix: no prefix synthesis. The predefined
`xml` binding supports `xml:lang` without an
emitted declaration. Lookup returns an in-scope alias, the empty prefix for an
available default/empty binding, or null for a missing URI; callers must not
rely on a particular alias when several prefixes map to the same URI.

Without the separate explicit-declaration option below, the contract rejects explicit declarations, reserved prefix/URI misuse,
nonempty prefixes with empty URIs, conflicting uses of a prefix on one tag
(including an inherited mapping already used by that tag's element), and
duplicate expanded attribute names even with different prefix aliases. Expanded-name
collisions are checked by Core when the tag commits (for example at
`WriteEndElement`), not necessarily at `WriteEndAttribute`.
Generated declarations consume attribute-count and emitted-byte quotas. A
rejected tag emits no current-tag bytes, including generated declarations;
previously emitted parent bytes remain. Errors are terminal and repeated close
must neither retry output nor flush rejected staged attributes.

`tests/System.Text.Xml.Tests/FifthEditionNamespaceWriterTests.cs` adds literal
wire expectations and expanded-name/value readback through `CandidateXmlReader`
and the namespace-aware Core tokenizer at every byte split. Coverage includes
BMP/supplementary names, default reset/restore, inherited/shadow mappings,
attributes, aliases, conflicts, quotas and namespace-free compatibility.
The cumulative inherited-URI work boundary control uses a 128-character URI
and 511/512-character work budgets: four sibling attributes fit exactly at 512,
the fourth fails at 511, and the fifth fails at 512, despite identical-reference
reuse and sufficient serialized-byte headroom. Rejection preserves completed
parent/sibling bytes and emits zero bytes of the rejected current tag.
These new assertions require fresh independent review and a coordinator-run
gate; no SDK invocation is authorized by this section.

## Scoped language and whitespace properties

With `namespaceAware: true`, `XmlLang` and `XmlSpace` inherit the parent's
accepted context at each successful element start. Initial/outside-root values
are `""` and `XmlSpace.None`. Only successful `WriteEndAttribute` publishes a
complete `xml:lang` or `xml:space` value; intermediate `WriteString`, `WriteChars`
and `WriteWhitespace` fragments leave the inherited properties unchanged.
`xml:lang=""` resets language, with no BCP47 validation (Core still validates XML
characters). `xml:space="default"` resets preservation to `XmlSpace.Default`.
Only the reserved `xml` prefix with its required namespace can set this context
(after prefix resolution in the opt-in mode below). Other attributes do not change it.

For the structured `xml:space` contract, leading/trailing XML whitespace
(space, tab, CR, LF) is trimmed, then only case-sensitive `default` or `preserve`
is accepted; the canonical token is submitted to Core and emitted. Empty,
whitespace-only, differently cased and other values reject terminally. This
matches the serializer's `NormalizeAttributeText` convention in
`src/System.Text.Xml/XmlSerializer.cs`. It deliberately promises XML-space
trimming only, not arbitrary Unicode whitespace trimming or complete native
writer equivalence. `FifthEditionWriterContextTests` compares selected accepted and rejected values with the native writer. Original
fragments still consume the existing shared staging budget before trimming.

Successful `WriteEndElement` and `WriteFullEndElement` pop context, including
empty elements, restoring the parent or outside-root defaults. Property reads
are output-free, do not commit a pending tag, allocate nothing and do not enter
the write-operation fence. They remain safe during sink callbacks. In terminal
error or closed state both properties return outside-root defaults; retained
context is cleared on operation failure or close. Rejected values are never
published. Earlier accepted context can be observed before a later tag-commit
failure (for example an expanded-name collision); error resets it, without
rolling back already emitted bytes. Reentrant mutations still fail terminally.
The namespace-free mode continues to return defaults throughout.

One pair of inherited string-reference/enum values is stored per active element;
there is no ancestor scan or ancestor-context copy on start, end or property
read. Attribute accumulation, Core pending-tag accounting and namespace/URI
work budgets remain in force. This delta changes only the experimental adapter,
not Core or the serializer. The regression controls include actual `XElement.WriteTo` and `XmlElement.WriteTo` calls, literal wire comparison, and reader context after nested and sibling elements. These are bounded DOM examples, not arbitrary DOM or serializer compatibility.

## Explicit generated-attribute-prefix option

```csharp
using var writer = new FifthEditionXmlWriter(sink,
    namespaceAware: true, autoAttributePrefixes: true);
writer.WriteStartElement("r");
writer.WriteAttributeString("", "a", "urn:example", "42");
writer.WriteEndElement();
// <r xmlns:p1="urn:example" p1:a="42"/>
```

This separate opt-in resolves prefixless namespaced attributes to a visible
nonempty alias, or allocates deterministic `p1`, `p2`, ... names, skipping active
inherited names. A default namespace never qualifies an attribute. Child shadow
bindings are scoped and parent aliases become visible again on exit. The XML
namespace resolves to implicit `xml`, without a declaration; resolved `xml:lang`
and `xml:space` update the existing scoped context. Explicit `xmlns` declarations
remain denied. Duplicate expanded names still reject even through different
aliases. Synthesized QNames and declarations consume the existing name,
attribute-count, staging, URI-work and emitted-byte budgets; invalid staged tags
must emit zero current-tag bytes. Neither older mode changes.

`FifthEditionGeneratedPrefixTests.cs` adds independent literal UTF-8 expectations
and expanded-name/value readback through both `CandidateXmlReader` (one-character
buffer) and the namespace-aware Core tokenizer at every byte split. It includes
an actual `XElement.WriteTo` call with an `XNamespace` attribute and no explicit
prefix declaration on the input tree, rather than manually replaying DOM events.
The fixture verifies the emitted prefix and expanded attribute name for that DOM call. It does not establish arbitrary LINQ-to-XML serialization or production backend compatibility.
It establishes no general serializer, arbitrary DOM, backend or parity claim.

## Optional document operations

The existing constructor option `documentOperations: true` enables
`WriteStartDocument()`, `WriteStartDocument(bool standalone)`,
`WriteEndDocument` and depth-zero `WriteWhitespace`. Omitted or explicit
`false` keeps the three document methods unsupported and preserves the prior
depth-zero whitespace refusal, including empty input.
This option is independent of the namespace options.

The internal `WriteXml10StartDocument(version, standalone)` emits a declaration
through Core's `Xml10Declaration(version, true, standalone)`. Its version is
validated there as exactly ASCII `1.` followed by one or more ASCII digits
(`0`–`9`). For example, `WriteXml10StartDocument("1.7")` emits
`<?xml version="1.7" encoding="UTF-8"?>`. It preserves the version spelling,
not the original declaration bytes, and does not enable XML 1.1 semantics. The public
`WriteStartDocument` overrides use fixed version `1.0`; the bool overload adds
`standalone="yes"` or `standalone="no"`. This does not claim complete original
XML declaration round-tripping. It must precede all logical document events, including
comments, processing instructions and document whitespace, and cannot be repeated. `Flush` is not a
logical document event. Successful declaration sets `WriteState.Prolog`.

End-document requires one already explicitly closed root and no open attribute
or element. It never auto-closes anything. A declaration is optional. Core's
`Complete` validates and completes the document once; success leaves
`WriteState.Content` and seals further content, including epilog comments/PIs
and repeated document operations. Epilog comments/PIs may precede completion.
`Flush` remains output-free and repeatable after completion; `Close`/`Dispose`
are idempotent and do not complete Core again. Close after an earlier failure
never retries output or masks the primary failure. A rejected operation is still
terminal, and all declaration bytes consume the existing UTF-8 byte quota and
pass through the same synchronous, reentrant-sink fences.

### Depth-zero whitespace (source only)

With `documentOperations: true`, depth-zero `WriteWhitespace` forwards directly
to Core `DocumentWhitespace(string)` before or after the explicitly closed root,
but before completion. Core requires a nonempty string containing only exact
XML S characters: space, tab, CR and LF. Null still becomes empty and rejects.
Accepted characters are emitted literally, including CR; there is no trimming,
normalization or character-reference substitution. Literal document CR may
normalize on XML readback. Core supplies validation, logical-event ordering and
byte-quota accounting.

Success sets `WriteState.Prolog`, following the adapter's existing depth-zero
comment/PI convention even in the epilog, not claiming native state parity.
Element and attribute whitespace retain their existing validated text paths,
including escaping CR to preserve its value. The common `Run` fence still
rejects busy, completed and active-base64 writes; borrowed-sink fencing, terminal
failure and no rollback/retry remain unchanged. No constructor flag or other
write route is added. This adapter change has not been compiled or executed;
coordinator-authorized verification remains pending.

Document operations do not enable raw XML, DTDs, explicit `xmlns`, async writes,
general DOM/declaration copying or general `XmlWriter`/DOM compatibility. They
do not change the serializer backend.

## Optional bounded scalar raw-text compatibility

Preselect both `documentOperations: true, scalarRawText: true` when constructing
an adapter for the finite framework `System.Xml.Serialization.XmlSerializer`
flat model (string attribute/text, int, bool and decimal elements).
`scalarRawText` defaults to false and requires document operations; selecting it
without document operations throws before sink access. Document operations alone
still reject the framework model's `WriteElementStringRaw` / `WriteRaw(string)`
route. This is separate from namespace and generated-prefix selection.

With both options, `WriteRaw(string)` accepts only 1–64 ASCII characters matching
exactly `true`, `false`, or `-?[0-9]+(\.[0-9]+)?`. The length includes the minus
and decimal point. Leading zeroes and negative zero are allowed; no numeric
range, precision or canonicalization is inferred. Null, empty, markup, entities,
whitespace, Unicode digits, plus signs, exponents, NaN and infinity reject before
sink access. Only active element text is allowed, including a pending element
start tag: attributes, prolog, outside-root and completed-document writes reject.
Each call validates one complete token; this is not a streaming numeric parser.

Accepted tokens go through the existing escaped Core `Text` path, never raw
output. With the same opt-in, `WriteRaw(char[], index, count)` accepts one complete
token in the specified slice. It checks context, range and the 64-character cap
before copying; validation and output use that same immutable copy. Characters
outside the slice are ignored. This overload does not enable arbitrary raw XML,
and the framework string-overload results are not execution evidence for it.
Terminal errors, completed-document fences, sink reentry protection, primary
exception propagation and UTF-8 byte quotas remain unchanged. Existing literal
model/native oracles are preserved; the three positive model cases select both
options. Additional tests cover the default-off framework failure, token grammar,
64/65-character bounds, context rejection, quotas and sink failures. The framework consumer test verifies literal output and typed deserialization for that flat model; it is not evidence of general serializer or AOT compatibility.

## Optional explicit namespace declarations and reader copy (source only)

```csharp
using var writer = new FifthEditionXmlWriter(sink,
    namespaceAware: true, explicitNamespaceDeclarations: true);
using var reader = new CandidateXmlReader(new StringReader(originalXml), bufferSize: 1);
reader.Read();
writer.WriteNode(reader, false);
```

This separate, default-off option admits structured `xmlns` attributes, including
unused aliases and default namespace resets. It requires namespace-aware mode.
Matching explicit declarations coalesce with automatically emitted bindings on
that tag, consuming one serialized declaration slot. A second explicit declaration
of the same prefix still rejects, even with the same value. Declarations cannot
contradict the element or an attribute's already-used binding. Reserved namespace
rules, empty named-prefix rejection, attribute state rules and terminal failures
remain in force. This does not enable raw namespace markup or arbitrary raw XML.
Older namespace-free and automatic-binding modes retain their old declaration
rejections and literal oracles. Earlier sections describing declaration rejection
apply when this separate option is off, regardless of the other options.

`FifthEditionWriterCopyTests.cs` calls the real inherited
`XmlWriter.WriteNode(reader, false)` against original structured XML consumed by
`CandidateXmlReader`, not a manually reconstructed event stream. BMP and
supplementary Fifth Edition prefixes qualify both elements and attributes;
readback checks actual qualified names, namespace URIs, declarations and decoded
values through nested shadowing, siblings and default resets. A separate stable
ASCII case pins exact UTF-8 output, unused alias serialization and coalescing of
an element's automatic declaration. Declaration order is not inferred from
namespace equivalence. The explicit equivalence control excludes declarations
and compares expanded names/values, demonstrating that equivalent namespace
content does not establish identical prefix spelling or literal bytes.

Negative controls cover duplicate explicit declarations, conflicting element and
attribute bindings, reserved/empty named bindings, declaration-shape and attribute
state misuse, raw writes and serialized count/UTF-8 byte limits. Coalesced bindings
count once; unused declarations count and emit. A one-byte-short multibyte/escaped
URI fixture must fail without emitting its pending tag; a failed child preserves
only previously committed parent bytes. Close never retries the rejected tag.

Copying a selected element leaves the reader at its next sibling. A DTD-defaulted ordinary attribute is included only when requested by `WriteNode`'s `defattr` argument. Explicit aliases on the copied element are retained even when used only in values such as `q:T`. A detached subtree does not reconstruct ancestral bindings used only inside opaque text or attribute values. These checks establish neither general DOM compatibility nor serializer-backend adoption.

## Optional qualified-name element content (source only)

The constructor option `bool qualifiedNameContent = false` enables
`WriteQualifiedName(localName, ns)` only with `namespaceAware: true`; selecting
it without namespace awareness throws before sink access. Omitted/false keeps
this operation unsupported. It is independent of the other opt-ins.

```csharp
using var writer = new FifthEditionXmlWriter(sink,
    namespaceAware: true, qualifiedNameContent: true);
writer.WriteStartElement("p", "root", "urn:example");
writer.WriteQualifiedName("Type", "urn:example");
writer.WriteEndElement();
// <p:root xmlns:p="urn:example">p:Type</p:root>
```

Only an active element's text content is admitted, including a pending start
tag. Ordinary attributes, namespace-declaration values, prolog, post-root and
completed documents reject before value output. The local name uses the existing
bounded Fifth Edition NCName validator, including supplementary characters and
malformed-surrogate rejection. The complete lexical QName must fit both the
name and document character ceilings before concatenation.

Resolution shares the internal lookup path with `LookupPrefix`, without nested
operation fences. It uses only a currently visible, nonshadowed binding,
including a default namespace or predefined `xml`. It never allocates a new
prefix or emits a declaration for the value, even with automatic attribute
prefixes enabled. Multiple aliases have no promised selection order. Null and
empty namespace mean no namespace: an unprefixed value is accepted only when
the current default is empty (including an implicit empty default). A nonempty
default cannot silently qualify a no-namespace value. The `xmlns` namespace URI
and missing bindings reject; reserved-binding rules remain unchanged.

URI length is checked before lookup. QName emission charges the shared cumulative
URI-work budget for each visited scope, mapping and prefix length, including shadowed and
reference-equal mappings, as well as existing non-reference-equal URI comparison
charges. Search runs from the current element toward the root and stops at the
first visible match; no inherited mapping snapshots or repeated ancestor scans
are added. Standalone `LookupPrefix` retains its prior work accounting. During QName emission, temporary visited
prefix tracking is bounded by those charges; this is not a total-memory or
hash-collision guarantee.

After validation, output uses escaped Core text, committing a pending start tag
and leaving `WriteState.Content`; later attributes reject. Existing sticky
failures, sink fences, emitted-byte quotas and no-rollback semantics apply.
No generic/raw QName, attribute-value QName, shipping backend or general
serializer compatibility is enabled. `FifthEditionQualifiedNameContentTests` checks emitted bytes and native typed QName readback using the element’s captured namespace scope. Fifth Edition-only names use the experimental reader instead; this is not a native name-admission claim.

## Optional base64 element content

The constructor option `base64Content: true` enables only
`WriteBase64(byte[], index, count)` for active element content, never attribute
values or outside-root content. Omitted or explicit `false` retains the previous
unsupported behavior. This option is independent of the other options.

Each slice is validated (non-null buffer, nonnegative index/count and an in-range
segment) before committing a tag or emitting bytes, including zero-count calls.
An open attribute rejects. A valid zero-count call commits the start tag, sets
`WriteState.Content`, starts the binary sequence and forbids later attributes.
Previously accepted nonbinary content, including prefix text or child markup,
is allowed: only the consecutive binary slices form one base64 value, not the
whole element's text. Among the adapter’s overridden operations, after the first slice only further slices, that element's
`WriteEndElement`/`WriteFullEndElement`, output-free `Flush`, and read-only
lookup/state operations are admitted. Text, child markup, comments, CDATA,
processing instructions, attributes and document operations reject terminally
without emitting new bytes or finalizing pending padding. This fence applies when an operation reaches the adapter. Inherited `XmlWriter` convenience methods can return without dispatching a write (for example, for an empty selection); this is not a guarantee that every framework method invocation is observed or poisons a sink callback.

Consecutive slices encode their concatenated bytes as RFC 4648 standard base64
(`+`/`/` alphabet, no line breaks). At most two unencoded bytes persist between
calls in a fixed three-byte buffer. Core `Base64Value` encodes complete triples in
chunks of at most 768 input bytes; the adapter submits a partial group only at
element end. No intermediate Base64 string is needed. For both Base64 and BinHex,
keep the selected input stable and disjoint from sink buffers throughout the call,
including callbacks. No caller buffer is retained after return.
Only explicitly ending the element emits the final padded quartet, if needed.
Both end methods close explicitly after even an empty sequence (`<r></r>`).
`Flush` neither pads nor ends a sequence. `Close`/`Dispose` with a sequence still
active rejects without padding or auto-ending the root; repeated close remains
idempotent. After ending a child, ordinary parent content is allowed again.

Only the initial tag commitment uses empty `Text`; `Base64Value` writes the
encoded payload and final padding. Neither binary API accepts raw XML. Markup,
encoded bytes and padding all count toward the document quota. On quota or sink
failure, earlier advances remain visible; the exact prefix is not guaranteed.
There is no rollback, retry or later padding. The adapter's reentry fence still applies.

`FifthEditionBase64ContentTests` uses the framework `System.Xml.Serialization.XmlSerializer` to serialize a model with a `byte[]` element, then deserialize and compare the bytes. That finite integration does not change the shipping serializer or enable binary attributes, asynchronous writes, or arbitrary raw XML.

## Optional BinHex element content

The constructor option `bool binHexContent = false` enables
`WriteBinHex(byte[], index, count)` when set to true. Omitted or explicit false
keeps the operation unsupported, before argument checks. It is independent of
the other options. Only active element content is accepted, including a pending
start tag; open attributes, prolog, post-root and completed documents reject.
An active base64 sequence rejects even an empty BinHex call through the existing
sticky operation fence, without finalizing base64 padding.

The complete slice (non-null buffer, nonnegative index/count and in-range segment)
is checked before any tag commitment or output. A valid empty slice still calls
Core `Text` with an empty string, committing the start tag, sealing attributes
and setting `WriteState.Content`. Core `BinHex` encodes a nonempty slice in chunks
of at most 512 input bytes. No intermediate hex string or carry buffer is needed;
there is no modal hex state.

After a successful call, normal supported element operations and base64 remain
allowed. Consecutive hex slices concatenate, but mixing hex with text, child
markup or base64 does not promise a single valid typed binary value. Existing
emitted-byte quotas, borrowed-sink ownership, reentry protection, sticky failures
and no-rollback behavior remain unchanged. A later quota or sink failure can
retain earlier output; close never retries failed output. Native `XmlReader` decoded the nonempty test slices to the original bytes. For an empty slice, both writers enter `Content`, but native `WriteEndElement` can still abbreviate the element (`<r />`); this adapter has committed `<r>` and emits `<r></r>`. This does not change the serializer backend or establish general binary/serializer compatibility.

## Optional NMTOKEN element content

The constructor option `bool nmTokenContent = false` enables
`WriteNmToken(string nmToken)`. Omitted or explicit false retains unsupported
behavior before argument validation. This option is independent of namespace
awareness and all other opt-ins. `WriteName` requires its separate opt-in below.

Only active element text is accepted, including a pending start tag. Open
attributes (including namespace declarations), prolog, post-root and completed
documents reject. Each call validates the complete nonempty value before any
tag commitment or value output. The limit is `maxNameLength` UTF-16 code units,
not scalar count. Every Unicode scalar uses the shared XML 1.0 Fifth Edition
NameChar rules: XML production [7] `Nmtoken ::= (NameChar)+`, with no initial
NameStartChar requirement. Digits, combining marks, punctuation allowed by
NameChar and colons (including repeated or leading colons) are accepted.
Malformed surrogates, scalars above U+EFFFF, whitespace and other non-NameChar
values reject. There is no QName/NCName validation, namespace lookup, binding,
trimming or normalization; the exact accepted spelling is preserved.

Only after full validation does the value pass through the existing escaped
Core `Text` path and emitted-byte quota. Success commits a pending tag, seals
attributes and sets `WriteState.Content`. Normal supported element operations
remain allowed afterward; there is no token carry or modal state. An already
active base64 sequence rejects the operation through the unchanged sticky
operation fence, without finalizing padding. Reentry protection, borrowed-sink
ownership, terminal failures and no-rollback behavior remain unchanged.

The focused checks compare common spellings with native `XmlWriter.WriteNmToken`, native text readback and the BCL XSD NMTOKEN datatype. Separate Fifth Edition boundary checks compare literal bytes, not native typed acceptance. This changes neither
shipping Core nor the serializer backend and establishes no general writer,
serializer, XML certification or AOT compatibility claim.

## Optional lexical name element content

The constructor option `bool nameContent = false` enables
`WriteName(string name)`. Omitted or explicit false keeps it unsupported before
argument validation. It is independent of namespace awareness and all other
options, including `qualifiedNameContent` and `nmTokenContent`.

Only active element text is accepted, including a pending start tag. Open
attributes (including namespace declarations), prolog, post-root and completed
documents reject. Each call validates the complete nonempty lexical QName:
one NCName, or two NCNames separated by exactly one colon. Both components use
the existing XML 1.0 Fifth Edition NCName validator, including supplementary
characters and malformed-surrogate rejection. Empty components, additional
colons, invalid initial characters and invalid continuation characters reject.
The entire spelling, including the colon, must fit `maxNameLength` UTF-16 code
units, not scalar count.

This is XML Namespaces lexical QName validation, not the unqualified XML `Name`
production or namespace binding resolution. The pinned .NET `XmlWriter` base
[`WriteName` implementation](https://github.com/dotnet/runtime/blob/b82454cad0aaaae3db2cf18fbf2cccc36e201ccc/src/libraries/System.Private.Xml/src/System/Xml/Core/XmlWriter.cs#L221-L224) calls
`XmlConvert.VerifyQName` and then `WriteString`; it does not look up bindings.
That motivates the lexical shape, not universal native grammar parity: this
adapter uses Fifth Edition name rules, not native name-admission rules.

Only after complete validation does the exact spelling pass to the existing
escaped Core `Text` path. There is no lookup, declaration, prefix generation,
rewriting, trimming, normalization or raw output; unbound prefixes are accepted
as lexical text. Success commits a pending tag, seals attributes and sets
`WriteState.Content`. Normal supported element operations remain allowed.
An active base64 sequence rejects through the existing sticky operation fence,
without finalizing padding. Emitted-byte quotas, reentry protection, terminal
failures, borrowed-sink ownership and no-rollback behavior remain unchanged.

Common spellings match native `XmlWriter.WriteName` output, including an unbound prefix in text. In a separate bound example, native typed readback yields `{urn:n}Value`; native string readback alone does not validate Fifth Edition QName syntax. This changes only the
experimental adapter, not shipping Core or the serializer backend, and implies
no general writer, serializer, XML certification or AOT compatibility.

## Optional numeric character-reference element content

The constructor option `bool characterReferenceContent = false` enables
`WriteCharEntity(char ch)` and
`WriteSurrogateCharEntity(char lowChar, char highChar)`. Omitted or explicit
false keeps both unsupported before operand validation. This option is
independent of all other options.

Only active element content is accepted, including a pending start tag. Open
attributes (including namespace declarations), prolog, post-root and completed
documents reject. All operand and state validation runs inside the terminal
operation fence. An active base64 sequence rejects before option, state or
operand checks, without committing a tag or finalizing padding.

`WriteCharEntity` passes the supplied character to Core
`CharacterReference(int scalar)`, which validates XML 1.0 character legality,
including rejection of lone surrogates, before output. The surrogate overload
uses the `XmlWriter` parameter order: low surrogate first, high surrogate second.
It validates both supplied halves before converting the high/low pair to one
scalar and calling the same Core primitive. Reversed, non-surrogate and
mismatched halves reject before tag commitment or output.

Success emits a numeric character reference, commits a pending tag, seals
attributes and sets `WriteState.Content`. Normal supported element operations
remain allowed afterward; there is no new modal state or attribute staging.
This option adds no raw-text API or named entity support; `WriteEntityRef`
requires the separate predefined-reference option below. Existing
emitted-byte quotas, borrowed-sink ownership, reentry fences, sticky failure and
no-rollback behavior remain unchanged; a quota or sink failure can retain prior
advances and is never retried by close.

Focused checks compare the adapter's numeric references with native `XmlWriter` output for the tested characters and read the resulting content with native `XmlReader`. A referenced carriage return survives readback rather than normalizing to line feed.
It does not change the serializer backend or establish general writer parity,
XML certification or AOT compatibility.

## Optional predefined entity-reference element content (source only)

The constructor option `bool predefinedEntityReferenceContent = false`
enables `WriteEntityRef(string name)` independently of all other options.
Omitted or explicit false keeps it unsupported before operand validation.
Only the exact, case-sensitive bare names `amp`, `lt`, `gt`, `apos` and `quot`
are accepted, emitting their corresponding `&name;` spellings. Null, empty,
wrapped references, numeric references, differently cased names and every
unsupported/general entity name reject; no DTD lookup or expansion is added.

The adapter checks the option, open-attribute state and active-element depth
inside the same terminal operation fence as character references. Prolog,
post-root, ordinary attributes and namespace-declaration values reject without
publishing a pending start. Completed documents and active base64 content
reject through the existing fence, without finalizing padding.

Name validation is delegated directly to Core `PredefinedEntityReference(name)`:
its five-name allowlist must reject invalid operands **before** `CloseStart` or
any output. The adapter neither preflushes the start nor duplicates the allowlist.
Success commits the pending tag, seals attributes and sets `WriteState.Content`,
without adding modal state. Existing quotas, borrowed-sink ownership, callback
reentry fences, terminal sink failures and no rollback/retry on close apply.
No raw XML, attribute reference route, general entities, DTDs, default changes,
serializer-backend adoption or general writer parity are enabled.

The constructor remains a single public constructor; the new optional-false
parameter is appended at index 16. Existing parameter names, positions and
defaults remain unchanged, including reflection-tested `binHexContent` (12),
`nmTokenContent` (13) and `nameContent` (14). No extra overload is added because
those existing fixtures explicitly require a single public constructor.

Deferred verification/migrations (tests unchanged in this task):
- Retain all old default-off, constructor-reflection and literal-wire oracles;
  add an index-16 optional-false reflection witness, not a replacement oracle.
- Add independent literal bytes and native readback for all five spellings,
  mixed content and nested elements; opt in only new positive reference cases.
- Cover malformed/unsupported names with a staged namespace-aware start and
  generated declarations: zero current-tag bytes, preserved earlier bytes and
  terminal rejection. Confirm Core validation precedes publication.
- Cover default-off, attribute/declaration placement, prolog/post-root/completed
  state, active base64, emitted-byte quota, sink failure/caught reentry and close
  without retry. Keep raw/DTD/general-entity negative controls unchanged.

Core and adapter have been reviewed together in source; milestone execution verification is pending.

## Optional adjacent CDATA sections (source only)

The final constructor option `bool splitCDataSections = false` is appended at
index 17 to the single public constructor; all earlier positions and defaults
remain unchanged. `WriteCData` remains available regardless of the flag. Omitted
or explicit false retains strict Core `CData` rejection of literal `]]>`; true
routes only this operation to Core `CDataSections`, splitting that terminator
into adjacent lexical sections without changing the character value.

Both routes retain the existing `Lexical`/`Run` and borrowed-sink fences,
null-to-empty handling (including an empty CDATA section), no-CR literal policy,
element-only placement, active-base64 rejection, quotas and terminal failures.
No other method, routing or modal state is added.

At pinned runtime commit `b82454cad0aaaae3db2cf18fbf2cccc36e201ccc`,
[`XCData.WriteTo(XmlWriter)`](https://github.com/dotnet/runtime/blob/b82454cad0aaaae3db2cf18fbf2cccc36e201ccc/src/libraries/System.Private.Xml.Linq/src/System/Xml/Linq/XCData.cs)
and [`XmlCDataSection.WriteTo(XmlWriter)`](https://github.com/dotnet/runtime/blob/b82454cad0aaaae3db2cf18fbf2cccc36e201ccc/src/libraries/System.Private.Xml/src/System/Xml/Dom/XmlCDataSection.cs)
call the supplied writer's virtual `WriteCData` with their value/data.
For example, inside an open element with this option enabled:

```csharp
new System.Xml.Linq.XCData("a]]>b").WriteTo(writer);
// <![CDATA[a]]]]><![CDATA[>b]]>
```

This is one input `XCData` producing two lexical sections, not preservation of
one DOM node identity on readback. This source-only change has no executed
evidence and claims no async/native parity or serializer/backend adoption.

## Evidence and limits

The adapter shares one cumulative URI-work counter across the document. Before
Core can hash an ordinary prefixed attribute's expanded name, the adapter charges
its supplied URI's UTF-16 length, even for an identical string reference or an
inherited binding that emits no declaration. `SameUri` also charges the supplied
URI length before each non-reference-equal ordinal comparison, including lookup;
reference equality still skips those comparisons and their comparison charge.
Both charges share the `maxDocumentBytes` numeric ceiling; they do not reset at
tag or scope boundaries. A non-reference-equal attribute can incur both charges.
This is a conservative work policy, distinct from the serialized UTF-8 byte
quota: valid small output can exhaust URI work first. Unprefixed attributes have
empty namespace URIs and add no URI-content hashing charge. Generated declarations
remain subject to existing staging, attribute-count and serialized-byte quotas.

This bounds the cumulative URI lengths admitted for ordinary attribute hashing
through this adapter, not every hash-table collision/equality probe or Core use
outside it. Dictionary collisions, other scope scans, name processing, allocation,
callbacks and total CPU/memory are not bounded by this counter. It is not a
worst-case linear-time or denial-of-service guarantee. Core is unchanged.

Sink calls are fenced before and after each delegated GetSpan, GetMemory and
Advance. Even if a callback catches a nested-operation rejection, no subsequent
sink callback or advancement is permitted. Prior advances are not rolled back.
`tests/System.Text.Xml.Tests/FifthEditionXmlWriterFailureTests.cs` covers caught
callback reentry, short buffers, primary sink failures and failed Close.

The URI-work accounting correction and its new boundary assertions have not
been compiled or executed in this task. Fresh independent review and the
coordinator-authorized gate remain required for this delta; this statement does
not reclassify earlier writer revisions or their retained execution evidence.

This finite bridge does not establish a replacement serializer backend,
whole-library Fifth Edition support, complete `XmlWriter` parity, general namespace or
DTD support, XML certification, async/streaming transport guarantees, performance
or general AOT safety. Native serializer, metadata, generator, converter and DOM
name-validation boundaries remain separate. Existing reader/token test oracles
are unchanged. See [PLAN](PLAN.md), [FEATURES](FEATURES.md),
[NEXT-DESIGN-STAGE](NEXT-DESIGN-STAGE.md) and [VERIFICATION](VERIFICATION.md) for
broader scope and evidence gates.
