# XML model binding and problem responses on Kestrel

This is a focused extension of the full README pipeline benchmarks. It compares the
[#638 base](https://github.com/ChaseDRedmon/System.Text.Xml/commit/6886f6183e07a16044ca901ca066e39a55807505)
with [the MVC changes](https://github.com/ChaseDRedmon/System.Text.Xml/commit/7a6019af0b713c7e44ac91298ebe3ec6b123dcd9).
The [package guide](../../../../src/System.Text.Xml.AspNetCore/README.md) describes
[RFC 7303](https://www.rfc-editor.org/rfc/rfc7303.html#section-3.2) and
[RFC 9457 Appendix B](https://www.rfc-editor.org/rfc/rfc9457.html#appendix-B) behavior.

## Results

[All 72 rows](summary.csv) report managed bytes per completed exchange, round-trip
time and GC counts. Each cell below gives the base and candidate median B/request,
rounded to whole bytes. With a 1 MiB UTF-8 body the model itself contains almost
one million UTF-16 code units. Materializing that string still dominates allocation.

| Runtime | Contract | 4 KiB UTF-8 | 1 MiB UTF-8 |
| --- | --- | ---: | ---: |
| 10.0.8 | Reflection | 18,038 → 18,038 | 2,155,622 → 2,160,940 |
| 10.0.8 | Generated | 18,934 → 18,934 | 2,149,241 → 2,123,525 |
| 11.0.1 | Reflection | 17,932 → 17,878 | 2,196,115 → 2,235,581 |
| 11.0.1 | Generated | 18,773 → 18,773 | 2,166,600 → 2,136,703 |

The .NET 11 reflection result increased 1.8% for 1 MiB. The generated result fell
1.4%. See the attribution controls below. There is no uniform Kestrel speedup or
zero-regression claim.

| .NET 11.0.1 generated request | Response | 4 KiB B / µs | 1 MiB B / µs |
| --- | --- | ---: | ---: |
| UTF-8 | UTF-8 | 18,773 / 192 | 2,136,703 / 1,133 |
| UTF-16 with BE BOM | UTF-16 with LE BOM | 15,605 / 238 | 1,061,165 / 3,839 |
| UTF-16LE | UTF-16LE | 15,645 / 214 | 1,061,024 / 1,905 |
| UTF-16BE | UTF-16BE | 15,650 / 231 | 1,061,166 / 5,805 |
| Latin-1 | UTF-8 | 19,373 / 218 | 2,109,913 / 1,809 |
| Windows-1252 | UTF-8 | 19,445 / 225 | 2,109,360 / 1,833 |

These are equal encoded sizes before the optional BOM. The UTF-16 input holds
roughly half as many characters. The big-endian cases were slower in this workload.
No claim about encoding prevalence follows from synthetic data. See the [separate
decoder and HTTP measurements](../encoding/) for bounded transcoding evidence.
On the same runtime and generated host, UTF-8 problem responses used 8,514 B
(409) and 9,703 B (400 validation), compared with 9,220 and 10,589 B for UTF-16.

## Where the UTF-8 allocation varies

A [second experiment](Diagnostic/Program.cs) isolates each mode in a fresh .NET 11
process. It compares the input formatter with a MemoryStream-backed request against
the Kestrel exchange. Each warms up 96 times and records five intervals of 96
requests. [Untraced medians and separate profile counts](profile.csv) cover 3,840
untraced and 3,840 traced exchanges. All eight traces completed with zero lost events.

- The direct formatter median was 2,099,832 B/request on both revisions in both modes.
  All four direct runs saw 160 Gen2 collections over 480 measured requests.
- On Kestrel the longer reflection control measured 2,112,114 → 2,115,530 B
  and generated measured 2,117,577 → 2,112,231 B. The shorter run's 39,466 B increase
  did not repeat at that magnitude.
- Each traced case recorded 480 large string samples from `FrameTextBuffer.Extract`.
  Both revisions also had Kestrel samples for temporary byte arrays from
  `SharedArrayPool<byte>.Rent` in `FrameTextBuffer.Append`. The largest sampled
  objects were 1,048,632 and 1,048,600 bytes. See [base reflection](profile/base/kestrel-reflection.tsv)
  and [candidate generated](profile/candidate/kestrel-generated.tsv). The shared path
  flattens a segmented token before decoding it. A pool miss can thus allocate a
  document-sized temporary even on UTF-8. This is separate from the charset decoder.
  Allocation ticks sample events, so they cannot assign every byte of the difference.
  ArrayPool event sizes are element counts. The sample rows report object bytes.

## Reproduction

Use SDK 11.0.101 on Linux, .NET 10.0.8 and 11.0.1, four CPUs, two clean checkouts at the
commits above and the scripts in this directory. Pass new, external output paths.
The runners verify source identity and assembly copies. The probes hash the loaded
binaries. The diagnostic also checks workstation GC at runtime. The trace tool version
is recorded in [versions.txt](profile/versions.txt).

```sh
# Example pair. Repeat for pairs 2, 3 and 4 with the candidate first on even pairs.
mkdir -p /tmp/mvc-runs/1
bash run.sh /path/to/base /tmp/mvc-runs/1/base 2-5 base
bash run.sh /path/to/candidate /tmp/mvc-runs/1/candidate 2-5 candidate
python3 -I -B summary.py /tmp/mvc-runs/1/base
bash diagnose.sh /path/to/base /path/to/candidate /tmp/mvc-profiles 2-5
python3 -I -B profile.py /tmp/mvc-profiles
# Verify the committed measurements offline.
python3 -I -B combine.py measured | cmp - summary.csv
python3 -I -B profile.py profile | cmp - profile.csv
```

The [primary workload](Probe/Program.cs) sends one request at a time to real MVC
controllers with synchronous I/O disabled. It verifies the entire model on every POST,
status, media type, charset and length on every response, and BOM and decoded XML
before and after each case. Both sides run reflection and generated UTF-8 cases in
the same order. Additional cases use fresh candidate hosts. Each 4 KiB or error case
has 64 warmups and 3 × 128 requests. Each large case has 12 warmups and 3 × 12 requests.
There were 6,720 measured base and 64,896 candidate requests. The summary takes the
median of four independent process medians and totals collection counts. Allocation
includes in-process HTTP client, server and background work via `GC.GetTotalAllocatedBytes(true)`.
The [profile reader](Trace/Program.cs) selects traced intervals using EventSource
markers and retains allocation samples of at least 32 KiB. Raw trace digests are in
the respective `captures.sha256` files. TSVs omit the final tab for an empty stack.
The offline checker restores that tab before verifying each original file hash.

## Verification and deployment scope

[Focused tests](../../../../tests/System.Text.Xml.AspNetCore.Tests/XmlProblemEncodingTests.cs)
include TestServer and Kestrel, generic UTF-16 in both byte orders, UTF-16LE and
UTF-16BE, XML declarations, legacy opt-in, problem extensions and automatic validation.
The old UTF-16BE rejection case now expects 400 for malformed data because the
charset is supported. 912 tests passed across Debug and Release on .NET 10 and 11,
followed by separate builds. The tested source was `6157a94b07519de2490eedd61adcfa611d9908e2`.
The move to `7a6019a` added only #638 measurement evidence under `docs/evidence/p15/encoding`.

The initial [deployment attempt](deploy/f/status) ran both .NET 10 binaries. The
.NET 11 trimmed program [stopped at the inherited 11.0.0 assertion](deploy/f/deploy-jit-11-exec.log).
A separate checkout at the tested source plus the two runtime pin edits from
[#599](https://github.com/ChaseDRedmon/System.Text.Xml/pull/599) in `AotGate.csproj`
and `Cases/aot-gate.cs` repeated the 912 tests and builds. Its [four executions](deploy/pin-a/status)
passed on Linux x64 with the generated formatter, including problem and validation responses.
[Commands](deploy/pin-a/commands) use `<work>` for the machine-specific path. These
results depend on the servicing pin. They do not establish general NativeAOT support for MVC.
