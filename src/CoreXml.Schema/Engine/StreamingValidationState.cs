using System.Buffers;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using CoreXml.Internal;
using CoreXml.Schema.Datatypes;
using CoreXml.Schema.Model;

namespace CoreXml.Schema.Engine;

/// <summary>
/// Pushdown streaming XSD 1.0 instance validation state machine fed token-by-token from <see cref="Utf8XmlReader"/>.
/// Holds zero <see langword="ref struct"/> references so async <see cref="System.IO.Stream"/> and
/// <see cref="System.IO.Pipelines.PipeReader"/> loops can suspend across chunk boundaries cleanly.
/// </summary>
internal sealed class StreamingValidationState : IDisposable
{
    private const int StackCharThreshold = 256;

    private sealed class ElementFrame
    {
        internal XsdQName Name { get; set; }
        internal int SiblingIndex { get; set; }
        internal CompiledElementDecl? Decl { get; set; }
        internal CompiledType? EffectiveType { get; set; }
        internal ContentModelValidator? ContentValidator { get; set; }
        internal ContentModelValidator? ReusableValidator { get; set; }
        internal bool SkipSubtree { get; set; }
        internal bool IsNilled { get; set; }
        internal StringBuilder? TextBuffer { get; set; }
        internal Dictionary<XsdQName, int>? ChildCounts { get; set; }
        internal long StartOffset { get; set; }
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly struct StagedAttribute(int prefixOffset, int prefixLength, int localOffset, int localLength, int valueOffset, int valueLength, long byteOffset)
    {
        internal readonly int PrefixOffset = prefixOffset;
        internal readonly int PrefixLength = prefixLength;
        internal readonly int LocalOffset = localOffset;
        internal readonly int LocalLength = localLength;
        internal readonly int ValueOffset = valueOffset;
        internal readonly int ValueLength = valueLength;
        internal readonly long ByteOffset = byteOffset;
    }

    private static ReadOnlySpan<byte> XsiNamespaceUtf8 => "http://www.w3.org/2001/XMLSchema-instance"u8;

    private readonly CompiledSchemaIndex _schema;
    private readonly XmlSchemaValidationOptions _options;
    private readonly Utf8XmlNamespaceResolver _namespaces = new();
    private readonly IdentityConstraintTracker _identity;
    private readonly List<ElementFrame> _stack = [with(16)];
    private readonly List<ElementFrame> _framePool = [with(16)];
    private readonly List<StagedAttribute> _pendingAttrs = [with(8)];
    private readonly HashSet<XsdQName> _seenDeclaredAttrs = [];
    private readonly List<XmlSchemaValidationDiagnostic> _diagnostics = [];
    private readonly Utf8LineTracker _lineTracker = new();
    private readonly Func<string> _buildPathDelegate;
    private readonly Action<XmlSchemaErrorCode, string, string, string, long> _emitIdentityEndDelegate;

    private byte[]? _elemNameBuf;
    private int _pendingElemPrefixLen;
    private int _pendingElemLocalLen;
    private byte[]? _attrArena;
    private int _attrArenaUsed;
    private byte[]? _leafTextUtf8;
    private int _leafTextUtf8Len;
    private int _leafTextCharCount;

    private string? _cachedNsString;
    private byte[]? _cachedNsUtf8;
    private int _cachedNsUtf8Len;

    private bool _inStartTag;
    private bool _pendingParentSkip;
    private long _pendingElemOffset;
    private bool _rootSeen;
    private bool _truncated;
    private long _currentTokenOffset;
    private long _chunkBaseOffset;
    private bool _hasByteSource;
    private int _identityEndLine;
    private int _identityEndCol;

    internal StreamingValidationState(CompiledSchemaIndex schema, XmlSchemaValidationOptions options)
    {
        _schema = schema;
        _options = options;
        _identity = new IdentityConstraintTracker(options.MaxIdentityKeyCount);
        _buildPathDelegate = BuildCurrentPath;
        _emitIdentityEndDelegate = EmitPendingIdentityDiagnostic;
    }

    internal bool ShouldStopEarly => _truncated;

    internal void MarkHasByteSource() => _hasByteSource = true;

    internal void AdvanceChunkLineInfo(ReadOnlySpan<byte> chunk)
    {
        if (_options.CollectLineInfo)
            _lineTracker.AdvanceChunk(chunk);
        _chunkBaseOffset += chunk.Length;
    }

    internal void ConsumeToken(ref Utf8XmlReader reader, ReadOnlySpan<byte> currentChunk, long baseOffset)
    {
        if (_truncated)
            return;

        _currentTokenOffset = baseOffset + reader.BytesConsumed;
        XmlTokenType token = reader.TokenType;

        if (_inStartTag && token != XmlTokenType.Attribute)
            CommitStartTag(currentChunk);

        if (_truncated)
            return;

        switch (token)
        {
            case XmlTokenType.XmlDeclaration:
                if (_options.ReaderOptions.Version != XmlVersion.Xml11 && IsXml11Declaration(ref reader))
                    RecordFatalSyntaxOrLimitError(XmlSchemaErrorCode.XmlSyntaxError, "XML 1.1 declaration requires XmlVersion.Xml11.", _currentTokenOffset, "xml-version", currentChunk);
                break;

            case XmlTokenType.StartElement:
                BeginStartTag(ref reader, _currentTokenOffset, currentChunk);
                break;

            case XmlTokenType.Attribute:
                BufferAttribute(ref reader, _currentTokenOffset, currentChunk);
                break;

            case XmlTokenType.EndElement:
                EndElement(currentChunk);
                break;

            case XmlTokenType.Text:
            case XmlTokenType.CData:
                OnTextOrCData(ref reader, currentChunk);
                break;

            case XmlTokenType.Whitespace:
                OnWhitespace(ref reader, currentChunk);
                break;
        }
    }

    private static bool IsXml11Declaration(ref Utf8XmlReader reader)
    {
        if (!reader.HasValueSequence)
            return IsXml11DeclarationData(reader.ValueSpan);

        var seqReader = new SequenceReader<byte>(reader.ValueSequence);
        if (!seqReader.IsNext("version"u8, advancePast: true))
            return false;
        while (seqReader.TryPeek(out byte b) && b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            seqReader.Advance(1);
        if (!seqReader.TryRead(out byte eq) || eq != (byte)'=')
            return false;
        while (seqReader.TryPeek(out byte b) && b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            seqReader.Advance(1);
        if (!seqReader.TryRead(out byte q) || q is not ((byte)'"' or (byte)'\''))
            return false;
        return seqReader.TryRead(out byte v0) && v0 == (byte)'1' &&
               seqReader.TryRead(out byte v1) && v1 == (byte)'.' &&
               seqReader.TryRead(out byte v2) && v2 == (byte)'1' &&
               seqReader.TryRead(out byte v3) && v3 == q;
    }

    private static bool IsXml11DeclarationData(ReadOnlySpan<byte> data)
    {
        if (!data.StartsWith("version"u8))
            return false;
        int i = 7;
        while (i < data.Length && data[i] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            i++;
        if (i >= data.Length || data[i] != (byte)'=')
            return false;
        i++;
        while (i < data.Length && data[i] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            i++;
        if (i + 4 >= data.Length)
            return false;
        byte q = data[i];
        if (q is not ((byte)'"' or (byte)'\''))
            return false;
        return data[i + 1] == (byte)'1' && data[i + 2] == (byte)'.' && data[i + 3] == (byte)'1' && data[i + 4] == q;
    }

    internal void RecordFatalSyntaxOrLimitError(XmlSchemaErrorCode code, string message, long byteOffset, string rule, ReadOnlySpan<byte> currentChunk)
    {
        EmitDiagnostic(XmlSchemaSeverity.Error, code, message, BuildCurrentPath(), byteOffset, rule, currentChunk);
        _truncated = true;
    }

    internal XmlSchemaValidationResult Complete()
    {
        if (!_truncated)
        {
            if (_inStartTag)
                CommitStartTag([]);
            if (_options.ValidateIdConstraints)
            {
                _identity.VerifyEndOfDocument((code, msg, rule, path, off) =>
                    EmitDiagnostic(XmlSchemaSeverity.Error, code, msg, path, off, rule, []));
            }
        }

        if (_diagnostics.Count == 0 && !_truncated)
            return XmlSchemaValidationResult.Valid;
        return new XmlSchemaValidationResult(_diagnostics, _truncated);
    }

    public void Dispose()
    {
        byte[]? elemNameBuf = _elemNameBuf;
        _elemNameBuf = null;
        byte[]? attrArena = _attrArena;
        _attrArena = null;
        byte[]? leafTextUtf8 = _leafTextUtf8;
        _leafTextUtf8 = null;
        byte[]? cachedNsUtf8 = _cachedNsUtf8;
        _cachedNsUtf8 = null;

        try { _namespaces.Dispose(); }
        finally
        {
            try { if (elemNameBuf is not null) ZeroingArrayPool.Return(elemNameBuf); }
            finally
            {
                try { if (attrArena is not null) ZeroingArrayPool.Return(attrArena); }
                finally
                {
                    try { if (leafTextUtf8 is not null) ZeroingArrayPool.Return(leafTextUtf8); }
                    finally
                    {
                        if (cachedNsUtf8 is not null) ZeroingArrayPool.Return(cachedNsUtf8);
                    }
                }
            }
        }
    }

    private void BeginStartTag(ref Utf8XmlReader reader, long offset, ReadOnlySpan<byte> currentChunk)
    {
        if (_stack.Count >= _options.MaxDepth)
        {
            EmitDiagnostic(
                XmlSchemaSeverity.Error,
                XmlSchemaErrorCode.LimitExceeded,
                string.Create(CultureInfo.InvariantCulture, $"XML element nesting depth exceeded MaxDepth ({_options.MaxDepth})."),
                BuildCurrentPath(),
                offset,
                "stx-limit-max-depth",
                currentChunk);
            _truncated = true;
            return;
        }

        // Preserve any buffered text on parent if an unexpected child element begins inside a simple-typed element.
        if (_leafTextUtf8Len > 0 && _stack.Count > 0)
        {
            ElementFrame parent = _stack[^1];
            parent.TextBuffer ??= new StringBuilder(Math.Min(_leafTextCharCount, 256));
            AppendUtf8ToBuilder(parent.TextBuffer, _leafTextUtf8.AsSpan(0, _leafTextUtf8Len));
            _leafTextUtf8Len = 0;
            _leafTextCharCount = 0;
        }

        _namespaces.PushScope();
        _inStartTag = true;
        _pendingElemOffset = offset;
        _pendingAttrs.Clear();
        _attrArenaUsed = 0;
        _pendingParentSkip = _stack.Count > 0 && _stack[^1].SkipSubtree;

        int prefixLen = reader.PrefixByteLength;
        int localLen = reader.LocalNameByteLength;
        if (_pendingParentSkip && prefixLen == 0)
        {
            _pendingElemPrefixLen = 0;
            _pendingElemLocalLen = 0;
            return;
        }

        int total = prefixLen + localLen;
        EnsureByteCapacity(ref _elemNameBuf, total, preserveBytes: 0, minRent: 128);
        if (prefixLen > 0 && (!reader.TryCopyPrefixTo(_elemNameBuf.AsSpan(0, prefixLen), out int pw) || pw != prefixLen))
            throw new InvalidOperationException("Failed to copy element prefix.");
        if (localLen > 0 && (!reader.TryCopyLocalNameTo(_elemNameBuf.AsSpan(prefixLen, localLen), out int lw) || lw != localLen))
            throw new InvalidOperationException("Failed to copy element local name.");

        _pendingElemPrefixLen = prefixLen;
        _pendingElemLocalLen = localLen;
    }

    private void BufferAttribute(ref Utf8XmlReader reader, long offset, ReadOnlySpan<byte> currentChunk)
    {
        int prefixLen = reader.PrefixByteLength;
        int localLen = reader.LocalNameByteLength;

        if (prefixLen == 0 && localLen == 5)
        {
            StackBuffer8<byte> bufStorage = default;
            Span<byte> buf = bufStorage.AsSpan(5);
            if (reader.TryCopyLocalNameTo(buf, out int w) && w == 5 && buf.SequenceEqual(Utf8XmlNamespaceResolver.XmlnsPrefixUtf8))
            {
                _ = _namespaces.DeclareAttributeValue([], ref reader);
                return;
            }
        }
        else if (prefixLen == 5)
        {
            StackBuffer8<byte> bufStorage = default;
            Span<byte> buf = bufStorage.AsSpan(5);
            if (reader.TryCopyPrefixTo(buf, out int w) && w == 5 && buf.SequenceEqual(Utf8XmlNamespaceResolver.XmlnsPrefixUtf8))
            {
                DeclarePrefixedNamespace(localLen, ref reader);
                return;
            }
        }

        if (_pendingParentSkip)
            return;

        long rawValLenLong = reader.HasValueSequence ? reader.ValueSequence.Length : reader.ValueSpan.Length;
        if (!CheckRawLengthAgainstCharLimit(ref reader, rawValLenLong, _options.MaxAttributeValueChars))
        {
            EmitAttributeValueLimitDiagnostic(offset, currentChunk);
            return;
        }

        long neededLong = (long)prefixLen + localLen + rawValLenLong;
        if (neededLong > Array.MaxLength - _attrArenaUsed)
        {
            EmitAttributeValueLimitDiagnostic(offset, currentChunk);
            return;
        }

        int rawValLen = (int)rawValLenLong;
        int needed = (int)neededLong;
        EnsureByteCapacity(ref _attrArena, _attrArenaUsed + needed, _attrArenaUsed, minRent: 512);

        byte[] arena = _attrArena!;
        int prefixOff = _attrArenaUsed;
        if (prefixLen > 0 && (!reader.TryCopyPrefixTo(arena.AsSpan(prefixOff, prefixLen), out int pw) || pw != prefixLen))
            throw new InvalidOperationException("Failed to copy attribute prefix.");

        int localOff = prefixOff + prefixLen;
        if (localLen > 0 && (!reader.TryCopyLocalNameTo(arena.AsSpan(localOff, localLen), out int lw) || lw != localLen))
            throw new InvalidOperationException("Failed to copy attribute local name.");

        int valOff = localOff + localLen;
        int valWritten = 0;
        if (rawValLen > 0 && !reader.TryCopyValueTo(arena.AsSpan(valOff, rawValLen), out valWritten))
            throw new InvalidOperationException("Failed to copy attribute value.");

        if (valWritten > _options.MaxAttributeValueChars &&
            Encoding.UTF8.GetCharCount(arena.AsSpan(valOff, valWritten)) > _options.MaxAttributeValueChars)
        {
            EmitAttributeValueLimitDiagnostic(offset, currentChunk);
            return;
        }

        _attrArenaUsed = valOff + valWritten;
        _pendingAttrs.Add(new StagedAttribute(prefixOff, prefixLen, localOff, localLen, valOff, valWritten, offset));
    }

    private void EmitAttributeValueLimitDiagnostic(long offset, ReadOnlySpan<byte> currentChunk)
    {
        EmitDiagnostic(
            XmlSchemaSeverity.Error,
            XmlSchemaErrorCode.LimitExceeded,
            string.Create(CultureInfo.InvariantCulture, $"Attribute value length exceeded MaxAttributeValueChars ({_options.MaxAttributeValueChars})."),
            BuildCurrentPath(),
            offset,
            "stx-limit-attribute-value",
            currentChunk);
        _truncated = true;
    }

    private static bool CheckRawLengthAgainstCharLimit(ref Utf8XmlReader reader, long rawLenLong, long remainingChars)
    {
        if (rawLenLong == 0)
            return true;
        if (remainingChars <= 0)
            return false;
        if (!reader.ValueIsEscaped)
        {
            long minPossibleChars = (rawLenLong + 2L) / 3L;
            if (minPossibleChars > remainingChars)
                return false;
            if (rawLenLong > remainingChars)
            {
                long exactChars = reader.HasValueSequence
                    ? CountUtf8Chars(reader.ValueSequence)
                    : Encoding.UTF8.GetCharCount(reader.ValueSpan);
                if (exactChars > remainingChars)
                    return false;
            }
            return true;
        }

        // Guard escaped raw byte length before renting scratch storage (fail-closed DoS cap:
        // standard XML entities and non-padded numeric char refs fit in <= 6 bytes per UTF-16 char;
        // excessively zero-padded char refs exceeding 6x remainingChars are rejected early).
        long maxEscapedRawBytes = remainingChars >= long.MaxValue / 6 ? long.MaxValue : remainingChars * 6L;
        return rawLenLong <= maxEscapedRawBytes;
    }

    private static long CountUtf8Chars(in ReadOnlySequence<byte> sequence)
    {
        Decoder decoder = Encoding.UTF8.GetDecoder();
        long total = 0;
        ReadOnlySequence<byte>.Enumerator e = sequence.GetEnumerator();
        bool hasCurrent = e.MoveNext();
        while (hasCurrent)
        {
            ReadOnlySpan<byte> span = e.Current.Span;
            hasCurrent = e.MoveNext();
            total += decoder.GetCharCount(span, flush: !hasCurrent);
        }
        return total;
    }

    private void DeclarePrefixedNamespace(int localLen, ref Utf8XmlReader reader)
    {
        byte[]? rented = localLen > StackCharThreshold ? ArrayPool<byte>.Shared.Rent(localLen) : null;
        StackBuffer256<byte> localBufStorage = default;
        Span<byte> localBuf = rented is not null ? rented.AsSpan(0, localLen) : localBufStorage.AsSpan(localLen);
        try
        {
            if (!reader.TryCopyLocalNameTo(localBuf, out int written) || written != localLen)
                throw new InvalidOperationException("Failed to copy namespace prefix.");
            _ = _namespaces.DeclareAttributeValue(localBuf, ref reader);
        }
        finally
        {
            if (rented is not null)
                ZeroingArrayPool.Return(rented);
        }
    }

    private void CommitStartTag(ReadOnlySpan<byte> currentChunk)
    {
        _inStartTag = false;

        if (_pendingParentSkip)
        {
            if (_pendingElemPrefixLen > 0 &&
                !_namespaces.TryLookupNamespace(_elemNameBuf.AsSpan(0, _pendingElemPrefixLen), isAttribute: false, out ReadOnlySpan<byte> _))
            {
                string badPrefix = Encoding.UTF8.GetString(_elemNameBuf.AsSpan(0, _pendingElemPrefixLen));
                string badLocal = Encoding.UTF8.GetString(_elemNameBuf.AsSpan(_pendingElemPrefixLen, _pendingElemLocalLen));
                ElementFrame errFrame = RentFrame(new XsdQName(string.Empty, badLocal), 1, _pendingElemOffset);
                errFrame.SkipSubtree = true;
                _stack.Add(errFrame);
                EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.XmlSyntaxError, $"Unbound XML namespace prefix '{badPrefix}' on element '{badLocal}'.", BuildCurrentPath(), _pendingElemOffset, "xml-ns-prefix", currentChunk);
                return;
            }

            ElementFrame skipFrame = RentFrame(default, 1, _pendingElemOffset);
            skipFrame.SkipSubtree = true;
            _stack.Add(skipFrame);
            return;
        }

        ReadOnlySpan<byte> elemPrefixUtf8 = _pendingElemPrefixLen > 0 ? _elemNameBuf.AsSpan(0, _pendingElemPrefixLen) : default;
        ReadOnlySpan<byte> elemLocalUtf8 = _elemNameBuf.AsSpan(_pendingElemPrefixLen, _pendingElemLocalLen);
        bool elemPrefixBound = _namespaces.TryLookupNamespace(elemPrefixUtf8, isAttribute: false, out ReadOnlySpan<byte> elemNsUtf8);
        string elemNs = elemPrefixBound ? DecodeCachedNamespace(elemNsUtf8) : string.Empty;
        string elemLocal = Encoding.UTF8.GetString(elemLocalUtf8);
        var elemName = new XsdQName(elemNs, elemLocal);

        ElementFrame? parent = _stack.Count > 0 ? _stack[^1] : null;
        int siblingIndex = 1;
        if (parent is not null)
        {
            parent.ChildCounts ??= [];
            ref int prev = ref CollectionsMarshal.GetValueRefOrAddDefault(parent.ChildCounts, elemName, out _);
            siblingIndex = ++prev;
        }

        ElementFrame frame = RentFrame(elemName, siblingIndex, _pendingElemOffset);
        _stack.Add(frame);

        if (!elemPrefixBound)
        {
            string prefixStr = Encoding.UTF8.GetString(elemPrefixUtf8);
            EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.XmlSyntaxError, $"Unbound XML namespace prefix '{prefixStr}' on element '{elemLocal}'.", BuildCurrentPath(), _pendingElemOffset, "xml-ns-prefix", currentChunk);
            frame.SkipSubtree = true;
            return;
        }

        // Determine element declaration & skip mode BEFORE decoding any attributes
        if (parent is null)
        {
            if (_rootSeen)
            {
                EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.UnexpectedElement, $"Unexpected second root element '{elemName}'.", BuildCurrentPath(), _pendingElemOffset, "cvc-elt.1", currentChunk);
                frame.SkipSubtree = true;
                return;
            }
            _rootSeen = true;

            if (_schema.GlobalElements.TryGetValue(elemName, out CompiledElementDecl? rootDecl))
            {
                frame.Decl = rootDecl;
            }
            else
            {
                EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.UnknownRootElement, $"No global xs:element declaration matches root element '{elemName}'.", BuildCurrentPath(), _pendingElemOffset, "cvc-elt.1", currentChunk);
                frame.SkipSubtree = true;
                return;
            }
        }
        else
        {
            if (parent.IsNilled)
            {
                EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.NilViolation, $"Element '{parent.Name}' has xsi:nil='true' and cannot contain child element '{elemName}'.", BuildCurrentPath(), _pendingElemOffset, "cvc-elt.3.2.1", currentChunk);
                frame.SkipSubtree = true;
                return;
            }

            if (parent.ContentValidator is null)
            {
                EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.UnexpectedElement, $"Parent element '{parent.Name}' does not allow child element '{elemName}'.", BuildCurrentPath(), _pendingElemOffset, "cvc-complex-type.2.1", currentChunk);
                frame.SkipSubtree = true;
                return;
            }

            ParticleMatchStatus match = parent.ContentValidator.TryConsumeElement(
                elemName,
                out CompiledElementDecl? matchedDecl,
                out CompiledWildcard? matchedWildcard,
                out string? detail);

            if (match == ParticleMatchStatus.MatchedElement)
            {
                frame.Decl = matchedDecl;
            }
            else if (match == ParticleMatchStatus.MatchedWildcard)
            {
                XsdProcessContents pc = matchedWildcard!.ProcessContents;
                if (pc == XsdProcessContents.Skip)
                {
                    frame.SkipSubtree = true;
                    return;
                }
                if (_schema.GlobalElements.TryGetValue(elemName, out CompiledElementDecl? globalDecl))
                {
                    frame.Decl = globalDecl;
                }
                else if (pc == XsdProcessContents.Strict)
                {
                    EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.UnexpectedElement, $"Strict xs:any wildcard requires a global declaration for '{elemName}'.", BuildCurrentPath(), _pendingElemOffset, "cvc-wildcard.1", currentChunk);
                    frame.SkipSubtree = true;
                    return;
                }
                else
                {
                    frame.EffectiveType = CompiledComplexType.AnyType;
                }
            }
            else
            {
                XmlSchemaErrorCode code = match == ParticleMatchStatus.TooManyOccurrences
                    ? XmlSchemaErrorCode.TooManyElements
                    : XmlSchemaErrorCode.UnexpectedElement;
                EmitDiagnostic(XmlSchemaSeverity.Error, code, detail ?? $"Unexpected element '{elemName}'.", BuildCurrentPath(), _pendingElemOffset, "cvc-complex-type.2.4", currentChunk);
                frame.SkipSubtree = true;
                return;
            }
        }

        if (frame.Decl is { IsAbstract: true })
        {
            EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.AbstractTypeOrElement, $"Element '{elemName}' is declared abstract and cannot be instantiated directly.", BuildCurrentPath(), _pendingElemOffset, "cvc-elt.2", currentChunk);
        }

        _identity.OnElementStart(elemName, frame.Decl, _buildPathDelegate, _pendingElemOffset);

        string? xsiTypeRaw = null;
        int xsiNilIdx = -1;
        byte[]? arena = _attrArena;
        for (int i = 0; i < _pendingAttrs.Count; i++)
        {
            StagedAttribute sa = _pendingAttrs[i];
            if (sa.PrefixLength == 0) continue;
            if (!_namespaces.TryLookupNamespace(arena.AsSpan(sa.PrefixOffset, sa.PrefixLength), isAttribute: true, out ReadOnlySpan<byte> attrNsUtf8)) continue;
            if (!attrNsUtf8.SequenceEqual(XsiNamespaceUtf8))
                continue;

            ReadOnlySpan<byte> attrLocalUtf8 = arena.AsSpan(sa.LocalOffset, sa.LocalLength);
            if (attrLocalUtf8.SequenceEqual("type"u8))
                xsiTypeRaw = sa.ValueLength == 0 ? string.Empty : Encoding.UTF8.GetString(arena.AsSpan(sa.ValueOffset, sa.ValueLength));
            else if (attrLocalUtf8.SequenceEqual("nil"u8))
                xsiNilIdx = i;
        }

        CompiledType effectiveType = frame.Decl?.Type ?? frame.EffectiveType ?? CompiledComplexType.AnyType;

        if (xsiTypeRaw is not null)
            effectiveType = ResolveXsiType(xsiTypeRaw, frame.Decl, effectiveType, _pendingElemOffset, currentChunk);

        if (effectiveType is CompiledComplexType { IsAbstract: true } absCt)
            EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.AbstractTypeOrElement, $"Type '{absCt.Name}' is abstract and cannot be instantiated without a concrete xsi:type.", BuildCurrentPath(), _pendingElemOffset, "cvc-type.2", currentChunk);

        if (xsiNilIdx >= 0)
        {
            StagedAttribute nilAttr = _pendingAttrs[xsiNilIdx];
            ReadOnlySpan<byte> nilUtf8 = arena.AsSpan(nilAttr.ValueOffset, nilAttr.ValueLength);
            if (TryParseXmlBooleanUtf8(XmlWhitespace.Trim(nilUtf8), out bool isNil))
            {
                if (isNil)
                {
                    if (frame.Decl is not { Nillable: true })
                        EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.NilViolation, $"Element '{elemName}' is not declared nillable='true'.", BuildCurrentPath(), _pendingElemOffset, "cvc-elt.3.1", currentChunk);
                    if (frame.Decl?.FixedValue is not null)
                        EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.NilViolation, $"Element '{elemName}' has a fixed value and cannot be xsi:nil='true'.", BuildCurrentPath(), _pendingElemOffset, "cvc-elt.3.2.2", currentChunk);
                    frame.IsNilled = true;
                }
            }
            else
            {
                string rawNil = FormatDiagnosticUtf8(nilUtf8);
                EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.NilViolation, $"Invalid xsi:nil value '{rawNil}'.", BuildCurrentPath(), _pendingElemOffset, "cvc-elt.3.1", currentChunk);
            }
        }

        frame.EffectiveType = effectiveType;

        ValidateAttributes(frame, effectiveType, currentChunk);

        if (effectiveType is CompiledComplexType ct && ct.ContentModel is not null && !frame.IsNilled)
        {
            if (frame.ReusableValidator is null)
                frame.ReusableValidator = new ContentModelValidator(ct.ContentModel);
            else
                frame.ReusableValidator.Reset(ct.ContentModel);
            frame.ContentValidator = frame.ReusableValidator;
        }
    }

    private CompiledType ResolveXsiType(string rawQName, CompiledElementDecl? decl, CompiledType declaredType, long offset, ReadOnlySpan<byte> currentChunk)
    {
        string trimmed = rawQName.Trim();
        int colon = trimmed.AsSpan().IndexOf(':');
        string prefix = colon < 0 ? string.Empty : trimmed[..colon];
        string local = colon < 0 ? trimmed : trimmed[(colon + 1)..];
        if (!TryResolveNamespace(prefix, isAttribute: false, out string nsUri))
        {
            EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.InvalidXsiType, $"xsi:type '{XsdValueParser.FormatDiagnosticValue(rawQName)}' uses unbound namespace prefix '{XsdValueParser.FormatDiagnosticValue(prefix)}'.", BuildCurrentPath(), offset, "cvc-elt.4.2", currentChunk);
            return declaredType;
        }
        var qn = new XsdQName(nsUri, local);

        if (!_schema.GlobalTypes.TryGetValue(qn, out CompiledType? targetType))
        {
            EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.InvalidXsiType, $"xsi:type '{XsdValueParser.FormatDiagnosticValue(rawQName)}' resolves to unknown type '{XsdValueParser.FormatDiagnosticValue(qn.ToString())}'.", BuildCurrentPath(), offset, "cvc-elt.4.2", currentChunk);
            return declaredType;
        }

        if (ReferenceEquals(targetType, declaredType))
            return targetType;

        XsdDerivationFlags blocked = (decl?.Block ?? XsdDerivationFlags.None) |
            (declaredType is CompiledComplexType dct ? dct.Block : XsdDerivationFlags.None);

        bool isDerived = targetType switch
        {
            CompiledComplexType targetCt => targetCt.IsDerivedFrom(declaredType, blocked),
            CompiledSimpleType targetSt => targetSt.IsDerivedFrom(declaredType),
            _ => false,
        };

        if (!isDerived)
        {
            EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.InvalidXsiType, $"xsi:type '{qn}' is not validly derived from declared type '{declaredType.Name}' (or derivation is blocked).", BuildCurrentPath(), offset, "cvc-elt.4.3", currentChunk);
            return declaredType;
        }

        return targetType;
    }

    private void ValidateAttributes(ElementFrame frame, CompiledType effectiveType, ReadOnlySpan<byte> currentChunk)
    {
        CompiledComplexType? ct = effectiveType as CompiledComplexType;
        HashSet<XsdQName>? seenDeclared = null;
        if (ct is { Attributes.Count: > 0 })
        {
            _seenDeclaredAttrs.Clear();
            seenDeclared = _seenDeclaredAttrs;
        }

        _namespaces.BeginAttributeCheck();
        byte[]? arena = _attrArena;

        for (int i = 0; i < _pendingAttrs.Count; i++)
        {
            StagedAttribute sa = _pendingAttrs[i];
            ReadOnlySpan<byte> prefixUtf8 = sa.PrefixLength > 0 ? arena.AsSpan(sa.PrefixOffset, sa.PrefixLength) : default;
            ReadOnlySpan<byte> localUtf8 = arena.AsSpan(sa.LocalOffset, sa.LocalLength);
            ReadOnlySpan<byte> attrNsUtf8 = default;

            if (!prefixUtf8.IsEmpty && !_namespaces.TryLookupNamespace(prefixUtf8, isAttribute: true, out attrNsUtf8))
            {
                string badPrefix = Encoding.UTF8.GetString(prefixUtf8);
                string badLocal = Encoding.UTF8.GetString(localUtf8);
                EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.XmlSyntaxError, $"Unbound XML namespace prefix '{badPrefix}' on attribute '{badLocal}'.", BuildAttributePath(badLocal), sa.ByteOffset, "xml-ns-prefix", currentChunk);
                continue;
            }

            if (!_namespaces.TryAddExpandedAttribute(attrNsUtf8, localUtf8))
            {
                string dupNs = DecodeCachedNamespace(attrNsUtf8);
                string dupLocal = Encoding.UTF8.GetString(localUtf8);
                EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.XmlSyntaxError, $"Duplicate expanded attribute name '{{{dupNs}}}{dupLocal}'.", BuildAttributePath(dupLocal), sa.ByteOffset, "xml-ns-unique-attr", currentChunk);
                continue;
            }

            if (attrNsUtf8.SequenceEqual(XsiNamespaceUtf8))
            {
                if (!localUtf8.SequenceEqual("type"u8) &&
                    !localUtf8.SequenceEqual("nil"u8) &&
                    !localUtf8.SequenceEqual("schemaLocation"u8) &&
                    !localUtf8.SequenceEqual("noNamespaceSchemaLocation"u8))
                {
                    string xsiLocal = Encoding.UTF8.GetString(localUtf8);
                    EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.UnexpectedAttribute, $"Unknown xsi attribute 'xsi:{xsiLocal}'.", BuildAttributePath(xsiLocal), sa.ByteOffset, "cvc-complex-type.3", currentChunk);
                }
                continue;
            }

            string attrNs = DecodeCachedNamespace(attrNsUtf8);
            string local = Encoding.UTF8.GetString(localUtf8);
            var attrName = new XsdQName(attrNs, local);

            if (ct is null)
            {
                EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.UnexpectedAttribute, $"Simple-typed element '{frame.Name}' cannot have attribute '{attrName}'.", BuildAttributePath(local), sa.ByteOffset, "cvc-type.3.1.1", currentChunk);
                continue;
            }

            ReadOnlySpan<byte> valueUtf8 = sa.ValueLength > 0 ? arena.AsSpan(sa.ValueOffset, sa.ValueLength) : default;

            if (ct.Attributes.TryGetValue(attrName, out CompiledAttributeUse? attrUse))
            {
                seenDeclared?.Add(attrName);
                if (attrUse.Use == XsdAttributeUse.Prohibited)
                {
                    EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.ProhibitedAttribute, $"Attribute '{attrName}' is prohibited on '{frame.Name}'.", BuildAttributePath(local), sa.ByteOffset, "cvc-complex-type.3.1", currentChunk);
                    continue;
                }
                ValidateAttributeValue(attrUse, valueUtf8, local, sa.ByteOffset, currentChunk);
            }
            else if (ct.AttributeWildcard is { } wc && wc.MatchesNamespace(attrNs))
            {
                if (wc.ProcessContents != XsdProcessContents.Skip)
                {
                    if (_schema.GlobalAttributes.TryGetValue(attrName, out CompiledAttributeUse? globalAttr))
                        ValidateAttributeValue(globalAttr, valueUtf8, local, sa.ByteOffset, currentChunk);
                    else if (wc.ProcessContents == XsdProcessContents.Strict)
                        EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.UnexpectedAttribute, $"Strict xs:anyAttribute requires a global declaration for '{attrName}'.", BuildAttributePath(local), sa.ByteOffset, "cvc-complex-type.3.2.2", currentChunk);
                }
            }
            else
            {
                EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.UnexpectedAttribute, $"Undeclared attribute '{attrName}' is not permitted on '{frame.Name}'.", BuildAttributePath(local), sa.ByteOffset, "cvc-complex-type.3.2.2", currentChunk);
            }
        }

        if (ct is not null)
        {
            foreach (KeyValuePair<XsdQName, CompiledAttributeUse> kv in ct.Attributes)
            {
                CompiledAttributeUse attrUse = kv.Value;
                if (seenDeclared is not null && seenDeclared.Contains(kv.Key))
                    continue;

                if (attrUse.Use == XsdAttributeUse.Required)
                {
                    EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.MissingRequiredAttribute, $"Missing required attribute '{attrUse.Name}' on '{frame.Name}'.", BuildCurrentPath(), frame.StartOffset, "cvc-complex-type.4", currentChunk);
                }
                else if (attrUse.DefaultValue is not null &&
                         attrUse.Type.TryValidate(attrUse.DefaultValue, LookupPrefixString, out XsdTypedValue defVal, out _, out _))
                {
                    _identity.OnAttributeValidated(attrUse.Name, defVal);
                }
            }
        }
    }

    private void ValidateAttributeValue(CompiledAttributeUse attrUse, ReadOnlySpan<byte> valueUtf8, string attrLocalName, long offset, ReadOnlySpan<byte> currentChunk)
    {
        char[]? rented = null;
        int charCount = valueUtf8.IsEmpty ? 0 : Encoding.UTF8.GetMaxCharCount(valueUtf8.Length);
        StackBuffer256<char> charBufStorage = default;
        Span<char> charBuf = charCount <= StackCharThreshold
            ? charBufStorage.AsSpan(StackCharThreshold)
            : (rented = ArrayPool<char>.Shared.Rent(charCount));
        try
        {
            int written = valueUtf8.IsEmpty ? 0 : Encoding.UTF8.GetChars(valueUtf8, charBuf);
            ReadOnlySpan<char> valueChars = charBuf[..written];

            if (!attrUse.Type.TryValidate(valueChars, LookupPrefixString, out XsdTypedValue typed, out XmlSchemaErrorCode errCode, out string? errMsg))
            {
                XmlSchemaErrorCode reported = errCode == XmlSchemaErrorCode.InvalidSimpleValue
                    ? XmlSchemaErrorCode.InvalidAttributeValue
                    : errCode;
                EmitDiagnostic(XmlSchemaSeverity.Error, reported, $"Attribute '{attrUse.Name}': {errMsg}", BuildAttributePath(attrLocalName), offset, "cvc-attribute.3", currentChunk);
                return;
            }

            if (attrUse.FixedValue is not null)
            {
                bool matches = attrUse.FixedTypedValue is { } fTyped
                    ? typed.Equals(fTyped)
                    : valueChars.SequenceEqual(attrUse.FixedValue.AsSpan());
                if (!matches)
                    EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.FixedValueMismatch, $"Attribute '{attrUse.Name}' value '{XsdValueParser.FormatDiagnosticValue(valueChars)}' does not match fixed value '{XsdValueParser.FormatDiagnosticValue(attrUse.FixedValue)}'.", BuildAttributePath(attrLocalName), offset, "cvc-attribute.4", currentChunk);
            }

            TrackIdIfNeeded(attrUse.Type, typed, attrLocalName, offset, currentChunk);
            _identity.OnAttributeValidated(attrUse.Name, typed);
        }
        finally
        {
            if (rented is not null)
                ZeroingArrayPool.Return(rented);
        }
    }

    private void OnTextOrCData(ref Utf8XmlReader reader, ReadOnlySpan<byte> currentChunk)
    {
        if (_stack.Count == 0)
            return;

        ElementFrame frame = _stack[^1];
        if (frame.SkipSubtree)
            return;

        bool isEmpty = !reader.HasValueSequence && reader.ValueSpan.IsEmpty;
        if (frame.IsNilled)
        {
            if (!isEmpty)
                EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.NilViolation, $"Element '{frame.Name}' has xsi:nil='true' and cannot contain character data.", BuildCurrentPath(), _currentTokenOffset, "cvc-elt.3.2.1", currentChunk);
            return;
        }

        if (frame.EffectiveType is CompiledComplexType ct)
        {
            if (ct.ContentKind is CompiledContentKind.Empty or CompiledContentKind.ElementOnly)
            {
                if (!isEmpty)
                {
                    if (!reader.ValueIsEscaped && !reader.HasValueSequence && XmlWhitespace.IsAllXmlWhitespace(reader.ValueSpan))
                        return;

                    string text = reader.GetString();
                    if (!string.IsNullOrWhiteSpace(text))
                        EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.ContentNotAllowed, $"Character content is not allowed in element '{frame.Name}' (non-mixed content).", BuildCurrentPath(), _currentTokenOffset, "cvc-complex-type.2.3", currentChunk);
                }
                return;
            }
            if (ct.ContentKind == CompiledContentKind.Mixed)
                return;
        }

        AppendTokenText(ref reader, frame, currentChunk);
    }

    private void OnWhitespace(ref Utf8XmlReader reader, ReadOnlySpan<byte> currentChunk)
    {
        if (_stack.Count == 0)
            return;

        ElementFrame frame = _stack[^1];
        if (frame.SkipSubtree)
            return;

        if (frame.IsNilled)
        {
            bool hasChars = reader.HasValueSequence ? !reader.ValueSequence.IsEmpty : !reader.ValueSpan.IsEmpty;
            if (hasChars)
                EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.NilViolation, $"Element '{frame.Name}' has xsi:nil='true' and cannot contain character data.", BuildCurrentPath(), _currentTokenOffset, "cvc-elt.3.2.1", currentChunk);
            return;
        }

        if (frame.EffectiveType is CompiledComplexType ct && ct.ContentKind is not CompiledContentKind.Simple)
            return;

        AppendTokenText(ref reader, frame, currentChunk);
    }

    private void AppendTokenText(ref Utf8XmlReader reader, ElementFrame frame, ReadOnlySpan<byte> currentChunk)
    {
        long rawLenLong = reader.HasValueSequence ? reader.ValueSequence.Length : reader.ValueSpan.Length;
        if (rawLenLong == 0)
            return;

        if (frame.TextBuffer is { Length: > 0 })
        {
            long bufRemaining = (long)_options.MaxElementTextChars - frame.TextBuffer.Length;
            if (!CheckRawLengthAgainstCharLimit(ref reader, rawLenLong, bufRemaining))
            {
                EmitTextLimitDiagnostic(frame, currentChunk);
                return;
            }
            string text = reader.GetString();
            if (text.Length > bufRemaining)
            {
                EmitTextLimitDiagnostic(frame, currentChunk);
                return;
            }
            frame.TextBuffer.Append(text);
            return;
        }

        if (_leafTextUtf8Len > 0 && _leafTextUtf8Len + rawLenLong > _options.MaxElementTextChars)
            _leafTextCharCount = Encoding.UTF8.GetCharCount(_leafTextUtf8.AsSpan(0, _leafTextUtf8Len));

        long remainingChars = (long)_options.MaxElementTextChars - _leafTextCharCount;
        if (!CheckRawLengthAgainstCharLimit(ref reader, rawLenLong, remainingChars) ||
            rawLenLong > Array.MaxLength - _leafTextUtf8Len)
        {
            EmitTextLimitDiagnostic(frame, currentChunk);
            return;
        }

        int rawLen = (int)rawLenLong;
        EnsureByteCapacity(ref _leafTextUtf8, _leafTextUtf8Len + rawLen, _leafTextUtf8Len, minRent: 256);
        if (!reader.TryCopyValueTo(_leafTextUtf8.AsSpan(_leafTextUtf8Len, rawLen), out int written))
            throw new InvalidOperationException("Failed to copy element text.");

        int addedChars = written <= remainingChars
            ? written
            : Encoding.UTF8.GetCharCount(_leafTextUtf8.AsSpan(_leafTextUtf8Len, written));

        if (addedChars > remainingChars)
        {
            EmitTextLimitDiagnostic(frame, currentChunk);
            return;
        }

        _leafTextUtf8Len += written;
        _leafTextCharCount = _leafTextUtf8Len <= _options.MaxElementTextChars
            ? _leafTextUtf8Len
            : Encoding.UTF8.GetCharCount(_leafTextUtf8.AsSpan(0, _leafTextUtf8Len));
    }

    private void EmitTextLimitDiagnostic(ElementFrame frame, ReadOnlySpan<byte> currentChunk)
    {
        EmitDiagnostic(
            XmlSchemaSeverity.Error,
            XmlSchemaErrorCode.LimitExceeded,
            string.Create(CultureInfo.InvariantCulture, $"Element '{frame.Name}' text length exceeded MaxElementTextChars ({_options.MaxElementTextChars})."),
            BuildCurrentPath(),
            _currentTokenOffset,
            "stx-limit-element-text",
            currentChunk);
        _truncated = true;
    }

    private void EndElement(ReadOnlySpan<byte> currentChunk)
    {
        if (_stack.Count == 0)
            return;

        ElementFrame frame = _stack[^1];

        if (!frame.SkipSubtree)
        {
            if (frame.ContentValidator is not null && !frame.IsNilled)
            {
                if (!frame.ContentValidator.TryFinish(out string? missingDetail))
                    EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.MissingRequiredElement, missingDetail ?? $"Missing required child elements in '{frame.Name}'.", BuildCurrentPath(), _currentTokenOffset, "cvc-complex-type.2.4.b", currentChunk);
            }

            CompiledSimpleType? simpleTarget = frame.EffectiveType switch
            {
                CompiledSimpleType st => st,
                CompiledComplexType { ContentKind: CompiledContentKind.Simple, SimpleContentType: { } sct } => sct,
                _ => null,
            };

            if (simpleTarget is not null && !frame.IsNilled)
            {
                ValidateElementSimpleContent(frame, simpleTarget, currentChunk);
            }

            if (_identity.HasActiveScopes)
            {
                (_identityEndLine, _identityEndCol) = ComputeLineColumn(currentChunk, _currentTokenOffset);
                _identity.OnElementEnd(_emitIdentityEndDelegate);
            }
            else
            {
                _identity.OnElementEndNoScopes();
            }
        }

        _leafTextUtf8Len = 0;
        _leafTextCharCount = 0;
        _stack.RemoveAt(_stack.Count - 1);
        ReturnFrame(frame);
        _namespaces.PopScope();
    }

    private void ValidateElementSimpleContent(ElementFrame frame, CompiledSimpleType simpleTarget, ReadOnlySpan<byte> currentChunk)
    {
        if (frame.TextBuffer is { Length: > 0 } tb)
        {
            string rawText = tb.ToString();
            ValidateElementSimpleChars(frame, simpleTarget, rawText.AsSpan(), rawText, currentChunk);
            return;
        }

        if (_leafTextUtf8Len == 0)
        {
            string defaultOrFixed = frame.Decl?.DefaultValue ?? frame.Decl?.FixedValue ?? string.Empty;
            ValidateElementSimpleChars(frame, simpleTarget, defaultOrFixed.AsSpan(), defaultOrFixed, currentChunk);
            return;
        }

        ReadOnlySpan<byte> utf8 = _leafTextUtf8.AsSpan(0, _leafTextUtf8Len);
        int maxChars = Encoding.UTF8.GetMaxCharCount(utf8.Length);
        char[]? rented = null;
        StackBuffer256<char> charBufStorage = default;
        Span<char> charBuf = maxChars <= StackCharThreshold
            ? charBufStorage.AsSpan(StackCharThreshold)
            : (rented = ArrayPool<char>.Shared.Rent(maxChars));
        try
        {
            int written = Encoding.UTF8.GetChars(utf8, charBuf);
            ValidateElementSimpleChars(frame, simpleTarget, charBuf[..written], rawString: null, currentChunk);
        }
        finally
        {
            if (rented is not null)
                ZeroingArrayPool.Return(rented);
        }
    }

    private void ValidateElementSimpleChars(
        ElementFrame frame,
        CompiledSimpleType simpleTarget,
        ReadOnlySpan<char> rawChars,
        string? rawString,
        ReadOnlySpan<byte> currentChunk)
    {
        bool ok = rawString is not null
            ? simpleTarget.TryValidate(rawString, LookupPrefixString, out XsdTypedValue typed, out XmlSchemaErrorCode errCode, out string? errMsg)
            : simpleTarget.TryValidate(rawChars, LookupPrefixString, out typed, out errCode, out errMsg);

        if (!ok)
        {
            EmitDiagnostic(XmlSchemaSeverity.Error, errCode, $"Element '{frame.Name}': {errMsg}", BuildCurrentPath(), _currentTokenOffset, "cvc-datatype-valid.1.2", currentChunk);
            return;
        }

        if (frame.Decl?.FixedValue is not null)
        {
            bool matches = frame.Decl.FixedTypedValue is { } ft
                ? typed.Equals(ft)
                : rawChars.SequenceEqual(frame.Decl.FixedValue.AsSpan());
            if (!matches)
                EmitDiagnostic(XmlSchemaSeverity.Error, XmlSchemaErrorCode.FixedValueMismatch, $"Element '{frame.Name}' value '{XsdValueParser.FormatDiagnosticValue(rawChars)}' does not match fixed value '{XsdValueParser.FormatDiagnosticValue(frame.Decl.FixedValue)}'.", BuildCurrentPath(), _currentTokenOffset, "cvc-elt.5.2.2.2.2", currentChunk);
        }

        TrackIdIfNeeded(simpleTarget, typed, attrLocalName: null, _currentTokenOffset, currentChunk);
        _identity.OnElementValueValidated(typed, isNilled: false);
    }

    private void TrackIdIfNeeded(CompiledSimpleType st, XsdTypedValue typed, string? attrLocalName, long offset, ReadOnlySpan<byte> currentChunk)
    {
        if (!_options.ValidateIdConstraints)
            return;

        if (st.IsIdType && typed.TextValue is { Length: > 0 } idVal)
        {
            (int line, int col) = ComputeLineColumn(currentChunk, offset);
            _identity.RegisterId(idVal, (code, msg, rule) =>
                EmitDiagnosticWithPosition(XmlSchemaSeverity.Error, code, msg, string.Empty, offset, rule, line, col));
        }
        else if (st.IsIdRefType && typed.TextValue is { Length: > 0 } refVal)
        {
            (int line, int col) = ComputeLineColumn(currentChunk, offset);
            string path = attrLocalName is not null ? BuildAttributePath(attrLocalName) : BuildCurrentPath();
            _identity.RegisterIdRef(refVal, path, offset, (code, msg, rule) =>
                EmitDiagnosticWithPosition(XmlSchemaSeverity.Error, code, msg, path, offset, rule, line, col));
        }
        else if (st.IsIdRefsType && typed.ListItems is { Length: > 0 } items)
        {
            (int line, int col) = ComputeLineColumn(currentChunk, offset);
            string path = attrLocalName is not null ? BuildAttributePath(attrLocalName) : BuildCurrentPath();
            for (int i = 0; i < items.Length; i++)
            {
                if (items[i].TextValue is { Length: > 0 } itemRef)
                {
                    _identity.RegisterIdRef(itemRef, path, offset, (code, msg, rule) =>
                        EmitDiagnosticWithPosition(XmlSchemaSeverity.Error, code, msg, path, offset, rule, line, col));
                }
            }
        }
    }

    private bool TryResolveNamespace(string prefix, bool isAttribute, out string namespaceUri)
    {
        if (_namespaces.TryLookupNamespace(prefix.AsSpan(), isAttribute, out ReadOnlySpan<byte> uriUtf8))
        {
            namespaceUri = DecodeCachedNamespace(uriUtf8);
            return true;
        }
        namespaceUri = string.Empty;
        return prefix.Length == 0;
    }

    private string? LookupPrefixString(string prefix) =>
        _namespaces.TryLookupNamespace(prefix.AsSpan(), isAttribute: false, out ReadOnlySpan<byte> uriUtf8)
            ? DecodeCachedNamespace(uriUtf8)
            : (prefix.Length == 0 ? string.Empty : null);

    private string DecodeCachedNamespace(ReadOnlySpan<byte> uriUtf8)
    {
        if (uriUtf8.IsEmpty)
            return string.Empty;

        if (_cachedNsString is not null &&
            _cachedNsUtf8 is not null &&
            uriUtf8.Length == _cachedNsUtf8Len &&
            _cachedNsUtf8.AsSpan(0, _cachedNsUtf8Len).SequenceEqual(uriUtf8))
        {
            return _cachedNsString;
        }

        string decoded = Encoding.UTF8.GetString(uriUtf8);
        EnsureByteCapacity(ref _cachedNsUtf8, uriUtf8.Length, preserveBytes: 0, minRent: 64);
        uriUtf8.CopyTo(_cachedNsUtf8);
        _cachedNsUtf8Len = uriUtf8.Length;
        _cachedNsString = decoded;
        return decoded;
    }

    private ElementFrame RentFrame(XsdQName name, int siblingIndex, long startOffset)
    {
        if (_framePool.Count > 0)
        {
            int last = _framePool.Count - 1;
            ElementFrame f = _framePool[last];
            _framePool.RemoveAt(last);
            f.Name = name;
            f.SiblingIndex = siblingIndex;
            f.StartOffset = startOffset;
            return f;
        }

        return new ElementFrame
        {
            Name = name,
            SiblingIndex = siblingIndex,
            StartOffset = startOffset,
        };
    }

    private void ReturnFrame(ElementFrame frame)
    {
        frame.Name = default;
        frame.SiblingIndex = 0;
        frame.Decl = null;
        frame.EffectiveType = null;
        frame.ContentValidator = null;
        frame.SkipSubtree = false;
        frame.IsNilled = false;
        frame.TextBuffer?.Clear();
        frame.ChildCounts?.Clear();
        frame.StartOffset = 0;
        _framePool.Add(frame);
    }

    private string BuildCurrentPath()
    {
        if (_stack.Count == 0)
            return "/";
        var sb = new StringBuilder(_stack.Count * 16);
        for (int i = 0; i < _stack.Count; i++)
        {
            ElementFrame f = _stack[i];
            sb.Append(CultureInfo.InvariantCulture, $"/{f.Name.LocalName}[{f.SiblingIndex}]");
        }
        return sb.ToString();
    }

    private string BuildAttributePath(string attrLocalName)
    {
        if (_stack.Count == 0)
            return "/@" + attrLocalName;
        var sb = new StringBuilder(_stack.Count * 16 + attrLocalName.Length + 2);
        for (int i = 0; i < _stack.Count; i++)
        {
            ElementFrame f = _stack[i];
            sb.Append(CultureInfo.InvariantCulture, $"/{f.Name.LocalName}[{f.SiblingIndex}]");
        }
        sb.Append("/@");
        sb.Append(attrLocalName);
        return sb.ToString();
    }

    private void EmitPendingIdentityDiagnostic(XmlSchemaErrorCode code, string msg, string rule, string path, long off) =>
        EmitDiagnosticWithPosition(XmlSchemaSeverity.Error, code, msg, path, off, rule, _identityEndLine, _identityEndCol);

    private void EmitDiagnostic(XmlSchemaSeverity severity, XmlSchemaErrorCode code, string message, string path, long byteOffset, string rule, ReadOnlySpan<byte> currentChunk)
    {
        if (_diagnostics.Count >= _options.MaxDiagnostics)
        {
            _truncated = true;
            return;
        }

        (int line, int col) = ComputeLineColumn(currentChunk, byteOffset);
        _diagnostics.Add(new XmlSchemaValidationDiagnostic(severity, code, message, line, col, byteOffset, path, rule));
    }

    private void EmitDiagnosticWithPosition(XmlSchemaSeverity severity, XmlSchemaErrorCode code, string message, string path, long byteOffset, string rule, int line, int col)
    {
        if (_diagnostics.Count >= _options.MaxDiagnostics)
        {
            _truncated = true;
            return;
        }

        _diagnostics.Add(new XmlSchemaValidationDiagnostic(severity, code, message, line, col, byteOffset, path, rule));
    }

    private (int Line, int Column) ComputeLineColumn(ReadOnlySpan<byte> currentChunk, long byteOffset)
    {
        if (!_options.CollectLineInfo || !_hasByteSource)
            return (0, 0);

        long rel = byteOffset - _chunkBaseOffset;
        if (!currentChunk.IsEmpty && rel >= 0 && rel <= currentChunk.Length)
        {
            (int baseLine, int baseCol) = _lineTracker.CurrentPosition;
            ReadOnlySpan<byte> slice = currentChunk[..(int)rel];
            while (true)
            {
                int nl = slice.IndexOf((byte)'\n');
                if (nl < 0)
                {
                    baseCol += slice.Length;
                    break;
                }
                baseLine++;
                baseCol = 1;
                slice = slice[(nl + 1)..];
            }
            return (baseLine, baseCol);
        }
        return _lineTracker.CurrentPosition;
    }

    private static string FormatDiagnosticUtf8(ReadOnlySpan<byte> utf8)
    {
        const int maxBytes = (XsdValueParser.MaxDiagnosticValueChars + 1) * 4;
        int sliceLen = utf8.Length;
        if (sliceLen > maxBytes)
        {
            sliceLen = maxBytes;
            while (sliceLen > 0 && (utf8[sliceLen] & 0xC0) == 0x80)
                sliceLen--;
        }

        int maxChars = Encoding.UTF8.GetMaxCharCount(maxBytes);
        StackBuffer1024<char> charsStorage = default;
        Span<char> chars = charsStorage.AsSpan(maxChars);
        int written = Encoding.UTF8.GetChars(utf8[..sliceLen], chars);
        return XsdValueParser.FormatDiagnosticValue(chars[..written]);
    }

    private static bool TryParseXmlBooleanUtf8(ReadOnlySpan<byte> utf8, out bool value)
    {
        if (utf8.SequenceEqual("true"u8) || utf8.SequenceEqual("1"u8))
        {
            value = true;
            return true;
        }
        if (utf8.SequenceEqual("false"u8) || utf8.SequenceEqual("0"u8))
        {
            value = false;
            return true;
        }
        value = false;
        return false;
    }

    private static void AppendUtf8ToBuilder(StringBuilder sb, ReadOnlySpan<byte> utf8)
    {
        if (utf8.IsEmpty)
            return;
        int maxChars = Encoding.UTF8.GetMaxCharCount(utf8.Length);
        char[]? rented = null;
        StackBuffer256<char> bufStorage = default;
        Span<char> buf = maxChars <= StackCharThreshold
            ? bufStorage.AsSpan(StackCharThreshold)
            : (rented = ArrayPool<char>.Shared.Rent(maxChars));
        try
        {
            int written = Encoding.UTF8.GetChars(utf8, buf);
            sb.Append(buf[..written]);
        }
        finally
        {
            if (rented is not null)
                ZeroingArrayPool.Return(rented);
        }
    }

    private static void EnsureByteCapacity(ref byte[]? buffer, int required, int preserveBytes, int minRent)
    {
        if (buffer is not null && required <= buffer.Length)
            return;

        int next = buffer is null ? Math.Max(minRent, required) : (int)Math.Min(Array.MaxLength, Math.Max((long)buffer.Length * 2, required));
        byte[] grown = ArrayPool<byte>.Shared.Rent(next);
        if (buffer is not null)
        {
            if (preserveBytes > 0)
                buffer.AsSpan(0, preserveBytes).CopyTo(grown);
            ZeroingArrayPool.Return(buffer);
        }
        buffer = grown;
    }
}
