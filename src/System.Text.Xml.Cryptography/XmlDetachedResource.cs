using System.Buffers;
using System.Collections.Immutable;
using System.IO.Pipelines;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Xml;

namespace System.Text.Xml.Cryptography;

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

    internal async ValueTask<(byte[] Digest, long ConsumedBytes)> ComputeDigestAsync(
        XmlDigestAlgorithm digestAlgorithm,
        XmlSecurityLimits limits,
        IReadOnlyList<string>? overrideInclusivePrefixes,
        CancellationToken cancellationToken)
    {
        if (IsStreamingSource && Interlocked.Exchange(ref _consumed, 1) != 0)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_SEC_STREAM_ALREADY_CONSUMED");

        HashAlgorithmName hashName = Utf8Canonicalizer.GetHashAlgorithmName(digestAlgorithm, out _);

        if (ContentKind == XmlDetachedContentKind.BinaryOctets)
        {
            using IncrementalHash hasher = IncrementalHash.CreateHash(hashName);
            long consumed;
            if (_stream is not null)
            {
                consumed = await HashBinaryStreamAsync(_stream, hasher, limits.MaxInputBytes, cancellationToken).ConfigureAwait(false);
            }
            else if (_pipeReader is not null)
            {
                consumed = await HashBinaryPipeAsync(_pipeReader, hasher, limits.MaxInputBytes, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                if (_memory.Length > limits.MaxInputBytes)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_INPUT_BYTES");
                hasher.AppendData(_memory.Span);
                consumed = _memory.Length;
            }
            return (hasher.GetHashAndReset(), consumed);
        }

        if (ContentKind == XmlDetachedContentKind.Base64Text)
        {
            using IncrementalHash hasher = IncrementalHash.CreateHash(hashName);
            var decoder = new IncrementalBase64Hasher(hasher, captureWriter: null, limits.MaxDecodedBase64Bytes);
            long consumed;
            try
            {
                if (_stream is not null)
                {
                    consumed = await DecodeBase64StreamAsync(_stream, decoder, limits.MaxInputBytes, cancellationToken).ConfigureAwait(false);
                }
                else if (_pipeReader is not null)
                {
                    consumed = await DecodeBase64PipeAsync(_pipeReader, decoder, limits.MaxInputBytes, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    if (_memory.Length > limits.MaxInputBytes)
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_INPUT_BYTES");
                    decoder.Append(_memory.Span);
                    consumed = _memory.Length;
                }
                decoder.Complete();
                return (hasher.GetHashAndReset(), consumed);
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
            Algorithm = XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
            InclusiveNamespacePrefixes = effectivePrefixes,
            Limits = limits,
        };

        if (_hasSequence)
        {
            byte[] digest = Utf8Canonicalizer.ComputeDigest(_sequence, digestAlgorithm, c14nOpts, cancellationToken);
            return (digest, _sequence.Length);
        }

        if (_stream is not null)
        {
            byte[] rented = await ReadBoundedStreamAsync(_stream, limits.MaxInputBytes, cancellationToken).ConfigureAwait(false);
            int len = rented.Length;
            try
            {
                byte[] digest = Utf8Canonicalizer.ComputeDigest(rented.AsSpan(0, len), digestAlgorithm, c14nOpts, cancellationToken);
                return (digest, len);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(rented);
            }
        }

        if (_pipeReader is not null)
        {
            byte[] staged = await ReadBoundedPipeAsync(_pipeReader, limits.MaxInputBytes, cancellationToken).ConfigureAwait(false);
            try
            {
                byte[] digest = Utf8Canonicalizer.ComputeDigest(staged, digestAlgorithm, c14nOpts, cancellationToken);
                return (digest, staged.Length);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(staged);
            }
        }

        byte[] memDigest = Utf8Canonicalizer.ComputeDigest(_memory.Span, digestAlgorithm, c14nOpts, cancellationToken);
        return (memDigest, _memory.Length);
    }

    internal static async ValueTask<long> HashBinaryStreamAsync(
        Stream stream,
        IncrementalHash hasher,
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
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_INPUT_BYTES");
                hasher.AppendData(chunk.AsSpan(0, read));
            }
            return total;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(chunk);
            ArrayPool<byte>.Shared.Return(chunk);
        }
    }

    internal static async ValueTask<long> HashBinaryPipeAsync(
        PipeReader reader,
        IncrementalHash hasher,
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
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_INPUT_BYTES");
                }

                foreach (ReadOnlyMemory<byte> seg in buffer)
                    hasher.AppendData(seg.Span);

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
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_INPUT_BYTES");
                decoder.Append(chunk.AsSpan(0, read));
            }
            return total;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(chunk);
            ArrayPool<byte>.Shared.Return(chunk);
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
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_INPUT_BYTES");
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

    internal static async ValueTask<byte[]> ReadBoundedStreamAsync(
        Stream stream,
        int maxBytes,
        CancellationToken cancellationToken)
    {
        if (stream.CanSeek)
        {
            long remaining = stream.Length - stream.Position;
            if (remaining > maxBytes)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_INPUT_BYTES");
        }

        int initialCap = Math.Min(maxBytes, 8192);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(initialCap);
        int totalRead = 0;
        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (totalRead >= maxBytes)
                {
                    byte[] probe = ArrayPool<byte>.Shared.Rent(1);
                    try
                    {
                        if (await stream.ReadAsync(probe.AsMemory(0, 1), cancellationToken).ConfigureAwait(false) > 0)
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_INPUT_BYTES");
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(probe.AsSpan(0, 1));
                        ArrayPool<byte>.Shared.Return(probe);
                    }
                    break;
                }

                if (totalRead == buffer.Length)
                {
                    int nextSize = (int)Math.Min((long)buffer.Length * 2, maxBytes);
                    byte[] grown = ArrayPool<byte>.Shared.Rent(nextSize);
                    buffer.AsSpan(0, totalRead).CopyTo(grown);
                    CryptographicOperations.ZeroMemory(buffer.AsSpan(0, totalRead));
                    ArrayPool<byte>.Shared.Return(buffer);
                    buffer = grown;
                }

                int space = Math.Min(buffer.Length - totalRead, maxBytes - totalRead);
                int read = await stream.ReadAsync(buffer.AsMemory(totalRead, space), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                    break;
                totalRead += read;
            }

            return buffer.AsSpan(0, totalRead).ToArray();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(buffer.AsSpan(0, totalRead));
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    internal static async ValueTask<byte[]> ReadBoundedPipeAsync(
        PipeReader reader,
        int maxBytes,
        CancellationToken cancellationToken)
    {
        int initialCap = Math.Min(maxBytes, 8192);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(initialCap);
        int totalRead = 0;
        try
        {
            while (true)
            {
                ReadResult result = await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
                ReadOnlySequence<byte> seq = result.Buffer;
                SequencePosition consumed = seq.Start;
                try
                {
                    if (result.IsCanceled)
                        throw new OperationCanceledException(cancellationToken);

                    if (totalRead + seq.Length > maxBytes)
                    {
                        consumed = seq.End;
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_INPUT_BYTES");
                    }

                    int segLen = (int)seq.Length;
                    if (totalRead + segLen > buffer.Length)
                    {
                        int nextSize = (int)Math.Min(Math.Max((long)buffer.Length * 2, totalRead + segLen), maxBytes);
                        byte[] grown = ArrayPool<byte>.Shared.Rent(nextSize);
                        buffer.AsSpan(0, totalRead).CopyTo(grown);
                        CryptographicOperations.ZeroMemory(buffer.AsSpan(0, totalRead));
                        ArrayPool<byte>.Shared.Return(buffer);
                        buffer = grown;
                    }

                    seq.CopyTo(buffer.AsSpan(totalRead, segLen));
                    totalRead += segLen;
                    consumed = seq.End;

                    if (result.IsCompleted)
                        break;
                }
                finally
                {
                    reader.AdvanceTo(consumed);
                }
            }

            return buffer.AsSpan(0, totalRead).ToArray();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(buffer.AsSpan(0, totalRead));
            ArrayPool<byte>.Shared.Return(buffer);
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
        for (int i = 0; i < referenceUri.Length; i++)
        {
            char c = referenceUri[i];
            if (c <= 0x20 || c == 0x7F)
                throw new ArgumentException("Detached reference URI cannot contain whitespace or control characters.", nameof(referenceUri));
        }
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
            if (!string.Equals(token, "#default", StringComparison.Ordinal))
            {
                try { XmlConvert.VerifyNCName(token); }
                catch (XmlException ex)
                {
                    throw new ArgumentException($"Invalid Exclusive C14N prefix token '{token}'.", nameof(prefixes), ex);
                }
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

    private XmlExpectedReference(
        XmlReferenceKind kind,
        XmlTargetSelector? targetSelector,
        string? objectId,
        XmlDetachedResource? detachedResource)
    {
        Kind = kind;
        TargetSelector = targetSelector;
        ObjectId = objectId;
        DetachedResource = detachedResource;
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
        try { XmlConvert.VerifyNCName(id); }
        catch (XmlException ex)
        {
            throw new ArgumentException($"Identifier '{id}' is not a valid XML NCName.", paramName, ex);
        }
    }
}

/// <summary>
/// Incremental streaming Base64 decoder (XMLDSig 1.1 §6.6.2) that strips ASCII whitespace,
/// enforces strict quartet padding and <see cref="XmlSecurityLimits.MaxDecodedBase64Bytes"/>,
/// and streams decoded octets directly into <see cref="IncrementalHash"/> and an optional bounded writer.
/// </summary>
/// <remarks>
/// Intentionally distinct from <c>System.Text.Xml</c>'s XSD <c>xs:base64Binary</c> deserializer
/// (<c>StreamingBase64Decoder</c>) and <c>CoreXmlReader</c> accumulator (<c>Base64Accumulator</c>):
/// this decoder never materializes the full decoded payload when hashing detached streams, enforces
/// <see cref="XmlSecurityException"/> failure kinds, and zeroes rented scratch via
/// <see cref="CryptographicOperations.ZeroMemory"/> on disposal.
/// </remarks>
internal sealed class IncrementalBase64Hasher : IDisposable
{
    private const int QuartetBufferSize = 4096; // Multiple of 4
    private const int DecodedBufferSize = 3072; // 4096 / 4 * 3
    private static readonly SearchValues<byte> s_xmlWhitespace = SearchValues.Create(" \t\r\n"u8);

    private readonly IncrementalHash _hash;
    private readonly IBufferWriter<byte>? _captureWriter;
    private readonly int _maxDecodedBytes;
    private byte[]? _quartetBuf;
    private byte[]? _decodedBuf;
    private int _quartetPos;
    private int _decodedTotal;
    private bool _seenPadding;

    public int DecodedByteCount => _decodedTotal;

    public IncrementalBase64Hasher(IncrementalHash hash, IBufferWriter<byte>? captureWriter, int maxDecodedBytes)
    {
        _hash = hash;
        _captureWriter = captureWriter;
        _maxDecodedBytes = maxDecodedBytes;
        _quartetBuf = ArrayPool<byte>.Shared.Rent(QuartetBufferSize);
        _decodedBuf = ArrayPool<byte>.Shared.Rent(DecodedBufferSize);
        _quartetPos = 0;
        _decodedTotal = 0;
        _seenPadding = false;
    }

    public void Append(ReadOnlySpan<byte> utf8Base64)
    {
        while (!utf8Base64.IsEmpty)
        {
            int wsIdx = utf8Base64.IndexOfAny(s_xmlWhitespace);
            ReadOnlySpan<byte> run = wsIdx < 0 ? utf8Base64 : utf8Base64[..wsIdx];

            if (!run.IsEmpty)
            {
                while (!run.IsEmpty)
                {
                    if (_seenPadding)
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_INVALID_BASE64");

                    int space = QuartetBufferSize - _quartetPos;
                    int copy = Math.Min(run.Length, space);
                    run[..copy].CopyTo(_quartetBuf.AsSpan(_quartetPos));
                    _quartetPos += copy;
                    run = run[copy..];
                    if (_quartetPos == QuartetBufferSize)
                        DecodeBufferedQuartets(isFinal: false);
                }
            }

            if (wsIdx < 0)
                break;

            // Advance past the matched whitespace byte and any consecutive whitespace.
            utf8Base64 = utf8Base64[(wsIdx + 1)..];
            int nextNonWs = utf8Base64.IndexOfAnyExcept(s_xmlWhitespace);
            if (nextNonWs < 0)
                break;
            utf8Base64 = utf8Base64[nextNonWs..];
        }
    }

    public void Complete()
    {
        if (_quartetPos == 0)
            return;
        if ((_quartetPos & 3) != 0)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_INVALID_BASE64");
        DecodeBufferedQuartets(isFinal: true);
    }

    private void DecodeBufferedQuartets(bool isFinal)
    {
        int len = _quartetPos;
        if (len == 0) return;

        // Check for padding anywhere before the last 2 bytes of the final quartet.
        ReadOnlySpan<byte> src = _quartetBuf.AsSpan(0, len);
        int eqIdx = src.IndexOf((byte)'=');
        if (eqIdx >= 0)
        {
            if (eqIdx < len - 2)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_INVALID_BASE64");
            if (!isFinal)
                _seenPadding = true;
        }

        OperationStatus status = System.Buffers.Text.Base64.DecodeFromUtf8(src, _decodedBuf.AsSpan(0, DecodedBufferSize), out int consumed, out int written, isFinalBlock: true);
        if (status != OperationStatus.Done || consumed != len)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_INVALID_BASE64");

        if (written > _maxDecodedBytes - _decodedTotal)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_BASE64_BYTES");

        _decodedTotal += written;
        ReadOnlySpan<byte> decoded = _decodedBuf.AsSpan(0, written);
        _hash.AppendData(decoded);

        if (_captureWriter is not null && written > 0)
        {
            Span<byte> dest = _captureWriter.GetSpan(written);
            decoded.CopyTo(dest);
            _captureWriter.Advance(written);
        }

        _quartetPos = 0;
    }

    public void Dispose()
    {
        byte[]? q = _quartetBuf;
        if (q is not null)
        {
            _quartetBuf = null;
            CryptographicOperations.ZeroMemory(q.AsSpan(0, Math.Min(QuartetBufferSize, q.Length)));
            ArrayPool<byte>.Shared.Return(q);
        }

        byte[]? d = _decodedBuf;
        if (d is not null)
        {
            _decodedBuf = null;
            CryptographicOperations.ZeroMemory(d.AsSpan(0, Math.Min(DecodedBufferSize, d.Length)));
            ArrayPool<byte>.Shared.Return(d);
        }
    }
}
