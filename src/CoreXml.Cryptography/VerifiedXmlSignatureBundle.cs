using System.Buffers;
using System.Collections.Immutable;
using System.Security.Cryptography;

namespace CoreXml.Cryptography;

/// <summary>
/// Owns an immutable, authenticated binary octet payload (for example, a verified Base64-decoded <c>ds:Object</c>).
/// Rented buffers are zeroed before returning to <see cref="ArrayPool{T}"/> on disposal.
/// </summary>
public sealed class VerifiedBinarySelection : IDisposable
{
    private readonly Lock _sync = new();
    private byte[]? _buffer;
    private readonly int _length;
    private int _activeReaders;
    private bool _disposed;

    /// <summary>Gets the declared <c>ds:Reference</c> URI covering these octets.</summary>
    public string ReferenceUri { get; }

    /// <summary>Gets the authenticated binary byte length.</summary>
    public int Length
    {
        get
        {
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                return _length;
            }
        }
    }

    private VerifiedBinarySelection(byte[] buffer, int length, string referenceUri)
    {
        _buffer = buffer;
        _length = length;
        ReferenceUri = referenceUri;
    }

    internal static VerifiedBinarySelection CreateFromSlice(ReadOnlySpan<byte> verifiedBytes, string referenceUri)
    {
        byte[] rented = verifiedBytes.IsEmpty ? [] : ArrayPool<byte>.Shared.Rent(verifiedBytes.Length);
        if (!verifiedBytes.IsEmpty)
            verifiedBytes.CopyTo(rented);
        return new VerifiedBinarySelection(rented, verifiedBytes.Length, referenceUri);
    }

    /// <summary>Copies the authenticated binary octets into <paramref name="destination"/>.</summary>
    public bool TryCopyTo(Span<byte> destination, out int bytesWritten)
    {
        byte[] buffer = EnterRead();
        try
        {
            if (destination.Length < _length)
            {
                bytesWritten = 0;
                return false;
            }
            if (_length > 0)
                buffer.AsSpan(0, _length).CopyTo(destination);
            bytesWritten = _length;
            return true;
        }
        finally
        {
            ExitRead();
        }
    }

    /// <summary>Returns a newly allocated copy of the authenticated binary octets.</summary>
    public byte[] ToArray()
    {
        byte[] buffer = EnterRead();
        try
        {
            return _length == 0 ? [] : buffer.AsSpan(0, _length).ToArray();
        }
        finally
        {
            ExitRead();
        }
    }

    private byte[] EnterRead()
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _activeReaders++;
            return _buffer!;
        }
    }

    private void ExitRead()
    {
        byte[]? toReturn = null;
        lock (_sync)
        {
            _activeReaders--;
            if (_disposed && _activeReaders == 0)
            {
                toReturn = _buffer;
                _buffer = null;
            }
        }
        ReturnBuffer(toReturn);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        byte[]? toReturn = null;
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            if (_activeReaders == 0)
            {
                toReturn = _buffer;
                _buffer = null;
            }
        }
        ReturnBuffer(toReturn);
    }

    private void ReturnBuffer(byte[]? buffer)
    {
        if (buffer is null || buffer.Length == 0) return;
        CryptographicOperations.ZeroMemory(buffer.AsSpan(0, _length));
        ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
    }
}

/// <summary>Describes one cryptographically authenticated <c>ds:Reference</c> within a <see cref="VerifiedXmlSignatureBundle"/>.</summary>
public sealed class VerifiedXmlReference
{
    /// <summary>Gets the exact verified <c>ds:Reference</c> URI.</summary>
    public string ReferenceUri { get; }

    /// <summary>Gets the verified reference layout and processing kind.</summary>
    public XmlReferenceKind Kind { get; }

    /// <summary>Gets the digest algorithm verified for this reference.</summary>
    public XmlDigestAlgorithm DigestAlgorithm { get; }

    /// <summary>Gets the verified digest bytes.</summary>
    public ReadOnlyMemory<byte> DigestBytes { get; }

    /// <summary>Gets the exact byte count consumed from the underlying XML or caller-bound resource.</summary>
    public long ConsumedBytes { get; }

    /// <summary>Gets the owned authenticated XML selection when <see cref="Kind"/> is XML-bearing, or <see langword="null"/> otherwise.</summary>
    public VerifiedXmlSelection? XmlSelection { get; }

    /// <summary>Gets the owned authenticated binary selection when <see cref="Kind"/> is <see cref="XmlReferenceKind.EnvelopingBase64Object"/>, or <see langword="null"/> otherwise.</summary>
    public VerifiedBinarySelection? BinarySelection { get; }

    /// <summary>Gets the optional verified <c>ds:Reference</c> <c>Type</c> URI when explicitly required and matched.</summary>
    public string? ReferenceType { get; }

    /// <summary>Gets the exact ordinal digest algorithm URI verified for this reference.</summary>
    public string DigestAlgorithmUri { get; }

    internal VerifiedXmlReference(
        string referenceUri,
        XmlReferenceKind kind,
        XmlDigestAlgorithm digestAlgorithm,
        byte[] digestBytes,
        long consumedBytes,
        VerifiedXmlSelection? xmlSelection,
        VerifiedBinarySelection? binarySelection,
        string? referenceType = null,
        string? digestAlgorithmUri = null)
    {
        ReferenceUri = referenceUri;
        Kind = kind;
        DigestAlgorithm = digestAlgorithm;
        DigestAlgorithmUri = digestAlgorithmUri ?? (Enum.IsDefined(digestAlgorithm) ? XmlSecurityAlgorithmUris.GetUri(digestAlgorithm) : string.Empty);
        DigestBytes = digestBytes;
        ConsumedBytes = consumedBytes;
        XmlSelection = xmlSelection;
        BinarySelection = binarySelection;
        ReferenceType = referenceType;
    }
}

/// <summary>
/// Owns all authenticated XML and binary selections produced after an entire multi-reference, enveloping,
/// or detached XMLDSig signature passes full <c>ds:SignedInfo</c> and per-reference digest validation.
/// Disposing this bundle zeroes and releases all owned verified buffers.
/// </summary>
public sealed class VerifiedXmlSignatureBundle : IDisposable
{
    private readonly ImmutableArray<VerifiedXmlReference> _references;
    private bool _disposed;

    /// <summary>Gets the versioned security profile name under which this bundle was authenticated.</summary>
    public string ProfileName { get; }

    /// <summary>Gets the non-sensitive metadata describing the trusted signer.</summary>
    public XmlVerifiedSigner Signer { get; }

    /// <summary>Gets the exact ordinal signature algorithm URI verified for this bundle.</summary>
    public string AlgorithmUri { get; }

    /// <summary>Gets the security tier classification of the verified signature algorithm for migration telemetry.</summary>
    public XmlAlgorithmSecurityTier SecurityTier { get; }

    /// <summary>Gets all verified references in declaration order.</summary>
    public IReadOnlyList<VerifiedXmlReference> References
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _references;
        }
    }

    internal VerifiedXmlSignatureBundle(
        string profileName,
        XmlVerifiedSigner signer,
        ImmutableArray<VerifiedXmlReference> references,
        string algorithmUri = "",
        XmlAlgorithmSecurityTier securityTier = XmlAlgorithmSecurityTier.ClassicalStrong)
    {
        ProfileName = profileName;
        Signer = signer;
        _references = references;
        AlgorithmUri = algorithmUri;
        SecurityTier = securityTier;
    }

    /// <summary>Retrieves the verified reference matching <paramref name="referenceUri"/> exactly.</summary>
    public VerifiedXmlReference GetReference(string referenceUri)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(referenceUri);
        for (int i = 0; i < _references.Length; i++)
        {
            if (string.Equals(_references[i].ReferenceUri, referenceUri, StringComparison.Ordinal))
                return _references[i];
        }
        throw new KeyNotFoundException($"Verified reference '{referenceUri}' was not present in the signature bundle.");
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        for (int i = 0; i < _references.Length; i++)
        {
            _references[i].XmlSelection?.Dispose();
            _references[i].BinarySelection?.Dispose();
        }
    }
}
