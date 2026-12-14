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
| Write stream or pipe | `Serialize<T>(Stream, T, ...)`; `SerializeAsync<T>` accepts a `Stream` or `PipeWriter` |
| Read | `Deserialize<T>` accepts strings, spans and streams; `DeserializeAsync<T>` accepts a `Stream` or `PipeReader` |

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

The snapshot records start and end elements, attributes, [namespace bindings](https://www.w3.org/TR/xml-names/) including inherited prefixes used only in values, text, CDATA sections (`XmlCDataNode`), comments (`XmlCommentNode`), and processing instructions (`XmlProcessingInstructionNode`) in order. Unprefixed attributes remain unqualified. Indented serializer output adds no layout inside the snapshot. The reader's XML line ending, attribute and character reference normalization applies. Attribute order, namespace declaration placement, quoting and empty element syntax can change. Map ancestor attributes such as `xml:lang` and `xml:space` on the containing DTO if they matter outside the element.

Capture uses the normal reader's depth, character and DTD policy. Each detached root copies its effective namespace bindings. To bound repeated copies across siblings, one operation shares a separate budget of `MaxCharactersInDocument` units. Each nonempty binding other than the predefined XML binding costs one plus the prefix and URI lengths in UTF-16 code units. Shadowed bindings do not count. A short document that repeats a large ancestor scope can exceed this budget. The complete selected content and scope cost memory proportional to the captured data. Use finite quotas appropriate to the endpoint. Detached output still uses escaped writer operations. A snapshot provides no wildcard binding, signature preservation, XHTML sanitization or clinical validation. See [the synthetic examples and ordered comparisons](../tests/System.Text.Xml.Tests/OrderedSubtreeTests.cs).

### Edit a mapped subtree

Create a node, parse standalone XML with `XmlElementNode.Parse(...)`, materialize one from `XmlElementView.ToElementNode()`, or edit the object returned by the serializer. For the `Section` above:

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

`ChildNodes` and `Attributes` expose live read-only views, and `Parent`, `HasAttributes`, `GetAttribute`, `TryGetAttribute`, `GetInnerText`, `Elements`, `InsertChild`, `RemoveChild`, `RemoveChildAt`, `ReplaceChild`, `Detach`, and `Clone` support tree navigation and editing. An element has one parent: call `Detach()` or `RemoveChild` before moving it. Detaching and cloning preserve effective namespace bindings, including prefixes used only in QName values. `XmlAttributeNode` is a separate type from `XmlNode`, so child-insertion methods reject attributes at compile time. Text, CDATA, comment, processing-instruction, and attribute values are immutable. Use `SetAttribute` to add or replace by expanded name and `RemoveAttribute` to remove. A qualified attribute needs an explicit prefix; shadowing an ancestor prefix on a child element is permitted while rebinding an already-bound prefix on the same element is rejected. The editor manages namespace declarations and emits `xmlns=""` only when resetting an inherited non-empty default namespace.

Captured and constructed nodes share a single compact tree representation with direct iterative writing to `CoreXmlWriter`, `Utf8XmlWriter`, or `ToXmlString()`, without building a second intermediate copy on write. Use one owner: concurrent inspection, editing, and serialization of the same tree are not supported. Constructed names follow XML 1.0 Fifth Edition; output still follows the selected writer edition and depth policy.

The [edit benchmark](../benchmarks/System.Text.Xml.Benchmarks/EditableNodeBench.cs) compares a generated mapped envelope with `System.Xml.XmlDocument`. Both read the same stream, replace the last item's attribute and return the complete UTF-8 output. Use `--node-edit-verify` on the benchmark executable for the two independent fixtures, then `--node-edit-bdn` on a Release build for full-operation timing and managed allocations.

### Capture unknown elements and attributes

Use public, read-write `List<XmlElementNode>` / `List<XmlAttributeNode>` properties on an ordinary class with a parameterless constructor. Supply `[XmlAnyElement(name, ns)]` for named buckets (repeatable on one property or split across properties) and at most one unfiltered `[XmlAnyElement]` catch-all:

```csharp
using System.Text.Xml.Nodes;
using System.Text.Xml.Serialization;

[XmlRoot("order")]
public sealed class Order
{
    [XmlAttribute("id")] public int Id { get; set; }
    [XmlElement("name")] public string? Name { get; set; }
    [XmlAnyAttribute] public List<XmlAttributeNode>? ExtraAttributes { get; set; }
    [XmlAnyElement("header", "urn:ext")] public List<XmlElementNode>? Headers { get; set; }
    [XmlAnyElement] public List<XmlElementNode>? ExtraElements { get; set; }
}
```

Declared names win. Named `[XmlAnyElement(name, ns)]` buckets match before the catch-all `[XmlAnyElement]` bucket. A nonempty set of unknown values replaces the corresponding list once, before the deserialized callback. With no matches the property stays at its initializer. Each wildcard captures its own kind only. On output declared attributes come first, then wildcard attributes (with namespace prefixes coordinated to avoid collisions with auto-generated prefixes). Declared children come before wildcard elements. Order within each wildcard list and mixed/lexical content inside each captured element survive; **the original interleaving with declared children does not**. Repeated wildcard element names are valid. Mapped-name collisions, duplicate expanded attribute names, conflicting wildcard prefixes, mismatched filtered-bucket elements, and null entries fail.

Namespace declarations and serializer control attributes (`xsi:nil`, `xsi:type`, `{urn:system-text-xml:polymorphism:v1}type`, and any configured `TypeDiscriminatorAttribute`) are skipped on read and rejected on wildcard write. Captured wildcard attributes retain only the namespace bindings whose prefixes appear in QName values (so moving unrelated attributes does not leak foreign prefixes). The typed parent owns the default namespace. Captured subtrees use the same namespace-copy budget as mapped nodes. A wildcard cannot be combined with `[XmlExtensionData]`, a type converter, a polymorphic base or registered derived contract, a union wrapper, or `Disallow`.

Reflection and generated metadata use the same reader, streaming async reader, and writer paths. Async `Stream` and `PipeReader` reads capture wildcard elements and attributes incrementally through `StreamingDeserializer` without buffering the whole document. Async writes use the regular subtree text chunker.

The finite `XmlSchemaProjection.Export` API only projects supplied flat write contracts. It rejects wildcard owners instead of producing an XSD that silently omits their open content.

## Contracts and mapping

- Public properties map by default. Opt eligible fields in with `[XmlIncludeMember]` or
  `[XmlElement]`. Naming policies and explicit names can change the XML spelling.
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

Use exact enum member names, not numbers, case variants or comma lists. Combine `[Flags]`
names with whitespace. An undefined ordinary value or an uncovered flag bit throws
`InvalidOperationException` on write. A zero flags value without a named zero uses empty text.
See the [enum wire cases](../tests/System.Text.Xml.Tests/EnumWireContractTests.cs).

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
- Constructor selection and collection population depend on the contract. The
  [streaming read tests](../tests/System.Text.Xml.Tests/StreamingDeserializeAsyncTests.cs)
  include a parameterized constructor and a list populated after its initializer.

## Async (bounded profile)

Choose the operation by the shape of the input:

- **One object or collection:** `DeserializeAsync<T>` and `SerializeAsync<T>` handle nested
  contracts as well as scalars. See [read cases](../tests/System.Text.Xml.Tests/StreamingDeserializeAsyncTests.cs)
  and [write cases](../tests/System.Text.Xml.Tests/StreamingSerializeAsyncTests.cs). The
  [generic Stream reader](../src/System.Text.Xml/XmlSerializer.AsyncRead.cs) requires DTDs off
  and positive character quotas, and rejects a custom root converter.
- **Produce a sequence:** `SerializeAsyncEnumerable<T>` writes one wrapped document by default.
  Use `XmlAsyncSequenceMode.FramedDocuments` for record-separated documents. Async object
  writers also accept [nested async sequences](../tests/System.Text.Xml.Tests/P7GAsyncSequenceAndWriterResetTests.cs).
- **Pull scalar items:** [`DeserializeAsyncEnumerable<T>`](../src/System.Text.Xml/XmlSerializer.AsyncEnumerable.cs)
  reads one List document from a stream, not the framed format. This is a single-use sequence
  of built-in scalars. Early disposal does not drain or validate the tail.

Streams remain open and input may be read ahead. Cancellation does not roll back partial output.

## Engines and editions

Core, its reader/writer and generated application code use **owned XML engines** — no Microsoft
`System.Xml` dependency. `XmlSerializerOptions.XmlEdition` selects XML 1.0 Fourth or Fifth Edition
(Fifth is the default). External XML resources remain unsupported; this is a bounded profile, not
full-spec conformance. Historical System.Xml comparisons and W3C corpus observations live in
[conformance](CONFORMANCE.md). Bounded UTF-8 token APIs are documented separately in
[UTF8-TOKENS.md](UTF8-TOKENS.md).

## Hosting adapters

- [System.Net.Http.Xml](../src/System.Net.Http.Xml/README.md) adds `HttpClient` and `HttpContent`
  extensions such as `GetFromXmlAsync<T>`, plus `XmlContent` for requests.
- [System.Text.Xml.AspNetCore](../src/System.Text.Xml.AspNetCore/README.md) registers MVC input
  and output formatters with `builder.Services.AddControllers().AddSystemTextXmlFormatters()`.
- [System.Text.Xml.CoreWCF](../src/System.Text.Xml.CoreWCF/README.md) selects a SOAP formatter
  per operation through the public CoreWCF behavior API.

## Derived types and cycles

Register concrete derived types with `[XmlDerivedType]`, `[XmlInclude]` or `WithDerivedTypes`
(and `[XmlPolymorphic]` for closed-hierarchy inference). With default options, only the root uses
`{urn:system-text-xml:polymorphism:v1}type`. For nested members, collection items and dictionary
values choose one of two mutually exclusive opt-ins on
[`XmlSerializerOptions`](../src/System.Text.Xml/XmlSerializerOptions.cs):

- `UseXsiTypeDiscriminator = true` uses the existing XML Schema instance `xsi:type` contract.
- `TypeDiscriminatorAttribute = new XmlExpandedName("kind", "urn:shape")` uses the expanded
  attribute name on both the root and nested values. Omit the namespace for an unqualified
  attribute, or select `new XmlExpandedName("type", "urn:system-text-xml:polymorphism:v1")` to
  use the default root vocabulary at all levels.

For example, if `Shape` registers `[XmlDerivedType(typeof(Circle), "circle")]`, the custom
setting above reads `<Featured xmlns:p="urn:shape" p:kind="circle"/>` as a `Circle` when
`Featured` is declared as `Shape`. The attribute prefix is irrelevant; the token is an exact
registered NCName, not a QName or CLR name. An abstract value requires a token unless nil; a
concrete base value omits it. Unknown tokens, unregistered runtime subtypes, nil with a
discriminator and conflicting discriminator attributes are rejected.

Configure the options before constructing the generated context or using reflection. The same
policy applies to buffered, stream and pipe serialization. Custom attributes use Fourth Edition
NCNames and optional visible ASCII namespace URIs outside the XML, xmlns and XML Schema instance
namespaces. They do not configure union representation, opaque converters, or object identity
tracking.

`IgnoreReferenceCycles` writes an active cycle as `xsi:nil`. It does not restore shared object
identity on read, and a non-nullable member can reject that nil.

## Limits and known gaps

- [`XmlSchemaProjection.Export`](../src/System.Text.Xml/Schema/XmlSchemaProjection.cs) projects
  a supplied flat write contract in the empty namespace. It is not a general schema exporter
  or validator, and it rejects open extension-data and wildcard contracts with `NotSupportedException`.
- No XML 1.1, object identity preservation, or complex-item async sequence input.
- General trimming/AOT: reflection-capable paths retain warnings; finite execution evidence is not
  general AOT support. Generated paths are the trim/AOT-friendly route within their bounded profiles.
- Public NuGet publication (local preview packages only) and full conformance claims.

The authoritative, per-issue status lives in [GitHub issues](https://github.com/ChaseDRedmon/System.Text.Xml/issues).
