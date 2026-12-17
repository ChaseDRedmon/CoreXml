using System.Buffers;
using System.IO.Pipelines;
using System.Text.Xml.Dom;
using System.Xml;
using StxXmlDocument = System.Text.Xml.Dom.XmlDocument;

namespace System.Text.Xml.Fuzzing.Targets;

public sealed class FuzzEnvelopeDto
{
    public string? Title { get; set; }
    public int Count { get; set; }
    public List<string>? Items { get; set; }
}

internal static class PipeFuzzTarget
{
    public static void Run(FuzzInput input)
    {
        byte[] payload = input.Payload.ToArray();
        int chunkSize = input.EffectiveChunkSize;

        Utf8XmlReaderOptions readerOptions = new()
        {
            Edition = input.UseXml10Fourth ? Xml10Edition.Fourth : Xml10Edition.Fifth,
            Version = input.UseXml11 ? XmlVersion.Xml11 : XmlVersion.Xml10,
            MaxDepth = 32,
            MaxNameLength = 512,
            MaxAttributes = 64,
            MaxNamespaceDeclarations = 32,
        };

        // 1. Streaming state-resume Utf8XmlReader parity vs single-span reader
        VerifyIncrementalReaderResumeParity(payload, chunkSize, readerOptions);

        // 2. XmlDocument.ParseAsync over live chunked PipeReader
        RunAsyncBounded(() => ExerciseDocumentPipeAsync(payload, chunkSize, readerOptions));

        // 3. XmlSerializer.DeserializeAsync<FuzzEnvelopeDto> over live chunked PipeReader
        var serOptions = new XmlSerializerOptions
        {
            AllowDtd = false,
            MaxDepth = 32,
            MaxCharactersInDocument = 65_536,
            MaxCharactersFromEntities = 16_384,
            XmlEdition = readerOptions.Edition,
            XmlVersion = readerOptions.Version,
        };
        RunAsyncBounded(() => ExerciseSerializerPipeAsync(payload, chunkSize, serOptions));

        // 4. XmlSerializer.DeserializeAsyncEnumerable<string> (WrappedDocument or FramedDocuments 0x1E)
        XmlAsyncSequenceMode seqMode = input.UseFramedSequence
            ? XmlAsyncSequenceMode.FramedDocuments
            : XmlAsyncSequenceMode.WrappedDocument;
        RunAsyncBounded(() => ExerciseSequencePipeAsync(payload, chunkSize, seqMode, serOptions));
    }

    private static void VerifyIncrementalReaderResumeParity(byte[] payload, int chunkSize, Utf8XmlReaderOptions options)
    {
        List<(XmlTokenType Kind, string Text)>? fullTokens = null;
        bool fullOk = false;
        try
        {
            fullTokens = [];
            var full = new Utf8XmlReader(payload, isFinalBlock: true, new Utf8XmlReaderState(options));
            while (full.Read())
            {
                AppendCoalesced(ref full, fullTokens);
                if (fullTokens.Count > 100_000)
                    throw new FuzzOracleViolationException("Single-span reader exceeded token bound.");
            }
            fullOk = true;
        }
        catch (Exception ex) when (ReaderFuzzTarget.IsExpectedXmlException(ex))
        {
        }

        List<(XmlTokenType Kind, string Text)>? incrementalTokens = null;
        bool incOk = false;
        try
        {
            incrementalTokens = [];
            var state = new Utf8XmlReaderState(options);
            int step = Math.Max(1, chunkSize);
            if (payload.Length / step > 256)
                step = Math.Max(1, (payload.Length + 255) / 256);

            int consumed = 0;
            int available = 0;
            while (true)
            {
                bool isFinal = available >= payload.Length;
                if (!isFinal)
                {
                    available = Math.Min(payload.Length, available + step);
                    isFinal = available >= payload.Length;
                }

                ReadOnlySpan<byte> window = payload.AsSpan(consumed, available - consumed);
                var reader = new Utf8XmlReader(window, isFinalBlock: isFinal, state);
                while (reader.Read())
                {
                    AppendCoalesced(ref reader, incrementalTokens);
                    if (incrementalTokens.Count > 100_000)
                        throw new FuzzOracleViolationException("Incremental reader exceeded token bound.");
                }

                consumed += checked((int)reader.BytesConsumed);
                state = reader.CurrentState;
                if (isFinal)
                    break;
            }
            incOk = true;
        }
        catch (Exception ex) when (ReaderFuzzTarget.IsExpectedXmlException(ex))
        {
        }

        if (fullOk != incOk)
        {
            throw new FuzzOracleViolationException(
                $"Incremental Utf8XmlReaderState resume parity drift: fullOk={fullOk}, incOk={incOk}, chunkSize={chunkSize}.");
        }

        if (fullOk && fullTokens is not null && incrementalTokens is not null && !fullTokens.SequenceEqual(incrementalTokens))
        {
            throw new FuzzOracleViolationException(
                $"Incremental Utf8XmlReaderState token sequence mismatch: fullCount={fullTokens.Count}, incCount={incrementalTokens.Count}.");
        }
    }

    private static void AppendCoalesced(ref Utf8XmlReader reader, List<(XmlTokenType Kind, string Text)> tokens)
    {
        XmlTokenType kind = reader.TokenType;
        string text = kind switch
        {
            XmlTokenType.StartElement or XmlTokenType.EndElement => reader.GetName(),
            XmlTokenType.Attribute or XmlTokenType.ProcessingInstruction or XmlTokenType.XmlDeclaration => reader.GetName() + "=" + reader.GetString(),
            _ => reader.GetString(),
        };

        if ((kind == XmlTokenType.Text || kind == XmlTokenType.Whitespace) &&
            tokens.Count > 0 &&
            tokens[^1].Kind == kind)
        {
            tokens[^1] = (kind, tokens[^1].Text + text);
            return;
        }

        tokens.Add((kind, text));
    }

    private static async Task ExerciseDocumentPipeAsync(byte[] payload, int chunkSize, Utf8XmlReaderOptions options)
    {
        var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: 4096, resumeWriterThreshold: 2048, useSynchronizationContext: false));
        Task producer = ChunkedSequenceHelper.WriteChunkedToPipeAsync(pipe.Writer, payload, chunkSize);
        try
        {
            using StxXmlDocument doc = await StxXmlDocument.ParseAsync(pipe.Reader, options, maxDocumentBytes: 65_536).ConfigureAwait(false);
            _ = doc.RootElement.LocalName;
        }
        catch (Exception ex) when (ReaderFuzzTarget.IsExpectedXmlException(ex))
        {
        }
        finally
        {
            await pipe.Reader.CompleteAsync().ConfigureAwait(false);
            await producer.ConfigureAwait(false);
        }
    }

    private static async Task ExerciseSerializerPipeAsync(byte[] payload, int chunkSize, XmlSerializerOptions options)
    {
        var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: 4096, resumeWriterThreshold: 2048, useSynchronizationContext: false));
        Task producer = ChunkedSequenceHelper.WriteChunkedToPipeAsync(pipe.Writer, payload, chunkSize);
        try
        {
            _ = await XmlSerializer.DeserializeAsync<FuzzEnvelopeDto>(pipe.Reader, options).ConfigureAwait(false);
        }
        catch (Exception ex) when (ReaderFuzzTarget.IsExpectedXmlException(ex))
        {
        }
        finally
        {
            await pipe.Reader.CompleteAsync().ConfigureAwait(false);
            await producer.ConfigureAwait(false);
        }
    }

    private static async Task ExerciseSequencePipeAsync(byte[] payload, int chunkSize, XmlAsyncSequenceMode mode, XmlSerializerOptions options)
    {
        var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: 4096, resumeWriterThreshold: 2048, useSynchronizationContext: false));
        Task producer = ChunkedSequenceHelper.WriteChunkedToPipeAsync(pipe.Writer, payload, chunkSize);
        try
        {
            int count = 0;
            await foreach (string? item in XmlSerializer.DeserializeAsyncEnumerable<string>(pipe.Reader, mode, options).ConfigureAwait(false))
            {
                _ = item;
                if (++count > 4096)
                    break;
            }
        }
        catch (Exception ex) when (ReaderFuzzTarget.IsExpectedXmlException(ex))
        {
        }
        finally
        {
            await pipe.Reader.CompleteAsync().ConfigureAwait(false);
            await producer.ConfigureAwait(false);
        }
    }

    internal static void RunAsyncBounded(Func<Task> work)
    {
        try
        {
            work().WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        }
        catch (TimeoutException ex)
        {
            throw new FuzzOracleViolationException("Async pipe operation hung past 5-second fuzz timeout.", ex);
        }
    }
}
