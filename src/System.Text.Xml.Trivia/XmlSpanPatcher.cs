using System.Buffers;
using System.Globalization;

namespace System.Text.Xml.Trivia;

/// <summary>
/// Collects non-overlapping span edits against an immutable <see cref="XmlTriviaDocument"/> and emits
/// a minimal-diff UTF-8 output where every untouched byte range is copied verbatim.
/// </summary>
public sealed class XmlSpanPatcher
{
    private readonly List<RangeEdit> _rangeEdits = [];
    private readonly SortedSet<int> _emptyReplacementOffsets = [];
    private readonly Dictionary<int, byte[]> _emptyReplacements = [];
    private readonly SortedSet<int> _insertionOffsets = [];
    private readonly Dictionary<int, List<byte[]>> _insertions = [];
    private HashSet<(XmlTriviaElement Element, string Name)>? _addedAttributes;
    private Dictionary<XmlTriviaElement, int>? _addedAttributeCounts;
    private Dictionary<XmlTriviaElement, int>? _removedAttributeCounts;
    private int _editCount;

    /// <summary>Initializes a new patcher targeting <paramref name="document"/>.</summary>
    public XmlSpanPatcher(XmlTriviaDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        Document = document;
    }

    /// <summary>Gets the immutable source document targeted by this patcher.</summary>
    public XmlTriviaDocument Document { get; }

    /// <summary>Gets the number of queued edits.</summary>
    public int EditCount => _editCount;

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
        AddReplacement(attribute.RawValueSpan, escaped);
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

        if (_addedAttributes is not null && _addedAttributes.Contains((element, name)))
        {
            throw new InvalidOperationException($"Attribute '{name}' has already been added to element '{element.Name}'.");
        }

        int added = _addedAttributeCounts is not null && _addedAttributeCounts.TryGetValue(element, out int a) ? a : 0;
        int removed = _removedAttributeCounts is not null && _removedAttributeCounts.TryGetValue(element, out int r) ? r : 0;
        int effectiveCount = element.Attributes.Count - removed + added;
        if (effectiveCount >= Document.Options.MaxAttributes)
        {
            throw new XmlProcessingException(
                string.Create(CultureInfo.InvariantCulture, $"Adding attribute '{name}' to element '{element.Name}' exceeds MaxAttributes limit of {Document.Options.MaxAttributes}."),
                XmlProcessingFailureKind.MaxAttributesExceeded);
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

        AddInsertion(element.OpenTagClosingTriviaSpan.Start, replacement);

        _addedAttributes ??= new HashSet<(XmlTriviaElement, string)>();
        _addedAttributes.Add((element, name));
        _addedAttributeCounts ??= new Dictionary<XmlTriviaElement, int>();
        _addedAttributeCounts[element] = added + 1;
        return this;
    }

    /// <summary>
    /// Removes an existing attribute including its leading trivia, name, equals trivia, and quoted value.
    /// </summary>
    public XmlSpanPatcher RemoveAttribute(XmlTriviaAttribute attribute)
    {
        ArgumentNullException.ThrowIfNull(attribute);
        EnsureOwned(attribute);

        AddReplacement(attribute.FullSpan, []);
        if (attribute.Parent is XmlTriviaElement ownerElement)
        {
            _removedAttributeCounts ??= new Dictionary<XmlTriviaElement, int>();
            _removedAttributeCounts.TryGetValue(ownerElement, out int prev);
            _removedAttributeCounts[ownerElement] = prev + 1;
        }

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
            AddReplacement(slashCloseSpan, replacement);
        }
        else
        {
            AddReplacement(element.ContentSpan, escaped);
        }

        return this;
    }

    /// <summary>
    /// Inserts a validated XML element fragment immediately after <paramref name="anchor"/>.
    /// The fragment is validated with <see cref="Utf8XmlReader"/> (<c>FragmentMode = true</c>, DTD prohibited)
    /// against the remaining <see cref="XmlTriviaOptions.MaxDepth"/> budget at <paramref name="anchor"/>'s parent.
    /// </summary>
    public XmlSpanPatcher InsertElementAfter(XmlTriviaElement anchor, string rawXmlFragment)
    {
        ArgumentNullException.ThrowIfNull(anchor);
        EnsureOwned(anchor);
        if (anchor.Parent is null)
        {
            throw new InvalidOperationException("Cannot insert a sibling element after the document root element.");
        }

        byte[] fragmentBytes = ValidateAndEncodeFragment(rawXmlFragment, anchor.Parent);
        AddInsertion(anchor.FullSpan.End, fragmentBytes);
        return this;
    }

    /// <summary>
    /// Inserts a validated XML element fragment immediately before <paramref name="anchor"/>.
    /// The fragment is validated with <see cref="Utf8XmlReader"/> (<c>FragmentMode = true</c>, DTD prohibited)
    /// against the remaining <see cref="XmlTriviaOptions.MaxDepth"/> budget at <paramref name="anchor"/>'s parent.
    /// </summary>
    public XmlSpanPatcher InsertElementBefore(XmlTriviaElement anchor, string rawXmlFragment)
    {
        ArgumentNullException.ThrowIfNull(anchor);
        EnsureOwned(anchor);
        if (anchor.Parent is null)
        {
            throw new InvalidOperationException("Cannot insert a sibling element before the document root element.");
        }

        byte[] fragmentBytes = ValidateAndEncodeFragment(rawXmlFragment, anchor.Parent);
        AddInsertion(anchor.FullSpan.Start, fragmentBytes);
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

        AddReplacement(element.FullSpan, []);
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

        if (_editCount == 0)
        {
            destination.Write(source);
            return;
        }

        int rangeIdx = 0;
        using SortedSet<int>.Enumerator insEnum = _insertionOffsets.GetEnumerator();
        bool hasIns = insEnum.MoveNext();
        using SortedSet<int>.Enumerator emptyEnum = _emptyReplacementOffsets.GetEnumerator();
        bool hasEmpty = emptyEnum.MoveNext();

        int cursor = 0;
        while (rangeIdx < _rangeEdits.Count || hasIns || hasEmpty)
        {
            int nextOffset = int.MaxValue;
            if (rangeIdx < _rangeEdits.Count && _rangeEdits[rangeIdx].Span.Start < nextOffset)
            {
                nextOffset = _rangeEdits[rangeIdx].Span.Start;
            }

            if (hasIns && insEnum.Current < nextOffset)
            {
                nextOffset = insEnum.Current;
            }

            if (hasEmpty && emptyEnum.Current < nextOffset)
            {
                nextOffset = emptyEnum.Current;
            }

            if (nextOffset > cursor)
            {
                destination.Write(source.AsSpan(cursor, nextOffset - cursor));
                cursor = nextOffset;
            }

            // Insertions at nextOffset always precede any replacement starting at nextOffset.
            if (hasIns && insEnum.Current == nextOffset)
            {
                List<byte[]> payloads = _insertions[nextOffset];
                for (int i = 0; i < payloads.Count; i++)
                {
                    destination.Write(payloads[i]);
                }

                hasIns = insEnum.MoveNext();
            }

            if (hasEmpty && emptyEnum.Current == nextOffset)
            {
                byte[] payload = _emptyReplacements[nextOffset];
                if (payload.Length > 0)
                {
                    destination.Write(payload);
                }

                hasEmpty = emptyEnum.MoveNext();
            }

            if (rangeIdx < _rangeEdits.Count && _rangeEdits[rangeIdx].Span.Start == nextOffset)
            {
                RangeEdit edit = _rangeEdits[rangeIdx++];
                if (edit.Replacement.Length > 0)
                {
                    destination.Write(edit.Replacement);
                }

                cursor = edit.Span.End;
            }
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
        for (int i = 0; i < _rangeEdits.Count; i++)
        {
            delta += _rangeEdits[i].Replacement.Length - _rangeEdits[i].Span.Length;
        }

        foreach (byte[] payload in _emptyReplacements.Values)
        {
            delta += payload.Length;
        }

        foreach (List<byte[]> list in _insertions.Values)
        {
            for (int i = 0; i < list.Count; i++)
            {
                delta += list[i].Length;
            }
        }

        long estimate = Document.RawBuffer.Length + delta;
        return estimate <= 0 ? 0 : (int)Math.Min(estimate, int.MaxValue);
    }

    private byte[] ValidateAndEncodeFragment(string rawXmlFragment, XmlTriviaElement parent)
    {
        if (string.IsNullOrWhiteSpace(rawXmlFragment))
        {
            throw new FormatException("Inserted XML fragment cannot be null, empty, or whitespace.");
        }

        int parentDepth = GetElementDepth(parent);
        int remainingDepth = Document.Options.MaxDepth - parentDepth;

        byte[] fragmentBytes = XmlTriviaTextCodec.EncodeStrictUtf8(rawXmlFragment);
        XmlTriviaScanner.ValidateFragment(fragmentBytes, Document.Options, requireElement: true, remainingDepth);
        return fragmentBytes;
    }

    private static int GetElementDepth(XmlTriviaElement element)
    {
        int depth = 0;
        XmlTriviaElement? current = element;
        while (current is not null)
        {
            depth++;
            current = current.Parent;
        }

        return depth;
    }

    private void EnsureOwned(XmlTriviaNode node)
    {
        if (!ReferenceEquals(node.OwnerDocument, Document))
        {
            throw new ArgumentException("The supplied node does not belong to this patcher's document.", nameof(node));
        }
    }

    private void AddInsertion(int offset, byte[] payload)
    {
        EnsureNotStrictlyInsideRange(offset, "insertion");
        if (!_insertions.TryGetValue(offset, out List<byte[]>? list))
        {
            list = new List<byte[]>(1);
            _insertions[offset] = list;
            _insertionOffsets.Add(offset);
        }

        list.Add(payload);
        _editCount++;
    }

    private void AddReplacement(XmlTriviaSpan span, byte[] replacement)
    {
        if (span.IsEmpty)
        {
            if (_emptyReplacements.ContainsKey(span.Start))
            {
                throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"Edit at {span} conflicts with an existing replacement at byte offset {span.Start}."));
            }

            EnsureNotStrictlyInsideRange(span.Start, "replacement");
            _emptyReplacementOffsets.Add(span.Start);
            _emptyReplacements[span.Start] = replacement;
            _editCount++;
            return;
        }

        int index = BinarySearchRangeStart(span.Start);
        if (index >= 0)
        {
            throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"Edit at {span} conflicts with an existing edit at {_rangeEdits[index].Span}."));
        }

        int insertAt = ~index;
        if (insertAt > 0 && _rangeEdits[insertAt - 1].Span.End > span.Start)
        {
            throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"Edit at {span} conflicts with an existing edit at {_rangeEdits[insertAt - 1].Span}."));
        }

        if (insertAt < _rangeEdits.Count && _rangeEdits[insertAt].Span.Start < span.End)
        {
            throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"Edit at {span} conflicts with an existing edit at {_rangeEdits[insertAt].Span}."));
        }

        if (HasAnyOffsetStrictlyBetween(_emptyReplacementOffsets, span.Start, span.End))
        {
            throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"Edit at {span} conflicts with an existing empty-span replacement."));
        }

        if (HasAnyOffsetStrictlyBetween(_insertionOffsets, span.Start, span.End))
        {
            throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"Edit at {span} conflicts with an existing insertion."));
        }

        _rangeEdits.Insert(insertAt, new RangeEdit(span, replacement));
        _editCount++;
    }

    private void EnsureNotStrictlyInsideRange(int offset, string editKind)
    {
        int index = BinarySearchRangeStart(offset);
        if (index >= 0)
        {
            return; // At exact start boundary, not strictly inside.
        }

        int insertAt = ~index;
        if (insertAt > 0 && _rangeEdits[insertAt - 1].Span.End > offset)
        {
            throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"The {editKind} at byte offset {offset} conflicts with an existing edit at {_rangeEdits[insertAt - 1].Span}."));
        }
    }

    private int BinarySearchRangeStart(int start)
    {
        int lo = 0;
        int hi = _rangeEdits.Count - 1;
        while (lo <= hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            int cmp = _rangeEdits[mid].Span.Start.CompareTo(start);
            if (cmp == 0)
            {
                return mid;
            }

            if (cmp < 0)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }

        return ~lo;
    }

    private static bool HasAnyOffsetStrictlyBetween(SortedSet<int> offsets, int start, int end)
    {
        if (offsets.Count == 0 || end - start <= 1)
        {
            return false;
        }

        foreach (int _ in offsets.GetViewBetween(start + 1, end - 1))
        {
            return true;
        }

        return false;
    }

    private readonly record struct RangeEdit(XmlTriviaSpan Span, byte[] Replacement);
}
