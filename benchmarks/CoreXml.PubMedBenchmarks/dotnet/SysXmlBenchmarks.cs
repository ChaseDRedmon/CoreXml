using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Xml;

namespace PubMedBench;

internal static class SysXmlBenchmarks
{
    private const int StackUtf8Limit = 4096;

    private static readonly XmlReaderSettings s_readerSettings = new()
    {
        IgnoreWhitespace = false,
        DtdProcessing = DtdProcessing.Ignore,
        IgnoreComments = false,
        IgnoreProcessingInstructions = false,
        CloseInput = false,
    };

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static ScanResult Scan(byte[] buffer)
    {
        using var stream = new MemoryStream(buffer, writable: false);
        using var reader = XmlReader.Create(stream, s_readerSettings);

        long elementCount = 0;
        long attributeCount = 0;
        long textNodeCount = 0;
        long totalTextBytes = 0;
        long nonWsTextNodeCount = 0;
        long nonWsTextBytes = 0;

        while (reader.Read())
        {
            switch (reader.NodeType)
            {
                case XmlNodeType.Element:
                    elementCount++;
                    if (reader.HasAttributes)
                    {
                        while (reader.MoveToNextAttribute())
                        {
                            attributeCount++;
                        }

                        reader.MoveToElement();
                    }

                    break;
                case XmlNodeType.Whitespace:
                    if (reader.Depth >= 1)
                    {
                        textNodeCount++;
                        totalTextBytes += Encoding.UTF8.GetByteCount(reader.Value);
                    }

                    break;
                case XmlNodeType.Text:
                case XmlNodeType.CDATA:
                case XmlNodeType.SignificantWhitespace:
                    if (reader.Depth >= 1)
                    {
                        string value = reader.Value;
                        int byteCount = Encoding.UTF8.GetByteCount(value);
                        textNodeCount++;
                        totalTextBytes += byteCount;
                        if (!BenchmarkMetrics.IsAllXmlWhitespace(value))
                        {
                            nonWsTextNodeCount++;
                            nonWsTextBytes += byteCount;
                        }
                    }

                    break;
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

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static Q1Result RunQ1(byte[] buffer)
    {
        using var stream = new MemoryStream(buffer, writable: false);
        using var reader = XmlReader.Create(stream, s_readerSettings);

        string meshHeadingAtom = reader.NameTable.Add("MeshHeading");
        long count = 0;

        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element && ReferenceEquals(reader.Name, meshHeadingAtom))
            {
                count++;
            }
        }

        return new Q1Result(count);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static Q2Result RunQ2(byte[] buffer)
    {
        using var stream = new MemoryStream(buffer, writable: false);
        using var reader = XmlReader.Create(stream, s_readerSettings);

        string descriptorNameAtom = reader.NameTable.Add("DescriptorName");
        long count = 0;

        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element &&
                ReferenceEquals(reader.Name, descriptorNameAtom) &&
                string.Equals(reader.GetAttribute("MajorTopicYN"), "Y", StringComparison.Ordinal))
            {
                count++;
            }
        }

        return new Q2Result(count);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static Q3Result RunQ3(byte[] buffer)
    {
        using var stream = new MemoryStream(buffer, writable: false);
        using var reader = XmlReader.Create(stream, s_readerSettings);

        string abstractTextAtom = reader.NameTable.Add("AbstractText");
        long abstractCount = 0;
        long textBytes = 0;
        ulong hash = Fnv1a64.OffsetBasis;
        int abstractDepth = 0;
        Span<byte> stackBuf = stackalloc byte[StackUtf8Limit];

        while (reader.Read())
        {
            switch (reader.NodeType)
            {
                case XmlNodeType.Element:
                    if (ReferenceEquals(reader.Name, abstractTextAtom))
                    {
                        abstractCount++;
                        if (!reader.IsEmptyElement)
                        {
                            abstractDepth++;
                        }
                    }

                    break;
                case XmlNodeType.EndElement:
                    if (abstractDepth > 0 && ReferenceEquals(reader.Name, abstractTextAtom))
                    {
                        abstractDepth--;
                    }

                    break;
                case XmlNodeType.Text:
                case XmlNodeType.CDATA:
                case XmlNodeType.Whitespace:
                case XmlNodeType.SignificantWhitespace:
                    if (abstractDepth > 0)
                    {
                        string value = reader.Value;
                        int maxBytes = Encoding.UTF8.GetMaxByteCount(value.Length);
                        if (maxBytes <= stackBuf.Length)
                        {
                            int written = Encoding.UTF8.GetBytes(value, stackBuf);
                            textBytes += written;
                            hash = Fnv1a64.Update(hash, stackBuf[..written]);
                        }
                        else
                        {
                            byte[] rented = ArrayPool<byte>.Shared.Rent(maxBytes);
                            try
                            {
                                int written = Encoding.UTF8.GetBytes(value, rented);
                                textBytes += written;
                                hash = Fnv1a64.Update(hash, rented.AsSpan(0, written));
                            }
                            finally
                            {
                                ArrayPool<byte>.Shared.Return(rented);
                            }
                        }
                    }

                    break;
                default:
                    break;
            }
        }

        return new Q3Result(abstractCount, textBytes, hash);
    }
}
