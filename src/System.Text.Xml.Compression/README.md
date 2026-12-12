# System.Text.Xml.Compression

An opt-in .NET 11 package for streaming [Zstandard frames](https://www.rfc-editor.org/rfc/rfc8878.html#section-3) over pipes. It uses the in-box [encoder](https://learn.microsoft.com/dotnet/api/system.io.compression.zstandardencoder?view=net-11.0) and [decoder](https://learn.microsoft.com/dotnet/api/system.io.compression.zstandarddecoder?view=net-11.0). Its only package dependency is System.Text.Xml. The adapters do not reference System.Xml directly. The serializer keeps its existing XML backend and contract limitations.

## Async configuration

This package defaults to compiler-generated state machines. The reader and writer can then use pooled builders at the transport boundary. With SDK 11.0.101 and .NET 11.0.1 the runtime-async variant still allocated a continuation at each suspension. See [dotnet/runtime #129004](https://github.com/dotnet/runtime/issues/129004) and the [measurements](https://github.com/ChaseDRedmon/System.Text.Xml/tree/main/docs/evidence/p10/pipes). Pass `-p:UseRuntimeAsync=true` to compare. The core serializer keeps its own runtime-async default.

## One document per response

```csharp
using System.Text.Xml;
using System.Text.Xml.Compression;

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
