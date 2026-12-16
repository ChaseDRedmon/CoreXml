using System.Collections.Immutable;

namespace System.Text.Xml.Cryptography;

/// <summary>Describes the exact expected XML target element and structural position to authenticate.</summary>
public sealed class XmlTargetSelector
{
    /// <summary>Selects the whole XML document root (<c>URI=""</c>) without restricting the root element name.</summary>
    public static XmlTargetSelector WholeDocument { get; } = new(
        isWholeDocument: true,
        elementName: null,
        idAttributeRule: null,
        expectedAncestorPath: []);

    /// <summary>Gets whether the selector targets the whole document root (<c>URI=""</c>).</summary>
    public bool IsWholeDocument { get; }

    /// <summary>Gets the expected target element expanded name, or <see langword="null"/> when unconstrained for <see cref="WholeDocument"/>.</summary>
    public XmlExpandedName? ElementName { get; }

    /// <summary>Gets the exact ID attribute rule when selecting an identified element, or <see langword="null"/> for whole-document targets.</summary>
    public XmlIdAttributeRule? IdAttributeRule { get; }

    /// <summary>
    /// Gets the required ancestor path from the document root down to the target's immediate parent.
    /// Empty for root elements.
    /// </summary>
    public IReadOnlyList<XmlExpandedName> ExpectedAncestorPath => _expectedAncestorPath;

    private readonly ImmutableArray<XmlExpandedName> _expectedAncestorPath;

    private XmlTargetSelector(
        bool isWholeDocument,
        XmlExpandedName? elementName,
        XmlIdAttributeRule? idAttributeRule,
        ImmutableArray<XmlExpandedName> expectedAncestorPath)
    {
        IsWholeDocument = isWholeDocument;
        ElementName = elementName;
        IdAttributeRule = idAttributeRule;
        _expectedAncestorPath = expectedAncestorPath;
    }

    /// <summary>Creates a whole-document target selector requiring a specific root element expanded name.</summary>
    public static XmlTargetSelector ForWholeDocument(XmlExpandedName expectedRootName)
    {
        ArgumentNullException.ThrowIfNull(expectedRootName);
        if (string.IsNullOrWhiteSpace(expectedRootName.Name))
            throw new ArgumentException("Expected root element name cannot be empty.", nameof(expectedRootName));
        return new(isWholeDocument: true, expectedRootName, idAttributeRule: null, expectedAncestorPath: []);
    }

    /// <summary>
    /// Creates a target selector binding a unique element at an exact ancestor path without requiring an ID attribute
    /// (for example, locating <c>wsse:Security</c> as a signature placement container or <c>s:Body</c> for XML Encryption).
    /// Same-document <c>#ID</c> XMLDSig references still require <see cref="ForIdentifiedElement"/>.
    /// </summary>
    public static XmlTargetSelector ForElement(
        XmlExpandedName elementName,
        IEnumerable<XmlExpandedName>? expectedAncestorPath = null)
    {
        ArgumentNullException.ThrowIfNull(elementName);
        if (string.IsNullOrWhiteSpace(elementName.Name))
            throw new ArgumentException("Target element name cannot be empty.", nameof(elementName));

        var ancestors = ImmutableArray.CreateBuilder<XmlExpandedName>();
        if (expectedAncestorPath is not null)
        {
            foreach (XmlExpandedName ancestor in expectedAncestorPath)
            {
                if (ancestor is null || string.IsNullOrWhiteSpace(ancestor.Name))
                    throw new ArgumentException("Expected ancestor path cannot contain null or empty element names.", nameof(expectedAncestorPath));
                ancestors.Add(ancestor);
            }
        }

        return new(isWholeDocument: false, elementName, idAttributeRule: null, ancestors.ToImmutable());
    }

    /// <summary>Creates a target selector binding a unique identified element at an exact ancestor path.</summary>
    public static XmlTargetSelector ForIdentifiedElement(
        XmlExpandedName elementName,
        XmlIdAttributeRule idAttributeRule,
        IEnumerable<XmlExpandedName>? expectedAncestorPath = null)
    {
        ArgumentNullException.ThrowIfNull(elementName);
        ArgumentNullException.ThrowIfNull(idAttributeRule);
        if (string.IsNullOrWhiteSpace(elementName.Name))
            throw new ArgumentException("Target element name cannot be empty.", nameof(elementName));

        var ancestors = ImmutableArray.CreateBuilder<XmlExpandedName>();
        if (expectedAncestorPath is not null)
        {
            foreach (XmlExpandedName ancestor in expectedAncestorPath)
            {
                if (ancestor is null || string.IsNullOrWhiteSpace(ancestor.Name))
                    throw new ArgumentException("Expected ancestor path cannot contain null or empty element names.", nameof(expectedAncestorPath));
                ancestors.Add(ancestor);
            }
        }

        return new(isWholeDocument: false, elementName, idAttributeRule, ancestors.ToImmutable());
    }
}
