using System.Runtime.InteropServices;
using System.Text;
using System.Text.Unicode;
using CoreXml.Internal;

namespace CoreXml;

/// <summary>
/// Represents a pre-validated, pre-encoded UTF-8 XML name, qualified name, text value, or attribute value
/// for repeated zero-allocation writes on <see cref="Utf8XmlWriter"/> and <see cref="Utf8XmlStreamWriter"/>,
/// mirroring <c>System.Text.Json.JsonEncodedText</c>.
/// </summary>
public readonly struct XmlEncodedText : IEquatable<XmlEncodedText>
{
    private static readonly UTF8Encoding s_utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private const byte FlagValidFifthNcName = 1 << 0;
    private const byte FlagValidFourthNcName = 1 << 1;
    private const byte FlagValidFifthQName = 1 << 2;
    private const byte FlagValidFourthQName = 1 << 3;
    private const byte FlagEscapedText = 1 << 4;
    private const byte FlagEscapedAttribute = 1 << 5;
    private const byte FlagIsAscii = 1 << 6;
    private const byte FlagIsDeclaration = 1 << 7;

    private readonly byte[]? _utf8Value;
    private readonly string? _value;
    private readonly int _colonIndex;
    private readonly int _utf16Length;
    private readonly byte _flags;

    private XmlEncodedText(byte[] utf8Value, string value, int colonIndex, int utf16Length, byte flags)
    {
        _utf8Value = utf8Value;
        _value = value;
        _colonIndex = colonIndex;
        _utf16Length = utf16Length;
        _flags = flags;
    }

    /// <summary>Gets the pre-encoded UTF-8 byte sequence.</summary>
    public ReadOnlySpan<byte> EncodedUtf8Bytes => _utf8Value;

    /// <summary>Gets the UTF-16 representation of the encoded value.</summary>
    public string Value => _value ?? string.Empty;

    internal byte[] RawUtf8Bytes => _utf8Value ?? Array.Empty<byte>();
    internal int ColonIndex => _colonIndex;
    internal int Utf16Length => _utf16Length;
    internal bool IsAscii => (_flags & FlagIsAscii) != 0;
    internal bool IsDeclaration => (_flags & FlagIsDeclaration) != 0;
    internal bool IsPreEscapedText => (_flags & FlagEscapedText) != 0;
    internal bool IsPreEscapedAttribute => (_flags & FlagEscapedAttribute) != 0;
    internal bool IsValidNcName(bool fourthEdition) =>
        (_flags & (fourthEdition ? FlagValidFourthNcName : FlagValidFifthNcName)) != 0;
    internal bool IsValidQName(bool fourthEdition) =>
        (_flags & (fourthEdition ? FlagValidFourthQName : FlagValidFifthQName)) != 0;

    /// <summary>Encodes and validates an XML NCName (namespace-free name) as UTF-8.</summary>
    public static XmlEncodedText EncodeName(string value, Xml10Edition edition = Xml10Edition.Fifth)
    {
        ArgumentNullException.ThrowIfNull(value);
        return EncodeNameCore(value.AsSpan(), value, edition);
    }

    /// <summary>Encodes and validates an XML NCName (namespace-free name) as UTF-8.</summary>
    public static XmlEncodedText EncodeName(ReadOnlySpan<char> value, Xml10Edition edition = Xml10Edition.Fifth) =>
        EncodeNameCore(value, null, edition);

    /// <summary>Validates and captures a UTF-8 XML NCName.</summary>
    public static XmlEncodedText EncodeName(ReadOnlySpan<byte> utf8Value, Xml10Edition edition = Xml10Edition.Fifth)
    {
        bool fourth = XmlEditionPolicy.IsFourth(edition);
        if (!XmlNameCharacters.IsUtf8NCName(utf8Value, fourth))
            ThrowHelper.ThrowArgumentException(fourth
                ? "An XML 1.0 Fourth Edition NCName is required."
                : "An XML 1.0 Fifth Edition NCName is required.", nameof(utf8Value));
        bool isAscii = Ascii.IsValid(utf8Value);
        byte[] bytes = utf8Value.ToArray();
        string text = s_utf8.GetString(bytes);
        byte flags = FlagValidFifthNcName | FlagValidFifthQName;
        if (isAscii) flags |= FlagIsAscii | FlagValidFourthNcName | FlagValidFourthQName;
        else if (fourth || XmlNameCharacters.IsUtf8NCName(bytes, fourthEdition: true))
            flags |= FlagValidFourthNcName | FlagValidFourthQName;
        if (utf8Value.SequenceEqual("xmlns"u8)) flags |= FlagIsDeclaration;
        return new XmlEncodedText(bytes, text, colonIndex: -1, text.Length, flags);
    }

    /// <summary>Encodes and validates an XML QName (optional prefix and local NCName) as UTF-8.</summary>
    public static XmlEncodedText EncodeQName(string value, Xml10Edition edition = Xml10Edition.Fifth)
    {
        ArgumentNullException.ThrowIfNull(value);
        return EncodeQNameCore(value.AsSpan(), value, edition);
    }

    /// <summary>Encodes and validates an XML QName (optional prefix and local NCName) as UTF-8.</summary>
    public static XmlEncodedText EncodeQName(ReadOnlySpan<char> value, Xml10Edition edition = Xml10Edition.Fifth) =>
        EncodeQNameCore(value, null, edition);

    /// <summary>Validates and captures a UTF-8 XML QName.</summary>
    public static XmlEncodedText EncodeQName(ReadOnlySpan<byte> utf8Value, Xml10Edition edition = Xml10Edition.Fifth)
    {
        bool fourth = XmlEditionPolicy.IsFourth(edition);
        if (!XmlNameCharacters.TryValidateUtf8QName(utf8Value, fourth, out int utf8Colon))
            ThrowHelper.ThrowArgumentException(fourth
                ? "An XML 1.0 Fourth Edition QName is required."
                : "An XML 1.0 Fifth Edition QName is required.", nameof(utf8Value));
        bool isAscii = Ascii.IsValid(utf8Value);
        byte[] bytes = utf8Value.ToArray();
        string text = s_utf8.GetString(bytes);
        int charColon = utf8Colon < 0 ? -1 : isAscii ? utf8Colon : text.IndexOf(':', StringComparison.Ordinal);
        byte flags = FlagValidFifthQName;
        if (charColon < 0) flags |= FlagValidFifthNcName;
        if (isAscii)
        {
            flags |= FlagIsAscii | FlagValidFourthQName;
            if (charColon < 0) flags |= FlagValidFourthNcName;
        }
        else if (fourth || XmlNameCharacters.TryValidateUtf8QName(bytes, fourthEdition: true, out _))
        {
            flags |= FlagValidFourthQName;
            if (charColon < 0) flags |= FlagValidFourthNcName;
        }
        if (IsDeclarationUtf8(bytes)) flags |= FlagIsDeclaration;
        return new XmlEncodedText(bytes, text, charColon, text.Length, flags);
    }

    /// <summary>Validates and pre-escapes XML element text as UTF-8.</summary>
    public static XmlEncodedText EncodeText(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return EncodeContentCore(value.AsSpan(), value, attribute: false);
    }

    /// <summary>Validates and pre-escapes XML element text as UTF-8.</summary>
    public static XmlEncodedText EncodeText(ReadOnlySpan<char> value) =>
        EncodeContentCore(value, null, attribute: false);

    /// <summary>Validates and pre-escapes UTF-8 XML element text.</summary>
    public static XmlEncodedText EncodeText(ReadOnlySpan<byte> utf8Value) =>
        EncodeUtf8ContentCore(utf8Value, attribute: false);

    /// <summary>Validates and pre-escapes an XML attribute value as UTF-8.</summary>
    public static XmlEncodedText EncodeAttributeValue(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return EncodeContentCore(value.AsSpan(), value, attribute: true);
    }

    /// <summary>Validates and pre-escapes an XML attribute value as UTF-8.</summary>
    public static XmlEncodedText EncodeAttributeValue(ReadOnlySpan<char> value) =>
        EncodeContentCore(value, null, attribute: true);

    /// <summary>Validates and pre-escapes a UTF-8 XML attribute value.</summary>
    public static XmlEncodedText EncodeAttributeValue(ReadOnlySpan<byte> utf8Value) =>
        EncodeUtf8ContentCore(utf8Value, attribute: true);

    private static XmlEncodedText EncodeNameCore(ReadOnlySpan<char> value, string? original, Xml10Edition edition)
    {
        bool fourth = XmlEditionPolicy.IsFourth(edition);
        if (!XmlNameCharacters.IsNCName(value, fourth))
            ThrowHelper.ThrowArgumentException(fourth
                ? "An XML 1.0 Fourth Edition NCName is required."
                : "An XML 1.0 Fifth Edition NCName is required.", nameof(value));
        bool isAscii = Ascii.IsValid(value);
        byte[] bytes = isAscii ? EncodeAscii(value) : EncodeUtf8(value);
        string text = original ?? new string(value);
        byte flags = FlagValidFifthNcName | FlagValidFifthQName;
        if (isAscii) flags |= FlagIsAscii | FlagValidFourthNcName | FlagValidFourthQName;
        else if (fourth || XmlNameCharacters.IsNCName(value, fourthEdition: true))
            flags |= FlagValidFourthNcName | FlagValidFourthQName;
        if (value is "xmlns") flags |= FlagIsDeclaration;
        return new XmlEncodedText(bytes, text, colonIndex: -1, text.Length, flags);
    }

    private static XmlEncodedText EncodeQNameCore(ReadOnlySpan<char> value, string? original, Xml10Edition edition)
    {
        bool fourth = XmlEditionPolicy.IsFourth(edition);
        int colon = value.IndexOf(':');
        bool valid = colon < 0
            ? XmlNameCharacters.IsNCName(value, fourth)
            : colon > 0 && colon < value.Length - 1 &&
              XmlNameCharacters.IsNCName(value[..colon], fourth) &&
              XmlNameCharacters.IsNCName(value[(colon + 1)..], fourth);
        if (!valid)
            ThrowHelper.ThrowArgumentException(fourth
                ? "An XML 1.0 Fourth Edition QName is required."
                : "An XML 1.0 Fifth Edition QName is required.", nameof(value));
        bool isAscii = Ascii.IsValid(value);
        byte[] bytes = isAscii ? EncodeAscii(value) : EncodeUtf8(value);
        string text = original ?? new string(value);
        byte flags = FlagValidFifthQName;
        if (colon < 0) flags |= FlagValidFifthNcName;
        if (isAscii)
        {
            flags |= FlagIsAscii | FlagValidFourthQName;
            if (colon < 0) flags |= FlagValidFourthNcName;
        }
        else if (fourth || (colon < 0
            ? XmlNameCharacters.IsNCName(value, fourthEdition: true)
            : XmlNameCharacters.IsNCName(value[..colon], fourthEdition: true) && XmlNameCharacters.IsNCName(value[(colon + 1)..], fourthEdition: true)))
        {
            flags |= FlagValidFourthQName;
            if (colon < 0) flags |= FlagValidFourthNcName;
        }
        if (Utf8XmlNamespaceScope.IsDeclaration(text)) flags |= FlagIsDeclaration;
        return new XmlEncodedText(bytes, text, colon, text.Length, flags);
    }

    private static XmlEncodedText EncodeContentCore(ReadOnlySpan<char> value, string? original, bool attribute)
    {
        FastWriteValidation.ValidateSpan(value);
        if (value.IsEmpty)
        {
            return new XmlEncodedText(Array.Empty<byte>(), string.Empty, -1, 0,
                FlagEscapedText | FlagEscapedAttribute | FlagIsAscii);
        }
        // Attribute escapes are a superset of text escapes. One scan can prove
        // both flags for unescaped content, including a long common prefix.
        int first = XmlEscapeScan.IndexOf(value, attribute: true);
        bool hasEscapes = first >= 0 && (attribute || XmlEscapeScan.IndexOf(value[first..], attribute: false) >= 0);
        byte[] bytes;
        if (!hasEscapes)
        {
            bytes = Ascii.IsValid(value) ? EncodeAscii(value) : EncodeUtf8(value);
        }
        else
        {
            StackBuffer256<byte> initialStorage = default;
            Span<byte> initial = initialStorage.AsSpan();
            var buffer = new FastUtf8Buffer(initial);
            try
            {
                if (attribute) WriteEscapedAttributeChars(ref buffer, value);
                else FastXmlEscape.WriteText(ref buffer, value);
                bytes = buffer.ToArray();
            }
            finally { buffer.Dispose(); }
        }
        string text = original ?? new string(value);
        byte flags = attribute ? FlagEscapedAttribute : FlagEscapedText;
        if (!attribute && first < 0)
            flags |= FlagEscapedAttribute;
        if (Ascii.IsValid(bytes)) flags |= FlagIsAscii;
        return new XmlEncodedText(bytes, text, -1, text.Length, flags);
    }

    private static XmlEncodedText EncodeUtf8ContentCore(ReadOnlySpan<byte> utf8Value, bool attribute)
    {
        Utf8XmlWriter.ValidateUtf8XmlCharacters(utf8Value);
        if (utf8Value.IsEmpty)
        {
            return new XmlEncodedText(Array.Empty<byte>(), string.Empty, -1, 0,
                FlagEscapedText | FlagEscapedAttribute | FlagIsAscii);
        }
        int first = XmlEscapeScan.IndexOf(utf8Value, attribute: true);
        bool hasEscapes = first >= 0 && (attribute || XmlEscapeScan.IndexOf(utf8Value[first..], attribute: false) >= 0);
        byte[] bytes;
        if (!hasEscapes)
        {
            bytes = utf8Value.ToArray();
        }
        else
        {
            StackBuffer256<byte> initialStorage = default;
            Span<byte> initial = initialStorage.AsSpan();
            var buffer = new FastUtf8Buffer(initial);
            try
            {
                WriteEscapedUtf8Bytes(ref buffer, utf8Value, attribute);
                bytes = buffer.ToArray();
            }
            finally { buffer.Dispose(); }
        }
        string text = s_utf8.GetString(utf8Value);
        byte flags = attribute ? FlagEscapedAttribute : FlagEscapedText;
        if (!attribute && first < 0)
            flags |= FlagEscapedAttribute;
        if (Ascii.IsValid(bytes)) flags |= FlagIsAscii;
        return new XmlEncodedText(bytes, text, -1, text.Length, flags);
    }

    private static void WriteEscapedAttributeChars(ref FastUtf8Buffer buffer, ReadOnlySpan<char> span)
    {
        while (!span.IsEmpty)
        {
            int idx = XmlEscapeScan.IndexOf(span, attribute: true);
            if (idx < 0)
            {
                AppendCharsAsUtf8(ref buffer, span);
                return;
            }
            if (idx > 0) AppendCharsAsUtf8(ref buffer, span[..idx]);
            buffer.Write(EscapeSequence(span[idx]));
            span = span[(idx + 1)..];
        }
    }

    private static void WriteEscapedUtf8Bytes(ref FastUtf8Buffer buffer, ReadOnlySpan<byte> span, bool attribute)
    {
        while (!span.IsEmpty)
        {
            int idx = XmlEscapeScan.IndexOf(span, attribute);
            if (idx < 0)
            {
                buffer.Write(span);
                return;
            }
            if (idx > 0) buffer.Write(span[..idx]);
            buffer.Write(EscapeSequence((char)span[idx]));
            span = span[(idx + 1)..];
        }
    }

    private static void AppendCharsAsUtf8(ref FastUtf8Buffer buffer, ReadOnlySpan<char> chars)
    {
        if (chars.Length <= 256)
        {
            Span<byte> dst = buffer.GetSpan(chars.Length * 3);
            Utf8.FromUtf16(chars, dst, out _, out int written, replaceInvalidSequences: false);
            buffer.Advance(written);
        }
        else
        {
            int count = s_utf8.GetByteCount(chars);
            Span<byte> dst = buffer.GetSpan(count);
            int written = s_utf8.GetBytes(chars, dst);
            buffer.Advance(written);
        }
    }

    private static ReadOnlySpan<byte> EscapeSequence(char c) => c switch
    {
        '&' => "&amp;"u8,
        '<' => "&lt;"u8,
        '>' => "&gt;"u8,
        '\r' => "&#xD;"u8,
        '"' => "&quot;"u8,
        '\n' => "&#xA;"u8,
        _ => "&#x9;"u8
    };

    private static bool IsDeclarationUtf8(ReadOnlySpan<byte> utf8) =>
        utf8.Length == 5 ? utf8.SequenceEqual("xmlns"u8) : utf8.Length > 5 && utf8.StartsWith("xmlns:"u8);

    private static byte[] EncodeAscii(ReadOnlySpan<char> value)
    {
        byte[] bytes = GC.AllocateUninitializedArray<byte>(value.Length);
        Ascii.FromUtf16(value, bytes, out _);
        return bytes;
    }

    private static byte[] EncodeUtf8(ReadOnlySpan<char> value)
    {
        int count = s_utf8.GetByteCount(value);
        byte[] bytes = GC.AllocateUninitializedArray<byte>(count);
        s_utf8.GetBytes(value, bytes);
        return bytes;
    }

    public bool Equals(XmlEncodedText other) =>
        _flags == other._flags &&
        EncodedUtf8Bytes.SequenceEqual(other.EncodedUtf8Bytes);

    public override bool Equals(object? obj) => obj is XmlEncodedText other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(_flags);
        hash.AddBytes(EncodedUtf8Bytes);
        return hash.ToHashCode();
    }

    public override string ToString() => _value ?? string.Empty;

    public static bool operator ==(XmlEncodedText left, XmlEncodedText right) => left.Equals(right);

    public static bool operator !=(XmlEncodedText left, XmlEncodedText right) => !left.Equals(right);
}
