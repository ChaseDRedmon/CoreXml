namespace System.Text.Xml.Catalogs;

/// <summary>
/// Describes the outcome of a single-pass catalog lookup and resource load performed by
/// <see cref="CatalogRestrictedResolver"/>.
/// </summary>
public enum CatalogResolutionStatus
{
    /// <summary>
    /// No catalog entry matched the requested URI or identifier.
    /// </summary>
    NotMapped = 0,

    /// <summary>
    /// A catalog entry matched the requested URI or identifier, but the mapped resource
    /// does not exist within the configured root directory or virtual provider.
    /// </summary>
    MappedNotFound = 1,

    /// <summary>
    /// A catalog entry matched the requested URI or identifier and its resource bytes were loaded.
    /// </summary>
    Resolved = 2,
}
