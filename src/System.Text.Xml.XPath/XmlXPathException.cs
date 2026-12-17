namespace System.Text.Xml.XPath;

/// <summary>Categorizes failures encountered during XPath 1.0 compilation or evaluation.</summary>
public enum XmlXPathFailureKind
{
    /// <summary>The XPath expression has invalid syntax or unsupported tokens.</summary>
    InvalidExpression = 1,

    /// <summary>A namespace prefix referenced in the expression is not bound in the namespace context.</summary>
    UnknownNamespacePrefix = 2,

    /// <summary>A variable reference could not be resolved from the evaluation context.</summary>
    UnknownVariable = 3,

    /// <summary>A function call references an unknown function.</summary>
    UnknownFunction = 4,

    /// <summary>A function call received an invalid number of arguments.</summary>
    InvalidArgumentCount = 5,

    /// <summary>An expression operand or function argument has an incompatible XPath value type.</summary>
    InvalidType = 6,

    /// <summary>An expression length, AST depth, recursion depth, step count, or node-set quota was exceeded.</summary>
    LimitExceeded = 7,
}

/// <summary>Exception thrown when compiling or evaluating an XPath 1.0 expression fails.</summary>
public sealed class XmlXPathException : Exception
{
    /// <summary>Gets the failure category.</summary>
    public XmlXPathFailureKind FailureKind { get; }

    /// <summary>Gets the stable machine-readable diagnostic code.</summary>
    public string FailureCode { get; }

    /// <summary>Gets the zero-based character position in the expression where the failure occurred, or -1 if not applicable.</summary>
    public int Position { get; }

    /// <summary>Initializes a new <see cref="XmlXPathException"/>.</summary>
    public XmlXPathException(
        XmlXPathFailureKind failureKind,
        string failureCode,
        string message,
        int position = -1,
        Exception? innerException = null)
        : base(message, innerException)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(failureCode);
        FailureKind = failureKind;
        FailureCode = failureCode;
        Position = position;
    }

    internal static XmlXPathException Create(
        XmlXPathFailureKind kind,
        string code,
        string message,
        int position = -1) =>
        new(kind, code, message, position);
}
