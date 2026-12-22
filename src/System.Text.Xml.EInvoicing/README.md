# System.Text.Xml.EInvoicing

NativeAOT-compatible (`IsAotCompatible=true`) EN 16931, Peppol BIS Billing 3.0, XRechnung 3.0/3.0.2, Factur-X CII D22B (XML layer), and FatturaPA 1.2.2 (XML layer) validation with in-process ISO Schematron `xpath2` rules, exact `decimal` VAT rounding, and optional eIDAS XAdES/ASiC envelope verification over `System.Text.Xml`.

## Scope & Boundaries

- **Target Frameworks:** `net10.0`, `net11.0`
- **Runtime Dependencies:** `System.Text.Xml`, `System.Text.Xml.Catalogs`, `System.Text.Xml.Schema`, `System.Text.Xml.Schematron`, `System.Text.Xml.XPath2`, `System.Text.Xml.Cryptography.XAdES`, and `System.Text.Xml.Packaging.Asic` (zero JVM/XSLT, zero ambient network fetches, zero third-party runtime dependencies).
- **External Layers:** Factur-X PDF/A-3 container embedding/extraction and FatturaPA CAdES `.p7m` envelope wrapping remain external; this package validates the XML invoice payloads and optional XAdES / ASiC-E / ASiC-S wrappers.

## Usage

```csharp
using System.Text.Xml.EInvoicing;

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

- [Feature Map & Guide](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/FEATURES.md)
- [Getting Started](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/GETTING-STARTED.md)
- [Repository](https://github.com/ChaseDRedmon/System.Text.Xml)
