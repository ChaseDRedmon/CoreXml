namespace System.Text.Xml.XInclude;

/// <summary>Selects how an <c>&lt;xi:include&gt;</c> target resource is parsed.</summary>
public enum XmlIncludeParseMode : byte
{
    /// <summary>Parse the included resource as an XML infoset (<c>parse="xml"</c> or XML media type).</summary>
    Xml = 0,

    /// <summary>Include the decoded resource characters as plain text (<c>parse="text"</c> or text media type).</summary>
    Text = 1,
}

/// <summary>Describes an XInclude resource request passed to <see cref="IXmlIncludeResolver"/>.</summary>
public sealed class XmlIncludeRequest
{
    /// <summary>Initializes a new <see cref="XmlIncludeRequest"/>.</summary>
    public XmlIncludeRequest(
        string href,
        string baseUri,
        string resolvedUri,
        XmlIncludeParseMode parseMode,
        string? encoding = null,
        string? accept = null,
        string? acceptLanguage = null,
        string? xpointer = null)
    {
        ArgumentNullException.ThrowIfNull(href);
        ArgumentNullException.ThrowIfNull(baseUri);
        ArgumentNullException.ThrowIfNull(resolvedUri);
        Href = href;
        BaseUri = baseUri;
        ResolvedUri = resolvedUri;
        ParseMode = parseMode;
        Encoding = encoding;
        Accept = accept;
        AcceptLanguage = acceptLanguage;
        XPointer = xpointer;
    }

    /// <summary>Gets the raw <c>href</c> attribute value on <c>&lt;xi:include&gt;</c>.</summary>
    public string Href { get; }

    /// <summary>Gets the effective <c>xml:base</c> URI at the <c>&lt;xi:include&gt;</c> element.</summary>
    public string BaseUri { get; }

    /// <summary>Gets the URI formed by resolving <see cref="Href"/> against <see cref="BaseUri"/> per RFC 3986 §5.2.2.</summary>
    public string ResolvedUri { get; }

    /// <summary>Gets whether the resource will be parsed as XML or text.</summary>
    public XmlIncludeParseMode ParseMode { get; }

    /// <summary>Gets the optional <c>encoding</c> hint attribute (used for <c>parse="text"</c>).</summary>
    public string? Encoding { get; }

    /// <summary>Gets the optional <c>accept</c> content-negotiation hint.</summary>
    public string? Accept { get; }

    /// <summary>Gets the optional <c>accept-language</c> content-negotiation hint.</summary>
    public string? AcceptLanguage { get; }

    /// <summary>Gets the optional <c>xpointer</c> or XInclude 1.1 <c>fragid</c> attribute value.</summary>
    public string? XPointer { get; }
}

/// <summary>
/// Represents an explicitly supplied XInclude resource returned by <see cref="IXmlIncludeResolver"/>.
/// Always disposed by <see cref="XmlIncludeProcessor"/> after reading.
/// </summary>
public sealed class XmlIncludeResource : IDisposable
{
    private readonly ReadOnlyMemory<byte> _bytes;
    private readonly string? _text;
    private Stream? _stream;
    private readonly bool _leaveOpen;
    private bool _disposed;

    private XmlIncludeResource(
        ReadOnlyMemory<byte> bytes,
        string? text,
        Stream? stream,
        bool leaveOpen,
        string resolvedUri,
        string? mediaType,
        string? encodingName)
    {
        _bytes = bytes;
        _text = text;
        _stream = stream;
        _leaveOpen = leaveOpen;
        ResolvedUri = resolvedUri;
        MediaType = mediaType;
        EncodingName = encodingName;
    }

    /// <summary>Gets the resolved URI reported for this resource, used as its document base URI if non-empty.</summary>
    public string ResolvedUri { get; }

    /// <summary>Gets the optional media type reported for this resource.</summary>
    public string? MediaType { get; }

    /// <summary>Gets the optional character encoding name reported by transport metadata.</summary>
    public string? EncodingName { get; }

    internal bool HasText => _text is not null;
    internal string? Text => _text;
    internal ReadOnlyMemory<byte> Bytes => _bytes;
    internal Stream? Stream => _stream;

    /// <summary>Creates an <see cref="XmlIncludeResource"/> backed by an in-memory byte buffer.</summary>
    public static XmlIncludeResource FromBytes(
        ReadOnlyMemory<byte> content,
        string resolvedUri = "",
        string? mediaType = null,
        string? encodingName = null)
    {
        ArgumentNullException.ThrowIfNull(resolvedUri);
        return new XmlIncludeResource(content, null, null, leaveOpen: true, resolvedUri, mediaType, encodingName);
    }

    /// <summary>Creates an <see cref="XmlIncludeResource"/> backed by a decoded UTF-16 string.</summary>
    public static XmlIncludeResource FromString(
        string content,
        string resolvedUri = "",
        string? mediaType = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(resolvedUri);
        return new XmlIncludeResource(default, content, null, leaveOpen: true, resolvedUri, mediaType, encodingName: null);
    }

    /// <summary>Creates an <see cref="XmlIncludeResource"/> backed by a readable stream.</summary>
    public static XmlIncludeResource FromStream(
        Stream stream,
        string resolvedUri = "",
        bool leaveOpen = false,
        string? mediaType = null,
        string? encodingName = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(resolvedUri);
        if (!stream.CanRead)
            throw new ArgumentException("Stream must be readable.", nameof(stream));
        return new XmlIncludeResource(default, null, stream, leaveOpen, resolvedUri, mediaType, encodingName);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stream? stream = _stream;
        _stream = null;
        if (stream is not null && !_leaveOpen)
            stream.Dispose();
    }
}

/// <summary>
/// Explicit caller-supplied resolver for external XInclude 1.0/1.1 resources.
/// Returning <see langword="null"/> signals a resource error (which activates <c>&lt;xi:fallback&gt;</c> if present).
/// </summary>
public interface IXmlIncludeResolver
{
    /// <summary>Synchronously resolves an XInclude resource, or returns <see langword="null"/> if unavailable.</summary>
    XmlIncludeResource? Resolve(XmlIncludeRequest request);

    /// <summary>Asynchronously resolves an XInclude resource, or returns <see langword="null"/> if unavailable.</summary>
    ValueTask<XmlIncludeResource?> ResolveAsync(XmlIncludeRequest request, CancellationToken cancellationToken = default);
}
