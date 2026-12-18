# System.Text.Xml.Cryptography

Optional, bounded, NativeAOT-compatible XML security contracts, streaming UTF-8 canonicalization (`Utf8Canonicalizer`), enveloped XMLDSig signing/verification (`XmlEnvelopedSignature`), bounded streaming/enveloping/detached/multi-reference XMLDSig (`XmlStreamingSignature`), authenticated XML Encryption 1.1 (`XmlEncryption`), trust policy, resource limits, and verified-content ownership for `System.Text.Xml` on `.NET 10` and `.NET 11`.

## Dependency Boundary

- Core `System.Text.Xml` and `System.Text.Xml.SourceGeneration` have **no dependency** on `System.Text.Xml.Cryptography`, `System.Security.Cryptography.Xml`, `Microsoft.IdentityModel.*`, or `CoreWCF`.
- `System.Text.Xml.Cryptography` depends on `System.Text.Xml`, `System.Text.Xml.XPath`, and the .NET shared framework cryptography libraries (`RSA`, `ECDsa`, `AesGcm`, `IncrementalHash`, `X509Certificate2`) — **zero `System.Security.Cryptography.Xml`, `CoreWCF`, or `Microsoft.IdentityModel.*` runtime dependencies** and **100% NativeAOT-compatible** (`IsAotCompatible=true`) on `net10.0` and `net11.0`.
- SOAP, CoreWCF, SAML, and multipart attachment protocol integrations live in separate optional packages.

## Trust Boundary: What Application Code May Trust

`XmlEnvelopedSignature.Verify` never returns a bare `bool` over a mutable caller DOM. It returns an owned `VerifiedXmlSelection` containing **only the exact authenticated canonical UTF-8 bytes** whose digest was verified in a single streaming pass:

```csharp
var selector = XmlTargetSelector.ForIdentifiedElement(
    new XmlExpandedName("Order", "urn:example:orders"),
    XmlIdAttributeRule.Id,
    expectedAncestorPath: [new XmlExpandedName("Envelope", "urn:example:envelope")]);

using VerifiedXmlSelection verified = XmlEnvelopedSignature.Verify(
    wireXmlBytes,
    selector,
    new PinnedCertificateTrustPolicy([trustedSignerCert], requireDigitalSignatureKeyUsage: true));

// SAFE: Only the authenticated <Order> element is visible here; outer untrusted siblings
// (e.g., unsigned <Envelope>/<Body> elements) and unauthenticated comments are never exposed.
OrderDto? order = verified.Deserialize<OrderDto>(OrderXmlContext.Default);
string signerThumbprint = verified.Signer.ThumbprintSha256;
```

- **Trusted:** `verified.Deserialize<T>(...)`, `verified.OpenVerifiedDocument()`, `verified.ToUtf8Bytes()`, `verified.TargetName`, `verified.TargetId`, `verified.Signer`.
- **Untrusted / Excluded:** Everything outside the selected target element (`verified.UnsignedMetadataScope`), XML comments (stripped by Exclusive C14N without comments), and raw message `<ds:KeyInfo>` hints.

## Streaming UTF-8 Canonicalization (`#684` / `#305`)

```csharp
// Stream canonical UTF-8 directly into IncrementalHash with O(depth + width) memory (zero complete canonical buffer):
byte[] digest = Utf8Canonicalizer.ComputeDigest(
    utf8Sequence,
    XmlDigestAlgorithm.Sha256,
    new XmlCanonicalizationOptions
    {
        Algorithm = XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
        InclusiveNamespacePrefixes = ["ext"],
        TargetSelector = selector,
        ExcludeEnvelopedSignature = true,
    });
```

- **Supported Canonicalization Profiles:**
  - Exclusive XML Canonicalization 1.0 without comments (`XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments`, `http://www.w3.org/2001/10/xml-exc-c14n#`), including `InclusiveNamespaces PrefixList` (`#default` and named prefixes).
  - Exclusive XML Canonicalization 1.0 with comments (`XmlCanonicalizationAlgorithm.ExclusiveC14n10WithComments`, `http://www.w3.org/2001/10/xml-exc-c14n#WithComments`).
  - Inclusive Canonical XML 1.0 without comments (`XmlCanonicalizationAlgorithm.InclusiveC14n10WithoutComments`, `http://www.w3.org/TR/2001/REC-xml-c14n-20010315`), including W3C C14N 1.0 §2.4 `xml:*` subtree attribute inheritance.
  - Inclusive Canonical XML 1.1 without comments (`XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments`, `http://www.w3.org/2006/12/xml-c14n11`) and with comments (`XmlCanonicalizationAlgorithm.InclusiveC14n11WithComments`, `http://www.w3.org/2006/12/xml-c14n11#WithComments`), including `xml:base` path normalization and opt-in enveloped signing via `XmlSignatureProfile.EnvelopedRsaSha256C14n11V1`.
- **Supported XMLDSig Transforms (`XmlTransformAlgorithm`):**
  - Enveloped signature, Exclusive C14N 1.0 (with/without comments), Inclusive C14N 1.0 (without comments), Inclusive C14N 1.1 (with/without comments), Base64 (`http://www.w3.org/2000/09/xmldsig#base64`), and **W3C XML-Signature XPath Filter 2.0** (`XmlTransformAlgorithm.XPathFilter2`, `http://www.w3.org/2002/06/xmldsig-filter2`) via `XmlDsigXPathFilter2Transform` (`XmlDsigXPathFilter`, `XmlDsigXPathFilterOperation.Intersect` / `Subtract` / `Union`):
    ```csharp
    XmlDsigXPathFilter[] filters =
    [
        new XmlDsigXPathFilter(XmlDsigXPathFilterOperation.Intersect, "//Order"),
        new XmlDsigXPathFilter(XmlDsigXPathFilterOperation.Subtract, "//Order/InternalNote"),
    ];
    byte[] filteredDigest = XmlDsigXPathFilter2Transform.ComputeDigest(utf8Xml, XmlDigestAlgorithm.Sha256, filters);
    ```
- **Supported XMLDSig Forms (`#683`, `#684`, `#685`):**
  - Enveloped XMLDSig 1.1 over whole documents (`URI=""`) and uniquely identified elements (`URI="#ID"`, profile-exact `Id` / `ID` / `wsu:Id` / `xml:id`), synchronous (`XmlEnvelopedSignature`) and bounded `Stream`/`PipeReader`/`PipeWriter` (`XmlStreamingSignature`).
  - Enveloping XMLDSig `<ds:Object Id="...">` for both Exclusive C14N XML payloads (`XmlEnvelopingObjectKind.CanonicalizedXml`, including reflection and NativeAOT source-generated `SerializeAndSignEnvelopingXml<T>`) and Base64 binary payloads (`XmlEnvelopingObjectKind.Base64Binary`, hashing decoded octets via `http://www.w3.org/2000/09/xmldsig#base64`).
  - Caller-bound detached XMLDSig (`XmlDetachedResource`: `FromBinary`, `FromBase64`, `FromXml`) over `ReadOnlyMemory<byte>`, segmented `ReadOnlySequence<byte>`, `Stream`, and `PipeReader` with **1-pass O(1)-memory streaming hashing** for binary/Base64/segmented XML and zero file/network/URI resolution.
  - Bounded multi-reference verification (`XmlStreamingSignature.SignMultiReferenceAsync` / `VerifyMultiReferenceAsync`) against an exact expected reference set (`XmlExpectedReference`), returning an owned `VerifiedXmlSignatureBundle` only after `ds:SignedInfo` and **every** reference digest pass (strict holdback; zero exposure on late failure; absent/repeated/substituted/extra targets rejected fail-closed).
  - `RSA-SHA256` (and `RSA-SHA384`/`RSA-SHA512` when explicitly allowed by profile), `SHA-256`/`384`/`512` reference digests, minimum 2048-bit RSA keys.
  - UTF-8 (with/without BOM) and UTF-16 (LE/BE, with/without BOM) wire inputs, reflection and NativeAOT source-generated `SerializeAndSign<T>` / `Deserialize<T>`, borrowed non-exporting RSA handles, and atomic stream/pipe output with backpressure.
- **Supported XML Encryption 1.1 Forms (`#686`):**
  - Authenticated content encryption (`AesGcm`, 96-bit IV + ciphertext + 128-bit tag in XML Encryption 1.1 §5.2.4 wire order) using `http://www.w3.org/2009/xmlenc11#aes256-gcm` (and profile-opted `aes128-gcm`) with fresh CEK & IV per operation.
  - Explicit RSA-OAEP 1.1 key transport (`http://www.w3.org/2009/xmlenc11#rsa-oaep` with required `http://www.w3.org/2001/04/xmlenc#sha256` and `http://www.w3.org/2009/xmlenc11#mgf1sha256`), borrowed recipient keys, and local-only key rotation (`StaticRsaDecryptionKeyResolver.FromKeyRing`).
  - Element replacement (`#Element`, including full root elements with inherited ancestor namespace capture), content replacement (`#Content`, including elements, text, mixed content, and self-closing elements), reflection & NativeAOT source-generated `SerializeAndEncrypt<T>`, UTF-8/UTF-16 inputs, and bounded atomic `Stream`/`PipeReader`/`PipeWriter` async overloads.
  - Authenticates AES-GCM before parsing or exposing plaintext, validates decrypted XML under full `XmlSecurityLimits` before returning `DecryptedXmlResult`, clears temporary keys/plaintext via `CryptographicOperations.ZeroMemory`, collapses all cryptographic failures to uniform `AuthenticationFailed` (`STX_SEC_DECRYPTION_FAILED`), and never implies sender identity or surrounding-XML authentication.
  - Opt-in caller-bound detached binary AEAD (`<xenc:CipherReference>`) via `XmlEncryptionProfile.DetachedAes256GcmRsaOaepSha256V1`, `XmlEncryption.EncryptDetachedBinary`, `XmlEncryption.ParseDetachedEncryptedDataDescriptors`, and `XmlEncryption.DecryptDetachedBinary` — produces/consumes owned, disposable `DetachedEncryptedBinaryResult` and `DetachedDecryptedBinaryResult` buffers with zero automatic URI/file/network resolution:
    ```csharp
    var encOptions = new XmlEncryptionOptions { Profile = XmlEncryptionProfile.DetachedAes256GcmRsaOaepSha256V1 };
    using DetachedEncryptedBinaryResult encrypted = XmlEncryption.EncryptDetachedBinary(
        attachmentBytes, "cid:doc-1@example.org", "http://www.w3.org/2001/04/xmlenc#Content", recipient, encOptions);

    var decOptions = new XmlDecryptionOptions { Profile = XmlEncryptionProfile.DetachedAes256GcmRsaOaepSha256V1 };
    IReadOnlyList<DetachedEncryptedDataDescriptor> descriptors =
        XmlEncryption.ParseDetachedEncryptedDataDescriptors(encrypted.EncryptedDataXmlUtf8.Span, options: decOptions);
    using DetachedDecryptedBinaryResult decrypted =
        XmlEncryption.DecryptDetachedBinary(encrypted.CipherPayload.Span, descriptors[0], keyResolver, decOptions);
    ```
- **Bounded `<ds:KeyInfo>` Matching (`XmlKeyInfoMatcher`):**
  - `XmlKeyInfoMatcher.ParseKeyInfo` parses `<ds:X509Certificate>`, `<ds:X509SKI>`, `<ds:RSAKeyValue>`, and `<dsig11:ECKeyValue>` into an immutable `XmlParsedKeyInfo` (rejecting `<ds:RetrievalMethod>` and conflicting key bindings fail-closed), and `MatchesCertificate` / `MatchesSigner` perform constant-time comparisons in `XmlKeyInfoMatchMode.PublicKey` (SPKI/SKI) or `XmlKeyInfoMatchMode.CertificateThumbprint` mode.
- **Value Equality & Single-Pass Optimization (P28/P29):**
  - `XmlEncryptedKeyHint` and `XmlResolvedDecryptionKey` implement `IEquatable<T>` (`==` / `!=`).
  - P29.6 collapsed multi-pass `XmlSecurityPreflight`, `Utf8Canonicalizer`, `XmlEnvelopedSignature`, `XmlStreamingSignature`, and `XmlEncryption` scans onto `Utf8XmlStartTag`, `XmlPrefixedReadStream`, `XmlPooledBufferWriter`, `FragmentMode`, and `AddInheritedNamespace` primitives. In verified `--stages-only` runs (`2020cc54` vs. P28 `65414b54`, Ryzen 9 5900X, SDK `11.0.101`): `xua-saml-envelope` `stx-enveloped-verify` dropped `-50.3%` time / `-72.4%` alloc, `clinical-4k` `stx-enveloped-verify` dropped `-54.0%` time / `-75.4%` alloc, `clinical-64k` `stx-utf8-preflight` dropped `-82.4%` time (`-51.4%` alloc) and `stx-exc-c14n-sha256` dropped `-66.3%` time (`-90.7%` alloc), and `xmlenc-element-1mb` `stx-xmlenc11-encrypt` dropped `-46.1%` time (`-69.5%` alloc).
- **Explicitly Excluded (Fail Closed):**
  - Historical Draft 1 canonical forms (kept distinct in `tools/XmlConformance/CANONICAL-CORPUS.md`), SHA-1, RSA < 2048 bits, unreviewed ECDSA suites, unauthenticated AES-CBC (`#aes256-cbc`), RSA v1.5 (`#rsa-1_5`), RSA-OAEP 1.0 SHA-1 (`#rsa-oaep-mgf1p`), explicit `<xenc:OAEPparams>`, automatic/external `<xenc:CipherReference>` dereferencing (detached `<xenc:CipherReference>` requires explicit caller-bound bytes via `DetachedAes256GcmRsaOaepSha256V1`, preventing CVE-2026-50527), `<ds:RetrievalMethod>`, recursive `<xenc:EncryptedKey>`, file/network/general URI resolution, DTDs/entities, legacy XMLDSig XPath 1.0 transform (`http://www.w3.org/TR/1999/REC-xpath-19991116`), XSLT, reordered transforms, duplicate IDs, and relocated/multiple signatures.

## Documentation

- [XML Cryptography & Message Security](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/CRYPTOGRAPHY.md)
- [Performance & Benchmarks](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/PERFORMANCE.md)
- [Security Policy](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/SECURITY.md)
- [Repository](https://github.com/ChaseDRedmon/System.Text.Xml)
