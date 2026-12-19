using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Xml.As4;
using System.Text.Xml.Cryptography;

namespace SystemTextXml.As4.Tests;

internal static class As4TestFixtures
{
    public static X509Certificate2 CreateRsaCert(string subject, RSA rsa, DateTimeOffset now)
    {
        var req = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, critical: true));
        return req.CreateSelfSigned(now.AddMinutes(-10), now.AddHours(2));
    }

    public static X509Certificate2 CreateEcCert(string subject, ECDsa ec, DateTimeOffset now)
    {
        var req = new CertificateRequest(subject, ec, HashAlgorithmName.SHA256);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        return req.CreateSelfSigned(now.AddMinutes(-10), now.AddHours(2));
    }

    public static EbMs3Messaging CreateUserMessaging(
        string messageId = "msg-1@tx.example.invalid",
        string service = As4Namespaces.TestService,
        string action = As4Namespaces.TestAction,
        string? mpc = null,
        DateTimeOffset? timestamp = null,
        string? refToMessageId = null,
        string? agreementRef = null) =>
        new(UserMessage: new EbMs3UserMessage(
            new EbMs3MessageInfo(timestamp ?? DateTimeOffset.UtcNow, messageId, refToMessageId),
            new EbMs3PartyInfo(
                new EbMs3Party([new EbMs3PartyId("sender-ap.example.invalid")], As4Namespaces.DefaultRole),
                new EbMs3Party([new EbMs3PartyId("receiver-ap.example.invalid")], As4Namespaces.DefaultRole)),
            new EbMs3CollaborationInfo(
                new EbMs3Service(service),
                action,
                "conv-test-1",
                agreementRef is null ? null : new EbMs3AgreementRef(agreementRef)),
            Mpc: mpc));
}

internal sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
{
    private DateTimeOffset _utcNow = utcNow;
    public void Advance(TimeSpan delta) => _utcNow = _utcNow.Add(delta);
    public override DateTimeOffset GetUtcNow() => _utcNow;
}

internal sealed class NonSeekableStream(byte[] data, int maxReadChunk = 4096) : Stream
{
    private int _pos;
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override int Read(byte[] buffer, int offset, int count)
    {
        int rem = data.Length - _pos;
        if (rem <= 0) return 0;
        int take = Math.Min(Math.Min(count, maxReadChunk), rem);
        Buffer.BlockCopy(data, _pos, buffer, offset, take);
        _pos += take;
        return take;
    }

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        int rem = data.Length - _pos;
        if (rem <= 0) return ValueTask.FromResult(0);
        int take = Math.Min(Math.Min(buffer.Length, maxReadChunk), rem);
        data.AsSpan(_pos, take).CopyTo(buffer.Span);
        _pos += take;
        return ValueTask.FromResult(take);
    }
}

/// <summary>
/// Synthetic Ed25519 provider smoke stub using HMAC-SHA512 truncated to 64 bytes strictly for testing
/// the opt-in <see cref="IXmlCustomSignatureProvider"/> wire plumbing in AS4 2.0.
/// </summary>
internal sealed class TestEd25519SignatureProvider(byte[] sharedSecret) : IXmlCustomSignatureProvider
{
    public bool Supports(XmlSignatureAlgorithm algorithm) => algorithm == XmlSignatureAlgorithm.Ed25519;

    public byte[] Sign(ReadOnlySpan<byte> canonicalSignedInfo, XmlSignatureAlgorithm algorithm, XmlSigningCredentials credentials)
    {
        if (algorithm != XmlSignatureAlgorithm.Ed25519)
            throw new NotSupportedException();
        return HMACSHA512.HashData(sharedSecret, canonicalSignedInfo); // 64 bytes
    }

    public bool Verify(ReadOnlySpan<byte> canonicalSignedInfo, ReadOnlySpan<byte> signatureBytes, XmlSignatureAlgorithm algorithm, X509Certificate2 signerCertificate)
    {
        if (algorithm != XmlSignatureAlgorithm.Ed25519 || signatureBytes.Length != 64)
            return false;
        byte[] expected = HMACSHA512.HashData(sharedSecret, canonicalSignedInfo);
        return CryptographicOperations.FixedTimeEquals(expected, signatureBytes);
    }
}

/// <summary>
/// Synthetic X25519 key agreement provider smoke stub strictly for testing opt-in
/// <see cref="IXmlKeyAgreementProvider"/> wire plumbing in AS4 2.0.
/// </summary>
internal sealed class TestX25519KeyAgreementProvider : IXmlKeyAgreementProvider
{
    private const string X25519Oid = "1.3.101.110";
    private readonly byte[] _receiverPrivate = RandomNumberGenerator.GetBytes(32);

    public bool Supports(XmlKeyManagementAlgorithm algorithm) =>
        algorithm == XmlKeyManagementAlgorithm.X25519HkdfSha256Aes128KeyWrap;

    public (byte[] SharedSecret, byte[] OriginatorPublicKey, string NamedCurveOid) DeriveSenderSecret(
        XmlKeyManagementAlgorithm algorithm,
        XmlEncryptionRecipient recipient)
    {
        byte[] ephPub = RandomNumberGenerator.GetBytes(32);
        byte[] secret = HMACSHA256.HashData(_receiverPrivate, ephPub);
        return (secret, ephPub, X25519Oid);
    }

    public byte[] DeriveRecipientSecret(
        XmlKeyManagementAlgorithm algorithm,
        ReadOnlySpan<byte> originatorPublicKey,
        string? originatorCurveOid,
        XmlEncryptedKeyHint recipientHint)
    {
        if (!string.Equals(originatorCurveOid, X25519Oid, StringComparison.Ordinal))
            throw new CryptographicException("Curve OID mismatch.");
        return HMACSHA256.HashData(_receiverPrivate, originatorPublicKey);
    }
}

internal sealed class DummyKeyAgreementResolver(ECDiffieHellman dummyKey) : IXmlKeyAgreementDecryptionKeyResolver
{
    public bool TryResolveKey(XmlEncryptedKeyHint hint, out XmlResolvedKeyAgreementKey resolvedKey)
    {
        resolvedKey = new XmlResolvedKeyAgreementKey("x25519-dummy", dummyKey, ownsKey: false);
        return true;
    }
}

internal sealed class TestEd25519TrustPolicy(X509Certificate2 pinnedCert) : IXmlSignerTrustPolicy
{
    public IReadOnlyList<X509Certificate2> ResolveCandidateCertificates(XmlSignerHint untrustedHint) => [pinnedCert];

    public XmlTrustDecision EvaluateSigner(X509Certificate2 verifiedCertificate, XmlSignatureAlgorithm algorithm, int minimumRsaKeySizeBits)
    {
        if (algorithm != XmlSignatureAlgorithm.Ed25519 ||
            !string.Equals(verifiedCertificate.Thumbprint, pinnedCert.Thumbprint, StringComparison.OrdinalIgnoreCase))
        {
            return XmlTrustDecision.Untrusted("TEST_ED25519_UNTRUSTED");
        }
        return XmlTrustDecision.Trusted(new XmlVerifiedSigner(
            verifiedCertificate.Subject,
            verifiedCertificate.GetCertHashString(HashAlgorithmName.SHA256),
            new DateTimeOffset(verifiedCertificate.NotBefore.ToUniversalTime(), TimeSpan.Zero),
            new DateTimeOffset(verifiedCertificate.NotAfter.ToUniversalTime(), TimeSpan.Zero)));
    }
}
