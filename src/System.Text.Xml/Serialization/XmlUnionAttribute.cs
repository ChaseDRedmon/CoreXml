using System.Diagnostics.CodeAnalysis;
using System.Text.Xml.Internal;
using System.Text.Xml.Serialization.Metadata;

namespace System.Text.Xml.Serialization;

/// <summary>
/// Selects the XML wire representation for a C# 15 union or F# discriminated union contract.
/// </summary>
public enum XmlUnionRepresentation
{
    /// <summary>
    /// Wraps the active case inside a child element named by the case's XML expanded name
    /// (XSD <c>xs:choice</c> style). Supports scalars, objects, collections, and nested/recursive unions unambiguously.
    /// </summary>
    Tagged = 0,

    /// <summary>
    /// Writes a case discriminator attribute on the union element and emits the active case's content directly.
    /// Nested unions inside a discriminator-attribute union are not supported.
    /// </summary>
    DiscriminatorAttribute = 1,

    /// <summary>
    /// Writes the active case's content directly inside the union element without a wrapper tag or discriminator
    /// attribute, relying on a configured <see cref="XmlUnionTypeClassifier"/> (such as
    /// <see cref="XmlUnionStructuralClassifier"/>) to classify incoming XML.
    /// </summary>
    Unwrapped = 2
}

/// <summary>
/// Configures XML wire representation, discriminator naming, or a custom <see cref="XmlUnionTypeClassifier"/> /
/// <see cref="XmlUnionTypeClassifierFactory"/> for a C# 15 union or F# discriminated union type.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, AllowMultiple = false, Inherited = false)]
public sealed class XmlUnionAttribute : Attribute
{
    public XmlUnionRepresentation Representation { get; set; }

    [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)]
    public Type? TypeClassifier { get; set; }

    public string? DiscriminatorAttributeName { get; set; }

    public string? DiscriminatorNamespace { get; set; }
}

/// <summary>
/// Describes a single case of a C# 15 union contract in <see cref="XmlTypeInfo"/>.
/// </summary>
public sealed class XmlUnionCaseInfo
{
    public XmlUnionCaseInfo(Type caseType, string? name = null, string namespaceUri = "", bool isNullable = false)
    {
        ArgumentNullException.ThrowIfNull(caseType);
        ArgumentNullException.ThrowIfNull(namespaceUri);
        if (name is not null)
        {
            if (name.Length == 0 || !XmlNameCharacters.IsNCName(name.AsSpan()))
                XmlNameValidation.VerifyFourthEditionNCName(name);
        }

        CaseType = caseType;
        Name = name ?? string.Empty;
        NamespaceUri = namespaceUri;
        IsNullable = isNullable || Nullable.GetUnderlyingType(caseType) is not null;
    }

    public Type CaseType { get; }

    public string Name { get; }

    public string NamespaceUri { get; }

    public bool IsNullable { get; }

    internal XmlUnionCaseInfo WithResolvedName(string name, string namespaceUri) =>
        new(CaseType, name, namespaceUri, IsNullable);
}

/// <summary>Attribute snapshot observed on a union element during custom classification.</summary>
public readonly struct XmlUnionAttributeInfo : IEquatable<XmlUnionAttributeInfo>
{
    public XmlUnionAttributeInfo(string localName, string namespaceUri, string value)
    {
        ArgumentNullException.ThrowIfNull(localName);
        ArgumentNullException.ThrowIfNull(namespaceUri);
        ArgumentNullException.ThrowIfNull(value);
        LocalName = localName;
        NamespaceUri = namespaceUri;
        Value = value;
    }

    public string LocalName { get; }
    public string NamespaceUri { get; }
    public string Value { get; }

    public bool Equals(XmlUnionAttributeInfo other) =>
        string.Equals(LocalName, other.LocalName, StringComparison.Ordinal) &&
        string.Equals(NamespaceUri, other.NamespaceUri, StringComparison.Ordinal) &&
        string.Equals(Value, other.Value, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is XmlUnionAttributeInfo other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(LocalName, NamespaceUri, Value);

    public static bool operator ==(XmlUnionAttributeInfo left, XmlUnionAttributeInfo right) => left.Equals(right);

    public static bool operator !=(XmlUnionAttributeInfo left, XmlUnionAttributeInfo right) => !left.Equals(right);
}

/// <summary>Direct child element snapshot observed inside a union element during custom classification.</summary>
public readonly struct XmlUnionElementInfo : IEquatable<XmlUnionElementInfo>
{
    public XmlUnionElementInfo(string localName, string namespaceUri)
    {
        ArgumentNullException.ThrowIfNull(localName);
        ArgumentNullException.ThrowIfNull(namespaceUri);
        LocalName = localName;
        NamespaceUri = namespaceUri;
    }

    public string LocalName { get; }
    public string NamespaceUri { get; }

    public bool Equals(XmlUnionElementInfo other) =>
        string.Equals(LocalName, other.LocalName, StringComparison.Ordinal) &&
        string.Equals(NamespaceUri, other.NamespaceUri, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is XmlUnionElementInfo other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(LocalName, NamespaceUri);

    public static bool operator ==(XmlUnionElementInfo left, XmlUnionElementInfo right) => left.Equals(right);

    public static bool operator !=(XmlUnionElementInfo left, XmlUnionElementInfo right) => !left.Equals(right);
}

/// <summary>
/// Read-only structural snapshot of an incoming XML union element passed to <see cref="XmlUnionTypeClassifier"/>.
/// </summary>
public sealed class XmlUnionCandidateInfo
{
    public XmlUnionCandidateInfo(
        string localName,
        string namespaceUri,
        IReadOnlyList<XmlUnionAttributeInfo> attributes,
        IReadOnlyList<XmlUnionElementInfo> childElements,
        bool hasNonWhitespaceText,
        string? textValue)
    {
        ArgumentNullException.ThrowIfNull(localName);
        ArgumentNullException.ThrowIfNull(namespaceUri);
        ArgumentNullException.ThrowIfNull(attributes);
        ArgumentNullException.ThrowIfNull(childElements);
        LocalName = localName;
        NamespaceUri = namespaceUri;
        Attributes = attributes;
        ChildElements = childElements;
        HasNonWhitespaceText = hasNonWhitespaceText;
        TextValue = textValue;
    }

    public string LocalName { get; }
    public string NamespaceUri { get; }
    public IReadOnlyList<XmlUnionAttributeInfo> Attributes { get; }
    public IReadOnlyList<XmlUnionElementInfo> ChildElements { get; }
    public bool HasNonWhitespaceText { get; }
    public string? TextValue { get; }
}

/// <summary>Context describing the target union contract passed to classifiers and factories.</summary>
public sealed class XmlUnionClassifierContext
{
    public XmlUnionClassifierContext(Type unionType, IReadOnlyList<XmlUnionCaseInfo> cases, XmlSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(unionType);
        ArgumentNullException.ThrowIfNull(cases);
        ArgumentNullException.ThrowIfNull(options);
        UnionType = unionType;
        Cases = cases;
        Options = options;
    }

    public Type UnionType { get; }
    public IReadOnlyList<XmlUnionCaseInfo> Cases { get; }
    public XmlSerializerOptions Options { get; }
}

/// <summary>Selects a union case <see cref="Type"/> from an incoming <see cref="XmlUnionCandidateInfo"/>.</summary>
public abstract class XmlUnionTypeClassifier
{
    /// <summary>
    /// Returns the matching case <see cref="Type"/> from <see cref="XmlUnionClassifierContext.Cases"/>,
    /// or <see langword="null"/> if no case matches.
    /// </summary>
    public abstract Type? Classify(XmlUnionCandidateInfo candidate, XmlUnionClassifierContext context);
}

/// <summary>Factory that produces an <see cref="XmlUnionTypeClassifier"/> for eligible union contracts.</summary>
public abstract class XmlUnionTypeClassifierFactory
{
    public abstract bool CanClassify(XmlUnionClassifierContext context);

    public abstract XmlUnionTypeClassifier CreateClassifier(XmlUnionClassifierContext context);
}

/// <summary>
/// Built-in XML structural union classifier (the XML counterpart to <c>JsonUnionTypeStructuralClassifier</c>).
/// Classifies unwrapped XML union elements by comparing observed top-level attribute names, direct child element
/// names, required members, and scalar text presence against each declared case contract.
/// </summary>
public sealed class XmlUnionStructuralClassifier : XmlUnionTypeClassifierFactory
{
    public override bool CanClassify(XmlUnionClassifierContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Cases.Count > 0;
    }

    public override XmlUnionTypeClassifier CreateClassifier(XmlUnionClassifierContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new StructuralClassifierImpl(context);
    }

    private sealed class StructuralClassifierImpl : XmlUnionTypeClassifier
    {
        private readonly List<CaseShape> _shapes;
        private readonly StringComparison _nameComparison;

        public StructuralClassifierImpl(XmlUnionClassifierContext context)
        {
            _nameComparison = context.Options.PropertyNameCaseInsensitive
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;
            _shapes = new List<CaseShape>(context.Cases.Count);

            int scalarCount = 0;
            foreach (XmlUnionCaseInfo unionCase in context.Cases)
            {
                Type actual = Nullable.GetUnderlyingType(unionCase.CaseType) ?? unionCase.CaseType;
                if (Scalar.IsSupported(actual))
                {
                    scalarCount++;
                    _shapes.Add(CaseShape.ForScalar(unionCase.CaseType));
                    continue;
                }

                if (context.Options.GetCollection(actual).ItemType is not null)
                {
                    ThrowHelper.ThrowNotSupportedException(
                        $"XmlUnionStructuralClassifier does not support collection case '{unionCase.CaseType}' on union '{context.UnionType}'. Use Tagged or DiscriminatorAttribute representation or a custom XmlUnionTypeClassifier.");
                }

                XmlTypeInfo info = context.Options.GetTypeInfoCore(actual);
                if (info.IsUnion || info.PolymorphicBase is not null)
                {
                    ThrowHelper.ThrowNotSupportedException(
                        $"XmlUnionStructuralClassifier does not support nested union or polymorphic case '{unionCase.CaseType}' on union '{context.UnionType}'.");
                }

                _shapes.Add(CaseShape.ForObject(unionCase.CaseType, info, context.Options));
            }

            if (scalarCount > 1)
            {
                ThrowHelper.ThrowNotSupportedException(
                    $"XmlUnionStructuralClassifier cannot distinguish multiple unwrapped scalar cases on union '{context.UnionType}'. Use Tagged or DiscriminatorAttribute representation or a custom XmlUnionTypeClassifier.");
            }
        }

        public override Type? Classify(XmlUnionCandidateInfo candidate, XmlUnionClassifierContext context)
        {
            ArgumentNullException.ThrowIfNull(candidate);
            ArgumentNullException.ThrowIfNull(context);

            bool hasChildElements = candidate.ChildElements.Count > 0;
            bool hasNonXsiAttrs = HasNonReservedAttributes(candidate.Attributes);
            bool looksScalar = !hasChildElements && !hasNonXsiAttrs;

            Type? matched = null;
            int matchCount = 0;

            foreach (CaseShape shape in _shapes)
            {
                if (shape.IsScalar)
                {
                    if (looksScalar)
                    {
                        matched = shape.CaseType;
                        matchCount++;
                    }
                    continue;
                }

                if (shape.Matches(candidate, _nameComparison))
                {
                    matched = shape.CaseType;
                    matchCount++;
                }
            }

            if (matchCount == 1)
                return matched;

            if (matchCount > 1)
                ThrowHelper.ThrowXmlProcessingException(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Ambiguous XML union payload for '{context.UnionType}': matched {matchCount} cases."));

            return null;
        }

        private static bool HasNonReservedAttributes(IReadOnlyList<XmlUnionAttributeInfo> attributes)
        {
            for (int i = 0; i < attributes.Count; i++)
            {
                XmlUnionAttributeInfo attr = attributes[i];
                if (string.Equals(attr.NamespaceUri, "http://www.w3.org/2001/XMLSchema-instance", StringComparison.Ordinal) ||
                    string.Equals(attr.NamespaceUri, "http://www.w3.org/2000/xmlns/", StringComparison.Ordinal) ||
                    string.Equals(attr.NamespaceUri, "http://www.w3.org/XML/1998/namespace", StringComparison.Ordinal))
                {
                    continue;
                }
                return true;
            }
            return false;
        }

        private sealed class CaseShape
        {
            private readonly List<(string Name, string Ns, bool Required)> _attributes;
            private readonly List<(string Name, string Ns, bool Required)> _elements;
            private readonly bool _hasTextMember;
            private readonly bool _hasRequiredText;
            private readonly bool _disallowUnmapped;

            private CaseShape(Type caseType, bool isScalar,
                List<(string Name, string Ns, bool Required)> attributes,
                List<(string Name, string Ns, bool Required)> elements,
                bool hasTextMember, bool hasRequiredText, bool disallowUnmapped)
            {
                CaseType = caseType;
                IsScalar = isScalar;
                _attributes = attributes;
                _elements = elements;
                _hasTextMember = hasTextMember;
                _hasRequiredText = hasRequiredText;
                _disallowUnmapped = disallowUnmapped;
            }

            public Type CaseType { get; }
            public bool IsScalar { get; }

            public static CaseShape ForScalar(Type caseType) =>
                new(caseType, isScalar: true, [], [], hasTextMember: true, hasRequiredText: false, disallowUnmapped: false);

            public static CaseShape ForObject(Type caseType, XmlTypeInfo info, XmlSerializerOptions options)
            {
                var attrs = new List<(string, string, bool)>();
                var elems = new List<(string, string, bool)>();
                bool hasText = false;
                bool reqText = false;

                foreach (XmlPropertyInfo prop in info.Properties)
                {
                    if (prop.IgnoreCondition is XmlIgnoreCondition.Always or XmlIgnoreCondition.WhenReading)
                        continue;

                    if (prop.Kind == XmlMemberKind.Attribute)
                        attrs.Add((prop.Name, prop.NamespaceUri, prop.IsRequired));
                    else if (prop.Kind == XmlMemberKind.Text)
                    {
                        hasText = true;
                        reqText |= prop.IsRequired;
                    }
                    else
                        elems.Add((prop.Name, prop.NamespaceUri, prop.IsRequired));
                }

                bool disallow = (info.UnmappedMemberHandling ?? options.UnmappedMemberHandling) == XmlUnmappedMemberHandling.Disallow;
                return new CaseShape(caseType, isScalar: false, attrs, elems, hasText, reqText, disallow);
            }

            public bool Matches(XmlUnionCandidateInfo candidate, StringComparison nameComparison)
            {
                // All required attributes must be present.
                for (int i = 0; i < _attributes.Count; i++)
                {
                    if (!_attributes[i].Required) continue;
                    bool found = false;
                    for (int j = 0; j < candidate.Attributes.Count; j++)
                    {
                        if (NameMatches(candidate.Attributes[j].LocalName, candidate.Attributes[j].NamespaceUri, _attributes[i].Name, _attributes[i].Ns, nameComparison))
                        {
                            found = true;
                            break;
                        }
                    }
                    if (!found) return false;
                }

                // All required child elements must be present.
                for (int i = 0; i < _elements.Count; i++)
                {
                    if (!_elements[i].Required) continue;
                    bool found = false;
                    for (int j = 0; j < candidate.ChildElements.Count; j++)
                    {
                        if (NameMatches(candidate.ChildElements[j].LocalName, candidate.ChildElements[j].NamespaceUri, _elements[i].Name, _elements[i].Ns, nameComparison))
                        {
                            found = true;
                            break;
                        }
                    }
                    if (!found) return false;
                }

                if (_hasRequiredText && !candidate.HasNonWhitespaceText)
                    return false;

                // If non-whitespace text appears on an object without a [XmlText] member, reject.
                if (candidate.HasNonWhitespaceText && !_hasTextMember)
                    return false;

                // Unmapped attributes / elements eliminate the candidate (structural matching requires every
                // distinguishing member present in the payload to belong to the selected case when disambiguating,
                // and always eliminates unknown members under Disallow).
                int matchedObserved = 0;
                int totalObserved = 0;

                for (int j = 0; j < candidate.Attributes.Count; j++)
                {
                    XmlUnionAttributeInfo attr = candidate.Attributes[j];
                    if (string.Equals(attr.NamespaceUri, "http://www.w3.org/2001/XMLSchema-instance", StringComparison.Ordinal) ||
                        string.Equals(attr.NamespaceUri, "http://www.w3.org/2000/xmlns/", StringComparison.Ordinal) ||
                        string.Equals(attr.NamespaceUri, "http://www.w3.org/XML/1998/namespace", StringComparison.Ordinal))
                    {
                        continue;
                    }
                    totalObserved++;
                    bool known = false;
                    for (int i = 0; i < _attributes.Count; i++)
                    {
                        if (NameMatches(attr.LocalName, attr.NamespaceUri, _attributes[i].Name, _attributes[i].Ns, nameComparison))
                        {
                            known = true;
                            break;
                        }
                    }
                    if (known) matchedObserved++;
                    else return false;
                }

                for (int j = 0; j < candidate.ChildElements.Count; j++)
                {
                    XmlUnionElementInfo elem = candidate.ChildElements[j];
                    totalObserved++;
                    bool known = false;
                    for (int i = 0; i < _elements.Count; i++)
                    {
                        if (NameMatches(elem.LocalName, elem.NamespaceUri, _elements[i].Name, _elements[i].Ns, nameComparison))
                        {
                            known = true;
                            break;
                        }
                    }
                    if (known) matchedObserved++;
                    else return false;
                }

                if (_disallowUnmapped && matchedObserved != totalObserved)
                    return false;

                // An object with declared members should match at least one member when child/attr content is present.
                if (totalObserved > 0 && matchedObserved == 0)
                    return false;

                // Empty element without attributes or text only matches an object if it has no required members.
                return true;
            }

            private static bool NameMatches(string actualLocal, string actualNs, string expectedLocal, string expectedNs, StringComparison comparison) =>
                string.Equals(actualLocal, expectedLocal, comparison) &&
                string.Equals(actualNs, expectedNs, StringComparison.Ordinal);
        }
    }
}
