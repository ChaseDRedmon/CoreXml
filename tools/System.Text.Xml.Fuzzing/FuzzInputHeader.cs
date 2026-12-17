using System.Diagnostics.CodeAnalysis;

namespace System.Text.Xml.Fuzzing;

/// <summary>
/// Thrown when a fuzzing oracle detects a security invariant violation, quota breach,
/// canonicalization non-idempotency, or chunking/conformance parity drift.
/// Never swallowed by fuzz target exception filters.
/// </summary>
public sealed class FuzzOracleViolationException : Exception
{
    public FuzzOracleViolationException(string message) : base(message) { }

    public FuzzOracleViolationException(string message, Exception innerException) : base(message, innerException) { }
}

/// <summary>
/// Deterministic 4-byte control header framing every fuzz input:
/// <list type="bullet">
///   <item><c>input[0]</c>: <see cref="Flags"/> (mode/feature bits)</item>
///   <item><c>input[1]</c>: <see cref="ChunkHint"/> (clamped to &gt;= 1)</item>
///   <item><c>input[2]</c>: <see cref="MutationSelector"/></item>
///   <item><c>input[3]</c>: <see cref="SecondarySelector"/></item>
///   <item><c>input[4..]</c>: <see cref="Payload"/> slice</item>
/// </list>
/// </summary>
public readonly ref struct FuzzInput
{
    public const int HeaderLength = 4;
    public const int MaxPayloadBytes = 65_536;

    public byte Flags { get; }
    public int ChunkHint { get; }
    public byte MutationSelector { get; }
    public byte SecondarySelector { get; }
    public ReadOnlySpan<byte> Payload { get; }

    public bool AllowDtd => (Flags & 0x01) != 0;
    public bool SingleByteChunking => (Flags & 0x02) != 0;
    public bool UseXml11 => (Flags & 0x04) != 0;
    public bool UseXml10Fourth => (Flags & 0x08) != 0 && !UseXml11;
    public bool UsePrefixList => (Flags & 0x10) != 0;
    public bool UseFramedSequence => (Flags & 0x20) != 0;
    public int EffectiveChunkSize => SingleByteChunking ? 1 : ChunkHint;

    private FuzzInput(byte flags, int chunkHint, byte mutationSelector, byte secondarySelector, ReadOnlySpan<byte> payload)
    {
        Flags = flags;
        ChunkHint = chunkHint;
        MutationSelector = mutationSelector;
        SecondarySelector = secondarySelector;
        Payload = payload;
    }

    public static bool TryParse(ReadOnlySpan<byte> raw, out FuzzInput parsed)
    {
        if (raw.Length < HeaderLength)
        {
            parsed = default;
            return false;
        }

        ReadOnlySpan<byte> payload = raw.Slice(HeaderLength);
        if (payload.Length > MaxPayloadBytes)
            payload = payload.Slice(0, MaxPayloadBytes);

        int chunkHint = raw[1] == 0 ? 1 : raw[1];
        parsed = new FuzzInput(raw[0], chunkHint, raw[2], raw[3], payload);
        return true;
    }

    public static byte[] Frame(byte flags, byte chunkHint, byte mutationSelector, byte secondarySelector, ReadOnlySpan<byte> payload)
    {
        byte[] result = new byte[HeaderLength + payload.Length];
        result[0] = flags;
        result[1] = chunkHint == 0 ? (byte)1 : chunkHint;
        result[2] = mutationSelector;
        result[3] = secondarySelector;
        payload.CopyTo(result.AsSpan(HeaderLength));
        return result;
    }
}
