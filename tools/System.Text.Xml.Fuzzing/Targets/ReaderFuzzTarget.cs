using System.Buffers;
using System.Text;
using System.Text.Xml.Dom;
using System.Xml;
using StxXmlDocument = System.Text.Xml.Dom.XmlDocument;

namespace System.Text.Xml.Fuzzing.Targets;

internal static class ReaderFuzzTarget
{
    public static void Run(FuzzInput input)
    {
        Utf8XmlReaderOptions readerOptions = new()
        {
            Edition = input.UseXml10Fourth ? Xml10Edition.Fourth : Xml10Edition.Fifth,
            Version = input.UseXml11 ? XmlVersion.Xml11 : XmlVersion.Xml10,
            MaxDepth = (input.SecondarySelector & 0x01) == 0 ? 32 : 8,
            MaxNameLength = (input.SecondarySelector & 0x02) == 0 ? 512 : 64,
            MaxAttributes = (input.SecondarySelector & 0x04) == 0 ? 64 : 8,
            MaxNamespaceDeclarations = (input.SecondarySelector & 0x08) == 0 ? 32 : 8,
            SkipComments = (input.SecondarySelector & 0x10) != 0,
            SkipProcessingInstructions = (input.SecondarySelector & 0x20) != 0,
            SkipWhitespace = (input.SecondarySelector & 0x40) != 0,
        };

        // 1. Single-span Utf8XmlReader token loop
        List<XmlTokenType>? spanTokens = null;
        bool spanSucceeded = false;
        try
        {
            spanTokens = DrainSpanReader(input.Payload, readerOptions);
            spanSucceeded = true;
        }
        catch (Exception ex) when (IsExpectedXmlException(ex))
        {
            // Expected parse/quota/DTD/UTF-8 validation rejection.
        }

        // 2. Multi-segment ReadOnlySequence<byte> Utf8XmlReader token loop + parity oracle
        byte[] payloadCopy = input.Payload.ToArray();
        ReadOnlySequence<byte> sequence = ChunkedSequenceHelper.BuildChunkedSequence(
            payloadCopy,
            input.EffectiveChunkSize,
            insertEmptySegments: (input.MutationSelector & 0x01) != 0);

        List<XmlTokenType>? seqTokens = null;
        bool seqSucceeded = false;
        try
        {
            seqTokens = DrainSequenceReader(sequence, readerOptions);
            seqSucceeded = true;
        }
        catch (Exception ex) when (IsExpectedXmlException(ex))
        {
            // Expected rejection.
        }

        if (spanSucceeded != seqSucceeded)
        {
            throw new FuzzOracleViolationException(
                $"Utf8XmlReader span vs ReadOnlySequence parity drift: spanSucceeded={spanSucceeded}, seqSucceeded={seqSucceeded}, chunkSize={input.EffectiveChunkSize}.");
        }

        if (spanSucceeded && spanTokens is not null && seqTokens is not null && !spanTokens.SequenceEqual(seqTokens))
        {
            throw new FuzzOracleViolationException(
                $"Utf8XmlReader span vs ReadOnlySequence token mismatch: spanCount={spanTokens.Count}, seqCount={seqTokens.Count}.");
        }

        // 3. CoreXmlReader via XmlSerializerOptions.CreateReader(Stream) — exercises AllowDtd, quotas, encodings
        var serializerOptions = new XmlSerializerOptions
        {
            AllowDtd = input.AllowDtd,
            ExternalDtdResolver = null, // External DTDs & entities MUST always be refused
            MaxDepth = Math.Clamp(readerOptions.MaxDepth, 1, 64),
            MaxCharactersInDocument = 65_536,
            MaxCharactersFromEntities = 16_384,
            XmlEdition = readerOptions.Edition,
            XmlVersion = readerOptions.Version,
            AllowLatin1AndWindows1252 = (input.MutationSelector & 0x02) != 0,
            AllowAdditionalEncodings = (input.MutationSelector & 0x04) != 0,
        };

        try
        {
            using var ms = new MemoryStream(payloadCopy, writable: false);
            using CoreXmlReader coreReader = serializerOptions.CreateReader(ms);
            int nodes = 0;
            while (coreReader.Read())
            {
                nodes++;
                _ = coreReader.LocalName;
                _ = coreReader.NamespaceURI;
                if (coreReader.HasValue)
                    _ = coreReader.Value;
                if (coreReader.AttributeCount > 0)
                {
                    for (int i = 0; i < coreReader.AttributeCount && i < 64; i++)
                        _ = coreReader.GetAttribute(i);
                }

                if (nodes > 100_000)
                    throw new FuzzOracleViolationException("CoreXmlReader exceeded bounded node count without quota stop.");
            }
        }
        catch (Exception ex) when (IsExpectedXmlException(ex))
        {
            // Expected rejection.
        }

        // 3b. ValidateInternalDtd when AllowDtd=true
        if (input.AllowDtd && (input.MutationSelector & 0x08) != 0)
        {
            try
            {
                using var msDtd = new MemoryStream(payloadCopy, writable: false);
                _ = serializerOptions.ValidateInternalDtd(msDtd);
            }
            catch (Exception ex) when (IsExpectedXmlException(ex))
            {
            }
        }

        // 3c. CreateEventReader(Stream)
        if ((input.MutationSelector & 0x10) != 0)
        {
            try
            {
                using var msEvt = new MemoryStream(payloadCopy, writable: false);
                using CoreXmlReader evtReader = serializerOptions.CreateEventReader(msEvt);
                int evtNodes = 0;
                while (evtReader.Read())
                {
                    if (++evtNodes > 100_000)
                        throw new FuzzOracleViolationException("CreateEventReader exceeded bounded node count.");
                }
            }
            catch (Exception ex) when (IsExpectedXmlException(ex))
            {
            }
        }

        // 4. Read-only DOM XmlDocument.Parse
        if ((input.SecondarySelector & 0x80) == 0)
        {
            try
            {
                using StxXmlDocument doc = StxXmlDocument.Parse(input.Payload, readerOptions, maxDocumentBytes: 65_536);
                XmlElementView root = doc.RootElement;
                _ = root.LocalName;
                _ = root.NamespaceUri;
                int visited = 0;
                foreach (XmlElementView child in root.EnumerateElements())
                {
                    _ = child.LocalName;
                    _ = child.GetInnerText();
                    if (++visited >= 64)
                        break;
                }
            }
            catch (Exception ex) when (IsExpectedXmlException(ex))
            {
                // Expected rejection.
            }
        }
    }

    private static List<XmlTokenType> DrainSpanReader(ReadOnlySpan<byte> data, Utf8XmlReaderOptions options)
    {
        var tokens = new List<XmlTokenType>(32);
        Span<byte> unescapeScratch = stackalloc byte[256];
        var reader = new Utf8XmlReader(data, isFinalBlock: true, new Utf8XmlReaderState(options));
        while (reader.Read())
        {
            tokens.Add(reader.TokenType);
            if (reader.TokenType is XmlTokenType.StartElement or XmlTokenType.EndElement or XmlTokenType.Attribute)
            {
                _ = reader.NameSpan;
                _ = reader.LocalNameSpan;
                _ = reader.PrefixSpan;
            }

            if (reader.TokenType is XmlTokenType.Attribute or XmlTokenType.Text or XmlTokenType.CData or XmlTokenType.Comment)
            {
                _ = reader.ValueSpan;
                reader.TryCopyValueTo(unescapeScratch, out _);
            }

            if (tokens.Count > 100_000)
                throw new FuzzOracleViolationException("Utf8XmlReader exceeded bounded token limit.");
        }

        return tokens;
    }

    private static List<XmlTokenType> DrainSequenceReader(ReadOnlySequence<byte> data, Utf8XmlReaderOptions options)
    {
        var tokens = new List<XmlTokenType>(32);
        Span<byte> unescapeScratch = stackalloc byte[256];
        var reader = new Utf8XmlReader(data, isFinalBlock: true, new Utf8XmlReaderState(options));
        while (reader.Read())
        {
            tokens.Add(reader.TokenType);
            if (reader.TokenType is XmlTokenType.StartElement or XmlTokenType.EndElement or XmlTokenType.Attribute)
            {
                _ = reader.GetName();
                _ = reader.GetLocalName();
            }

            if (reader.TokenType is XmlTokenType.Attribute or XmlTokenType.Text or XmlTokenType.CData or XmlTokenType.Comment)
            {
                reader.TryCopyValueTo(unescapeScratch, out _);
            }

            if (tokens.Count > 100_000)
                throw new FuzzOracleViolationException("Utf8XmlReader(ReadOnlySequence) exceeded bounded token limit.");
        }

        return tokens;
    }

    internal static bool IsExpectedXmlException(Exception ex) =>
        ex is XmlProcessingException
            or XmlException
            or FormatException
            or InvalidDataException
            or InvalidOperationException
            or DecoderFallbackException
            or NotSupportedException
            or ArgumentException;
}
