using System.Globalization;

namespace System.Text.Xml.Serialization;

internal enum XmlReferenceHandlingMode
{
    Preserve = 0,
    IgnoreCycles = 1
}

/// <summary>
/// Configures how <see cref="XmlSerializer"/> handles object identity, shared DAG references, and reference cycles.
/// </summary>
public abstract class XmlReferenceHandler
{
    /// <summary>The XML namespace URI used for <c>id</c> and <c>ref</c> reference preservation attributes.</summary>
    public const string ReferenceNamespace = "urn:system-text-xml:references:v1";

    /// <summary>
    /// The WCF / <see cref="System.Runtime.Serialization.DataContractSerializer"/> XML namespace URI
    /// used for <c>z:Id</c> and <c>z:Ref</c> reference preservation attributes.
    /// </summary>
    public const string DataContractReferenceNamespace = "http://schemas.microsoft.com/2003/10/Serialization/";

    /// <summary>
    /// Preserves object identity across shared DAG nodes and cyclic object graphs using
    /// <c>id</c> and <c>ref</c> attributes in <see cref="ReferenceNamespace"/>.
    /// </summary>
    public static XmlReferenceHandler Preserve { get; } = new PreserveReferenceHandler();

    /// <summary>
    /// Preserves object identity across shared DAG nodes and cyclic object graphs using WCF /
    /// <see cref="System.Runtime.Serialization.DataContractSerializer"/> wire format
    /// (<c>z:Id="i1"</c> / <c>z:Ref="i1"</c> in <see cref="DataContractReferenceNamespace"/>).
    /// </summary>
    public static XmlReferenceHandler PreserveDataContract { get; } = new DataContractReferenceHandler(trackOnlyIsReferenceTypes: false);

    /// <summary>
    /// Preserves object identity using WCF / <see cref="System.Runtime.Serialization.DataContractSerializer"/>
    /// wire format (<c>z:Id="i1"</c> / <c>z:Ref="i1"</c> in <see cref="DataContractReferenceNamespace"/>)
    /// exclusively for types whose metadata has <see cref="Metadata.XmlTypeInfo.IsReference"/> set to <see langword="true"/>
    /// (such as <c>[DataContract(IsReference = true)]</c>).
    /// </summary>
    public static XmlReferenceHandler PreserveDataContractIsReference { get; } = new DataContractReferenceHandler(trackOnlyIsReferenceTypes: true);

    /// <summary>
    /// Replaces active cyclic back-references with <c>xsi:nil="true"</c> on write without tracking identity on read.
    /// </summary>
    public static XmlReferenceHandler IgnoreCycles { get; } = new IgnoreCyclesReferenceHandler();

    /// <summary>Creates a fresh <see cref="XmlReferenceResolver"/> instance for a single serialization or deserialization operation.</summary>
    public abstract XmlReferenceResolver CreateResolver();

    internal virtual XmlReferenceHandlingMode HandlingMode => XmlReferenceHandlingMode.Preserve;
    internal virtual string ReferenceAttributeNamespace => ReferenceNamespace;
    internal virtual string IdAttributeLocalName => "id";
    internal virtual string RefAttributeLocalName => "ref";
    internal virtual bool TrackOnlyIsReferenceTypes => false;
    internal virtual bool AllowNilWithRefAttribute => false;

    internal virtual XmlReferenceResolver CreateResolver(XmlSerializerOptions options) => CreateResolver();

    private sealed class PreserveReferenceHandler : XmlReferenceHandler
    {
        public override XmlReferenceResolver CreateResolver() => new PreserveReferenceResolver(long.MaxValue, idPrefix: string.Empty);

        internal override XmlReferenceResolver CreateResolver(XmlSerializerOptions options)
        {
            long budget = options.MaxCharactersInDocument > 0
                ? Math.Max(options.MaxCharactersInDocument, 1024L)
                : 16L * 1024 * 1024;
            return new PreserveReferenceResolver(budget, idPrefix: string.Empty);
        }
    }

    private sealed class DataContractReferenceHandler(bool trackOnlyIsReferenceTypes) : XmlReferenceHandler
    {
        internal override string ReferenceAttributeNamespace => DataContractReferenceNamespace;
        internal override string IdAttributeLocalName => "Id";
        internal override string RefAttributeLocalName => "Ref";
        internal override bool TrackOnlyIsReferenceTypes => trackOnlyIsReferenceTypes;
        internal override bool AllowNilWithRefAttribute => true;

        public override XmlReferenceResolver CreateResolver() => new PreserveReferenceResolver(long.MaxValue, idPrefix: "i");

        internal override XmlReferenceResolver CreateResolver(XmlSerializerOptions options)
        {
            long budget = options.MaxCharactersInDocument > 0
                ? Math.Max(options.MaxCharactersInDocument, 1024L)
                : 16L * 1024 * 1024;
            return new PreserveReferenceResolver(budget, idPrefix: "i");
        }
    }

    private sealed class IgnoreCyclesReferenceHandler : XmlReferenceHandler
    {
        internal override XmlReferenceHandlingMode HandlingMode => XmlReferenceHandlingMode.IgnoreCycles;

        public override XmlReferenceResolver CreateResolver() =>
            throw new NotSupportedException("XmlReferenceHandler.IgnoreCycles does not create a reference resolver.");
    }
}

/// <summary>
/// An <see cref="XmlReferenceHandler"/> that creates a new <typeparamref name="T"/> resolver for each operation.
/// </summary>
public sealed class XmlReferenceHandler<T> : XmlReferenceHandler
    where T : XmlReferenceResolver, new()
{
    public override XmlReferenceResolver CreateResolver() => new T();
}

/// <summary>
/// Tracks and resolves reference IDs for a single XML serialization or deserialization operation.
/// </summary>
public abstract class XmlReferenceResolver
{
    /// <summary>Associates <paramref name="referenceId"/> with <paramref name="value"/> during deserialization.</summary>
    public abstract void AddReference(string referenceId, object value);

    /// <summary>Gets or assigns a reference ID for <paramref name="value"/> during serialization.</summary>
    public abstract string GetReference(object value, out bool alreadyExists);

    /// <summary>Resolves a previously registered <paramref name="referenceId"/> during deserialization.</summary>
    public abstract object ResolveReference(string referenceId);
}

internal sealed class PreserveReferenceResolver : XmlReferenceResolver
{
    private Dictionary<object, string>? _objectToId;
    private Dictionary<string, object>? _idToObject;
    private readonly string _idPrefix;
    private long _nextId;
    private long _remainingBudget;

    public PreserveReferenceResolver(long budget, string idPrefix = "")
    {
        _remainingBudget = budget;
        _idPrefix = idPrefix;
    }

    public override void AddReference(string referenceId, object value)
    {
        if (string.IsNullOrWhiteSpace(referenceId))
            throw new XmlProcessingException("XML reference id attribute cannot be empty or whitespace.");
        ArgumentNullException.ThrowIfNull(value);

        long cost = 16L + referenceId.Length;
        if (cost > _remainingBudget)
            throw new XmlProcessingException("XML reference table exceeds maximum document character budget.");
        _remainingBudget -= cost;

        _idToObject ??= new Dictionary<string, object>(StringComparer.Ordinal);
        if (!_idToObject.TryAdd(referenceId, value))
            throw new XmlProcessingException($"Duplicate XML reference id '{referenceId}'.");
    }

    public override string GetReference(object value, out bool alreadyExists)
    {
        ArgumentNullException.ThrowIfNull(value);
        _objectToId ??= new Dictionary<object, string>(ReferenceEqualityComparer.Instance);
        if (_objectToId.TryGetValue(value, out string? existing))
        {
            alreadyExists = true;
            return existing;
        }
        alreadyExists = false;
        string num = (++_nextId).ToString(CultureInfo.InvariantCulture);
        string id = _idPrefix.Length == 0 ? num : string.Concat(_idPrefix, num);
        _objectToId.Add(value, id);
        return id;
    }

    public override object ResolveReference(string referenceId)
    {
        if (string.IsNullOrWhiteSpace(referenceId))
            throw new XmlProcessingException("XML reference ref attribute cannot be empty or whitespace.");
        if (_idToObject is not null && _idToObject.TryGetValue(referenceId, out object? resolved))
            return resolved;
        throw new XmlProcessingException($"Unresolved XML reference id '{referenceId}'.");
    }
}
