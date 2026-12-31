using System.Buffers;
using CoreXml.Cryptography;

namespace CoreXml.Fuzzing.Targets;

internal static class C14nFuzzTarget
{
    private static readonly XmlSecurityLimits BoundedLimits = new()
    {
        MaxInputBytes = 65_536,
        MaxDecodedCharacters = 65_536,
        MaxDepth = 32,
        MaxAttributesPerElement = 32,
        MaxNamespaceBindings = 32,
        MaxExpandedCanonicalBytes = 262_144,
        MaxAggregateWorkUnits = 200_000,
    };

    public static void Run(FuzzInput input)
    {
        XmlCanonicalizationAlgorithm algorithm = (input.MutationSelector % 6) switch
        {
            0 => XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
            1 => XmlCanonicalizationAlgorithm.ExclusiveC14n10WithComments,
            2 => XmlCanonicalizationAlgorithm.InclusiveC14n10WithoutComments,
            3 => XmlCanonicalizationAlgorithm.InclusiveC14n10WithComments,
            4 => XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments,
            _ => XmlCanonicalizationAlgorithm.InclusiveC14n11WithComments,
        };

        bool isExclusive = algorithm is XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments
            or XmlCanonicalizationAlgorithm.ExclusiveC14n10WithComments;

        IReadOnlyList<string> prefixList = (isExclusive && input.UsePrefixList)
            ? (input.SecondarySelector & 0x01) == 0 ? ["a", "b", "#default"] : ["ns1", "soap"]
            : [];

        var options = new XmlCanonicalizationOptions
        {
            Algorithm = algorithm,
            InclusiveNamespacePrefixes = prefixList,
            Limits = BoundedLimits,
        };

        byte[]? c1 = null;
        bool spanOk = false;
        try
        {
            c1 = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(input.Payload, options);
            spanOk = true;
        }
        catch (Exception ex) when (IsExpectedCryptoException(ex))
        {
        }

        // Chunked ReadOnlySequence<byte> parity oracle
        byte[] payloadCopy = input.Payload.ToArray();
        ReadOnlySequence<byte> sequence = ChunkedSequenceHelper.BuildChunkedSequence(
            payloadCopy,
            input.EffectiveChunkSize,
            insertEmptySegments: (input.SecondarySelector & 0x02) != 0);

        byte[]? cSeq = null;
        bool seqOk = false;
        try
        {
            cSeq = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(sequence, options);
            seqOk = true;
        }
        catch (Exception ex) when (IsExpectedCryptoException(ex))
        {
        }

        if (spanOk != seqOk)
        {
            throw new FuzzOracleViolationException(
                $"Utf8Canonicalizer span vs ReadOnlySequence parity drift: algorithm={algorithm}, spanOk={spanOk}, seqOk={seqOk}, chunkSize={input.EffectiveChunkSize}.");
        }

        if (spanOk && c1 is not null && cSeq is not null && !c1.AsSpan().SequenceEqual(cSeq))
        {
            throw new FuzzOracleViolationException(
                $"Utf8Canonicalizer span vs ReadOnlySequence output mismatch: algorithm={algorithm}, spanLen={c1.Length}, seqLen={cSeq.Length}.");
        }

        // Idempotency oracle: C14N(C14N(x)) == C14N(x)
        if (spanOk && c1 is not null && c1.Length > 0 && c1.Length <= BoundedLimits.MaxInputBytes)
        {
            byte[] c2;
            try
            {
                c2 = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(c1, options);
            }
            catch (XmlSecurityException ex) when (ex.FailureKind == XmlSecurityFailureKind.LimitExceeded)
            {
                // Validly hit expanded-bytes or work-unit limit on second pass.
                return;
            }

            if (!c1.AsSpan().SequenceEqual(c2))
            {
                throw new FuzzOracleViolationException(
                    $"C14N idempotency violation for {algorithm} (prefixList='{string.Join(" ", prefixList)}'): len(c1)={c1.Length}, len(c2)={c2.Length}.");
            }

            // Digest computation sanity check
            byte[] d1 = Utf8Canonicalizer.ComputeDigest(c1, XmlDigestAlgorithm.Sha256, options);
            byte[] d2 = Utf8Canonicalizer.ComputeDigest(c2, XmlDigestAlgorithm.Sha256, options);
            if (!d1.AsSpan().SequenceEqual(d2))
                throw new FuzzOracleViolationException("C14N digest mismatch between identical canonical forms.");
        }
    }

    internal static bool IsExpectedCryptoException(Exception ex) =>
        ex is XmlSecurityException
            or XmlProcessingException
            or System.Xml.XmlException
            or FormatException
            or InvalidDataException
            or ArgumentException;
}
