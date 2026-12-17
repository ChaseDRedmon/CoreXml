using System.Text.Xml.Nodes;

namespace System.Text.Xml.Serialization.Metadata;

/// <summary>Selects how an ordered mixed-content member stores interleaved text and child XML nodes.</summary>
public enum XmlMixedContentKind
{
    /// <summary>Stores plain text as <see cref="string"/> interleaved with typed element branch instances (and optional <see cref="XmlElementNode"/> wildcards).</summary>
    TypedChoice = 0,

    /// <summary>Stores all child content in document order as <see cref="XmlNode"/> instances (<see cref="XmlTextNode"/>, <see cref="XmlCDataNode"/>, <see cref="XmlElementNode"/>, <see cref="XmlCommentNode"/>, <see cref="XmlProcessingInstructionNode"/>).</summary>
    NodeList = 1
}

/// <summary>Immutable metadata describing an ordered mixed-content slot on an <see cref="XmlTypeInfo"/>.</summary>
public sealed class XmlMixedContentInfo
{
    private readonly XmlChoiceBranch[] _branches;
    private readonly Dictionary<(string Name, string Namespace), XmlChoiceBranch>? _readByExpanded;
    private readonly Dictionary<(string Name, string Namespace), XmlChoiceBranch>? _readByExpandedIgnoreCase;
    private readonly Dictionary<Type, XmlChoiceBranch>? _writeByType;

    internal readonly Func<object> CreateBuilder;
    internal readonly Action<object, object?> AddItem;
    internal readonly Func<object, object> CompleteBuilder;

    /// <summary>The mixed-content representation kind.</summary>
    public XmlMixedContentKind Kind { get; }

    /// <summary>The declared CLR type of the mixed-content property or field.</summary>
    public Type MemberType { get; }

    /// <summary>Reads the mixed-content collection from the owning contract instance.</summary>
    public Func<object, object?> Get { get; }

    /// <summary>Assigns the deserialized mixed-content collection to the owning contract instance, if writable.</summary>
    public Action<object, object?>? Set { get; }

    /// <summary>The allowlisted typed element branches for <see cref="XmlMixedContentKind.TypedChoice"/>, or empty for <see cref="XmlMixedContentKind.NodeList"/>.</summary>
    public IReadOnlyList<XmlChoiceBranch> Branches => _branches;

    /// <summary>Whether unmapped child elements are captured/emitted as <see cref="XmlElementNode"/> entries alongside declared branches.</summary>
    public bool AllowsAnyElement { get; }

    private XmlMixedContentInfo(
        XmlMixedContentKind kind,
        Type memberType,
        Func<object, object?> get,
        Action<object, object?>? set,
        XmlChoiceBranch[] branches,
        bool allowsAnyElement,
        Func<object> createBuilder,
        Action<object, object?> addItem,
        Func<object, object> completeBuilder)
    {
        Kind = kind;
        MemberType = memberType;
        Get = get;
        Set = set;
        _branches = branches;
        AllowsAnyElement = allowsAnyElement;
        CreateBuilder = createBuilder;
        AddItem = addItem;
        CompleteBuilder = completeBuilder;

        if (kind == XmlMixedContentKind.TypedChoice && branches.Length > 0)
        {
            _readByExpanded = new Dictionary<(string, string), XmlChoiceBranch>(branches.Length);
            _readByExpandedIgnoreCase = new Dictionary<(string, string), XmlChoiceBranch>(branches.Length, CaseInsensitiveExpandedNameComparer.Instance);
            _writeByType = new Dictionary<Type, XmlChoiceBranch>(branches.Length);
            for (int i = 0; i < branches.Length; i++)
            {
                XmlChoiceBranch branch = branches[i];
                if (branch.Type == typeof(string))
                    throw new InvalidOperationException("Mixed-content [XmlElement] branches cannot use 'string' because plain text is represented as 'string'; wrap inline text elements in a typed class with [XmlText] or use XmlNode mixed content.");
                if (allowsAnyElement && branch.Type == typeof(XmlElementNode))
                    throw new InvalidOperationException("Mixed-content [XmlElement] branches cannot declare XmlElementNode when [XmlAnyElement] is also enabled.");
                if (!_readByExpanded.TryAdd((branch.Name, branch.NamespaceUri), branch))
                    throw new InvalidOperationException($"Duplicate mixed-content element branch '{{{branch.NamespaceUri}}}{branch.Name}'.");
                _readByExpandedIgnoreCase.TryAdd((branch.Name, branch.NamespaceUri), branch);
                if (!_writeByType.TryAdd(branch.Type, branch))
                    throw new InvalidOperationException($"Duplicate mixed-content branch type '{branch.Type}'.");
            }
        }
    }

    /// <summary>Creates AOT-safe metadata for an ordered typed-choice mixed-content member (<c>List&lt;object&gt;</c>, <c>object[]</c>, or compatible interface).</summary>
    public static XmlMixedContentInfo CreateTypedChoice(
        Type memberType,
        Func<object, object?> get,
        Action<object, object?>? set,
        IEnumerable<XmlChoiceBranch> branches,
        bool allowsAnyElement = false)
    {
        ArgumentNullException.ThrowIfNull(memberType);
        ArgumentNullException.ThrowIfNull(get);
        ArgumentNullException.ThrowIfNull(branches);

        XmlChoiceBranch[] branchArray = branches as XmlChoiceBranch[] ?? branches.ToArray();
        for (int i = 0; i < branchArray.Length; i++)
            ArgumentNullException.ThrowIfNull(branchArray[i], nameof(branches));

        if (branchArray.Length == 0 && !allowsAnyElement)
            throw new InvalidOperationException("Typed-choice mixed content requires at least one [XmlElement] branch or [XmlAnyElement].");

        bool isArray = ResolveObjectCollectionKind(memberType);
        return new XmlMixedContentInfo(
            XmlMixedContentKind.TypedChoice,
            memberType,
            get,
            set,
            branchArray,
            allowsAnyElement,
            static () => new List<object>(),
            static (builder, item) => ((List<object>)builder).Add(item!),
            isArray ? static builder => ((List<object>)builder).ToArray() : static builder => builder);
    }

    /// <summary>Creates AOT-safe metadata for an ordered <see cref="XmlNode"/> mixed-content member (<c>List&lt;XmlNode&gt;</c>, <c>XmlNode[]</c>, or compatible interface).</summary>
    public static XmlMixedContentInfo CreateNodeList(
        Type memberType,
        Func<object, object?> get,
        Action<object, object?>? set)
    {
        ArgumentNullException.ThrowIfNull(memberType);
        ArgumentNullException.ThrowIfNull(get);

        bool isArray = ResolveNodeCollectionKind(memberType);
        return new XmlMixedContentInfo(
            XmlMixedContentKind.NodeList,
            memberType,
            get,
            set,
            [],
            allowsAnyElement: false,
            static () => new List<XmlNode>(),
            static (builder, item) => ((List<XmlNode>)builder).Add((XmlNode)item!),
            isArray ? static builder => ((List<XmlNode>)builder).ToArray() : static builder => builder);
    }

    internal static bool IsSupportedTypedChoiceCollectionType(Type type) =>
        type == typeof(object[]) ||
        type == typeof(List<object>) ||
        type == typeof(IList<object>) ||
        type == typeof(ICollection<object>) ||
        type == typeof(IReadOnlyList<object>) ||
        type == typeof(IReadOnlyCollection<object>) ||
        type == typeof(IEnumerable<object>);

    internal static bool IsSupportedNodeListCollectionType(Type type) =>
        type == typeof(XmlNode[]) ||
        type == typeof(List<XmlNode>) ||
        type == typeof(IList<XmlNode>) ||
        type == typeof(ICollection<XmlNode>) ||
        type == typeof(IReadOnlyList<XmlNode>) ||
        type == typeof(IReadOnlyCollection<XmlNode>) ||
        type == typeof(IEnumerable<XmlNode>);

    private static bool ResolveObjectCollectionKind(Type memberType)
    {
        if (memberType == typeof(object[])) return true;
        if (IsSupportedTypedChoiceCollectionType(memberType)) return false;
        throw new NotSupportedException($"Typed-choice mixed-content member type '{memberType}' must be object[], List<object>, or a standard object collection interface.");
    }

    private static bool ResolveNodeCollectionKind(Type memberType)
    {
        if (memberType == typeof(XmlNode[])) return true;
        if (IsSupportedNodeListCollectionType(memberType)) return false;
        throw new NotSupportedException($"XmlNode mixed-content member type '{memberType}' must be XmlNode[], List<XmlNode>, or a standard XmlNode collection interface.");
    }

    internal bool TryMatchRead(string localName, string namespaceUri, string? defaultElementNamespace, bool caseInsensitive, out XmlChoiceBranch? branch)
    {
        branch = null;
        if (_readByExpanded is null) return false;
        Dictionary<(string, string), XmlChoiceBranch> map = caseInsensitive ? _readByExpandedIgnoreCase! : _readByExpanded;
        if (!string.IsNullOrEmpty(defaultElementNamespace))
        {
            if (string.Equals(namespaceUri, defaultElementNamespace, StringComparison.Ordinal))
            {
                return map.TryGetValue((localName, namespaceUri), out branch) ||
                       map.TryGetValue((localName, string.Empty), out branch);
            }
            if (namespaceUri.Length == 0)
                return false;
        }
        return map.TryGetValue((localName, namespaceUri), out branch);
    }

    internal bool TryMatchWrite(Type runtimeType, out XmlChoiceBranch? branch)
    {
        branch = null;
        if (_writeByType is null) return false;
        if (_writeByType.TryGetValue(runtimeType, out branch))
            return true;
        // Fallback for assignable derived branch types (e.g. polymorphic base branch).
        for (int i = 0; i < _branches.Length; i++)
        {
            if (_branches[i].Type.IsAssignableFrom(runtimeType))
            {
                branch = _branches[i];
                return true;
            }
        }
        return false;
    }

    private sealed class CaseInsensitiveExpandedNameComparer : IEqualityComparer<(string Name, string Namespace)>
    {
        internal static readonly CaseInsensitiveExpandedNameComparer Instance = new();

        public bool Equals((string Name, string Namespace) x, (string Name, string Namespace) y) =>
            string.Equals(x.Name, y.Name, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(x.Namespace, y.Namespace, StringComparison.Ordinal);

        public int GetHashCode((string Name, string Namespace) obj) =>
            HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Name),
                StringComparer.Ordinal.GetHashCode(obj.Namespace));
    }
}

public partial class XmlTypeInfo
{
    /// <summary>Gets the ordered mixed-content configuration for this contract, if configured.</summary>
    public XmlMixedContentInfo? MixedContent { get; }

    internal bool HasMixedContent => MixedContent is not null;

    private XmlTypeInfo(XmlTypeInfo source, XmlMixedContentInfo mixedContent) : this(source)
    {
        MixedContent = mixedContent;
        SerializeHandler = null;
    }

    /// <summary>Returns an immutable copy configured with an ordered mixed-content member.</summary>
    public XmlTypeInfo WithMixedContent(XmlMixedContentInfo mixedContent)
    {
        ArgumentNullException.ThrowIfNull(mixedContent);
        if (IsUnion)
            throw new NotSupportedException("Union contracts cannot declare mixed content.");
        if (ConstructorParameterIndices is not null)
            throw new NotSupportedException("Mixed-content contracts require a parameterless constructor.");
        if (TextIndex >= 0)
            throw new InvalidOperationException("Mixed-content contracts cannot also declare a scalar [XmlText] member.");
        if (ExtensionData is not null)
            throw new InvalidOperationException("Mixed-content contracts cannot also declare [XmlExtensionData].");
        if (Wildcards is { HasElements: true })
            throw new InvalidOperationException("Mixed-content contracts cannot combine separate [XmlAnyElement] element buckets; place [XmlAnyElement] on the mixed-content member.");
        for (int i = 0; i < PropertyArray.Length; i++)
        {
            if (PropertyArray[i].Kind == XmlMemberKind.Element)
                throw new InvalidOperationException($"Mixed-content contract '{Type}' cannot declare separate element member '{PropertyArray[i].Name}'.");
        }
        return new XmlTypeInfo(this, mixedContent);
    }
}

public sealed partial class XmlTypeInfo<T>
{
    /// <summary>Returns a strongly typed immutable copy configured with an ordered mixed-content member.</summary>
    public new XmlTypeInfo<T> WithMixedContent(XmlMixedContentInfo mixedContent) =>
        new(base.WithMixedContent(mixedContent));
}
