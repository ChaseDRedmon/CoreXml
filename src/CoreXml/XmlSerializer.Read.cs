using System.Buffers;
using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using CoreXml.Internal.Reader;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Text;

namespace CoreXml;

public static partial class XmlSerializer
{
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Reflection async enumerable read builder is only reached when XmlPropertyInfo.WithAsyncEnumerable<T>() was not supplied by a generated XmlSerializerContext; reflection entrypoints carry RequiresUnreferencedCode.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "Reflection async enumerable read builder is only reached when XmlPropertyInfo.WithAsyncEnumerable<T>() was not supplied by a generated XmlSerializerContext; reflection entrypoints carry RequiresDynamicCode.")]
    private static CollectionShape ResolveReflectionAsyncEnumerableReadShape(Type itemType) =>
        CollectionShape.ResolveAsyncEnumerableReadShape(itemType);

    internal static void ThrowIfReaderFailed(CoreXmlReader reader)
    {
        switch (reader)
        {
            case DepthLimitedXmlReader candidate:
                candidate.ThrowIfFailed();
                break;
            case Internal.Reader.XmlByteReader byteReader:
                byteReader.ThrowIfFailed();
                break;
            default:
                if (reader.ReadState == CoreXmlReadState.Error)
                    ThrowError(reader, "The XML reader is in an error state.");
                if (reader.ReadState == CoreXmlReadState.Closed)
                    ThrowHelper.ThrowInvalidOperationException("The XML reader is closed.");
                break;
        }
    }

    // O(n) SIMD pre-screen for the synchronous byte reader (#490): avoids a full second XML
    // tokenization pass while guaranteeing that any valid XML document requiring StandardXmlReader
    // (non-UTF-8 BOM/encoding, XML 1.1, DTDs, xml:space, or MaxCharactersInDocument) is routed to
    // StandardXmlReader before any user constructors, setters, converters, or callbacks execute.
    internal static bool IsByteReaderEligible(ReadOnlySpan<byte> bytes, XmlSerializerOptions options) =>
        ByteReaderEligible(bytes, options);

    private static bool ByteReaderEligibleCore(ReadOnlySpan<byte> bytes, XmlSerializerOptions options)
    {
        if (options.IsXml11 || bytes.IsEmpty) return false;
        bool utf8Bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        if (!utf8Bom)
        {
            // Defer UTF-16/UTF-32 BOMs, NUL-padded UTF-16/UTF-32 without BOM, and EBCDIC to StandardXmlReader.
            if (bytes[0] is 0x00 or 0x4C ||
                (bytes.Length >= 2 && ((bytes[0] == 0xFF && bytes[1] == 0xFE) ||
                                       (bytes[0] == 0xFE && bytes[1] == 0xFF) ||
                                       bytes[1] == 0x00)))
                return false;
        }

        ReadOnlySpan<byte> payload = utf8Bom ? bytes.Slice(3) : bytes;
        if (payload.IsEmpty || (options.MaxCharactersInDocument < int.MaxValue && payload.Length > options.MaxCharactersInDocument * 3L))
            return false;

        // Validate UTF-8 once via SIMD (XmlByteReader skips repeating Utf8.IsValid via validatedUtf8: true)
        // so invalid UTF-8 defers to StandardXmlReader for exact ParserErrorCode.InvalidEncoding diagnostics.
        if (!System.Text.Unicode.Utf8.IsValid(payload))
            return false;
        if (payload.Length > options.MaxCharactersInDocument &&
            XmlEncoding.CountUtf16Chars(payload) > options.MaxCharactersInDocument)
            return false;

        // Defer DTDs (and any DTD-declared named entities) and xml:space handling to StandardXmlReader.
        if (payload.IndexOf("<!D"u8) >= 0 || payload.IndexOf("xml:space"u8) >= 0)
            return false;

        // Validate any leading XML declaration (version 1.0, UTF-8 encoding, well-formed syntax) in O(1).
        if (payload.Length >= 5 && payload[0] == (byte)'<' && payload[1] == (byte)'?' &&
            (payload[2] | 0x20) == (byte)'x' && (payload[3] | 0x20) == (byte)'m' && (payload[4] | 0x20) == (byte)'l' &&
            (payload.Length == 5 || Internal.Utf8XmlPrimitives.IsXmlSpace(payload[5]) || payload[5] == (byte)'?'))
        {
            if (!IsLeadingXmlDeclarationCompatible(payload, options.XmlEdition == Xml10Edition.Fourth))
                return false;
        }

        return true;
    }

    private static bool IsLeadingXmlDeclarationCompatible(ReadOnlySpan<byte> payload, bool fourthEdition)
    {
        if (payload[2] != (byte)'x' || payload[3] != (byte)'m' || payload[4] != (byte)'l')
            return false;
        int searchLen = Math.Min(payload.Length, 256);
        int closeIdx = payload.Slice(0, searchLen).IndexOf("?>"u8);
        if (closeIdx < 5) return false;
        ReadOnlySpan<byte> s = payload.Slice(5, closeIdx - 5);
        if (!SkipDeclWs(ref s)) return false;
        if (!TryReadDeclPseudoAttr(ref s, "version"u8, out ReadOnlySpan<byte> version))
            return false;
        if (fourthEdition)
        {
            if (!version.SequenceEqual("1.0"u8)) return false;
        }
        else
        {
            if (version.Length < 3 || version[0] != (byte)'1' || version[1] != (byte)'.' ||
                version.Slice(2).ContainsAnyExceptInRange((byte)'0', (byte)'9') ||
                version.SequenceEqual("1.1"u8))
                return false;
        }

        bool hadWs = SkipDeclWs(ref s);
        if (!s.IsEmpty && s[0] == (byte)'e')
        {
            if (!hadWs || !TryReadDeclPseudoAttr(ref s, "encoding"u8, out ReadOnlySpan<byte> enc))
                return false;
            if (enc.Length != 5 ||
                (enc[0] | 0x20) != (byte)'u' || (enc[1] | 0x20) != (byte)'t' ||
                (enc[2] | 0x20) != (byte)'f' || enc[3] != (byte)'-' || enc[4] != (byte)'8')
                return false;
            hadWs = SkipDeclWs(ref s);
        }

        if (!s.IsEmpty && s[0] == (byte)'s')
        {
            if (!hadWs || !TryReadDeclPseudoAttr(ref s, "standalone"u8, out ReadOnlySpan<byte> sd))
                return false;
            if (!sd.SequenceEqual("yes"u8) && !sd.SequenceEqual("no"u8))
                return false;
            SkipDeclWs(ref s);
        }

        return s.IsEmpty;

        static bool SkipDeclWs(ref ReadOnlySpan<byte> span)
        {
            int i = 0;
            while (i < span.Length && Internal.Utf8XmlPrimitives.IsXmlSpace(span[i])) i++;
            if (i == 0) return false;
            span = span.Slice(i);
            return true;
        }

        static bool TryReadDeclPseudoAttr(ref ReadOnlySpan<byte> span, ReadOnlySpan<byte> name, out ReadOnlySpan<byte> value)
        {
            value = default;
            if (!span.StartsWith(name)) return false;
            span = span.Slice(name.Length);
            SkipDeclWs(ref span);
            if (span.IsEmpty || span[0] != (byte)'=') return false;
            span = span.Slice(1);
            SkipDeclWs(ref span);
            if (span.IsEmpty) return false;
            byte quote = span[0];
            if (quote is not ((byte)'"' or (byte)'\'')) return false;
            span = span.Slice(1);
            int close = span.IndexOf(quote);
            if (close < 0) return false;
            value = span.Slice(0, close);
            span = span.Slice(close + 1);
            return true;
        }
    }

    // Shared production binding seam; callers supply prepared options and either an owned reader or a caller-owned CoreXmlReader.
    private static object? ReadRootCore(CoreXmlReader reader, Type type, XmlSerializerOptions options, XmlTypeInfo? rootInfo = null, XmlRootOverride rootOverride = default, bool allowAsyncEnumerable = false)
    {
        ValidateRootContract(options, rootInfo);
        if (XmlTypeInfo.IsAsyncEnumerableType(type) && options.FindConverter(type, rootInfo) is null && options.GetCollection(type).IsAsyncEnumerable)
            ThrowHelper.ThrowNotSupportedException("Deserializing IAsyncEnumerable<T> is not supported. Use DeserializeAsyncEnumerable<T> for root sequences or deserialize into a collection.");
        var root = ResolveRootName(type, options, ref rootInfo, rootOverride);
        ThrowIfReaderFailed(reader);
        VerifySelectedEditionName(root.Name, options);
        bool checkTrailingContent = reader.NodeType == CoreXmlNodeType.None || reader.Depth == 0;
        if (reader.MoveToContent() != CoreXmlNodeType.Element || !string.Equals(reader.LocalName, root.Name, StringComparison.Ordinal) || !string.Equals(reader.NamespaceURI, root.Namespace, StringComparison.Ordinal))
            ThrowError(reader, $"Expected root '{{{root.Namespace}}}{root.Name}'.");
        bool participating = rootInfo?.PolymorphicBase is not null;
        XmlReferenceResolver? refResolver = CreateReferenceResolver(options);
        if (participating)
        {
            if (refResolver is not null && reader.GetAttribute(GetReferenceRefLocalName(options), GetReferenceNamespace(options)) is not null)
                ThrowError(reader, "Unresolved XML reference id.");
            RejectAlternativeDiscriminator(reader, options);
            var token = reader.GetAttribute(GetDiscriminatorLocalName(options), GetDiscriminatorNamespace(options));
            var nil = reader.GetAttribute("nil", Xsi);
            bool isNil = nil is not null && Scalar.ParseBoolean(nil);
            var selected = rootInfo!.PolymorphicBase!;
            if (token is not null)
            {
                if (isNil) ThrowError(reader, "A nil root cannot carry a discriminator.");
                selected = ResolveDiscriminator(reader, rootInfo, token, options);
            }
            else if (!isNil && selected.Type.IsAbstract) ThrowError(reader, "An abstract root requires a discriminator.");
            ValidatePolymorphicConverter(options, selected);
            rootInfo = selected;
            type = selected.Type;
        }
        // Detaching a subtree can duplicate bindings declared by ancestors.
        // Account for this expansion once per operation, including collections.
        long? namespaceBudget = options.MaxCharactersInDocument;
        object? result = ReadElement(reader, ref namespaceBudget, type, options, rootInfo, participating, isOperationRoot: true, defaultElementNamespace: rootOverride.DefaultElementNamespace, refResolver: refResolver, allowAsyncEnumerable: allowAsyncEnumerable, currentDepth: 0);
        ThrowIfReaderFailed(reader);
        if (checkTrailingContent)
        {
            var trailing = reader.MoveToContent();
            ThrowIfReaderFailed(reader);
            if (trailing != CoreXmlNodeType.None) ThrowError(reader, "Content after the root element.");
        }
        return result;
    }

    private static void RejectAlternativeDiscriminator(CoreXmlReader reader, XmlSerializerOptions options)
    {
        if (options.TypeDiscriminatorAttribute is not { } custom) return;
        if (reader.GetAttribute("type", Xsi) is not null ||
            (custom is not { Name: "type", Namespace: XmlTypeInfo.DiscriminatorNamespace } &&
             reader.GetAttribute("type", XmlTypeInfo.DiscriminatorNamespace) is not null))
            ThrowError(reader, "The element carries a different discriminator than the configured attribute.");
    }

    private static XmlTypeInfo ResolveDiscriminator(CoreXmlReader reader, XmlTypeInfo polyInfo, string token, XmlSerializerOptions options)
    {
        if (token.Length == 0) ThrowError(reader, "Unknown root discriminator.");
        if (!options.UseXsiTypeDiscriminator)
        {
            Internal.XmlNameValidation.VerifyFourthEditionNCName(token);
            if (!polyInfo.DerivedTypes!.TryGetValue(token, out var selected))
                ThrowError(reader, "Unknown root discriminator.");
            return selected!;
        }
        string local = token;
        string? ns = null;
        int colon = token.IndexOf(':', StringComparison.Ordinal);
        if (colon >= 0)
        {
            if (colon == 0 || colon == token.Length - 1) ThrowError(reader, "Unknown root discriminator.");
            string prefix = token[..colon];
            local = token[(colon + 1)..];
            Internal.XmlNameValidation.VerifyFourthEditionNCName(prefix);
            Internal.XmlNameValidation.VerifyFourthEditionNCName(local);
            ns = reader.LookupNamespace(prefix) ?? throw Error(reader, "Unknown root discriminator.");
        }
        else
        {
            Internal.XmlNameValidation.VerifyFourthEditionNCName(local);
        }
        if (polyInfo.DerivedTypes!.TryGetValue(local, out var derived) &&
            (ns is null || derived.RootName.Namespace.Length == 0 || string.Equals(ns, derived.RootName.Namespace, StringComparison.Ordinal) || string.Equals(ns, reader.NamespaceURI, StringComparison.Ordinal)))
            return derived;
        var baseInfo = polyInfo.PolymorphicBase!;
        if (!baseInfo.Type.IsAbstract && string.Equals(local, baseInfo.RootName.Name, StringComparison.Ordinal) &&
            (ns is null || baseInfo.RootName.Namespace.Length == 0 || string.Equals(ns, baseInfo.RootName.Namespace, StringComparison.Ordinal) || string.Equals(ns, reader.NamespaceURI, StringComparison.Ordinal)))
            return baseInfo;
        ThrowError(reader, "Unknown root discriminator.");
        return null!;
    }

    internal static bool MatchesExpandedDiscriminator(CoreXmlReader reader, string token, XmlExpandedName target)
    {
        if (token.Length == 0) return false;
        string local = token;
        string? ns = null;
        int colon = token.IndexOf(':', StringComparison.Ordinal);
        if (colon >= 0)
        {
            if (colon == 0 || colon == token.Length - 1) return false;
            string prefix = token[..colon];
            local = token[(colon + 1)..];
            Internal.XmlNameValidation.VerifyFourthEditionNCName(prefix);
            Internal.XmlNameValidation.VerifyFourthEditionNCName(local);
            ns = reader.LookupNamespace(prefix);
            if (ns is null) return false;
        }
        else
        {
            Internal.XmlNameValidation.VerifyFourthEditionNCName(local);
        }
        return string.Equals(local, target.Name, StringComparison.Ordinal) && (ns is null || target.Namespace.Length == 0 || string.Equals(ns, target.Namespace, StringComparison.Ordinal) || string.Equals(ns, reader.NamespaceURI, StringComparison.Ordinal));
    }

    private static bool IsXmlWhitespaceOrEmpty(ReadOnlySpan<char> value) =>
        Internal.XmlCharacterScan.IndexOfNonSpace(value) < 0;

    // Drain this value even after non-S text is detected so late reader faults win.
    // Do not advance: nil and object binding have different next-node error ordering.
    private static bool DrainWhitespaceChunks(CoreXmlReader reader, ref char[]? buffer, bool whitespace = true)
    {
        buffer ??= ArrayPool<char>.Shared.Rent(1024);
        int count;
        while ((count = reader.ReadValueChunk(buffer, 0, buffer.Length)) != 0)
            if (whitespace) whitespace = IsXmlWhitespaceOrEmpty(buffer.AsSpan(0, count));
        return whitespace;
    }

    private static bool ReadNilContentIsXmlWhitespace(CoreXmlReader reader)
    {
        bool empty = reader.IsEmptyElement;
        bool hasContent = reader.Read();
        ThrowIfReaderFailed(reader);
        if (empty) return true;
        bool whitespace = true;
        bool sawCdata = false;
        char[]? buffer = null;
        try
        {
            while (hasContent)
            {
                switch (reader.NodeType)
                {
                    case CoreXmlNodeType.EndElement:
                        // Match ReadElementContentAsString: reader failure past the close wins.
                        reader.Read();
                        ThrowIfReaderFailed(reader);
                        if (sawCdata)
                            ThrowError(reader, "A nil element must not contain CDATA sections.");
                        return whitespace;
                    case CoreXmlNodeType.Element:
                        ThrowError(reader, "A nil element must not contain child elements.");
                        break;
                    case CoreXmlNodeType.CDATA:
                        sawCdata = true;
                        if (reader.CanReadValueChunk)
                            _ = DrainWhitespaceChunks(reader, ref buffer, whitespace: false);
                        else
                            _ = reader.Value;
                        break;
                    case CoreXmlNodeType.Text:
                    case CoreXmlNodeType.Whitespace:
                    case CoreXmlNodeType.SignificantWhitespace:
                        if (reader.CanReadValueChunk)
                            whitespace = DrainWhitespaceChunks(reader, ref buffer, whitespace);
                        else if (whitespace)
                            whitespace = IsXmlWhitespaceOrEmpty(reader.Value);
                        break;
                    case CoreXmlNodeType.Comment:
                    case CoreXmlNodeType.ProcessingInstruction:
                        break;
                    default:
                        ThrowError(reader, "Unexpected node in a nil element.");
                        break;
                }
                // Drain all values and parse later nodes even after finding non-S text or CDATA.
                hasContent = reader.Read();
                ThrowIfReaderFailed(reader);
            }
            ThrowError(reader, "Unexpected end of XML.");
            return false;
        }
        finally
        {
            if (buffer is not null) ArrayPool<char>.Shared.Return(buffer, clearArray: true);
        }
    }

    private static object? ReadElement(CoreXmlReader reader, ref long? namespaceBudget, Type type, XmlSerializerOptions options, XmlTypeInfo? rootInfo, bool participatingRoot = false,
        string? collectionItemName = null, string? collectionItemNamespace = null, bool isOperationRoot = false, XmlConverter? memberConverter = null,
        string? defaultElementNamespace = null, bool allowNil = true, XmlCollectionItemRule[]? collectionItemRules = null, int collectionNestingLevel = 0,
        XmlReferenceResolver? refResolver = null, bool allowAsyncEnumerable = false, CollectionShape? asyncReadShape = null, int currentDepth = 0)
    {
        if (currentDepth >= options.MaxDepth)
            ThrowDepthExceeded(reader, options.MaxDepth);
        var nil = reader.GetAttribute("nil", Xsi);
        bool isNil = nil is not null && Scalar.ParseBoolean(nil);
        bool isDataContractNilRef = isNil &&
            options.PreservesReferences &&
            options.ReferenceHandler is { AllowNilWithRefAttribute: true } &&
            reader.GetAttribute(GetReferenceRefLocalName(options), GetReferenceNamespace(options)) is not null &&
            reader.GetAttribute(GetReferenceIdLocalName(options), GetReferenceNamespace(options)) is null;
        if (isNil && !isDataContractNilRef)
        {
            if (!allowNil)
                ThrowError(reader, "The element does not allow xsi:nil because IsNullable is false.");
            if (options.PreservesReferences &&
                (reader.GetAttribute(GetReferenceIdLocalName(options), GetReferenceNamespace(options)) is not null ||
                 reader.GetAttribute(GetReferenceRefLocalName(options), GetReferenceNamespace(options)) is not null))
                ThrowError(reader, "A nil element cannot carry reference id or ref attributes.");
            if (type.IsValueType && Nullable.GetUnderlyingType(type) is null)
            {
                if (TryResolveUnionInfoNoThrow(type, options, rootInfo, out XmlTypeInfo? nilUnionInfo) && nilUnionInfo is not null)
                    return ReadNilUnion(reader, type, nilUnionInfo, options);
                ThrowError(reader, $"Null cannot represent '{type}'.");
            }
            RejectAlternativeDiscriminator(reader, options);
            if (options.UsesNestedDiscriminator && reader.GetAttribute(GetDiscriminatorLocalName(options), GetDiscriminatorNamespace(options)) is not null)
                ThrowError(reader, "A nil element cannot carry a discriminator.");
            ValidateAttributes(reader, options, allowKey: false, allowNil: true);
            if (!ReadNilContentIsXmlWhitespace(reader)) ThrowError(reader, "A nil element must not contain text.");
            return null;
        }
        var converter = memberConverter ?? options.FindConverter(type, rootInfo);
        if (converter is not null)
        {
            ThrowIfReaderFailed(reader);
            string? convRefId = null;
            if (converter is IDataContractReferenceAwareConverter && refResolver is not null)
            {
                if (TryReadReferenceAttributes(reader, options, out convRefId, out string? convRefTarget))
                {
                    if (convRefTarget is not null)
                        return ResolveAndValidateReferenceElement(reader, convRefTarget, type, options, rootInfo, refResolver, isCollectionOrDictionary: true);
                }
            }
            else if (TryReadReferenceAttributes(reader, options, out _, out _))
            {
                ThrowError(reader, "Custom converter elements do not support reference id or ref attributes.");
            }
            // The built-in snapshot reader owns cursor advancement. A subtree
            // wrapper cannot see inherited prefixes used only in QName values.
            if (converter is Nodes.XmlElementNodeConverter)
                return Nodes.XmlElementNodeConverter.ReadSnapshot(reader, options, ref namespaceBudget, currentDepth);

            // Limit consumption so a converter cannot read sibling elements accidentally.
            object? result;
            string? remainingConvRefId = convRefId;
            var prevReadCtx = s_converterReadContext;
            s_converterReadContext = new ConverterReadContext(refResolver, namespaceBudget, currentDepth, active: true, pendingRefId: convRefId);
            int remainingDepth = options.MaxDepth - currentDepth;
            if (remainingDepth <= 0)
                ThrowDepthExceeded(reader, options.MaxDepth);
            try
            {
                using (var subtree = new CoreXmlSubtreeReader(reader, remainingDepth))
                {
                    subtree.Read();
                    result = converter.ReadCore(subtree, options);
                    ThrowIfReaderFailed(reader);
                    if (!subtree.EOF) ThrowError(subtree, "Converter must consume exactly one complete element.");
                }
                namespaceBudget = s_converterReadContext.NamespaceBudget;
                remainingConvRefId = s_converterReadContext.PendingRefId;
            }
            finally
            {
                s_converterReadContext = prevReadCtx;
            }
            if (remainingConvRefId is not null && result is not null && refResolver is not null)
                AddReferenceChecked(reader, refResolver, remainingConvRefId, result);
            // Successful callbacks and subtree cleanup cannot hide a reader failure.
            ThrowIfReaderFailed(reader);
            reader.Read();
            ThrowIfReaderFailed(reader);
            return result;
        }
        if (Scalar.IsSupported(type))
        {
            ValidateAttributes(reader, options, allowKey: false, allowNil: true);
            Type actualScalar = Nullable.GetUnderlyingType(type) ?? type;
            if (actualScalar == typeof(byte[]) || actualScalar == typeof(Memory<byte>) || actualScalar == typeof(ReadOnlyMemory<byte>))
            {
                return ReadBinaryOrStreamElement(reader, actualScalar, options);
            }
            if (Scalar.IsQualifiedName(actualScalar))
            {
                return ReadQualifiedNameElement(reader, type, options);
            }
            string text = reader.ReadElementContentAsString();
            ThrowIfReaderFailed(reader);
            return Scalar.Parse(text, type);
        }
        if (type == typeof(Stream))
        {
            ValidateAttributes(reader, options, allowKey: false, allowNil: true);
            return ReadBinaryOrStreamElement(reader, typeof(Stream), options);
        }
        string? refId = null;
        if (refResolver is not null && TryReadReferenceAttributes(reader, options, out refId, out string? refTarget))
        {
            Type actualRefCandidate = Nullable.GetUnderlyingType(type) ?? type;
            if (actualRefCandidate.IsValueType)
                ThrowError(reader, "Reference id and ref attributes are not supported on value types.");
            if (refTarget is not null)
            {
                bool isCol = options.GetCollection(type).ItemType is not null;
                return ResolveAndValidateReferenceElement(reader, refTarget, type, options, rootInfo, refResolver, isCol);
            }
        }
        var shape = asyncReadShape ?? options.GetCollection(type);
        if (shape.ItemType is not null)
        {
            if (shape.IsAsyncEnumerable)
            {
                if (!allowAsyncEnumerable || !shape.CanDeserializeAsync)
                    ThrowHelper.ThrowNotSupportedException("Deserializing IAsyncEnumerable<T> is not supported. Use DeserializeAsyncEnumerable<T> for root sequences or deserialize into a collection.");
                if (shape.Create is null)
                    shape = ResolveReflectionAsyncEnumerableReadShape(shape.ItemType);
            }
            if (!shape.IsDictionary && collectionItemName is null && collectionItemRules is null &&
                options.TypeInfoResolver is IDataContractMetadataProvider dcProvider &&
                dcProvider.TryGetCollectionItemInfo(type, shape.ItemType!, out string dcItemName, out string dcItemNs))
            {
                collectionItemName = dcItemName;
                collectionItemNamespace = dcItemNs;
            }
            return ReadCollection(reader, ref namespaceBudget, type, shape, options, rootInfo, collectionItemName: collectionItemName, collectionItemNamespace: collectionItemNamespace, defaultElementNamespace: defaultElementNamespace, collectionItemRules: collectionItemRules, collectionNestingLevel: collectionNestingLevel, refResolver: refResolver, refId: refId, allowAsyncEnumerable: allowAsyncEnumerable, currentDepth: currentDepth);
        }
        if (!participatingRoot && options.UsesNestedDiscriminator && type != typeof(object))
        {
            var token = reader.GetAttribute(GetDiscriminatorLocalName(options), GetDiscriminatorNamespace(options));
            if (token is not null || type.IsAbstract || options.TypeDiscriminatorAttribute is not null)
            {
                Type actualPolyType = Nullable.GetUnderlyingType(type) ?? type;
                var polyCandidate = rootInfo is not null && (rootInfo.Type == type || rootInfo.Type == actualPolyType) ? rootInfo : options.GetTypeInfoCore(actualPolyType);
                if (polyCandidate.IsUnion)
                    return ReadUnion(reader, ref namespaceBudget, polyCandidate, options, defaultElementNamespace, refResolver, refId, allowAsyncEnumerable, currentDepth);
                if (polyCandidate.PolymorphicBase is { } baseInfo)
                {
                    RejectAlternativeDiscriminator(reader, options);
                    var selected = token is not null
                        ? ResolveDiscriminator(reader, polyCandidate, token, options)
                        : !baseInfo.Type.IsAbstract ? baseInfo : throw Error(reader, "An abstract element requires a discriminator.");
                    ValidatePolymorphicConverter(options, selected);
                    rootInfo = selected;
                    type = selected.Type;
                    participatingRoot = true;
                }
                else if (options.UseXsiTypeDiscriminator && token is not null && !MatchesExpandedDiscriminator(reader, token, polyCandidate.RootName))
                {
                    ThrowError(reader, "Unknown root discriminator.");
                }
            }
        }
        return ReadObject(reader, ref namespaceBudget, type, options, rootInfo, participatingRoot, isOperationRoot, defaultElementNamespace: defaultElementNamespace, refResolver: refResolver, refId: refId, allowAsyncEnumerable: allowAsyncEnumerable, currentDepth: currentDepth);
    }

    // Match the streaming reader's inline mask. Passing this value by ref
    // keeps attributes, regular elements and delayed setters on the same mask.
    private struct MemberPresence(int count)
    {
        private ulong _mask;
        private readonly bool[]? _overflow = count > 64 ? new bool[count - 64] : null;

        internal readonly bool this[int index] =>
            index < 64 ? (_mask & (1UL << index)) != 0 : _overflow![index - 64];

        internal void Mark(int index)
        {
            if (index < 64) _mask |= 1UL << index;
            else _overflow![index - 64] = true;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryLookupAttribute(
        Utf8MemberLookup? utf8Lookup,
        XmlByteReader? byteReader,
        Dictionary<(string, string, XmlMemberKind), int> lookup,
        CoreXmlReader reader,
        out int index)
    {
        if (utf8Lookup is not null && byteReader!.TryGetAttributeLocalNameUtf8(out ReadOnlySpan<byte> attrLocalUtf8))
        {
            if (utf8Lookup.TryGetAttribute(attrLocalUtf8, reader.NamespaceURI, out index, out bool needsFallback))
                return true;
            if (!needsFallback)
                return false;
        }
        return lookup.TryGetValue((reader.LocalName, reader.NamespaceURI, XmlMemberKind.Attribute), out index);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryLookupElementFast(
        Utf8MemberLookup? utf8Lookup,
        XmlByteReader? byteReader,
        Dictionary<(string, string, XmlMemberKind), int> lookup,
        CoreXmlReader reader,
        string? defaultElementNamespace,
        out int index)
    {
        if (utf8Lookup is not null && byteReader!.TryGetElementLocalNameUtf8(out ReadOnlySpan<byte> localUtf8))
        {
            string ns = reader.NamespaceURI;
            if (!string.IsNullOrEmpty(defaultElementNamespace))
            {
                if (string.Equals(ns, defaultElementNamespace, StringComparison.Ordinal))
                {
                    if (utf8Lookup.TryGetElement(localUtf8, ns, out index, out bool needsFallback))
                        return true;
                    if (!needsFallback)
                        return utf8Lookup.TryGetElement(localUtf8, string.Empty, out index, out _);
                }
                else if (ns.Length == 0)
                {
                    index = -1;
                    return false;
                }
                else
                {
                    if (utf8Lookup.TryGetElement(localUtf8, ns, out index, out bool needsFallback))
                        return true;
                    if (!needsFallback)
                        return false;
                }
            }
            else
            {
                if (utf8Lookup.TryGetElement(localUtf8, ns, out index, out bool needsFallback))
                    return true;
                if (!needsFallback)
                    return false;
            }
        }
        return TryLookupElement(lookup, reader.LocalName, reader.NamespaceURI, defaultElementNamespace, out index);
    }

    private static bool TryLookupElement(
        Dictionary<(string, string, XmlMemberKind), int> lookup,
        string localName,
        string namespaceUri,
        string? defaultElementNamespace,
        out int index)
    {
        if (!string.IsNullOrEmpty(defaultElementNamespace))
        {
            if (string.Equals(namespaceUri, defaultElementNamespace, StringComparison.Ordinal))
            {
                return lookup.TryGetValue((localName, namespaceUri, XmlMemberKind.Element), out index) ||
                       lookup.TryGetValue((localName, string.Empty, XmlMemberKind.Element), out index);
            }
            if (namespaceUri.Length == 0)
            {
                index = -1;
                return false;
            }
        }
        return lookup.TryGetValue((localName, namespaceUri, XmlMemberKind.Element), out index);
    }

    private static object ReadObject(CoreXmlReader reader, ref long? namespaceBudget, Type type, XmlSerializerOptions options, XmlTypeInfo? rootInfo, bool participatingRoot = false, bool isOperationRoot = false,
        string? ignoredAttributeName = null, string? ignoredAttributeNs = null, string? defaultElementNamespace = null,
        XmlReferenceResolver? refResolver = null, string? refId = null, bool allowAsyncEnumerable = false, int currentDepth = 0)
    {
        if (currentDepth >= options.MaxDepth)
            ThrowDepthExceeded(reader, options.MaxDepth);
        Type actualType = Nullable.GetUnderlyingType(type) ?? type;
        var info = ResolveTypeInfo(actualType, options, rootInfo);
        if (info.IsUnion)
            return ReadUnion(reader, ref namespaceBudget, info, options, defaultElementNamespace, refResolver, refId, allowAsyncEnumerable, currentDepth);
        if (participatingRoot) rootInfo = null;
        _ = isOperationRoot;
        if (info.ConstructorParameterIndices is not null && info.HasOverflowMembers)
            ThrowHelper.ThrowNotSupportedException("Parameterized contracts do not support extension data, wildcards, namespace declarations, or mixed content.");
        if (info.HasPopulateProperties)
        {
            foreach (var property in info.PropertyArray)
                if (property.ObjectCreationHandling == XmlObjectCreationHandling.Populate &&
                    (property.Converter is not null || options.FindConverter(property.PropertyType) is not null))
                    ThrowHelper.ThrowNotSupportedException("Populate cannot bypass a selected list converter.");
        }
        var lookup = options.PropertyNameCaseInsensitive ? info.GetCaseInsensitiveLookup() : info.Lookup;
        var byteReader = reader as XmlByteReader;
        Utf8MemberLookup? utf8Lookup = byteReader is not null
            ? info.GetUtf8MemberLookup(options.PropertyNameCaseInsensitive)
            : null;
        var unmapped = info.UnmappedMemberHandling ?? options.UnmappedMemberHandling;
        var extensionData = info.ExtensionData;
        var wildcards = info.Wildcards;
        if (wildcards is not null && unmapped == XmlUnmappedMemberHandling.Disallow)
            throw new InvalidOperationException("XML wildcards cannot be combined with Disallow.");
        if (extensionData is not null && unmapped == XmlUnmappedMemberHandling.Disallow)
            throw new InvalidOperationException($"Type '{info.Type}' cannot combine [XmlExtensionData] with XmlUnmappedMemberHandling.Disallow.");
        object? value = null;
        object?[]? gathered = null;
        bool trackedConstruction = false;
        if (info.ConstructorParameterIndices is not null) gathered = new object?[info.Properties.Count];
        else
        {
            value = info.CreateObject?.Invoke() ?? throw new NotSupportedException($"'{type}' needs a public parameterless constructor.");
            if (participatingRoot ? value.GetType() != type : !type.IsInstanceOfType(value)) ThrowHelper.ThrowInvalidOperationException("Contract factory produced a different type.");
            AddReferenceChecked(reader, refResolver, refId, value);
            if (refResolver is not null && refId is not null)
            {
                refResolver.BeginReferenceConstruction(value);
                trackedConstruction = true;
            }
        }
        try
        {
        if (value is not null)
            info.OnDeserializing?.Invoke(value);
        bool hasDcDto = false;
        bool hasDcEnum = false;
        bool canUseScalarSlots = gathered is null &&
            (options.Converters.Count == 0 || Internal.ReflectionFastCommon.AreConvertersFastPathCompatible(options, out hasDcDto, out hasDcEnum));
        bool allowDateTimeOffsetSlot = options.Converters.Count == 0 || !hasDcDto;
        bool allowEnumSlot = options.Converters.Count == 0 || !hasDcEnum;
        var assignmentOrder = gathered is null ? null : new List<int>(info.Properties.Count);
        var seen = new MemberPresence(info.PropertyArray.Length);
        int activeUnwrappedAsyncIndex = -1;
        HashSet<int>? closedUnwrappedAsyncIndices = null;
        object? extensionBuffer = null;
        List<Nodes.XmlElementNode>?[]? wildcardElementBuckets = null;
        List<Nodes.XmlAttributeNode>? wildcardAttributes = null;
        Dictionary<string, string>? wildcardOwnerScope = null;
        bool wildcardScopeCaptured = false;
        List<(string LocalName, string Ns, string Value)>? deferredExtensionAttrs = null;
        List<(System.Xml.Linq.XElement Element, bool IsNil)>? deferredExtensionElems = null;
        List<KeyValuePair<string, string>>? capturedNamespaces = null;
        if (reader.MoveToFirstAttribute())
        {
            do
            {
                if (string.Equals(reader.NamespaceURI, Xmlns, StringComparison.Ordinal))
                {
                    if (info.NamespaceDeclarations is not null)
                    {
                        string declPrefix = reader.Prefix.Length == 0 && string.Equals(reader.LocalName, "xmlns", StringComparison.Ordinal)
                            ? string.Empty
                            : reader.LocalName;
                        if (!string.Equals(declPrefix, "xml", StringComparison.Ordinal))
                        {
                            (capturedNamespaces ??= new List<KeyValuePair<string, string>>(4))
                                .Add(new KeyValuePair<string, string>(declPrefix, reader.Value));
                        }
                    }
                    continue;
                }
                if (string.Equals(reader.NamespaceURI, Xsi, StringComparison.Ordinal) && string.Equals(reader.LocalName, "nil", StringComparison.Ordinal)) continue;
                if (options.PreservesReferences && string.Equals(reader.NamespaceURI, GetReferenceNamespace(options), StringComparison.Ordinal) &&
                    string.Equals(reader.LocalName, GetReferenceIdLocalName(options), StringComparison.Ordinal)) continue;
                if (participatingRoot && string.Equals(reader.NamespaceURI, GetDiscriminatorNamespace(options), StringComparison.Ordinal) && string.Equals(reader.LocalName, GetDiscriminatorLocalName(options), StringComparison.Ordinal)) continue;
                if (ignoredAttributeName is not null && string.Equals(reader.LocalName, ignoredAttributeName, StringComparison.Ordinal) && string.Equals(reader.NamespaceURI, ignoredAttributeNs ?? string.Empty, StringComparison.Ordinal)) continue;
                if (TryLookupAttribute(utf8Lookup, byteReader, lookup, reader, out int index))
                {
                    var p = info.PropertyArray[index];
                    if (p.IgnoreCondition == XmlIgnoreCondition.WhenReading)
                    {
                        if (seen[index]) ThrowError(reader, $"Duplicate member '{reader.Name}'.");
                        seen.Mark(index);
                    }
                    else if (gathered is null && p.Set is not null && !seen[index] &&
                             p.GetOrCreateTypedScalarSlot() is { } attrSlot &&
                             attrSlot.TryReadAttribute(reader, value!, p))
                    {
                        seen.Mark(index);
                    }
                    else
                    {
                        object attrVal = Scalar.IsQualifiedName(p.ActualType)
                            ? ParseQualifiedName(reader.Value, p.PropertyType, reader, options)
                            : Scalar.Parse(reader.Value, p.PropertyType);
                        Assign(value, p, attrVal, reader, options, ref seen, index, gathered, assignmentOrder);
                    }
                }
                else if (options.UseXsiTypeDiscriminator && string.Equals(reader.NamespaceURI, Xsi, StringComparison.Ordinal) && string.Equals(reader.LocalName, "type", StringComparison.Ordinal)) continue;
                else if (wildcards?.SetAttributes is not null)
                {
                    if (IsReservedWildcardAttribute(reader.LocalName, reader.NamespaceURI, options)) continue;
                    string attrValue = reader.Value;
                    Dictionary<string, string>? attrBindings = null;
                    if (attrValue.Contains(':', StringComparison.Ordinal))
                    {
                        if (!wildcardScopeCaptured)
                        {
                            wildcardOwnerScope = CaptureWildcardScope(reader, ref namespaceBudget);
                            wildcardScopeCaptured = true;
                        }
                        attrBindings = ExtractReferencedAttributeBindings(attrValue, wildcardOwnerScope);
                    }
                    (wildcardAttributes ??= []).Add(new Nodes.XmlAttributeNode(reader.LocalName, attrValue,
                        reader.NamespaceURI, reader.Prefix, trusted: true) { Bindings = attrBindings });
                }
                else if (extensionData is { CapturesAttributes: true })
                {
                    if (gathered is not null)
                    {
                        deferredExtensionAttrs ??= [];
                        deferredExtensionAttrs.Add((reader.LocalName, reader.NamespaceURI, reader.Value));
                    }
                    else
                    {
                        extensionBuffer ??= extensionData.BeginRead(value!);
                        extensionData.CaptureAttribute(extensionBuffer!, reader.LocalName, reader.NamespaceURI, reader.Value);
                    }
                }
                else Unknown(reader, unmapped);
            } while (reader.MoveToNextAttribute());
            reader.MoveToElement();
        }
        bool empty = reader.IsEmptyElement;
        reader.ReadStartElement();
        ThrowIfReaderFailed(reader);
        if (info.MixedContent is { } mixedContent)
        {
            object? mixedResult = ReadMixedContent(reader, empty, ref namespaceBudget, mixedContent, options, rootInfo, unmapped, defaultElementNamespace, refResolver, allowAsyncEnumerable, currentDepth);
            if (mixedContent.Set is not null)
                mixedContent.Set(value!, mixedResult);
            if (wildcardAttributes is not null)
                wildcards!.SetAttributes!(value!, wildcardAttributes);
            if (capturedNamespaces is not null)
                info.NamespaceDeclarations?.CommitRead(value!, capturedNamespaces);
            for (int i = 0; i < info.PropertyArray.Length; i++)
            {
                var p = info.PropertyArray[i];
                if (p.IsRequired && !seen[i]) ThrowError(reader, $"Required member '{p.Name}' is missing.");
            }
            if (options.ApplyDefaultValuesOnRead && info.HasExplicitDefaultValues)
            {
                for (int i = 0; i < info.PropertyArray.Length; i++)
                {
                    if (seen[i]) continue;
                    var p = info.PropertyArray[i];
                    if (!p.HasDefaultValue || p.IgnoreCondition == XmlIgnoreCondition.WhenReading) continue;
                    if (p.Set is not null)
                    {
                        p.Set(value!, p.DefaultValue);
                        seen.Mark(i);
                    }
                }
            }
            info.OnDeserialized?.Invoke(value!);
            return value!;
        }
        bool streamText = info.TextIndex >= 0 && info.Properties[info.TextIndex].PropertyType == typeof(Stream);
        bool binaryText = info.TextIndex >= 0 && (reader.CanReadBinaryContent || streamText) &&
            info.Properties[info.TextIndex].PropertyType is var textPropType &&
            (textPropType == typeof(byte[]) || textPropType == typeof(Memory<byte>) || textPropType == typeof(ReadOnlyMemory<byte>) || textPropType == typeof(Stream));
        var text = info.TextIndex >= 0 && !binaryText ? new StringBuilder() : null;
        Base64Accumulator binary = default;
        StringBuilder? fallbackBinaryText = null;
        object? xopTextValue = null;
        bool sawBinaryText = false;
        // Keep the first unwrapped member inline. Remaining builders retain
        // their insertion order for the delayed setters at the end of this object.
        int firstIndex = -1;
        (CollectionShape Shape, object Builder)? first = null;
        Dictionary<int, (CollectionShape Shape, object Builder)>? unwrappedBuilders = null;
        Dictionary<int, List<object>>? choiceIdBuilders = null;
        char[]? valueBuffer = null;
        object? preParsedQNameText = null;
        try
        {
            if (!empty)
            {
                while (reader.NodeType != CoreXmlNodeType.EndElement)
                {
                    ThrowIfReaderFailed(reader);
                    if (reader.EOF || reader.NodeType == CoreXmlNodeType.None) ThrowError(reader, "Unexpected end of XML.");
                    if (reader.NodeType == CoreXmlNodeType.Element)
                    {
                        int childDepth = currentDepth + 1;
                        if (childDepth >= options.MaxDepth)
                            ThrowDepthExceeded(reader, options.MaxDepth);
                        if (info.TextIndex >= 0 && IsBinaryOrStreamType(info.Properties[info.TextIndex].PropertyType) && IsXopIncludeElement(reader))
                        {
                            if (xopTextValue is not null)
                                ThrowError(reader, "A binary text element may contain at most one <xop:Include> element.");
                            if (sawBinaryText || (text is not null && !IsXmlWhitespaceOrEmpty(text.ToString())))
                                ThrowError(reader, "A binary text element cannot mix inline Base64 text with <xop:Include>.");
                            Type textActual = info.Properties[info.TextIndex].ActualType;
                            xopTextValue = ReadXopIncludeElementValue(reader, textActual, options);
                            continue;
                        }
                        if (TryLookupElementFast(utf8Lookup, byteReader, lookup, reader, defaultElementNamespace, out int index))
                        {
                            var p = info.PropertyArray[index];
                            if (p.IsUnwrappedCollection)
                            {
                                if (p.IgnoreCondition == XmlIgnoreCondition.WhenReading)
                                {
                                    SkipBounded(reader, childDepth, options.MaxDepth);
                                    seen.Mark(index);
                                }
                                else
                                {
                                    var shape = (allowAsyncEnumerable ? p.AsyncReadShape : null) ??
                                        (p.AsyncEnumeratorFactory is not null
                                            ? throw new NotSupportedException("Deserializing IAsyncEnumerable<T> is not supported. Use DeserializeAsyncEnumerable<T> for root sequences or deserialize into a collection.")
                                            : options.GetCollection(p.PropertyType));
                                    if (shape.ItemType is null || shape.IsDictionary)
                                        ThrowHelper.ThrowNotSupportedException($"Unwrapped collection member '{p.Name}' requires a non-dictionary collection type.");
                                    if (shape.IsAsyncEnumerable)
                                    {
                                        if (!allowAsyncEnumerable || !shape.CanDeserializeAsync)
                                            ThrowHelper.ThrowNotSupportedException("Deserializing IAsyncEnumerable<T> is not supported. Use DeserializeAsyncEnumerable<T> for root sequences or deserialize into a collection.");
                                        if (shape.Create is null)
                                            shape = ResolveReflectionAsyncEnumerableReadShape(shape.ItemType);
                                        if (closedUnwrappedAsyncIndices is not null && closedUnwrappedAsyncIndices.Contains(index))
                                            ThrowHelper.ThrowNotSupportedException($"Interleaved unwrapped IAsyncEnumerable<T> property '{p.Name}' cannot be streamed concurrently during deserialization; use a collection property or wrap each sequence in its own element.");
                                        if (activeUnwrappedAsyncIndex >= 0 && activeUnwrappedAsyncIndex != index)
                                            (closedUnwrappedAsyncIndices ??= []).Add(activeUnwrappedAsyncIndex);
                                        activeUnwrappedAsyncIndex = index;
                                    }
                                    (CollectionShape Shape, object Builder) entry;
                                    if (index == firstIndex && first is { } existing)
                                        entry = existing;
                                    else if (unwrappedBuilders is null || !unwrappedBuilders.TryGetValue(index, out entry))
                                    {
                                        object builder;
                                        if (p.ObjectCreationHandling == XmlObjectCreationHandling.Populate)
                                        {
                                            if (gathered is not null) ThrowHelper.ThrowNotSupportedException("Populate cannot use gathered creation.");
                                            builder = p.Get(value!) ?? throw new NotSupportedException("Populate requires an existing collection instance.");
                                        }
                                        else
                                        {
                                            builder = shape.Create!();
                                        }
                                        entry = (shape, builder);
                                        if (firstIndex < 0)
                                        {
                                            firstIndex = index;
                                            first = entry;
                                        }
                                        else
                                        {
                                            unwrappedBuilders ??= new Dictionary<int, (CollectionShape, object)>();
                                            unwrappedBuilders.Add(index, entry);
                                        }
                                    }
                                    if (p.ChoiceInfo is { } choice)
                                    {
                                        if (!choice.TryMatchRead(reader.LocalName, reader.NamespaceURI, defaultElementNamespace ?? "", options.PropertyNameCaseInsensitive, out XmlChoiceBranch? branch))
                                            ThrowError(reader, $"Unexpected XML choice element '{reader.Name}'.");
                                        object? item = ReadElement(reader, ref namespaceBudget, branch.Type, options, rootInfo, defaultElementNamespace: defaultElementNamespace, allowNil: branch.IsNullable, refResolver: refResolver, allowAsyncEnumerable: allowAsyncEnumerable, currentDepth: childDepth);
                                        if (refResolver is not null && item is not null && TryClassifyHashedOrOrderedCollection(p.PropertyType, entry.Builder.GetType(), out bool unwrappedChoiceCmp))
                                            ValidateHashedOrOrderedKeyOrElement(reader, refResolver, item, unwrappedChoiceCmp, options);
                                        if (shape.Add is { } add) add(entry.Builder, item);
                                        else ((IList)entry.Builder).Add(item);
                                        if (choice.Identifier is not null)
                                        {
                                            choiceIdBuilders ??= new Dictionary<int, List<object>>();
                                            if (!choiceIdBuilders.TryGetValue(index, out List<object>? idList))
                                            {
                                                idList = new List<object>();
                                                choiceIdBuilders.Add(index, idList);
                                            }
                                            idList.Add(branch.IdentifierValue!);
                                        }
                                    }
                                    else
                                    {
                                        object? item = ReadElement(reader, ref namespaceBudget, shape.ItemType!, options, rootInfo, defaultElementNamespace: defaultElementNamespace, refResolver: refResolver, allowAsyncEnumerable: allowAsyncEnumerable, currentDepth: childDepth);
                                        if (refResolver is not null && item is not null && TryClassifyHashedOrOrderedCollection(p.PropertyType, entry.Builder.GetType(), out bool unwrappedCmp))
                                            ValidateHashedOrOrderedKeyOrElement(reader, refResolver, item, unwrappedCmp, options);
                                        if (shape.Add is { } add) add(entry.Builder, item);
                                        else ((IList)entry.Builder).Add(item);
                                    }
                                    if (p.ObjectCreationHandling == XmlObjectCreationHandling.Populate) seen.Mark(index);
                                }
                            }
                            else if (seen[index]) ThrowError(reader, $"Duplicate member '{reader.Name}'.");
                            else if (p.IgnoreCondition == XmlIgnoreCondition.WhenReading)
                            {
                                // Skip through the guarded reader, retaining lexical, depth and quota validation.
                                SkipBounded(reader, childDepth, options.MaxDepth);
                                seen.Mark(index);
                            }
                            else if (p.ObjectCreationHandling == XmlObjectCreationHandling.Populate)
                            {
                                if (gathered is not null) ThrowHelper.ThrowNotSupportedException("Populate cannot use gathered creation.");
                                var nil = reader.GetAttribute("nil", Xsi);
                                if (nil is not null && Scalar.ParseBoolean(nil)) ThrowError(reader, "Populate does not accept nil.");
                                string? popRefId = null;
                                if (refResolver is not null && TryReadReferenceAttributes(reader, options, out popRefId, out string? popRefTarget) && popRefTarget is not null)
                                    ThrowError(reader, "Populate does not accept reference elements.");
                                var target = p.Get(value!);
                                if (target is null || target.GetType() != typeof(List<int>))
                                    ThrowHelper.ThrowNotSupportedException("Populate requires an existing exact List<int>.");
                                string memberNs = p.NamespaceUri.Length == 0 && defaultElementNamespace is not null ? defaultElementNamespace : p.NamespaceUri;
                                string? itemName = p.CollectionItemName ?? (options.UseCollectionPropertyNameAsItemName ? p.Name : null);
                                string? itemNs = p.CollectionItemNamespace ?? (options.UseCollectionPropertyNameAsItemName ? memberNs : null);
                                ReadCollection(reader, ref namespaceBudget, typeof(List<int>), options.GetCollection(typeof(List<int>)), options, rootInfo, target, itemName, itemNs, defaultElementNamespace, p.CollectionItemRules, 0, refResolver, popRefId, currentDepth: childDepth);
                                seen.Mark(index);
                            }
                            else if (p.ChoiceInfo is { } scalarChoice)
                            {
                                if (!scalarChoice.TryMatchRead(reader.LocalName, reader.NamespaceURI, defaultElementNamespace ?? "", options.PropertyNameCaseInsensitive, out XmlChoiceBranch? branch))
                                    ThrowError(reader, $"Unexpected XML choice element '{reader.Name}'.");
                                object? choiceVal = ReadElement(reader, ref namespaceBudget, branch.Type, options, rootInfo, defaultElementNamespace: defaultElementNamespace, allowNil: branch.IsNullable, refResolver: refResolver, allowAsyncEnumerable: allowAsyncEnumerable, currentDepth: childDepth);
                                Assign(value, p, choiceVal, reader, options, ref seen, index, gathered, assignmentOrder);
                                if (value is not null && scalarChoice.Identifier is { Set: not null } idInfo)
                                    idInfo.Set(value, branch.IdentifierValue!);
                            }
                            else if (canUseScalarSlots && p.IsScalar && p.Converter is null && p.Set is not null &&
                                     (allowDateTimeOffsetSlot || p.ActualType != typeof(DateTimeOffset)) &&
                                     (allowEnumSlot || !p.ActualType.IsEnum) &&
                                     p.GetOrCreateTypedScalarSlot() is { } elemSlot &&
                                     elemSlot.TryReadElement(reader, value!, p, options))
                            {
                                seen.Mark(index);
                            }
                            else
                            {
                                string memberNs = p.NamespaceUri.Length == 0 && defaultElementNamespace is not null ? defaultElementNamespace : p.NamespaceUri;
                                string? itemName = p.CollectionItemName ?? (options.UseCollectionPropertyNameAsItemName ? p.Name : null);
                                string? itemNs = p.CollectionItemNamespace ?? (options.UseCollectionPropertyNameAsItemName ? memberNs : null);
                                if (p.AsyncEnumeratorFactory is not null && (!allowAsyncEnumerable || p.AsyncReadShape is null))
                                    ThrowHelper.ThrowNotSupportedException("Deserializing IAsyncEnumerable<T> is not supported. Use DeserializeAsyncEnumerable<T> for root sequences or deserialize into a collection.");
                                Assign(value, p, ReadElement(reader, ref namespaceBudget, p.PropertyType, options, rootInfo, collectionItemName: itemName, collectionItemNamespace: itemNs, memberConverter: p.Converter, defaultElementNamespace: defaultElementNamespace, allowNil: p.IsCollectionNullable, collectionItemRules: p.CollectionItemRules, collectionNestingLevel: 0, refResolver: refResolver, allowAsyncEnumerable: allowAsyncEnumerable, asyncReadShape: allowAsyncEnumerable ? p.AsyncReadShape : null, currentDepth: childDepth), reader, options, ref seen, index, gathered, assignmentOrder);
                            }
                        }
                        else if (wildcards is { HasElements: true })
                        {
                            int bucketIndex = wildcards.MatchElementBucket(reader.LocalName, reader.NamespaceURI, options.PropertyNameCaseInsensitive);
                            if (bucketIndex >= 0)
                            {
                                wildcardElementBuckets ??= new List<Nodes.XmlElementNode>?[wildcards.ElementBuckets.Length];
                                (wildcardElementBuckets[bucketIndex] ??= []).Add(Nodes.XmlElementNodeConverter.ReadSnapshot(
                                    reader, options, ref namespaceBudget, childDepth));
                            }
                            else
                            {
                                Unknown(reader, unmapped);
                                SkipBounded(reader, childDepth, options.MaxDepth);
                            }
                        }
                        else if (extensionData is not null)
                        {
                            var xe = XmlExtensionDataInfo.ReadXElement(reader, childDepth, options.MaxDepth, out bool isNil);
                            ThrowIfReaderFailed(reader);
                            if (gathered is not null)
                            {
                                deferredExtensionElems ??= [];
                                deferredExtensionElems.Add((xe, isNil));
                            }
                            else
                            {
                                extensionBuffer ??= extensionData.BeginRead(value!);
                                extensionData.CaptureElement(extensionBuffer!, xe, isNil);
                            }
                        }
                        else { Unknown(reader, unmapped); SkipBounded(reader, childDepth, options.MaxDepth); }
                    }
                    else
                    {
                        if (reader.NodeType is CoreXmlNodeType.Text or CoreXmlNodeType.CDATA or CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace)
                        {
                            if (xopTextValue is not null)
                            {
                                if (reader.NodeType is CoreXmlNodeType.Text or CoreXmlNodeType.CDATA && !IsXmlWhitespaceOrEmpty(reader.Value))
                                    ThrowError(reader, "Unexpected text alongside <xop:Include>.");
                                reader.Read();
                                ThrowIfReaderFailed(reader);
                                continue;
                            }
                            if (binaryText)
                            {
                                if (reader.NodeType is CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace ||
                                    IsXmlWhitespaceOrEmpty(reader.Value))
                                {
                                    reader.Read();
                                    ThrowIfReaderFailed(reader);
                                    continue;
                                }
                                sawBinaryText = true;
                                if (reader.CanReadBinaryContent)
                                {
                                    binary.ReadContent(reader);
                                    ThrowIfReaderFailed(reader);
                                    continue;
                                }
                                fallbackBinaryText ??= new StringBuilder();
                                fallbackBinaryText.Append(reader.Value);
                                reader.Read();
                                ThrowIfReaderFailed(reader);
                                continue;
                            }
                            if (text is not null && reader.NodeType == CoreXmlNodeType.Text &&
                                reader.CanReadValueChunk)
                            {
                                // Consume the current text value through the reader's guarded chunk path.
                                valueBuffer ??= ArrayPool<char>.Shared.Rent(1024);
                                int count;
                                while ((count = reader.ReadValueChunk(valueBuffer, 0, valueBuffer.Length)) != 0)
                                    text.Append(valueBuffer, 0, count);
                            }
                            else if (text is not null) text.Append(reader.Value);
                            else if (!(reader.CanReadValueChunk
                                ? DrainWhitespaceChunks(reader, ref valueBuffer)
                                : IsXmlWhitespaceOrEmpty(reader.Value)))
                                ThrowError(reader, "Unexpected text in an object element.");
                        }
                        if (!reader.Read())
                        {
                            ThrowIfReaderFailed(reader);
                            ThrowError(reader, "Unexpected end of XML.");
                        }
                        ThrowIfReaderFailed(reader);
                    }
                }
                ThrowIfReaderFailed(reader);
                if (text is not null && Scalar.IsQualifiedName(info.Properties[info.TextIndex].ActualType))
                {
                    preParsedQNameText = ParseQualifiedName(text.ToString(), info.Properties[info.TextIndex].PropertyType, reader, options);
                }
                reader.ReadEndElement();
                ThrowIfReaderFailed(reader);
            }
            if (first is { } single && info.PropertyArray[firstIndex].ObjectCreationHandling != XmlObjectCreationHandling.Populate)
            {
                var firstProp = info.PropertyArray[firstIndex];
                object finalized = single.Shape.Complete is { } complete ? complete(single.Builder) : single.Builder;
                Assign(value, firstProp, finalized, reader, options, ref seen, firstIndex, gathered, assignmentOrder);
                if (value is not null && choiceIdBuilders is not null && choiceIdBuilders.TryGetValue(firstIndex, out List<object>? firstIds) &&
                    firstProp.ChoiceInfo?.Identifier is { Set: not null, CompleteCollection: not null } firstIdInfo)
                {
                    firstIdInfo.Set(value, firstIdInfo.CompleteCollection(firstIds));
                }
            }
            if (unwrappedBuilders is not null)
            {
                foreach (var (index, (shape, builder)) in unwrappedBuilders)
                {
                    var p = info.Properties[index];
                    if (p.ObjectCreationHandling == XmlObjectCreationHandling.Populate) continue;
                    object finalized = shape.Complete is { } complete ? complete(builder) : builder;
                    Assign(value, p, finalized, reader, options, ref seen, index, gathered, assignmentOrder);
                    if (value is not null && choiceIdBuilders is not null && choiceIdBuilders.TryGetValue(index, out List<object>? ids) &&
                        p.ChoiceInfo?.Identifier is { Set: not null, CompleteCollection: not null } idInfo)
                    {
                        idInfo.Set(value, idInfo.CompleteCollection(ids));
                    }
                }
            }
            if (xopTextValue is not null)
            {
                var p = info.Properties[info.TextIndex];
                Assign(value, p, xopTextValue, reader, options, ref seen, info.TextIndex, gathered, assignmentOrder);
            }
            else if (binaryText)
            {
                var p = info.Properties[info.TextIndex];
                byte[] decoded = fallbackBinaryText is not null
                    ? Convert.FromBase64String(fallbackBinaryText.ToString())
                    : binary.ToArray();
                object content;
                if (p.PropertyType == typeof(Stream)) content = new MemoryStream(decoded, writable: false);
                else if (p.PropertyType == typeof(byte[])) content = decoded;
                else if (p.PropertyType == typeof(Memory<byte>)) content = new Memory<byte>(decoded);
                else content = new ReadOnlyMemory<byte>(decoded);
                Assign(value, p, content, reader, options, ref seen, info.TextIndex, gathered, assignmentOrder);
            }
            else if (text is not null)
            {
                var p = info.Properties[info.TextIndex];
                // Empty text is a present value, including an empty string.
                object? content = preParsedQNameText ?? (text.Length == 0 && Nullable.GetUnderlyingType(p.PropertyType) is not null
                    ? null
                    : Scalar.IsQualifiedName(p.ActualType)
                        ? ParseQualifiedName(text.ToString(), p.PropertyType, reader, options)
                        : Scalar.Parse(text.ToString(), p.PropertyType));
                Assign(value, p, content, reader, options, ref seen, info.TextIndex, gathered, assignmentOrder);
            }
        }
        finally
        {
            binary.Dispose();
            if (valueBuffer is not null) ArrayPool<char>.Shared.Return(valueBuffer, clearArray: true);
        }
        if (info.HasRequiredProperties)
        {
            for (int i = 0; i < info.PropertyArray.Length; i++)
                if (info.PropertyArray[i].IsRequired && !seen[i]) ThrowError(reader, $"Required member '{info.PropertyArray[i].Name}' is missing.");
        }
        if (options.RespectRequiredConstructorParameters)
            foreach (int index in info.RequiredConstructorParameterIndices)
                if (!seen[index]) ThrowError(reader, $"Required constructor parameter member '{info.Properties[index].Name}' is missing.");
        if (options.ApplyDefaultValuesOnRead && info.HasExplicitDefaultValues)
        {
            var props = info.PropertyArray;
            var ctorIndices = info.ConstructorParameterIndices;
            for (int i = 0; i < props.Length; i++)
            {
                if (seen[i]) continue;
                var p = props[i];
                if (!p.HasDefaultValue || p.IgnoreCondition == XmlIgnoreCondition.WhenReading) continue;
                if (gathered is not null)
                {
                    bool isCtorParam = ctorIndices is not null && ctorIndices.Contains(i);
                    if (isCtorParam || p.Set is not null)
                    {
                        gathered[i] = p.DefaultValue;
                        if (!isCtorParam) assignmentOrder!.Add(i);
                        seen.Mark(i);
                    }
                }
                else if (p.Set is not null)
                {
                    p.Set(value!, p.DefaultValue);
                    seen.Mark(i);
                }
            }
        }
        if (gathered is not null)
        {
            var indices = info.ConstructorParameterIndices!;
            var arguments = new object?[indices.Length];
            for (int i = 0; i < indices.Length; i++)
                arguments[i] = seen[indices[i]] ? gathered[indices[i]] : info.ConstructorParameterDefaults[i];
            // The creator may retain this array, including when it throws. Never pool, clear or reuse it.
            value = info.CreateObjectWithArgs!(arguments);
            if (value is null || !type.IsInstanceOfType(value)) ThrowHelper.ThrowInvalidOperationException("Contract factory produced a null or different type.");
            AddReferenceChecked(reader, refResolver, refId, value);
            if (refResolver is not null && refId is not null)
            {
                refResolver.BeginReferenceConstruction(value);
                trackedConstruction = true;
            }
            info.OnDeserializing?.Invoke(value);
            foreach (int index in assignmentOrder!)
                if (!indices.Contains(index)) info.Properties[index].Set!(value, gathered[index]);
            if (extensionData is not null && (deferredExtensionAttrs is not null || deferredExtensionElems is not null))
            {
                extensionBuffer = extensionData.BeginRead(value);
                if (deferredExtensionAttrs is not null)
                {
                    foreach (var attr in deferredExtensionAttrs)
                        extensionData.CaptureAttribute(extensionBuffer!, attr.LocalName, attr.Ns, attr.Value);
                }
                if (deferredExtensionElems is not null)
                {
                    foreach (var elem in deferredExtensionElems)
                        extensionData.CaptureElement(extensionBuffer!, elem.Element, elem.IsNil);
                }
            }
        }
        extensionData?.CommitRead(value!, extensionBuffer);
        info.NamespaceDeclarations?.CommitRead(value!, capturedNamespaces);
        if (wildcardAttributes is not null) wildcards!.SetAttributes!(value!, wildcardAttributes);
        if (wildcardElementBuckets is not null)
        {
            XmlWildcardElementBucket[] buckets = wildcards!.ElementBuckets;
            for (int i = 0; i < buckets.Length; i++)
            {
                if (wildcardElementBuckets[i] is { } capturedList)
                    buckets[i].Set(value!, capturedList);
            }
        }
        info.OnDeserialized?.Invoke(value!);
        return value!;
        }
        finally
        {
            if (trackedConstruction)
                refResolver!.EndReferenceConstruction(value!);
        }
    }

    private static void Assign(object? target, XmlPropertyInfo property, object? value, CoreXmlReader reader, XmlSerializerOptions options, ref MemberPresence seen, int index, object?[]? gathered = null, List<int>? assignmentOrder = null)
    {
        if (seen[index]) ThrowError(reader, $"Duplicate member '{property.Name}'.");
        if (value is null && options.RespectNullableAnnotations && !property.IsSetNullable)
            ThrowError(reader, $"Member '{property.Name}' does not allow a null input.");
        if (gathered is not null) { gathered[index] = value; assignmentOrder!.Add(index); seen.Mark(index); return; }
        if (property.Set is null) ThrowHelper.ThrowNotSupportedException($"'{property.Name}' has no public setter; populate semantics are not yet supported.");
        property.Set(target!, value);
        seen.Mark(index);
    }

    private static object ReadMixedContent(
        CoreXmlReader reader,
        bool empty,
        ref long? namespaceBudget,
        XmlMixedContentInfo mixedContent,
        XmlSerializerOptions options,
        XmlTypeInfo? rootInfo,
        XmlUnmappedMemberHandling unmapped,
        string? defaultElementNamespace,
        XmlReferenceResolver? refResolver,
        bool allowAsyncEnumerable,
        int currentDepth = 0)
    {
        object builder = mixedContent.CreateBuilder();
        if (empty)
            return mixedContent.CompleteBuilder(builder);

        string? singleText = null;
        StringBuilder? textBuilder = null;
        char[]? valueBuffer = null;

        try
        {
            while (reader.NodeType != CoreXmlNodeType.EndElement)
            {
                ThrowIfReaderFailed(reader);
                switch (reader.NodeType)
                {
                    case CoreXmlNodeType.Text:
                    case CoreXmlNodeType.Whitespace:
                    case CoreXmlNodeType.SignificantWhitespace:
                    {
                        if (reader.NodeType == CoreXmlNodeType.Text && reader.CanReadValueChunk)
                        {
                            valueBuffer ??= ArrayPool<char>.Shared.Rent(1024);
                            int count;
                            while ((count = reader.ReadValueChunk(valueBuffer, 0, valueBuffer.Length)) != 0)
                                AppendPendingTextSpan(valueBuffer.AsSpan(0, count), ref singleText, ref textBuilder);
                        }
                        else
                        {
                            AppendPendingText(reader.Value, ref singleText, ref textBuilder);
                        }
                        AdvanceRequired(reader);
                        break;
                    }

                    case CoreXmlNodeType.CDATA:
                    {
                        string cdata = reader.Value;
                        if (mixedContent.Kind == XmlMixedContentKind.NodeList)
                        {
                            FlushPendingText(builder, mixedContent, ref singleText, ref textBuilder);
                            mixedContent.AddItem(builder, new Nodes.XmlCDataNode(cdata, trusted: true));
                        }
                        else
                        {
                            AppendPendingText(cdata, ref singleText, ref textBuilder);
                        }
                        AdvanceRequired(reader);
                        break;
                    }

                    case CoreXmlNodeType.Comment:
                    {
                        if (mixedContent.Kind == XmlMixedContentKind.NodeList)
                        {
                            FlushPendingText(builder, mixedContent, ref singleText, ref textBuilder);
                            mixedContent.AddItem(builder, new Nodes.XmlCommentNode(reader.Value, trusted: true));
                        }
                        AdvanceRequired(reader);
                        break;
                    }

                    case CoreXmlNodeType.ProcessingInstruction:
                    {
                        if (mixedContent.Kind == XmlMixedContentKind.NodeList)
                        {
                            FlushPendingText(builder, mixedContent, ref singleText, ref textBuilder);
                            mixedContent.AddItem(builder, new Nodes.XmlProcessingInstructionNode(reader.Name, reader.Value, trusted: true));
                        }
                        AdvanceRequired(reader);
                        break;
                    }

                    case CoreXmlNodeType.Element:
                    {
                        int childDepth = currentDepth + 1;
                        if (childDepth >= options.MaxDepth)
                            ThrowDepthExceeded(reader, options.MaxDepth);
                        FlushPendingText(builder, mixedContent, ref singleText, ref textBuilder);
                        if (mixedContent.Kind == XmlMixedContentKind.NodeList)
                        {
                            Nodes.XmlElementNode snapshot = Nodes.XmlElementNodeConverter.ReadSnapshot(reader, options, ref namespaceBudget, childDepth);
                            mixedContent.AddItem(builder, snapshot);
                        }
                        else if (mixedContent.TryMatchRead(reader.LocalName, reader.NamespaceURI, defaultElementNamespace, options.PropertyNameCaseInsensitive, out XmlChoiceBranch? branch))
                        {
                            object? child = ReadElement(reader, ref namespaceBudget, branch!.Type, options, rootInfo,
                                defaultElementNamespace: defaultElementNamespace, allowNil: branch.IsNullable,
                                refResolver: refResolver, allowAsyncEnumerable: allowAsyncEnumerable, currentDepth: childDepth);
                            if (child is not null)
                                mixedContent.AddItem(builder, child);
                        }
                        else if (mixedContent.AllowsAnyElement)
                        {
                            Nodes.XmlElementNode snapshot = Nodes.XmlElementNodeConverter.ReadSnapshot(reader, options, ref namespaceBudget, childDepth);
                            mixedContent.AddItem(builder, snapshot);
                        }
                        else
                        {
                            Unknown(reader, unmapped);
                            SkipBounded(reader, childDepth, options.MaxDepth);
                        }
                        break;
                    }

                    default:
                        AdvanceRequired(reader);
                        break;
                }
            }
        }
        finally
        {
            if (valueBuffer is not null) ArrayPool<char>.Shared.Return(valueBuffer, clearArray: true);
        }

        ThrowIfReaderFailed(reader);
        FlushPendingText(builder, mixedContent, ref singleText, ref textBuilder);
        reader.ReadEndElement();
        ThrowIfReaderFailed(reader);
        return mixedContent.CompleteBuilder(builder);
    }

    private static void AppendPendingTextSpan(ReadOnlySpan<char> chunk, ref string? singleText, ref StringBuilder? textBuilder)
    {
        if (chunk.IsEmpty) return;
        if (textBuilder is not null)
        {
            textBuilder.Append(chunk);
        }
        else if (singleText is null)
        {
            singleText = new string(chunk);
        }
        else
        {
            textBuilder = new StringBuilder(singleText.Length + chunk.Length);
            textBuilder.Append(singleText);
            textBuilder.Append(chunk);
            singleText = null;
        }
    }

    private static void AdvanceRequired(CoreXmlReader reader)
    {
        if (!reader.Read())
        {
            ThrowIfReaderFailed(reader);
            ThrowError(reader, "Unexpected end of XML.");
        }
        ThrowIfReaderFailed(reader);
    }

    private static void AppendPendingText(string chunk, ref string? singleText, ref StringBuilder? textBuilder)
    {
        if (chunk.Length == 0) return;
        if (textBuilder is not null)
        {
            textBuilder.Append(chunk);
        }
        else if (singleText is null)
        {
            singleText = chunk;
        }
        else
        {
            textBuilder = new StringBuilder(singleText.Length + chunk.Length);
            textBuilder.Append(singleText);
            textBuilder.Append(chunk);
            singleText = null;
        }
    }

    private static void FlushPendingText(object builder, XmlMixedContentInfo mixedContent, ref string? singleText, ref StringBuilder? textBuilder)
    {
        string? value = null;
        if (textBuilder is not null)
        {
            value = textBuilder.ToString();
            textBuilder.Clear();
            textBuilder = null;
        }
        else if (singleText is not null)
        {
            value = singleText;
            singleText = null;
        }
        if (value is not null && value.Length > 0)
        {
            mixedContent.AddItem(builder, mixedContent.Kind == XmlMixedContentKind.NodeList
                ? new Nodes.XmlTextNode(value, trusted: true)
                : value);
        }
    }

    private static object ReadCollection(CoreXmlReader reader, ref long? namespaceBudget, Type collectionType, CollectionShape shape, XmlSerializerOptions options, XmlTypeInfo? rootInfo, object? existing = null,
        string? collectionItemName = null, string? collectionItemNamespace = null, string? defaultElementNamespace = null,
        XmlCollectionItemRule[]? collectionItemRules = null, int collectionNestingLevel = 0,
        XmlReferenceResolver? refResolver = null, string? refId = null, bool allowAsyncEnumerable = false, int currentDepth = 0)
    {
        if (currentDepth >= options.MaxDepth)
            ThrowDepthExceeded(reader, options.MaxDepth);
        ValidateAttributes(reader, options, allowKey: false, allowNil: true, allowRefId: refResolver is not null && refId is not null);
        var target = existing ?? shape.Create!();
        bool trackedConstruction = false;
        if (shape.Complete is null)
        {
            AddReferenceChecked(reader, refResolver, refId, target);
            if (refResolver is not null && refId is not null)
            {
                refResolver.BeginReferenceConstruction(target);
                trackedConstruction = true;
            }
        }
        try
        {
        bool requiresComparison = false;
        bool isHashedOrOrdered = !shape.IsDictionary && refResolver is not null &&
            TryClassifyHashedOrOrderedCollection(collectionType, target.GetType(), out requiresComparison);
        bool isOrderedDict = shape.IsDictionary && refResolver is not null &&
            (IsOrderedDictionaryType(collectionType) || IsOrderedDictionaryType(target.GetType()));
        bool empty = reader.IsEmptyElement;
        bool canUseFastStringDictReader =
            !empty &&
            shape.IsDictionary &&
            currentDepth + 2 < options.MaxDepth &&
            defaultElementNamespace is null &&
            refResolver is null &&
            !options.PreservesReferences &&
            options.FindConverter(shape.ItemType!) is null &&
            (shape.ItemType != typeof(byte[]) || (options.XopResolver is null && reader.XopResolver is null));
        if (canUseFastStringDictReader &&
            shape.ReadRawStringKeyedDictionaryEntries is { } rawDictReader &&
            reader is XmlByteReader rawByteReader &&
            rawByteReader.CanReadRawUnqualifiedDictionaryEntries)
        {
            rawDictReader(rawByteReader, target);
        }
        reader.ReadStartElement();
        ThrowIfReaderFailed(reader);
        if (!empty)
        {
            while (true)
            {
                CoreXmlNodeType content = reader.MoveToContent();
                ThrowIfReaderFailed(reader);
                if (content == CoreXmlNodeType.EndElement)
                    break;
                if (content != CoreXmlNodeType.Element) ThrowError(reader, "Expected a collection item.");
                int itemDepth = currentDepth + 1;
                if (itemDepth >= options.MaxDepth)
                    ThrowDepthExceeded(reader, options.MaxDepth);
                if (shape.IsDictionary)
                {
                    if (!string.Equals(reader.LocalName, "Entry", StringComparison.Ordinal) || reader.NamespaceURI.Length != 0)
                    {
                        Unknown(reader, options);
                        SkipBounded(reader, itemDepth, options.MaxDepth);
                        continue;
                    }
                    var key = reader.GetAttribute("key") ?? throw Error(reader, "A dictionary entry needs a key attribute.");
                    if (reader.AttributeCount != 1 || options.PreservesReferences)
                        ValidateAttributes(reader, options, allowKey: true, allowNil: false);
                    if (canUseFastStringDictReader &&
                        shape.TryReadTypedStringDictionaryEntry is { } typedEntryReader &&
                        typedEntryReader(reader, target, key, options))
                    {
                        continue;
                    }
                    Type keyType = shape.KeyType ?? typeof(string);
                    object parsedKey = keyType == typeof(string)
                        ? key
                        : Scalar.IsQualifiedName(keyType)
                            ? ParseQualifiedName(key, keyType, reader, options)
                            : Scalar.Parse(key, keyType);
                    if (refResolver is not null)
                        ValidateHashedOrOrderedKeyOrElement(reader, refResolver, parsedKey, isOrderedDict, options);
                    var dictionary = (IDictionary)target;
                    if (dictionary.Contains(parsedKey)) ThrowError(reader, "Duplicate dictionary key.");
                    if (reader.IsEmptyElement) ThrowError(reader, "A dictionary entry needs one Value element.");
                    reader.ReadStartElement();
                    ThrowIfReaderFailed(reader);
                    CoreXmlNodeType valueNode = reader.MoveToContent();
                    ThrowIfReaderFailed(reader);
                    if (valueNode != CoreXmlNodeType.Element || !string.Equals(reader.LocalName, "Value", StringComparison.Ordinal) || reader.NamespaceURI.Length != 0)
                        ThrowError(reader, "A dictionary entry needs one Value element.");
                    object? item = ReadElement(reader, ref namespaceBudget, shape.ItemType!, options, rootInfo, defaultElementNamespace: defaultElementNamespace, refResolver: refResolver, allowAsyncEnumerable: allowAsyncEnumerable, currentDepth: itemDepth + 1);
                    CoreXmlNodeType endNode = reader.MoveToContent();
                    ThrowIfReaderFailed(reader);
                    if (endNode != CoreXmlNodeType.EndElement) ThrowError(reader, "A dictionary entry needs exactly one Value.");
                    reader.ReadEndElement();
                    ThrowIfReaderFailed(reader);
                    dictionary.Add(parsedKey, item);
                }
                else
                {
                    if (!TryMatchCollectionItemForRead(reader.LocalName, reader.NamespaceURI, shape.ItemType!,
                        collectionItemName, collectionItemNamespace, collectionItemRules, collectionNestingLevel, options,
                        out Type targetItemType, out bool itemAllowNil))
                    {
                        Unknown(reader, options);
                        SkipBounded(reader, itemDepth, options.MaxDepth);
                        continue;
                    }
                    var item = ReadElement(reader, ref namespaceBudget, targetItemType, options, rootInfo,
                        defaultElementNamespace: defaultElementNamespace, allowNil: itemAllowNil,
                        collectionItemRules: collectionItemRules, collectionNestingLevel: collectionNestingLevel + 1, refResolver: refResolver, allowAsyncEnumerable: allowAsyncEnumerable, currentDepth: itemDepth);
                    if (isHashedOrOrdered && item is not null)
                        ValidateHashedOrOrderedKeyOrElement(reader, refResolver!, item, requiresComparison, options);
                    if (shape.Add is { } add) add(target, item);
                    else ((IList)target).Add(item);
                }
            }
            reader.ReadEndElement();
            ThrowIfReaderFailed(reader);
        }
        if (shape.Complete is { } complete)
        {
            object finalized = complete(target);
            AddReferenceChecked(reader, refResolver, refId, finalized);
            return finalized;
        }
        return target;
        }
        finally
        {
            if (trackedConstruction)
                refResolver!.EndReferenceConstruction(target);
        }
    }

    internal static void ValidateScalarElementAttributes(CoreXmlReader reader, XmlSerializerOptions options) =>
        ValidateAttributes(reader, options, allowKey: false, allowNil: true);

    internal static void ConsumeValidatedNilValueElement(CoreXmlReader reader, XmlSerializerOptions options)
    {
        RejectAlternativeDiscriminator(reader, options);
        if (options.UsesNestedDiscriminator && reader.GetAttribute(GetDiscriminatorLocalName(options), GetDiscriminatorNamespace(options)) is not null)
            ThrowError(reader, "A nil element cannot carry a discriminator.");
        ValidateAttributes(reader, options, allowKey: false, allowNil: true);
        if (!ReadNilContentIsXmlWhitespace(reader))
            ThrowError(reader, "A nil element must not contain text.");
    }

    private static void ValidateAttributes(CoreXmlReader reader, XmlSerializerOptions options, bool allowKey, bool allowNil, bool allowRefId = false)
    {
        if (!reader.MoveToFirstAttribute()) return;
        do
        {
            if (string.Equals(reader.NamespaceURI, Xmlns, StringComparison.Ordinal)) continue;
            if (string.Equals(reader.NamespaceURI, Xsi, StringComparison.Ordinal) && string.Equals(reader.LocalName, "nil", StringComparison.Ordinal))
            {
                if (!allowNil) ThrowError(reader, "The xsi:nil attribute is not supported on this element.");
                continue;
            }
            if (options.PreservesReferences && string.Equals(reader.NamespaceURI, GetReferenceNamespace(options), StringComparison.Ordinal))
            {
                if (allowRefId && string.Equals(reader.LocalName, GetReferenceIdLocalName(options), StringComparison.Ordinal))
                    continue;
                ThrowError(reader, "Reference id and ref attributes are not supported on this element.");
            }
            if (allowKey && reader.NamespaceURI.Length == 0 && string.Equals(reader.LocalName, "key", StringComparison.Ordinal)) continue;
            Unknown(reader, options);
        } while (reader.MoveToNextAttribute());
        reader.MoveToElement();
    }

    private static void Unknown(CoreXmlReader reader, XmlSerializerOptions options) => Unknown(reader, options.UnmappedMemberHandling);

    private static void Unknown(CoreXmlReader reader, XmlUnmappedMemberHandling handling)
    {
        if (handling == XmlUnmappedMemberHandling.Disallow)
            ThrowError(reader, $"Unmapped XML member '{{{reader.NamespaceURI}}}{reader.LocalName}'.");
    }

    private static XmlProcessingException Error(CoreXmlReader reader, string message, Exception? innerException = null)
    {
        bool hasLineInfo = reader.HasLineInfo();
        return new XmlProcessingException(message, innerException, hasLineInfo ? reader.LineNumber : 0, hasLineInfo ? reader.LinePosition : 0);
    }

    [ThreadStatic]
    private static ConverterReadContext s_converterReadContext;

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    private struct ConverterReadContext(XmlReferenceResolver? refResolver, long? namespaceBudget, int currentDepth, bool active, string? pendingRefId = null)
    {
        public readonly XmlReferenceResolver? RefResolver = refResolver;
        public long? NamespaceBudget = namespaceBudget;
        public readonly int CurrentDepth = currentDepth;
        public readonly bool Active = active;
        public string? PendingRefId = pendingRefId;
    }

    internal static int GetCurrentConverterReadDepth() =>
        s_converterReadContext.Active ? s_converterReadContext.CurrentDepth : 0;

    internal static int GetCurrentConverterWriteDepth() =>
        s_converterWriteContext.Depth;

    internal static bool TryRegisterConverterInstance(CoreXmlReader reader, object instance)
    {
        if (!s_converterReadContext.Active || s_converterReadContext.RefResolver is not { } refResolver || s_converterReadContext.PendingRefId is not { } refId)
            return false;
        s_converterReadContext.PendingRefId = null;
        AddReferenceChecked(reader, refResolver, refId, instance);
        refResolver.BeginReferenceConstruction(instance);
        return true;
    }

    internal static void EndConverterInstanceConstruction(object instance)
    {
        if (s_converterReadContext.Active && s_converterReadContext.RefResolver is { } refResolver)
            refResolver.EndReferenceConstruction(instance);
    }

    internal static void ValidateConverterHashedOrOrderedKey(CoreXmlReader reader, object? key, bool requiresComparison, XmlSerializerOptions? options = null)
    {
        if (s_converterReadContext.Active && s_converterReadContext.RefResolver is { } refResolver && key is not null)
            ValidateHashedOrOrderedKeyOrElement(reader, refResolver, key, requiresComparison, options);
    }

    internal static void SkipConverterElementBounded(CoreXmlReader reader, XmlSerializerOptions? options)
    {
        int elementDepth = s_converterReadContext.Active
            ? s_converterReadContext.CurrentDepth + Math.Max(1, reader.Depth)
            : Math.Max(0, reader.Depth);
        int maxDepth = options?.MaxDepth ?? (reader.Settings is { MaxDepth: > 0 } settings ? settings.MaxDepth : 64);
        SkipBounded(reader, elementDepth, maxDepth);
    }

    internal static object? ReadNestedElement(CoreXmlReader reader, Type type, XmlSerializerOptions options)
    {
        long? budget = s_converterReadContext.NamespaceBudget ?? options.MaxCharactersInDocument;
        XmlReferenceResolver? refResolver = s_converterReadContext.RefResolver;
        int nestedDepth = s_converterReadContext.Active
            ? s_converterReadContext.CurrentDepth + Math.Max(1, reader.Depth)
            : Math.Max(0, reader.Depth);
        object? result = ReadElement(reader, ref budget, type, options, rootInfo: null, refResolver: refResolver, currentDepth: nestedDepth);
        s_converterReadContext.NamespaceBudget = budget;
        return result;
    }

    internal static void SkipBounded(CoreXmlReader reader, int elementDepth, int maxDepth)
    {
        if (elementDepth >= maxDepth)
            ThrowDepthExceeded(reader, maxDepth);
        if ((reader is DepthLimitedXmlReader dlr && dlr.ConfiguredMaxDepth <= maxDepth && reader.Depth >= elementDepth) ||
            (reader is Internal.Reader.XmlByteReader xbr && xbr.ConfiguredMaxDepth <= maxDepth && reader.Depth >= elementDepth))
        {
            reader.Skip();
            ThrowIfReaderFailed(reader);
            return;
        }

        if (reader.NodeType == CoreXmlNodeType.Attribute)
            reader.MoveToElement();
        if (reader.NodeType != CoreXmlNodeType.Element)
        {
            reader.Skip();
            ThrowIfReaderFailed(reader);
            return;
        }

        if (reader.IsEmptyElement)
        {
            reader.Read();
            ThrowIfReaderFailed(reader);
            return;
        }

        int depth = elementDepth;
        while (reader.Read())
        {
            ThrowIfReaderFailed(reader);
            if (reader.NodeType == CoreXmlNodeType.Element)
            {
                if (depth + 1 >= maxDepth)
                    ThrowDepthExceeded(reader, maxDepth);
                if (!reader.IsEmptyElement)
                    depth++;
            }
            else if (reader.NodeType == CoreXmlNodeType.EndElement)
            {
                if (depth == elementDepth)
                {
                    reader.Read();
                    ThrowIfReaderFailed(reader);
                    return;
                }
                depth--;
            }
        }
        ThrowIfReaderFailed(reader);
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void ThrowDepthExceeded(CoreXmlReader reader, int maxDepth)
    {
        bool hasLineInfo = reader.HasLineInfo();
        throw new XmlProcessingException(
            string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {maxDepth}."),
            XmlProcessingFailureKind.MaxDepthExceeded,
            null,
            hasLineInfo ? reader.LineNumber : 0,
            hasLineInfo ? reader.LinePosition : 0);
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowError(CoreXmlReader reader, string message)
    {
        bool hasLineInfo = reader.HasLineInfo();
        throw new XmlProcessingException(message, null, hasLineInfo ? reader.LineNumber : 0, hasLineInfo ? reader.LinePosition : 0);
    }
}
