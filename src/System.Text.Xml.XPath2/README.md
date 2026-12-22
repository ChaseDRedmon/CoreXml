# System.Text.Xml.XPath2

Bounded, NativeAOT-compatible (`IsAotCompatible=true`) W3C XPath 2.0 evaluator (with opt-in XPath 3.1 subset) and ISO Schematron `xpath2`/`xpath3` query binding over `System.Text.Xml.Dom.XmlDocument` targeting `net10.0` and `net11.0`.

## Requirements & Dependencies

- **Target Frameworks:** `net10.0`, `net11.0`
- **Runtime Dependencies:** `System.Text.Xml`, `System.Text.Xml.XPath`, `System.Text.Xml.Schema`, and `System.Text.Xml.Schematron` (zero `System.Xml` XPath/XSLT/DOM or third-party runtime dependencies)

## Usage

```csharp
using System.Text.Xml.Dom;
using System.Text.Xml.Schematron;
using System.Text.Xml.XPath;
using System.Text.Xml.XPath2;

XmlDocument doc = XmlDocument.Parse("<invoice><line>10.10</line><line>20.20</line></invoice>");
XmlXPath2Expression totalExpr = XmlXPath2Expression.Compile("round-half-to-even(sum(/invoice/line/xs:decimal(.)), 2)");
decimal total = totalExpr.EvaluateDecimal(doc); // 30.30m

SchematronCompilationOptions opts = new SchematronCompilationOptions().UseXPath2();
SchematronSchema schema = SchematronSchema.Compile(schematronXml, opts);
SchematronReport report = schema.Validate(doc);
```

## Features

- Typed XDM sequence and atomic value model (`XdmSequence`, `XdmItem`, `XdmAtomicType`, `XdmDate`, `XdmDateTime`, `XdmTime`, `XdmDuration`, `XdmQName`) with exact `xs:decimal` arithmetic and `round-half-to-even`.
- XPath 2.0 expressions (`for`, `if`/`then`/`else`, `some`/`every`, `to`, `union`/`intersect`/`except`, `eq`/`ne`/`lt`/`le`/`gt`/`ge`, `is`/`<<`/`>>`, `instance of`, `cast as`, `castable as`, `treat as`, nested comments, EQNames) plus opt-in XPath 3.1 subset (`let`, `!`, `||`, `=>`).
- Linear-time `RegexOptions.NonBacktracking | RegexOptions.CultureInvariant` regex evaluation for `matches()`, `replace()`, and `tokenize()` with explicit pattern length and timeout quotas (no backtracking fallback).
- Fail-closed `doc()`, `doc-available()`, and `document()` functions unless a caller explicitly supplies an `IXmlXPath2DocumentResolver`.
- ISO Schematron `xpath2`/`xpath3` query binding (`XPath2SchematronQueryBinding`, `UseXPath2()`) sharing execution budgets, message length limits, and cancellation tokens; `xslt2`/`xslt3` bindings fail closed.

## Documentation

- [Feature Map & Guide](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/FEATURES.md)
- [Getting Started](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/GETTING-STARTED.md)
- [Repository](https://github.com/ChaseDRedmon/System.Text.Xml)
