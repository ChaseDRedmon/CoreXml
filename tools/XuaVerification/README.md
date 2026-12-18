# Receiving a signed SAML 2.0 assertion before CoreWCF dispatch

This loopback test covers a selected bearer assertion in a SOAP 1.2 WS-Security header. [ITI-40](https://profiles.ihe.net/ITI/TF/Volume2/ITI-40.html) requires the provider to sign the assertion. The [WS-Security SAML Token Profile](https://docs.oasis-open.org/wss-m/wss/v1.1.1/os/wss-SAMLTokenProfile-v1.1.1-os.html) and [XML Signature core validation](https://www.w3.org/TR/xmldsig-core1/#sec-CoreValidation) inform the fixture. All identities, keys, service addresses and patient data are synthetic. *(Note: `Host/Receiver.cs` in this standalone tool is a historical `SignedXml` witness; the library's production XMLDSig and XUA validators live in `System.Text.Xml.Cryptography` and `System.Text.Xml.CoreWCF.Security`.)*

## Where validation happens

The host uses ASP.NET Core middleware **before** CoreWCF 1.9.2. A custom HTTP binding selects UTF-8 text, SOAP 1.2 and WS-Addressing 1.0. A known `Security` message header carries a single signed assertion, and the body contains a synthetic discovery request. The action and receipt belong to this test. HTTP runs on ephemeral loopback with a 64 KiB input limit. The same policy runs on all three routes.

1. [SignXML](fixtures.py) creates the signed fixtures. Its independent offline check pins each fixture's own certificate for the mathematical check. It verifies the reference target under two unsigned envelope namespace contexts and rejects a changed attribute. The checked-in [hashes](fixtures/sha256.json) cover the assertions and public certificates. Creation uses transient RSA keys. No signing key is stored.
2. The [receiver](Host/Receiver.cs) parses the original bounded HTTP entity with whitespace preserved and DTD processing prohibited. It requires the expected direct parent relationships, one assertion and the unique same-document reference to that assertion. It pins the trusted test certificate and uses `SignedXml` to verify RSA-SHA256 and the SHA-256 reference with enveloped-signature then [exclusive canonicalization](https://www.w3.org/TR/xml-exc-c14n/) without comments. The unsigned envelope variation adds an unused default namespace and prefixed binding.
3. [Saml2SecurityTokenHandler 8.25.0](https://github.com/AzureAD/azure-activedirectory-identitymodel-extensions-for-dotnet/blob/8.25.0/src/Microsoft.IdentityModel.Tokens.Saml/Saml2/Saml2SecurityTokenHandler.cs) validates the assertion through an `XmlNodeReader` over that element. Only the trusted synthetic signing key, issuer `https://issuer.example.invalid/xua`, audience `https://service.example.invalid/xua` and the pinned historical instant 2026-04-01T12:05:00Z with zero skew apply. The normal validity interval is [12:00, 12:10) UTC. The expired fixture ends at 12:02 UTC.
4. [Middleware](Host/Program.cs) rewinds the original entity for CoreWCF only after validation. It hands the resulting principal and assertion ID to the [protected operation](Host/Service.cs) through `HttpContext`. The operation checks the authenticated subject, issuer, display name, ordered organization claims North, South and West, and structured HL7 role. It checks the inbound DTO separately for the same assertion ID, two attribute statements, repeated attribute values, role code and the expected body ID. Only the validated principal supplies identity. No signed XML is reserialized for validation or sent back. The client checks the receipt ID, action and correlation.

## Observations

[Independent verification](signatures.txt) used SignXML 5.4.0, cryptography 51.0.1 and lxml 6.2.1. The stock endpoint passed first at `331d6ac`. The [complete receiver log](receiver.txt) covers stock, reflection and generated operations, each with both outer namespace contexts. The Debug and Release logs matched byte for byte on .NET 11.0.1, SDK 11.0.101. The reported CoreWCF assembly version 1.9.0.0 belongs to NuGet 1.9.2. SignedXml assembly version was 11.0.0.0.

| Message | Independent signature | Receiver | HTTP | Calls per request |
| --- | --- | --- | ---: | ---: |
| Intact | Valid | Accepted, ID `_example_intact` | 200 | 1 |
| Signed West changed to East | Digest mismatch | Signature failed | 401 | 0 |
| Other issuer and signing certificate | Valid under its own key | Trust failed | 401 | 0 |
| Expired | Valid | Lifetime failed | 401 | 0 |
| Other audience | Valid | Audience failed | 401 | 0 |
| Missing security header | No assertion | Profile failed | 401 | 0 |
| Duplicate security header | Both headers contain the signed original | Profile failed | 401 | 0 |

The fixture checks authorization input, separate from the [unsigned attribute round trip](../../tests/System.Text.Xml.CoreWCF.Tests). It exercises no CoreWCF native SAML authenticator, token issuance service, encrypted message, signature forwarding or SOAP body signature. The test intentionally reuses assertions, discloses failure stages and a fixed time, and uses a pinned local certificate without a production trust chain. Replay protection, transport security, access policy and operational key management remain application responsibilities. These results establish neither general WS-Security support nor XUA actor conformance.

## Reproduction

From the repository root, prepare an isolated Python environment (tested with 3.14) and restore NuGet inputs once.

```sh
python3 -m venv /tmp/xua-check
/tmp/xua-check/bin/python -m pip install -r tools/XuaVerification/requirements.txt
dotnet restore tools/XuaVerification/Host
dotnet test tests/System.Text.Xml.CoreWCF.Tests -c Release
dotnet build tools/XuaVerification/Host -c Release --no-restore
```

The following checks need only local loopback. Each exits nonzero on any unexpected outcome.

```sh
here=tools/XuaVerification
/tmp/xua-check/bin/python -I -B "$here/fixtures.py"
dotnet "$here/Host/bin/Release/net11.0/Host.dll" "$here/fixtures"
```

Repeat with `Debug` in all commands that select a configuration. On Linux the recorded checks ran inside an isolated network namespace with just loopback enabled. To create an independent set of synthetic inputs, pass `--create` with a new directory to the Python command, then supply that directory to the host. This changes fixture hashes and the test certificate.
