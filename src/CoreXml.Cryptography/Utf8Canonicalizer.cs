using System.Buffers;
using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using CoreXml.Internal;

namespace CoreXml.Cryptography;

/// <summary>
/// Options controlling bounded UTF-8 XML canonicalization via <see cref="Utf8Canonicalizer"/>.
/// </summary>
public sealed class XmlCanonicalizationOptions
{
    private readonly XmlCanonicalizationAlgorithm _algorithm = XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments;
    private readonly XmlSecurityLimits _limits = XmlSecurityLimits.Default;
    private readonly ImmutableArray<string> _inclusiveNamespacePrefixes = [];

    /// <summary>Gets default Exclusive XML Canonicalization 1.0 (without comments) options.</summary>
    public static XmlCanonicalizationOptions Default { get; } = new();

    /// <summary>
    /// Gets or initializes the canonicalization algorithm.
    /// Supported: <see cref="XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments"/>,
    /// <see cref="XmlCanonicalizationAlgorithm.ExclusiveC14n10WithComments"/>,
    /// <see cref="XmlCanonicalizationAlgorithm.InclusiveC14n10WithoutComments"/>,
    /// <see cref="XmlCanonicalizationAlgorithm.InclusiveC14n10WithComments"/>,
    /// <see cref="XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments"/>, and
    /// <see cref="XmlCanonicalizationAlgorithm.InclusiveC14n11WithComments"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Security warning: Using any <c>WithComments</c> canonicalization variant authenticates XML comments
    /// as part of the signed or MACed byte stream. Downstream consumers must not concatenate text nodes
    /// across comment boundaries without preserving comment separation to prevent comment-injection ambiguity.
    /// </para>
    /// </remarks>
    public XmlCanonicalizationAlgorithm Algorithm
    {
        get => _algorithm;
        init
        {
            if (!Enum.IsDefined(value))
                throw new ArgumentOutOfRangeException(nameof(value));
            _algorithm = value;
        }
    }

    /// <summary>
    /// Gets or initializes optional Exclusive C14N 1.0 <c>InclusiveNamespaces PrefixList</c> tokens
    /// (valid NCNames or <c>#default</c>). Permitted only for Exclusive C14N profiles.
    /// </summary>
    public IReadOnlyList<string> InclusiveNamespacePrefixes
    {
        get => _inclusiveNamespacePrefixes;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            var builder = ImmutableArray.CreateBuilder<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string token in value)
            {
                if (string.IsNullOrWhiteSpace(token))
                    throw new ArgumentException("InclusiveNamespaces PrefixList cannot contain empty tokens.", nameof(value));
                if (!string.Equals(token, "#default", StringComparison.Ordinal) && !XmlName.IsValidNCName(token))
                {
                    throw new ArgumentException($"Invalid Exclusive C14N prefix token '{token}'.", nameof(value));
                }
                if (seen.Add(token))
                    builder.Add(token);
            }
            _inclusiveNamespacePrefixes = builder.ToImmutable();
        }
    }

    /// <summary>Gets or initializes the bounded resource limits enforced during canonicalization.</summary>
    public XmlSecurityLimits Limits
    {
        get => _limits;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            _limits = value;
        }
    }

    /// <summary>
    /// Gets or initializes the optional target selector. When <see langword="null"/> or <see cref="XmlTargetSelector.WholeDocument"/>,
    /// the whole XML document is canonicalized; otherwise only the selected subtree is canonicalized with preserved ancestor namespace context.
    /// </summary>
    public XmlTargetSelector? TargetSelector { get; init; }

    /// <summary>
    /// Gets or initializes whether to omit direct-child enveloped <c>ds:Signature</c> subtrees of the target element
    /// (equivalent to the XMLDSig <c>enveloped-signature</c> transform).
    /// </summary>
    public bool ExcludeEnvelopedSignature { get; init; }
}

internal sealed class CanonicalBudget
{
    public int RemainingCanonicalBytes;
    public long RemainingWorkUnits;

    public CanonicalBudget(XmlSecurityLimits limits)
    {
        RemainingCanonicalBytes = limits.MaxExpandedCanonicalBytes;
        RemainingWorkUnits = limits.MaxAggregateWorkUnits;
    }

    public void Debit(long writtenBytes, long workUnits)
    {
        RemainingCanonicalBytes = writtenBytes >= RemainingCanonicalBytes ? 0 : (int)(RemainingCanonicalBytes - writtenBytes);
        RemainingWorkUnits = workUnits >= RemainingWorkUnits ? 0 : RemainingWorkUnits - workUnits;
    }
}

/// <summary>
/// Streaming, bounded UTF-8 XML canonicalizer driven directly by <see cref="Utf8XmlReader"/> into
/// <see cref="IBufferWriter{T}"/> or <see cref="IncrementalHash"/> without constructing a DOM or complete canonical buffer.
/// </summary>
public static class Utf8Canonicalizer
{
    private static ReadOnlySpan<byte> XmlnsPrefixUtf8 => "xmlns"u8;
    private static ReadOnlySpan<byte> XmlPrefixUtf8 => "xml"u8;
    private static ReadOnlySpan<byte> XmlNamespaceUtf8 => "http://www.w3.org/XML/1998/namespace"u8;
    private static ReadOnlySpan<byte> XmlLangLocalNameUtf8 => "lang"u8;
    private static ReadOnlySpan<byte> XmlSpaceLocalNameUtf8 => "space"u8;
    private static ReadOnlySpan<byte> XmlBaseLocalNameUtf8 => "base"u8;
    private static ReadOnlySpan<byte> XmlnsNamespaceUtf8 => "http://www.w3.org/2000/xmlns/"u8;
    private static ReadOnlySpan<byte> XmlDsigNamespaceUtf8 => "http://www.w3.org/2000/09/xmldsig#"u8;
    private static ReadOnlySpan<byte> SignatureLocalNameUtf8 => "Signature"u8;
    private static ReadOnlySpan<byte> AmpEntity => "&amp;"u8;
    private static ReadOnlySpan<byte> LtEntity => "&lt;"u8;
    private static ReadOnlySpan<byte> GtEntity => "&gt;"u8;
    private static ReadOnlySpan<byte> QuotEntity => "&quot;"u8;
    private static ReadOnlySpan<byte> TabEntity => "&#x9;"u8;
    private static ReadOnlySpan<byte> LfEntity => "&#xA;"u8;
    private static ReadOnlySpan<byte> CrEntity => "&#xD;"u8;

    /// <summary>Canonicalizes UTF-8 XML bytes directly into <paramref name="destination"/>, returning total canonical UTF-8 bytes written.</summary>
    public static long Canonicalize(
        ReadOnlySpan<byte> utf8Xml,
        IBufferWriter<byte> destination,
        XmlCanonicalizationOptions? options = null,
        CancellationToken cancellationToken = default) =>
        Canonicalize(utf8Xml, destination, options, budget: null, cancellationToken);

    internal static long Canonicalize(
        ReadOnlySpan<byte> utf8Xml,
        IBufferWriter<byte> destination,
        XmlCanonicalizationOptions? options,
        CanonicalBudget? budget,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        XmlCanonicalizationOptions effective = options ?? XmlCanonicalizationOptions.Default;
        ValidateOptions(effective);
        if (utf8Xml.IsEmpty)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_EMPTY_INPUT");
        if (utf8Xml.Length > effective.Limits.MaxInputBytes)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES");

        var reader = CreateReader(utf8Xml, effective.Limits);
        var sink = new CanonicalSink(destination, hash: null, budget?.RemainingCanonicalBytes ?? effective.Limits.MaxExpandedCanonicalBytes);
        try
        {
            CanonicalizeCore(ref reader, ref sink, effective, targetOverride: null, elementMask: null, includeTopLevelNonElements: false, budget, cancellationToken);
            sink.Flush();
            return sink.TotalBytesWritten;
        }
        finally
        {
            sink.Dispose();
        }
    }

    /// <summary>Canonicalizes a possibly segmented UTF-8 XML <see cref="ReadOnlySequence{T}"/> directly into <paramref name="destination"/>.</summary>
    public static long Canonicalize(
        ReadOnlySequence<byte> utf8Xml,
        IBufferWriter<byte> destination,
        XmlCanonicalizationOptions? options = null,
        CancellationToken cancellationToken = default) =>
        Canonicalize(utf8Xml, destination, options, budget: null, cancellationToken);

    internal static long Canonicalize(
        ReadOnlySequence<byte> utf8Xml,
        IBufferWriter<byte> destination,
        XmlCanonicalizationOptions? options,
        CanonicalBudget? budget,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        XmlCanonicalizationOptions effective = options ?? XmlCanonicalizationOptions.Default;
        ValidateOptions(effective);
        if (utf8Xml.IsEmpty)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_EMPTY_INPUT");
        if (utf8Xml.Length > effective.Limits.MaxInputBytes)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES");

        var reader = CreateReader(utf8Xml, effective.Limits);
        var sink = new CanonicalSink(destination, hash: null, budget?.RemainingCanonicalBytes ?? effective.Limits.MaxExpandedCanonicalBytes);
        try
        {
            CanonicalizeCore(ref reader, ref sink, effective, targetOverride: null, elementMask: null, includeTopLevelNonElements: false, budget, cancellationToken);
            sink.Flush();
            return sink.TotalBytesWritten;
        }
        finally
        {
            sink.Dispose();
        }
    }

    /// <summary>Canonicalizes UTF-8 XML bytes into a newly allocated canonical UTF-8 byte array.</summary>
    public static byte[] CanonicalizeToUtf8Bytes(
        ReadOnlySpan<byte> utf8Xml,
        XmlCanonicalizationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        using var writer = new XmlPooledBufferWriter(Math.Min(Math.Max(utf8Xml.Length, 256), 65536), zeroBuffersOnDispose: true);
        _ = Canonicalize(utf8Xml, writer, options, cancellationToken);
        return writer.ToArray();
    }

    /// <summary>Canonicalizes a possibly segmented UTF-8 XML sequence into a newly allocated canonical UTF-8 byte array.</summary>
    public static byte[] CanonicalizeToUtf8Bytes(
        ReadOnlySequence<byte> utf8Xml,
        XmlCanonicalizationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        int hint = (int)Math.Min(Math.Max(utf8Xml.Length, 256), 65536);
        using var writer = new XmlPooledBufferWriter(hint, zeroBuffersOnDispose: true);
        _ = Canonicalize(utf8Xml, writer, options, cancellationToken);
        return writer.ToArray();
    }

    /// <summary>
    /// Streams canonical UTF-8 XML directly into an <see cref="IncrementalHash"/> without allocating a complete canonical buffer,
    /// returning the computed digest bytes.
    /// </summary>
    public static byte[] ComputeDigest(
        ReadOnlySpan<byte> utf8Xml,
        XmlDigestAlgorithm digestAlgorithm,
        XmlCanonicalizationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        StackBuffer64<byte> digestStorage = default;
        Span<byte> digest = digestStorage.AsSpan();
        int written = ComputeDigest(utf8Xml, digestAlgorithm, digest, options, cancellationToken);
        return digest[..written].ToArray();
    }

    /// <summary>
    /// Streams canonical UTF-8 XML from a possibly segmented sequence directly into an <see cref="IncrementalHash"/>
    /// without allocating a complete canonical buffer, returning the computed digest bytes.
    /// </summary>
    public static byte[] ComputeDigest(
        ReadOnlySequence<byte> utf8Xml,
        XmlDigestAlgorithm digestAlgorithm,
        XmlCanonicalizationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        StackBuffer64<byte> digestStorage = default;
        Span<byte> digest = digestStorage.AsSpan();
        int written = ComputeDigest(utf8Xml, digestAlgorithm, digest, options, cancellationToken);
        return digest[..written].ToArray();
    }

    /// <summary>
    /// Streams canonical UTF-8 XML directly into an <see cref="IncrementalHash"/> and writes the digest into <paramref name="digestDestination"/>.
    /// </summary>
    public static int ComputeDigest(
        ReadOnlySpan<byte> utf8Xml,
        XmlDigestAlgorithm digestAlgorithm,
        Span<byte> digestDestination,
        XmlCanonicalizationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        XmlCanonicalizationOptions effective = options ?? XmlCanonicalizationOptions.Default;
        ValidateOptions(effective);
        HashAlgorithmName hashName = GetHashAlgorithmName(digestAlgorithm, out int expectedLen);
        if (digestDestination.Length < expectedLen)
            throw new ArgumentException(string.Create(CultureInfo.InvariantCulture, $"Digest destination must be at least {expectedLen} bytes."), nameof(digestDestination));
        if (utf8Xml.IsEmpty)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_EMPTY_INPUT");
        if (utf8Xml.Length > effective.Limits.MaxInputBytes)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES");

        using IncrementalHash hasher = IncrementalHash.CreateHash(hashName);
        var reader = CreateReader(utf8Xml, effective.Limits);
        var sink = new CanonicalSink(writer: null, hasher, effective.Limits.MaxExpandedCanonicalBytes);
        try
        {
            CanonicalizeCore(ref reader, ref sink, effective, targetOverride: null, cancellationToken);
            sink.Flush();
            return hasher.GetHashAndReset(digestDestination);
        }
        finally
        {
            sink.Dispose();
        }
    }

    /// <summary>
    /// Streams canonical UTF-8 XML from a possibly segmented sequence directly into an <see cref="IncrementalHash"/>
    /// and writes the digest into <paramref name="digestDestination"/>.
    /// </summary>
    public static int ComputeDigest(
        ReadOnlySequence<byte> utf8Xml,
        XmlDigestAlgorithm digestAlgorithm,
        Span<byte> digestDestination,
        XmlCanonicalizationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        XmlCanonicalizationOptions effective = options ?? XmlCanonicalizationOptions.Default;
        ValidateOptions(effective);
        HashAlgorithmName hashName = GetHashAlgorithmName(digestAlgorithm, out int expectedLen);
        if (digestDestination.Length < expectedLen)
            throw new ArgumentException(string.Create(CultureInfo.InvariantCulture, $"Digest destination must be at least {expectedLen} bytes."), nameof(digestDestination));
        if (utf8Xml.IsEmpty)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_EMPTY_INPUT");
        if (utf8Xml.Length > effective.Limits.MaxInputBytes)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES");

        using IncrementalHash hasher = IncrementalHash.CreateHash(hashName);
        var reader = CreateReader(utf8Xml, effective.Limits);
        var sink = new CanonicalSink(writer: null, hasher, effective.Limits.MaxExpandedCanonicalBytes);
        try
        {
            CanonicalizeCore(ref reader, ref sink, effective, targetOverride: null, cancellationToken);
            sink.Flush();
            return hasher.GetHashAndReset(digestDestination);
        }
        finally
        {
            sink.Dispose();
        }
    }

    /// <summary>
    /// Internal single-pass dual-sink canonicalization used by <see cref="XmlEnvelopedSignature"/>:
    /// simultaneously writes canonical UTF-8 bytes to <paramref name="destination"/> AND computes the reference digest.
    /// </summary>
    internal static int CanonicalizeAndHash(
        ReadOnlySpan<byte> utf8Xml,
        XmlDigestAlgorithm digestAlgorithm,
        Span<byte> digestDestination,
        IBufferWriter<byte> destination,
        XmlCanonicalizationOptions options,
        CancellationToken cancellationToken = default)
    {
        ValidateOptions(options);
        HashAlgorithmName hashName = GetHashAlgorithmName(digestAlgorithm, out int expectedLen);
        if (digestDestination.Length < expectedLen)
            throw new ArgumentException(string.Create(CultureInfo.InvariantCulture, $"Digest destination must be at least {expectedLen} bytes."), nameof(digestDestination));

        using IncrementalHash hasher = IncrementalHash.CreateHash(hashName);
        var reader = CreateReader(utf8Xml, options.Limits);
        var sink = new CanonicalSink(destination, hasher, options.Limits.MaxExpandedCanonicalBytes);
        try
        {
            CanonicalizeCore(ref reader, ref sink, options, targetOverride: null, cancellationToken);
            sink.Flush();
            return hasher.GetHashAndReset(digestDestination);
        }
        finally
        {
            sink.Dispose();
        }
    }

    internal static IncrementalHash CreateIncrementalHash(string digestAlgorithmUri, XmlCryptoProviderSet? providers, out int expectedBytes)
    {
        if (XmlSecurityAlgorithmUris.TryParseDigestAlgorithm(digestAlgorithmUri, out XmlDigestAlgorithm builtIn))
        {
            HashAlgorithmName hashName = GetHashAlgorithmName(builtIn, out expectedBytes);
            return IncrementalHash.CreateHash(hashName);
        }

        if (providers is not null && providers.TryGetDigestProvider(digestAlgorithmUri, out IXmlDigestAlgorithmProvider? provider) && provider is not null)
        {
            expectedBytes = provider.GetDigestByteLength(digestAlgorithmUri);
            if (expectedBytes <= 0)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedProvider, "CXML_SEC_UNSUPPORTED_PROVIDER_DIGEST");
            return provider.CreateIncrementalHash(digestAlgorithmUri);
        }

        throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_DIGEST_ALG");
    }

    internal static int ComputeDigestByUri(
        ReadOnlySpan<byte> utf8Xml,
        string digestAlgorithmUri,
        XmlCryptoProviderSet? providers,
        Span<byte> digestDestination,
        XmlCanonicalizationOptions options,
        CancellationToken cancellationToken = default) =>
        ComputeDigestByUri(utf8Xml, digestAlgorithmUri, providers, digestDestination, options, budget: null, cancellationToken);

    internal static int ComputeDigestByUri(
        ReadOnlySpan<byte> utf8Xml,
        string digestAlgorithmUri,
        XmlCryptoProviderSet? providers,
        Span<byte> digestDestination,
        XmlCanonicalizationOptions options,
        CanonicalBudget? budget,
        CancellationToken cancellationToken = default)
    {
        ValidateOptions(options);
        using IncrementalHash hasher = CreateIncrementalHash(digestAlgorithmUri, providers, out int expectedLen);
        if (digestDestination.Length < expectedLen)
            throw new ArgumentException(string.Create(CultureInfo.InvariantCulture, $"Digest destination must be at least {expectedLen} bytes."), nameof(digestDestination));
        if (utf8Xml.IsEmpty)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_EMPTY_INPUT");
        if (utf8Xml.Length > options.Limits.MaxInputBytes)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES");

        var reader = CreateReader(utf8Xml, options.Limits);
        var sink = new CanonicalSink(writer: null, hasher, budget?.RemainingCanonicalBytes ?? options.Limits.MaxExpandedCanonicalBytes);
        try
        {
            CanonicalizeCore(ref reader, ref sink, options, targetOverride: null, elementMask: null, includeTopLevelNonElements: false, budget, cancellationToken);
            sink.Flush();
            return hasher.GetHashAndReset(digestDestination);
        }
        finally
        {
            sink.Dispose();
        }
    }

    internal static int CanonicalizeAndHashByUri(
        ReadOnlySpan<byte> utf8Xml,
        string digestAlgorithmUri,
        XmlCryptoProviderSet? providers,
        Span<byte> digestDestination,
        IBufferWriter<byte> destination,
        XmlCanonicalizationOptions options,
        CancellationToken cancellationToken = default) =>
        CanonicalizeAndHashByUri(utf8Xml, digestAlgorithmUri, providers, digestDestination, destination, options, budget: null, cancellationToken);

    internal static int CanonicalizeAndHashByUri(
        ReadOnlySpan<byte> utf8Xml,
        string digestAlgorithmUri,
        XmlCryptoProviderSet? providers,
        Span<byte> digestDestination,
        IBufferWriter<byte> destination,
        XmlCanonicalizationOptions options,
        CanonicalBudget? budget,
        CancellationToken cancellationToken = default)
    {
        ValidateOptions(options);
        using IncrementalHash hasher = CreateIncrementalHash(digestAlgorithmUri, providers, out int expectedLen);
        if (digestDestination.Length < expectedLen)
            throw new ArgumentException(string.Create(CultureInfo.InvariantCulture, $"Digest destination must be at least {expectedLen} bytes."), nameof(digestDestination));

        var reader = CreateReader(utf8Xml, options.Limits);
        var sink = new CanonicalSink(destination, hasher, budget?.RemainingCanonicalBytes ?? options.Limits.MaxExpandedCanonicalBytes);
        try
        {
            CanonicalizeCore(ref reader, ref sink, options, targetOverride: null, elementMask: null, includeTopLevelNonElements: false, budget, cancellationToken);
            sink.Flush();
            return hasher.GetHashAndReset(digestDestination);
        }
        finally
        {
            sink.Dispose();
        }
    }

    /// <summary>
    /// Internal subtree canonicalization selecting a specific element ordinal (1-based <c>StartElement</c> visit index)
    /// while preserving all ancestor namespace bindings from the outer document (used to canonicalize <c>ds:SignedInfo</c>).
    /// </summary>
    internal static long CanonicalizeElementByOrdinal(
        ReadOnlySpan<byte> utf8Xml,
        int targetElementOrdinal,
        IBufferWriter<byte> destination,
        XmlCanonicalizationOptions options,
        CancellationToken cancellationToken = default) =>
        CanonicalizeElementByOrdinal(utf8Xml, targetElementOrdinal, destination, options, budget: null, cancellationToken);

    internal static long CanonicalizeElementByOrdinal(
        ReadOnlySpan<byte> utf8Xml,
        int targetElementOrdinal,
        IBufferWriter<byte> destination,
        XmlCanonicalizationOptions options,
        CanonicalBudget? budget,
        CancellationToken cancellationToken = default)
    {
        ValidateOptions(options);
        var reader = CreateReader(utf8Xml, options.Limits);
        var sink = new CanonicalSink(destination, hash: null, budget?.RemainingCanonicalBytes ?? options.Limits.MaxExpandedCanonicalBytes);
        try
        {
            CanonicalizeCore(ref reader, ref sink, options, targetOverride: targetElementOrdinal, elementMask: null, includeTopLevelNonElements: false, budget, cancellationToken);
            sink.Flush();
            return sink.TotalBytesWritten;
        }
        finally
        {
            sink.Dispose();
        }
    }

    /// <summary>
    /// Internal subset canonicalization driven by a 1-based element ordinal inclusion bitset (used by XMLDSig XPath Filter 2.0).
    /// Supports non-contiguous subsets while preserving W3C C14N 1.0, C14N 1.1, and Exclusive C14N namespace and <c>xml:*</c> rules.
    /// </summary>
    internal static long CanonicalizeFiltered(
        ReadOnlySpan<byte> utf8Xml,
        ulong[] includedElementBits,
        bool includeTopLevelNonElements,
        IBufferWriter<byte>? destination,
        IncrementalHash? hash,
        XmlCanonicalizationOptions options,
        CancellationToken cancellationToken = default)
    {
        ValidateOptions(options);
        if (options.ExcludeEnvelopedSignature ||
            (options.TargetSelector is { } ts && (!ts.IsWholeDocument || ts.ElementName is not null)))
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNSUPPORTED_FILTERED_C14N_OPTIONS");
        }
        if (utf8Xml.IsEmpty)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_EMPTY_INPUT");
        if (utf8Xml.Length > options.Limits.MaxInputBytes)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES");

        var reader = CreateReader(utf8Xml, options.Limits);
        var sink = new CanonicalSink(destination, hash, options.Limits.MaxExpandedCanonicalBytes);
        try
        {
            CanonicalizeCore(ref reader, ref sink, options, targetOverride: null, elementMask: includedElementBits, includeTopLevelNonElements, cancellationToken);
            sink.Flush();
            return sink.TotalBytesWritten;
        }
        finally
        {
            sink.Dispose();
        }
    }

    private static void ValidateOptions(XmlCanonicalizationOptions options)
    {
        switch (options.Algorithm)
        {
            case XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments:
            case XmlCanonicalizationAlgorithm.ExclusiveC14n10WithComments:
                break;
            case XmlCanonicalizationAlgorithm.InclusiveC14n10WithoutComments:
            case XmlCanonicalizationAlgorithm.InclusiveC14n10WithComments:
            case XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments:
            case XmlCanonicalizationAlgorithm.InclusiveC14n11WithComments:
                if (options.InclusiveNamespacePrefixes.Count > 0)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_INCLUSIVE_PREFIXES_FOR_INCLUSIVE_C14N");
                break;
            default:
                throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_C14N");
        }
    }

    internal static HashAlgorithmName GetHashAlgorithmName(XmlDigestAlgorithm algorithm, out int expectedBytes) => algorithm switch
    {
        XmlDigestAlgorithm.Sha256 => (expectedBytes = 32) > 0 ? HashAlgorithmName.SHA256 : default,
        XmlDigestAlgorithm.Sha384 => (expectedBytes = 48) > 0 ? HashAlgorithmName.SHA384 : default,
        XmlDigestAlgorithm.Sha512 => (expectedBytes = 64) > 0 ? HashAlgorithmName.SHA512 : default,
        _ => throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_DIGEST_ALG"),
    };

    private static Utf8XmlReader CreateReader(ReadOnlySpan<byte> utf8Xml, XmlSecurityLimits limits)
    {
        var state = CreateReaderState(limits);
        return new Utf8XmlReader(utf8Xml, isFinalBlock: true, state);
    }

    private static Utf8XmlReader CreateReader(ReadOnlySequence<byte> utf8Xml, XmlSecurityLimits limits)
    {
        var state = CreateReaderState(limits);
        return new Utf8XmlReader(utf8Xml, isFinalBlock: true, state);
    }

    private static Utf8XmlReaderState CreateReaderState(XmlSecurityLimits limits) =>
        new(new Utf8XmlReaderOptions
        {
            MaxDepth = limits.MaxDepth,
            MaxAttributes = limits.MaxAttributesPerElement,
            SkipComments = false,
            SkipProcessingInstructions = false,
            SkipWhitespace = false,
        });

    private static void CanonicalizeCore(
        ref Utf8XmlReader reader,
        ref CanonicalSink sink,
        XmlCanonicalizationOptions options,
        int? targetOverride,
        CancellationToken cancellationToken) =>
        CanonicalizeCore(ref reader, ref sink, options, targetOverride, elementMask: null, includeTopLevelNonElements: false, budget: null, cancellationToken);

    private static void CanonicalizeCore(
        ref Utf8XmlReader reader,
        ref CanonicalSink sink,
        XmlCanonicalizationOptions options,
        int? targetOverride,
        ulong[]? elementMask,
        bool includeTopLevelNonElements,
        CancellationToken cancellationToken) =>
        CanonicalizeCore(ref reader, ref sink, options, targetOverride, elementMask, includeTopLevelNonElements, budget: null, cancellationToken);

    private static void CanonicalizeCore(
        ref Utf8XmlReader reader,
        ref CanonicalSink sink,
        XmlCanonicalizationOptions options,
        int? targetOverride,
        ulong[]? elementMask,
        bool includeTopLevelNonElements,
        CanonicalBudget? budget,
        CancellationToken cancellationToken)
    {
        XmlSecurityLimits limits = options.Limits;
        long workLimit = budget?.RemainingWorkUnits ?? limits.MaxAggregateWorkUnits;
        bool isExclusive = XmlSecurityAlgorithmUris.IsExclusive(options.Algorithm);
        bool isC14n11 = options.Algorithm is XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments or XmlCanonicalizationAlgorithm.InclusiveC14n11WithComments;
        bool includeComments = options.Algorithm is
            XmlCanonicalizationAlgorithm.ExclusiveC14n10WithComments or
            XmlCanonicalizationAlgorithm.InclusiveC14n10WithComments or
            XmlCanonicalizationAlgorithm.InclusiveC14n11WithComments;

        bool isMasked = elementMask is not null;
        XmlTargetSelector? selector = targetOverride.HasValue || isMasked ? null : options.TargetSelector;
        bool isWholeDoc = !targetOverride.HasValue && !isMasked && (selector is null || selector.IsWholeDocument);

        // Pre-encode target/ID matching criteria to UTF-8 once (zero per-element string allocations).
        byte[]? expectedRootLocal = null;
        byte[]? expectedRootNs = null;
        byte[]? targetLocal = null;
        byte[]? targetNs = null;
        byte[]? idAttrLocal = null;
        byte[]? idAttrNs = null;
        byte[][]? ancestorLocals = null;
        byte[][]? ancestorNamespaces = null;

        if (selector is not null)
        {
            if (selector.IsWholeDocument)
            {
                if (selector.ElementName is { } er)
                {
                    expectedRootLocal = Encoding.UTF8.GetBytes(er.Name);
                    expectedRootNs = Encoding.UTF8.GetBytes(er.Namespace);
                }
            }
            else
            {
                targetLocal = Encoding.UTF8.GetBytes(selector.ElementName!.Name);
                targetNs = Encoding.UTF8.GetBytes(selector.ElementName.Namespace);
                if (selector.IdAttributeRule is { } idRule)
                {
                    idAttrLocal = idRule.LocalNameUtf8;
                    idAttrNs = idRule.NamespaceUriUtf8;
                }
                int ac = selector.ExpectedAncestorPath.Count;
                if (ac > 0)
                {
                    ancestorLocals = new byte[ac][];
                    ancestorNamespaces = new byte[ac][];
                    for (int i = 0; i < ac; i++)
                    {
                        ancestorLocals[i] = Encoding.UTF8.GetBytes(selector.ExpectedAncestorPath[i].Name);
                        ancestorNamespaces[i] = Encoding.UTF8.GetBytes(selector.ExpectedAncestorPath[i].Namespace);
                    }
                }
            }
        }

        // Pre-encode InclusiveNamespaces PrefixList to UTF-8 once.
        bool inclusiveHasDefault = false;
        byte[][]? inclusiveNamedPrefixes = null;
        int prefCount = options.InclusiveNamespacePrefixes.Count;
        if (prefCount > 0)
        {
            int namedCount = 0;
            for (int i = 0; i < prefCount; i++)
            {
                if (string.Equals(options.InclusiveNamespacePrefixes[i], "#default", StringComparison.Ordinal))
                    inclusiveHasDefault = true;
                else
                    namedCount++;
            }
            if (namedCount > 0)
            {
                inclusiveNamedPrefixes = new byte[namedCount][];
                int writeIdx = 0;
                for (int i = 0; i < prefCount; i++)
                {
                    string p = options.InclusiveNamespacePrefixes[i];
                    if (!string.Equals(p, "#default", StringComparison.Ordinal))
                        inclusiveNamedPrefixes[writeIdx++] = Encoding.UTF8.GetBytes(p);
                }
            }
        }

        int arenaCap = Math.Min(Math.Max(limits.MaxDecodedCharacters, 4096), 4 * 1024 * 1024);
        var arena = new Utf8ByteArena(4096, arenaCap);
        InlineBuffer16<ElementFrame> elemBuf = default;
        InlineBuffer16<NsBinding> inScopeBuf = default;
        InlineBuffer16<NsBinding> renderedBuf = default;
        InlineBuffer16<XmlInheritAttr> xmlInheritBuf = default;
        InlineBuffer16<AttrEntry> attrBuf = default;
        InlineBuffer16<NsEmitEntry> nsEmitBuf = default;

        var elementStack = new StackList<ElementFrame>(elemBuf);
        using var nsResolver = new Utf8XmlNamespaceResolver(limits.MaxNamespaceBindings);
        var inScopeNs = new StackList<NsBinding>(inScopeBuf);
        var renderedNs = new StackList<NsBinding>(renderedBuf);
        bool trackXmlInherit = !isExclusive && (!isWholeDoc || isMasked);
        var xmlInheritAttrs = new StackList<XmlInheritAttr>(xmlInheritBuf);
        var currentAttrs = new StackList<AttrEntry>(attrBuf);
        var nsToEmit = new StackList<NsEmitEntry>(nsEmitBuf);
        bool trackSeenIds = !isWholeDoc && !targetOverride.HasValue && !isMasked && idAttrLocal is not null;
        var seenIds = new PooledUtf8IdSet();

        int elementOrdinal = 0;
        bool seenRoot = false;
        bool rootClosed = false;
        bool inOutputSubtree = false;
        int outputRootDepth = -1;
        int skipEnvelopedDepth = -1;
        int targetMatchCount = 0;
        long workUnits = 0;
        long nextCancelCheck = 256;

        try
        {
            bool more = reader.Read();
            while (more)
            {
                ChargeWork(1, ref workUnits, ref nextCancelCheck, workLimit, cancellationToken);

                switch (reader.TokenType)
                {
                    case XmlTokenType.StartElement:
                    {
                        elementOrdinal++;
                        int depth = elementStack.Count + 1;
                        nsResolver.PushScope();

                        int arenaMark = arena.Mark();
                        int inScopeMark = inScopeNs.Count;
                        int renderedMark = renderedNs.Count;
                        int xmlInheritMark = trackXmlInherit ? xmlInheritAttrs.Count : 0;

                        ArenaSlice elemName = arena.AppendName(ref reader);
                        ArenaSlice elemPrefix = arena.AppendPrefix(ref reader);
                        ArenaSlice elemLocal = arena.AppendLocalName(ref reader);

                        currentAttrs.Clear();

                        while ((more = reader.Read()) && reader.TokenType == XmlTokenType.Attribute)
                        {
                            ChargeWork(1, ref workUnits, ref nextCancelCheck, workLimit, cancellationToken);

                            ArenaSlice aPrefix = arena.AppendPrefix(ref reader);
                            ArenaSlice aLocal = arena.AppendLocalName(ref reader);
                            ArenaSlice aVal = arena.AppendNormalizedValue(ref reader);

                            ReadOnlySpan<byte> aPrefixSpan = arena.GetSpan(aPrefix);
                            ReadOnlySpan<byte> aLocalSpan = arena.GetSpan(aLocal);

                            if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(aPrefixSpan, aLocalSpan, out ReadOnlySpan<byte> declaredPrefix))
                            {
                                ArenaSlice declPrefixSlice = declaredPrefix.IsEmpty ? ArenaSlice.Empty : aLocal;
                                PushInScopeNamespace(nsResolver, ref inScopeNs, ref arena, declPrefixSlice, aVal, depth, limits, workLimit, ref workUnits, ref nextCancelCheck, cancellationToken);
                            }
                            else
                            {
                                currentAttrs.Add(new AttrEntry(aPrefix, aLocal, ArenaSlice.Empty, aVal));
                            }
                        }

                        // Resolve element namespace
                        ArenaSlice elemNs = arena.ResolveNamespace(nsResolver, elemPrefix, isAttribute: false);

                        // Resolve attribute namespaces, verify expanded-name uniqueness, and inspect profile IDs
                        bool matchedIdAttr = false;
                        if (currentAttrs.Count > 0)
                            nsResolver.BeginAttributeCheck();
                        for (int i = 0; i < currentAttrs.Count; i++)
                        {
                            AttrEntry attr = currentAttrs[i];
                            ArenaSlice aNs = arena.ResolveNamespace(nsResolver, attr.Prefix, isAttribute: true);
                            attr = new AttrEntry(attr.Prefix, attr.Local, aNs, attr.Value);
                            currentAttrs[i] = attr;

                            if (!nsResolver.TryAddExpandedAttribute(arena.GetSpan(aNs), arena.GetSpan(attr.Local)))
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_DUPLICATE_ATTRIBUTE");

                            if (idAttrLocal is not null &&
                                arena.Equals(attr.Local, idAttrLocal) &&
                                arena.Equals(aNs, idAttrNs!))
                            {
                                ReadOnlySpan<byte> idSpan = arena.GetSpan(attr.Value);
                                if (!XmlName.IsValidNCName(idSpan))
                                    throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_INVALID_ID");
                                if (trackSeenIds)
                                {
                                    if (!seenIds.TryAdd(idSpan))
                                        throw XmlSecurityException.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_SEC_DUPLICATE_ID");
                                    if (seenIds.Count > limits.MaxIdsInDocument)
                                        throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_IDS");
                                }
                                matchedIdAttr = true;
                            }
                        }

                        if (depth == 1)
                        {
                            if (seenRoot)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MULTIPLE_ROOTS");
                            seenRoot = true;

                            if (expectedRootLocal is not null &&
                                (!arena.Equals(elemLocal, expectedRootLocal) || !arena.Equals(elemNs, expectedRootNs!)))
                            {
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.TargetNotFound, "CXML_SEC_TARGET_ROOT_MISMATCH");
                            }
                        }

                        // Determine whether this element starts or belongs to the output subset
                        bool startsOutputSubtree = false;
                        bool emitThisElement;
                        bool inheritOmittedAncestors = false;
                        int inheritStartIndex = 0;

                        if (isMasked)
                        {
                            bool parentEmitted = elementStack.Count > 0 && elementStack[^1].Emitted;
                            emitThisElement = IsBitSet(elementMask!, elementOrdinal);
                            if (emitThisElement)
                            {
                                targetMatchCount = 1;
                                if (!parentEmitted)
                                {
                                    inheritOmittedAncestors = true;
                                    // Inherit only omitted ancestors since the nearest emitted ancestor (if any).
                                    for (int s = elementStack.Count - 1; s >= 0; s--)
                                    {
                                        if (elementStack[s].Emitted)
                                        {
                                            inheritStartIndex = elementStack[s].XmlInheritMark;
                                            break;
                                        }
                                    }
                                }
                            }
                            else if (trackXmlInherit)
                            {
                                for (int i = 0; i < currentAttrs.Count; i++)
                                {
                                    AttrEntry attr = currentAttrs[i];
                                    if (arena.Equals(attr.Namespace, XmlNamespaceUtf8))
                                        xmlInheritAttrs.Add(new XmlInheritAttr(attr.Prefix, attr.Local, attr.Value, depth));
                                }
                            }
                        }
                        else
                        {
                            if (targetOverride.HasValue)
                            {
                                if (elementOrdinal == targetOverride.Value)
                                {
                                    startsOutputSubtree = true;
                                    targetMatchCount++;
                                }
                            }
                            else if (isWholeDoc)
                            {
                                if (depth == 1)
                                {
                                    startsOutputSubtree = true;
                                    targetMatchCount = 1;
                                }
                            }
                            else if ((idAttrLocal is null || matchedIdAttr) &&
                                arena.Equals(elemLocal, targetLocal!) &&
                                arena.Equals(elemNs, targetNs!) &&
                                AncestorPathMatches(ref elementStack, ref arena, ancestorLocals, ancestorNamespaces))
                            {
                                targetMatchCount++;
                                if (targetMatchCount > 1)
                                    throw XmlSecurityException.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_SEC_AMBIGUOUS_TARGET");
                                startsOutputSubtree = true;
                            }

                            if (startsOutputSubtree)
                            {
                                inOutputSubtree = true;
                                outputRootDepth = depth;
                            }
                            else if (trackXmlInherit && !inOutputSubtree)
                            {
                                // Record xml:* attributes strictly from omitted ancestors (never from the subtree root itself).
                                for (int i = 0; i < currentAttrs.Count; i++)
                                {
                                    AttrEntry attr = currentAttrs[i];
                                    if (arena.Equals(attr.Namespace, XmlNamespaceUtf8))
                                        xmlInheritAttrs.Add(new XmlInheritAttr(attr.Prefix, attr.Local, attr.Value, depth));
                                }
                            }

                            // Check enveloped <ds:Signature> exclusion (direct child of output target root)
                            if (inOutputSubtree && skipEnvelopedDepth < 0 &&
                                options.ExcludeEnvelopedSignature &&
                                depth == outputRootDepth + 1 &&
                                arena.Equals(elemLocal, SignatureLocalNameUtf8) &&
                                arena.Equals(elemNs, XmlDsigNamespaceUtf8))
                            {
                                skipEnvelopedDepth = depth;
                            }

                            emitThisElement = inOutputSubtree && skipEnvelopedDepth < 0;
                            inheritOmittedAncestors = startsOutputSubtree;
                        }

                        if (emitThisElement)
                        {
                            // Inclusive C14N 1.0 / 1.1 §2.4: inherit/fixup omitted ancestor xml:* attributes onto subtree root.
                            if (inheritOmittedAncestors && trackXmlInherit && xmlInheritAttrs.Count > inheritStartIndex)
                            {
                                if (isC14n11)
                                {
                                    AppendInheritedXmlAttributesC14n11(
                                        ref xmlInheritAttrs,
                                        inheritStartIndex,
                                        ref currentAttrs,
                                        ref arena,
                                        workLimit,
                                        ref workUnits,
                                        ref nextCancelCheck,
                                        cancellationToken);
                                }
                                else
                                {
                                    AppendInheritedXmlAttributes(ref xmlInheritAttrs, inheritStartIndex, ref currentAttrs, ref arena);
                                }
                            }

                            EmitCanonicalStartElement(
                                ref sink,
                                ref arena,
                                elemName,
                                elemPrefix,
                                depth,
                                isExclusive,
                                isContiguousChild: !isMasked && depth > outputRootDepth,
                                inScopeMark,
                                inclusiveHasDefault,
                                inclusiveNamedPrefixes,
                                ref inScopeNs,
                                ref renderedNs,
                                ref currentAttrs,
                                ref nsToEmit,
                                workLimit,
                                ref workUnits,
                                ref nextCancelCheck,
                                cancellationToken);
                        }

                        // Note: once we finish processing the start tag, we can rewind the temporary attribute values
                        // ONLY if we didn't store them in inScopeNs/renderedNs/xmlInheritAttrs. Because inScopeNs/renderedNs
                        // slices sit in the arena and are popped cleanly on EndElement, keeping arenaMark per depth bounds memory to O(depth * width)!
                        elementStack.Add(new ElementFrame(elemName, elemLocal, elemNs, depth, arenaMark, inScopeMark, renderedMark, xmlInheritMark, emitThisElement));
                        continue; // `more` is already positioned on the token following attributes
                    }

                    case XmlTokenType.EndElement:
                    {
                        if (elementStack.Count == 0)
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_UNBALANCED_XML");

                        ElementFrame frame = elementStack[^1];
                        elementStack.RemoveAt(elementStack.Count - 1);

                        if (frame.Emitted)
                        {
                            sink.WriteByte((byte)'<');
                            sink.WriteByte((byte)'/');
                            sink.WriteRaw(arena.GetSpan(frame.Name));
                            sink.WriteByte((byte)'>');
                        }

                        if (skipEnvelopedDepth == frame.Depth)
                            skipEnvelopedDepth = -1;

                        if (inOutputSubtree && frame.Depth == outputRootDepth)
                        {
                            inOutputSubtree = false;
                            outputRootDepth = -1;
                            if (targetOverride.HasValue)
                                return; // Caller already preflighted whole document; stop right after selected element closes.
                        }

                        if (frame.Depth == 1)
                            rootClosed = true;

                        // Pop all depth-scoped stacks and rewind UTF-8 arena immediately (O(depth) steady-state memory!)
                        nsResolver.PopScope();
                        for (int i = inScopeNs.Count - 1; i >= frame.InScopeMark; i--)
                        {
                            int shadowedIdx = inScopeNs[i].ShadowedIndex;
                            if (shadowedIdx >= 0)
                                inScopeNs[shadowedIdx].IsShadowed = false;
                        }
                        inScopeNs.RemoveRange(frame.InScopeMark, inScopeNs.Count - frame.InScopeMark);
                        renderedNs.RemoveRange(frame.RenderedMark, renderedNs.Count - frame.RenderedMark);
                        if (trackXmlInherit)
                            xmlInheritAttrs.RemoveRange(frame.XmlInheritMark, xmlInheritAttrs.Count - frame.XmlInheritMark);
                        arena.Rewind(frame.ArenaMark);
                        break;
                    }

                    case XmlTokenType.Text:
                    case XmlTokenType.Whitespace:
                    case XmlTokenType.CData:
                    {
                        bool emitContent = isMasked
                            ? (elementStack.Count > 0 && elementStack[^1].Emitted)
                            : (inOutputSubtree && skipEnvelopedDepth < 0);
                        if (emitContent)
                        {
                            WriteCanonicalText(ref reader, ref sink);
                        }
                        break;
                    }

                    case XmlTokenType.Comment:
                    {
                        if (!includeComments)
                            break;

                        bool emitInner = isMasked
                            ? (elementStack.Count > 0 && elementStack[^1].Emitted)
                            : (inOutputSubtree && skipEnvelopedDepth < 0);

                        if (emitInner)
                        {
                            sink.WriteRaw("<!--"u8);
                            WriteNormalizedCommentOrPiValue(ref reader, ref sink);
                            sink.WriteRaw("-->"u8);
                        }
                        else if ((isWholeDoc || (isMasked && includeTopLevelNonElements)) && elementStack.Count == 0)
                        {
                            if (rootClosed)
                                sink.WriteByte((byte)'\n');
                            sink.WriteRaw("<!--"u8);
                            WriteNormalizedCommentOrPiValue(ref reader, ref sink);
                            sink.WriteRaw("-->"u8);
                            if (!seenRoot)
                                sink.WriteByte((byte)'\n');
                        }
                        break;
                    }

                    case XmlTokenType.ProcessingInstruction:
                    {
                        bool emitInner = isMasked
                            ? (elementStack.Count > 0 && elementStack[^1].Emitted)
                            : (inOutputSubtree && skipEnvelopedDepth < 0);

                        if (emitInner)
                        {
                            WriteCanonicalProcessingInstruction(ref reader, ref sink, addLeadingNewline: false, addTrailingNewline: false);
                        }
                        else if ((isWholeDoc || (isMasked && includeTopLevelNonElements)) && elementStack.Count == 0)
                        {
                            WriteCanonicalProcessingInstruction(ref reader, ref sink, addLeadingNewline: rootClosed, addTrailingNewline: !seenRoot);
                        }
                        break;
                    }

                    case XmlTokenType.XmlDeclaration:
                        // C14N omits XML declarations, but W3C C14N 1.0/1.1 & Exc-C14N require XML 1.0 inputs.
                        XmlSecurityPreflight.ValidateXmlDeclarationVersion(ref reader);
                        break;

                    default:
                        break;
                }

                more = reader.Read();
            }

            if (elementStack.Count != 0 || !seenRoot)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_UNBALANCED_XML");

            if (!isMasked && targetMatchCount == 0)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.TargetNotFound, "CXML_SEC_TARGET_NOT_FOUND");
        }
        catch (XmlSecurityException)
        {
            throw;
        }
        catch (FormatException ex)
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML", ex);
        }
        catch (NotSupportedException ex)
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML", ex);
        }
        catch (XmlProcessingException ex)
        {
            throw XmlSecurityException.FromProcessingException(ex);
        }
        catch (InvalidOperationException ex)
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML", ex);
        }
        finally
        {
            budget?.Debit(sink.TotalBytesWritten, workUnits);
            elementStack.Dispose();
            inScopeNs.Dispose();
            renderedNs.Dispose();
            xmlInheritAttrs.Dispose();
            currentAttrs.Dispose();
            nsToEmit.Dispose();
            seenIds.Dispose();
            arena.Dispose();
        }
    }

    private static void EmitCanonicalStartElement(
        ref CanonicalSink sink,
        ref Utf8ByteArena arena,
        ArenaSlice elemName,
        ArenaSlice elemPrefix,
        int depth,
        bool isExclusive,
        bool isContiguousChild,
        int inScopeMark,
        bool inclusiveHasDefault,
        byte[][]? inclusiveNamedPrefixes,
        ref StackList<NsBinding> inScopeNs,
        ref StackList<NsBinding> renderedNs,
        ref StackList<AttrEntry> attrs,
        ref StackList<NsEmitEntry> nsToEmit,
        long workLimit,
        ref long workUnits,
        ref long nextCancelCheck,
        CancellationToken cancellationToken)
    {
        nsToEmit.Clear();

        if (isExclusive)
        {
            // 1. Element's own prefix (including empty "" for unprefixed element)
            TryAddExclusiveNamespace(elemPrefix, ref inScopeNs, ref renderedNs, ref nsToEmit, ref arena);

            // 2. Prefixes of visibly utilized qualified ordinary attributes
            for (int i = 0; i < attrs.Count; i++)
            {
                if (!attrs[i].Prefix.IsEmpty)
                    TryAddExclusiveNamespace(attrs[i].Prefix, ref inScopeNs, ref renderedNs, ref nsToEmit, ref arena);
            }

            // 3. InclusiveNamespaces PrefixList tokens (#default and named prefixes in scope)
            if (inclusiveHasDefault)
                TryAddExclusiveNamespace(ArenaSlice.Empty, ref inScopeNs, ref renderedNs, ref nsToEmit, ref arena);

            if (inclusiveNamedPrefixes is not null)
            {
                for (int i = 0; i < inclusiveNamedPrefixes.Length; i++)
                {
                    ReadOnlySpan<byte> prefixBytes = inclusiveNamedPrefixes[i];
                    if (prefixBytes.SequenceEqual(XmlPrefixUtf8))
                        continue;

                    if (TryLookupLatestInScope(ref inScopeNs, ref arena, prefixBytes, out ArenaSlice prefixSlice, out ArenaSlice uriSlice) &&
                        !uriSlice.IsEmpty)
                    {
                        TryAddNamespaceEmitCandidate(prefixSlice, uriSlice, ref renderedNs, ref nsToEmit, ref arena);
                    }
                }
            }
        }
        else
        {
            // Inclusive C14N 1.0/1.1: consider active in-scope prefixes without O(K^2) shadowed scans.
            if (isContiguousChild)
            {
                // In contiguous Inclusive C14N, the parent element was emitted with all ancestor bindings prior to inScopeMark,
                // so only declarations introduced on this element can differ from renderedNs.
                int declaredHere = inScopeNs.Count - inScopeMark;
                if (declaredHere > 0)
                {
                    ChargeWork((long)declaredHere * Math.Max(1, renderedNs.Count), ref workUnits, ref nextCancelCheck, workLimit, cancellationToken);
                    for (int i = inScopeMark; i < inScopeNs.Count; i++)
                    {
                        NsBinding b = inScopeNs[i];
                        if (arena.Equals(b.Prefix, XmlPrefixUtf8))
                            continue;
                        TryAddNamespaceEmitCandidate(b.Prefix, b.Uri, ref renderedNs, ref nsToEmit, ref arena);
                    }
                }
            }
            else
            {
                // Subtree root or masked subset: every unshadowed active binding in scope is a candidate (O(K), explicitly charged).
                if (inScopeNs.Count > 0)
                    ChargeWork((long)inScopeNs.Count * Math.Max(1, renderedNs.Count), ref workUnits, ref nextCancelCheck, workLimit, cancellationToken);

                for (int i = inScopeNs.Count - 1; i >= 0; i--)
                {
                    NsBinding b = inScopeNs[i];
                    if (b.IsShadowed || arena.Equals(b.Prefix, XmlPrefixUtf8))
                        continue;

                    TryAddNamespaceEmitCandidate(b.Prefix, b.Uri, ref renderedNs, ref nsToEmit, ref arena);
                }
            }
        }

        // Charge sorting work cleanly against MaxAggregateWorkUnits.
        if (nsToEmit.Count > 1)
        {
            ChargeWork((long)nsToEmit.Count * nsToEmit.Count, ref workUnits, ref nextCancelCheck, workLimit, cancellationToken);
            SortNamespaces(ref nsToEmit, ref arena);
        }
        if (attrs.Count > 1)
        {
            ChargeWork((long)attrs.Count * attrs.Count, ref workUnits, ref nextCancelCheck, workLimit, cancellationToken);
            SortAttributes(ref attrs, ref arena);
        }

        // Emit <name
        sink.WriteByte((byte)'<');
        sink.WriteRaw(arena.GetSpan(elemName));

        // Emit sorted namespace declarations & update rendered stack
        for (int i = 0; i < nsToEmit.Count; i++)
        {
            NsEmitEntry ns = nsToEmit[i];
            sink.WriteRaw(" xmlns"u8);
            if (!ns.Prefix.IsEmpty)
            {
                sink.WriteByte((byte)':');
                sink.WriteRaw(arena.GetSpan(ns.Prefix));
            }
            sink.WriteRaw("=\""u8);
            WriteCanonicalAttributeValue(arena.GetSpan(ns.Uri), ref sink);
            sink.WriteByte((byte)'"');

            renderedNs.Add(new NsBinding(ns.Prefix, ns.Uri, depth));
        }

        // Emit sorted ordinary attributes
        for (int i = 0; i < attrs.Count; i++)
        {
            AttrEntry attr = attrs[i];
            sink.WriteByte((byte)' ');
            if (!attr.Prefix.IsEmpty)
            {
                sink.WriteRaw(arena.GetSpan(attr.Prefix));
                sink.WriteByte((byte)':');
            }
            sink.WriteRaw(arena.GetSpan(attr.Local));
            sink.WriteRaw("=\""u8);
            WriteCanonicalAttributeValue(arena.GetSpan(attr.Value), ref sink);
            sink.WriteByte((byte)'"');
        }

        sink.WriteByte((byte)'>');
    }

    private static void TryAddExclusiveNamespace(
        ArenaSlice prefix,
        ref StackList<NsBinding> inScopeNs,
        ref StackList<NsBinding> renderedNs,
        ref StackList<NsEmitEntry> nsToEmit,
        ref Utf8ByteArena arena)
    {
        if (arena.Equals(prefix, XmlPrefixUtf8))
            return;

        ArenaSlice uri = LookupLatestUri(ref inScopeNs, ref arena, prefix);
        TryAddNamespaceEmitCandidate(prefix, uri, ref renderedNs, ref nsToEmit, ref arena);
    }

    private static void TryAddNamespaceEmitCandidate(
        ArenaSlice prefix,
        ArenaSlice inScopeUri,
        ref StackList<NsBinding> renderedNs,
        ref StackList<NsEmitEntry> nsToEmit,
        ref Utf8ByteArena arena)
    {
        // Already queued on this start element?
        for (int i = 0; i < nsToEmit.Count; i++)
        {
            if (arena.Equals(nsToEmit[i].Prefix, prefix))
                return;
        }

        ArenaSlice renderedUri = LookupLatestUri(ref renderedNs, ref arena, prefix);
        if (arena.Equals(inScopeUri, renderedUri))
            return;

        // Default namespace with empty in-scope and empty rendered needs no xmlns="".
        if (prefix.IsEmpty && inScopeUri.IsEmpty && renderedUri.IsEmpty)
            return;

        nsToEmit.Add(new NsEmitEntry(prefix, inScopeUri));
    }

    private static bool IsBitSet(ulong[] bits, int ordinal)
    {
        int wordIdx = ordinal >> 6;
        return (uint)wordIdx < (uint)bits.Length && (bits[wordIdx] & (1UL << (ordinal & 63))) != 0;
    }

    private static void AppendInheritedXmlAttributes(
        ref StackList<XmlInheritAttr> xmlInheritAttrs,
        int startIndex,
        ref StackList<AttrEntry> currentAttrs,
        ref Utf8ByteArena arena)
    {
        // Walk innermost to outermost so nearer ancestors win.
        for (int i = xmlInheritAttrs.Count - 1; i >= startIndex; i--)
        {
            XmlInheritAttr inherited = xmlInheritAttrs[i];
            bool alreadyPresent = false;
            for (int j = 0; j < currentAttrs.Count; j++)
            {
                if (arena.Equals(currentAttrs[j].Namespace, XmlNamespaceUtf8) &&
                    arena.Equals(currentAttrs[j].Local, inherited.Local))
                {
                    alreadyPresent = true;
                    break;
                }
            }
            if (!alreadyPresent)
            {
                ArenaSlice xmlNsSlice = arena.Append(XmlNamespaceUtf8);
                currentAttrs.Add(new AttrEntry(inherited.Prefix, inherited.Local, xmlNsSlice, inherited.Value));
            }
        }
    }

    private static void AppendInheritedXmlAttributesC14n11(
        ref StackList<XmlInheritAttr> xmlInheritAttrs,
        int startIndex,
        ref StackList<AttrEntry> currentAttrs,
        ref Utf8ByteArena arena,
        long workLimit,
        ref long workUnits,
        ref long nextCancelCheck,
        CancellationToken cancellationToken)
    {
        ChargeWork(xmlInheritAttrs.Count - startIndex, ref workUnits, ref nextCancelCheck, workLimit, cancellationToken);

        // W3C Canonical XML 1.1 §2.4:
        // 1. Simple inheritable attributes are ONLY xml:lang and xml:space (xml:id and other xml:* are NOT inherited).
        // Walk innermost to outermost so nearer omitted ancestors win.
        for (int i = xmlInheritAttrs.Count - 1; i >= startIndex; i--)
        {
            XmlInheritAttr inherited = xmlInheritAttrs[i];
            if (!arena.Equals(inherited.Local, XmlLangLocalNameUtf8) &&
                !arena.Equals(inherited.Local, XmlSpaceLocalNameUtf8))
            {
                continue;
            }

            bool alreadyPresent = false;
            for (int j = 0; j < currentAttrs.Count; j++)
            {
                if (arena.Equals(currentAttrs[j].Namespace, XmlNamespaceUtf8) &&
                    arena.Equals(currentAttrs[j].Local, inherited.Local))
                {
                    alreadyPresent = true;
                    break;
                }
            }

            if (!alreadyPresent)
            {
                ArenaSlice xmlNsSlice = arena.Append(XmlNamespaceUtf8);
                currentAttrs.Add(new AttrEntry(inherited.Prefix, inherited.Local, xmlNsSlice, inherited.Value));
            }
        }

        // 2. xml:base fixup: join omitted ancestor xml:base values outermost-to-innermost with RFC 3986 §5.2.2 + C14N 1.1 §2.4 / Appendix A.
        int ancestorBaseCount = 0;
        ArenaSlice accumulatedBase = ArenaSlice.Empty;
        ArenaSlice basePrefix = ArenaSlice.Empty;
        ArenaSlice baseLocal = ArenaSlice.Empty;

        for (int i = startIndex; i < xmlInheritAttrs.Count; i++)
        {
            XmlInheritAttr inherited = xmlInheritAttrs[i];
            if (!arena.Equals(inherited.Local, XmlBaseLocalNameUtf8))
                continue;

            if (ancestorBaseCount == 0)
            {
                accumulatedBase = inherited.Value;
                basePrefix = inherited.Prefix;
                baseLocal = inherited.Local;
            }
            else
            {
                ReadOnlySpan<byte> accSpan = arena.GetSpan(accumulatedBase);
                ReadOnlySpan<byte> nextSpan = arena.GetSpan(inherited.Value);
                ChargeWork(Math.Max(1, (accSpan.Length + nextSpan.Length + 63) / 64), ref workUnits, ref nextCancelCheck, workLimit, cancellationToken);
                accumulatedBase = C14n11XmlBaseResolver.JoinUriReferences(accSpan, nextSpan, ref arena);
            }
            ancestorBaseCount++;
        }

        if (ancestorBaseCount == 0)
            return;

        // Check whether the output subtree root already declares xml:base.
        int existingBaseIndex = -1;
        for (int j = 0; j < currentAttrs.Count; j++)
        {
            if (arena.Equals(currentAttrs[j].Namespace, XmlNamespaceUtf8) &&
                arena.Equals(currentAttrs[j].Local, XmlBaseLocalNameUtf8))
            {
                existingBaseIndex = j;
                break;
            }
        }

        ArenaSlice resolvedBase;
        if (existingBaseIndex >= 0)
        {
            ReadOnlySpan<byte> accSpan = arena.GetSpan(accumulatedBase);
            ReadOnlySpan<byte> ownSpan = arena.GetSpan(currentAttrs[existingBaseIndex].Value);
            ChargeWork(Math.Max(1, (accSpan.Length + ownSpan.Length + 63) / 64), ref workUnits, ref nextCancelCheck, workLimit, cancellationToken);
            resolvedBase = C14n11XmlBaseResolver.JoinUriReferences(accSpan, ownSpan, ref arena);
        }
        else if (ancestorBaseCount == 1)
        {
            // Normalize a single omitted ancestor's xml:base (strips fragment, resolves dot segments, normalizes trailing "..").
            ReadOnlySpan<byte> accSpan = arena.GetSpan(accumulatedBase);
            ChargeWork(Math.Max(1, (accSpan.Length + 63) / 64), ref workUnits, ref nextCancelCheck, workLimit, cancellationToken);
            resolvedBase = C14n11XmlBaseResolver.JoinUriReferences(accSpan, ReadOnlySpan<byte>.Empty, ref arena);
        }
        else
        {
            resolvedBase = accumulatedBase;
        }

        if (resolvedBase.IsEmpty)
        {
            // C14N 1.1 §2.4: omit xml:base when the resolved relative base collapses to empty.
            if (existingBaseIndex >= 0)
                currentAttrs.RemoveAt(existingBaseIndex);
        }
        else if (existingBaseIndex >= 0)
        {
            AttrEntry existing = currentAttrs[existingBaseIndex];
            currentAttrs[existingBaseIndex] = new AttrEntry(existing.Prefix, existing.Local, existing.Namespace, resolvedBase);
        }
        else
        {
            ArenaSlice xmlNsSlice = arena.Append(XmlNamespaceUtf8);
            currentAttrs.Add(new AttrEntry(basePrefix, baseLocal, xmlNsSlice, resolvedBase));
        }
    }

    private static void SortNamespaces(ref StackList<NsEmitEntry> list, ref Utf8ByteArena arena)
    {
        // Insertion sort — optimal for typical small namespace counts and zero delegate/closure allocation.
        for (int i = 1; i < list.Count; i++)
        {
            NsEmitEntry key = list[i];
            int j = i - 1;
            while (j >= 0 && arena.Compare(list[j].Prefix, key.Prefix) > 0)
            {
                list[j + 1] = list[j];
                j--;
            }
            list[j + 1] = key;
        }
    }

    private static void SortAttributes(ref StackList<AttrEntry> list, ref Utf8ByteArena arena)
    {
        for (int i = 1; i < list.Count; i++)
        {
            AttrEntry key = list[i];
            int j = i - 1;
            while (j >= 0 && CompareAttributes(list[j], key, ref arena) > 0)
            {
                list[j + 1] = list[j];
                j--;
            }
            list[j + 1] = key;
        }
    }

    private static int CompareAttributes(AttrEntry a, AttrEntry b, ref Utf8ByteArena arena)
    {
        int nsCmp = arena.Compare(a.Namespace, b.Namespace);
        return nsCmp != 0 ? nsCmp : arena.Compare(a.Local, b.Local);
    }

    private static void WriteCanonicalText(ref Utf8XmlReader reader, ref CanonicalSink sink)
    {
        if (!reader.ValueIsEscaped)
        {
            if (!reader.HasValueSequence)
            {
                WriteCanonicalTextSpan(reader.ValueSpan, ref sink);
                return;
            }
            foreach (ReadOnlyMemory<byte> seg in reader.ValueSequence)
                WriteCanonicalTextSpan(seg.Span, ref sink);
            return;
        }

        long rawLen = reader.HasValueSequence ? reader.ValueSequence.Length : reader.ValueSpan.Length;
        if (rawLen == 0)
            return;

        if (rawLen <= 512)
        {
            WriteCanonicalTextEscapedStack(ref reader, (int)rawLen, ref sink);
            return;
        }

        int len = checked((int)rawLen);
        byte[] rented = ArrayPool<byte>.Shared.Rent(len);
        try
        {
            if (!reader.TryCopyValueTo(rented.AsSpan(0, len), out int copied))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML");
            WriteCanonicalTextSpan(rented.AsSpan(0, copied), ref sink);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented, clearArray: true);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void WriteCanonicalTextEscapedStack(ref Utf8XmlReader reader, int rawLen, ref CanonicalSink sink)
    {
        StackBuffer512<byte> stackBufStorage = default;
        Span<byte> stackBuf = stackBufStorage.AsSpan(rawLen);
        if (!reader.TryCopyValueTo(stackBuf, out int written))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML");
        WriteCanonicalTextSpan(stackBuf[..written], ref sink);
    }

    private static readonly SearchValues<byte> TextEscapeBytes = SearchValues.Create("&<>\r"u8);

    private static void WriteCanonicalTextSpan(ReadOnlySpan<byte> utf8Text, ref CanonicalSink sink)
    {
        int start = 0;
        while (start < utf8Text.Length)
        {
            int special = utf8Text[start..].IndexOfAny(TextEscapeBytes);
            if (special < 0)
            {
                sink.WriteRaw(utf8Text[start..]);
                return;
            }
            if (special > 0)
                sink.WriteRaw(utf8Text.Slice(start, special));

            byte b = utf8Text[start + special];
            switch (b)
            {
                case (byte)'&': sink.WriteRaw(AmpEntity); break;
                case (byte)'<': sink.WriteRaw(LtEntity); break;
                case (byte)'>': sink.WriteRaw(GtEntity); break;
                case (byte)'\r': sink.WriteRaw(CrEntity); break;
            }
            start += special + 1;
        }
    }

    private static void WriteCanonicalAttributeValue(ReadOnlySpan<byte> utf8Value, ref CanonicalSink sink)
    {
        int start = 0;
        while (start < utf8Value.Length)
        {
            int special = IndexOfAttrEscape(utf8Value[start..]);
            if (special < 0)
            {
                sink.WriteRaw(utf8Value[start..]);
                return;
            }
            if (special > 0)
                sink.WriteRaw(utf8Value.Slice(start, special));

            byte b = utf8Value[start + special];
            switch (b)
            {
                case (byte)'&': sink.WriteRaw(AmpEntity); break;
                case (byte)'<': sink.WriteRaw(LtEntity); break;
                case (byte)'"': sink.WriteRaw(QuotEntity); break;
                case (byte)'\t': sink.WriteRaw(TabEntity); break;
                case (byte)'\n': sink.WriteRaw(LfEntity); break;
                case (byte)'\r': sink.WriteRaw(CrEntity); break;
            }
            start += special + 1;
        }
    }

    private static readonly SearchValues<byte> AttrEscapeBytes = SearchValues.Create("&<\"\t\n\r"u8);

    private static int IndexOfAttrEscape(ReadOnlySpan<byte> span) => span.IndexOfAny(AttrEscapeBytes);

    private static void WriteCanonicalProcessingInstruction(
        ref Utf8XmlReader reader,
        ref CanonicalSink sink,
        bool addLeadingNewline,
        bool addTrailingNewline)
    {
        if (addLeadingNewline)
            sink.WriteByte((byte)'\n');

        sink.WriteRaw("<?"u8);
        if (!reader.HasNameSequence)
        {
            sink.WriteRaw(reader.NameSpan);
        }
        else
        {
            foreach (ReadOnlyMemory<byte> seg in reader.NameSequence)
                sink.WriteRaw(seg.Span);
        }

        long valLen = reader.HasValueSequence ? reader.ValueSequence.Length : reader.ValueSpan.Length;
        if (valLen > 0)
        {
            sink.WriteByte((byte)' ');
            WriteNormalizedCommentOrPiValue(ref reader, ref sink);
        }

        sink.WriteRaw("?>"u8);
        if (addTrailingNewline)
            sink.WriteByte((byte)'\n');
    }

    private static void WriteNormalizedCommentOrPiValue(ref Utf8XmlReader reader, ref CanonicalSink sink)
    {
        if (!reader.ValueIsEscaped)
        {
            if (!reader.HasValueSequence)
            {
                sink.WriteRaw(reader.ValueSpan);
                return;
            }
            foreach (ReadOnlyMemory<byte> seg in reader.ValueSequence)
                sink.WriteRaw(seg.Span);
            return;
        }

        long rawLen = reader.HasValueSequence ? reader.ValueSequence.Length : reader.ValueSpan.Length;
        if (rawLen == 0)
            return;

        if (rawLen <= 512)
        {
            WriteNormalizedCommentOrPiValueEscapedStack(ref reader, (int)rawLen, ref sink);
            return;
        }

        int len = checked((int)rawLen);
        byte[] rented = ArrayPool<byte>.Shared.Rent(len);
        try
        {
            if (!reader.TryCopyValueTo(rented.AsSpan(0, len), out int copied))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML");
            sink.WriteRaw(rented.AsSpan(0, copied));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented, clearArray: true);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void WriteNormalizedCommentOrPiValueEscapedStack(ref Utf8XmlReader reader, int rawLen, ref CanonicalSink sink)
    {
        StackBuffer512<byte> stackBufStorage = default;
        Span<byte> stackBuf = stackBufStorage.AsSpan(rawLen);
        if (!reader.TryCopyValueTo(stackBuf, out int written))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML");
        sink.WriteRaw(stackBuf[..written]);
    }

    private static void PushInScopeNamespace(
        Utf8XmlNamespaceResolver nsResolver,
        ref StackList<NsBinding> bindings,
        ref Utf8ByteArena arena,
        ArenaSlice prefix,
        ArenaSlice uri,
        int depth,
        XmlSecurityLimits limits,
        long workLimit,
        ref long workUnits,
        ref long nextCancelCheck,
        CancellationToken cancellationToken)
    {
        ReadOnlySpan<byte> uriSpan = arena.GetSpan(uri);
        if (!XmlSecurityPreflight.IsAbsoluteNamespaceUri(uriSpan))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_RELATIVE_NAMESPACE_URI");

        // Reject duplicate xmlns declarations for the same prefix on the same element, and locate any shadowed outer binding.
        int shadowedIdx = -1;
        if (bindings.Count > 0)
            ChargeWork(bindings.Count, ref workUnits, ref nextCancelCheck, workLimit, cancellationToken);

        for (int i = bindings.Count - 1; i >= 0; i--)
        {
            NsBinding existing = bindings[i];
            if (existing.Depth == depth)
            {
                if (arena.Equals(existing.Prefix, prefix))
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_DUPLICATE_NAMESPACE_DECL");
            }
            else if (shadowedIdx < 0 && !existing.IsShadowed && arena.Equals(existing.Prefix, prefix))
            {
                shadowedIdx = i;
            }
        }

        if (nsResolver.BindingCount >= limits.MaxNamespaceBindings)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_NAMESPACES");

        try
        {
            nsResolver.Declare(arena.GetSpan(prefix), uriSpan);
        }
        catch (FormatException ex)
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_INVALID_NAMESPACE_DECL", ex);
        }

        if (shadowedIdx >= 0)
            bindings[shadowedIdx].IsShadowed = true;

        bindings.Add(new NsBinding(prefix, uri, depth, shadowedIdx));
        ChargeWork(1, ref workUnits, ref nextCancelCheck, workLimit, cancellationToken);
    }

    private static ArenaSlice LookupLatestUri(ref StackList<NsBinding> bindings, ref Utf8ByteArena arena, ArenaSlice prefix)
    {
        for (int i = bindings.Count - 1; i >= 0; i--)
        {
            if (arena.Equals(bindings[i].Prefix, prefix))
                return bindings[i].Uri;
        }
        return ArenaSlice.Empty;
    }

    private static bool TryLookupLatestInScope(
        ref StackList<NsBinding> bindings,
        ref Utf8ByteArena arena,
        ReadOnlySpan<byte> prefixBytes,
        out ArenaSlice prefixSlice,
        out ArenaSlice uriSlice)
    {
        for (int i = bindings.Count - 1; i >= 0; i--)
        {
            if (arena.Equals(bindings[i].Prefix, prefixBytes))
            {
                prefixSlice = bindings[i].Prefix;
                uriSlice = bindings[i].Uri;
                return true;
            }
        }
        prefixSlice = ArenaSlice.Empty;
        uriSlice = ArenaSlice.Empty;
        return false;
    }

    private static bool AncestorPathMatches(
        ref StackList<ElementFrame> stack,
        ref Utf8ByteArena arena,
        byte[][]? expectedLocals,
        byte[][]? expectedNamespaces)
    {
        if (expectedLocals is null || expectedNamespaces is null)
            return stack.Count == 0;
        if (stack.Count != expectedLocals.Length)
            return false;
        for (int i = 0; i < expectedLocals.Length; i++)
        {
            if (!arena.Equals(stack[i].Local, expectedLocals[i]) ||
                !arena.Equals(stack[i].Namespace, expectedNamespaces[i]))
            {
                return false;
            }
        }
        return true;
    }

    private static void ChargeWork(
        long units,
        ref long workUnits,
        ref long nextCancelCheck,
        long workLimit,
        CancellationToken cancellationToken)
    {
        workUnits += units;
        if (workUnits > workLimit)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_WORK_UNITS");
        if (workUnits >= nextCancelCheck)
        {
            cancellationToken.ThrowIfCancellationRequested();
            nextCancelCheck = workUnits + 256;
        }
    }

    [StructLayout(LayoutKind.Auto)]
    private struct NsBinding(ArenaSlice prefix, ArenaSlice uri, int depth, int shadowedIndex = -1)
    {
        public readonly ArenaSlice Prefix = prefix;
        public readonly ArenaSlice Uri = uri;
        public readonly int Depth = depth;
        public readonly int ShadowedIndex = shadowedIndex;
        public bool IsShadowed;
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly struct NsEmitEntry(ArenaSlice prefix, ArenaSlice uri)
    {
        public readonly ArenaSlice Prefix = prefix;
        public readonly ArenaSlice Uri = uri;
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly struct AttrEntry(ArenaSlice prefix, ArenaSlice local, ArenaSlice ns, ArenaSlice value)
    {
        public readonly ArenaSlice Prefix = prefix;
        public readonly ArenaSlice Local = local;
        public readonly ArenaSlice Namespace = ns;
        public readonly ArenaSlice Value = value;
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly struct XmlInheritAttr(ArenaSlice prefix, ArenaSlice local, ArenaSlice value, int depth)
    {
        public readonly ArenaSlice Prefix = prefix;
        public readonly ArenaSlice Local = local;
        public readonly ArenaSlice Value = value;
        public readonly int Depth = depth;
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly struct ElementFrame(
        ArenaSlice name,
        ArenaSlice local,
        ArenaSlice ns,
        int depth,
        int arenaMark,
        int inScopeMark,
        int renderedMark,
        int xmlInheritMark,
        bool emitted)
    {
        public readonly ArenaSlice Name = name;
        public readonly ArenaSlice Local = local;
        public readonly ArenaSlice Namespace = ns;
        public readonly int Depth = depth;
        public readonly int ArenaMark = arenaMark;
        public readonly int InScopeMark = inScopeMark;
        public readonly int RenderedMark = renderedMark;
        public readonly int XmlInheritMark = xmlInheritMark;
        public readonly bool Emitted = emitted;
    }

    /// <summary>
    /// Fixed-size pooled chunk sink (4 KiB) enforcing <see cref="XmlSecurityLimits.MaxExpandedCanonicalBytes"/>
    /// while streaming directly into <see cref="IBufferWriter{T}"/> and/or <see cref="IncrementalHash"/>.
    /// </summary>
    [StructLayout(LayoutKind.Auto)]
    private struct CanonicalSink : IDisposable
    {
        private const int ChunkSize = 4096;
        private readonly IBufferWriter<byte>? _writer;
        private readonly IncrementalHash? _hash;
        private readonly int _maxBytes;
        private byte[]? _chunk;
        private int _pos;
        private long _totalBytes;

        public readonly long TotalBytesWritten => _totalBytes;

        public CanonicalSink(IBufferWriter<byte>? writer, IncrementalHash? hash, int maxBytes)
        {
            _writer = writer;
            _hash = hash;
            _maxBytes = maxBytes;
            _chunk = ArrayPool<byte>.Shared.Rent(ChunkSize);
            _pos = 0;
            _totalBytes = 0;
        }

        public void WriteByte(byte value)
        {
            if (_totalBytes + 1 > _maxBytes)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_CANONICAL_BYTES");
            if (_pos == ChunkSize)
                Flush();
            _chunk![_pos++] = value;
            _totalBytes++;
        }

        public void WriteRaw(ReadOnlySpan<byte> data)
        {
            if (data.IsEmpty)
                return;
            if (_totalBytes + data.Length > _maxBytes)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_CANONICAL_BYTES");

            _totalBytes += data.Length;

            while (!data.IsEmpty)
            {
                int space = ChunkSize - _pos;
                if (space == 0)
                {
                    Flush();
                    space = ChunkSize;
                }

                if (data.Length <= space)
                {
                    data.CopyTo(_chunk.AsSpan(_pos));
                    _pos += data.Length;
                    return;
                }

                // If chunk is empty and data is larger than a chunk, stream directly without extra copy.
                if (_pos == 0)
                {
                    WriteDirectly(data);
                    return;
                }

                data[..space].CopyTo(_chunk.AsSpan(_pos));
                _pos += space;
                Flush();
                data = data[space..];
            }
        }

        public void Flush()
        {
            if (_pos == 0)
                return;
            WriteDirectly(_chunk.AsSpan(0, _pos));
            _pos = 0;
        }

        private readonly void WriteDirectly(ReadOnlySpan<byte> bytes)
        {
            _hash?.AppendData(bytes);
            if (_writer is not null)
            {
                Span<byte> dest = _writer.GetSpan(bytes.Length);
                bytes.CopyTo(dest);
                _writer.Advance(bytes.Length);
            }
        }

        public void Dispose()
        {
            byte[]? chunk = _chunk;
            if (chunk is not null)
            {
                _chunk = null;
                ArrayPool<byte>.Shared.Return(chunk, clearArray: true);
                _pos = 0;
            }
        }
    }
}
