using System.Security.Cryptography;
using CoreXml.Cryptography;

namespace CoreXml.As4;

/// <summary>
/// Builds and verifies AS4 Non-Repudiation Receipt (NRR) signal messages carrying
/// <c>eb:SignalMessage/eb:Receipt/ebbp:NonRepudiationInformation</c> with exact verified <c>ds:Reference</c> entries.
/// </summary>
public static class As4ReceiptBuilder
{
    /// <summary>
    /// Constructs an <see cref="EbMs3Messaging"/> NRR receipt referencing <paramref name="verifiedMessage"/>'s
    /// <c>MessageId</c> via <c>RefToMessageId</c> and copying its exact verified <c>ds:Reference</c> digests.
    /// </summary>
    public static EbMs3Messaging BuildReceiptSignal(
        As4ValidatedMessage verifiedMessage,
        string receiptMessageId,
        DateTimeOffset? timestamp = null)
    {
        ArgumentNullException.ThrowIfNull(verifiedMessage);
        ArgumentException.ThrowIfNullOrWhiteSpace(receiptMessageId);

        if (verifiedMessage.Messaging.UserMessage is not { } user)
            throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_RECEIPT_REQUIRES_USER_MESSAGE");
        if (verifiedMessage.VerifiedReferences.Count == 0)
            throw As4Exception.Create(As4FailureKind.SecurityDowngrade, "AS4_RECEIPT_REQUIRES_VERIFIED_REFS");

        var msgInfo = new EbMs3MessageInfo(
            timestamp ?? DateTimeOffset.UtcNow,
            receiptMessageId,
            user.MessageInfo.MessageId);

        var signal = new EbMs3SignalMessage(
            msgInfo,
            Receipt: new EbMs3Receipt([.. verifiedMessage.VerifiedReferences]));

        return new EbMs3Messaging(SignalMessage: signal);
    }

    /// <summary>
    /// Builds a SOAP 1.2 AS4 NRR receipt signal envelope, optionally signed with <paramref name="signingCredentials"/>
    /// according to <paramref name="pMode"/>.
    /// </summary>
    public static ValueTask<byte[]> BuildReceiptSoapAsync(
        As4ValidatedMessage verifiedMessage,
        string receiptMessageId,
        As4PMode pMode,
        XmlSigningCredentials? signingCredentials = null,
        TimeProvider? timeProvider = null,
        IXmlCustomSignatureProvider? customSignatureProvider = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(verifiedMessage);
        ArgumentException.ThrowIfNullOrWhiteSpace(receiptMessageId);
        ArgumentNullException.ThrowIfNull(pMode);

        pMode.ValidateRuntimeLimits();
        cancellationToken.ThrowIfCancellationRequested();
        TimeProvider clock = timeProvider ?? TimeProvider.System;
        DateTimeOffset now = clock.GetUtcNow();

        EbMs3Messaging receiptMessaging = BuildReceiptSignal(verifiedMessage, receiptMessageId, now);
        bool signReceipt = pMode.RequireSignedReceipt;
        if (signReceipt && signingCredentials is null)
            throw As4Exception.Create(As4FailureKind.SecurityDowngrade, "AS4_MISSING_RECEIPT_SIGNING_CREDENTIALS");

        string idSuffix = Guid.NewGuid().ToString("N");
        string msgWsuId = $"msg-{idSuffix}";
        string bodyWsuId = $"body-{idSuffix}";
        string? tsWsuId = pMode.RequireTimestamp ? $"ts-{idSuffix}" : null;
        EbMs3Messaging identified = receiptMessaging with { WsuId = msgWsuId };

        bool emitSecurity = signReceipt || pMode.RequireTimestamp;
        byte[] soapEnvelope = As4MessageProtector.BuildSoap12EnvelopeUtf8(
            identified,
            bodyInnerXmlUtf8: default,
            bodyWsuId,
            emitSecurity,
            tsWsuId,
            now,
            now.Add(pMode.MaxMessageAge),
            pMode.Limits);

        if (signReceipt)
        {
            soapEnvelope = As4ReceiptSignatureHelper.SignReceiptEnvelope(
                soapEnvelope,
                msgWsuId,
                bodyWsuId,
                tsWsuId,
                pMode,
                signingCredentials!,
                customSignatureProvider,
                cancellationToken);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(soapEnvelope);
    }

    /// <summary>
    /// Verifies that an incoming NRR receipt matches the original message ID and every expected
    /// <c>ds:Reference</c> URI, digest algorithm, and digest value using constant-time comparison.
    /// </summary>
    public static void VerifyReceiptMatchesReferences(
        EbMs3SignalMessage receiptSignal,
        string expectedRefToMessageId,
        IReadOnlyList<EbMs3NonRepudiationReference> expectedReferences)
    {
        ArgumentNullException.ThrowIfNull(receiptSignal);
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedRefToMessageId);
        ArgumentNullException.ThrowIfNull(expectedReferences);

        if (receiptSignal.Receipt is not { References.Count: > 0 } receipt)
            throw As4Exception.Create(As4FailureKind.ReceiptMismatch, "AS4_RECEIPT_MISSING_NRR");

        if (!string.Equals(receiptSignal.MessageInfo.RefToMessageId, expectedRefToMessageId, StringComparison.Ordinal))
            throw As4Exception.Create(As4FailureKind.ReceiptMismatch, "AS4_RECEIPT_REF_ID_MISMATCH");

        if (receipt.References.Count != expectedReferences.Count)
            throw As4Exception.Create(As4FailureKind.ReceiptMismatch, "AS4_RECEIPT_REF_COUNT_MISMATCH");

        var actualByUri = new Dictionary<string, EbMs3NonRepudiationReference>(receipt.References.Count, StringComparer.Ordinal);
        for (int i = 0; i < receipt.References.Count; i++)
        {
            if (!actualByUri.TryAdd(receipt.References[i].Uri, receipt.References[i]))
                throw As4Exception.Create(As4FailureKind.ReceiptMismatch, "AS4_RECEIPT_DUPLICATE_URI");
        }

        for (int i = 0; i < expectedReferences.Count; i++)
        {
            EbMs3NonRepudiationReference exp = expectedReferences[i];
            if (!actualByUri.TryGetValue(exp.Uri, out EbMs3NonRepudiationReference? act))
                throw As4Exception.Create(As4FailureKind.ReceiptMismatch, "AS4_RECEIPT_MISSING_URI");

            if (!string.Equals(exp.DigestMethodAlgorithm, act.DigestMethodAlgorithm, StringComparison.Ordinal))
                throw As4Exception.Create(As4FailureKind.ReceiptMismatch, "AS4_RECEIPT_DIGEST_ALG_MISMATCH");

            byte[] expBytes;
            byte[] actBytes;
            try
            {
                if (!As4ReceiptSignatureHelper.HasCanonicalBase64Padding(exp.DigestValueBase64.AsSpan()) ||
                    !As4ReceiptSignatureHelper.HasCanonicalBase64Padding(act.DigestValueBase64.AsSpan()))
                {
                    throw As4Exception.Create(As4FailureKind.ReceiptMismatch, "AS4_RECEIPT_INVALID_DIGEST_BASE64");
                }
                expBytes = Convert.FromBase64String(exp.DigestValueBase64);
                actBytes = Convert.FromBase64String(act.DigestValueBase64);
            }
            catch (FormatException ex)
            {
                throw As4Exception.Create(As4FailureKind.ReceiptMismatch, "AS4_RECEIPT_INVALID_DIGEST_BASE64", ex);
            }

            if (expBytes.Length != actBytes.Length || !CryptographicOperations.FixedTimeEquals(expBytes, actBytes))
                throw As4Exception.Create(As4FailureKind.ReceiptMismatch, "AS4_RECEIPT_DIGEST_MISMATCH");
        }
    }
}
