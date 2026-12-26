using System.Buffers;
using System.Collections;
using System.Diagnostics.CodeAnalysis;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Text;

namespace CoreXml;

public static partial class XmlSerializer
{
    private partial struct StreamingDeserializer
    {
        [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
        [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
        private readonly StreamingReadPlan GetOrBuildPlan(Type type)
        {
            if (_options.StreamingReadPlans.TryGetValue(type, out object? cached))
                return (StreamingReadPlan)cached;

            StreamingReadPlan built = BuildPlan(type, explicitInfo: null);
            return (StreamingReadPlan)_options.StreamingReadPlans.GetOrAdd(type, built);
        }

        [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
        [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
        private readonly StreamingReadPlan BuildPlan(Type type, XmlTypeInfo? explicitInfo)
        {
            if (_options.FindConverter(type, explicitInfo) is not null)
                return new StreamingReadPlan(StreamingReadPlan.Kind.UnsupportedConverter, type, null, null, null, _options.UnmappedMemberHandling, null);

            if (Scalar.IsSupported(type))
                return new StreamingReadPlan(StreamingReadPlan.Kind.Scalar, type, null, null, null, _options.UnmappedMemberHandling, null);

            CollectionShape shape = _options.GetCollection(type);
            if (shape.ItemType is not null)
            {
                if (shape.IsAsyncEnumerable)
                {
                    if (!shape.CanDeserializeAsync)
                        ThrowHelper.ThrowNotSupportedException($"Deserializing concrete IAsyncEnumerable<T> type '{type}' is not supported; declare the property as IAsyncEnumerable<T> or a collection type.");
                    CollectionShape resolvedAsync = shape.Create is not null ? shape : CollectionShape.ResolveAsyncEnumerableReadShape(shape.ItemType);
                    return new StreamingReadPlan(StreamingReadPlan.Kind.Collection, type, resolvedAsync, null, null, _options.UnmappedMemberHandling, null);
                }
                return new StreamingReadPlan(
                    shape.IsDictionary ? StreamingReadPlan.Kind.Dictionary : StreamingReadPlan.Kind.Collection,
                    type, shape, null, null, _options.UnmappedMemberHandling, null);
            }

            XmlTypeInfo info = explicitInfo ?? ResolveTypeInfo(Nullable.GetUnderlyingType(type) ?? type, _options, rootInfo: null);
            VerifySelectedEditionMemberNames(info, _options);
            if (info.HasPopulateProperties)
            {
                XmlPropertyInfo[] props = info.PropertyArray;
                for (int i = 0; i < props.Length; i++)
                {
                    if (props[i].ObjectCreationHandling == XmlObjectCreationHandling.Populate &&
                        (props[i].Converter is not null || _options.FindConverter(props[i].PropertyType) is not null))
                        ThrowHelper.ThrowNotSupportedException("Populate cannot bypass a selected list converter.");
                }
            }
            Utf8MemberLookup utf8Lookup = info.GetUtf8MemberLookup(_options.PropertyNameCaseInsensitive);
            XmlUnmappedMemberHandling unmapped = info.UnmappedMemberHandling ?? _options.UnmappedMemberHandling;
            XmlPropertyInfo[] members = info.PropertyArray;
            StreamingPropertyPlan[] propPlans = members.Length == 0 ? [] : new StreamingPropertyPlan[members.Length];
            for (int i = 0; i < members.Length; i++)
            {
                XmlPropertyInfo mp = members[i];
                if (mp.Kind != XmlMemberKind.Element || mp.IgnoreCondition == XmlIgnoreCondition.WhenReading) continue;
                if (mp.IsUnwrappedCollection)
                {
                    CollectionShape unwrappedShape = mp.AsyncReadShape ?? (mp.AsyncEnumeratorFactory is not null
                        ? throw new NotSupportedException($"Deserializing concrete IAsyncEnumerable<T> type '{mp.PropertyType}' is not supported; declare the property as IAsyncEnumerable<T> or a collection type.")
                        : _options.GetCollection(mp.PropertyType));
                    if (unwrappedShape.IsAsyncEnumerable)
                    {
                        if (!unwrappedShape.CanDeserializeAsync)
                            ThrowHelper.ThrowNotSupportedException($"Deserializing concrete IAsyncEnumerable<T> type '{mp.PropertyType}' is not supported; declare the property as IAsyncEnumerable<T> or a collection type.");
                        if (unwrappedShape.Create is null)
                            unwrappedShape = CollectionShape.ResolveAsyncEnumerableReadShape(unwrappedShape.ItemType!);
                    }
                    propPlans[i].UnwrappedShape = unwrappedShape;
                }
                else
                {
                    if (mp.AsyncReadShape is { } asyncReadShape && _options.FindConverter(mp.PropertyType) is null)
                    {
                        propPlans[i].ChildPlan = new StreamingReadPlan(StreamingReadPlan.Kind.Collection, mp.PropertyType, asyncReadShape, null, null, _options.UnmappedMemberHandling, null);
                    }
                    else if (mp.AsyncEnumeratorFactory is not null && mp.AsyncReadShape is null)
                    {
                        ThrowHelper.ThrowNotSupportedException($"Deserializing concrete IAsyncEnumerable<T> type '{mp.PropertyType}' is not supported; declare the property as IAsyncEnumerable<T> or a collection type.");
                    }
                    string? cItemName = mp.CollectionItemName ?? (_options.UseCollectionPropertyNameAsItemName ? mp.Name : null);
                    string? cItemNs = mp.CollectionItemNamespace ?? (_options.UseCollectionPropertyNameAsItemName ? mp.NamespaceUri : null);
                    propPlans[i].CollectionItemNameUtf8 = cItemName is null ? null : Encoding.UTF8.GetBytes(cItemName);
                    propPlans[i].CollectionItemNsUtf8 = cItemNs is null ? null : (cItemNs.Length == 0 ? [] : Encoding.UTF8.GetBytes(cItemNs));
                }
            }
            return new StreamingReadPlan(StreamingReadPlan.Kind.Object, type, null, info, utf8Lookup, unmapped, propPlans);
        }

        [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
        [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
        private void PushElementFrame(Type type, StreamingReadPlan? cachedPlan, StreamingPropertyPlan[]? parentProps, int parentPropSlot,
            XmlTypeInfo? rootInfo, ReadOnlySpan<byte> elemNsUtf8, bool isOperationRoot, int parentPropertyIndex,
            object? existingCollection, bool populateExisting, byte[]? itemNameUtf8, byte[]? itemNsUtf8, bool parentIsUnwrappedItem = false,
            XmlConverter? memberConverter = null, bool allowNil = true, XmlCollectionItemRule[]? collectionItemRules = null, int collectionNestingLevel = 0,
            StreamingReadPlan? parentCollectionPlan = null)
        {
            bool capture = false;
            if (cachedPlan is null || memberConverter is not null)
            {
                XmlConverter? converter = memberConverter ?? _options.FindConverter(type, rootInfo);
                capture = converter is Nodes.XmlElementNodeConverter;
                if (!capture && converter is not null)
                    ThrowHelper.ThrowNotSupportedException("Asynchronous reading does not support custom converters.");
            }
            else if (cachedPlan.PlanKind == StreamingReadPlan.Kind.UnsupportedConverter)
            {
                ThrowHelper.ThrowNotSupportedException("Asynchronous reading does not support custom converters.");
            }

            bool hasAttrs = _pendingAttrs.Count > 0;
            bool isNil = hasAttrs && TryFindAttributeUtf8("nil"u8, s_xsiUtf8, out ReadOnlySpan<byte> nilUtf8) && ParseBooleanUtf8(nilUtf8);

            bool participatingRoot = false;
            XmlTypeInfo? selectedInfo = null;
            if (isOperationRoot && rootInfo?.PolymorphicBase is not null)
            {
                RejectAlternativeDiscriminator();
                string? token = hasAttrs && TryFindAttributeUtf8(_discLocalUtf8, _discNsUtf8, out ReadOnlySpan<byte> tokenUtf8)
                    ? Encoding.UTF8.GetString(tokenUtf8) : null;
                XmlTypeInfo selected = rootInfo.PolymorphicBase;
                if (token is not null)
                {
                    if (isNil)
                        ThrowHelper.ThrowXmlProcessingException("A nil root cannot carry a discriminator.");
                    selected = ResolveStreamingDiscriminator(rootInfo, token, Encoding.UTF8.GetString(elemNsUtf8));
                }
                else if (!isNil && selected.Type.IsAbstract)
                {
                    ThrowHelper.ThrowXmlProcessingException("An abstract root requires a discriminator.");
                }
                ValidatePolymorphicConverter(_options, selected);
                selectedInfo = selected;
                type = selected.Type;
                cachedPlan = null;
                participatingRoot = true;
            }

            if (isNil)
            {
                if (!allowNil)
                    ThrowHelper.ThrowXmlProcessingException("The element does not allow xsi:nil because IsNullable is false.");
                if (type.IsValueType && Nullable.GetUnderlyingType(type) is null)
                    ThrowHelper.ThrowXmlProcessingException($"Null cannot represent '{type}'.");
                RejectAlternativeDiscriminator();
                if (!participatingRoot && _options.UsesNestedDiscriminator && hasAttrs && TryFindAttributeUtf8(_discLocalUtf8, _discNsUtf8, out _))
                    ThrowHelper.ThrowXmlProcessingException("A nil element cannot carry a discriminator.");
                if (hasAttrs) ValidateSimpleAttributes(allowKey: false, allowNil: true);
                ref ReadFrame nilFrame = ref PushFrameSlot();
                nilFrame.Kind = FrameKind.Scalar;
                nilFrame.TargetType = type;
                nilFrame.IsNil = true;
                nilFrame.ParentPropertyIndex = parentPropertyIndex;
                nilFrame.ParentIsUnwrappedItem = parentIsUnwrappedItem;
                nilFrame.IsOperationRoot = isOperationRoot;
                return;
            }

            // Keep xsi:type and other attributes opaque inside a captured member.
            if (capture)
            {
                var builder = new Nodes.XmlElementNode.Builder(_options.MaxDepth - _depth, _options.MaxCharactersInDocument);
                AppendCapturedStart(builder, root: true);
                ref ReadFrame frame = ref PushFrameSlot();
                frame.Kind = FrameKind.CapturedElement;
                frame.Instance = builder;
                frame.TargetType = type;
                frame.ParentPropertyIndex = parentPropertyIndex;
                frame.ParentIsUnwrappedItem = parentIsUnwrappedItem;
                frame.IsOperationRoot = isOperationRoot;
                return;
            }

            // A custom discriminator belongs only to a declared polymorphic contract.
            if (!participatingRoot && _options.UsesNestedDiscriminator && type != typeof(object) &&
                (_options.TypeDiscriminatorAttribute is not null || type.IsAbstract || (hasAttrs && TryFindAttributeUtf8(_discLocalUtf8, _discNsUtf8, out _))))
            {
                Type actualPolyType = Nullable.GetUnderlyingType(type) ?? type;
                if (!Scalar.IsSupported(actualPolyType) && _options.GetCollection(actualPolyType).ItemType is null)
                {
                    string? token = hasAttrs && TryFindAttributeUtf8(_discLocalUtf8, _discNsUtf8, out ReadOnlySpan<byte> tokenUtf8)
                        ? Encoding.UTF8.GetString(tokenUtf8) : null;
                    XmlTypeInfo polyCandidate = rootInfo is not null && (rootInfo.Type == type || rootInfo.Type == actualPolyType)
                        ? rootInfo
                        : (cachedPlan?.TypeInfo is { } cachedTi && cachedTi.Type == actualPolyType ? cachedTi : _options.GetTypeInfoCore(actualPolyType));
                    string elemNsStr = token is null || elemNsUtf8.IsEmpty ? string.Empty : Encoding.UTF8.GetString(elemNsUtf8);
                    if (polyCandidate.PolymorphicBase is { } baseInfo)
                    {
                        RejectAlternativeDiscriminator();
                        XmlTypeInfo selected = token is not null
                            ? ResolveStreamingDiscriminator(polyCandidate, token, elemNsStr)
                            : !baseInfo.Type.IsAbstract ? baseInfo : throw new XmlProcessingException("An abstract element requires a discriminator.");
                        ValidatePolymorphicConverter(_options, selected);
                        selectedInfo = selected;
                        type = selected.Type;
                        cachedPlan = null;
                        participatingRoot = true;
                    }
                    else if (_options.UseXsiTypeDiscriminator && token is not null && !MatchesStreamingExpandedDiscriminator(token, polyCandidate.RootName, elemNsStr))
                    {
                        ThrowHelper.ThrowXmlProcessingException("Unknown root discriminator.");
                    }
                }
            }

            StreamingReadPlan plan;
            if (selectedInfo is not null)
            {
                plan = BuildPlan(type, selectedInfo);
            }
            else if (cachedPlan is not null)
            {
                plan = cachedPlan;
            }
            else if (_explicitRootInfo is not null && rootInfo is not null && (rootInfo.Type == type || rootInfo.Type == Nullable.GetUnderlyingType(type)))
            {
                // Explicit metadata may differ on every call, even with the same
                // CLR type and options. It stays local to this document.
                plan = _explicitRootPlan ??= BuildPlan(type, rootInfo.PolymorphicBase ?? rootInfo);
            }
            else
            {
                // Ordinary roots resolve through the same frozen options as
                // child elements. Reuse their member and collection plans too.
                plan = GetOrBuildPlan(type);
                if (parentProps is not null && parentPropSlot >= 0)
                {
                    if (parentIsUnwrappedItem)
                        Volatile.Write(ref parentProps[parentPropSlot].UnwrappedItemPlan, plan);
                    else
                        Volatile.Write(ref parentProps[parentPropSlot].ChildPlan, plan);
                }
                else if (parentCollectionPlan is not null && memberConverter is null)
                {
                    Volatile.Write(ref parentCollectionPlan.CollectionItemPlan, plan);
                }
            }

            switch (plan.PlanKind)
            {
                case StreamingReadPlan.Kind.UnsupportedConverter:
                    ThrowHelper.ThrowNotSupportedException("Asynchronous reading does not support custom converters.");
                    break;

                case StreamingReadPlan.Kind.Scalar:
                {
                    if (hasAttrs) ValidateSimpleAttributes(allowKey: false, allowNil: true);
                    ref ReadFrame scalarFrame = ref PushFrameSlot();
                    scalarFrame.Kind = FrameKind.Scalar;
                    scalarFrame.TargetType = type;
                    scalarFrame.Plan = plan;
                    scalarFrame.ParentPropertyIndex = parentPropertyIndex;
                    scalarFrame.ParentIsUnwrappedItem = parentIsUnwrappedItem;
                    scalarFrame.IsOperationRoot = isOperationRoot;
                    scalarFrame.CollectText = true;
                    scalarFrame.TextStart = _textBuffer.Length;
                    if (plan.IsByteArrayLike)
                    {
                        scalarFrame.CollectBase64 = true;
                        _base64.Reset();
                    }
                    return;
                }

                case StreamingReadPlan.Kind.Collection:
                case StreamingReadPlan.Kind.Dictionary:
                {
                    if (hasAttrs) ValidateSimpleAttributes(allowKey: false, allowNil: true);
                    object target = existingCollection ?? plan.Collection!.Create!();
                    ref ReadFrame colFrame = ref PushFrameSlot();
                    colFrame.Kind = plan.PlanKind == StreamingReadPlan.Kind.Dictionary ? FrameKind.Dictionary : FrameKind.Collection;
                    colFrame.TargetType = type;
                    colFrame.Plan = plan;
                    colFrame.Collection = plan.Collection;
                    colFrame.Instance = target;
                    colFrame.ParentPropertyIndex = parentPropertyIndex;
                    colFrame.ParentIsUnwrappedItem = parentIsUnwrappedItem;
                    colFrame.IsOperationRoot = isOperationRoot;
                    colFrame.PopulateExisting = populateExisting;
                    colFrame.CollectionItemNameUtf8 = itemNameUtf8;
                    colFrame.CollectionItemNsUtf8 = itemNsUtf8;
                    colFrame.CollectionItemRules = collectionItemRules;
                    colFrame.CollectionNestingLevel = collectionNestingLevel;
                    return;
                }

                case StreamingReadPlan.Kind.Object:
                {
                    XmlTypeInfo info = plan.TypeInfo!;
                    if (info.Wildcards is not null && plan.Unmapped == XmlUnmappedMemberHandling.Disallow)
                        ThrowHelper.ThrowInvalidOperationException("XML wildcards cannot be combined with Disallow.");
                    if (info.ConstructorParameterIndices is not null && info.HasOverflowMembers)
                        ThrowHelper.ThrowNotSupportedException("Parameterized contracts do not support extension data, wildcards, namespace declarations, or mixed content.");

                    object? instance = null;
                    object?[]? gathered = null;
                    List<int>? assignmentOrder = null;
                    if (info.ConstructorParameterIndices is not null)
                    {
                        gathered = new object?[info.PropertyArray.Length];
                        assignmentOrder = new List<int>(info.PropertyArray.Length);
                    }
                    else
                    {
                        instance = info.CreateObject?.Invoke() ?? throw new NotSupportedException($"'{type}' needs a public parameterless constructor.");
                        if (participatingRoot ? instance.GetType() != type : !type.IsInstanceOfType(instance))
                            ThrowHelper.ThrowInvalidOperationException("Contract factory produced a different type.");
                        info.OnDeserializing?.Invoke(instance);
                    }

                    ref ReadFrame objFrame = ref PushFrameSlot();
                    objFrame.Kind = FrameKind.Object;
                    objFrame.TargetType = type;
                    objFrame.Plan = plan;
                    objFrame.TypeInfo = info;
                    objFrame.Instance = instance;
                    objFrame.Gathered = gathered;
                    objFrame.AssignmentOrder = assignmentOrder;
                    objFrame.SeenOverflow = info.PropertyArray.Length > 64 ? new bool[info.PropertyArray.Length - 64] : null;
                    objFrame.Unmapped = plan.Unmapped;
                    objFrame.ParticipatingRoot = participatingRoot;
                    objFrame.IsOperationRoot = isOperationRoot;
                    objFrame.ParentPropertyIndex = parentPropertyIndex;
                    objFrame.ParentIsUnwrappedItem = parentIsUnwrappedItem;
                    objFrame.UnwrappedStart = _unwrappedStack.Count;
                    objFrame.CollectText = info.TextIndex >= 0;
                    objFrame.TextStart = _textBuffer.Length;
                    if (plan.HasTextByteArray)
                    {
                        objFrame.CollectBase64 = true;
                        _base64.Reset();
                    }

                    if (hasAttrs)
                    {
                        BindObjectAttributes(ref objFrame, info, plan.Utf8Members!);
                    }
                    return;
                }
            }
        }

        private void BindObjectAttributes(ref ReadFrame frame, XmlTypeInfo info, Utf8MemberLookup utf8Members)
        {
            ReadOnlySpan<byte> scratch = _tagScratch;
            XmlPropertyInfo[] props = info.PropertyArray;
            int count = _pendingAttrs.Count;
            XmlWildcardInfo? wildcards = info.Wildcards;
            Dictionary<string, string>? wildcardOwnerScope = null;
            bool wildcardScopeCaptured = false;
            for (int i = 0; i < count; i++)
            {
                PendingAttrSlice attr = _pendingAttrs[i];
                if (attr.IsXmlns)
                {
                    if (info.NamespaceDeclarations is not null)
                    {
                        string declPrefix = attr.PrefixLen == 0
                            ? string.Empty
                            : Encoding.UTF8.GetString(scratch.Slice(attr.LocalOff, attr.LocalLen));
                        if (!string.Equals(declPrefix, "xml", StringComparison.Ordinal))
                        {
                            string declUri = attr.ValLen == 0
                                ? string.Empty
                                : Encoding.UTF8.GetString(scratch.Slice(attr.ValOff, attr.ValLen));
                            (frame.CapturedNamespaces ??= new List<KeyValuePair<string, string>>(4))
                                .Add(new KeyValuePair<string, string>(declPrefix, declUri));
                        }
                    }
                    continue;
                }
                ReadOnlySpan<byte> attrNs = attr.PrefixLen == 0
                    ? ReadOnlySpan<byte>.Empty
                    : ResolveAttributeNamespaceUtf8(scratch.Slice(attr.PrefixOff, attr.PrefixLen));
                ReadOnlySpan<byte> attrLocal = scratch.Slice(attr.LocalOff, attr.LocalLen);

                if (attrNs.Length == s_xsiUtf8.Length && attrNs.SequenceEqual(s_xsiUtf8) && attrLocal.SequenceEqual("nil"u8))
                    continue;
                if (frame.ParticipatingRoot && attrNs.Length == _discNsUtf8.Length && attrNs.SequenceEqual(_discNsUtf8) && attrLocal.SequenceEqual(_discLocalUtf8))
                    continue;

                bool found = utf8Members.TryGetAttribute(attrLocal, attrNs, out int index, out bool needsFallback);
                if (needsFallback)
                {
                    string localStr = Encoding.UTF8.GetString(attrLocal);
                    string nsStr = attrNs.IsEmpty ? string.Empty : Encoding.UTF8.GetString(attrNs);
                    found = info.GetCaseInsensitiveLookup().TryGetValue((localStr, nsStr, XmlMemberKind.Attribute), out index);
                }

                if (found)
                {
                    XmlPropertyInfo p = props[index];
                    if (p.IgnoreCondition == XmlIgnoreCondition.WhenReading)
                    {
                        if (IsSeen(in frame, index))
                            ThrowHelper.ThrowXmlProcessingException($"Duplicate member '{FormatAttrFullName(attr)}'.");
                        MarkSeen(ref frame, index);
                    }
                    else
                    {
                        ReadOnlySpan<byte> valUtf8 = scratch.Slice(attr.ValOff, attr.ValLen);
                        object? parsed = Scalar.IsQualifiedName(p.ActualType)
                            ? ParseQualifiedNameStreaming(Encoding.UTF8.GetString(valUtf8), p.PropertyType)
                            : ParseScalarUtf8(valUtf8, p.PropertyType);
                        AssignStreaming(ref frame, p, parsed, index);
                    }
                }
                else if (_options.UseXsiTypeDiscriminator && attrNs.Length == s_xsiUtf8.Length && attrNs.SequenceEqual(s_xsiUtf8) && attrLocal.SequenceEqual("type"u8))
                {
                    continue;
                }
                else if (wildcards?.SetAttributes is not null)
                {
                    string localStr = Encoding.UTF8.GetString(attrLocal);
                    string nsStr = attrNs.IsEmpty ? string.Empty : Encoding.UTF8.GetString(attrNs);
                    if (IsReservedWildcardAttribute(localStr, nsStr, _options))
                        continue;
                    string prefixStr = attr.PrefixLen == 0 ? string.Empty : Encoding.UTF8.GetString(scratch.Slice(attr.PrefixOff, attr.PrefixLen));
                    string valStr = attr.ValLen == 0 ? string.Empty : Encoding.UTF8.GetString(scratch.Slice(attr.ValOff, attr.ValLen));
                    Dictionary<string, string>? attrBindings = null;
                    if (valStr.Contains(':', StringComparison.Ordinal))
                    {
                        if (!wildcardScopeCaptured)
                        {
                            wildcardOwnerScope = CaptureStreamingWildcardScope();
                            wildcardScopeCaptured = true;
                        }
                        attrBindings = ExtractReferencedAttributeBindings(valStr, wildcardOwnerScope);
                    }
                    (frame.WildcardAttributes ??= []).Add(new Nodes.XmlAttributeNode(localStr, valStr, nsStr, prefixStr, trusted: true)
                    {
                        Bindings = attrBindings
                    });
                }
                else if (frame.Unmapped == XmlUnmappedMemberHandling.Disallow)
                {
                    ThrowHelper.ThrowXmlProcessingException($"Unmapped XML member '{{{Encoding.UTF8.GetString(attrNs)}}}{Encoding.UTF8.GetString(attrLocal)}'.");
                }
            }
        }

        private void HandleTextToken(ref Utf8XmlReader reader, XmlTokenType token, in ReadOnlySequence<byte> buffer)
        {
            if (_depth == 0)
            {
                if (token != XmlTokenType.Whitespace)
                    ThrowHelper.ThrowXmlProcessingException("Only whitespace is allowed outside the document element.");
                return;
            }

            ref ReadFrame top = ref _frames[_depth - 1];
            if (top.Kind == FrameKind.Skip) return;
            if (top.Kind == FrameKind.CapturedElement)
            {
                InReaderPhase = true;
                string value = reader.GetString();
                InReaderPhase = false;
                var builder = (Nodes.XmlElementNode.Builder)top.Instance!;
                if (token == XmlTokenType.CData) builder.CData(value);
                else builder.Text(value);
                return;
            }

            if (top.IsNil)
            {
                if (token == XmlTokenType.CData)
                    ThrowHelper.ThrowXmlProcessingException("A nil element must not contain CDATA sections.");
                if (token != XmlTokenType.Whitespace)
                {
                    InReaderPhase = true;
                    bool wsOnly = IsXmlWhitespaceOrEmptyUtf8(ref reader);
                    InReaderPhase = false;
                    if (!wsOnly)
                        ThrowHelper.ThrowXmlProcessingException("A nil element must not contain text.");
                }
                return;
            }

            if (top.CollectBase64)
            {
                if (token == XmlTokenType.Whitespace)
                {
                    _base64.MarkSawWhitespace();
                    return;
                }
                if (!reader.ValueIsEscaped)
                {
                    if (!reader.HasValueSequence)
                    {
                        _base64.AppendUtf8(reader.ValueSpan);
                    }
                    else
                    {
                        foreach (ReadOnlyMemory<byte> seg in reader.ValueSequence)
                            _base64.AppendUtf8(seg.Span);
                    }
                }
                else ReadTextBlocks(ref reader, complete: false, base64: true);
                return;
            }

            if (top.CollectText)
            {
                InReaderPhase = true;
                bool complete = !top.HasTextChunk && EndsTextValue(ref reader, in buffer);
                if (complete && !reader.HasValueSequence && (!reader.ValueIsEscaped || reader.ValueSpan.Length <= 512))
                {
                    if (top.Kind == FrameKind.Scalar && top.TargetType != typeof(string) && !reader.ValueIsEscaped &&
                        Scalar.TryParseUtf8Number(reader.ValueSpan, top.TargetType) is { } number)
                        top.Instance = number;
                    else
                        top.SingleText = reader.GetString();
                }
                else if (reader.HasValueSequence || reader.ValueIsEscaped)
                    top.SingleText = ReadTextBlocks(ref reader, complete, base64: false);
                else
                    _textBuffer.AppendUtf8(reader.ValueSpan);
                top.HasTextChunk = true;
                InReaderPhase = false;
                return;
            }

            if (token != XmlTokenType.Whitespace)
            {
                InReaderPhase = true;
                bool wsOnly = IsXmlWhitespaceOrEmptyUtf8(ref reader);
                InReaderPhase = false;
                if (!wsOnly)
                    ThrowHelper.ThrowXmlProcessingException("Unexpected text in an object element.");
            }
        }

        [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
        [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
        private void HandleEndElement()
        {
            // Keep the closing element's namespace bindings visible until CompleteFrame finishes
            // so QName scalar/text values can resolve local xmlns:* declarations.
            if (_nsScopeWatermarks.Count == 0)
                ThrowHelper.ThrowXmlProcessingException("Unexpected end element.");
            int watermark = _nsScopeWatermarks[^1];
            _nsScopeWatermarks.RemoveAt(_nsScopeWatermarks.Count - 1);

            if (_depth == 0)
            {
                PopNamespaceBindings(watermark);
                ThrowHelper.ThrowXmlProcessingException("Unexpected end element.");
            }

            object? completedValue;
            ReadFrame frame;
            try
            {
                int topIdx = _depth - 1;
                if (_frames[topIdx].Kind == FrameKind.CapturedElement &&
                    !((Nodes.XmlElementNode.Builder)_frames[topIdx].Instance!).End())
                    return;
                if (_frames[topIdx].Kind == FrameKind.Skip)
                {
                    _frames[topIdx].SkipDepth--;
                    if (_frames[topIdx].SkipDepth == 0)
                        _frames[--_depth] = default;
                    return;
                }

                frame = _frames[topIdx];
                _frames[--_depth] = default;
                completedValue = CompleteFrame(ref frame);
            }
            finally
            {
                PopNamespaceBindings(watermark);
            }

            if (_depth == 0)
            {
                _rootCompleted = true;
                _rootResult = frame.IsSequenceBufferedItem
                    ? DeserializeCapturedSequenceItem((Nodes.XmlElementNode)completedValue!)
                    : completedValue;
                return;
            }

            ref ReadFrame parent = ref _frames[_depth - 1];
            switch (parent.Kind)
            {
                case FrameKind.SequenceRoot:
                    _completedItem = frame.IsSequenceBufferedItem
                        ? DeserializeCapturedSequenceItem((Nodes.XmlElementNode)completedValue!)
                        : completedValue;
                    _hasCompletedItem = true;
                    break;

                case FrameKind.Object:
                    if (frame.WildcardBucketIndex >= 0)
                    {
                        parent.WildcardElementBuckets ??= new List<Nodes.XmlElementNode>?[parent.TypeInfo!.Wildcards!.ElementBuckets.Length];
                        (parent.WildcardElementBuckets[frame.WildcardBucketIndex] ??= []).Add((Nodes.XmlElementNode)completedValue!);
                    }
                    else if (frame.ParentIsUnwrappedItem && frame.ParentPropertyIndex >= 0)
                    {
                        for (int i = parent.UnwrappedStart; i < _unwrappedStack.Count; i++)
                        {
                            if (_unwrappedStack[i].PropIndex == frame.ParentPropertyIndex)
                            {
                                var (_, shape, builder) = _unwrappedStack[i];
                                if (shape.Add is { } addUnwrapped) addUnwrapped(builder, completedValue);
                                else ((IList)builder).Add(completedValue);
                                break;
                            }
                        }
                    }
                    else if (!frame.PopulateExisting && frame.ParentPropertyIndex >= 0)
                    {
                        XmlPropertyInfo p = parent.TypeInfo!.PropertyArray[frame.ParentPropertyIndex];
                        AssignStreaming(ref parent, p, completedValue, frame.ParentPropertyIndex);
                    }
                    break;

                case FrameKind.Collection:
                    if (parent.Collection!.Add is { } add) add(parent.Instance!, completedValue);
                    else ((IList)parent.Instance!).Add(completedValue);
                    break;

                case FrameKind.DictionaryEntry:
                    // DictionaryEntry is immediately inside a Dictionary frame.
                    if (_depth < 2 || _frames[_depth - 2].Kind != FrameKind.Dictionary)
                        ThrowHelper.ThrowXmlProcessingException("Malformed dictionary entry.");
                    ((IDictionary)_frames[_depth - 2].Instance!).Add(parent.EntryKey!, completedValue);
                    break;
            }
        }

        private object? CompleteFrame(ref ReadFrame frame)
        {
            switch (frame.Kind)
            {
                case FrameKind.CapturedElement:
                    return ((Nodes.XmlElementNode.Builder)frame.Instance!).Finish();

                case FrameKind.Scalar:
                    if (frame.IsNil) return null;
                    if (frame.CollectBase64)
                        return _base64.Finish(frame.TargetType, allowNullOnEmpty: false);
                    if (frame.Instance is not null) return frame.Instance;
                    string scalarText = ExtractFrameText(in frame);
                    return Scalar.IsQualifiedName(frame.TargetType)
                        ? ParseQualifiedNameStreaming(scalarText, frame.TargetType)
                        : Scalar.Parse(scalarText, frame.TargetType);

                case FrameKind.Object:
                    return CompleteObjectFrame(ref frame);

                case FrameKind.Collection:
                case FrameKind.Dictionary:
                    return frame.Collection!.Complete is { } complete ? complete(frame.Instance!) : frame.Instance;

                case FrameKind.DictionaryEntry:
                    if (!frame.EntryValueSeen)
                        ThrowHelper.ThrowXmlProcessingException("A dictionary entry needs one Value element.");
                    return null;

                default:
                    return null;
            }
        }

        private object CompleteObjectFrame(ref ReadFrame frame)
        {
            XmlTypeInfo info = frame.TypeInfo!;
            XmlPropertyInfo[] props = info.PropertyArray;

            if (_unwrappedStack.Count > frame.UnwrappedStart)
            {
                int start = frame.UnwrappedStart;
                int count = _unwrappedStack.Count;
                for (int i = start; i < count; i++)
                {
                    var (index, shape, builder) = _unwrappedStack[i];
                    XmlPropertyInfo up = props[index];
                    if (up.ObjectCreationHandling == XmlObjectCreationHandling.Populate) continue;
                    object finalized = shape.Complete is { } complete ? complete(builder) : builder;
                    AssignStreaming(ref frame, up, finalized, index);
                }
                _unwrappedStack.RemoveRange(start, count - start);
            }

            if (info.TextIndex >= 0)
            {
                XmlPropertyInfo tp = props[info.TextIndex];
                object? content;
                if (frame.CollectBase64)
                {
                    content = _base64.Finish(tp.PropertyType, allowNullOnEmpty: true);
                }
                else
                {
                    string contentText = ExtractFrameText(in frame);
                    content = contentText.Length == 0 && Nullable.GetUnderlyingType(tp.PropertyType) is not null
                        ? null
                        : Scalar.IsQualifiedName(tp.ActualType)
                            ? ParseQualifiedNameStreaming(contentText, tp.PropertyType)
                            : Scalar.Parse(contentText, tp.PropertyType);
                }
                AssignStreaming(ref frame, tp, content, info.TextIndex);
            }

            if (info.HasRequiredProperties)
            {
                for (int i = 0; i < props.Length; i++)
                {
                    if (props[i].IsRequired && !IsSeen(in frame, i))
                        ThrowHelper.ThrowXmlProcessingException($"Required member '{props[i].Name}' is missing.");
                }
            }
            if (_options.RespectRequiredConstructorParameters && info.RequiredConstructorParameterIndices.Length > 0)
            {
                foreach (int index in info.RequiredConstructorParameterIndices)
                {
                    if (!IsSeen(in frame, index))
                        ThrowHelper.ThrowXmlProcessingException($"Required constructor parameter member '{props[index].Name}' is missing.");
                }
            }

            if (_options.ApplyDefaultValuesOnRead && info.HasExplicitDefaultValues)
            {
                int[]? ctorIndices = info.ConstructorParameterIndices;
                for (int i = 0; i < props.Length; i++)
                {
                    if (IsSeen(in frame, i)) continue;
                    XmlPropertyInfo p = props[i];
                    if (!p.HasDefaultValue || p.IgnoreCondition == XmlIgnoreCondition.WhenReading) continue;
                    if (frame.Gathered is not null)
                    {
                        bool isCtorParam = ctorIndices is not null && ctorIndices.Contains(i);
                        if (isCtorParam || p.Set is not null)
                        {
                            frame.Gathered[i] = p.DefaultValue;
                            if (!isCtorParam) frame.AssignmentOrder!.Add(i);
                            MarkSeen(ref frame, i);
                        }
                    }
                    else if (p.Set is not null)
                    {
                        p.Set(frame.Instance!, p.DefaultValue);
                        MarkSeen(ref frame, i);
                    }
                }
            }

            object? value = frame.Instance;
            if (frame.Gathered is not null)
            {
                int[] indices = info.ConstructorParameterIndices!;
                object?[] arguments = new object?[indices.Length];
                for (int i = 0; i < indices.Length; i++)
                    arguments[i] = IsSeen(in frame, indices[i]) ? frame.Gathered[indices[i]] : info.ConstructorParameterDefaults[i];
                value = info.CreateObjectWithArgs!(arguments);
                if (value is null || !frame.TargetType.IsInstanceOfType(value))
                    ThrowHelper.ThrowInvalidOperationException("Contract factory produced a null or different type.");
                info.OnDeserializing?.Invoke(value);
                foreach (int index in frame.AssignmentOrder!)
                {
                    if (!indices.Contains(index))
                        props[index].Set!(value, frame.Gathered[index]);
                }
            }
            if (frame.WildcardAttributes is not null)
                info.Wildcards!.SetAttributes!(value!, frame.WildcardAttributes);
            if (frame.WildcardElementBuckets is { } buckets)
            {
                XmlWildcardElementBucket[] defs = info.Wildcards!.ElementBuckets;
                for (int i = 0; i < defs.Length; i++)
                {
                    if (buckets[i] is { } capturedList)
                        defs[i].Set(value!, capturedList);
                }
            }
            if (frame.CapturedNamespaces is not null)
                info.NamespaceDeclarations?.CommitRead(value!, frame.CapturedNamespaces);
            info.OnDeserialized?.Invoke(value!);
            return value!;
        }

        private readonly void AssignStreaming(ref ReadFrame frame, XmlPropertyInfo property, object? value, int index)
        {
            if (IsSeen(in frame, index))
                ThrowHelper.ThrowXmlProcessingException($"Duplicate member '{property.Name}'.");
            if (value is null && _options.RespectNullableAnnotations && !property.IsSetNullable)
                ThrowHelper.ThrowXmlProcessingException($"Member '{property.Name}' does not allow a null input.");
            if (frame.Gathered is not null)
            {
                frame.Gathered[index] = value;
                frame.AssignmentOrder!.Add(index);
                MarkSeen(ref frame, index);
                return;
            }
            if (property.Set is null)
                ThrowHelper.ThrowNotSupportedException($"'{property.Name}' has no public setter; populate semantics are not yet supported.");
            property.Set(frame.Instance!, value);
            MarkSeen(ref frame, index);
        }

        private string ExtractFrameText(in ReadFrame frame) =>
            frame.SingleText ?? _textBuffer.Extract(frame.TextStart);

        private static bool IsClosedUnwrappedAsync(in ReadFrame frame, int index) =>
            index < 64
                ? (frame.ClosedUnwrappedAsyncMask & (1UL << index)) != 0
                : frame.ClosedUnwrappedAsyncOverflow is not null && frame.ClosedUnwrappedAsyncOverflow[index - 64];

        private static void MarkClosedUnwrappedAsync(ref ReadFrame frame, int index, int propertyCount)
        {
            if (index < 64)
            {
                frame.ClosedUnwrappedAsyncMask |= 1UL << index;
            }
            else
            {
                frame.ClosedUnwrappedAsyncOverflow ??= new bool[propertyCount - 64];
                frame.ClosedUnwrappedAsyncOverflow[index - 64] = true;
            }
        }

        [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
        [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
        private readonly object? DeserializeCapturedSequenceItem(Nodes.XmlElementNode node)
        {
            var buffer = new ArrayBufferWriter<byte>();
            var writerOptions = new XmlWriterOptions
            {
                XmlEdition = _options.XmlEdition,
                XmlVersion = _options.XmlVersion,
                MaxDepth = _options.MaxDepth,
                MaxNameLength = 4096,
                NamespaceMode = true,
                LexicalMode = true,
                MaxDocumentBytes = _options.MaxCharactersInDocument >= int.MaxValue / 4
                    ? int.MaxValue
                    : _options.MaxCharactersInDocument * 4L
            };
            using (var writer = new Utf8XmlWriter(buffer, writerOptions))
            {
                if (_options.IsXml11)
                    writer.XmlDeclaration(includeEncoding: false, standalone: null);
                node.WriteTo(writer);
            }

            ReadOnlySpan<byte> utf8 = buffer.WrittenSpan;
            CoreXmlReader? itemReader = null;
            byte[]? rented = null;
            MemoryStream? ms = null;
            try
            {
                if (IsByteReaderEligible(utf8, _options))
                {
                    rented = ArrayPool<byte>.Shared.Rent(utf8.Length);
                    utf8.CopyTo(rented);
                    itemReader = new Internal.Reader.XmlByteReader(rented, utf8.Length, _options, normalizeParserFailures: true, validatedUtf8: true);
                }
                else
                {
                    ms = new MemoryStream(utf8.ToArray(), writable: false);
                    itemReader = _options.CreateSerializerReader(ms);
                }

                ThrowIfReaderFailed(itemReader);
                if (itemReader.MoveToContent() != CoreXmlNodeType.Element)
                    ThrowError(itemReader, "Expected sequence item element.");
                ThrowIfReaderFailed(itemReader);

                Type targetType = _sequenceItemType!;
                XmlTypeInfo? targetInfo = _sequenceItemInfo;
                bool participating = targetInfo?.PolymorphicBase is not null;
                if (participating &&
                    (_sequenceRefResolver is null || itemReader.GetAttribute(GetReferenceRefLocalName(_options), GetReferenceNamespace(_options)) is null))
                {
                    XmlSerializer.RejectAlternativeDiscriminator(itemReader, _options);
                    string? token = itemReader.GetAttribute(GetDiscriminatorLocalName(_options), GetDiscriminatorNamespace(_options));
                    string? nil = itemReader.GetAttribute("nil", Xsi);
                    bool isNil = nil is not null && Scalar.ParseBoolean(nil);
                    XmlTypeInfo selected = targetInfo!.PolymorphicBase!;
                    if (token is not null)
                    {
                        if (isNil) ThrowError(itemReader, "A nil root cannot carry a discriminator.");
                        selected = ResolveDiscriminator(itemReader, targetInfo, token, _options);
                    }
                    else if (!isNil && selected.Type.IsAbstract)
                    {
                        ThrowError(itemReader, "An abstract root requires a discriminator.");
                    }
                    ValidatePolymorphicConverter(_options, selected);
                    targetInfo = selected;
                    targetType = selected.Type;
                }
                else
                {
                    participating = false;
                }

                long? itemBudget = _options.MaxCharactersInDocument;
                object? item = ReadElement(itemReader, ref itemBudget, targetType, _options, targetInfo, participating,
                    isOperationRoot: true, defaultElementNamespace: _defaultElementNs,
                    refResolver: _sequenceRefResolver, allowAsyncEnumerable: true);
                ThrowIfReaderFailed(itemReader);
                return item;
            }
            finally
            {
                itemReader?.Dispose();
                ms?.Dispose();
                if (rented is not null)
                    ArrayPool<byte>.Shared.Return(rented, clearArray: true);
            }
        }
    }
}
