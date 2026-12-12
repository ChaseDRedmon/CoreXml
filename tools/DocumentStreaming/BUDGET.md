# Streaming experiment budget

Set before the first 64 MiB transfer. One warmed connection carries a single document at a time. The service is CoreWCF 1.9.2, the client is System.ServiceModel.Http 8.1.2 and both run .NET 11.0.1. The source and sink use at most 16 KiB per application block. HTTP streaming at each end uses a 64 KiB binding buffer and a 128 MiB message quota. The [Kestrel 11.0.1 defaults](https://github.com/dotnet/aspnetcore/blob/v11.0.1/src/Servers/Kestrel/Core/src/KestrelServerLimits.cs#L13-L18) allow 1 MiB of request buffering and 64 KiB of response buffering. The isolated loopback host opts into synchronous I/O. The original stock warmup on the default Kestrel policy failed with HTTP 400 and the exception trace reported a disallowed synchronous read.

## Stock pilot at 1 MiB

A separate 256 KiB transfer warmed each process. The following measurements used a consumer pause after at least 256 KiB. Each process sampled managed live bytes after a forced collection during the pause. The table gives increases over a collected pre-transfer baseline in bytes. The RSS columns give changes in process high-water marks over that same run.

| Stream shape | Server live | Client live | Server peak RSS | Client peak RSS |
| --- | ---: | ---: | ---: | ---: |
| Text upload | 785,544 | 11,704 | 2,748,416 | 577,536 |
| Text download | 10,104 | 52,200 | 2,154,496 | 1,183,744 |
| MTOM upload | 1,192,760 | 79,808 | 2,666,496 | 458,752 |
| MTOM download | 9,520 | 38,000 | 1,249,280 | 1,032,192 |

These diagnostic pilots ran with other test activity on the machine. The four prefix handshakes also completed. They wait no longer than three seconds for the **first decoded document bytes** at the sink before resuming the source beyond 256 KiB. All of the 1 MiB sources finished before the paused consumer resumed. This size alone is insufficient to demonstrate backpressure.

## Predeclared criteria for the 64 MiB trial

* Require a successful prefix handshake, matching length and SHA-256 at EOF and bounded completion. Preserve a timeout as a negative result, including when the final hash matches.
* The largest measured pause overhead was below 2 MiB. Allow an additional 6 MiB per process for extra in-flight transport buffers, pooled segments and fixed headroom, yielding an **8 MiB increase in collected managed live memory** over baseline at pause. Separately require **no more than 16 MiB growth in peak process RSS**, allowing the 8 MiB managed budget again for native buffers, committed pages and JIT work. These experimental bounds do not establish universal limits. A high-water mark already set during warmup can obscure later growth.
* Require that at the end of the 400 ms consumer pause the producer has supplied **at most 16 MiB more document data than the consumer has read** and has not reached EOF. This allowance includes buffering by the client, server and OS. Measure progress before and after the pause. The budget applies to document bytes, separate from wire bytes and HTTP headers.
* Report cumulative process allocations and non-collecting heap observations separately. They may grow even if live memory stays bounded. Compare 1 and 64 MiB and use separate allocation traces to investigate document-sized objects.
* For cancellation, abort the client channel while the sink is paused and then cooperatively release the sink. Check termination and disposal at both ends. Observe request-aborted notification separately. This is a coordinated cancellation experiment. For a quota failure set the receiving binding limit to 512 KiB after choosing a warmup that fits, and require a quota-specific rejection.
* The typed ITI-41/43 controls deliberately hold complete arrays. Their buffered contract is ineligible for the streaming budget. Keep wire validation and fixture preparation outside timing.
