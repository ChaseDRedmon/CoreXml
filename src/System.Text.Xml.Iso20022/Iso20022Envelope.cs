using System.Buffers;
using System.Collections.Frozen;
using System.Text;
using System.Text.Xml.Schema;

namespace System.Text.Xml.Iso20022;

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
    /// <c>System.Text.Xml.Catalogs</c> resolver) to ensure zero network lookups.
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
        catch (Exception ex) when (ex is XmlProcessingException or FormatException or InvalidOperationException)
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
                    ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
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
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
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
                    ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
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
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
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
        catch (Exception ex) when (ex is XmlProcessingException or FormatException or InvalidOperationException)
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
        catch (Exception ex) when (ex is XmlProcessingException or FormatException or InvalidOperationException)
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
        private readonly Iso20022EnvelopeValidationOptions _options;
        private readonly Action<Iso20022TransactionSummary>? _onTransaction;
        private readonly bool _trackStructureOnly;
        private readonly bool _treatDuplicateDocumentAsInjection;

        private readonly Utf8XmlNamespaceResolver _nsResolver = new();
        private readonly List<ElementFrame> _stack = new(16);
        private readonly ArrayBufferWriter<byte> _pendingPrefixBytes = new(32);
        private bool _inStartTag;
        private string _pendingLocalName = string.Empty;
        private string? _pendingIdValue;
        private string? _pendingCcyValue;

        // Current text accumulator (bounded to prevent memory exhaustion on oversized elements)
        private const int MaxElementTextChars = 256 * 1024;
        private readonly StringBuilder _textBuffer = new(128);
        private bool _fatal;
        private bool _inCriticalElement;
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
                    _pendingPrefixBytes.ResetWrittenCount();
                    ReadOnlySpan<byte> pfx = reader.PrefixSpan;
                    if (!pfx.IsEmpty)
                    {
                        pfx.CopyTo(_pendingPrefixBytes.GetSpan(pfx.Length));
                        _pendingPrefixBytes.Advance(pfx.Length);
                    }
                    _pendingLocalName = DecodeUtf8(reader.LocalNameSpan);
                    _pendingIdValue = null;
                    _pendingCcyValue = null;
                    break;

                case XmlTokenType.Attribute:
                    ReadOnlySpan<byte> ap = reader.PrefixSpan;
                    ReadOnlySpan<byte> al = reader.LocalNameSpan;
                    if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(ap, al, out ReadOnlySpan<byte> declaredPrefix))
                        _nsResolver.DeclareAttributeValue(declaredPrefix, ref reader);
                    else if (ap.IsEmpty && al.SequenceEqual("Id"u8))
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
                        string chunk = reader.GetString();
                        if (_textBuffer.Length + chunk.Length > MaxElementTextChars)
                        {
                            AddFatalDiagnostic(Iso20022ErrorCode.LimitExceeded, "Element text exceeds maximum permitted length.");
                            return;
                        }
                        _textBuffer.Append(chunk);
                    }
                    break;

                case XmlTokenType.Comment:
                case XmlTokenType.ProcessingInstruction:
                    if (_inCriticalElement)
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

        private void CommitStartTag()
        {
            _inStartTag = false;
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

            bool isCritical = _options.IsCriticalElement(_pendingLocalName);
            var frame = new ElementFrame(_pendingLocalName, ccyValue, isCritical, HasChildElements: false);
            _stack.Add(frame);
            _textBuffer.Clear();

            if (isCritical)
                _inCriticalElement = true;

            if (depth == 0)
            {
                RootLocalName = _pendingLocalName;
                RootNamespaceUri = nsUri;
            }
            else if (depth == 1)
            {
                if (string.Equals(_pendingLocalName, Iso20022Constants.AppHdrElementName, StringComparison.Ordinal))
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
                else if (string.Equals(_pendingLocalName, Iso20022Constants.DocumentElementName, StringComparison.Ordinal))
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
                else if (string.Equals(_pendingLocalName, "Signature", StringComparison.Ordinal) &&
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
                    AddDiagnostic(Iso20022ErrorCode.UnexpectedEnvelopeElement, $"Unexpected sibling element '{_pendingLocalName}' inside envelope root.");
                }
            }
            else if (_inDocument && !_inTransaction &&
                     _pendingLocalName is "CdtTrfTxInf" or "Ntry" or "Tx")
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
            string parentName = topIdx > 0 ? _stack[topIdx - 1].LocalName : string.Empty;
            string grandParentName = topIdx > 1 ? _stack[topIdx - 2].LocalName : string.Empty;
            string greatGrandParentName = topIdx > 2 ? _stack[topIdx - 3].LocalName : string.Empty;

            if (!_inSignature && !_trackStructureOnly)
            {
                string text = _textBuffer.Length > 0 ? _textBuffer.ToString() : string.Empty;
                ValidateAndExtractLeaf(frame, parentName, grandParentName, greatGrandParentName, text);
            }

            // Emit streaming transaction summary on close
            if (_inTransaction && topIdx == _txDepth)
            {
                _onTransaction?.Invoke(new Iso20022TransactionSummary
                {
                    Index = _txCount,
                    EndToEndId = _txEndToEndId,
                    Amount = _txAmount,
                    Currency = _txCurrency,
                    PurposeCode = _txPurposeCode,
                });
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
            _textBuffer.Clear();

            // Recompute _inCriticalElement
            bool crit = false;
            for (int i = 0; i < _stack.Count; i++)
            {
                if (_stack[i].IsCritical)
                {
                    crit = true;
                    break;
                }
            }
            _inCriticalElement = crit;
        }

        private void ValidateAndExtractLeaf(
            ElementFrame frame,
            string parentName,
            string grandParentName,
            string greatGrandParentName,
            string text)
        {
            string local = frame.LocalName;
            bool isAmountElement = frame.CurrencyAttribute is not null ||
                                   local is "InstdAmt" or "IntrBkSttlmAmt" or "CtrlSum" ||
                                   (local is "Amt" or "EqvtAmt" && !frame.HasChildElements);
            bool isDateElement = string.Equals(local, "CreDt", StringComparison.Ordinal) ||
                                 string.Equals(local, "CreDtTm", StringComparison.Ordinal);
            string? codeListName = _inDocument && string.Equals(local, "Cd", StringComparison.Ordinal)
                ? parentName switch
                {
                    "Purp" => Iso20022CodeListProvider.ExternalPurpose1Code,
                    "CtgyPurp" => Iso20022CodeListProvider.ExternalCategoryPurpose1Code,
                    "Rsn" => Iso20022CodeListProvider.ExternalReturnReason1Code,
                    "ClrSysId" => Iso20022CodeListProvider.ExternalClearingSystemIdentification1Code,
                    "Tp" when grandParentName is "ChrgsInf" or "Chrg" or "ChrgTp" ||
                              greatGrandParentName is "ChrgsInf" => Iso20022CodeListProvider.ExternalChargeType1Code,
                    _ => null,
                }
                : null;
            bool isHeaderLeaf = _inAppHdr && local is "BizMsgIdr" or "MsgDefIdr" or "BizSvc" or "CreDt" or "BICFI";

            // Reject mixed content / unexpected child elements inside amount, date, header leaf, or code-list elements
            if (frame.HasChildElements && (isAmountElement || isDateElement || isHeaderLeaf || codeListName is not null))
            {
                AddDiagnostic(Iso20022ErrorCode.MalformedEnvelope, "Unexpected child element inside leaf ISO 20022 element.");
                return;
            }

            if (text.Length == 0 && !isAmountElement && !isDateElement && !isHeaderLeaf && codeListName is null)
                return;

            if (_options.ValidateCharacterSet && text.Length > 0)
            {
                bool allowMultiline = _options.AllowMultilineAddressFields && string.Equals(local, "AdrLine", StringComparison.Ordinal);
                Iso20022CharsetValidationResult cs = Iso20022CharsetValidator.Validate(text, _options.CharacterSet, allowMultiline);
                if (!cs.IsValid)
                {
                    Diagnostics.Add(new Iso20022ValidationDiagnostic(
                        Iso20022ErrorCode.CharacterSetViolation,
                        cs.ErrorMessage!,
                        BuildCurrentPath(),
                        cs.Position,
                        cs.OffendingCodePoint));
                    return;
                }
            }

            // Extract & validate header fields
            if (_inAppHdr)
            {
                switch (local)
                {
                    case "BizMsgIdr":
                        if (_hasBizMsgIdr)
                        {
                            AddDiagnostic(Iso20022ErrorCode.DuplicateEnvelopeSection, "Duplicate <BizMsgIdr> element detected inside <AppHdr>.");
                            return;
                        }
                        _hasBizMsgIdr = true;
                        _bizMsgIdr = text;
                        break;
                    case "MsgDefIdr":
                        if (_hasMsgDefIdr)
                        {
                            AddDiagnostic(Iso20022ErrorCode.DuplicateEnvelopeSection, "Duplicate <MsgDefIdr> element detected inside <AppHdr>.");
                            return;
                        }
                        _hasMsgDefIdr = true;
                        _msgDefIdr = text;
                        break;
                    case "BizSvc":
                        _bizSvc = text;
                        break;
                    case "CreDt":
                        if (_hasCreDt)
                        {
                            AddDiagnostic(Iso20022ErrorCode.DuplicateEnvelopeSection, "Duplicate <CreDt> element detected inside <AppHdr>.");
                            return;
                        }
                        _hasCreDt = true;
                        _rawCreDt = text;
                        if (_options.ValidateDateTimeTimezone)
                        {
                            if (Iso20022DateTimeValidator.TryParseUtc(text, out DateTimeOffset utc, out Iso20022ValidationDiagnostic? err))
                                _creDtUtc = utc;
                            else
                                Diagnostics.Add(new Iso20022ValidationDiagnostic(err!.ErrorCode, err.Message, BuildCurrentPath()));
                        }
                        break;
                    case "BICFI":
                        if (HasAncestor("Fr"))
                            _fromBic = text;
                        else if (HasAncestor("To"))
                            _toBic = text;
                        break;
                }
                return;
            }

            // Document fields
            if (_inDocument)
            {
                if (string.Equals(parentName, "GrpHdr", StringComparison.Ordinal))
                {
                    if (string.Equals(local, "MsgId", StringComparison.Ordinal))
                    {
                        _grpMsgId = text;
                    }
                    else if (string.Equals(local, "CreDtTm", StringComparison.Ordinal) && _options.ValidateDateTimeTimezone)
                    {
                        if (Iso20022DateTimeValidator.TryParseUtc(text, out DateTimeOffset utc, out Iso20022ValidationDiagnostic? err))
                            _grpCreDtTmUtc = utc;
                        else
                            Diagnostics.Add(new Iso20022ValidationDiagnostic(err!.ErrorCode, err.Message, BuildCurrentPath()));
                    }
                }
                else if (string.Equals(local, "CreDtTm", StringComparison.Ordinal) && _options.ValidateDateTimeTimezone)
                {
                    if (!Iso20022DateTimeValidator.TryParseUtc(text, out _, out Iso20022ValidationDiagnostic? err))
                        Diagnostics.Add(new Iso20022ValidationDiagnostic(err!.ErrorCode, err.Message, BuildCurrentPath()));
                }

                // Exact decimal & currency validation on amount elements (including empty elements)
                if (isAmountElement)
                {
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

                    if (_inTransaction && (local is "InstdAmt" or "IntrBkSttlmAmt" or "Amt"))
                    {
                        _txAmount = text;
                        _txCurrency = ccyStr;
                    }
                }
                else if (_inTransaction && string.Equals(local, "EndToEndId", StringComparison.Ordinal))
                {
                    _txEndToEndId = text;
                }

                // External code list validation (including empty elements)
                if (_options.ValidateCodeLists && codeListName is not null)
                {
                    if (string.Equals(parentName, "Purp", StringComparison.Ordinal) && _inTransaction)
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

        private bool HasAncestor(string localName)
        {
            for (int i = _stack.Count - 2; i >= 1; i--)
            {
                if (string.Equals(_stack[i].LocalName, localName, StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        public void Dispose() => _nsResolver.Dispose();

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
            AddDiagnostic(code, ex.Message);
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
                sb.Append(_stack[i].LocalName);
            }
            return sb.ToString();
        }

        private static string DecodeUtf8(ReadOnlySpan<byte> utf8) =>
            utf8.IsEmpty ? string.Empty : Encoding.UTF8.GetString(utf8);

        private readonly record struct ElementFrame(string LocalName, string? CurrencyAttribute, bool IsCritical, bool HasChildElements);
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

        Iso20022CharsetValidator.EnsureValid(header.BizMsgIdr, _characterSet, elementPath: "/AppHdr/BizMsgIdr");
        Iso20022CharsetValidator.EnsureValid(header.MsgDefIdr, _characterSet, elementPath: "/AppHdr/MsgDefIdr");

        _writer.StartElement(Iso20022Constants.AppHdrElementName);
        _writer.Attribute("xmlns", header.NamespaceUri);
        string? effectiveId = id ?? header.ElementId;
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

        if (header.CreationDateTimeUtc is DateTimeOffset creDt)
        {
            _writer.StartElement("CreDt");
            _writer.Text(creDt.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture));
            _writer.EndElement();
        }
        else if (!string.IsNullOrEmpty(header.RawCreationDateTime))
        {
            DateTimeOffset utc = Iso20022DateTimeValidator.ParseUtc(header.RawCreationDateTime, elementPath: "/AppHdr/CreDt");
            _writer.StartElement("CreDt");
            _writer.Text(utc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture));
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
        _writer.Text(value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture));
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
