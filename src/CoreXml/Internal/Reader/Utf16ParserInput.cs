// Portions adapted from .NET runtime. Licensed under the MIT license.
// See DOTNET-LICENSE.txt and PROVENANCE.md in this directory.

using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace CoreXml.Internal.Reader;

// Controlled adaptation of ParsingState, ReadData, PushInternalEntity and quota accounting.
// This is decoded input machinery, NOT an XmlReader, decoder, or complete DTD parser.
internal sealed class Utf16ParserInput : IDisposable
{
    private sealed class Frame
    {
        internal ReadOnlyMemory<char> Buffer;
        internal int Position;
        internal int Length => Buffer.Length;
        internal bool SourceExhausted, PreviousCr, EolNormalized, SkipXml11Lf;
        internal required SourceLocation Location;
        internal EntityDefinition? Entity;
        internal bool ValidatedXml11Text;
        internal bool ValidatedXml11Entity;
        internal bool IsExternal;
        internal bool IsExternalSubset;
    }

    [SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "Caller owns the TextReader lifetime; Utf16ParserInput never disposes borrowed inputs.")]
    private readonly TextReader _source;
    private readonly int _bufferSize;
    private readonly bool _poolBuffer;
    private char[] _readBuffer;
    private Stack<Frame>? _parents;
    private HashSet<(string Name, bool IsParameter)>? _activeEntities;
    private readonly int _entityDepthLimit;
    private Frame? _current;
    private SourceLocation _lastLocation;
    private long _nextEntityId;
    private int _externalEntityDepth;
    private bool _inExternalSubset;
    private bool _inCallback;
    private int _asyncRefill;
    private StringBuilder? _capture;
    private long _captureEntityId;

    internal Utf16ParserInput(TextReader source, long documentLimit = 16 * 1024 * 1024,
        long entityLimit = 1024 * 1024, int entityDepthLimit = 64, int bufferSize = 4096, string baseUri = "", bool xml11 = false, bool fourthEdition = false)
    {
        if (xml11 && fourthEdition)
            throw new ArgumentException("XML 1.1 cannot select XML 1.0 Fourth Edition.", nameof(fourthEdition));
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(baseUri);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(entityDepthLimit);
        if (bufferSize is < 1 or > 65536) throw new ArgumentOutOfRangeException(nameof(bufferSize));
        _source = source;
        Xml11 = xml11;
        FourthEdition = fourthEdition;
        // A caller-defined reader can inspect or retain the entire destination array.
        // Only our sealed byte bridge and the exact BCL reader see shared storage.
        _bufferSize = bufferSize;
        _poolBuffer = bufferSize <= 4096 && (source is XmlStreamTextReader || source.GetType() == typeof(StringReader));
        _readBuffer = _poolBuffer ? [] : new char[bufferSize];
        _entityDepthLimit = entityDepthLimit;
        Budget = new CharacterBudget(documentLimit, entityLimit);
        _current = new Frame { Location = new(baseUri, 1, 1, 0) };
    }

    internal bool Xml11 { get; }
    internal bool FourthEdition { get; }
    // Bootstrap uses XML 1.0 whitespace until the complete declaration and encoding are committed.
    internal bool Xml11DeclarationComplete { get; set; }
    internal CharacterBudget Budget { get; }
    internal ParserInputState State { get; private set; }
    internal SourceLocation Location => _current?.Location ?? _lastLocation;
    internal bool InEntity => _current?.Entity is not null;
    internal bool InValidatedXml11TextEntity => _current?.ValidatedXml11Text == true;
    internal bool InValidatedXml11Entity => _current?.ValidatedXml11Entity == true;
    internal bool InParameterEntity => _current?.Entity?.IsParameter == true;
    // ponytail: O(entity depth) on missing bindings; cache per-frame ancestry only if profiling warrants it.
    internal bool InParameterEntityExpansion
    {
        get
        {
            if (_activeEntities is null) return false;
            foreach (var (_, IsParameter) in _activeEntities)
            {
                if (IsParameter) return true;
            }
            return false;
        }
    }
    internal bool InExternalContext => _externalEntityDepth > 0;
    internal bool InExternalSubset => _inExternalSubset;
    internal int ExternalEntityDepth => _externalEntityDepth;
    internal bool IsEntityActive(string name, bool isParameter) => _activeEntities?.Contains((name, isParameter)) == true;
    internal int EntityDepth => _parents?.Count ?? 0;
    internal bool SourceExhausted => _current?.SourceExhausted ?? true;
    internal bool EolNormalized => _current?.EolNormalized ?? false;
    internal int BufferedCharacters => _current is null ? 0 : _current.Length - _current.Position;

    // Normalize physical input before any grammar decisions, never reference results.
    // RawPeek still charges every decoded physical code unit, including suppressed CR tails.
    internal int Peek() => Complete(PeekAsync(false, default));

    // XML 1.0 needs no post-processing here. Forward the original ValueTask, including
    // its cancellation, failure and refill completion, rather than awaiting it again.
    internal ValueTask<int> PeekAsync(bool asynchronous, CancellationToken cancellationToken) =>
        Xml11 ? PeekXml11Async(asynchronous, cancellationToken) : RawPeekAsync(asynchronous, cancellationToken);

    private async ValueTask<int> PeekXml11Async(bool asynchronous, CancellationToken cancellationToken)
    {
        int value = await RawPeekAsync(asynchronous, cancellationToken).ConfigureAwait(false);
        if (value < 0 || InEntity) return value;
        var frame = _current!;
        if (frame.SkipXml11Lf)
        {
            frame.SkipXml11Lf = false;
            if (value == '\n' || (Xml11DeclarationComplete && value == '\u0085'))
            {
                frame.Position++;
                value = await RawPeekAsync(asynchronous, cancellationToken).ConfigureAwait(false);
            }
        }
        if (!Xml11DeclarationComplete && value is '\u0085' or '\u2028')
            Throw(ParserErrorCode.UnsupportedXml11Profile, "NEL and LS are unsupported before or inside the XML declaration.");
        return value == '\r' || (Xml11DeclarationComplete && value is '\u0085' or '\u2028') ? '\n' : value;
    }

    // A synchronous peek of an already-buffered character requires no async builder.
    // Keep the original guarded path for every refill, cancellation, terminal or busy state.
    private ValueTask<int> RawPeekAsync(bool asynchronous, CancellationToken cancellationToken)
    {
        if (!asynchronous && TryPeekBuffered(out int value)) return new ValueTask<int>(value);
        return RawPeekCoreAsync(asynchronous, cancellationToken);
    }

    private bool TryPeekBuffered(out int value)
    {
        if (!AccessBusy && State == ParserInputState.Active && _current is { } frame &&
            (uint)frame.Position < (uint)frame.Length)
        {
            value = frame.Buffer.Span[frame.Position];
            return true;
        }
        value = -1;
        return false;
    }

    // A physical buffer is already charged. Never skip capture, an XML 1.1
    // normalization decision or an entity boundary. Consume the returned span
    // before any source refill. Column overflow stays with ConsumeCharacter.
    private ReadOnlySpan<char> BufferedXml10()
    {
        if (Xml11 || AccessBusy || State != ParserInputState.Active || _capture is not null ||
            _current is not { Entity: null, IsExternalSubset: false } frame)
            return default;
        int limit = Math.Min(frame.Length - frame.Position, int.MaxValue - frame.Location.Column);
        return limit > 0 ? frame.Buffer.Span.Slice(frame.Position, limit) : default;
    }

    // Only for positive, line-break-free prefixes of BufferedXml10().
    private void AdvanceBuffered(int count)
    {
        var frame = _current!;
        frame.Position += count;
        frame.PreviousCr = false;
        frame.SkipXml11Lf = false;
        frame.Location = frame.Location with { Column = frame.Location.Column + count };
    }

    internal bool TrySkipBufferedWhitespace()
    {
        ReadOnlySpan<char> span = BufferedXml10();
        int start = XmlBufferedScan.CountHorizontalWhitespace(span);
        if (start == span.Length || span[start] is not ('\r' or '\n'))
        {
            if (start == 0) return false;
            AdvanceBuffered(start);
            return true;
        }

        // Keep line overflow with ConsumeCharacter. BufferedXml10 already
        // bounds column growth and excludes entity, capture and XML 1.1 input.
        var frame = _current!;
        int limit = Math.Min(512, int.MaxValue - frame.Location.Line);
        if (limit == 0) return false;
        var multiline = span.Slice(start, Math.Min(span.Length - start, limit));
        int end = multiline.IndexOfAnyExcept(Utf8XmlPrimitives.XmlWhitespaceChars);
        if (end >= 0) multiline = multiline[..end];
        int lines = XmlBufferedScan.CountLineBreaks(multiline, start == 0 && frame.PreviousCr, out int column);
        frame.Position += start + multiline.Length;
        frame.PreviousCr = multiline[^1] == '\r';
        frame.SkipXml11Lf = false;
        frame.Location = frame.Location with { Line = frame.Location.Line + lines, Column = column };
        return true;
    }

    internal bool TryReadBufferedPrintableText(bool allowClosingMarks, out ReadOnlySpan<char> text, out bool beforeMarkup)
    {
        var span = BufferedXml10();
        int count = XmlBufferedScan.CountText(span);
        if (count == 0 && !span.IsEmpty)
        {
            if (span[0] == '\t') count = XmlBufferedScan.CountHorizontalWhitespace(span);
            else if (span[0] >= '\uD800') count = XmlBufferedScan.CountHighText(span);
            // A single mark before a control or markup cannot start a useful run.
            else if (allowClosingMarks && span[0] is (']' or '>') && span.Length >= 4 &&
                span[1] is >= ' ' and <= '\uD7FF' and not ('<' or '&'))
                count = XmlBufferedScan.CountTextWithClosingMarks(span);
        }
        text = span[..count];
        beforeMarkup = count < span.Length && span[count] == '<';
        if (count == 0) return false;
        AdvanceBuffered(count);
        return true;
    }

    internal bool TryReadBufferedLiteral(char delimiter, out ReadOnlySpan<char> text)
    {
        var span = BufferedXml10();
        int count = XmlBufferedScan.CountLiteral(span, delimiter);
        text = span[..count];
        if (count == 0) return false;
        AdvanceBuffered(count);
        return true;
    }

    internal bool TryReadCompleteBufferedAttribute(char quote, [NotNullWhen(true)] out string? value)
    {
        value = null;
        var span = BufferedXml10();
        int count = XmlBufferedScan.CountLiteral(span, quote);
        if (count >= span.Length || span[count] != quote) return false;
        value = new string(span[..count]);
        AdvanceBuffered(count + 1);
        return true;
    }

    // Only for compact element content in XML 1.0. A trailing CR needs a
    // refill to decide whether the following LF belongs to this line break.
    internal bool TryReadBufferedTextCharacter(out char value)
    {
        var span = BufferedXml10();
        if (span.IsEmpty || span[0] is not ('\r' or '\n'))
            return TryReadPredefinedReference(span, out value);
        if (span[0] == '\r' && (span.Length == 1 || EolNormalized))
        {
            value = default;
            return false;
        }

        // Keep overflow and CRLF location accounting in the scalar reader.
        ConsumeCharacter(span[0]);
        if (span[0] == '\r' && span[1] == '\n') ConsumeCharacter('\n');
        value = '\n';
        return true;
    }

    internal bool TryReadBufferedPredefinedReference(out char value) =>
        TryReadPredefinedReference(BufferedXml10(), out value);

    // XML 1.0 [66]. A scalar needs at most seven decimal digits or 'x'
    // and six hex digits. Leave longer zero-padded spellings, refills and
    // all errors to the lexer without consuming even the opening '&'.
    internal bool TryReadBufferedNumericReference(out int scalar)
    {
        scalar = default;
        var span = BufferedXml10();
        if (span.Length < 4 || span[0] != '&' || span[1] != '#') return false;

        var body = span[2..];
        int length = body[..Math.Min(body.Length, 8)].IndexOf(';');
        if (length <= 0) return false;
        StackBuffer8<byte> digitsStorage = default;
        Span<byte> digits = digitsStorage.AsSpan(7);
        if (Ascii.FromUtf16(body[..length], digits, out int written) != OperationStatus.Done ||
            !Utf8XmlPrimitives.TryDecodeCharacterReference(digits[..written], out int decoded))
            return false;

        scalar = decoded;
        AdvanceBuffered(length + 3);
        return true;
    }

    private bool TryReadPredefinedReference(ReadOnlySpan<char> span, out char value)
    {
        value = default;
        if (span.Length < 4 || span[0] != '&' || span[1] == '#') return false;
        // The five predefined names are two through four characters long.
        int extra = span.Slice(3, Math.Min(span.Length - 3, 3)).IndexOf(';');
        if (extra < 0 || InternalSubsetReader.Predefined(span.Slice(1, 2 + extra)) is not { } entity) return false;
        value = entity.Character;
        AdvanceBuffered(4 + extra);
        return true;
    }

    // Only the ordinary synchronous QName scanner may request a complete buffered
    // unprefixed name. A witnessed delimiter is required; partial/qualified/non-ASCII
    // names return without changing the input and use the ordinary scanner.
    internal bool TryReadBufferedUnprefixedName([NotNullWhen(true)] out string? name)
    {
        name = null;
        var span = BufferedXml10();
        if (span.Length < 2) return false;
        if (span[0] > '\x7f' || span[0] == ':' || !XmlNameCharacters.IsStart(span[0], FourthEdition)) return false;
        int count = 1 + XmlBufferedScan.CountName(span[1..]);
        if (count == span.Length || span[count] is not (' ' or '\t' or '\r' or '\n' or '/' or '>' or '=')) return false;

        // Physical characters were charged on refill; leave the delimiter unread.
        AdvanceBuffered(count);
        name = new string(span[..count]);
        return true;
    }

    // Only the ordinary synchronous QName scanner may request a continuation, after
    // it has consumed a valid first scalar. The existing edition predicate remains authoritative.
    internal bool TryAppendBufferedNameContinuation(StringBuilder value)
    {
        var span = BufferedXml10();
        if (span.IsEmpty) return false;
        int count = XmlBufferedScan.CountName(span);
        if (count == 0) return false;
        value.Append(span[..count]);
        AdvanceBuffered(count);
        return true;
    }

    // False mode has only completed awaits: transport is selected before any async refill call.
    private async ValueTask<int> RawPeekCoreAsync(bool asynchronous, CancellationToken cancellationToken)
    {
        if (asynchronous) cancellationToken.ThrowIfCancellationRequested();
        RejectReentrancy();
        if (State is ParserInputState.Error or ParserInputState.Closed or ParserInputState.EndOfInput) return -1;
        try
        {
            var frame = _current!;
            if (frame.Position < frame.Length) return frame.Buffer.Span[frame.Position];
            if (!frame.SourceExhausted)
            {
                if (asynchronous)
                    await RefillAsync(cancellationToken).ConfigureAwait(false);
                else
                {
                    int request = GetPhysicalReadRequest();
                    int count;
                    _inCallback = true;
                    try { count = _source.Read(_readBuffer, 0, request); }
                    finally { _inCallback = false; }
                    CommitPhysicalRead(frame, request, count);
                }
                if (frame.Length > 0) return frame.Buffer.Span[0];
            }
            // Entity or external-subset exhaustion is observable; only PopEntity/PopExternalSubset may restore the suspended parent.
            if (!InEntity && !(_current?.IsExternalSubset == true)) State = ParserInputState.EndOfInput;
            return -1;
        }
        catch
        {
            Fault();
            throw;
        }
    }

    // Refill only an exhausted physical frame. No Peek/Read, EOL normalization, capture,
    // location change or entity pop occurs here; a future grammar driver must retain its state.
    internal async ValueTask RefillAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RequireActive();
        if (Interlocked.CompareExchange(ref _asyncRefill, 1, 0) != 0)
            Throw(ParserErrorCode.ReentrantOperation, "A physical refill is already in progress.");
        try
        {
            var frame = _current!;
            if (frame.Entity is not null || frame.IsExternalSubset || frame.Position != frame.Length || frame.SourceExhausted)
                ThrowHelper.ThrowInvalidOperationException("Async refill requires an exhausted, nonterminal physical frame.");
            int request = GetPhysicalReadRequest();
            int count;
            _inCallback = true;
            try
            {
                // Do not abandon an uncooperative read on cancellation: its memory remains leased.
                // An escaping transport failure, including a late failure, retains its identity.
                count = await _source.ReadAsync(_readBuffer.AsMemory(0, request), cancellationToken).ConfigureAwait(false);
            }
            finally { _inCallback = false; }
            cancellationToken.ThrowIfCancellationRequested();
            CommitPhysicalRead(frame, request, count);
            if (count == 0) State = ParserInputState.EndOfInput;
        }
        catch { Fault(); throw; }
        finally { Volatile.Write(ref _asyncRefill, 0); }
    }

    // I/O-free request/commit seam; the driver retains the callback fence and fault boundary.
    // Admit at most one excess character to distinguish exact-limit EOF from over-limit input.
    private int GetPhysicalReadRequest()
    {
        // Rent only on the first physical read. A bucket can exceed both the
        // configured size and the remaining quota, including the one-character probe.
        if (_readBuffer.Length == 0)
        {
            _readBuffer = ArrayPool<char>.Shared.Rent(_bufferSize);
            // A synchronous pool listener can reenter the reader during Rent.
            if (State != ParserInputState.Active)
                Throw(ParserErrorCode.ReentrantOperation, "Parser input changed during buffer acquisition.");
        }
        return Budget.RemainingDocument >= _bufferSize ? _bufferSize : (int)Budget.RemainingDocument + 1;
    }

    private void CommitPhysicalRead(Frame frame, int request, int count)
    {
        if (State != ParserInputState.Active || !ReferenceEquals(_current, frame))
            Throw(ParserErrorCode.ReentrantOperation, "TextReader callback changed parser input state.");
        if (count < 0 || count > request) ThrowHelper.ThrowIOException("TextReader returned an invalid character count.");
        if (!Budget.TryCharge(count, false, out var error)) Throw(error, "XML document character limit exceeded.");
        frame.Position = 0;
        frame.Buffer = count == 0 ? default : _readBuffer.AsMemory(0, count);
        frame.SourceExhausted = count == 0;
    }

    // IsCompleted includes faulted completion: GetResult preserves the original exception.
    // These adapters never wait, and an incomplete operation is an invariant violation.
    internal static T Complete<T>(ValueTask<T> operation)
    {
        if (!operation.IsCompleted) ThrowHelper.ThrowInvalidOperationException("Synchronous parser operation suspended.");
        return operation.GetAwaiter().GetResult();
    }

    internal static void Complete(ValueTask operation)
    {
        if (!operation.IsCompleted) ThrowHelper.ThrowInvalidOperationException("Synchronous parser operation suspended.");
        operation.GetAwaiter().GetResult();
    }

    internal int Read() => Complete(ReadAsync(false, default));

    internal ValueTask<int> ReadAsync(bool asynchronous, CancellationToken cancellationToken)
    {
        // Only XML 1.0 buffered synchronous reads need neither refill nor normalization.
        // The same consumption routine owns location/capture updates on both routes.
        if (!asynchronous && !Xml11 && TryPeekBuffered(out int value))
        {
            try { return new ValueTask<int>(ConsumeCharacter(value)); }
            catch (Exception error) { return ValueTask.FromException<int>(error); }
        }
        return ReadCoreAsync(asynchronous, cancellationToken);
    }

    private async ValueTask<int> ReadCoreAsync(bool asynchronous, CancellationToken cancellationToken) =>
        ConsumeCharacter(await PeekAsync(asynchronous, cancellationToken).ConfigureAwait(false));

    private int ConsumeCharacter(int value)
    {
        if (value < 0) return value;
        var frame = _current!;
        var location = frame.Location;
        char ch = (char)value;
        try
        {
            int line = location.Line, column = location.Column;
            if (ch == '\r' || (ch == '\n' && !frame.PreviousCr)) { line = checked(line + 1); column = 1; }
            else if (ch != '\n') column = checked(column + 1);
            if (_capture is not null && location.EntityId == _captureEntityId) _capture.Append(ch);
            frame.SkipXml11Lf = Xml11 && !InEntity && frame.Buffer.Span[frame.Position] == '\r';
            frame.Position++;
            frame.PreviousCr = ch == '\r';
            frame.Location = location with { Line = line, Column = column };
            return value;
        }
        catch (OverflowException error)
        {
            Throw(ParserErrorCode.LocationLimit, "XML line/column counter exceeds the supported range.", error);
            return -1;
        }
    }

    internal void PushEntity(EntityDefinition entity, InternalSubsetReader? provenance = null, bool padWithSpaces = false)
    {
        RequireActive();
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentException.ThrowIfNullOrEmpty(entity.Name, nameof(entity));
        ArgumentNullException.ThrowIfNull(entity.Text, nameof(entity));
        ArgumentNullException.ThrowIfNull(entity.BaseUri, nameof(entity));
        if (entity.Line <= 0 || entity.Column <= 0) ThrowHelper.ThrowArgumentOutOfRangeException(nameof(entity));
        if (entity.IsUnparsed) Throw(ParserErrorCode.MalformedSubset, "Unparsed entities cannot be referenced as parsed XML.");
        if (entity.IsExternal) RejectExternal();
        if (_activeEntities?.Contains((entity.Name, entity.IsParameter)) == true)
            Throw(ParserErrorCode.RecursiveEntity, $"Recursive entity '{entity.Name}'.");
        if (EntityDepth >= _entityDepthLimit)
            Throw(ParserErrorCode.EntityNestingLimit, "XML entity nesting limit exceeded.");
        if (_nextEntityId == long.MaxValue)
            Throw(ParserErrorCode.EntityNestingLimit, "XML entity invocation identifier limit exceeded.");
        if (!Budget.TryCharge(entity.Text.Length, true, out var error))
            Throw(error, error == ParserErrorCode.DocumentLimit ? "XML document character limit exceeded." : "XML expanded entity character limit exceeded.");

        string content = padWithSpaces && entity.IsParameter ? " " + entity.Text + " " : entity.Text;
        // Charge the entire replacement before publishing the frame, even when it is empty.
        var next = new Frame
        {
            Buffer = content.AsMemory(), SourceExhausted = true,
            Entity = entity, EolNormalized = true,
            ValidatedXml11Text = Xml11 && provenance?.IsValidatedTextEntity(this, entity) == true,
            ValidatedXml11Entity = Xml11 && provenance?.IsValidatedEntity(this, entity) == true,
            Location = new(entity.BaseUri, entity.Line, entity.Column, ++_nextEntityId)
        };
        (_parents ??= new()).Push(_current!);
        (_activeEntities ??= []).Add((entity.Name, entity.IsParameter));
        _current = next;
    }

    internal void PushExternalEntity(EntityDefinition entity, string decodedText, string resolvedUri, bool padWithSpaces = false)
    {
        RequireActive();
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentException.ThrowIfNullOrEmpty(entity.Name, nameof(entity));
        ArgumentNullException.ThrowIfNull(decodedText);
        ArgumentNullException.ThrowIfNull(resolvedUri);
        if (entity.IsUnparsed) Throw(ParserErrorCode.MalformedSubset, "Unparsed entities cannot be referenced as parsed XML.");
        if (_activeEntities?.Contains((entity.Name, entity.IsParameter)) == true)
            Throw(ParserErrorCode.RecursiveEntity, $"Recursive entity '{entity.Name}'.");
        if (EntityDepth >= _entityDepthLimit)
            Throw(ParserErrorCode.EntityNestingLimit, "XML entity nesting limit exceeded.");
        if (_nextEntityId == long.MaxValue)
            Throw(ParserErrorCode.EntityNestingLimit, "XML entity invocation identifier limit exceeded.");
        if (!Budget.TryCharge(decodedText.Length, true, out var error))
            Throw(error, error == ParserErrorCode.DocumentLimit ? "XML document character limit exceeded." : "XML expanded entity character limit exceeded.");

        string content = padWithSpaces && entity.IsParameter ? " " + decodedText + " " : decodedText;
        var next = new Frame
        {
            Buffer = content.AsMemory(), SourceExhausted = true,
            Entity = entity, EolNormalized = true,
            IsExternal = true,
            Location = new(resolvedUri, 1, 1, ++_nextEntityId)
        };
        (_parents ??= new()).Push(_current!);
        (_activeEntities ??= []).Add((entity.Name, entity.IsParameter));
        _externalEntityDepth++;
        _current = next;
    }

    internal void PushExternalSubset(string decodedText, string resolvedUri)
    {
        RequireActive();
        ArgumentNullException.ThrowIfNull(decodedText);
        ArgumentNullException.ThrowIfNull(resolvedUri);
        if (EntityDepth >= _entityDepthLimit)
            Throw(ParserErrorCode.EntityNestingLimit, "XML entity nesting limit exceeded.");
        if (_nextEntityId == long.MaxValue)
            Throw(ParserErrorCode.EntityNestingLimit, "XML entity invocation identifier limit exceeded.");
        if (!Budget.TryCharge(decodedText.Length, false, out var error))
            Throw(error, "XML document character limit exceeded.");

        var next = new Frame
        {
            Buffer = decodedText.AsMemory(), SourceExhausted = true,
            Entity = null, EolNormalized = true,
            IsExternal = true, IsExternalSubset = true,
            Location = new(resolvedUri, 1, 1, ++_nextEntityId)
        };
        (_parents ??= new()).Push(_current!);
        _externalEntityDepth++;
        _inExternalSubset = true;
        _current = next;
    }

    internal void PopExternalSubset()
    {
        RequireActive();
        if (_current is not { IsExternalSubset: true } || _current.Position != _current.Length)
            ThrowHelper.ThrowInvalidOperationException("Only a completely consumed external subset may be popped.");
        _externalEntityDepth--;
        _inExternalSubset = false;
        _current = _parents!.Pop();
    }

    internal void PopEntity()
    {
        RequireActive();
        if (!InEntity || _current!.Position != _current.Length)
            ThrowHelper.ThrowInvalidOperationException("Only a completely consumed entity may be popped.");
        if (_current.IsExternal) _externalEntityDepth--;
        _activeEntities!.Remove((_current.Entity!.Name, _current.Entity.IsParameter));
        _current = _parents!.Pop();
    }

    // Markup callbacks have the same single-owner/fail-closed boundary as source callbacks.
    internal void InvokeCallback(Action callback)
    {
        RequireActive();
        ArgumentNullException.ThrowIfNull(callback);
        _inCallback = true;
        try
        {
            callback();
            if (State != ParserInputState.Active)
                Throw(ParserErrorCode.ReentrantOperation, "Markup callback changed parser input state.");
        }
        catch { Fault(); throw; }
        finally { _inCallback = false; }
    }

    internal T InvokeCallback<T>(Func<T> callback)
    {
        RequireActive();
        ArgumentNullException.ThrowIfNull(callback);
        _inCallback = true;
        try
        {
            T result = callback();
            if (State != ParserInputState.Active)
                Throw(ParserErrorCode.ReentrantOperation, "Callback changed parser input state.");
            return result;
        }
        catch { Fault(); throw; }
        finally { _inCallback = false; }
    }

    internal async ValueTask<T> InvokeCallbackAsync<T>(Func<ValueTask<T>> callback)
    {
        RequireActive();
        ArgumentNullException.ThrowIfNull(callback);
        _inCallback = true;
        try
        {
            T result = await callback().ConfigureAwait(false);
            if (State != ParserInputState.Active)
                Throw(ParserErrorCode.ReentrantOperation, "Async callback changed parser input state.");
            return result;
        }
        catch { Fault(); throw; }
        finally { _inCallback = false; }
    }

    [DoesNotReturn]
    internal void RejectExternal() => Throw(ParserErrorCode.ExternalResource, "External XML entities and DTDs are not permitted.");

    [DoesNotReturn]
    internal void Throw(ParserErrorCode code, string message, Exception? inner = null,
        EntityBoundaryFailureReason? entityBoundaryReason = null) =>
        Throw(code, message, Location, inner, entityBoundaryReason: entityBoundaryReason);

    // Deferred declaration checks may run at EOF; report the saved token, without more input access.
    [DoesNotReturn]
    internal void Throw(ParserErrorCode code, string message, SourceLocation location, Exception? inner = null,
        UnresolvedEntityReference? unresolvedReference = null, EntityBoundaryFailureReason? entityBoundaryReason = null)
    {
        bool? inReplacement = code == ParserErrorCode.EntityBoundaryMismatch && location.EntityId == Location.EntityId
            ? InEntity && !InParameterEntity : null;
        var error = new ParserFailure(code, message, location, inner, unresolvedReference, inReplacement, entityBoundaryReason);
        Fault();
        throw error;
    }

    private bool AccessBusy => _inCallback || Volatile.Read(ref _asyncRefill) != 0;

    private void RejectReentrancy()
    {
        if (AccessBusy)
            Throw(ParserErrorCode.ReentrantOperation, "Reentrant parser input operation.");
    }

    private void RequireActive()
    {
        RejectReentrancy();
        if (State != ParserInputState.Active) ThrowHelper.ThrowInvalidOperationException("Parser input is not active.");
    }

    // Capture physical declaration or subset text, excluding expanded entity frames and quota probes.
    internal void BeginCapture(int capacity = 16)
    {
        RequireActive();
        if (_capture is not null) ThrowHelper.ThrowInvalidOperationException("Input capture is already active.");
        _captureEntityId = Location.EntityId;
        _capture = new StringBuilder(capacity);
    }

    // The closing quote is the last character consumed. A declaration field
    // has no entity expansion or line normalization inside its quotes.
    internal string CapturedDeclarationValue(int length)
    {
        RequireActive();
        var capture = _capture ?? throw new InvalidOperationException("No input capture is active.");
        return capture.ToString(capture.Length - length - 1, length);
    }

    internal string EndCapture()
    {
        RequireActive();
        var capture = _capture ?? throw new InvalidOperationException("No input capture is active.");
        _capture = null;
        return Utf8XmlPrimitives.NormalizeLineEndings(capture.ToString());
    }

    internal void Fault()
    {
        // A rejected callback can fault the input during an awaited refill. The
        // document reader releases the buffer only after its operation settles.
        _capture = null;
        _lastLocation = Location;
        _current = null;
        _parents?.Clear();
        _activeEntities?.Clear();
        _externalEntityDepth = 0;
        _inExternalSubset = false;
        if (State != ParserInputState.Closed) State = ParserInputState.Error;
    }

    internal void ReleaseReadBuffer()
    {
        if (_readBuffer.Length == 0) return;
        char[] buffer = _readBuffer;
        _readBuffer = [];
        if (_poolBuffer)
            ZeroingArrayPool.Return(buffer);
        else
            CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(buffer.AsSpan()));
    }

    public void Dispose()
    {
        RejectReentrancy();
        _capture = null;
        _lastLocation = Location;
        _current = null;
        _parents?.Clear();
        _activeEntities?.Clear();
        _externalEntityDepth = 0;
        _inExternalSubset = false;
        State = ParserInputState.Closed;
        ReleaseReadBuffer();
        // Caller owns the TextReader. No Dispose/Close or URI/resolver access here.
    }
}
