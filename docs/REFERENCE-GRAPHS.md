# Reference graphs (System.Text.Xml v1)

Use `XmlReferenceSerializer` only when both sides agree to this format. It is a
buffered, opt-in contract for shared objects and cycles, **not** DataContractSerializer,
SOAP encoding, or a switch on `XmlSerializer`. Ordinary XML, CoreWCF and
`IgnoreReferenceCycles` retain their existing wire behavior.

```csharp
using System.Text.Xml;
using System.Text.Xml.Serialization;

var link = new Link();
link.Next = link;
byte[] xml = XmlReferenceSerializer.SerializeToUtf8Bytes(link);
Link copy = XmlReferenceSerializer.Deserialize<Link>(xml);
Console.WriteLine(ReferenceEquals(copy, copy.Next)); // True

// Or pass a generated context to both operations, with no reflection fallback.
var context = new LinkContext();
byte[] generated = XmlReferenceSerializer.SerializeToUtf8Bytes(link, context);
Link again = XmlReferenceSerializer.Deserialize<Link>(generated, context);

public sealed class Link { public Link? Next { get; set; } }

[XmlSerializable(typeof(Link))]
public partial class LinkContext : XmlSerializerContext;
```

Equivalent XML (spacing and prefix choice are not significant):

```xml
<Link xmlns:r="urn:system-text-xml:references:v1" r:id="1">
  <Next r:ref="1" />
</Link>
```

## Rules

* An object definition has one `id` in `urn:system-text-xml:references:v1`.
  The writer numbers unique objects by **reference identity**, starting at 1 in
  first-visit order. IDs do not survive the operation. The reader accepts any
  unique ASCII decimal IDs from 1 to 4096 without signs, padding or leading zeros.
* A repeated object is an empty element with one `ref` in that namespace.
  The target must already be defined, including a containing object, and its
  exact declared type must match. No forward, external or unresolved references.
  Prefixes are not significant. The wire carries no CLR type names.
* Null object or string members use an empty element with
  `{http://www.w3.org/2001/XMLSchema-instance}nil` equal to `true` or `1`.
  The root cannot be null. Null, definition and reference markers never mix.
  No other attributes except namespace declarations are allowed. References and
  nil elements cannot contain even whitespace. The reader accepts an immediate
  closing tag as well as the empty-element syntax.
* Every mapped member must occur exactly once by expanded name. Order may vary.
  String, Int32 and Boolean use the existing scalar codec and have no identity.
  The reader validates the whole document before constructing model objects.
  It creates all targets, then sets each member once. Setters must tolerate links
  to objects whose members have not yet been assigned. Exceptions from user code
  cannot roll back side effects.

## Boundaries

Supply concrete, mutable, parameterless DTOs with writable element mappings.
The admission test uses the selected metadata's direct factory and setters,
not CLR property inspection. Constructor-bound init-only contracts and
`PreserveInitOnlyPropertyDefaults = true` are rejected. Do not use manually
supplied setters or mismatched context options to disguise init-only members.
The entire declared graph must qualify, including null edges. Use default
reflection metadata or a context supplying every reachable object contract.
Generated metadata is supported; this is not a generated fast path or a general
NativeAOT support claim. As with the ordinary serializer, metadata providers,
constructors and accessors must be trusted.

There are no stream, pipe, async, fragment or schema entry points. Arrays,
collections, polymorphism, unions, runtime subtypes, attributes, text mappings,
extension data, parameterized construction, populate semantics, converters,
callbacks and conditional omission are outside this profile. The graph entry
points reject unsupported shapes and options rather than falling back. Use
default options except for the metadata source, XML edition and resource
limits. Options freeze on use. Formatting knobs such as indent size and
newline, streaming buffer size and required-constructor-parameter policy
have no effect here. Indented output itself is rejected. DTDs and external
resources are not admitted.
The profile is strict about unknown or missing members even if ordinary
deserialization would skip them.

Per operation: **16 MiB** of document bytes (UTF-8 output; the existing strict
UTF-8/UTF-16 input reader), **64** element levels including scalar, reference
and nil elements, **4,096** object identities, **128** distinct object types,
**64** mapped members per type. Lower configured depth and document-character
limits apply. Existing reader entity limits apply. These bounds do not cap
total managed memory or work done by model code. Input is copied, links and
values are staged, and output is buffered.

See [the reference graph tests](../tests/System.Text.Xml.Tests/ReferenceGraphTests.cs)
for supported and rejected documents.
