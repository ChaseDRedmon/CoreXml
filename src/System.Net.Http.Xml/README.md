# System.Net.Http.Xml

`HttpClient` and `HttpContent` XML serialization extensions and `XmlContent` backed by `System.Text.Xml` — mirroring `System.Net.Http.Json` with async UTF-8 streaming and source-generated `XmlSerializerContext` support.

## Usage

```csharp
using System.Net.Http.Xml;
using System.Text.Xml.Serialization;

// GET & deserialize (reflection or source-generated context)
Order? order = await httpClient.GetFromXmlAsync<Order>("/api/orders/42", OrderContext.Default, ct);

// POST / PUT / PATCH with streaming XmlContent
using HttpResponseMessage response = await httpClient.PostAsXmlAsync("/api/orders", order, OrderContext.Default, ct);
response.EnsureSuccessStatusCode();
Order? created = await response.Content.ReadFromXmlAsync<Order>(OrderContext.Default, ct);

// Stream an IAsyncEnumerable<T> of built-in XML scalar items (<List><Item>...</Item></List>)
await foreach (int id in httpClient.GetFromXmlAsAsyncEnumerable<int>("/api/order-ids", options, ct))
{
    // ...
}
```

## Outgoing character encodings

`XmlContent` defaults to UTF-8 without a byte order mark (BOM). For a document beginning with `<`, both `CopyTo` and `CopyToAsync` produce these UTF-16 prefixes.

| HTTP charset | First bytes (hex) | Byte order |
| --- | --- | --- |
| `utf-16` | `FF FE 3C 00` | Little-endian with one BOM |
| `utf-16le` | `3C 00` | Little-endian without a BOM |
| `utf-16be` | `00 3C` | Big-endian without a BOM |

[RFC 7303 §3.3](https://www.rfc-editor.org/rfc/rfc7303.html#section-3.3) requires the BOM for generic UTF-16 and forbids it for the two explicit byte orders. It also recommends an in-band encoding declaration for those explicit labels. The default serializer omits the XML declaration and `XmlContent` does not insert one.

Previously, `XmlContent` emitted a BOM for both explicit labels. Those bodies are now two bytes shorter, so recompute byte counts and hashes or signatures based on the wire bytes. If your receiver requires a BOM and accepts little-endian XML, use `utf-16`. Reads still accept older explicit-endian bodies with a matching BOM.

For non-UTF-8 writes, `XmlContent` serializes once to a string, checks that the text can be encoded, and writes chunks of at most 16 KiB. A strict encoding failure leaves only the generic UTF-16 BOM when applicable. Cancellation or a destination failure may leave bytes already accepted by the stream. The caller retains ownership of the destination.
