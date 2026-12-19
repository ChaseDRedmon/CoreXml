namespace System.Text.Xml.Catalogs;

/// <summary>
/// Categorizes failures produced when parsing, compiling, or resolving OASIS XML Catalogs 1.1 documents.
/// </summary>
public enum XmlCatalogFailureKind
{
    /// <summary>No specific failure kind.</summary>
    None = 0,

    /// <summary>The catalog XML document is malformed or violates catalog structure rules.</summary>
    SyntaxError = 1,

    /// <summary>A DTD declaration was encountered inside a catalog document and rejected.</summary>
    DtdProhibited = 2,

    /// <summary>A configured size or entry-count quota was exceeded.</summary>
    LimitExceeded = 3,

    /// <summary>A catalog entry is missing required attributes or contains invalid attribute values.</summary>
    InvalidEntry = 4,

    /// <summary>A URI or identifier value is malformed or unsupported.</summary>
    InvalidUri = 5,

    /// <summary>A resolved path attempted to traverse outside the allowlisted root directory or virtual root.</summary>
    PathTraversal = 6,

    /// <summary>A symlink or reparse point target escaped the allowlisted root directory.</summary>
    SymlinkEscape = 7,

    /// <summary>A UNC path or remote file authority was encountered and rejected.</summary>
    UncPathProhibited = 8,

    /// <summary>A forbidden network or non-local URI scheme was encountered and rejected.</summary>
    NetworkSchemeProhibited = 9,

    /// <summary>A cyclic <c>nextCatalog</c> or <c>delegate*</c> chain was detected.</summary>
    CyclicReference = 10,

    /// <summary>The configured <see cref="XmlCatalogOptions.MaxDelegationDepth"/> limit was exceeded.</summary>
    MaxDelegationDepthExceeded = 11,

    /// <summary>The configured <see cref="XmlCatalogOptions.MaxNextCatalogDepth"/> limit was exceeded.</summary>
    MaxNextCatalogDepthExceeded = 12,

    /// <summary>A referenced catalog or target resource could not be found.</summary>
    ResourceNotFound = 13,

    /// <summary>An underlying filesystem or stream I/O error occurred.</summary>
    IoError = 14,
}
