# System.Text.Xml feature guide

User-facing documentation for what the library does, how its contracts behave, and where the
bounds are. For implementation-level parity status see the [feature map](FEATURES.md); for test
evidence see [verification](VERIFICATION.md).

> **Status**: experimental, independent library; not a complete System.Text.Json-for-XML
> implementation. "Implemented" below means code exists and is test-verified within the documented
> profile — not general parity.

## Reading and writing

Core entry points on `System.Text.Xml.XmlSerializer`:

| Operation | Shape |
|---|---|
| Write string | `string Serialize<T>(T value, XmlSerializerOptions? options = null)` |
| Write UTF-8 bytes | `byte[] SerializeToUtf8Bytes<T>(T value, ...)` |
| Write stream | `void Serialize<T>(Stream utf8Xml, T value, ...)` (also non-generic and async overloads) |
| Read | `T? Deserialize<T>(string xml, ...)`, span and `(string, Type, options)` forms; streams for the bounded async profile |

Object binding is **not lossless XML**: mixed content, comments, processing instructions and lexical
structure are not preserved. If you need those, use an independent XML DOM application alongside.
Failed serialization can leave partial output — use an application-owned buffer when atomic output
matters. Errors surface as `XmlProcessingException`, `ArgumentException`, `FormatException`,
`OverflowException`, `NotSupportedException` or reflected accessor exceptions; uniform error paths
are pending.

## Contracts and mapping

- Public properties (and eligible public writable scalar fields in bounded profiles) map to XML by
  default; CLR names are used unless attributes rename them.
- Mapping attributes live in `System.Text.Xml.Serialization` (`XmlRoot`, `XmlElement`,
  `XmlAttribute`, `XmlText`, ...). They are **not** `System.Xml.Serialization` attributes and imply
  no wire-format compatibility with the BCL serializer.
- Element namespaces default to **empty**, not to the root namespace. Namespace each element
  explicitly when you need one.
- Custom element converters are supported for member-level mapping.

## Collections and dictionaries

| CLR shape | Wire shape |
|---|---|
| Arrays, `List<T>` and other list shapes | Enclosing member element with unqualified `<Item>` children |
| `LinkedList<T>` | Root `LinkedList` with unqualified `Item` children |
| Sets, queues, stacks (and concurrent variants) | Documented collection element shapes; see [CONTRACTS.md](../CONTRACTS.md#use) |
| `string`-key dictionaries (`Dictionary`, `IDictionary`, `IReadOnlyDictionary`, `IImmutableDictionary`) | Unqualified `Entry` elements with a key attribute and one `Value` element |

Notes: repeated dictionary keys reject on read (after Entry attribute validation, before Value
processing). Generic null keys reject before policy/Entry; empty keys are legal. Collection-element
custom converters and population of existing collections are limited to the bounded profiles
documented in [CONTRACTS.md](../CONTRACTS.md#use).

## Scalars

Built-in scalar text forms (invariant culture, XML whitespace tolerated around values unless noted):

- Integers: `sbyte`–`ulong`, plus `Int128`/`UInt128` (decimal text; malformed → `FormatException`,
  out-of-range → `OverflowException`).
- Floating: `float`, `double`, `decimal`, `Half` (`XmlConvert.ToSingle` lexical admission,
  invariant rounding; overflow → signed infinity).
- Booleans: `true`/`false` (XML Schema boolean lexical forms accepted on read).
- Text: `string`, `char` (written as its decimal code point), enums (**exact member names only**
  for standalone parts; see below), `Guid`, `Uri`, `Version` (dotted text, 2–4 components).
- Date/time: `DateTime`/`DateTimeOffset` (round-trip kind preserved), `TimeSpan`, `DateOnly`
  (`yyyy-MM-dd`), `TimeOnly`.
- Binary: `byte[]`, `Memory<byte>`, `ReadOnlyMemory<byte>` as Base64 (Convert profile, not strict
  XSD Base64 validation). Default/empty means empty bytes, not nil.

Enum wire contract (standalone scalar parts): reads accept **exact member names only** — numeric
text, case variants and comma lists are rejected; `[Flags]` combinations read as whitespace-separated
member names. Writes of values outside the defined set currently emit numeric text instead of
failing; full stock alignment is tracked in [#365](https://github.com/ChaseDRedmon/System.Text.Xml/issues/365).

## Nil and null semantics

- `xsi:nil="true"` unbinds to `null` for nullable members; XSD boolean lexical forms (`"true"`,
  `"1"`, padded variants) are accepted.
- Nil into a non-nullable value type throws `InvalidOperationException`.
- Null omission at write time is controlled by options (`IgnoreNullValues` and the per-property
  write conditions documented in [CONTRACTS.md](../CONTRACTS.md#per-property-write-conditions-d2-w)
  and [global write omission](../CONTRACTS.md#global-write-omission-d0)).
- Empty text is **not** nil, and nil is not empty: `XmlText` null is unrepresentable; use element
  mappings to distinguish empty payload from nil.

## Layout and formatting

Frozen options control layout inside serializer-known element-only content only (this is not
arbitrary mixed-content pretty-printing):

| Option | Values | Default |
|---|---|---|
| `WriteIndented` | bool | false |
| `IndentCharacter` | space or tab | space |
| `IndentSize` | 0–127 (zero still adds newlines) | 2 |
| `NewLine` | LF or CRLF (not null) | `Environment.NewLine` |

Layout respects effective `xml:space="preserve"` and does not format inside converters, scalar/nil
or `XmlText` hosts. Converters receive the owned writer with indentation off; actual operation
options control layout. Runtime setter validation applies even in compact mode, with frozen-options
rejection first. Generated defaults support the same controls; omitted settings emit nothing, and
explicit invalid/null constants report STXG005.

## Constructors, initialization and required members

A bounded C0 family covers constructor-bound reads beyond the default public-parameterless model:

- Explicit argument-array factories (C0), post-creation assignment extension (C0-R), automatic
  discovery of lone by-value constructors (C0-A), optional defaults (C0-D), explicit
  `XmlConstructor` markers, inherited hierarchies (C0-H), init-only members appended to the creator
  vector (C0-I), root-only unmarked public-zero INIT plans (#102), source-only NoSets required-INIT
  (#106), required-hierarchy (C0-UH) and required-setter (C0-US) extensions, input-presence option
  `RespectRequiredConstructorParameters` (C0-RP), and nullable-annotation awareness
  `RespectNullableAnnotations` (C0-N).
- C# `required` members are supported only within these profiles; keyword `required` alone is not
  XML presence or nullability enforcement — explicit `XmlRequired` remains authoritative for XML
  occurrence.
- All subsets are flat scalar profiles with documented admission rules in
  [CONTRACTS.md](../CONTRACTS.md#use). General constructor binding, polymorphic construction and
  population remain open.

## Async (bounded profile)

Implemented and bounded (P2):

- `DeserializeAsync<T>` for built-in scalars only (no custom converters), DTDs disabled, positive
  finite document/entity character quotas required.
- `DeserializeAsyncEnumerable<T>`: cold, single-use pull enumeration of one List scalar document;
  rejects overlapping operations; full completion validates EOF, early disposal does not drain the
  tail.
- `SerializeAsync` for flat class contracts with string/int/bool and nullable int/bool members —
  no nested objects, collections, converters or polymorphic dispatch.

Streams remain open at current (possibly read-ahead) offsets; cancellation awaits pending transport
work but is not immediate interruption; failure/cancellation can retain partial effects — no
rollback, no concurrent-stream safety. General async object reading remains open.

## Engines and editions

Core, its reader/writer and generated application code use **owned XML engines** — no Microsoft
`System.Xml` dependency. `XmlSerializerOptions.XmlEdition` selects XML 1.0 Fourth or Fifth Edition
(Fifth is the default). External XML resources remain unsupported; this is a bounded profile, not
full-spec conformance. Historical System.Xml comparisons and W3C corpus observations live in
[conformance](CONFORMANCE.md). Bounded UTF-8 token APIs are documented separately in
[UTF8-TOKENS.md](UTF8-TOKENS.md).

## Hosting adapters

- **CoreWCF SOAP adapter** (`System.Text.Xml.CoreWCF`, preview 0.1.0): operation-level selection of
  the System.Text.Xml formatter with stock-oracle-pinned wire semantics; see its
  [README](../src/System.Text.Xml.CoreWCF/README.md) for the supported surface and known limits.
- **ASP.NET Core XML formatters**: planned (#247), not yet implemented.

## Limits and known gaps

Open, tracked in issues — none of these are currently supported:

- Polymorphism/type discriminators, reference preservation (`ReferenceHandler` equivalent) and
  population of existing object graphs.
- General async object reads/writes beyond the bounded P2 profile; hosted HTTP adapters.
- XML 1.1, schema export/validation, mutable XML node APIs, mixed-content DOM.
- General trimming/AOT: reflection-capable paths retain warnings; finite execution evidence is not
  general AOT support. Generated paths are the trim/AOT-friendly route within their bounded profiles.
- Public NuGet publication (local preview packages only) and full conformance claims.
- Enum write strictness for undefined values (#365); entity-expanded name validation gaps (#366).

The authoritative, per-issue status lives in [GitHub issues](https://github.com/ChaseDRedmon/System.Text.Xml/issues)
and the [delivery plan](PLAN.md).