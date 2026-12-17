using System.Buffers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace System.Text.Xml.Cryptography;

/// <summary>
/// Zero-string, pure UTF-8 URI reference joiner and modified <c>remove_dot_segments</c> implementation
/// conforming to W3C Canonical XML 1.1 (REC-xml-c14n11-20080502) §2.4 and Appendix A (RFC 3986 §5.2.2 with C14N 1.1 fixups).
/// </summary>
internal static class C14n11XmlBaseResolver
{
    private const int StackThreshold = 512;

    /// <summary>
    /// Joins <paramref name="baseUri"/> and <paramref name="relativeUri"/> per W3C Canonical XML 1.1 §2.4 and Appendix A,
    /// appending the resolved UTF-8 URI bytes directly into <paramref name="arena"/>.
    /// Fragments are always discarded, schemes may be absent on the base URI, trailing <c>..</c> on the base path
    /// is normalized to <c>../</c> before merging, and modified <c>remove_dot_segments</c> preserves leading <c>../</c>
    /// on relative paths while collapsing cancelled relative paths to empty.
    /// </summary>
    internal static ArenaSlice JoinUriReferences(
        ReadOnlySpan<byte> baseUri,
        ReadOnlySpan<byte> relativeUri,
        ref Utf8ByteArena arena)
    {
        // RFC 3986 §5.2.2 + C14N 1.1 §2.4: discard fragment from both base and relative references.
        UriComponents b = ParseUriWithoutFragment(baseUri);
        UriComponents r = ParseUriWithoutFragment(relativeUri);

        bool targetHasScheme;
        ReadOnlySpan<byte> targetScheme;
        bool targetHasAuthority;
        ReadOnlySpan<byte> targetAuthority;
        bool targetHasQuery;
        ReadOnlySpan<byte> targetQuery;

        // Allocate a scratch buffer for merged + normalized path.
        // Worst-case merged length: b.Path.Length + 1 (trailing '/' for "..") + 1 (leading '/') + r.Path.Length + 2 (remove_dot_segments).
        int maxPathLen = checked(b.Path.Length + r.Path.Length + 6);
        byte[]? rentedMerge = null;
        byte[]? rentedNorm = null;

        try
        {
            Span<byte> mergeBuf = maxPathLen <= StackThreshold
                ? stackalloc byte[StackThreshold]
                : (rentedMerge = ArrayPool<byte>.Shared.Rent(maxPathLen));
            Span<byte> normBuf = maxPathLen <= StackThreshold
                ? stackalloc byte[StackThreshold]
                : (rentedNorm = ArrayPool<byte>.Shared.Rent(maxPathLen));

            int normLen;

            if (r.HasScheme)
            {
                targetHasScheme = true;
                targetScheme = r.Scheme;
                targetHasAuthority = r.HasAuthority;
                targetAuthority = r.Authority;
                normLen = RemoveDotSegments(r.Path, normBuf);
                targetHasQuery = r.HasQuery;
                targetQuery = r.Query;
            }
            else
            {
                targetHasScheme = b.HasScheme;
                targetScheme = b.Scheme;

                if (r.HasAuthority)
                {
                    targetHasAuthority = true;
                    targetAuthority = r.Authority;
                    normLen = RemoveDotSegments(r.Path, normBuf);
                    targetHasQuery = r.HasQuery;
                    targetQuery = r.Query;
                }
                else
                {
                    targetHasAuthority = b.HasAuthority;
                    targetAuthority = b.Authority;

                    if (r.Path.IsEmpty)
                    {
                        // C14N 1.1 §2.4: normalize base path (including trailing ".." -> "../" and remove_dot_segments).
                        ReadOnlySpan<byte> basePath = PrepareBasePathForC14n11(b.Path, mergeBuf);
                        normLen = RemoveDotSegments(basePath, normBuf);
                        if (r.HasQuery)
                        {
                            targetHasQuery = true;
                            targetQuery = r.Query;
                        }
                        else
                        {
                            targetHasQuery = b.HasQuery;
                            targetQuery = b.Query;
                        }
                    }
                    else
                    {
                        if (r.Path[0] == (byte)'/')
                        {
                            normLen = RemoveDotSegments(r.Path, normBuf);
                        }
                        else
                        {
                            int mergedLen = MergePaths(b.HasAuthority, b.Path, r.Path, mergeBuf);
                            normLen = RemoveDotSegments(mergeBuf[..mergedLen], normBuf);
                        }

                        targetHasQuery = r.HasQuery;
                        targetQuery = r.Query;
                    }
                }
            }

            ReadOnlySpan<byte> targetPath = normBuf[..normLen];

            // Recompose per RFC 3986 §5.3 (fragment is always omitted per C14N 1.1 §2.4).
            int totalLen =
                (targetHasScheme ? targetScheme.Length + 1 : 0) +
                (targetHasAuthority ? 2 + targetAuthority.Length : 0) +
                targetPath.Length +
                (targetHasQuery ? 1 + targetQuery.Length : 0);

            if (totalLen == 0)
                return ArenaSlice.Empty;

            byte[]? rentedOut = null;
            try
            {
                Span<byte> outBuf = totalLen <= StackThreshold
                    ? stackalloc byte[StackThreshold]
                    : (rentedOut = ArrayPool<byte>.Shared.Rent(totalLen));

                int pos = 0;
                if (targetHasScheme)
                {
                    targetScheme.CopyTo(outBuf[pos..]);
                    pos += targetScheme.Length;
                    outBuf[pos++] = (byte)':';
                }

                if (targetHasAuthority)
                {
                    outBuf[pos++] = (byte)'/';
                    outBuf[pos++] = (byte)'/';
                    targetAuthority.CopyTo(outBuf[pos..]);
                    pos += targetAuthority.Length;
                }

                if (!targetPath.IsEmpty)
                {
                    targetPath.CopyTo(outBuf[pos..]);
                    pos += targetPath.Length;
                }

                if (targetHasQuery)
                {
                    outBuf[pos++] = (byte)'?';
                    targetQuery.CopyTo(outBuf[pos..]);
                    pos += targetQuery.Length;
                }

                return arena.Append(outBuf[..pos]);
            }
            finally
            {
                if (rentedOut is not null)
                {
                    CryptographicOperations.ZeroMemory(rentedOut.AsSpan(0, Math.Min(totalLen, rentedOut.Length)));
                    ArrayPool<byte>.Shared.Return(rentedOut);
                }
            }
        }
        finally
        {
            if (rentedMerge is not null)
            {
                CryptographicOperations.ZeroMemory(rentedMerge.AsSpan(0, Math.Min(maxPathLen, rentedMerge.Length)));
                ArrayPool<byte>.Shared.Return(rentedMerge);
            }
            if (rentedNorm is not null)
            {
                CryptographicOperations.ZeroMemory(rentedNorm.AsSpan(0, Math.Min(maxPathLen, rentedNorm.Length)));
                ArrayPool<byte>.Shared.Return(rentedNorm);
            }
        }
    }

    /// <summary>
    /// Applies the W3C Canonical XML 1.1 Appendix A modified <c>remove_dot_segments</c> algorithm to a UTF-8 path.
    /// Exposed internally for direct unit testing against the W3C Appendix A test vector table.
    /// </summary>
    internal static int RemoveDotSegments(ReadOnlySpan<byte> inputPath, Span<byte> destination)
    {
        if (inputPath.IsEmpty)
            return 0;

        // Mutable working copy of remaining input (in-place prefix replacements never grow input beyond +1 byte).
        int workCap = inputPath.Length + 2;
        byte[]? rentedWork = null;
        try
        {
            Span<byte> work = workCap <= StackThreshold
                ? stackalloc byte[StackThreshold]
                : (rentedWork = ArrayPool<byte>.Shared.Rent(workCap));

            // Keep 1 byte headroom at the front so in-place prefix replacements can never underflow.
            int inStart = 1;
            inputPath.CopyTo(work[inStart..]);
            int inEnd = inStart + inputPath.Length;
            int outLen = 0;

            while (inStart < inEnd)
            {
                ReadOnlySpan<byte> rem = work[inStart..inEnd];

                // Rule 2A (C14N 1.1 Appendix A):
                // - If input starts with "./", remove "./".
                // - If input starts with "../", move "../" to output (preserving leading "../" on relative paths).
                if (rem.StartsWith("./"u8))
                {
                    inStart += 2;
                }
                else if (rem.StartsWith("../"u8))
                {
                    destination[outLen++] = (byte)'.';
                    destination[outLen++] = (byte)'.';
                    destination[outLen++] = (byte)'/';
                    inStart += 3;
                }
                // Rule 2B: If input starts with "/./" or equals "/.", replace prefix with "/".
                else if (rem.StartsWith("/./"u8))
                {
                    inStart += 2;
                    work[inStart] = (byte)'/';
                }
                else if (rem.SequenceEqual("/."u8))
                {
                    inStart += 1;
                    work[inStart] = (byte)'/';
                }
                // Rule 2C (C14N 1.1 Appendix A): If input starts with "/../" or equals "/..":
                else if (rem.StartsWith("/../"u8) || rem.SequenceEqual("/.."u8))
                {
                    bool hadTrailingSlash = rem.Length >= 4;
                    ReadOnlySpan<byte> curOut = destination[..outLen];

                    if (outLen == 0)
                    {
                        // Absolute path root clamp: replace "/../" or "/.." with "/".
                        inStart += hadTrailingSlash ? 3 : 2;
                        work[inStart] = (byte)'/';
                    }
                    else if (curOut.SequenceEqual(".."u8) || curOut.EndsWith("/.."u8))
                    {
                        // Cannot pop a preserved ".." segment: append "/.." to output and leave "/" in input.
                        destination[outLen++] = (byte)'/';
                        destination[outLen++] = (byte)'.';
                        destination[outLen++] = (byte)'.';
                        inStart += hadTrailingSlash ? 3 : 2;
                        work[inStart] = (byte)'/';
                    }
                    else
                    {
                        int lastSlash = curOut.LastIndexOf((byte)'/');
                        if (lastSlash >= 0)
                        {
                            // Remove "/lastseg" from output and replace "/../" or "/.." with "/" in input.
                            outLen = lastSlash;
                            inStart += hadTrailingSlash ? 3 : 2;
                            work[inStart] = (byte)'/';
                        }
                        else
                        {
                            // Output held only the first segment of a relative path (no leading '/'):
                            // clear output and consume the entire "/../" or "/.." without injecting a leading '/'.
                            outLen = 0;
                            inStart += hadTrailingSlash ? 4 : 3;
                        }
                    }
                }
                // Rule 2D (C14N 1.1 Appendix A):
                // - If input equals ".", remove it.
                // - If input equals "..", append "../" to output and finish.
                else if (rem.SequenceEqual("."u8))
                {
                    inStart = inEnd;
                }
                else if (rem.SequenceEqual(".."u8))
                {
                    destination[outLen++] = (byte)'.';
                    destination[outLen++] = (byte)'.';
                    destination[outLen++] = (byte)'/';
                    inStart = inEnd;
                }
                // Rule 2E: Move first path segment (including optional initial '/') up to (not including) next '/'.
                else
                {
                    int searchFrom = rem[0] == (byte)'/' ? 1 : 0;
                    int nextSlash = rem[searchFrom..].IndexOf((byte)'/');
                    int segLen = nextSlash < 0 ? rem.Length : searchFrom + nextSlash;
                    rem[..segLen].CopyTo(destination[outLen..]);
                    outLen += segLen;
                    inStart += segLen;
                }
            }

            return outLen;
        }
        finally
        {
            if (rentedWork is not null)
            {
                CryptographicOperations.ZeroMemory(rentedWork.AsSpan(0, Math.Min(workCap, rentedWork.Length)));
                ArrayPool<byte>.Shared.Return(rentedWork);
            }
        }
    }

    private static ReadOnlySpan<byte> PrepareBasePathForC14n11(ReadOnlySpan<byte> basePath, Span<byte> scratch)
    {
        // C14N 1.1 §2.4: if base URI path ends with ".." (either ".." or ".../.."), append "/".
        if (EndsWithDotDotSegment(basePath))
        {
            basePath.CopyTo(scratch);
            scratch[basePath.Length] = (byte)'/';
            return scratch[..(basePath.Length + 1)];
        }

        return basePath;
    }

    private static int MergePaths(
        bool baseHasAuthority,
        ReadOnlySpan<byte> basePath,
        ReadOnlySpan<byte> relativePath,
        Span<byte> destination)
    {
        // RFC 3986 §5.2.3 + C14N 1.1 §2.4 trailing ".." fixup.
        if (baseHasAuthority && basePath.IsEmpty)
        {
            destination[0] = (byte)'/';
            relativePath.CopyTo(destination[1..]);
            return 1 + relativePath.Length;
        }

        int pos = 0;
        if (EndsWithDotDotSegment(basePath))
        {
            // Effective base path has trailing '/' appended, so all of basePath + '/' is kept before relativePath.
            basePath.CopyTo(destination);
            pos = basePath.Length;
            destination[pos++] = (byte)'/';
        }
        else
        {
            int lastSlash = basePath.LastIndexOf((byte)'/');
            if (lastSlash >= 0)
            {
                int prefixLen = lastSlash + 1;
                basePath[..prefixLen].CopyTo(destination);
                pos = prefixLen;
            }
        }

        relativePath.CopyTo(destination[pos..]);
        return pos + relativePath.Length;
    }

    private static bool EndsWithDotDotSegment(ReadOnlySpan<byte> path) =>
        path.SequenceEqual(".."u8) || path.EndsWith("/.."u8);

    private static UriComponents ParseUriWithoutFragment(ReadOnlySpan<byte> uri)
    {
        // Discard '#' and everything after it.
        int hashIdx = uri.IndexOf((byte)'#');
        if (hashIdx >= 0)
            uri = uri[..hashIdx];

        bool hasQuery = false;
        ReadOnlySpan<byte> query = default;
        int qIdx = uri.IndexOf((byte)'?');
        if (qIdx >= 0)
        {
            hasQuery = true;
            query = uri[(qIdx + 1)..];
            uri = uri[..qIdx];
        }

        bool hasScheme = false;
        ReadOnlySpan<byte> scheme = default;
        int colonIdx = uri.IndexOf((byte)':');
        if (colonIdx > 0)
        {
            ReadOnlySpan<byte> candidate = uri[..colonIdx];
            if (IsValidScheme(candidate))
            {
                hasScheme = true;
                scheme = candidate;
                uri = uri[(colonIdx + 1)..];
            }
        }

        bool hasAuthority = false;
        ReadOnlySpan<byte> authority = default;
        ReadOnlySpan<byte> path;
        if (uri.StartsWith("//"u8))
        {
            hasAuthority = true;
            ReadOnlySpan<byte> afterSlashes = uri[2..];
            int pathSlash = afterSlashes.IndexOf((byte)'/');
            if (pathSlash >= 0)
            {
                authority = afterSlashes[..pathSlash];
                path = afterSlashes[pathSlash..];
            }
            else
            {
                authority = afterSlashes;
                path = default;
            }
        }
        else
        {
            path = uri;
        }

        return new UriComponents(hasScheme, scheme, hasAuthority, authority, path, hasQuery, query);
    }

    private static bool IsValidScheme(ReadOnlySpan<byte> candidate)
    {
        if (candidate.IsEmpty || !IsAsciiAlpha(candidate[0]))
            return false;

        for (int i = 1; i < candidate.Length; i++)
        {
            byte b = candidate[i];
            if (!IsAsciiAlpha(b) && (uint)(b - '0') > 9 && b != (byte)'+' && b != (byte)'-' && b != (byte)'.')
                return false;
        }

        return true;
    }

    private static bool IsAsciiAlpha(byte b) =>
        (uint)((b | 0x20) - 'a') <= ('z' - 'a');

    [StructLayout(LayoutKind.Auto)]
    private readonly ref struct UriComponents(
        bool hasScheme,
        ReadOnlySpan<byte> scheme,
        bool hasAuthority,
        ReadOnlySpan<byte> authority,
        ReadOnlySpan<byte> path,
        bool hasQuery,
        ReadOnlySpan<byte> query)
    {
        public readonly bool HasScheme = hasScheme;
        public readonly ReadOnlySpan<byte> Scheme = scheme;
        public readonly bool HasAuthority = hasAuthority;
        public readonly ReadOnlySpan<byte> Authority = authority;
        public readonly ReadOnlySpan<byte> Path = path;
        public readonly bool HasQuery = hasQuery;
        public readonly ReadOnlySpan<byte> Query = query;
    }
}
