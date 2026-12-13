# What stays in memory after an XML directory POST?

A 5,000-entry FHIR Bundle occupies 13,442,515 bytes on the wire in
the updated benchmark. On .NET 11.0.1 the generated MVC POST allocated
39,174,331 bytes per request in the [loopback test](../await/http/medians.csv).
The GET allocated only 132,296 bytes. The GET writes an existing directory
and the client drains the response. The POST also builds a new object
graph from XML before writing it back. See [the controller and client](https://github.com/ChaseDRedmon/System.Text.Xml/blob/2d8eb59cc187990a8738171961dec2440981c214/benchmarks/System.Text.Xml.IntegrationBenchmarks/FhirDirectoryBenchmarks.cs).

## Keep the result alive, then release it

We measured the library in memory with the same serializer, formatter
and contract assemblies as the HTTP host. On .NET 11 the formatter with
the generated context allocated **39,030,248 bytes** during one large
read. The managed heap grew by **38,638,768 bytes** with the result
held through collection. Clearing the result references and measuring
again gave the same estimate of retained memory. That is about 99%
of the bytes allocated in this isolated read.

Values below are medians of three processes. The live estimate subtracts
the heap size measured after releasing the results from the size measured
with the results held. The pipe rows are a public, contiguous, unlabelled
read with the generated context. The formatter rows include the UTF-8
charset label, a memory stream, a new HTTP context and binding result.
The last column comes from the separate end-to-end run.

| Runtime | Reader | Allocated B/read on thread | Estimated live B/result | HTTP B/request |
| --- | --- | ---: | ---: | ---: |
| 10.0.8 | Pipe | 39,269,368 | 38,631,064 | — |
| 10.0.8 | MVC generated | 39,271,456 | 38,631,136 | 39,493,880 |
| 10.0.8 | MVC reflection | 39,531,480 | 38,629,888 | 40,003,465 |
| 11.0.1 | Pipe | 39,028,160 | 38,638,816 | — |
| 11.0.1 | MVC generated | 39,030,248 | 38,638,768 | 39,174,331 |
| 11.0.1 | MVC reflection | 39,290,272 | 38,630,968 | 39,675,357 |

The generated formatter retained roughly 386 KB, 3.86 MB and 38.64 MB
per result on .NET 11 for 50, 500 and 5,000 entries. The client and
Kestrel are absent from this probe. Subtracting two runs with different
I/O, scheduling and GC settings would give a poor estimate of server overhead.

## Implications for a constrained process

At this size, four complete results held concurrently would account for
roughly 147 MiB of live graphs alone if retention scales linearly. The
input, response, host and GC headroom are additional costs. This example
illustrates why limiting concurrent large results or using smaller
pages can matter even with a streaming transport. A consumer that needs
the complete graph must budget for it. Changing how the reader buffers
input can reduce temporary work but cannot release objects that the
application still holds.

## Checks and limits

* Each [fresh process](trials.csv) checked the source assemblies against
  the [host digests](modules.json), the entry and match counts and
  a byte-exact reserialization of the first read. The SHA-256 of the
  5,000-entry input was `C7C19F30B0F906A2D94320FD48075555B6ED034A684CBFE8AC8361F9F1EA842A`.
  This is a synthetic directory of organizations and endpoints.
* The [probe](Probe/Program.cs) repeats 80, eight or one read after
  warmup, respectively. It requires synchronous completion on the
  in-memory path. It gathers [thread allocation](https://learn.microsoft.com/dotnet/api/system.gc.getallocatedbytesforcurrentthread)
  and [process allocation](https://learn.microsoft.com/dotnet/api/system.gc.gettotalallocatedbytes)
  independently before collecting again.
* [GC.GetTotalMemory](https://learn.microsoft.com/dotnet/api/system.gc.gettotalmemory)
  measures heap size excluding fragmentation. Collections, caches and
  other runtime activity can affect this estimate. It gives neither
  object-by-object sizes nor peak RSS. The [summary](summary.csv)
  includes both live estimates and process ranges.
* The [measurement instructions](../method.md#fhir-post-allocations-and-live-graphs)
  include the runtime and CPU settings. These measurements cover memory.
  Use the [Kestrel trials](../await/http/trials.csv) for request rates.
