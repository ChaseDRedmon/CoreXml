using System;
using System.Buffers;
using System.Collections.Generic;
using System.Text;
using System.Text.Xml.Internal;

namespace System.Text.Xml;

/// <summary>Bounded XML 1.0 UTF-8 push reader; Fifth Edition and namespace-free by default.
/// Not a replacement serializer backend, general XML parser, or conformance claim.
/// Feed consumes each byte once, retaining only owned decoder/grammar state. Only an initial
/// UTF-8 BOM at byte zero is consumed; UTF-16/32 are rejected. Otherwise U+FEFF is
/// an ordinary XML scalar, legal in names, text and attribute values, but not XML
/// whitespace outside the root. Numeric references to U+FEFF remain character data.
/// One root; attributes, text and empty elements only. Default mode accepts NCNames
/// and rejects xmlns attributes/colons. Opt-in namespace mode resolves QNames and scoped
/// declarations, publishing complete validated start tags in source order. No XML
/// declarations, DTD, comments, PI, CDATA or external entities by default. Independent
/// lexicalMode admits XML 1.0 UTF-8 declarations, comments, PI and CDATA; DTD remains forbidden.
/// Literal CR/CRLF become LF; literal attribute XML whitespace becomes space. References
/// retain their referenced characters. Text events are emitted at markup boundaries, not
/// feed boundaries; empty text is omitted. Empty elements emit StartElement and EndElement.
/// Returned arrays and immutable strings are owned and remain valid across later calls.
/// No application callbacks are invoked. Instances are not thread-safe.
/// </summary>
public sealed partial class Utf8XmlReader
{
    public enum TokenKind { StartElement, Attribute, Text, EndElement, NamespaceDeclaration,
        XmlDeclaration, ProcessingInstruction, Comment, CData, DocumentWhitespace }
    public sealed record Token(TokenKind Kind, string Name, string Value)
    {
        public string NamespaceUri { get; init; } = "";

        /// <summary>Matches an element, attribute or namespace declaration's stored expanded
        /// name using allocation-free ordinal comparisons (local name first). Other kinds and
        /// empty local names never match. Does not validate names or resolve namespaces.</summary>
        public bool HasExpandedName(ReadOnlySpan<char> localName, ReadOnlySpan<char> namespaceUri)
        {
            if (Kind is not (TokenKind.StartElement or TokenKind.EndElement or
                TokenKind.Attribute or TokenKind.NamespaceDeclaration) ||
                localName.IsEmpty || Name is null || NamespaceUri is null)
                return false;

            ReadOnlySpan<char> name = Name.AsSpan();
            int colon = name.IndexOf(':');
            if (colon >= 0)
            {
                // Caller-created tokens are not revalidated, but malformed separators must not match.
                if (colon == 0 || colon == name.Length - 1) return false;
                name = name[(colon + 1)..];
                if (name.IndexOf(':') >= 0) return false;
            }
            return name.SequenceEqual(localName) && NamespaceUri.AsSpan().SequenceEqual(namespaceUri);
        }
    }

    /// <summary>All limits are positive. Character limits count UTF-16 code units; document
    /// limit counts physical bytes including BOM. Token limit counts physical Unicode scalars
    /// since the preceding event (including syntax); in namespace mode a staged start tag
    /// is one such interval. Output counts all event name/value/namespace URI units.
    /// Bounds are checked before growth; storage is bounded by these limits, not input chunks.
    /// </summary>
    public sealed record Limits(int MaxDepth = 64, int MaxAttributes = 256,
        int MaxNameCharacters = 1024, int MaxTokenScalars = 1048576,
        int MaxOutputCharacters = 16777216, int MaxTokens = 1048576,
        long MaxDocumentBytes = 67108864);

    private enum State { Content, Open, StartName, Between, AttributeName, BeforeEquals,
        BeforeValue, Value, AfterValue, EmptyClose, EndName, EndClose, Reference }
    private const int MaxCachedNames = 4096;
    private readonly Limits limits;
    // Cached limit values for the hot read path; avoids the per-byte `limits.X` record indirection.
    private readonly int _maxDepth;
    private readonly int _maxAttributes;
    private readonly int _maxNameCharacters;
    private readonly int _maxTokenScalars;
    private readonly int _maxOutputCharacters;
    private readonly int _maxTokens;
    private readonly long _maxDocumentBytes;
    private readonly bool preserveDocumentWhitespace;
    private readonly bool fourthEdition;
    private readonly Utf8XmlNamespaceScope? namespaces;
    private readonly List<KeyValuePair<string, string>> stagedAttributes = new();
    private int stagedCharacters;
    private readonly Stack<string> elements = new();
    private readonly HashSet<string> attributes = new(StringComparer.Ordinal);
    private readonly StringBuilder buffer = new();
    // Reusable scratch for bulk-appending an ASCII run as chars (bounded to avoid LOH retention).
    private char[] _textScratch = new char[256];
    // Per-instance cache of name strings (bounded to MaxCachedNames). A name that already appeared
    // in this reader is reused instead of allocating a fresh string per occurrence.
    private readonly Dictionary<int, List<string>> nameCache = new();
    private int _nameCacheCount;
    // Running hash of the name currently being built in `buffer` (updated in AppendName/ScanName,
    // reset whenever the buffer is cleared). Lets TakeName skip per-char hash recomputation.
    private int _nameHash;
    private uint referenceName;
    private int referenceLength, referenceValue, referenceRadix;
    private bool referenceNumeric, referenceInvalid;
    private State state, referenceReturn;
    private string attributeName = "";
    private int quote, attributeCount, brackets, tokenScalars, output, tokens;
    private int utfRemaining, utfScalar;
    private byte utfLead; // Nonzero only until the first continuation.
    private long bytes;
    private bool firstScalar = true, skipLf, rootSeen, finished, invalid, feeding;

    /// <summary>
    /// Cumulative physical input bytes admitted by the document-byte quota before decoding,
    /// including BOM and incomplete UTF-8/token bytes. A byte exceeding the document-byte limit is excluded,
    /// although the Feed out position includes it. Other failures after charging include
    /// the detecting byte; EOF-only failures add nothing. Available after success or failure.
    /// Concurrent access, including observation during Feed, is unsupported.
    /// </summary>
    public long BytesProcessed => bytes;

    /// <summary>
    /// Physical admitted-byte prefix observation: true after EF BB BF, false at the first
    /// mismatch (even invalid UTF-8), or null with no admitted bytes or only EF or EF BB.
    /// A pending prefix stays null on final error; true does not establish a valid document,
    /// and false does not identify an encoding. Quota-refused bytes are excluded.
    /// Observe only between settled feeds, including after EOF or failure; concurrent access
    /// is unsupported. This observation does not sniff, retry or change decoding.
    /// </summary>
    public bool? HasUtf8Preamble { get; private set; }

    internal long RemainingDocumentBytes => _maxDocumentBytes - bytes;

    /// <summary>Captures the XML 1.0 edition. In lexical mode Fifth admits VersionNum
    /// 1.[0-9]+; Fourth requires exactly 1.0. Neither enables XML 1.1 semantics.</summary>
    public Utf8XmlReader(Xml10Edition edition, Limits? limits, bool namespaceAware = false,
        bool lexicalMode = false, bool preserveDocumentWhitespace = false)
        : this(limits, namespaceAware, lexicalMode, lexicalMode, preserveDocumentWhitespace,
            XmlEditionPolicy.IsFourth(edition)) { }

    public Utf8XmlReader(Limits? limits = null, bool namespaceAware = false, bool lexicalMode = false)
        : this(limits, namespaceAware, lexicalMode, false) { }

    /// <summary>With lexicalMode, allow any VersionNum 1.[0-9]+ under XML 1.0 Fifth
    /// Edition §2.8. This never enables XML 1.1 body semantics or rewrites input.</summary>
    public Utf8XmlReader(Limits? limits, bool namespaceAware, bool lexicalMode, bool allowXml10VersionNumbers)
        : this(limits, namespaceAware, lexicalMode, allowXml10VersionNumbers, false) { }

    /// <summary>Optionally emits normalized XML whitespace outside the root as
    /// DocumentWhitespace tokens. Preservation requires lexicalMode; all arguments are required.</summary>
    public Utf8XmlReader(Limits? limits, bool namespaceAware, bool lexicalMode,
        bool allowXml10VersionNumbers, bool preserveDocumentWhitespace)
        : this(limits, namespaceAware, lexicalMode, allowXml10VersionNumbers, preserveDocumentWhitespace, false) { }

    internal Utf8XmlReader(Limits? limits, bool namespaceAware, bool lexicalMode,
        bool allowXml10VersionNumbers, bool preserveDocumentWhitespace, bool fourthEdition)
    {
        if (allowXml10VersionNumbers && !lexicalMode)
            throw new ArgumentException("XML version-number opt-in requires lexical mode.", nameof(allowXml10VersionNumbers));
        if (preserveDocumentWhitespace && !lexicalMode)
            throw new ArgumentException("Document whitespace preservation requires lexical mode.", nameof(preserveDocumentWhitespace));
        this.preserveDocumentWhitespace = preserveDocumentWhitespace;
        this.fourthEdition = fourthEdition;
        this.allowXml10VersionNumbers = allowXml10VersionNumbers && !fourthEdition;
        this.lexicalMode = lexicalMode;
        namespaces = namespaceAware ? new Utf8XmlNamespaceScope(fourthEdition) : null;
        this.limits = limits ?? new Limits();
        if (this.limits.MaxDepth <= 0 || this.limits.MaxAttributes <= 0 ||
            this.limits.MaxNameCharacters <= 0 || this.limits.MaxTokenScalars <= 0 ||
            this.limits.MaxOutputCharacters <= 0 || this.limits.MaxTokens <= 0 ||
            this.limits.MaxDocumentBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(limits));
        this._maxDepth = this.limits.MaxDepth;
        this._maxAttributes = this.limits.MaxAttributes;
        this._maxNameCharacters = this.limits.MaxNameCharacters;
        this._maxTokenScalars = this.limits.MaxTokenScalars;
        this._maxOutputCharacters = this.limits.MaxOutputCharacters;
        this._maxTokens = this.limits.MaxTokens;
        this._maxDocumentBytes = this.limits.MaxDocumentBytes;
    }

    /// <summary>Consumes all supplied bytes on success, including incomplete UTF-8 or tokens.
    /// consumed is updated per byte, including a byte rejected by the document quota before
    /// decoding, or the byte detecting any other error. On EOF errors it
    /// equals input length. finalBlock requires complete UTF-8, grammar and exactly one closed
    /// root; empty final calls are supported. Success with finalBlock seals the instance.
    /// Any parsing/quota/allocation failure invalidates it permanently; no events from that
    /// failed call are returned. Earlier events are provisional until successful final EOF.
    /// Later calls after EOF/error throw. Nested Feed calls reject before reader state changes;
    /// concurrent use is unsupported. No rollback, reset, transport or async semantics.
    /// </summary>
    public Token[] Feed(ReadOnlySpan<byte> input, bool finalBlock, out int consumed)
    {
        consumed = 0;
        if (feeding || invalid || finished) throw new InvalidOperationException("Reader is terminal or busy.");
        feeding = true;
        try
        {
            var events = new List<Token>();
            ConsumeSpan(input, events, ref consumed);
            CompleteFeed(finalBlock, events);
            return events.ToArray();
        }
        catch { invalid = true; throw; }
        finally { feeding = false; }
    }

    /// <summary>Feeds a valid sequence whose memory and segment chain must remain stable
    /// throughout the call. Concurrent use is unsupported; nested Feed calls are rejected
    /// before reader state is changed. No input memory is retained.
    /// consumed is the position after the detecting byte on parsing or quota failure,
    /// including a byte rejected by the document quota before decoding. EOF failures
    /// report input.End. Success consumes the entire sequence, including empty end slices.
    /// Events, finalBlock and terminal failure semantics are the same as the span overload.
    /// </summary>
    public Token[] Feed(ReadOnlySequence<byte> input, bool finalBlock, out SequencePosition consumed)
    {
        consumed = input.Start;
        if (feeding || invalid || finished) throw new InvalidOperationException("Reader is terminal or busy.");
        feeding = true;
        try
        {
            var events = new List<Token>();
            SequencePosition next = input.Start;
            while (true)
            {
                SequencePosition segmentStart = next;
                consumed = segmentStart;
                int count = 0;
                try
                {
                    if (!input.TryGet(ref next, out ReadOnlyMemory<byte> memory)) break;
                    // GetSpan may call user code; the busy guard is already held.
                    ConsumeSpan(memory.Span, events, ref count);
                }
                catch
                {
                    // At a segment boundary GetPosition can skip empty segments. Seek only on failure.
                    if (count != 0) consumed = input.GetPosition(count, segmentStart);
                    throw;
                }
            }
            consumed = input.End;
            CompleteFeed(finalBlock, events);
            return events.ToArray();
        }
        catch { invalid = true; throw; }
        finally { feeding = false; }
    }

    private void ConsumeSpan(ReadOnlySpan<byte> input, List<Token> events, ref int consumed)
    {
        int i = 0;
        while (i < input.Length)
        {
            if (lexicalState == LexicalState.None && utfRemaining == 0)
            {
                byte b = input[i];
                // Fast path: bulk scans only apply outside lexical constructs (comments, PIs, CDATA).
                if ((state == State.Content || state == State.Value) && elements.Count > 0)
                {
                    if (b == '&')
                    {
                        ScanReference(input, ref i, ref consumed);
                        continue;
                    }
                    if (state == State.Content && b < 0x80 && b != '<' && b != ']' && b != '>')
                    {
                        ScanText(input, ref i, ref consumed);
                        continue;
                    }
                }
                else if (state == State.StartName || state == State.AttributeName || state == State.EndName)
                {
                    // Bulk-scan a run of ASCII name characters (identical in XML 1.0 4th and 5th Editions).
                    // The first char of an end name must be a name-start char; ':' requires namespace mode.
                    bool noColon = namespaces == null;
                    bool scan = NameScanTable[b] == 0 && !(noColon && b == ':');
                    if (state == State.EndName && buffer.Length == 0 && !XmlNameCharacters.IsStart(b)) scan = false;
                    if (scan)
                    {
                        ScanName(input, ref i, ref consumed, noColon);
                        continue;
                    }
                }
            }
            consumed++;
            ConsumeByte(input[i], events);
            i++;
        }
    }

    // Bulk-scans a run of ASCII text characters in Content state outside lexical mode.
    // Preserves exact ConsumeByte/Scalar quota precedence (DocumentBytes, IsXmlChar, TokenScalars,
    // OutputCharacters) and exact consumed/BytesProcessed offsets on failure.
    private void ScanText(ReadOnlySpan<byte> input, ref int i, ref int consumed)
    {
        int len = input.Length;
        int start = i;
        long docAvail = _maxDocumentBytes - bytes;
        long tokAvail = (long)_maxTokenScalars - tokenScalars;
        long maxSafe = Math.Min(docAvail, tokAvail);
        int scanEnd = start + (int)Math.Min(len - start, Math.Max(0, maxSafe));
        bool hasCr = false;
        bool badChar = false;
        while (i < scanEnd)
        {
            byte code = TextScanTable[input[i]];
            if (code == 1) break;
            if (code == 2) { badChar = true; break; }
            if (code == 3) hasCr = true;
            i++;
        }
        int runLen = i - start;
        if (runLen > 0)
        {
            AppendAsciiTextRun(input.Slice(start, runLen), hasCr, ref consumed);
            bytes += runLen;
            tokenScalars += runLen;
            consumed += runLen;
        }
        if (badChar)
        {
            consumed++;
            bytes++;
            Fail("Forbidden XML character.");
        }
        if (i == scanEnd && i < len)
        {
            byte nextCode = TextScanTable[input[i]];
            if (nextCode != 1)
            {
                consumed++;
                if (docAvail <= tokAvail)
                    Quota("Document byte limit.");
                bytes++;
                if (nextCode == 2)
                    Fail("Forbidden XML character.");
                Quota("Token scalar limit.");
            }
        }
    }

    private void AppendAsciiTextRun(ReadOnlySpan<byte> run, bool hasCr, ref int consumed)
    {
        long maxBuf = (long)_maxOutputCharacters - output - stagedCharacters;
        if (hasCr)
        {
            bool started = false;
            for (int j = 0; j < run.Length; j++)
            {
                byte b = run[j];
                if (skipLf)
                {
                    skipLf = false;
                    if (b == 10) continue; // CRLF: LF dropped.
                }
                char c = b == 13 ? (char)10 : (char)b;
                if (b == 13) skipLf = true;
                if (buffer.Length > maxBuf - 1)
                {
                    int failCount = j + 1;
                    consumed += failCount;
                    bytes += failCount;
                    Quota("Value limit.");
                }
                buffer.Append(c);
                started = true;
            }
            if (started) brackets = 0;
        }
        else
        {
            int begin = 0;
            if (skipLf)
            {
                skipLf = false;
                if (run[0] == 10) begin = 1; // CRLF: leading LF dropped.
            }
            int n = run.Length - begin;
            long outAvail = maxBuf - buffer.Length;
            if (n > outAvail)
            {
                int failCount = begin + (int)Math.Max(0, outAvail) + 1;
                consumed += failCount;
                bytes += failCount;
                Quota("Value limit.");
            }
            if (n > 0)
            {
                AppendAsciiChars(run[begin..]);
                brackets = 0;
            }
        }
    }

    private void AppendAsciiChars(ReadOnlySpan<byte> ascii)
    {
        const int MaxChunk = 4096;
        int scratchLen = Math.Min(ascii.Length, MaxChunk);
        if (scratchLen > _textScratch.Length) _textScratch = new char[scratchLen];
        while (!ascii.IsEmpty)
        {
            int count = Math.Min(ascii.Length, MaxChunk);
            for (int k = 0; k < count; k++) _textScratch[k] = (char)ascii[k];
            buffer.Append(_textScratch.AsSpan(0, count));
            ascii = ascii[count..];
        }
    }

    // Bulk-scans a plain ASCII character/entity reference in Content or Value state.
    // Falls back to ConsumeByte after admitting '&' when ';' is absent or non-ASCII/control/space
    // characters appear before ';', preserving exact per-byte error/UTF-8 offsets.
    private void ScanReference(ReadOnlySpan<byte> input, ref int i, ref int consumed)
    {
        int start = i;
        int len = input.Length;
        int j = i + 1;
        while (j < len)
        {
            byte c = input[j];
            if (c == ';') break;
            if (c <= 0x20 || c >= 0x80)
            {
                j = len;
                break;
            }
            j++;
        }
        if (j >= len)
        {
            consumed++;
            if (bytes == _maxDocumentBytes) Quota("Document byte limit.");
            bytes++;
            if (tokenScalars == _maxTokenScalars) Quota("Token scalar limit.");
            tokenScalars++;
            skipLf = false;
            if (state == State.Content) brackets = 0;
            BeginReference(state);
            i = start + 1;
            return;
        }
        int refBytes = j - start + 1; // '&' + reference characters + ';'
        long docPos = _maxDocumentBytes - bytes + 1;
        long tokPos = (long)_maxTokenScalars - tokenScalars + 1;
        if (docPos <= refBytes && docPos <= tokPos)
        {
            consumed += (int)docPos;
            bytes += docPos - 1;
            Quota("Document byte limit.");
        }
        else if (tokPos <= refBytes && tokPos < docPos)
        {
            consumed += (int)tokPos;
            bytes += tokPos;
            Quota("Token scalar limit.");
        }
        bytes += refBytes;
        tokenScalars += refBytes;
        skipLf = false;
        if (state == State.Content) brackets = 0;
        BeginReference(state);
        consumed += refBytes;
        for (int k = i + 1; k < j; k++) AccumulateReference(input[k]);
        Append(ResolveReference());
        state = referenceReturn;
        i = j + 1;
    }

    // Bulk-scans a run of ASCII name characters in StartName/AttributeName/EndName states.
    private void ScanName(ReadOnlySpan<byte> input, ref int i, ref int consumed, bool noColon)
    {
        int len = input.Length;
        int start = i;
        while (i < len && NameScanTable[input[i]] == 0 && !(noColon && input[i] == ':')) i++;
        int runLen = i - start;
        if (runLen == 0) return;
        // Quotas checked in the same order as the state machine: document byte, token scalar, name, value.
        long docPos = _maxDocumentBytes - bytes + 1;
        long tokPos = (long)_maxTokenScalars - tokenScalars + 1;
        long namePos = (long)_maxNameCharacters - buffer.Length + 1;
        long valPos = (long)_maxOutputCharacters - output - stagedCharacters - buffer.Length + 1;
        long minPos = Math.Min(Math.Min(docPos, tokPos), Math.Min(namePos, valPos));
        if (minPos <= runLen)
        {
            int failCount = (int)Math.Max(1, minPos);
            consumed += failCount;
            if (minPos == docPos)
            {
                bytes += failCount - 1;
                Quota("Document byte limit.");
            }
            bytes += failCount;
            if (minPos == tokPos) Quota("Token scalar limit.");
            else if (minPos == namePos) Quota("Name limit.");
            else Quota("Value limit.");
        }
        bytes += runLen;
        tokenScalars += runLen;
        ReadOnlySpan<byte> nameBytes = input.Slice(start, runLen);
        AppendAsciiChars(nameBytes);
        for (int k = 0; k < nameBytes.Length; k++) _nameHash = _nameHash * 31 + nameBytes[k];
        consumed += runLen;
    }

    private void ConsumeByte(byte b, List<Token> events)
    {
        if (bytes == _maxDocumentBytes) Quota("Document byte limit.");
        bytes++;
        if (bytes <= 3 && !HasUtf8Preamble.HasValue)
        {
            if (b != (bytes == 1 ? 0xEF : bytes == 2 ? 0xBB : 0xBF))
                HasUtf8Preamble = false;
            else if (bytes == 3)
                HasUtf8Preamble = true;
        }
        if (utfRemaining == 0)
        {
            if (b < 0x80) { Scalar(b, events); return; }
            utfLead = b;
            if (b >= 0xC2 && b <= 0xDF) { utfRemaining = 1; utfScalar = b & 31; }
            else if (b >= 0xE0 && b <= 0xEF) { utfRemaining = 2; utfScalar = b & 15; }
            else if (b >= 0xF0 && b <= 0xF4) { utfRemaining = 3; utfScalar = b & 7; }
            else Fail("Invalid UTF-8 lead byte.");
        }
        else
        {
            if ((b & 0xC0) != 0x80) Fail("Invalid UTF-8 continuation.");
            // RFC 3629: these lead bytes restrict the first continuation, not later ones.
            if ((utfLead == 0xE0 && b < 0xA0) || (utfLead == 0xED && b > 0x9F) ||
                (utfLead == 0xF0 && b < 0x90) || (utfLead == 0xF4 && b > 0x8F))
                Fail("Invalid UTF-8 scalar.");
            utfLead = 0;
            utfScalar = (utfScalar << 6) | (b & 63);
            if (--utfRemaining == 0)
            {
                if (!IsXmlChar(utfScalar)) Fail("Invalid UTF-8 scalar.");
                Scalar(utfScalar, events);
            }
        }
    }

    private void CompleteFeed(bool finalBlock, List<Token> events)
    {
        if (!finalBlock) return;
        if (utfRemaining != 0 || lexicalState != LexicalState.None || state != State.Content || elements.Count != 0 || !rootSeen)
            Fail("Incomplete XML document.");
        FlushText(events);
        finished = true;
    }

    private static bool IsXmlChar(int c) => (uint)c < 0x80 ? XmlCharTable[c] != 0 :
        (c >= 0x80 && c <= 0xD7FF || c >= 0xE000 && c <= 0xFFFD || c >= 0x10000 && c <= 0x10FFFF);

    private static readonly byte[] XmlCharTable = CreateXmlCharTable();
    private static byte[] CreateXmlCharTable()
    {
        var table = new byte[128];
        for (int c = 0x20; c < 0x80; c++) table[c] = 1;
        table[0x09] = table[0x0A] = table[0x0D] = 1;
        return table;
    }

    // Bulk text scan classification: 0 = normal ASCII text, 1 = run-break ('<', '&', ']', '>', or >= 0x80),
    // 2 = forbidden XML character, 3 = CR.
    private static readonly byte[] TextScanTable = CreateTextScanTable();
    private static byte[] CreateTextScanTable()
    {
        var table = new byte[256];
        for (int c = 0; c < 256; c++)
        {
            if (c == '<' || c == '&' || c == ']' || c == '>' || c >= 0x80) table[c] = 1;
            else if (c != 0x09 && c != 0x0A && c != 0x0D && c < 0x20) table[c] = 2;
            else if (c == 13) table[c] = 3;
        }
        return table;
    }

    // Bulk name scan classification: 0 = ASCII XML NameChar (identical in 4th and 5th editions), 1 = run-break.
    private static readonly byte[] NameScanTable = CreateNameScanTable();
    private static byte[] CreateNameScanTable()
    {
        var table = new byte[256];
        for (int c = 0; c < 256; c++) table[c] = 1;
        for (int c = 0; c < 128; c++)
            if (XmlNameCharacters.IsCharacter(c)) table[c] = 0;
        return table;
    }
    private static bool Space(int c) => c is 9 or 10 or 13 or 32;
    private bool Name(int c, bool start) => (c == ':' && namespaces != null) || c != ':' &&
        (start ? XmlNameCharacters.IsStart(c, fourthEdition) : XmlNameCharacters.IsCharacter(c, fourthEdition));
    /// <summary>Structured policy failures remain compatible with existing FormatException callers.</summary>
    public enum FailureKind { ResourceLimit, Unsupported }
    public sealed class PolicyException : FormatException
    {
        public FailureKind Kind { get; }
        public PolicyException(FailureKind kind, string message) : base(message) => Kind = kind;
    }
    private static void Quota(string message) => throw new PolicyException(FailureKind.ResourceLimit, message);
    private static void Unsupported(string message) => throw new PolicyException(FailureKind.Unsupported, message);
    private static void Fail(string message) => throw new FormatException(message);

    private void Scalar(int c, List<Token> events)
    {
        if (firstScalar)
        {
            firstScalar = false;
            if (c == 0xFEFF) return;
        }
        if (!IsXmlChar(c)) Fail("Forbidden XML character.");
        // The markup opener belongs to the next physical token, not completed text.
        if (lexicalState == LexicalState.None && state == State.Content && c == '<') FlushText(events);
        if (tokenScalars == _maxTokenScalars) Quota("Token scalar limit.");
        tokenScalars++;
        if (skipLf) { skipLf = false; if (c == 10) return; }
        if (c == 13) { skipLf = true; c = 10; }
        if (lexicalState != LexicalState.None) { LexicalScalar(c, events); return; }
        switch (state)
        {
            case State.Content:
                declarationStart = declarationAllowed;
                declarationAllowed = false;
                if (c == '<') { brackets = 0; state = State.Open; }
                else if (elements.Count == 0)
                {
                    if (!Space(c)) Fail("Text outside root.");
                    if (preserveDocumentWhitespace) Append(c);
                }
                else if (c == '&') { brackets = 0; BeginReference(State.Content); }
                else
                {
                    if (c == '>' && brackets >= 2) Fail("Raw ]]> is forbidden.");
                    brackets = c == ']' ? Math.Min(2, brackets + 1) : 0;
                    Append(c);
                }
                break;
            case State.Open:
                if (lexicalMode && c == '?') { lexicalState = LexicalState.Target; }
                else if (lexicalMode && c == '!') { lexicalState = LexicalState.Bang; }
                else if (c == '/') { state = State.EndName; }
                else { if (!Name(c, true)) Fail("Unsupported markup."); AppendName(c); state = State.StartName; }
                break;
            case State.StartName:
                if (Name(c, false)) AppendName(c);
                else
                {
                    if (!Space(c) && c != '/' && c != '>') Fail("Invalid start tag.");
                    if (elements.Count == 0 && rootSeen) Fail("Multiple roots.");
                    if (elements.Count == _maxDepth) Quota("Depth limit.");
                    string name = TakeName(); elements.Push(name); rootSeen = true;
                    attributes.Clear(); attributeCount = 0;
                    if (namespaces == null) Emit(events, TokenKind.StartElement, name, "");
                    else { stagedCharacters = name.Length; stagedAttributes.Clear(); }
                    TagDelimiter(c, events);
                }
                break;
            case State.Between:
                if (Space(c)) break;
                if (c == '/' || c == '>') TagDelimiter(c, events);
                else { StartName(c); state = State.AttributeName; }
                break;
            case State.AttributeName:
                if (Name(c, false)) AppendName(c);
                else
                {
                    attributeName = TakeName();
                    if (attributeCount == _maxAttributes) Quota("Attribute limit.");
                    if ((namespaces == null && string.Equals(attributeName, "xmlns", StringComparison.Ordinal)) || !attributes.Add(attributeName)) Fail("Namespace or duplicate attribute.");
                    attributeCount++;
                    if (c == '=') state = State.BeforeValue;
                    else if (Space(c)) state = State.BeforeEquals;
                    else Fail("Expected equals.");
                    // AppendName already bounded this name together with the staged tag.
                    // Keep it charged while the same buffer is reused for its value.
                    if (namespaces != null) stagedCharacters += attributeName.Length;
                }
                break;
            case State.BeforeEquals:
                if (c == '=') state = State.BeforeValue; else if (!Space(c)) Fail("Expected equals.");
                break;
            case State.BeforeValue:
                if (c == '\'' || c == '"') { quote = c; state = State.Value; }
                else if (!Space(c)) Fail("Expected quoted attribute.");
                break;
            case State.Value:
                if (c == quote)
                {
                    string value = Take();
                    if (namespaces == null) Emit(events, TokenKind.Attribute, attributeName, value);
                    else
                    {
                        stagedCharacters += value.Length; // Append bounded every decoded unit.
                        stagedAttributes.Add(new(attributeName, value));
                    }
                    state = State.AfterValue;
                }
                else if (c == '<') Fail("Literal < in attribute.");
                else if (c == '&') BeginReference(State.Value);
                else Append(Space(c) ? 32 : c);
                break;
            case State.AfterValue:
                if (Space(c)) state = State.Between;
                else if (c == '/' || c == '>') TagDelimiter(c, events);
                else Fail("Expected attribute separator.");
                break;
            case State.EmptyClose:
                if (c != '>') Fail("Expected >.");
                if (namespaces != null) PublishStart(events);
                End(events); state = State.Content; break;
            case State.EndName:
                if (Name(c, buffer.Length == 0)) AppendName(c);
                else
                {
                    if (buffer.Length == 0 || elements.Count == 0) Fail("Mismatched end tag.");
                    bool matches = buffer.Equals(elements.Peek().AsSpan());
                    buffer.Clear();
                    _nameHash = 0;
                    if (!matches) Fail("Mismatched end tag.");
                    if (c == '>') { End(events); state = State.Content; }
                    else if (Space(c)) state = State.EndClose;
                    else Fail("Invalid end tag.");
                }
                break;
            case State.EndClose:
                if (c == '>') { End(events); state = State.Content; }
                else if (!Space(c)) Fail("Expected >.");
                break;
            case State.Reference:
                if (c == ';') { Append(ResolveReference()); state = referenceReturn; }
                else AccumulateReference(c);
                break;
        }
    }

    private void StartName(int c) { if (!Name(c, true)) Fail("Expected NCName."); AppendName(c); }
    private void AppendName(int c)
    {
        int n = c > 0xFFFF ? 2 : 1;
        if (buffer.Length > _maxNameCharacters - n) Quota("Name limit.");
        if (n == 1)
        {
            _nameHash = _nameHash * 31 + c;
        }
        else
        {
            Span<char> chars = stackalloc char[2];
            new Rune(c).EncodeToUtf16(chars);
            _nameHash = _nameHash * 31 + chars[0];
            _nameHash = _nameHash * 31 + chars[1];
        }
        Append(c);
    }
    private void Append(int c)
    {
        int n = c > 0xFFFF ? 2 : 1;
        if (buffer.Length > (long)_maxOutputCharacters - output - stagedCharacters - n) Quota("Value limit.");
        if (n == 1) buffer.Append((char)c);
        else
        {
            Span<char> chars = stackalloc char[2];
            new Rune(c).EncodeToUtf16(chars);
            buffer.Append(chars);
        }
    }
    private string Take() { string value = buffer.ToString(); buffer.Clear(); _nameHash = 0; return value; }
    private string TakeName()
    {
        int len = buffer.Length;
        int hash = _nameHash;
        if (nameCache.TryGetValue(hash, out var candidates))
        {
            for (int i = 0; i < candidates.Count; i++)
            {
                string candidate = candidates[i];
                if (candidate.Length == len && Matches(buffer, candidate, len))
                {
                    buffer.Clear();
                    _nameHash = 0;
                    return candidate;
                }
            }
        }
        string value = buffer.ToString();
        buffer.Clear();
        _nameHash = 0;
        if (_nameCacheCount < MaxCachedNames)
        {
            if (nameCache.TryGetValue(hash, out var list)) list.Add(value);
            else nameCache[hash] = new() { value };
            _nameCacheCount++;
        }
        return value;
    }
    private static bool Matches(StringBuilder buffer, string candidate, int len)
    {
        for (int i = 0; i < len; i++)
            if (buffer[i] != candidate[i]) return false;
        return true;
    }
    private void TagDelimiter(int c, List<Token> events)
    {
        if (c == '>' && namespaces != null) PublishStart(events);
        state = c == '/' ? State.EmptyClose : c == '>' ? State.Content : State.Between;
    }
    private void PublishStart(List<Token> events)
    {
        namespaces!.Push(elements.Peek(), stagedAttributes);
        Emit(events, TokenKind.StartElement, elements.Peek(), "", namespaces.ElementNamespace);
        for (int i = 0; i < stagedAttributes.Count; i++)
        {
            var attribute = stagedAttributes[i];
            bool isDeclaration = Utf8XmlNamespaceScope.IsDeclaration(attribute.Key);
            Emit(events, isDeclaration ? TokenKind.NamespaceDeclaration : TokenKind.Attribute,
                attribute.Key, attribute.Value,
                isDeclaration ? Utf8XmlNamespaceScope.XmlnsNamespace : namespaces.AttributeNamespaceValidated(attribute.Key));
        }
        stagedAttributes.Clear();
        stagedCharacters = 0;
    }
    private void End(List<Token> events)
    {
        Emit(events, TokenKind.EndElement, elements.Pop(), "", namespaces?.ElementNamespace ?? "");
        namespaces?.Pop();
    }
    private void FlushText(List<Token> events)
    {
        if (buffer.Length != 0)
            Emit(events, elements.Count == 0 ? TokenKind.DocumentWhitespace : TokenKind.Text, "", Take());
    }
    private void Emit(List<Token> events, TokenKind kind, string name, string value, string namespaceUri = "")
    {
        if (tokens == _maxTokens || name.Length > _maxOutputCharacters - output ||
            value.Length > _maxOutputCharacters - output - name.Length ||
            namespaceUri.Length > _maxOutputCharacters - output - name.Length - value.Length) Quota("Output limit.");
        output += name.Length + value.Length + namespaceUri.Length; tokens++; tokenScalars = 0;
        events.Add(new Token(kind, name, value) { NamespaceUri = namespaceUri });
    }
    private void BeginReference(State target)
    {
        referenceReturn = target;
        referenceName = 0;
        referenceLength = referenceValue = 0;
        referenceRadix = 10;
        referenceNumeric = referenceInvalid = false;
        state = State.Reference;
    }
    private void AccumulateReference(int c)
    {
        if (referenceLength == _maxTokenScalars) Quota("Invalid reference.");
        if (c > 127 || Space(c)) Fail("Invalid reference.");
        if (referenceLength == 0) referenceNumeric = c == '#';
        if (!referenceNumeric)
        {
            if (referenceLength < 4) referenceName |= (uint)c << (referenceLength * 8);
        }
        else if (referenceLength == 1 && c == 'x') referenceRadix = 16;
        else if (referenceLength != 0 && !referenceInvalid)
        {
            int digit = c >= '0' && c <= '9' ? c - '0' : c >= 'a' && c <= 'f' ? c - 'a' + 10 : c >= 'A' && c <= 'F' ? c - 'A' + 10 : -1;
            // Record errors now, but preserve semicolon-time reporting and quota precedence.
            if (digit < 0 || digit >= referenceRadix || referenceValue > (0x10FFFF - digit) / referenceRadix)
                referenceInvalid = true;
            else referenceValue = referenceValue * referenceRadix + digit;
        }
        referenceLength++;
    }
    private int ResolveReference()
    {
        if (!referenceNumeric)
        {
            int named = (referenceLength, referenceName) switch
            {
                (3, 'a' | ('m' << 8) | ('p' << 16)) => 38,
                (2, 'l' | ('t' << 8)) => 60,
                (2, 'g' | ('t' << 8)) => 62,
                (4, 'a' | ('p' << 8) | ('o' << 16) | ('s' << 24)) => 39,
                (4, 'q' | ('u' << 8) | ('o' << 16) | ('t' << 24)) => 34,
                _ => -1
            };
            if (named >= 0) return named;
        }
        if (referenceLength < 2 || !referenceNumeric) { Fail("Unknown reference."); return 0; }
        if (referenceLength == 2 && referenceRadix == 16) Fail("Empty numeric reference.");
        if (referenceInvalid) Fail("Invalid numeric reference.");
        if (!IsXmlChar(referenceValue)) Fail("Forbidden referenced character.");
        return referenceValue;
    }
}
