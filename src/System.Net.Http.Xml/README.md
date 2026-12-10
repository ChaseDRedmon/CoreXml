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
