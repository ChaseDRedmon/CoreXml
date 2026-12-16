# System.Text.Xml.Cryptography

Optional, bounded, NativeAOT-compatible XML security contracts, streaming UTF-8 canonicalization (`Utf8Canonicalizer`), enveloped XMLDSig signing/verification (`XmlEnvelopedSignature`), trust policy, resource limits, and verified-content ownership for `System.Text.Xml` on `.NET 10` and `.NET 11`.

## Dependency Boundary

- Core `System.Text.Xml` and `System.Text.Xml.SourceGeneration` have **no dependency** on `System.Text.Xml.Cryptography`, `System.Security.Cryptography.Xml`, `Microsoft.IdentityModel.*`, or `CoreWCF`.
- `System.Text.Xml.Cryptography` depends **only** on `System.Text.Xml` and the .NET shared framework cryptography libraries (`RSA`, `ECDsa`, `AesGcm`, `IncrementalHash`, `X509Certificate2`) — **zero `System.Security.Cryptography.Xml`, `CoreWCF`, or `Microsoft.IdentityModel.*` runtime dependencies** and **100% NativeAOT-compatible** on `.NET 10` and `.NET 11`.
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
  - Exclusive XML Canonicalization 1.0 without comments (`http://www.w3.org/2001/10/xml-exc-c14n#`), including `InclusiveNamespaces PrefixList` (`#default` and named prefixes).
  - Exclusive XML Canonicalization 1.0 with comments (`http://www.w3.org/2001/10/xml-exc-c14n#WithComments`).
  - Inclusive Canonical XML 1.0 without comments (`http://www.w3.org/TR/2001/REC-xml-c14n-20010315`), including W3C C14N 1.0 §2.4 `xml:*` subtree attribute inheritance.
- **Supported XMLDSig Forms (`#683` + `#684`):**
  - Enveloped XMLDSig 1.1 over whole documents (`URI=""`) and uniquely identified elements (`URI="#ID"`, profile-exact `Id` / `ID` / `wsu:Id` / `xml:id`).
  - `RSA-SHA256` (and `RSA-SHA384`/`RSA-SHA512` when explicitly allowed by profile), `SHA-256`/`384`/`512` reference digests, minimum 2048-bit RSA keys.
  - Exact transform order `[EnvelopedSignature, ExclusiveC14n10WithoutComments]` with optional validated `InclusiveNamespaces PrefixList`.
  - UTF-8 (with/without BOM) and UTF-16 (LE/BE, with/without BOM) wire inputs, reflection and NativeAOT source-generated `SerializeAndSign<T>` / `Deserialize<T>`, borrowed non-exporting RSA handles, and atomic stream signing.
- **Explicitly Excluded (Fail Closed):**
  - Canonical XML 1.1 (`http://www.w3.org/2006/12/xml-c14n11`, fails closed with `UnsupportedAlgorithm`), historical Draft 1 canonical forms (kept distinct in `tools/XmlConformance/CANONICAL-CORPUS.md`), SHA-1, RSA < 2048 bits, unreviewed ECDSA suites, external URI references, DTDs/entities, XPath/XSLT/Base64/reordered transforms, duplicate IDs, relocated/multiple signatures, enveloping `ds:Object`, and detached/multi-reference layouts (tracked in `#685`–`#686`).
