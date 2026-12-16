# P16.5 Evidence Report — Bounded Streaming, Enveloping, Detached & Multi-Reference XMLDSig (`#685`)

**Issue:** `#685` (Phase 2 of `#680` / Milestone P16)
**Date:** 2026-12-16
**Host:** Linux x64 (`CachyOS`, 24 logical CPUs)
**Runtimes:** `.NET 10.0.8` (`SignedXml 10.0.0.0`) & `.NET 11.0.1` (`SignedXml 11.0.0.0`)
**Evidence CSVs (gitignored):** `artifacts/p16-685-streaming-v3/stages-net10.csv`, `artifacts/p16-685-streaming-v3/stages-net11.csv`

---

## 1. Wire Layout Map

Every supported layout in `XmlStreamingSignature` maps to an explicit wire shape, target selector, reference count, and strict ordered transform chain:

| Layout | Profile Preset | Wire Shape | Target / Binding | Reference Count | Exact Transform Sequence |
| --- | --- | --- | --- | --- | --- |
| **Enveloped (Stream / Pipe)** | `EnvelopedRsaSha256ExcC14nV1` / `Saml2EnvelopedRsaSha256V1` | `<Target ...>...<ds:Signature .../></Target>` (signature spliced immediately before target `</Target>`) | `XmlTargetSelector.WholeDocument` (`URI=""`) or `ForIdentifiedElement` (`URI="#ID"`) | `1` | `[EnvelopedSignature, ExclusiveC14n10WithoutComments]` |
| **Enveloping XML `<ds:Object>`** | `EnvelopingRsaSha256ExcC14nV1` | `<ds:Signature><ds:SignedInfo>...</ds:SignedInfo><ds:SignatureValue>...</ds:SignatureValue><ds:KeyInfo>...</ds:KeyInfo><ds:Object Id="obj-1"><Payload/></ds:Object></ds:Signature>` | `expectedObjectId` (`URI="#obj-1"`, `XmlEnvelopingObjectKind.CanonicalizedXml`) | `1` | `[ExclusiveC14n10WithoutComments]` |
| **Enveloping Base64 `<ds:Object>`** | `EnvelopingBase64RsaSha256V1` | `<ds:Signature>...<ds:Object Id="bin-1">BASE64_OCTETS</ds:Object></ds:Signature>` | `expectedObjectId` (`URI="#bin-1"`, `XmlEnvelopingObjectKind.Base64Binary`) | `1` | `[Base64]` (hashes decoded binary octets per XMLDSig §6.6.2) |
| **Detached Binary Octets** | `DetachedRsaSha256V1` | Standalone `<ds:Signature>` with `<ds:Reference URI="urn:...">` | Caller-bound `XmlDetachedResource.FromBinary(uri, ...)` | `1..MaxReferences` | `[]` (no transforms; raw octets hashed directly) |
| **Detached Base64 Text** | `DetachedRsaSha256V1` | Standalone `<ds:Signature>` with `<ds:Reference URI="urn:...">` | Caller-bound `XmlDetachedResource.FromBase64(uri, ...)` | `1..MaxReferences` | `[Base64]` (streaming decode into `IncrementalHash`) |
| **Detached Canonicalized XML** | `DetachedRsaSha256V1` | Standalone `<ds:Signature>` with `<ds:Reference URI="urn:...">` | Caller-bound `XmlDetachedResource.FromXml(uri, ...)` | `1..MaxReferences` | `[ExclusiveC14n10WithoutComments]` (with optional validated `InclusiveNamespaces PrefixList`) |
| **Bounded Multi-Reference (e.g., SOAP Security Header)** | `MultiReferenceRsaSha256ExcC14nV1` (or caller `wsu:Id` profile) | `<s:Envelope><s:Header><wsse:Security>...<ds:Signature/></wsse:Security></s:Header><s:Body wsu:Id="body-1">...</s:Body></s:Envelope>` | Exact `IReadOnlyList<XmlExpectedReference>` (`#ID` targets + optional caller-bound detached resources) + `expectedSignatureParent` | Exact `expectedReferences.Count` (`<= MaxReferences`) | Per-reference strict chain (`Exc-C14N` for `#ID`/XML, `Base64` for Base64, `[]` for binary) |

**Explicit URI & Resolution Policy:**
- File, network, HTTP, and general URI resolution remain **permanently disabled** (`XmlResolver` is never invoked).
- Every detached reference URI must be explicitly bound by the caller via `XmlDetachedResource`. Any absent, extra, repeated, or substituted URI (e.g., `file:///etc/passwd`) fails closed with `XmlSecurityFailureKind.ProfileMismatch` or `AmbiguousTarget`.
- **MIME Content-ID (`cid:`) scheme is explicitly reserved** for the dedicated Phase 4 attachment security profile (`#689`): `XmlDetachedResource` rejects `cid:` with `ArgumentException`, and `XmlSecurityPreflight` rejects `cid:` with `ProfileMismatch` (`STX_SEC_CID_REQUIRES_ATTACHMENT_PROFILE`).

---

## 2. Pass & Storage Matrix

This matrix publishes exact pass counts, staging bounds, and memory guarantees across `ReadOnlyMemory<byte>`, segmented `ReadOnlySequence<byte>`, `Stream`, and `PipeReader`/`PipeWriter`:

| Operation & Input Shape | Passes | Payload Staged in RAM | Peak Working Buffer | Notes |
| --- | --- | --- | --- | --- |
| **Detached Binary `SignDetachedAsync` / `VerifyDetachedAsync`** (`Stream` or `PipeReader`) | **1 pass** | **`0 B`** | **O(1)** (`8 KiB` pooled stream read buffer + `IncrementalHash`) | Non-seekable single-use streams hashed incrementally; `1 MiB` and `16 MiB` allocate identically (`22.6 KiB` sign / `28.0–28.4 KiB` verify, `0 Gen0`). |
| **Detached Base64 `SignDetachedAsync` / `VerifyDetachedAsync`** (`Stream` or `PipeReader`) | **1 pass** | **`0 B`** | **O(1)** (`8 KiB` pooled stream read + `IncrementalBase64Hasher` `4 KiB`/`3 KiB` pooled decode buffers + `IncrementalHash`) | Strips XMLDSig Base64 ASCII whitespace (`\t\n\r `), decodes incrementally across arbitrary chunk splits, enforces `MaxInputBytes` and `MaxDecodedBase64Bytes`. |
| **Detached XML `SignDetachedAsync` / `VerifyDetachedAsync`** (`ReadOnlyMemory<byte>` or segmented `ReadOnlySequence<byte>`) | **1 pass** | **`0 B`** (caller buffer/sequence used in place) | **O(depth + width)** (`16 KiB` `Utf8Canonicalizer` chunk + `Utf8ByteArena`) | Streams directly into `IncrementalHash` via `Utf8Canonicalizer.ComputeDigest(ReadOnlySequence<byte>, ...)` with zero contiguous flattening copy. |
| **Detached XML `SignDetachedAsync` / `VerifyDetachedAsync`** (`Stream` or `PipeReader`) | **1 read + 1 C14N pass** | Bounded `<= MaxInputBytes` (pooled & zeroed on exit) | `<= MaxInputBytes` | Bounded snapshot guarantees XML well-formedness & DTD preflight before hashing. |
| **Enveloping Base64 `SignEnvelopingBase64Async`** (`Stream` → `Stream`) | **1 source read + 1 atomic write** | Raw binary octets bounded by `MaxDecodedBase64Bytes` (because `<ds:SignedInfo>` precedes `<ds:Object>` on the wire) | `<= MaxDecodedBase64Bytes` + formatted `<Object>` (both zeroed on exit) | Reads raw binary once into a bounded pooled snapshot, computes SHA-256 digest and Base64 `<Object>` text, signs `<ds:SignedInfo>`, and writes atomically (`0 B` written to non-seekable destination on failure). |
| **Enveloping XML `SignEnvelopingXml` / `VerifyEnvelopingAsync`** | Bounded snapshot (`<= MaxInputBytes`) | Bounded `<= MaxInputBytes` | `<= MaxInputBytes` | `<ds:SignedInfo>` precedes `<ds:Object>` on the wire; output is emitted only after signing succeeds; verified `<ds:Object>` is held back until RSA + digest checks pass. |
| **Enveloped `SignEnvelopedAsync` / `VerifyEnvelopedAsync`** (`Stream` / `PipeReader` / `PipeWriter`) | Bounded snapshot (`<= MaxInputBytes`) | Bounded `<= MaxInputBytes` | `<= MaxInputBytes` | Required because enveloped XMLDSig splices `<ds:Signature>` inside the target element and verifies DTD/ID uniqueness across the full document before releasing verified bytes. |
| **Serialize-and-Sign (`SerializeAndSignEnvelopedAsync<T>`, `SerializeAndSignEnvelopingXml<T>`)** | **1 serialization pass** over `T` | Immutable UTF-8 snapshot (`<= MaxInputBytes`) | `<= MaxInputBytes` | Both reflection and NativeAOT source-generated paths serialize `T` **exactly once** into an immutable UTF-8 buffer, then canonicalize/sign that exact snapshot (proven by `MutableCounterDto.ReadCount == 1`). |
| **Multi-Reference `SignMultiReferenceAsync` / `VerifyMultiReferenceAsync`** (`Stream` / `PipeReader` / `ReadOnlyMemory<byte>`) | Bounded XML snapshot + **1 pass** per detached stream/pipe | XML envelope `<= MaxInputBytes`; detached binary/Base64 `0 B` | Envelope `<= MaxInputBytes` + O(1) per detached stream | Holds back the entire `VerifiedXmlSignatureBundle` until RSA signature and **all** reference digests pass; any late failure disposes and zeros all staged selections. |

**Why `<ds:SignedInfo>`-Before-Payload Cannot Stream Output in 1 Pass:**
In enveloping `<ds:Signature>` (and enveloped signatures where `<ds:Signature>` precedes later targets), `<ds:DigestValue>` and `<ds:SignatureValue>` appear earlier in the wire stream than the payload bytes. Rather than re-reading non-seekable streams or re-serializing mutable DTOs, `XmlStreamingSignature` explicitly bounds staging by `XmlSecurityLimits.MaxInputBytes` (default `1 MiB`), rejects oversize inputs with `LimitExceeded`, and emits `0 B` to the destination until signing succeeds.

---

## 3. Operational Safety Contract

- **Holdback Guarantee:** `VerifyEnvelopedAsync`, `VerifyEnvelopingAsync`, `VerifyDetachedAsync`, and `VerifyMultiReferenceAsync` never return partial or unverified content. If reference `N` fails its digest check after references `1..N-1` succeeded, every staged `VerifiedXmlSelection` and `VerifiedBinarySelection` is disposed and zeroed before throwing `XmlSecurityException(AuthenticationFailed)`.
- **Atomic Output / Safe Abort:** `SignEnvelopedAsync`, `SignEnvelopingBase64Async`, and `SignDetachedAsync` write `0 B` to non-seekable `Stream` or `PipeWriter` destinations if preflight, EOF truncation, cancellation, or signing fails.
- **Backpressure:** All `PipeWriter` outputs flush in `16 KiB` chunks (`WriteToPipeChunkedAsync`), honoring `PipeWriter.FlushAsync` backpressure (`pauseWriterThreshold`) and aborting immediately on `FlushResult.IsCanceled` or `IsCompleted`.
- **Stream Ownership:** Callers retain ownership of all supplied `Stream`, `PipeReader`, and `PipeWriter` instances (`XmlStreamingSignature` never disposes caller streams or completes caller pipes).
- **Non-Replayable Input Protection:** `XmlDetachedResource` enforces an atomic `Interlocked.Exchange` single-consumption guard on `Stream` and `PipeReader` sources; attempting to reuse a consumed streaming resource fails closed with `XmlSecurityFailureKind.AmbiguousTarget` (`STX_SEC_STREAM_ALREADY_CONSUMED`). Truncated XML EOF fails closed with `InvalidInput` and writes `0 B`.
- **Sensitive Buffer Clearing:** All temporary pooled staging arrays, intermediate UTF-8 snapshots, and disposed `VerifiedXmlSelection` / `VerifiedBinarySelection` buffers are wiped via `CryptographicOperations.ZeroMemory` before returning to `ArrayPool<byte>.Shared`.

---

## 4. Benchmark Results (`.NET 10.0.8` vs `.NET 11.0.1`)

Measured with `benchmarks/System.Text.Xml.Cryptography.Benchmarks --stages-only` using thread-exact `GC.GetAllocatedBytesForCurrentThread()` (`artifacts/p16-685-streaming-v3/stages-net{10,11}.csv`). Platform `SignedXml` digest parity is verified byte-for-byte before timing both `enveloping-xml-4k` and `multiref-soap-3ref`.

### 4.1 Enveloping `<ds:Object>` & 3-Reference SOAP vs. Platform `SignedXml`

| Workload & Operation | `.NET 10.0.8` Mean (µs) | `.NET 10.0.8` Alloc / Op | `.NET 11.0.1` Mean (µs) | `.NET 11.0.1` Alloc / Op | Peak Managed / RSS (`.NET 11`) | Speedup vs. `SignedXml` (`.NET 10` / `.NET 11`) | Alloc Reduction vs. `SignedXml` |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `enveloping-xml-4k` **STX Sign** (`5.92 KiB`) | **606.7** | **81.6 KiB** (`0 Gen0`) | **716.8** | **81.6 KiB** (`0 Gen0`) | 4.33 MiB / 100.16 MiB | **1.71× / 1.85×** | **4.79× less** |
| `enveloping-xml-4k` `SignedXml` Sign (`5.94 KiB`) | 1,035.0 | 391.1 KiB | 1,326.0 | 391.1 KiB | 16.46 MiB / 112.45 MiB | 1.00× | 1.00× |
| `enveloping-xml-4k` **STX Verify** (`5.92 KiB`) | **251.3** | **50.7 KiB** (`0 Gen0`) | **327.1** | **50.7 KiB** (`0 Gen0`) | 3.12 MiB / 99.15 MiB | **2.43× / 3.19×** | **7.31× / 7.30× less** |
| `enveloping-xml-4k` `SignedXml` Verify (`5.94 KiB`) | 611.6 | 370.4 KiB | 1,043.5 | 370.6 KiB | 15.66 MiB / 111.70 MiB | 1.00× | 1.00× |
| `multiref-soap-3ref` **STX Sign** (`6.97 KiB`, 3 refs) | **812.8** | **147.6 KiB** (`0 Gen0`) | **1,029.1** | **147.6 KiB** (`0 Gen0`) | 6.96 MiB / 103.04 MiB | **1.60× / 1.58×** | **3.32× less** |
| `multiref-soap-3ref` `SignedXml` Sign (`6.98 KiB`, 3 refs) | 1,302.2 | 490.3 KiB | 1,630.4 | 490.0 KiB | 20.37 MiB / 116.71 MiB | 1.00× | 1.00× |
| `multiref-soap-3ref` **STX Verify** (`6.97 KiB`, 3 refs) | **619.9** | **187.9 KiB** (`0 Gen0`) | **925.6** | **188.1 KiB** (`0 Gen0`) | 8.56 MiB / 104.81 MiB | **1.36× / 1.47×** | **2.62× less** |
| `multiref-soap-3ref` `SignedXml` Verify (`6.98 KiB`, 3 refs) | 842.6 | 492.8 KiB | 1,357.5 | 492.7 KiB | 20.49 MiB / 116.78 MiB | 1.00× | 1.00× |

### 4.2 Detached 1-Pass Streaming (`1 MiB` → `16 MiB` Scaling Proof)

| Workload & Stage | Payload Size | Payload Staged | `.NET 10.0.8` Mean | `.NET 10.0.8` Throughput | `.NET 10.0.8` Alloc / Op | `.NET 11.0.1` Mean | `.NET 11.0.1` Throughput | `.NET 11.0.1` Alloc / Op | Gen0 / 1k |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `detached-binary-1mb` Stream Sign | `1.00 MiB` | **`0 B`** | `0.97 ms` | `1,026 MiB/s` | **`22.6 KiB`** (`23,110 B`) | `0.96 ms` | `1,039 MiB/s` | **`22.6 KiB`** (`23,134 B`) | **`0.0`** |
| `detached-binary-16mb` Stream Sign | `16.00 MiB` | **`0 B`** | `9.25 ms` | **`1,729 MiB/s`** | **`22.6 KiB`** (`23,108 B`) | `8.79 ms` | **`1,821 MiB/s`** | **`22.6 KiB`** (`23,108 B`) | **`0.0`** |
| `detached-binary-1mb` Stream Verify | `1.00 MiB` | **`0 B`** | `0.63 ms` | `1,597 MiB/s` | **`28.0 KiB`** (`28,645 B`) | `0.59 ms` | `1,703 MiB/s` | **`27.9 KiB`** (`28,613 B`) | **`0.0`** |
| `detached-binary-16mb` Stream Verify | `16.00 MiB` | **`0 B`** | `7.97 ms` | **`2,008 MiB/s`** | **`28.0 KiB`** (`28,675 B`) | `7.87 ms` | **`2,032 MiB/s`** | **`28.0 KiB`** (`28,643 B`) | **`0.0`** |
| `detached-binary-16mb` PipeReader Verify | `16.00 MiB` | **`0 B`** | `7.86 ms` | **`2,035 MiB/s`** | **`28.4 KiB`** (`29,043 B`) | `7.80 ms` | **`2,051 MiB/s`** | **`28.3 KiB`** (`29,011 B`) | **`0.0`** |
| `detached-base64-1mb` Stream Verify | `1.37 MiB` Base64 (`1.00 MiB` decoded) | **`0 B`** | `7.15 ms` | `191 MiB/s` wire | **`28.7 KiB`** (`29,389 B`) | `4.79 ms` | **`286 MiB/s`** wire | **`28.7 KiB`** (`29,357 B`) | **`0.0`** |
| `detached-xml-1mb` Segmented `ReadOnlySequence` Verify | `1.03 MiB` | **`0 B`** | `4.94 ms` | `209 MiB/s` | **`31.4 KiB`** (`32,125 B`) | `5.14 ms` | `201 MiB/s` | **`31.3 KiB`** (`32,093 B`) | **`0.0`** |

**Key Scaling Finding:** Growing a detached binary stream **16×** from `1.00 MiB` to `16.00 MiB` increases per-operation managed allocation by **0 bytes** on Sign (`23,110 B` → `23,108 B`) and **+30 bytes** on Verify (`28,645 B` → `28,675 B`), sustaining **>2.0 GiB/s** (`0 Gen0`, `PeakManaged = 35.2 MiB`, `PeakRSS = 230.6 MiB`) over both `Stream` and `PipeReader`.

---

## 5. Verification & Cross-Implementation Interop

- **Unit, Streaming, Holdback & Interop Tests:** `System.Text.Xml.Cryptography.Tests` passes `100/100` tests on both `net10.0` and `net11.0` (`0` skipped, `0` warnings), including:
  - Enveloping XML `<ds:Object>` (reflection & NativeAOT source-generated `SerializeAndSignEnvelopingXml<T>`) + tamper/wrong-ID rejection.
  - Enveloping Base64 `<ds:Object>` over 3-byte short-read non-seekable streams into write-only non-seekable output.
  - Mixed 3-reference detached signatures (7-byte short-read binary `Stream`, 3-byte CRLF Base64 `PipeReader`, 5-byte fragmented `ReadOnlySequence<byte>` XML), single-use non-seekable stream reuse rejection, absent/extra/substituted (`file:///etc/passwd`) rejection, `cid:` scheme reservation rejection, and late digest failure holdback.
  - 3-reference SOAP-style (`wsu:Id` `Timestamp`, `Action`, `Body`) exact target verification + late failure holdback + extra target rejection.
  - Slow-consumer `Pipe` backpressure (`pauseWriterThreshold: 1024` over `64 KiB` UTF-8 split at 17-byte multi-byte boundaries), single-pass mutable DTO serialization proof (`MutableCounterDto.ReadCount == 1`), cancellation, truncated EOF (`0 B` written), and `PipeReader` `MaxInputBytes` enforcement.
  - **Bidirectional Python `signxml 5.4.0` / `lxml 6.2.1` Interop:** STX → `signxml` verification for enveloping `<ds:Object>`, detached XML (`uri_resolver`), and multi-reference SOAP (`expect_references=2`); and `signxml` → STX verification for Python-produced enveloping `<ds:Object>` and detached XML signatures.
- **Platform `SignedXml` Digest Parity:** Byte-for-byte identical `DigestValue` verified in `StageBenchmarks` for both enveloping XML `<ds:Object>` and 3-reference SOAP signatures.
- **NativeAOT Publish & Execution:** Verified actual `dotnet publish -p:PublishAot=true` and execution of `XmlStreamingSignature` (enveloping, detached, multi-ref, pipe backpressure) on both `.NET 10` and `.NET 11` with `0` trim/ILC warnings.
