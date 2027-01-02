namespace CoreXml.Mtom;

/// <summary>
/// Options controlling streaming SOAP 1.2 envelope wrapping emitted by <see cref="XmlMtomPackageWriter"/>.
/// </summary>
public sealed class XmlMtomSoap12EnvelopeOptions
{
    /// <summary>Gets or sets the optional WS-Addressing <c>wsa:Action</c> header value (also reflected in MIME <c>start-info</c> when passed to the writer constructor).</summary>
    public string? Action { get; init; }

    /// <summary>Gets or sets the optional WS-Addressing <c>wsa:To</c> header value.</summary>
    public string? To { get; init; }

    /// <summary>Gets or sets the optional WS-Addressing <c>wsa:From</c> endpoint address value.</summary>
    public string? From { get; init; }

    /// <summary>Gets or sets the optional WS-Addressing <c>wsa:MessageID</c> header value.</summary>
    public string? MessageId { get; init; }

    /// <summary>Gets or sets the optional WS-Addressing <c>wsa:RelatesTo</c> header value.</summary>
    public string? RelatesTo { get; init; }

    /// <summary>Gets or sets the optional WS-Addressing <c>wsa:ReplyTo</c> endpoint address value.</summary>
    public string? ReplyTo { get; init; }

    /// <summary>
    /// Gets or sets optional additional well-balanced UTF-8 XML header elements appended inside <c>&lt;s:Header&gt;</c>.
    /// Validated to ensure the fragment cannot prematurely close <c>&lt;/s:Header&gt;</c> or inject DTD declarations.
    /// </summary>
    public ReadOnlyMemory<byte> AdditionalHeaderXmlUtf8 { get; init; }

    /// <summary>
    /// Gets or sets whether a leading UTF-8 BOM, XML declaration (<c>&lt;?xml ...?&gt;</c>), and immediately
    /// following XML whitespace are stripped from the streamed body payload. Defaults to <see langword="true"/>.
    /// </summary>
    public bool StripBodyXmlDeclaration { get; init; } = true;

    /// <summary>Gets or sets whether an <c>&lt;?xml version="1.0" encoding="utf-8"?&gt;</c> declaration is emitted before <c>&lt;s:Envelope&gt;</c>.</summary>
    public bool EmitXmlDeclaration { get; init; }

    /// <summary>Gets or sets optional additional XML namespace declarations (prefix to namespace URI) placed on <c>&lt;s:Envelope&gt;</c>.</summary>
    public IReadOnlyDictionary<string, string>? EnvelopeNamespaces { get; init; }

    internal bool HasWsaHeaders =>
        !string.IsNullOrEmpty(Action) ||
        !string.IsNullOrEmpty(To) ||
        !string.IsNullOrEmpty(From) ||
        !string.IsNullOrEmpty(MessageId) ||
        !string.IsNullOrEmpty(RelatesTo) ||
        !string.IsNullOrEmpty(ReplyTo);

    internal static string ValidateAction(string action)
    {
        if (action.AsSpan().ContainsAny('\r', '\n', '\0') ||
            action.AsSpan().ContainsAnyExceptInRange('\x20', '\x7E') ||
            action.AsSpan().ContainsAny('"', '\\'))
        {
            throw new ArgumentException("SOAP 1.2 action contains forbidden control, quote, backslash, or non-ASCII characters.", nameof(action));
        }

        return action;
    }

    internal static string FormatStartInfo(string? action)
    {
        if (string.IsNullOrWhiteSpace(action))
            return "application/soap+xml";

        string safeAction = ValidateAction(action);
        return $"application/soap+xml; action=\"{safeAction}\"";
    }
}
