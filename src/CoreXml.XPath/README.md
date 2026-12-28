# CoreXml.XPath

> **Package Tier:** **Preview Platform / Protocol Companion** (pre-1.0) — opt-in companion built on Core Tier primitives; APIs may evolve more rapidly before 1.0. See [Package Tiers](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/PACKAGES.md#package-tiers).

Bounded, NativeAOT-compatible (`IsAotCompatible=true`) W3C XPath 1.0 evaluator over `CoreXml.Dom.XmlDocument` targeting `net10.0` and `net11.0`.

## Requirements & Dependencies

- **Target Frameworks:** `net10.0`, `net11.0`
- **Runtime Dependencies:** `CoreXml` only (zero `System.Xml` XPath/DOM or reflection dependencies)

## Usage

```csharp
using CoreXml.Dom;
using CoreXml.XPath;

XmlDocument document = XmlDocument.Parse(
    "<catalog xmlns:b='urn:books'><b:book id='1'><b:title>XML</b:title></b:book></catalog>");

var namespaces = new XmlNamespaceContext().AddNamespace("b", "urn:books");
XmlXPathExpression expr = XmlXPathExpression.Compile("/catalog/b:book[@id='1']/b:title", namespaces);

string title = expr.EvaluateString(document); // "XML"
IReadOnlyList<XmlXPathNode> books = document.SelectNodes("//b:book", namespaces);
```

## Features

- Full W3C XPath 1.0 expression syntax: all 13 axes, node tests, predicates with reverse-axis proximity positions, union (`|`), IEEE 754 arithmetic, existential node-set comparisons, and all 27 core functions plus `current()`.
- Reusable, thread-safe `XmlXPathExpression` and single-pass `XmlXPathDocument` indexing over `CoreXml.Dom.XmlDocument`, plus convenience extensions (`SelectNodes`, `SelectSingleNode`, `EvaluateXPath`).
- Layered variable and custom function extension hooks (`XmlXPathContext`, `IXmlXPathVariableResolver`, `IXmlXPathFunctionResolver`), shared execution step budgets (`XmlXPathExecutionBudget`), and `IEquatable<XmlXPathValue>` (`==` / `!=`) value semantics.
- Normative XML NCName enforcement on prefixes and QNames, span-based `XPathLexer` / reduced-allocation evaluation, fail-closed quotas (`XmlXPathOptions`: `MaxExpressionLength`, `MaxAstDepth`, `MaxEvaluationDepth`, `MaxEvaluationSteps`, `MaxResultNodes`), and zero reflection/dynamic codegen (`IsAotCompatible=true`).

## Documentation

- [Feature Map & Guide](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/FEATURES.md)
- [Getting Started](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/GETTING-STARTED.md)
- [Repository](https://github.com/ChaseDRedmon/CoreXml)
