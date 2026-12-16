# System.Text.Xml.CoreWCF.Security

Optional pre-dispatch SOAP 1.2 security companion package for [CoreWCF](https://github.com/CoreWCF/CoreWCF) built on `System.Text.Xml.Cryptography`:

- **IHE XUA SAML 2.0 Bearer Assertion Validation (`#687`):** `XuaSamlAssertionValidator` (`SingleVerify` / `DualVerify`) + `UseSystemTextXmlXuaSecurity` middleware (`AuthenticatedXuaContext.SoapBodyIsProtected == false`).
- **WS-Security 1.1.1 SOAP 1.2 Message Signatures & Encryption (`#688`):** `WsSecuritySoapProtector` (`SignedOnly` and `SignThenEncrypt` / decrypt-then-verify) + `UseSystemTextXmlWsSecurity` middleware covering `wsu:Timestamp`, `s:Body`, and required WS-Addressing 1.0 routing headers (`a:Action`, `a:To`, `a:MessageID`, `a:RelatesTo`), with optional combined XUA SAML 2.0 validation and outbound response/fault protection (`AuthenticatedWsSecurityContext.SoapBodyIsProtected == true`).
- **Signed & Encrypted SOAP Attachments — SwA Profile 1.1.1 & MTOM/XOP (`#689`):** `SoapAttachmentProcessor` + `UseSystemTextXmlSoapAttachments` middleware supporting SwA content-only, SwA complete (canonicalized protected MIME headers), and binary-optimized MTOM/XOP (`xop:Include href="cid:..."`) with zero Base64 round-trip on the binary path, out-of-order non-seekable multipart streaming, bounded disk spill, full holdback on late failures, and guaranteed cleanup.
- **Atomic Replay Protection & Privacy-Safe Auditing:** `IXmlReplayCache` / `BoundedMemoryReplayCache` (SHA-256 hashed keys, expiry eviction, fail-closed `503`) and constant SOAP 1.2 faults.

Keeping these features in `System.Text.Xml.CoreWCF.Security` keeps core `System.Text.Xml`, `System.Text.Xml.Cryptography`, and `System.Text.Xml.CoreWCF` completely free of `Microsoft.IdentityModel.*` and ASP.NET Core security middleware coupling.

## Registration Order

Register security middleware **before** `UseServiceModel(...)` so exact wire bytes / multipart streams are verified and decrypted before CoreWCF normalizes the SOAP envelope:

```csharp
app.UseSystemTextXmlSoapAttachments(attachmentOptions); // or UseSystemTextXmlWsSecurity / UseSystemTextXmlXuaSecurity
app.UseServiceModel(services => { /* stock, reflection, or generated contracts */ });
```
