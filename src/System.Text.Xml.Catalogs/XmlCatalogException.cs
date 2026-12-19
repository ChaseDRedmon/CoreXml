namespace System.Text.Xml.Catalogs;

/// <summary>
/// Exception thrown when parsing, compiling, or resolving an OASIS XML Catalogs 1.1 document fails
/// or violates a security containment or quota policy.
/// </summary>
public sealed class XmlCatalogException : Exception
{
    /// <summary>
    /// Initializes a new instance of <see cref="XmlCatalogException"/>.
    /// </summary>
    /// <param name="message">The diagnostic error message.</param>
    /// <param name="failureKind">The failure category.</param>
    /// <param name="catalogUri">Optional catalog URI associated with the failure (omitted when privacy-safe diagnostics are enabled).</param>
    /// <param name="innerException">Optional inner exception.</param>
    public XmlCatalogException(
        string message,
        XmlCatalogFailureKind failureKind = XmlCatalogFailureKind.None,
        string? catalogUri = null,
        Exception? innerException = null)
        : base(message, innerException)
    {
        FailureKind = failureKind;
        CatalogUri = catalogUri;
    }

    /// <summary>
    /// Gets the structured category describing why catalog processing failed.
    /// </summary>
    public XmlCatalogFailureKind FailureKind { get; }

    /// <summary>
    /// Gets the optional catalog URI associated with the failure.
    /// When <see cref="XmlCatalogOptions.PrivacySafeDiagnostics"/> is enabled, absolute filesystem paths are omitted.
    /// </summary>
    public string? CatalogUri { get; }
}
