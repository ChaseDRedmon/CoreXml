using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using CoreXml.Dom;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;

namespace CoreXml.Cryptography;

/// <summary>
/// Owns an immutable, authenticated UTF-8 XML selection produced by verification.
/// Untrusted sibling elements outside the verified selection are never exposed, and callers cannot mutate the verified bytes.
/// </summary>
public sealed class VerifiedXmlSelection : IDisposable
{
    private readonly Lock _sync = new();
    private byte[]? _buffer;
    private readonly int _length;
    private readonly bool _returnToPool;
    private int _activeReaders;
    private bool _disposed;

    /// <summary>Gets the versioned security profile name under which this selection was authenticated.</summary>
    public string ProfileName { get; }

    /// <summary>Gets the expanded name of the authenticated root or selected element.</summary>
    public XmlExpandedName TargetName { get; }

    /// <summary>Gets the verified ID attribute value when an identified element was authenticated, or <see langword="null"/> for whole-document targets.</summary>
    public string? TargetId { get; }

    /// <summary>Gets the non-sensitive metadata describing the trusted signer.</summary>
    public XmlVerifiedSigner Signer { get; }

    /// <summary>Gets a description of outer metadata (such as surrounding unsigned envelope elements) excluded from cryptographic coverage.</summary>
    public string UnsignedMetadataScope { get; }

    /// <summary>Gets the exact ordinal signature algorithm URI verified for this selection.</summary>
    public string AlgorithmUri { get; }

    /// <summary>Gets the exact ordinal digest algorithm URI verified for this selection.</summary>
    public string DigestAlgorithmUri { get; }

    /// <summary>Gets the security tier classification of the verified signature algorithm for migration telemetry.</summary>
    public XmlAlgorithmSecurityTier SecurityTier { get; }

    /// <summary>Gets the length in bytes of the owned verified UTF-8 XML slice.</summary>
    public int VerifiedUtf8Length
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

    private VerifiedXmlSelection(
        byte[] buffer,
        int length,
        bool returnToPool,
        string profileName,
        XmlExpandedName targetName,
        string? targetId,
        XmlVerifiedSigner signer,
        string unsignedMetadataScope,
        string algorithmUri,
        string digestAlgorithmUri,
        XmlAlgorithmSecurityTier securityTier)
    {
        _buffer = buffer;
        _length = length;
        _returnToPool = returnToPool;
        ProfileName = profileName;
        TargetName = targetName;
        TargetId = targetId;
        Signer = signer;
        UnsignedMetadataScope = unsignedMetadataScope;
        AlgorithmUri = algorithmUri;
        DigestAlgorithmUri = digestAlgorithmUri;
        SecurityTier = securityTier;
    }

    internal static VerifiedXmlSelection CreateFromSlice(
        ReadOnlySpan<byte> verifiedUtf8,
        string profileName,
        XmlExpandedName targetName,
        string? targetId,
        XmlVerifiedSigner signer,
        string unsignedMetadataScope,
        string algorithmUri = "",
        string digestAlgorithmUri = "",
        XmlAlgorithmSecurityTier securityTier = XmlAlgorithmSecurityTier.ClassicalStrong)
    {
        if (verifiedUtf8.IsEmpty)
            throw new ArgumentException("Verified XML slice cannot be empty.", nameof(verifiedUtf8));
        byte[] rented = ArrayPool<byte>.Shared.Rent(verifiedUtf8.Length);
        verifiedUtf8.CopyTo(rented);
        return new VerifiedXmlSelection(
            rented,
            verifiedUtf8.Length,
            returnToPool: true,
            profileName,
            targetName,
            targetId,
            signer,
            unsignedMetadataScope,
            algorithmUri,
            digestAlgorithmUri,
            securityTier);
    }

    /// <summary>Copies the owned verified UTF-8 XML bytes into <paramref name="destination"/> without exposing internal storage.</summary>
    public bool TryCopyVerifiedUtf8(Span<byte> destination, out int bytesWritten)
    {
        byte[] buffer = EnterRead();
        try
        {
            if (destination.Length < _length)
            {
                bytesWritten = 0;
                return false;
            }
            buffer.AsSpan(0, _length).CopyTo(destination);
            bytesWritten = _length;
            return true;
        }
        finally
        {
            ExitRead();
        }
    }

    /// <summary>Returns a newly allocated copy of the verified UTF-8 XML bytes.</summary>
    public byte[] ToUtf8Bytes()
    {
        byte[] buffer = EnterRead();
        try
        {
            return buffer.AsSpan(0, _length).ToArray();
        }
        finally
        {
            ExitRead();
        }
    }

    /// <summary>Parses only the authenticated UTF-8 XML selection into a read-only <see cref="XmlDocument"/>.</summary>
    public XmlDocument OpenVerifiedDocument(Utf8XmlReaderOptions options = default)
    {
        byte[] buffer = EnterRead();
        try
        {
            return XmlDocument.Parse(buffer.AsSpan(0, _length), options);
        }
        finally
        {
            ExitRead();
        }
    }

    /// <summary>Deserializes only the authenticated XML selection using a reflection or configured resolver.</summary>
    [RequiresUnreferencedCode("Reflection-based XML serialization may require types and members removed by trimming. Use an XmlSerializerContext overload for AOT.")]
    [RequiresDynamicCode("Reflection-based XML serialization may require runtime code generation. Use an XmlSerializerContext overload for AOT.")]
    public T? Deserialize<T>(XmlSerializerOptions? options = null)
    {
        EnsureDtdProhibited(options);
        byte[] buffer = EnterRead();
        try
        {
            return XmlSerializer.Deserialize<T>(buffer.AsSpan(0, _length), options);
        }
        finally
        {
            ExitRead();
        }
    }

    /// <summary>Deserializes only the authenticated XML selection using a source-generated <see cref="XmlSerializerContext"/>.</summary>
    public T? Deserialize<T>(XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        EnsureDtdProhibited(context.Options);
        byte[] buffer = EnterRead();
        try
        {
            return XmlSerializer.Deserialize<T>(buffer.AsSpan(0, _length), context);
        }
        finally
        {
            ExitRead();
        }
    }

    /// <summary>Deserializes only the authenticated XML selection using explicit <see cref="XmlTypeInfo{T}"/> metadata.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming. Use an XmlSerializerContext overload for AOT.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation. Use an XmlSerializerContext overload for AOT.")]
    public T? Deserialize<T>(XmlTypeInfo<T> typeInfo, XmlSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        EnsureDtdProhibited(options);
        byte[] buffer = EnterRead();
        try
        {
            return XmlSerializer.Deserialize(buffer.AsSpan(0, _length), options ?? XmlSerializerOptions.Default, typeInfo);
        }
        finally
        {
            ExitRead();
        }
    }

    internal static void EnsureDtdProhibited(XmlSerializerOptions? options)
    {
        if (options is not null && (options.AllowDtd || options.ExternalDtdResolver is not null))
        {
            throw new NotSupportedException(
                "DTD processing and external DTD resolvers are prohibited when deserializing verified or decrypted XML selections.");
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
        if (buffer is null) return;
        if (_returnToPool)
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        else
            CryptographicOperations.ZeroMemory(buffer.AsSpan(0, _length));
    }
}
