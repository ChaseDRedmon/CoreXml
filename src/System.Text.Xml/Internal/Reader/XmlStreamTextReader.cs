// Portions adapted from .NET runtime. Licensed under the MIT license.
// See DOTNET-LICENSE.txt and PROVENANCE.md in this directory.

using System.Buffers;

namespace System.Text.Xml.Internal.Reader;

// Strict, non-owning byte bridge. CandidateXmlReader remains the only declaration parser.
internal sealed class XmlStreamTextReader : TextReader
{
    private enum Kind { Utf8, Utf16Le, Utf16Be, Utf32Le, Utf32Be, Latin1, Ascii, Windows1252 }
    private readonly Stream _source;
    private readonly bool _strictUtf8Utf16;
    private readonly bool _allowLatin1AndWindows1252;
    private readonly bool _historicalExperimentalSemantics;
    private readonly byte[] _bytes;
    private readonly char[] _characters = new char[2];
    private ParserInput? _input;
    private Encoding? _encoding;
    private Decoder? _decoder;
    private DecoderFallbackException? _decodingError;
    private Kind _kind;
    private int _bytePosition, _byteLength, _characterPosition, _characterLength;
    private bool _initialized, _configured, _bom, _eof, _closed;
    private bool _utf8ScalarBoundary;
    private volatile bool _failed;
    private readonly object _operationGate = new();
    private bool _reading;

    internal XmlStreamTextReader(Stream source, bool strictUtf8Utf16 = false, bool historicalExperimentalSemantics = false,
        bool allowLatin1AndWindows1252 = false, int byteBufferSize = 4096)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        if (byteBufferSize is < 4 or > 4096) throw new ArgumentOutOfRangeException(nameof(byteBufferSize));
        _bytes = new byte[byteBufferSize];
        _strictUtf8Utf16 = strictUtf8Utf16;
        _historicalExperimentalSemantics = historicalExperimentalSemantics;
        _allowLatin1AndWindows1252 = allowLatin1AndWindows1252;
    }
    internal string? EncodingName => _encoding?.WebName;
    internal void Attach(ParserInput input)
    {
        RejectPendingRead();
        if (_input is not null) throw new InvalidOperationException("Byte input is already attached.");
        _input = input;
    }

    public override int Read(char[] buffer, int index, int count)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        if (index > buffer.Length || count > buffer.Length - index) throw new ArgumentOutOfRangeException(nameof(count));
        BeginRead(needsOwner: count != 0);
        try
        {
            if (_failed || count == 0) return 0;
            CheckReadState();
            int written;
            while (!TryReadBuffered(buffer.AsSpan(index, count), out written))
            {
                var (offset, request) = GetRawReadRequest();
                int read = _source.Read(_bytes, offset, request);
                CommitRawRead(offset, request, read);
            }
            CheckReadState();
            return written;
        }
        catch { Fault(); throw; }
        finally { EndRead(); }
    }

    public override async ValueTask<int> ReadAsync(Memory<char> buffer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        BeginRead(needsOwner: !buffer.IsEmpty);
        try
        {
            if (_failed || buffer.IsEmpty) return 0;
            CheckReadState();
            int written;
            while (!TryReadBuffered(buffer.Span, out written))
            {
                var (offset, request) = GetRawReadRequest();
                // Await settlement even if cancellation is ignored. A late source exception wins.
                int read = await _source.ReadAsync(_bytes.AsMemory(offset, request), cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                CommitRawRead(offset, request, read);
            }
            cancellationToken.ThrowIfCancellationRequested();
            CheckReadState();
            return written;
        }
        catch { Fault(); throw; }
        finally { EndRead(); }
    }

    // I/O-free buffered stage: false requests raw input with no output; true completes this Read,
    // possibly with zero characters at EOF. Only the drivers acquire more bytes.
    private bool TryReadBuffered(Span<char> buffer, out int written)
    {
        written = 0;
        if (!_initialized)
        {
            if (_byteLength < 4 && !_eof) return false;
            SelectSignature();
        }
        while (written < buffer.Length)
        {
            if (_characterPosition < _characterLength)
            {
                int copy = Math.Min(buffer.Length - written, _characterLength - _characterPosition);
                _characters.AsSpan(_characterPosition, copy).CopyTo(buffer[written..]);
                _characterPosition += copy;
                written += copy;
                if (!_configured) return true;
                continue;
            }
            // Publish and let ParserInput consume the valid prefix before locating the fault.
            // A known decoding failure must never trigger another raw read.
            if (_decodingError is not null)
                _input!.Throw(ParserErrorCode.InvalidEncoding, "Invalid or truncated XML byte sequence.", _decodingError);
            if (_bytePosition == _byteLength && !_eof)
                return written > 0;
            // Only configured UTF-8 at a proven empty scalar state can widen ASCII directly.
            // Stop before every non-ASCII byte; all other decoding retains the strict prefix behavior.
            if (_configured && _utf8ScalarBoundary)
            {
                int available = Math.Min(_byteLength - _bytePosition, buffer.Length - written);
                if (available >= 16)
                {
                    ReadOnlySpan<byte> bytes = _bytes.AsSpan(_bytePosition, available);
                    int ascii = bytes.IndexOfAnyExceptInRange((byte)0, (byte)0x7f);
                    if (ascii < 0) ascii = available;
                    if (ascii >= 16)
                    {
                        if (Ascii.ToUtf16(bytes[..ascii], buffer.Slice(written, ascii), out int converted) != OperationStatus.Done || converted != ascii)
                            throw new InvalidOperationException("ASCII decoding did not complete.");
                        _bytePosition += ascii;
                        written += ascii;
                        continue;
                    }
                }
            }
            // Convert does not report a valid prefix when strict fallback throws. Feed one byte
            // so only the failing scalar can be unpublished, including across raw-read boundaries.
            // Before selection this also prevents decoding past the declaration's final '>'.
            int offered = Math.Min(1, _byteLength - _bytePosition);
            bool staged = !_configured || buffer.Length - written == 1;
            Span<char> destination = staged ? _characters : buffer[written..];
            bool flush = _eof && offered == _byteLength - _bytePosition;
            int bytesUsed, charsUsed;
            bool completed;
            try
            {
                _decoder!.Convert(_bytes.AsSpan(_bytePosition, offered), destination, flush,
                    out bytesUsed, out charsUsed, out completed);
            }
            catch (DecoderFallbackException error)
            {
                _decodingError = error;
                if (written > 0) return true;
                _input!.Throw(ParserErrorCode.InvalidEncoding, "Invalid or truncated XML byte sequence.", error);
                throw;
            }
            // One offered byte and room for an entire scalar: output after consuming a byte
            // proves that scalar is complete. A consumed byte with no output may be pending.
            if (_kind == Kind.Utf8 && bytesUsed != 0) _utf8ScalarBoundary = charsUsed != 0;
            _bytePosition += bytesUsed;
            if (staged)
            {
                _characterPosition = 0;
                _characterLength = charsUsed;
            }
            else written += charsUsed;
            if (bytesUsed == 0 && charsUsed == 0)
            {
                if (flush && completed) return true;
                throw new IOException("XML decoder made no progress.");
            }
        }
        return true;
    }

    internal void CompleteEncoding(string? name)
    {
        RejectPendingRead();
        if (_configured) return;
        // Classify names without selecting a decoder. A recognized physical conflict must
        // not be masked by the public profile's smaller declaration allowlist.
        bool unsupportedPublicDeclaration = _strictUtf8Utf16 && name is not null &&
            !name.Equals("utf-8", StringComparison.OrdinalIgnoreCase) &&
            !name.Equals("utf-16", StringComparison.OrdinalIgnoreCase) &&
            !name.Equals("utf-16le", StringComparison.OrdinalIgnoreCase) &&
            !name.Equals("utf-16be", StringComparison.OrdinalIgnoreCase) &&
            !(_allowLatin1AndWindows1252 && (name.Equals("iso-8859-1", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("latin1", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("windows-1252", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("cp1252", StringComparison.OrdinalIgnoreCase)));
        bool authoritativeSignature = _bom || _kind != Kind.Utf8;
        Kind requested = _kind;
        // Historical direct-reader controls retain their original folding bound.
        // .NET v10.0.8 EncodingData.cs, lines 20–61 (pinned in PROVENANCE.md).
        // Longest private Core alias: x-unicode-1-1-utf-8 (19 ASCII characters).
        int maxEncodingNameLength = _historicalExperimentalSemantics ? 15 : 19;
        // Bound normalization even when the declaration contains an untrusted long name.
        switch (name is not null && name.Length > maxEncodingNameLength ? string.Empty : name?.ToLowerInvariant())
        {
            case null:
                if (_kind is Kind.Utf32Le or Kind.Utf32Be || (!_bom && _kind != Kind.Utf8))
                    Fail("This byte signature requires an explicit encoding declaration.");
                requested = _kind;
                break;
            case "utf-16":
                if (!_bom || _kind is not (Kind.Utf16Le or Kind.Utf16Be))
                    Fail("Generic UTF-16 requires a matching byte-order mark.");
                requested = _kind;
                break;
            // Native CheckEncoding preserves detected UTF-16 order for UCS-2 names.
            // Unlike generic utf-16 above, these aliases also admit its no-BOM signature.
            case "ucs-2" when !_historicalExperimentalSemantics:
            case "iso-10646-ucs-2" when !_historicalExperimentalSemantics:
                if (_kind is not (Kind.Utf16Le or Kind.Utf16Be) &&
                    (!unsupportedPublicDeclaration || authoritativeSignature))
                    Fail("UCS-2 declaration contradicts the byte signature.");
                requested = _kind;
                break;
            case "ucs-4" when !_historicalExperimentalSemantics:
            case "utf-32":
            case "iso-10646-ucs-4":
                if (_kind is not (Kind.Utf32Le or Kind.Utf32Be) &&
                    (!unsupportedPublicDeclaration || authoritativeSignature))
                    Fail("UTF-32 declaration contradicts the byte signature.");
                requested = _kind;
                break;
            case "unicode-1-1-utf-8" when !_historicalExperimentalSemantics:
            case "unicode-2-0-utf-8" when !_historicalExperimentalSemantics:
            case "x-unicode-1-1-utf-8" when !_historicalExperimentalSemantics:
            case "x-unicode-2-0-utf-8" when !_historicalExperimentalSemantics:
            case "utf-8": requested = Kind.Utf8; break;
            case "unicode" when !_historicalExperimentalSemantics:
            case "utf-16le": requested = Kind.Utf16Le; break;
            case "unicodefffe" when !_historicalExperimentalSemantics:
            case "utf-16be": requested = Kind.Utf16Be; break;
            case "utf-32le": requested = Kind.Utf32Le; break;
            case "utf-32be": requested = Kind.Utf32Be; break;
            case "iso-ir-100" when !_historicalExperimentalSemantics:
            case "iso8859-1" when !_historicalExperimentalSemantics:
            case "iso-8859-1":
            case "iso_8859-1":
            case "latin1":
            case "l1":
            case "ibm819":
            case "cp819":
            case "csisolatin1": requested = Kind.Latin1; break;
            case "windows-1252" when _allowLatin1AndWindows1252:
            case "cp1252" when _allowLatin1AndWindows1252:
                requested = Kind.Windows1252; break;
            case "ansi_x3.4-1968" when !_historicalExperimentalSemantics:
            case "ansi_x3.4-1986" when !_historicalExperimentalSemantics:
            case "cp367" when !_historicalExperimentalSemantics:
            case "csascii" when !_historicalExperimentalSemantics:
            case "ibm367" when !_historicalExperimentalSemantics:
            case "iso-ir-6" when !_historicalExperimentalSemantics:
            case "iso646-us" when !_historicalExperimentalSemantics:
            case "us" when !_historicalExperimentalSemantics:
            case "us-ascii":
            case "ascii": requested = Kind.Ascii; break;
            default:
                if (unsupportedPublicDeclaration) break;
                _input!.Throw(ParserErrorCode.UnsupportedEncoding, "Unsupported XML encoding name: " +
                    (name is { Length: > 64 } ? name[..64] + "..." : name));
                return;
        }
        if (requested != _kind && authoritativeSignature)
            Fail("XML encoding declaration contradicts the byte-order mark or signature.");
        // Reject excluded declarations before decoder selection or any payload decoding.
        // Unknown names and names without an authoritative conflict keep this exact reason.
        if (unsupportedPublicDeclaration)
            _input!.Throw(ParserErrorCode.UnsupportedEncoding, _allowLatin1AndWindows1252
                ? "The public byte reader supports only UTF-8, UTF-16, ISO-8859-1 and Windows-1252 encoding declarations."
                : "The public byte reader supports only UTF-8 and UTF-16 encoding declarations.");
        if (requested != _kind)
        {
            if (requested is not (Kind.Latin1 or Kind.Ascii or Kind.Windows1252))
                Fail("XML encoding declaration contradicts the byte-order mark or signature.");
            // The declaration parser has consumed its final ASCII '>' before this hook.
            // No payload has been decoded, and published characters are never replayed.
            if (_characterPosition != _characterLength) Fail("Encoding selection has pending decoded characters.");
            SetDecoder(requested);
        }
        _configured = true;
    }

    private void SelectSignature()
    {
        var prefix = _bytes.AsSpan(0, _byteLength);
        int skip = 0;
        if (prefix.StartsWith(new byte[] { 0, 0, 0xFE, 0xFF })) { _kind = Kind.Utf32Be; skip = 4; }
        else if (prefix.StartsWith(new byte[] { 0xFF, 0xFE, 0, 0 })) { _kind = Kind.Utf32Le; skip = 4; }
        else if (prefix.StartsWith(new byte[] { 0, 0, 0xFF, 0xFE }) || prefix.StartsWith(new byte[] { 0xFE, 0xFF, 0, 0 }))
            UnsupportedSignature();
        else if (prefix.StartsWith(new byte[] { 0xEF, 0xBB, 0xBF })) { _kind = Kind.Utf8; skip = 3; }
        else if (prefix.StartsWith(new byte[] { 0xFE, 0xFF })) { _kind = Kind.Utf16Be; skip = 2; }
        else if (prefix.StartsWith(new byte[] { 0xFF, 0xFE })) { _kind = Kind.Utf16Le; skip = 2; }
        else if (prefix.StartsWith(new byte[] { 0, 0, 0, 0x3C })) _kind = Kind.Utf32Be;
        else if (prefix.StartsWith(new byte[] { 0x3C, 0, 0, 0 })) _kind = Kind.Utf32Le;
        else if (prefix.StartsWith(new byte[] { 0, 0, 0x3C, 0 }) || prefix.StartsWith(new byte[] { 0, 0x3C, 0, 0 }) ||
            prefix.StartsWith(new byte[] { 0x4C, 0x6F, 0xA7, 0x94 })) UnsupportedSignature();
        else if (prefix.StartsWith(new byte[] { 0, 0x3C, 0, 0x3F })) _kind = Kind.Utf16Be;
        else if (prefix.StartsWith(new byte[] { 0x3C, 0, 0x3F, 0 })) _kind = Kind.Utf16Le;
        else _kind = Kind.Utf8;
        // Reject excluded signatures before creating a decoder or publishing any characters.
        if (_strictUtf8Utf16 && _kind is not (Kind.Utf8 or Kind.Utf16Le or Kind.Utf16Be))
            UnsupportedSignature();
        _bom = skip != 0;
        _bytePosition = skip;
        SetDecoder(_kind);
        _initialized = true;
    }

    private (int Offset, int Count) GetRawReadRequest()
    {
        CheckReadState();
        return !_initialized ? (_byteLength, 4 - _byteLength)
            // ponytail: preselection reads one byte; add bounded raw read-ahead if header IO dominates.
            : (0, _configured ? _bytes.Length : 1);
    }

    private void CommitRawRead(int offset, int count, int read)
    {
        CheckReadState();
        if (read < 0 || read > count) throw new IOException("Stream returned an invalid byte count.");
        if (read == 0) _eof = true;
        if (!_initialized) _byteLength = offset + read;
        else { _bytePosition = 0; _byteLength = read; }
    }

    private void BeginRead(bool needsOwner)
    {
        lock (_operationGate)
        {
            RejectPendingRead();
            ObjectDisposedException.ThrowIf(_closed, this);
            // A missing owner is an admission error, not a terminal transport fault.
            if (!_failed && needsOwner && _input is null)
                throw new InvalidOperationException("Byte input needs a parser owner.");
            _reading = true;
        }
    }

    private void CheckReadState()
    {
        // ParserInput is inside its source callback; do not enter its reentrancy guard.
        if (_failed || _input!.State != ParserInputState.Active)
            _input!.Throw(ParserErrorCode.ReentrantOperation, "Stream callback changed parser input state.");
    }

    private void RejectPendingRead()
    {
        lock (_operationGate)
        {
            if (!_reading) return;
            Fault();
            if (_input is null) throw new InvalidOperationException("A byte input read is already in progress.");
            _input.Throw(ParserErrorCode.ReentrantOperation, "A byte input read is already in progress.");
        }
    }

    private void EndRead()
    {
        lock (_operationGate)
        {
            if (_failed) ClearBuffers();
            _reading = false;
        }
    }

    private void SetDecoder(Kind kind)
    {
        _kind = kind;
        _encoding = kind switch
        {
            Kind.Utf8 => new UTF8Encoding(false, true),
            Kind.Utf16Le => new UnicodeEncoding(false, false, true),
            Kind.Utf16Be => new UnicodeEncoding(true, false, true),
            Kind.Utf32Le => new UTF32Encoding(false, false, true),
            Kind.Utf32Be => new UTF32Encoding(true, false, true),
            Kind.Latin1 => Strict(Encoding.Latin1),
            Kind.Ascii => Strict(Encoding.ASCII),
            Kind.Windows1252 => CodePagesEncodingProvider.Instance.GetEncoding(1252, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)
                ?? throw new InvalidOperationException("The Windows-1252 decoder is unavailable."),
            _ => throw new InvalidOperationException("Unknown XML encoding kind.")
        };
        _decoder = _encoding.GetDecoder();
        _utf8ScalarBoundary = kind == Kind.Utf8;
    }

    private static Encoding Strict(Encoding encoding)
    {
        var strict = (Encoding)encoding.Clone();
        strict.EncoderFallback = EncoderFallback.ExceptionFallback;
        strict.DecoderFallback = DecoderFallback.ExceptionFallback;
        return strict;
    }

    private void Fail(string message) => _input!.Throw(ParserErrorCode.InvalidEncoding, message);
    private void UnsupportedSignature() => _input!.Throw(ParserErrorCode.UnsupportedEncoding, "Unsupported XML byte signature/order.");
    internal void Fault()
    {
        lock (_operationGate)
        {
            _failed = true;
            // A pending transport still owns the byte memory until its await settles.
            if (!_reading) ClearBuffers();
        }
    }

    private void ClearBuffers()
    {
        _bytePosition = _byteLength = _characterPosition = _characterLength = 0;
        Array.Clear(_bytes);
        Array.Clear(_characters);
        _decoder = null;
        _utf8ScalarBoundary = false;
        _decodingError = null;
    }
    protected override void Dispose(bool disposing)
    {
        lock (_operationGate)
        {
            RejectPendingRead();
            Fault();
            _closed = true;
        }
        base.Dispose(disposing);
        // Own this wrapper only. Never dispose/close/seek the caller's stream.
    }
}
