using System.Buffers;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace CoreXml.Internal;

internal enum XmlIncompleteWaitKind : byte
{
    None = 0,
    CommentDoubleDash = 1,
    CdataClose = 2,
    PiClose = 3,
    DoubleQuote = 4,
    SingleQuote = 5,
    GreaterThan = 6,
    QuoteOrGreaterThan = 7,
}

/// <summary>
/// Tracks exponential-backoff retry state for incomplete multi-byte XML tokens across streaming chunks.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
[StructLayout(LayoutKind.Auto)]
public struct XmlStreamingRetryState
{
    internal const int MinBackoffBytes = 4096;

    private long _retryAt;
    private long _scannedLength;
    private XmlIncompleteWaitKind _waitKind;

    /// <summary>Resets all retry backoff state.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Reset() => this = default;

    /// <summary>Returns <see langword="true"/> when re-scanning <paramref name="unconsumed"/> should be deferred until more bytes arrive.</summary>
    public bool ShouldDefer(ReadOnlySpan<byte> unconsumed, bool isFinalBlock)
    {
        if (isFinalBlock || _waitKind == XmlIncompleteWaitKind.None || unconsumed.Length >= _retryAt || unconsumed.Length <= _scannedLength)
            return false;

        if (XmlStreamingRetryGuard.HasClosingDelimiter(unconsumed, (int)_scannedLength, _waitKind))
            return false;

        _scannedLength = unconsumed.Length;
        return true;
    }

    /// <summary>Returns <see langword="true"/> when re-scanning <paramref name="unconsumed"/> should be deferred until more bytes arrive.</summary>
    public bool ShouldDefer(in ReadOnlySequence<byte> unconsumed, bool isFinalBlock)
    {
        if (isFinalBlock || _waitKind == XmlIncompleteWaitKind.None || unconsumed.Length >= _retryAt || unconsumed.Length <= _scannedLength)
            return false;

        if (XmlStreamingRetryGuard.HasClosingDelimiter(in unconsumed, _scannedLength, _waitKind))
            return false;

        _scannedLength = unconsumed.Length;
        return true;
    }

    /// <summary>Updates backoff state after a streaming parse pass over a contiguous buffer.</summary>
    public void UpdateAfterPass(ReadOnlySpan<byte> remainingUnconsumed, bool madeProgress, bool isFinalBlock, long maxLimit = long.MaxValue)
    {
        if (madeProgress || isFinalBlock || remainingUnconsumed.Length < MinBackoffBytes)
        {
            this = default;
            return;
        }

        _waitKind = XmlStreamingRetryGuard.ClassifyIncompleteToken(remainingUnconsumed);
        _scannedLength = remainingUnconsumed.Length;
        long doubled = (long)remainingUnconsumed.Length * 2L;
        _retryAt = Math.Min(Math.Max(MinBackoffBytes, maxLimit), doubled);
    }

    /// <summary>Updates backoff state after a streaming parse pass over a segmented sequence.</summary>
    public void UpdateAfterPass(in ReadOnlySequence<byte> remainingUnconsumed, bool madeProgress, bool isFinalBlock, long maxLimit = long.MaxValue)
    {
        if (madeProgress || isFinalBlock || remainingUnconsumed.Length < MinBackoffBytes)
        {
            this = default;
            return;
        }

        _waitKind = remainingUnconsumed.IsSingleSegment
            ? XmlStreamingRetryGuard.ClassifyIncompleteToken(remainingUnconsumed.FirstSpan)
            : XmlStreamingRetryGuard.ClassifyIncompleteToken(in remainingUnconsumed);
        _scannedLength = remainingUnconsumed.Length;
        long doubled = remainingUnconsumed.Length > long.MaxValue / 2 ? long.MaxValue : remainingUnconsumed.Length * 2L;
        _retryAt = Math.Min(Math.Max(MinBackoffBytes, maxLimit), doubled);
    }
}

internal static class XmlStreamingRetryGuard
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SkipXmlSpaceAndXml11Space(ReadOnlySpan<byte> span, ref int i)
    {
        while (i < span.Length)
        {
            byte b = span[i];
            if (b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            {
                i++;
                continue;
            }
            if (b == 0xC2 && i + 1 < span.Length && span[i + 1] == 0x85)
            {
                i += 2;
                continue;
            }
            if (b == 0xE2 && i + 2 < span.Length && span[i + 1] == 0x80 && span[i + 2] == 0xA8)
            {
                i += 3;
                continue;
            }
            break;
        }
    }

    private static void SkipXmlSpaceAndXml11Space(ref SequenceReader<byte> reader)
    {
        while (true)
        {
            reader.AdvancePastAny(" \t\r\n"u8);
            if (reader.IsNext("\u0085"u8, advancePast: true))
                continue;
            if (reader.IsNext("\u2028"u8, advancePast: true))
                continue;
            break;
        }
    }

    internal static XmlIncompleteWaitKind ClassifyIncompleteToken(ReadOnlySpan<byte> unconsumed)
    {
        if (unconsumed.IsEmpty)
            return XmlIncompleteWaitKind.None;

        if (unconsumed[0] == (byte)'<')
        {
            if (unconsumed.StartsWith("<!--"u8))
                return XmlIncompleteWaitKind.CommentDoubleDash;
            if (unconsumed.StartsWith("<![CDATA["u8))
                return XmlIncompleteWaitKind.CdataClose;
            if (unconsumed.StartsWith("<?"u8))
                return XmlIncompleteWaitKind.PiClose;
            return XmlIncompleteWaitKind.GreaterThan;
        }

        // InStartTag phase: skip optional XML 1.0/1.1 whitespace, attribute name, optional whitespace, '=', optional whitespace, then inspect quote.
        int i = 0;
        SkipXmlSpaceAndXml11Space(unconsumed, ref i);
        if (i >= unconsumed.Length)
            return XmlIncompleteWaitKind.QuoteOrGreaterThan;

        while (i < unconsumed.Length)
        {
            byte b = unconsumed[i];
            if (b is (byte)'=' or (byte)'"' or (byte)'\'' or (byte)'>' or (byte)'/' or (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
                break;
            if (b == 0xC2 && i + 1 < unconsumed.Length && unconsumed[i + 1] == 0x85)
                break;
            if (b == 0xE2 && i + 2 < unconsumed.Length && unconsumed[i + 1] == 0x80 && unconsumed[i + 2] == 0xA8)
                break;
            i++;
        }

        SkipXmlSpaceAndXml11Space(unconsumed, ref i);
        if (i < unconsumed.Length && unconsumed[i] == (byte)'=')
        {
            i++;
            SkipXmlSpaceAndXml11Space(unconsumed, ref i);
            if (i < unconsumed.Length)
            {
                if (unconsumed[i] == (byte)'"')
                    return XmlIncompleteWaitKind.DoubleQuote;
                if (unconsumed[i] == (byte)'\'')
                    return XmlIncompleteWaitKind.SingleQuote;
            }
        }

        return XmlIncompleteWaitKind.QuoteOrGreaterThan;
    }

    internal static XmlIncompleteWaitKind ClassifyIncompleteToken(in ReadOnlySequence<byte> unconsumed)
    {
        var reader = new SequenceReader<byte>(unconsumed);
        if (!reader.TryPeek(out byte first))
            return XmlIncompleteWaitKind.None;

        if (first == (byte)'<')
        {
            if (reader.IsNext("<!--"u8))
                return XmlIncompleteWaitKind.CommentDoubleDash;
            if (reader.IsNext("<![CDATA["u8))
                return XmlIncompleteWaitKind.CdataClose;
            if (reader.IsNext("<?"u8))
                return XmlIncompleteWaitKind.PiClose;
            return XmlIncompleteWaitKind.GreaterThan;
        }

        SkipXmlSpaceAndXml11Space(ref reader);
        if (reader.End)
            return XmlIncompleteWaitKind.QuoteOrGreaterThan;

        while (reader.TryPeek(out byte b))
        {
            if (b is (byte)'=' or (byte)'"' or (byte)'\'' or (byte)'>' or (byte)'/' or (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
                break;
            if (b == 0xC2 && reader.IsNext("\u0085"u8))
                break;
            if (b == 0xE2 && reader.IsNext("\u2028"u8))
                break;
            reader.Advance(1);
        }

        SkipXmlSpaceAndXml11Space(ref reader);
        if (reader.TryPeek(out byte eq) && eq == (byte)'=')
        {
            reader.Advance(1);
            SkipXmlSpaceAndXml11Space(ref reader);
            if (reader.TryPeek(out byte quote))
            {
                if (quote == (byte)'"')
                    return XmlIncompleteWaitKind.DoubleQuote;
                if (quote == (byte)'\'')
                    return XmlIncompleteWaitKind.SingleQuote;
            }
        }

        return XmlIncompleteWaitKind.QuoteOrGreaterThan;
    }

    internal static bool HasClosingDelimiter(ReadOnlySpan<byte> unconsumed, int previousLength, XmlIncompleteWaitKind kind)
    {
        return kind switch
        {
            XmlIncompleteWaitKind.CommentDoubleDash => unconsumed[Math.Max(0, previousLength - 2)..].IndexOf("--"u8) >= 0,
            XmlIncompleteWaitKind.CdataClose => unconsumed[Math.Max(0, previousLength - 2)..].IndexOf("]]>"u8) >= 0,
            XmlIncompleteWaitKind.PiClose => unconsumed[Math.Max(0, previousLength - 1)..].IndexOf("?>"u8) >= 0,
            XmlIncompleteWaitKind.DoubleQuote => unconsumed[previousLength..].IndexOf((byte)'"') >= 0,
            XmlIncompleteWaitKind.SingleQuote => unconsumed[previousLength..].IndexOf((byte)'\'') >= 0,
            XmlIncompleteWaitKind.GreaterThan => unconsumed[previousLength..].IndexOf((byte)'>') >= 0,
            _ => unconsumed[previousLength..].IndexOfAny((byte)'"', (byte)'\'', (byte)'>') >= 0,
        };
    }

    internal static bool HasClosingDelimiter(in ReadOnlySequence<byte> unconsumed, long previousLength, XmlIncompleteWaitKind kind)
    {
        if (unconsumed.IsSingleSegment)
            return HasClosingDelimiter(unconsumed.FirstSpan, (int)previousLength, kind);

        return kind switch
        {
            XmlIncompleteWaitKind.CommentDoubleDash => SequenceContainsTwoBytes(unconsumed.Slice(Math.Max(0L, previousLength - 2L)), (byte)'-', (byte)'-', "--"u8),
            XmlIncompleteWaitKind.CdataClose => SequenceContainsCdataEnd(unconsumed.Slice(Math.Max(0L, previousLength - 2L))),
            XmlIncompleteWaitKind.PiClose => SequenceContainsTwoBytes(unconsumed.Slice(Math.Max(0L, previousLength - 1L)), (byte)'?', (byte)'>', "?>"u8),
            XmlIncompleteWaitKind.DoubleQuote => unconsumed.Slice(previousLength).PositionOf((byte)'"') is not null,
            XmlIncompleteWaitKind.SingleQuote => unconsumed.Slice(previousLength).PositionOf((byte)'\'') is not null,
            XmlIncompleteWaitKind.GreaterThan => unconsumed.Slice(previousLength).PositionOf((byte)'>') is not null,
            _ => SequenceContainsQuoteOrGreaterThan(unconsumed.Slice(previousLength)),
        };
    }

    private static bool SequenceContainsTwoBytes(ReadOnlySequence<byte> slice, byte b0, byte b1, ReadOnlySpan<byte> pattern)
    {
        bool prevWasB0 = false;
        foreach (ReadOnlyMemory<byte> seg in slice)
        {
            ReadOnlySpan<byte> span = seg.Span;
            if (span.IsEmpty)
                continue;
            if (prevWasB0 && span[0] == b1)
                return true;
            if (span.IndexOf(pattern) >= 0)
                return true;
            prevWasB0 = span[^1] == b0;
        }
        return false;
    }

    private static bool SequenceContainsCdataEnd(ReadOnlySequence<byte> slice)
    {
        int trailingBrackets = 0;
        foreach (ReadOnlyMemory<byte> seg in slice)
        {
            ReadOnlySpan<byte> span = seg.Span;
            if (span.IsEmpty)
                continue;
            if (trailingBrackets >= 2 && span[0] == (byte)'>')
                return true;
            if (trailingBrackets >= 1 && span.Length >= 2 && span[0] == (byte)']' && span[1] == (byte)'>')
                return true;
            if (span.IndexOf("]]>"u8) >= 0)
                return true;

            if (span.Length >= 2 && span[^2] == (byte)']' && span[^1] == (byte)']')
                trailingBrackets = 2;
            else if (span[^1] == (byte)']')
                trailingBrackets = (trailingBrackets >= 1 && span.Length == 1) ? 2 : 1;
            else
                trailingBrackets = 0;
        }
        return false;
    }

    private static bool SequenceContainsQuoteOrGreaterThan(ReadOnlySequence<byte> slice)
    {
        foreach (ReadOnlyMemory<byte> seg in slice)
        {
            if (seg.Span.IndexOfAny((byte)'"', (byte)'\'', (byte)'>') >= 0)
                return true;
        }
        return false;
    }
}
