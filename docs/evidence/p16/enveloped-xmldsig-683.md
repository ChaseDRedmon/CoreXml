# P16.3 Enveloped XMLDSig Baseline Comparison & Evidence (#683)

- **Milestone:** P16 (`#680` / `#683`)
- **Pinned Base Commit:** `b6e16c83` (`main`, post-`#681` and `#682`)
- **Host & Runtimes:** Linux (CachyOS, x64, 24 logical CPUs), OpenSSL 4.1.1, SDK `11.0.101`, runtimes `.NET 10.0.8` and `.NET 11.0.1`
- **Adapter Measured:** Temporary quarantined internal `SignedXml` adapter (`System.Security.Cryptography.Xml` `10.0.16` on `net10.0` / `11.0.1` on `net11.0`) behind `XmlEnvelopedSignature`, to be replaced by the native streaming UTF-8 canonicalizer in `#684`
- **Raw Exports (gitignored):** `artifacts/p16-683-enveloped/stages-net{10,11}.csv`
- **Unit Convention:** Binary size units throughout (`1 KiB = 1,024 B`, `1 MiB = 1,048,576 B`).

---

## 1. Allocation & Latency Against `#681` Baseline

| Workload | Wire (B) | Stage | `.NET 10.0.8` p50 | `.NET 11.0.1` p50 | Alloc/op (net11) | Peak Managed / RSS (net11) |
| --- | ---: | --- | ---: | ---: | ---: | ---: |
| `xua-saml-envelope` | 7,055 | `full-reference-double-verify` (`#574`) | 1,301.4 µs | 1,146.8 µs | 491.7 KiB (503,531 B) | 8.52 / 86.6 MiB |
| `xua-saml-envelope` | 7,055 | `stx-enveloped-verify` (`#683`) | 1,245.4 µs | 1,090.1 µs | 462.7 KiB (473,757 B) | 10.32 / 88.5 MiB |
| `clinical-4k` | 6,121 | `platform-xmldoc+signedxml` (`#681`) | 854.4 µs | 790.0 µs | 385.6 KiB (394,831 B) | 15.45 / 95.2 MiB |
| `clinical-4k` | 6,121 | `stx-enveloped-verify` (`#683`) | 1,499.0 µs | 1,341.3 µs | 613.4 KiB (628,086 B) | 24.39 / 104.2 MiB |
| `clinical-4k` | 4,070 | `stx-enveloped-sign` (`#683`) | 1,337.0 µs | 1,215.2 µs | 373.1 KiB (382,100 B) | 14.98 / 94.8 MiB |
| `ns-wide-64ns-48attr` | 26,898 | `platform-xmldoc+signedxml` (`#681`) | 6.64 ms | 9.27 ms | 1.88 MiB (1,968,434 B) | 57.13 / 155.0 MiB |
| `ns-wide-64ns-48attr` | 26,898 | `stx-enveloped-verify` (`#683`) | 14.55 ms | 24.50 ms | 3.29 MiB (3,445,858 B) | 62.77 / 163.8 MiB |
| `ns-wide-64ns-48attr` | 24,866 | `stx-enveloped-sign` (`#683`) | 11.62 ms | 15.92 ms | 2.13 MiB (2,235,611 B) | 56.40 / 160.0 MiB |
| `clinical-64k` | 69,933 | `platform-xmldoc+signedxml` (`#681`) | 13.77 ms | 8.92 ms | 3.72 MiB (3,900,672 B) | 61.03 / 166.2 MiB |
| `clinical-64k` | 69,933 | `stx-enveloped-verify` (`#683`) | 9.57 ms | 10.74 ms | 6.93 MiB (7,264,642 B) | 63.90 / 171.8 MiB |
| `clinical-64k` | 67,581 | `stx-enveloped-sign` (`#683`) | 7.08 ms | 8.04 ms | 4.18 MiB (4,387,961 B) | 58.23 / 172.1 MiB |
| `clinical-1mb` | 1,091,561 | `platform-xmldoc+signedxml` (`#681`) | 43.83 ms | 39.57 ms | 56.84 MiB (59,598,513 B) | 93.83 / 306.4 MiB |
| `clinical-1mb` | 1,091,561 | `stx-enveloped-verify` (`#683`) | 82.36 ms | 74.74 ms | 107.70 MiB (112,931,296 B) | 135.97 / 369.0 MiB |
| `clinical-1mb` | 1,084,390 | `stx-enveloped-sign` (`#683`) | 47.25 ms | 46.90 ms | 64.80 MiB (67,950,496 B) | 190.88 / 340.1 MiB |
| `clinical-16mb` | 17,436,973 | `platform-xmldoc+signedxml` (`#681`) | 892.05 ms | 705.27 ms | 906.90 MiB (950,955,765 B) | 630.49 / 1,097.6 MiB |
| `clinical-16mb` | 17,436,973 | `stx-enveloped-verify` (`#683`) | 1,386.88 ms | 1,411.62 ms | 1,720.33 MiB (1,803,896,981 B) | 595.95 / 1,306.0 MiB |

### Analysis (Why `#684` Is the Next Optimization Target)
- **`stx-enveloped-verify` adds full security enforcement over raw `SignedXml`:** UTF-8 preflight (`XmlSecurityPreflight`), strict XMLDSig structural/transform/parameter checks, caller trust policy evaluation, and an owned canonical `VerifiedXmlSelection` backed by an explicit digest cross-proof (`FixedTimeEquals`).
- **Expected temporary double-C14N cost under `SignedXml`:** Because `SignedXml` does not expose the canonicalized reference bytes it hashes, `#683` runs `XmlDsigExcC14NTransform` once inside `SignedXml.CheckSignature` and a second time to materialize the authenticated bytes into `VerifiedXmlSelection`, accounting for the ~1.9× allocation overhead vs. raw `XmlDocument + SignedXml` (`107.70 MiB` vs `56.84 MiB` at `1.04 MiB`; `1,720.33 MiB` vs `906.90 MiB` at `16.63 MiB`).
- **Immediate `#684` payoff:** Replacing the quarantined `SignedXml` adapter with our native single-pass streaming UTF-8 `Utf8Canonicalizer` → `IncrementalHash` eliminates `System.Xml.XmlDocument`, removes both `XmlDsigExcC14NTransform` passes, removes the `System.Security.Cryptography.Xml` runtime dependency, and restores full NativeAOT compatibility without changing the `#683` public API.

---

## 2. Independent Verification & Interop Coverage

- **Bidirectional SignXML 5.4.0 + lxml 6.2.1 interop (`SignXmlInteropTests`):** Verified `.NET -> SignXML` and `SignXML -> .NET` across two namespace contexts (default namespace with nested prefixed reset; prefixed root with unused namespaces), whole-document (`URI=""`) and identified subtree (`URI="#ID"`) with inherited/shadowed namespaces and untrusted outer siblings, UTF-8 and UTF-16 LE source encodings, empty elements, comments, and whitespace-sensitive text — confirming byte-for-byte canonical UTF-8 equivalence against `lxml` Exclusive C14N 1.0.
- **`#574` XUA receive control (`EnvelopedXmlSignatureTests`):** Verified `tools/XuaVerification/fixtures/{intact,changed,untrusted}.xml` wrapped in SOAP 1.2 + WS-Security envelopes against `trusted.pem`, plus certificate expiration via `TimeProvider`.
- **Consumer & key-custody checks:** Verified reflection and `[XmlSerializable]` source-generated `SerializeAndSign<T>` / `VerifiedXmlSelection.Deserialize<T>` on `.NET 10` and `.NET 11`, borrowed non-exporting `RSA` subclass (zero `Export*` calls), atomic `Sign(Stream, Stream)` failure (0 bytes written on error), and full adversarial negative matrix.
