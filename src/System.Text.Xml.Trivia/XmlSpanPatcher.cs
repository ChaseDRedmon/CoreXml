using System.Buffers;
using System.Globalization;

namespace System.Text.Xml.Trivia;

/// <summary>
/// Collects non-overlapping span edits against an immutable <see cref="XmlTriviaDocument"/> and emits
/// a minimal-diff UTF-8 output where every untouched byte range is copied verbatim.
/// </summary>
public sealed class XmlSpanPatcher
{
    private readonly List<PendingEdit> _edits = [];
    private HashSet<(XmlTriviaElement Element, string Name)>? _addedAttributes;

    /// <summary>Initializes a new patcher targeting <paramref name="document"/>.</summary>
    public XmlSpanPatcher(XmlTriviaDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        Document = document;
    }

    /// <summary>Gets the immutable source document targeted by this patcher.</summary>
    public XmlTriviaDocument Document { get; }

    /// <summary>Gets the number of queued edits.</summary>
    public int EditCount => _edits.Count;

    /// <summary>
    /// Replaces an existing attribute's value while preserving its original leading trivia, spacing around
    /// <c>=</c>, and quote delimiter. The replacement value is strictly XML-escaped.
    /// </summary>
    public XmlSpanPatcher ReplaceAttributeValue(XmlTriviaAttribute attribute, string value)
    {
        ArgumentNullException.ThrowIfNull(attribute);
        ArgumentNullException.ThrowIfNull(value);
        EnsureOwned(attribute);

        byte[] escaped = XmlTriviaTextCodec.EscapeAttributeValueUtf8(value, attribute.QuoteChar, Document.Options.XmlVersion);
        AddEdit(attribute.RawValueSpan, escaped, isInsertion: false, isSelfClosingExpansion: false);
        return this;
    }

    /// <summary>
    /// Sets an attribute on <paramref name="element"/>. If the attribute already exists, its value is replaced
    /// while preserving its quote character and surrounding trivia. Otherwise, a new attribute is inserted
    /// before the element's open-tag closing trivia.
    /// </summary>
    public XmlSpanPatcher SetAttribute(XmlTriviaElement element, string name, string value)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(value);
        EnsureOwned(element);

        XmlTriviaAttribute? existing = element.GetAttribute(name);
        if (existing is not null)
        {
            return ReplaceAttributeValue(existing, value);
        }

        byte[] nameBytes = XmlTriviaTextCodec.EncodeStrictUtf8(name);
        XmlTriviaScanner.ValidateAttributeName(nameBytes, Document.Options);

        _addedAttributes ??= new HashSet<(XmlTriviaElement, string)>();
        if (!_addedAttributes.Add((element, name)))
        {
            throw new InvalidOperationException($"Attribute '{name}' has already been added to element '{element.Name}'.");
        }

        byte[] escapedValue = XmlTriviaTextCodec.EscapeAttributeValueUtf8(value, '"', Document.Options.XmlVersion);
        byte[] replacement = new byte[1 + nameBytes.Length + 2 + escapedValue.Length + 1];
        int offset = 0;
        replacement[offset++] = (byte)' ';
        nameBytes.CopyTo(replacement.AsSpan(offset));
        offset += nameBytes.Length;
        replacement[offset++] = (byte)'=';
        replacement[offset++] = (byte)'"';
        escapedValue.CopyTo(replacement.AsSpan(offset));
        offset += escapedValue.Length;
        replacement[offset] = (byte)'"';

        var insertSpan = new XmlTriviaSpan(element.OpenTagClosingTriviaSpan.Start, 0);
        AddEdit(insertSpan, replacement, isInsertion: true, isSelfClosingExpansion: false);
        return this;
    }

    /// <summary>
    /// Removes an existing attribute including its leading trivia, name, equals trivia, and quoted value.
    /// </summary>
    public XmlSpanPatcher RemoveAttribute(XmlTriviaAttribute attribute)
    {
        ArgumentNullException.ThrowIfNull(attribute);
        EnsureOwned(attribute);

        AddEdit(attribute.FullSpan, [], isInsertion: false, isSelfClosingExpansion: false);
        return this;
    }

    /// <summary>
    /// Replaces an element's content with strictly escaped character data.
    /// Self-closing elements (<c>&lt;Foo/&gt;</c>) are expanded into <c>&lt;Foo&gt;text&lt;/Foo&gt;</c>.
    /// </summary>
    public XmlSpanPatcher ReplaceElementText(XmlTriviaElement element, string text)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(text);
        EnsureOwned(element);

        byte[] escaped = XmlTriviaTextCodec.EscapeElementTextUtf8(text, Document.Options.XmlVersion);

        if (element.IsSelfClosing)
        {
            ReadOnlySpan<byte> nameBytes = element.NameSpan.Slice(Document.SourceUtf8.Span);
            byte[] replacement = new byte[1 + escaped.Length + 2 + nameBytes.Length + 1];
            int offset = 0;
            replacement[offset++] = (byte)'>';
            escaped.CopyTo(replacement.AsSpan(offset));
            offset += escaped.Length;
            replacement[offset++] = (byte)'<';
            replacement[offset++] = (byte)'/';
            nameBytes.CopyTo(replacement.AsSpan(offset));
            offset += nameBytes.Length;
            replacement[offset] = (byte)'>';

            var slashCloseSpan = new XmlTriviaSpan(element.OpenTagSpan.End - 2, 2);
            AddEdit(slashCloseSpan, replacement, isInsertion: false, isSelfClosingExpansion: true);
        }
        else
        {
            AddEdit(element.ContentSpan, escaped, isInsertion: false, isSelfClosingExpansion: false);
        }

        return this;
    }

    /// <summary>
    /// Inserts a validated XML element fragment immediately after <paramref name="anchor"/>.
    /// The fragment is validated with <see cref="Utf8XmlReader"/> (<c>FragmentMode = true</c>, DTD prohibited).
    /// </summary>
    public XmlSpanPatcher InsertElementAfter(XmlTriviaElement anchor, string rawXmlFragment)
    {
        ArgumentNullException.ThrowIfNull(anchor);
        EnsureOwned(anchor);
        if (anchor.Parent is null)
        {
            throw new InvalidOperationException("Cannot insert a sibling element after the document root element.");
        }

        byte[] fragmentBytes = ValidateAndEncodeFragment(rawXmlFragment);
        AddEdit(new XmlTriviaSpan(anchor.FullSpan.End, 0), fragmentBytes, isInsertion: true, isSelfClosingExpansion: false);
        return this;
    }

    /// <summary>
    /// Inserts a validated XML element fragment immediately before <paramref name="anchor"/>.
    /// The fragment is validated with <see cref="Utf8XmlReader"/> (<c>FragmentMode = true</c>, DTD prohibited).
    /// </summary>
    public XmlSpanPatcher InsertElementBefore(XmlTriviaElement anchor, string rawXmlFragment)
    {
        ArgumentNullException.ThrowIfNull(anchor);
        EnsureOwned(anchor);
        if (anchor.Parent is null)
        {
            throw new InvalidOperationException("Cannot insert a sibling element before the document root element.");
        }

        byte[] fragmentBytes = ValidateAndEncodeFragment(rawXmlFragment);
        AddEdit(new XmlTriviaSpan(anchor.FullSpan.Start, 0), fragmentBytes, isInsertion: true, isSelfClosingExpansion: false);
        return this;
    }

    /// <summary>Removes a non-root element from the document.</summary>
    public XmlSpanPatcher RemoveElement(XmlTriviaElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        EnsureOwned(element);
        if (element.Parent is null)
        {
            throw new InvalidOperationException("Cannot remove the document root element.");
        }

        AddEdit(element.FullSpan, [], isInsertion: false, isSelfClosingExpansion: false);
        return this;
    }

    /// <summary>
    /// Writes the patched UTF-8 XML document to <paramref name="destination"/>, copying all untouched source
    /// byte ranges verbatim and applying only the queued span edits.
    /// </summary>
    public void SaveMinimalDiff(IBufferWriter<byte> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        byte[] source = Document.RawBuffer;

        if (_edits.Count == 0)
        {
            destination.Write(source);
            return;
        }

        if (_edits.Count > 1)
        {
            _edits.Sort(static (a, b) =>
            {
                int cmp = a.Span.Start.CompareTo(b.Span.Start);
                if (cmp != 0)
                {
                    return cmp;
                }

                // Place insertions before replacements at identical start offset only when non-overlapping.
                cmp = a.IsInsertion.CompareTo(b.IsInsertion);
                if (cmp != 0)
                {
                    return -cmp;
                }

                return a.Order.CompareTo(b.Order);
            });
        }

        int cursor = 0;
        for (int i = 0; i < _edits.Count; i++)
        {
            PendingEdit edit = _edits[i];
            if (edit.Span.Start < cursor)
            {
                throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"Overlapping edits detected at byte offset {edit.Span.Start}."));
            }

            if (edit.Span.Start > cursor)
            {
                destination.Write(source.AsSpan(cursor, edit.Span.Start - cursor));
            }

            if (edit.Replacement.Length > 0)
            {
                destination.Write(edit.Replacement);
            }

            cursor = edit.Span.End;
        }

        if (cursor < source.Length)
        {
            destination.Write(source.AsSpan(cursor));
        }
    }

    /// <summary>Returns the patched document as a UTF-8 byte array.</summary>
    public byte[] ToUtf8Bytes()
    {
        var writer = new ArrayBufferWriter<byte>(EstimateOutputLength());
        SaveMinimalDiff(writer);
        return writer.WrittenSpan.ToArray();
    }

    /// <summary>Returns the patched document decoded as a UTF-16 string (excluding any leading UTF-8 BOM).</summary>
    public string ToXmlString()
    {
        var writer = new ArrayBufferWriter<byte>(EstimateOutputLength());
        SaveMinimalDiff(writer);
        ReadOnlySpan<byte> written = writer.WrittenSpan;
        if (written.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
        {
            written = written[3..];
        }

        return XmlTriviaTextCodec.DecodeStrictUtf8(written);
    }

    private int EstimateOutputLength()
    {
        long delta = 0;
        for (int i = 0; i < _edits.Count; i++)
        {
            delta += _edits[i].Replacement.Length - _edits[i].Span.Length;
        }

        long estimate = Document.RawBuffer.Length + delta;
        return estimate <= 0 ? 0 : (int)Math.Min(estimate, int.MaxValue);
    }

    private byte[] ValidateAndEncodeFragment(string rawXmlFragment)
    {
        if (string.IsNullOrWhiteSpace(rawXmlFragment))
        {
            throw new FormatException("Inserted XML fragment cannot be null, empty, or whitespace.");
        }

        byte[] fragmentBytes = XmlTriviaTextCodec.EncodeStrictUtf8(rawXmlFragment);
        XmlTriviaScanner.ValidateFragment(fragmentBytes, Document.Options, requireElement: true);
        return fragmentBytes;
    }

    private void EnsureOwned(XmlTriviaNode node)
    {
        if (!ReferenceEquals(node.OwnerDocument, Document))
        {
            throw new ArgumentException("The supplied node does not belong to this patcher's document.", nameof(node));
        }
    }

    private void AddEdit(XmlTriviaSpan span, byte[] replacement, bool isInsertion, bool isSelfClosingExpansion)
    {
        for (int i = 0; i < _edits.Count; i++)
        {
            PendingEdit existing = _edits[i];
            if (EditsConflict(existing, span, isInsertion))
            {
                throw new InvalidOperationException(
                    $"Edit at {span} conflicts with an existing edit at {existing.Span}.");
            }
        }

        _edits.Add(new PendingEdit(span, replacement, isInsertion, isSelfClosingExpansion, _edits.Count));
    }

    private static bool EditsConflict(PendingEdit existing, XmlTriviaSpan candidate, bool candidateIsInsertion)
    {
        if (!existing.IsInsertion && !candidateIsInsertion)
        {
            // Both replace/delete ranges: reject strict overlap OR identical empty range replacement
            // (e.g., two ReplaceElementText calls on the same empty <Foo></Foo> element).
            if (existing.Span.Overlaps(candidate))
            {
                return true;
            }

            if (existing.Span.IsEmpty && candidate.IsEmpty && existing.Span.Start == candidate.Start)
            {
                return true;
            }

            return false;
        }

        if (existing.IsInsertion && !candidateIsInsertion)
        {
            return existing.Span.Start > candidate.Start && existing.Span.Start < candidate.End;
        }

        if (!existing.IsInsertion && candidateIsInsertion)
        {
            return candidate.Start > existing.Span.Start && candidate.Start < existing.Span.End;
        }

        return false;
    }

    private readonly record struct PendingEdit(
        XmlTriviaSpan Span,
        byte[] Replacement,
        bool IsInsertion,
        bool IsSelfClosingExpansion,
        int Order);
}
