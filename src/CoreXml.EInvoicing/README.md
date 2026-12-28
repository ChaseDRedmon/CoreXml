# CoreXml.EInvoicing

> **Package Tier:** **Preview Domain Vertical Companion** (pre-1.0) — bounded industry-format companion tested against synthetic in-repo fixtures; external conformance suites are unbundled. See [Package Tiers](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/PACKAGES.md#package-tiers).

NativeAOT-compatible (`IsAotCompatible=true`) EN 16931, Peppol BIS Billing 3.0, XRechnung 3.0/3.0.2, Factur-X CII D22B (XML layer), and FatturaPA 1.2.2 (XML layer) validation with in-process ISO Schematron `xpath2` rules, exact `decimal` VAT rounding, and optional eIDAS XAdES/ASiC envelope verification over `CoreXml`.

## Scope & Boundaries

- **Target Frameworks:** `net10.0`, `net11.0`
- **Runtime Dependencies:** `CoreXml`, `CoreXml.Catalogs`, `CoreXml.Schema`, `CoreXml.Schematron`, `CoreXml.XPath2`, `CoreXml.Cryptography.XAdES`, and `CoreXml.Packaging.Asic` (zero JVM/XSLT, zero ambient network fetches, zero third-party runtime dependencies).
- **External Layers:** Factur-X PDF/A-3 container embedding/extraction and FatturaPA CAdES `.p7m` envelope wrapping remain external; this package validates the XML invoice payloads and optional XAdES / ASiC-E / ASiC-S wrappers.

## Usage

```csharp
using CoreXml.EInvoicing;

EInvoicingValidationResult result = PeppolBis3Profile.Validate(invoiceUtf8);
if (!result.IsValid)
{
    foreach (EInvoicingFinding finding in result.Findings)
    {
        Console.WriteLine($"{finding.RuleId}: {finding.Location} - {finding.Message}");
    }
}
```

## Documentation

- [Feature Map & Guide](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/FEATURES.md)
- [Getting Started](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/GETTING-STARTED.md)
- [Repository](https://github.com/ChaseDRedmon/CoreXml)
