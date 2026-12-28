# CoreXml.LegalDocML

> **Package Tier:** **Preview Domain Vertical Companion** (pre-1.0) — bounded industry-format companion tested against synthetic in-repo fixtures; external conformance suites are unbundled. See [Package Tiers](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/PACKAGES.md#package-tiers).

NativeAOT-compatible (`IsAotCompatible=true`) OASIS LegalDocML / Akoma Ntoso 1.0 (`akomantoso30`) model, FRBR URI parser/validator/formatter, mixed-content temporal amendment evaluator, and byte-preserving minimal-diff redliner built on `CoreXml.Trivia`.

## Requirements & Boundaries

- **Target Frameworks:** `net10.0`, `net11.0`
- **Runtime Dependencies:** `CoreXml` and `CoreXml.Trivia` (zero ambient FRBR URI fetching, zero network I/O, zero third-party runtime dependencies).

## Usage

```csharp
using CoreXml.LegalDocML;

FrbrUri uri = FrbrUri.Parse("/akn/us/act/2024-01-15/101/eng@2025-03-01.xml");
AkomaNtosoDocument doc = AkomaNtosoDocument.Parse(aknXml);
string redlined = AkomaNtosoRedliner.ApplyAmendmentsToString(aknXml,
[
    new AkomaNtosoAmendmentEdit("sec_1__p_1", "chg_1", TemporalAmendmentKind.Substitution, "shall", "must", new DateOnly(2026, 1, 1)),
]);
```

## Documentation

- [Feature Map & Guide](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/FEATURES.md)
- [Getting Started](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/GETTING-STARTED.md)
- [Repository](https://github.com/ChaseDRedmon/CoreXml)
