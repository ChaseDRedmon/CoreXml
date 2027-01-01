using System.Buffers;
using System.Globalization;
using System.IO.Pipelines;
using CoreXml.Internal;
using CoreXml.Schema.Model;

namespace CoreXml.Schema.Engine;

/// <summary>
/// Drives <see cref="StreamingValidationState"/> over synchronous spans, <see cref="Utf8XmlReader"/>,
/// synchronous/asynchronous <see cref="Stream"/>, and <see cref="PipeReader"/> with bounded memory and zero
/// <see langword="ref struct"/> variables crossing <see langword="await"/> boundaries.
/// </summary>
internal static class StreamingValidationRunner
{
    private const int DefaultBufferSize = 16 * 1024;

    internal static XmlSchemaValidationResult ValidateSpan(
        CompiledSchemaIndex schema,
        ReadOnlySpan<byte> utf8Xml,
        XmlSchemaValidationOptions options)
    {
        if (utf8Xml.Length > options.MaxDocumentBytes)
            return CreateLimitExceededResult(options.MaxDocumentBytes);

        using var state = new StreamingValidationState(schema, options);
        state.MarkHasByteSource();
        var reader = new Utf8XmlReader(utf8Xml, isFinalBlock: true, state: new Utf8XmlReaderState(options.ReaderOptions));

        try
        {
            while (!state.ShouldStopEarly && reader.Read())
                state.ConsumeToken(ref reader, utf8Xml, baseOffset: 0);
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException or InvalidOperationException or NotSupportedException or OverflowException)
        {
            (XmlSchemaErrorCode code, string rule) = ClassifyReaderError(ex);
            state.RecordFatalSyntaxOrLimitError(code, ex.Message, reader.BytesConsumed, rule, utf8Xml);
        }

        return state.Complete();
    }

    internal static XmlSchemaValidationResult ValidateReader(
        CompiledSchemaIndex schema,
        ref Utf8XmlReader reader,
        XmlSchemaValidationOptions options)
    {
        using var state = new StreamingValidationState(schema, options);
        try
        {
            if (reader.TokenType != XmlTokenType.None)
                state.ConsumeToken(ref reader, [], baseOffset: 0);

            while (!state.ShouldStopEarly && reader.Read())
                state.ConsumeToken(ref reader, [], baseOffset: 0);
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException or InvalidOperationException or NotSupportedException or OverflowException)
        {
            (XmlSchemaErrorCode code, string rule) = ClassifyReaderError(ex);
            state.RecordFatalSyntaxOrLimitError(code, ex.Message, reader.BytesConsumed, rule, []);
        }

        return state.Complete();
    }

    internal static XmlSchemaValidationResult ValidateStream(
        CompiledSchemaIndex schema,
        Stream utf8Xml,
        XmlSchemaValidationOptions options)
    {
        using var state = new StreamingValidationState(schema, options);
        state.MarkHasByteSource();
        var readerState = new Utf8XmlReaderState(options.ReaderOptions);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(DefaultBufferSize);
        int buffered = 0;
        long totalConsumed = 0;
        XmlStreamingRetryState retryState = default;

        try
        {
            while (!state.ShouldStopEarly)
            {
                if (buffered == buffer.Length)
                {
                    long maxBuffer = Math.Min(options.MaxDocumentBytes, Array.MaxLength);
                    if (buffer.Length >= maxBuffer)
                    {
                        string limitMessage = buffer.Length >= options.MaxDocumentBytes
                            ? "Single XML token exceeds MaxDocumentBytes."
                            : "Single XML token exceeds maximum supported buffer size.";
                        state.RecordFatalSyntaxOrLimitError(XmlSchemaErrorCode.LimitExceeded, limitMessage, totalConsumed, "stx-limit-max-document-bytes", buffer.AsSpan(0, buffered));
                        break;
                    }
                    int nextSize = (int)Math.Min(maxBuffer, (long)buffer.Length * 2);
                    byte[] grown = ArrayPool<byte>.Shared.Rent(nextSize);
                    buffer.AsSpan(0, buffered).CopyTo(grown);
                    ZeroingArrayPool.Return(buffer);
                    buffer = grown;
                }

                int read = utf8Xml.Read(buffer, buffered, buffer.Length - buffered);
                bool isFinal = read == 0;
                buffered += read;

                if (totalConsumed + buffered > options.MaxDocumentBytes)
                {
                    state.RecordFatalSyntaxOrLimitError(
                        XmlSchemaErrorCode.LimitExceeded,
                        string.Create(CultureInfo.InvariantCulture, $"XML document exceeded MaxDocumentBytes ({options.MaxDocumentBytes})."),
                        totalConsumed + buffered,
                        "stx-limit-max-document-bytes",
                        buffer.AsSpan(0, buffered));
                    break;
                }

                if (retryState.ShouldDefer(buffer.AsSpan(0, buffered), isFinal))
                    continue;

                int consumed = ProcessChunk(buffer.AsSpan(0, buffered), isFinal, totalConsumed, ref readerState, state);
                if (consumed > 0)
                {
                    state.AdvanceChunkLineInfo(buffer.AsSpan(0, consumed));
                    totalConsumed += consumed;
                    int leftover = buffered - consumed;
                    if (leftover > 0)
                        buffer.AsSpan(consumed, leftover).CopyTo(buffer);
                    buffered = leftover;
                }
                retryState.UpdateAfterPass(buffer.AsSpan(0, buffered), madeProgress: consumed > 0, isFinal, options.MaxDocumentBytes - totalConsumed);

                if (isFinal)
                    break;
            }
        }
        finally
        {
            ZeroingArrayPool.Return(buffer);
        }

        return state.Complete();
    }

    internal static async ValueTask<XmlSchemaValidationResult> ValidateStreamAsync(
        CompiledSchemaIndex schema,
        Stream utf8Xml,
        XmlSchemaValidationOptions options,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var state = new StreamingValidationState(schema, options);
        state.MarkHasByteSource();
        var readerState = new Utf8XmlReaderState(options.ReaderOptions);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(DefaultBufferSize);
        int buffered = 0;
        long totalConsumed = 0;
        XmlStreamingRetryState retryState = default;

        try
        {
            while (!state.ShouldStopEarly)
            {
                if (buffered == buffer.Length)
                {
                    long maxBuffer = Math.Min(options.MaxDocumentBytes, Array.MaxLength);
                    if (buffer.Length >= maxBuffer)
                    {
                        string limitMessage = buffer.Length >= options.MaxDocumentBytes
                            ? "Single XML token exceeds MaxDocumentBytes."
                            : "Single XML token exceeds maximum supported buffer size.";
                        state.RecordFatalSyntaxOrLimitError(XmlSchemaErrorCode.LimitExceeded, limitMessage, totalConsumed, "stx-limit-max-document-bytes", buffer.AsSpan(0, buffered));
                        break;
                    }
                    int nextSize = (int)Math.Min(maxBuffer, (long)buffer.Length * 2);
                    byte[] grown = ArrayPool<byte>.Shared.Rent(nextSize);
                    buffer.AsSpan(0, buffered).CopyTo(grown);
                    ZeroingArrayPool.Return(buffer);
                    buffer = grown;
                }

                int read = await utf8Xml.ReadAsync(buffer.AsMemory(buffered, buffer.Length - buffered), cancellationToken).ConfigureAwait(false);
                bool isFinal = read == 0;
                buffered += read;

                if (totalConsumed + buffered > options.MaxDocumentBytes)
                {
                    state.RecordFatalSyntaxOrLimitError(
                        XmlSchemaErrorCode.LimitExceeded,
                        string.Create(CultureInfo.InvariantCulture, $"XML document exceeded MaxDocumentBytes ({options.MaxDocumentBytes})."),
                        totalConsumed + buffered,
                        "stx-limit-max-document-bytes",
                        buffer.AsSpan(0, buffered));
                    break;
                }

                if (retryState.ShouldDefer(buffer.AsSpan(0, buffered), isFinal))
                    continue;

                int consumed = ProcessChunk(buffer.AsSpan(0, buffered), isFinal, totalConsumed, ref readerState, state, cancellationToken);
                if (consumed > 0)
                {
                    state.AdvanceChunkLineInfo(buffer.AsSpan(0, consumed));
                    totalConsumed += consumed;
                    int leftover = buffered - consumed;
                    if (leftover > 0)
                        buffer.AsSpan(consumed, leftover).CopyTo(buffer);
                    buffered = leftover;
                }
                retryState.UpdateAfterPass(buffer.AsSpan(0, buffered), madeProgress: consumed > 0, isFinal, options.MaxDocumentBytes - totalConsumed);

                if (isFinal)
                    break;
            }
        }
        finally
        {
            ZeroingArrayPool.Return(buffer);
        }

        return state.Complete();
    }

    internal static async ValueTask<XmlSchemaValidationResult> ValidatePipeReaderAsync(
        CompiledSchemaIndex schema,
        PipeReader utf8Xml,
        XmlSchemaValidationOptions options,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var state = new StreamingValidationState(schema, options);
        state.MarkHasByteSource();
        var readerState = new Utf8XmlReaderState(options.ReaderOptions);
        long totalConsumed = 0;
        XmlStreamingRetryState retryState = default;

        while (!state.ShouldStopEarly)
        {
            ReadResult result = await utf8Xml.ReadAsync(cancellationToken).ConfigureAwait(false);
            ReadOnlySequence<byte> buffer = result.Buffer;
            bool readActive = true;
            try
            {
                if (result.IsCanceled)
                {
                    readActive = false;
                    utf8Xml.AdvanceTo(buffer.Start);
                    throw new OperationCanceledException(cancellationToken);
                }

                bool isFinal = result.IsCompleted;

                if (totalConsumed + buffer.Length > options.MaxDocumentBytes)
                {
                    readActive = false;
                    utf8Xml.AdvanceTo(buffer.End);
                    state.RecordFatalSyntaxOrLimitError(
                        XmlSchemaErrorCode.LimitExceeded,
                        string.Create(CultureInfo.InvariantCulture, $"XML document exceeded MaxDocumentBytes ({options.MaxDocumentBytes})."),
                        totalConsumed + buffer.Length,
                        "stx-limit-max-document-bytes",
                        []);
                    break;
                }

                if (retryState.ShouldDefer(in buffer, isFinal))
                {
                    readActive = false;
                    utf8Xml.AdvanceTo(buffer.Start, buffer.End);
                    continue;
                }

                long consumed = ProcessSequenceChunk(buffer, isFinal, totalConsumed, ref readerState, state, cancellationToken);
                SequencePosition consumedPos = buffer.GetPosition(consumed);
                if (consumed > 0)
                {
                    AdvanceLineInfoOverSequence(buffer.Slice(0, consumedPos), state);
                    totalConsumed += consumed;
                }
                ReadOnlySequence<byte> remaining = consumed > 0 ? buffer.Slice(consumedPos) : buffer;
                retryState.UpdateAfterPass(in remaining, madeProgress: consumed > 0, isFinal, options.MaxDocumentBytes - totalConsumed);

                readActive = false;
                utf8Xml.AdvanceTo(consumedPos, buffer.End);

                if (isFinal)
                    break;
            }
            finally
            {
                if (readActive)
                    utf8Xml.AdvanceTo(buffer.Start);
            }
        }

        return state.Complete();
    }

    private static int ProcessChunk(
        ReadOnlySpan<byte> span,
        bool isFinal,
        long baseOffset,
        ref Utf8XmlReaderState readerState,
        StreamingValidationState state,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var reader = new Utf8XmlReader(span, isFinal, readerState);
        try
        {
            while (!state.ShouldStopEarly && reader.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                state.ConsumeToken(ref reader, span, baseOffset);
            }
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException or InvalidOperationException or NotSupportedException or OverflowException)
        {
            (XmlSchemaErrorCode code, string rule) = ClassifyReaderError(ex);
            state.RecordFatalSyntaxOrLimitError(code, ex.Message, baseOffset + reader.BytesConsumed, rule, span);
        }
        readerState = reader.CurrentState;
        return (int)reader.BytesConsumed;
    }

    private static long ProcessSequenceChunk(
        ReadOnlySequence<byte> sequence,
        bool isFinal,
        long baseOffset,
        ref Utf8XmlReaderState readerState,
        StreamingValidationState state,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ReadOnlySpan<byte> singleSpan = sequence.IsSingleSegment ? sequence.FirstSpan : [];
        var reader = new Utf8XmlReader(sequence, isFinal, readerState);
        try
        {
            while (!state.ShouldStopEarly && reader.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                state.ConsumeToken(ref reader, singleSpan, baseOffset);
            }
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException or InvalidOperationException or OverflowException)
        {
            (XmlSchemaErrorCode code, string rule) = ClassifyReaderError(ex);
            state.RecordFatalSyntaxOrLimitError(code, ex.Message, baseOffset + reader.BytesConsumed, rule, singleSpan);
        }
        readerState = reader.CurrentState;
        return reader.BytesConsumed;
    }

    private static (XmlSchemaErrorCode Code, string Rule) ClassifyReaderError(Exception ex)
    {
        if (ex is XmlProcessingException xpe &&
            xpe.FailureKind is XmlProcessingFailureKind.MaxDepthExceeded or XmlProcessingFailureKind.MaxNameLengthExceeded or XmlProcessingFailureKind.MaxAttributesExceeded or XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded)
        {
            return (XmlSchemaErrorCode.LimitExceeded, "stx-limit-reader");
        }
        return (XmlSchemaErrorCode.XmlSyntaxError, "xml-well-formed");
    }

    private static void AdvanceLineInfoOverSequence(ReadOnlySequence<byte> slice, StreamingValidationState state)
    {
        foreach (ReadOnlyMemory<byte> seg in slice)
            state.AdvanceChunkLineInfo(seg.Span);
    }

    internal static XmlSchemaValidationResult CreateLimitExceededResult(long maxBytes) =>
        new([
            new XmlSchemaValidationDiagnostic(
                XmlSchemaSeverity.Error,
                XmlSchemaErrorCode.LimitExceeded,
                string.Create(CultureInfo.InvariantCulture, $"XML document exceeded MaxDocumentBytes ({maxBytes})."),
                line: 0,
                column: 0,
                byteOffset: 0,
                path: "/",
                schemaRule: "stx-limit-max-document-bytes"),
        ]);
}
