namespace CoreXml.Catalogs;

/// <summary>
/// Specifies the OASIS XML Catalogs 1.1 <c>prefer</c> mode controlling whether <see langword="public"/>
/// and <c>delegatePublic</c> entries are eligible when a system identifier is also provided.
/// </summary>
public enum XmlCatalogPrefer
{
    /// <summary>
    /// Allows <see langword="public"/> and <c>delegatePublic</c> entries to match even when a system identifier
    /// is present (after system entries have been consulted without a match).
    /// </summary>
    Public = 0,

    /// <summary>
    /// Restricts <see langword="public"/> and <c>delegatePublic</c> entries to lookups where no system identifier
    /// is supplied.
    /// </summary>
    System = 1,
}
