# System.Text.Xml.XPath

Bounded, NativeAOT-compatible W3C XPath 1.0 evaluator over `System.Text.Xml.Dom.XmlDocument` for .NET 10 and .NET 11.

## Features
- Full W3C XPath 1.0 expression syntax: all 13 axes, node tests, predicates with reverse-axis proximity positions, union (`|`), IEEE 754 arithmetic, existential node-set comparisons, and all 27 core functions plus `current()`.
- Reusable, thread-safe `XmlXPathExpression` and single-pass `XmlXPathDocument` indexing over `System.Text.Xml.Dom.XmlDocument`.
- Layered variable and custom function extension hooks (`XmlXPathContext`, `IXmlXPathVariableResolver`, `IXmlXPathFunctionResolver`) and shared execution step budgets (`XmlXPathExecutionBudget`).
- Fail-closed quotas (`MaxExpressionLength`, `MaxAstDepth`, `MaxEvaluationDepth`, `MaxEvaluationSteps`, `MaxResultNodes`) and zero reflection/dynamic codegen (`IsAotCompatible=true`).
