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
    private readonly Limits limits;
    private readonly bool preserveDocumentWhitespace;
    private readonly bool fourthEdition;
    private readonly Utf8XmlNamespaceScope? namespaces;
    private readonly List<KeyValuePair<string, string>> stagedAttributes = new();
    private int stagedCharacters;
    private readonly Stack<string> elements = new();
    private readonly HashSet<string> attributes = new(StringComparer.Ordinal);
    private readonly StringBuilder buffer = new();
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

    internal long RemainingDocumentBytes => limits.MaxDocumentBytes - bytes;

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
            foreach (byte b in input)
            {
                consumed++;
                ConsumeByte(b, events);
            }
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
                    ReadOnlySpan<byte> span = memory.Span;
                    while (count < span.Length)
                    {
                        byte b = span[count++];
                        ConsumeByte(b, events);
                    }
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

    private void ConsumeByte(byte b, List<Token> events)
    {
        if (bytes == limits.MaxDocumentBytes) Quota("Document byte limit.");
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

    private static bool IsXmlChar(int c) => c is 9 or 10 or 13 || c >= 0x20 && c <= 0xD7FF ||
        c >= 0xE000 && c <= 0xFFFD || c >= 0x10000 && c <= 0x10FFFF;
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
        if (tokenScalars == limits.MaxTokenScalars) Quota("Token scalar limit.");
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
                    if (elements.Count == limits.MaxDepth) Quota("Depth limit.");
                    string name = Take(); elements.Push(name); rootSeen = true;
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
                    attributeName = Take();
                    if (attributeCount == limits.MaxAttributes) Quota("Attribute limit.");
                    if ((namespaces == null && attributeName == "xmlns") || !attributes.Add(attributeName)) Fail("Namespace or duplicate attribute.");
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
        if (buffer.Length > limits.MaxNameCharacters - n) Quota("Name limit.");
        Append(c);
    }
    private void Append(int c)
    {
        int n = c > 0xFFFF ? 2 : 1;
        if (buffer.Length > (long)limits.MaxOutputCharacters - output - stagedCharacters - n) Quota("Value limit.");
        if (n == 1) buffer.Append((char)c);
        else
        {
            Span<char> chars = stackalloc char[2];
            new Rune(c).EncodeToUtf16(chars);
            buffer.Append(chars);
        }
    }
    private string Take() { string value = buffer.ToString(); buffer.Clear(); return value; }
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
        if (tokens == limits.MaxTokens || name.Length > limits.MaxOutputCharacters - output ||
            value.Length > limits.MaxOutputCharacters - output - name.Length ||
            namespaceUri.Length > limits.MaxOutputCharacters - output - name.Length - value.Length) Quota("Output limit.");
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
        if (referenceLength == limits.MaxTokenScalars) Quota("Invalid reference.");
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
