namespace System.Text.Xml.Internal;

using System.Text;

/// <summary>Fast, non-owning XML element reader over a UTF-8 byte array.</summary>
/// <remarks>
/// Parses elements in a single linear pass, bypassing the general <see cref="XmlReader"/> state
/// machine and per-char byte-to-char decoding. It is used by generated one-pass deserializers
/// (see issue #279). The input must be well-formed and start with (or after an optional
/// declaration of) the root element.
///
/// When the reader meets a feature the generated deserializer does not handle (attributes,
/// namespace prefixes, self-closing content elements, comments, or processing instructions) it
/// reports that through <see cref="HasAttributes"/> / <see cref="HasNamespacePrefix"/> /
/// <see cref="IsSelfClosing"/> or returns <c>false</c> from <see cref="NextTag"/>, so the
/// deserializer falls back to the reflection-based path.
/// </remarks>
public sealed class FastXmlReader
{
    private readonly byte[] _bytes;
    private int _i;
    private int _attrStart;
    private int _attrEnd;

    /// <summary>True if the most recently read opening tag has attributes.</summary>
    public bool HasAttributes { get; private set; }

    /// <summary>True if the most recently read tag name contains a namespace prefix.</summary>
    public bool HasNamespacePrefix { get; private set; }

    /// <summary>True if the most recently read opening tag is self-closing (<c><Name/></c>).</summary>
    public bool IsSelfClosing { get; private set; }

    public FastXmlReader(byte[] bytes)
    {
        _bytes = bytes ?? throw new ArgumentNullException(nameof(bytes));
    }

    public FastXmlReader(ReadOnlySpan<byte> bytes)
        : this(bytes.ToArray())
    {
    }

    /// <summary>Skips an optional leading XML declaration and the root element's opening tag.</summary>
    /// <returns>The root element name. <see cref="HasAttributes"/> / <see cref="HasNamespacePrefix"/> / <see cref="IsSelfClosing"/> describe the root tag.</returns>
    public ReadOnlySpan<byte> SkipRootOpenTag()
    {
        // Skip an optional leading XML declaration (<?xml ... ?>).
        if (_i + 2 < _bytes.Length && _bytes[_i] == (byte)'<' && _bytes[_i + 1] == (byte)'?')
        {
            int gt = IndexOf((byte)'>', _i);
            if (gt < 0) throw new InvalidOperationException("Malformed XML: missing end of declaration.");
            _i = gt + 1;
        }
        return ReadOpenTag();
    }

    /// <summary>Advances to the next element.</summary>
    /// <returns>True for an opening tag (name exposed, cursor just past '>'), false for a closing tag (name exposed), end of input, or an unexpected declaration/comment. The flags describe the read tag.</returns>
    public bool NextTag(out ReadOnlySpan<byte> name)
    {
        // Skip whitespace between elements.
        while (_i < _bytes.Length)
        {
            byte c = _bytes[_i];
            if (c == (byte)' ' || c == (byte)'\t' || c == (byte)'\n' || c == (byte)'\r') { _i++; continue; }
            break;
        }
        if (_i >= _bytes.Length)
        {
            name = default; HasAttributes = false; HasNamespacePrefix = false; IsSelfClosing = false;
            return false;
        }
        if (_bytes[_i] != (byte)'<')
        {
            // Unexpected text outside an element — force the deserializer to fall back.
            name = default; HasAttributes = false; HasNamespacePrefix = false; IsSelfClosing = false;
            return false;
        }
        if (_i + 1 >= _bytes.Length)
        {
            name = default; return false;
        }
        byte c2 = _bytes[_i + 1];
        if (c2 == (byte)'/')
        {
            int gt = IndexOf((byte)'>', _i + 2);
            if (gt < 0)
            {
                name = default; return false;
            }
            name = _bytes.AsSpan(_i + 2, gt - (_i + 2));
            _i = gt + 1;
            HasAttributes = false; HasNamespacePrefix = false; IsSelfClosing = false;
            return false;
        }
        if (c2 == (byte)'?' || c2 == (byte)'!')
        {
            // A declaration, comment, or processing instruction in the element sequence is not
            // handled by the generated deserializer — force fallback.
            name = default; HasAttributes = false; HasNamespacePrefix = false; IsSelfClosing = false;
            return false;
        }
        name = ReadOpenTag();
        return true;
    }

    /// <summary>Reads the text content of the current leaf element (cursor just past its opening tag).</summary>
    /// <remarks>Advances past the matching closing tag and returns the unescaped text.</remarks>
    public string ReadText()
    {
        int start = _i;
        while (_i < _bytes.Length && _bytes[_i] != (byte)'<') _i++;
        int end = _i; // position of '<' of the closing tag
        if (end > start)
        {
            int gt = IndexOf((byte)'>', _i);
            if (gt >= 0) _i = gt + 1; // past '>' of the closing tag
        }
        string text = Unescape(_bytes.AsSpan(start, end - start).ToArray());
        if (text.Contains('\r'))
        {
            var sb = new StringBuilder(text.Length);
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == '\r')
                {
                    if (i + 1 < text.Length && text[i + 1] == '\n') i++;
                    sb.Append('\n');
                }
                else sb.Append(text[i]);
            }
            text = sb.ToString();
        }
        return text;
    }

    /// <summary>Skips the current element entirely (cursor just past its opening tag).</summary>
    /// <remarks>Advances past its matching closing tag.</remarks>
    public void SkipElement()
    {
        int depth = 1;
        while (_i < _bytes.Length)
        {
            if (_bytes[_i] == (byte)'<')
            {
                int gt = IndexOf((byte)'>', _i);
                if (gt < 0) break;
                bool isClose = gt > 0 && _bytes[_i + 1] == (byte)'/';
                if (isClose) depth--; else depth++;
                _i = gt + 1;
                if (depth == 0) break;
            }
            else _i++;
        }
    }

    /// <summary>Returns the value of the named attribute on the most recently read opening tag, unescaped, or <see langword="null"/> if absent.</summary>
    /// <remarks>Attributes are read from the tag's attribute region captured by the last opening-tag read; the value may be quoted with either single or double quotes.</remarks>
    public string? ReadAttribute(string name)
    {
        int i = _attrStart;
        while (i < _attrEnd)
        {
            while (i < _attrEnd && IsWhitespace(_bytes[i])) i++;
            if (i >= _attrEnd) break;
            int nameStart = i;
            while (i < _attrEnd && _bytes[i] != (byte)'=' && !IsWhitespace(_bytes[i])) i++;
            if (i < _attrEnd && _bytes[i] == (byte)'=' && IsName(_bytes.AsSpan(nameStart, i - nameStart), name))
            {
                int valStart = i + 1;
                if (valStart < _attrEnd && (_bytes[valStart] == (byte)'\'' || _bytes[valStart] == (byte)'"'))
                {
                    byte quote = _bytes[valStart];
                    int valEnd = IndexOf(quote, valStart + 1);
                    if (valEnd < 0) return null;
                    return Unescape(_bytes.AsSpan(valStart + 1, valEnd - valStart - 1).ToArray());
                }
            }
            i++;
        }
        return null;
    }

    private static bool IsWhitespace(byte c) =>
        c == 32 || c == 9 || c == 10 || c == 13;

    /// <summary>Returns true if <paramref name="name"/> equals <paramref name="expected"/> without allocating.</summary>
    public static bool IsName(ReadOnlySpan<byte> name, string expected)
    {
        if (name.Length != expected.Length) return false;
        for (int j = 0; j < name.Length; j++)
            if (name[j] != (byte)expected[j]) return false;
        return true;
    }

    // Parses an opening tag whose '<' is at _i. Returns the tag name; positions the cursor just past '>'.
    private ReadOnlySpan<byte> ReadOpenTag()
    {
        int nameStart = _i + 1;
        int nameEnd = nameStart;
        bool hasNs = false;
        while (nameEnd < _bytes.Length)
        {
            byte b = _bytes[nameEnd];
            if (b == (byte)' ' || b == (byte)'\t' || b == (byte)'\n' || b == (byte)'\r' || b == (byte)'>') break;
            if (b == (byte)':') hasNs = true;
            nameEnd++;
        }
        ReadOnlySpan<byte> name = _bytes.AsSpan(nameStart, nameEnd - nameStart);
        int pos = nameEnd;
        while (pos < _bytes.Length && (_bytes[pos] == (byte)' ' || _bytes[pos] == (byte)'\t' || _bytes[pos] == (byte)'\n' || _bytes[pos] == (byte)'\r')) pos++;
        bool hasAttrs = false;
        bool selfClosing = false;
        int gt;
        if (pos >= _bytes.Length)
        {
            throw new InvalidOperationException("Malformed XML: missing end of tag.");
        }
        else if (_bytes[pos] == (byte)'/')
        {
            // Self-closing tag (<Name/>).
            selfClosing = _bytes[pos + 1] == (byte)'>';
            hasAttrs = !selfClosing;
            gt = IndexOf((byte)'>', pos);
            if (gt < 0) throw new InvalidOperationException("Malformed XML: missing end of tag.");
        }
        else if (_bytes[pos] == (byte)'>')
        {
            gt = pos;
        }
        else
        {
            hasAttrs = true;
            gt = IndexOf((byte)'>', pos);
            if (gt < 0) throw new InvalidOperationException("Malformed XML: missing end of tag.");
        }
        _attrStart = pos;
        _attrEnd = gt;
        _i = gt + 1;
        HasAttributes = hasAttrs;
        HasNamespacePrefix = hasNs;
        IsSelfClosing = selfClosing;
        return name;
    }

    private int IndexOf(byte b, int from)
    {
        for (int i = from; i < _bytes.Length; i++)
            if (_bytes[i] == b) return i;
        return -1;
    }

    private static string Unescape(byte[] text)
    {
        if (!text.AsSpan().Contains((byte)'&')) return Encoding.UTF8.GetString(text);
        var sb = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == (byte)'&')
            {
                int j = i + 1;
                while (j < text.Length && text[j] != (byte)';') j++;
                string entity = Encoding.UTF8.GetString(text, i + 1, j - i - 1);
                sb.Append(entity switch
                {
                    "amp" => "&",
                    "lt" => "<",
                    "gt" => ">",
                    "quot" => "\"",
                    "apos" => "'",
                    _ => entity,
                });
                i = j;
            }
            else sb.Append((char)text[i]);
        }
        return sb.ToString();
    }
}
