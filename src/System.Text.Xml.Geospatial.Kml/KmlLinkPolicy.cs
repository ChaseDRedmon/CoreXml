using System.Text.Xml.Linking;

namespace System.Text.Xml.Geospatial.Kml;

/// <summary>
/// Deny-by-default SSRF policy controlling KML <c>&lt;NetworkLink&gt;</c> href evaluation and resolution.
/// Wraps <see cref="IXmlLinkResolver"/> (defaults to <see cref="DenyAllLinkResolver.Instance"/>).
/// </summary>
public sealed class KmlLinkPolicy
{
    /// <summary>Gets the shared deny-by-default policy rejecting all external <c>&lt;NetworkLink&gt;</c> targets.</summary>
    public static KmlLinkPolicy DenyAll { get; } = new();

    /// <summary>Initializes a deny-by-default <see cref="KmlLinkPolicy"/>.</summary>
    public KmlLinkPolicy()
        : this(DenyAllLinkResolver.Instance, allowExternalNetworkLinks: false, throwOnDenied: true)
    {
    }

    /// <summary>Initializes a <see cref="KmlLinkPolicy"/> with an explicit allowlisted <see cref="IXmlLinkResolver"/>.</summary>
    /// <param name="resolver">Explicit resolver (never ambient network). Defaults to <see cref="DenyAllLinkResolver.Instance"/>.</param>
    /// <param name="allowExternalNetworkLinks">When <see langword="false"/>, all external <c>&lt;NetworkLink&gt;</c> targets are denied even if a resolver is passed.</param>
    /// <param name="throwOnDenied">When <see langword="true"/>, <see cref="KmlReader"/> throws <see cref="KmlException"/> on denied <c>&lt;NetworkLink&gt;</c> targets.</param>
    public KmlLinkPolicy(IXmlLinkResolver? resolver, bool allowExternalNetworkLinks = true, bool throwOnDenied = true)
    {
        Resolver = resolver ?? DenyAllLinkResolver.Instance;
        AllowExternalNetworkLinks = allowExternalNetworkLinks && Resolver is not DenyAllLinkResolver;
        ThrowOnDenied = throwOnDenied;
    }

    /// <summary>Gets the configured <see cref="IXmlLinkResolver"/>.</summary>
    public IXmlLinkResolver Resolver { get; }

    /// <summary>Gets a value indicating whether external <c>&lt;NetworkLink&gt;</c> hrefs may be evaluated via <see cref="Resolver"/>.</summary>
    public bool AllowExternalNetworkLinks { get; }

    /// <summary>Gets a value indicating whether <see cref="KmlReader"/> throws when a <c>&lt;NetworkLink&gt;</c> target is denied.</summary>
    public bool ThrowOnDenied { get; }

    /// <summary>Evaluates whether a <c>&lt;NetworkLink&gt;</c> href is permitted under this policy without performing network I/O.</summary>
    public XmlLinkUriDecision Evaluate(string? href, string? baseUri = null)
    {
        if (string.IsNullOrWhiteSpace(href))
            return new XmlLinkUriDecision(false, "STX_KML_EMPTY_LINK", "NetworkLink href is empty.");

        string trimmed = href.Trim();
        if (trimmed[0] == '#')
            return new XmlLinkUriDecision(true, "STX_KML_FRAGMENT_OK", "Same-document fragment allowed.");

        if (!AllowExternalNetworkLinks || Resolver is DenyAllLinkResolver)
            return new XmlLinkUriDecision(false, "STX_KML_NETWORK_LINK_DENIED", $"NetworkLink '{trimmed}' blocked by deny-by-default policy.");

        if (!Uri.TryCreate(trimmed, UriKind.RelativeOrAbsolute, out Uri? parsed))
            return new XmlLinkUriDecision(false, "STX_KML_INVALID_URI", $"NetworkLink '{trimmed}' is not a valid URI.");

        if (!parsed.IsAbsoluteUri)
        {
            if (string.IsNullOrWhiteSpace(baseUri) || !Uri.TryCreate(baseUri, UriKind.Absolute, out Uri? baseParsed) || !Uri.TryCreate(baseParsed, parsed, out parsed))
                return new XmlLinkUriDecision(false, "STX_KML_RELATIVE_URI_DENIED", $"Relative NetworkLink '{trimmed}' has no absolute base URI.");
        }

        if (Resolver is AllowlistedLinkResolverPolicy allowlist)
            return allowlist.EvaluateUri(parsed);

        if (parsed.Scheme.Equals("file", StringComparison.OrdinalIgnoreCase)
            || parsed.Scheme.Equals("javascript", StringComparison.OrdinalIgnoreCase)
            || parsed.Scheme.Equals("data", StringComparison.OrdinalIgnoreCase)
            || parsed.Scheme.Equals("gopher", StringComparison.OrdinalIgnoreCase))
        {
            return new XmlLinkUriDecision(false, "STX_KML_SCHEME_DENIED", $"NetworkLink scheme '{parsed.Scheme}' is prohibited.");
        }

        return new XmlLinkUriDecision(true, "STX_KML_CUSTOM_RESOLVER", "Permitted for explicit custom IXmlLinkResolver.");
    }

    /// <summary>Attempts to resolve a permitted <c>&lt;NetworkLink&gt;</c> href synchronously via the explicit <see cref="Resolver"/>.</summary>
    public bool TryResolve(string href, out XmlLinkResource? resource, string? baseUri = null)
    {
        resource = null;
        XmlLinkUriDecision decision = Evaluate(href, baseUri);
        if (!decision.IsAllowed)
            return false;

        string trimmed = href.Trim();
        if (trimmed[0] == '#')
            return false;

        Uri resolvedUri = Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? abs)
            ? abs
            : new Uri(new Uri(baseUri!, UriKind.Absolute), trimmed);

        var request = new XmlLinkRequest(resolvedUri, trimmed, baseUri, Role: "http://www.opengis.net/kml/2.2#NetworkLink");
        return Resolver.TryResolve(request, out resource);
    }
}
