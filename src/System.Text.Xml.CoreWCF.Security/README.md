# System.Text.Xml.CoreWCF.Security

Optional pre-dispatch SOAP 1.2 / CoreWCF security middleware and protocol validators built on `System.Text.Xml.Cryptography` and `Microsoft.IdentityModel.Tokens.Saml`, keeping core `System.Text.Xml` and `System.Text.Xml.Cryptography` completely free of CoreWCF, ASP.NET Core, and IdentityModel dependencies.

## Supported Profiles

### 1. IHE XUA SAML 2.0 Bearer Assertion Validation (`#687`)
- **Intercept Boundary:** Opt-in ASP.NET Core middleware (`UseSystemTextXmlXuaSecurity`) registered **before** `UseServiceModel(...)`. CoreWCF `1.9.2` re-parses the SOAP envelope into a normalized `Message` before `IDispatchMessageInspector.AfterReceiveRequest`, which strips original XML whitespace and namespace context needed for XMLDSig C14N; intercepting at the ASP.NET Core HTTP boundary preserves exact wire bytes and rejects unauthenticated requests with a SOAP 1.2 Fault before CoreWCF dispatch executes.
- **Cryptographic + Token Validation:**
  - Enforces SOAP 1.2 (`http://www.w3.org/2003/05/soap-envelope`), single `<s:Header>`, single `<s:Body>`, single `<wsse:Security s:mustUnderstand="1">` with no disallowed `s:role`, and single direct `<saml:Assertion Version="2.0" ID="...">`.
  - Verifies the enveloped XMLDSig signature natively in UTF-8 via `XmlEnvelopedSignature.Verify` (`Saml2EnvelopedRsaSha256V1`, pinned/configured `IXmlSignerTrustPolicy`), then validates SAML 2.0 token policy (Issuer, strict Audience, NotBefore/NotOnOrAfter/ClockSkew, `urn:oasis:names:tc:SAML:2.0:cm:bearer` SubjectConfirmation, optional Recipient/InResponseTo) using `Microsoft.IdentityModel.Tokens.Saml.Saml2SecurityTokenHandler` over **only** the verified assertion bytes.
  - Supports both `SingleVerify` (default: native UTF-8 `XmlEnvelopedSignature` crypto verify + `Saml2SecurityTokenHandler` policy/claim validation) and `DualVerify` (adds secondary `Saml2SecurityTokenHandler` XMLDSig check).
- **Replay Prevention:** Atomic, bounded, expiry-aware `IXmlReplayCache` (`BoundedMemoryReplayCache`) failing closed when the replay cache is saturated or unavailable.
- **Trust & Scope Boundary:**
  - A signed IHE XUA SAML 2.0 assertion authenticates the asserted identity **only**; it does **not** protect the SOAP `<s:Body>` or WS-Addressing routing headers (covered separately by WS-Security message protection in `#688`).
  - Access control decisions, partner onboarding, certificate lifecycle management, and TLS transport enforcement remain the responsibility of the host endpoint.
  - Audit callbacks (`SoapSecurityAuditEvent`) and SOAP 1.2 faults never log raw tokens, signatures, claims, or patient data.
