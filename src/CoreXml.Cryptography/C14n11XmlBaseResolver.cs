using System.Buffers;
using System.Security.Cryptography;
using CoreXml.Internal;

namespace CoreXml.Cryptography;

/// <summary>
/// Zero-string, pure UTF-8 URI reference joiner and modified <c>remove_dot_segments</c> adapter
/// delegating to <see cref="XmlBaseUri"/> for W3C Canonical XML 1.1 (REC-xml-c14n11-20080502) §2.4 and Appendix A.
/// </summary>
internal static class C14n11XmlBaseResolver
{
    private const int StackThreshold = 512;

    /// <summary>
    /// Joins <paramref name="baseUri"/> and <paramref name="relativeUri"/> per W3C Canonical XML 1.1 §2.4 and Appendix A,
    /// appending the resolved UTF-8 URI bytes directly into <paramref name="arena"/>.
    /// </summary>
    internal static ArenaSlice JoinUriReferences(
        ReadOnlySpan<byte> baseUri,
        ReadOnlySpan<byte> relativeUri,
        ref Utf8ByteArena arena)
    {
        int maxLen = XmlBaseUri.GetMaxResolvedByteCount(baseUri.Length, relativeUri.Length);
        byte[]? rentedOut = null;
        StackBuffer512<byte> outBufStorage = default;
        try
        {
            Span<byte> outBuf = maxLen <= StackThreshold
                ? outBufStorage.AsSpan(StackThreshold)
                : (rentedOut = ArrayPool<byte>.Shared.Rent(maxLen));

            if (!XmlBaseUri.TryJoinC14n11(baseUri, relativeUri, outBuf, out int written) || written == 0)
                return ArenaSlice.Empty;

            return arena.Append(outBuf[..written]);
        }
        finally
        {
            if (rentedOut is not null)
            {
                CryptographicOperations.ZeroMemory(rentedOut.AsSpan(0, Math.Min(maxLen, rentedOut.Length)));
                ArrayPool<byte>.Shared.Return(rentedOut, clearArray: true);
            }
        }
    }

    /// <summary>
    /// Applies the W3C Canonical XML 1.1 Appendix A modified <c>remove_dot_segments</c> algorithm to a UTF-8 path.
    /// </summary>
    internal static int RemoveDotSegments(ReadOnlySpan<byte> inputPath, Span<byte> destination) =>
        XmlBaseUri.RemoveDotSegments(inputPath, destination, preserveLeadingDotDot: true);
}
