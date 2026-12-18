# System.Text.Xml.CoreWCF.Security

Optional pre-dispatch SOAP 1.2 security companion package for [CoreWCF](https://github.com/CoreWCF/CoreWCF) targeting `net10.0` and `net11.0`, built on `System.Text.Xml.Cryptography` and `System.Text.Xml.CoreWCF` (with `Microsoft.IdentityModel.Tokens.Saml` and the ASP.NET Core shared framework):

- **IHE XUA SAML 2.0 Assertion Validation (`#687`):** `XuaSamlAssertionValidator` (`SingleVerify` / `DualVerify`) + `UseSystemTextXmlXuaSecurity` middleware supporting **Bearer, Holder-of-Key (HoK), and Sender-Vouches** subject confirmation (`Saml2SubjectConfirmationMethods`, `XuaProofOfPossession`, `HolderOfKeyProofSources`, `SenderVouchesAttestingEntityTrustPolicy`, `AuthenticatedXuaContext.ConfirmationMethod`; `AuthenticatedXuaContext.SoapBodyIsProtected == false`).
- **WS-Security 1.1.1 SOAP 1.2 Message Signatures & Encryption (`#688`):** `WsSecuritySoapProtector` (`SignedOnly` and `SignThenEncrypt` / decrypt-then-verify) + `UseSystemTextXmlWsSecurity` middleware covering `wsu:Timestamp`, `s:Body`, and required WS-Addressing 1.0 routing headers (`a:Action`, `a:To`, `a:MessageID`, `a:RelatesTo`, plus optional `ReplyTo`/`FaultTo`/`From`/reference-parameter/SAML assertion coverage via `WithExtendedHeaderProtection`), with optional combined XUA SAML 2.0 validation and outbound response/fault protection (`AuthenticatedWsSecurityContext.SoapBodyIsProtected == true`).
- **WS-Trust 1.3 & 1.4 Token Issuance (`WsTrustSerializer`):** Bounded, DTD-prohibiting UTF-8 serializer/deserializer for `RequestSecurityToken` (RST), `RequestSecurityTokenResponse` (RSTR), and `RequestSecurityTokenResponseCollection` (RSTRC) across `WsTrustVersion.WsTrust13` and `WsTrustVersion.WsTrust14` (including `wsp:AppliesTo`, `wst:UseKey`, `wst14:ActAs`, `wst:Claims`, and `wst:Lifetime`), plus `ExtractIssuedSaml2AssertionUtf8` preserving exact whitespace so issued SAML 2.0 XMLDSig signatures verify intact.
- **Signed & Encrypted SOAP Attachments — SwA Profile 1.1.1 & MTOM/XOP (`#689`):** `SoapAttachmentProcessor` + `UseSystemTextXmlSoapAttachments` middleware supporting SwA content-only, SwA complete (canonicalized protected MIME headers), and binary-optimized MTOM/XOP (`xop:Include href="cid:..."`) with zero Base64 round-trip on the binary path, out-of-order non-seekable multipart streaming, bounded disk spill, full holdback on late failures, and guaranteed cleanup.
- **Atomic Replay Protection & Privacy-Safe Auditing:** `IXmlReplayCache` / `BoundedMemoryReplayCache` (SHA-256 hashed keys, expiry eviction, fail-closed `503`) and constant SOAP 1.2 faults.

Keeping these features in `System.Text.Xml.CoreWCF.Security` keeps core `System.Text.Xml`, `System.Text.Xml.Cryptography`, and `System.Text.Xml.CoreWCF` completely free of `Microsoft.IdentityModel.*` and ASP.NET Core security middleware coupling. Because it depends on CoreWCF and `Microsoft.IdentityModel.Tokens.Saml`, this package is **not** NativeAOT-compatible (unlike the AOT-compatible `System.Text.Xml.Cryptography` core package).

## Registration Order

Register security middleware **before** `UseServiceModel(...)` so exact wire bytes / multipart streams are verified and decrypted before CoreWCF normalizes the SOAP envelope:

```csharp
app.UseSystemTextXmlSoapAttachments(attachmentOptions); // or UseSystemTextXmlWsSecurity / UseSystemTextXmlXuaSecurity
app.UseServiceModel(services => { /* stock, reflection, or generated contracts */ });
```

## XUA SAML 2.0 Subject Confirmation (Bearer, Holder-of-Key, Sender-Vouches)

`XuaSamlValidationOptions.AllowedSubjectConfirmationMethods` defaults to `Saml2SubjectConfirmationMethods.Bearer`. Opt in explicitly to `HolderOfKey` (verified against `HolderOfKeyProofSources.SoapMessageSignature` and/or `HolderOfKeyProofSources.TlsClientCertificate` via `XuaProofOfPossession`) and/or `SenderVouches` (attesting entity verified via `SenderVouchesAttestingEntityTrustPolicy`):

```csharp
using System.Text.Xml.CoreWCF.Security;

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

## WS-Trust 1.3 & 1.4

```csharp
using System.Text.Xml.CoreWCF;
using System.Text.Xml.CoreWCF.Security;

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

## Performance & Optimization (P28/P29)

P28.6 and P29.7 consolidated replay-cache key hashing (`stackalloc` / pooled `ComputeHashedKey`), WS-Security/XUA header scanning (`Utf8XmlStartTag`, `FragmentMode`), zero-copy attachment prefix/buffer handling (`XmlPrefixedReadStream`, `XmlPooledBufferWriter`), and namespace preservation (`AddInheritedNamespace`). In verified `--stages-only` comparisons (`2020cc54` vs. P28 `65414b54`, Ryzen 9 5900X, SDK `11.0.101`):

- `xua-saml-envelope`: `stx-xua-single-verify` `-38.5%` time / `-35.9%` alloc; `stx-xua-dual-verify` `-53.2%` time / `-35.9%` alloc
- `wssec-688` (`soap12-iti55-signed-only` / `stx-wssec-validate`): `-33.9%` time / `-72.0%` alloc
- `att-689` (`mtom-2doc-2mb-signed-inmem` / `stx-att-validate`): `-36.8%` time / `-66.7%` alloc
- `att-689` (`mtom-2doc-2mb-signed-diskspill`): `stx-att-protect` `-14.2%` time / `-97.9%` alloc; `stx-att-validate` `-17.5%` time / `-71.0%` alloc

## Documentation

- [XML Cryptography & Message Security](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/CRYPTOGRAPHY.md)
- [Performance & Benchmarks](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/PERFORMANCE.md)
- [Security Policy](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/SECURITY.md)
- [Repository](https://github.com/ChaseDRedmon/System.Text.Xml)
