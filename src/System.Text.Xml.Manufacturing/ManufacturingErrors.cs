using System.Globalization;
using System.Text.Xml.Packaging.Zip;

namespace System.Text.Xml.Manufacturing;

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
    internal static bool TryParseExactDecimal(ReadOnlySpan<char> text, out decimal value)
    {
        value = 0m;
        if (text.IsEmpty)
            return false;

        int start = text[0] is '+' or '-' ? 1 : 0;
        if (start >= text.Length)
            return false;

        int dot = -1;
        int totalDigits = 0;
        int significantDigits = 0;
        int fractionalDigits = 0;
        int trailingZerosAfterDot = 0;
        bool seenNonZero = false;

        for (int i = start; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '.')
            {
                if (dot >= 0)
                    return false;
                dot = i;
                continue;
            }

            if (c is < '0' or > '9')
                return false;

            totalDigits++;
            if (dot >= 0)
                fractionalDigits++;

            if (c != '0')
            {
                seenNonZero = true;
                trailingZerosAfterDot = 0;
            }
            else if (dot >= 0)
            {
                trailingZerosAfterDot++;
            }

            if (seenNonZero)
                significantDigits++;
        }

        if (totalDigits == 0)
            return false;

        int effectiveScale = dot >= 0 ? fractionalDigits - trailingZerosAfterDot : 0;
        int effectivePrecision = dot >= 0 ? significantDigits - trailingZerosAfterDot : significantDigits;
        if (effectivePrecision > 28 || effectiveScale > 28)
            return false;

        return decimal.TryParse(
            text,
            NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture,
            out value);
    }

    internal static decimal ParseExactDecimalOrThrow(string raw, string code, string safeMessage, bool privacySafe)
    {
        if (!TryParseExactDecimal(raw.AsSpan(), out decimal value))
            throw ManufacturingDiagnostics.Create(ManufacturingFailureKind.NumericPrecisionExceeded, code, safeMessage, privacySafe);

        return value;
    }

    internal static bool TryParseSafeInt(ReadOnlySpan<char> text, out int value) =>
        int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);

    internal static bool TryParseSafeDateTimeOffset(ReadOnlySpan<char> text, out DateTimeOffset value)
    {
        value = default;
        if (text.IsEmpty || text.Length > 64)
            return false;

        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out value);
    }
}

internal static class ManufacturingPathGuard
{
    internal static string ValidateSpillRootDirectory(string? configuredDirectory, bool privacySafe)
    {
        bool isExplicit = !string.IsNullOrEmpty(configuredDirectory);
        string raw = isExplicit ? configuredDirectory! : Path.GetTempPath();
        if (ContainsControlChars(raw.AsSpan()) || IsUncPath(raw.AsSpan()))
        {
            throw ManufacturingDiagnostics.Create(
                ManufacturingFailureKind.PathTraversalBlocked,
                "MFG_SPILL_DIR_REJECTED",
                "Configured spill directory contains disallowed characters or UNC prefix.",
                privacySafe);
        }

        // Inspect raw lexical segments BEFORE calling Path.GetFullPath so sym/../other is rejected.
        if (isExplicit)
        {
            string[] rawSegments = raw.Split(['/', '\\']);
            for (int i = 0; i < rawSegments.Length; i++)
            {
                if (string.Equals(rawSegments[i], "..", StringComparison.Ordinal))
                {
                    throw ManufacturingDiagnostics.Create(
                        ManufacturingFailureKind.PathTraversalBlocked,
                        "MFG_SPILL_DIR_TRAVERSAL",
                        "Parent directory traversal is prohibited in configured spill directory.",
                        privacySafe);
                }
            }
        }

        string full = Path.GetFullPath(raw);
        if (IsUncPath(full.AsSpan()))
        {
            throw ManufacturingDiagnostics.Create(
                ManufacturingFailureKind.PathTraversalBlocked,
                "MFG_SPILL_DIR_UNC",
                "Spill directory cannot be a UNC path.",
                privacySafe);
        }

        // Inspect every existing ancestor segment (and final target) for symlink/reparse points.
        try
        {
            if (isExplicit)
            {
                RejectSymlinkAncestors(full, privacySafe);
            }
            else
            {
                RejectSingleDirectoryIfSymlinkOrReparse(full, privacySafe);
            }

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

    private static void RejectSymlinkAncestors(string fullPath, bool privacySafe)
    {
        string? root = Path.GetPathRoot(fullPath);
        if (string.IsNullOrEmpty(root))
            return;

        string remainder = fullPath[root.Length..];
        string[] segments = remainder.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        string current = root;
        for (int i = 0; i < segments.Length; i++)
        {
            current = Path.Combine(current, segments[i]);
            RejectSingleDirectoryIfSymlinkOrReparse(current, privacySafe);
        }
    }

    private static void RejectSingleDirectoryIfSymlinkOrReparse(string path, bool privacySafe)
    {
        var info = new DirectoryInfo(path);
        if (info.LinkTarget is not null)
        {
            throw ManufacturingDiagnostics.Create(
                ManufacturingFailureKind.PathTraversalBlocked,
                "MFG_SPILL_DIR_SYMLINK",
                "Spill directory or an ancestor cannot be a symbolic link.",
                privacySafe);
        }

        if (Directory.Exists(path))
        {
            FileAttributes attrs = File.GetAttributes(path);
            if (attrs.HasFlag(FileAttributes.ReparsePoint))
            {
                throw ManufacturingDiagnostics.Create(
                    ManufacturingFailureKind.PathTraversalBlocked,
                    "MFG_SPILL_DIR_REPARSE",
                    "Spill directory or an ancestor cannot be a reparse point.",
                    privacySafe);
            }
        }
    }

    internal static bool ContainsControlChars(ReadOnlySpan<char> value)
    {
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c < 0x20 || c == 0x7F)
                return true;
        }

        return false;
    }

    internal static bool IsUncPath(ReadOnlySpan<char> value) =>
        value.StartsWith("\\\\", StringComparison.Ordinal) || value.StartsWith("//", StringComparison.Ordinal);
}
