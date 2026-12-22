using System.Diagnostics.CodeAnalysis;

namespace System.Text.Xml.Linking;

/// <summary>Default deny-by-default <see cref="IXmlLinkResolver"/> that blocks all external link resolution.</summary>
public sealed class DenyAllLinkResolver : IXmlLinkResolver
{
    /// <summary>Gets the shared singleton instance.</summary>
    public static DenyAllLinkResolver Instance { get; } = new();

    private DenyAllLinkResolver()
    {
    }

    /// <inheritdoc/>
    public bool TryResolve(XmlLinkRequest request, [NotNullWhen(true)] out XmlLinkResource? resource)
    {
        ArgumentNullException.ThrowIfNull(request);
        resource = null;
        return false;
    }

    /// <inheritdoc/>
    public ValueTask<XmlLinkResource?> ResolveAsync(XmlLinkRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return cancellationToken.IsCancellationRequested
            ? ValueTask.FromCanceled<XmlLinkResource?>(cancellationToken)
            : ValueTask.FromResult<XmlLinkResource?>(null);
    }
}
