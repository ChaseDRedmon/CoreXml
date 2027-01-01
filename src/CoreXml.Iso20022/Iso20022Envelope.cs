using System.Buffers;
using System.Text;
using System.Text.Unicode;
using CoreXml.Schema;

namespace CoreXml.Iso20022;

/// <summary>Parsed metadata from an ISO 20022 Business Application Header (<c>head.001</c>).</summary>
public sealed class Iso20022MessageHeader
{
    /// <summary>Gets the BAH namespace URI (<c>head.001.001.02</c>, <c>.03</c>, or <c>.04</c>).</summary>
    public string NamespaceUri { get; init; } = Iso20022Constants.Head001V03Namespace;

    /// <summary>Gets the BAH version suffix (<c>"02"</c>, <c>"03"</c>, or <c>"04"</c>).</summary>
    public string Version { get; init; } = "03";

    /// <summary>Gets the business message identifier (<c>BizMsgIdr</c>).</summary>
    public string BizMsgIdr { get; init; } = string.Empty;

    /// <summary>Gets the message definition identifier (<c>MsgDefIdr</c>), e.g. <c>pain.001.001.11</c>.</summary>
    public string MsgDefIdr { get; init; } = string.Empty;

    /// <summary>Gets the optional business service identifier (<c>BizSvc</c>).</summary>
    public string? BizSvc { get; init; }

    /// <summary>Gets the UTC-normalized creation timestamp (<c>CreDt</c>), if present and valid.</summary>
    public DateTimeOffset? CreationDateTimeUtc { get; init; }

    /// <summary>Gets the raw <c>CreDt</c> lexical value, if present.</summary>
    public string? RawCreationDateTime { get; init; }

    /// <summary>Gets the sending financial institution BICFI (<c>Fr/FIId/FinInstnId/BICFI</c>), if present.</summary>
    public string? FromBic { get; init; }

    /// <summary>Gets the receiving financial institution BICFI (<c>To/FIId/FinInstnId/BICFI</c>), if present.</summary>
    public string? ToBic { get; init; }

    /// <summary>Gets the optional <c>Id</c> attribute on <c>&lt;AppHdr&gt;</c>.</summary>
    public string? ElementId { get; init; }
}

/// <summary>Parsed metadata from an ISO 20022 <c>&lt;Document&gt;</c> element.</summary>
public sealed class Iso20022DocumentMetadata
{
    /// <summary>Gets the document namespace URI.</summary>
    public string NamespaceUri { get; init; } = string.Empty;

    /// <summary>Gets the ISO 20022 message family (<c>pain</c>, <c>pacs</c>, <c>camt</c>, <c>sese</c>, or <c>seev</c>).</summary>
    public Iso20022MessageFamily Family { get; init; }

    /// <summary>Gets the message definition identifier parsed from the namespace (e.g. <c>pacs.008.001.10</c>).</summary>
    public string MessageDefinitionId { get; init; } = string.Empty;

    /// <summary>Gets the optional <c>Id</c> attribute on <c>&lt;Document&gt;</c>.</summary>
    public string? ElementId { get; init; }

    /// <summary>Gets the message identifier (<c>GrpHdr/MsgId</c>), if present.</summary>
    public string? GroupMessageId { get; init; }

    /// <summary>Gets the UTC-normalized group header creation timestamp (<c>GrpHdr/CreDtTm</c>), if present.</summary>
    public DateTimeOffset? GroupCreationDateTimeUtc { get; init; }
}

/// <summary>Lightweight summary emitted per streaming transaction or entry without materializing a DOM.</summary>
public sealed class Iso20022TransactionSummary
{
    /// <summary>Gets the zero-based transaction or entry index within the document.</summary>
    public long Index { get; init; }

    /// <summary>Gets the transaction end-to-end identifier (<c>EndToEndId</c>), if present.</summary>
    public string? EndToEndId { get; init; }

    /// <summary>Gets the exact lexical amount string (<c>InstdAmt</c>, <c>IntrBkSttlmAmt</c>, or <c>Amt</c>).</summary>
    public string? Amount { get; init; }

    /// <summary>Gets the ISO 4217 currency code (<c>@Ccy</c>).</summary>
    public string? Currency { get; init; }

    /// <summary>Gets the optional external purpose code (<c>Purp/Cd</c>).</summary>
    public string? PurposeCode { get; init; }
}

/// <summary>Options controlling bounded streaming ISO 20022 envelope validation.</summary>
public sealed class Iso20022EnvelopeValidationOptions
{
    /// <summary>Gets the default validation options (Extended UTF-8, offline default code lists, strict critical-element checks).</summary>
    public static Iso20022EnvelopeValidationOptions Default { get; } = new();

    /// <summary>Gets or initializes the character set enforced on text fields. Defaults to <see cref="Iso20022CharacterSet.ExtendedUtf8"/>.</summary>
    public Iso20022CharacterSet CharacterSet { get; init; } = Iso20022CharacterSet.ExtendedUtf8;

    /// <summary>Gets or initializes whether CR/LF newlines are permitted inside <c>AdrLine</c> multiline address fields. Defaults to <see langword="true"/>.</summary>
    public bool AllowMultilineAddressFields { get; init; } = true;

    /// <summary>Gets or initializes the offline immutable code list snapshot used for ISO 4217 and external code checks.</summary>
    public Iso20022CodeListProvider CodeListProvider
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value;
        }
    } = Iso20022CodeListProvider.Default;

    /// <summary>Gets or initializes the decimal validation options applied to amount elements.</summary>
    public Iso20022DecimalOptions DecimalOptions
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value;
        }
    } = Iso20022DecimalOptions.ActiveCurrencyAndAmount;

    /// <summary>
    /// Gets or initializes an optional precompiled offline XSD 1.0 schema.
    /// Compile schemas using <see cref="XmlSchemaCompilationOptions.Resolver"/> with an offline
    /// <see cref="IXmlSchemaResolver"/> (for example <see cref="DictionaryXmlSchemaResolver"/> or a future
    /// <c>CoreXml.Catalogs</c> resolver) to ensure zero network lookups.
    /// </summary>
    public XmlCompiledSchema? CompiledSchema { get; init; }

    /// <summary>Gets or initializes optional XSD 1.0 validation options used when <see cref="CompiledSchema"/> is set.</summary>
    public XmlSchemaValidationOptions? SchemaValidationOptions { get; init; }

    /// <summary>Gets or initializes the maximum envelope byte length. Defaults to 256 MiB.</summary>
    public long MaxDocumentBytes
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            field = value;
        }
    } = 256L * 1024 * 1024;

    /// <summary>Gets or initializes the maximum XML element nesting depth. Defaults to 64.</summary>
    public int MaxDepth
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            field = value;
        }
    } = 64;

    /// <summary>Gets or initializes the maximum number of diagnostics collected before early stop. Defaults to 64.</summary>
    public int MaxDiagnostics
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            field = value;
        }
    } = 64;

    /// <summary>Gets or initializes whether strict currency/decimal checks run on amount elements. Defaults to <see langword="true"/>.</summary>
    public bool ValidateDecimals { get; init; } = true;

    /// <summary>Gets or initializes whether explicit-timezone UTC validation runs on <c>CreDt</c>/<c>CreDtTm</c>. Defaults to <see langword="true"/>.</summary>
    public bool ValidateDateTimeTimezone { get; init; } = true;

    /// <summary>Gets or initializes whether character-set validation runs on element text. Defaults to <see langword="true"/>.</summary>
    public bool ValidateCharacterSet { get; init; } = true;

    /// <summary>Gets or initializes whether offline external code list checks run. Defaults to <see langword="true"/>.</summary>
    public bool ValidateCodeLists { get; init; } = true;

    /// <summary>Gets or initializes whether <c>AppHdr/MsgDefIdr</c> must match the <c>&lt;Document&gt;</c> namespace definition ID. Defaults to <see langword="true"/>.</summary>
    public bool RequireMsgDefIdrMatch { get; init; } = true;

    /// <summary>Gets or initializes whether an optional <c>&lt;ds:Signature&gt;</c> child element is allowed directly inside the envelope root. Defaults to <see langword="true"/>.</summary>
    public bool AllowSignatureElement { get; init; } = true;

    /// <summary>Gets or initializes optional extra critical element local names where comments and PIs are prohibited.</summary>
    public IReadOnlySet<string>? AdditionalCriticalElements { get; init; }

    internal bool IsCriticalElement(string localName) =>
        Iso20022Constants.DefaultCriticalElements.Contains(localName) ||
        (AdditionalCriticalElements is not null && AdditionalCriticalElements.Contains(localName));
}

/// <summary>Result produced by streaming ISO 20022 envelope validation.</summary>
public sealed class Iso20022EnvelopeValidationResult
{
    /// <summary>Gets whether the envelope passed all structural, encoding, charset, decimal, datetime, code-list, and schema checks.</summary>
    public bool IsValid => Diagnostics.Count == 0;

    /// <summary>Gets the parsed <c>&lt;AppHdr&gt;</c> metadata, if present.</summary>
    public Iso20022MessageHeader? Header { get; }

    /// <summary>Gets the parsed <c>&lt;Document&gt;</c> metadata, if present.</summary>
    public Iso20022DocumentMetadata? Document { get; }

    /// <summary>Gets the number of streaming transactions/entries observed (<c>CdtTrfTxInf</c>, <c>Ntry</c>, or <c>Tx</c>).</summary>
    public long TransactionCount { get; }

    /// <summary>Gets the total UTF-8 bytes consumed from the input.</summary>
    public long BytesConsumed { get; }

    /// <summary>Gets all non-sensitive diagnostics recorded during validation.</summary>
    public IReadOnlyList<Iso20022ValidationDiagnostic> Diagnostics { get; }

    internal Iso20022EnvelopeValidationResult(
        Iso20022MessageHeader? header,
        Iso20022DocumentMetadata? document,
        long transactionCount,
        long bytesConsumed,
        IReadOnlyList<Iso20022ValidationDiagnostic> diagnostics)
    {
        Header = header;
        Document = document;
        TransactionCount = transactionCount;
        BytesConsumed = bytesConsumed;
        Diagnostics = diagnostics;
    }
}

/// <summary>
/// Bounded-memory streaming ISO 20022 Business Message envelope validator built directly over <see cref="Utf8XmlReader"/>.
/// Never materializes a DOM and enforces strict UTF-8 without BOM, namespace pairing, critical-element hardening,
/// FIN-X/Extended UTF-8 character sets, exact decimals, mandatory timezone timestamps, offline code lists, and optional XSD 1.0 schemas.
/// </summary>
public static class Iso20022EnvelopeReader
{
    private const int StreamBufferSize = 64 * 1024;

    /// <summary>Validates a UTF-8 ISO 20022 envelope span in bounded memory.</summary>
    public static Iso20022EnvelopeValidationResult ValidateEnvelope(
        ReadOnlySpan<byte> utf8Xml,
        Iso20022EnvelopeValidationOptions? options = null,
        Action<Iso20022TransactionSummary>? onTransaction = null)
    {
        Iso20022EnvelopeValidationOptions opts = options ?? Iso20022EnvelopeValidationOptions.Default;
        if (utf8Xml.Length > opts.MaxDocumentBytes)
        {
            return new Iso20022EnvelopeValidationResult(
                null,
                null,
                0,
                0,
                [new(Iso20022ErrorCode.LimitExceeded, "ISO 20022 envelope exceeds MaxDocumentBytes.")]);
        }

        Iso20022ValidationDiagnostic? preambleError = Iso20022Utf8Guard.ValidatePreamble(utf8Xml);
        if (preambleError is not null)
            return new Iso20022EnvelopeValidationResult(null, null, 0, 0, [preambleError]);

        using var state = new EnvelopeScanState(opts, onTransaction);
        var readerOptions = new Utf8XmlReaderOptions
        {
            MaxDepth = opts.MaxDepth,
            SkipComments = false,
            SkipProcessingInstructions = false,
        };
        var reader = new Utf8XmlReader(utf8Xml, isFinalBlock: true, state: new Utf8XmlReaderState(readerOptions));

        try
        {
            while (!state.Stopped && reader.Read())
                state.ConsumeToken(ref reader);
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException or InvalidOperationException &&
                                   !ReferenceEquals(ex, state.CallbackException))
        {
            state.RecordReaderException(ex);
        }

        Iso20022EnvelopeValidationResult result = state.Complete(utf8Xml.Length);

        // Optional offline XSD 1.0 validation (skipped on fatal syntax/DTD/limit errors)
        if (opts.CompiledSchema is not null && !state.HasFatalError && state.Diagnostics.Count < opts.MaxDiagnostics)
        {
            XmlSchemaValidationResult xsdResult = opts.CompiledSchema.Validate(utf8Xml, opts.SchemaValidationOptions);
            if (!xsdResult.IsValid)
            {
                foreach (XmlSchemaValidationDiagnostic d in xsdResult.Diagnostics)
                {
                    if (state.Diagnostics.Count >= opts.MaxDiagnostics)
                        break;
                    state.Diagnostics.Add(new Iso20022ValidationDiagnostic(
                        Iso20022ErrorCode.SchemaValidationFailed,
                        $"XSD [{d.ErrorCode}]: {d.Message}",
                        d.Path));
                }
            }
        }

        return result;
    }

    /// <summary>Streams and validates a UTF-8 ISO 20022 envelope from a <see cref="Stream"/> without buffering the entire payload or closing the stream.</summary>
    /// <remarks>When <see cref="Iso20022EnvelopeValidationOptions.CompiledSchema"/> is configured, <paramref name="utf8Stream"/> must be seekable; non-seekable streams fail closed with <see cref="NotSupportedException"/>.</remarks>
    public static Iso20022EnvelopeValidationResult ValidateEnvelope(
        Stream utf8Stream,
        Iso20022EnvelopeValidationOptions? options = null,
        Action<Iso20022TransactionSummary>? onTransaction = null)
    {
        ArgumentNullException.ThrowIfNull(utf8Stream);
        Iso20022EnvelopeValidationOptions opts = options ?? Iso20022EnvelopeValidationOptions.Default;

        if (opts.CompiledSchema is not null)
        {
            if (!utf8Stream.CanSeek)
            {
                throw new NotSupportedException(
                    "Non-seekable streams cannot be validated with Iso20022EnvelopeValidationOptions.CompiledSchema in two passes. " +
                    "Use a seekable Stream, buffer to ReadOnlySpan<byte>, or validate with XmlCompiledSchema.ValidateAsync directly.");
            }

            long startPos = utf8Stream.Position;
            Iso20022EnvelopeValidationResult envelopeResult = ValidateStreamCore(utf8Stream, opts, onTransaction, out bool hasFatalError);
            if (!hasFatalError && envelopeResult.Diagnostics.Count < opts.MaxDiagnostics)
            {
                utf8Stream.Position = startPos;
                var combined = new List<Iso20022ValidationDiagnostic>(envelopeResult.Diagnostics);
                XmlSchemaValidationResult xsdResult = opts.CompiledSchema.Validate(utf8Stream, opts.SchemaValidationOptions);
                if (!xsdResult.IsValid)
                {
                    foreach (XmlSchemaValidationDiagnostic d in xsdResult.Diagnostics)
                    {
                        if (combined.Count >= opts.MaxDiagnostics)
                            break;
                        combined.Add(new Iso20022ValidationDiagnostic(
                            Iso20022ErrorCode.SchemaValidationFailed,
                            $"XSD [{d.ErrorCode}]: {d.Message}",
                            d.Path));
                    }
                    return new Iso20022EnvelopeValidationResult(
                        envelopeResult.Header,
                        envelopeResult.Document,
                        envelopeResult.TransactionCount,
                        envelopeResult.BytesConsumed,
                        combined);
                }
            }
            return envelopeResult;
        }

        return ValidateStreamCore(utf8Stream, opts, onTransaction, out _);
    }

    /// <summary>Asynchronously streams and validates a UTF-8 ISO 20022 envelope from a <see cref="Stream"/> without closing it.</summary>
    /// <remarks>When <see cref="Iso20022EnvelopeValidationOptions.CompiledSchema"/> is configured, <paramref name="utf8Stream"/> must be seekable; non-seekable streams fail closed with <see cref="NotSupportedException"/>.</remarks>
    public static async ValueTask<Iso20022EnvelopeValidationResult> ValidateEnvelopeAsync(
        Stream utf8Stream,
        Iso20022EnvelopeValidationOptions? options = null,
        Action<Iso20022TransactionSummary>? onTransaction = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Stream);
        Iso20022EnvelopeValidationOptions opts = options ?? Iso20022EnvelopeValidationOptions.Default;
        if (opts.CompiledSchema is not null && !utf8Stream.CanSeek)
        {
            throw new NotSupportedException(
                "Non-seekable streams cannot be validated with Iso20022EnvelopeValidationOptions.CompiledSchema in two passes. " +
                "Use a seekable Stream, buffer to ReadOnlySpan<byte>, or validate with XmlCompiledSchema.ValidateAsync directly.");
        }

        long startPos = opts.CompiledSchema is not null ? utf8Stream.Position : -1;

        using var state = new EnvelopeScanState(opts, onTransaction);
        var readerOptions = new Utf8XmlReaderOptions
        {
            MaxDepth = opts.MaxDepth,
            SkipComments = false,
            SkipProcessingInstructions = false,
        };
        var readerState = new Utf8XmlReaderState(readerOptions);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(StreamBufferSize);
        int buffered = 0;
        long totalConsumed = 0;
        bool preambleChecked = false;

        try
        {
            while (!state.Stopped)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (buffered == buffer.Length)
                {
                    if (buffer.Length >= opts.MaxDocumentBytes || buffer.Length >= 4 * 1024 * 1024)
                    {
                        state.AddFatalDiagnostic(Iso20022ErrorCode.LimitExceeded, "Single XML token exceeds streaming buffer limit.");
                        break;
                    }
                    byte[] grown = ArrayPool<byte>.Shared.Rent(Math.Min(buffer.Length * 2, 4 * 1024 * 1024));
                    buffer.AsSpan(0, buffered).CopyTo(grown);
                    CoreXml.Internal.ZeroingArrayPool.Return(buffer);
                    buffer = grown;
                }

                int read = await utf8Stream.ReadAsync(buffer.AsMemory(buffered, buffer.Length - buffered), cancellationToken).ConfigureAwait(false);
                bool isFinal = read == 0;
                buffered += read;

                if (totalConsumed + buffered > opts.MaxDocumentBytes)
                {
                    state.AddFatalDiagnostic(Iso20022ErrorCode.LimitExceeded, "ISO 20022 envelope exceeds MaxDocumentBytes.");
                    break;
                }

                if (!preambleChecked && (buffered >= 256 || isFinal))
                {
                    preambleChecked = true;
                    Iso20022ValidationDiagnostic? err = Iso20022Utf8Guard.ValidatePreamble(buffer.AsSpan(0, buffered));
                    if (err is not null)
                    {
                        state.MarkFatal();
                        state.Diagnostics.Add(err);
                        break;
                    }
                }

                if (!preambleChecked)
                    continue;

                int consumed = ProcessChunk(buffer.AsSpan(0, buffered), isFinal, ref readerState, state);
                totalConsumed += consumed;
                if (consumed > 0)
                {
                    int remaining = buffered - consumed;
                    if (remaining > 0)
                        Buffer.BlockCopy(buffer, consumed, buffer, 0, remaining);
                    buffered = remaining;
                }

                if (isFinal)
                    break;
            }
        }
        finally
        {
            CoreXml.Internal.ZeroingArrayPool.Return(buffer);
        }

        Iso20022EnvelopeValidationResult result = state.Complete(totalConsumed);
        if (opts.CompiledSchema is not null && !state.HasFatalError && startPos >= 0 && result.Diagnostics.Count < opts.MaxDiagnostics)
        {
            utf8Stream.Position = startPos;
            XmlSchemaValidationResult xsdResult = await opts.CompiledSchema.ValidateAsync(utf8Stream, opts.SchemaValidationOptions, cancellationToken).ConfigureAwait(false);
            if (!xsdResult.IsValid)
            {
                var combined = new List<Iso20022ValidationDiagnostic>(result.Diagnostics);
                foreach (XmlSchemaValidationDiagnostic d in xsdResult.Diagnostics)
                {
                    if (combined.Count >= opts.MaxDiagnostics)
                        break;
                    combined.Add(new Iso20022ValidationDiagnostic(
                        Iso20022ErrorCode.SchemaValidationFailed,
                        $"XSD [{d.ErrorCode}]: {d.Message}",
                        d.Path));
                }
                return new Iso20022EnvelopeValidationResult(result.Header, result.Document, result.TransactionCount, result.BytesConsumed, combined);
            }
        }

        return result;
    }

    private static Iso20022EnvelopeValidationResult ValidateStreamCore(
        Stream utf8Stream,
        Iso20022EnvelopeValidationOptions opts,
        Action<Iso20022TransactionSummary>? onTransaction,
        out bool hasFatalError)
    {
        using var state = new EnvelopeScanState(opts, onTransaction);
        var readerOptions = new Utf8XmlReaderOptions
        {
            MaxDepth = opts.MaxDepth,
            SkipComments = false,
            SkipProcessingInstructions = false,
        };
        var readerState = new Utf8XmlReaderState(readerOptions);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(StreamBufferSize);
        int buffered = 0;
        long totalConsumed = 0;
        bool preambleChecked = false;

        try
        {
            while (!state.Stopped)
            {
                if (buffered == buffer.Length)
                {
                    if (buffer.Length >= opts.MaxDocumentBytes || buffer.Length >= 4 * 1024 * 1024)
                    {
                        state.AddFatalDiagnostic(Iso20022ErrorCode.LimitExceeded, "Single XML token exceeds streaming buffer limit.");
                        break;
                    }
                    byte[] grown = ArrayPool<byte>.Shared.Rent(Math.Min(buffer.Length * 2, 4 * 1024 * 1024));
                    buffer.AsSpan(0, buffered).CopyTo(grown);
                    CoreXml.Internal.ZeroingArrayPool.Return(buffer);
                    buffer = grown;
                }

                int read = utf8Stream.Read(buffer, buffered, buffer.Length - buffered);
                bool isFinal = read == 0;
                buffered += read;

                if (totalConsumed + buffered > opts.MaxDocumentBytes)
                {
                    state.AddFatalDiagnostic(Iso20022ErrorCode.LimitExceeded, "ISO 20022 envelope exceeds MaxDocumentBytes.");
                    break;
                }

                if (!preambleChecked && (buffered >= 256 || isFinal))
                {
                    preambleChecked = true;
                    Iso20022ValidationDiagnostic? err = Iso20022Utf8Guard.ValidatePreamble(buffer.AsSpan(0, buffered));
                    if (err is not null)
                    {
                        state.MarkFatal();
                        state.Diagnostics.Add(err);
                        break;
                    }
                }

                if (!preambleChecked)
                    continue;

                int consumed = ProcessChunk(buffer.AsSpan(0, buffered), isFinal, ref readerState, state);
                totalConsumed += consumed;
                if (consumed > 0)
                {
                    int remaining = buffered - consumed;
                    if (remaining > 0)
                        Buffer.BlockCopy(buffer, consumed, buffer, 0, remaining);
                    buffered = remaining;
                }

                if (isFinal)
                    break;
            }
        }
        finally
        {
            CoreXml.Internal.ZeroingArrayPool.Return(buffer);
        }

        hasFatalError = state.HasFatalError;
        return state.Complete(totalConsumed);
    }

    private static int ProcessChunk(
        ReadOnlySpan<byte> span,
        bool isFinal,
        ref Utf8XmlReaderState readerState,
        EnvelopeScanState state)
    {
        var reader = new Utf8XmlReader(span, isFinal, readerState);
        try
        {
            while (!state.Stopped && reader.Read())
                state.ConsumeToken(ref reader);
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException or InvalidOperationException &&
                                   !ReferenceEquals(ex, state.CallbackException))
        {
            state.RecordReaderException(ex);
        }
        readerState = reader.CurrentState;
        return (int)reader.BytesConsumed;
    }

    internal readonly record struct EnvelopeStructureInfo(
        string RootLocalName,
        string RootNamespaceUri,
        string AppHdrNamespaceUri,
        string AppHdrVersion,
        string? AppHdrId,
        string DocumentNamespaceUri,
        Iso20022MessageFamily DocumentFamily,
        string DocumentMessageDefId,
        string? DocumentId,
        int SignatureCount,
        bool HasSignature);

    internal static EnvelopeStructureInfo InspectEnvelopeStructure(
        ReadOnlySpan<byte> utf8Xml,
        Iso20022EnvelopeValidationOptions options,
        bool treatDuplicateDocumentAsInjection = false)
    {
        Iso20022Utf8Guard.EnsureValidPreamble(utf8Xml);
        using var state = new EnvelopeScanState(options, onTransaction: null, trackStructureOnly: true, treatDuplicateDocumentAsInjection);
        var readerOptions = new Utf8XmlReaderOptions
        {
            MaxDepth = options.MaxDepth,
            SkipComments = false,
            SkipProcessingInstructions = false,
        };
        var reader = new Utf8XmlReader(utf8Xml, isFinalBlock: true, state: new Utf8XmlReaderState(readerOptions));
        try
        {
            while (!state.Stopped && reader.Read())
                state.ConsumeToken(ref reader);
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException or InvalidOperationException &&
                                   !ReferenceEquals(ex, state.CallbackException))
        {
            state.RecordReaderException(ex);
        }

        Iso20022EnvelopeValidationResult res = state.Complete(utf8Xml.Length);
        if (!res.IsValid)
            throw Iso20022ValidationException.FromDiagnostic(res.Diagnostics[0]);

        return new EnvelopeStructureInfo(
            state.RootLocalName!,
            state.RootNamespaceUri ?? string.Empty,
            state.AppHdrNamespaceUri!,
            state.AppHdrVersion!,
            state.AppHdrId,
            state.DocumentNamespaceUri!,
            state.DocumentFamily,
            state.DocumentMessageDefId!,
            state.DocumentId,
            state.SignatureCount,
            state.SignatureCount > 0);
    }

    private sealed class EnvelopeScanState : IDisposable
    {
        private enum KnownElement : byte
        {
            Other = 0,
            // Non-critical structural & context elements
            AppHdr,
            Document,
            Signature,
            CdtTrfTxInf,
            Ntry,
            Tx,
            Fr,
            To,
            GrpHdr,
            Purp,
            CtgyPurp,
            Rsn,
            ClrSysId,
            Tp,
            ChrgsInf,
            Chrg,
            ChrgTp,
            AdrLine,
            // Contiguous range matching Iso20022Constants.DefaultCriticalElements (28 names)
            BizMsgIdr,
            MsgDefIdr,
            BizSvc,
            CreDt,
            BICFI,
            BIC,
            Ccy,
            InstdAmt,
            IntrBkSttlmAmt,
            Amt,
            EqvtAmt,
            CtrlSum,
            IBAN,
            Id,
            EndToEndId,
            TxId,
            UETR,
            InstrId,
            MsgId,
            NbOfTxs,
            SttlmDt,
            CreDtTm,
            ReqdExctnDt,
            ChrgBr,
            LEI,
            MmbId,
            Cd,
            Prtry,
        }

        private static bool IsDefaultCritical(KnownElement kind) => kind >= KnownElement.BizMsgIdr;

        private static KnownElement ClassifyElement(ReadOnlySpan<byte> localName)
        {
            switch (localName.Length)
            {
                case 2:
                    if (localName.SequenceEqual("Cd"u8)) return KnownElement.Cd;
                    if (localName.SequenceEqual("Fr"u8)) return KnownElement.Fr;
                    if (localName.SequenceEqual("Id"u8)) return KnownElement.Id;
                    if (localName.SequenceEqual("To"u8)) return KnownElement.To;
                    if (localName.SequenceEqual("Tp"u8)) return KnownElement.Tp;
                    if (localName.SequenceEqual("Tx"u8)) return KnownElement.Tx;
                    break;
                case 3:
                    if (localName.SequenceEqual("Amt"u8)) return KnownElement.Amt;
                    if (localName.SequenceEqual("BIC"u8)) return KnownElement.BIC;
                    if (localName.SequenceEqual("Ccy"u8)) return KnownElement.Ccy;
                    if (localName.SequenceEqual("LEI"u8)) return KnownElement.LEI;
                    if (localName.SequenceEqual("Rsn"u8)) return KnownElement.Rsn;
                    break;
                case 4:
                    if (localName.SequenceEqual("Chrg"u8)) return KnownElement.Chrg;
                    if (localName.SequenceEqual("IBAN"u8)) return KnownElement.IBAN;
                    if (localName.SequenceEqual("Ntry"u8)) return KnownElement.Ntry;
                    if (localName.SequenceEqual("Purp"u8)) return KnownElement.Purp;
                    if (localName.SequenceEqual("TxId"u8)) return KnownElement.TxId;
                    if (localName.SequenceEqual("UETR"u8)) return KnownElement.UETR;
                    break;
                case 5:
                    if (localName.SequenceEqual("BICFI"u8)) return KnownElement.BICFI;
                    if (localName.SequenceEqual("CreDt"u8)) return KnownElement.CreDt;
                    if (localName.SequenceEqual("MmbId"u8)) return KnownElement.MmbId;
                    if (localName.SequenceEqual("MsgId"u8)) return KnownElement.MsgId;
                    if (localName.SequenceEqual("Prtry"u8)) return KnownElement.Prtry;
                    break;
                case 6:
                    if (localName.SequenceEqual("AppHdr"u8)) return KnownElement.AppHdr;
                    if (localName.SequenceEqual("BizSvc"u8)) return KnownElement.BizSvc;
                    if (localName.SequenceEqual("ChrgBr"u8)) return KnownElement.ChrgBr;
                    if (localName.SequenceEqual("ChrgTp"u8)) return KnownElement.ChrgTp;
                    if (localName.SequenceEqual("GrpHdr"u8)) return KnownElement.GrpHdr;
                    break;
                case 7:
                    if (localName.SequenceEqual("AdrLine"u8)) return KnownElement.AdrLine;
                    if (localName.SequenceEqual("CreDtTm"u8)) return KnownElement.CreDtTm;
                    if (localName.SequenceEqual("CtrlSum"u8)) return KnownElement.CtrlSum;
                    if (localName.SequenceEqual("EqvtAmt"u8)) return KnownElement.EqvtAmt;
                    if (localName.SequenceEqual("InstrId"u8)) return KnownElement.InstrId;
                    if (localName.SequenceEqual("NbOfTxs"u8)) return KnownElement.NbOfTxs;
                    if (localName.SequenceEqual("SttlmDt"u8)) return KnownElement.SttlmDt;
                    break;
                case 8:
                    if (localName.SequenceEqual("ChrgsInf"u8)) return KnownElement.ChrgsInf;
                    if (localName.SequenceEqual("ClrSysId"u8)) return KnownElement.ClrSysId;
                    if (localName.SequenceEqual("CtgyPurp"u8)) return KnownElement.CtgyPurp;
                    if (localName.SequenceEqual("Document"u8)) return KnownElement.Document;
                    if (localName.SequenceEqual("InstdAmt"u8)) return KnownElement.InstdAmt;
                    break;
                case 9:
                    if (localName.SequenceEqual("BizMsgIdr"u8)) return KnownElement.BizMsgIdr;
                    if (localName.SequenceEqual("MsgDefIdr"u8)) return KnownElement.MsgDefIdr;
                    if (localName.SequenceEqual("Signature"u8)) return KnownElement.Signature;
                    break;
                case 10:
                    if (localName.SequenceEqual("EndToEndId"u8)) return KnownElement.EndToEndId;
                    break;
                case 11:
                    if (localName.SequenceEqual("CdtTrfTxInf"u8)) return KnownElement.CdtTrfTxInf;
                    if (localName.SequenceEqual("ReqdExctnDt"u8)) return KnownElement.ReqdExctnDt;
                    break;
                case 14:
                    if (localName.SequenceEqual("IntrBkSttlmAmt"u8)) return KnownElement.IntrBkSttlmAmt;
                    break;
            }
            return KnownElement.Other;
        }

        private static string GetKnownElementName(KnownElement kind) => kind switch
        {
            KnownElement.AppHdr => "AppHdr",
            KnownElement.Document => "Document",
            KnownElement.Signature => "Signature",
            KnownElement.CdtTrfTxInf => "CdtTrfTxInf",
            KnownElement.Ntry => "Ntry",
            KnownElement.Tx => "Tx",
            KnownElement.Fr => "Fr",
            KnownElement.To => "To",
            KnownElement.GrpHdr => "GrpHdr",
            KnownElement.Purp => "Purp",
            KnownElement.CtgyPurp => "CtgyPurp",
            KnownElement.Rsn => "Rsn",
            KnownElement.ClrSysId => "ClrSysId",
            KnownElement.Tp => "Tp",
            KnownElement.ChrgsInf => "ChrgsInf",
            KnownElement.Chrg => "Chrg",
            KnownElement.ChrgTp => "ChrgTp",
            KnownElement.AdrLine => "AdrLine",
            KnownElement.BizMsgIdr => "BizMsgIdr",
            KnownElement.MsgDefIdr => "MsgDefIdr",
            KnownElement.BizSvc => "BizSvc",
            KnownElement.CreDt => "CreDt",
            KnownElement.BICFI => "BICFI",
            KnownElement.BIC => "BIC",
            KnownElement.Ccy => "Ccy",
            KnownElement.InstdAmt => "InstdAmt",
            KnownElement.IntrBkSttlmAmt => "IntrBkSttlmAmt",
            KnownElement.Amt => "Amt",
            KnownElement.EqvtAmt => "EqvtAmt",
            KnownElement.CtrlSum => "CtrlSum",
            KnownElement.IBAN => "IBAN",
            KnownElement.Id => "Id",
            KnownElement.EndToEndId => "EndToEndId",
            KnownElement.TxId => "TxId",
            KnownElement.UETR => "UETR",
            KnownElement.InstrId => "InstrId",
            KnownElement.MsgId => "MsgId",
            KnownElement.NbOfTxs => "NbOfTxs",
            KnownElement.SttlmDt => "SttlmDt",
            KnownElement.CreDtTm => "CreDtTm",
            KnownElement.ReqdExctnDt => "ReqdExctnDt",
            KnownElement.ChrgBr => "ChrgBr",
            KnownElement.LEI => "LEI",
            KnownElement.MmbId => "MmbId",
            KnownElement.Cd => "Cd",
            KnownElement.Prtry => "Prtry",
            _ => string.Empty,
        };

        private readonly Iso20022EnvelopeValidationOptions _options;
        private readonly Action<Iso20022TransactionSummary>? _onTransaction;
        private readonly bool _trackStructureOnly;
        private readonly bool _treatDuplicateDocumentAsInjection;

        private readonly Utf8XmlNamespaceResolver _nsResolver = new();
        private readonly List<ElementFrame> _stack = [with(16)];
        private readonly XmlPooledBufferWriter _pendingPrefixBytes = new(initialCapacity: 64, zeroBuffersOnDispose: true);
        private readonly XmlPooledBufferWriter _pendingLocalBytes = new(initialCapacity: 64, zeroBuffersOnDispose: true);
        private byte[]? _unknownNameArena;
        private int _unknownNameArenaUsed;
        private bool _inStartTag;
        private KnownElement _pendingKind;
        private bool _pendingHasLocalBytes;
        private string? _pendingIdValue;
        private string? _pendingCcyValue;

        // Current UTF-8 text accumulator (bounded & zeroed to prevent memory exhaustion and sensitive data retention)
        private const int MaxElementTextChars = 256 * 1024;
        private readonly XmlPooledBufferWriter _textUtf8 = new(initialCapacity: 256, zeroBuffersOnDispose: true);
        private int _textCharCount;
        private bool _fatal;
        private int _criticalDepthCount;
        private bool _inAppHdr;
        private bool _inDocument;
        private bool _inSignature;
        private int _appHdrCount;
        private int _documentCount;

        // Header metadata fields
        private bool _hasBizMsgIdr;
        private bool _hasMsgDefIdr;
        private bool _hasCreDt;
        private string _bizMsgIdr = string.Empty;
        private string _msgDefIdr = string.Empty;
        private string? _bizSvc;
        private string? _rawCreDt;
        private DateTimeOffset? _creDtUtc;
        private string? _fromBic;
        private string? _toBic;

        // Document metadata fields
        private string? _grpMsgId;
        private DateTimeOffset? _grpCreDtTmUtc;

        // Transaction streaming fields
        private bool _inTransaction;
        private int _txDepth;
        private long _txCount;
        private string? _txEndToEndId;
        private string? _txAmount;
        private string? _txCurrency;
        private string? _txPurposeCode;

        public string? RootLocalName { get; private set; }
        public string? RootNamespaceUri { get; private set; }
        public string? AppHdrNamespaceUri { get; private set; }
        public string? AppHdrVersion { get; private set; }
        public string? AppHdrId { get; private set; }
        public string? DocumentNamespaceUri { get; private set; }
        public Iso20022MessageFamily DocumentFamily { get; private set; }
        public string? DocumentMessageDefId { get; private set; }
        public string? DocumentId { get; private set; }
        public int SignatureCount { get; private set; }
        public List<Iso20022ValidationDiagnostic> Diagnostics { get; } = [];
        public Exception? CallbackException { get; private set; }
        public bool HasFatalError => _fatal;
        public bool Stopped => _fatal || Diagnostics.Count >= _options.MaxDiagnostics;

        public EnvelopeScanState(
            Iso20022EnvelopeValidationOptions options,
            Action<Iso20022TransactionSummary>? onTransaction,
            bool trackStructureOnly = false,
            bool treatDuplicateDocumentAsInjection = false)
        {
            _options = options;
            _onTransaction = onTransaction;
            _trackStructureOnly = trackStructureOnly;
            _treatDuplicateDocumentAsInjection = treatDuplicateDocumentAsInjection;
        }

        public void ConsumeToken(ref Utf8XmlReader reader)
        {
            if (Stopped)
                return;

            XmlTokenType token = reader.TokenType;
            if (_inStartTag && token != XmlTokenType.Attribute)
                CommitStartTag();

            if (Stopped)
                return;

            switch (token)
            {
                case XmlTokenType.StartElement:
                    _inStartTag = true;
                    _nsResolver.PushScope();
                    _pendingPrefixBytes.Reset();
                    ReadOnlySpan<byte> pfx = reader.PrefixSpan;
                    if (!pfx.IsEmpty)
                    {
                        pfx.CopyTo(_pendingPrefixBytes.GetSpan(pfx.Length));
                        _pendingPrefixBytes.Advance(pfx.Length);
                    }
                    ReadOnlySpan<byte> localSpan = reader.LocalNameSpan;
                    _pendingKind = ClassifyElement(localSpan);
                    _pendingLocalBytes.Reset();
                    if (_pendingKind == KnownElement.Other || _stack.Count <= 1 || _options.AdditionalCriticalElements is { Count: > 0 })
                    {
                        if (!localSpan.IsEmpty)
                        {
                            localSpan.CopyTo(_pendingLocalBytes.GetSpan(localSpan.Length));
                            _pendingLocalBytes.Advance(localSpan.Length);
                        }
                        _pendingHasLocalBytes = true;
                    }
                    else
                    {
                        _pendingHasLocalBytes = false;
                    }
                    _pendingIdValue = null;
                    _pendingCcyValue = null;
                    break;

                case XmlTokenType.Attribute:
                    ReadOnlySpan<byte> ap = reader.PrefixSpan;
                    ReadOnlySpan<byte> al = reader.LocalNameSpan;
                    if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(ap, al, out ReadOnlySpan<byte> declaredPrefix))
                        _nsResolver.DeclareAttributeValue(declaredPrefix, ref reader);
                    else if (_stack.Count == 1 && ap.IsEmpty && al.SequenceEqual("Id"u8))
                        _pendingIdValue = reader.GetString();
                    else if (ap.IsEmpty && al.SequenceEqual("Ccy"u8))
                        _pendingCcyValue = reader.GetString();
                    break;

                case XmlTokenType.EndElement:
                    OnEndElement();
                    break;

                case XmlTokenType.Text:
                case XmlTokenType.CData:
                    if (!_inSignature && _stack.Count > 0)
                    {
                        if (!reader.ValueIsEscaped && !reader.HasValueSequence)
                        {
                            ReadOnlySpan<byte> span = reader.ValueSpan;
                            int charCount = Ascii.IsValid(span) ? span.Length : Encoding.UTF8.GetCharCount(span);
                            if (_textCharCount + charCount > MaxElementTextChars)
                            {
                                AddFatalDiagnostic(Iso20022ErrorCode.LimitExceeded, "Element text exceeds maximum permitted length.");
                                return;
                            }
                            if (!span.IsEmpty)
                            {
                                span.CopyTo(_textUtf8.GetSpan(span.Length));
                                _textUtf8.Advance(span.Length);
                                _textCharCount += charCount;
                            }
                        }
                        else
                        {
                            string chunk = reader.GetString();
                            if (_textCharCount + chunk.Length > MaxElementTextChars)
                            {
                                AddFatalDiagnostic(Iso20022ErrorCode.LimitExceeded, "Element text exceeds maximum permitted length.");
                                return;
                            }
                            if (chunk.Length > 0)
                            {
                                int maxBytes = Encoding.UTF8.GetMaxByteCount(chunk.Length);
                                if (Utf8.FromUtf16(chunk.AsSpan(), _textUtf8.GetSpan(maxBytes), out _, out int written, replaceInvalidSequences: false) != OperationStatus.Done)
                                {
                                    AddFatalDiagnostic(Iso20022ErrorCode.InvalidUtf8, "Invalid UTF-16 surrogate in XML text.");
                                    return;
                                }
                                _textUtf8.Advance(written);
                                _textCharCount += chunk.Length;
                            }
                        }
                    }
                    break;

                case XmlTokenType.Comment:
                case XmlTokenType.ProcessingInstruction:
                    if (_criticalDepthCount > 0)
                    {
                        AddDiagnostic(
                            Iso20022ErrorCode.ForbiddenNodeInCriticalElement,
                            token == XmlTokenType.Comment
                                ? "XML comment is prohibited inside a critical ISO 20022 element."
                                : "XML processing instruction is prohibited inside a critical ISO 20022 element.");
                    }
                    break;
            }
        }

        private int AppendUnknownName(ReadOnlySpan<byte> utf8)
        {
            if (utf8.IsEmpty) return 0;
            int offset = _unknownNameArenaUsed;
            int needed = checked(offset + utf8.Length);
            byte[]? arena = _unknownNameArena;
            if (arena is null || arena.Length < needed)
            {
                int newSize = arena is null ? Math.Max(256, needed) : Math.Max(arena.Length * 2, needed);
                byte[] next = ArrayPool<byte>.Shared.Rent(newSize);
                if (arena is not null)
                {
                    if (offset > 0) arena.AsSpan(0, offset).CopyTo(next);
                    CoreXml.Internal.ZeroingArrayPool.Return(arena);
                }
                arena = _unknownNameArena = next;
            }
            utf8.CopyTo(arena.AsSpan(offset));
            _unknownNameArenaUsed = needed;
            return offset;
        }

        private string GetPendingLocalNameString() =>
            _pendingKind != KnownElement.Other
                ? GetKnownElementName(_pendingKind)
                : DecodeUtf8(_pendingLocalBytes.WrittenSpan);

        private string GetFrameName(ElementFrame frame) =>
            frame.Kind != KnownElement.Other
                ? GetKnownElementName(frame.Kind)
                : frame.NameLength == 0 || _unknownNameArena is null
                    ? string.Empty
                    : Encoding.UTF8.GetString(_unknownNameArena, frame.NameOffset, frame.NameLength);

        private void CommitStartTag()
        {
            _inStartTag = false;
            KnownElement kind = _pendingKind;
            string? idValue = _pendingIdValue;
            string? ccyValue = _pendingCcyValue;
            _pendingIdValue = null;
            _pendingCcyValue = null;

            int depth = _stack.Count;
            string nsUri = depth <= 1
                ? DecodeUtf8(_nsResolver.LookupNamespaceOrEmpty(_pendingPrefixBytes.WrittenSpan, isAttribute: false))
                : string.Empty;
            if (depth > 0)
            {
                ElementFrame parent = _stack[depth - 1];
                if (!parent.HasChildElements)
                    _stack[depth - 1] = parent with { HasChildElements = true };
            }

            bool isCritical = IsDefaultCritical(kind);
            if (!isCritical && _options.AdditionalCriticalElements is { Count: > 0 } extra)
                isCritical = extra.Contains(GetPendingLocalNameString());

            int nameOffset = -1;
            int nameLength = 0;
            if (kind == KnownElement.Other && _pendingHasLocalBytes)
            {
                ReadOnlySpan<byte> localSpan = _pendingLocalBytes.WrittenSpan;
                nameLength = localSpan.Length;
                nameOffset = AppendUnknownName(localSpan);
            }

            var frame = new ElementFrame(kind, nameOffset, nameLength, ccyValue, isCritical, HasChildElements: false);
            _stack.Add(frame);
            _textUtf8.Reset();
            _textCharCount = 0;

            if (isCritical)
                _criticalDepthCount++;

            if (depth == 0)
            {
                RootLocalName = GetPendingLocalNameString();
                RootNamespaceUri = nsUri;
            }
            else if (depth == 1)
            {
                if (kind == KnownElement.AppHdr)
                {
                    _appHdrCount++;
                    if (_appHdrCount > 1)
                    {
                        AddDiagnostic(Iso20022ErrorCode.DuplicateEnvelopeSection, "Duplicate <AppHdr> element detected inside envelope root.");
                    }
                    else
                    {
                        _inAppHdr = true;
                        AppHdrNamespaceUri = nsUri;
                        AppHdrId = idValue;
                        if (Iso20022Constants.TryGetAppHdrVersion(nsUri, out string ver))
                            AppHdrVersion = ver;
                        else
                            AddDiagnostic(Iso20022ErrorCode.UnsupportedAppHdrNamespace, "Unsupported <AppHdr> namespace (expected head.001.001.02, .03, or .04).");
                    }
                }
                else if (kind == KnownElement.Document)
                {
                    _documentCount++;
                    if (_documentCount > 1)
                    {
                        AddDiagnostic(
                            _treatDuplicateDocumentAsInjection
                                ? Iso20022ErrorCode.UnsignedDocumentInjection
                                : Iso20022ErrorCode.DuplicateEnvelopeSection,
                            _treatDuplicateDocumentAsInjection
                                ? "Multiple <Document> elements detected inside ISO 20022 envelope (unsigned document injection rejected)."
                                : "Duplicate <Document> element detected inside envelope root.");
                    }
                    else
                    {
                        _inDocument = true;
                        DocumentNamespaceUri = nsUri;
                        DocumentId = idValue;
                        if (Iso20022Constants.TryParseDocumentNamespace(nsUri, out Iso20022MessageFamily fam, out string msgDefId))
                        {
                            DocumentFamily = fam;
                            DocumentMessageDefId = msgDefId;
                        }
                        else
                        {
                            AddDiagnostic(Iso20022ErrorCode.UnsupportedDocumentNamespace, "Unsupported <Document> namespace (expected pain, pacs, camt, sese, or seev).");
                        }
                    }
                }
                else if (kind == KnownElement.Signature &&
                         string.Equals(nsUri, Iso20022Constants.XmlDsigNamespace, StringComparison.Ordinal))
                {
                    SignatureCount++;
                    _inSignature = true;
                    if (!_options.AllowSignatureElement)
                        AddDiagnostic(Iso20022ErrorCode.UnexpectedEnvelopeElement, "Unexpected <ds:Signature> element inside envelope root.");
                    else if (SignatureCount > 1)
                        AddDiagnostic(Iso20022ErrorCode.DuplicateEnvelopeSection, "Duplicate <ds:Signature> element detected inside envelope root.");
                }
                else
                {
                    AddDiagnostic(Iso20022ErrorCode.UnexpectedEnvelopeElement, "Unexpected sibling element inside envelope root.");
                }
            }
            else if (_inDocument && !_inTransaction &&
                     kind is KnownElement.CdtTrfTxInf or KnownElement.Ntry or KnownElement.Tx)
            {
                _inTransaction = true;
                _txDepth = depth;
                _txEndToEndId = null;
                _txAmount = null;
                _txCurrency = null;
                _txPurposeCode = null;
            }
        }

        private void OnEndElement()
        {
            if (_stack.Count == 0)
                return;

            int topIdx = _stack.Count - 1;
            ElementFrame frame = _stack[topIdx];
            KnownElement parentKind = topIdx > 0 ? _stack[topIdx - 1].Kind : KnownElement.Other;
            KnownElement grandParentKind = topIdx > 1 ? _stack[topIdx - 2].Kind : KnownElement.Other;
            KnownElement greatGrandParentKind = topIdx > 2 ? _stack[topIdx - 3].Kind : KnownElement.Other;

            if (!_inSignature && !_trackStructureOnly)
            {
                ValidateAndExtractLeaf(frame, parentKind, grandParentKind, greatGrandParentKind, _textUtf8.WrittenSpan);
            }

            // Emit streaming transaction summary on close
            if (_inTransaction && topIdx == _txDepth)
            {
                if (_onTransaction is { } callback)
                {
                    var summary = new Iso20022TransactionSummary
                    {
                        Index = _txCount,
                        EndToEndId = _txEndToEndId,
                        Amount = _txAmount,
                        Currency = _txCurrency,
                        PurposeCode = _txPurposeCode,
                    };
                    try
                    {
                        callback(summary);
                    }
                    catch (Exception ex)
                    {
                        CallbackException = ex;
                        throw;
                    }
                }
                _txCount++;
                _inTransaction = false;
            }

            if (topIdx == 1)
            {
                _inAppHdr = false;
                _inDocument = false;
                _inSignature = false;
            }

            // Pop frame and its namespace scope
            if (_nsResolver.CurrentDepth > 0)
                _nsResolver.PopScope();

            _stack.RemoveAt(topIdx);
            if (frame.NameOffset >= 0)
                _unknownNameArenaUsed = frame.NameOffset;
            _textUtf8.Reset();
            _textCharCount = 0;

            if (frame.IsCritical)
                _criticalDepthCount--;
        }

        private void ValidateAndExtractLeaf(
            ElementFrame frame,
            KnownElement parentKind,
            KnownElement grandParentKind,
            KnownElement greatGrandParentKind,
            ReadOnlySpan<byte> utf8Text)
        {
            KnownElement kind = frame.Kind;
            bool isAmountElement = frame.CurrencyAttribute is not null ||
                                   kind is KnownElement.InstdAmt or KnownElement.IntrBkSttlmAmt or KnownElement.CtrlSum ||
                                   (kind is KnownElement.Amt or KnownElement.EqvtAmt && !frame.HasChildElements);
            bool isDateElement = kind is KnownElement.CreDt or KnownElement.CreDtTm;
            string? codeListName = _inDocument && kind == KnownElement.Cd
                ? parentKind switch
                {
                    KnownElement.Purp => Iso20022CodeListProvider.ExternalPurpose1Code,
                    KnownElement.CtgyPurp => Iso20022CodeListProvider.ExternalCategoryPurpose1Code,
                    KnownElement.Rsn => Iso20022CodeListProvider.ExternalReturnReason1Code,
                    KnownElement.ClrSysId => Iso20022CodeListProvider.ExternalClearingSystemIdentification1Code,
                    KnownElement.Tp when grandParentKind is KnownElement.ChrgsInf or KnownElement.Chrg or KnownElement.ChrgTp ||
                                         greatGrandParentKind == KnownElement.ChrgsInf => Iso20022CodeListProvider.ExternalChargeType1Code,
                    _ => null,
                }
                : null;
            bool isHeaderLeaf = _inAppHdr && kind is KnownElement.BizMsgIdr or KnownElement.MsgDefIdr or KnownElement.BizSvc or KnownElement.CreDt or KnownElement.BICFI;

            // Reject mixed content / unexpected child elements inside amount, date, header leaf, or code-list elements
            if (frame.HasChildElements && (isAmountElement || isDateElement || isHeaderLeaf || codeListName is not null))
            {
                AddDiagnostic(Iso20022ErrorCode.MalformedEnvelope, "Unexpected child element inside leaf ISO 20022 element.");
                return;
            }

            if (utf8Text.IsEmpty && !isAmountElement && !isDateElement && !isHeaderLeaf && codeListName is null)
                return;

            if (_options.ValidateCharacterSet && !utf8Text.IsEmpty)
            {
                bool allowMultiline = _options.AllowMultilineAddressFields && kind == KnownElement.AdrLine;
                Iso20022CharsetValidationResult cs = Iso20022CharsetValidator.Validate(utf8Text, _options.CharacterSet, allowMultiline);
                if (!cs.IsValid)
                {
                    string badText = DecodeUtf8(utf8Text);
                    Iso20022CharsetValidationResult charResult = Iso20022CharsetValidator.Validate(badText.AsSpan(), _options.CharacterSet, allowMultiline);
                    if (charResult.IsValid) charResult = cs;
                    Diagnostics.Add(new Iso20022ValidationDiagnostic(
                        Iso20022ErrorCode.CharacterSetViolation,
                        charResult.ErrorMessage!,
                        BuildCurrentPath(),
                        charResult.Position,
                        charResult.OffendingCodePoint));
                    return;
                }
            }

            // Extract & validate header fields
            if (_inAppHdr)
            {
                switch (kind)
                {
                    case KnownElement.BizMsgIdr:
                        if (_hasBizMsgIdr)
                        {
                            AddDiagnostic(Iso20022ErrorCode.DuplicateEnvelopeSection, "Duplicate <BizMsgIdr> element detected inside <AppHdr>.");
                            return;
                        }
                        _hasBizMsgIdr = true;
                        _bizMsgIdr = DecodeUtf8(utf8Text);
                        break;
                    case KnownElement.MsgDefIdr:
                        if (_hasMsgDefIdr)
                        {
                            AddDiagnostic(Iso20022ErrorCode.DuplicateEnvelopeSection, "Duplicate <MsgDefIdr> element detected inside <AppHdr>.");
                            return;
                        }
                        _hasMsgDefIdr = true;
                        _msgDefIdr = DecodeUtf8(utf8Text);
                        break;
                    case KnownElement.BizSvc:
                        _bizSvc = DecodeUtf8(utf8Text);
                        break;
                    case KnownElement.CreDt:
                        if (_hasCreDt)
                        {
                            AddDiagnostic(Iso20022ErrorCode.DuplicateEnvelopeSection, "Duplicate <CreDt> element detected inside <AppHdr>.");
                            return;
                        }
                        _hasCreDt = true;
                        string creDtText = DecodeUtf8(utf8Text);
                        _rawCreDt = creDtText;
                        if (_options.ValidateDateTimeTimezone)
                        {
                            if (Iso20022DateTimeValidator.TryParseUtc(creDtText, out DateTimeOffset utc, out Iso20022ValidationDiagnostic? err))
                                _creDtUtc = utc;
                            else
                                Diagnostics.Add(new Iso20022ValidationDiagnostic(err!.ErrorCode, err.Message, BuildCurrentPath()));
                        }
                        break;
                    case KnownElement.BICFI:
                        if (HasAncestor(KnownElement.Fr))
                            _fromBic = DecodeUtf8(utf8Text);
                        else if (HasAncestor(KnownElement.To))
                            _toBic = DecodeUtf8(utf8Text);
                        break;
                }
                return;
            }

            // Document fields
            if (_inDocument)
            {
                if (parentKind == KnownElement.GrpHdr)
                {
                    if (kind == KnownElement.MsgId)
                    {
                        _grpMsgId = DecodeUtf8(utf8Text);
                    }
                    else if (kind == KnownElement.CreDtTm && _options.ValidateDateTimeTimezone)
                    {
                        if (Iso20022DateTimeValidator.TryParseUtc(DecodeUtf8(utf8Text), out DateTimeOffset utc, out Iso20022ValidationDiagnostic? err))
                            _grpCreDtTmUtc = utc;
                        else
                            Diagnostics.Add(new Iso20022ValidationDiagnostic(err!.ErrorCode, err.Message, BuildCurrentPath()));
                    }
                }
                else if (kind == KnownElement.CreDtTm && _options.ValidateDateTimeTimezone)
                {
                    if (!Iso20022DateTimeValidator.TryParseUtc(DecodeUtf8(utf8Text), out _, out Iso20022ValidationDiagnostic? err))
                        Diagnostics.Add(new Iso20022ValidationDiagnostic(err!.ErrorCode, err.Message, BuildCurrentPath()));
                }

                // Exact decimal & currency validation on amount elements (including empty elements)
                if (isAmountElement)
                {
                    string text = DecodeUtf8(utf8Text);
                    string ccyStr = frame.CurrencyAttribute ?? string.Empty;
                    if (_options.ValidateDecimals)
                    {
                        var decOpts = _options.DecimalOptions;
                        if (decOpts.CodeListProvider != _options.CodeListProvider)
                        {
                            decOpts = new Iso20022DecimalOptions
                            {
                                MaxTotalDigits = decOpts.MaxTotalDigits,
                                MaxFractionDigits = decOpts.MaxFractionDigits,
                                AllowLeadingPlus = decOpts.AllowLeadingPlus,
                                AllowNegative = decOpts.AllowNegative,
                                AllowZero = decOpts.AllowZero,
                                CodeListProvider = _options.CodeListProvider,
                            };
                        }
                        Iso20022DecimalValidationResult dec = Iso20022DecimalValidator.Validate(text, ccyStr, decOpts);
                        if (!dec.IsValid)
                            Diagnostics.Add(new Iso20022ValidationDiagnostic(dec.ErrorCode, dec.ErrorMessage!, BuildCurrentPath()));
                    }

                    if (_inTransaction && kind is KnownElement.InstdAmt or KnownElement.IntrBkSttlmAmt or KnownElement.Amt)
                    {
                        _txAmount = text;
                        _txCurrency = ccyStr;
                    }
                }
                else if (_inTransaction && kind == KnownElement.EndToEndId)
                {
                    _txEndToEndId = DecodeUtf8(utf8Text);
                }

                // External code list validation (including empty elements)
                if (_options.ValidateCodeLists && codeListName is not null)
                {
                    string text = DecodeUtf8(utf8Text);
                    if (parentKind == KnownElement.Purp && _inTransaction)
                        _txPurposeCode = text;

                    if (!_options.CodeListProvider.IsValidExternalCode(codeListName, text))
                    {
                        AddDiagnostic(
                            Iso20022ErrorCode.UnknownExternalCode,
                            $"Value is not present in offline external code list '{codeListName}'.");
                    }
                }
            }
        }

        private bool HasAncestor(KnownElement target)
        {
            for (int i = _stack.Count - 2; i >= 1; i--)
            {
                if (_stack[i].Kind == target)
                    return true;
            }
            return false;
        }

        public void Dispose()
        {
            byte[]? arena = _unknownNameArena;
            _unknownNameArena = null;
            _unknownNameArenaUsed = 0;

            try { if (arena is not null) CoreXml.Internal.ZeroingArrayPool.Return(arena); }
            finally
            {
                try { _textUtf8.Dispose(); }
                finally
                {
                    try { _pendingPrefixBytes.Dispose(); }
                    finally
                    {
                        try { _pendingLocalBytes.Dispose(); }
                        finally { _nsResolver.Dispose(); }
                    }
                }
            }
        }

        public void MarkFatal() => _fatal = true;

        public void RecordReaderException(Exception ex)
        {
            _fatal = true;
            Iso20022ErrorCode code = ex is XmlProcessingException xmlEx
                ? xmlEx.FailureKind switch
                {
                    XmlProcessingFailureKind.DtdProhibited => Iso20022ErrorCode.DtdProhibited,
                    XmlProcessingFailureKind.MaxDepthExceeded or
                    XmlProcessingFailureKind.MaxAttributesExceeded or
                    XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded or
                    XmlProcessingFailureKind.MaxNameLengthExceeded or
                    XmlProcessingFailureKind.MaxSizeExceeded => Iso20022ErrorCode.LimitExceeded,
                    _ => Iso20022ErrorCode.MalformedEnvelope,
                }
                : Iso20022ErrorCode.MalformedEnvelope;
            string message = code switch
            {
                Iso20022ErrorCode.DtdProhibited => "XML DTD declarations are prohibited in ISO 20022 envelopes.",
                Iso20022ErrorCode.LimitExceeded => "ISO 20022 envelope exceeded configured XML reader limits.",
                _ => "ISO 20022 envelope XML is malformed.",
            };
            AddDiagnostic(code, message);
        }

        public void AddFatalDiagnostic(Iso20022ErrorCode code, string message)
        {
            _fatal = true;
            AddDiagnostic(code, message);
        }

        public void AddDiagnostic(Iso20022ErrorCode code, string message)
        {
            if (Diagnostics.Count < _options.MaxDiagnostics)
                Diagnostics.Add(new Iso20022ValidationDiagnostic(code, message, BuildCurrentPath()));
        }

        public Iso20022EnvelopeValidationResult Complete(long bytesConsumed)
        {
            if (!_fatal)
            {
                if (_inStartTag)
                    CommitStartTag();

                if (_appHdrCount == 0 && Diagnostics.Count < _options.MaxDiagnostics)
                    Diagnostics.Add(new(Iso20022ErrorCode.MissingAppHdr, "ISO 20022 envelope is missing required <AppHdr> element."));
                if (_documentCount == 0 && Diagnostics.Count < _options.MaxDiagnostics)
                    Diagnostics.Add(new(Iso20022ErrorCode.MissingDocument, "ISO 20022 envelope is missing required <Document> element."));

                if (!_trackStructureOnly && _options.RequireMsgDefIdrMatch &&
                    _appHdrCount == 1 && _documentCount == 1 && Diagnostics.Count < _options.MaxDiagnostics)
                {
                    if (!_hasMsgDefIdr || string.IsNullOrWhiteSpace(_msgDefIdr))
                    {
                        Diagnostics.Add(new(
                            Iso20022ErrorCode.EnvelopeSwapDetected,
                            "BAH is missing required <MsgDefIdr> element matching the <Document> namespace definition."));
                    }
                    else if (!string.IsNullOrEmpty(DocumentMessageDefId) &&
                             !string.Equals(_msgDefIdr, DocumentMessageDefId, StringComparison.Ordinal))
                    {
                        Diagnostics.Add(new(
                            Iso20022ErrorCode.EnvelopeSwapDetected,
                            "BAH <MsgDefIdr> does not match <Document> namespace definition identifier."));
                    }
                }
            }

            Iso20022MessageHeader? header = _appHdrCount >= 1 && AppHdrNamespaceUri is not null
                ? new Iso20022MessageHeader
                {
                    NamespaceUri = AppHdrNamespaceUri,
                    Version = AppHdrVersion ?? string.Empty,
                    BizMsgIdr = _bizMsgIdr,
                    MsgDefIdr = _msgDefIdr,
                    BizSvc = _bizSvc,
                    RawCreationDateTime = _rawCreDt,
                    CreationDateTimeUtc = _creDtUtc,
                    FromBic = _fromBic,
                    ToBic = _toBic,
                    ElementId = AppHdrId,
                }
                : null;

            Iso20022DocumentMetadata? doc = _documentCount >= 1 && DocumentNamespaceUri is not null
                ? new Iso20022DocumentMetadata
                {
                    NamespaceUri = DocumentNamespaceUri,
                    Family = DocumentFamily,
                    MessageDefinitionId = DocumentMessageDefId ?? string.Empty,
                    ElementId = DocumentId,
                    GroupMessageId = _grpMsgId,
                    GroupCreationDateTimeUtc = _grpCreDtTmUtc,
                }
                : null;

            return new Iso20022EnvelopeValidationResult(header, doc, _txCount, bytesConsumed, Diagnostics);
        }

        private string BuildCurrentPath()
        {
            if (_stack.Count == 0)
                return "/";
            var sb = new StringBuilder(_stack.Count * 10);
            for (int i = 0; i < _stack.Count; i++)
            {
                sb.Append('/');
                sb.Append(GetFrameName(_stack[i]));
            }
            return sb.ToString();
        }

        private static string DecodeUtf8(ReadOnlySpan<byte> utf8) =>
            utf8.IsEmpty ? string.Empty : Encoding.UTF8.GetString(utf8);

        private readonly record struct ElementFrame(KnownElement Kind, int NameOffset, int NameLength, string? CurrencyAttribute, bool IsCritical, bool HasChildElements);
    }
}

/// <summary>
/// Streaming UTF-8 (no-BOM) ISO 20022 Business Message envelope writer built directly over <see cref="Utf8XmlWriter"/>.
/// </summary>
public sealed class Iso20022EnvelopeWriter : IDisposable
{
    private readonly Utf8XmlWriter _writer;
    private readonly Iso20022CharacterSet _characterSet;
    private readonly Iso20022CodeListProvider _codeListProvider;
    private readonly Iso20022DecimalOptions _decimalOptions;

    /// <summary>Initializes a new streaming UTF-8 no-BOM ISO 20022 envelope writer targeting <paramref name="destination"/>.</summary>
    public Iso20022EnvelopeWriter(
        IBufferWriter<byte> destination,
        Iso20022CharacterSet characterSet = Iso20022CharacterSet.ExtendedUtf8,
        Iso20022CodeListProvider? codeListProvider = null,
        Iso20022DecimalOptions? decimalOptions = null)
    {
        ArgumentNullException.ThrowIfNull(destination);
        _characterSet = characterSet;
        _codeListProvider = codeListProvider ?? Iso20022CodeListProvider.Default;
        _decimalOptions = decimalOptions ?? Iso20022DecimalOptions.ActiveCurrencyAndAmount;
        _writer = new Utf8XmlWriter(destination, new XmlWriterOptions
        {
            NamespaceMode = true,
            LexicalMode = true,
            MaxDepth = 64,
        });
    }

    /// <summary>Writes the XML declaration (<c>encoding="UTF-8"</c>, strictly without BOM) and opens the envelope root element.</summary>
    public void WriteEnvelopeStart(
        string rootLocalName = Iso20022Constants.DefaultEnvelopeRootName,
        string? rootNamespaceUri = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootLocalName);
        _writer.XmlDeclaration(includeEncoding: true, standalone: null);
        _writer.StartElement(rootLocalName);
        if (!string.IsNullOrEmpty(rootNamespaceUri))
            _writer.Attribute("xmlns", rootNamespaceUri);
    }

    /// <summary>Writes a complete validated <c>&lt;AppHdr&gt;</c> (<c>head.001.001.02</c>, <c>.03</c>, or <c>.04</c>) element.</summary>
    public void WriteAppHdr(Iso20022MessageHeader header, string? id = null)
    {
        ArgumentNullException.ThrowIfNull(header);
        if (!Iso20022Constants.TryGetAppHdrVersion(header.NamespaceUri, out _))
        {
            throw new Iso20022ValidationException(
                Iso20022ErrorCode.UnsupportedAppHdrNamespace,
                "AppHdr namespace must be head.001.001.02, .03, or .04.");
        }

        // Validate every header field BEFORE emitting any XML bytes so validation faults leave zero partial <AppHdr> markup.
        string? effectiveId = id ?? header.ElementId;
        if (!string.IsNullOrEmpty(effectiveId))
            Iso20022CharsetValidator.EnsureValid(effectiveId, _characterSet, elementPath: "/AppHdr/@Id");
        if (!string.IsNullOrEmpty(header.FromBic))
            Iso20022CharsetValidator.EnsureValid(header.FromBic, _characterSet, elementPath: "/AppHdr/Fr/FIId/FinInstnId/BICFI");
        if (!string.IsNullOrEmpty(header.ToBic))
            Iso20022CharsetValidator.EnsureValid(header.ToBic, _characterSet, elementPath: "/AppHdr/To/FIId/FinInstnId/BICFI");
        Iso20022CharsetValidator.EnsureValid(header.BizMsgIdr, _characterSet, elementPath: "/AppHdr/BizMsgIdr");
        Iso20022CharsetValidator.EnsureValid(header.MsgDefIdr, _characterSet, elementPath: "/AppHdr/MsgDefIdr");
        if (!string.IsNullOrEmpty(header.BizSvc))
            Iso20022CharsetValidator.EnsureValid(header.BizSvc, _characterSet, elementPath: "/AppHdr/BizSvc");

        DateTimeOffset? parsedCreDtUtc = header.CreationDateTimeUtc?.ToUniversalTime();
        if (parsedCreDtUtc is null && !string.IsNullOrEmpty(header.RawCreationDateTime))
            parsedCreDtUtc = Iso20022DateTimeValidator.ParseUtc(header.RawCreationDateTime, elementPath: "/AppHdr/CreDt");

        _writer.StartElement(Iso20022Constants.AppHdrElementName);
        _writer.Attribute("xmlns", header.NamespaceUri);
        if (!string.IsNullOrEmpty(effectiveId))
            _writer.Attribute("Id", effectiveId);

        if (!string.IsNullOrEmpty(header.FromBic))
            WriteBicParty("Fr", header.FromBic);
        if (!string.IsNullOrEmpty(header.ToBic))
            WriteBicParty("To", header.ToBic);

        WriteSimpleElement("BizMsgIdr", header.BizMsgIdr);
        WriteSimpleElement("MsgDefIdr", header.MsgDefIdr);
        if (!string.IsNullOrEmpty(header.BizSvc))
            WriteSimpleElement("BizSvc", header.BizSvc);

        if (parsedCreDtUtc is DateTimeOffset creDt)
        {
            _writer.StartElement("CreDt");
            _writer.Text(creDt.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", System.Globalization.CultureInfo.InvariantCulture));
            _writer.EndElement();
        }

        _writer.EndElement();
    }

    /// <summary>Opens the <c>&lt;Document&gt;</c> element after verifying its ISO 20022 namespace prefix.</summary>
    public void WriteDocumentStart(string documentNamespaceUri, string? id = null)
    {
        if (!Iso20022Constants.TryParseDocumentNamespace(documentNamespaceUri, out _, out _))
        {
            throw new Iso20022ValidationException(
                Iso20022ErrorCode.UnsupportedDocumentNamespace,
                "Document namespace must start with urn:iso:std:iso:20022:tech:xsd: and identify pain, pacs, camt, sese, or seev.");
        }

        _writer.StartElement(Iso20022Constants.DocumentElementName);
        _writer.Attribute("xmlns", documentNamespaceUri);
        if (!string.IsNullOrEmpty(id))
            _writer.Attribute("Id", id);
    }

    /// <summary>Opens an arbitrary child element inside <c>&lt;Document&gt;</c>.</summary>
    public void WriteStartElement(string localName) => _writer.StartElement(localName);

    /// <summary>Writes an attribute on the currently open start element.</summary>
    public void WriteAttribute(string name, string value)
    {
        Iso20022CharsetValidator.EnsureValid(value, _characterSet);
        _writer.Attribute(name, value);
    }

    /// <summary>Writes a character-set-validated simple text element.</summary>
    public void WriteSimpleElement(string localName, string value, bool allowMultiline = false)
    {
        Iso20022CharsetValidator.EnsureValid(value, _characterSet, allowMultiline);
        _writer.StartElement(localName);
        _writer.Text(value);
        _writer.EndElement();
    }

    /// <summary>Writes an amount element after verifying exact lexical decimal precision and ISO 4217 minor-unit scale.</summary>
    public void WriteAmountElement(string localName, string lexicalAmount, string currencyCode)
    {
        var opts = new Iso20022DecimalOptions
        {
            MaxTotalDigits = _decimalOptions.MaxTotalDigits,
            MaxFractionDigits = _decimalOptions.MaxFractionDigits,
            AllowLeadingPlus = _decimalOptions.AllowLeadingPlus,
            AllowNegative = _decimalOptions.AllowNegative,
            AllowZero = _decimalOptions.AllowZero,
            CodeListProvider = _codeListProvider,
        };
        Iso20022DecimalValidator.EnsureValid(lexicalAmount, currencyCode, opts);
        _writer.StartElement(localName);
        _writer.Attribute("Ccy", currencyCode);
        _writer.Text(lexicalAmount);
        _writer.EndElement();
    }

    /// <summary>Writes a UTC-normalized <c>xs:dateTime</c> element.</summary>
    public void WriteDateTimeElement(string localName, DateTimeOffset value)
    {
        _writer.StartElement(localName);
        _writer.Text(value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", System.Globalization.CultureInfo.InvariantCulture));
        _writer.EndElement();
    }

    /// <summary>Closes the current element.</summary>
    public void WriteEndElement() => _writer.EndElement();

    /// <summary>Closes the <c>&lt;Document&gt;</c> element.</summary>
    public void WriteDocumentEnd() => _writer.EndElement();

    /// <summary>Closes the envelope root element and completes the UTF-8 XML document.</summary>
    public void WriteEnvelopeEnd()
    {
        _writer.EndElement();
        _writer.Complete();
    }

    private void WriteBicParty(string partyTag, string bic)
    {
        Iso20022CharsetValidator.EnsureValid(bic, _characterSet);
        _writer.StartElement(partyTag);
        _writer.StartElement("FIId");
        _writer.StartElement("FinInstnId");
        _writer.StartElement("BICFI");
        _writer.Text(bic);
        _writer.EndElement();
        _writer.EndElement();
        _writer.EndElement();
        _writer.EndElement();
    }

    /// <inheritdoc/>
    public void Dispose() => _writer.Dispose();
}
