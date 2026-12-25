using System.Buffers;
using System.Collections.Immutable;
using System.IO.Pipelines;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace CoreXml.Cryptography;

/// <summary>Describes how a caller-bound detached resource is digested under XMLDSig.</summary>
public enum XmlDetachedContentKind
{
    /// <summary>Raw binary octets hashed directly into <see cref="IncrementalHash"/> with zero transforms.</summary>
    BinaryOctets = 1,

    /// <summary>Base64 text decoded incrementally via the XMLDSig Base64 transform (<c>http://www.w3.org/2000/09/xmldsig#base64</c>).</summary>
    Base64Text = 2,

    /// <summary>UTF-8 XML canonicalized via Exclusive XML Canonicalization 1.0 without comments.</summary>
    CanonicalizedXml = 3,
}

/// <summary>Describes the payload format of an enveloping <c>ds:Object</c> element.</summary>
public enum XmlEnvelopingObjectKind
{
    /// <summary>XML content inside <c>ds:Object</c> canonicalized via Exclusive C14N 1.0 without comments.</summary>
    CanonicalizedXml = 1,

    /// <summary>Base64-encoded binary content inside <c>ds:Object</c> decoded via the XMLDSig Base64 transform.</summary>
    Base64Binary = 2,
}

/// <summary>Identifies the verified semantics of an individual <c>ds:Reference</c> in a <see cref="VerifiedXmlSignatureBundle"/>.</summary>
public enum XmlReferenceKind
{
    /// <summary>Same-document <c>#ID</c> XML element canonicalized via Exclusive C14N 1.0.</summary>
    SameDocumentXml = 1,

    /// <summary>Enveloping <c>ds:Object</c> XML element canonicalized via Exclusive C14N 1.0.</summary>
    EnvelopingXmlObject = 2,

    /// <summary>Enveloping <c>ds:Object</c> decoded via the XMLDSig Base64 transform.</summary>
    EnvelopingBase64Object = 3,

    /// <summary>Caller-bound detached raw binary octets.</summary>
    DetachedBinary = 4,

    /// <summary>Caller-bound detached Base64 text decoded via the XMLDSig Base64 transform.</summary>
    DetachedBase64 = 5,

    /// <summary>Caller-bound detached UTF-8 XML canonicalized via Exclusive C14N 1.0.</summary>
    DetachedXml = 6,
}

/// <summary>Result of computing the XMLDSig digest for an <see cref="XmlDetachedResource"/>.</summary>
public sealed class XmlDetachedDigestResult
{
    /// <summary>Gets the computed digest bytes.</summary>
    public byte[] Digest { get; }

    /// <summary>Gets the number of source bytes consumed.</summary>
    public long ConsumedBytes { get; }

    /// <summary>Initializes a new <see cref="XmlDetachedDigestResult"/>.</summary>
    public XmlDetachedDigestResult(byte[] digest, long consumedBytes)
    {
        ArgumentNullException.ThrowIfNull(digest);
        ArgumentOutOfRangeException.ThrowIfNegative(consumedBytes);
        Digest = digest;
        ConsumedBytes = consumedBytes;
    }
}

/// <summary>
/// Explicitly caller-bound detached resource for XMLDSig signing or verification.
/// File, network, and general URI resolution are never performed; every detached reference URI must match an explicit caller binding.
/// </summary>
public sealed class XmlDetachedResource
{
    private readonly ReadOnlyMemory<byte> _memory;
    private readonly ReadOnlySequence<byte> _sequence;
    private readonly bool _hasSequence;
    private readonly Stream? _stream;
    private readonly PipeReader? _pipeReader;
    private readonly ImmutableArray<string> _inclusiveNamespacePrefixes;
    private int _consumed;

    /// <summary>Gets the exact declared <c>ds:Reference</c> URI bound to this resource.</summary>
    public string ReferenceUri { get; }

    /// <summary>Gets the XMLDSig processing semantics (raw binary octets, Base64 transform, or canonicalized XML).</summary>
    public XmlDetachedContentKind ContentKind { get; }

    /// <summary>Gets optional Exclusive C14N <c>InclusiveNamespaces PrefixList</c> tokens when <see cref="ContentKind"/> is <see cref="XmlDetachedContentKind.CanonicalizedXml"/>.</summary>
    public IReadOnlyList<string> InclusiveNamespacePrefixes => _inclusiveNamespacePrefixes;

    /// <summary>Gets whether this resource is backed by a single-use <see cref="Stream"/> or <see cref="PipeReader"/>.</summary>
    public bool IsStreamingSource => _stream is not null || _pipeReader is not null;

    private XmlDetachedResource(
        string referenceUri,
        XmlDetachedContentKind contentKind,
        ReadOnlyMemory<byte> memory,
        ReadOnlySequence<byte> sequence,
        bool hasSequence,
        Stream? stream,
        PipeReader? pipeReader,
        ImmutableArray<string> inclusivePrefixes,
        bool allowContentIdScheme = false)
    {
        ValidateDetachedReferenceUri(referenceUri, allowContentIdScheme);
        ReferenceUri = referenceUri;
        ContentKind = contentKind;
        _memory = memory;
        _sequence = sequence;
        _hasSequence = hasSequence;
        _stream = stream;
        _pipeReader = pipeReader;
        _inclusiveNamespacePrefixes = inclusivePrefixes;
    }

    /// <summary>
    /// Binds an in-memory binary MIME attachment payload to a message-local <c>cid:</c> URI (1-pass raw octet SHA-256, zero transforms).
    /// Requires a signature profile with <see cref="XmlSignatureProfile.AllowContentIdReferences"/> enabled.
    /// </summary>
    public static XmlDetachedResource ForAttachmentContentId(string contentIdUri, ReadOnlyMemory<byte> octets)
    {
        ValidateContentIdUri(contentIdUri);
        return new(contentIdUri, XmlDetachedContentKind.BinaryOctets, octets, default, false, null, null, [], allowContentIdScheme: true);
    }

    /// <summary>
    /// Binds a readable binary MIME attachment <see cref="Stream"/> to a message-local <c>cid:</c> URI (1-pass streaming SHA-256, zero transforms).
    /// Requires a signature profile with <see cref="XmlSignatureProfile.AllowContentIdReferences"/> enabled.
    /// </summary>
    public static XmlDetachedResource ForAttachmentContentId(string contentIdUri, Stream stream)
    {
        ValidateContentIdUri(contentIdUri);
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanRead)
            throw new ArgumentException("Attachment resource stream must be readable.", nameof(stream));
        return new(contentIdUri, XmlDetachedContentKind.BinaryOctets, default, default, false, stream, null, [], allowContentIdScheme: true);
    }

    /// <summary>Binds an in-memory binary octet payload to <paramref name="referenceUri"/> (zero transforms).</summary>
    public static XmlDetachedResource FromBinary(string referenceUri, ReadOnlyMemory<byte> octets) =>
        new(referenceUri, XmlDetachedContentKind.BinaryOctets, octets, default, false, null, null, []);

    /// <summary>Binds a readable binary <see cref="Stream"/> (seekable or non-seekable) to <paramref name="referenceUri"/> (1-pass streaming hash, zero transforms).</summary>
    public static XmlDetachedResource FromBinary(string referenceUri, Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanRead)
            throw new ArgumentException("Detached resource stream must be readable.", nameof(stream));
        return new(referenceUri, XmlDetachedContentKind.BinaryOctets, default, default, false, stream, null, []);
    }

    /// <summary>Binds a binary <see cref="PipeReader"/> to <paramref name="referenceUri"/> (1-pass streaming hash, zero transforms).</summary>
    public static XmlDetachedResource FromBinary(string referenceUri, PipeReader pipeReader)
    {
        ArgumentNullException.ThrowIfNull(pipeReader);
        return new(referenceUri, XmlDetachedContentKind.BinaryOctets, default, default, false, null, pipeReader, []);
    }

    /// <summary>Binds UTF-8 Base64 text to <paramref name="referenceUri"/> using the XMLDSig Base64 transform.</summary>
    public static XmlDetachedResource FromBase64(string referenceUri, ReadOnlyMemory<byte> base64Utf8) =>
        new(referenceUri, XmlDetachedContentKind.Base64Text, base64Utf8, default, false, null, null, []);

    /// <summary>Binds a readable UTF-8 Base64 <see cref="Stream"/> to <paramref name="referenceUri"/> using the XMLDSig Base64 transform.</summary>
    public static XmlDetachedResource FromBase64(string referenceUri, Stream base64Stream)
    {
        ArgumentNullException.ThrowIfNull(base64Stream);
        if (!base64Stream.CanRead)
            throw new ArgumentException("Detached resource stream must be readable.", nameof(base64Stream));
        return new(referenceUri, XmlDetachedContentKind.Base64Text, default, default, false, base64Stream, null, []);
    }

    /// <summary>Binds a UTF-8 Base64 <see cref="PipeReader"/> to <paramref name="referenceUri"/> using the XMLDSig Base64 transform.</summary>
    public static XmlDetachedResource FromBase64(string referenceUri, PipeReader base64PipeReader)
    {
        ArgumentNullException.ThrowIfNull(base64PipeReader);
        return new(referenceUri, XmlDetachedContentKind.Base64Text, default, default, false, null, base64PipeReader, []);
    }

    /// <summary>Binds a UTF-8 XML payload to <paramref name="referenceUri"/> canonicalized via Exclusive C14N 1.0 without comments.</summary>
    public static XmlDetachedResource FromXml(
        string referenceUri,
        ReadOnlyMemory<byte> utf8Xml,
        IEnumerable<string>? inclusiveNamespacePrefixes = null) =>
        new(referenceUri, XmlDetachedContentKind.CanonicalizedXml, utf8Xml, default, false, null, null, ValidatePrefixes(inclusiveNamespacePrefixes));

    /// <summary>Binds a possibly segmented UTF-8 XML sequence to <paramref name="referenceUri"/> canonicalized via Exclusive C14N 1.0 without comments.</summary>
    public static XmlDetachedResource FromXml(
        string referenceUri,
        ReadOnlySequence<byte> utf8Xml,
        IEnumerable<string>? inclusiveNamespacePrefixes = null) =>
        new(referenceUri, XmlDetachedContentKind.CanonicalizedXml, default, utf8Xml, true, null, null, ValidatePrefixes(inclusiveNamespacePrefixes));

    /// <summary>Binds a readable UTF-8 XML <see cref="Stream"/> to <paramref name="referenceUri"/> canonicalized via Exclusive C14N 1.0 without comments.</summary>
    public static XmlDetachedResource FromXml(
        string referenceUri,
        Stream utf8XmlStream,
        IEnumerable<string>? inclusiveNamespacePrefixes = null)
    {
        ArgumentNullException.ThrowIfNull(utf8XmlStream);
        if (!utf8XmlStream.CanRead)
            throw new ArgumentException("Detached XML stream must be readable.", nameof(utf8XmlStream));
        return new(referenceUri, XmlDetachedContentKind.CanonicalizedXml, default, default, false, utf8XmlStream, null, ValidatePrefixes(inclusiveNamespacePrefixes));
    }

    /// <summary>Binds a UTF-8 XML <see cref="PipeReader"/> to <paramref name="referenceUri"/> canonicalized via Exclusive C14N 1.0 without comments.</summary>
    public static XmlDetachedResource FromXml(
        string referenceUri,
        PipeReader utf8XmlPipeReader,
        IEnumerable<string>? inclusiveNamespacePrefixes = null)
    {
        ArgumentNullException.ThrowIfNull(utf8XmlPipeReader);
        return new(referenceUri, XmlDetachedContentKind.CanonicalizedXml, default, default, false, null, utf8XmlPipeReader, ValidatePrefixes(inclusiveNamespacePrefixes));
    }

    /// <summary>
    /// Synchronously computes the XMLDSig digest for this detached resource, optionally teeing the digested/transformed
    /// octets into <paramref name="teeHashers"/> in a single streaming pass.
    /// </summary>
    /// <exception cref="NotSupportedException">This resource is backed by a <see cref="PipeReader"/>; use <see cref="ComputeDigestAsync"/> instead.</exception>
    public XmlDetachedDigestResult ComputeDigest(
        XmlDigestAlgorithm digestAlgorithm,
        XmlSecurityLimits? limits = null,
        IReadOnlyList<string>? overrideInclusivePrefixes = null,
        XmlCanonicalizationAlgorithm canonicalizationAlgorithm = XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
        IReadOnlyList<IncrementalHash>? teeHashers = null,
        CancellationToken cancellationToken = default) =>
        ComputeDigestByUri(
            XmlSecurityAlgorithmUris.GetUri(digestAlgorithm),
            providers: null,
            limits,
            overrideInclusivePrefixes,
            canonicalizationAlgorithm,
            teeHashers,
            cancellationToken);

    /// <summary>
    /// Synchronously computes the XMLDSig digest for this detached resource using an explicit digest algorithm URI
    /// and optional per-profile provider set, optionally teeing octets into <paramref name="teeHashers"/>.
    /// </summary>
    public XmlDetachedDigestResult ComputeDigestByUri(
        string digestAlgorithmUri,
        XmlCryptoProviderSet? providers = null,
        XmlSecurityLimits? limits = null,
        IReadOnlyList<string>? overrideInclusivePrefixes = null,
        XmlCanonicalizationAlgorithm canonicalizationAlgorithm = XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
        IReadOnlyList<IncrementalHash>? teeHashers = null,
        CancellationToken cancellationToken = default) =>
        ComputeDigestByUri(
            digestAlgorithmUri,
            providers,
            limits,
            overrideInclusivePrefixes,
            canonicalizationAlgorithm,
            teeHashers,
            sharedBudget: null,
            cancellationToken);

    internal XmlDetachedDigestResult ComputeDigestByUri(
        string digestAlgorithmUri,
        XmlCryptoProviderSet? providers,
        XmlSecurityLimits? limits,
        IReadOnlyList<string>? overrideInclusivePrefixes,
        XmlCanonicalizationAlgorithm canonicalizationAlgorithm,
        IReadOnlyList<IncrementalHash>? teeHashers,
        CanonicalBudget? sharedBudget,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(digestAlgorithmUri);
        XmlSecurityLimits effectiveLimits = limits ?? XmlSecurityLimits.Default;
        IncrementalHash[]? validatedTeeHashers = IncrementalHashBufferWriter.ValidateAndSnapshotTeeHashers(teeHashers, nameof(teeHashers));
        if (_pipeReader is not null)
            throw new NotSupportedException("Synchronous ComputeDigest is not supported for PipeReader-backed detached resources; use ComputeDigestAsync.");
        cancellationToken.ThrowIfCancellationRequested();
        if (IsStreamingSource && Interlocked.Exchange(ref _consumed, 1) != 0)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_SEC_STREAM_ALREADY_CONSUMED");

        if (ContentKind == XmlDetachedContentKind.BinaryOctets)
        {
            using IncrementalHash hasher = Utf8Canonicalizer.CreateIncrementalHash(digestAlgorithmUri, providers, out _);
            long consumed;
            if (_stream is not null)
            {
                consumed = HashBinaryStream(_stream, hasher, effectiveLimits.MaxInputBytes, validatedTeeHashers, cancellationToken);
            }
            else
            {
                if (_memory.Length > effectiveLimits.MaxInputBytes)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES");
                hasher.AppendData(_memory.Span);
                AppendToTeeHashers(validatedTeeHashers, _memory.Span);
                consumed = _memory.Length;
            }
            return new XmlDetachedDigestResult(hasher.GetHashAndReset(), consumed);
        }

        if (ContentKind == XmlDetachedContentKind.Base64Text)
        {
            using IncrementalHash hasher = Utf8Canonicalizer.CreateIncrementalHash(digestAlgorithmUri, providers, out _);
            var decoder = new IncrementalBase64Hasher(hasher, captureWriter: null, effectiveLimits.MaxDecodedBase64Bytes, validatedTeeHashers);
            long consumed;
            try
            {
                if (_stream is not null)
                {
                    consumed = DecodeBase64Stream(_stream, decoder, effectiveLimits.MaxInputBytes, cancellationToken);
                }
                else
                {
                    if (_memory.Length > effectiveLimits.MaxInputBytes)
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES");
                    decoder.Append(_memory.Span);
                    consumed = _memory.Length;
                }
                decoder.Complete();
                return new XmlDetachedDigestResult(hasher.GetHashAndReset(), consumed);
            }
            finally
            {
                decoder.Dispose();
            }
        }

        // CanonicalizedXml
        IReadOnlyList<string> effectivePrefixes = overrideInclusivePrefixes ?? _inclusiveNamespacePrefixes;
        var c14nOpts = new XmlCanonicalizationOptions
        {
            Algorithm = canonicalizationAlgorithm,
            InclusiveNamespacePrefixes = effectivePrefixes,
            Limits = effectiveLimits,
        };

        if (validatedTeeHashers is not null)
        {
            using IncrementalHash hasher = Utf8Canonicalizer.CreateIncrementalHash(digestAlgorithmUri, providers, out _);
            using var teeWriter = new IncrementalHashBufferWriter(hasher, validatedTeeHashers);
            long consumed;
            if (_hasSequence)
            {
                _ = Utf8Canonicalizer.Canonicalize(_sequence, teeWriter, c14nOpts, sharedBudget, cancellationToken);
                consumed = _sequence.Length;
            }
            else if (_stream is not null)
            {
                using XmlPooledBufferWriter staged = ReadBoundedStream(_stream, effectiveLimits.MaxInputBytes, cancellationToken);
                _ = Utf8Canonicalizer.Canonicalize(staged.WrittenSpan, teeWriter, c14nOpts, sharedBudget, cancellationToken);
                consumed = staged.WrittenCount;
            }
            else
            {
                _ = Utf8Canonicalizer.Canonicalize(_memory.Span, teeWriter, c14nOpts, sharedBudget, cancellationToken);
                consumed = _memory.Length;
            }
            return new XmlDetachedDigestResult(hasher.GetHashAndReset(), consumed);
        }

        using (IncrementalHash hasher = Utf8Canonicalizer.CreateIncrementalHash(digestAlgorithmUri, providers, out int expectedLen))
        {
            byte[] digestBuf = new byte[expectedLen];
            long consumed;
            if (_hasSequence)
            {
                using XmlPooledBufferWriter stagedSeq = new(Math.Min(effectiveLimits.MaxInputBytes, (int)Math.Min(_sequence.Length, int.MaxValue)), zeroBuffersOnDispose: true, effectiveLimits.MaxInputBytes);
                foreach (ReadOnlyMemory<byte> seg in _sequence)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    stagedSeq.Write(seg.Span);
                }
                _ = Utf8Canonicalizer.ComputeDigestByUri(stagedSeq.WrittenSpan, digestAlgorithmUri, providers, digestBuf, c14nOpts, sharedBudget, cancellationToken);
                consumed = _sequence.Length;
            }
            else if (_stream is not null)
            {
                using XmlPooledBufferWriter staged = ReadBoundedStream(_stream, effectiveLimits.MaxInputBytes, cancellationToken);
                _ = Utf8Canonicalizer.ComputeDigestByUri(staged.WrittenSpan, digestAlgorithmUri, providers, digestBuf, c14nOpts, sharedBudget, cancellationToken);
                consumed = staged.WrittenCount;
            }
            else
            {
                _ = Utf8Canonicalizer.ComputeDigestByUri(_memory.Span, digestAlgorithmUri, providers, digestBuf, c14nOpts, sharedBudget, cancellationToken);
                consumed = _memory.Length;
            }
            return new XmlDetachedDigestResult(digestBuf, consumed);
        }
    }

    /// <summary>
    /// Computes the XMLDSig digest for this detached resource, optionally teeing the digested/transformed
    /// octets into <paramref name="teeHashers"/> in a single streaming pass.
    /// </summary>
    public ValueTask<XmlDetachedDigestResult> ComputeDigestAsync(
        XmlDigestAlgorithm digestAlgorithm,
        XmlSecurityLimits? limits = null,
        IReadOnlyList<string>? overrideInclusivePrefixes = null,
        XmlCanonicalizationAlgorithm canonicalizationAlgorithm = XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
        IReadOnlyList<IncrementalHash>? teeHashers = null,
        CancellationToken cancellationToken = default) =>
        ComputeDigestByUriAsync(
            XmlSecurityAlgorithmUris.GetUri(digestAlgorithm),
            providers: null,
            limits,
            overrideInclusivePrefixes,
            canonicalizationAlgorithm,
            teeHashers,
            cancellationToken);

    /// <summary>
    /// Asynchronously computes the XMLDSig digest for this detached resource using an explicit digest algorithm URI
    /// and optional per-profile provider set, optionally teeing octets into <paramref name="teeHashers"/>.
    /// </summary>
    public ValueTask<XmlDetachedDigestResult> ComputeDigestByUriAsync(
        string digestAlgorithmUri,
        XmlCryptoProviderSet? providers = null,
        XmlSecurityLimits? limits = null,
        IReadOnlyList<string>? overrideInclusivePrefixes = null,
        XmlCanonicalizationAlgorithm canonicalizationAlgorithm = XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
        IReadOnlyList<IncrementalHash>? teeHashers = null,
        CancellationToken cancellationToken = default) =>
        ComputeDigestByUriAsync(
            digestAlgorithmUri,
            providers,
            limits,
            overrideInclusivePrefixes,
            canonicalizationAlgorithm,
            teeHashers,
            sharedBudget: null,
            cancellationToken);

    internal async ValueTask<XmlDetachedDigestResult> ComputeDigestByUriAsync(
        string digestAlgorithmUri,
        XmlCryptoProviderSet? providers,
        XmlSecurityLimits? limits,
        IReadOnlyList<string>? overrideInclusivePrefixes,
        XmlCanonicalizationAlgorithm canonicalizationAlgorithm,
        IReadOnlyList<IncrementalHash>? teeHashers,
        CanonicalBudget? sharedBudget,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(digestAlgorithmUri);
        XmlSecurityLimits effectiveLimits = limits ?? XmlSecurityLimits.Default;
        IncrementalHash[]? validatedTeeHashers = IncrementalHashBufferWriter.ValidateAndSnapshotTeeHashers(teeHashers, nameof(teeHashers));
        if (IsStreamingSource && Interlocked.Exchange(ref _consumed, 1) != 0)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_SEC_STREAM_ALREADY_CONSUMED");

        if (ContentKind == XmlDetachedContentKind.BinaryOctets)
        {
            using IncrementalHash hasher = Utf8Canonicalizer.CreateIncrementalHash(digestAlgorithmUri, providers, out _);
            long consumed;
            if (_stream is not null)
            {
                consumed = await HashBinaryStreamAsync(_stream, hasher, effectiveLimits.MaxInputBytes, validatedTeeHashers, cancellationToken).ConfigureAwait(false);
            }
            else if (_pipeReader is not null)
            {
                consumed = await HashBinaryPipeAsync(_pipeReader, hasher, effectiveLimits.MaxInputBytes, validatedTeeHashers, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                if (_memory.Length > effectiveLimits.MaxInputBytes)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES");
                hasher.AppendData(_memory.Span);
                AppendToTeeHashers(validatedTeeHashers, _memory.Span);
                consumed = _memory.Length;
            }
            return new XmlDetachedDigestResult(hasher.GetHashAndReset(), consumed);
        }

        if (ContentKind == XmlDetachedContentKind.Base64Text)
        {
            using IncrementalHash hasher = Utf8Canonicalizer.CreateIncrementalHash(digestAlgorithmUri, providers, out _);
            var decoder = new IncrementalBase64Hasher(hasher, captureWriter: null, effectiveLimits.MaxDecodedBase64Bytes, validatedTeeHashers);
            long consumed;
            try
            {
                if (_stream is not null)
                {
                    consumed = await DecodeBase64StreamAsync(_stream, decoder, effectiveLimits.MaxInputBytes, cancellationToken).ConfigureAwait(false);
                }
                else if (_pipeReader is not null)
                {
                    consumed = await DecodeBase64PipeAsync(_pipeReader, decoder, effectiveLimits.MaxInputBytes, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    if (_memory.Length > effectiveLimits.MaxInputBytes)
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES");
                    decoder.Append(_memory.Span);
                    consumed = _memory.Length;
                }
                decoder.Complete();
                return new XmlDetachedDigestResult(hasher.GetHashAndReset(), consumed);
            }
            finally
            {
                decoder.Dispose();
            }
        }

        // CanonicalizedXml
        IReadOnlyList<string> effectivePrefixes = overrideInclusivePrefixes ?? _inclusiveNamespacePrefixes;
        var c14nOpts = new XmlCanonicalizationOptions
        {
            Algorithm = canonicalizationAlgorithm,
            InclusiveNamespacePrefixes = effectivePrefixes,
            Limits = effectiveLimits,
        };

        if (validatedTeeHashers is not null)
        {
            using IncrementalHash hasher = Utf8Canonicalizer.CreateIncrementalHash(digestAlgorithmUri, providers, out _);
            using var teeWriter = new IncrementalHashBufferWriter(hasher, validatedTeeHashers);
            long consumed;
            if (_hasSequence)
            {
                _ = Utf8Canonicalizer.Canonicalize(_sequence, teeWriter, c14nOpts, sharedBudget, cancellationToken);
                consumed = _sequence.Length;
            }
            else if (_stream is not null)
            {
                using XmlPooledBufferWriter staged = await ReadBoundedStreamAsync(_stream, effectiveLimits.MaxInputBytes, cancellationToken).ConfigureAwait(false);
                _ = Utf8Canonicalizer.Canonicalize(staged.WrittenSpan, teeWriter, c14nOpts, sharedBudget, cancellationToken);
                consumed = staged.WrittenCount;
            }
            else if (_pipeReader is not null)
            {
                using XmlPooledBufferWriter staged = await ReadBoundedPipeAsync(_pipeReader, effectiveLimits.MaxInputBytes, cancellationToken).ConfigureAwait(false);
                _ = Utf8Canonicalizer.Canonicalize(staged.WrittenSpan, teeWriter, c14nOpts, sharedBudget, cancellationToken);
                consumed = staged.WrittenCount;
            }
            else
            {
                _ = Utf8Canonicalizer.Canonicalize(_memory.Span, teeWriter, c14nOpts, sharedBudget, cancellationToken);
                consumed = _memory.Length;
            }
            return new XmlDetachedDigestResult(hasher.GetHashAndReset(), consumed);
        }

        using (IncrementalHash hasher = Utf8Canonicalizer.CreateIncrementalHash(digestAlgorithmUri, providers, out int expectedLen))
        {
            byte[] digestBuf = new byte[expectedLen];
            long consumed;
            if (_hasSequence)
            {
                using XmlPooledBufferWriter stagedSeq = new(Math.Min(effectiveLimits.MaxInputBytes, (int)Math.Min(_sequence.Length, int.MaxValue)), zeroBuffersOnDispose: true, effectiveLimits.MaxInputBytes);
                foreach (ReadOnlyMemory<byte> seg in _sequence)
                    stagedSeq.Write(seg.Span);
                _ = Utf8Canonicalizer.ComputeDigestByUri(stagedSeq.WrittenSpan, digestAlgorithmUri, providers, digestBuf, c14nOpts, sharedBudget, cancellationToken);
                consumed = _sequence.Length;
            }
            else if (_stream is not null)
            {
                using XmlPooledBufferWriter staged = await ReadBoundedStreamAsync(_stream, effectiveLimits.MaxInputBytes, cancellationToken).ConfigureAwait(false);
                _ = Utf8Canonicalizer.ComputeDigestByUri(staged.WrittenSpan, digestAlgorithmUri, providers, digestBuf, c14nOpts, sharedBudget, cancellationToken);
                consumed = staged.WrittenCount;
            }
            else if (_pipeReader is not null)
            {
                using XmlPooledBufferWriter staged = await ReadBoundedPipeAsync(_pipeReader, effectiveLimits.MaxInputBytes, cancellationToken).ConfigureAwait(false);
                _ = Utf8Canonicalizer.ComputeDigestByUri(staged.WrittenSpan, digestAlgorithmUri, providers, digestBuf, c14nOpts, sharedBudget, cancellationToken);
                consumed = staged.WrittenCount;
            }
            else
            {
                _ = Utf8Canonicalizer.ComputeDigestByUri(_memory.Span, digestAlgorithmUri, providers, digestBuf, c14nOpts, sharedBudget, cancellationToken);
                consumed = _memory.Length;
            }
            return new XmlDetachedDigestResult(digestBuf, consumed);
        }
    }

    internal static void AppendToTeeHashers(IReadOnlyList<IncrementalHash>? teeHashers, ReadOnlySpan<byte> data)
    {
        if (teeHashers is null || data.IsEmpty)
            return;
        for (int i = 0; i < teeHashers.Count; i++)
            teeHashers[i].AppendData(data);
    }

    internal static ValueTask<long> HashBinaryStreamAsync(
        Stream stream,
        IncrementalHash hasher,
        int maxBytes,
        CancellationToken cancellationToken) =>
        HashBinaryStreamAsync(stream, hasher, maxBytes, teeHashers: null, cancellationToken);

    internal static async ValueTask<long> HashBinaryStreamAsync(
        Stream stream,
        IncrementalHash hasher,
        int maxBytes,
        IReadOnlyList<IncrementalHash>? teeHashers,
        CancellationToken cancellationToken)
    {
        byte[] chunk = ArrayPool<byte>.Shared.Rent(8192);
        long total = 0;
        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int toRead = (int)Math.Min(chunk.Length, Math.Max(1, (long)maxBytes - total + 1));
                int read = await stream.ReadAsync(chunk.AsMemory(0, toRead), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                    break;
                total += read;
                if (total > maxBytes)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES");
                ReadOnlySpan<byte> slice = chunk.AsSpan(0, read);
                hasher.AppendData(slice);
                AppendToTeeHashers(teeHashers, slice);
            }
            return total;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunk, clearArray: true);
        }
    }

    internal static ValueTask<long> HashBinaryPipeAsync(
        PipeReader reader,
        IncrementalHash hasher,
        int maxBytes,
        CancellationToken cancellationToken) =>
        HashBinaryPipeAsync(reader, hasher, maxBytes, teeHashers: null, cancellationToken);

    internal static async ValueTask<long> HashBinaryPipeAsync(
        PipeReader reader,
        IncrementalHash hasher,
        int maxBytes,
        IReadOnlyList<IncrementalHash>? teeHashers,
        CancellationToken cancellationToken)
    {
        long total = 0;
        while (true)
        {
            ReadResult result = await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
            ReadOnlySequence<byte> buffer = result.Buffer;
            SequencePosition consumed = buffer.Start;
            try
            {
                if (result.IsCanceled)
                    throw new OperationCanceledException(cancellationToken);

                total += buffer.Length;
                if (total > maxBytes)
                {
                    consumed = buffer.End;
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES");
                }

                foreach (ReadOnlyMemory<byte> seg in buffer)
                {
                    hasher.AppendData(seg.Span);
                    AppendToTeeHashers(teeHashers, seg.Span);
                }

                consumed = buffer.End;
                if (result.IsCompleted)
                    break;
            }
            finally
            {
                reader.AdvanceTo(consumed);
            }
        }
        return total;
    }

    private static async ValueTask<long> DecodeBase64StreamAsync(
        Stream stream,
        IncrementalBase64Hasher decoder,
        int maxBytes,
        CancellationToken cancellationToken)
    {
        byte[] chunk = ArrayPool<byte>.Shared.Rent(8192);
        long total = 0;
        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int toRead = (int)Math.Min(chunk.Length, Math.Max(1, (long)maxBytes - total + 1));
                int read = await stream.ReadAsync(chunk.AsMemory(0, toRead), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                    break;
                total += read;
                if (total > maxBytes)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES");
                decoder.Append(chunk.AsSpan(0, read));
            }
            return total;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunk, clearArray: true);
        }
    }

    private static async ValueTask<long> DecodeBase64PipeAsync(
        PipeReader reader,
        IncrementalBase64Hasher decoder,
        int maxBytes,
        CancellationToken cancellationToken)
    {
        long total = 0;
        while (true)
        {
            ReadResult result = await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
            ReadOnlySequence<byte> buffer = result.Buffer;
            SequencePosition consumed = buffer.Start;
            try
            {
                if (result.IsCanceled)
                    throw new OperationCanceledException(cancellationToken);

                total += buffer.Length;
                if (total > maxBytes)
                {
                    consumed = buffer.End;
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES");
                }

                foreach (ReadOnlyMemory<byte> seg in buffer)
                    decoder.Append(seg.Span);

                consumed = buffer.End;
                if (result.IsCompleted)
                    break;
            }
            finally
            {
                reader.AdvanceTo(consumed);
            }
        }
        return total;
    }

    private static long HashBinaryStream(
        Stream stream,
        IncrementalHash hasher,
        int maxBytes,
        IReadOnlyList<IncrementalHash>? teeHashers,
        CancellationToken cancellationToken)
    {
        byte[] chunk = ArrayPool<byte>.Shared.Rent(8192);
        long total = 0;
        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int toRead = (int)Math.Min(chunk.Length, Math.Max(1, (long)maxBytes - total + 1));
                int read = stream.Read(chunk, 0, toRead);
                if (read == 0)
                    break;
                total += read;
                if (total > maxBytes)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES");
                ReadOnlySpan<byte> slice = chunk.AsSpan(0, read);
                hasher.AppendData(slice);
                AppendToTeeHashers(teeHashers, slice);
            }
            return total;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunk, clearArray: true);
        }
    }

    private static long DecodeBase64Stream(
        Stream stream,
        IncrementalBase64Hasher decoder,
        int maxBytes,
        CancellationToken cancellationToken)
    {
        byte[] chunk = ArrayPool<byte>.Shared.Rent(8192);
        long total = 0;
        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int toRead = (int)Math.Min(chunk.Length, Math.Max(1, (long)maxBytes - total + 1));
                int read = stream.Read(chunk, 0, toRead);
                if (read == 0)
                    break;
                total += read;
                if (total > maxBytes)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES");
                decoder.Append(chunk.AsSpan(0, read));
            }
            return total;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunk, clearArray: true);
        }
    }

    private static XmlPooledBufferWriter ReadBoundedStream(Stream stream, int maxBytes, CancellationToken cancellationToken)
    {
        var writer = new XmlPooledBufferWriter(Math.Min(maxBytes, 8192), zeroBuffersOnDispose: true, maxBytes);
        try
        {
            if (!cancellationToken.CanBeCanceled)
            {
                if (!writer.TryReadFrom(stream))
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES");
                return writer;
            }

            const int ChunkSize = 8192;
            int remaining = maxBytes;
            while (remaining > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int toRead = Math.Min(ChunkSize, remaining);
                Span<byte> dest = writer.GetSpan(toRead);
                toRead = Math.Min(dest.Length, toRead);
                writer.RecordScratchExtent(toRead);
                int read = stream.Read(dest[..toRead]);
                if (read == 0)
                    return writer;
                if (read < 0 || read > remaining)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES");
                writer.Advance(read);
                remaining -= read;
            }

            cancellationToken.ThrowIfCancellationRequested();
            byte probeByte = 0;
            Span<byte> probe = new Span<byte>(ref probeByte);
            int extra = stream.Read(probe);
            CryptographicOperations.ZeroMemory(probe);
            if (extra == 0)
                return writer;
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES");
        }
        catch
        {
            writer.Dispose();
            throw;
        }
    }

    internal static async ValueTask<XmlPooledBufferWriter> ReadBoundedStreamAsync(
        Stream stream,
        int maxBytes,
        CancellationToken cancellationToken)
    {
        var writer = new XmlPooledBufferWriter(Math.Min(maxBytes, 8192), zeroBuffersOnDispose: true, maxBytes);
        try
        {
            if (!await writer.TryReadFromAsync(stream, cancellationToken).ConfigureAwait(false))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES");
            return writer;
        }
        catch
        {
            writer.Dispose();
            throw;
        }
    }

    internal static async ValueTask<XmlPooledBufferWriter> ReadBoundedPipeAsync(
        PipeReader reader,
        int maxBytes,
        CancellationToken cancellationToken)
    {
        var writer = new XmlPooledBufferWriter(Math.Min(maxBytes, 8192), zeroBuffersOnDispose: true, maxBytes);
        try
        {
            if (!await writer.TryReadFromAsync(reader, cancellationToken).ConfigureAwait(false))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES");
            return writer;
        }
        catch
        {
            writer.Dispose();
            throw;
        }
    }

    internal static void ValidateDetachedReferenceUri(string referenceUri, bool allowContentIdScheme = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(referenceUri);
        if (referenceUri[0] == '#')
            throw new ArgumentException("Detached reference URI cannot start with '#' (same-document fragment).", nameof(referenceUri));
        if (!allowContentIdScheme && referenceUri.StartsWith("cid:", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("MIME Content-ID ('cid:') reference URIs are reserved for a dedicated attachment security profile.", nameof(referenceUri));
        if (referenceUri.Length > 2048)
            throw new ArgumentException("Detached reference URI exceeds maximum length (2048).", nameof(referenceUri));
        if (referenceUri.AsSpan().ContainsAny(XmlSecurityPreflight.WhitespaceOrControlChars))
            throw new ArgumentException("Detached reference URI cannot contain whitespace or control characters.", nameof(referenceUri));
    }

    private static void ValidateContentIdUri(string contentIdUri)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(contentIdUri);
        if (!contentIdUri.StartsWith("cid:", StringComparison.OrdinalIgnoreCase) || contentIdUri.Length < 5)
            throw new ArgumentException("Attachment reference URI must start with 'cid:' followed by a non-empty Content-ID.", nameof(contentIdUri));
    }

    internal static ImmutableArray<string> ValidatePrefixes(IEnumerable<string>? prefixes)
    {
        if (prefixes is null)
            return [];
        var builder = ImmutableArray.CreateBuilder<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string token in prefixes)
        {
            if (string.IsNullOrWhiteSpace(token))
                throw new ArgumentException("InclusiveNamespaces PrefixList cannot contain empty tokens.", nameof(prefixes));
            if (!string.Equals(token, "#default", StringComparison.Ordinal) && !XmlName.IsValidNCName(token))
            {
                throw new ArgumentException($"Invalid Exclusive C14N prefix token '{token}'.", nameof(prefixes));
            }
            if (seen.Add(token))
                builder.Add(token);
        }
        return builder.ToImmutable();
    }
}

/// <summary>
/// Describes one exact required <c>ds:Reference</c> target in a bounded multi-reference verification set.
/// Absent, repeated, substituted, or unexpected extra references fail closed.
/// </summary>
public sealed class XmlExpectedReference
{
    /// <summary>Gets the expected reference kind.</summary>
    public XmlReferenceKind Kind { get; }

    /// <summary>Gets the target selector for same-document <c>#ID</c> XML references, if applicable.</summary>
    public XmlTargetSelector? TargetSelector { get; }

    /// <summary>Gets the expected <c>ds:Object</c> ID for enveloping references, if applicable.</summary>
    public string? ObjectId { get; }

    /// <summary>Gets the explicitly caller-bound detached resource for detached references, if applicable.</summary>
    public XmlDetachedResource? DetachedResource { get; }

    /// <summary>Gets the optional exact <c>ds:Reference</c> <c>Type</c> URI required on the wire (for example, <c>http://uri.etsi.org/01903#SignedProperties</c>).</summary>
    public string? ReferenceType { get; }

    private XmlExpectedReference(
        XmlReferenceKind kind,
        XmlTargetSelector? targetSelector,
        string? objectId,
        XmlDetachedResource? detachedResource,
        string? referenceType = null)
    {
        Kind = kind;
        TargetSelector = targetSelector;
        ObjectId = objectId;
        DetachedResource = detachedResource;
        ReferenceType = referenceType;
    }

    /// <summary>Returns a copy of this expected reference requiring an exact matching <c>ds:Reference</c> <c>Type</c> attribute URI.</summary>
    public XmlExpectedReference WithReferenceType(string referenceType)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(referenceType);
        if (referenceType.Length > 2048 || referenceType.AsSpan().ContainsAny(XmlSecurityPreflight.WhitespaceOrControlChars))
            throw new ArgumentException("Reference Type URI must be a non-empty URI without whitespace or control characters.", nameof(referenceType));
        return new(Kind, TargetSelector, ObjectId, DetachedResource, referenceType);
    }

    /// <summary>Creates an expected same-document <c>#ID</c> XML target reference.</summary>
    public static XmlExpectedReference ForIdentifiedElement(XmlTargetSelector selector)
    {
        ArgumentNullException.ThrowIfNull(selector);
        if (selector.IsWholeDocument || selector.IdAttributeRule is null)
            throw new ArgumentException("Multi-reference targets must select an identified element (#ID) via XmlTargetSelector.ForIdentifiedElement.", nameof(selector));
        return new(XmlReferenceKind.SameDocumentXml, selector, null, null);
    }

    /// <summary>Creates an expected enveloping XML <c>ds:Object</c> reference (<c>URI="#objectId"</c>).</summary>
    public static XmlExpectedReference ForEnvelopingXmlObject(string objectId)
    {
        ValidateNcNameId(objectId, nameof(objectId));
        return new(XmlReferenceKind.EnvelopingXmlObject, null, objectId, null);
    }

    /// <summary>Creates an expected enveloping Base64 <c>ds:Object</c> reference (<c>URI="#objectId"</c>).</summary>
    public static XmlExpectedReference ForEnvelopingBase64Object(string objectId)
    {
        ValidateNcNameId(objectId, nameof(objectId));
        return new(XmlReferenceKind.EnvelopingBase64Object, null, objectId, null);
    }

    /// <summary>Creates an expected explicitly caller-bound detached resource reference.</summary>
    public static XmlExpectedReference ForDetachedResource(XmlDetachedResource resource)
    {
        ArgumentNullException.ThrowIfNull(resource);
        XmlReferenceKind kind = resource.ContentKind switch
        {
            XmlDetachedContentKind.BinaryOctets => XmlReferenceKind.DetachedBinary,
            XmlDetachedContentKind.Base64Text => XmlReferenceKind.DetachedBase64,
            XmlDetachedContentKind.CanonicalizedXml => XmlReferenceKind.DetachedXml,
            _ => throw new ArgumentOutOfRangeException(nameof(resource)),
        };
        return new(kind, null, null, resource);
    }

    internal static void ValidateNcNameId(string id, string paramName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id, paramName);
        if (!XmlName.IsValidNCName(id))
            throw new ArgumentException($"Identifier '{id}' is not a valid XML NCName.", paramName);
    }
}

/// <summary>
/// Incremental streaming Base64 decoder (XMLDSig 1.1 §6.6.2) that strips ASCII whitespace,
/// enforces strict quartet padding and <see cref="XmlSecurityLimits.MaxDecodedBase64Bytes"/>,
/// and streams decoded octets directly into <see cref="IncrementalHash"/> and an optional bounded writer.
/// </summary>
/// <remarks>
/// Intentionally distinct from <c>CoreXml</c>'s XSD <c>xs:base64Binary</c> deserializer
/// (<c>StreamingBase64Decoder</c>) and <c>CoreXmlReader</c> accumulator (<c>Base64Accumulator</c>):
/// this decoder never materializes the full decoded payload when hashing detached streams, enforces
/// <see cref="XmlSecurityException"/> failure kinds, and zeroes rented scratch via
/// <see cref="CryptographicOperations.ZeroMemory"/> on disposal.
/// </remarks>
internal sealed class IncrementalBase64Hasher : IDisposable
{
    private readonly IncrementalHash _hash;
    private readonly IBufferWriter<byte>? _captureWriter;
    private readonly IReadOnlyList<IncrementalHash>? _teeHashers;
    private readonly Utf8XmlBase64Decoder _decoder;
    private readonly Utf8XmlBase64DecodedHandler _onDecoded;

    public int DecodedByteCount => checked((int)_decoder.DecodedByteCount);

    public IncrementalBase64Hasher(
        IncrementalHash hash,
        IBufferWriter<byte>? captureWriter,
        int maxDecodedBytes,
        IReadOnlyList<IncrementalHash>? teeHashers = null)
    {
        _hash = hash;
        _captureWriter = captureWriter;
        _teeHashers = teeHashers;
        _decoder = new Utf8XmlBase64Decoder(maxDecodedBytes, zeroBuffersOnDispose: true);
        _onDecoded = OnDecoded;
    }

    public void Append(ReadOnlySpan<byte> utf8Base64)
    {
        try
        {
            _decoder.Decode(utf8Base64, _onDecoded);
        }
        catch (FormatException ex)
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_INVALID_BASE64", ex);
        }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded)
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_BASE64_BYTES", ex);
        }
    }

    public void Complete()
    {
        try
        {
            _decoder.Complete(requireNonEmpty: false);
        }
        catch (FormatException ex)
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_INVALID_BASE64", ex);
        }
    }

    public void Dispose() => _decoder.Dispose();

    private void OnDecoded(ReadOnlySpan<byte> decoded)
    {
        _hash.AppendData(decoded);
        XmlDetachedResource.AppendToTeeHashers(_teeHashers, decoded);
        if (_captureWriter is not null && !decoded.IsEmpty)
        {
            Span<byte> dest = _captureWriter.GetSpan(decoded.Length);
            decoded.CopyTo(dest);
            _captureWriter.Advance(decoded.Length);
        }
    }
}
