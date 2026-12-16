# System.Text.Xml.Cryptography

Optional, bounded XML security contracts, enveloped XMLDSig signing/verification, trust policy, resource limits, and verified-content ownership for `System.Text.Xml` on `.NET 10` and `.NET 11`.

## Dependency Boundary

- Core `System.Text.Xml` and `System.Text.Xml.SourceGeneration` have **no dependency** on `System.Text.Xml.Cryptography`, `System.Security.Cryptography.Xml`, `Microsoft.IdentityModel.*`, or `CoreWCF`.
- `System.Text.Xml.Cryptography` temporarily wraps serviced `System.Security.Cryptography.Xml` (`10.0.16` on `.NET 10` / `11.0.1` on `.NET 11`) behind an internal quarantined adapter for `#683`; `#684` replaces it with a native streaming UTF-8 canonicalizer and removes the `System.Security.Cryptography.Xml` runtime dependency.
- SOAP, CoreWCF, SAML, and multipart attachment protocol integrations live in separate optional packages.

## Trust Boundary: What Application Code May Trust

`XmlEnvelopedSignature.Verify` never returns a bare `bool` over a mutable caller DOM. It returns an owned `VerifiedXmlSelection` containing **only the exact authenticated canonical UTF-8 bytes** whose digest was verified:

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

## Supported Forms & Exclusions (`#683`)

- **Supported:**
  - Enveloped XMLDSig 1.1 over whole documents (`URI=""`) and uniquely identified elements (`URI="#ID"`, profile-exact `Id` / `ID` / `wsu:Id` / `xml:id`).
  - `RSA-SHA256` (and `RSA-SHA384`/`RSA-SHA512` when explicitly allowed by profile), `SHA-256`/`384`/`512` reference digests, minimum 2048-bit RSA keys.
  - Exact transform order `[EnvelopedSignature, ExclusiveC14n10WithoutComments]` with optional validated `InclusiveNamespaces PrefixList`.
  - UTF-8 (with/without BOM) and UTF-16 (LE/BE, with/without BOM) wire inputs, reflection and source-generated `SerializeAndSign<T>` / `Deserialize<T>`, borrowed non-exporting RSA handles, and atomic stream signing.
- **Explicitly Excluded (Fail Closed):**
  - SHA-1, RSA < 2048 bits, unreviewed ECDSA suites, external URI references, DTDs/entities, XPath/XSLT/Base64/reordered transforms, duplicate IDs, relocated/multiple signatures, enveloping `ds:Object`, and detached/multi-reference layouts (tracked in `#684`–`#686`).
