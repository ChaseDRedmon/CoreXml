# CoreXml.CoreWCF.Security

> **Package Tier:** **Preview Platform / Protocol Companion** (pre-1.0) — opt-in companion built on Core Tier primitives; APIs may evolve more rapidly before 1.0. See [Package Tiers](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/PACKAGES.md#package-tiers).

Optional pre-dispatch SOAP 1.2 security companion package for [CoreWCF](https://github.com/CoreWCF/CoreWCF) targeting `net10.0` and `net11.0`, built on `CoreXml.Cryptography` and `CoreXml.CoreWCF` (with `Microsoft.IdentityModel.Tokens.Saml` and the ASP.NET Core shared framework):

- **IHE XUA SAML 2.0 Assertion Validation:** `XuaSamlAssertionValidator` (`SingleVerify` / `DualVerify`) + `UseCoreXmlXuaSecurity` middleware supporting **Bearer, Holder-of-Key (HoK), and Sender-Vouches** subject confirmation (`Saml2SubjectConfirmationMethods`, `XuaProofOfPossession`, `HolderOfKeyProofSources`, `SenderVouchesAttestingEntityTrustPolicy`, `AuthenticatedXuaContext.ConfirmationMethod`; `AuthenticatedXuaContext.SoapBodyIsProtected == false`).
- **WS-Security 1.1.1 SOAP 1.2 (and opt-in SOAP 1.1 + BSP 1.1) Message Signatures & Encryption:** `WsSecuritySoapProtector` (`SignedOnly` and `SignThenEncrypt` / decrypt-then-verify) + `UseCoreXmlWsSecurity` middleware covering `wsu:Timestamp`, `s:Body`, and required WS-Addressing 1.0 routing headers (`a:Action`, `a:To`, `a:MessageID`, `a:RelatesTo`, plus optional `ReplyTo`/`FaultTo`/`From`/reference-parameter/SAML assertion coverage via `WithExtendedHeaderProtection`), with optional combined XUA SAML 2.0 validation and outbound response/fault protection (`AuthenticatedWsSecurityContext.SoapBodyIsProtected == true`). Existing profiles default strictly to `SoapEnvelopeVersions.Soap12` (rejecting SOAP 1.1 with `CXML_WSSEC_SOAP11_UNSUPPORTED`). Opt-in SOAP 1.1 presets and `WithAllowedSoapVersions` / `WithBsp11Compliance` implement checks from the OASIS WS-I Basic Security Profile 1.1 (Committee Specification approved October 22, 2014).
- **WS-Trust 1.3 & 1.4 Token Issuance (`WsTrustSerializer`):** Bounded, DTD-prohibiting UTF-8 serializer/deserializer for `RequestSecurityToken` (RST), `RequestSecurityTokenResponse` (RSTR), and `RequestSecurityTokenResponseCollection` (RSTRC) across `WsTrustVersion.WsTrust13` and `WsTrustVersion.WsTrust14` (including `wsp:AppliesTo`, `wst:UseKey`, `wst14:ActAs`, `wst:Claims`, and `wst:Lifetime`), plus `ExtractIssuedSaml2AssertionUtf8` preserving exact whitespace so issued SAML 2.0 XMLDSig signatures verify intact.
- **Signed & Encrypted SOAP Attachments — SwA Profile 1.1.1 & MTOM/XOP:** `SoapAttachmentProcessor` + `UseCoreXmlSoapAttachments` middleware supporting SwA content-only, SwA complete (canonicalized protected MIME headers), and binary-optimized MTOM/XOP (`xop:Include href="cid:..."`) with zero Base64 round-trip on the binary path, out-of-order non-seekable multipart streaming, bounded disk spill, full holdback on late failures, and guaranteed cleanup.
- **Atomic Replay Protection & Privacy-Safe Auditing:** `IXmlReplayCache` / `BoundedMemoryReplayCache` (SHA-256 hashed keys, expiry eviction, fail-closed `503`) and constant SOAP 1.2 faults.

Keeping these features in `CoreXml.CoreWCF.Security` keeps core `CoreXml`, `CoreXml.Cryptography`, and `CoreXml.CoreWCF` completely free of `Microsoft.IdentityModel.*` and ASP.NET Core security middleware coupling. Because it depends on CoreWCF and `Microsoft.IdentityModel.Tokens.Saml`, this package is **not** NativeAOT-compatible (unlike the AOT-compatible `CoreXml.Cryptography` core package).

## Registration Order

Register security middleware **before** `UseServiceModel(...)` so exact wire bytes / multipart streams are verified and decrypted before CoreWCF normalizes the SOAP envelope:

```csharp
app.UseCoreXmlSoapAttachments(attachmentOptions); // or UseCoreXmlWsSecurity / UseCoreXmlXuaSecurity
app.UseServiceModel(services => { /* stock, reflection, or generated contracts */ });
```

## XUA SAML 2.0 Subject Confirmation (Bearer, Holder-of-Key, Sender-Vouches)

`XuaSamlValidationOptions.AllowedSubjectConfirmationMethods` defaults to `Saml2SubjectConfirmationMethods.Bearer`. Opt in explicitly to `HolderOfKey` (verified against `HolderOfKeyProofSources.SoapMessageSignature` and/or `HolderOfKeyProofSources.TlsClientCertificate` via `XuaProofOfPossession`) and/or `SenderVouches` (attesting entity verified via `SenderVouchesAttestingEntityTrustPolicy`):

```csharp
using CoreXml.CoreWCF.Security;

var options = new XuaSamlValidationOptions
{
    SignerTrustPolicy = idpTrustPolicy,
    ValidIssuers = ["https://idp.example.org"],
    ValidAudiences = ["https://service.example.org/xds"],
    AllowedSubjectConfirmationMethods =
        Saml2SubjectConfirmationMethods.Bearer |
        Saml2SubjectConfirmationMethods.HolderOfKey |
        Saml2SubjectConfirmationMethods.SenderVouches,
    AllowedHolderOfKeyProofSources =
        HolderOfKeyProofSources.SoapMessageSignature |
        HolderOfKeyProofSources.TlsClientCertificate,
    SenderVouchesAttestingEntityTrustPolicy = gatewayTrustPolicy,
};

var validator = new XuaSamlAssertionValidator(options);
AuthenticatedXuaContext auth = validator.Validate(
    soapEnvelopeUtf8,
    new XuaProofOfPossession { TlsClientCertificate = clientCert });
```

## Opt-In SOAP 1.1 & OASIS WS-I Basic Security Profile 1.1

All default `WsSecuritySoapProfile.Soap12*` presets permit `SoapEnvelopeVersions.Soap12` only and fail closed on SOAP 1.1 with `CXML_WSSEC_SOAP11_UNSUPPORTED`. Legacy SOAP 1.1 services can opt in explicitly via `Soap11SignedBodyAndTimestampV1`, `Soap11SignedAndEncryptedBodyV1`, `Soap11ReplySignedBodyAndTimestampV1`, `Soap11ReplySignedAndEncryptedBodyV1`, or `WithAllowedSoapVersions(SoapEnvelopeVersions.Soap11AndSoap12)` / `WithBsp11Compliance(...)` covering OASIS WS-I Basic Security Profile 1.1 (Committee Specification approved October 22, 2014):

- `TimestampSingleAndUtc` (R3227 single `wsu:Timestamp` per `wsse:Security`; R3203/R3220/R3221/R3224 uppercase UTC `Z` with at most millisecond precision)
- `MustUnderstandNumeric` (R3209 numeric `"1"`/`"0"` literals only; rejects `"true"`/`"false"`)
- `TransformAndC14nAllowlist` (R5404/R5411/R5423 Exclusive C14N 1.0 without comments allowlist)
- `SecurityTokenReferenceValueType` (R3063 non-empty `ValueType` on `wsse:SecurityTokenReference/wsse:Reference` and `wsse:KeyIdentifier`; R5426 `wsse:SecurityTokenReference` inside `xenc:EncryptedKey/ds:KeyInfo` — enabled on signed-only SOAP 1.1 presets and opt-in on `SignThenEncrypt` presets because `XmlEncryption` emits `ds:X509Data`/`ds:KeyName`; note omitting this flag also omits R3063 checks on `ds:Signature/ds:KeyInfo/wsse:SecurityTokenReference`)

When SOAP 1.1 is enabled, `WsSecuritySoapMiddleware` binds `text/xml` requests with the `SOAPAction` HTTP header (unquoting optional `"..."` per SOAP 1.1 §6.1.1), emits privacy-safe SOAP 1.1 `<soap:Fault>` envelopes (including `soap:VersionMismatch` for disallowed SOAP versions), and validates `soap:actor` against `ExpectedSecurityHeaderRole`. Modern cryptographic minimums (RSA-SHA256+, AES-256-GCM, RSA-OAEP-SHA256) remain strictly enforced; SHA-1, MD5, AES-CBC, RSA-PKCS1-v1.5, XPath 1.0/XSLT transforms, `ds:RetrievalMethod`, external fetches, and DTDs remain permanently rejected.

## WS-Trust 1.3 & 1.4

```csharp
using CoreXml.CoreWCF;
using CoreXml.CoreWCF.Security;

byte[] rstUtf8 = WsTrustSerializer.SerializeRst(new WsTrustRequestSecurityToken
{
    Version = WsTrustVersion.WsTrust14,
    RequestType = WsTrustConstants.IssueRequestType,
    TokenType = WsTrustConstants.Saml2TokenType,
    AppliesTo = new WsAddressingEndpointReference("https://service.example.org/xds"),
    KeyType = WsTrustConstants.PublicKeyKeyType,
    UseKeyCertificateDer = clientCert.RawData,
});

// Extract the issued SAML 2.0 assertion from an RSTR or RSTRC without altering signed bytes:
byte[] samlAssertionUtf8 = WsTrustSerializer.ExtractIssuedSaml2AssertionUtf8(rstrOrRstrcUtf8);
```

## Performance & Optimization

Replay-cache key hashing (`StackBufferN<T>` / pooled `ComputeHashedKey`), WS-Security/XUA header scanning (`Utf8XmlStartTag`, `FragmentMode`), zero-copy attachment prefix/buffer handling (`XmlPrefixedReadStream`, `XmlPooledBufferWriter`), and namespace preservation (`AddInheritedNamespace`) run on single-pass primitives. In `0.2.0`, `XuaSamlValidationOptions`, `WsSecuritySoapValidationOptions`, and `SoapAttachmentValidationOptions` add `StripVerifiedSecurityHeader` (default `true`), `OverflowTrackingStream` adds async `WriteAsync` enforcement, timestamp parsing delegates to `XmlScalar.TryParseXsdDateTime` (with BSP 1.1 checks), and the assembly is strong-name signed (`PublicKeyToken=cb1b1974a756f606`) with zero `unsafe` blocks. In verified `--stages-only` comparisons (`2020cc54` vs. baseline `65414b54`, Ryzen 9 5900X, SDK `11.0.101`):

- `xua-saml-envelope`: `stx-xua-single-verify` `-38.5%` time / `-35.9%` alloc; `stx-xua-dual-verify` `-53.2%` time / `-35.9%` alloc
- `wssec-688` (`soap12-iti55-signed-only` / `stx-wssec-validate`): `-33.9%` time / `-72.0%` alloc
- `att-689` (`mtom-2doc-2mb-signed-inmem` / `stx-att-validate`): `-36.8%` time / `-66.7%` alloc
- `att-689` (`mtom-2doc-2mb-signed-diskspill`): `stx-att-protect` `-14.2%` time / `-97.9%` alloc; `stx-att-validate` `-17.5%` time / `-71.0%` alloc

## Documentation

- [XML Cryptography & Message Security](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/CRYPTOGRAPHY.md)
- [Benchmarks Overview](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/BENCHMARKS.md)
- [Security Policy](https://github.com/ChaseDRedmon/CoreXml/blob/main/SECURITY.md)
- [Repository](https://github.com/ChaseDRedmon/CoreXml)
