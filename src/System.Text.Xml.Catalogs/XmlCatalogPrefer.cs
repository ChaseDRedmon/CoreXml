namespace System.Text.Xml.Catalogs;

/// <summary>
/// Specifies the OASIS XML Catalogs 1.1 <c>prefer</c> mode controlling whether <c>public</c>
/// and <c>delegatePublic</c> entries are eligible when a system identifier is also provided.
/// </summary>
public enum XmlCatalogPrefer
{
    /// <summary>
    /// Allows <c>public</c> and <c>delegatePublic</c> entries to match even when a system identifier
    /// is present (after system entries have been consulted without a match).
    /// </summary>
    Public = 0,

    /// <summary>
    /// Restricts <c>public</c> and <c>delegatePublic</c> entries to lookups where no system identifier
    /// is supplied.
    /// </summary>
    System = 1,
}
