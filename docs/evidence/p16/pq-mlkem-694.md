# P16.14 Investigation & Decision: ML-KEM Recipient Key Establishment for Authenticated XML Encryption (`#694`)

- **Milestone / Issue:** P16 (`#680` / `#694`)
- **Normative Primitives & Draft Pin:**
  - **FIPS 203** (`ML-KEM-512`, `ML-KEM-768`, `ML-KEM-1024`), **NIST SP 800-227**, **RFC 9935** (PKIX ML-KEM X.509 encoding)
  - **W3C XML Encryption 1.1** (`http://www.w3.org/2009/xmlenc11#aes256-gcm`)
  - **IETF Individual Internet-Draft `draft-eastlake-rfc9231bis-xmlsec-uris-11`** §§3.6.9 & 3.8.1 (published 2026-11-19; still an individual Internet-Draft)
- **Independent Peer:** Python `3.13.14` (`cryptography 51.0.1` `MLKEM768` / `MLKEM1024` + `HKDF-SHA256` + `AESGCM` + `lxml 6.2.1`) alongside `.NET 10.0.8` & `.NET 11.0.1` (`System.Security.Cryptography.MLKem` + `HKDF` + `AesGcm`). *(Note: Python `cryptography 51.0.1` does NOT expose `MLKEM512`; both `.NET` on Linux and Python `cryptography` may share OpenSSL `4.1.1` code.)*
- **Decision:** **DEFER / RESEARCH-ONLY** — keep all draft ML-KEM XML Encryption mappings **disabled and excluded from shipping defaults** until the IETF/W3C XML Encryption KEM + KDF + AAD wire binding is finalized and implemented by at least one independent XML security peer.

---

## 1. Standards Gap & Parameter-Complete Research Wire Diagram

### What Is Standardized vs. What Remains Unstandardized
- **Standardized:** FIPS 203 ML-KEM encapsulation/decapsulation (`32 B` shared secret), RFC 9935 X.509 public-key encoding, W3C XML Encryption 1.1 AES-256-GCM (`IV[12] || CT || TAG[16]`), and RFC 5869 HKDF-SHA256.
- **Unstandardized (blocking shipping interop):** `draft-eastlake-rfc9231bis-xmlsec-uris-11` §3.6.9 proposes ML-KEM URIs and placing Base64 KEM ciphertext in `<xenc:CipherData>` and §3.8.1 defines HKDF URIs, **but no finalized W3C/IETF XML Encryption profile yet specifies the exact normative XML schema binding** for:
  1. Direct CEK derivation (`ML-KEM -> HKDF -> AES-256-GCM CEK`, single recipient) vs. KEK key wrapping (`ML-KEM -> HKDF -> AES-256-KW(CEK)`, required for multi-recipient documents),
  2. Exact canonical HKDF `info` / domain-separation string and XML serialization of HKDF `salt`,
  3. Whether surrounding `<xenc:EncryptedData>` / `<xenc:EncryptedKey>` metadata is bound via AES-GCM AAD vs. external XMLDSig (`SignThenEncrypt`).

### Research Probe Wire Diagram (Explicitly Non-Normative, Disabled in Production)
For reproducible bidirectional testing in `PostQuantumEvaluationTests` (single recipient, direct CEK derivation; **not** a shipping wire contract):

```xml
<xenc:EncryptedData xmlns:xenc="http://www.w3.org/2001/04/xmlenc#"
                    xmlns:ds="http://www.w3.org/2000/09/xmldsig#"
                    Type="http://www.w3.org/2001/04/xmlenc#Element">
  <xenc:EncryptionMethod Algorithm="http://www.w3.org/2009/xmlenc11#aes256-gcm"/>
  <ds:KeyInfo>
    <xenc:EncryptedKey>
      <!-- Draft -11 URI: #ml-kem-512 | #ml-kem-768 | #ml-kem-1024 -->
      <xenc:EncryptionMethod Algorithm="http://www.w3.org/2026/08/xmlenc-more#ml-kem-768"/>
      <ds:KeyInfo><ds:KeyName>pq-recipient-v1</ds:KeyName></ds:KeyInfo>
      <xenc:EncryptionProperties>
        <!-- 32-byte CSPRNG HKDF-SHA256 salt (Base64) -->
        <xenc:EncryptionProperty Id="hkdf-salt">BASE64(32B_SALT)</xenc:EncryptionProperty>
      </xenc:EncryptionProperties>
      <xenc:CipherData>
        <!-- FIPS 203 KEM ciphertext: 768 B (512) | 1,088 B (768) | 1,568 B (1024) -->
        <xenc:CipherValue>BASE64(KEM_CT)</xenc:CipherValue>
      </xenc:CipherData>
    </xenc:EncryptedKey>
  </ds:KeyInfo>
  <xenc:CipherData>
    <!-- AES-256-GCM: 12B fresh CSPRNG nonce || ciphertext || 16B tag
         CEK = HKDF-SHA256(IKM=shared_secret[32], salt=32B_SALT, info=DOMAIN_BINDING, L=32)
         AAD = DOMAIN_BINDING = "stx-pq-xmlenc-research-v0|" + kemUri + "|" + contentAlgUri + "|" + recipientKeyId -->
    <xenc:CipherValue>BASE64(IV[12] || CT || TAG[16])</xenc:CipherValue>
  </xenc:CipherData>
</xenc:EncryptedData>
```

- **Multi-Recipient Note:** Direct CEK derivation works for **one recipient only**; multi-recipient XML Encryption MUST use KEM → HKDF → `AES-256-KW` (`http://www.w3.org/2001/04/xmlenc#kw-aes256`) wrapping a single shared 32-byte CEK.
- **Sender Authentication Note:** ML-KEM provides confidentiality and recipient key establishment only — **never sender authentication**. Sender authenticity still requires `SignThenEncrypt` (`#688`).
- **Hybrid Separation:** Pure ML-KEM is evaluated strictly separately from `.NET 11` experimental `CompositeMLKem` / `Hpke`.

---

## 2. Parameter Set Evaluation, Key Custody & Interop Coverage

| Parameter Set | NIST Level | PubKey / SPKI (B) | KEM CT / Base64 | `.NET 10.0.8` & `11.0.1` | Python `cryptography 51.0.1` | Recommendation |
| --- | --- | ---: | ---: | --- | --- | --- |
| **ML-KEM-512** | Level 1 (AES-128 eq.) | `800 / 822` | `768 B / 1,024` | Supported (local `.NET` verified) | **Not exposed** | Avoid for cross-stack pilots (limited peer support) |
| **ML-KEM-768** | Level 3 (AES-192 eq.) | `1,184 / 1,206` | `1,088 B / 1,452` | Supported + X.509 (`4,678 B` DER) | **Supported (bidirectional verified)** | **Primary pilot candidate** (best security/size/interop balance) |
| **ML-KEM-1024** | Level 5 (AES-256 eq.) | `1,568 / 1,590` | `1,568 B / 2,092` | Supported | **Supported (bidirectional verified)** | High-assurance long-retention archives (CNSA 2.0) |

- **Recipient Certificate & Custody:** RFC 9935 ML-KEM-768 X.509 certificates signed by an ML-DSA-65 CA build and validate cleanly via `X509Chain` and `cert.GetMLKemPublicKey()` on both `.NET 10.0.8` and `.NET 11.0.1` (requiring `KeyEncipherment` key usage). Key rollover and archived-record recovery require versioned `KeyName`/SKI lookup in a multi-key resolver ring (`IXmlDecryptionKeyResolver` pattern from `#686`).

---

## 3. Security Properties & Negative Matrix Verified (`PostQuantumEvaluationTests`)

Every intermediate `sharedSecret`, derived `cek`, and failed `plaintext` buffer is wiped with `CryptographicOperations.ZeroMemory` in `finally` blocks:

| Adversarial Case | Observed Behavior | Plaintext / Mutation Leak |
| --- | --- | --- |
| **1-bit flip in KEM ciphertext** | FIPS 203 implicit rejection yields pseudorandom 32-byte secret without throwing in `MLKem.Decapsulate`; `AesGcm.Decrypt` fails with uniform `XmlSecurityFailureKind.AuthenticationFailed` | **Zero** (plaintext buffer zeroed; sentinel absent from exception) |
| **Malformed KEM ciphertext length** | Rejected before `Decapsulate` with identical `XmlSecurityFailureKind.AuthenticationFailed` | **Zero** |
| **Substituted recipient private key** | Implicit rejection → uniform `XmlSecurityFailureKind.AuthenticationFailed` | **Zero** |
| **Wrong HKDF `info` / derivation context (`keyId`)** | Wrong derived CEK + AAD mismatch → uniform `XmlSecurityFailureKind.AuthenticationFailed` | **Zero** |
| **Flipped AES-256-GCM authentication tag** | Rejected with uniform `XmlSecurityFailureKind.AuthenticationFailed` | **Zero** |
| **Algorithm downgrade (RSA-OAEP URI under PQ policy)** | Fails closed with `XmlSecurityFailureKind.UnsupportedAlgorithm` | **Zero** |
| **Missing encryption (plaintext downgrade)** | Fails closed with `XmlSecurityFailureKind.ProfileMismatch` | **Zero** |

---

## 4. Performance & Message-Size Comparison vs. Classical `#686` (`RSA-2048 OAEP-SHA256 + AES-256-GCM`)

| Metric (`.NET 11.0.1`, `4 KiB` clinical XML) | Classical `#686` (`RSA-2048 OAEP-SHA256`) | Research `ML-KEM-768 + HKDF + AES-256-GCM` | Delta |
| --- | ---: | ---: | --- |
| **Key Encap / Wrap p50 & Alloc** | `16.5 µs` / `280 B` | **`15.9 µs` / `0 B`** | Equivalent latency, `0 B` alloc |
| **Key Decap / Unwrap p50 & Alloc** | `459.9 µs` / `0 B` | **`24.3 µs` / `0 B`** | **18.9× faster unwrap** (cuts `#686` 4 KiB decrypt bottleneck by `~435 µs`!) |
| **Content AES-256-GCM (4 KiB)** | `~3.0 µs` / `~104 B` | `~3.0 µs` / `~104 B` | Identical |
| **Key Establishment Wire Value (Base64)** | `344 B` | `1,452 B` (+ `44 B` salt) | **`+1,152 B`** (`~+1.1 KiB` on a `7.5 KiB` encrypted element = `+15%`) |

**Key Performance Takeaway:** Unlike ML-DSA (which adds `~4–11 KiB` and slows verification `~8.5×`), **ML-KEM-768 is actually ~19× faster than RSA-2048 OAEP-SHA256 on decryption** (`24.3 µs` vs `459.9 µs`, `0 B` alloc) with only `~1.1 KiB` of wire overhead — making it an outstanding candidate for encrypted clinical XML archives as soon as a standardized XML Encryption KEM+KDF profile is finalized.

---

## 5. Decision: **DEFER / RESEARCH-ONLY**

- **Blocking Gaps:**
  1. No finalized W3C/IETF XML Encryption wire specification binds ML-KEM ciphertext, HKDF parameters (`salt`/`info`), direct-vs-KW mode, and AAD metadata.
  2. No independent XML Encryption library (`Apache Santuario`, `xmlsec`) ships an interoperable ML-KEM profile yet.
  3. Draft ML-KEM mappings remain **disabled by default** in `System.Text.Xml.Cryptography`.
