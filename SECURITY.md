# Security Policy

## Supported Versions

`System.Text.Xml` is currently in pre-release (`0.1.0-preview.1`). Security fixes are applied to `main`.

## Default XML Security Posture

`System.Text.Xml` is designed to be secure by default against common XML parsing attacks:
- **DTD processing is disabled by default** (`XmlSerializerOptions.AllowDtd == false`), preventing XXE and DTD entity expansion attacks unless explicitly enabled.
- **External DTDs and external entities are refused** by the owned XML reader even when `AllowDtd = true`.
- **Bounded depth and entity expansion quotas** (`MaxDepth`, character expansion limits) stop recursive entity and billion-laughs payloads.
- **Strict UTF-8 / UTF-16 validation** rejects malformed byte sequences, unpaired surrogates, NUL/C0 control bytes, and BOM/encoding mismatches.

## Reporting a Vulnerability

Please **do not** open a public GitHub issue for suspected security vulnerabilities. Instead:
1. Use GitHub Security Advisories (**Security -> Advisories -> Report a vulnerability**) on this repository, or contact the repository maintainer directly.
2. Include a minimal reproduction XML payload/snippet, affected package and version, and expected vs. actual behavior.
3. We aim to acknowledge reports within 72 hours and coordinate a fix before public disclosure.
