using System.Buffers;
using System.Runtime.InteropServices;
using CoreXml.Internal;
using System.Text;

namespace CoreXml;

/// <summary>
/// Pure UTF-8 RFC 3986 §5.2 URI reference resolution and W3C Canonical XML 1.1 §2.4 / Appendix A
/// <c>xml:base</c> URI joining helpers with zero intermediate <see cref="Uri"/> allocations.
/// </summary>
public static class XmlBaseUri
{
    private const int StackThreshold = 512;

    /// <summary>
    /// Returns the worst-case UTF-8 destination buffer size in bytes required to resolve
    /// <paramref name="relativeUriByteLength"/> against <paramref name="baseUriByteLength"/>.
    /// </summary>
    public static int GetMaxResolvedByteCount(int baseUriByteLength, int relativeUriByteLength)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(baseUriByteLength);
        ArgumentOutOfRangeException.ThrowIfNegative(relativeUriByteLength);
        return checked(baseUriByteLength + relativeUriByteLength + 6);
    }

    /// <summary>Returns <paramref name="uri"/> with any <c>#fragment</c> component removed.</summary>
    public static ReadOnlySpan<byte> StripFragment(ReadOnlySpan<byte> uri)
    {
        int hashIdx = uri.IndexOf((byte)'#');
        return hashIdx >= 0 ? uri[..hashIdx] : uri;
    }

    /// <summary>
    /// Resolves <paramref name="relativeUri"/> against <paramref name="baseUri"/> per RFC 3986 §5.2.2
    /// and W3C XML Base, writing UTF-8 bytes into <paramref name="destination"/>.
    /// </summary>
    /// <returns><see langword="true"/> if <paramref name="destination"/> was large enough; otherwise <see langword="false"/>.</returns>
    public static bool TryResolve(
        ReadOnlySpan<byte> baseUri,
        ReadOnlySpan<byte> relativeUri,
        Span<byte> destination,
        out int bytesWritten) =>
        TryResolveCore(baseUri, relativeUri, c14n11Mode: false, destination, out bytesWritten);

    /// <summary>
    /// Resolves <paramref name="relativeUri"/> against <paramref name="baseUri"/> per RFC 3986 §5.2.2 and W3C XML Base.
    /// </summary>
    public static string Resolve(string? baseUri, string relativeUri)
    {
        ArgumentNullException.ThrowIfNull(relativeUri);
        return ResolveStringCore(baseUri ?? string.Empty, relativeUri, c14n11Mode: false);
    }

    /// <summary>
    /// Joins <paramref name="baseUri"/> and <paramref name="relativeUri"/> per W3C Canonical XML 1.1 §2.4
    /// and Appendix A (discarding fragments, normalizing trailing <c>..</c> on the base path, and preserving
    /// leading <c>../</c> segments on relative paths).
    /// </summary>
    /// <returns><see langword="true"/> if <paramref name="destination"/> was large enough; otherwise <see langword="false"/>.</returns>
    public static bool TryJoinC14n11(
        ReadOnlySpan<byte> baseUri,
        ReadOnlySpan<byte> relativeUri,
        Span<byte> destination,
        out int bytesWritten) =>
        TryResolveCore(baseUri, relativeUri, c14n11Mode: true, destination, out bytesWritten);

    /// <summary>
    /// Joins <paramref name="baseUri"/> and <paramref name="relativeUri"/> per W3C Canonical XML 1.1 §2.4 and Appendix A.
    /// </summary>
    public static string JoinC14n11(string? baseUri, string relativeUri)
    {
        ArgumentNullException.ThrowIfNull(relativeUri);
        return ResolveStringCore(baseUri ?? string.Empty, relativeUri, c14n11Mode: true);
    }

    /// <summary>
    /// Removes <c>.</c> and <c>..</c> dot segments from a UTF-8 URI path into <paramref name="destination"/>.
    /// Set <paramref name="preserveLeadingDotDot"/> to <see langword="false"/> for standard RFC 3986 §5.2.4
    /// or <see langword="true"/> for W3C Canonical XML 1.1 Appendix A.
    /// </summary>
    /// <returns>The number of UTF-8 bytes written to <paramref name="destination"/>.</returns>
    public static int RemoveDotSegments(
        ReadOnlySpan<byte> inputPath,
        Span<byte> destination,
        bool preserveLeadingDotDot = false)
    {
        if (inputPath.IsEmpty)
            return 0;

        int requiredDest = preserveLeadingDotDot ? checked(inputPath.Length + 1) : inputPath.Length;
        if (destination.Length < requiredDest)
            ThrowHelper.ThrowArgumentException("Destination buffer is too small for dot-segment normalization.", nameof(destination));

        int workCap = checked(inputPath.Length + 2);
        byte[]? rentedWork = null;
        try
        {
            StackBuffer512<byte> workStorage = default;
            Span<byte> work = workCap <= StackThreshold
                ? workStorage.AsSpan()
                : (rentedWork = ArrayPool<byte>.Shared.Rent(workCap));

            // Keep 1 byte headroom at index 0 so in-place prefix replacements never underflow.
            int inStart = 1;
            inputPath.CopyTo(work[inStart..]);
            int inEnd = inStart + inputPath.Length;
            int outLen = 0;

            while (inStart < inEnd)
            {
                ReadOnlySpan<byte> rem = work[inStart..inEnd];

                // Rule 2A: "./" or "../" prefix.
                if (rem.StartsWith("./"u8))
                {
                    inStart += 2;
                }
                else if (rem.StartsWith("../"u8))
                {
                    if (preserveLeadingDotDot)
                    {
                        destination[outLen++] = (byte)'.';
                        destination[outLen++] = (byte)'.';
                        destination[outLen++] = (byte)'/';
                    }
                    inStart += 3;
                }
                // Rule 2B: "/./" or "/." prefix.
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
                // Rule 2C: "/../" or "/.." prefix.
                else if (rem.StartsWith("/../"u8) || rem.SequenceEqual("/.."u8))
                {
                    bool hadTrailingSlash = rem.Length >= 4;
                    ReadOnlySpan<byte> curOut = destination[..outLen];

                    if (outLen == 0)
                    {
                        inStart += hadTrailingSlash ? 3 : 2;
                        work[inStart] = (byte)'/';
                    }
                    else if (preserveLeadingDotDot && (curOut.SequenceEqual(".."u8) || curOut.EndsWith("/.."u8)))
                    {
                        // C14N 1.1 Appendix A: cannot pop a preserved ".." segment.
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
                            outLen = lastSlash;
                            inStart += hadTrailingSlash ? 3 : 2;
                            work[inStart] = (byte)'/';
                        }
                        else if (preserveLeadingDotDot)
                        {
                            // C14N 1.1 Appendix A: relative first segment cancels completely without injecting '/'.
                            outLen = 0;
                            inStart += hadTrailingSlash ? 4 : 3;
                        }
                        else
                        {
                            // Standard RFC 3986 §5.2.4: pop entire single segment and replace prefix with '/'.
                            outLen = 0;
                            inStart += hadTrailingSlash ? 3 : 2;
                            work[inStart] = (byte)'/';
                        }
                    }
                }
                // Rule 2D: "." or ".." exact match.
                else if (rem.SequenceEqual("."u8))
                {
                    inStart = inEnd;
                }
                else if (rem.SequenceEqual(".."u8))
                {
                    if (preserveLeadingDotDot)
                    {
                        destination[outLen++] = (byte)'.';
                        destination[outLen++] = (byte)'.';
                        destination[outLen++] = (byte)'/';
                    }
                    inStart = inEnd;
                }
                // Rule 2E: Move first path segment (including optional initial '/') up to next '/'.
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
                ArrayPool<byte>.Shared.Return(rentedWork, clearArray: true);
        }
    }

    private static string ResolveStringCore(string baseUri, string relativeUri, bool c14n11Mode)
    {
        int baseMax = Encoding.UTF8.GetByteCount(baseUri);
        int relMax = Encoding.UTF8.GetByteCount(relativeUri);
        int destCap = GetMaxResolvedByteCount(baseMax, relMax);

        byte[]? rentedBase = null;
        byte[]? rentedRel = null;
        byte[]? rentedOut = null;
        try
        {
            StackBuffer512<byte> baseStorage = default;
            Span<byte> baseBuf = baseMax <= StackThreshold
                ? baseStorage.AsSpan()
                : (rentedBase = ArrayPool<byte>.Shared.Rent(baseMax));
            StackBuffer512<byte> relStorage = default;
            Span<byte> relBuf = relMax <= StackThreshold
                ? relStorage.AsSpan()
                : (rentedRel = ArrayPool<byte>.Shared.Rent(relMax));
            StackBuffer512<byte> outStorage = default;
            Span<byte> outBuf = destCap <= StackThreshold
                ? outStorage.AsSpan()
                : (rentedOut = ArrayPool<byte>.Shared.Rent(destCap));

            int baseLen = Encoding.UTF8.GetBytes(baseUri.AsSpan(), baseBuf);
            int relLen = Encoding.UTF8.GetBytes(relativeUri.AsSpan(), relBuf);

            if (!TryResolveCore(baseBuf[..baseLen], relBuf[..relLen], c14n11Mode, outBuf, out int written))
                ThrowHelper.ThrowInvalidOperationException("Resolved URI exceeded computed buffer capacity.");

            return written == 0 ? string.Empty : Encoding.UTF8.GetString(outBuf[..written]);
        }
        finally
        {
            if (rentedBase is not null) ArrayPool<byte>.Shared.Return(rentedBase, clearArray: true);
            if (rentedRel is not null) ArrayPool<byte>.Shared.Return(rentedRel, clearArray: true);
            if (rentedOut is not null) ArrayPool<byte>.Shared.Return(rentedOut, clearArray: true);
        }
    }

    private static bool TryResolveCore(
        ReadOnlySpan<byte> baseUri,
        ReadOnlySpan<byte> relativeUri,
        bool c14n11Mode,
        Span<byte> destination,
        out int bytesWritten)
    {
        UriComponents b = ParseUri(baseUri, stripFragment: true);
        UriComponents r = ParseUri(relativeUri, stripFragment: c14n11Mode);

        bool targetHasScheme;
        ReadOnlySpan<byte> targetScheme;
        bool targetHasAuthority;
        ReadOnlySpan<byte> targetAuthority;
        bool targetHasQuery;
        ReadOnlySpan<byte> targetQuery;
        bool targetHasFragment = !c14n11Mode && r.HasFragment;
        ReadOnlySpan<byte> targetFragment = targetHasFragment ? r.Fragment : default;

        int maxPathLen = checked(b.Path.Length + r.Path.Length + 6);
        byte[]? rentedMerge = null;
        byte[]? rentedNorm = null;

        try
        {
            StackBuffer512<byte> mergeStorage = default;
            Span<byte> mergeBuf = maxPathLen <= StackThreshold
                ? mergeStorage.AsSpan()
                : (rentedMerge = ArrayPool<byte>.Shared.Rent(maxPathLen));
            StackBuffer512<byte> normStorage = default;
            Span<byte> normBuf = maxPathLen <= StackThreshold
                ? normStorage.AsSpan()
                : (rentedNorm = ArrayPool<byte>.Shared.Rent(maxPathLen));

            scoped ReadOnlySpan<byte> targetPath;

            if (r.HasScheme)
            {
                targetHasScheme = true;
                targetScheme = r.Scheme;
                targetHasAuthority = r.HasAuthority;
                targetAuthority = r.Authority;
                int normLen = RemoveDotSegments(r.Path, normBuf, preserveLeadingDotDot: c14n11Mode);
                targetPath = normBuf[..normLen];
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
                    int normLen = RemoveDotSegments(r.Path, normBuf, preserveLeadingDotDot: c14n11Mode);
                    targetPath = normBuf[..normLen];
                    targetHasQuery = r.HasQuery;
                    targetQuery = r.Query;
                }
                else
                {
                    targetHasAuthority = b.HasAuthority;
                    targetAuthority = b.Authority;

                    if (r.Path.IsEmpty)
                    {
                        if (c14n11Mode)
                        {
                            ReadOnlySpan<byte> basePath = PrepareBasePathForC14n11(b.Path, mergeBuf);
                            int normLen = RemoveDotSegments(basePath, normBuf, preserveLeadingDotDot: true);
                            targetPath = normBuf[..normLen];
                        }
                        else
                        {
                            targetPath = b.Path;
                        }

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
                            int normLen = RemoveDotSegments(r.Path, normBuf, preserveLeadingDotDot: c14n11Mode);
                            targetPath = normBuf[..normLen];
                        }
                        else
                        {
                            int mergedLen = MergePaths(b.HasAuthority, b.Path, r.Path, mergeBuf, c14n11Mode);
                            int normLen = RemoveDotSegments(mergeBuf[..mergedLen], normBuf, preserveLeadingDotDot: c14n11Mode);
                            targetPath = normBuf[..normLen];
                        }

                        targetHasQuery = r.HasQuery;
                        targetQuery = r.Query;
                    }
                }
            }

            int totalLen =
                (targetHasScheme ? targetScheme.Length + 1 : 0) +
                (targetHasAuthority ? 2 + targetAuthority.Length : 0) +
                targetPath.Length +
                (targetHasQuery ? 1 + targetQuery.Length : 0) +
                (targetHasFragment ? 1 + targetFragment.Length : 0);

            if (totalLen > destination.Length)
            {
                bytesWritten = 0;
                return false;
            }

            int pos = 0;
            if (targetHasScheme)
            {
                targetScheme.CopyTo(destination[pos..]);
                pos += targetScheme.Length;
                destination[pos++] = (byte)':';
            }

            if (targetHasAuthority)
            {
                destination[pos++] = (byte)'/';
                destination[pos++] = (byte)'/';
                targetAuthority.CopyTo(destination[pos..]);
                pos += targetAuthority.Length;
            }

            if (!targetPath.IsEmpty)
            {
                targetPath.CopyTo(destination[pos..]);
                pos += targetPath.Length;
            }

            if (targetHasQuery)
            {
                destination[pos++] = (byte)'?';
                targetQuery.CopyTo(destination[pos..]);
                pos += targetQuery.Length;
            }

            if (targetHasFragment)
            {
                destination[pos++] = (byte)'#';
                targetFragment.CopyTo(destination[pos..]);
                pos += targetFragment.Length;
            }

            bytesWritten = pos;
            return true;
        }
        finally
        {
            if (rentedMerge is not null) ArrayPool<byte>.Shared.Return(rentedMerge, clearArray: true);
            if (rentedNorm is not null) ArrayPool<byte>.Shared.Return(rentedNorm, clearArray: true);
        }
    }

    private static ReadOnlySpan<byte> PrepareBasePathForC14n11(ReadOnlySpan<byte> basePath, Span<byte> scratch)
    {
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
        Span<byte> destination,
        bool c14n11Mode)
    {
        if (baseHasAuthority && basePath.IsEmpty)
        {
            destination[0] = (byte)'/';
            relativePath.CopyTo(destination[1..]);
            return 1 + relativePath.Length;
        }

        int pos = 0;
        if (c14n11Mode && EndsWithDotDotSegment(basePath))
        {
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

    private static UriComponents ParseUri(ReadOnlySpan<byte> uri, bool stripFragment)
    {
        bool hasFragment = false;
        ReadOnlySpan<byte> fragment = default;
        int hashIdx = uri.IndexOf((byte)'#');
        if (hashIdx >= 0)
        {
            if (!stripFragment)
            {
                hasFragment = true;
                fragment = uri[(hashIdx + 1)..];
            }
            uri = uri[..hashIdx];
        }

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

        return new UriComponents(hasScheme, scheme, hasAuthority, authority, path, hasQuery, query, hasFragment, fragment);
    }

    private static readonly SearchValues<byte> s_schemeContinuationBytes =
        SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789+-."u8);

    private static bool IsValidScheme(ReadOnlySpan<byte> candidate) =>
        !candidate.IsEmpty &&
        char.IsAsciiLetter((char)candidate[0]) &&
        !candidate[1..].ContainsAnyExcept(s_schemeContinuationBytes);

    [StructLayout(LayoutKind.Auto)]
    private readonly ref struct UriComponents(
        bool hasScheme,
        ReadOnlySpan<byte> scheme,
        bool hasAuthority,
        ReadOnlySpan<byte> authority,
        ReadOnlySpan<byte> path,
        bool hasQuery,
        ReadOnlySpan<byte> query,
        bool hasFragment,
        ReadOnlySpan<byte> fragment)
    {
        public readonly bool HasScheme = hasScheme;
        public readonly ReadOnlySpan<byte> Scheme = scheme;
        public readonly bool HasAuthority = hasAuthority;
        public readonly ReadOnlySpan<byte> Authority = authority;
        public readonly ReadOnlySpan<byte> Path = path;
        public readonly bool HasQuery = hasQuery;
        public readonly ReadOnlySpan<byte> Query = query;
        public readonly bool HasFragment = hasFragment;
        public readonly ReadOnlySpan<byte> Fragment = fragment;
    }
}
