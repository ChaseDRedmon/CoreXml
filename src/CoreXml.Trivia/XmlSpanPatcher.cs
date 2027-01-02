using System.Buffers;
using System.Globalization;
using System.Runtime.InteropServices;
using CoreXml.Internal;

namespace CoreXml.Trivia;

/// <summary>
/// Collects non-overlapping span edits against an immutable <see cref="XmlTriviaDocument"/> and emits
/// a minimal-diff UTF-8 output where every untouched byte range is copied verbatim.
/// </summary>
public sealed class XmlSpanPatcher
{
    private const byte FlagHasRange = 1;
    private const byte FlagHasEmpty = 2;
    private const byte FlagHasInsertions = 4;

    private EditTree _edits;
    private List<InsertionNode>? _insertionNodes;
    private HashSet<(int ElementIndex, string Name)>? _addedAttributes;
    private Dictionary<int, int>? _addedAttributeCounts;
    private Dictionary<int, int>? _removedAttributeCounts;
    private PatchArena _arena;
    private long _totalDelta;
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

        if (attribute.NameSpan.Slice(Document.RawBuffer).StartsWith("xmlns"u8))
        {
            XmlTriviaScanner.ValidateNamespaceDeclaration(attribute.Name, value, Document.Options);
        }

        XmlTriviaSpan span = attribute.RawValueSpan;
        ValidateReplacementSpan(span);
        int arenaStart = _arena.Length;
        try
        {
            XmlTriviaTextCodec.WriteEscapedAttributeValueUtf8(value, attribute.QuoteChar, Document.Options.XmlVersion, ref _arena, out int written);
            CommitReplacement(span, new ArenaSlice(arenaStart, written));
        }
        catch
        {
            _arena.Rollback(arenaStart);
            throw;
        }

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

        int insertOffset = element.OpenTagClosingTriviaSpan.Start;
        EnsureNotStrictlyInsideRange(insertOffset, "insertion");

        int elemIndex = element.ElementIndex;
        if (_addedAttributes is not null && _addedAttributes.Contains((elemIndex, name)))
        {
            throw new InvalidOperationException($"Attribute '{name}' has already been added to element '{element.Name}'.");
        }

        int added = _addedAttributeCounts is not null && _addedAttributeCounts.TryGetValue(elemIndex, out int a) ? a : 0;
        int removed = _removedAttributeCounts is not null && _removedAttributeCounts.TryGetValue(elemIndex, out int r) ? r : 0;
        int effectiveCount = Document.GetElementAttrCount(elemIndex) - removed + added;
        if (effectiveCount >= Document.Options.MaxAttributes)
        {
            throw new XmlProcessingException(
                string.Create(CultureInfo.InvariantCulture, $"Adding attribute '{name}' to element '{element.Name}' exceeds MaxAttributes limit of {Document.Options.MaxAttributes}."),
                XmlProcessingFailureKind.MaxAttributesExceeded);
        }

        int arenaStart = _arena.Length;
        try
        {
            _arena.WriteByte((byte)' ');
            int nameLen = _arena.WriteUtf8(name.AsSpan());
            XmlTriviaScanner.ValidateAttributeName(_arena.Slice(arenaStart + 1, nameLen), Document.Options);
            XmlTriviaScanner.ValidateNamespaceDeclaration(name, value, Document.Options);
            _arena.WriteBytes("=\""u8);
            XmlTriviaTextCodec.WriteEscapedAttributeValueUtf8(value, '"', Document.Options.XmlVersion, ref _arena, out _);
            _arena.WriteByte((byte)'"');

            int sliceLen = _arena.Length - arenaStart;
            CommitInsertion(insertOffset, new ArenaSlice(arenaStart, sliceLen));

            _addedAttributes ??= [];
            _addedAttributes.Add((elemIndex, name));
            _addedAttributeCounts ??= [];
            _addedAttributeCounts[elemIndex] = added + 1;
        }
        catch
        {
            _arena.Rollback(arenaStart);
            throw;
        }

        return this;
    }

    /// <summary>
    /// Removes an existing attribute including its leading trivia, name, equals trivia, and quoted value.
    /// </summary>
    public XmlSpanPatcher RemoveAttribute(XmlTriviaAttribute attribute)
    {
        ArgumentNullException.ThrowIfNull(attribute);
        EnsureOwned(attribute);

        XmlTriviaSpan span = attribute.FullSpan;
        ValidateReplacementSpan(span);
        CommitReplacement(span, default);

        int parentIndex = attribute.ParentElementIndex;
        if (parentIndex >= 0)
        {
            _removedAttributeCounts ??= [];
            _removedAttributeCounts[parentIndex] = _removedAttributeCounts.TryGetValue(parentIndex, out int removed)
                ? removed + 1
                : 1;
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

        if (element.IsSelfClosing)
        {
            var slashCloseSpan = new XmlTriviaSpan(element.OpenTagSpan.End - 2, 2);
            ValidateReplacementSpan(slashCloseSpan);
            int arenaStart = _arena.Length;
            try
            {
                _arena.WriteByte((byte)'>');
                XmlTriviaTextCodec.WriteEscapedElementTextUtf8(text, Document.Options.XmlVersion, ref _arena, out _);
                _arena.WriteBytes("</"u8);
                _arena.WriteBytes(element.NameSpan.Slice(Document.SourceUtf8.Span));
                _arena.WriteByte((byte)'>');
                CommitReplacement(slashCloseSpan, new ArenaSlice(arenaStart, _arena.Length - arenaStart));
            }
            catch
            {
                _arena.Rollback(arenaStart);
                throw;
            }
        }
        else
        {
            XmlTriviaSpan contentSpan = element.ContentSpan;
            ValidateReplacementSpan(contentSpan);
            int arenaStart = _arena.Length;
            try
            {
                XmlTriviaTextCodec.WriteEscapedElementTextUtf8(text, Document.Options.XmlVersion, ref _arena, out int written);
                CommitReplacement(contentSpan, new ArenaSlice(arenaStart, written));
            }
            catch
            {
                _arena.Rollback(arenaStart);
                throw;
            }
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
        if (anchor.ParentElementIndex < 0)
        {
            throw new InvalidOperationException("Cannot insert a sibling element after the document root element.");
        }

        int insertOffset = anchor.FullSpan.End;
        EnsureNotStrictlyInsideRange(insertOffset, "insertion");
        ArenaSlice slice = ValidateAndWriteFragment(rawXmlFragment, anchor.ParentElementIndex);
        CommitInsertion(insertOffset, slice);
        return this;
    }

    /// <summary>
    /// Inserts a structured, auto-escaped XML element fragment written via <see cref="Utf8XmlWriter"/>
    /// immediately after <paramref name="anchor"/>.
    /// The writer runs in <c>FragmentMode</c>, <c>NamespaceMode</c>, and <c>LexicalMode</c> with in-scope
    /// namespaces inherited from <paramref name="anchor"/>'s parent element, and the emitted UTF-8 bytes
    /// are validated with <see cref="Utf8XmlReader"/> (<c>FragmentMode = true</c>, DTD prohibited) against
    /// the remaining <see cref="XmlTriviaOptions.MaxDepth"/> budget.
    /// </summary>
    public XmlSpanPatcher InsertElementAfter(XmlTriviaElement anchor, Action<Utf8XmlWriter> writeFragment)
    {
        ArgumentNullException.ThrowIfNull(anchor);
        ArgumentNullException.ThrowIfNull(writeFragment);
        EnsureOwned(anchor);
        if (anchor.ParentElementIndex < 0)
        {
            throw new InvalidOperationException("Cannot insert a sibling element after the document root element.");
        }

        int insertOffset = anchor.FullSpan.End;
        EnsureNotStrictlyInsideRange(insertOffset, "insertion");
        ArenaSlice slice = ValidateAndWriteStructuredFragment(writeFragment, anchor.ParentElementIndex);
        CommitInsertion(insertOffset, slice);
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
        if (anchor.ParentElementIndex < 0)
        {
            throw new InvalidOperationException("Cannot insert a sibling element before the document root element.");
        }

        int insertOffset = anchor.FullSpan.Start;
        EnsureNotStrictlyInsideRange(insertOffset, "insertion");
        ArenaSlice slice = ValidateAndWriteFragment(rawXmlFragment, anchor.ParentElementIndex);
        CommitInsertion(insertOffset, slice);
        return this;
    }

    /// <summary>
    /// Inserts a structured, auto-escaped XML element fragment written via <see cref="Utf8XmlWriter"/>
    /// immediately before <paramref name="anchor"/>.
    /// The writer runs in <c>FragmentMode</c>, <c>NamespaceMode</c>, and <c>LexicalMode</c> with in-scope
    /// namespaces inherited from <paramref name="anchor"/>'s parent element, and the emitted UTF-8 bytes
    /// are validated with <see cref="Utf8XmlReader"/> (<c>FragmentMode = true</c>, DTD prohibited) against
    /// the remaining <see cref="XmlTriviaOptions.MaxDepth"/> budget.
    /// </summary>
    public XmlSpanPatcher InsertElementBefore(XmlTriviaElement anchor, Action<Utf8XmlWriter> writeFragment)
    {
        ArgumentNullException.ThrowIfNull(anchor);
        ArgumentNullException.ThrowIfNull(writeFragment);
        EnsureOwned(anchor);
        if (anchor.ParentElementIndex < 0)
        {
            throw new InvalidOperationException("Cannot insert a sibling element before the document root element.");
        }

        int insertOffset = anchor.FullSpan.Start;
        EnsureNotStrictlyInsideRange(insertOffset, "insertion");
        ArenaSlice slice = ValidateAndWriteStructuredFragment(writeFragment, anchor.ParentElementIndex);
        CommitInsertion(insertOffset, slice);
        return this;
    }

    /// <summary>
    /// Atomically replaces a non-root element with a structured, auto-escaped XML element fragment written via
    /// <see cref="Utf8XmlWriter"/>. If validation or <paramref name="writeReplacement"/> fails, no edits are committed.
    /// </summary>
    public XmlSpanPatcher ReplaceElement(XmlTriviaElement element, Action<Utf8XmlWriter> writeReplacement)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(writeReplacement);
        EnsureOwned(element);
        if (element.ParentElementIndex < 0)
        {
            throw new InvalidOperationException("Cannot replace the document root element.");
        }

        XmlTriviaSpan span = element.FullSpan;
        ValidateReplacementSpan(span);
        ArenaSlice slice = ValidateAndWriteStructuredFragment(writeReplacement, element.ParentElementIndex);
        CommitReplacement(span, slice);
        return this;
    }

    /// <summary>Removes a non-root element from the document.</summary>
    public XmlSpanPatcher RemoveElement(XmlTriviaElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        EnsureOwned(element);
        if (element.ParentElementIndex < 0)
        {
            throw new InvalidOperationException("Cannot remove the document root element.");
        }

        XmlTriviaSpan span = element.FullSpan;
        ValidateReplacementSpan(span);
        CommitReplacement(span, default);
        return this;
    }

    /// <summary>
    /// Writes the patched UTF-8 XML document to <paramref name="destination"/>, copying all untouched source
    /// byte ranges verbatim and applying only the queued span edits.
    /// </summary>
    public void SaveMinimalDiff(IBufferWriter<byte> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        SaveMinimalDiffCore(ref destination);
    }

    private void SaveMinimalDiffCore<TWriter>(ref TWriter destination) where TWriter : IBufferWriter<byte>
    {
        byte[] source = Document.RawBuffer;

        if (_editCount == 0 || _edits.IsEmpty)
        {
            WriteBytes(ref destination, source);
            return;
        }

        StackBuffer64<int> stackStorage = default;
        Span<int> stack = stackStorage.AsSpan();
        int sp = 0;
        int cur = _edits.RootIndex;
        int cursor = 0;
        List<InsertionNode>? nodes = _insertionNodes;

        while (cur >= 0 || sp > 0)
        {
            while (cur >= 0)
            {
                stack[sp++] = cur;
                cur = _edits.GetNode(cur).Left;
            }

            cur = stack[--sp];
            ref readonly Node node = ref _edits.GetNode(cur);
            int offset = node.Offset;

            if (offset > cursor)
            {
                WriteBytes(ref destination, source.AsSpan(cursor, offset - cursor));
                cursor = offset;
            }

            byte flags = node.Flags;
            // Insertions at offset always precede empty replacement, which precedes range replacement.
            if ((flags & FlagHasInsertions) != 0)
            {
                int idx = node.Insertions.HeadIndex;
                while (idx >= 0)
                {
                    InsertionNode ins = nodes![idx];
                    if (ins.Slice.Length > 0)
                    {
                        WriteBytes(ref destination, _arena.Slice(ins.Slice.Offset, ins.Slice.Length));
                    }

                    idx = ins.NextIndex;
                }
            }

            if ((flags & FlagHasEmpty) != 0 && node.EmptyReplacement.Length > 0)
            {
                WriteBytes(ref destination, _arena.Slice(node.EmptyReplacement.Offset, node.EmptyReplacement.Length));
            }

            if ((flags & FlagHasRange) != 0)
            {
                if (node.RangeReplacement.Length > 0)
                {
                    WriteBytes(ref destination, _arena.Slice(node.RangeReplacement.Offset, node.RangeReplacement.Length));
                }

                cursor = node.RangeEnd;
            }

            cur = node.Right;
        }

        if (cursor < source.Length)
        {
            WriteBytes(ref destination, source.AsSpan(cursor));
        }
    }

    private static void WriteBytes<TWriter>(ref TWriter destination, ReadOnlySpan<byte> data) where TWriter : IBufferWriter<byte>
    {
        if (data.IsEmpty)
        {
            return;
        }

        Span<byte> span = destination.GetSpan(data.Length);
        data.CopyTo(span);
        destination.Advance(data.Length);
    }

    /// <summary>Returns the patched document as a UTF-8 byte array.</summary>
    public byte[] ToUtf8Bytes()
    {
        if (_editCount == 0)
        {
            return [.. Document.RawBuffer];
        }

        int exactLength = GetExactOutputLength();
        var result = new byte[exactLength];
        var writer = new FixedByteArrayWriter(result);
        SaveMinimalDiffCore(ref writer);
        if (writer.WrittenCount != exactLength)
        {
            throw new InvalidOperationException(string.Create(
                CultureInfo.InvariantCulture,
                $"Patched output length mismatch: wrote {writer.WrittenCount} bytes, expected {exactLength}."));
        }

        return result;
    }

    /// <summary>Returns the patched document decoded as a UTF-16 string (excluding any leading UTF-8 BOM).</summary>
    public string ToXmlString()
    {
        if (_editCount == 0)
        {
            return Document.ToXmlString();
        }

        int exactLength = GetExactOutputLength();
        using var writer = new XmlPooledBufferWriter(exactLength, zeroBuffersOnDispose: true);
        XmlPooledBufferWriter w = writer;
        SaveMinimalDiffCore(ref w);
        ReadOnlySpan<byte> written = w.WrittenSpan;
        if (written.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
        {
            written = written[3..];
        }

        return XmlTriviaTextCodec.DecodeStrictUtf8(written);
    }

    private int GetExactOutputLength()
    {
        long total = Document.RawBuffer.Length + _totalDelta;
        return total <= 0 ? 0 : checked((int)total);
    }

    private ArenaSlice ValidateAndWriteFragment(string rawXmlFragment, int parentElementIndex)
    {
        if (string.IsNullOrWhiteSpace(rawXmlFragment))
        {
            throw new FormatException("Inserted XML fragment cannot be null, empty, or whitespace.");
        }

        int parentDepth = Document.GetElementDepth(parentElementIndex);
        int remainingDepth = Document.Options.MaxDepth - parentDepth;

        int arenaStart = _arena.Length;
        try
        {
            int written = _arena.WriteUtf8(rawXmlFragment.AsSpan());
            XmlTriviaScanner.ValidateFragment(_arena.Slice(arenaStart, written), Document.Options, requireElement: true, remainingDepth);
            return new ArenaSlice(arenaStart, written);
        }
        catch
        {
            _arena.Rollback(arenaStart);
            throw;
        }
    }

    private ArenaSlice ValidateAndWriteStructuredFragment(Action<Utf8XmlWriter> writeFragment, int parentElementIndex)
    {
        int parentDepth = Document.GetElementDepth(parentElementIndex);
        int remainingDepth = Document.Options.MaxDepth - parentDepth;
        if (remainingDepth <= 0)
        {
            throw new XmlProcessingException(
                string.Create(CultureInfo.InvariantCulture, $"Inserting fragment would exceed MaxDepth limit of {Document.Options.MaxDepth}."),
                XmlProcessingFailureKind.MaxDepthExceeded);
        }

        using var buffer = new XmlPooledBufferWriter(256, zeroBuffersOnDispose: true);
        var writerOptions = new XmlWriterOptions
        {
            XmlEdition = Document.Options.XmlEdition,
            XmlVersion = Document.Options.XmlVersion,
            MaxDepth = Document.Options.MaxDepth,
            MaxNameLength = Document.Options.MaxNameLength,
            MaxAttributes = Document.Options.MaxAttributes,
            MaxDocumentBytes = Document.Options.MaxInputBytes,
            NamespaceMode = true,
            LexicalMode = true,
            FragmentMode = true,
        };

        using (var writer = new Utf8XmlWriter(buffer, writerOptions))
        {
            RegisterInheritedNamespaces(writer, parentElementIndex, parentDepth);
            writeFragment(writer);
            writer.Complete();
        }

        ReadOnlySpan<byte> written = buffer.WrittenSpan;
        if (written.IsEmpty)
        {
            throw new FormatException("Inserted XML fragment must contain at least one element.");
        }

        XmlTriviaScanner.ValidateFragment(written, Document.Options, requireElement: true, remainingDepth);

        int arenaStart = _arena.Length;
        try
        {
            int copied = _arena.WriteBytes(written);
            return new ArenaSlice(arenaStart, copied);
        }
        catch
        {
            _arena.Rollback(arenaStart);
            throw;
        }
    }

    private void RegisterInheritedNamespaces(Utf8XmlWriter writer, int parentElementIndex, int parentDepth)
    {
        if (parentElementIndex < 0)
        {
            return;
        }

        int[]? rented = null;
        StackBuffer64<int> chainStorage = default;
        Span<int> chain = parentDepth <= 64
            ? chainStorage.AsSpan()
            : (rented = ArrayPool<int>.Shared.Rent(parentDepth));
        try
        {
            int count = 0;
            int current = parentElementIndex;
            while (current >= 0)
            {
                chain[count++] = current;
                current = Document.Elements[current].ParentElement;
            }

            ReadOnlySpan<byte> source = Document.RawBuffer;
            AttributeRecord[] attrs = Document.Attributes;
            XmlVersion xmlVersion = Document.Options.XmlVersion;

            for (int i = count - 1; i >= 0; i--)
            {
                int elemIdx = chain[i];
                int attrCount = Document.GetElementAttrCount(elemIdx);
                if (attrCount == 0)
                {
                    continue;
                }

                int attrStart = Document.Elements[elemIdx].AttrStart;
                for (int a = 0; a < attrCount; a++)
                {
                    ref readonly AttributeRecord attr = ref attrs[attrStart + a];
                    ReadOnlySpan<byte> nameUtf8 = attr.NameSpan.Slice(source);
                    if (nameUtf8.SequenceEqual("xmlns"u8))
                    {
                        string uri = XmlTriviaTextCodec.DecodeAttributeValue(attr.RawValueSpan.Slice(source), xmlVersion);
                        writer.AddInheritedNamespace(string.Empty, uri);
                    }
                    else if (nameUtf8.StartsWith("xmlns:"u8))
                    {
                        ReadOnlySpan<byte> prefixUtf8 = nameUtf8[6..];
                        if (prefixUtf8.SequenceEqual("xml"u8))
                        {
                            continue;
                        }

                        string prefix = XmlTriviaTextCodec.DecodeStrictUtf8(prefixUtf8);
                        string uri = XmlTriviaTextCodec.DecodeAttributeValue(attr.RawValueSpan.Slice(source), xmlVersion);
                        writer.AddInheritedNamespace(prefix, uri);
                    }
                }
            }
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<int>.Shared.Return(rented, clearArray: true);
            }
        }
    }

    private void EnsureOwned(XmlTriviaNode node)
    {
        if (!ReferenceEquals(node.OwnerDocument, Document))
        {
            throw new ArgumentException("The supplied node does not belong to this patcher's document.", nameof(node));
        }
    }

    private void CommitInsertion(int offset, ArenaSlice slice)
    {
        List<InsertionNode> nodes = _insertionNodes ??= [];
        int nodeIndex = nodes.Count;
        nodes.Add(new InsertionNode(slice, NextIndex: -1));

        _edits.AddInsertion(offset, nodeIndex, nodes);
        _totalDelta += slice.Length;
        _editCount++;
    }

    private void ValidateReplacementSpan(XmlTriviaSpan span)
    {
        _edits.FindNeighbors(span.Start, out int prevIdx, out int exactIdx, out int nextIdx);
        if (span.IsEmpty)
        {
            if (exactIdx >= 0)
            {
                if ((_edits.GetNode(exactIdx).Flags & FlagHasEmpty) != 0)
                {
                    throw new InvalidOperationException(string.Create(
                        CultureInfo.InvariantCulture,
                        $"Edit at {span} conflicts with an existing replacement at byte offset {span.Start}."));
                }
            }
            else if (prevIdx >= 0)
            {
                ref readonly Node prev = ref _edits.GetNode(prevIdx);
                if ((prev.Flags & FlagHasRange) != 0 && prev.RangeEnd > span.Start)
                {
                    var existing = new XmlTriviaSpan(prev.Offset, prev.RangeEnd - prev.Offset);
                    throw new InvalidOperationException(string.Create(
                        CultureInfo.InvariantCulture,
                        $"The replacement at byte offset {span.Start} conflicts with an existing edit at {existing}."));
                }
            }

            return;
        }

        if (exactIdx >= 0)
        {
            ref readonly Node exact = ref _edits.GetNode(exactIdx);
            if ((exact.Flags & FlagHasRange) != 0)
            {
                var existing = new XmlTriviaSpan(exact.Offset, exact.RangeEnd - exact.Offset);
                throw new InvalidOperationException($"Edit at {span} conflicts with an existing edit at {existing}.");
            }
        }
        else if (prevIdx >= 0)
        {
            ref readonly Node prev = ref _edits.GetNode(prevIdx);
            if ((prev.Flags & FlagHasRange) != 0 && prev.RangeEnd > span.Start)
            {
                var existing = new XmlTriviaSpan(prev.Offset, prev.RangeEnd - prev.Offset);
                throw new InvalidOperationException($"Edit at {span} conflicts with an existing edit at {existing}.");
            }
        }

        if (nextIdx >= 0)
        {
            ref readonly Node next = ref _edits.GetNode(nextIdx);
            if (next.Offset < span.End)
            {
                if ((next.Flags & FlagHasRange) != 0)
                {
                    var existing = new XmlTriviaSpan(next.Offset, next.RangeEnd - next.Offset);
                    throw new InvalidOperationException($"Edit at {span} conflicts with an existing edit at {existing}.");
                }

                if ((next.Flags & FlagHasEmpty) != 0)
                {
                    throw new InvalidOperationException($"Edit at {span} conflicts with an existing empty-span replacement.");
                }

                throw new InvalidOperationException($"Edit at {span} conflicts with an existing insertion.");
            }
        }
    }

    private void CommitReplacement(XmlTriviaSpan span, ArenaSlice replacement)
    {
        if (span.IsEmpty)
        {
            _edits.SetEmptyReplacement(span.Start, replacement);
            _totalDelta += replacement.Length;
        }
        else
        {
            _edits.SetRangeReplacement(span.Start, span.End, replacement);
            _totalDelta += replacement.Length - span.Length;
        }

        _editCount++;
    }

    private void EnsureNotStrictlyInsideRange(int offset, string editKind)
    {
        _edits.FindFloor(offset, out int prevIdx, out int exactIdx);
        if (exactIdx >= 0)
        {
            return; // At exact boundary, not strictly inside.
        }

        if (prevIdx >= 0)
        {
            ref readonly Node prev = ref _edits.GetNode(prevIdx);
            if ((prev.Flags & FlagHasRange) != 0 && prev.RangeEnd > offset)
            {
                var existing = new XmlTriviaSpan(prev.Offset, prev.RangeEnd - prev.Offset);
                throw new InvalidOperationException(string.Create(
                    CultureInfo.InvariantCulture,
                    $"The {editKind} at byte offset {offset} conflicts with an existing edit at {existing}."));
            }
        }
    }

    [StructLayout(LayoutKind.Auto)]
    private struct EditTree
    {
        private Node[]? _nodes;
        private int _rootPlusOne; // 0 represents an empty tree (_root == -1).
        private int _count;

        public readonly bool IsEmpty => _rootPlusOne == 0;
        public readonly int RootIndex => _rootPlusOne - 1;
        public readonly ref readonly Node GetNode(int idx) => ref _nodes![idx];

        public readonly void FindNeighbors(int offset, out int prevIdx, out int exactIdx, out int nextIdx)
        {
            prevIdx = -1;
            exactIdx = -1;
            nextIdx = -1;

            int cur = _rootPlusOne - 1;
            if (cur < 0)
            {
                return;
            }

            Node[] nodes = _nodes!;
            while (cur >= 0)
            {
                int curOffset = nodes[cur].Offset;
                if (offset == curOffset)
                {
                    exactIdx = cur;
                    // Strict successor when an exact match exists is the leftmost node of cur.Right,
                    // NOT the ancestor nextIdx recorded during descent.
                    int right = nodes[cur].Right;
                    if (right >= 0)
                    {
                        while (nodes[right].Left >= 0)
                        {
                            right = nodes[right].Left;
                        }

                        nextIdx = right;
                    }

                    return;
                }

                if (offset < curOffset)
                {
                    nextIdx = cur;
                    cur = nodes[cur].Left;
                }
                else
                {
                    prevIdx = cur;
                    cur = nodes[cur].Right;
                }
            }
        }

        public readonly void FindFloor(int offset, out int prevIdx, out int exactIdx)
        {
            prevIdx = -1;
            exactIdx = -1;

            int cur = _rootPlusOne - 1;
            if (cur < 0)
            {
                return;
            }

            Node[] nodes = _nodes!;
            while (cur >= 0)
            {
                int curOffset = nodes[cur].Offset;
                if (offset == curOffset)
                {
                    exactIdx = cur;
                    return;
                }

                if (offset < curOffset)
                {
                    cur = nodes[cur].Left;
                }
                else
                {
                    prevIdx = cur;
                    cur = nodes[cur].Right;
                }
            }
        }

        public void SetEmptyReplacement(int offset, ArenaSlice replacement)
        {
            int idx = GetOrInsert(offset);
            ref Node node = ref _nodes![idx];
            node.EmptyReplacement = replacement;
            node.Flags |= FlagHasEmpty;
        }

        public void SetRangeReplacement(int start, int end, ArenaSlice replacement)
        {
            int idx = GetOrInsert(start);
            ref Node node = ref _nodes![idx];
            node.RangeEnd = end;
            node.RangeReplacement = replacement;
            node.Flags |= FlagHasRange;
        }

        public void AddInsertion(int offset, int nodeIndex, List<InsertionNode> nodes)
        {
            int idx = GetOrInsert(offset);
            ref Node node = ref _nodes![idx];
            if ((node.Flags & FlagHasInsertions) == 0)
            {
                node.Insertions = new InsertionChain(nodeIndex, nodeIndex);
                node.Flags |= FlagHasInsertions;
            }
            else
            {
                InsertionNode tail = nodes[node.Insertions.TailIndex];
                nodes[node.Insertions.TailIndex] = tail with { NextIndex = nodeIndex };
                node.Insertions = new InsertionChain(node.Insertions.HeadIndex, nodeIndex);
            }
        }

        private int GetOrInsert(int offset)
        {
            int root = _rootPlusOne - 1;
            if (root < 0)
            {
                int first = AllocateNode(offset);
                _rootPlusOne = first + 1;
                return first;
            }

            Node[] nodes = _nodes!;
            StackBuffer64<int> pathStorage = default;
            Span<int> path = pathStorage.AsSpan();
            int depth = 0;

            int cur = root;
            while (cur >= 0)
            {
                int curOffset = nodes[cur].Offset;
                if (offset == curOffset)
                {
                    return cur;
                }

                path[depth++] = cur;
                cur = offset < curOffset ? nodes[cur].Left : nodes[cur].Right;
            }

            int newIdx = AllocateNode(offset);
            nodes = _nodes!;

            int parent = path[depth - 1];
            if (offset < nodes[parent].Offset)
            {
                nodes[parent].Left = newIdx;
            }
            else
            {
                nodes[parent].Right = newIdx;
            }

            for (int i = depth - 1; i >= 0; i--)
            {
                int nodeIdx = path[i];
                int lh = GetHeight(nodes[nodeIdx].Left);
                int rh = GetHeight(nodes[nodeIdx].Right);
                byte newHeight = (byte)((lh > rh ? lh : rh) + 1);
                if (newHeight == nodes[nodeIdx].Height)
                {
                    break;
                }

                nodes[nodeIdx].Height = newHeight;
                int balance = lh - rh;
                int rotated = nodeIdx;

                if (balance > 1)
                {
                    int leftChild = nodes[nodeIdx].Left;
                    if (offset > nodes[leftChild].Offset)
                    {
                        nodes[nodeIdx].Left = RotateLeft(leftChild);
                    }

                    rotated = RotateRight(nodeIdx);
                }
                else if (balance < -1)
                {
                    int rightChild = nodes[nodeIdx].Right;
                    if (offset < nodes[rightChild].Offset)
                    {
                        nodes[nodeIdx].Right = RotateRight(rightChild);
                    }

                    rotated = RotateLeft(nodeIdx);
                }

                if (rotated != nodeIdx)
                {
                    if (i == 0)
                    {
                        _rootPlusOne = rotated + 1;
                    }
                    else
                    {
                        int ancestor = path[i - 1];
                        if (nodes[ancestor].Left == nodeIdx)
                        {
                            nodes[ancestor].Left = rotated;
                        }
                        else
                        {
                            nodes[ancestor].Right = rotated;
                        }
                    }

                    break;
                }
            }

            return newIdx;
        }

        private int AllocateNode(int offset)
        {
            if (_nodes is null)
            {
                _nodes = new Node[8];
            }
            else if (_count == _nodes.Length)
            {
                Array.Resize(ref _nodes, _nodes.Length * 2);
            }

            int idx = _count++;
            _nodes[idx] = new Node
            {
                Offset = offset,
                Left = -1,
                Right = -1,
                Height = 1,
            };
            return idx;
        }

        private readonly int GetHeight(int idx) => idx < 0 ? 0 : _nodes![idx].Height;

        private readonly void UpdateHeight(int idx)
        {
            Node[] nodes = _nodes!;
            int lh = GetHeight(nodes[idx].Left);
            int rh = GetHeight(nodes[idx].Right);
            nodes[idx].Height = (byte)((lh > rh ? lh : rh) + 1);
        }

        private readonly int RotateRight(int y)
        {
            Node[] nodes = _nodes!;
            int x = nodes[y].Left;
            int t2 = nodes[x].Right;
            nodes[x].Right = y;
            nodes[y].Left = t2;
            UpdateHeight(y);
            UpdateHeight(x);
            return x;
        }

        private readonly int RotateLeft(int x)
        {
            Node[] nodes = _nodes!;
            int y = nodes[x].Right;
            int t2 = nodes[y].Left;
            nodes[y].Left = x;
            nodes[x].Right = t2;
            UpdateHeight(x);
            UpdateHeight(y);
            return y;
        }
    }

    [StructLayout(LayoutKind.Auto)]
    private struct Node
    {
        public int Offset;
        public int RangeEnd;
        public ArenaSlice RangeReplacement;
        public ArenaSlice EmptyReplacement;
        public InsertionChain Insertions;
        public int Left;
        public int Right;
        public byte Height;
        public byte Flags;
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct ArenaSlice(int Offset, int Length);
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct InsertionNode(ArenaSlice Slice, int NextIndex);
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct InsertionChain(int HeadIndex, int TailIndex);
}
