# System.Text.Xml.Schematron

In-process, bounded, NativeAOT-compatible (`IsAotCompatible=true`) ISO Schematron (`http://purl.oclc.org/dsdl/schematron`) compiler and validation engine built over `System.Text.Xml.Dom.XmlDocument` and `System.Text.Xml.XPath` with zero XSLT or dynamic code generation, targeting `net10.0` and `net11.0`.

## Requirements & Dependencies

- **Target Frameworks:** `net10.0`, `net11.0`
- **Runtime Dependencies:** `System.Text.Xml` and `System.Text.Xml.XPath`

## Usage

```csharp
using System.Text.Xml.Schematron;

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
- Enforces strict ISO Schematron rule firing precedence (first matching rule per pattern per node) with O(1) pooled bitset tracking, normative XML NCName validation, and reduced compiler/evaluator allocations (`P29.8`).
- Secure-by-default compilation (fail-closed on `<include>` unless an explicit `ISchematronIncludeResolver` / `DictionarySchematronIncludeResolver` is supplied via `SchematronCompilationOptions.IncludeResolver`; fail-closed on unsupported XPath 2+/XSLT 2+ query bindings) and strict runtime budgets (`SchematronValidationOptions`: `MaxFindings`, `MaxEvaluatedRules`, `MaxEvaluatedAssertions`, `MaxXPathSteps`, `CancellationToken`).

## Documentation

- [Feature Guide](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/FEATURE-GUIDE.md)
- [Getting Started](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/GETTING-STARTED.md)
- [Repository](https://github.com/ChaseDRedmon/System.Text.Xml)
