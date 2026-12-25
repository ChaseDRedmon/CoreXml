using System.IO.Pipelines;
using System.Text;
using CoreXml.Media.Dash;
using CoreXml.Media.TimedText;
using CoreXml.Saml2;
using CoreXml.Schema;
using CoreXml.Xbrl;

namespace CoreXml.Fuzzing.Targets;

internal static class EncodingTemporalFuzzTarget
{
    public static void Run(FuzzInput input)
    {
        ReadOnlySpan<byte> payload = input.Payload;
        byte[] payloadCopy = payload.ToArray();
        int chunkSize = input.EffectiveChunkSize;

        // 1. Scalar & duration TryParse APIs MUST NEVER throw on arbitrary bytes/chars.
        VerifyTryParseNeverThrows(payload);

        // 2. XmlEncoding / BOM sniffing / transport charset / XML 1.0 vs 1.1 reader handling
        var options = new XmlSerializerOptions
        {
            AllowDtd = false,
            MaxDepth = 32,
            MaxCharactersInDocument = 65_536,
            MaxCharactersFromEntities = 8_192,
            XmlVersion = input.UseXml11 ? XmlVersion.Xml11 : XmlVersion.Xml10,
            XmlEdition = input.UseXml10Fourth ? Xml10Edition.Fourth : Xml10Edition.Fifth,
            AllowLatin1AndWindows1252 = (input.MutationSelector & 0x01) != 0,
            AllowAdditionalEncodings = (input.MutationSelector & 0x02) != 0,
        };

        try
        {
            using var ms = new MemoryStream(payloadCopy, writable: false);
            using CoreXmlReader reader = options.CreateReader(ms);
            int nodes = 0;
            while (reader.Read())
            {
                if (++nodes > 50_000)
                    throw new FuzzOracleViolationException("Encoding reader exceeded bounded node count.");
            }
        }
        catch (Exception ex) when (ReaderFuzzTarget.IsExpectedXmlException(ex))
        {
        }

        // Split-BOM / streaming PipeReader check
        PipeFuzzTarget.RunAsyncBounded(async () =>
        {
            var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: 4096, resumeWriterThreshold: 2048, useSynchronizationContext: false));
            Task producer = ChunkedSequenceHelper.WriteChunkedToPipeAsync(pipe.Writer, payloadCopy, chunkSize);
            try
            {
                _ = await XmlSerializer.DeserializeAsync<string>(pipe.Reader, options).ConfigureAwait(false);
            }
            catch (Exception ex) when (ReaderFuzzTarget.IsExpectedXmlException(ex))
            {
            }
            finally
            {
                await pipe.Reader.CompleteAsync().ConfigureAwait(false);
                await producer.ConfigureAwait(false);
            }
        });

        // 3. Protocol & media temporal/XML parsers under bounded limits
        byte mode = (byte)(input.MutationSelector & 0x03);
        switch (mode)
        {
            case 0:
                TrySaml2(payload);
                break;
            case 1:
                TryXbrl(payload);
                break;
            case 2:
                TryTtml(payload);
                break;
            default:
                TrySaml2(payload);
                TryXbrl(payload);
                TryTtml(payload);
                break;
        }
    }

    private static void VerifyTryParseNeverThrows(ReadOnlySpan<byte> utf8Bytes)
    {
        try
        {
            _ = XmlScalar.TryParseXsdDateTime(utf8Bytes, out _);
            _ = XmlScalar.TryParseXsdDateTime(utf8Bytes, out _, requireTimezone: true);
            _ = XmlScalar.TryParseXsdDateTime(utf8Bytes, out _, requireUtcZ: true);
            _ = XmlScalar.TryParseDateTimeOffset(utf8Bytes, out _);
            _ = XmlScalar.TryParseDateOnly(utf8Bytes, out _);
            _ = XmlScalar.TryParseExactDecimal(utf8Bytes, allowExponent: true, out _);
            _ = XmlScalar.TryParseDouble(utf8Bytes, out _);
            _ = XmlScalar.TryParseSingle(utf8Bytes, out _);
            _ = XmlScalar.TryParseInt64(utf8Bytes, out _);
            _ = XmlScalar.TryParseUInt64(utf8Bytes, out _);
            _ = XmlSchemaDuration.TryParse(utf8Bytes, out _);

            string text = Encoding.UTF8.GetString(utf8Bytes);
            ReadOnlySpan<char> chars = text.AsSpan();
            _ = XmlScalar.TryParseXsdDateTime(chars, out _);
            _ = XmlScalar.TryParseXsdDateTime(chars, out _, requireTimezone: true);
            _ = XmlScalar.TryParseXsdDateTime(chars, out _, requireUtcZ: true);
            _ = XmlScalar.TryParseDateTimeOffset(chars, out _);
            _ = XmlScalar.TryParseDateOnly(chars, out _);
            _ = XmlScalar.TryParseExactDecimal(chars, allowExponent: true, out _);
            _ = XmlScalar.TryParseDouble(chars, out _);
            _ = XmlScalar.TryParseSingle(chars, out _);
            _ = XmlScalar.TryParseInt64(chars, out _);
            _ = XmlScalar.TryParseUInt64(chars, out _);
            _ = XmlSchemaDuration.TryParse(chars, out _);
            _ = DashDuration.TryParse(chars, out _);
            _ = TtmlTimecode.TryParse(chars, out _);
        }
        catch (Exception ex)
        {
            throw new FuzzOracleViolationException($"TryParse scalar/duration API threw unexpectedly: {ex.GetType().Name}: {ex.Message}", ex);
        }
    }

    private static void TrySaml2(ReadOnlySpan<byte> payload)
    {
        var limits = new Saml2Limits
        {
            MaxXmlBytes = 65_536,
            MaxDepth = 32,
            MaxAttributesPerElement = 64,
        };
        try { _ = Saml2ProtocolSerializer.ReadAssertion(payload, limits); }
        catch (Exception ex) when (ex is Saml2Exception || ReaderFuzzTarget.IsExpectedXmlException(ex)) { }

        try { _ = Saml2ProtocolSerializer.ReadResponse(payload, limits); }
        catch (Exception ex) when (ex is Saml2Exception || ReaderFuzzTarget.IsExpectedXmlException(ex)) { }
    }

    private static void TryXbrl(ReadOnlySpan<byte> payload)
    {
        var limits = new XbrlLimits
        {
            MaxDocumentBytes = 65_536,
            MaxDepth = 32,
            MaxFacts = 1_024,
            MaxContexts = 256,
        };
        try { _ = XbrlInstanceReader.Parse(payload, limits); }
        catch (Exception ex) when (ex is XbrlException || ReaderFuzzTarget.IsExpectedXmlException(ex)) { }
    }

    private static void TryTtml(ReadOnlySpan<byte> payload)
    {
        var options = new TtmlOptions
        {
            MaxDocumentBytes = 65_536,
            MaxDepth = 32,
            MaxAttributesPerElement = 64,
        };
        try { _ = TtmlDocument.Parse(payload, options); }
        catch (Exception ex) when (ex is TtmlFormatException || ReaderFuzzTarget.IsExpectedXmlException(ex)) { }
    }
}
