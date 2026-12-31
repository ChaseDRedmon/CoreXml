# CoreXml.As4

> **Package Tier:** **Preview Platform / Protocol Companion** (pre-1.0) — opt-in companion built on Core Tier primitives; APIs may evolve more rapidly before 1.0. See [Package Tiers](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/PACKAGES.md#package-tiers).

NativeAOT-compatible OASIS ebMS 3.0 Core, AS4 1.0, and EU eDelivery AS4 1.15/2.0 protocol codec, streaming SOAP 1.2 + SwA MIME packaging, bounded GZip compression, WS-Security multi-reference signing, detached attachment encryption, and Non-Repudiation Receipt (NRR) builder for `CoreXml` on `.NET 10` and `.NET 11`.

## Dependency Boundary

- Depends **only** on `CoreXml` (`Utf8XmlReader`, `Utf8XmlWriter`, `XmlMultipartReader`) and `CoreXml.Cryptography` (`XmlStreamingSignature`, `XmlEncryption`, `XmlSignatureProfile`, `XmlEncryptionProfile`).
- Zero `System.Xml.XmlReader`/`XmlWriter`/`XmlDocument`, zero `SignedXml`, zero `CoreWCF`, and zero external NuGet runtime dependencies.
- 100% NativeAOT-compatible (`IsAotCompatible=true`) on `net10.0` and `net11.0`.

## Key Components

- `EbMs3HeaderSerializer`: Strict UTF-8 serializer and parser for `eb:Messaging` (`UserMessage`, `SignalMessage` with `Receipt`/`ebbp:NonRepudiationInformation`, `PullRequest`, and `Error`), rejecting DTDs, comments inside identifier elements, duplicate cardinality-1 elements, and duplicate `cid:` part references.
- `As4SecurityProfile` & `As4PMode`: Immutable processing modes covering `OneWayPush`, `OneWayPull`, `TwoWaySync`, and `TwoWayAsync` MEPs with presets for **eDelivery AS4 1.15** (RSA-SHA256 / RSA-PSS, RSA-OAEP-SHA256, AES-128/256-GCM, Exc-C14N 1.0 without comments) and **eDelivery AS4 2.0** (ECDSA-SHA256/384/512 or RSA-PSS, ECDH-ES+HKDF-SHA256+AES-KW, AES-128/256-GCM, plus fail-closed `Ed25519`/`X25519` wire URI support via opt-in `IXmlCustomSignatureProvider`/`IXmlKeyAgreementProvider`).
- `As4GzipCodec`: RFC 1952 single-member streaming GZip codec enforcing both `MaxUncompressedBytes` and `MaxCompressionRatio` incrementally during inflation while rejecting concatenated multi-member trick payloads, trailing garbage, and bad CRC-32/ISIZE trailers.
- `As4MessageProtector` & `As4MessageValidator`: Enforces **AS4 §3.1** ordering (send: sign uncompressed -> compress -> encrypt; receive: decrypt -> decompress -> verify digest over uncompressed bytes) over streaming non-seekable out-of-order SwA `multipart/related` packages with bounded disk-spill (`InMemoryThresholdBytes`) and strict holdback until all cryptographic, P-Mode, timestamp, and replay checks succeed.
- `As4ReceiptBuilder`: Builds and verifies `eb:SignalMessage/eb:Receipt/ebbp:NonRepudiationInformation` receipts carrying exact verified `ds:Reference` entries, with optional signed SOAP 1.2 signal envelopes.

## Security Posture

Permanent fail-closed bans apply unconditionally: SHA-1, MD5, AES-CBC, RSA-PKCS1-v1.5 key transport, legacy XMLDSig XPath 1.0/XSLT transforms, `ds:RetrievalMethod`, external URI/network fetches, DTDs, duplicate `wsu:Id`s, duplicate `cid:` references, MIME header CRLF injection, unreferenced/missing attachment parts, and algorithm/security downgrades. `0.2.0` adds `As4Limits.MaxCandidateVerificationAttempts`, delegates strict timestamp parsing to `XmlScalar.TryParseXsdDateTime`, hardens SOAP splicing and spill indexing, and ships strong-name signed (`PublicKeyToken=cb1b1974a756f606`).

**BREACH / CRIME guidance:** Compressing payloads before XML Encryption or over TLS introduces length-oracle side-channels when attacker-controlled input is mixed with secrets, credentials, or sensitive ePHI. Disable compression (`CompressionType = null`) for attachments that combine untrusted text with confidential values.

## Documentation

- [Repository](https://github.com/ChaseDRedmon/CoreXml)
- [XML Cryptography & Message Security](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/CRYPTOGRAPHY.md)
- [Security Policy](https://github.com/ChaseDRedmon/CoreXml/blob/main/SECURITY.md)
