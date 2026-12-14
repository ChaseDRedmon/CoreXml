# System.Text.Xml feature guide

User-facing documentation for what the library does, how its contracts behave, and where the
bounds are. For implementation-level parity status see the [feature map](FEATURES.md); for build
and test instructions see [CONTRIBUTING.md](../CONTRIBUTING.md).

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

Ordinary object binding can lose mixed content, comments, processing instructions and lexical
structure. An [ordered subtree member](#ordered-subtree-members) preserves text and element order
in a designated part of the document. Use a separate XML model for general document editing.
Failed serialization can leave partial output — use an application-owned buffer when atomic output
matters. Errors surface as `XmlProcessingException`, `ArgumentException`, `FormatException`,
`OverflowException`, `NotSupportedException` or reflected accessor exceptions; uniform error paths
are pending.

## Ordered subtree members

Use a `System.Text.Xml.Nodes.XmlElementNode` element property for a [CDA narrative block](https://www.hl7.org/cda/stds/core/narrative.html) or a [FHIR R4 narrative](https://hl7.org/fhir/R4/narrative.html) when the application edits other typed fields. For example, a paragraph can contain the sequence `Take `, `<content ID="dose">two</content>` and ` tablets.`. The spaces and child position matter.

```csharp
using System.Text.Xml.Nodes;
using System.Text.Xml.Serialization;

[XmlRoot("section", Namespace = "urn:hl7-org:v3")]
public sealed class Section
{
    [XmlElement("text", Namespace = "urn:hl7-org:v3")]
    public XmlElementNode? Narrative { get; set; }

    [XmlElement("title", Namespace = "urn:hl7-org:v3")]
    public string? Title { get; set; }
}
```

Register the containing type as usual with an `XmlSerializerContext` or use reflection. The built-in converter captures exactly the named element. The snapshot owns its strings and remains usable after the reader and input buffers are released. You can assign it to another member mapped to the same name and namespace or call `WriteTo(CoreXmlWriter)` to emit the entire element. An incompatible mapping fails. A mapped `xsi:nil="true"` still represents null. Custom reader converters retain their usual streaming restrictions.

Use an ordinary element member on the containing type. A direct case that shares a union wrapper cannot own the wrapper's attributes. Structural or custom classifier replay can lose inherited bindings. Reading a snapshot during that replay or using the built-in converter as a direct non-tagged union case throws `NotSupportedException`.

The snapshot records start and end elements, attributes, [namespace bindings](https://www.w3.org/TR/xml-names/) including inherited prefixes used only in values, and text in order. Unprefixed attributes remain unqualified. Indented serializer output adds no layout inside the snapshot. The reader's XML line ending, attribute and character reference normalization applies. CDATA becomes text. Text boundaries, comments, processing instructions, attribute order, namespace declaration placement, quoting and empty element syntax can change or disappear. Map ancestor attributes such as `xml:lang` and `xml:space` on the containing DTO if they matter outside the element.

Capture uses the normal reader's depth, character and DTD policy. Each detached root copies its effective namespace bindings. To bound repeated copies across siblings, one operation shares a separate budget of `MaxCharactersInDocument` units. Each nonempty binding other than the predefined XML binding costs one plus the prefix and URI lengths in UTF-16 code units. Shadowed bindings do not count. A short document that repeats a large ancestor scope can exceed this budget. The complete selected content and scope cost memory proportional to the captured data. Use finite quotas appropriate to the endpoint. Detached output still uses escaped writer operations. A snapshot provides no wildcard binding, document-wide editing, signature preservation, XHTML sanitization or clinical validation. See [the synthetic examples and ordered comparisons](../tests/System.Text.Xml.Tests/OrderedSubtreeTests.cs).

### Edit a mapped subtree

Create a node or edit the object returned by the serializer. For the `Section` above:

```csharp
const string ns = "urn:hl7-org:v3";
var narrative = new XmlElementNode("text", ns);
var paragraph = new XmlElementNode("paragraph", ns);
var content = new XmlElementNode("content", ns);
content.SetAttribute(new XmlAttributeNode("ID", "dose"));
content.AppendChild(new XmlTextNode("two"));
paragraph.AppendChild(new XmlTextNode("Take "));
paragraph.AppendChild(content);
paragraph.AppendChild(new XmlTextNode(" tablets."));
narrative.AppendChild(paragraph);
var section = new Section { Narrative = narrative };
```

`ChildNodes` and `Attributes` expose live read-only views. Use `InsertChild` and `RemoveChild` to edit mixed content. An element has one parent: detach it before moving it. Detaching preserves effective namespace bindings, including prefixes used only in QName values. Text and attribute values are immutable. Use `SetAttribute` to add or replace by expanded name and `RemoveAttribute` to remove. A qualified attribute needs an explicit prefix. The editor manages namespace declarations; it does not expose or rebind them as ordinary attributes.

Unedited captures retain the compact event representation until child or attribute access. The first edit or inspection builds an owned tree. A write can retain a second, replayable representation until the next edit. Use one owner. Concurrent inspection, editing and serialization of the same tree are not supported. Constructed names follow XML 1.0 Fifth Edition. Output still follows the selected writer edition and depth policy. This is a mapped-element contract, not a whole-document editor or wildcard binding.

The [edit benchmark](../benchmarks/System.Text.Xml.Benchmarks/EditableNodeBench.cs) compares a generated mapped envelope with `System.Xml.XmlDocument`. Both read the same stream, replace the last item's attribute and return the complete UTF-8 output. Use `--node-edit-verify` on the benchmark executable for the two independent fixtures, then `--node-edit-bdn` on a Release build for full-operation timing and managed allocations.

### Capture unknown elements and attributes

Use one public, read-write list per wildcard kind on an ordinary class with a parameterless constructor:

```csharp
using System.Text.Xml.Nodes;
using System.Text.Xml.Serialization;

[XmlRoot("order")]
public sealed class Order
{
    [XmlAttribute("id")] public int Id { get; set; }
    [XmlElement("name")] public string? Name { get; set; }
    [XmlAnyAttribute] public List<XmlAttributeNode>? ExtraAttributes { get; set; }
    [XmlAnyElement] public List<XmlElementNode>? ExtraElements { get; set; }
}
```

Declared names win. A nonempty set of unknown values replaces the corresponding list once, before the deserialized callback. With no matches the property stays at its initializer. Each wildcard captures its own kind only. On output declared attributes come first, then wildcard attributes. Declared children come before wildcard elements. Order within the wildcard lists and mixed content inside each captured element survive; **the original interleaving with declared children does not**. Repeated wildcard element names are valid. Mapped-name collisions, duplicate expanded attribute names, conflicting prefixes and null entries fail.

Namespace declarations and serializer control attributes are not ordinary data. Each attribute list retains one copy of prefixed bindings, including aliases used only in QName values. The typed parent owns the default namespace. A wildcard attribute cannot preserve an arbitrary source default namespace for an **unprefixed** QName value. Captured subtrees use the same namespace-copy budget as mapped nodes. A wildcard cannot be combined with `[XmlExtensionData]`, a type converter, a polymorphic base or registered derived contract, a union wrapper, or `Disallow`. The old extension-data contract is unchanged. These attributes are not the framework serializer attributes and do not implement name filters or array buckets.

Reflection and generated metadata use the same reader and writer. Direct one-pass handlers decline this contract. Async stream and pipe reads **buffer the document** through the existing extension-data replay route. The byte limit is the smaller of four times `MaxCharactersInDocument` and `Int32.MaxValue`; normal parsing limits still apply. This is not constant-space streaming. Async writes use the regular subtree text chunker.

The finite `XmlSchemaProjection.Export` API only projects supplied flat write contracts. It throws `NotSupportedException` for `[XmlExtensionData]` and wildcard owners instead of producing an XSD that omits their open content. Async Stream writes use the general streaming writer for both so that captured content is replayed.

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
| Sets, queues, stacks (and concurrent variants) | Documented collection element shapes (`<Item>` elements) |
| `string`-key dictionaries (`Dictionary`, `IDictionary`, `IReadOnlyDictionary`, `IImmutableDictionary`) | Unqualified `Entry` elements with a key attribute and one `Value` element |

Notes: repeated dictionary keys reject on read (after Entry attribute validation, before Value
processing). Generic null keys reject before policy/Entry; empty keys are legal. Collection-element
custom converters and population of existing collections are limited to bounded supported profiles.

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
- Null omission at write time is controlled by options (`IgnoreNullValues`, `DefaultIgnoreCondition`,
  and per-property `[XmlIgnore(Condition = ...)]` attributes).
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
- All subsets are flat scalar profiles with documented constructor admission rules.
  General constructor binding, polymorphic construction and population remain open.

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
- XML 1.1, general schema export/validation, wildcard filters and whole-document editing.
- General trimming/AOT: reflection-capable paths retain warnings; finite execution evidence is not
  general AOT support. Generated paths are the trim/AOT-friendly route within their bounded profiles.
- Public NuGet publication (local preview packages only) and full conformance claims.
- Enum write strictness for undefined values (#365); entity-expanded name validation gaps (#366).

The authoritative, per-issue status lives in [GitHub issues](https://github.com/ChaseDRedmon/System.Text.Xml/issues).
