using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Text;
using System.Xml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;

namespace CoreXml.Internal;

internal static partial class ReflectionFastRead
{
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    internal static bool TryDeserializeFromCoreReader(
        CoreXmlReader reader, Type returnType, XmlSerializerOptions options, XmlTypeInfo? rootInfo, out object? value)
    {
        value = null;
        if (options.PreservesReferences || options.XopResolver is not null || reader.XopResolver is not null)
            return false;
        if (reader.ReadState is CoreXmlReadState.Error or CoreXmlReadState.Closed)
            return false;
        if (rootInfo is null && options.TypeInfoResolver is null && !XmlSerializerOptions.IsReflectionContractDiscoveryEnabled)
            return false;

        bool checkTrailing = reader.NodeType == CoreXmlNodeType.None || reader.Depth == 0;
        if (reader.MoveToContent() != CoreXmlNodeType.Element)
            return false;

        if (rootInfo is null && options.TypeInfoResolver is XmlSerializerContext ctx &&
            ReferenceEquals(options, ctx.Options) && ctx.TryDeserialize(returnType, reader, out object? fastCtxValue))
        {
            if (reader.ReadState is CoreXmlReadState.Error or CoreXmlReadState.Closed)
                CoreXmlFastHelper.ThrowError(reader, "The XML reader is in an error state.");
            if (checkTrailing && reader.MoveToContent() != CoreXmlNodeType.None)
                CoreXmlFastHelper.ThrowError(reader, "Content after the root element.");
            value = fastCtxValue;
            return true;
        }

        if (!TryGetEligiblePlan(returnType, options, rootInfo, out FastReadPlan? plan))
            return false;
        if (options.UnmappedMemberHandling != XmlUnmappedMemberHandling.Skip || plan!.HasDisallowInGraph)
            return false;
        if (!string.Equals(reader.LocalName, plan.RootName, StringComparison.Ordinal) ||
            !string.Equals(reader.NamespaceURI, plan.RootNamespace, StringComparison.Ordinal))
            return false;

        bool allowNil = !returnType.IsValueType || Nullable.GetUnderlyingType(returnType) is not null;
        if (CoreXmlFastHelper.IsNilElement(reader))
        {
            if (plan.UnionTable is not null)
            {
                object? nilUnion = ReadNilUnionFromCoreReader(plan, returnType, reader, options);
                if (checkTrailing && reader.MoveToContent() != CoreXmlNodeType.None)
                    CoreXmlFastHelper.ThrowError(reader, "Content after the root element.");
                value = nilUnion;
                return true;
            }
            if (!allowNil)
                CoreXmlFastHelper.ThrowNullCannotRepresent(reader, returnType);
            ValidateCoreReaderNilDiscriminator(reader, options, isPolymorphicRoot: plan.PolymorphicTable is not null);
            CoreXmlFastHelper.ConsumeNilElement(reader);
            if (checkTrailing && reader.MoveToContent() != CoreXmlNodeType.None)
                CoreXmlFastHelper.ThrowError(reader, "Content after the root element.");
            value = null;
            return true;
        }

        object parsed;
        if (plan.HasLeafConverters)
        {
            long prevBudget = FastConverterBridge.BeginElementNodeBudget(options.MaxCharactersInDocument);
            try
            {
                parsed = ReadObjectFromCoreReader(plan, reader, currentDepth: 0, options.MaxDepth, options);
            }
            finally
            {
                FastConverterBridge.EndElementNodeBudget(prevBudget);
            }
        }
        else
        {
            parsed = ReadObjectFromCoreReader(plan, reader, currentDepth: 0, options.MaxDepth, options);
        }
        if (reader.ReadState is CoreXmlReadState.Error or CoreXmlReadState.Closed)
            CoreXmlFastHelper.ThrowError(reader, "The XML reader is in an error state.");
        if (checkTrailing && reader.MoveToContent() != CoreXmlNodeType.None)
            CoreXmlFastHelper.ThrowError(reader, "Content after the root element.");
        value = parsed;
        return true;
    }

    private static object ReadObjectFromCoreReader(FastReadPlan plan, CoreXmlReader reader, int currentDepth, int maxDepth, XmlSerializerOptions options, bool skipXsiTypeCheck = false)
    {
        if (currentDepth >= maxDepth)
            XmlSerializer.ThrowDepthExceeded(reader, maxDepth);
        if (plan.UnionTable is not null)
            return ReadUnionFromCoreReader(plan, reader, currentDepth, maxDepth, options);
        if (plan.PolymorphicTable is not null)
        {
            plan = ResolvePolymorphicCoreReaderPlan(plan, reader, options, isRoot: currentDepth == 0);
        }
        else if (!skipXsiTypeCheck && options.UseXsiTypeDiscriminator)
        {
            string? xsiTok = reader.GetAttribute("type", CoreXmlFastHelper.XsiNamespace);
            if (xsiTok is not null && !XmlSerializer.MatchesExpandedDiscriminator(reader, xsiTok, new XmlExpandedName(plan.RootName, plan.RootNamespace)))
                CoreXmlFastHelper.ThrowError(reader, "Unknown root discriminator.");
        }
        if (plan.IsParameterized)
            return ReadParameterizedObjectFromCoreReader(plan, reader, currentDepth, maxDepth, options);

        object instance = plan.CreateObject!();
        if (instance is null || !plan.Type.IsInstanceOfType(instance))
            ThrowHelper.ThrowInvalidOperationException("Contract factory produced a null or different type.");
        StringComparison nameComparison = options.PropertyNameCaseInsensitive ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        ulong seenMask = 0;

        if (reader.HasAttributes && reader.MoveToFirstAttribute())
        {
            FastReadAttr[] attrs = plan.Attributes;
            do
            {
                string attrNs = reader.NamespaceURI;
                if (string.Equals(attrNs, CoreXmlFastHelper.XmlnsNamespace, StringComparison.Ordinal))
                    continue;
                if (string.Equals(attrNs, CoreXmlFastHelper.XsiNamespace, StringComparison.Ordinal) &&
                    string.Equals(reader.LocalName, "nil", StringComparison.Ordinal))
                    continue;
                if (attrNs.Length == 0)
                {
                    string attrName = reader.LocalName;
                    for (int i = 0; i < attrs.Length; i++)
                    {
                        FastReadAttr a = attrs[i];
                        if (string.Equals(attrName, a.Name, nameComparison))
                        {
                            ulong bit = 1UL << a.PropIndex;
                            if ((seenMask & bit) != 0)
                                CoreXmlFastHelper.ThrowDuplicateMember(reader);
                            seenMask |= bit;
                            if (!a.IsIgnoredWhenReading)
                            {
                                object parsed = ParseScalarFromString(reader.Value, a.Scalar, a.MemberType, reader, options);
                                a.Setter!(instance, parsed);
                            }
                            break;
                        }
                    }
                }
            } while (reader.MoveToNextAttribute());
            reader.MoveToElement();
        }

        if (plan.TextProp is { } tp)
        {
            object? textVal;
            if (tp.Scalar == FastScalarKind.ByteArray)
            {
                textVal = CoreXmlFastHelper.ReadTextElementBase64(reader, currentDepth, maxDepth);
            }
            else if (tp.Scalar == FastScalarKind.MemoryByte && !tp.IsNullableValueType)
            {
                textVal = new Memory<byte>(CoreXmlFastHelper.ReadTextElementBase64(reader, currentDepth, maxDepth));
            }
            else if (tp.Scalar == FastScalarKind.ReadOnlyMemoryByte && !tp.IsNullableValueType)
            {
                textVal = new ReadOnlyMemory<byte>(CoreXmlFastHelper.ReadTextElementBase64(reader, currentDepth, maxDepth));
            }
            else if (ReflectionFastCommon.IsQualifiedNameScalar(tp.Scalar))
            {
                textVal = ReadQualifiedNameTextFromCoreReader(reader, tp.MemberType, currentDepth, maxDepth, options);
            }
            else
            {
                string raw = CoreXmlFastHelper.ReadTextElementString(reader, currentDepth, maxDepth);
                textVal = raw.Length == 0 && tp.IsNullableValueType
                    ? null
                    : ParseScalarFromString(raw, tp.Scalar, tp.MemberType, reader, options);
            }
            if (textVal is null && options.RespectNullableAnnotations && !tp.IsSetNullable)
                CoreXmlFastHelper.ThrowError(reader, $"Member '{tp.Name}' does not allow a null input.");
            tp.Setter!(instance, textVal);
            seenMask |= 1UL << tp.PropIndex;
            ValidateRequiredMask(plan, seenMask, reader);
            if (options.ApplyDefaultValuesOnRead && plan.HasExplicitDefaultValues)
                ApplyDefaultsHelper(plan, instance, seenMask);
            return instance;
        }

        bool empty = reader.IsEmptyElement;
        reader.ReadStartElement();
        if (empty)
        {
            ValidateRequiredMask(plan, seenMask, reader);
            if (options.ApplyDefaultValuesOnRead && plan.HasExplicitDefaultValues)
                ApplyDefaultsHelper(plan, instance, seenMask);
            return instance;
        }

        FastReadProp[] elems = plan.Elements;
        object?[]? unwrappedBuilders = plan.UnwrappedSlotCount > 0 ? new object?[plan.UnwrappedSlotCount] : null;
        List<object>?[]? choiceIdBuilders = plan.HasChoiceIdentifierCollections ? new List<object>?[plan.UnwrappedSlotCount] : null;

        while (reader.NodeType != CoreXmlNodeType.EndElement)
        {
            if (reader.EOF || reader.NodeType == CoreXmlNodeType.None)
                CoreXmlFastHelper.ThrowError(reader, "Unexpected end of XML.");

            if (reader.NodeType == CoreXmlNodeType.Element)
            {
                string local = reader.LocalName;
                string ns = reader.NamespaceURI;
                FastReadProp? matched = null;
                for (int i = 0; i < elems.Length; i++)
                {
                    FastReadProp cand = elems[i];
                    if (string.Equals(local, cand.Name, nameComparison) &&
                        string.Equals(ns, cand.NamespaceUri, StringComparison.Ordinal))
                    {
                        matched = cand;
                        break;
                    }
                }

                if (matched is null)
                {
                    XmlSerializer.SkipBounded(reader, currentDepth + 1, maxDepth);
                    continue;
                }

                if (currentDepth + 1 >= maxDepth)
                    XmlSerializer.ThrowDepthExceeded(reader, maxDepth);

                if (matched.Kind == FastPropKind.IgnoredWhenReading)
                {
                    ulong ignoreBit = 1UL << matched.PropIndex;
                    if (!matched.IsUnwrapped && (seenMask & ignoreBit) != 0)
                        CoreXmlFastHelper.ThrowDuplicateMember(reader);
                    seenMask |= ignoreBit;
                    XmlSerializer.SkipBounded(reader, currentDepth + 1, maxDepth);
                    continue;
                }

                if (matched.Kind == FastPropKind.ChoiceCollection)
                {
                    CollectionShape shape = matched.CollectionShape!;
                    int slot = matched.UnwrappedSlot;
                    object builder = unwrappedBuilders![slot] ??= shape.Create!();
                    object? item = ReadChoiceCollectionItemFromCoreReader(matched, reader, currentDepth + 1, maxDepth, options);
                    AddToCollectionBuilder(shape, builder, item);
                    if (choiceIdBuilders is not null && matched.ChoiceBranch!.Identifier is not null)
                        (choiceIdBuilders[slot] ??= []).Add(matched.ChoiceBranch.IdentifierValue!);
                    seenMask |= 1UL << matched.PropIndex;
                    continue;
                }

                if (matched.IsUnwrapped)
                {
                    CollectionShape shape = matched.CollectionShape!;
                    int slot = matched.UnwrappedSlot;
                    object builder = unwrappedBuilders![slot] ??= shape.Create!();
                    object? item = ReadUnwrappedItemFromCoreReader(matched, reader, currentDepth + 1, maxDepth, options);
                    AddToCollectionBuilder(shape, builder, item);
                    seenMask |= 1UL << matched.PropIndex;
                    continue;
                }

                ulong bit = 1UL << matched.PropIndex;
                if ((seenMask & bit) != 0)
                    CoreXmlFastHelper.ThrowDuplicateMember(reader);
                seenMask |= bit;

                if (matched.Kind == FastPropKind.ChoiceElement)
                {
                    ReadChoiceElementFromCoreReader(matched, instance, reader, currentDepth + 1, maxDepth, options);
                    continue;
                }

                if (CoreXmlFastHelper.IsNilElement(reader))
                {
                    if (!matched.IsCollectionNullable && matched.Kind is FastPropKind.ScalarArray or FastPropKind.ScalarList or FastPropKind.NestedArray or FastPropKind.NestedList or FastPropKind.ArrayItemRulesCollection)
                        CoreXmlFastHelper.ThrowNullCannotRepresent(reader, matched.MemberType);
                    object? nilVal;
                    if (matched.Kind == FastPropKind.NestedElement && matched.ChildPlan?.UnionTable is not null)
                    {
                        nilVal = ReadNilUnionFromCoreReader(matched.ChildPlan, matched.MemberType, reader, options);
                    }
                    else
                    {
                        if (matched.MemberType.IsValueType && !matched.IsNullableValueType)
                            CoreXmlFastHelper.ThrowNullCannotRepresent(reader, matched.MemberType);
                        ValidateCoreReaderNilDiscriminator(reader, options, isPolymorphicRoot: false);
                        CoreXmlFastHelper.ConsumeNilElement(reader);
                        nilVal = null;
                    }
                    if (nilVal is null && options.RespectNullableAnnotations && !matched.IsSetNullable)
                        CoreXmlFastHelper.ThrowError(reader, $"Member '{matched.Name}' does not allow a null input.");
                    matched.Setter!(instance, nilVal);
                    continue;
                }

                object? elemValue = ReadMatchedElementFromCoreReader(matched, reader, currentDepth + 1, maxDepth, options);
                if (elemValue is null && options.RespectNullableAnnotations && !matched.IsSetNullable)
                    CoreXmlFastHelper.ThrowError(reader, $"Member '{matched.Name}' does not allow a null input.");
                matched.Setter!(instance, elemValue);
                continue;
            }

            if (reader.NodeType is CoreXmlNodeType.Text or CoreXmlNodeType.CDATA or CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace)
            {
                if (!CoreXmlFastHelper.IsXmlWhitespaceOrEmpty(reader.Value))
                    CoreXmlFastHelper.ThrowError(reader, "Unexpected text in an object element.");
            }
            if (!reader.Read())
                CoreXmlFastHelper.ThrowError(reader, "Unexpected end of XML.");
        }

        reader.ReadEndElement();

        if (unwrappedBuilders is not null)
        {
            FastReadProp[] slotProps = plan.UnwrappedSlotProps;
            for (int slot = 0; slot < unwrappedBuilders.Length; slot++)
            {
                if (unwrappedBuilders[slot] is { } builder)
                {
                    FastReadProp p = slotProps[slot];
                    p.Setter!(instance, CompleteCollectionBuilder(p.CollectionShape!, builder));
                    if (choiceIdBuilders is not null &&
                        choiceIdBuilders[slot] is { } idList &&
                        p.ChoiceBranch?.Identifier is { Set: not null, CompleteCollection: not null } idInfo)
                    {
                        idInfo.Set(instance, idInfo.CompleteCollection(idList));
                    }
                }
            }
        }

        ValidateRequiredMask(plan, seenMask, reader);
        if (options.ApplyDefaultValuesOnRead && plan.HasExplicitDefaultValues)
            ApplyDefaultsHelper(plan, instance, seenMask);
        return instance;
    }

    private static object ReadParameterizedObjectFromCoreReader(FastReadPlan plan, CoreXmlReader reader, int currentDepth, int maxDepth, XmlSerializerOptions options)
    {
        object?[] args = (object?[])plan.ParamDefaults!.Clone();
        List<(Action<object, object?> Setter, object? Value)>? unboundAssignments = null;
        StringComparison nameComparison = options.PropertyNameCaseInsensitive ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        ulong seenMask = 0;

        if (reader.HasAttributes && reader.MoveToFirstAttribute())
        {
            FastReadAttr[] attrs = plan.Attributes;
            do
            {
                string attrNs = reader.NamespaceURI;
                if (string.Equals(attrNs, CoreXmlFastHelper.XmlnsNamespace, StringComparison.Ordinal))
                    continue;
                if (string.Equals(attrNs, CoreXmlFastHelper.XsiNamespace, StringComparison.Ordinal) &&
                    string.Equals(reader.LocalName, "nil", StringComparison.Ordinal))
                    continue;
                if (attrNs.Length == 0)
                {
                    string attrName = reader.LocalName;
                    for (int i = 0; i < attrs.Length; i++)
                    {
                        FastReadAttr a = attrs[i];
                        if (string.Equals(attrName, a.Name, nameComparison))
                        {
                            ulong bit = 1UL << a.PropIndex;
                            if ((seenMask & bit) != 0)
                                CoreXmlFastHelper.ThrowDuplicateMember(reader);
                            seenMask |= bit;
                            if (!a.IsIgnoredWhenReading)
                            {
                                object parsed = ParseScalarFromString(reader.Value, a.Scalar, a.MemberType, reader, options);
                                if (a.ParamSlot >= 0)
                                    args[a.ParamSlot] = parsed;
                                else
                                    (unboundAssignments ??= []).Add((a.Setter!, parsed));
                            }
                            break;
                        }
                    }
                }
            } while (reader.MoveToNextAttribute());
            reader.MoveToElement();
        }

        if (plan.TextProp is { } tp)
        {
            object? textVal;
            if (tp.Scalar == FastScalarKind.ByteArray)
            {
                textVal = CoreXmlFastHelper.ReadTextElementBase64(reader, currentDepth, maxDepth);
            }
            else if (tp.Scalar == FastScalarKind.MemoryByte && !tp.IsNullableValueType)
            {
                textVal = new Memory<byte>(CoreXmlFastHelper.ReadTextElementBase64(reader, currentDepth, maxDepth));
            }
            else if (tp.Scalar == FastScalarKind.ReadOnlyMemoryByte && !tp.IsNullableValueType)
            {
                textVal = new ReadOnlyMemory<byte>(CoreXmlFastHelper.ReadTextElementBase64(reader, currentDepth, maxDepth));
            }
            else if (ReflectionFastCommon.IsQualifiedNameScalar(tp.Scalar))
            {
                textVal = ReadQualifiedNameTextFromCoreReader(reader, tp.MemberType, currentDepth, maxDepth, options);
            }
            else
            {
                string raw = CoreXmlFastHelper.ReadTextElementString(reader, currentDepth, maxDepth);
                textVal = raw.Length == 0 && tp.IsNullableValueType
                    ? null
                    : ParseScalarFromString(raw, tp.Scalar, tp.MemberType, reader, options);
            }
            if (textVal is null && options.RespectNullableAnnotations && !tp.IsSetNullable)
                CoreXmlFastHelper.ThrowError(reader, $"Member '{tp.Name}' does not allow a null input.");
            if (tp.ParamSlot >= 0)
                args[tp.ParamSlot] = textVal;
            else
                (unboundAssignments ??= []).Add((tp.Setter!, textVal));
            seenMask |= 1UL << tp.PropIndex;
            ValidateRequiredMask(plan, seenMask, reader);
            if (options.RespectRequiredConstructorParameters)
                ValidateRequiredCtorParamMask(plan, seenMask, reader);
            if (options.ApplyDefaultValuesOnRead && plan.HasExplicitDefaultValues)
                ApplyParameterizedDefaults(plan, args, ref unboundAssignments, seenMask);
            object createdText = plan.CreateObjectWithArgs!(args);
            if (createdText is null || !plan.Type.IsInstanceOfType(createdText))
                ThrowHelper.ThrowInvalidOperationException("Contract factory produced a null or different type.");
            if (unboundAssignments is not null)
            {
                for (int i = 0; i < unboundAssignments.Count; i++)
                    unboundAssignments[i].Setter(createdText, unboundAssignments[i].Value);
            }
            return createdText;
        }

        bool empty = reader.IsEmptyElement;
        reader.ReadStartElement();
        if (!empty)
        {
            FastReadProp[] elems = plan.Elements;
            object?[]? unwrappedBuilders = plan.UnwrappedSlotCount > 0 ? new object?[plan.UnwrappedSlotCount] : null;
            List<int>? unwrappedOrder = null;
            while (reader.NodeType != CoreXmlNodeType.EndElement)
            {
                if (reader.EOF || reader.NodeType == CoreXmlNodeType.None)
                    CoreXmlFastHelper.ThrowError(reader, "Unexpected end of XML.");

                if (reader.NodeType == CoreXmlNodeType.Element)
                {
                    string local = reader.LocalName;
                    string ns = reader.NamespaceURI;
                    FastReadProp? matched = null;
                    for (int i = 0; i < elems.Length; i++)
                    {
                        FastReadProp cand = elems[i];
                        if (string.Equals(local, cand.Name, nameComparison) &&
                            string.Equals(ns, cand.NamespaceUri, StringComparison.Ordinal))
                        {
                            matched = cand;
                            break;
                        }
                    }

                    if (matched is null)
                    {
                        XmlSerializer.SkipBounded(reader, currentDepth + 1, maxDepth);
                        continue;
                    }

                    if (currentDepth + 1 >= maxDepth)
                        XmlSerializer.ThrowDepthExceeded(reader, maxDepth);

                    if (matched.Kind == FastPropKind.IgnoredWhenReading)
                    {
                        ulong ignoreBit = 1UL << matched.PropIndex;
                        if (!matched.IsUnwrapped && (seenMask & ignoreBit) != 0)
                            CoreXmlFastHelper.ThrowDuplicateMember(reader);
                        seenMask |= ignoreBit;
                        XmlSerializer.SkipBounded(reader, currentDepth + 1, maxDepth);
                        continue;
                    }

                    if (matched.Kind == FastPropKind.ChoiceCollection)
                    {
                        CollectionShape shape = matched.CollectionShape!;
                        int slot = matched.UnwrappedSlot;
                        bool firstTime = unwrappedBuilders![slot] is null;
                        object builder = unwrappedBuilders![slot] ??= shape.Create!();
                        object? item = ReadChoiceCollectionItemFromCoreReader(matched, reader, currentDepth + 1, maxDepth, options);
                        AddToCollectionBuilder(shape, builder, item);
                        if (firstTime) (unwrappedOrder ??= []).Add(slot);
                        seenMask |= 1UL << matched.PropIndex;
                        continue;
                    }

                    if (matched.IsUnwrapped)
                    {
                        CollectionShape shape = matched.CollectionShape!;
                        int slot = matched.UnwrappedSlot;
                        bool firstTime = unwrappedBuilders![slot] is null;
                        object builder = unwrappedBuilders![slot] ??= shape.Create!();
                        object? item = ReadUnwrappedItemFromCoreReader(matched, reader, currentDepth + 1, maxDepth, options);
                        AddToCollectionBuilder(shape, builder, item);
                        if (firstTime) (unwrappedOrder ??= []).Add(slot);
                        seenMask |= 1UL << matched.PropIndex;
                        continue;
                    }

                    ulong bit = 1UL << matched.PropIndex;
                    if ((seenMask & bit) != 0)
                        CoreXmlFastHelper.ThrowDuplicateMember(reader);
                    seenMask |= bit;

                    object? elemValue;
                    if (matched.Kind == FastPropKind.ChoiceElement)
                    {
                        FastReadChoiceBranch branch = matched.ChoiceBranch!;
                        elemValue = ReadValuePropFromCoreReader(branch.ValueProp, branch.IsNullable, reader, currentDepth + 1, maxDepth, options);
                        if (elemValue is null && options.RespectNullableAnnotations && !matched.IsSetNullable)
                            CoreXmlFastHelper.ThrowError(reader, $"Member '{matched.Name}' does not allow a null input.");
                    }
                    else if (CoreXmlFastHelper.IsNilElement(reader))
                    {
                        if (!matched.IsCollectionNullable && matched.Kind is FastPropKind.ScalarArray or FastPropKind.ScalarList or FastPropKind.NestedArray or FastPropKind.NestedList or FastPropKind.ArrayItemRulesCollection)
                            CoreXmlFastHelper.ThrowNullCannotRepresent(reader, matched.MemberType);
                        if (matched.Kind == FastPropKind.NestedElement && matched.ChildPlan?.UnionTable is not null)
                        {
                            elemValue = ReadNilUnionFromCoreReader(matched.ChildPlan, matched.MemberType, reader, options);
                        }
                        else
                        {
                            if (matched.MemberType.IsValueType && !matched.IsNullableValueType)
                                CoreXmlFastHelper.ThrowNullCannotRepresent(reader, matched.MemberType);
                            ValidateCoreReaderNilDiscriminator(reader, options, isPolymorphicRoot: false);
                            CoreXmlFastHelper.ConsumeNilElement(reader);
                            elemValue = null;
                        }
                        if (elemValue is null && options.RespectNullableAnnotations && !matched.IsSetNullable)
                            CoreXmlFastHelper.ThrowError(reader, $"Member '{matched.Name}' does not allow a null input.");
                    }
                    else
                    {
                        elemValue = ReadMatchedElementFromCoreReader(matched, reader, currentDepth + 1, maxDepth, options);
                        if (elemValue is null && options.RespectNullableAnnotations && !matched.IsSetNullable)
                            CoreXmlFastHelper.ThrowError(reader, $"Member '{matched.Name}' does not allow a null input.");
                    }

                    if (matched.ParamSlot >= 0)
                        args[matched.ParamSlot] = elemValue;
                    else
                        (unboundAssignments ??= []).Add((matched.Setter!, elemValue));
                    continue;
                }

                if (reader.NodeType is CoreXmlNodeType.Text or CoreXmlNodeType.CDATA or CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace)
                {
                    if (!CoreXmlFastHelper.IsXmlWhitespaceOrEmpty(reader.Value))
                        CoreXmlFastHelper.ThrowError(reader, "Unexpected text in an object element.");
                }
                if (!reader.Read())
                    CoreXmlFastHelper.ThrowError(reader, "Unexpected end of XML.");
            }
            reader.ReadEndElement();

            if (unwrappedOrder is not null)
            {
                FastReadProp[] slotProps = plan.UnwrappedSlotProps;
                for (int u = 0; u < unwrappedOrder.Count; u++)
                {
                    int slot = unwrappedOrder[u];
                    FastReadProp p = slotProps[slot];
                    object completed = CompleteCollectionBuilder(p.CollectionShape!, unwrappedBuilders![slot]!);
                    if (p.ParamSlot >= 0)
                        args[p.ParamSlot] = completed;
                    else
                        (unboundAssignments ??= []).Add((p.Setter!, completed));
                }
            }
        }

        ValidateRequiredMask(plan, seenMask, reader);
        if (options.RespectRequiredConstructorParameters)
            ValidateRequiredCtorParamMask(plan, seenMask, reader);
        if (options.ApplyDefaultValuesOnRead && plan.HasExplicitDefaultValues)
            ApplyParameterizedDefaults(plan, args, ref unboundAssignments, seenMask);
        object created = plan.CreateObjectWithArgs!(args);
        if (created is null || !plan.Type.IsInstanceOfType(created))
            ThrowHelper.ThrowInvalidOperationException("Contract factory produced a null or different type.");
        if (unboundAssignments is not null)
        {
            for (int i = 0; i < unboundAssignments.Count; i++)
                unboundAssignments[i].Setter(created, unboundAssignments[i].Value);
        }
        return created;
    }

    private static void ApplyParameterizedDefaults(
        FastReadPlan plan,
        object?[] args,
        ref List<(Action<object, object?> Setter, object? Value)>? unboundAssignments,
        ulong seenMask)
    {
        DefaultValueEntry[] defaults = plan.DefaultValues;
        for (int i = 0; i < defaults.Length; i++)
        {
            ref readonly DefaultValueEntry d = ref defaults[i];
            if ((seenMask & (1UL << d.PropIndex)) != 0) continue;
            if (d.ParamSlot >= 0)
                args[d.ParamSlot] = d.DefaultValue;
            else if (d.Setter is not null)
                (unboundAssignments ??= []).Add((d.Setter, d.DefaultValue));
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ValidateRequiredMask(FastReadPlan plan, ulong seenMask, CoreXmlReader reader)
    {
        if ((seenMask & plan.RequiredMask) != plan.RequiredMask)
        {
            ThrowMissingRequired(plan, seenMask, reader);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ValidateRequiredCtorParamMask(FastReadPlan plan, ulong seenMask, CoreXmlReader reader)
    {
        if ((seenMask & plan.RequiredCtorParamMask) != plan.RequiredCtorParamMask)
        {
            ThrowMissingRequiredCtorParam(plan, seenMask, reader);
        }
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowMissingRequiredCtorParam(FastReadPlan plan, ulong seenMask, CoreXmlReader reader)
    {
        for (int i = 0; i < plan.Attributes.Length; i++)
        {
            if ((plan.RequiredCtorParamMask & (1UL << plan.Attributes[i].PropIndex)) != 0 &&
                (seenMask & (1UL << plan.Attributes[i].PropIndex)) == 0)
                CoreXmlFastHelper.ThrowError(reader, $"Required constructor parameter member '{plan.Attributes[i].Name}' is missing.");
        }
        for (int i = 0; i < plan.Elements.Length; i++)
        {
            if ((plan.RequiredCtorParamMask & (1UL << plan.Elements[i].PropIndex)) != 0 &&
                (seenMask & (1UL << plan.Elements[i].PropIndex)) == 0)
                CoreXmlFastHelper.ThrowError(reader, $"Required constructor parameter member '{plan.Elements[i].Name}' is missing.");
        }
        if (plan.TextProp is { } tp &&
            (plan.RequiredCtorParamMask & (1UL << tp.PropIndex)) != 0 &&
            (seenMask & (1UL << tp.PropIndex)) == 0)
        {
            CoreXmlFastHelper.ThrowError(reader, $"Required constructor parameter member '{tp.Name}' is missing.");
        }
        CoreXmlFastHelper.ThrowError(reader, "A required constructor parameter member is missing.");
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowMissingRequired(FastReadPlan plan, ulong seenMask, CoreXmlReader reader)
    {
        for (int i = 0; i < plan.Attributes.Length; i++)
        {
            if ((plan.RequiredMask & (1UL << plan.Attributes[i].PropIndex)) != 0 &&
                (seenMask & (1UL << plan.Attributes[i].PropIndex)) == 0)
                CoreXmlFastHelper.ThrowError(reader, $"Required member '{plan.Attributes[i].Name}' is missing.");
        }
        for (int i = 0; i < plan.Elements.Length; i++)
        {
            if ((plan.RequiredMask & (1UL << plan.Elements[i].PropIndex)) != 0 &&
                (seenMask & (1UL << plan.Elements[i].PropIndex)) == 0)
                CoreXmlFastHelper.ThrowError(reader, $"Required member '{plan.Elements[i].Name}' is missing.");
        }
        if (plan.TextProp is { } tp &&
            (plan.RequiredMask & (1UL << tp.PropIndex)) != 0 &&
            (seenMask & (1UL << tp.PropIndex)) == 0)
        {
            CoreXmlFastHelper.ThrowError(reader, $"Required member '{tp.Name}' is missing.");
        }
        CoreXmlFastHelper.ThrowError(reader, "A required member is missing.");
    }

    private static object? ReadUnwrappedItemFromCoreReader(FastReadProp p, CoreXmlReader reader, int currentDepth, int maxDepth, XmlSerializerOptions options)
    {
        if (currentDepth >= maxDepth)
            XmlSerializer.ThrowDepthExceeded(reader, maxDepth);
        if (CoreXmlFastHelper.IsNilElement(reader))
        {
            if (p.ChildPlan?.UnionTable is not null)
                return ReadNilUnionFromCoreReader(p.ChildPlan, p.ItemType, reader, options);
            if (p.ItemType.IsValueType && !p.IsNullableValueType)
                CoreXmlFastHelper.ThrowNullCannotRepresent(reader, p.ItemType);
            ValidateCoreReaderNilDiscriminator(reader, options, isPolymorphicRoot: false);
            CoreXmlFastHelper.ConsumeNilElement(reader);
            return null;
        }
        if (p.Kind is FastPropKind.NestedList or FastPropKind.NestedArray)
        {
            return ReadObjectFromCoreReader(p.ChildPlan!, reader, currentDepth, maxDepth, options);
        }
        return ReadScalarElementFromCoreReader(reader, p.Scalar, p.ItemType, options);
    }

    private static object? ReadMatchedElementFromCoreReader(FastReadProp p, CoreXmlReader reader, int currentDepth, int maxDepth, XmlSerializerOptions options)
    {
        if (currentDepth >= maxDepth)
            XmlSerializer.ThrowDepthExceeded(reader, maxDepth);
        if (p.Kind == FastPropKind.LeafConverter)
        {
            if (p.LeafConverter is Nodes.XmlElementNodeConverter)
                return FastConverterBridge.ReadCoreLeafWithConverter(reader, p.LeafConverter, currentDepth, options);

            int remainingDepth = maxDepth - currentDepth;
            if (remainingDepth <= 0)
                XmlSerializer.ThrowDepthExceeded(reader, maxDepth);
            object? converted;
            using (var subtree = new CoreXmlSubtreeReader(reader, remainingDepth))
            {
                subtree.Read();
                converted = p.LeafConverter!.ReadCore(subtree, options);
                if (reader.ReadState is CoreXmlReadState.Error or CoreXmlReadState.Closed)
                    CoreXmlFastHelper.ThrowError(reader, "The XML reader is in an error state.");
                if (!subtree.EOF)
                    CoreXmlFastHelper.ThrowError(subtree, "Converter must consume exactly one complete element.");
            }
            if (reader.ReadState is CoreXmlReadState.Error or CoreXmlReadState.Closed)
                CoreXmlFastHelper.ThrowError(reader, "The XML reader is in an error state.");
            reader.Read();
            if (reader.ReadState is CoreXmlReadState.Error or CoreXmlReadState.Closed)
                CoreXmlFastHelper.ThrowError(reader, "The XML reader is in an error state.");
            return converted;
        }
        if (p.Kind == FastPropKind.ScalarElement)
        {
            return ReadScalarElementFromCoreReader(reader, p.Scalar, p.MemberType, options);
        }
        if (p.Kind == FastPropKind.NestedElement)
        {
            return ReadObjectFromCoreReader(p.ChildPlan!, reader, currentDepth, maxDepth, options);
        }
        if (p.Kind == FastPropKind.ArrayItemRulesCollection)
        {
            return ReadArrayItemLevelFromCoreReader(p.ArrayItemLevel!, reader, currentDepth, maxDepth, options);
        }
        if (ReflectionFastCommon.IsDictionaryPropKind(p.Kind))
        {
            return ReadDictionaryFromCoreReader(p, reader, currentDepth, maxDepth, options);
        }

        // Wrapped collection: ScalarArray, ScalarList, NestedArray, NestedList
        CoreXmlFastHelper.ValidateScalarAttributes(reader, allowNil: true);
        CollectionShape shape = p.CollectionShape!;
        object builder = shape.Create!();
        bool empty = reader.IsEmptyElement;
        reader.ReadStartElement();
        if (!empty)
        {
            while (reader.NodeType != CoreXmlNodeType.EndElement)
            {
                if (reader.EOF || reader.NodeType == CoreXmlNodeType.None)
                    CoreXmlFastHelper.ThrowError(reader, "Unexpected end of XML.");
                if (reader.NodeType == CoreXmlNodeType.Element)
                {
                    if (!string.Equals(reader.LocalName, p.ItemName, StringComparison.Ordinal) ||
                        !string.Equals(reader.NamespaceURI, p.ItemNamespace, StringComparison.Ordinal))
                    {
                        XmlSerializer.SkipBounded(reader, currentDepth + 1, maxDepth);
                        continue;
                    }
                    object? item = ReadUnwrappedItemFromCoreReader(p, reader, currentDepth + 1, maxDepth, options);
                    AddToCollectionBuilder(shape, builder, item);
                    continue;
                }
                if (reader.NodeType is CoreXmlNodeType.Text or CoreXmlNodeType.CDATA or CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace)
                {
                    if (!CoreXmlFastHelper.IsXmlWhitespaceOrEmpty(reader.Value))
                        CoreXmlFastHelper.ThrowError(reader, "Unexpected text in a collection element.");
                }
                if (!reader.Read())
                    CoreXmlFastHelper.ThrowError(reader, "Unexpected end of XML.");
            }
            reader.ReadEndElement();
        }
        return CompleteCollectionBuilder(shape, builder);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static object ReadScalarElementFromCoreReader(CoreXmlReader reader, FastScalarKind kind, Type targetType, XmlSerializerOptions options) => kind switch
    {
        FastScalarKind.String => CoreXmlFastHelper.ReadElementString(reader),
        FastScalarKind.Int32 => CoreXmlFastHelper.ReadElementInt32(reader),
        FastScalarKind.Int64 => CoreXmlFastHelper.ReadElementInt64(reader),
        FastScalarKind.Boolean => CoreXmlFastHelper.ReadElementBoolean(reader),
        FastScalarKind.Decimal => CoreXmlFastHelper.ReadElementDecimal(reader),
        FastScalarKind.ByteArray => CoreXmlFastHelper.ReadElementBase64(reader),
        FastScalarKind.MemoryByte => new Memory<byte>(CoreXmlFastHelper.ReadElementBase64(reader)),
        FastScalarKind.ReadOnlyMemoryByte => new ReadOnlyMemory<byte>(CoreXmlFastHelper.ReadElementBase64(reader)),
        FastScalarKind.DataContractEnum => ParseDataContractEnumFromCoreReader(reader, CoreXmlFastHelper.ReadElementString(reader), targetType),
        FastScalarKind.DataContractDateTimeOffset => ReadDataContractDateTimeOffsetFromCoreReader(reader, options),
        FastScalarKind.XmlQualifiedName or FastScalarKind.XmlExpandedName => ReadQualifiedNameElementFromCoreReader(reader, targetType, options),
        _ => CoreXmlFastHelper.ReadElementScalar(reader, targetType),
    };

    private static object ReadQualifiedNameElementFromCoreReader(CoreXmlReader reader, Type targetType, XmlSerializerOptions options)
    {
        CoreXmlFastHelper.ValidateScalarAttributes(reader);
        Type actualType = Nullable.GetUnderlyingType(targetType) ?? targetType;
        if (reader.IsEmptyElement)
        {
            reader.ReadStartElement();
            return actualType == typeof(XmlExpandedName) ? Scalar.EmptyExpandedName : XmlQualifiedName.Empty;
        }
        reader.ReadStartElement();
        string? single = null;
        StringBuilder? combined = null;
        while (reader.NodeType != CoreXmlNodeType.EndElement)
        {
            if (reader.EOF || reader.NodeType == CoreXmlNodeType.None)
                CoreXmlFastHelper.ThrowError(reader, "Unexpected end of XML.");
            if (reader.NodeType is CoreXmlNodeType.Text or CoreXmlNodeType.CDATA or CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace)
            {
                string chunk = reader.Value;
                if (single is null) single = chunk;
                else (combined ??= new StringBuilder(single)).Append(chunk);
            }
            else if (reader.NodeType is not (CoreXmlNodeType.Comment or CoreXmlNodeType.ProcessingInstruction))
            {
                CoreXmlFastHelper.ThrowError(reader, "A scalar element cannot contain child elements.");
            }
            if (!reader.Read())
                CoreXmlFastHelper.ThrowError(reader, "Unexpected end of XML.");
        }
        // Resolve the QName while positioned on EndElement so element-local xmlns:* declarations remain in scope.
        string text = combined?.ToString() ?? single ?? string.Empty;
        object parsed = ParseQualifiedNameFromCoreReader(text, targetType, reader, options);
        reader.ReadEndElement();
        return parsed;
    }

    private static object ReadQualifiedNameTextFromCoreReader(CoreXmlReader reader, Type targetType, int elementDepth, int maxDepth, XmlSerializerOptions options)
    {
        Type actualType = Nullable.GetUnderlyingType(targetType) ?? targetType;
        bool empty = reader.IsEmptyElement;
        reader.ReadStartElement();
        if (empty)
            return actualType == typeof(XmlExpandedName) ? Scalar.EmptyExpandedName : XmlQualifiedName.Empty;

        string? first = null;
        StringBuilder? sb = null;
        while (reader.NodeType != CoreXmlNodeType.EndElement)
        {
            if (reader.EOF || reader.NodeType == CoreXmlNodeType.None)
                CoreXmlFastHelper.ThrowError(reader, "Unexpected end of XML.");
            if (reader.NodeType == CoreXmlNodeType.Element)
            {
                XmlSerializer.SkipBounded(reader, elementDepth + 1, maxDepth);
                continue;
            }
            if (reader.NodeType is CoreXmlNodeType.Text or CoreXmlNodeType.CDATA or CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace)
            {
                string part = reader.Value;
                if (first is null) first = part;
                else (sb ??= new StringBuilder(first)).Append(part);
            }
            if (!reader.Read())
                CoreXmlFastHelper.ThrowError(reader, "Unexpected end of XML.");
        }
        string text = sb is not null ? sb.ToString() : (first ?? string.Empty);
        object parsed = ParseQualifiedNameFromCoreReader(text, targetType, reader, options);
        reader.ReadEndElement();
        return parsed;
    }

    private static object ParseQualifiedNameFromCoreReader(string lexical, Type targetType, CoreXmlReader reader, XmlSerializerOptions options)
    {
        ReadOnlySpan<char> trimmed = lexical.AsSpan().Trim(" \t\r\n");
        Type actualType = Nullable.GetUnderlyingType(targetType) ?? targetType;
        if (trimmed.IsEmpty)
            return actualType == typeof(XmlExpandedName) ? Scalar.EmptyExpandedName : XmlQualifiedName.Empty;

        int colon = trimmed.IndexOf(':');
        string local;
        string ns;
        if (colon >= 0)
        {
            ReadOnlySpan<char> prefixSpan = trimmed[..colon];
            ReadOnlySpan<char> localSpan = trimmed[(colon + 1)..];
            if (!XmlName.IsValidNCName(prefixSpan, options.XmlEdition) ||
                !XmlName.IsValidNCName(localSpan, options.XmlEdition))
            {
                CoreXmlFastHelper.ThrowError(reader, "The XML value is not a valid XML qualified name.");
            }
            string prefix = prefixSpan.ToString();
            if (string.Equals(prefix, "xmlns", StringComparison.Ordinal))
                CoreXmlFastHelper.ThrowError(reader, "The reserved 'xmlns' prefix cannot be used in an XML qualified name.");
            string? resolved = reader.LookupNamespace(prefix);
            if (string.IsNullOrEmpty(resolved))
                CoreXmlFastHelper.ThrowError(reader, "Undeclared XML namespace prefix in qualified name.");
            ns = resolved;
            local = localSpan.ToString();
        }
        else
        {
            if (!XmlName.IsValidNCName(trimmed, options.XmlEdition))
                CoreXmlFastHelper.ThrowError(reader, "The XML value is not a valid XML qualified name.");
            ns = reader.LookupNamespace(string.Empty) ?? string.Empty;
            local = trimmed.Length == lexical.Length ? lexical : trimmed.ToString();
        }
        return actualType == typeof(XmlExpandedName)
            ? new XmlExpandedName(local, ns)
            : new XmlQualifiedName(local, ns);
    }

    private static DateTimeOffset ReadDataContractDateTimeOffsetFromCoreReader(CoreXmlReader reader, XmlSerializerOptions options)
    {
        CoreXmlFastHelper.ValidateScalarAttributes(reader);
        return DataContractDateTimeOffsetConverter.ReadCoreDateTimeOffset(reader, options);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static object ParseScalarFromString(string text, FastScalarKind kind, Type targetType, CoreXmlReader reader, XmlSerializerOptions options) =>
        kind == FastScalarKind.String ? text
        : kind == FastScalarKind.DataContractEnum ? ParseDataContractEnumString(text, targetType)
        : ReflectionFastCommon.IsQualifiedNameScalar(kind) ? ParseQualifiedNameFromCoreReader(text, targetType, reader, options)
        : Scalar.Parse(text, targetType);

    private static object ParseDataContractEnumFromCoreReader(CoreXmlReader reader, string text, Type targetType)
    {
        Type enumType = Nullable.GetUnderlyingType(targetType) ?? targetType;
        if (DataContractFastEnum.TryParseBoxedText(text, enumType, out object? parsed))
            return parsed;
        CoreXmlFastHelper.ThrowError(reader, $"Invalid enum value for '{enumType}'.");
        return null;
    }

    private static object ParseDataContractEnumString(string text, Type targetType)
    {
        Type enumType = Nullable.GetUnderlyingType(targetType) ?? targetType;
        if (DataContractFastEnum.TryParseBoxedText(text, enumType, out object? parsed))
            return parsed;
        throw new XmlProcessingException($"Invalid enum value for '{enumType}'.");
    }
}
