using System.Runtime.InteropServices;
using System.Text.Xml.XPath;

namespace System.Text.Xml.Schematron.Internal;

internal enum MessagePartKind : byte
{
    Literal = 0,
    Name = 1,
    ValueOf = 2,
}

[StructLayout(LayoutKind.Auto)]
internal readonly struct CompiledMessagePart
{
    internal MessagePartKind Kind { get; init; }
    internal string? LiteralText { get; init; }
    internal XmlXPathExpression? Expression { get; init; }
    internal ISchematronCompiledExpression? BoundExpression { get; init; }
}

internal sealed class CompiledLet
{
    internal string Name { get; init; } = string.Empty;
    internal XmlXPathExpression Expression { get; init; } = null!;
    internal ISchematronCompiledExpression? BoundExpression { get; init; }
}

internal sealed class CompiledDiagnostic
{
    internal string Id { get; init; } = string.Empty;
    internal CompiledMessagePart[] Parts { get; init; } = [];
}

internal sealed class CompiledAssertion
{
    internal bool IsReport { get; init; }
    internal string? Id { get; init; }
    internal string? Role { get; init; }
    internal string? Flag { get; init; }
    internal SchematronSeverity Severity { get; init; }
    internal string TestText { get; init; } = string.Empty;
    internal XmlXPathExpression TestExpression { get; init; } = null!;
    internal ISchematronCompiledExpression? BoundTestExpression { get; init; }
    internal CompiledMessagePart[] MessageParts { get; init; } = [];
    internal string[] DiagnosticIds { get; init; } = [];
}

internal sealed class CompiledRule
{
    internal string? Id { get; init; }
    internal string ContextText { get; init; } = string.Empty;
    internal XmlXPathExpression ContextExpression { get; init; } = null!;
    internal ISchematronCompiledExpression? BoundContextExpression { get; init; }
    internal CompiledLet[] Lets { get; init; } = [];
    internal CompiledAssertion[] Assertions { get; init; } = [];
}

internal sealed class CompiledPattern
{
    internal string? Id { get; init; }
    internal CompiledLet[] Lets { get; init; } = [];
    internal CompiledRule[] Rules { get; init; } = [];
}

internal sealed class CompiledPhase
{
    internal string Id { get; init; } = string.Empty;
    internal HashSet<string> ActivePatternIds { get; init; } = new(StringComparer.Ordinal);
    internal CompiledLet[] Lets { get; init; } = [];
}

internal sealed class CompiledSchematronSchema
{
    internal string? Title { get; init; }
    internal string? DefaultPhase { get; init; }
    internal XmlNamespaceContext Namespaces { get; init; } = XmlNamespaceContext.Empty;
    internal CompiledLet[] SchemaLets { get; init; } = [];
    internal Dictionary<string, CompiledPhase> Phases { get; init; } = new(StringComparer.Ordinal);
    internal string[] PhaseNames { get; init; } = [];
    internal CompiledPattern[] Patterns { get; init; } = [];
    internal Dictionary<string, CompiledDiagnostic> Diagnostics { get; init; } = new(StringComparer.Ordinal);
    internal ISchematronQueryBinding? QueryBinding { get; init; }
}
