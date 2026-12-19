using System.Runtime.InteropServices;
using System.Text.Xml.XPath;

namespace System.Text.Xml.XPath2.Internal;

internal static class XPath2Namespaces
{
    internal const string Xml = "http://www.w3.org/XML/1998/namespace";
    internal const string Xmlns = "http://www.w3.org/2000/xmlns/";
    internal const string Xs = "http://www.w3.org/2001/XMLSchema";
    internal const string Fn = "http://www.w3.org/2005/xpath-functions";
    internal const string CodepointCollation = "http://www.w3.org/2005/xpath-functions/collation/codepoint";
}

internal enum XPath2Axis : byte
{
    Child = 1,
    Descendant = 2,
    Attribute = 3,
    Self = 4,
    DescendantOrSelf = 5,
    FollowingSibling = 6,
    Following = 7,
    Namespace = 8,
    Parent = 9,
    Ancestor = 10,
    PrecedingSibling = 11,
    Preceding = 12,
    AncestorOrSelf = 13,
}

internal enum XPath2BinaryOp : byte
{
    Or = 1,
    And = 2,

    // General comparisons
    GenEq = 3,
    GenNe = 4,
    GenLt = 5,
    GenLe = 6,
    GenGt = 7,
    GenGe = 8,

    // Value comparisons
    ValEq = 9,
    ValNe = 10,
    ValLt = 11,
    ValLe = 12,
    ValGt = 13,
    ValGe = 14,

    // Node comparisons
    NodeIs = 15,
    NodeBefore = 16,
    NodeAfter = 17,

    // String concat (XPath 3.0)
    StringConcat = 18,

    // Range
    RangeTo = 19,

    // Arithmetic
    Add = 20,
    Sub = 21,
    Mul = 22,
    Div = 23,
    IDiv = 24,
    Mod = 25,

    // Sequence set operators
    Union = 26,
    Intersect = 27,
    Except = 28,

    // Simple map (XPath 3.0)
    SimpleMap = 29,
}

internal enum XPath2KindTestKind : byte
{
    AnyNode = 1,
    Text = 2,
    Comment = 3,
    ProcessingInstruction = 4,
    Element = 5,
    Attribute = 6,
    DocumentNode = 7,
    NamespaceNode = 8,
    AnyItem = 9,
}

internal enum XPath2Occurrence : byte
{
    ExactlyOne = 0,
    Optional = 1,    // ?
    ZeroOrMore = 2,  // *
    OneOrMore = 3,   // +
}

internal enum XPath2AtomicTarget : byte
{
    UntypedAtomic = 1,
    String = 2,
    NormalizedString = 3,
    Token = 4,
    NCName = 5,
    Boolean = 6,
    Decimal = 7,
    Integer = 8,
    Long = 9,
    Int = 10,
    Short = 11,
    Byte = 12,
    NonNegativeInteger = 13,
    PositiveInteger = 14,
    NonPositiveInteger = 15,
    NegativeInteger = 16,
    Double = 17,
    Float = 18,
    Date = 19,
    DateTime = 20,
    Time = 21,
    Duration = 22,
    YearMonthDuration = 23,
    DayTimeDuration = 24,
    QName = 25,
    AnyUri = 26,
    AnyAtomicType = 27,
}

[StructLayout(LayoutKind.Auto)]
internal readonly struct XPath2NodeTest
{
    internal bool IsKindTest { get; init; }
    internal XPath2KindTestKind KindTest { get; init; }
    internal bool MatchAnyNamespace { get; init; }
    internal bool MatchAnyLocalName { get; init; }
    internal string NamespaceUri { get; init; }
    internal string LocalName { get; init; }
    internal string? TargetName { get; init; } // For processing-instruction('target') or element(name)
}

[StructLayout(LayoutKind.Auto)]
internal readonly struct XPath2SequenceType
{
    internal bool IsEmptySequence { get; init; }
    internal bool IsKindTest { get; init; }
    internal XPath2NodeTest KindTest { get; init; }
    internal XPath2AtomicTarget AtomicTarget { get; init; }
    internal XPath2Occurrence Occurrence { get; init; }
}

[StructLayout(LayoutKind.Auto)]
internal readonly struct XPath2SingleType
{
    internal XPath2AtomicTarget AtomicTarget { get; init; }
    internal bool AllowEmpty { get; init; }
}

[StructLayout(LayoutKind.Auto)]
internal readonly struct XPath2QNameRef
{
    internal string NamespaceUri { get; init; }
    internal string LocalName { get; init; }
    internal string Prefix { get; init; }
}

internal abstract class XPath2Expr;

internal sealed class XPath2EmptyExpr : XPath2Expr
{
    internal static readonly XPath2EmptyExpr Instance = new();
}

internal sealed class XPath2ContextItemExpr : XPath2Expr
{
    internal static readonly XPath2ContextItemExpr Instance = new();
}

internal sealed class XPath2LiteralExpr(XdmItem value) : XPath2Expr
{
    internal XdmItem Value { get; } = value;
}

internal sealed class XPath2VarRefExpr(XPath2QNameRef name) : XPath2Expr
{
    internal XPath2QNameRef Name { get; } = name;
}

internal sealed class XPath2SequenceExpr(XPath2Expr[] items) : XPath2Expr
{
    internal XPath2Expr[] Items { get; } = items;
}

internal sealed class XPath2UnaryExpr(bool negate, XPath2Expr operand) : XPath2Expr
{
    internal bool Negate { get; } = negate;
    internal XPath2Expr Operand { get; } = operand;
}

internal sealed class XPath2BinaryExpr(XPath2BinaryOp op, XPath2Expr left, XPath2Expr right) : XPath2Expr
{
    internal XPath2BinaryOp Op { get; } = op;
    internal XPath2Expr Left { get; } = left;
    internal XPath2Expr Right { get; } = right;
}

internal sealed class XPath2IfExpr(XPath2Expr condition, XPath2Expr thenExpr, XPath2Expr elseExpr) : XPath2Expr
{
    internal XPath2Expr Condition { get; } = condition;
    internal XPath2Expr ThenExpr { get; } = thenExpr;
    internal XPath2Expr ElseExpr { get; } = elseExpr;
}

[StructLayout(LayoutKind.Auto)]
internal readonly struct XPath2Binding(XPath2QNameRef name, XPath2Expr expression)
{
    internal XPath2QNameRef Name { get; } = name;
    internal XPath2Expr Expression { get; } = expression;
}

internal sealed class XPath2ForExpr(XPath2Binding[] bindings, XPath2Expr returnExpr) : XPath2Expr
{
    internal XPath2Binding[] Bindings { get; } = bindings;
    internal XPath2Expr ReturnExpr { get; } = returnExpr;
}

internal sealed class XPath2LetExpr(XPath2Binding[] bindings, XPath2Expr returnExpr) : XPath2Expr
{
    internal XPath2Binding[] Bindings { get; } = bindings;
    internal XPath2Expr ReturnExpr { get; } = returnExpr;
}

internal sealed class XPath2QuantifiedExpr(bool isEvery, XPath2Binding[] bindings, XPath2Expr satisfiesExpr) : XPath2Expr
{
    internal bool IsEvery { get; } = isEvery;
    internal XPath2Binding[] Bindings { get; } = bindings;
    internal XPath2Expr SatisfiesExpr { get; } = satisfiesExpr;
}

internal sealed class XPath2InstanceOfExpr(XPath2Expr operand, XPath2SequenceType targetType) : XPath2Expr
{
    internal XPath2Expr Operand { get; } = operand;
    internal XPath2SequenceType TargetType { get; } = targetType;
}

internal sealed class XPath2TreatAsExpr(XPath2Expr operand, XPath2SequenceType targetType) : XPath2Expr
{
    internal XPath2Expr Operand { get; } = operand;
    internal XPath2SequenceType TargetType { get; } = targetType;
}

internal sealed class XPath2CastExpr(XPath2Expr operand, XPath2SingleType targetType) : XPath2Expr
{
    internal XPath2Expr Operand { get; } = operand;
    internal XPath2SingleType TargetType { get; } = targetType;
}

internal sealed class XPath2CastableExpr(XPath2Expr operand, XPath2SingleType targetType) : XPath2Expr
{
    internal XPath2Expr Operand { get; } = operand;
    internal XPath2SingleType TargetType { get; } = targetType;
}

internal sealed class XPath2FunctionCallExpr(XPath2QNameRef name, XPath2Expr[] arguments) : XPath2Expr
{
    internal XPath2QNameRef Name { get; } = name;
    internal XPath2Expr[] Arguments { get; } = arguments;
}

internal sealed class XPath2FilterExpr(XPath2Expr primary, XPath2Expr[] predicates) : XPath2Expr
{
    internal XPath2Expr Primary { get; } = primary;
    internal XPath2Expr[] Predicates { get; } = predicates;
}

internal sealed class XPath2StepExpr(XPath2Axis axis, XPath2NodeTest nodeTest, XPath2Expr[] predicates) : XPath2Expr
{
    internal XPath2Axis Axis { get; } = axis;
    internal XPath2NodeTest NodeTest { get; } = nodeTest;
    internal XPath2Expr[] Predicates { get; } = predicates;
}

internal sealed class XPath2PathExpr(bool isAbsolute, XPath2Expr[] steps) : XPath2Expr
{
    internal bool IsAbsolute { get; } = isAbsolute;
    internal XPath2Expr[] Steps { get; } = steps;
}

internal static class XPath2AxisHelpers
{
    internal static bool IsReverseAxis(XPath2Axis axis) =>
        axis is XPath2Axis.Parent or XPath2Axis.Ancestor or XPath2Axis.AncestorOrSelf or XPath2Axis.Preceding or XPath2Axis.PrecedingSibling;
}
