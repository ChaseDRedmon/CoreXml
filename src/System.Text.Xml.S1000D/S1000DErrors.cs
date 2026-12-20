using System.Globalization;
using System.Text.Xml.Packaging.Zip;

namespace System.Text.Xml.S1000D;

/// <summary>Categorizes S1000D parsing, validation, and CSDB containment failures.</summary>
public enum S1000DFailureKind
{
    /// <summary>Unspecified S1000D failure.</summary>
    Unspecified = 0,
    /// <summary>Malformed or unsupported DMC, PMC, or ICN identifier syntax.</summary>
    InvalidIdentifier = 1,
    /// <summary>Malformed or invalid XML syntax.</summary>
    InvalidXml = 2,
    /// <summary>DTD declarations or entity expansion were prohibited.</summary>
    DtdProhibited = 3,
    /// <summary>A configured safety quota or recursion limit was exceeded.</summary>
    LimitExceeded = 4,
    /// <summary>A duplicate header, identifier, or rule element was encountered.</summary>
    DuplicateElement = 5,
    /// <summary>A required element or attribute was missing or empty.</summary>
    MissingRequiredContent = 6,
    /// <summary>A cyclic <c>brexDmRef</c> chain was detected.</summary>
    BrexCycleDetected = 7,
    /// <summary>A <c>brexDmRef</c> chain exceeded the configured maximum depth.</summary>
    BrexDepthExceeded = 8,
    /// <summary>A referenced BREX data module could not be located inside the CSDB.</summary>
    BrexReferenceNotFound = 9,
    /// <summary>XSLT rules or query bindings are prohibited.</summary>
    XsltProhibited = 10,
    /// <summary>An XPath expression failed to compile or evaluate safely.</summary>
    InvalidXPath = 11,
    /// <summary>An external URL or out-of-CSDB reference was blocked.</summary>
    ExternalReferenceProhibited = 12,
    /// <summary>A path traversal or symlink escape attempt was blocked.</summary>
    PathTraversalBlocked = 13,
    /// <summary>A requested CSDB data module or ICN asset was not found.</summary>
    AssetNotFound = 14,
    /// <summary>A ZIP CSDB archive violated structural or bomb protection limits.</summary>
    InvalidPackage = 15,
    /// <summary>An applicability table or expression contained invalid structure or unknown references.</summary>
    InvalidApplicability = 16,
    /// <summary>SVG ICN sanitization rejected an unsafe graphic.</summary>
    InvalidGraphic = 17,
}

/// <summary>Exception thrown by S1000D parsers, validators, and CSDB readers.</summary>
public sealed class S1000DException : Exception
{
    /// <summary>Initializes a new <see cref="S1000DException"/>.</summary>
    /// <param name="failureKind">The failure category.</param>
    /// <param name="failureCode">A stable, sanitized failure code.</param>
    /// <param name="message">A sanitized diagnostic message.</param>
    /// <param name="innerException">An optional inner exception (omitted automatically when privacy-safe mode is active).</param>
    public S1000DException(
        S1000DFailureKind failureKind,
        string failureCode,
        string message,
        Exception? innerException = null)
        : base(message, innerException)
    {
        ArgumentException.ThrowIfNullOrEmpty(failureCode);
        FailureKind = failureKind;
        FailureCode = failureCode;
    }

    /// <summary>Gets the failure category.</summary>
    public S1000DFailureKind FailureKind { get; }

    /// <summary>Gets the stable failure code.</summary>
    public string FailureCode { get; }
}

/// <summary>A privacy-safe S1000D validation diagnostic.</summary>
/// <param name="Kind">The diagnostic category.</param>
/// <param name="Code">A stable rule or diagnostic code.</param>
/// <param name="Message">A sanitized message containing no raw XML snippets, local paths, or external URLs.</param>
/// <param name="RuleIndex">Optional zero-based rule index.</param>
/// <param name="ElementName">Optional element local name without raw content or filesystem path context.</param>
public sealed record S1000DDiagnostic(
    S1000DFailureKind Kind,
    string Code,
    string Message,
    int? RuleIndex = null,
    string? ElementName = null);

internal static class S1000DDiagnostics
{
    internal static S1000DException Create(
        S1000DFailureKind kind,
        string code,
        string safeMessage,
        bool privacySafe = true,
        Exception? innerException = null) =>
        new(kind, code, safeMessage, privacySafe ? null : innerException);

    internal static S1000DException WrapUnexpected(
        S1000DFailureKind fallbackKind,
        string code,
        string safeMessage,
        Exception ex,
        bool privacySafe)
    {
        if (ex is S1000DException existing)
            return existing;

        return new S1000DException(fallbackKind, code, safeMessage, privacySafe ? null : ex);
    }

    internal static string FormatInt(int value) => value.ToString(CultureInfo.InvariantCulture);

    internal static string FormatLong(long value) => value.ToString(CultureInfo.InvariantCulture);

    internal static string SanitizeElementName(string? name)
    {
        if (string.IsNullOrEmpty(name))
            return string.Empty;

        int len = Math.Min(name.Length, 64);
        for (int i = 0; i < len; i++)
        {
            char c = name[i];
            bool ok = (c is >= 'a' and <= 'z') || (c is >= 'A' and <= 'Z') || (c is >= '0' and <= '9') || c is '_' or '-' or ':' or '.';
            if (!ok)
                return "element";
        }

        return name.Length <= 64 ? name : name[..64];
    }

    internal static S1000DFailureKind ClassifyXmlException(Exception ex)
    {
        if (ex is XmlZipPackageException)
            return S1000DFailureKind.InvalidPackage;

        if (ex is XmlProcessingException xpe)
        {
            return xpe.FailureKind switch
            {
                XmlProcessingFailureKind.DtdProhibited => S1000DFailureKind.DtdProhibited,
                XmlProcessingFailureKind.MaxDepthExceeded => S1000DFailureKind.LimitExceeded,
                XmlProcessingFailureKind.MaxAttributesExceeded => S1000DFailureKind.LimitExceeded,
                XmlProcessingFailureKind.MaxNameLengthExceeded => S1000DFailureKind.LimitExceeded,
                XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded => S1000DFailureKind.LimitExceeded,
                _ => S1000DFailureKind.InvalidXml,
            };
        }

        return S1000DFailureKind.InvalidXml;
    }
}
