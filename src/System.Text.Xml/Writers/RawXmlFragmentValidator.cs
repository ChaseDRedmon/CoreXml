using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Xml.Internal;
using System.Text.Xml.Internal.Reader;

namespace System.Text.Xml;

// Private raw-only policy. Structured writes do not consume these limits.
internal sealed class RawXmlFragmentValidator
{
    internal const int MaxContentLength = 1024 * 1024;
    internal const int MaxContextLength = 1024 * 1024;
    internal const int MaxBindings = 4096;
    private int _remainingWork = 16 * 1024 * 1024;

    internal void Charge(long units)
    {
        if (units < 0 || units > _remainingWork)
            ThrowHelper.ThrowInvalidOperationException("Raw XML validation work quota exceeded.");
        _remainingWork -= (int)units;
    }

    internal void InspectScope(Utf8XmlNamespaceScope scope)
    {
        CheckBindingCount(scope);
        foreach (var binding in scope.RawBindings())
            Charge(1L + binding.Key.Length + binding.Value.Length);
    }

    private static void CheckBindingCount(Utf8XmlNamespaceScope scope)
    {
        if (scope.RawBindingCount > MaxBindings)
            ThrowHelper.ThrowInvalidOperationException("Raw XML namespace binding quota exceeded.");
    }

    internal void Validate(string content, Utf8XmlNamespaceScope scope, int bracketSuffix,
        int depthLimit, int maxNameLength, int maxAttributes, bool fourthEdition)
    {
        CheckBindingCount(scope);
        // Measure before allocating the escaped context. Charge before scanning each URI.
        long contextLength = "<r>".Length + "</r>".Length + bracketSuffix;
        string defaultNamespace = string.Empty;
        foreach (var binding in scope.RawBindings())
        {
            Charge(1L + binding.Key.Length + binding.Value.Length);
            if (binding.Key.Length == 0) defaultNamespace = binding.Value;
            contextLength += binding.Key.Length == 0 ? " xmlns=\"\"".Length
                : " xmlns:=\"\"".Length + (long)binding.Key.Length;
            // Every escape is ASCII, so its expansion is the same in UTF-16
            // code units and UTF-8 bytes. Never inspect an unbounded URI.
            contextLength += binding.Value.Length;
            if (contextLength > MaxContextLength) ContextLimit();
            contextLength += XmlEscapeScan.AttributeExpansion(binding.Value);
            if (contextLength > MaxContextLength) ContextLimit();
        }
        // Charge the entire synthetic input before allocation, location inspection or parsing.
        int inputLength = checked((int)contextLength + content.Length);
        Charge(inputLength);
        string input = string.Create(inputLength, (scope, bracketSuffix, content), static (target, state) =>
        {
            Copy(ref target, "<r");
            foreach (var binding in state.scope.RawBindings())
            {
                Copy(ref target, " xmlns");
                if (binding.Key.Length != 0)
                {
                    Copy(ref target, ":");
                    Copy(ref target, binding.Key);
                }
                Copy(ref target, "=\"");
                CopyAttribute(ref target, binding.Value);
                Copy(ref target, "\"");
            }
            Copy(ref target, ">");
            target[..state.bracketSuffix].Fill(']');
            target = target[state.bracketSuffix..];
            Copy(ref target, state.content);
            if (target.Length != "</r>".Length) InvalidFragment();
            "</r>".CopyTo(target);
        });

        var closingOrigin = ClosingOrigin(input.AsSpan(0, inputLength - "</r>".Length));
        using var source = new StringReader(input);
        using var reader = new StandardXmlReader(source, allowDtd: false,
            documentLimit: inputLength, entityLimit: inputLength, elementDepthLimit: depthLimit,
            xml11: false, fourthEdition: fourthEdition);
        if (!reader.Read() || !IsWrapper(reader, CoreXmlNodeType.Element, defaultNamespace) ||
            reader.IsEmptyElement || reader.ValidationLocation != new SourceLocation("", 1, 1, 0))
            InvalidFragment();
        bool closed = false;
        while (reader.Read())
        {
            if (reader.Depth == 0)
            {
                if (closed || !IsWrapper(reader, CoreXmlNodeType.EndElement, defaultNamespace) ||
                    reader.ValidationLocation != closingOrigin)
                    InvalidFragment();
                closed = true;
                continue;
            }
            if (closed) InvalidFragment();
            if (reader.Name.Length > maxNameLength ||
                (reader.NodeType == CoreXmlNodeType.Element && reader.AttributeCount > maxAttributes))
                ThrowHelper.ThrowInvalidOperationException("Raw XML fragment name or attribute quota exceeded.");
            if (reader.NodeType == CoreXmlNodeType.Element)
            {
                for (int i = 0; i < reader.AttributeCount; i++)
                {
                    reader.MoveToAttribute(i);
                    if (reader.Name.Length > maxNameLength)
                        ThrowHelper.ThrowInvalidOperationException("Raw XML fragment attribute name quota exceeded.");
                }
                reader.MoveToElement();
            }
        }
        if (!closed || reader.ReadState != CoreXmlReadState.EndOfFile) InvalidFragment();
    }

    private static bool IsWrapper(StandardXmlReader reader, CoreXmlNodeType type, string uri) =>
        reader.NodeType == type && reader.Depth == 0 && string.Equals(reader.Name, "r", StringComparison.Ordinal) &&
string.Equals(reader.LocalName, "r", StringComparison.Ordinal) && reader.Prefix.Length == 0 && string.Equals(reader.NamespaceURI, uri, StringComparison.Ordinal);

    private static void Copy(ref Span<char> target, scoped ReadOnlySpan<char> value)
    {
        value.CopyTo(target);
        target = target[value.Length..];
    }

    private static void CopyAttribute(ref Span<char> target, scoped ReadOnlySpan<char> value)
    {
        while (!value.IsEmpty)
        {
            if (Utf8XmlWriter.CharacterEscape(value[0], attribute: true) is { } escape)
            {
                Copy(ref target, escape);
                value = value[1..];
                continue;
            }
            int end = XmlEscapeScan.IndexOf(value[1..], attribute: true);
            end = end < 0 ? value.Length : end + 1;
            Copy(ref target, value[..end]);
            value = value[end..];
        }
    }

    // Match ParserInput's one-based physical UTF-16 coordinates. CRLF counts once.
    private static SourceLocation ClosingOrigin(ReadOnlySpan<char> input)
    {
        int first = input.IndexOfAny('\r', '\n');
        if (first < 0) return new SourceLocation("", 1, input.Length + 1, 0);
        int lines = XmlBufferedScan.CountLineBreaks(input[first..], previousCr: false, out int column);
        return new SourceLocation("", lines + 1, column, 0);
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ContextLimit() =>
        ThrowHelper.ThrowInvalidOperationException("Raw XML escaped namespace context quota exceeded.");

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void InvalidFragment() =>
        ThrowHelper.ThrowXmlProcessingException("A complete XML element-content fragment is required per raw call.");

    [StructLayout(LayoutKind.Auto)]
    private readonly struct AttrQNameSlice(int prefixOffset, int prefixLength, int localOffset, int localLength)
    {
        public readonly int PrefixOffset = prefixOffset;
        public readonly int PrefixLength = prefixLength;
        public readonly int LocalOffset = localOffset;
        public readonly int LocalLength = localLength;
    }

    internal static void ValidateUtf8(
        ReadOnlySpan<byte> utf8XmlFragment,
        Utf8XmlNamespaceScope? scope,
        int bracketSuffix,
        int depthLimit,
        int maxNameLength,
        int maxAttributes,
        bool fourthEdition,
        bool lexicalMode)
    {
        // Wrap the fragment in <r> + (']' * bracketSuffix) + fragment + </r> inside a pooled UTF-8 buffer
        // so Utf8XmlReader validates UTF-8, edition legality, ]]> boundary splits, DTDs, entities, comments,
        // PIs, CDATA, depth, and lexical attribute counts in a single zero-string pass.
        int clampedBrackets = Math.Clamp(bracketSuffix, 0, 2);
        int prefixLen = 3 + clampedBrackets; // "<r>" + 0..2 ']'
        int wrapperCloseOffset = checked(prefixLen + utf8XmlFragment.Length);
        int totalLen = checked(wrapperCloseOffset + 4); // + "</r>"

        byte[] wrapped = ArrayPool<byte>.Shared.Rent(totalLen);
        Utf8XmlNamespaceResolver? resolver = null;
        AttrQNameSlice[]? pendingAttrs = null;
        try
        {
            wrapped[0] = (byte)'<';
            wrapped[1] = (byte)'r';
            wrapped[2] = (byte)'>';
            for (int i = 0; i < clampedBrackets; i++)
                wrapped[3 + i] = (byte)']';
            utf8XmlFragment.CopyTo(wrapped.AsSpan(prefixLen));
            "</r>"u8.CopyTo(wrapped.AsSpan(wrapperCloseOffset));

            if (scope is not null)
            {
                resolver = new Utf8XmlNamespaceResolver();
                SeedResolverFromScope(resolver, scope);
            }

            // Utf8XmlReader measures MaxNameLength in UTF-8 bytes, while Utf8XmlWriter enforces UTF-16 code units.
            // A valid XML Name char takes at most 3 UTF-8 bytes per UTF-16 code unit (BMP <= 3 B; astral = 4 B / 2 chars).
            int readerMaxNameBytes = (int)Math.Min(int.MaxValue, (long)maxNameLength * 3L);
            var readerOptions = new Utf8XmlReaderOptions
            {
                Edition = fourthEdition ? Xml10Edition.Fourth : Xml10Edition.Fifth,
                MaxDepth = depthLimit,
                MaxNameLength = readerMaxNameBytes,
                MaxAttributes = maxAttributes,
            };

            Span<byte> unescapeStack = stackalloc byte[512];
            var reader = new Utf8XmlReader(wrapped.AsSpan(0, totalLen), isFinalBlock: true, new Utf8XmlReaderState(readerOptions));

            bool hasPendingElement = false;
            int pendingElemPrefixOff = 0;
            int pendingElemPrefixLen = 0;
            int pendingAttrCount = 0;

            try
            {
                if (!reader.Read() ||
                    reader.TokenType != XmlTokenType.StartElement ||
                    reader.CurrentDepth != 1 ||
                    reader.TokenStartIndex != 0 ||
                    !reader.NameSpan.SequenceEqual("r"u8))
                {
                    InvalidFragment();
                }

                bool closed = false;
                while (reader.Read())
                {
                    XmlTokenType token = reader.TokenType;
                    if (hasPendingElement && token != XmlTokenType.Attribute)
                    {
                        ValidatePendingStartTag(
                            wrapped,
                            resolver!,
                            pendingElemPrefixOff,
                            pendingElemPrefixLen,
                            pendingAttrs,
                            pendingAttrCount);
                        hasPendingElement = false;
                        pendingAttrCount = 0;
                    }

                    if (token == XmlTokenType.EndElement && reader.CurrentDepth == 0)
                    {
                        if (closed ||
                            reader.TokenStartIndex != wrapperCloseOffset ||
                            !reader.NameSpan.SequenceEqual("r"u8))
                        {
                            InvalidFragment();
                        }
                        closed = true;
                        continue;
                    }

                    if (closed)
                        InvalidFragment();

                    switch (token)
                    {
                        case XmlTokenType.StartElement:
                        {
                            ReadOnlySpan<byte> name = reader.NameSpan;
                            if (ExceedsUtf16NameLength(name, maxNameLength))
                                ThrowHelper.ThrowInvalidOperationException("Raw XML fragment name length quota exceeded.");

                            if (resolver is null)
                            {
                                if (name.IndexOf((byte)':') >= 0)
                                    InvalidFragment();
                            }
                            else
                            {
                                int nameOffset = checked((int)reader.TokenStartIndex + 1);
                                ValidateQNameUtf8(
                                    name,
                                    nameOffset,
                                    fourthEdition,
                                    out pendingElemPrefixOff,
                                    out pendingElemPrefixLen,
                                    out _,
                                    out _);
                                resolver.PushScope();
                                hasPendingElement = true;
                                pendingAttrCount = 0;
                            }
                            break;
                        }

                        case XmlTokenType.Attribute:
                        {
                            ReadOnlySpan<byte> attrName = reader.NameSpan;
                            if (ExceedsUtf16NameLength(attrName, maxNameLength))
                                ThrowHelper.ThrowInvalidOperationException("Raw XML fragment attribute name length quota exceeded.");

                            if (resolver is null)
                            {
                                if (attrName.IndexOf((byte)':') >= 0)
                                    InvalidFragment();
                            }
                            else
                            {
                                int attrNameOffset = checked((int)reader.TokenStartIndex);
                                ValidateQNameUtf8(
                                    attrName,
                                    attrNameOffset,
                                    fourthEdition,
                                    out int pOff,
                                    out int pLen,
                                    out int lOff,
                                    out int lLen);

                                ReadOnlySpan<byte> prefix = pLen == 0 ? default : wrapped.AsSpan(pOff, pLen);
                                ReadOnlySpan<byte> local = wrapped.AsSpan(lOff, lLen);
                                if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(prefix, local, out ReadOnlySpan<byte> declaredPrefix))
                                {
                                    DeclareFromAttribute(resolver, declaredPrefix, reader.ValueSpan, reader.ValueIsEscaped, unescapeStack);
                                }
                                else
                                {
                                    if (pendingAttrs is null || pendingAttrCount == pendingAttrs.Length)
                                    {
                                        int nextSize = pendingAttrs is null ? 16 : checked(pendingAttrs.Length * 2);
                                        AttrQNameSlice[] grown = ArrayPool<AttrQNameSlice>.Shared.Rent(nextSize);
                                        if (pendingAttrs is not null)
                                        {
                                            pendingAttrs.AsSpan(0, pendingAttrCount).CopyTo(grown);
                                            ArrayPool<AttrQNameSlice>.Shared.Return(pendingAttrs);
                                        }
                                        pendingAttrs = grown;
                                    }
                                    pendingAttrs[pendingAttrCount++] = new AttrQNameSlice(pOff, pLen, lOff, lLen);
                                }
                            }
                            break;
                        }

                        case XmlTokenType.EndElement:
                            resolver?.PopScope();
                            break;

                        case XmlTokenType.Comment:
                        case XmlTokenType.CData:
                            if (!lexicalMode)
                                ThrowHelper.ThrowInvalidOperationException("Lexical mode is required for comments, processing instructions, or CDATA in raw XML fragments.");
                            break;

                        case XmlTokenType.ProcessingInstruction:
                            if (!lexicalMode)
                                ThrowHelper.ThrowInvalidOperationException("Lexical mode is required for comments, processing instructions, or CDATA in raw XML fragments.");
                            if (ExceedsUtf16NameLength(reader.NameSpan, maxNameLength))
                                ThrowHelper.ThrowInvalidOperationException("Raw XML fragment processing instruction target length quota exceeded.");
                            if (reader.NameSpan.IndexOf((byte)':') >= 0)
                                InvalidFragment();
                            break;

                        case XmlTokenType.XmlDeclaration:
                            InvalidFragment();
                            break;
                    }
                }

                if (!closed)
                    InvalidFragment();
            }
            catch (XmlProcessingException ex) when (ex.FailureKind is
                XmlProcessingFailureKind.MaxDepthExceeded or
                XmlProcessingFailureKind.MaxAttributesExceeded or
                XmlProcessingFailureKind.MaxNameLengthExceeded)
            {
                ThrowHelper.ThrowInvalidOperationException(ex.Message);
            }
            catch (FormatException ex)
            {
                throw new XmlProcessingException(ex.Message, ex);
            }
            catch (NotSupportedException ex)
            {
                throw new XmlProcessingException(ex.Message, ex);
            }
        }
        finally
        {
            if (pendingAttrs is not null)
                ArrayPool<AttrQNameSlice>.Shared.Return(pendingAttrs);
            resolver?.Dispose();
            Array.Clear(wrapped, 0, totalLen);
            ArrayPool<byte>.Shared.Return(wrapped);
        }
    }

    private static void SeedResolverFromScope(Utf8XmlNamespaceResolver resolver, Utf8XmlNamespaceScope scope)
    {
        resolver.PushScope();
        Span<byte> prefixStack = stackalloc byte[64];
        Span<byte> uriStack = stackalloc byte[256];
        foreach (KeyValuePair<string, string> binding in scope.RawBindings())
        {
            byte[]? rentedPrefix = null;
            byte[]? rentedUri = null;
            try
            {
                int pCount = binding.Key.Length == 0 ? 0 : Encoding.UTF8.GetByteCount(binding.Key);
                scoped Span<byte> pSpan = pCount == 0
                    ? default
                    : pCount <= prefixStack.Length
                        ? prefixStack[..pCount]
                        : (rentedPrefix = ArrayPool<byte>.Shared.Rent(pCount)).AsSpan(0, pCount);
                if (pCount > 0)
                    Encoding.UTF8.GetBytes(binding.Key, pSpan);

                int uCount = binding.Value.Length == 0 ? 0 : Encoding.UTF8.GetByteCount(binding.Value);
                scoped Span<byte> uSpan = uCount == 0
                    ? default
                    : uCount <= uriStack.Length
                        ? uriStack[..uCount]
                        : (rentedUri = ArrayPool<byte>.Shared.Rent(uCount)).AsSpan(0, uCount);
                if (uCount > 0)
                    Encoding.UTF8.GetBytes(binding.Value, uSpan);

                resolver.Declare(pSpan, uSpan);
            }
            finally
            {
                if (rentedPrefix is not null) ArrayPool<byte>.Shared.Return(rentedPrefix);
                if (rentedUri is not null) ArrayPool<byte>.Shared.Return(rentedUri);
            }
        }
    }

    private static void DeclareFromAttribute(
        Utf8XmlNamespaceResolver resolver,
        ReadOnlySpan<byte> declaredPrefix,
        ReadOnlySpan<byte> raw,
        bool valueIsEscaped,
        Span<byte> unescapeStack)
    {
        if (!valueIsEscaped)
        {
            resolver.Declare(declaredPrefix, raw);
            return;
        }

        if (raw.Length <= unescapeStack.Length &&
            Utf8XmlReader.TryUnescapeUtf8(raw, XmlTokenType.Attribute, unescapeStack, out int written))
        {
            resolver.Declare(declaredPrefix, unescapeStack[..written]);
            return;
        }

        int rentedLen = Math.Max(raw.Length, 512);
        byte[] rented = ArrayPool<byte>.Shared.Rent(rentedLen);
        try
        {
            if (!Utf8XmlReader.TryUnescapeUtf8(raw, XmlTokenType.Attribute, rented, out written))
                InvalidFragment();
            resolver.Declare(declaredPrefix, rented.AsSpan(0, written));
        }
        finally
        {
            Array.Clear(rented, 0, Math.Min(rentedLen, rented.Length));
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private static void ValidatePendingStartTag(
        byte[] wrapped,
        Utf8XmlNamespaceResolver resolver,
        int elemPrefixOff,
        int elemPrefixLen,
        AttrQNameSlice[]? pendingAttrs,
        int pendingAttrCount)
    {
        if (elemPrefixLen > 0)
        {
            ReadOnlySpan<byte> elemPrefix = wrapped.AsSpan(elemPrefixOff, elemPrefixLen);
            if (!resolver.TryLookupNamespace(elemPrefix, isAttribute: false, out _))
                InvalidFragment();
        }

        if (pendingAttrCount == 0)
            return;

        resolver.BeginAttributeCheck();
        for (int i = 0; i < pendingAttrCount; i++)
        {
            ref readonly AttrQNameSlice attr = ref pendingAttrs![i];
            ReadOnlySpan<byte> attrNs;
            if (attr.PrefixLength == 0)
            {
                attrNs = default;
            }
            else
            {
                ReadOnlySpan<byte> attrPrefix = wrapped.AsSpan(attr.PrefixOffset, attr.PrefixLength);
                if (!resolver.TryLookupNamespace(attrPrefix, isAttribute: true, out attrNs))
                    InvalidFragment();
            }

            ReadOnlySpan<byte> attrLocal = wrapped.AsSpan(attr.LocalOffset, attr.LocalLength);
            if (!resolver.TryAddExpandedAttribute(attrNs, attrLocal))
                InvalidFragment();
        }
    }

    private static void ValidateQNameUtf8(
        ReadOnlySpan<byte> name,
        int nameOffset,
        bool fourthEdition,
        out int prefixOffset,
        out int prefixLength,
        out int localOffset,
        out int localLength)
    {
        int colon = name.IndexOf((byte)':');
        if (colon < 0)
        {
            prefixOffset = 0;
            prefixLength = 0;
            localOffset = nameOffset;
            localLength = name.Length;
            return;
        }

        // Reject leading ':', trailing ':', or multiple ':' in QName.
        if (colon == 0 || colon == name.Length - 1)
            InvalidFragment();
        ReadOnlySpan<byte> local = name[(colon + 1)..];
        if (local.IndexOf((byte)':') >= 0)
            InvalidFragment();

        // Utf8XmlReader validated that all bytes are XML NameChars; verify the local part begins with NameStartChar.
        if (Rune.DecodeFromUtf8(local, out Rune firstLocal, out _) != OperationStatus.Done ||
            !XmlNameCharacters.IsStart(firstLocal.Value, fourthEdition))
        {
            InvalidFragment();
        }

        prefixOffset = nameOffset;
        prefixLength = colon;
        localOffset = nameOffset + colon + 1;
        localLength = local.Length;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool ExceedsUtf16NameLength(ReadOnlySpan<byte> utf8Name, int maxNameLength) =>
        utf8Name.Length > maxNameLength && Encoding.UTF8.GetCharCount(utf8Name) > maxNameLength;
}
