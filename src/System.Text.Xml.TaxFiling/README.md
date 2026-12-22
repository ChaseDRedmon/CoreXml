# System.Text.Xml.TaxFiling

Streaming, `O(depth)`, NativeAOT-compatible (`IsAotCompatible=true`) UTF-8 XML validators for international tax reporting formats over `System.Text.Xml`:

- **CRS v3.0** (`CrsV3Validator`) — explicitly rejects legacy CRS v2.0 / v1.0 payloads
- **FATCA v2.0.1** (`Fatca201Validator`)
- **CbC v2.0** (`CbcV2Validator`) — explicitly rejects legacy CbC v1.0 payloads
- **SAF-T 2.0** (`Saft20Validator`) — streaming exact `decimal` debit/credit and entry-count reconciliation
- **IRS MeF** (`IrsMefValidator`) — manifest validation and guarded submission ZIP validation via `XmlZipPackageReader`

## Requirements & Boundaries

- **Target Frameworks:** `net10.0`, `net11.0`
- **Runtime Dependencies:** `System.Text.Xml`, `System.Text.Xml.Packaging.Zip`, `System.Text.Xml.Catalogs`, and `System.Text.Xml.Schema` (zero DOM materialization on streaming paths, zero third-party runtime dependencies, zero restricted IRS ATS packages vendored).

## Usage

```csharp
using System.Text.Xml.TaxFiling;

using FileStream stream = File.OpenRead("saft-dump.xml");
TaxFilingValidationResult result = Saft20Validator.Validate(stream);
Console.WriteLine($"Valid={result.IsValid} Records={result.RecordCount} Debit={result.DebitTotal}");
```

## Documentation

- [Feature Map & Guide](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/FEATURES.md)
- [Getting Started](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/GETTING-STARTED.md)
- [Repository](https://github.com/ChaseDRedmon/System.Text.Xml)
