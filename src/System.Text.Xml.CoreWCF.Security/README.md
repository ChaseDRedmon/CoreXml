# System.Text.Xml.CoreWCF.Security

Optional pre-dispatch SOAP 1.2 security companion package for [CoreWCF](https://github.com/CoreWCF/CoreWCF) built on `System.Text.Xml.Cryptography`:

- **IHE XUA SAML 2.0 Bearer Assertion Validation (`#687`):** `XuaSamlAssertionValidator` (`SingleVerify` / `DualVerify`) + `UseSystemTextXmlXuaSecurity` middleware (`AuthenticatedXuaContext.SoapBodyIsProtected == false`).
- **WS-Security 1.1.1 SOAP 1.2 Message Signatures & Encryption (`#688`):** `WsSecuritySoapProtector` (`SignedOnly` and `SignThenEncrypt` / decrypt-then-verify) + `UseSystemTextXmlWsSecurity` middleware covering `wsu:Timestamp`, `s:Body`, and required WS-Addressing 1.0 routing headers (`a:Action`, `a:To`, `a:MessageID`, `a:RelatesTo`), with optional combined XUA SAML 2.0 validation and outbound response/fault protection (`AuthenticatedWsSecurityContext.SoapBodyIsProtected == true`).
- **Atomic Replay Protection & Privacy-Safe Auditing:** `IXmlReplayCache` / `BoundedMemoryReplayCache` (SHA-256 hashed keys, expiry eviction, fail-closed `503`) and constant SOAP 1.2 faults.

Keeping these features in `System.Text.Xml.CoreWCF.Security` keeps core `System.Text.Xml`, `System.Text.Xml.Cryptography`, and `System.Text.Xml.CoreWCF` completely free of `Microsoft.IdentityModel.*` and ASP.NET Core security middleware coupling.

## Registration Order

Register `UseSystemTextXmlWsSecurity(...)` (or `UseSystemTextXmlXuaSecurity(...)`) **before** `UseServiceModel(...)` so exact wire bytes are verified (and decrypted) before CoreWCF normalizes the SOAP envelope:

```csharp
app.UseSystemTextXmlWsSecurity(wsSecurityOptions);
app.UseServiceModel(services => { /* stock, reflection, or generated contracts */ });
```
