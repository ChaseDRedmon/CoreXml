# What allocated more after a longer SOAP warmup?

For the generated .NET 11 echo of a 256-line order, the [HTTP warmup
comparison](../README.md#soap-measurements) found a **70,088 B/request**
increase. The extra allocation samples came from arrays on the CoreWCF
HTTP transport. We reproduced the increase on native XML too. A separate
test with a larger CoreWCF buffer pool recovered most of the difference.
This change has a memory cost of its own.

[Sample counts](samples.csv) · [Pool comparison](pools.csv) ·
[Individual runs](pool/trials.csv) · [Verification](verify.py)

## Where the allocations occurred

We ran eight diagnostic processes over the same SOAP 1.1 operations,
two per runtime and warmup policy, reversing the order. We counted
allocation samples only between the two markers surrounding the 400
measured requests per serializer for this order. There were no lost
events in those traces. Sampling covers the entire process.

| Sample type in the 24 windows | Original 80 warmups | Minimum 2 seconds |
| --- | ---: | ---: |
| All allocation ticks | 9,027 | 11,431 |
| 65,560-byte arrays, CoreWCF HTTP input | 3 | 838 |
| 65,560-byte arrays, CoreWCF HTTP output | 243 | 2,693 |
| Same arrays on other paths | 0 | 0 |

All the samples of objects at least 40,000 bytes in these windows
were `System.Byte[]` of size 65,560, with
`CoreWCF.Runtime.Fx.AllocateByteArray` on the stack. The input stacks
included `HttpInput.GetMessageBuffer` and the output stacks included
`HttpOutput.SendAsync`. Some stacks also showed
`PooledBufferManager.TakeBuffer`. The [event records](trace)
include the object types and sizes and up to twelve named frames for
objects of at least 4 KiB. The generated .NET 11 runs had 16 and 23
of these array samples at the normal count and 262 and 307 with
longer warmup.

The counts are **sampled events**. Multiplying them by object size
would give an invalid total. Use the original untraced counters for
bytes per request. In particular, the sample count for a specific
type can grow by more than the overall count when the sample mix
changes.

The transport in [CoreWCF 1.9.2](https://github.com/CoreWCF/CoreWCF/releases/tag/v1.9.2)
[creates a buffer manager from the HTTP binding](https://github.com/CoreWCF/CoreWCF/blob/62a222a59084af52a94afccac37d842b930ea46b/src/CoreWCF.Http/src/CoreWCF/Channels/RequestDelegateHandler.cs#L53-L69).
[HTTP input](https://github.com/CoreWCF/CoreWCF/blob/62a222a59084af52a94afccac37d842b930ea46b/src/CoreWCF.Http/src/CoreWCF/Channels/HttpChannelHelpers.cs#L464-L477) and
[buffered output](https://github.com/CoreWCF/CoreWCF/blob/62a222a59084af52a94afccac37d842b930ea46b/src/CoreWCF.Http/src/CoreWCF/Channels/HttpChannelHelpers.cs#L650-L676)
both use that manager. Its [pool sizes](https://github.com/CoreWCF/CoreWCF/blob/62a222a59084af52a94afccac37d842b930ea46b/src/CoreWCF.Primitives/src/CoreWCF/Runtime/InternalBufferManager.cs#L45-L90)
double from 128 bytes up to the configured maximum. Both bodies for
this operation fall between 32 and 64 KiB. A [failed take](https://github.com/CoreWCF/CoreWCF/blob/62a222a59084af52a94afccac37d842b930ea46b/src/CoreWCF.Primitives/src/CoreWCF/Runtime/InternalBufferManager.cs#L214-L258)
can allocate a new array sized for the bucket. The manager
[adjusts pool quotas](https://github.com/CoreWCF/CoreWCF/blob/62a222a59084af52a94afccac37d842b930ea46b/src/CoreWCF.Primitives/src/CoreWCF/Runtime/InternalBufferManager.cs#L288-L320) over time.
The samples identify where the allocations occurred. They cannot
tell us which individual quota, thread assignment or buffer lifetime
caused a particular miss.

## Does a larger pool help?

For the follow-up we used four server profiles and a two-second
minimum warmup on every row. One uses the original `BasicHttpBinding`.
The others use `CustomBinding` copies of that same binding. One copy
keeps the [default 512 KiB limit](https://github.com/CoreWCF/CoreWCF/blob/62a222a59084af52a94afccac37d842b930ea46b/src/CoreWCF.Primitives/src/CoreWCF/Channels/TransportDefaults.cs#L153-L161).
Two copies change only the HTTP transport's `MaxBufferPoolSize`.
The 64 MiB message and buffer size limits and the reader quotas
stay fixed. The stock and custom defaults are controls for the change
of binding type. All deltas below use the **custom 512 KiB control**.

### Generated .NET 11 results

Each figure is the median of four fresh runs. The heap column shows
the change in managed heap size after the warmup collection, in MiB.
The 1 MiB fixture has 1,131,729 request bytes and 1,131,765 reply bytes.

| Order | Server binding | Managed B/request | Requests/s | Gen 0 per 1,000 | Heap change, MiB |
| --- | --- | ---: | ---: | ---: | ---: |
| 256 lines | Original | 257,671 | 2,137.05 | 15 | +0.04 |
| 256 lines | Custom 512 KiB | 258,200 | 2,120.50 | 15 | 0 |
| 256 lines | Custom 2 MiB | 195,113.5 | 2,120.05 | 10 | +3.95 |
| 256 lines | Custom 8 MiB | 194,188 | 2,102.40 | 10 | +10.17 |
| 1 MiB | Original | 9,300,402 | 85.80 | 300 | +0.33 |
| 1 MiB | Custom 512 KiB | 9,299,564.5 | 83.35 | 300 | 0 |
| 1 MiB | Custom 2 MiB | 9,301,144 | 85.90 | 300 | +4.74 |
| 1 MiB | Custom 8 MiB | 5,117,403 | 85.65 | 300 | −6.45 |

* At 256 lines the 2 MiB setting cut generated .NET 11 allocations
  **24.43%** with nearly identical throughput. It lowered allocation in
  **24 of 24 pairs** across runtimes and modes. The 8 MiB setting
  lowered it in 23 pairs. With 8 MiB one .NET 11 generated run still
  reached 265,381 B/request.
* At 1 MiB the 8 MiB setting saved **4,182,161.5 B/request** or
  **44.97%** for generated .NET 11. It lowered allocation in all 24
  pairs. The 2 MiB setting only lowered it in eight. The allocation
  traces above covered the 256-line order. They cannot attribute the
  1 MiB saving to a particular stack.
* For a ten-line order the .NET 11 generated medians were 21,392.5,
  21,463.5 and 21,461.5 B/request at 512 KiB, 2 MiB and 8 MiB.
  The 2 MiB limit reduced allocation on only nine of the 24 pairs.
  See [all profiles and ranges](pools.csv) for both runtimes, modes,
  latency and collection counts.

The [heap sample](https://learn.microsoft.com/dotnet/api/system.gc.gettotalmemory?view=net-11.0)
uses `GC.GetTotalMemory(false)` immediately after the usual forced
collections, before the measured loop. This estimates process-wide
managed heap size excluding fragmentation. It includes earlier
workloads and hosts in the same process. A change may exceed the
pool limit or go in the opposite direction. It cannot isolate bytes
held by the pool, estimate the peak or establish a leak. Only the
1 MiB case has a separate RSS probe. Zeroes in raw RSS columns for
other rows mean unavailable.

### Applying this in a container

Start with the real message distribution, concurrency, number of
endpoints and memory limit. Check the ordinary and extended runs,
then compare the original binding and a copy at the same limit before
increasing the pool on that copy. For a test server with the measured
HTTP binding, the following sets a **test value** before adding the
service endpoint.

```csharp
var trial = new CoreWCF.Channels.CustomBinding(basic);
var transport = trial.Elements.Find<CoreWCF.Channels.HttpTransportBindingElement>()
    ?? throw new InvalidOperationException("Expected an HTTP transport.");
transport.MaxBufferPoolSize = 2 * 1024 * 1024;
```

Keep the same security settings, message limits and reader quotas.
Check interoperability again, then compare collected bytes, allocation
rate, resident memory, GC pauses and tail latency under sustained load.
For example, saving 63,086.5 B/request at an assumed 1,000 requests/s
would avoid roughly **60 MiB/s** of managed allocation. The application
still needs to fit its buffers and retained objects into the container.
These loopback trials leave the project's binding defaults unchanged.

## Evidence and reproduction

The [trace collector](trace.py) adds markers immediately before and
after the measurement counters. The initial run stalled at the
separate RSS helper. We stopped that helper and retained the failure
locally. For the retry we also removed the parent's diagnostic port
from the RSS child launch. This leaves the parent's trace active.
The [trace reader](Read/Program.cs) matches the measurement markers
and allocation samples by timestamp. See its [process receipts](trace/sessions.json)
and [traced rows](trace/trials.csv).

The [pool collector](pool.py) builds a separate driver without those
markers. The 32 untraced suite runs measured **568,320 requests** in
480 rows. Each profile occupied each position once per runtime and
immediately preceded each other profile once across the four rounds.
Each run passed typed WCF and raw SOAP checks, including the original
payload sizes and request counts. The [receipts](pool/sessions.json)
include the profile, binary digests and heap samples per run.
Both studies use the `42e0f4a` Release hosts with diagnostic drivers
built from `265c075`. Only the integration benchmark assembly changes
within each host. The pool study also uses a profile file.

After [reproducing the warmup comparison](../../method.md#extended-warmup-on-all-38-workloads),
run these commands from `$box`. Each command requires a fresh output
directory. The collectors use the archived input digest by default. To repeat
on freshly built hosts, pass the digest of the new warmup manifest
as shown below. Each script checks the copied application files against
that manifest and records the digest. Keep new outputs separate from
these historical tables.

```bash
input=$(sha256sum warmup-runs/sessions.json | cut -d" " -f1)
python3 -I -B "$proof/warmup/soap/trace.py" soap-traces --project "$repo" --prior warmup-runs \
  --input-sha256 "$input"
python3 -I -B "$proof/warmup/soap/pool.py" soap-pools --project "$repo" --prior warmup-runs \
  --input-sha256 "$input"
```

[Check the archived tables](../../method.md#read-or-verify-the-archived-measurements)
without repeating the measurements. The [verifier](verify.py) reconstructs the
driver edits, checks the source, matches each trace to the run metadata
and rebuilds both sets of tables. Raw traces and binary output remain local.
