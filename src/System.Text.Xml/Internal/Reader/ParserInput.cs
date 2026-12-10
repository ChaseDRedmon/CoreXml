// Portions adapted from .NET runtime. Licensed under the MIT license.
// See DOTNET-LICENSE.txt and PROVENANCE.md in this directory.

using System.Diagnostics.CodeAnalysis;

namespace System.Text.Xml.Internal.Reader;

// Controlled adaptation of ParsingState, ReadData, PushInternalEntity and quota accounting.
// This is decoded input machinery, NOT an XmlReader, decoder, or complete DTD parser.
internal sealed class ParserInput : IDisposable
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
    }

    private readonly TextReader _source;
    private readonly char[] _readBuffer;
    private readonly Stack<Frame> _parents = new();
    private readonly HashSet<(string Name, bool IsParameter)> _activeEntities = new();
    private readonly int _entityDepthLimit;
    private Frame? _current;
    private SourceLocation _lastLocation;
    private long _nextEntityId;
    private bool _inCallback;
    private int _asyncRefill;
    private StringBuilder? _capture;
    private long _captureEntityId;

    internal ParserInput(TextReader source, long documentLimit = 16 * 1024 * 1024,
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
        _readBuffer = new char[bufferSize];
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
    internal bool InParameterEntity => _current?.Entity?.IsParameter == true;
    // ponytail: O(entity depth) on missing bindings; cache per-frame ancestry only if profiling warrants it.
    internal bool InParameterEntityExpansion => _activeEntities.Any(static entity => entity.IsParameter);
    internal int EntityDepth => _parents.Count;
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

    // I/O-free XML 1.0 physical text consumption for the synchronous content loop only.
    // The buffer was charged on refill. Keep normalization, references, brackets and all
    // other characters in the existing grammar/character path.
    internal bool TryAppendBufferedPrintableText(StringBuilder value)
    {
        if (Xml11 || AccessBusy || State != ParserInputState.Active || _capture is not null ||
            _current is not { Entity: null } frame)
            return false;
        // Consume the same safe prefix as the per-character path if column capacity runs out.
        int limit = Math.Min(frame.Length - frame.Position, int.MaxValue - frame.Location.Column);
        if (limit <= 0) return false;
        ReadOnlySpan<char> span = frame.Buffer.Span.Slice(frame.Position, limit);
        int count = 0;
        while (count < span.Length && span[count] is >= ' ' and <= '~' and not ('<' or '&' or ']' or '>')) count++;
        if (count == 0) return false;
        value.Append(span[..count]);
        frame.Position += count;
        frame.PreviousCr = false;
        frame.SkipXml11Lf = false;
        frame.Location = frame.Location with { Column = frame.Location.Column + count };
        return true;
    }

    // Only the ordinary synchronous QName scanner may request a complete buffered
    // unprefixed name. A witnessed delimiter is required; partial/qualified/non-ASCII
    // names return without changing the input and use the ordinary scanner.
    internal bool TryReadBufferedUnprefixedName([NotNullWhen(true)] out string? name)
    {
        name = null;
        if (Xml11 || AccessBusy || State != ParserInputState.Active || _capture is not null ||
            _current is not { Entity: null } frame)
            return false;
        int limit = Math.Min(frame.Length - frame.Position, int.MaxValue - frame.Location.Column);
        if (limit < 2) return false;
        ReadOnlySpan<char> span = frame.Buffer.Span.Slice(frame.Position, limit);
        if (span[0] > '\x7f' || span[0] == ':' || !XmlNameCharacters.IsStart(span[0], FourthEdition)) return false;
        int count = 1;
        while (count < span.Length && span[count] <= '\x7f' && span[count] != ':' &&
            XmlNameCharacters.IsCharacter(span[count], FourthEdition)) count++;
        if (count == span.Length || span[count] is not (' ' or '\t' or '\r' or '\n' or '/' or '>' or '=')) return false;

        // Physical characters were charged on refill; leave the delimiter unread.
        frame.Position += count;
        frame.PreviousCr = false;
        frame.SkipXml11Lf = false;
        frame.Location = frame.Location with { Column = frame.Location.Column + count };
        name = new string(span[..count]);
        return true;
    }

    // Only the ordinary synchronous QName scanner may request a continuation, after
    // it has consumed a valid first scalar. The existing edition predicate remains authoritative.
    internal bool TryAppendBufferedNameContinuation(StringBuilder value)
    {
        if (Xml11 || AccessBusy || State != ParserInputState.Active || _capture is not null ||
            _current is not { Entity: null } frame)
            return false;
        int limit = Math.Min(frame.Length - frame.Position, int.MaxValue - frame.Location.Column);
        if (limit <= 0) return false;
        ReadOnlySpan<char> span = frame.Buffer.Span.Slice(frame.Position, limit);
        int count = 0;
        while (count < span.Length && span[count] <= '\x7f' && span[count] != ':' &&
            XmlNameCharacters.IsCharacter(span[count], FourthEdition)) count++;
        if (count == 0) return false;
        value.Append(span[..count]);
        frame.Position += count;
        frame.PreviousCr = false;
        frame.SkipXml11Lf = false;
        frame.Location = frame.Location with { Column = frame.Location.Column + count };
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
            // Entity exhaustion is observable; only PopEntity may restore the suspended parent.
            if (!InEntity) State = ParserInputState.EndOfInput;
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
            if (frame.Entity is not null || frame.Position != frame.Length || frame.SourceExhausted)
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
    private int GetPhysicalReadRequest() => Budget.RemainingDocument >= _readBuffer.Length
        ? _readBuffer.Length : (int)Budget.RemainingDocument + 1;

    private void CommitPhysicalRead(Frame frame, int request, int count)
    {
        if (State != ParserInputState.Active || !ReferenceEquals(_current, frame))
            Throw(ParserErrorCode.ReentrantOperation, "TextReader callback changed parser input state.");
        if (count < 0 || count > request) ThrowHelper.ThrowIOException("TextReader returned an invalid character count.");
        if (!Budget.TryCharge(count, false, out var error)) Throw(error, "XML document character limit exceeded.");
        frame.Position = 0;
        frame.Buffer = _readBuffer.AsMemory(0, count);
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

    internal void PushEntity(EntityDefinition entity, InternalSubsetReader? provenance = null)
    {
        RequireActive();
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentException.ThrowIfNullOrEmpty(entity.Name, nameof(entity));
        ArgumentNullException.ThrowIfNull(entity.Text, nameof(entity));
        ArgumentNullException.ThrowIfNull(entity.BaseUri, nameof(entity));
        if (entity.Line <= 0 || entity.Column <= 0) ThrowHelper.ThrowArgumentOutOfRangeException(nameof(entity));
        if (entity.IsUnparsed) Throw(ParserErrorCode.MalformedSubset, "Unparsed entities cannot be referenced as parsed XML.");
        if (entity.IsExternal) RejectExternal();
        if (_activeEntities.Contains((entity.Name, entity.IsParameter)))
            Throw(ParserErrorCode.RecursiveEntity, $"Recursive entity '{entity.Name}'.");
        if (_parents.Count >= _entityDepthLimit)
            Throw(ParserErrorCode.EntityNestingLimit, "XML entity nesting limit exceeded.");
        if (_nextEntityId == long.MaxValue)
            Throw(ParserErrorCode.EntityNestingLimit, "XML entity invocation identifier limit exceeded.");
        if (!Budget.TryCharge(entity.Text.Length, true, out var error))
            Throw(error, error == ParserErrorCode.DocumentLimit ? "XML document character limit exceeded." : "XML expanded entity character limit exceeded.");

        // Charge the entire replacement before publishing the frame, even when it is empty.
        var next = new Frame
        {
            Buffer = entity.Text.AsMemory(), SourceExhausted = true,
            Entity = entity, EolNormalized = true,
            ValidatedXml11Text = Xml11 && provenance?.IsValidatedTextEntity(this, entity) == true,
            Location = new(entity.BaseUri, entity.Line, entity.Column, ++_nextEntityId)
        };
        _parents.Push(_current!);
        _activeEntities.Add((entity.Name, entity.IsParameter));
        _current = next;
    }

    internal void PopEntity()
    {
        RequireActive();
        if (!InEntity || _current!.Position != _current.Length)
            ThrowHelper.ThrowInvalidOperationException("Only a completely consumed entity may be popped.");
        _activeEntities.Remove((_current.Entity!.Name, _current.Entity.IsParameter));
        _current = _parents.Pop();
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

    // Captures consumed physical subset text only, never expanded entity frames or quota probes.
    internal void BeginCapture()
    {
        RequireActive();
        if (_capture is not null) ThrowHelper.ThrowInvalidOperationException("Input capture is already active.");
        _captureEntityId = Location.EntityId;
        _capture = new StringBuilder();
    }

    internal string EndCapture()
    {
        RequireActive();
        var capture = _capture ?? throw new InvalidOperationException("No input capture is active.");
        _capture = null;
        return capture.ToString().Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
    }

    internal void Fault()
    {
        // Releasing frames does not clear or dispose the fixed read buffer/source. An awaited
        // refill retains both until settlement, then rejects commit because State is terminal.
        _capture = null;
        _lastLocation = Location;
        _current = null;
        _parents.Clear();
        _activeEntities.Clear();
        if (State != ParserInputState.Closed) State = ParserInputState.Error;
    }

    public void Dispose()
    {
        RejectReentrancy();
        _capture = null;
        _lastLocation = Location;
        _current = null;
        _parents.Clear();
        _activeEntities.Clear();
        State = ParserInputState.Closed;
        // Caller owns the TextReader. No Dispose/Close or URI/resolver access here.
    }
}
