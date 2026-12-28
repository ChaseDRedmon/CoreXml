# CoreXml.Schematron

> **Package Tier:** **Preview Platform / Protocol Companion** (pre-1.0) — opt-in companion built on Core Tier primitives; APIs may evolve more rapidly before 1.0. See [Package Tiers](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/PACKAGES.md#package-tiers).

In-process, bounded, NativeAOT-compatible (`IsAotCompatible=true`) ISO Schematron (`http://purl.oclc.org/dsdl/schematron`) compiler and validation engine built over `CoreXml.Dom.XmlDocument` and `CoreXml.XPath` with zero XSLT or dynamic code generation, targeting `net10.0` and `net11.0`.

## Requirements & Dependencies

- **Target Frameworks:** `net10.0`, `net11.0`
- **Runtime Dependencies:** `CoreXml` and `CoreXml.XPath`

## Usage

```csharp
using CoreXml.Schematron;

SchematronSchema schema = SchematronSchema.Compile(schematronXml);

SchematronReport report = schema.Validate(
    documentXml,
    new SchematronValidationOptions { Phase = "clinical", MaxFindings = 100 });

if (!report.IsValid)
{
    foreach (SchematronFinding finding in report.Findings)
    {
        Console.WriteLine($"[{finding.Severity}] {finding.Location}: {finding.Message}");
    }
}
```

## Highlights

- Compiles ISO Schematron schemas into immutable, thread-safe `SchematronSchema` instances supporting `<ns>`, `<phase>`, `<pattern>`, `<rule>`, `<assert>`, `<report>`, 4-level `<let>` variables, abstract patterns (`is-a` + `<param>`), abstract rules (`<extends>`), and `<diagnostic>` / `<value-of>` / `<name>` message templates.
- Enforces strict ISO Schematron rule firing precedence (first matching rule per pattern per node) with O(1) pooled bitset tracking, normative XML NCName validation, and reduced compiler/evaluator allocations.
- Fail-closed default compilation (rejects `<include>` unless an explicit `ISchematronIncludeResolver` / `DictionarySchematronIncludeResolver` is supplied via `SchematronCompilationOptions.IncludeResolver`; fails closed on unsupported XPath 2+/XSLT 2+ query bindings) and strict runtime budgets (`SchematronValidationOptions`: `MaxFindings`, `MaxEvaluatedRules`, `MaxEvaluatedAssertions`, `MaxXPathSteps`, `CancellationToken`).

## Documentation

- [Feature Map & Guide](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/FEATURES.md)
- [Getting Started](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/GETTING-STARTED.md)
- [Repository](https://github.com/ChaseDRedmon/CoreXml)
