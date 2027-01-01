using System.Buffers;
using System.Globalization;
using System.Runtime.CompilerServices;
using CoreXml.Internal;

namespace CoreXml.Trivia;

/// <summary>
/// Single-pass lossless UTF-8 validator and lexical span scanner backed directly by <see cref="Utf8XmlReader"/>.
/// Proves well-formedness, UTF-8 validity, DTD absence, and security quotas while populating compact struct arrays.
/// </summary>
internal static class XmlTriviaScanner
{
    private const string XmlNamespaceUri = "http://www.w3.org/XML/1998/namespace";
    private const string XmlnsNamespaceUri = "http://www.w3.org/2000/xmlns/";
    private static ReadOnlySpan<byte> Utf8Bom => [0xEF, 0xBB, 0xBF];

    internal static void ValidateFragment(ReadOnlySpan<byte> utf8, XmlTriviaOptions options, bool requireElement, int remainingDepth)
    {
        if (utf8.Length > options.MaxInputBytes)
        {
            throw new XmlProcessingException(
                string.Create(CultureInfo.InvariantCulture, $"Fragment length {utf8.Length} exceeds MaxInputBytes limit of {options.MaxInputBytes}."),
                XmlProcessingFailureKind.MaxSizeExceeded);
        }

        if (remainingDepth <= 0)
        {
            throw new XmlProcessingException(
                string.Create(CultureInfo.InvariantCulture, $"Inserting fragment would exceed MaxDepth limit of {options.MaxDepth}."),
                XmlProcessingFailureKind.MaxDepthExceeded);
        }

        XmlTriviaOptions scopedOptions = options with { MaxDepth = remainingDepth };
        var state = new Utf8XmlReaderState(scopedOptions.ToReaderOptions(fragmentMode: true));
        var reader = new Utf8XmlReader(utf8, isFinalBlock: true, state);
        bool sawElement = false;
        while (reader.Read())
        {
            if (reader.TokenType == XmlTokenType.StartElement)
            {
                sawElement = true;
            }
        }

        if (requireElement && !sawElement)
        {
            throw new FormatException("Inserted XML fragment must contain at least one element.");
        }
    }

    internal static void ValidateAttributeName(ReadOnlySpan<byte> utf8Name, XmlTriviaOptions options)
    {
        if (utf8Name.IsEmpty)
        {
            throw new FormatException("Attribute name cannot be empty.");
        }

        if (utf8Name.Length > options.MaxNameLength)
        {
            throw new XmlProcessingException(
                string.Create(CultureInfo.InvariantCulture, $"Attribute name length {utf8Name.Length} exceeds MaxNameLength limit of {options.MaxNameLength}."),
                XmlProcessingFailureKind.MaxNameLengthExceeded);
        }

        Xml10Edition effectiveEdition = options.XmlVersion == XmlVersion.Xml11 ? Xml10Edition.Fifth : options.XmlEdition;
        int colon = utf8Name.IndexOf((byte)':');
        if (colon < 0)
        {
            if (!XmlName.IsValidNCName(utf8Name, effectiveEdition))
            {
                throw new FormatException("Invalid XML attribute name.");
            }
        }
        else
        {
            ReadOnlySpan<byte> prefix = utf8Name[..colon];
            ReadOnlySpan<byte> local = utf8Name[(colon + 1)..];
            if (prefix.IsEmpty || local.IsEmpty ||
                !XmlName.IsValidNCName(prefix, effectiveEdition) ||
                !XmlName.IsValidNCName(local, effectiveEdition))
            {
                throw new FormatException("Invalid XML attribute QName.");
            }
        }
    }

    internal static void ValidateNamespaceDeclaration(string name, string value, XmlTriviaOptions options)
    {
        if (string.Equals(name, "xmlns", StringComparison.Ordinal))
        {
            if (string.Equals(value, XmlNamespaceUri, StringComparison.Ordinal) ||
                string.Equals(value, XmlnsNamespaceUri, StringComparison.Ordinal))
            {
                throw new FormatException("Cannot bind the default namespace to a reserved XML namespace URI.");
            }

            return;
        }

        if (!name.StartsWith("xmlns:", StringComparison.Ordinal))
        {
            return;
        }

        ReadOnlySpan<char> prefix = name.AsSpan(6);
        if (prefix is "xmlns")
        {
            throw new FormatException("The prefix 'xmlns' cannot be declared.");
        }

        if (string.Equals(value, XmlnsNamespaceUri, StringComparison.Ordinal))
        {
            throw new FormatException("No prefix may be bound to the reserved 'http://www.w3.org/2000/xmlns/' namespace.");
        }

        if (prefix is "xml")
        {
            if (!string.Equals(value, XmlNamespaceUri, StringComparison.Ordinal))
            {
                throw new FormatException("The prefix 'xml' may only be bound to 'http://www.w3.org/XML/1998/namespace'.");
            }

            return;
        }

        if (string.Equals(value, XmlNamespaceUri, StringComparison.Ordinal))
        {
            throw new FormatException("Only the prefix 'xml' may be bound to 'http://www.w3.org/XML/1998/namespace'.");
        }

        if (value.Length == 0 && options.XmlVersion != XmlVersion.Xml11)
        {
            throw new FormatException("Prefix unbinding (xmlns:prefix=\"\") is not permitted in XML 1.0.");
        }
    }

    internal static ScanResult ValidateAndScan(ReadOnlySpan<byte> utf8, XmlTriviaOptions options, bool allowBom = true)
    {
        if (utf8.Length > options.MaxInputBytes)
        {
            throw new XmlProcessingException(
                string.Create(CultureInfo.InvariantCulture, $"Input length {utf8.Length} exceeds MaxInputBytes limit of {options.MaxInputBytes}."),
                XmlProcessingFailureKind.MaxSizeExceeded);
        }

        bool hasBom = utf8.StartsWith(Utf8Bom);
        if (hasBom && !allowBom)
        {
            throw new FormatException("Leading U+FEFF (BOM) is not permitted in a string XML input.");
        }
        XmlTriviaSpan bomSpan = hasBom ? new XmlTriviaSpan(0, 3) : XmlTriviaSpan.Empty;
        bool xml11 = options.XmlVersion == XmlVersion.Xml11;

        int nodeCap;
        int elemCap;
        int attrCap;
        int childCap;
        int stackInitCap;
        if (utf8.Length <= 4096)
        {
            nodeCap = 32;
            elemCap = 16;
            attrCap = 16;
            childCap = 32;
            stackInitCap = 16;
        }
        else
        {
            nodeCap = Math.Min(Math.Max(utf8.Length / 16, 64), 1_048_576);
            elemCap = Math.Min(Math.Max(utf8.Length / 32, 32), 524_288);
            attrCap = Math.Min(Math.Max(utf8.Length / 24, 32), 524_288);
            childCap = nodeCap;
            stackInitCap = Math.Min(Math.Max(utf8.Length / 32, 64), 65_536);
        }

        PooledList<NodeRecord> nodes = default;
        PooledList<ElementRecord> elements = default;
        PooledList<AttributeRecord> attrs = default;
        PooledList<int> childIndices = default;
        PooledList<int> childStack = default;
        PooledList<int> prolog = default;
        PooledList<int> epilog = default;
        PooledList<PiRecord> pis = default;

        DeclarationRecord? declaration = null;
        Dictionary<int, RareElementTrivia>? rareElements = null;
        Dictionary<int, (int AttrCount, int ChildCount)>? overflowCounts = null;

        bool seenRoot = false;
        int rootElementIndex = -1;
        int stackDepth = 0;

        int maxDepth = options.MaxDepth;
        ElementFrame[]? rentedStack = null;
        StackBuffer64<ElementFrame> stackStorage = default;
        Span<ElementFrame> stack = stackStorage.AsSpan();

        try
        {
            nodes = new PooledList<NodeRecord>(nodeCap);
            elements = new PooledList<ElementRecord>(elemCap);
            attrs = new PooledList<AttributeRecord>(attrCap);
            childIndices = new PooledList<int>(childCap);
            childStack = new PooledList<int>(stackInitCap);
            prolog = new PooledList<int>(4);
            epilog = new PooledList<int>(4);
            pis = new PooledList<PiRecord>(0);

            var state = new Utf8XmlReaderState(options.ToReaderOptions(fragmentMode: false));
            var reader = new Utf8XmlReader(utf8, isFinalBlock: true, state);

            while (reader.Read())
            {
                XmlTokenType token = reader.TokenType;
                if (token != XmlTokenType.Attribute
                    && stackDepth > 0
                    && stack[stackDepth - 1].OpenTagPending
                    && !(token == XmlTokenType.EndElement && reader.IsEmptyElement))
                {
                    FinalizePendingOpenTag(ref stack[stackDepth - 1], (int)reader.TokenStartIndex);
                }

                switch (token)
                {
                    case XmlTokenType.StartElement:
                    {
                        int openStart = (int)reader.TokenStartIndex;
                        int consumedEnd = (int)reader.BytesConsumed;
                        int nameLen = reader.NameSpan.Length;
                        int elemIdx = elements.Count;
                        int nodeIdx = nodes.Count;

                        nodes.Add(new NodeRecord(openStart, 0, XmlTriviaNodeKind.Element, elemIdx));
                        elements.Add(default);

                        if (stackDepth > 0)
                        {
                            childStack.Add(nodeIdx);
                        }
                        else
                        {
                            seenRoot = true;
                            rootElementIndex = elemIdx;
                        }

                        bool openTagPending = (consumedEnd - openStart) == 1 + nameLen;
                        if (stackDepth >= stack.Length)
                        {
                            int nextCap = Math.Min(maxDepth, checked(stack.Length * 2));
                            ElementFrame[] grown = ArrayPool<ElementFrame>.Shared.Rent(nextCap);
                            stack[..stackDepth].CopyTo(grown);
                            if (rentedStack is not null)
                                ArrayPool<ElementFrame>.Shared.Return(rentedStack, clearArray: true);
                            rentedStack = grown;
                            stack = rentedStack;
                        }

                        stack[stackDepth++] = new ElementFrame
                        {
                            ElementIndex = elemIdx,
                            NodeIndex = nodeIdx,
                            OpenStart = openStart,
                            OpenTagLength = openTagPending ? 0 : consumedEnd - openStart,
                            NameLength = nameLen,
                            AttrStart = attrs.Count,
                            AttrCount = 0,
                            ChildStackStart = childStack.Count,
                            PrevCursor = openStart + 1 + nameLen,
                            ClosingTriviaStart = openStart + 1 + nameLen,
                            ClosingTriviaLen = 0,
                            OpenTagPending = openTagPending,
                        };
                        break;
                    }

                    case XmlTokenType.Attribute:
                    {
                        ref ElementFrame top = ref stack[stackDepth - 1];
                        int attrNameStart = (int)reader.TokenStartIndex;
                        int attrEnd = (int)reader.BytesConsumed;
                        int attrNameLen = reader.NameSpan.Length;
                        int rawValLen = reader.ValueSpan.Length;
                        int rawValStart = attrEnd - 1 - rawValLen;
                        byte quoteByte = utf8[attrEnd - 1];

                        attrs.Add(new AttributeRecord(top.PrevCursor, attrNameStart, attrNameLen, quoteByte, rawValStart, rawValLen));
                        top.AttrCount++;
                        top.PrevCursor = attrEnd;
                        break;
                    }

                    case XmlTokenType.EndElement:
                    {
                        ref ElementFrame top = ref stack[stackDepth - 1];
                        bool isSelfClosing = reader.IsEmptyElement;
                        int fullEnd;
                        int flags = top.NameLength;
                        bool hasRare = false;
                        int rareCloseTagStart = 0;
                        int rareCloseNameLen = 0;

                        if (isSelfClosing)
                        {
                            flags |= ElementRecord.FlagSelfClosing;
                            if (top.OpenTagPending)
                            {
                                int openTagEnd = (int)reader.BytesConsumed;
                                top.OpenTagLength = openTagEnd - top.OpenStart;
                                top.ClosingTriviaStart = top.PrevCursor;
                                top.ClosingTriviaLen = (openTagEnd - 2) - top.PrevCursor;
                                top.OpenTagPending = false;
                            }

                            fullEnd = top.OpenStart + top.OpenTagLength;
                        }
                        else
                        {
                            int closeStart = (int)reader.TokenStartIndex;
                            int closeEnd = (int)reader.BytesConsumed;
                            int closeNameLen = reader.NameSpan.Length;
                            fullEnd = closeEnd;

                            if (closeEnd - closeStart != top.NameLength + 3 || closeNameLen != top.NameLength)
                            {
                                hasRare = true;
                                rareCloseTagStart = closeStart;
                                rareCloseNameLen = closeNameLen;
                            }
                        }

                        if (top.ClosingTriviaLen == 1)
                        {
                            flags |= ElementRecord.FlagSingleSpaceClose;
                        }
                        else if (top.ClosingTriviaLen > 1)
                        {
                            hasRare = true;
                            if (!isSelfClosing && rareCloseTagStart == 0)
                            {
                                rareCloseTagStart = (int)reader.TokenStartIndex;
                                rareCloseNameLen = reader.NameSpan.Length;
                            }
                        }

                        if (hasRare)
                        {
                            flags |= ElementRecord.FlagHasRareTrivia;
                            (rareElements ??= [])[top.ElementIndex] = new RareElementTrivia(
                                top.ClosingTriviaStart,
                                rareCloseTagStart,
                                rareCloseNameLen);
                        }

                        int childCount = childStack.Count - top.ChildStackStart;
                        int childStart = 0;
                        if (childCount > 0)
                        {
                            childStart = childIndices.Count;
                            childIndices.AddRange(childStack.AsSpan(top.ChildStackStart, childCount));
                            childStack.Count = top.ChildStackStart;
                        }

                        if (top.AttrCount >= ElementRecord.CountOverflowSentinel || childCount >= ElementRecord.CountOverflowSentinel)
                        {
                            (overflowCounts ??= [])[top.ElementIndex] = (top.AttrCount, childCount);
                        }

                        nodes[top.NodeIndex].Length = fullEnd - top.OpenStart;
                        elements[top.ElementIndex] = new ElementRecord
                        {
                            NodeIndex = top.NodeIndex,
                            ParentElement = stackDepth > 1 ? stack[stackDepth - 2].ElementIndex : -1,
                            NameLengthAndFlags = flags,
                            OpenTagLength = top.OpenTagLength,
                            AttrStart = top.AttrStart,
                            ChildStart = childStart,
                            PackedCounts = ElementRecord.PackCounts(top.AttrCount, childCount),
                        };
                        stackDepth--;
                        break;
                    }

                    case XmlTokenType.Text:
                    {
                        int start = (int)reader.TokenStartIndex;
                        int len = (int)reader.BytesConsumed - start;
                        XmlTriviaNodeKind kind = IsAllWhitespace(utf8.Slice(start, len), xml11)
                            ? XmlTriviaNodeKind.Whitespace
                            : XmlTriviaNodeKind.Text;
                        int nodeIdx = nodes.Count;
                        nodes.Add(new NodeRecord(start, len, kind, 0));
                        childStack.Add(nodeIdx);
                        break;
                    }

                    case XmlTokenType.Whitespace:
                    {
                        int start = (int)reader.TokenStartIndex;
                        int len = (int)reader.BytesConsumed - start;
                        int nodeIdx = nodes.Count;
                        nodes.Add(new NodeRecord(start, len, XmlTriviaNodeKind.Whitespace, 0));
                        if (!seenRoot)
                        {
                            prolog.Add(nodeIdx);
                        }
                        else
                        {
                            epilog.Add(nodeIdx);
                        }

                        break;
                    }

                    case XmlTokenType.Comment:
                    {
                        int start = (int)reader.TokenStartIndex;
                        int len = (int)reader.BytesConsumed - start;
                        int nodeIdx = nodes.Count;
                        nodes.Add(new NodeRecord(start, len, XmlTriviaNodeKind.Comment, 0));
                        AddNode(nodeIdx, stackDepth, seenRoot, ref childStack, ref prolog, ref epilog);
                        break;
                    }

                    case XmlTokenType.CData:
                    {
                        int start = (int)reader.TokenStartIndex;
                        int len = (int)reader.BytesConsumed - start;
                        int nodeIdx = nodes.Count;
                        nodes.Add(new NodeRecord(start, len, XmlTriviaNodeKind.CData, 0));
                        childStack.Add(nodeIdx);
                        break;
                    }

                    case XmlTokenType.ProcessingInstruction:
                    {
                        int start = (int)reader.TokenStartIndex;
                        int end = (int)reader.BytesConsumed;
                        int targetLen = reader.NameSpan.Length;
                        int dataLen = reader.ValueSpan.Length;
                        int dataStart = dataLen == 0 ? end - 2 : end - 2 - dataLen;
                        int piIdx = pis.Count;
                        pis.Add(new PiRecord(targetLen, dataStart, dataLen));
                        int nodeIdx = nodes.Count;
                        nodes.Add(new NodeRecord(start, end - start, XmlTriviaNodeKind.ProcessingInstruction, piIdx));
                        AddNode(nodeIdx, stackDepth, seenRoot, ref childStack, ref prolog, ref epilog);
                        break;
                    }

                    case XmlTokenType.XmlDeclaration:
                    {
                        int start = (int)reader.TokenStartIndex;
                        int end = (int)reader.BytesConsumed;
                        DeclarationRecord decl = ScanDeclaration(utf8, start, end);
                        if (!xml11 && decl.VersionSpan.Slice(utf8).SequenceEqual("1.1"u8))
                        {
                            throw new NotSupportedException("XML 1.1 declaration requires XmlVersion.Xml11.");
                        }
                        declaration = decl;
                        int nodeIdx = nodes.Count;
                        nodes.Add(new NodeRecord(start, end - start, XmlTriviaNodeKind.Declaration, 0));
                        prolog.Add(nodeIdx);
                        break;
                    }
                }
            }

            if (rootElementIndex < 0 || stackDepth != 0)
            {
                throw new FormatException("Document is missing a root element or has unclosed elements.");
            }

            return new ScanResult(
                hasBom,
                bomSpan,
                declaration,
                nodes.ToArray(),
                elements.ToArray(),
                attrs.ToArray(),
                childIndices.ToArray(),
                prolog.ToArray(),
                epilog.ToArray(),
                pis.ToArray(),
                rareElements,
                overflowCounts,
                rootElementIndex);
        }
        finally
        {
            if (rentedStack is not null)
            {
                ArrayPool<ElementFrame>.Shared.Return(rentedStack, clearArray: true);
            }

            nodes.Dispose();
            elements.Dispose();
            attrs.Dispose();
            childIndices.Dispose();
            childStack.Dispose();
            prolog.Dispose();
            epilog.Dispose();
            pis.Dispose();
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void FinalizePendingOpenTag(ref ElementFrame frame, int openTagEnd)
    {
        frame.OpenTagLength = openTagEnd - frame.OpenStart;
        frame.ClosingTriviaStart = frame.PrevCursor;
        frame.ClosingTriviaLen = (openTagEnd - 1) - frame.PrevCursor;
        frame.OpenTagPending = false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AddNode(
        int nodeIdx,
        int stackDepth,
        bool seenRoot,
        ref PooledList<int> childStack,
        ref PooledList<int> prolog,
        ref PooledList<int> epilog)
    {
        if (stackDepth > 0)
        {
            childStack.Add(nodeIdx);
        }
        else if (!seenRoot)
        {
            prolog.Add(nodeIdx);
        }
        else
        {
            epilog.Add(nodeIdx);
        }
    }

    private static DeclarationRecord ScanDeclaration(ReadOnlySpan<byte> bytes, int start, int end)
    {
        int contentEnd = end - 2; // before '?>'
        int cursor = SkipWhitespace(bytes, start + 5, xml11: false);
        ReadDeclPseudoAttribute(bytes, ref cursor, "version"u8, out XmlTriviaSpan versionSpan, out char versionQuote);

        XmlTriviaSpan encodingSpan = XmlTriviaSpan.Empty;
        char? encodingQuote = null;
        XmlTriviaSpan standaloneSpan = XmlTriviaSpan.Empty;
        char? standaloneQuote = null;

        cursor = SkipWhitespace(bytes, cursor, xml11: false);
        if (cursor < contentEnd && bytes[cursor] == (byte)'e')
        {
            ReadDeclPseudoAttribute(bytes, ref cursor, "encoding"u8, out encodingSpan, out char eq);
            encodingQuote = eq;
            cursor = SkipWhitespace(bytes, cursor, xml11: false);
        }

        if (cursor < contentEnd && bytes[cursor] == (byte)'s')
        {
            ReadDeclPseudoAttribute(bytes, ref cursor, "standalone"u8, out standaloneSpan, out char sq);
            standaloneQuote = sq;
        }

        return new DeclarationRecord(
            new XmlTriviaSpan(start, end - start),
            versionSpan,
            versionQuote,
            encodingSpan,
            encodingQuote,
            standaloneSpan,
            standaloneQuote);
    }

    private static void ReadDeclPseudoAttribute(
        ReadOnlySpan<byte> bytes,
        ref int pos,
        ReadOnlySpan<byte> expectedName,
        out XmlTriviaSpan valueSpan,
        out char quoteChar)
    {
        if (!bytes[pos..].StartsWith(expectedName))
        {
            throw new FormatException("Malformed XML declaration pseudo-attribute.");
        }

        pos += expectedName.Length;
        pos = SkipWhitespace(bytes, pos, xml11: false);
        if (pos >= bytes.Length || bytes[pos] != (byte)'=')
        {
            throw new FormatException("Expected '=' in XML declaration pseudo-attribute.");
        }

        pos++;
        pos = SkipWhitespace(bytes, pos, xml11: false);
        byte q = bytes[pos];
        if (q is not ((byte)'"' or (byte)'\''))
        {
            throw new FormatException("Expected quote in XML declaration pseudo-attribute.");
        }

        quoteChar = (char)q;
        int valStart = pos + 1;
        int relClose = bytes[valStart..].IndexOf(q);
        if (relClose < 0)
        {
            throw new FormatException("Unterminated XML declaration pseudo-attribute value.");
        }

        valueSpan = new XmlTriviaSpan(valStart, relClose);
        pos = valStart + relClose + 1;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int SkipWhitespace(ReadOnlySpan<byte> bytes, int pos, bool xml11)
    {
        while (pos < bytes.Length)
        {
            int rel = bytes[pos..].IndexOfAnyExcept(XmlWhitespace.Utf8SearchValues);
            if (rel < 0)
            {
                return bytes.Length;
            }

            pos += rel;
            if (xml11 && IsXml11LineEndAt(bytes, pos, out int len))
            {
                pos += len;
                continue;
            }

            break;
        }

        return pos;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsAllWhitespace(ReadOnlySpan<byte> span, bool xml11) =>
        !xml11
            ? span.IndexOfAnyExcept(XmlWhitespace.Utf8SearchValues) < 0
            : SkipWhitespace(span, 0, xml11: true) == span.Length;

    private static bool IsXml11LineEndAt(ReadOnlySpan<byte> bytes, int pos, out int byteLen)
    {
        byte b = bytes[pos];
        if (b == 0xC2 && pos + 1 < bytes.Length && bytes[pos + 1] == 0x85)
        {
            byteLen = 2;
            return true;
        }

        if (b == 0xE2 && pos + 2 < bytes.Length && bytes[pos + 1] == 0x80 && bytes[pos + 2] == 0xA8)
        {
            byteLen = 3;
            return true;
        }

        byteLen = 0;
        return false;
    }

    private struct ElementFrame
    {
        public int ElementIndex;
        public int NodeIndex;
        public int OpenStart;
        public int OpenTagLength;
        public int NameLength;
        public int AttrStart;
        public int AttrCount;
        public int ChildStackStart;
        public int PrevCursor;
        public int ClosingTriviaStart;
        public int ClosingTriviaLen;
        public bool OpenTagPending;
    }

    internal readonly record struct ScanResult(
        bool HasUtf8Bom,
        XmlTriviaSpan BomSpan,
        DeclarationRecord? Declaration,
        NodeRecord[] Nodes,
        ElementRecord[] Elements,
        AttributeRecord[] Attributes,
        int[] ChildIndices,
        int[] PrologIndices,
        int[] EpilogIndices,
        PiRecord[] Pis,
        Dictionary<int, RareElementTrivia>? RareElements,
        Dictionary<int, (int AttrCount, int ChildCount)>? OverflowCounts,
        int RootElementIndex);
}
