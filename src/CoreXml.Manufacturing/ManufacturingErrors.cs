using System.Globalization;
using CoreXml.Packaging.Zip;

namespace CoreXml.Manufacturing;

/// <summary>Categorizes manufacturing XML parsing, containment, numeric, and graph validation failures.</summary>
public enum ManufacturingFailureKind
{
    /// <summary>Unspecified manufacturing parsing failure.</summary>
    Unspecified = 0,
    /// <summary>Malformed or invalid XML syntax.</summary>
    InvalidXml = 1,
    /// <summary>DTD declarations or entity expansion are unconditionally prohibited.</summary>
    DtdProhibited = 2,
    /// <summary>A configured safety quota, buffer cap, or element limit was exceeded.</summary>
    LimitExceeded = 3,
    /// <summary>A duplicate header, section, or entity identifier was encountered.</summary>
    DuplicateElement = 4,
    /// <summary>A required element or attribute was missing or empty.</summary>
    MissingRequiredContent = 5,
    /// <summary>A numeric value overflowed or exceeded exact 28-digit decimal precision/scale.</summary>
    NumericPrecisionExceeded = 6,
    /// <summary>A cyclic <c>ref</c> chain was detected in a STEP-XML graph.</summary>
    CyclicReferenceDetected = 7,
    /// <summary>A reference traversal exceeded depth or diamond-DAG visit limits.</summary>
    GraphAmplificationLimitExceeded = 8,
    /// <summary>A ZIP container (.stpxz) violated bomb, ratio, traversal, duplicate, or symlink guards.</summary>
    InvalidPackage = 9,
    /// <summary>A spill directory or path failed containment or symlink checks.</summary>
    PathTraversalBlocked = 10,
    /// <summary>An unsupported document version or revision was encountered.</summary>
    UnsupportedVersion = 11,
    /// <summary>A date, UUID, or attribute value failed validation.</summary>
    InvalidValue = 12,
    /// <summary>An I/O failure occurred while accessing a spill store.</summary>
    SpillIoFailure = 13,
}

/// <summary>Exception thrown by STEP-XML, IPC-2581, and QIF readers with privacy-safe diagnostics by default.</summary>
public sealed class ManufacturingException : Exception
{
    /// <summary>Initializes a new <see cref="ManufacturingException"/>.</summary>
    public ManufacturingException(
        ManufacturingFailureKind failureKind,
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
    public ManufacturingFailureKind FailureKind { get; }

    /// <summary>Gets the stable failure code.</summary>
    public string FailureCode { get; }
}

internal static class ManufacturingDiagnostics
{
    internal static ManufacturingException Create(
        ManufacturingFailureKind kind,
        string code,
        string safeMessage,
        bool privacySafe = true,
        Exception? innerException = null) =>
        new(kind, code, safeMessage, privacySafe ? null : innerException);

    internal static ManufacturingException WrapUnexpected(
        ManufacturingFailureKind fallbackKind,
        string code,
        string safeMessage,
        Exception ex,
        bool privacySafe)
    {
        if (ex is ManufacturingException existing)
            return existing;

        return new ManufacturingException(fallbackKind, code, safeMessage, privacySafe ? null : ex);
    }

    internal static ManufacturingFailureKind ClassifyXmlException(Exception ex)
    {
        if (ex is XmlZipPackageException)
            return ManufacturingFailureKind.InvalidPackage;

        if (ex is XmlProcessingException xpe)
        {
            return xpe.FailureKind switch
            {
                XmlProcessingFailureKind.DtdProhibited => ManufacturingFailureKind.DtdProhibited,
                XmlProcessingFailureKind.MaxDepthExceeded => ManufacturingFailureKind.LimitExceeded,
                XmlProcessingFailureKind.MaxAttributesExceeded => ManufacturingFailureKind.LimitExceeded,
                XmlProcessingFailureKind.MaxNameLengthExceeded => ManufacturingFailureKind.LimitExceeded,
                XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded => ManufacturingFailureKind.LimitExceeded,
                _ => ManufacturingFailureKind.InvalidXml,
            };
        }

        return ManufacturingFailureKind.InvalidXml;
    }
}

internal static class ManufacturingDecimalParser
{
    internal static decimal ParseExactDecimalOrThrow(string raw, string code, string safeMessage, bool privacySafe)
    {
        if (!XmlScalar.TryParseExactDecimal(raw.AsSpan(), out decimal value))
            throw ManufacturingDiagnostics.Create(ManufacturingFailureKind.NumericPrecisionExceeded, code, safeMessage, privacySafe);

        return value;
    }

    internal static bool TryParseSafeInt(ReadOnlySpan<char> text, out int value) =>
        int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);

    internal static bool TryParseSafeDateTimeOffset(ReadOnlySpan<char> text, out DateTimeOffset value)
    {
        text = text.Trim(" \t\r\n");
        value = default;
        if (text.Length < 19 || text.Length > 64 ||
            text[4] != '-' || text[7] != '-' || text[10] != 'T' || text[^1] == 'z')
        {
            return false;
        }

        return XmlScalar.TryParseDateTimeOffset(text, TimeSpan.Zero, out value);
    }
}

internal static class ManufacturingPathGuard
{
    internal static string ValidateSpillRootDirectory(string? configuredDirectory, bool privacySafe)
    {
        // Explicit spill directories use XmlSymlinkRootPolicy.Reject (plus lexical '..' rejection)
        // so symlinked ancestors and sym/../other escapes fail closed before Path.GetFullPath.
        // The OS-provided Path.GetTempPath() fallback uses XmlSymlinkRootPolicy.ResolveCanonical
        // to handle platform-standard symlinked temp ancestors (e.g., /var -> /private/var).
        bool isExplicit = !string.IsNullOrEmpty(configuredDirectory);
        string raw = isExplicit ? configuredDirectory! : Path.GetTempPath();

        XmlPathConfinementResult validation = isExplicit
            ? XmlPathConfinement.ValidateAbsolutePath(raw, XmlSymlinkRootPolicy.Reject, rejectParentTraversal: true)
            : XmlPathConfinement.CanonicalizeRoot(raw, XmlSymlinkRootPolicy.ResolveCanonical, requireExists: false);

        if (!validation.IsValid)
        {
            (string code, string message) = validation.Status switch
            {
                XmlPathConfinementStatus.ControlCharacter => ("MFG_SPILL_DIR_REJECTED", "Configured spill directory contains disallowed characters or UNC prefix."),
                XmlPathConfinementStatus.UncPath or XmlPathConfinementStatus.RemoteFileAuthority => ("MFG_SPILL_DIR_UNC", "Spill directory cannot be a UNC path."),
                XmlPathConfinementStatus.ParentTraversal => ("MFG_SPILL_DIR_TRAVERSAL", "Parent directory traversal is prohibited in configured spill directory."),
                XmlPathConfinementStatus.ReparsePointDetected => ("MFG_SPILL_DIR_REPARSE", "Spill directory or an ancestor cannot be a reparse point."),
                XmlPathConfinementStatus.SymlinkDetected or XmlPathConfinementStatus.SymlinkLoopOrLimitExceeded => ("MFG_SPILL_DIR_SYMLINK", "Spill directory or an ancestor cannot be a symbolic link."),
                _ => ("MFG_SPILL_DIR_REJECTED", "Configured spill directory failed containment validation."),
            };

            throw ManufacturingDiagnostics.Create(
                ManufacturingFailureKind.PathTraversalBlocked,
                code,
                message,
                privacySafe);
        }

        string full = validation.CanonicalPath!;
        try
        {
            if (!Directory.Exists(full))
            {
                Directory.CreateDirectory(full);
            }
        }
        catch (ManufacturingException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw ManufacturingDiagnostics.Create(
                ManufacturingFailureKind.SpillIoFailure,
                "MFG_SPILL_DIR_IO",
                "Failed to prepare spill directory.",
                privacySafe,
                ex);
        }

        return full.Length > 0 && full[^1] == Path.DirectorySeparatorChar ? full : string.Concat(full, Path.DirectorySeparatorChar);
    }

    internal static bool ContainsControlChars(ReadOnlySpan<char> value) =>
        XmlPathConfinement.HasControlCharacters(value);

    internal static bool IsUncPath(ReadOnlySpan<char> value) =>
        XmlPathConfinement.IsUncOrRemotePath(value);
}
