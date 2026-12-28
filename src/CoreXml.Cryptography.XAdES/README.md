# CoreXml.Cryptography.XAdES

> **Package Tier:** **Preview Platform / Protocol Companion** (pre-1.0) — opt-in companion built on Core Tier primitives; APIs may evolve more rapidly before 1.0. See [Package Tiers](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/PACKAGES.md#package-tiers).

Offline-first, AOT-compatible ETSI EN 319 132-1 V1.3.1 XAdES Baseline signing and verification for `net10.0` and `net11.0`, built on `CoreXml` (`Utf8XmlReader`, `Utf8XmlWriter`, `CoreXml.Dom.XmlDocument`) and `CoreXml.Cryptography`.

## Capabilities

- **XAdES Baseline levels:** `BaselineB` (B-B), `BaselineT` (B-T), `BaselineLT` (B-LT), and `BaselineLTA` (B-LTA).
- **Packaging modes:** `Enveloped`, `Detached` (single- and multi-resource overloads), and `Enveloping`.
- **Owned XML and ASN.1 engines:** Zero dependency on `System.Xml.XmlReader`, `System.Xml.XmlWriter`, `System.Xml.XmlDocument`, `System.Security.Cryptography.Xml.SignedXml`, or external crypto/HTTP libraries. RFC 3161 timestamps, RFC 5035 `IssuerSerial`, X.509 CRLs, and RFC 6960 OCSP responses are parsed and validated using BCL `System.Formats.Asn1`.
- **Modern algorithms:** RSA-SHA256/384/512, RSASSA-PSS-SHA256/384/512, and ECDSA-SHA256/384/512 (NIST P-256/P-384/P-521) with Canonical XML 1.1 (`http://www.w3.org/2006/12/xml-c14n11`) by default.
- **Security hardening:**
  - Mandatory `xades:SigningCertificateV2` (`CertDigest` + DER `IssuerSerialV2`); legacy `xades:SigningCertificate` is rejected fail-closed.
  - Strict XSW binding: `ds:Reference Type="http://uri.etsi.org/01903#SignedProperties"` must resolve uniquely inside the signing `ds:Signature`'s own `ds:Object`/`xades:QualifyingProperties Target="#sigId"`, and duplicate ID attributes anywhere in the document are rejected.
  - Permanent rejection of SHA-1, MD5, weak RSA keys (< 2048 bits), XPath 1.0/XSLT transforms, `ds:RetrievalMethod`, external URI/network fetches, and DTDs.
  - Zero outbound HTTP/AIA/CRL/OCSP/TSA network calls during verification.
  - **0.2.0 additions:** `XadesLimits.MaxCandidateVerificationAttempts`, `XadesLimits.MaxUnsignedProperties`, `XadesVerificationResult.VerifiedTargetXmlUtf8`, strict `XmlScalar.TryParseXsdDateTime` timestamp validation, allocation-free `XadesXmlHelpers.SpliceBeforeRootClose`, and strong-name signing (`PublicKeyToken=cb1b1974a756f606`).

## Offline-First Extensibility

- Implement `IXadesTimestampClient` to supply RFC 3161 CMS `ContentInfo`/`SignedData`/`TSTInfo` DER tokens during `B-T`, `B-LT`, and `B-LTA` signing.
- Implement `IXadesRevocationProvider` to supply offline DER certificates, CRLs, and OCSP responses during `B-LT` and `B-LTA` signing.
- Supply `IXmlSignerTrustPolicy` and/or `IXadesTimestampTrustValidator` to verify TSA certificates during verification.
- `XadesTimestampCodec` provides deterministic DER encoding and strict validation of RFC 3161 timestamp tokens via `System.Formats.Asn1`.

## Companion Containers

- `CoreXml.Packaging.Asic` builds ETSI EN 319 162-1 `ASiC-S` and `ASiC-E` signed containers over this package and `CoreXml.Packaging.Zip`.

## Standards References

- [ETSI EN 319 132-1](https://www.etsi.org/standards) (XAdES digital signatures)
- [W3C Canonical XML 1.1](https://www.w3.org/TR/xml-c14n11/)
- [RFC 3161](https://www.rfc-editor.org/rfc/rfc3161) (Internet X.509 PKI Time-Stamp Protocol)
- [RFC 6960](https://www.rfc-editor.org/rfc/rfc6960) (OCSP)
