# System.Text.Xml.Json

This opt-in .NET 10 package maps one UTF-8 XML document to a UTF-8 JSON object or back. It uses the library's token reader and writer alongside [System.Text.Json](https://learn.microsoft.com/dotnet/standard/serialization/system-text-json/use-utf8jsonreader). Its only runtime package dependency is System.Text.Xml. The package has no direct System.Xml reference. The serializer itself retains its existing backend.

## Use a contract

```csharp
using System.Buffers;
using System.Text.Xml.Json;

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

The [microbenchmarks](../../benchmarks/System.Text.Xml.Json.Benchmarks) check both routes against identical JSON bytes and compare them with two generated serializers. Run the executable with `--verify` before measuring. The XML side of the two-step JSON-to-XML route uses a reused memory stream and the inline path uses a reused buffer writer.
