using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Xml.Internal.Reader;

namespace System.Text.Xml;

/// <summary>
/// Out-of-line exception helpers for hot XML reader, writer, and scalar code paths.
/// Marking these methods <see cref="MethodImplOptions.NoInlining"/> and <see cref="DoesNotReturnAttribute"/>
/// removes <c>throw</c> opcodes and exception-construction IL from hot leaf methods so RyuJIT can inline
/// them and keep cold error paths out of the hot instruction cache.
/// </summary>
internal static class ThrowHelper
{
    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void ThrowFormatException(string message) =>
        throw new FormatException(message);

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void ThrowInvalidOperationException() =>
        throw new InvalidOperationException();

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void ThrowInvalidOperationException(string message) =>
        throw new InvalidOperationException(message);

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void ThrowArgumentException(string message) =>
#pragma warning disable MA0015 // Callers explicitly pass no ParamName when message-only ArgumentException is part of the contract.
        throw new ArgumentException(message);
#pragma warning restore MA0015

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void ThrowArgumentException(string? message, string? paramName) =>
        throw new ArgumentException(message, paramName);

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void ThrowArgumentOutOfRangeException(string? paramName) =>
        throw new ArgumentOutOfRangeException(paramName);

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void ThrowArgumentOutOfRangeException(string? paramName, string? message) =>
        throw new ArgumentOutOfRangeException(paramName, message);

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void ThrowNotSupportedException(string message) =>
        throw new NotSupportedException(message);

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void ThrowOverflowException(string message) =>
        throw new OverflowException(message);

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void ThrowXmlProcessingException(string message) =>
        throw new XmlProcessingException(message);

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void ThrowXmlProcessingException(string message, XmlProcessingFailureKind failureKind) =>
        throw new XmlProcessingException(message, failureKind);

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void ThrowXmlProcessingException(string message, Exception? innerException, int lineNumber = 0, int linePosition = 0, string? sourceUri = null) =>
        throw new XmlProcessingException(message, innerException, lineNumber, linePosition, sourceUri);

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void ThrowNullReferenceException() =>
#pragma warning disable CA2201, MA0012 // Preserves BCL unbox/nullable default-check exception parity.
        throw new NullReferenceException();
#pragma warning restore CA2201, MA0012

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void ThrowIndexOutOfRangeException() =>
#pragma warning disable CA2201, MA0012 // Preserves BCL XmlNameTable.Add/Get exact IndexOutOfRangeException contract.
        throw new IndexOutOfRangeException();
#pragma warning restore CA2201, MA0012

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void ThrowInvalidCastException(string message) =>
        throw new InvalidCastException(message);

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void ThrowIOException(string message) =>
        throw new IOException(message);

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void ThrowOperationCanceledException(CancellationToken cancellationToken) =>
        throw new OperationCanceledException(cancellationToken);

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void ThrowStagingBudgetExceeded() =>
        throw new InvalidOperationException("Operation staging budget exceeded.");

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void ThrowInvalidBase64() =>
        throw new FormatException("The input is not a valid Base-64 string.");

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void ThrowParserFailure(ParserErrorCode code, string message, SourceLocation location) =>
        throw new ParserFailure(code, message, location);

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void ThrowXmlByteReaderFallback(string reason) =>
        throw new XmlByteReaderFallbackException(reason);

    // ---- Frequently-repeated hot-path error messages ----

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void ThrowElementDepthQuotaExceeded() =>
        throw new XmlProcessingException("Element depth quota exceeded.", XmlProcessingFailureKind.MaxDepthExceeded);

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void ThrowAttributeQuotaExceeded() =>
        throw new XmlProcessingException("Attribute quota exceeded.", XmlProcessingFailureKind.MaxAttributesExceeded);

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void ThrowNamespaceDeclarationQuotaExceeded() =>
        throw new XmlProcessingException("Namespace declaration quota exceeded.", XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded);

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void ThrowReaderElementDepthQuotaExceeded() =>
        throw new XmlProcessingException("Element depth quota exceeded.", XmlProcessingFailureKind.MaxDepthExceeded);

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void ThrowReaderXmlNameLengthQuotaExceeded() =>
        throw new XmlProcessingException("XML name length quota exceeded.", XmlProcessingFailureKind.MaxNameLengthExceeded);

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void ThrowReaderAttributeQuotaExceeded() =>
        throw new XmlProcessingException("Attribute quota exceeded.", XmlProcessingFailureKind.MaxAttributesExceeded);

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void ThrowReaderNamespaceDeclarationQuotaExceeded() =>
        throw new XmlProcessingException("XML namespace declaration quota exceeded.", XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded);

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void ThrowReaderDtdProhibited() =>
        throw new XmlProcessingException("DTD declarations are not supported by Utf8XmlReader.", XmlProcessingFailureKind.DtdProhibited);

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void ThrowDocumentByteLimitExceeded() =>
        throw new XmlProcessingException("The XML document exceeds the byte limit.", XmlProcessingFailureKind.MaxSizeExceeded);

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void ThrowPrefixLengthLimitExceeded() =>
        throw new XmlProcessingException("The XML namespace prefix exceeds the maximum supported length.", XmlProcessingFailureKind.MaxNameLengthExceeded);

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void ThrowWriterClosedOrFaulted() =>
        throw new InvalidOperationException("The writer is closed, faulted or active in a sink callback.");

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void ThrowDocumentComplete() =>
        throw new InvalidOperationException("The document is complete.");

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void ThrowBase64ContentRestricted() =>
        throw new InvalidOperationException("Only base64 slices or the element end are allowed during base64 content.");

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void ThrowSinkReentered() =>
        throw new InvalidOperationException("A sink callback attempted to reenter the writer.");

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void ThrowNotAScalarXmlValue(Type type) =>
        throw new NotSupportedException(string.Create(CultureInfo.InvariantCulture, $"'{type}' is not a scalar XML value."));

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void ThrowInvalidBooleanFormat(string text) =>
        throw new FormatException(string.Create(CultureInfo.InvariantCulture, $"The string '{text}' is not a valid Boolean value."));

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void ThrowUndeclaredNamespacePrefix(string prefix, SourceLocation location) =>
        throw new ParserFailure(ParserErrorCode.MalformedDocument, "Undeclared namespace prefix '" + prefix + "'.", location);

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void ThrowNullCannotRepresentInvalidOp(Type type) =>
        throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"Null cannot represent '{type}'."));

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void ThrowValueNotAssignable(Type type, string? paramName = null) =>
#pragma warning disable MA0015 // Callers explicitly pass null when ParamName == null is pinned by the contract.
        throw new ArgumentException(string.Create(CultureInfo.InvariantCulture, $"Value is not assignable to '{type}'."), paramName);
#pragma warning restore MA0015
}
