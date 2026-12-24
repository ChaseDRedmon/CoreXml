using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace CoreXml.RelaxNg.Internal;

internal enum RelaxNgIncompleteWaitKind : byte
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

[StructLayout(LayoutKind.Auto)]
internal struct RelaxNgStreamingRetryState
{
    internal const int MinBackoffBytes = 4096;

    private long _retryAt;
    private long _scannedLength;
    private RelaxNgIncompleteWaitKind _waitKind;

    internal bool ShouldDefer(ReadOnlySpan<byte> unconsumed, bool isFinalBlock)
    {
        if (isFinalBlock || _waitKind == RelaxNgIncompleteWaitKind.None || unconsumed.Length >= _retryAt || unconsumed.Length <= _scannedLength)
            return false;

        if (RelaxNgStreamingRetryGuard.HasClosingDelimiter(unconsumed, (int)_scannedLength, _waitKind))
            return false;

        _scannedLength = unconsumed.Length;
        return true;
    }

    internal bool ShouldDefer(in ReadOnlySequence<byte> unconsumed, bool isFinalBlock)
    {
        if (isFinalBlock || _waitKind == RelaxNgIncompleteWaitKind.None || unconsumed.Length >= _retryAt || unconsumed.Length <= _scannedLength)
            return false;

        if (RelaxNgStreamingRetryGuard.HasClosingDelimiter(in unconsumed, _scannedLength, _waitKind))
            return false;

        _scannedLength = unconsumed.Length;
        return true;
    }

    internal void UpdateAfterPass(ReadOnlySpan<byte> remainingUnconsumed, bool madeProgress, bool isFinalBlock, long maxLimit)
    {
        if (madeProgress || isFinalBlock || remainingUnconsumed.Length < MinBackoffBytes)
        {
            this = default;
            return;
        }

        _waitKind = RelaxNgStreamingRetryGuard.ClassifyIncompleteToken(remainingUnconsumed);
        _scannedLength = remainingUnconsumed.Length;
        long doubled = (long)remainingUnconsumed.Length * 2L;
        _retryAt = Math.Min(Math.Max(MinBackoffBytes, maxLimit), doubled);
    }

    internal void UpdateAfterPass(in ReadOnlySequence<byte> remainingUnconsumed, bool madeProgress, bool isFinalBlock, long maxLimit)
    {
        if (madeProgress || isFinalBlock || remainingUnconsumed.Length < MinBackoffBytes)
        {
            this = default;
            return;
        }

        _waitKind = remainingUnconsumed.IsSingleSegment
            ? RelaxNgStreamingRetryGuard.ClassifyIncompleteToken(remainingUnconsumed.FirstSpan)
            : RelaxNgStreamingRetryGuard.ClassifyIncompleteToken(in remainingUnconsumed);
        _scannedLength = remainingUnconsumed.Length;
        long doubled = remainingUnconsumed.Length > long.MaxValue / 2 ? long.MaxValue : remainingUnconsumed.Length * 2L;
        _retryAt = Math.Min(Math.Max(MinBackoffBytes, maxLimit), doubled);
    }
}

internal static class RelaxNgStreamingRetryGuard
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

    internal static RelaxNgIncompleteWaitKind ClassifyIncompleteToken(ReadOnlySpan<byte> unconsumed)
    {
        if (unconsumed.IsEmpty)
            return RelaxNgIncompleteWaitKind.None;

        if (unconsumed[0] == (byte)'<')
        {
            if (unconsumed.StartsWith("<!--"u8))
                return RelaxNgIncompleteWaitKind.CommentDoubleDash;
            if (unconsumed.StartsWith("<![CDATA["u8))
                return RelaxNgIncompleteWaitKind.CdataClose;
            if (unconsumed.StartsWith("<?"u8))
                return RelaxNgIncompleteWaitKind.PiClose;
            return RelaxNgIncompleteWaitKind.GreaterThan;
        }

        int i = 0;
        SkipXmlSpaceAndXml11Space(unconsumed, ref i);
        if (i >= unconsumed.Length)
            return RelaxNgIncompleteWaitKind.QuoteOrGreaterThan;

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
                    return RelaxNgIncompleteWaitKind.DoubleQuote;
                if (unconsumed[i] == (byte)'\'')
                    return RelaxNgIncompleteWaitKind.SingleQuote;
            }
        }

        return RelaxNgIncompleteWaitKind.QuoteOrGreaterThan;
    }

    internal static RelaxNgIncompleteWaitKind ClassifyIncompleteToken(in ReadOnlySequence<byte> unconsumed)
    {
        var reader = new SequenceReader<byte>(unconsumed);
        if (!reader.TryPeek(out byte first))
            return RelaxNgIncompleteWaitKind.None;

        if (first == (byte)'<')
        {
            if (reader.IsNext("<!--"u8))
                return RelaxNgIncompleteWaitKind.CommentDoubleDash;
            if (reader.IsNext("<![CDATA["u8))
                return RelaxNgIncompleteWaitKind.CdataClose;
            if (reader.IsNext("<?"u8))
                return RelaxNgIncompleteWaitKind.PiClose;
            return RelaxNgIncompleteWaitKind.GreaterThan;
        }

        SkipXmlSpaceAndXml11Space(ref reader);
        if (reader.End)
            return RelaxNgIncompleteWaitKind.QuoteOrGreaterThan;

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
                    return RelaxNgIncompleteWaitKind.DoubleQuote;
                if (quote == (byte)'\'')
                    return RelaxNgIncompleteWaitKind.SingleQuote;
            }
        }

        return RelaxNgIncompleteWaitKind.QuoteOrGreaterThan;
    }

    internal static bool HasClosingDelimiter(ReadOnlySpan<byte> unconsumed, int previousLength, RelaxNgIncompleteWaitKind kind)
    {
        return kind switch
        {
            RelaxNgIncompleteWaitKind.CommentDoubleDash => unconsumed[Math.Max(0, previousLength - 2)..].IndexOf("--"u8) >= 0,
            RelaxNgIncompleteWaitKind.CdataClose => unconsumed[Math.Max(0, previousLength - 2)..].IndexOf("]]>"u8) >= 0,
            RelaxNgIncompleteWaitKind.PiClose => unconsumed[Math.Max(0, previousLength - 1)..].IndexOf("?>"u8) >= 0,
            RelaxNgIncompleteWaitKind.DoubleQuote => unconsumed[previousLength..].IndexOf((byte)'"') >= 0,
            RelaxNgIncompleteWaitKind.SingleQuote => unconsumed[previousLength..].IndexOf((byte)'\'') >= 0,
            RelaxNgIncompleteWaitKind.GreaterThan => unconsumed[previousLength..].IndexOf((byte)'>') >= 0,
            _ => unconsumed[previousLength..].IndexOfAny((byte)'"', (byte)'\'', (byte)'>') >= 0,
        };
    }

    internal static bool HasClosingDelimiter(in ReadOnlySequence<byte> unconsumed, long previousLength, RelaxNgIncompleteWaitKind kind)
    {
        if (unconsumed.IsSingleSegment)
            return HasClosingDelimiter(unconsumed.FirstSpan, (int)previousLength, kind);

        return kind switch
        {
            RelaxNgIncompleteWaitKind.CommentDoubleDash => SequenceContainsTwoBytes(unconsumed.Slice(Math.Max(0L, previousLength - 2L)), (byte)'-', (byte)'-', "--"u8),
            RelaxNgIncompleteWaitKind.CdataClose => SequenceContainsCdataEnd(unconsumed.Slice(Math.Max(0L, previousLength - 2L))),
            RelaxNgIncompleteWaitKind.PiClose => SequenceContainsTwoBytes(unconsumed.Slice(Math.Max(0L, previousLength - 1L)), (byte)'?', (byte)'>', "?>"u8),
            RelaxNgIncompleteWaitKind.DoubleQuote => unconsumed.Slice(previousLength).PositionOf((byte)'"') is not null,
            RelaxNgIncompleteWaitKind.SingleQuote => unconsumed.Slice(previousLength).PositionOf((byte)'\'') is not null,
            RelaxNgIncompleteWaitKind.GreaterThan => unconsumed.Slice(previousLength).PositionOf((byte)'>') is not null,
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
