namespace System.Text.Xml;

/// <summary>
/// Identifies the kind of external XML DTD or entity resource being requested.
/// </summary>
public enum XmlExternalResourceKind
{
    /// <summary>An external DTD subset referenced by a <c>&lt;!DOCTYPE ... SYSTEM/PUBLIC ...&gt;</c> declaration.</summary>
    ExternalDtdSubset = 0,
    /// <summary>An external parameter entity referenced by <c>%name;</c> inside a DTD.</summary>
    ExternalParameterEntity = 1,
    /// <summary>An external parsed general entity referenced by <c>&amp;name;</c> in document content.</summary>
    ExternalGeneralEntity = 2,
}

/// <summary>
/// Immutable request passed to <see cref="IXmlExternalResourceResolver"/> when an external DTD subset or entity is encountered.
/// </summary>
public sealed class XmlExternalResourceRequest
{
    /// <summary>Creates a new external XML resource request.</summary>
    public XmlExternalResourceRequest(
        XmlExternalResourceKind kind,
        string? entityName,
        string? publicId,
        string systemId,
        string baseUri = "")
    {
        if (!Enum.IsDefined(kind))
            throw new ArgumentOutOfRangeException(nameof(kind));
        ArgumentNullException.ThrowIfNull(systemId);
        ArgumentNullException.ThrowIfNull(baseUri);

        Kind = kind;
        EntityName = entityName;
        PublicId = publicId;
        SystemId = systemId;
        BaseUri = baseUri;
    }

    /// <summary>Gets the kind of external resource requested.</summary>
    public XmlExternalResourceKind Kind { get; }

    /// <summary>Gets the entity name for parameter or general entity requests, or <see langword="null"/> for an external DTD subset.</summary>
    public string? EntityName { get; }

    /// <summary>Gets the declared public identifier, if any.</summary>
    public string? PublicId { get; }

    /// <summary>Gets the declared system identifier.</summary>
    public string SystemId { get; }

    /// <summary>Gets the base URI of the declaring document or entity.</summary>
    public string BaseUri { get; }
}

/// <summary>
/// Represents the resolved payload of an external DTD subset or entity returned by <see cref="IXmlExternalResourceResolver"/>.
/// </summary>
public sealed class XmlExternalResource : IDisposable
{
    private readonly bool _leaveOpen;
    private Stream? _stream;
    private bool _disposed;

    private XmlExternalResource(ReadOnlyMemory<byte>? bytes, Stream? stream, string? text, string resolvedUri, bool leaveOpen)
    {
        ByteContent = bytes;
        _stream = stream;
        StringContent = text;
        ResolvedUri = resolvedUri;
        _leaveOpen = leaveOpen;
    }

    internal ReadOnlyMemory<byte>? ByteContent { get; }
    internal Stream? StreamContent => _stream;
    internal string? StringContent { get; }

    /// <summary>Gets the resolved URI for this external resource, used as the base URI for nested external references.</summary>
    public string ResolvedUri { get; }

    /// <summary>Creates an external resource backed by raw encoded bytes (which may include a BOM and/or XML text declaration).</summary>
    public static XmlExternalResource FromBytes(ReadOnlyMemory<byte> content, string resolvedUri = "")
    {
        ArgumentNullException.ThrowIfNull(resolvedUri);
        return new XmlExternalResource(content, null, null, resolvedUri, leaveOpen: true);
    }

    /// <summary>Creates an external resource backed by a readable byte stream.</summary>
    public static XmlExternalResource FromStream(Stream stream, string resolvedUri = "", bool leaveOpen = false)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(resolvedUri);
        if (!stream.CanRead)
            throw new ArgumentException("External resource stream must be readable.", nameof(stream));
        return new XmlExternalResource(null, stream, null, resolvedUri, leaveOpen);
    }

    /// <summary>Creates an external resource backed by already-decoded character text.</summary>
    public static XmlExternalResource FromString(string content, string resolvedUri = "")
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(resolvedUri);
        return new XmlExternalResource(null, null, content, resolvedUri, leaveOpen: true);
    }

    /// <summary>Disposes any owned stream associated with this external resource.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        if (!_leaveOpen && _stream is not null)
        {
            _stream.Dispose();
        }
        _stream = null;
    }
}

/// <summary>
/// Opt-in application resolver for external DTD subsets, external parameter entities, and external parsed general entities.
/// Returning <see langword="null"/> denies access to the requested resource and fails parsing cleanly.
/// </summary>
public interface IXmlExternalResourceResolver
{
    /// <summary>Synchronously resolves an external XML DTD or entity resource, or returns <see langword="null"/> to deny access.</summary>
    XmlExternalResource? Resolve(XmlExternalResourceRequest request);

    /// <summary>Asynchronously resolves an external XML DTD or entity resource, or returns <see langword="null"/> to deny access.</summary>
    ValueTask<XmlExternalResource?> ResolveAsync(XmlExternalResourceRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return new ValueTask<XmlExternalResource?>(Resolve(request));
    }
}

/// <summary>
/// Immutable safety and resource ceilings enforced when opt-in external DTD resolution is enabled.
/// </summary>
public sealed class XmlExternalDtdLimits
{
    private int _maxExternalResources = 32;
    private long _maxExternalBytesPerResource = 1024 * 1024;
    private long _maxTotalExternalBytes = 4 * 1024 * 1024;
    private int _maxConditionalSectionDepth = 32;
    private int _maxExternalEntityDepth = 16;

    /// <summary>Gets the shared default external DTD limits.</summary>
    public static XmlExternalDtdLimits Default { get; } = new();

    /// <summary>Gets or initializes the maximum number of external resources loaded per document (default 32; range 1..4096).</summary>
    public int MaxExternalResources
    {
        get => _maxExternalResources;
        init
        {
            if (value is < 1 or > 4096)
                throw new ArgumentOutOfRangeException(nameof(value));
            _maxExternalResources = value;
        }
    }

    /// <summary>Gets or initializes the maximum byte size of any single external resource (default 1 MiB).</summary>
    public long MaxExternalBytesPerResource
    {
        get => _maxExternalBytesPerResource;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxExternalBytesPerResource = value;
        }
    }

    /// <summary>Gets or initializes the maximum cumulative byte size across all external resources loaded for a single document (default 4 MiB).</summary>
    public long MaxTotalExternalBytes
    {
        get => _maxTotalExternalBytes;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxTotalExternalBytes = value;
        }
    }

    /// <summary>Gets or initializes the maximum nesting depth of DTD conditional sections (<c>&lt;![INCLUDE[</c> / <c>&lt;![IGNORE[</c>) (default 32; range 1..1024).</summary>
    public int MaxConditionalSectionDepth
    {
        get => _maxConditionalSectionDepth;
        init
        {
            if (value is < 1 or > 1024)
                throw new ArgumentOutOfRangeException(nameof(value));
            _maxConditionalSectionDepth = value;
        }
    }

    /// <summary>Gets or initializes the maximum nesting depth of active external entities and external DTD subsets (default 16; range 1..64).</summary>
    public int MaxExternalEntityDepth
    {
        get => _maxExternalEntityDepth;
        init
        {
            if (value is < 1 or > 64)
                throw new ArgumentOutOfRangeException(nameof(value));
            _maxExternalEntityDepth = value;
        }
    }
}
