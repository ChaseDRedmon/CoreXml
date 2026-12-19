namespace System.Text.Xml.Svg.Sanitizer;

/// <summary>
/// Categorizes a non-fatal modification recorded during SVG sanitization.
/// </summary>
public enum SvgSanitizationFindingKind
{
    /// <summary>An XML comment was stripped.</summary>
    CommentStripped = 1,

    /// <summary>An XML processing instruction (such as <c>&lt;?xml-stylesheet?&gt;</c>) was stripped.</summary>
    ProcessingInstructionStripped = 2,

    /// <summary>A disallowed or unknown element and its subtree were stripped.</summary>
    ElementStripped = 3,

    /// <summary>A disallowed, unknown, or event-handler attribute was stripped.</summary>
    AttributeStripped = 4,

    /// <summary>An unsafe or disallowed URI attribute value was blocked and stripped.</summary>
    UriBlocked = 5,

    /// <summary>A disallowed or unsafe CSS declaration property was stripped.</summary>
    CssPropertyStripped = 6,

    /// <summary>A disallowed or malformed CSS rule or at-rule was stripped.</summary>
    CssRuleStripped = 7,

    /// <summary>A <c>&lt;style&gt;</c> element was stripped.</summary>
    StyleElementStripped = 8,

    /// <summary>An XML declaration was stripped during canonical UTF-8 re-serialization.</summary>
    XmlDeclarationStripped = 9,
}

/// <summary>
/// Describes a single item stripped or blocked by <see cref="SvgSanitizer"/>.
/// </summary>
/// <param name="Kind">The kind of sanitization action performed.</param>
/// <param name="Name">The element, attribute, target, or CSS property name associated with the finding.</param>
/// <param name="Reason">A concise explanation of why the item was stripped or blocked.</param>
public readonly record struct SvgSanitizationFinding(
    SvgSanitizationFindingKind Kind,
    string Name,
    string Reason);

/// <summary>
/// Summarizes all sanitization actions, counts, and <c>&lt;use&gt;</c> expansion statistics for a sanitized SVG document.
/// </summary>
public sealed class SvgSanitizationReport
{
    internal SvgSanitizationReport(
        IReadOnlyList<SvgSanitizationFinding> findings,
        int strippedElementCount,
        int strippedAttributeCount,
        int strippedCommentCount,
        int strippedProcessingInstructionCount,
        int blockedUriCount,
        int strippedCssCount,
        int sanitizedByteCount,
        int expandedUseInstanceCount,
        int maxObservedUseDepth)
    {
        Findings = findings;
        StrippedElementCount = strippedElementCount;
        StrippedAttributeCount = strippedAttributeCount;
        StrippedCommentCount = strippedCommentCount;
        StrippedProcessingInstructionCount = strippedProcessingInstructionCount;
        BlockedUriCount = blockedUriCount;
        StrippedCssCount = strippedCssCount;
        SanitizedByteCount = sanitizedByteCount;
        ExpandedUseInstanceCount = expandedUseInstanceCount;
        MaxObservedUseDepth = maxObservedUseDepth;
    }

    /// <summary>Gets the recorded findings (bounded by <see cref="SvgSanitizerOptions.MaxFindings"/>).</summary>
    public IReadOnlyList<SvgSanitizationFinding> Findings { get; }

    /// <summary>Gets the total number of stripped elements.</summary>
    public int StrippedElementCount { get; }

    /// <summary>Gets the total number of stripped attributes (excluding blocked URIs).</summary>
    public int StrippedAttributeCount { get; }

    /// <summary>Gets the total number of stripped comments.</summary>
    public int StrippedCommentCount { get; }

    /// <summary>Gets the total number of stripped processing instructions.</summary>
    public int StrippedProcessingInstructionCount { get; }

    /// <summary>Gets the total number of blocked URI attribute values.</summary>
    public int BlockedUriCount { get; }

    /// <summary>Gets the total number of stripped CSS declarations and rules.</summary>
    public int StrippedCssCount { get; }

    /// <summary>Gets the UTF-8 byte length of the sanitized SVG output.</summary>
    public int SanitizedByteCount { get; }

    /// <summary>Gets the total expanded <c>&lt;use&gt;</c> instance count observed for the document.</summary>
    public int ExpandedUseInstanceCount { get; }

    /// <summary>Gets the maximum <c>&lt;use&gt;</c> nesting depth observed in the document.</summary>
    public int MaxObservedUseDepth { get; }
}
