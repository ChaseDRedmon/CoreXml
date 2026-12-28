# CoreXml.Compression

> **Package Tier:** **Preview Platform / Protocol Companion** (pre-1.0) — opt-in companion built on Core Tier primitives; APIs may evolve more rapidly before 1.0. See [Package Tiers](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/PACKAGES.md#package-tiers).

An opt-in **`net11.0`-only** (`IsAotCompatible=true`) package for streaming [Zstandard frames](https://www.rfc-editor.org/rfc/rfc8878.html#section-3) over pipes. It uses the in-box [encoder](https://learn.microsoft.com/dotnet/api/system.io.compression.zstandardencoder?view=net-11.0) and [decoder](https://learn.microsoft.com/dotnet/api/system.io.compression.zstandarddecoder?view=net-11.0). Its only package dependency is `CoreXml`, with no direct `System.Xml` reference. (Not included in `net10.0` target graphs.)

## Async configuration

This package defaults to compiler-generated state machines. The reader and writer can then use pooled builders at the transport boundary. With SDK 11.0.101 and .NET 11.0.1 the runtime-async variant still allocated a continuation at each suspension due to an upstream `dotnet/runtime` runtime-async continuation issue. Pass `-p:UseRuntimeAsync=true` to compare. The core serializer keeps its own runtime-async default.

## One document per response

```csharp
using CoreXml;
using CoreXml.Compression;

// destination is the caller's PipeWriter, for example HttpResponse.BodyWriter.
// Set Content-Encoding to zstd only after negotiation with the recipient.
await using (var writer = new ZstandardPipeWriter(destination))
{
    await writer.SerializeAsync(order, OrdersContext.Default, cancellationToken);
}

// source is the compressed response body. This example permits 8 MiB of output.
using var reader = new ZstandardPipeReader(source, maxDecompressedBytes: 8 * 1024 * 1024);
Order? value = await XmlSerializer.DeserializeAsync<Order>(
    reader, OrdersContext.Default, cancellationToken);
```

`SerializeAsync` on the adapter completes a frame on success and aborts on serialization failure. The overload taking `XmlSerializerOptions` has the same reflection and trimming requirements as the core API. Use a generated context containing the required contracts for trimmed deployments.

The adapters leave the underlying pipes open by default. The transport owner signals the end of the compressed HTTP body or completes its pipe. An uncompleted pipe can make a reader wait for another frame. Use `leaveOpen: false` to transfer completion responsibility, for example when a producer and consumer run concurrently on a local `Pipe`.

## Framing, ownership and backpressure

* The writer also supports `PipeWriter` and `IBufferWriter<byte>` calls. When using `XmlSerializer.SerializeAsync(writer, ...)` directly, call `await writer.CompleteAsync()` at the end. A flush emits available bytes, leaving the frame open. Synchronous completion on a borrowed pipe appends a trailer without waiting for the transport. Its owner must then flush. Pass the exception to `Complete(exception)` to abandon an interrupted manual write. Bytes already accepted by the transport cannot be recalled.
* The adapter's `WriteAsync` splits input at `flushThreshold` (16 KiB by default) and awaits each flush. The XML serializer uses its own `DefaultBufferSize` and generated streaming plan. If cancellation or an early reader exit interrupts a multi-chunk write before accepting the last chunk, the writer aborts the frame. Start a new frame on a fresh destination with `Reset`. Synchronous producers choose their own flush points. Honor backpressure by awaiting `FlushAsync` regularly and checking the result. A large explicit `GetMemory` or `GetSpan` size hint can require a correspondingly large rental. `UnflushedBytes` counts uncompressed input.
* The reader decodes on demand into pooled 16 KiB segments. It supports segmented input, including `PipeReader.Create(sequence)`, and joins the output from successive frames. Reading through EOF checks the final frame boundary. Empty input, malformed data, truncation or an exceeded byte quota fails the read. Earlier blocks may have been delivered before a later error. Advance borrowed sequences promptly and never retain them after advancing or completing the reader. Incomplete tokens, unconsumed input and the returned object graph can still require memory proportional to their sizes.
* Set a finite `maxDecompressedBytes` on untrusted input. It applies to the combined decompressed bytes of all frames. The default is `long.MaxValue`. Bound the decoder window with `ZstandardDecompressionOptions.MaxWindowLog2` and configure the usual XML and transport limits separately.
* Each instance has a single producer or consumer. Await each returned `ValueTask` exactly once. Suspended reads and writes use the [pooling builder](https://learn.microsoft.com/dotnet/api/system.runtime.compilerservices.poolingasyncvaluetaskmethodbuilder-1?view=net-11.0). Finish any pending operation before completing or resetting. `Reset` after completion reuses the native codec with the original options and a new pipe. The application owns the configured `ZstandardDictionary` for the adapter's lifetime. `SetPrefix` instead supplies raw memory, which must remain unchanged until completion. The reader applies it to each frame of this input. The next input needs its own prefix. `SetSourceLength` is an optional exact uncompressed length for one output frame.
* Dispose the adapter after its last use. Managed rentals are cleared on return. Native codec memory is managed by the runtime. Reuse within one trust boundary. Ordinary HTTP `zstd` needs no private external dictionary. A trained dictionary requires an explicit agreement between peers.

## Serving an immutable directory

Build a version off the request path. Supply UTF-8 wrapper fragments, then add serialized entries or use the context overload to serialize each standalone element. The builder copies the compressed bytes into private slabs. It retains no input objects apart from keys. Select stable scalar keys so a key cannot keep an entire graph alive.

```csharp
using var builder = new ZstdXmlDirectoryBuilder<int>("<Directory>"u8, "</Directory>"u8);
builder.Add(1, "<Entry>first</Entry>"u8);
builder.Add(2, "<Entry>second</Entry>"u8);
using ZstdXmlDirectoryStore<int> directory = builder.Build(version: 12);

// Query order and repetitions are preserved. Empty keys send an empty wrapper.
int[] selection = [2, 1];
await directory.WriteConcatenatedFramesAsync(response.BodyWriter, selection, cancellationToken);
```

An empty selection normally sends the header and footer in sequence. Call `SetEmptyDocument` with the serializer’s exact empty output before building when you need a self-closing root or different wrapper metadata.

One key selects one frame. `AddPage` compresses adjacent fragments as a single key when filtering only at page boundaries is acceptable. Header, footer and each selected entry or page are independent frames. Every fragment must be nonempty and at most 4 MiB before compression. The builder accepts trusted bytes. Ensure valid UTF-8, correctly escaped values, namespace scope and no embedded document declarations. When a wrapper includes a total, next link, digest or signature, build it for that selection. The store cannot recompute these values. Establish authorization before selecting keys.

Publish a sealed store with `Interlocked.Exchange` and capture that reference once per request, for example with `Volatile.Read`. An in-flight request keeps its version. Retire the old version after its users drain. Disposal releases idle native decoders. Up to four decoders per snapshot are retained for identity fallback. Each concurrent decode uses its own decoder, reset before each frame. Compressed writes copy bytes and run no codec. Both paths flush at 64 KiB and at completion. The caller owns the pipe and keeps the selected keys unchanged until completion. The store itself never completes the response.

### HTTP negotiation

Set the coding before any body bytes. ASP.NET Core's [response compression provider](https://github.com/dotnet/aspnetcore/blob/v11.0.1/src/Middleware/ResponseCompression/src/ResponseCompressionProvider.cs) checks for an existing Content-Encoding field. This allows precompressed output to coexist with response compression middleware. Decide separately whether the host may compress identity fallback. Disable other encoders on the route when exact identity bytes are required.

```csharp
var response = context.Response;
var request = context.Request;
if (response.HasStarted || response.Headers.ContainsKey("Content-Encoding"))
    throw new InvalidOperationException("A representation has already been selected.");

response.ContentType = "application/xml";
bool sent = await directory.TryWriteHttpAsync(
    response.BodyWriter, request.Headers.AcceptEncoding.ToString(),
    request.Headers["Available-Dictionary"].ToString(), allowDictionary: false,
    (coding, vary) =>
    {
        if (coding is not null) response.Headers.ContentEncoding = coding;
        response.Headers.Append("Vary", vary);
    }, context.RequestAborted);
if (!sent) response.StatusCode = StatusCodes.Status406NotAcceptable;
```

For a filtered response, call `TrySelectHttpEncoding` first, apply the same headers including `Vary`, then choose `WriteDecompressedAsync` for identity or `WriteConcatenatedFramesAsync` for the negotiated coding. The helper considers the stored representation and identity per [RFC 9110 section 12.5.3](https://www.rfc-editor.org/rfc/rfc9110.html#section-12.5.3). An absent or empty Accept-Encoding selects identity. Conflicting duplicate weights use the lower value. Malformed weights fail negotiation.

| Directory format | Client requirement | Wire bytes |
|---|---|---|
| No dictionary | Ordinary zstd support, including concatenated frames | RFC 8878 frames |
| `ZstdXmlDictionary.ForHttp` | Explicit dcz offer, authorized raw dictionary and matching Available-Dictionary SHA-256 | One [RFC 9842 section 5](https://www.rfc-editor.org/rfc/rfc9842.html#section-5) header followed by frames |
| `ZstdXmlDictionary.Train` | Prearranged private service protocol, identifier and exported dictionary | Trained frames via direct calls. HTTP helper offers identity only |

`ForHttp` accepts a raw body of 8 bytes through 4 MiB. Use the same bytes on the decoder. Trained Zstandard dictionaries use a different format. Dictionary publication, client cache selection and Dictionary-ID handling belong to the host. Keep `allowDictionary` false unless the client is entitled to the dictionary and response and the host enforces [RFC 9842 section 9](https://www.rfc-editor.org/rfc/rfc9842.html#section-9), including cross-origin restrictions. Prefer static public content. Keep sensitive or user-controlled data out of shared dictionaries. Use appropriate private or no-store caching for restricted responses and account for all policy-dependent request headers. (`ZstdXmlDirectoryBuilder` and `ZstdXmlDirectoryStore` also use allocation-reduced lookups.)

**BREACH / CRIME guidance:** Never compress attacker-controlled text together with secrets, session tokens, cookies, or sensitive ePHI in the same TLS response or encrypted frame. Prefer `identity` for endpoints that combine untrusted input with confidential values.

## Documentation

- [Getting Started](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/GETTING-STARTED.md)
- [Feature Map & Guide](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/FEATURES.md)
- [Repository](https://github.com/ChaseDRedmon/CoreXml)
