using System.Diagnostics.CodeAnalysis;

namespace System.Text.Xml.Linking;

/// <summary>Describes an external XML link resolution request passed to <see cref="IXmlLinkResolver"/>.</summary>
public sealed record XmlLinkRequest(
    Uri Uri,
    string RawHref,
    string? BaseUri = null,
    string? Role = null,
    string? ArcRole = null,
    string? MediaType = null);

/// <summary>Represents a resolved external link resource payload.</summary>
public sealed class XmlLinkResource : IDisposable
{
    private ReadOnlyMemory<byte> _content;
    private bool _disposed;

    /// <summary>Gets the resolved URI for the fetched resource.</summary>
    public Uri ResolvedUri { get; }

    /// <summary>Gets the resource media type if known.</summary>
    public string? MediaType { get; }

    /// <summary>Gets the raw resource content bytes.</summary>
    public ReadOnlyMemory<byte> Content
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _content;
        }
    }

    /// <summary>Initializes a new <see cref="XmlLinkResource"/>.</summary>
    public XmlLinkResource(Uri resolvedUri, ReadOnlyMemory<byte> content, string? mediaType = null)
    {
        ArgumentNullException.ThrowIfNull(resolvedUri);
        ResolvedUri = resolvedUri;
        _content = content;
        MediaType = mediaType;
    }

    /// <summary>Releases any references to the buffered resource payload.</summary>
    public void Dispose()
    {
        if (!_disposed)
        {
            _content = default;
            _disposed = true;
        }
    }
}

/// <summary>Policy boundary for resolving external (non-fragment) XML links.</summary>
public interface IXmlLinkResolver
{
    /// <summary>Attempts to resolve an external link synchronously without performing unbounded network I/O.</summary>
    bool TryResolve(XmlLinkRequest request, [NotNullWhen(true)] out XmlLinkResource? resource);

    /// <summary>Asynchronously resolves an external link subject to policy limits.</summary>
    ValueTask<XmlLinkResource?> ResolveAsync(XmlLinkRequest request, CancellationToken cancellationToken = default);
}
