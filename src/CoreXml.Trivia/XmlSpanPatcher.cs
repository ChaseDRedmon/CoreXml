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
    private readonly List<RangeEdit> _rangeEdits = [];
    private readonly SortedSet<int> _emptyReplacementOffsets = [];
    private readonly Dictionary<int, ArenaSlice> _emptyReplacements = [];
    private readonly SortedSet<int> _insertionOffsets = [];
    private readonly Dictionary<int, InsertionChain> _insertions = [];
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
        int insertAt = ValidateReplacementSpan(span);
        int arenaStart = _arena.Length;
        try
        {
            XmlTriviaTextCodec.WriteEscapedAttributeValueUtf8(value, attribute.QuoteChar, Document.Options.XmlVersion, ref _arena, out int written);
            CommitReplacement(span, insertAt, new ArenaSlice(arenaStart, written));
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
        int insertAt = ValidateReplacementSpan(span);
        CommitReplacement(span, insertAt, default);

        int parentIndex = attribute.ParentElementIndex;
        if (parentIndex >= 0)
        {
            _removedAttributeCounts ??= [];
            ref int count = ref CollectionsMarshal.GetValueRefOrAddDefault(_removedAttributeCounts, parentIndex, out _);
            count++;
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
            int insertAt = ValidateReplacementSpan(slashCloseSpan);
            int arenaStart = _arena.Length;
            try
            {
                _arena.WriteByte((byte)'>');
                XmlTriviaTextCodec.WriteEscapedElementTextUtf8(text, Document.Options.XmlVersion, ref _arena, out _);
                _arena.WriteBytes("</"u8);
                _arena.WriteBytes(element.NameSpan.Slice(Document.SourceUtf8.Span));
                _arena.WriteByte((byte)'>');
                CommitReplacement(slashCloseSpan, insertAt, new ArenaSlice(arenaStart, _arena.Length - arenaStart));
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
            int insertAt = ValidateReplacementSpan(contentSpan);
            int arenaStart = _arena.Length;
            try
            {
                XmlTriviaTextCodec.WriteEscapedElementTextUtf8(text, Document.Options.XmlVersion, ref _arena, out int written);
                CommitReplacement(contentSpan, insertAt, new ArenaSlice(arenaStart, written));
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
        int insertAt = ValidateReplacementSpan(span);
        ArenaSlice slice = ValidateAndWriteStructuredFragment(writeReplacement, element.ParentElementIndex);
        CommitReplacement(span, insertAt, slice);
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
        int insertAt = ValidateReplacementSpan(span);
        CommitReplacement(span, insertAt, default);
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

        if (_editCount == 0)
        {
            WriteBytes(ref destination, source);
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
                WriteBytes(ref destination, source.AsSpan(cursor, nextOffset - cursor));
                cursor = nextOffset;
            }

            // Insertions at nextOffset always precede any replacement starting at nextOffset.
            if (hasIns && insEnum.Current == nextOffset)
            {
                InsertionChain chain = _insertions[nextOffset];
                List<InsertionNode> nodes = _insertionNodes!;
                int idx = chain.HeadIndex;
                while (idx >= 0)
                {
                    InsertionNode node = nodes[idx];
                    if (node.Slice.Length > 0)
                    {
                        WriteBytes(ref destination, _arena.Slice(node.Slice.Offset, node.Slice.Length));
                    }

                    idx = node.NextIndex;
                }

                hasIns = insEnum.MoveNext();
            }

            if (hasEmpty && emptyEnum.Current == nextOffset)
            {
                ArenaSlice payload = _emptyReplacements[nextOffset];
                if (payload.Length > 0)
                {
                    WriteBytes(ref destination, _arena.Slice(payload.Offset, payload.Length));
                }

                hasEmpty = emptyEnum.MoveNext();
            }

            if (rangeIdx < _rangeEdits.Count && _rangeEdits[rangeIdx].Span.Start == nextOffset)
            {
                RangeEdit edit = _rangeEdits[rangeIdx++];
                if (edit.Replacement.Length > 0)
                {
                    WriteBytes(ref destination, _arena.Slice(edit.Replacement.Offset, edit.Replacement.Length));
                }

                cursor = edit.Span.End;
            }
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

        ref InsertionChain chain = ref CollectionsMarshal.GetValueRefOrAddDefault(_insertions, offset, out bool exists);
        if (!exists)
        {
            chain = new InsertionChain(nodeIndex, nodeIndex);
            _insertionOffsets.Add(offset);
        }
        else
        {
            InsertionNode tail = nodes[chain.TailIndex];
            nodes[chain.TailIndex] = tail with { NextIndex = nodeIndex };
            chain = new InsertionChain(chain.HeadIndex, nodeIndex);
        }

        _totalDelta += slice.Length;
        _editCount++;
    }

    private int ValidateReplacementSpan(XmlTriviaSpan span)
    {
        if (span.IsEmpty)
        {
            EnsureNotStrictlyInsideRange(span.Start, "replacement");
            return -1;
        }

        int index = BinarySearchRangeStart(span.Start);
        if (index >= 0)
        {
            throw new InvalidOperationException($"Edit at {span} conflicts with an existing edit at {_rangeEdits[index].Span}.");
        }

        int insertAt = ~index;
        if (insertAt > 0 && _rangeEdits[insertAt - 1].Span.End > span.Start)
        {
            throw new InvalidOperationException($"Edit at {span} conflicts with an existing edit at {_rangeEdits[insertAt - 1].Span}.");
        }

        if (insertAt < _rangeEdits.Count && _rangeEdits[insertAt].Span.Start < span.End)
        {
            throw new InvalidOperationException($"Edit at {span} conflicts with an existing edit at {_rangeEdits[insertAt].Span}.");
        }

        if (HasAnyOffsetStrictlyBetween(_emptyReplacementOffsets, span.Start, span.End))
        {
            throw new InvalidOperationException($"Edit at {span} conflicts with an existing empty-span replacement.");
        }

        if (HasAnyOffsetStrictlyBetween(_insertionOffsets, span.Start, span.End))
        {
            throw new InvalidOperationException($"Edit at {span} conflicts with an existing insertion.");
        }

        return insertAt;
    }

    private void CommitReplacement(XmlTriviaSpan span, int insertAt, ArenaSlice replacement)
    {
        if (span.IsEmpty)
        {
            ref ArenaSlice slot = ref CollectionsMarshal.GetValueRefOrAddDefault(_emptyReplacements, span.Start, out bool exists);
            if (exists)
            {
                throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"Edit at {span} conflicts with an existing replacement at byte offset {span.Start}."));
            }

            slot = replacement;
            _emptyReplacementOffsets.Add(span.Start);
            _totalDelta += replacement.Length;
            _editCount++;
            return;
        }

        _rangeEdits.Insert(insertAt, new RangeEdit(span, replacement));
        _totalDelta += replacement.Length - span.Length;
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

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct ArenaSlice(int Offset, int Length);
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct RangeEdit(XmlTriviaSpan Span, ArenaSlice Replacement);
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct InsertionNode(ArenaSlice Slice, int NextIndex);
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct InsertionChain(int HeadIndex, int TailIndex);
}
