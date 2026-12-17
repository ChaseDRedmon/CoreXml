using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Text.Xml.Nodes;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;

namespace System.Text.Xml.Dom;

public readonly partial struct XmlElementView
{
    /// <summary>Gets this element's expanded name (local name and namespace URI).</summary>
    public XmlExpandedName Name => new(LocalName, NamespaceUri);

    /// <summary>Gets the concatenated descendant text value of this element (equivalent to <see cref="GetInnerText"/>).</summary>
    public string Value => GetInnerText();

    /// <summary>Returns the first immediate child element matching <paramref name="name"/>, or <see langword="null"/>.</summary>
    public XmlElementView? Element(XmlExpandedName name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return TryGetElement(name.Name, out XmlElementView matched, name.Namespace) ? matched : null;
    }

    /// <summary>Enumerates immediate child elements in document order without heap allocation.</summary>
    public ElementEnumerator Elements() => EnumerateElements();

    /// <summary>Enumerates immediate child elements matching <paramref name="name"/> in document order without heap allocation.</summary>
    public ElementEnumerator Elements(XmlExpandedName name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return EnumerateElements(name.Name, name.Namespace);
    }

    /// <summary>Enumerates all descendant elements in preorder document order without heap allocation.</summary>
    public DescendantEnumerator Descendants() => EnumerateDescendants(includeSelf: false);

    /// <summary>Enumerates descendant elements matching <paramref name="name"/> in preorder document order without heap allocation.</summary>
    public DescendantEnumerator Descendants(XmlExpandedName name)
    {
        ArgumentNullException.ThrowIfNull(name);
        XmlDocument doc = Document;
        return new DescendantEnumerator(doc, _index, doc.SubtreeEnd(_index) - 1, name.Name, name.Namespace, includeSelf: false);
    }

    /// <summary>Enumerates this element followed by all descendant elements in preorder document order without heap allocation.</summary>
    public DescendantEnumerator DescendantsAndSelf() => EnumerateDescendants(includeSelf: true);

    /// <summary>Enumerates this element and descendant elements matching <paramref name="name"/> in preorder document order without heap allocation.</summary>
    public DescendantEnumerator DescendantsAndSelf(XmlExpandedName name)
    {
        ArgumentNullException.ThrowIfNull(name);
        XmlDocument doc = Document;
        return new DescendantEnumerator(doc, _index, doc.SubtreeEnd(_index) - 1, name.Name, name.Namespace, includeSelf: true);
    }

    /// <summary>Enumerates ancestor elements from immediate parent up to root without heap allocation.</summary>
    public AncestorEnumerator Ancestors()
    {
        XmlDocument doc = Document;
        int start = doc.GetParent(_index) is { } p ? p.DocumentOrder : -1;
        return new AncestorEnumerator(doc, start, filterLocal: null, filterNs: null);
    }

    /// <summary>Enumerates ancestor elements matching <paramref name="name"/> from immediate parent up to root without heap allocation.</summary>
    public AncestorEnumerator Ancestors(XmlExpandedName name)
    {
        ArgumentNullException.ThrowIfNull(name);
        XmlDocument doc = Document;
        int start = doc.GetParent(_index) is { } p ? p.DocumentOrder : -1;
        return new AncestorEnumerator(doc, start, name.Name, name.Namespace);
    }

    /// <summary>Enumerates this element followed by its ancestor elements up to root without heap allocation.</summary>
    public AncestorEnumerator AncestorsAndSelf() =>
        new(Document, _index, filterLocal: null, filterNs: null);

    /// <summary>Enumerates this element and ancestor elements matching <paramref name="name"/> up to root without heap allocation.</summary>
    public AncestorEnumerator AncestorsAndSelf(XmlExpandedName name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return new AncestorEnumerator(Document, _index, name.Name, name.Namespace);
    }

    /// <summary>Enumerates sibling elements preceding this element in document order without heap allocation.</summary>
    public ElementEnumerator ElementsBeforeSelf() =>
        ElementsBeforeSelfCore(filterLocal: null, filterNs: null);

    /// <summary>Enumerates sibling elements preceding this element matching <paramref name="name"/> in document order without heap allocation.</summary>
    public ElementEnumerator ElementsBeforeSelf(XmlExpandedName name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return ElementsBeforeSelfCore(name.Name, name.Namespace);
    }

    private ElementEnumerator ElementsBeforeSelfCore(string? filterLocal, string? filterNs)
    {
        XmlDocument doc = Document;
        if (doc.GetParent(_index) is not { } parent)
            return default;
        return new ElementEnumerator(doc, parent.DocumentOrder, _index, filterLocal, filterNs);
    }

    /// <summary>Enumerates sibling elements following this element in document order without heap allocation.</summary>
    public ElementEnumerator ElementsAfterSelf() =>
        ElementsAfterSelfCore(filterLocal: null, filterNs: null);

    /// <summary>Enumerates sibling elements following this element matching <paramref name="name"/> in document order without heap allocation.</summary>
    public ElementEnumerator ElementsAfterSelf(XmlExpandedName name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return ElementsAfterSelfCore(name.Name, name.Namespace);
    }

    private ElementEnumerator ElementsAfterSelfCore(string? filterLocal, string? filterNs)
    {
        XmlDocument doc = Document;
        if (doc.GetParent(_index) is not { } parent)
            return default;
        // Start right at this element's SubtreeEndOrder (passing parentIndex = SubtreeEndOrder - 1 so cursor = SubtreeEndOrder).
        int startOrder = doc.SubtreeEnd(_index);
        return new ElementEnumerator(doc, startOrder - 1, doc.SubtreeEnd(parent.DocumentOrder) - 1, filterLocal, filterNs);
    }

    /// <summary>Returns the ordinary attribute matching <paramref name="name"/>, or <see langword="null"/> if absent.</summary>
    public XmlAttributeView? Attribute(XmlExpandedName name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return Document.TryGetAttributeView(_index, name.Name, name.Namespace, out XmlAttributeView attr) ? attr : null;
    }

    /// <summary>Enumerates all ordinary attributes of this element without heap allocation.</summary>
    public AttributeEnumerator Attributes() => EnumerateAttributes();

    /// <summary>Enumerates ordinary attributes matching <paramref name="name"/> without heap allocation.</summary>
    public AttributeEnumerator Attributes(XmlExpandedName name)
    {
        ArgumentNullException.ThrowIfNull(name);
        XmlDocument doc = Document;
        return new AttributeEnumerator(doc, _index, doc.SubtreeEnd(_index) - 1, name.Name, name.Namespace);
    }

    /// <summary>Enumerates immediate child nodes in document order without heap allocation.</summary>
    public NodeEnumerator Nodes() => EnumerateNodes();

    /// <summary>Parses <see cref="Value"/> as <typeparamref name="T"/> using XSD/XML scalar lexical rules.</summary>
    public T GetValue<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields)] T>() =>
        Scalar.Parse<T>(GetInnerText());

    /// <summary>Attempts to parse <see cref="Value"/> as <typeparamref name="T"/> using XSD/XML scalar lexical rules.</summary>
    public bool TryGetValue<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields)] T>(
        [MaybeNullWhen(false)] out T value) =>
        Scalar.TryParse(GetInnerText(), out value);

    /// <summary>Compares two read-only <see cref="XmlElementView"/> subtrees for structural equality.</summary>
    public static bool DeepEquals(XmlElementView left, XmlElementView right) =>
        XmlNodeEquality.DeepEquals(left, right);

    /// <summary>Compares a read-only <see cref="XmlElementView"/> and an editable <see cref="XmlElementNode"/> for structural equality.</summary>
    public static bool DeepEquals(XmlElementView view, XmlElementNode? node) =>
        XmlNodeEquality.DeepEquals(view, node);

    // -------------------------------------------------------------------------
    // Explicit Scalar Casts (C# lifted conversions also cover nullable T? from struct)
    // -------------------------------------------------------------------------

    /// <summary>Explicitly converts this element view to its concatenated text value.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<string>() / Value is provided.")]
    public static explicit operator string(XmlElementView element) => element.GetInnerText();

    /// <summary>Explicitly converts a nullable element view to its text value, or <see langword="null"/> if absent.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<string>() / Value is provided.")]
    public static explicit operator string?(XmlElementView? element) => element?.GetInnerText();

    /// <summary>Explicitly parses an element view's text as a <see cref="bool"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<bool>() is provided.")]
    public static explicit operator bool(XmlElementView element) => Scalar.Parse<bool>(element.GetInnerText());
    /// <summary>Explicitly parses an element view's text as an <see cref="int"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<int>() is provided.")]
    public static explicit operator int(XmlElementView element) => Scalar.Parse<int>(element.GetInnerText());
    /// <summary>Explicitly parses an element view's text as a <see cref="uint"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<uint>() is provided.")]
    public static explicit operator uint(XmlElementView element) => Scalar.Parse<uint>(element.GetInnerText());
    /// <summary>Explicitly parses an element view's text as a <see cref="long"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<long>() is provided.")]
    public static explicit operator long(XmlElementView element) => Scalar.Parse<long>(element.GetInnerText());
    /// <summary>Explicitly parses an element view's text as a <see cref="ulong"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<ulong>() is provided.")]
    public static explicit operator ulong(XmlElementView element) => Scalar.Parse<ulong>(element.GetInnerText());
    /// <summary>Explicitly parses an element view's text as a <see cref="float"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<float>() is provided.")]
    public static explicit operator float(XmlElementView element) => Scalar.Parse<float>(element.GetInnerText());
    /// <summary>Explicitly parses an element view's text as a <see cref="double"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<double>() is provided.")]
    public static explicit operator double(XmlElementView element) => Scalar.Parse<double>(element.GetInnerText());
    /// <summary>Explicitly parses an element view's text as a <see cref="decimal"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<decimal>() is provided.")]
    public static explicit operator decimal(XmlElementView element) => Scalar.Parse<decimal>(element.GetInnerText());
    /// <summary>Explicitly parses an element view's text as a <see cref="DateTime"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<DateTime>() is provided.")]
    public static explicit operator DateTime(XmlElementView element) => Scalar.Parse<DateTime>(element.GetInnerText());
    /// <summary>Explicitly parses an element view's text as a <see cref="DateTimeOffset"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<DateTimeOffset>() is provided.")]
    public static explicit operator DateTimeOffset(XmlElementView element) => Scalar.Parse<DateTimeOffset>(element.GetInnerText());
    /// <summary>Explicitly parses an element view's text as a <see cref="TimeSpan"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<TimeSpan>() is provided.")]
    public static explicit operator TimeSpan(XmlElementView element) => Scalar.Parse<TimeSpan>(element.GetInnerText());
    /// <summary>Explicitly parses an element view's text as a <see cref="Guid"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<Guid>() is provided.")]
    public static explicit operator Guid(XmlElementView element) => Scalar.Parse<Guid>(element.GetInnerText());
    /// <summary>Explicitly parses an element view's text as a <see cref="DateOnly"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<DateOnly>() is provided.")]
    public static explicit operator DateOnly(XmlElementView element) => Scalar.Parse<DateOnly>(element.GetInnerText());
    /// <summary>Explicitly parses an element view's text as a <see cref="TimeOnly"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<TimeOnly>() is provided.")]
    public static explicit operator TimeOnly(XmlElementView element) => Scalar.Parse<TimeOnly>(element.GetInnerText());

    // -------------------------------------------------------------------------
    // XmlSerializer Bridge
    // -------------------------------------------------------------------------

    /// <summary>Deserializes this element subtree into <typeparamref name="T"/> using reflection or configured <paramref name="options"/>.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public T? Deserialize<T>(XmlSerializerOptions? options = null) =>
        XmlSerializer.DeserializeView<T>(this, options);

    /// <summary>Deserializes this element subtree into <paramref name="returnType"/> using reflection or configured <paramref name="options"/>.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public object? Deserialize(Type returnType, XmlSerializerOptions? options = null) =>
        XmlSerializer.DeserializeView(this, returnType, options);

    /// <summary>Deserializes this element subtree into <typeparamref name="T"/> with an explicit root override.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public T? Deserialize<T>(XmlRootOverride rootOverride, XmlSerializerOptions? options = null) =>
        XmlSerializer.DeserializeView<T>(this, rootOverride, options);

    /// <summary>Deserializes this element subtree into <typeparamref name="T"/> using explicit metadata.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public T? Deserialize<T>(XmlSerializerOptions options, XmlTypeInfo<T> typeInfo) =>
        XmlSerializer.DeserializeView(this, options, typeInfo);

    /// <summary>Deserializes this element subtree using explicit metadata.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public object? Deserialize(XmlSerializerOptions options, XmlTypeInfo typeInfo) =>
        XmlSerializer.DeserializeView(this, options, typeInfo);

    /// <summary>Deserializes this element subtree into <typeparamref name="T"/> using a source-generated <see cref="XmlSerializerContext"/> (AOT-safe).</summary>
    public T? Deserialize<T>(XmlSerializerContext context) =>
        XmlSerializer.DeserializeView<T>(this, context);

    /// <summary>Deserializes this element subtree into <paramref name="returnType"/> using a source-generated <see cref="XmlSerializerContext"/> (AOT-safe).</summary>
    public object? Deserialize(Type returnType, XmlSerializerContext context) =>
        XmlSerializer.DeserializeView(this, returnType, context);

    /// <summary>Deserializes this element subtree into <typeparamref name="T"/> using a source-generated <see cref="XmlSerializerContext"/> and root override (AOT-safe).</summary>
    public T? Deserialize<T>(XmlRootOverride rootOverride, XmlSerializerContext context) =>
        XmlSerializer.DeserializeView<T>(this, rootOverride, context);

    /// <summary>Zero-allocation enumerator over ancestor elements from nearest parent up to document root.</summary>
    [StructLayout(LayoutKind.Auto)]
    public struct AncestorEnumerator : IEnumerable<XmlElementView>, IEnumerator<XmlElementView>
    {
        private readonly XmlDocument? _document;
        private readonly int _startIndex;
        private readonly string? _filterLocal;
        private readonly string? _filterNs;
        private int _cursor;
        private int _currentIndex;

        internal AncestorEnumerator(XmlDocument document, int startIndex, string? filterLocal, string? filterNs)
        {
            _document = document;
            _startIndex = startIndex;
            _filterLocal = filterLocal;
            _filterNs = filterNs;
            _cursor = startIndex;
            _currentIndex = -1;
        }

        /// <summary>Gets the element at the current position of the enumerator.</summary>
        public readonly XmlElementView Current =>
            _document is not null && _currentIndex >= 0 ? new XmlElementView(_document, _currentIndex) : default;

        readonly object IEnumerator.Current => Current;

        /// <summary>Returns a fresh enumerator for foreach iteration.</summary>
        public readonly AncestorEnumerator GetEnumerator() =>
            _document is not null ? new AncestorEnumerator(_document, _startIndex, _filterLocal, _filterNs) : default;

        readonly IEnumerator<XmlElementView> IEnumerable<XmlElementView>.GetEnumerator() => GetEnumerator();
        readonly IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        /// <summary>Advances the enumerator to the next matching ancestor element.</summary>
        public bool MoveNext()
        {
            if (_document is null || _cursor < 0) return false;
            return _document.TryAdvanceAncestor(ref _cursor, _filterLocal, _filterNs, out _currentIndex);
        }

        /// <summary>Resets the enumerator to its initial position.</summary>
        public void Reset()
        {
            _cursor = _startIndex;
            _currentIndex = -1;
        }

        /// <inheritdoc />
        public readonly void Dispose() { }
    }
}

public readonly partial struct XmlAttributeView
{
    /// <summary>Gets this attribute's expanded name (local name and namespace URI).</summary>
    public XmlExpandedName Name => new(LocalName, NamespaceUri);

    /// <summary>Parses <see cref="Value"/> as <typeparamref name="T"/> using XSD/XML scalar lexical rules.</summary>
    public T GetValue<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields)] T>() =>
        Scalar.Parse<T>(Value);

    /// <summary>Attempts to parse <see cref="Value"/> as <typeparamref name="T"/> using XSD/XML scalar lexical rules.</summary>
    public bool TryGetValue<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields)] T>(
        [MaybeNullWhen(false)] out T value) =>
        Scalar.TryParse(Value, out value);

    /// <summary>Explicitly converts this attribute view to its value string.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<string>() / Value is provided.")]
    public static explicit operator string(XmlAttributeView attribute) => attribute.Value;

    /// <summary>Explicitly converts a nullable attribute view to its value string, or <see langword="null"/> if absent.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<string>() / Value is provided.")]
    public static explicit operator string?(XmlAttributeView? attribute) => attribute?.Value;

    /// <summary>Explicitly parses an attribute view's value as a <see cref="bool"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<bool>() is provided.")]
    public static explicit operator bool(XmlAttributeView attribute) => Scalar.Parse<bool>(attribute.Value);
    /// <summary>Explicitly parses an attribute view's value as an <see cref="int"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<int>() is provided.")]
    public static explicit operator int(XmlAttributeView attribute) => Scalar.Parse<int>(attribute.Value);
    /// <summary>Explicitly parses an attribute view's value as a <see cref="uint"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<uint>() is provided.")]
    public static explicit operator uint(XmlAttributeView attribute) => Scalar.Parse<uint>(attribute.Value);
    /// <summary>Explicitly parses an attribute view's value as a <see cref="long"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<long>() is provided.")]
    public static explicit operator long(XmlAttributeView attribute) => Scalar.Parse<long>(attribute.Value);
    /// <summary>Explicitly parses an attribute view's value as a <see cref="ulong"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<ulong>() is provided.")]
    public static explicit operator ulong(XmlAttributeView attribute) => Scalar.Parse<ulong>(attribute.Value);
    /// <summary>Explicitly parses an attribute view's value as a <see cref="float"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<float>() is provided.")]
    public static explicit operator float(XmlAttributeView attribute) => Scalar.Parse<float>(attribute.Value);
    /// <summary>Explicitly parses an attribute view's value as a <see cref="double"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<double>() is provided.")]
    public static explicit operator double(XmlAttributeView attribute) => Scalar.Parse<double>(attribute.Value);
    /// <summary>Explicitly parses an attribute view's value as a <see cref="decimal"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<decimal>() is provided.")]
    public static explicit operator decimal(XmlAttributeView attribute) => Scalar.Parse<decimal>(attribute.Value);
    /// <summary>Explicitly parses an attribute view's value as a <see cref="DateTime"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<DateTime>() is provided.")]
    public static explicit operator DateTime(XmlAttributeView attribute) => Scalar.Parse<DateTime>(attribute.Value);
    /// <summary>Explicitly parses an attribute view's value as a <see cref="DateTimeOffset"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<DateTimeOffset>() is provided.")]
    public static explicit operator DateTimeOffset(XmlAttributeView attribute) => Scalar.Parse<DateTimeOffset>(attribute.Value);
    /// <summary>Explicitly parses an attribute view's value as a <see cref="TimeSpan"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<TimeSpan>() is provided.")]
    public static explicit operator TimeSpan(XmlAttributeView attribute) => Scalar.Parse<TimeSpan>(attribute.Value);
    /// <summary>Explicitly parses an attribute view's value as a <see cref="Guid"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<Guid>() is provided.")]
    public static explicit operator Guid(XmlAttributeView attribute) => Scalar.Parse<Guid>(attribute.Value);
    /// <summary>Explicitly parses an attribute view's value as a <see cref="DateOnly"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<DateOnly>() is provided.")]
    public static explicit operator DateOnly(XmlAttributeView attribute) => Scalar.Parse<DateOnly>(attribute.Value);
    /// <summary>Explicitly parses an attribute view's value as a <see cref="TimeOnly"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<TimeOnly>() is provided.")]
    public static explicit operator TimeOnly(XmlAttributeView attribute) => Scalar.Parse<TimeOnly>(attribute.Value);
}
