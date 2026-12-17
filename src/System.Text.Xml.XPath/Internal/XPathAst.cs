namespace System.Text.Xml.XPath.Internal;

internal enum XPathAxis : byte
{
    Child = 1,
    Descendant = 2,
    Parent = 3,
    Ancestor = 4,
    FollowingSibling = 5,
    PrecedingSibling = 6,
    Following = 7,
    Preceding = 8,
    Attribute = 9,
    Namespace = 10,
    Self = 11,
    DescendantOrSelf = 12,
    AncestorOrSelf = 13,
}

internal enum XPathNodeTestKind : byte
{
    AnyNode = 1,                // node()
    Text = 2,                   // text()
    Comment = 3,                // comment()
    ProcessingInstruction = 4,  // processing-instruction() or processing-instruction('target')
    PrincipalWildcard = 5,      // *
    NamespaceWildcard = 6,      // prefix:*
    ExpandedName = 7,           // local or prefix:local
}

internal enum XPathBinaryOperator : byte
{
    Or = 1,
    And = 2,
    Equal = 3,
    NotEqual = 4,
    LessThan = 5,
    LessOrEqual = 6,
    GreaterThan = 7,
    GreaterOrEqual = 8,
    Add = 9,
    Subtract = 10,
    Multiply = 11,
    Divide = 12,
    Modulo = 13,
    Union = 14,
}

internal abstract class XPathExpr;

internal sealed class XPathLiteralExpr(string value) : XPathExpr
{
    public string Value { get; } = value;
}

internal sealed class XPathNumberExpr(double value) : XPathExpr
{
    public double Value { get; } = value;
}

internal sealed class XPathVariableExpr(string namespaceUri, string localName) : XPathExpr
{
    public string NamespaceUri { get; } = namespaceUri;
    public string LocalName { get; } = localName;
}

internal sealed class XPathNegateExpr(XPathExpr operand) : XPathExpr
{
    public XPathExpr Operand { get; } = operand;
}

internal sealed class XPathBinaryExpr(XPathBinaryOperator op, XPathExpr left, XPathExpr right) : XPathExpr
{
    public XPathBinaryOperator Operator { get; } = op;
    public XPathExpr Left { get; } = left;
    public XPathExpr Right { get; } = right;
}

internal sealed class XPathFunctionCallExpr(string namespaceUri, string localName, XPathExpr[] arguments) : XPathExpr
{
    public string NamespaceUri { get; } = namespaceUri;
    public string LocalName { get; } = localName;
    public XPathExpr[] Arguments { get; } = arguments;
}

internal readonly struct XPathNodeTest(
    XPathNodeTestKind kind,
    string namespaceUri,
    string localName,
    string? piTarget)
{
    public readonly XPathNodeTestKind Kind = kind;
    public readonly string NamespaceUri = namespaceUri;
    public readonly string LocalName = localName;
    public readonly string? PiTarget = piTarget;
}

internal sealed class XPathStep(XPathAxis axis, XPathNodeTest nodeTest, XPathExpr[] predicates)
{
    public XPathAxis Axis { get; } = axis;
    public XPathNodeTest NodeTest { get; } = nodeTest;
    public XPathExpr[] Predicates { get; } = predicates;

    public bool IsReverseAxis =>
        Axis is XPathAxis.Ancestor or XPathAxis.AncestorOrSelf or XPathAxis.Preceding or XPathAxis.PrecedingSibling;
}

internal sealed class XPathLocationPathExpr(bool isAbsolute, XPathStep[] steps) : XPathExpr
{
    public bool IsAbsolute { get; } = isAbsolute;
    public XPathStep[] Steps { get; } = steps;
}

internal sealed class XPathFilterExpr(XPathExpr primary, XPathExpr[] predicates, XPathStep[]? trailingSteps) : XPathExpr
{
    public XPathExpr Primary { get; } = primary;
    public XPathExpr[] Predicates { get; } = predicates;
    public XPathStep[]? TrailingSteps { get; } = trailingSteps;
}
