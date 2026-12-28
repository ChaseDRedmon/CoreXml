# CoreXml.Json

> **Package Tier:** **Core Tier** (pre-1.0) — primary general-purpose package prioritized for API stability, performance, and cross-stack parity. See [Package Tiers](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/PACKAGES.md#package-tiers).

This opt-in `net10.0` / `net11.0` (`IsAotCompatible=true`) package maps one UTF-8 XML document to a UTF-8 JSON object or back. It uses the library's token reader and writer alongside [System.Text.Json](https://learn.microsoft.com/dotnet/standard/serialization/system-text-json/use-utf8jsonreader). Its only runtime package dependency is `CoreXml`, with no direct `System.Xml` reference.

## Use a contract

```csharp
using System.Buffers;
using CoreXml.Json;

// OrdersContext supplies metadata for Order and every nested type.
var map = XmlJsonTranscoder.FromContext<Order>(OrdersContext.Default);
var json = new ArrayBufferWriter<byte>();
map.XmlToJson(xmlBytes, json);
var xml = new ArrayBufferWriter<byte>();
map.JsonToXml(json.WrittenSpan, xml);

// Alternatively, supply a PipeReader and a PipeWriter or two streams.
await map.XmlToJsonAsync(request.BodyReader, response.BodyWriter, cancellationToken);
```

Reuse the mapping across calls. `FromContext<T>` and `FromMetadata` compile immutable names and value shapes. Nested object contracts require a resolver. `FromOptions<T>` also supports reflection and carries its trimming and dynamic code warnings. Compilation can run a configured resolver and JSON name policy. The mapping never calls model constructors, getters, setters, callbacks or serializer converters. The token pass creates neither a document tree nor an intermediate object graph.

* One JSON member carries the XML root. The JSON key comes from the XML metadata name. The optional JSON name policy also applies to the root. The metadata holds [expanded XML names](https://www.w3.org/TR/xml-names/#ns-expnames). Prefix spelling can change. Unqualified attributes remain unqualified. Ambiguous name mappings fail at setup.
* `@` marks an attribute, `#text` a text member. JSON attributes must precede content. A text member can follow attributes, with no interleaved children. The reader enforces required members. Unknown and duplicate members fail.
* Lists and one-dimensional arrays become JSON arrays even for a single element. Wrapped members honor `XmlArrayItem`. Adjacent `IsUnwrapped` items share one JSON array. Unwrapped items must be contiguous. XML cannot distinguish an absent unwrapped collection from an empty one.
* Booleans, signed and unsigned 8–64 bit integers, finite single and double values and decimal use JSON literals. Input must parse completely at the declared width. Binary values are validated Base64 strings. Strings, enums, dates and other textual scalars retain their lexical text. A nullable element with [xsi:nil](https://www.w3.org/TR/xmlschema-1/#xsi_nil) true maps to JSON null. Null attributes and null unwrapped collections have no equivalent representation.
* The mapping is structural. It does not implement polymorphism, dictionaries, extension storage, serializer callbacks, converter-specific lexemes, conditional serialization or schema validation. Use an explicit contract for a supported wire shape. Comments, processing instructions, the declaration and CDATA delimiters are outside this mapping.

## Use conventions

```csharp
var map = new XmlJsonTranscoder(new XmlJsonTranscodeOptions
{
    AttributePrefix = "@",
    TextKey = "#text",
});
```

`<r id="9"><x>A</x><x>B</x></r>` becomes `{"r":{"@id":"9","x":["A","B"]}}`. Without metadata, XML leaves are strings. Namespace declarations use the same prefix as other attributes. JSON numbers and booleans become text in XML. JSON null emits an element with `xsi:nil`. A return pass in convention mode treats the resulting attributes literally.

Ordered content uses the text key. For example, `<p>Take <b>two</b> now.</p>` becomes `{"p":{"#text":["Take ",{"b":"two"}," now."]}}`. After any leading child groups, the first interleaved text or nonadjacent repeated name starts an ordered suffix. This preserves whitespace and order without duplicate JSON keys. Arrays inside the suffix contain strings and singleton objects. Input JSON must have a single root, XML-compatible names, distinct keys and attributes before children. Unnamed nested arrays have no XML element name.

## Resource limits and ownership

Both spans and pipes enforce the same configured document size, XML depth, attribute count and token limits. XML names are additionally limited to 4,096 UTF-8 bytes on input. A convention parent stages only the first rendered child in an undecided run. It streams additional adjacent siblings as the array grows. Each active level can retain a pending child up to `MaxBufferedBytes` and a simple text value up to `MaxTokenBytes`. That limit can reject a large first nested child even when the complete document would fit. Distinct convention keys and pending attribute values are bounded too. Managed scratch rentals are cleared on return. Quotas bound logical lengths. The runtime can reserve larger physical buffers.

Both paths limit a single unconsumed prefix, including separators and markup, to the token limit plus 16 KiB. An incomplete input token is copied out of the source pipe before advancing. The producer can therefore send tokens larger than its pause threshold. Each transport is caller-owned. Signal input EOF, await the task and complete the output pipe as appropriate. A cancellation, quota violation or late syntax error may leave a partial document in the destination. Discard the response on failure. Concurrent operations require separate destinations.

The [microbenchmarks](https://github.com/ChaseDRedmon/CoreXml/tree/main/benchmarks/CoreXml.Json.Benchmarks) check both routes against identical JSON bytes and compare them with two generated serializers. Run the executable with `--verify` before measuring. The XML side of the two-step JSON-to-XML route uses a reused memory stream and the inline path uses a reused buffer writer.

## FHIR R4 directory

`XmlJsonTranscoder.ForFhirR4Directory()` accepts the directory shapes used by the synthetic Sequoia fixtures. Use the same span, stream or pipe methods as above. The optional [ASP.NET Core bridge](https://github.com/ChaseDRedmon/CoreXml/tree/main/src/CoreXml.Json.AspNetCore) handles HTTP negotiation.

* [FHIR XML](https://hl7.org/fhir/R4/xml.html) uses `http://hl7.org/fhir` and definition order. The resource element determines `resourceType`. The profile understands Bundle, Organization, Endpoint, Location and the nested fields listed in [FhirSchema.cs](https://github.com/ChaseDRedmon/CoreXml/blob/main/src/CoreXml.Json/FhirSchema.cs), including contained resources and nested extensions. Unmapped fields, unknown resource types and unrecognized namespaces fail the conversion.
* A [search set](https://hl7.org/fhir/R4/bundle-definitions.html#Bundle.entry.search) carries `entry.search.mode` and an optional decimal score. The bridge copies the supplied total. The producer counts matches. An [Organization contact](https://hl7.org/fhir/R4/organization-definitions.html#Organization.contact) can contain a HumanName and repeated telecom entries. An [Endpoint](https://hl7.org/fhir/R4/endpoint-definitions.html#Endpoint.contact) uses ContactPoint directly and has a separate availability period. The bridge enforces the mapped wire shapes. It does not validate profiles or terminology.
* [FHIR JSON](https://hl7.org/fhir/R4/json.html) represents a primitive with its value and an optional underscore companion for its ID and extensions. Nested element IDs and extension URLs become XML attributes. Repeated members use arrays even for one item. Provide equal lengths when both primitive arrays are present, using null placeholders for absent parts. String values retain leading zeros. JSON numbers use the original numeric literal, including decimal scale.
* The supported [XHTML narrative](https://hl7.org/fhir/R4/narrative.html) uses a div in the XHTML namespace with a limited set of formatting elements and attributes in [FhirNarrative.cs](https://github.com/ChaseDRedmon/CoreXml/blob/main/src/CoreXml.Json/FhirNarrative.cs). Markup is parsed in both directions. The writer can change prefixes, quoting and escaping. Treat output as untrusted data.
* The implementation keeps byte ranges and parsing state instead of building FHIR objects or document trees. In the JSON direction each active XML level may buffer one primitive companion array. The narrative div is staged as UTF-8 XML. The reverse pass stages the header or resource, one entry and a pending entry window as linear UTF-8 tokens. Each of these regions has its own `MaxBufferedBytes` limit, including framing. Containers use six bytes of framing. Names and scalar values use their decoded UTF-8 payload plus two framing bytes, or six framing bytes at 255 bytes and above. With the default 1 MiB limit, small objects accept unordered JSON keys. When the window fills, all header fields including `resourceType` must precede `entry` and complete entries stream to XML. Smaller outputs can be delayed until the closing token. A large individual object can exceed the limit even if the complete document is within `MaxDocumentBytes`.
* Depth defaults to 64 and can be set up to 128 for this profile. Naming overrides are unavailable. The mapping checks wire shape. Clinical validity, terminology, profile invariants, cardinality requirements and validation of references need a separate validator. Use the original bytes for signature verification.
* `XmlInput`, `FhirXmlInput`, `FhirSchema`, `TranscodeSession`, and `FhirNarrative` use reduced-allocation lookups and paths.

## Documentation

- [Getting Started](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/GETTING-STARTED.md)
- [Feature Map & Guide](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/FEATURES.md)
- [Repository](https://github.com/ChaseDRedmon/CoreXml)
