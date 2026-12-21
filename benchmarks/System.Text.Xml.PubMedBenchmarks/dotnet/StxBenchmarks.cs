using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Xml;

namespace PubMedBench;

internal static class StxBenchmarks
{
    private const int StackUnescapeLimit = 8192;

    private static readonly Utf8XmlReaderOptions s_fragmentOptions = new()
    {
        FragmentMode = true,
    };

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static ScanResult Scan(ReadOnlySpan<byte> buffer, out bool doctypePrologSkipped)
    {
        ReadOnlySpan<byte> doc = PrologSlicer.SlicePastExternalDoctypeProlog(buffer, out doctypePrologSkipped);
        var reader = new Utf8XmlReader(doc, isFinalBlock: true);

        long elementCount = 0;
        long attributeCount = 0;
        long textNodeCount = 0;
        long totalTextBytes = 0;
        long nonWsTextNodeCount = 0;
        long nonWsTextBytes = 0;

        while (reader.Read())
        {
            switch (reader.TokenType)
            {
                case XmlTokenType.StartElement:
                    elementCount++;
                    break;
                case XmlTokenType.Attribute:
                    attributeCount++;
                    break;
                case XmlTokenType.Text:
                case XmlTokenType.CData:
                {
                    ReadOnlySpan<byte> value = reader.ValueSpan;
                    textNodeCount++;
                    totalTextBytes += value.Length;
                    if (!BenchmarkMetrics.IsAllXmlWhitespace(value))
                    {
                        nonWsTextNodeCount++;
                        nonWsTextBytes += value.Length;
                    }

                    break;
                }
                default:
                    break;
            }
        }

        return new ScanResult(
            elementCount,
            attributeCount,
            textNodeCount,
            totalTextBytes,
            nonWsTextNodeCount,
            nonWsTextBytes);
    }

    /// <summary>
    /// Untimed verification-only helper computing exact decoded UTF-8 text byte count inside the root
    /// element so <c>--verify</c> proves decoded byte parity against entity-decoding parsers.
    /// </summary>
    public static long ComputeDecodedTextBytes(ReadOnlySpan<byte> buffer)
    {
        ReadOnlySpan<byte> doc = PrologSlicer.SlicePastExternalDoctypeProlog(buffer, out _);
        var reader = new Utf8XmlReader(doc, isFinalBlock: true);
        Span<byte> stackBuf = stackalloc byte[StackUnescapeLimit];
        long decodedBytes = 0;

        while (reader.Read())
        {
            XmlTokenType token = reader.TokenType;
            if (token != XmlTokenType.Text && token != XmlTokenType.CData)
            {
                continue;
            }

            ReadOnlySpan<byte> raw = reader.ValueSpan;
            if (!reader.ValueIsEscaped)
            {
                decodedBytes += raw.Length;
            }
            else if (raw.Length <= stackBuf.Length)
            {
                if (!reader.TryCopyValueTo(stackBuf, out int written))
                {
                    throw new InvalidOperationException("Failed to unescape XML token into stack buffer.");
                }

                decodedBytes += written;
            }
            else
            {
                byte[] rented = ArrayPool<byte>.Shared.Rent(raw.Length);
                try
                {
                    if (!reader.TryCopyValueTo(rented, out int written))
                    {
                        throw new InvalidOperationException("Failed to unescape XML token into pooled buffer.");
                    }

                    decodedBytes += written;
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(rented);
                }
            }
        }

        return decodedBytes;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static Q1Result RunQ1(ReadOnlySpan<byte> buffer, out bool doctypePrologSkipped)
    {
        ReadOnlySpan<byte> doc = PrologSlicer.SlicePastExternalDoctypeProlog(buffer, out doctypePrologSkipped);
        var reader = new Utf8XmlReader(doc, isFinalBlock: true);
        long count = 0;

        while (reader.Read())
        {
            if (reader.TokenType == XmlTokenType.StartElement &&
                reader.NameSpan.SequenceEqual("MeshHeading"u8))
            {
                count++;
            }
        }

        return new Q1Result(count);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static Q2Result RunQ2(ReadOnlySpan<byte> buffer, out bool doctypePrologSkipped)
    {
        ReadOnlySpan<byte> doc = PrologSlicer.SlicePastExternalDoctypeProlog(buffer, out doctypePrologSkipped);
        var reader = new Utf8XmlReader(doc, isFinalBlock: true);
        long count = 0;
        bool inDescriptorName = false;

        while (reader.Read())
        {
            XmlTokenType token = reader.TokenType;
            if (token == XmlTokenType.StartElement)
            {
                inDescriptorName = reader.NameSpan.SequenceEqual("DescriptorName"u8);
            }
            else if (inDescriptorName &&
                     token == XmlTokenType.Attribute &&
                     reader.NameSpan.SequenceEqual("MajorTopicYN"u8) &&
                     reader.ValueTextEquals("Y"u8))
            {
                count++;
            }
        }

        return new Q2Result(count);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static Q3Result RunQ3(ReadOnlySpan<byte> buffer, out bool doctypePrologSkipped)
    {
        ReadOnlySpan<byte> doc = PrologSlicer.SlicePastExternalDoctypeProlog(buffer, out doctypePrologSkipped);
        var reader = new Utf8XmlReader(doc, isFinalBlock: true);

        long abstractCount = 0;
        long textBytes = 0;
        ulong hash = Fnv1a64.OffsetBasis;
        int abstractDepth = 0;

        while (reader.Read())
        {
            XmlTokenType token = reader.TokenType;
            if (token == XmlTokenType.StartElement)
            {
                if (reader.NameSpan.SequenceEqual("AbstractText"u8))
                {
                    abstractCount++;
                    abstractDepth++;
                }
            }
            else if (token == XmlTokenType.EndElement)
            {
                if (abstractDepth > 0 && reader.NameSpan.SequenceEqual("AbstractText"u8))
                {
                    abstractDepth--;
                }
            }
            else if (abstractDepth > 0 && (token == XmlTokenType.Text || token == XmlTokenType.CData))
            {
                ReadOnlySpan<byte> raw = reader.ValueSpan;
                if (!reader.ValueIsEscaped)
                {
                    textBytes += raw.Length;
                    hash = Fnv1a64.Update(hash, raw);
                }
                else
                {
                    hash = HashUnescapedToken(ref reader, raw.Length, hash, ref textBytes);
                }
            }
        }

        return new Q3Result(abstractCount, textBytes, hash);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ulong HashUnescapedToken(ref Utf8XmlReader reader, int rawLength, ulong hash, ref long textBytes)
    {
        if (rawLength <= StackUnescapeLimit)
        {
            Span<byte> scratch = stackalloc byte[StackUnescapeLimit];
            if (!reader.TryCopyValueTo(scratch, out int written))
            {
                throw new InvalidOperationException("Failed to unescape XML token into stack buffer.");
            }

            textBytes += written;
            return Fnv1a64.Update(hash, scratch[..written]);
        }

        byte[] rented = ArrayPool<byte>.Shared.Rent(rawLength);
        try
        {
            if (!reader.TryCopyValueTo(rented, out int written))
            {
                throw new InvalidOperationException("Failed to unescape XML token into pooled buffer.");
            }

            textBytes += written;
            return Fnv1a64.Update(hash, rented.AsSpan(0, written));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal static ScanResult ScanFragmentChunk(ReadOnlySpan<byte> chunk)
    {
        var reader = new Utf8XmlReader(chunk, isFinalBlock: true, new Utf8XmlReaderState(s_fragmentOptions));

        long elementCount = 0;
        long attributeCount = 0;
        long textNodeCount = 0;
        long totalTextBytes = 0;
        long nonWsTextNodeCount = 0;
        long nonWsTextBytes = 0;

        while (reader.Read())
        {
            switch (reader.TokenType)
            {
                case XmlTokenType.StartElement:
                    elementCount++;
                    break;
                case XmlTokenType.Attribute:
                    attributeCount++;
                    break;
                case XmlTokenType.Text:
                case XmlTokenType.CData:
                {
                    ReadOnlySpan<byte> value = reader.ValueSpan;
                    textNodeCount++;
                    totalTextBytes += value.Length;
                    if (!BenchmarkMetrics.IsAllXmlWhitespace(value))
                    {
                        nonWsTextNodeCount++;
                        nonWsTextBytes += value.Length;
                    }

                    break;
                }
                default:
                    break;
            }
        }

        return new ScanResult(
            elementCount,
            attributeCount,
            textNodeCount,
            totalTextBytes,
            nonWsTextNodeCount,
            nonWsTextBytes);
    }

    internal sealed class ParallelScanRunner
    {
        private readonly int _threads;
        private readonly ParallelOptions _parallelOptions;
        private readonly int[] _chunkStarts;
        private readonly int[] _chunkLengths;
        private readonly PaddedScanResult[] _chunkResults;
        private readonly Action<int> _chunkWork;
        private byte[] _activeBuffer = [];

        public ParallelScanRunner(int threads)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(threads, 1);
            _threads = threads;
            _parallelOptions = new ParallelOptions { MaxDegreeOfParallelism = threads };
            _chunkStarts = new int[threads];
            _chunkLengths = new int[threads];
            _chunkResults = new PaddedScanResult[threads];
            _chunkWork = ExecuteChunk;

            if (threads > 1)
            {
                ThreadPool.GetMinThreads(out int minWorker, out int minIo);
                if (minWorker < threads)
                {
                    ThreadPool.SetMinThreads(threads, minIo);
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public ScanResult Run(byte[] buffer, out bool doctypePrologSkipped)
        {
            if (_threads == 1)
            {
                return Scan(buffer, out doctypePrologSkipped);
            }

            ReadOnlySpan<byte> fullSpan = buffer;
            ReadOnlySpan<byte> doc = PrologSlicer.SlicePastExternalDoctypeProlog(fullSpan, out doctypePrologSkipped);
            int docBaseOffset = buffer.Length - doc.Length;

            if (!TryExtractRootWrapper(
                doc,
                out int rootNameStart,
                out int rootNameLength,
                out long rootAttributes,
                out int innerStart,
                out int innerEnd,
                out bool isEmptyRoot))
            {
                return Scan(buffer, out doctypePrologSkipped);
            }

            if (isEmptyRoot)
            {
                return new ScanResult(1, rootAttributes, 0, 0, 0, 0);
            }

            ReadOnlySpan<byte> rootName = doc.Slice(rootNameStart, rootNameLength);
            ReadOnlySpan<byte> inner = doc[innerStart..innerEnd];
            int innerAbsoluteStart = docBaseOffset + innerStart;

            int chunkCount = ComputeChunks(inner, rootName, innerAbsoluteStart);
            if (chunkCount <= 1)
            {
                ScanResult single = ScanFragmentChunk(inner);
                return new ScanResult(
                    single.ElementCount + 1,
                    single.AttributeCount + rootAttributes,
                    single.TextNodeCount,
                    single.TotalTextBytes,
                    single.NonWsTextNodeCount,
                    single.NonWsTextBytes);
            }

            _activeBuffer = buffer;
            Parallel.For(0, chunkCount, _parallelOptions, _chunkWork);

            long elements = 1;
            long attributes = rootAttributes;
            long textNodes = 0;
            long totalTextBytes = 0;
            long nonWsTextNodes = 0;
            long nonWsTextBytes = 0;

            for (int i = 0; i < chunkCount; i++)
            {
                ScanResult r = _chunkResults[i].Value;
                elements += r.ElementCount;
                attributes += r.AttributeCount;
                textNodes += r.TextNodeCount;
                totalTextBytes += r.TotalTextBytes;
                nonWsTextNodes += r.NonWsTextNodeCount;
                nonWsTextBytes += r.NonWsTextBytes;
            }

            return new ScanResult(
                elements,
                attributes,
                textNodes,
                totalTextBytes,
                nonWsTextNodes,
                nonWsTextBytes);
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        private void ExecuteChunk(int chunkIndex)
        {
            ReadOnlySpan<byte> slice = _activeBuffer.AsSpan(_chunkStarts[chunkIndex], _chunkLengths[chunkIndex]);
            _chunkResults[chunkIndex].Value = ScanFragmentChunk(slice);
        }

        private int ComputeChunks(ReadOnlySpan<byte> inner, ReadOnlySpan<byte> rootName, int innerAbsoluteStart)
        {
            if (inner.IsEmpty)
            {
                _chunkStarts[0] = innerAbsoluteStart;
                _chunkLengths[0] = 0;
                return 1;
            }

            bool isAttrHeavy = rootName.SequenceEqual("AttrHeavyDataset"u8);
            ReadOnlySpan<byte> openMarker = isAttrHeavy ? "<Record"u8 : "<PubmedArticle"u8;

            int prevSplit = 0;
            int chunkCount = 0;

            for (int i = 1; i < _threads; i++)
            {
                int target = (int)((long)inner.Length * i / _threads);
                int searchFrom = Math.Max(target, prevSplit + 1);
                if (searchFrom >= inner.Length)
                {
                    break;
                }

                int split = FindNextTopLevelBoundary(inner, searchFrom, openMarker, isAttrHeavy);
                if (split < 0 || split <= prevSplit)
                {
                    break;
                }

                _chunkStarts[chunkCount] = innerAbsoluteStart + prevSplit;
                _chunkLengths[chunkCount] = split - prevSplit;
                chunkCount++;
                prevSplit = split;
            }

            _chunkStarts[chunkCount] = innerAbsoluteStart + prevSplit;
            _chunkLengths[chunkCount] = inner.Length - prevSplit;
            chunkCount++;
            return chunkCount;
        }

        private static int FindNextTopLevelBoundary(
            ReadOnlySpan<byte> inner,
            int searchFrom,
            ReadOnlySpan<byte> openMarker,
            bool isAttrHeavy)
        {
            int pos = searchFrom;
            while (pos < inner.Length)
            {
                int rel = inner[pos..].IndexOf(openMarker);
                if (rel < 0)
                {
                    return -1;
                }

                int candidate = pos + rel;
                int afterMarker = candidate + openMarker.Length;
                if (afterMarker < inner.Length && IsTagNameTerminator(inner[afterMarker]))
                {
                    if (IsPrecededByClosedTopLevelItem(inner, candidate, isAttrHeavy))
                    {
                        return candidate;
                    }
                }

                pos = candidate + openMarker.Length;
            }

            return -1;
        }

        private static bool IsPrecededByClosedTopLevelItem(
            ReadOnlySpan<byte> inner,
            int candidate,
            bool isAttrHeavy)
        {
            int back = candidate - 1;
            while (back >= 0 && IsXmlSpace(inner[back]))
            {
                back--;
            }

            if (back < 0)
            {
                return false;
            }

            ReadOnlySpan<byte> prefix = inner[..(back + 1)];
            if (isAttrHeavy)
            {
                return prefix.EndsWith("/>"u8) || prefix.EndsWith("</Record>"u8) || prefix.EndsWith("-->"u8);
            }

            return prefix.EndsWith("</PubmedArticle>"u8) ||
                   prefix.EndsWith("</PubmedBookArticle>"u8) ||
                   prefix.EndsWith("-->"u8);
        }

        private static bool TryExtractRootWrapper(
            ReadOnlySpan<byte> doc,
            out int rootNameStart,
            out int rootNameLength,
            out long rootAttributes,
            out int innerStart,
            out int innerEnd,
            out bool isEmptyRoot)
        {
            rootNameStart = 0;
            rootNameLength = 0;
            rootAttributes = 0;
            innerStart = 0;
            innerEnd = 0;
            isEmptyRoot = false;

            var reader = new Utf8XmlReader(doc, isFinalBlock: true);
            bool foundRoot = false;
            while (reader.Read())
            {
                if (reader.TokenType == XmlTokenType.StartElement)
                {
                    rootNameStart = checked((int)reader.TokenStartIndex) + 1;
                    rootNameLength = reader.NameSpan.Length;
                    foundRoot = true;
                    break;
                }
            }

            if (!foundRoot)
            {
                return false;
            }

            while (reader.Read())
            {
                if (reader.TokenType == XmlTokenType.Attribute)
                {
                    rootAttributes++;
                    continue;
                }

                if (reader.TokenType == XmlTokenType.EndElement && reader.CurrentDepth == 0)
                {
                    isEmptyRoot = true;
                    return true;
                }

                innerStart = checked((int)reader.TokenStartIndex);
                break;
            }

            if (innerStart <= 0 || innerStart >= doc.Length)
            {
                return false;
            }

            // Locate matching closing </RootName> at end of document (skipping trailing epilog whitespace).
            int end = doc.Length - 1;
            while (end >= innerStart && IsXmlSpace(doc[end]))
            {
                end--;
            }

            if (end < innerStart || doc[end] != (byte)'>')
            {
                return false;
            }

            end--;
            while (end >= innerStart && IsXmlSpace(doc[end]))
            {
                end--;
            }

            ReadOnlySpan<byte> rootName = doc.Slice(rootNameStart, rootNameLength);
            int closeTagStart = end - rootNameLength - 1;
            if (closeTagStart < innerStart ||
                doc[closeTagStart] != (byte)'<' ||
                doc[closeTagStart + 1] != (byte)'/' ||
                !doc.Slice(closeTagStart + 2, rootNameLength).SequenceEqual(rootName))
            {
                return false;
            }

            innerEnd = closeTagStart;
            return true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool IsTagNameTerminator(byte b) =>
            b == (byte)'>' || b == (byte)'/' || IsXmlSpace(b);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool IsXmlSpace(byte b) =>
            b == (byte)' ' || b == (byte)'\n' || b == (byte)'\r' || b == (byte)'\t';

        [StructLayout(LayoutKind.Explicit, Size = 64)]
        private struct PaddedScanResult
        {
            [FieldOffset(0)]
            public ScanResult Value;
        }
    }
}
