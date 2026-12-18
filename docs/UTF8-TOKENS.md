# Bounded UTF-8 XML tokens (#155 / #491)

> **Current shipping API (`#491` / `#137` / P27 / P29 / XML 1.1):** `System.Text.Xml` ships the following low-level UTF-8 token and buffer APIs in Core alongside the owned-engine `XmlSerializer`:
> - **`public ref partial struct Utf8XmlReader`** — zero-allocation, resumable pull reader accepting `ReadOnlySpan<byte>` and `ReadOnlySequence<byte>`, configured with `Utf8XmlReaderOptions` (`Edition`, `Version`, `MaxDepth`, `MaxNameLength`, `MaxAttributes`, `MaxNamespaceDeclarations` [P27], `FragmentMode` [P29.2]) and resumable across chunks via `Utf8XmlReaderState` (`CurrentState`). P29.2 adds `LocalNameByteLength`, `NameByteLength`, `PrefixByteLength`, `TryCopyLocalNameTo`, `TryCopyNameTo`, and `TryCopyPrefixTo`.
> - **`public sealed class Utf8XmlStartTag`** (`P29.2`) — reusable pooled start-tag buffer (`TryReadStartTag`, `ResolveNamespaces`, `TryGetAttributeValue`, `Element*Utf8`, `GetAttribute*Utf8`, `MaxBytes`, `ZeroBuffersOnDispose`) for streaming canonicalization, security preflight, and zero-copy start-tag inspection over `Utf8XmlReader`.
> - **`public sealed class Utf8XmlWriter`** — synchronous UTF-8 writer over `IBufferWriter<byte>`, configured with `XmlWriterOptions` (`XmlEdition`, `XmlVersion`, quotas including `MaxNamespaceDeclarations` [P27], namespace/lexical modes, and `FragmentMode` [P29.2]), supporting instance reuse via `Reset(...)`, `AddInheritedNamespace` / `AddInheritedNamespaceUtf8` (`P29.2`), pre-encoded UTF-8 literals via `XmlEncodedText`, and grammar-validated element-content fragments via `WriteRawUtf8(ReadOnlySpan<byte>)`.
> - **`public sealed class Utf8XmlStreamWriter`** — bounded async streaming writer over `Stream`, supporting `XmlWriterOptions`, `Reset(...)`, `AddInheritedNamespace` / `AddInheritedNamespaceUtf8` (`P29.2`), and `XmlEncodedText` overloads.
> - **`XmlPooledBufferWriter` & `XmlPrefixedReadStream`** — upstream pooled buffer writer (`MaxBytes`, `TryReadFrom`, `TryReadFromAsync` over `Stream` and `PipeReader`) and replay stream (`P27`/`P29.2`).
>
> The earlier push-based `Utf8XmlReader` (`Feed(...)` / `Token[]`) and `Utf8XmlStreamReader` wrapper from `#155` were retired in `#491`, and `XmlSerializer` now runs on owned XML engines rather than `System.Xml`. Historical `#155` design and migration notes below are retained for provenance.

## Compare before reusing

> **Historical `#155` design context:** This comparison was originally authored during `#155` (before the `#491` `ref struct` reader redesign, the `#137` `Reset(...)` / `XmlWriterOptions` additions, validated `WriteRawUtf8`, and the serializer migration to owned XML engines).

The native .NET comparison is **dotnet/runtime v10.0.8**, commit
`b82454cad0aaaae3db2cf18fbf2cccc36e201ccc` (see git history for the pinned net10.0 API inventory and early design notes).

| Implementation | Actual shape and useful pattern | Boundary for this decision |
|---|---|---|
| Native `System.Text.Json.Utf8JsonReader` | Mutable `ref struct`; span/sequence constructors, including `isFinalBlock` plus `JsonReaderState`; `Read()`, `CurrentState`, `BytesConsumed`, `Position`, `ValueSpan`/`ValueSequence`, `HasValueSequence`. Caller retains incomplete input when resuming with state. | `#155` initially used an owned batch model; `#491` subsequently adopted this resumable `ref struct` pull shape (`Utf8XmlReader` + `Utf8XmlReaderState`) for zero-allocation multi-segment UTF-8 XML tokenization. JSON has no XML namespace scopes, attributes, entity references or lexical nodes; this is an API architecture reference, never an equivalent-wire benchmark. |
| Native `System.Text.Json.Utf8JsonWriter` | Sealed class accepting `IBufferWriter<byte>` or `Stream`; typed writes, `BytesCommitted`/`BytesPending`, `Flush`/`FlushAsync`, `Dispose`/`DisposeAsync`, `Reset` overloads. | Do not infer the XML writer's completion, cancellation, or sink ownership from JSON. `Utf8XmlWriter` enforces explicit completion and sticky terminal faults; `#137` added explicit `Reset(...)` overloads, and `WriteRawUtf8` performs full grammar/quota validation (there is still no *unchecked* raw-output API). |
| Platform `System.Xml.XmlReader`/`XmlWriter` | Stateful pull reader and structured writer, character/string-facing node operations, namespace and lexical support; stream factories handle XML encodings. | *(Historical `#155` note: at that time the serializer still delegated to `System.Xml`; `XmlSerializer` has since moved to owned XML engines, with `System.Xml` kept only for opt-in interop.)* Native name/edition gaps remain documented in [conformance](CONFORMANCE.md). |
| Existing experimental decoded parser | `ParserInput`/`InternalSubsetReader`/`CandidateXmlReader` consume decoded characters; stream decoding is a separate layer. Includes bounded internal-DTD work and structured source locations. | Broader/different grammar and character-budget semantics, not a UTF-8 token fast path. |
| Expat | Incremental C parser with callbacks and namespace support; permissive MIT-style license. | Reuse requires a managed binding, callback/error/lifetime mapping, native ABI/RID packaging, supported-version security updates and explicit entity/resource policy. Its feature list does not prove our quotas, wire behavior or conformance. |
| libxml2 | Native C library with push/SAX, reader/writer and richer XML facilities; permissive MIT license (retain the selected release's copyright/license notices). | Larger native deployment/configuration surface; optional components and transitive licenses must be audited for the exact build. Resolver/network/entity settings, ownership, allocator crossings, ABI and RID delivery remain integration work. No blanket security or conformance assertion. |

Expat/libxml2 are alternatives, not new dependencies authorized here. Consult their
[license](https://github.com/libexpat/libexpat/blob/master/expat/COPYING) and
[license](https://gitlab.gnome.org/GNOME/libxml2/-/blob/master/Copyright) for evaluation;
pin actual versions/builds and audit their notices before adoption. A permissive
license alone does not settle deployment, maintenance or API compatibility. Managed
source movement avoids adding a native runtime dependency, but still requires retaining
all original license/provenance notices, including adapted runtime MIT attribution.
Use one shared XML name table, not diverging reader/writer copies.
The current Core source anchors are the
[token reader](../src/System.Text.Xml/Readers/Utf8XmlReader.cs),
[reader values](../src/System.Text.Xml/Readers/Utf8XmlReader.Values.cs),
[writer](../src/System.Text.Xml/Writers/Utf8XmlWriter.cs),
[writer options](../src/System.Text.Xml/Writers/XmlWriterOptions.cs),
[pre-encoded text](../src/System.Text.Xml/Writers/XmlEncodedText.cs), and
[stream writer](../src/System.Text.Xml/Writers/Utf8XmlStreamWriter.cs), with shared
[name validation](../src/System.Text.Xml/Text/XmlNameCharacters.cs) and
[namespace scope](../src/System.Text.Xml/Readers/Utf8XmlNamespaceScope.cs) (the earlier push `Utf8XmlStreamReader` was retired during the two-tier `StreamingDeserializer` + `Utf8XmlReader` consolidation).
Historical `#155` migration inputs are pinned to immutable commit
[`9429a937b37d82389e94e58e0e46cb966dbdf46f`](https://github.com/ChaseDRedmon/System.Text.Xml/tree/9429a937b37d82389e94e58e0e46cb966dbdf46f/experiments/System.Text.Xml.Reader)
(`9429a93`).

## Finite Core surface

The current shipping UTF-8 token types in `System.Text.Xml` are:

- **`Utf8XmlReader`** (`public ref partial struct Utf8XmlReader`): zero-allocation, resumable pull
  reader over `ReadOnlySpan<byte>` or `ReadOnlySequence<byte>` with `isFinalBlock` and
  `Utf8XmlReaderState` (`CurrentState`). Configured via immutable `Utf8XmlReaderOptions`
  (`Edition`: `Xml10Edition.Fourth`/`Fifth`; `Version`: `XmlVersion.Xml10`/`XmlVersion.Xml11`;
  `MaxDepth` default `64`, `MaxNameLength` default `4096` UTF-8 bytes, `MaxAttributes` default `256`,
  `MaxNamespaceDeclarations` optional independent `xmlns` quota, `FragmentMode` for well-balanced external
  general parsed entities/fragments). Exposes `{LocalName,Name,Prefix}ByteLength` and `TryCopy{LocalName,Name,Prefix}To`
  alongside `TryCopyValueTo`, yielding `XmlTokenType` events with SIMD scanning and strict UTF-8 / DTD-prohibition enforcement.
- **`Utf8XmlStartTag`** (`public sealed class Utf8XmlStartTag : IDisposable`): pooled start-tag
  staging buffer (`SetElement`, `AddAttribute`, `TryReadStartTag`, `ResolveNamespaces`,
  `TryGetAttributeValue`, `Element*Utf8`, `GetAttribute*Utf8`, `MaxBytes`, `ZeroBuffersOnDispose`).
- **`Utf8XmlWriter`** (`public sealed class Utf8XmlWriter : IDisposable`): synchronous UTF-8 writer
  into a borrowed `IBufferWriter<byte>`, configured with `XmlWriterOptions` (`XmlEdition`,
  `XmlVersion`, depth/name/attribute/`MaxNamespaceDeclarations`/document-byte quotas, namespace,
  lexical, and `FragmentMode` switches) or explicit constructor parameters. Operations include
  `StartElement`, `Attribute`, `Text`, `TextUtf8`, `AttributeUtf8`, `BinHex`, `Base64Value`,
  `CharacterReference`, `EndElement`, `FullEndElement`, `Comment`, `ProcessingInstruction`, `CData`,
  `XmlDeclaration`, `AddInheritedNamespace`, `AddInheritedNamespaceUtf8`, validated
  `WriteRawUtf8(ReadOnlySpan<byte>)`, pre-encoded `XmlEncodedText` overloads, `Complete`,
  `BytesWritten`, and reusable `Reset()` / `Reset(IBufferWriter<byte>)` /
  `Reset(IBufferWriter<byte>, XmlWriterOptions)`.
- **`Utf8XmlStreamWriter`** (`public sealed class Utf8XmlStreamWriter`): bounded async streaming
  writer over a borrowed `Stream`, supporting `XmlWriterOptions`, staging budgets (1 byte–1 MiB),
  `AddInheritedNamespace`, `AddInheritedNamespaceUtf8`, `XmlEncodedText` overloads,
  `Reset()` / `Reset(Stream)` / `Reset(Stream, XmlWriterOptions)`, `CompleteAsync`, explicit
  `FlushAsync`, and `BytesWritten`.

> **Historical `#155` surface (retired in `#491`):** The initial `#155` Core import exposed four
> stateful classes — a push-based `Utf8XmlReader` (`Feed(...)` returning owned `Token[]` batches
> with nested `TokenKind`, `Token`, `Limits`, `FailureKind`, and `PolicyException`) and a
> `Utf8XmlStreamReader` wrapper alongside `Utf8XmlWriter` and `Utf8XmlStreamWriter`. Those push
> reader APIs were retired in `#491` in favor of the `ref struct Utf8XmlReader` above. The detailed
> writer contract sections below record the original `#155` specifications for writer operations
> that continue to ship on `Utf8XmlWriter` and `Utf8XmlStreamWriter`.

## Selected text ranges

`Utf8XmlWriter.Text(string value, int index, int count)` and
`Utf8XmlStreamWriter.TextAsync(string value, int index, int count,
CancellationToken cancellationToken = default)` select UTF-16 code units without
creating a substring. Only the selected range is XML-character validated; splitting
a surrogate pair rejects before closing the pending start tag. Invalid characters
outside the range are ignored. Negative index/count or an overrun throws
`ArgumentOutOfRangeException` (index checked first), after the usual active,
element-state and null checks. An empty range behaves like `Text("")`.
The stream overload uses the normal bounded staging, exclusion, cancellation and
transport path; quotas, terminal failures and borrowed ownership are unchanged.
Attribute and namespace staging are unchanged.

## Synchronous UTF-8 element text

`Utf8XmlWriter.TextUtf8(ReadOnlySpan<byte> value)` is a distinct synchronous
operation for escaped element text in every namespace/lexical mode combination.
An active element is required; empty input seals a pending start tag like `Text("")`.
The entire input is preflighted before `CloseStart`, using `Rune.DecodeFromUtf8`
and the existing XML 1.0 Char predicate. Malformed, overlong, surrogate, out-of-range
or truncated RFC 3629 encodings and forbidden XML characters throw `ArgumentException`
without replacement decoding or committing a pending tag.

Emission decodes and revalidates into a fixed 1024-character stack buffer, always
retaining complete scalars (including surrogate pairs), then calls the existing
text escaping path. There is no whole-string conversion or whole-value buffer.
Ampersand, less-than, greater-than and CR use the same escaping as `Text`;
always escaping greater-than prevents literal `]]>` across chunks and calls.
No unchecked caller bytes reach encoding after sink callbacks: only locally stable,
validated characters are encoded, and subsequent chunks are decoded again after
callbacks. Changed invalid input therefore rejects when encountered; earlier output
may already have advanced and is not rolled back.

The caller must keep the entire input stable and available throughout the call,
including pending-tag and output callbacks, and disjoint from all sink destination
memory. Chunk stability is not a snapshot or permission for concurrent mutation;
valid changes to future input are not detected. No input or sink memory is retained.
Existing output-byte quotas, `BytesWritten`, namespace commit, sticky faults,
callback reentry rejection and borrowed sink ownership are unchanged. Serializer routing
is unchanged. This is a source contract, not executed verification.

## UTF-8 attribute values

`Utf8XmlWriter.AttributeUtf8(string name, ReadOnlySpan<byte> value)` accepts strict UTF-8 in every writer mode. It performs the active/open-tag checks before decoding, rejects invalid UTF-8 or XML characters before attribute registration, and then shares the existing `Attribute` validation, escaping, quota, namespace and callback path. A raw byte-length guard checks remaining document and namespace pending-tag budget before decoding; exact escaped and markup costs remain enforced by that path. Empty input is valid, BOM bytes are not stripped, and the input is never retained. Decoding allocates one immutable string; this API is not allocation-free. No existing `Attribute` behavior changes.

`Utf8XmlStreamWriter.AttributeUtf8Async` accepts `ReadOnlyMemory<byte>` and follows
the stream writer's guarded asynchronous dispatch. Before accessing `.Span` or
performing decoding, it rejects raw input longer than the fixed staging budget;
empty input is valid. This pre-admission bound does not guarantee acceptance:
escaping and markup can exceed the per-operation budget, and namespace mode also
applies the same budget to the cumulative deferred pending start tag. It adds no
staging buffer. Keep the input stable until the operation completes. Namespace
staging retains the decoded string, not the caller’s memory; staging alone does not
advance `CompletedWriteBytes`. No zero-allocation guarantee is made.

## Synchronous hexadecimal element text

`Utf8XmlWriter.BinHex(ReadOnlySpan<byte> value)` emits two uppercase ASCII hex
characters per input byte as safe element text, without lexical mode or a string
intermediate. It requires an active element; empty input seals the pending start
tag just like `Text("")`. Namespace validation/commit, terminal failure, callback
reentry rejection and borrowed sink ownership follow the existing text contract.
This is not raw output: caller bytes cannot bypass XML grammar. The stream
counterpart is `Utf8XmlStreamWriter.BinHexAsync`.

One fixed 1024-byte stack scratch buffer is reused for chunks of at most 512 input
bytes. Each chunk is encoded before its sink callbacks using the .NET 10
`Convert.TryToHexString(ReadOnlySpan<byte>, Span<byte>, out int)` uppercase UTF-8
overload. The guarded `GetSpan`/copy/`Advance` path requests at most 1024 output
bytes per chunk, rejects undersized buffers, checks remaining document quota and
counts bytes only after successful `Advance`. A failure can leave earlier chunks
committed; there is no whole-operation buffer or rollback.

The caller must keep the entire input stable for the duration of the call,
including all sink callbacks, and disjoint from all destination memory supplied
by the sink. Scratch encoding protects the current chunk from callback-time input
changes, but does not snapshot future chunks or input before pending-tag callbacks.
Neither input nor destination memory is retained after the call.

## Complete Base64 element values

`Utf8XmlWriter.Base64Value(ReadOnlySpan<byte>)` writes one complete standard-alphabet
Base64 value per call, with required `=` padding and no line breaks. Calls do not
carry partial triples: encoding two separate values is not stream continuation
and need not equal encoding their concatenated input. No lexical mode is required;
an active element is required and empty input seals a pending start tag.

The shared binary path retains BinHex's guards and callbacks. Base64 uses BCL
`System.Buffers.Text.Base64.EncodeToUtf8` with at most 768 input bytes per chunk
(full chunks aligned to triples), the same 1024-byte scratch, and bounded output
size `4 * ((chunkLength + 2) / 3)`. It verifies `Done`, consumed and written counts
before sink callbacks. There is no whole-operation size calculation or buffer.
Input must remain stable and disjoint from sink destinations throughout callbacks,
including pending-tag callbacks. Quotas and `BytesWritten` count encoded output
and markup; failures are terminal and can leave earlier chunks committed.

`Utf8XmlStreamWriter.Base64ValueAsync(ReadOnlyMemory<byte>, CancellationToken = default)`
uses the same lease, cancellation and staging path as `BinHexAsync`: memory is
accessed only after lease/state/cancellation checks and must remain stable and
available until settlement. After those checks and stage reset, the writer rejects
BinHex input longer than `stage.Capacity / 2` and Base64 input longer than
`3 * (stage.Capacity / 4)` before accessing `memory.Span`. These input limits follow from the exact payload sizes:
`2 * n` bytes for BinHex and `4 * ceil(n / 3)` for padded Base64. Oversize input
faults the adapter before span acquisition or element-state validation and advances
neither byte counter. An admitted payload plus pending markup must still fit one stage
and the remaining document budget. Staging failure sends no operation bytes.
At most one destination write occurs.
`BytesWritten` counts staged bytes; `CompletedWriteBytes` counts writes observed
to succeed, including a successful write followed by observed cancellation.
Other failures/cancellation are terminal; a failed write may deliver an unknown prefix.

`Utf8XmlStreamWriter.TextUtf8Async(ReadOnlyMemory<byte>, CancellationToken = default)`
passes the memory's span to the synchronous `Utf8XmlWriter.TextUtf8` stage only
inside the guarded operation, after lease/state/cancellation checks. For custom
memory managers, `GetSpan` is therefore invoked under that guard. Keep the memory
stable and disjoint from destination buffers until the returned operation settles.
For both `TextUtf8Async` and `AttributeUtf8Async`, an input longer than the staging
budget faults the writer before `GetSpan`, UTF-8 validation, or element-state checks.
Escaping never shortens valid UTF-8. An input exactly as long as the budget can still
overflow it after escaping or adding pending markup. Neither validation nor staging
failures send bytes to the destination for that operation.
The private stage bytes counted by `BytesWritten` are distinct from successfully acknowledged
writes counted by `CompletedWriteBytes`; a failed transport may have accepted an
unknown prefix. This async entry point reuses the synchronous UTF-8 text implementation;
it is not a second encoder implementation and makes no performance claim.

## Matching token expanded names

`Token.HasExpandedName(ReadOnlySpan<char> localName, ReadOnlySpan<char> namespaceUri)`
uses local-name-first order, like `XmlReader.GetAttribute(localName, namespaceURI)`.
It compares exact ordinal UTF-16 spans over the token's already-owned lexical `Name`
and `NamespaceUri`, without allocation, caching, prefix/URI normalization or reader
re-entry. It neither changes those snapshots nor adds local-name/prefix getters or
changes record equality. Only `StartElement`, `EndElement`, `Attribute` and
`NamespaceDeclaration` can match; all other kinds, including processing instructions
and XML declarations, return false. Compare `Kind` too when start versus end matters.

For namespace-aware input
`<p:item xmlns:p="urn:items" xmlns:q="urn:items" xmlns="urn:default" id="7"><q:item/></p:item>`,
both `p:item` and `q:item` element tokens match
`token.HasExpandedName("item", "urn:items")`; their lexical `Name` values remain
`p:item` and `q:item`. The unprefixed `id` attribute matches
`token.HasExpandedName("id", "")`, not `("id", "urn:default")`: default namespaces
do not apply to unprefixed attributes. For example:

```csharp
if (token.Kind == Utf8XmlReader.TokenKind.StartElement &&
    token.HasExpandedName("item", "urn:items"))
{
    // Handle either prefix alias, but not its end token.
}
```

Namespace declarations match their own expanded name, not the binding in `Value`:
default `xmlns="urn:default"` matches `("xmlns", "http://www.w3.org/2000/xmlns/")`,
and `xmlns:p="urn:items"` matches `("p", "http://www.w3.org/2000/xmlns/")`.
Namespace-free reader names match with an empty namespace URI.

An empty requested local name never matches. Null stored `Name` or `NamespaceUri`
returns false. Caller-created tokens are not NCName-validated or namespace-resolved;
leading/trailing colons and multiple separators return false rather than matching a
misleading suffix. Otherwise comparison uses only the stored name and URI; it does
not inspect `Value` or prove a caller-created token is valid XML. The matching method
allocates nothing; creating tokens and parsing batches still allocate.

## Grammar, encoding and security

The base profile is one XML 1.0 document: namespace-free NCNames, attributes, text,
empty elements, predefined references and numeric character references. Empty elements
produce start and end events. Literal CR/CRLF normalize to LF; literal attribute XML
whitespace normalizes to space; referenced characters retain their values. Text events
occur at markup boundaries, not feed boundaries, with empty text omitted.

Reference recognition retains constant auxiliary state across feeds: at most four
ASCII spelling bytes plus a physical reference-length counter for the exact named
references `amp`, `lt`, `gt`, `apos` and `quot`, or a bounded numeric accumulator
with radix and invalid flags. No reference spelling string or growing prefix is
retained. Decimal and lowercase-`x` hexadecimal references admit arbitrarily many
leading zeros within the existing physical token/document quotas. Invalid numeric
digits, overflow and unknown spellings still report only at the semicolon, so a
physical quota may reject first. Invalid reference whitespace/non-ASCII and forbidden
XML characters (including ASCII NUL) retain immediate rejection. `&#;` remains an
unknown reference and `&#x;` an empty numeric reference. This changes no limits,
normalization, consumed positions or terminal failure/EOF behavior; output value
strings and event batches still allocate.

`namespaceAware` (writer: `namespaceMode`) independently opts into scoped QNames,
explicit namespace declarations and resolved namespace URIs. Default mode rejects
colons and `xmlns`. Namespace mode validates complete start tags before publishing
reader start/attribute events, preserves source attribute order, enforces reserved
bindings and expanded-name attribute uniqueness, and does not apply the default
namespace to unprefixed attributes. Writers require explicit declarations; they do
not synthesize prefixes.

The shared namespace scope interns declaration URI text by ordinal content into
scope-owned binding objects. Expanded attribute-name duplicate checks hash binding
identity plus local name, not the URI contents for each ordinary attribute. Every
prefix declaration retains one reference, including aliases and shadowed declarations;
popping its frame releases that reference and removes a non-singleton URI from the
registry when its last declaration leaves scope. Empty and implicit `xml` bindings
use fixed identities and need no reference counts. Namespace-free
tags do not add registry entries. Removing a binding releases the entry, not the dictionary’s high-water capacity or strings still referenced by returned tokens. Failed pushes release their acquired references
without publishing a frame.

Visible prefixes use one scope-local ordinal prefix-to-binding index, so normal
resolution does not scan ancestor frames. Each frame retains undo entries only for
its declarations: the acquired binding and the previous visible binding, if any.
Inherited bindings are never copied per tag; a tag without declarations allocates
neither a binding map nor an undo list. Pop restores the previous visible prefixes
and releases only that frame's declaration references. Shadowed declarations remain
counted in the URI registry until their owning frames leave scope, including aliases
and redeclarations of the same URI. A rejected push restores both indexes and counts;
the frame is published only after the whole tag validates. Same-tag declarations are
resolved before ordinary attributes, regardless of source order; default namespaces
still exclude unprefixed attributes, and the implicit `xml` and empty bindings remain
fixed. Reader events and writer current-tag sink callbacks still follow validation.
Returned namespace strings retain the same ordinal content, not a promised object
identity. This adds no quota, profile or public API.

Push skips the lexical duplicate set for a single attribute, but still validates every
QName and declaration in the first pass, preserving lexical-duplicate and binding
error precedence. Only ordinary prefixed attributes need a second pass, after all
same-tag declarations and element-prefix resolution. Every such prefix is resolved,
even for a singleton attribute. Unprefixed attributes always use the empty binding;
ordinary prefixes cannot bind an empty URI, so their expanded names cannot collide
with unprefixed attributes. The expanded-name set is needed only when at least two ordinary attributes
are prefixed. Tags without ordinary
prefixed attributes skip that pass entirely. Indexed iteration avoids interface
enumerator allocations on the single ordinary-attribute, declaration-free path.
QName validation uses spans and returns the colon index instead of splitting names
into prefix/local strings. Prefix resolution uses the existing ordinal dictionary's
.NET 10 `GetAlternateLookup<ReadOnlySpan<char>>()`; it adds no cache or index.
Only stored declaration prefixes and local names inserted into the expanded-name
set need substring materialization. The second pass reuses the first pass's QName
validation: both production callers supply their own private staged lists of immutable
strings, unchanged during `Push`, before events or sink callbacks. The standalone
`AttributeNamespace` entry still validates arbitrary QNames before lookup, including
namespace declarations. String and span NCName checks share the same scalar loop;
the string overload retains its null rejection and empty-name behavior, including
in the linked generator and experimental projects.

This is a source-only change, not a measured allocation or throughput result.
The existing allocation regression check compares warmed scope pushes with one unprefixed
attribute against empty pushes. It is not an end-to-end throughput measurement.
The historical probes below do not verify this span-based candidate.

In a local Release probe, 32 siblings each used eight attributes in one inherited namespace. With a 2,060-character URI, median time per document across three warm processes ranged from 385–393 µs before to 107–109 µs after for writing, and 471–475 µs before to 189–192 µs after for reading (including checking the returned URIs). Wire digests and token counts matched. Allocations rose by 280 bytes per document on both routes. With a 36-character URI, read timing ranges overlapped. These are fixture observations, not a general throughput guarantee.

A separate prefix-depth probe used 32 nested elements, with the binding on the outermost element and 32 siblings carrying eight prefixed attributes each at the bottom. Across three warm Release processes, median time per document changed from 172–179 to 126–140 µs for reading (including URI checks) and from 126–129 to 98–101 µs for writing. Both routes allocated 9,928 fewer bytes per document. At depth one the reduction was 3,448 bytes. Before/after wire digests and event counts matched for each input. These results include the declaration-free frame changes, not just lookup time.

`lexicalMode` independently enables validated XML declarations,
comments, PIs and CDATA. `TokenKind` is exactly `StartElement`, `Attribute`, `Text`,
`EndElement`, `NamespaceDeclaration`, `XmlDeclaration`, `ProcessingInstruction`,
`Comment`, `CData`, `DocumentWhitespace` (appended last, with existing numeric values unchanged);
`Token` contains `Kind`, lexical `Name`, `Value`, and `NamespaceUri`.
Lexical support is not byte-preserving roundtrip or canonicalization. Writer lexical
comment, PI and CDATA literals reject CR rather than silently normalize it; comments reject `--` and a trailing
hyphen, PIs reject reserved `xml` targets and `?>`, and single-section `CData` rejects `]]>`.
Declarations must be the first grammar operation, after any explicit UTF-8 preamble;
`Complete` does not implicitly close open elements.

`Utf8XmlWriter.Utf8Preamble()` and
`Utf8XmlStreamWriter.Utf8PreambleAsync(CancellationToken cancellationToken = default)`
require `lexicalMode=true` and emit exactly the three physical UTF-8 BOM bytes
`EF BB BF` through the existing strict UTF-8, document-quota and sink path. They
are allowed only before any grammar operation and while `BytesWritten` is zero:
a staged namespace start tag already disallows them, even before it emits bytes.
Success does not start the grammar, so either declaration API, a root element or
legal document Misc may follow. A repeated or late preamble or a lexical-mode
error is terminal. Reentry and terminal-state guards retain declaration-style
precedence and do not poison an active callback owner.

The async form uses the existing lease, cancellation fences, bounded staging and
awaited transport settlement. The three bytes count toward document and staging
budgets; a staging failure sends no bytes from that operation. Borrowed sinks and
streams remain open, with no implicit flush. A successful flush alone does not
consume preamble or declaration eligibility; a flush after the preamble does not
permit another preamble. Initial means the beginning of this writer's output,
not `Stream.Position == 0`: no position query, seek or stream reset is performed.
This is an explicit physical preamble, not text output or an unchecked raw-byte API.

Writer `void DocumentWhitespace(string value)` and stream writer
`ValueTask DocumentWhitespaceAsync(string value, CancellationToken cancellationToken = default)`
require `lexicalMode=true` and depth zero: before the root or after its explicit
`EndElement`/`EndElementAsync` close, before `Complete`/`CompleteAsync`. They do not
close an open element or create an implicit root. The whole operand is validated
before any output: null throws `ArgumentNullException`; empty or any character
other than space, TAB, CR or LF (XML 1.0 Fifth Edition S [3]) throws
`ArgumentException`. This is not general Unicode whitespace, escaped text or raw
output. A successful nonempty operation consumes the first declaration slot, so
an XML declaration must precede it.

Whitespace is emitted as literal UTF-8 bytes, including CR; it is never escaped as
`&#xD;` (character references are not legal in document Misc). Physical output thus
preserves CR/CRLF, while XML readback normalizes literal CR and CRLF to LF. The
token readers by default ignore whitespace outside the root, even in lexical mode.
Opt-in `DocumentWhitespace` tokens can be replayed through these writer methods
for semantic read-to-write replay, not raw-byte EOL preservation.

Normal active-state/reentry precedence, terminal admitted failures, sink callbacks
and document-byte quotas apply. Buffer-sink quota/callback failures can leave a
prefix committed; there is no rollback. The async method uses the existing
exclusion lease and cancellation fences as one bounded staged operation. Staging
failure sends no bytes from that operation; earlier output remains committed.
Transport is awaited to settlement, and failures can leave an unknown delivered
prefix. Neither API flushes, closes, disposes or changes ownership of its borrowed
sink/stream. These source contracts are not execution or readiness evidence.

Writer `void CDataSections(string value)` and stream writer
`ValueTask CDataSectionsAsync(string value, CancellationToken cancellationToken = default)`
require lexical mode and an active element. They validate the entire input with the
existing XML-character and no-CR rules, and validate placement before closing a
pending start tag. Each literal `]]>` is split between its `]]` and `>` into adjacent
CDATA sections. For `a]]>b`, the exact content wire is
`<![CDATA[a]]]]><![CDATA[>b]]>`; inside `<r>` the lexical reader token sequence is
`StartElement("r")`, `CData("a]]")`, `CData(">b")`, `EndElement("r")`.
This preserves concatenated character content, not a single CDATA token. Empty
input emits one `<![CDATA[]]>`; input without `]]>` is byte-identical to `CData`.
Existing `CData`/`CDataAsync` remain strict single-section APIs and still reject `]]>`.

Splitting scans shrinking spans in linear time, writing span runs and fixed wrappers
through the existing bounded UTF-8 encoder; it allocates no split strings or
caller-sized encoded temporary. Every wrapper and pending start-tag byte counts
against the document quota. Buffer-sink failures remain terminal and may leave
already advanced bytes, including a closed start tag or partial sections; there is
no rollback. The async call uses the existing dispatcher as **one operation**, with
one exclusion lease and staging budget for all sections plus pending start-tag output,
not one budget per section. Staging failure sends no bytes from this operation;
earlier output remains committed. Existing cancellation, transport settlement,
terminal failure and unknown-prefix partial-write semantics apply unchanged.
This is lexical element content only, not attribute/raw output or a change to any
adapter, default or serializer/backend route. These contracts are not execution,
conformance, allocation-measurement or readiness evidence.

Writer `CharacterReference(int scalar)` and
`CharacterReferenceAsync(int scalar, CancellationToken cancellationToken = default)`
require `lexicalMode=true` and an active element. They emit exactly `&#x` followed by
uppercase invariant hexadecimal digits with no leading zeros and `;`, even for ASCII,
XML whitespace, ampersands and quotes (for example `&#x41;`, `&#xD;`, `&#x26;`,
`&#x22;`). Only XML 1.0 characters are admitted: TAB, LF, CR, U+0020–U+D7FF,
U+E000–U+FFFD and U+10000–U+10FFFF. Invalid scalars throw
`ArgumentOutOfRangeException` before closing a pending start tag or writing bytes;
admitted failures still fault the writer. This is element content, not an attribute
or unchecked raw-output API; reader tokens still expose decoded character values.
The reference uses at most ten stack-allocated characters and is passed as one
complete reference to the existing internal write path after closing the start tag.
Its full wire spelling and any pending start-tag output count against the document
byte quota and stream operation staging budget. A buffer-sink quota or callback
failure may leave the start tag committed; advanced bytes are not rolled back.
Stream validation and formatting run inside the existing operation exclusion lease,
after the cancellation check, with the same staging and post-transport cancellation
fences. Staging failure sends no bytes from that operation, not a rollback of earlier
output. Constructors, defaults and ordinary text escaping are unchanged.

Writer `void PredefinedEntityReference(string name)` and stream writer
`ValueTask PredefinedEntityReferenceAsync(string name, CancellationToken cancellationToken = default)`
require `lexicalMode=true` and an active element, just like numeric character
references. Only the exact case-sensitive bare names `lt`, `gt`, `amp`, `apos` and
`quot` are accepted, emitting respectively `&lt;`, `&gt;`, `&amp;`, `&apos;` and
`&quot;`. After state, lexical-mode and element checks, null throws
`ArgumentNullException`; every other name throws `ArgumentException`, including
empty, uppercase, whitespace, numeric, unknown and already-delimited names.
Validation precedes any bytes or pending start-tag commit from this operation.
Length-gated constant comparisons select constant wire literals without scanning
or allocating a caller-sized string. Admitted failures remain terminal; reentry
and terminal-state precedence match `CharacterReference`.

This is element content only, not an attribute, DTD/general entity or raw-output
API. Reader tokens still contain decoded values, not preserved entity spellings.
The complete literal uses the existing write path and document byte quota; a
pending start tag can already be committed when a buffer-sink quota/callback
failure occurs. The async API dispatches inside the existing operation lease,
after cancellation admission, using the same bounded staging, transport settlement
and cancellation fences as numeric references. Staging failure sends no bytes from
that operation; earlier output is not rolled back. No constructor, default, ordinary
text escaping or serializer/backend routing changes.

`Utf8XmlWriter.Xml10Declaration(string version, bool includeEncoding, bool? standalone)`
and `Utf8XmlStreamWriter.Xml10DeclarationAsync(string version, bool includeEncoding,
bool? standalone, CancellationToken cancellationToken = default)` explicitly write
XML 1.0 Fifth Edition [26] VersionNum spelling. They require lexical mode and the
first grammar operation (after any explicit UTF-8 preamble), just like the existing
declaration methods. After reentry/terminal, lexical-mode and first-grammar-operation
checks, null throws `ArgumentNullException` and
anything other than `1.[0-9]+` throws `ArgumentException`, before any sink callback.
Only ASCII digits are accepted; no trimming, numeric parsing or raw markup is used.
The exact version text is retained, including leading/trailing zeroes and literal
`1.1`; none selects XML 1.1 character, name or line-ending rules.

The original `XmlDeclaration`/`XmlDeclarationAsync` still emit `1.0` with unchanged
callback chunks and quota boundaries; explicit `1.0` shares that path. Other versions
are emitted through bounded runs, without constructing an unbounded declaration.
Existing document quotas and terminal failure behavior apply; a synchronous sink
failure can leave a prefix. The async method uses the normal operation gate,
cancellation admission, bounded staging and awaited transport settlement. Staging
failure sends no bytes from the operation, not a rollback of earlier output.
Reader acceptance of non-`1.0` spelling requires the opt-in below and remains subject
to reader limits. This is not arbitrary reader/writer roundtrip preservation.

The original optional reader constructors and defaults are unchanged and delegate
with `allowXml10VersionNumbers=false`. Explicit opt-in uses required arguments only:

```csharp
new Utf8XmlReader(limits, namespaceAware, lexicalMode, allowXml10VersionNumbers);
new Utf8XmlStreamReader(stream, bufferSize, limits, namespaceAware, lexicalMode, allowXml10VersionNumbers);
```

`allowXml10VersionNumbers=true` requires `lexicalMode=true`; otherwise construction
throws `ArgumentException` before any stream callback (including `CanRead`). With
both enabled, every syntactically valid VersionNum `1.[0-9]+` is processed as
XML 1.0 Fifth Edition per §2.8, including `1.1`, `1.00` and `1.234`. This is not
XML 1.1 support: character/reference, name, namespace and line-ending rules remain
XML 1.0. The complete declaration is validated without rewriting bytes or changing
its version text in the declaration token; existing lexical normalization and token
representation remain unchanged. Malformed declarations, DTD denial, quotas and
sticky failure/EOF lifetimes remain unchanged. The original `x-rmt-008b` input is
expected to reach unsupported DTD policy, not fully pass. No serializer/backend,
caller routing or edition-matrix selection changes.

In lexical mode, `<!DOCTYPE` followed by XML whitespace is a DTD policy refusal
only in the prolog. Once the root has started, XML 1.0 [1], [22] and [43]
exclude a doctypedecl both in element content and in the epilog. The same opener
there throws an ordinary `FormatException` at the whitespace byte, without
reading the declaration body. This distinction does not enable DTD parsing or
imply that an unsupported prolog declaration is well-formed.

Document whitespace preservation is independently opt-in through new terminal overloads
with **all arguments required** (the old signatures and optional defaults are unchanged):

```csharp
new Utf8XmlReader(limits, namespaceAware, lexicalMode, allowXml10VersionNumbers, preserveDocumentWhitespace);
new Utf8XmlStreamReader(stream, bufferSize, limits, namespaceAware, lexicalMode, allowXml10VersionNumbers, preserveDocumentWhitespace);
```

`preserveDocumentWhitespace=true` requires `lexicalMode=true`, otherwise construction
throws `ArgumentException` before stream callbacks; existing null, buffer-size,
version-switch and limit validation ordering and operation leases remain unchanged.
Old overloads delegate with preservation disabled. When enabled, only exact XML S
(space, TAB, CR, LF) at depth zero is buffered in the existing text buffer. Literal
CR and CRLF normalize to LF through the existing scalar path, including across feeds.
One contiguous run emits one nonempty `DocumentWhitespace` value at the next markup
opener or after validated final EOF, never at a feed boundary. `Name` and
`NamespaceUri` are empty. Element text and CDATA are unchanged. References and other
outside-root text still reject; whitespace does not permit a late declaration,
an empty document or a document with no root.

Buffered whitespace uses existing bounded Append accounting; published values count
against `MaxOutputCharacters` and each new event against `MaxTokens`. Physical XML S
scalars, including both halves of CRLF, still count against `MaxTokenScalars`;
only enabled whitespace emission introduces a new reset of that event interval.
Disabled behavior and quota intervals are unchanged. `MaxDocumentBytes`, Feed positions
and `BytesProcessed` retain physical-byte accounting, not normalized-value lengths.
A failing feed returns no events from that call; earlier batches, including whitespace
before a later invalid root or declaration, remain provisional until successful final
EOF. No rollback is provided. Stream cancellation, read-ahead, settlement, terminal
failure and borrowed-stream ownership remain unchanged; final whitespace tokens are
returned before null, subject to the existing cancellation fences. These are source
contracts, not executed verification or readiness evidence.

Strict UTF-8 rejects malformed/overlong encodings, surrogates, forbidden XML characters,
and truncated final scalars. After `E0`, `ED`, `F0`, or `F4`, the first continuation
must respectively be `A0–BF`, `80–9F`, `90–BF`, or `80–8F` (hex). A second byte
outside that range fails immediately, even on a nonfinal feed; bytes after it are not
charged or consumed by the parser. The document-byte quota is still checked before
decoding that byte. A viable but unfinished prefix can still span feeds.
An optional BOM is consumed only at byte zero, even split
across feeds. Later U+FEFF is ordinary data/name content, not XML whitespace outside
the root. UTF-16/32 input and non-UTF-8 declaration encodings reject; lexical declarations
are XML 1.0 and, when encoding is supplied, UTF-8. In lexical mode, a physically
observed initial UTF-8 BOM plus a syntactically complete XML 1.0 declaration naming
one of these exact, case-insensitive legal EncNames is a contradiction:

- ASCII: `US-ASCII`, `ASCII`.
- Latin-1: `ISO-8859-1`, `ISO_8859-1`, `latin1`, `l1`, `IBM819`, `CP819`, `csISOLatin1`.
- UTF-16/32 and related names: `UTF-16`, `UTF-16LE`, `UTF-16BE`, `unicode`, `unicodeFFFE`,
  `ucs-2`, `iso-10646-ucs-2`, `UTF-32`, `UTF-32LE`, `UTF-32BE`, `ucs-4`, `iso-10646-ucs-4`.
- Other known incompatible names: `iso-8859-2`, `windows-1252`, `utf-7`.

These names throw an ordinary `FormatException`, not an `Unsupported`
`PolicyException`. The token and stream readers share the finite conflict list; neither
consults encoding providers for this check. `UTF8` and unknown legal EncNames remain
unsupported token policy even with a BOM. `ISO_8859-1:1987` remains malformed token declaration syntax
because a colon is not legal in EncName; native-only aliases are not token aliases.
The entire declaration must validate before this distinction is made. Without that BOM, or
for an unknown encoding alias, a syntactically valid non-UTF-8 declaration remains
unsupported policy. By default, XML 1.1 is not adjudicated as a BOM contradiction:
its unsupported-version policy retains precedence. With version-number opt-in,
the same BOM/known-incompatible-encoding contradiction applies to every admitted
`1.[0-9]+` version, after the entire declaration validates; unknown aliases and
non-BOM non-UTF-8 declarations still reject as unsupported encoding policy.
Malformed declarations remain syntax errors. Later literal or referenced U+FEFF
does not establish BOM evidence. This adds no encoding sniffing or retry.
The reader validates a declaration's single owned body string before emitting that
same string as the token value. Declaration field values are spans over that body,
not separate substring copies. The finite incompatible encoding names are compared
ordinally, case-insensitively, without an uppercased copy, only when an initial BOM
and an admitted version make the distinction relevant. Body strings and event
batches still allocate; this is not an allocation-free or measured speed claim.
Sharing the native UTF-8 BOM check adds nine legal conflict names to the token reader;
its previous list covered 15. The native reader's separate wide-signature checks are
unchanged. Historical runs for eight canonical names do not verify all 24 legal
spellings or the behavior of this revision.
Token writer output is strict UTF-8 and remains BOMless by default. Only the explicit
lexical-mode preamble methods above emit an initial BOM; ordinary text U+FEFF remains
content, not a request for a preamble. Serializer and other backend defaults are unchanged.
DTD and external entities remain prohibited in every switch combination: no resolver,
network/file fetching or parser retry. There is no unchecked raw-output bypass.

**Compatibility is explicit path selection, not fallback.** Existing general serializer
stream and copying byte-span routes continue using System.Xml's encoding-aware behavior,
including supported BOM UTF-16 and declared Latin-1 inputs. The `utf8` parameter name
on an old API is not permission to narrow that contract. New token and token-stream
paths are strictly UTF-8. Never automatically route non-UTF-8 input, retry after a syntax
error, or silently switch engines. Future serializer adoption requires a separate decision.

Reader `Limits` defaults and units are:

| Limit | Default | Accounting |
|---|---:|---|
| MaxDepth | 64 | Open elements |
| MaxAttributes | 256 | Attributes per element |
| MaxNameCharacters | 1024 | UTF-16 code units |
| MaxTokenScalars | 1048576 | Physical Unicode scalars since preceding event, including syntax; staged namespace start tag is one interval |
| MaxOutputCharacters | 16777216 | Cumulative event name/value/namespace-URI UTF-16 units |
| MaxTokens | 1048576 | Published events |
| MaxDocumentBytes | 67108864 | Physical input bytes, including BOM |

All reader limits must be positive and are checked before bounded growth. While a
namespace-aware start tag is pending, its local staging check counts the element name,
completed attributes, and the current attribute name and decoded value together. A
value that exceeds this limit fails at the first excess scalar (at `;` for a reference),
not at the closing quote. Cumulative output and resolved URI charges still apply at
publication; no tokens from an incomplete namespace tag are returned.

Writer
limits are explicit: positive depth, name UTF-16 length and emitted UTF-8 document bytes
(including escaping/markup); attribute count may be zero. Stream writer staging also
caps the retained pending namespace tag. A pending tag plus the next operation can
exceed staging even if each individually fits. Split ordinary large text only at scalar
boundaries. These budgets are not a total process-memory, allocation-free or CPU-time
promise: output strings/batches and caller-retained events allocate and remain live.
Reader malformed syntax uses `FormatException`; structured `PolicyException` derives
from it with `ResourceLimit` or `Unsupported`. Preserve the existing error categories,
not invented conformance passes for policy exclusions.

## Explicit full end tags (#9)

`Utf8XmlWriter.FullEndElement()` and
`Utf8XmlStreamWriter.FullEndElementAsync(CancellationToken cancellationToken = default)`
close the current element with an explicit `</name>` tag, including when empty:
`<r></r>` rather than `<r/>`. They work in every namespace/lexical switch
combination; lexical mode is not required. Existing `EndElement` operations are
unchanged: an open start tag uses `/>`, otherwise an explicit end tag is written.
This is a finite lexical choice, not additional infoset preservation or a reader,
serializer-routing or backend-adoption change.

The full-close operation shares the existing close path, checking for an active
element before committing a pending start tag through `CloseStart`. Namespace
validation runs before output. For a still-pending namespace start tag, the writer
checks the full close against the remaining document and pending-tag byte budgets
before the first sink callback. Replacing `/>` with `></name>` needs two extra
markup bytes plus the UTF-8 byte length of `name`. An over-budget close faults
without emitting that element; earlier output is not rolled back. This does not
make arbitrary sink failures atomic or change namespace-free writes. The experimental writer adapter routes
`WriteFullEndElement` through this operation, after its existing base64 draining,
not through synthetic empty text.

The async form stages the entire close as one bounded operation under the existing
lease and cancellation fences. Staging failure sends no bytes from that operation;
earlier output is not rolled back. Transport is awaited to settlement, and faults
precede cancellation observed afterward. Neither form flushes, closes or disposes
its borrowed sink/stream. These are source contracts, not executed verification.

## Positions, lifetimes and terminal behavior

Input span/sequence memory and segment chain must remain stable during `Feed`; no input
memory is retained afterward. Returned arrays and immutable strings are owned and remain
valid across calls (the caller can mutate its array). This is not borrowed zero-copy.
A successful feed consumes its whole supplied slice, even incomplete syntax/UTF-8.
The span count and sequence position are **relative to that call**, after the detecting
byte on parse/quota error, including the byte rejected by the document-byte quota before
decoding. EOF errors report input length/end. A sequence access failure before reading
bytes in a segment reports that segment's start. Positions are not token-start locations,
line/column diagnostics or stream delivery receipts; normalization prevents interpreting
UTF-16 value lengths as byte offsets.

Both readers expose `public long BytesProcessed`: cumulative physical bytes admitted
by the existing document-byte quota before decoding. The push reader exposes its
existing counter directly; the stream adapter forwards that value. BOM bytes and
incomplete UTF-8/token bytes count. A document-quota-rejected byte does **not** count,
although the per-call `Feed` out count/position includes that byte. Malformed UTF-8,
syntax and other failures after charging include the detecting byte; EOF-only failures
add nothing. This is neither a token boundary nor a successful-parse count.

For example, feeding the four ASCII bytes `<r/>` with `MaxDocumentBytes: 3` throws
on `>`: the span overload reports `consumed == 4`, but `BytesProcessed == 3`.
With a stream adapter using a four-byte buffer and a stream that returns all four
bytes in one read, the same quota failure leaves `BytesProcessed == 3` even though
the borrowed stream has advanced four bytes. Transport read-ahead is not parser
progress. Bytes read but canceled before feeding also do not count; bytes already
charged before cancellation remain counted.

Both readers expose `public bool? HasUtf8Preamble`, a physical observation of
only the first three bytes admitted by the document-byte quota, before decoding.
It is `null` with no admitted byte or an undecided `EF` or `EF BB` prefix,
`false` at the first mismatch (including invalid UTF-8), and `true` exactly when
`EF BB BF` has been admitted. Empty feeds and EOF do not settle an undecided
prefix: it remains `null` even after a final incomplete-input error. Once true
or false, it never changes. True may precede an invalid document; false does not
identify an encoding. Later literal or referenced U+FEFF cannot change it.

Quota-refused bytes and bytes canceled before feeding do not contribute. Stream
read-ahead can therefore include bytes that have not settled this observation,
even when `CompletedReadBytes` has advanced. Observe the push reader only between
settled feeds and the stream adapter only between settled operations, never during
a read or disposal. Concurrent observation is unsupported, unlike
`CompletedReadBytes`. The value remains available after EOF, failure and adapter
disposal; disposal does not reset it. This reuses admitted input with no second
sniff, side read, allocation or retry, and does not alter BOM skipping, decoding,
quotas, declaration diagnostic priorities or token events. The existing declaration
contradiction guard uses this same observation only when it is `true`.

The eight-argument `Utf8XmlStreamReader` constructor adds a required final
`limitReadAheadToDocumentQuota` switch. When true, each read requests at most the
remaining document-byte quota plus one byte, never more than the configured buffer
size. At the limit it requests one byte: zero returned means final EOF, and one
returned reaches the parser’s normal quota failure. With a three-byte quota and a
4096-byte buffer, the first request is four bytes, not 4096. This bounds requests
to the borrowed stream, not buffering inside that stream or read-ahead relative to
a syntax error. Existing overloads retain full-buffer requests.

Concurrent access to `BytesProcessed` is unsupported. Observe the push reader between
feeds and the adapter only between settled operations, not while a read or disposal
is in flight. The value remains observable after successful EOF, terminal failure and
adapter disposal; disposal neither drains input nor resets the count. No synchronization
or live-progress guarantee is provided for `BytesProcessed`.

The stream adapter separately exposes `public ulong CompletedReadBytes`, an atomic
snapshot of cumulative bytes returned by reads it has observed to complete successfully
with a count valid for the actual requested byte count. The operation gate provides
the sole writer; `Volatile.Write` publishes each positive return and `Volatile.Read`
allows concurrent observation, including while reading or disposing. Zero returns add
nothing. Pending reads, throwing or canceled awaits, and impossible negative or
larger-than-request counts contribute nothing, even if the stream moved internally.
The entire valid return counts before post-read cancellation and parsing, even if
cancellation, syntax, UTF-8, quota or another later failure terminates the operation.
The snapshot remains observable after EOF, failure and disposal and never resets.
This exception does not make other concurrent reader access supported.

This is not `Stream.Position`, upstream buffering, a quota counter or parser admission.
For the four-byte `<r/>` read with a three-byte quota above, `CompletedReadBytes` is 4
while `BytesProcessed` is 3. `ulong` preserves the exact total beyond `long.MaxValue`:
all prior successful feeds fully consume and admit their reads within the signed
document quota, and at most one additional valid read of at most 65536 bytes can
arrive before terminal failure. Thus the total fits `ulong` without saturation or
wraparound. The reference pack supports the `Volatile.Read`/`Volatile.Write` overloads
for `ulong`; no stream position query, option or quota change is needed.

`finalBlock=true`, including an empty final feed, validates complete UTF-8, closed grammar
and exactly one root. Success seals the reader; later feeds reject. A failed feed returns
no events from that call and permanently invalidates the reader, including allocation
failures. Earlier successful batches remain provisional until final EOF. No rollback,
reset or recovery. Nested feeds reject before mutation; concurrency is unsupported.

The stream reader's synchronous `Read()` calls `stream.Read(buffer, 0, request)`
directly, without an async state machine, task blocking, a cancellation parameter or
additional stream probes. It shares the async path's instance gate, parser, limits,
request sizing, returned-count validation, counters and terminal state. Negative or
over-request counts throw `IOException` (also in checked builds) before counting or
feeding. Both paths continue past empty batches. They may alternate between settled
operations, but cannot overlap each other or disposal; rejected nested operations do
not poison the active owner. Admitted transport, count or parser failures are sticky.
A synchronous read runs to settlement; no cancellation or abandonment is provided.
This is a source contract update, not executed verification or readiness evidence.

The stream reader treats a zero-byte read as final EOF, returns final tokens before
`null`, and later successful EOF calls return `null` without more I/O. Disposal is
idempotent and does not drain/validate unread input or close the stream. Overlaps and
reentrant disposal reject without changing the active operation. Disposed/faulted state
precedes async cancellation. An admitted cancellation, even pre-cancellation or cancellation
on an otherwise idempotent EOF call, faults the adapter. Pre-cancellation does no stream
or parser work. Pending reads are awaited to settlement, even on non-cooperative streams;
read faults/invalid counts precede post-read cancellation, which is checked before feed
and publication. Async cancellation is checked after counting and before feeding,
and again after feeding but before EOF state or token publication. Streams remain
open at possibly read-ahead offsets; neither read path disposes the borrowed stream.

The buffer writer borrows its sink and never flushes/disposes it. `Complete` validates
one closed document, not transport delivery; later operations reject. Sink callback
reentry rejects before mutation and may be caught by the sink. Other admitted operation
failures latch terminal state; advanced bytes cannot be rolled back.

Stream writes stage one bounded operation before transport: staging failure sends no bytes
from that operation, but preserves no whole-document atomicity. Completion validates only;
explicit flush remains available after successful completion. Overlaps/reentry reject
without poisoning the active owner. Other admitted failures and observed cancellation
are terminal. Await writes/flushes to settlement before releasing state; transport faults
win over cancellation observed afterward. A failed write may have delivered an unknown
prefix. `BytesWritten` counts model/staged bytes, not acknowledged delivery.

`BinHexAsync(ReadOnlyMemory<byte>, CancellationToken)` borrows the input until its
returned `ValueTask` settles. The memory must remain stable and available throughout
that interval. The adapter obtains the span under the operation lease, after
adapter state and cancellation checks. A nested operation attempted from a
custom `MemoryManager.GetSpan` is rejected as busy. If span acquisition throws,
the admitted operation faults the adapter without writing to the destination.
The **encoded output**, including any pending-tag bytes, must fit one stage.
Only staged bytes are passed to the destination, in at most one `WriteAsync`.

`CompletedWriteBytes` counts only buffers whose destination `WriteAsync` the adapter
has observed to succeed. Its atomic snapshot stays at the previous total during a
pending write or after a failed write. A successful write counts before the adapter
checks cancellation again. Staging alone, completion and flushing do not advance it;
neither counter measures durability or the underlying stream position. No borrowed
stream is closed, completed or implicitly flushed; no cancellation-as-settlement shortcut.

## Predeclared future performance protocol (no results)

The following is a **proposed measurement protocol**, not observed measurements or
accepted performance promises for #155. The **95%, 1.20× and 80% figures are proposed
targets**, not acceptance criteria; they require separate approval before any future
performance gate. They never authorize silently adopting this backend. The existing
[string probe](PERFORMANCE.md) is not a UTF-8 baseline. The historical experimental
source baseline is immutable commit `9429a937b37d82389e94e58e0e46cb966dbdf46f`
(`9429a93`), not a moving branch or the post-migration Core tree. Record measurements
of that exact baseline before optimization, then compare exact candidate inputs under
the same protocol:

1. Freeze source heads, runtime/SDK, OS/architecture/CPU, power/affinity/tiering/GC settings,
   switches/quotas, fixture hashes and command lines. Measure reader and writer separately,
   plus end-to-end adapters separately; never compare a token loop against model construction.
2. Use fixed small (~256 B), medium (~16 KiB) and large (~1 MiB) documents covering ASCII,
   supplementary Unicode, escaping/references, many attributes, depth and repeated collections.
   Before timing, pin each fixture's repository/path and immutable revision (or retained
   artifact), SHA-256, exact byte size, expected ordered events/values/EOF and writer
   output bytes/hash in a retained manifest. Pin generator source revision, parameters
   and seed for generated fixtures; size labels alone are not reproducible fixtures.
   Use the same manifest for baseline and candidate; no fixture/oracle edits to improve results.
   Publish actual byte sizes. Include span, segmented sequence (1/7/4096-byte chunks), and
   stream (4096-byte buffer) cases; namespace/lexical modes are separate labelled strata.
3. Preflight all fixtures outside timing: identical reader input bytes and independently
   expected ordered events/values/EOF; writer output must match frozen exact UTF-8 bytes.
   Compare against equivalent System.Xml token traversal/writing with matching settings,
   validation and full EOF, and against the unchanged finite experimental engine at
   `9429a937b37d82389e94e58e0e46cb966dbdf46f` for migration regression. Unsupported unequal-grammar cases are exclusions, not wins. JSON/native-library
   comparisons cannot substitute for equivalent XML work. Keep old oracles unchanged.
4. Include construction, owned event materialization and required buffers in per-document
   costs; report reused-state/sink experiments separately. Use identical sink/reset policy.
   Warm each case for at least 1000 operations, calibrate batches to at least 250 ms, collect
   at least 15 measured batches per case across 3 fresh processes, rotating comparison order.
   Measure cold first-operation latency separately in fresh processes, never mix it into warm data.
5. Retain raw elapsed times, operation counts, bytes, allocated bytes, GC counts and process
   metadata; report median ns/document, MiB/s (physical bytes / 1048576 / seconds), B/document
   and B/input-byte. Synchronous allocation counters exclude other threads; async adapter
   measurements require process-wide allocation accounting with isolated background activity.
   Managed counters exclude native allocation; report that limitation if native reuse is measured.
6. Proposed migration target: each equivalent case's median throughput is at least **95%**
   of the pinned experimental baseline and allocations no more than **baseline B/document
   + max(0.05 × baseline B/document, 256 B/document)**. Proposed optimization target versus
   System.Xml on the medium/large base-profile span/buffer-writer cases is **at least 1.20×
   throughput and at most 80% allocated B/document**; the proposal also reports small and
   opt-in cases with no more than 5% throughput regression or the same allocation tolerance.
   These are proposals for separate approval, not #155 acceptance promises or a
   generalized “20% faster XML” claim. Baseline zero allocation uses the absolute allowance;
   no ratio is reported for a zero denominator.
7. If separately approved, a throughput threshold is met only when the process-level ratios' 95% confidence
   interval clears it. Batch variability above 5% coefficient of variation is inconclusive;
   investigate and rerun under controlled conditions, retaining failures. Never remove a
   failing case, change thresholds after measurement or select only the fastest run.

Future acceptance separately requires fresh independent review, preserved regression
oracles, every-byte-split/segmented/final-position and negative UTF-8 controls, preserved
non-UTF-8 System.Xml routing, quota/namespace/lexical/ownership/cancellation controls,
a real package-only public consumer, relevant conformance evidence and benchmark evidence.
Follow the project's verification policy in [CONTRIBUTING.md](../CONTRIBUTING.md) and retain all failures. Documentation,
source review, compilation, package execution, corpus adjudication and measured performance
are distinct evidence; this document supplies none of those runtime results.
