# System.Text.Xml.LegalDocML

NativeAOT-compatible (`IsAotCompatible=true`) OASIS LegalDocML / Akoma Ntoso 1.0 (`akomantoso30`) model, FRBR URI parser/validator/formatter, mixed-content temporal amendment evaluator, and byte-preserving minimal-diff redliner built on `System.Text.Xml.Trivia`.

## Requirements & Boundaries

- **Target Frameworks:** `net10.0`, `net11.0`
- **Runtime Dependencies:** `System.Text.Xml` and `System.Text.Xml.Trivia` (zero ambient FRBR URI fetching, zero network I/O, zero third-party runtime dependencies).

## Usage

```csharp
using System.Text.Xml.LegalDocML;

FrbrUri uri = FrbrUri.Parse("/akn/us/act/2024-01-15/101/eng@2025-03-01.xml");
AkomaNtosoDocument doc = AkomaNtosoDocument.Parse(aknXml);
string redlined = AkomaNtosoRedliner.ApplyAmendmentsToString(aknXml,
[
    new AkomaNtosoAmendmentEdit("sec_1__p_1", "chg_1", TemporalAmendmentKind.Substitution, "shall", "must", new DateOnly(2026, 1, 1)),
]);
```

## Documentation

- [Feature Map & Guide](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/FEATURES.md)
- [Getting Started](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/GETTING-STARTED.md)
- [Repository](https://github.com/ChaseDRedmon/System.Text.Xml)
