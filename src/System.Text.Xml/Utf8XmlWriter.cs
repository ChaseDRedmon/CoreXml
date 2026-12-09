using System.Buffers;
using System.Buffers.Text;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Xml.Internal;

namespace System.Text.Xml;

/// <summary>
/// Synchronous XML 1.0 document writer (Fifth Edition by default). Names are namespace-free
/// NCNames by default; opt-in namespace mode accepts explicit lexical QNames and declarations.
/// Independent opt-in lexical mode permits validated comments, PIs, CDATA and a typed XML declaration.
/// The sink is borrowed, never flushed or disposed. Concurrent use is not supported.
/// Sink callback reentry is rejected before mutation; a sink may catch that rejection and continue.
/// Other failed operations, including escaping sink errors, make this instance terminal;
/// already advanced bytes cannot be rolled back.
/// </summary>
public sealed class Utf8XmlWriter
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly SearchValues<byte> s_validXmlAscii = CreateValidXmlAscii();
    private static readonly SearchValues<byte> s_plainAttributeAscii = CreatePlainAttributeAscii();
    private static readonly SearchValues<byte> s_textEscapeBytes = SearchValues.Create("&<>\r"u8);
    private static readonly SearchValues<byte> s_attributeEscapeBytes = SearchValues.Create("&<>\r\"\n\t"u8);
    private static readonly SearchValues<char> s_textEscapeChars = SearchValues.Create("&<>\r");
    private static readonly SearchValues<char> s_attributeEscapeChars = SearchValues.Create("&<>\r\"\n\t");

    private static SearchValues<byte> CreateValidXmlAscii()
    {
        Span<byte> valid = stackalloc byte[3 + 0x80 - 0x20];
        valid[0] = (byte)'\t';
        valid[1] = (byte)'\n';
        valid[2] = (byte)'\r';
        int n = 3;
        for (int b = 0x20; b <= 0x7F; b++) valid[n++] = (byte)b;
        return SearchValues.Create(valid);
    }

    private static SearchValues<byte> CreatePlainAttributeAscii()
    {
        Span<byte> plain = stackalloc byte[0x80 - 0x20 - 4];
        int n = 0;
        for (int b = 0x20; b <= 0x7F; b++)
            if (b is not ('"' or '&' or '<' or '>'))
                plain[n++] = (byte)b;
        return SearchValues.Create(plain);
    }
    private readonly IBufferWriter<byte> _sink;
    private readonly bool _lexicalMode;
    private readonly bool _fourthEdition;
    private readonly bool _spaceBeforeEmptyClose;
    // Only the serializer's trusted flat numeric handler supplies a validated newline + indent.
    private readonly string? _flatChildLayout;
    private bool _operationStarted;
    private readonly int _maxDepth;
    private readonly int _maxNameLength;
    private readonly int _maxAttributes;
    private readonly long _maxDocumentBytes;
    private readonly long _maxPendingTagBytes;
    private readonly List<string> _elements = new();
    private HashSet<string>? _attributes;
    private readonly Utf8XmlNamespaceScope? _namespaceScope;
    private List<KeyValuePair<string, string>>? _pendingAttributes;
    private const int MaxEscapeChunkChars = 1024;
    private const int MaxOpScratchChars = 8192;
    // Private ordinary transport only: validation keeps staging order; wire order defers implicit bindings.
    private readonly bool _deferAutomaticDeclarations;
    private Dictionary<string, int>? _automaticDeclarations;
    private List<int>? _explicitAttributeOrder;
    private bool _pendingElementValidated;
    // Bounded reusable scratches (kept well below LOH threshold).
    private char[] _escapeScratch = Array.Empty<char>();
    private byte[] _writeScratch = Array.Empty<byte>();
    private char[] _opScratch = Array.Empty<char>();
    private long _pendingTagBytes;
    private long _bytesWritten;
    private bool _startOpen;
    private bool _rootStarted;
    private bool _completed;
    private bool _faulted;
    private bool _inSinkCallback;
    private RawXmlFragmentValidator? _rawValidator;
    // Actual emitted literal suffix, including escaped text and lexical operations.
    private int _bracketSuffix;

    /// <param name="maxNameLength">Maximum name length in UTF-16 code units.</param>
    /// <param name="maxAttributes">Maximum attributes on each element (zero is allowed).</param>
    /// <param name="maxDocumentBytes">Maximum emitted UTF-8 bytes, including all markup and escaping.</param>
    public Utf8XmlWriter(IBufferWriter<byte> sink, int maxDepth, int maxNameLength,
        int maxAttributes, long maxDocumentBytes)
        : this(sink, maxDepth, maxNameLength, maxAttributes, maxDocumentBytes, namespaceMode: false)
    {
    }

    /// <summary>
    /// Namespace mode buffers only the current start tag, bounded by the remaining document
    /// byte quota (including escaped values), name length and attribute count limits.
    /// Bindings must be supplied explicitly as xmlns attributes; no prefixes are synthesized.
    /// </summary>
    public Utf8XmlWriter(IBufferWriter<byte> sink, int maxDepth, int maxNameLength,
        int maxAttributes, long maxDocumentBytes, bool namespaceMode)
        : this(sink, maxDepth, maxNameLength, maxAttributes, maxDocumentBytes, namespaceMode, lexicalMode: false)
    {
    }

    /// <summary>Lexical mode independently enables validated comments, PIs, CDATA and a typed declaration.</summary>
    public Utf8XmlWriter(IBufferWriter<byte> sink, int maxDepth, int maxNameLength,
        int maxAttributes, long maxDocumentBytes, bool namespaceMode = false, bool lexicalMode = false)
        : this(sink, maxDepth, maxNameLength, maxAttributes, maxDocumentBytes, namespaceMode,
            lexicalMode, long.MaxValue)
    {
    }

    /// <summary>Selects an immutable XML 1.0 name and declaration repertoire.</summary>
    public Utf8XmlWriter(IBufferWriter<byte> sink, Xml10Edition edition, int maxDepth, int maxNameLength,
        int maxAttributes, long maxDocumentBytes, bool namespaceMode = false, bool lexicalMode = false)
        : this(sink, maxDepth, maxNameLength, maxAttributes, maxDocumentBytes, namespaceMode,
            lexicalMode, long.MaxValue, fourthEdition: XmlEditionPolicy.IsFourth(edition))
    {
    }

    internal Utf8XmlWriter(IBufferWriter<byte> sink, int maxDepth, int maxNameLength,
        int maxAttributes, long maxDocumentBytes, bool namespaceMode, bool lexicalMode,
        long maxPendingTagBytes, bool spaceBeforeEmptyClose = false, bool deferAutomaticDeclarations = false,
        bool fourthEdition = false, string? flatChildLayout = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxPendingTagBytes);
        ArgumentNullException.ThrowIfNull(sink);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxDepth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxNameLength);
        ArgumentOutOfRangeException.ThrowIfNegative(maxAttributes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxDocumentBytes);
        _sink = sink;
        _lexicalMode = lexicalMode;
        _fourthEdition = fourthEdition;
        _spaceBeforeEmptyClose = spaceBeforeEmptyClose;
        _flatChildLayout = flatChildLayout;
        _maxDepth = maxDepth;
        _maxNameLength = maxNameLength;
        _maxAttributes = maxAttributes;
        _maxDocumentBytes = maxDocumentBytes;
        _maxPendingTagBytes = maxPendingTagBytes;
        _namespaceScope = namespaceMode ? new Utf8XmlNamespaceScope(fourthEdition) : null;
        if (deferAutomaticDeclarations)
        {
            if (!namespaceMode) throw new ArgumentException("Deferred declarations require namespace mode.", nameof(namespaceMode));
            _deferAutomaticDeclarations = true;
        }
    }

    public long BytesWritten => _bytesWritten;

    public void StartElement(string name) => StartElementCore(name, preValidatedNcName: false);

    // Trusted internal entry point for FifthEditionXmlWriter when prefix is empty and localName already passed NcName.
    internal void StartElementValidated(string name) => StartElementCore(name, preValidatedNcName: true);

    private void StartElementCore(string name, bool preValidatedNcName)
    {
        EnsureActive();
        try
        {
            if (!preValidatedNcName) ValidateName(name);
            if (_elements.Count == _maxDepth)
                throw new InvalidOperationException("Element depth quota exceeded.");
            if (_rootStarted && _elements.Count == 0)
                throw new InvalidOperationException("Only one root element is allowed.");
            CloseStart();
            if (_flatChildLayout is not null && _elements.Count == 1) Write(_flatChildLayout);
            if (_namespaceScope is null)
            {
                if (name.Length < MaxOpScratchChars)
                {
                    int len = 1 + name.Length;
                    if (len > _opScratch.Length) _opScratch = new char[len];
                    _opScratch[0] = '<';
                    name.CopyTo(_opScratch.AsSpan(1));
                    Write(_opScratch.AsSpan(0, len));
                }
                else
                {
                    Write("<");
                    Write(name);
                }
            }
            else
            {
                _pendingTagBytes = 0;
                int nameBytes = Ascii.IsValid(name) ? name.Length : Utf8.GetByteCount(name);
                ReservePendingBytes(1L + nameBytes + 2); // <name plus />
                _pendingElementValidated = preValidatedNcName;
            }
            _elements.Add(name);
            _rootStarted = true;
            _startOpen = true;
        }
        catch { _faulted = true; throw; }
    }

    /// <summary>Writes a strict UTF-8 attribute value.</summary>
    public void AttributeUtf8(string name, ReadOnlySpan<byte> value)
    {
        EnsureActive();
        try
        {
            if (!_startOpen)
                throw new InvalidOperationException("Attributes require an open start tag.");
            if (value.Length > _maxDocumentBytes - _bytesWritten - _pendingTagBytes ||
                (_namespaceScope is not null && value.Length > _maxPendingTagBytes - _pendingTagBytes))
                throw new InvalidOperationException("Attribute value byte quota exceeded.");
            ValidateName(name);
            if (_namespaceScope is null && string.Equals(name, "xmlns", StringComparison.Ordinal))
                throw new ArgumentException("Namespace declarations are not supported.", nameof(name));
            if (_namespaceScope is not null)
            {
                long escapedBytes = ValidateAndMeasureUtf8Attribute(value);
                var attrs = _attributes ??= new HashSet<string>(StringComparer.Ordinal);
                if (attrs.Count == _maxAttributes)
                    throw new InvalidOperationException("Attribute quota exceeded.");
                if (!attrs.Add(name))
                    throw new ArgumentException("Duplicate attribute name.", nameof(name));
                ReservePendingBytes(4L + (Ascii.IsValid(name) ? name.Length : Utf8.GetByteCount(name))); // space, equals and quotes
                ReservePendingBytes(escapedBytes);
                string decoded = value.IsEmpty ? string.Empty : Utf8.GetString(value);
                var pending = _pendingAttributes ??= new List<KeyValuePair<string, string>>();
                int index = pending.Count;
                pending.Add(new(name, decoded));
                if (_deferAutomaticDeclarations) (_explicitAttributeOrder ??= new List<int>()).Add(index);
            }
            else
            {
                ValidateUtf8Xml(value);
                var attrs = _attributes ??= new HashSet<string>(StringComparer.Ordinal);
                if (attrs.Count == _maxAttributes)
                    throw new InvalidOperationException("Attribute quota exceeded.");
                if (!attrs.Add(name))
                    throw new ArgumentException("Duplicate attribute name.", nameof(name));
                Write(" ");
                Write(name);
                Write("=\"");
                WriteEscapedUtf8(value, attribute: true);
                Write("\"");
            }
        }
        catch { _faulted = true; throw; }
    }

    public void Attribute(string name, string value) => Attribute(name, value, automaticDeclaration: false);

    internal void AutomaticNamespaceDeclaration(string name, string value) =>
        Attribute(name, value, automaticDeclaration: true);

    // The adapter has already validated the explicit URI against this generated binding.
    // Promote its existing slot, rather than charging/staging a duplicate declaration.
    internal void MakeNamespaceDeclarationExplicit(string name)
    {
        EnsureActive();
        try
        {
            if (!_startOpen || _automaticDeclarations is null ||
                !_automaticDeclarations.Remove(name, out int index))
                throw new InvalidOperationException("No automatic declaration is pending.");
            (_explicitAttributeOrder ??= new List<int>()).Add(index);
        }
        catch { _faulted = true; throw; }
    }

    private void Attribute(string name, string value, bool automaticDeclaration)
    {
        EnsureActive();
        try
        {
            if (!_startOpen)
                throw new InvalidOperationException("Attributes require an open start tag.");
            ValidateName(name);
            if (_namespaceScope is null && string.Equals(name, "xmlns", StringComparison.Ordinal))
                throw new ArgumentException("Namespace declarations are not supported.", nameof(name));
            ArgumentNullException.ThrowIfNull(value);
            ValidateCharacters(value);
            var attrs = _attributes ??= new HashSet<string>(StringComparer.Ordinal);
            if (attrs.Count == _maxAttributes)
                throw new InvalidOperationException("Attribute quota exceeded.");
            if (!attrs.Add(name))
                throw new ArgumentException("Duplicate attribute name.", nameof(name));
            if (_namespaceScope is not null)
            {
                ReservePendingBytes(4L + (Ascii.IsValid(name) ? name.Length : Utf8.GetByteCount(name))); // space, equals and quotes
                ReservePendingValue(value);
                var pending = _pendingAttributes ??= new List<KeyValuePair<string, string>>();
                int index = pending.Count;
                pending.Add(new(name, value));
                if (_deferAutomaticDeclarations)
                {
                    if (automaticDeclaration) (_automaticDeclarations ??= new Dictionary<string, int>(StringComparer.Ordinal)).Add(name, index);
                    else (_explicitAttributeOrder ??= new List<int>()).Add(index);
                }
            }
            else if (name.Length + (long)value.Length * 6 + 4 <= MaxOpScratchChars)
            {
                int total = name.Length + value.Length * 6 + 4;
                if (total > _opScratch.Length) _opScratch = new char[total];
                int pos = 0;
                _opScratch[pos++] = ' ';
                name.CopyTo(_opScratch.AsSpan(pos)); pos += name.Length;
                _opScratch[pos++] = '=';
                _opScratch[pos++] = '"';
                pos = WriteEscapedTo(value.AsSpan(), attribute: true, _opScratch, pos);
                _opScratch[pos++] = '"';
                Write(_opScratch.AsSpan(0, pos));
            }
            else
            {
                Write(" ");
                Write(name);
                Write("=\"");
                WriteEscaped(value, attribute: true);
                Write("\"");
            }
        }
        catch { _faulted = true; throw; }
    }

    public void Text(string value) => Text(value, 0, value?.Length ?? 0);

    /// <summary>Writes a selected UTF-16 range as escaped element text.</summary>
    public void Text(string value, int index, int count)
    {
        EnsureActive();
        try
        {
            if (_elements.Count == 0)
                throw new InvalidOperationException("Text requires an element.");
            ArgumentNullException.ThrowIfNull(value);
            if (index < 0 || index > value.Length)
                throw new ArgumentOutOfRangeException(nameof(index));
            if (count < 0 || count > value.Length - index)
                throw new ArgumentOutOfRangeException(nameof(count));
            ReadOnlySpan<char> text = value.AsSpan(index, count);
            ValidateCharacters(text);
            CloseStart();
            WriteEscaped(text, attribute: false);
        }
        catch { _faulted = true; throw; }
    }

    internal void Text(ReadOnlySpan<char> text)
    {
        EnsureActive();
        try
        {
            if (_elements.Count == 0)
                throw new InvalidOperationException("Text requires an element.");
            ValidateCharacters(text);
            CloseStart();
            WriteEscaped(text, attribute: false);
        }
        catch { _faulted = true; throw; }
    }

    // Trusted internal entry point for pre-formatted pure ASCII scalar text (digits, booleans, ISO timestamps, GUIDs)
    // containing no XML escapables (<>&\r) or closing brackets (]).
    internal void TextValidatedAscii(ReadOnlySpan<byte> ascii)
    {
        EnsureActive();
        try
        {
            if (_elements.Count == 0)
                throw new InvalidOperationException("Text requires an element.");
            CloseStart();
            if (ascii.IsEmpty) return;
            if (ascii.Length > _maxDocumentBytes - _bytesWritten)
                throw new InvalidOperationException("Document byte quota exceeded.");
            _inSinkCallback = true;
            try
            {
                Span<byte> destination = _sink.GetSpan(ascii.Length);
                if (destination.Length < ascii.Length)
                    throw new InvalidOperationException("The sink returned an undersized buffer.");
                ascii.CopyTo(destination);
                _sink.Advance(ascii.Length);
                _bytesWritten += ascii.Length;
                _bracketSuffix = 0;
            }
            finally { _inSinkCallback = false; }
        }
        catch { _faulted = true; throw; }
    }

    /// <summary>Writes strict UTF-8 as escaped XML element text, without requiring lexical mode.</summary>
    /// <remarks>
    /// Input must remain stable throughout the call, including sink callbacks, and disjoint from
    /// sink destination memory. No input is retained. Invalid UTF-8 or XML characters reject
    /// before closing a pending start tag. Empty input seals that tag, like Text("").
    /// </remarks>
    public void TextUtf8(ReadOnlySpan<byte> value)
    {
        EnsureActive();
        try
        {
            if (_elements.Count == 0)
                throw new InvalidOperationException("TextUtf8 requires an element.");
            long pendingBytes = _startOpen ? (_namespaceScope is not null ? _pendingTagBytes - 1 : 1) : 0;
            if (value.Length > _maxDocumentBytes - _bytesWritten - pendingBytes)
                throw new InvalidOperationException("Document byte quota exceeded.");
            ValidateUtf8Xml(value);
            CloseStart();
            WriteEscapedUtf8(value, attribute: false);
        }
        catch { _faulted = true; throw; }
    }

    private static void ValidateUtf8Xml(ReadOnlySpan<byte> value)
    {
        while (!value.IsEmpty)
        {
            int idx = value.IndexOfAnyExcept(s_validXmlAscii);
            if (idx < 0) return;
            value = value[idx..];
            if (value[0] < 0x80)
                throw new ArgumentException("An invalid XML character was supplied.", nameof(value));
            while (!value.IsEmpty && value[0] >= 0x80)
            {
                if (Rune.DecodeFromUtf8(value, out Rune scalar, out int consumed) != OperationStatus.Done)
                    throw new ArgumentException("Invalid or incomplete UTF-8 was supplied.", nameof(value));
                if (scalar.Value is 0xFFFE or 0xFFFF)
                    throw new ArgumentException("An invalid XML character was supplied.", nameof(value));
                value = value[consumed..];
            }
        }
    }

    private static long ValidateAndMeasureUtf8Attribute(ReadOnlySpan<byte> value)
    {
        long escapedBytes = 0;
        while (!value.IsEmpty)
        {
            int idx = value.IndexOfAnyExcept(s_plainAttributeAscii);
            if (idx < 0) return escapedBytes + value.Length;
            escapedBytes += idx;
            value = value[idx..];
            byte b = value[0];
            if (b < 0x80)
            {
                escapedBytes += b switch
                {
                    (byte)'&' => 5,
                    (byte)'<' or (byte)'>' => 4,
                    (byte)'"' => 6,
                    (byte)'\r' or (byte)'\n' or (byte)'\t' => 5,
                    _ => throw new ArgumentException("An invalid XML character was supplied.", nameof(value))
                };
                value = value[1..];
            }
            else
            {
                while (!value.IsEmpty && value[0] >= 0x80)
                {
                    if (Rune.DecodeFromUtf8(value, out Rune scalar, out int consumed) != OperationStatus.Done)
                        throw new ArgumentException("Invalid or incomplete UTF-8 was supplied.", nameof(value));
                    if (scalar.Value is 0xFFFE or 0xFFFF)
                        throw new ArgumentException("An invalid XML character was supplied.", nameof(value));
                    escapedBytes += consumed;
                    value = value[consumed..];
                }
            }
        }
        return escapedBytes;
    }

    private void WriteEscapedUtf8(ReadOnlySpan<byte> value, bool attribute)
    {
        if (value.IsEmpty) return;
        SearchValues<byte> escapes = attribute ? s_attributeEscapeBytes : s_textEscapeBytes;
        Span<byte> scratch = stackalloc byte[1024];
        int buffered = 0;
        while (!value.IsEmpty)
        {
            int plain = value.IndexOfAny(escapes);
            int plainLen = plain < 0 ? value.Length : plain;
            while (plainLen > 0)
            {
                int space = scratch.Length - buffered;
                int copy = Math.Min(plainLen, space);
                if (copy < plainLen)
                {
                    while (copy > 0 && (value[copy] & 0xC0) == 0x80) copy--;
                    if (copy == 0)
                    {
                        FlushEscapedUtf8Chunk(scratch[..buffered]);
                        buffered = 0;
                        continue;
                    }
                }
                value[..copy].CopyTo(scratch[buffered..]);
                buffered += copy;
                value = value[copy..];
                plainLen -= copy;
                if (buffered == scratch.Length)
                {
                    FlushEscapedUtf8Chunk(scratch[..buffered]);
                    buffered = 0;
                }
            }
            if (plain < 0) break;
            ReadOnlySpan<byte> entity = value[0] switch
            {
                (byte)'&' => "&amp;"u8,
                (byte)'<' => "&lt;"u8,
                (byte)'>' => "&gt;"u8,
                (byte)'\r' => "&#xD;"u8,
                (byte)'"' => "&quot;"u8,
                (byte)'\n' => "&#xA;"u8,
                _ => "&#x9;"u8
            };
            if (buffered > scratch.Length - entity.Length)
            {
                FlushEscapedUtf8Chunk(scratch[..buffered]);
                buffered = 0;
            }
            entity.CopyTo(scratch[buffered..]);
            buffered += entity.Length;
            value = value[1..];
        }
        if (buffered > 0) FlushEscapedUtf8Chunk(scratch[..buffered]);
    }

    private void FlushEscapedUtf8Chunk(ReadOnlySpan<byte> chunk)
    {
        if (chunk.Length > _maxDocumentBytes - _bytesWritten)
            throw new InvalidOperationException("Document byte quota exceeded.");
        _inSinkCallback = true;
        try
        {
            Span<byte> destination = _sink.GetSpan(chunk.Length);
            if (destination.Length < chunk.Length)
                throw new InvalidOperationException("The sink returned an undersized buffer.");
            chunk.CopyTo(destination);
            _sink.Advance(chunk.Length);
            _bytesWritten += chunk.Length;
            _bracketSuffix = chunk[^1] != (byte)']' ? 0 : chunk.Length == 1
                ? Math.Min(2, _bracketSuffix + 1) : chunk[^2] == (byte)']' ? 2 : 1;
        }
        finally { _inSinkCallback = false; }
    }

    /// <summary>Writes bytes as uppercase ASCII hexadecimal element text, without requiring lexical mode.</summary>
    /// <remarks>
    /// The caller must keep the input stable throughout the call, including sink callbacks,
    /// and disjoint from all destination memory supplied by the sink. No input or sink memory is retained.
    /// Empty input seals a pending start tag, like Text("").
    /// </remarks>
    public void BinHex(ReadOnlySpan<byte> value) => WriteBinary(value, base64: false);

    /// <summary>Writes one complete standard-alphabet, padded Base64 value as element text.</summary>
    /// <remarks>
    /// No line breaks or carry between calls. Input must remain stable throughout the call,
    /// including sink callbacks, and disjoint from sink destination memory.
    /// Empty input seals a pending start tag, like Text("").
    /// </remarks>
    public void Base64Value(ReadOnlySpan<byte> value) => WriteBinary(value, base64: true);

    private void WriteBinary(ReadOnlySpan<byte> value, bool base64)
    {
        EnsureActive();
        try
        {
            if (_elements.Count == 0)
                throw new InvalidOperationException(base64 ? "Base64Value requires an element." : "BinHex requires an element.");
            CloseStart();
            Span<byte> scratch = stackalloc byte[1024];
            while (!value.IsEmpty)
            {
                // Full Base64 chunks are aligned to triples; only the final chunk needs padding.
                int length = Math.Min(value.Length, base64 ? 768 : scratch.Length / 2);
                int bytes = base64 ? 4 * ((length + 2) / 3) : length * 2;
                if (bytes > _maxDocumentBytes - _bytesWritten)
                    throw new InvalidOperationException("Document byte quota exceeded.");
                // Encode before callbacks: even an aliasing sink cannot alter this chunk's bytes.
                if (base64)
                {
                    OperationStatus status = Base64.EncodeToUtf8(value[..length], scratch,
                        out int consumed, out int base64Written, isFinalBlock: true);
                    if (status != OperationStatus.Done || consumed != length || base64Written != bytes)
                        throw new InvalidOperationException("Base64 formatting failed.");
                }
                else if (!Convert.TryToHexString(value[..length], scratch, out int written) || written != bytes)
                    throw new InvalidOperationException("Hexadecimal formatting failed.");
                _inSinkCallback = true;
                try
                {
                    Span<byte> destination = _sink.GetSpan(bytes);
                    if (destination.Length < bytes)
                        throw new InvalidOperationException("The sink returned an undersized buffer.");
                    scratch[..bytes].CopyTo(destination);
                    _sink.Advance(bytes);
                    _bytesWritten += bytes;
                    _bracketSuffix = 0; // Both binary alphabets end outside the bracket suffix.
                }
                finally { _inSinkCallback = false; }
                value = value[length..];
            }
        }
        catch { _faulted = true; throw; }
    }

    /// <summary>Writes a hexadecimal XML character reference in element content; requires lexical mode.</summary>
    public void CharacterReference(int scalar)
    {
        EnsureActive();
        try
        {
            EnsureLexicalMode();
            if (_elements.Count == 0)
                throw new InvalidOperationException("Character references require an element.");
            if (!IsXmlCharacter(scalar))
                throw new ArgumentOutOfRangeException(nameof(scalar), "An XML 1.0 character is required.");
            Span<char> reference = stackalloc char[10];
            "&#x".AsSpan().CopyTo(reference);
            if (!scalar.TryFormat(reference[3..^1], out int digits, "X", CultureInfo.InvariantCulture))
                throw new InvalidOperationException("Character reference formatting failed.");
            reference[3 + digits] = ';';
            CloseStart();
            Write(reference[..(4 + digits)]);
        }
        catch { _faulted = true; throw; }
    }

    /// <summary>Writes one of the five XML predefined entity references in element content; requires lexical mode.</summary>
    public void PredefinedEntityReference(string name)
    {
        EnsureActive();
        try
        {
            EnsureLexicalMode();
            if (_elements.Count == 0)
                throw new InvalidOperationException("Entity references require an element.");
            ArgumentNullException.ThrowIfNull(name);
            string reference = name.Length switch
            {
                2 when string.Equals(name, "lt", StringComparison.Ordinal) => "&lt;",
                2 when string.Equals(name, "gt", StringComparison.Ordinal) => "&gt;",
                3 when string.Equals(name, "amp", StringComparison.Ordinal) => "&amp;",
                4 when string.Equals(name, "apos", StringComparison.Ordinal) => "&apos;",
                4 when string.Equals(name, "quot", StringComparison.Ordinal) => "&quot;",
                _ => throw new ArgumentException("An XML predefined bare entity name is required.", nameof(name))
            };
            CloseStart();
            Write(reference);
        }
        catch { _faulted = true; throw; }
    }

    /// <summary>Writes literal XML S whitespace outside the root; requires lexical mode.</summary>
    public void DocumentWhitespace(string value)
    {
        EnsureActive();
        try
        {
            EnsureLexicalMode();
            if (_elements.Count != 0)
                throw new InvalidOperationException("Document whitespace requires depth zero.");
            ArgumentNullException.ThrowIfNull(value);
            if (value.Length == 0)
                throw new ArgumentException("Nonempty XML whitespace is required.", nameof(value));
            foreach (char character in value)
            {
                if (character is not (' ' or '\t' or '\r' or '\n'))
                    throw new ArgumentException("Only XML S whitespace is allowed.", nameof(value));
            }
            Write(value);
        }
        catch { _faulted = true; throw; }
    }

    /// <summary>
    /// Writes nonempty literal XML S in element content for private layout qualification.
    /// Input must remain stable throughout the call, including sink callbacks.
    /// </summary>
    internal void LiteralElementWhitespace(ReadOnlySpan<char> value)
    {
        EnsureActive();
        try
        {
            EnsureLexicalMode();
            if (_elements.Count == 0)
                throw new InvalidOperationException("Literal element whitespace requires an element.");
            if (value.IsEmpty)
                throw new ArgumentException("Nonempty XML whitespace is required.", nameof(value));
            foreach (char character in value)
            {
                if (character is not (' ' or '\t' or '\r' or '\n'))
                    throw new ArgumentException("Only XML S whitespace is allowed.", nameof(value));
            }
            CloseStart();
            Write(value);
        }
        catch { _faulted = true; throw; }
    }

    // Only the shipping owned adapter calls this; experimental scalar raw stays escaped.
    internal void ElementContentFragment(string value)
    {
        EnsureActive();
        try { ValidateAndWriteRaw(value); }
        catch { _faulted = true; throw; }
    }

    private void ValidateAndWriteRaw(string value)
    {
        EnsureLexicalMode();
        if (_elements.Count == 0 || _namespaceScope is null)
            throw new InvalidOperationException("Raw XML requires an active namespace-aware element.");
        ArgumentNullException.ThrowIfNull(value);
        if (value.Length == 0 || value.Length > RawXmlFragmentValidator.MaxContentLength)
            throw new ArgumentException("A bounded nonempty raw XML fragment is required.", nameof(value));
        int pendingCount = _pendingAttributes?.Count ?? 0;
        if (_pendingTagBytes > RawXmlFragmentValidator.MaxContextLength ||
            pendingCount > RawXmlFragmentValidator.MaxBindings)
            throw new InvalidOperationException("Raw XML pending tag quota exceeded.");
        long depthLimit = 1L + _maxDepth - _elements.Count;
        if (depthLimit is < 1 or > 1024)
            throw new InvalidOperationException("Raw XML combined depth must be between 1 and 1024.");
        var validator = _rawValidator ??= new RawXmlFragmentValidator();
        validator.Charge(value.Length);
        // Strict UTF-16 and exact remaining wire bytes are checked before committing the tag.
        int bytes = Utf8.GetByteCount(value);
        long pendingBytes = _startOpen ? _pendingTagBytes - 1 : 0; // reserved /> becomes >
        if (bytes > _maxDocumentBytes - _bytesWritten - pendingBytes)
            throw new InvalidOperationException("Raw XML document byte quota exceeded.");
        // Charge both tentative and final pending-tag inspections before namespace validation.
        validator.Charge(2L * (_pendingTagBytes + pendingCount));
        validator.InspectScope(_namespaceScope);
        bool tentative = false;
        try
        {
            if (_startOpen)
            {
                _namespaceScope.Push(_elements[^1], _pendingAttributes ?? (IReadOnlyList<KeyValuePair<string, string>>)Array.Empty<KeyValuePair<string, string>>());
                tentative = true;
            }
            validator.Validate(value, _namespaceScope, _startOpen ? 0 : _bracketSuffix,
                (int)depthLimit, _maxNameLength, _maxAttributes, _fourthEdition);
        }
        finally
        {
            if (tentative) _namespaceScope.Pop();
        }
        CloseStart();
        Write(value);
    }

    public void Comment(string value) => Comment(value, allowCarriageReturn: false);

    internal void Comment(string value, bool allowCarriageReturn)
    {
        EnsureActive();
        try
        {
            ValidateLiteral(value, allowCarriageReturn);
            if (value.Contains("--", StringComparison.Ordinal) || value.EndsWith('-'))
                throw new ArgumentException("Comments cannot contain -- or end in a hyphen.", nameof(value));
            CloseStart();
            Write("<!--");
            Write(value);
            Write("-->");
        }
        catch { _faulted = true; throw; }
    }

    public void ProcessingInstruction(string target, string value) =>
        ProcessingInstruction(target, value, allowCarriageReturn: false, allowLeadingWhitespace: false);

    internal void ProcessingInstruction(string target, string value, bool allowCarriageReturn, bool allowLeadingWhitespace)
    {
        EnsureActive();
        try
        {
            ValidateLiteral(value, allowCarriageReturn);
            ValidateName(target, allowQName: false);
            if (string.Equals(target, "xml", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("The PI target xml is reserved.", nameof(target));
            if (value.Contains("?>", StringComparison.Ordinal) ||
                (!allowLeadingWhitespace && value.Length != 0 && value[0] is ' ' or '\t' or '\n' or '\r'))
                throw new ArgumentException("PI data cannot contain ?> or start with XML whitespace.", nameof(value));
            CloseStart();
            Write("<?");
            Write(target);
            if (value.Length != 0)
            {
                Write(" ");
                Write(value);
            }
            Write("?>");
        }
        catch { _faulted = true; throw; }
    }

    public void CData(string value) => WriteCData(value, split: false, allowCarriageReturn: false);

    /// <summary>Writes element content as adjacent CDATA sections, splitting literal terminators; requires lexical mode.</summary>
    public void CDataSections(string value) => WriteCData(value, split: true, allowCarriageReturn: false);

    internal void CData(string value, bool allowCarriageReturn) => WriteCData(value, split: false, allowCarriageReturn);

    internal void CDataSections(string value, bool allowCarriageReturn) => WriteCData(value, split: true, allowCarriageReturn);

    private void WriteCData(string value, bool split, bool allowCarriageReturn)
    {
        EnsureActive();
        try
        {
            ValidateLiteral(value, allowCarriageReturn);
            if (_elements.Count == 0)
                throw new InvalidOperationException("CDATA requires an element.");
            if (!split && value.Contains("]]>", StringComparison.Ordinal))
                throw new ArgumentException("CDATA cannot contain ]]>.", nameof(value));
            CloseStart();
            Write("<![CDATA[");
            ReadOnlySpan<char> remaining = value.AsSpan();
            int terminator;
            while (split && (terminator = remaining.IndexOf("]]>".AsSpan())) >= 0)
            {
                // Keep the brackets in this section and the greater-than sign in the next.
                Write(remaining[..(terminator + 2)]);
                Write("]]>");
                Write("<![CDATA[");
                remaining = remaining[(terminator + 2)..];
            }
            Write(remaining);
            Write("]]>");
        }
        catch { _faulted = true; throw; }
    }

    /// <summary>Writes an initial physical UTF-8 BOM; requires lexical mode and no prior grammar operation or output.</summary>
    public void Utf8Preamble()
    {
        EnsureActive(declaration: true);
        try
        {
            EnsureLexicalMode();
            if (_operationStarted || _bytesWritten != 0)
                throw new InvalidOperationException("The UTF-8 preamble must precede all grammar operations and output.");
            Write("\uFEFF");
        }
        catch { _faulted = true; throw; }
    }

    public void XmlDeclaration(bool includeEncoding, bool? standalone) =>
        WriteDeclaration("1.0", includeEncoding, standalone);

    /// <summary>
    /// Writes an XML 1.0 declaration: Fourth Edition requires exactly 1.0; Fifth permits 1.[0-9]+.
    /// Requires lexical mode and the first grammar operation (after any preamble); does not enable XML 1.1.
    /// </summary>
    public void Xml10Declaration(string version, bool includeEncoding, bool? standalone) =>
        WriteDeclaration(version, includeEncoding, standalone);

    private void WriteDeclaration(string version, bool includeEncoding, bool? standalone)
    {
        EnsureActive(declaration: true);
        try
        {
            EnsureLexicalMode();
            if (_operationStarted)
                throw new InvalidOperationException("The declaration must be the first operation.");
            ArgumentNullException.ThrowIfNull(version);
            if (_fourthEdition ? !string.Equals(version, "1.0", StringComparison.Ordinal) :
                version.Length < 3 || version[0] != '1' || version[1] != '.' ||
                version.AsSpan(2).ContainsAnyExceptInRange('0', '9'))
                throw new ArgumentException(_fourthEdition
                    ? "An XML 1.0 Fourth Edition VersionNum (1.0) is required."
                    : "An XML 1.0 Fifth Edition VersionNum (1.[0-9]+) is required.", nameof(version));
            _operationStarted = true;
            // Preserve the legacy declaration's callback chunks and quota boundaries.
            if (string.Equals(version, "1.0", StringComparison.Ordinal)) Write("<?xml version=\"1.0\"");
            else
            {
                Write("<?xml version=\"");
                Write(version);
                Write("\"");
            }
            if (includeEncoding) Write(" encoding=\"UTF-8\"");
            if (standalone.HasValue) Write(standalone.Value ? " standalone=\"yes\"" : " standalone=\"no\"");
            Write("?>");
        }
        catch { _faulted = true; throw; }
    }

    private void EnsureLexicalMode()
    {
        if (!_lexicalMode)
            throw new InvalidOperationException("Lexical mode is not enabled.");
    }

    private void ValidateLiteral(string value, bool allowCarriageReturn)
    {
        EnsureLexicalMode();
        ArgumentNullException.ThrowIfNull(value);
        ValidateCharacters(value);
        if (!allowCarriageReturn && value.Contains('\r', StringComparison.Ordinal))
            throw new ArgumentException("Literal lexical data cannot contain CR.", nameof(value));
    }

    public void EndElement() => EndElement(full: false);

    /// <summary>Closes the current element with an explicit end tag, even when empty.</summary>
    public void FullEndElement() => EndElement(full: true);

    private void EndElement(bool full)
    {
        EnsureActive();
        try
        {
            if (_elements.Count == 0)
                throw new InvalidOperationException("There is no element to close.");
            if (_flatChildLayout is not null && _elements.Count == 1 && !_startOpen)
            {
                // The prepared child layout begins with the actual LF or CRLF option.
                Write(_flatChildLayout.AsSpan(0, _flatChildLayout[0] == '\r' ? 2 : 1));
            }
            if (full) CloseStart(fullEnd: true);
            if (_startOpen)
            {
                CommitStart(shortEnd: true);
                Write(_spaceBeforeEmptyClose ? " />" : "/>");
                _startOpen = false;
                _attributes?.Clear();
            }
            else if (_namespaceScope is null && _elements[^1].Length <= MaxOpScratchChars - 3)
            {
                string name = _elements[^1];
                int len = 3 + name.Length;
                if (len <= 256)
                {
                    Span<char> closeBuf = stackalloc char[len];
                    closeBuf[0] = '<';
                    closeBuf[1] = '/';
                    name.CopyTo(closeBuf.Slice(2));
                    closeBuf[2 + name.Length] = '>';
                    Write(closeBuf);
                }
                else
                {
                    if (len > _opScratch.Length) _opScratch = new char[len];
                    _opScratch[0] = '<';
                    _opScratch[1] = '/';
                    name.CopyTo(_opScratch.AsSpan(2));
                    _opScratch[2 + name.Length] = '>';
                    Write(_opScratch.AsSpan(0, len));
                }
            }
            else
            {
                Write("</");
                Write(_elements[^1]);
                Write(">");
            }
            _namespaceScope?.Pop();
            _elements.RemoveAt(_elements.Count - 1);
        }
        catch { _faulted = true; throw; }
    }

    /// <summary>Checks that exactly one root was closed; does not close elements implicitly.</summary>
    public void Complete()
    {
        EnsureActive();
        if (!_rootStarted || _elements.Count != 0)
        {
            _faulted = true;
            throw new InvalidOperationException("A complete root element is required.");
        }
        _completed = true;
    }

    private void EnsureActive(bool declaration = false)
    {
        if (_inSinkCallback)
            throw new InvalidOperationException("Sink callbacks cannot reenter the writer.");
        if (_faulted || _completed)
            throw new InvalidOperationException("The writer is faulted or completed.");
        if (!declaration) _operationStarted = true;
    }

    private void CloseStart(bool fullEnd = false)
    {
        if (!_startOpen) return;
        CommitStart(fullEnd);
        Write(">");
        _startOpen = false;
        _attributes?.Clear();
    }

    private void CommitStart(bool fullEnd = false, bool shortEnd = false)
    {
        if (_namespaceScope is null) return;
        string name = _elements[^1];
        var pending = _pendingAttributes;
        bool hasPending = pending is { Count: > 0 };
        // Push validates the entire tag before the first current-tag sink callback.
        if (_pendingElementValidated && !hasPending)
            _namespaceScope.PushValidated(name, null);
        else
            _namespaceScope.Push(name, pending ?? (IReadOnlyList<KeyValuePair<string, string>>)Array.Empty<KeyValuePair<string, string>>());
        _pendingElementValidated = false;
        // The pending reservation includes />. Replacing it with ></name> adds name bytes + 2.
        if (fullEnd) ReservePendingBytes(2L + (Ascii.IsValid(name) ? name.Length : Utf8.GetByteCount(name)));
        // Reserve the optional space only when actually choosing an empty short close.
        if (shortEnd && _spaceBeforeEmptyClose) ReservePendingBytes(1);
        Write("<");
        Write(name);
        if (hasPending)
        {
            if (!_deferAutomaticDeclarations)
            {
                foreach (var attribute in pending!) WriteAttribute(attribute);
            }
            else
            {
                if (_explicitAttributeOrder is { Count: > 0 } explicitOrder)
                {
                    foreach (int index in explicitOrder) WriteAttribute(pending![index]);
                    explicitOrder.Clear();
                }
                // Native XmlWellFormedWriter emits pending implicit bindings newest first.
                if (_automaticDeclarations is { Count: > 0 } autoDecls)
                {
                    for (int i = pending!.Count - 1; i >= 0; i--)
                    {
                        var attribute = pending[i];
                        if (autoDecls.ContainsKey(attribute.Key)) WriteAttribute(attribute);
                    }
                    autoDecls.Clear();
                }
            }
            pending!.Clear();
        }
        _pendingTagBytes = 0;
    }

    private void WriteAttribute(KeyValuePair<string, string> attribute)
    {
        Write(" ");
        Write(attribute.Key);
        Write("=\"");
        WriteEscaped(attribute.Value, attribute: true);
        Write("\"");
    }

    private void ReservePendingBytes(long bytes)
    {
        if (bytes > _maxPendingTagBytes - _pendingTagBytes ||
            bytes > _maxDocumentBytes - _bytesWritten - _pendingTagBytes)
            throw new InvalidOperationException("Pending start tag byte quota exceeded.");
        _pendingTagBytes += bytes;
    }

    private void ReservePendingValue(string value)
    {
        // Count the eventual wire representation without allocating an escaped copy.
        for (int i = 0; i < value.Length;)
        {
            int scalar = ReadScalar(value, ref i);
            ReservePendingBytes(scalar switch
            {
                '&' => 5,
                '<' or '>' => 4,
                '"' => 6,
                '\r' or '\n' or '\t' => 5,
                <= 0x7F => 1,
                <= 0x7FF => 2,
                <= 0xFFFF => 3,
                _ => 4
            });
        }
    }

    private void ValidateName(string name, bool allowQName = true)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (name.Length == 0 || name.Length > _maxNameLength)
            throw new ArgumentException("Empty name or name length quota exceeded.", nameof(name));
        for (int i = 0; i < name.Length;)
        {
            bool first = i == 0;
            int scalar = ReadScalar(name, ref i);
            if (scalar == ':' && allowQName && _namespaceScope is not null) continue; // Full QName validation at commit.
            if (scalar == ':' || !(first ? XmlNameCharacters.IsStart(scalar, _fourthEdition) : XmlNameCharacters.IsCharacter(scalar, _fourthEdition)))
                throw new ArgumentException(_fourthEdition
                    ? "An XML 1.0 Fourth Edition NCName is required."
                    : "An XML 1.0 Fifth Edition NCName is required.", nameof(name));
        }
    }

    internal static void ValidateCharacters(ReadOnlySpan<char> value)
    {
        int idx = MemoryMarshal.Cast<char, ushort>(value).IndexOfAnyExceptInRange((ushort)0x20, (ushort)0xD7FF);
        if (idx < 0) return;
        for (int i = idx; i < value.Length;)
        {
            int scalar = ReadScalar(value, ref i);
            if (!IsXmlCharacter(scalar))
                throw new ArgumentException("An invalid XML character was supplied.", nameof(value));
        }
    }

    private static bool IsXmlCharacter(int scalar) =>
        scalar is 0x9 or 0xA or 0xD or >= 0x20 and <= 0xD7FF
            or >= 0xE000 and <= 0xFFFD or >= 0x10000 and <= 0x10FFFF;

    private static int ReadScalar(ReadOnlySpan<char> value, ref int index)
    {
        char first = value[index++];
        if (!char.IsSurrogate(first)) return first;
        if (!char.IsHighSurrogate(first) || index == value.Length || !char.IsLowSurrogate(value[index]))
            throw new ArgumentException("Unpaired UTF-16 surrogate.", nameof(value));
        return char.ConvertToUtf32(first, value[index++]);
    }

    internal static string? CharacterEscape(char value, bool attribute)
    {
        // Table classification replaces the per-character switch chain (issue #273); the sets and entities
        // are unchanged: kinds 1-4 (& < > CR) always escape ('>' also prevents a literal ]]> across
        // successive Text calls), kinds 5-7 (" LF TAB) only in attribute position.
        byte kind = Internal.FastXmlEscape.KindFor(value);
        if (kind == 0 || (!attribute && kind > 4)) return null;
        return Internal.FastXmlEscape.SequenceFor(kind);
    }

    private void WriteEscaped(ReadOnlySpan<char> value, bool attribute)
    {
        if (value.IsEmpty) return;
        SearchValues<char> escapes = attribute ? s_attributeEscapeChars : s_textEscapeChars;
        if (value.IndexOfAny(escapes) < 0)
        {
            Write(value);
            return;
        }
        // Build the escaped form in bounded chunks into a reusable scratch and write in a single pass.
        // Chunking at MaxEscapeChunkChars avoids int overflow on value.Length * 6 and avoids LOH buffers.
        while (!value.IsEmpty)
        {
            int chunkLen = Math.Min(value.Length, MaxEscapeChunkChars);
            if (chunkLen < value.Length && char.IsHighSurrogate(value[chunkLen - 1])) chunkLen--;
            int capacity = chunkLen * 6;
            if (capacity > _escapeScratch.Length) _escapeScratch = new char[capacity];
            int len = WriteEscapedTo(value[..chunkLen], attribute, _escapeScratch, 0);
            if (len > 0) Write(_escapeScratch.AsSpan(0, len));
            value = value[chunkLen..];
        }
    }

    // Builds the escaped form of value into scratch starting at start using FastXmlEscape;
    // callers guarantee scratch.Length >= start + value.Length * 6.
    private static int WriteEscapedTo(ReadOnlySpan<char> value, bool attribute, char[] scratch, int start)
    {
        int len = start;
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            byte kind = Internal.FastXmlEscape.KindFor(c);
            if (kind == 0 || (!attribute && kind > 4))
            {
                scratch[len++] = c;
            }
            else
            {
                string e = Internal.FastXmlEscape.SequenceFor(kind)!;
                for (int k = 0; k < e.Length; k++) scratch[len++] = e[k];
            }
        }
        return len;
    }

    // Encode bounded string runs into the borrowed sink; retain no sink memory.
    // ASCII runs skip the transcode scratch and GetByteCount pass; non-ASCII runs transcode
    // once into bounded scratch so quota and GetSpan use the actual written byte length.
    private void Write(ReadOnlySpan<char> value)
    {
        Span<byte> stackScratch = stackalloc byte[1024];
        while (!value.IsEmpty)
        {
            int length = Math.Min(value.Length, 1024);
            if (char.IsHighSurrogate(value[length - 1])) length--;
            ReadOnlySpan<char> run = value[..length];
            if (Ascii.IsValid(run))
            {
                if (length > _maxDocumentBytes - _bytesWritten)
                    throw new InvalidOperationException("Document byte quota exceeded.");
                _inSinkCallback = true;
                try
                {
                    Span<byte> destination = _sink.GetSpan(length);
                    if (destination.Length < length)
                        throw new InvalidOperationException("The sink returned an undersized buffer.");
                    Ascii.FromUtf16(run, destination, out _);
                    _sink.Advance(length);
                    _bytesWritten += length;
                    _bracketSuffix = run[^1] != ']' ? 0 : run.Length == 1
                        ? Math.Min(2, _bracketSuffix + 1) : run[^2] == ']' ? 2 : 1;
                }
                finally { _inSinkCallback = false; }
            }
            else
            {
                Span<byte> scratch = length <= 256
                    ? stackScratch.Slice(0, length * 4)
                    : (_writeScratch.Length >= length * 4 ? _writeScratch : (_writeScratch = new byte[length * 4])).AsSpan(0, length * 4);
                int written = Utf8.GetBytes(run, scratch);
                if (written > _maxDocumentBytes - _bytesWritten)
                    throw new InvalidOperationException("Document byte quota exceeded.");
                _inSinkCallback = true;
                try
                {
                    Span<byte> destination = _sink.GetSpan(written);
                    if (destination.Length < written)
                        throw new InvalidOperationException("The sink returned an undersized buffer.");
                    scratch[..written].CopyTo(destination);
                    _sink.Advance(written);
                    _bytesWritten += written;
                    _bracketSuffix = run[^1] != ']' ? 0 : run.Length == 1
                        ? Math.Min(2, _bracketSuffix + 1) : run[^2] == ']' ? 2 : 1;
                }
                finally { _inSinkCallback = false; }
            }
            value = value[length..];
        }
    }
}
