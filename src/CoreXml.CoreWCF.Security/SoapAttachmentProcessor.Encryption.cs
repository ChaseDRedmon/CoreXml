using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using CoreXml.Cryptography;
using CoreXml.Internal;

namespace CoreXml.CoreWCF.Security;

public static partial class SoapAttachmentProcessor
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static string DecodeStrictUtf8Header(ReadOnlySpan<byte> utf8)
    {
        try
        {
            return StrictUtf8.GetString(utf8);
        }
        catch (DecoderFallbackException)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");
        }
    }

    private static async ValueTask<(StagedAttachment Encrypted, byte[] EncryptedDataUtf8)> EncryptStagedAttachmentAsync(
        StagedAttachment plain,
        SoapAttachmentSecurityProfile profile,
        string swaTypeUri,
        XmlEncryptionRecipient recipient,
        SoapAttachmentLimits limits,
        long currentRetainedMem,
        long currentDiskStaging,
        long currentAggregateEncoded,
        CancellationToken cancellationToken)
    {
        byte[]? rentedPlaintext = null;
        byte[]? headerPrefix = null;
        try
        {
            headerPrefix = profile.Model == SoapAttachmentSecurityModel.SwaComplete
                ? BuildCanonicalProtectedHeadersUtf8(plain.Headers, profile.ProtectedMimeHeaders)
                : [];

            ReadOnlySpan<byte> plainSpan;
            if (headerPrefix.Length == 0 && plain.TryGetMemorySpan(out ReadOnlySpan<byte> directSpan))
            {
                plainSpan = directSpan;
            }
            else
            {
                int plainTotalLen = checked((int)(headerPrefix.Length + plain.Length));
                rentedPlaintext = ArrayPool<byte>.Shared.Rent(plainTotalLen);
                if (headerPrefix.Length > 0)
                    headerPrefix.CopyTo(rentedPlaintext, 0);

                if (plain.TryGetMemorySpan(out ReadOnlySpan<byte> memPayload))
                {
                    memPayload.CopyTo(rentedPlaintext.AsSpan(headerPrefix.Length));
                }
                else
                {
                    using Stream src = plain.OpenReadStream();
                    int offset = headerPrefix.Length;
                    while (offset < plainTotalLen)
                    {
                        int n = await src.ReadAsync(rentedPlaintext.AsMemory(offset, plainTotalLen - offset), cancellationToken).ConfigureAwait(false);
                        if (n == 0) break;
                        offset += n;
                    }
                    if (offset != plainTotalLen)
                        throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_ATT_TRUNCATED_PART");
                }

                plainSpan = rentedPlaintext.AsSpan(0, plainTotalLen);
            }

            var encOptions = new XmlEncryptionOptions
            {
                Profile = profile.AttachmentEncryptionProfile,
                Limits = CreateAttachmentCryptoLimits(limits),
            };

            using DetachedEncryptedBinaryResult encrypted = XmlEncryption.EncryptDetachedBinary(
                plainSpan,
                "cid:" + plain.ContentId,
                swaTypeUri,
                recipient,
                encOptions);

            var encHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["Content-Type"] = "application/octet-stream",
                ["Content-ID"] = $"<{plain.ContentId}>",
            };

            long cipherOverhead = (long)limits.MaxHeaderBytesPerPart + GcmNonceBytes + GcmTagBytes;
            StagedAttachment stagedCipher = await StageFromMemoryAsync(
                plain.ContentId,
                "application/octet-stream",
                SoapAttachmentTransferEncoding.Binary,
                encHeaders,
                encrypted.CipherPayload,
                limits,
                currentRetainedMem,
                currentDiskStaging,
                currentAggregateEncoded,
                cancellationToken,
                extraPartOverheadBytes: cipherOverhead).ConfigureAwait(false);

            bool cipherTransferred = false;
            try
            {
                byte[] encDataUtf8 = encrypted.ToEncryptedDataXmlUtf8Bytes();
                cipherTransferred = true;
                return (stagedCipher, encDataUtf8);
            }
            finally
            {
                if (!cipherTransferred)
                    stagedCipher.Dispose();
            }
        }
        finally
        {
            if (headerPrefix is { Length: > 0 })
                CryptographicOperations.ZeroMemory(headerPrefix);
            if (rentedPlaintext is not null)
                ZeroingArrayPool.Return(rentedPlaintext);
        }
    }

    private static async ValueTask<StagedAttachment> DecryptStagedAttachmentAsync(
        StagedAttachment cipherPart,
        AttachmentEncryptionDescriptor descriptor,
        SoapAttachmentSecurityProfile profile,
        IXmlDecryptionKeyResolver? keyResolver,
        IXmlKeyMaterialResolver? keyMaterialResolver,
        SoapAttachmentLimits limits,
        long currentRetainedMem,
        long currentDiskStaging,
        CancellationToken cancellationToken)
    {
        if (cipherPart.Length < GcmNonceBytes + GcmTagBytes)
            throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");

        byte[]? rentedCipher = null;
        try
        {
            ReadOnlySpan<byte> cipherSpan;
            if (cipherPart.TryGetMemorySpan(out ReadOnlySpan<byte> directCipher))
            {
                cipherSpan = directCipher;
            }
            else
            {
                int cipherLen = checked((int)cipherPart.Length);
                rentedCipher = ArrayPool<byte>.Shared.Rent(cipherLen);
                using (Stream src = cipherPart.OpenReadStream())
                {
                    int off = 0;
                    while (off < cipherLen)
                    {
                        int n = await src.ReadAsync(rentedCipher.AsMemory(off, cipherLen - off), cancellationToken).ConfigureAwait(false);
                        if (n == 0) break;
                        off += n;
                    }
                    if (off != cipherLen)
                        throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");
                }
                cipherSpan = rentedCipher.AsSpan(0, cipherLen);
            }

            var decOptions = new XmlDecryptionOptions
            {
                Profile = profile.AttachmentEncryptionProfile,
                Limits = CreateAttachmentCryptoLimits(limits),
            };

            DetachedDecryptedBinaryResult decrypted;
            try
            {
                decrypted = keyMaterialResolver is not null
                    ? XmlEncryption.DecryptDetachedBinary(
                        cipherSpan,
                        descriptor.CryptoDescriptor,
                        keyMaterialResolver,
                        decOptions)
                    : XmlEncryption.DecryptDetachedBinary(
                        cipherSpan,
                        descriptor.CryptoDescriptor,
                        keyResolver!,
                        decOptions);
            }
            catch (XmlSecurityException ex) when (string.Equals(ex.FailureCode, "CXML_SEC_DECRYPTION_FAILED", StringComparison.Ordinal) && ex.InnerException is not null)
            {
                throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");
            }
            using DetachedDecryptedBinaryResult ownedDecrypted = decrypted;

            ReadOnlySpan<byte> plainSpan = decrypted.Plaintext.Span;
            if (profile.Model == SoapAttachmentSecurityModel.SwaComplete)
            {
                var restoredHeaders = new Dictionary<string, string>(cipherPart.Headers, StringComparer.OrdinalIgnoreCase);
                int contentOffset;
                if (plainSpan.StartsWith("\r\n"u8))
                {
                    // Empty canonical protected header block (when no protected headers were present).
                    contentOffset = 2;
                }
                else
                {
                    int splitIdx = plainSpan.IndexOf("\r\n\r\n"u8);
                    if (splitIdx < 0 || splitIdx > limits.MaxHeaderBytesPerPart)
                        throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");

                    ReadOnlySpan<byte> blockSpan = plainSpan[..splitIdx];
                    int headerCount = 0;
                    foreach (Range range in blockSpan.Split("\r\n"u8))
                    {
                        ReadOnlySpan<byte> line = blockSpan[range];
                        if (line.IsEmpty)
                            continue;
                        if (++headerCount > limits.MaxHeadersPerPart)
                            throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");

                        int colon = line.IndexOf((byte)':');
                        if (colon <= 0)
                            throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");
                        ReadOnlySpan<byte> nameSpan = XmlWhitespace.Trim(line[..colon]);
                        if (nameSpan.IsEmpty)
                            throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");
                        string hName = DecodeStrictUtf8Header(nameSpan);
                        string hVal = DecodeStrictUtf8Header(XmlWhitespace.Trim(line[(colon + 1)..]));
                        restoredHeaders[hName] = hVal;
                    }
                    contentOffset = splitIdx + 4;
                }

                string restoredCt = restoredHeaders.TryGetValue("Content-Type", out string? ct) ? ct : "application/octet-stream";
                return await StageFromMemoryAsync(
                    cipherPart.ContentId,
                    restoredCt,
                    SoapAttachmentTransferEncoding.Binary,
                    restoredHeaders,
                    decrypted.Plaintext[contentOffset..],
                    limits,
                    currentRetainedMem,
                    currentDiskStaging,
                    currentAggregateDecoded: 0,
                    cancellationToken).ConfigureAwait(false);
            }

            return await StageFromMemoryAsync(
                cipherPart.ContentId,
                cipherPart.ContentType,
                SoapAttachmentTransferEncoding.Binary,
                new Dictionary<string, string>(cipherPart.Headers, StringComparer.OrdinalIgnoreCase),
                decrypted.Plaintext,
                limits,
                currentRetainedMem,
                currentDiskStaging,
                currentAggregateDecoded: 0,
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (rentedCipher is not null)
                ZeroingArrayPool.Return(rentedCipher);
        }
    }

    private static List<AttachmentEncryptionDescriptor> InspectAttachmentEncryptionDescriptors(
        ReadOnlySpan<byte> soapUtf8,
        SoapAttachmentSecurityProfile profile,
        XmlSecurityLimits limits,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<DetachedEncryptedDataDescriptor> rawDescriptors = XmlEncryption.ParseDetachedEncryptedDataDescriptors(
            soapUtf8,
            SecurityElementPath,
            new XmlDecryptionOptions
            {
                Profile = profile.AttachmentEncryptionProfile,
                Limits = limits,
            },
            cancellationToken);

        var descriptors = new List<AttachmentEncryptionDescriptor>(rawDescriptors.Count);
        for (int i = 0; i < rawDescriptors.Count; i++)
        {
            DetachedEncryptedDataDescriptor raw = rawDescriptors[i];
            if (!raw.CipherReferenceUri.StartsWith("cid:", StringComparison.OrdinalIgnoreCase))
                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_ATT_EXTERNAL_CIPHER_REF");

            string cid = NormalizeContentIdToken(raw.CipherReferenceUri);
            if (cid.Length == 0)
                throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_ATT_INVALID_CONTENT_ID");

            descriptors.Add(new AttachmentEncryptionDescriptor(
                cid,
                raw.TypeUri ?? string.Empty,
                raw,
                raw.StartOffset,
                raw.EndOffset));
        }

        return descriptors;
    }

    private static byte[] EncryptSoapBodyWithSecurityIsolated(
        ReadOnlySpan<byte> soapWithSecurity,
        XmlEncryptionRecipient recipient,
        WsSecuritySoapProfile soapProfile,
        XmlSecurityLimits limits,
        CancellationToken cancellationToken)
    {
        SoapHeaderSummary summary = InspectSoapForAttachmentVerify(soapWithSecurity, soapProfile, limits, enforceMustUnderstand: false, cancellationToken);
        byte[] savedSec = soapWithSecurity[summary.SecurityStart..summary.SecurityEnd].ToArray();
        byte[] withoutSec = WsSecurityXmlHelpers.RemoveByteRange(soapWithSecurity, summary.SecurityStart, summary.SecurityEnd);
        byte[]? encryptedWithoutSec = null;
        try
        {
            encryptedWithoutSec = XmlEncryption.Encrypt(
                withoutSec,
                BodyTargetSelector,
                XmlEncryptionMode.Content,
                recipient,
                new XmlEncryptionOptions { Profile = soapProfile.EncryptionProfile, Limits = limits },
                encryptedDataId: "_stx_body_enc_" + Guid.NewGuid().ToString("N"),
                cancellationToken: cancellationToken);
            return WsSecurityXmlHelpers.InsertBytesAt(encryptedWithoutSec, summary.SecurityStart, savedSec);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(savedSec);
            CryptographicOperations.ZeroMemory(withoutSec);
            if (encryptedWithoutSec is not null) CryptographicOperations.ZeroMemory(encryptedWithoutSec);
        }
    }

    private static byte[] DecryptSoapBodyWithSecurityIsolated(
        ReadOnlySpan<byte> soapWithEncryptedBody,
        IXmlDecryptionKeyResolver? keyResolver,
        IXmlKeyMaterialResolver? keyMaterialResolver,
        WsSecuritySoapProfile soapProfile,
        XmlSecurityLimits limits,
        CancellationToken cancellationToken)
    {
        SoapHeaderSummary summary = InspectSoapForAttachmentVerify(soapWithEncryptedBody, soapProfile, limits, enforceMustUnderstand: true, cancellationToken);
        if (summary.TotalEncryptedDataCount == 0)
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_ENCRYPTION_REQUIRED");
        if (summary.TotalEncryptedDataCount != 1 ||
            summary.BodyEncryptedDataCount != 1 ||
            summary.BodyDirectChildCount != 1 ||
            summary.BodyHasNonWhitespaceText ||
            !string.Equals(summary.BodyEncryptedDataType, "http://www.w3.org/2001/04/xmlenc#Content", StringComparison.Ordinal))
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_UNSUPPORTED_PROTECTION_ORDER");
        }

        byte[] savedSec = soapWithEncryptedBody[summary.SecurityStart..summary.SecurityEnd].ToArray();
        byte[] withoutSec = WsSecurityXmlHelpers.RemoveByteRange(soapWithEncryptedBody, summary.SecurityStart, summary.SecurityEnd);
        byte[]? decryptedWithoutSec = null;
        byte[]? restored = null;
        bool restoredTransferred = false;
        try
        {
            using DecryptedXmlResult decBody = keyMaterialResolver is not null
                ? XmlEncryption.Decrypt(
                    withoutSec,
                    BodyTargetSelector,
                    keyMaterialResolver,
                    new XmlDecryptionOptions { Profile = soapProfile.EncryptionProfile, Limits = limits },
                    cancellationToken)
                : XmlEncryption.Decrypt(
                    withoutSec,
                    BodyTargetSelector,
                    keyResolver!,
                    new XmlDecryptionOptions { Profile = soapProfile.EncryptionProfile, Limits = limits },
                    cancellationToken);
            decryptedWithoutSec = decBody.ToReconstructedDocumentUtf8Bytes();
            restored = WsSecurityXmlHelpers.InsertBytesAt(decryptedWithoutSec, summary.SecurityStart, savedSec);

            // Confirm zero residual encryption after body decryption.
            SoapHeaderSummary postSummary = InspectSoapForAttachmentVerify(restored, soapProfile, limits, enforceMustUnderstand: true, cancellationToken);
            if (postSummary.TotalEncryptedDataCount > 0 || postSummary.TotalEncryptedKeyCount > 0)
                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_RESIDUAL_ENCRYPTION");
            restoredTransferred = true;
            return restored;
        }
        finally
        {
            if (!restoredTransferred && restored is not null) CryptographicOperations.ZeroMemory(restored);
            CryptographicOperations.ZeroMemory(savedSec);
            CryptographicOperations.ZeroMemory(withoutSec);
            if (decryptedWithoutSec is not null) CryptographicOperations.ZeroMemory(decryptedWithoutSec);
        }
    }


    private sealed record AttachmentEncryptionDescriptor(
        string ContentId,
        string TypeUri,
        DetachedEncryptedDataDescriptor CryptoDescriptor,
        int StartOffset,
        int EndOffset);
}
