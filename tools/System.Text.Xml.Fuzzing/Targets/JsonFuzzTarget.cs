using System.Buffers;
using System.IO.Pipelines;
using System.Text.Json;
using System.Text.Xml.Json;

namespace System.Text.Xml.Fuzzing.Targets;

public sealed class FuzzJsonSchemaModel
{
    public string? Name { get; set; }
    public int Count { get; set; }
    public bool Active { get; set; }
    public decimal Amount { get; set; }
    public List<string>? Tags { get; set; }
}

internal static class JsonFuzzTarget
{
    private static readonly XmlJsonTranscodeOptions BoundedOptions = new()
    {
        MaxDepth = 32,
        MaxAttributes = 32,
        MaxTokenBytes = 16_384,
        MaxBufferedBytes = 32_768,
        MaxDocumentBytes = 65_536,
    };

    private static readonly Lazy<XmlJsonTranscoder> ConventionTranscoder = new(() => new XmlJsonTranscoder(BoundedOptions));
    private static readonly Lazy<XmlJsonTranscoder> FhirTranscoder = new(() => XmlJsonTranscoder.ForFhirR4Directory(BoundedOptions));
    private static readonly Lazy<XmlJsonTranscoder> SchemaTranscoder = new(() => XmlJsonTranscoder.FromOptions<FuzzJsonSchemaModel>(new XmlSerializerOptions(), BoundedOptions));

    public static void Run(FuzzInput input)
    {
        int modeIndex = input.MutationSelector % 3;
        XmlJsonTranscoder transcoder = modeIndex switch
        {
            0 => ConventionTranscoder.Value,
            1 => FhirTranscoder.Value,
            _ => SchemaTranscoder.Value,
        };

        bool jsonToXml = (input.Flags & 0x04) != 0;
        var output = new ArrayBufferWriter<byte>(256);

        // 1. Synchronous span transcode
        bool syncOk = false;
        try
        {
            if (jsonToXml)
                transcoder.JsonToXml(input.Payload, output);
            else
                transcoder.XmlToJson(input.Payload, output);
            syncOk = true;
        }
        catch (Exception ex) when (IsExpectedJsonTranscodeException(ex))
        {
        }

        if (syncOk && output.WrittenCount > BoundedOptions.MaxDocumentBytes)
        {
            throw new FuzzOracleViolationException(
                $"XmlJsonTranscoder output exceeded MaxDocumentBytes: written={output.WrittenCount}, max={BoundedOptions.MaxDocumentBytes}.");
        }

        // 2. Chunked PipeReader -> PipeWriter streaming transcode + parity oracle
        byte[] payload = input.Payload.ToArray();
        int chunkSize = input.EffectiveChunkSize;

        PipeFuzzTarget.RunAsyncBounded(async () =>
        {
            var inPipe = new Pipe(new PipeOptions(pauseWriterThreshold: 4096, resumeWriterThreshold: 2048, useSynchronizationContext: false));
            var outPipe = new Pipe(new PipeOptions(pauseWriterThreshold: 65536, resumeWriterThreshold: 32768, useSynchronizationContext: false));

            Task producer = ChunkedSequenceHelper.WriteChunkedToPipeAsync(inPipe.Writer, payload, chunkSize);
            Task<byte[]> consumer = DrainPipeAsync(outPipe.Reader);
            bool asyncOk = false;
            try
            {
                if (jsonToXml)
                    await transcoder.JsonToXmlAsync(inPipe.Reader, outPipe.Writer).ConfigureAwait(false);
                else
                    await transcoder.XmlToJsonAsync(inPipe.Reader, outPipe.Writer).ConfigureAwait(false);
                asyncOk = true;
            }
            catch (Exception ex) when (IsExpectedJsonTranscodeException(ex))
            {
            }
            finally
            {
                await outPipe.Writer.CompleteAsync().ConfigureAwait(false);
                await inPipe.Reader.CompleteAsync().ConfigureAwait(false);
                await producer.ConfigureAwait(false);
            }

            byte[] asyncBytes = await consumer.ConfigureAwait(false);

            if (syncOk != asyncOk)
            {
                throw new FuzzOracleViolationException(
                    $"XmlJsonTranscoder sync vs async pipe parity drift: mode={modeIndex}, jsonToXml={jsonToXml}, syncOk={syncOk}, asyncOk={asyncOk}, chunkSize={chunkSize}.");
            }

            if (syncOk && !output.WrittenSpan.SequenceEqual(asyncBytes))
            {
                throw new FuzzOracleViolationException(
                    $"XmlJsonTranscoder sync vs async output mismatch: syncLen={output.WrittenCount}, asyncLen={asyncBytes.Length}.");
            }
        });
    }

    private static async Task<byte[]> DrainPipeAsync(PipeReader reader)
    {
        using var ms = new MemoryStream();
        try
        {
            while (true)
            {
                ReadResult read = await reader.ReadAsync().ConfigureAwait(false);
                foreach (ReadOnlyMemory<byte> seg in read.Buffer)
                    ms.Write(seg.Span);
                reader.AdvanceTo(read.Buffer.End);
                if (read.IsCompleted)
                    break;
            }
        }
        finally
        {
            await reader.CompleteAsync().ConfigureAwait(false);
        }
        return ms.ToArray();
    }

    private static bool IsExpectedJsonTranscodeException(Exception ex) =>
        ex is InvalidDataException
            or JsonException
            or XmlProcessingException
            or System.Xml.XmlException
            or FormatException
            or NotSupportedException
            or InvalidOperationException
            or ArgumentException;
}
