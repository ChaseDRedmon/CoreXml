# Security Policy

## Supported Versions

`System.Text.Xml` is currently in pre-release (`0.1.0-preview.1`, spanning all 51 packable packages; not yet published to public NuGet). Security fixes are applied to `main`.

## Default XML Security Posture

`System.Text.Xml` is designed to be secure by default against common XML parsing attacks across core serialization, DOM, and companion security packages ([Cryptography & SOAP Security](docs/CRYPTOGRAPHY.md), [Fuzzing Runbook](docs/ENGINEERING.md#fuzzing-and-security-audit-runbook)):
- **DTD processing is disabled by default** (`XmlSerializerOptions.AllowDtd == false`), preventing XXE and DTD entity expansion attacks unless explicitly enabled. `Utf8XmlReader` always fails closed with `XmlProcessingFailureKind.DtdProhibited`.
- **External DTDs and external entities are refused** by the owned XML reader even when `AllowDtd = true`, unless an explicit bounded `ExternalDtdResolver` (`IXmlExternalResourceResolver` + `XmlExternalDtdLimits`) is configured.
- **Bounded depth and entity expansion quotas** (`MaxDepth`, character expansion limits, `MaxNamespaceDeclarations`, and typed `Dom.XmlDocument` quota exceptions via `XmlProcessingException` / `XmlProcessingFailureKind`) stop recursive entity and billion-laughs payloads.
- **Strict UTF-8 / UTF-16 validation** rejects malformed byte sequences, unpaired surrogates, NUL/C0 control bytes, and BOM/encoding mismatches.
- **Hardened Cryptography & CoreWCF.Security defaults:** `System.Text.Xml.Cryptography` and `System.Text.Xml.CoreWCF.Security` permanently reject legacy SHA-1, MD5, AES-CBC, RSA-PKCS1-v1.5, external URIs, DTDs, and `ds:RetrievalMethod`, enforce `XmlSecurityLimits` and `CryptographicOperations.ZeroMemory` disposal, and run pre-dispatch SOAP 1.2 validation before CoreWCF operation execution.

## Reporting a Vulnerability

Please **do not** open a public GitHub issue for suspected security vulnerabilities. Instead:
1. Use GitHub Security Advisories (**Security -> Advisories -> Report a vulnerability**) on this repository, or contact the repository maintainer directly.
2. Include a minimal reproduction XML payload/snippet, affected package and version, and expected vs. actual behavior.
3. We aim to acknowledge reports within 72 hours and coordinate a fix before public disclosure.
