using System.Buffers;
using System.Collections;
using System.Globalization;
using System.Runtime.InteropServices;
using CoreXml.Internal;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;

namespace CoreXml;

public static partial class XmlSerializer
{
    private static XmlTypeInfo ResolveTypeInfo(Type type, XmlSerializerOptions options, XmlTypeInfo? rootInfo)
    {
        var info = rootInfo is not null && rootInfo.Type == type ? rootInfo : options.GetTypeInfoCore(type);
        info = info.PolymorphicBase ?? info;
        VerifySelectedEditionMemberNames(info, options);
        return info;
    }

    private static void VerifySelectedEditionMemberNames(XmlTypeInfo info, XmlSerializerOptions options)
    {
        if (!options.FourthEdition) return;
        foreach (var property in info.PropertyArray)
        {
            if (property.Kind != XmlMemberKind.Text) Internal.XmlNameValidation.VerifyFourthEditionNCName(property.Name);
            if (property.CollectionItemName is { } itemName) Internal.XmlNameValidation.VerifyFourthEditionNCName(itemName);
            if (property.CollectionItemRules is { } rules)
            {
                for (int i = 0; i < rules.Length; i++)
                {
                    if (rules[i].ElementName is { } ruleName)
                        Internal.XmlNameValidation.VerifyFourthEditionNCName(ruleName);
                }
            }
            if (property.ChoiceInfo is { } choice)
            {
                for (int i = 0; i < choice.Branches.Length; i++)
                    Internal.XmlNameValidation.VerifyFourthEditionNCName(choice.Branches[i].Name);
            }
        }
    }

    private static void WriteElementCore(CoreXmlWriter writer, string name, string ns, object? value, Type type,
        XmlSerializerOptions options, HashSet<object>? active, int depth, XmlTypeInfo? rootInfo, bool layoutBefore, string? discriminator = null, bool participatingRoot = false,
        string? collectionItemName = null, string? collectionItemNamespace = null, XmlConverter? memberConverter = null,
        string? defaultElementNamespace = null, bool omitStartEndElement = false, XmlSerializerNamespaces? rootOverrideNamespaces = null,
        XmlCollectionItemRule[]? collectionItemRules = null, int collectionNestingLevel = 0, XmlReferenceResolver? refResolver = null)
    {
        if (depth >= options.MaxDepth) ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
        VerifySelectedEditionName(name, options);
        if (depth == 0 && refResolver is null && options.PreservesReferences)
            refResolver = CreateReferenceResolver(options);
        var actualType = Nullable.GetUnderlyingType(type) ?? type;
        var resolvedConverter = value is null ? null : (memberConverter ?? options.FindConverter(type, rootInfo));
        bool isScalar = Scalar.IsSupported(actualType);
        if (value is not null && !participatingRoot && options.UsesNestedDiscriminator && discriminator is null &&
            actualType.IsInstanceOfType(value) &&
            resolvedConverter is null && !isScalar &&
            options.GetCollection(type).ItemType is null && type != typeof(object))
        {
            var polyCandidate = rootInfo is not null && (rootInfo.Type == type || rootInfo.Type == actualType) ? rootInfo : options.GetTypeInfoCore(actualType);
            if (polyCandidate.PolymorphicBase is { } baseInfo)
            {
                var selected = baseInfo;
                if (value.GetType() != type)
                {
                    var registration = FindDerivedContract(polyCandidate, value.GetType());
                    selected = registration.Value ?? throw new NotSupportedException("Runtime type is not explicitly registered.");
                    discriminator = registration.Key;
                }
                ValidatePolymorphicConverter(options, selected);
                type = selected.Type;
                actualType = type;
                isScalar = Scalar.IsSupported(actualType);
                rootInfo = selected;
                participatingRoot = true;
                resolvedConverter = memberConverter ?? options.FindConverter(type, rootInfo);
            }
        }
        bool trackRef = refResolver is not null && value is not null &&
                        (resolvedConverter is null || resolvedConverter is IDataContractReferenceAwareConverter) &&
                        ShouldTrackReference(actualType, rootInfo, options, resolvedConverter);
        string? assignedRefId = null;
        bool refAlreadyExists = false;
        if (trackRef)
        {
            if (!actualType.IsInstanceOfType(value))
                ThrowHelper.ThrowArgumentException($"Value is not assignable to '{type}'.", nameof(value));
            if (resolvedConverter is null)
            {
                var preShape = options.GetCollection(type);
                if (preShape.IsConcurrentQueue && value!.GetType() != type)
                    ThrowHelper.ThrowNotSupportedException("ConcurrentQueue snapshot serialization requires an exact runtime type.");
                if (preShape.IsConcurrentStack && value!.GetType() != type)
                    ThrowHelper.ThrowNotSupportedException("ConcurrentStack snapshot serialization requires an exact runtime type.");
                if (preShape.ItemType is null && value!.GetType() != actualType && !IsPolymorphicUnionRuntime(actualType, rootInfo, options))
                    Internal.XmlThrowHelper.ThrowPolymorphismNotSupported();
            }
            assignedRefId = GetValidatedReferenceId(refResolver!, value!, out refAlreadyExists);
        }
        bool suppressDiscriminatorForCycle = (discriminator is not null && refAlreadyExists)
            || (discriminator is not null
                && value is not null
                && active is not null
                && active.Contains(value)
                && (resolvedConverter is null || resolvedConverter is IDataContractReferenceAwareConverter)
                && !isScalar);
        XmlSerializerNamespaces? optionsNs = depth == 0 ? options.FrozenNamespaces : null;
        XmlSerializerNamespaces? overrideNs = depth == 0 && rootOverrideNamespaces is { Count: > 0 } ? rootOverrideNamespaces : null;
        List<KeyValuePair<string, string>>? instanceNs = refAlreadyExists ? null : ResolveInstanceNamespaces(value, actualType, options, active, rootInfo, resolvedConverter, isScalar);
        bool hasHoistedNamespaces = optionsNs is not null || overrideNs is not null || instanceNs is not null;
        string? startPrefix = hasHoistedNamespaces ? SelectStartElementPrefix(ns, optionsNs, overrideNs, instanceNs) : null;
        if (layoutBefore && !omitStartEndElement) WriteLayout(writer, depth, options);
        if (resolvedConverter is Nodes.XmlElementNodeConverter && value is Nodes.XmlElementNode snapshot)
            value = snapshot.WriteStart(writer, name, ns, depth, options, writeStartElement: !omitStartEndElement);
        else if (!omitStartEndElement)
            writer.WriteStartElement(startPrefix, name, ns);
        if (hasHoistedNamespaces)
            WriteHoistedNamespaces(writer, ns, startPrefix, optionsNs, overrideNs, instanceNs, omitStartEndElement);
        if (refAlreadyExists)
        {
            WriteReferenceAttribute(writer, options, isRef: true, assignedRefId!, optionsNs, overrideNs, instanceNs);
            if (!omitStartEndElement) writer.WriteEndElement();
            return;
        }
        if (assignedRefId is not null)
            WriteReferenceAttribute(writer, options, isRef: false, assignedRefId, optionsNs, overrideNs, instanceNs);
        if (discriminator is not null && !suppressDiscriminatorForCycle)
        {
            WritePolymorphicDiscriminator(writer, options, discriminator, rootInfo?.RootName.Namespace ?? string.Empty, ns, optionsNs, overrideNs, instanceNs);
        }
        if (value is null)
        {
            if (type.IsValueType && actualType == type)
                ThrowHelper.ThrowInvalidOperationException($"Null cannot represent '{type}'.");
            writer.WriteAttributeString("xsi", "nil", Xsi, "true");
            if (!omitStartEndElement) writer.WriteEndElement();
            return;
        }
        if (!actualType.IsInstanceOfType(value)) ThrowHelper.ThrowArgumentException($"Value is not assignable to '{type}'.", nameof(value));
        bool layoutContent = false, wroteChild = false;
        if (resolvedConverter is not null)
        {
            bool addedConverterToActive = false;
            if (resolvedConverter is IDataContractReferenceAwareConverter)
            {
                bool convCycle = active is not null && active.Contains(value);
                if (convCycle)
                {
                    if (!options.EffectiveIgnoreReferenceCycles)
                        ThrowHelper.ThrowXmlProcessingException("A reference cycle was detected.");
                    writer.WriteAttributeString("xsi", "nil", Xsi, "true");
                    if (!omitStartEndElement) writer.WriteEndElement();
                    return;
                }
                active ??= new HashSet<object>(ReferenceEqualityComparer.Instance);
                addedConverterToActive = active.Add(value);
            }
            var prevCtx = s_converterWriteContext;
            s_converterWriteContext = new ConverterWriteContext(active, depth, refResolver);
            try
            {
                resolvedConverter.WriteCore(writer, value, options);
            }
            finally
            {
                s_converterWriteContext = prevCtx;
                if (addedConverterToActive) active!.Remove(value);
            }
        }
        else if (isScalar)
        {
            // Stock-aligned empty-content spelling (#392, oracle runs 1-3 in /var/tmp/stx-bcl-emptyelem-oracle01):
            // the stock serializer skips the text write for element members whose value formats to ""
            // (empty string, empty byte[]), leaving the writer to self-close <S />. A whitespace-only or
            // non-empty value still commits an explicit close; [XmlText] members keep committing "" separately.
            WriteScalarElementContent(writer, value, actualType, options);
        }
        else if (value is Stream streamValue && actualType == typeof(Stream))
        {
            WriteStreamElementContent(writer, streamValue, options);
        }
        else
        {
            bool cycle = !actualType.IsValueType && active is not null && active.Contains(value);
            if (cycle && !options.EffectiveIgnoreReferenceCycles) ThrowHelper.ThrowXmlProcessingException("A reference cycle was detected.");
            bool addedToActive = false;
            try
            {
                var shape = options.GetCollection(type);
                if (shape.IsConcurrentQueue && value.GetType() != type)
                    ThrowHelper.ThrowNotSupportedException("ConcurrentQueue snapshot serialization requires an exact runtime type.");
                if (shape.IsConcurrentStack && value.GetType() != type)
                    ThrowHelper.ThrowNotSupportedException("ConcurrentStack snapshot serialization requires an exact runtime type.");
                if (shape.ItemType is null && value.GetType() != actualType && !IsPolymorphicUnionRuntime(actualType, rootInfo, options))
                    Internal.XmlThrowHelper.ThrowPolymorphismNotSupported();
                if (cycle)
                {
                    // Validate admission above, but do not repeat callbacks, getters or enumeration.
                    writer.WriteAttributeString("xsi", "nil", Xsi, "true");
                }
                else if (shape.ItemType is not null)
                {
                    if (!Scalar.IsSupported(shape.ItemType))
                    {
                        active ??= new HashSet<object>(ReferenceEqualityComparer.Instance);
                        addedToActive = active.Add(value);
                    }
                    layoutContent = options.WriteIndented;
                    if (shape.IsDictionary)
                    {
                        bool hasConverters = options.Converters.Count != 0;
                        Type dictKeyType = shape.KeyType ?? typeof(string);
                        var keyPolicy = dictKeyType == typeof(string) ? options.DictionaryKeyPolicy : null;
                        var keys = keyPolicy is null ? null : new HashSet<string>(StringComparer.Ordinal);
                        if (!hasConverters &&
                            !layoutContent &&
                            depth + 2 < options.MaxDepth &&
                            keyPolicy is null &&
                            defaultElementNamespace is null &&
                            refResolver is null &&
                            (shape.ItemType != typeof(byte[]) || (options.XopResolver is null && writer.XopResolver is null)) &&
                            shape.TryWriteRawStringKeyedDictionary is { } rawDictWriter &&
                            writer is Internal.Writer.CoreUtf8XmlWriter rawDictUtf8Writer &&
                            rawDictUtf8Writer.CanWriteRawUnqualifiedChildContent(2) &&
                            rawDictWriter(rawDictUtf8Writer, value, out bool rawWroteChild))
                        {
                            if (rawWroteChild) wroteChild = true;
                        }
                        else if (!hasConverters && writer is Internal.Writer.CoreUtf8XmlWriter feDictWriter &&
                            value.GetType() == typeof(Dictionary<string, int>) && shape.ItemType == typeof(int))
                        {
                            var intDict = (Dictionary<string, int>)value;
                            StackBuffer16<byte> intStorage = default;
                            Span<byte> intBuf = intStorage.AsSpan();
                            foreach (var kvp in intDict)
                            {
                                string attrKey = PrepareDictionaryEntryKey(kvp.Key, depth, options, keyPolicy, keys);
                                if (layoutContent) WriteLayout(writer, depth + 1, options);
                                writer.WriteStartElement("Entry", "");
                                writer.WriteAttributeString("key", attrKey);
                                if (depth + 2 >= options.MaxDepth) ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
                                if (layoutContent) WriteLayout(writer, depth + 2, options);
                                writer.WriteStartElement("Value", "");
                                System.Buffers.Text.Utf8Formatter.TryFormat(kvp.Value, intBuf, out int written);
                                feDictWriter.WriteValidatedAscii(intBuf[..written]);
                                writer.WriteEndElement();
                                if (layoutContent) WriteLayout(writer, depth + 1, options);
                                writer.WriteEndElement();
                                wroteChild = true;
                            }
                        }
                        else if (!hasConverters && value.GetType() == typeof(Dictionary<string, string>) && shape.ItemType == typeof(string))
                        {
                            var strDict = (Dictionary<string, string?>)value;
                            foreach (var kvp in strDict)
                            {
                                string attrKey = PrepareDictionaryEntryKey(kvp.Key, depth, options, keyPolicy, keys);
                                if (layoutContent) WriteLayout(writer, depth + 1, options);
                                writer.WriteStartElement("Entry", "");
                                writer.WriteAttributeString("key", attrKey);
                                if (depth + 2 >= options.MaxDepth) ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
                                if (layoutContent) WriteLayout(writer, depth + 2, options);
                                writer.WriteStartElement("Value", "");
                                if (kvp.Value is null) writer.WriteAttributeString("xsi", "nil", Xsi, "true");
                                else if (kvp.Value.Length > 0) writer.WriteString(kvp.Value);
                                writer.WriteEndElement();
                                if (layoutContent) WriteLayout(writer, depth + 1, options);
                                writer.WriteEndElement();
                                wroteChild = true;
                            }
                        }
                        else if (value is IDictionary dictionary)
                        {
                            foreach (DictionaryEntry item in dictionary)
                            {
                                WriteDictionaryEntry(writer, item.Key, dictKeyType, item.Value, shape.ItemType!, options, active, depth, rootInfo, layoutContent, keyPolicy, keys, defaultElementNamespace, refResolver);
                                wroteChild = true;
                            }
                        }
                        else
                        {
                            foreach (var item in shape.DictionaryEntries!(value))
                            {
                                WriteDictionaryEntry(writer, item.Key, dictKeyType, item.Value, shape.ItemType!, options, active, depth, rootInfo, layoutContent, keyPolicy, keys, defaultElementNamespace, refResolver);
                                wroteChild = true;
                            }
                        }
                    }
                    else
                    {
                        if (shape.IsAsyncEnumerable)
                            ThrowHelper.ThrowNotSupportedException("Synchronous serialization does not support IAsyncEnumerable<T>. Use SerializeAsync or SerializeAsyncEnumerable.");
                        if (collectionItemRules is null)
                        {
                            string itemElementName = collectionItemName ?? "Item";
                            string itemElementNamespace = collectionItemNamespace ?? "";
                            if (collectionItemName is null &&
                                options.TypeInfoResolver is IDataContractMetadataProvider dcProvider &&
                                dcProvider.TryGetCollectionItemInfo(type, shape.ItemType, out string dcItemName, out string dcItemNs))
                            {
                                itemElementName = dcItemName;
                                itemElementNamespace = dcItemNs;
                            }
                            if (TryWriteScalarCollectionFast(writer, itemElementName, itemElementNamespace, value, shape.ItemType, options, depth + 1, layoutContent, refResolver is not null))
                            {
                                wroteChild = true;
                            }
                            else if (!shape.ItemType.IsValueType && value is IList fastList && IsExactArrayOrList(fastList))
                            {
                                int count = fastList.Count;
                                for (int i = 0; i < count; i++)
                                {
                                    WriteElementCore(writer, itemElementName, itemElementNamespace, fastList[i], shape.ItemType, options, active, depth + 1, rootInfo, layoutContent, defaultElementNamespace: defaultElementNamespace, refResolver: refResolver);
                                    wroteChild = true;
                                }
                            }
                            else
                            {
                                foreach (var item in (IEnumerable)value)
                                {
                                    WriteElementCore(writer, itemElementName, itemElementNamespace, item, shape.ItemType, options, active, depth + 1, rootInfo, layoutContent, defaultElementNamespace: defaultElementNamespace, refResolver: refResolver);
                                    wroteChild = true;
                                }
                            }
                        }
                        else
                        {
                            int nextLevel = collectionNestingLevel + 1;
                            if (!shape.ItemType.IsValueType && value is IList fastList && IsExactArrayOrList(fastList))
                            {
                                int count = fastList.Count;
                                for (int i = 0; i < count; i++)
                                {
                                    object? item = fastList[i];
                                    ResolveCollectionItemForWrite(item, shape.ItemType, collectionItemName, collectionItemNamespace,
                                        collectionItemRules, collectionNestingLevel, options, out string elemName, out string elemNs, out Type elemType, out bool skipNull);
                                    if (skipNull) continue;
                                    WriteElementCore(writer, elemName, elemNs, item, elemType, options, active, depth + 1, rootInfo, layoutContent,
                                        defaultElementNamespace: defaultElementNamespace, collectionItemRules: collectionItemRules, collectionNestingLevel: nextLevel, refResolver: refResolver);
                                    wroteChild = true;
                                }
                            }
                            else
                            {
                                foreach (var item in (IEnumerable)value)
                                {
                                    ResolveCollectionItemForWrite(item, shape.ItemType, collectionItemName, collectionItemNamespace,
                                        collectionItemRules, collectionNestingLevel, options, out string elemName, out string elemNs, out Type elemType, out bool skipNull);
                                    if (skipNull) continue;
                                    WriteElementCore(writer, elemName, elemNs, item, elemType, options, active, depth + 1, rootInfo, layoutContent,
                                        defaultElementNamespace: defaultElementNamespace, collectionItemRules: collectionItemRules, collectionNestingLevel: nextLevel, refResolver: refResolver);
                                    wroteChild = true;
                                }
                            }
                        }
                    }
                }
                else
                {
                    var info = ResolveTypeInfo(actualType, options, rootInfo);
                    if (info.IsUnion)
                    {
                        if (!info.Type.IsValueType)
                        {
                            active ??= new HashSet<object>(ReferenceEqualityComparer.Instance);
                            addedToActive = active.Add(value);
                        }
                        WriteUnionContent(writer, value, info, options, active, depth, ref layoutContent, ref wroteChild, defaultElementNamespace, refResolver);
                    }
                    else
                    {
                    if (!info.Type.IsValueType && (info.HasNonScalarElement || info.HasMixedContent))
                    {
                        active ??= new HashSet<object>(ReferenceEqualityComparer.Instance);
                        addedToActive = active.Add(value);
                    }
                    if (participatingRoot) rootInfo = null;
                    WriteObjectBody(writer, value, info, options, active, depth, rootInfo, options.Converters.Count != 0, ref layoutContent, ref wroteChild, defaultElementNamespace, optionsNs, overrideNs, instanceNs, refResolver);
                    }
                }
            }
            finally { if (addedToActive) active!.Remove(value); }
        }
        if (layoutContent && wroteChild && !omitStartEndElement) WriteLayout(writer, depth, options);
        if (!omitStartEndElement) writer.WriteEndElement();
    }

    private static void WriteObjectBody(
        CoreXmlWriter writer,
        object value,
        XmlTypeInfo info,
        XmlSerializerOptions options,
        HashSet<object>? active,
        int depth,
        XmlTypeInfo? rootInfo,
        bool hasConverters,
        ref bool layoutContent,
        ref bool wroteChild,
        string? defaultElementNamespace = null,
        XmlSerializerNamespaces? optionsNs = null,
        XmlSerializerNamespaces? overrideNs = null,
        List<KeyValuePair<string, string>>? instanceNs = null,
        XmlReferenceResolver? refResolver = null)
    {
        layoutContent = options.WriteIndented && info.TextIndex < 0 && !info.HasMixedContent;
        info.OnSerializing?.Invoke(value);
        // Attributes must precede content regardless of CLR declaration order.
        var properties = info.PropertyArray;
        int syntheticQNamePrefixIndex = 0;
        if (info.HasAttributes && info.Wildcards is { HasAttributes: true })
            PredeclareWildcardAttributeNamespaces(writer, value, info, options);
        if (info.HasAttributes)
        {
            for (int i = 0; i < properties.Length; i++)
            {
                var p = properties[i];
                if (p.Kind != XmlMemberKind.Attribute) continue;
                if (p.ShouldSerialize is null && !p.HasDefaultValue &&
                    p.GetOrCreateTypedScalarSlot() is { } attrSlot &&
                    attrSlot.TryWriteAttribute(writer, value, p, options))
                    continue;
                var member = p.Get(value);
                if (!ShouldWriteMember(p, value, member, options)) continue;
                if (member is null)
                {
                    if (p.IsRequired) ThrowHelper.ThrowXmlProcessingException($"Required attribute '{p.Name}' is null.");
                    continue;
                }
                if (Scalar.IsQualifiedName(p.ActualType))
                {
                    WriteQualifiedNameAttribute(writer, null, p.Name, p.NamespaceUri, member, p.PropertyType, options,
                        ref syntheticQNamePrefixIndex, optionsNs, overrideNs, instanceNs);
                }
                else
                {
                    writer.WriteAttributeString(p.Name, p.NamespaceUri,
                        NormalizeAttributeText(p.Name, p.NamespaceUri, Scalar.FormatDeclared(member, p.PropertyType)));
                }
            }
        }
        info.ExtensionData?.WriteAttributes(writer, value, info);
        if (info.Wildcards is not null) WriteWildcardAttributes(writer, value, info, options);
        bool hasDcDto = false;
        bool hasDcEnum = false;
        bool canUseScalarSlots = !hasConverters || Internal.ReflectionFastCommon.AreConvertersFastPathCompatible(options, out hasDcDto, out hasDcEnum);
        bool allowDateTimeOffsetSlot = !hasConverters || !hasDcDto;
        bool allowEnumSlot = !hasConverters || !hasDcEnum;
        for (int i = 0; i < properties.Length; i++)
        {
            var p = properties[i];
            if (p.Kind == XmlMemberKind.Attribute) continue;
            if (p.Kind == XmlMemberKind.Element &&
                canUseScalarSlots &&
                p.Converter is null &&
                p.ChoiceInfo is null &&
                !p.IsUnwrappedCollection &&
                p.ShouldSerialize is null &&
                !p.HasDefaultValue &&
                (allowDateTimeOffsetSlot || p.ActualType != typeof(DateTimeOffset)) &&
                (allowEnumSlot || !p.ActualType.IsEnum) &&
                p.GetOrCreateTypedScalarSlot() is { } elemSlot)
            {
                string memberNs = p.NamespaceUri.Length == 0 && defaultElementNamespace is not null ? defaultElementNamespace : p.NamespaceUri;
                if (elemSlot.TryWriteElement(writer, value, p, memberNs, options, depth, layoutContent, out bool elemWroteChild))
                {
                    if (elemWroteChild) wroteChild = true;
                    continue;
                }
            }
            var member = p.Get(value);
            if (!ShouldWriteMember(p, value, member, options)) continue;
            if (p.Kind == XmlMemberKind.Text)
            {
                if (member is not null)
                {
                    if (p.ActualType == typeof(Stream))
                    {
                        if (member is Stream textStream)
                            WriteStreamElementContent(writer, textStream, options);
                        else
                            ThrowHelper.ThrowValueNotAssignable(p.PropertyType);
                    }
                    else if (p.ActualType == typeof(byte[]) || p.ActualType == typeof(Memory<byte>) || p.ActualType == typeof(ReadOnlyMemory<byte>))
                    {
                        if (!p.ActualType.IsInstanceOfType(member)) ThrowHelper.ThrowValueNotAssignable(p.PropertyType);
                        if (member is byte[] textBytes)
                        {
                            if (!TryWriteXopBinary(writer, textBytes, options))
                            {
                                if (textBytes.Length > 0) writer.WriteBase64(textBytes, 0, textBytes.Length);
                                else writer.WriteString(string.Empty);
                            }
                        }
                        else if (member is ReadOnlyMemory<byte> textRom)
                        {
                            if (textRom.IsEmpty)
                            {
                                if (p.IsNullableValueType)
                                    ThrowHelper.ThrowXmlProcessingException($"Empty nullable text '{p.Name}' would read as null; use an element member.");
                                writer.WriteString(string.Empty);
                            }
                            else if (!TryWriteXopBinary(writer, textRom, options))
                            {
                                WriteBase64Memory(writer, textRom);
                            }
                        }
                        else if (member is Memory<byte> textMem)
                        {
                            if (textMem.IsEmpty)
                            {
                                if (p.IsNullableValueType)
                                    ThrowHelper.ThrowXmlProcessingException($"Empty nullable text '{p.Name}' would read as null; use an element member.");
                                writer.WriteString(string.Empty);
                            }
                            else if (!TryWriteXopBinary(writer, textMem, options))
                            {
                                WriteBase64Memory(writer, textMem);
                            }
                        }
                    }
                    else if (Scalar.IsQualifiedName(p.ActualType))
                    {
                        WriteQualifiedNameText(writer, member, p.PropertyType, options,
                            ref syntheticQNamePrefixIndex, optionsNs, overrideNs, instanceNs);
                    }
                    else
                    {
                        string text = Scalar.FormatDeclared(member, p.PropertyType);
                        if (text.Length == 0 && p.IsNullableValueType)
                            ThrowHelper.ThrowXmlProcessingException($"Empty nullable text '{p.Name}' would read as null; use an element member.");
                        writer.WriteString(text);
                    }
                }
                else if (p.IsRequired || !p.IsNullableValueType)
                    ThrowHelper.ThrowXmlProcessingException($"Null text '{p.Name}' has no unambiguous XML representation; use an element member.");
            }
            else if (p.ChoiceInfo is { } choice)
            {
                if (choice.IsCollection)
                {
                    var unwrappedShape = options.GetCollection(p.PropertyType);
                    if (unwrappedShape.ItemType is null || unwrappedShape.IsDictionary)
                        ThrowHelper.ThrowNotSupportedException($"Choice collection member '{p.Name}' requires a non-dictionary collection type.");
                    if (unwrappedShape.IsAsyncEnumerable)
                        ThrowHelper.ThrowNotSupportedException("Synchronous serialization does not support IAsyncEnumerable<T>.");
                    if (member is null)
                    {
                        if (p.IsRequired) ThrowHelper.ThrowXmlProcessingException($"Required member '{p.Name}' is null.");
                        continue;
                    }
                    if (!p.PropertyType.IsInstanceOfType(member))
                        ThrowHelper.ThrowValueNotAssignable(p.PropertyType);
                    bool addedMember = false;
                    if (active is not null && active.Contains(member))
                    {
                        if (options.EffectiveIgnoreReferenceCycles) continue;
                        ThrowHelper.ThrowXmlProcessingException("A reference cycle was detected.");
                    }
                    active ??= new HashSet<object>(ReferenceEqualityComparer.Instance);
                    addedMember = active.Add(member);
                    try
                    {
                        List<object>? idValues = choice.Identifier is { } idInfo ? XmlChoiceInfo.ReadIdentifierValues(idInfo.Get(value)) : null;
                        int idx = 0;
                        foreach (var item in (IEnumerable)member)
                        {
                            object? idVal = null;
                            if (idValues is not null)
                            {
                                if (idx >= idValues.Count)
                                    ThrowHelper.ThrowInvalidOperationException($"Choice identifier collection for '{p.Name}' has fewer elements than the choice collection.");
                                idVal = idValues[idx];
                            }
                            XmlChoiceBranch branch = choice.ResolveWriteBranch(item, idVal, options);
                            string branchNs = branch.NamespaceUri.Length == 0 && defaultElementNamespace is not null ? defaultElementNamespace : branch.NamespaceUri;
                            WriteElementCore(writer, branch.Name, branchNs, item, branch.Type, options, active, depth + 1, rootInfo, layoutContent, defaultElementNamespace: defaultElementNamespace, refResolver: refResolver);
                            wroteChild = true;
                            idx++;
                        }
                        if (idValues is not null && idx != idValues.Count)
                            ThrowHelper.ThrowInvalidOperationException($"Choice identifier collection for '{p.Name}' has more elements than the choice collection.");
                    }
                    finally { if (addedMember) active!.Remove(member); }
                }
                else
                {
                    if (member is null)
                    {
                        if (p.IsRequired) ThrowHelper.ThrowXmlProcessingException($"Required member '{p.Name}' is null.");
                        continue;
                    }
                    object? idVal = choice.Identifier?.Get(value);
                    XmlChoiceBranch branch = choice.ResolveWriteBranch(member, idVal, options);
                    string branchNs = branch.NamespaceUri.Length == 0 && defaultElementNamespace is not null ? defaultElementNamespace : branch.NamespaceUri;
                    WriteElementCore(writer, branch.Name, branchNs, member, branch.Type, options, active, depth + 1, rootInfo, layoutContent, defaultElementNamespace: defaultElementNamespace, refResolver: refResolver);
                    wroteChild = true;
                }
            }
            else if (p.IsScalar && !hasConverters && p.Converter is null && (!p.ActualType.IsEnum || options.FindConverter(p.PropertyType, rootInfo) is null) && member is not null)
            {
                if (depth + 1 >= options.MaxDepth) ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
                VerifySelectedEditionName(p.Name, options);
                if (!p.ActualType.IsInstanceOfType(member)) ThrowHelper.ThrowValueNotAssignable(p.PropertyType);
                if (layoutContent) WriteLayout(writer, depth + 1, options);
                string memberNs = p.NamespaceUri.Length == 0 && defaultElementNamespace is not null ? defaultElementNamespace : p.NamespaceUri;
                writer.WriteStartElement(p.Name, memberNs);
                WriteScalarElementContent(writer, member, p.ActualType, options);
                writer.WriteEndElement();
                wroteChild = true;
            }
            else if (p.IsUnwrappedCollection)
            {
                var unwrappedShape = options.GetCollection(p.PropertyType);
                if (unwrappedShape.ItemType is null || unwrappedShape.IsDictionary)
                    ThrowHelper.ThrowNotSupportedException($"Unwrapped collection member '{p.Name}' requires a non-dictionary collection type.");
                if (unwrappedShape.IsAsyncEnumerable)
                    ThrowHelper.ThrowNotSupportedException("Synchronous serialization does not support IAsyncEnumerable<T>. Use SerializeAsync or SerializeAsyncEnumerable.");
                if (member is null)
                {
                    if (p.IsRequired) ThrowHelper.ThrowXmlProcessingException($"Required member '{p.Name}' is null.");
                    continue;
                }
                if (!p.PropertyType.IsInstanceOfType(member))
                {
                    ThrowHelper.ThrowValueNotAssignable(p.PropertyType);
                }
                bool trackActive = !Scalar.IsSupported(unwrappedShape.ItemType);
                bool addedMember = false;
                if (trackActive)
                {
                    if (active is not null && active.Contains(member))
                    {
                        if (options.EffectiveIgnoreReferenceCycles) continue;
                        ThrowHelper.ThrowXmlProcessingException("A reference cycle was detected.");
                    }
                    active ??= new HashSet<object>(ReferenceEqualityComparer.Instance);
                    addedMember = active.Add(member);
                }
                try
                {
                    string memberNs = p.NamespaceUri.Length == 0 && defaultElementNamespace is not null ? defaultElementNamespace : p.NamespaceUri;
                    if (TryWriteScalarCollectionFast(writer, p.Name, memberNs, member, unwrappedShape.ItemType, options, depth + 1, layoutContent, refResolver is not null))
                    {
                        wroteChild = true;
                    }
                    else if (!unwrappedShape.ItemType.IsValueType && member is IList unwrappedFastList && IsExactArrayOrList(unwrappedFastList))
                    {
                        int count = unwrappedFastList.Count;
                        for (int u = 0; u < count; u++)
                        {
                            WriteElementCore(writer, p.Name, memberNs, unwrappedFastList[u], unwrappedShape.ItemType, options, active, depth + 1, rootInfo, layoutContent, defaultElementNamespace: defaultElementNamespace, refResolver: refResolver);
                            wroteChild = true;
                        }
                    }
                    else
                    {
                        foreach (var item in (IEnumerable)member)
                        {
                            WriteElementCore(writer, p.Name, memberNs, item, unwrappedShape.ItemType, options, active, depth + 1, rootInfo, layoutContent, defaultElementNamespace: defaultElementNamespace, refResolver: refResolver);
                            wroteChild = true;
                        }
                    }
                }
                finally { if (addedMember) active!.Remove(member); }
            }
            else
            {
                if (member is null && !p.IsRequired && (!p.IsCollectionNullable || (p.IgnoreCondition is null && options.IgnoreNullValues))) continue;
                string memberNs = p.NamespaceUri.Length == 0 && defaultElementNamespace is not null ? defaultElementNamespace : p.NamespaceUri;
                string? itemName = p.CollectionItemName ?? (options.UseCollectionPropertyNameAsItemName ? p.Name : null);
                string? itemNs = p.CollectionItemNamespace ?? (options.UseCollectionPropertyNameAsItemName ? memberNs : null);
                WriteElementCore(writer, p.Name, memberNs, member, p.PropertyType, options, active, depth + 1, rootInfo, layoutContent,
                    collectionItemName: itemName, collectionItemNamespace: itemNs, memberConverter: p.Converter, defaultElementNamespace: defaultElementNamespace,
                    collectionItemRules: p.CollectionItemRules, collectionNestingLevel: 0, refResolver: refResolver);
                wroteChild = true;
            }
        }
        if (info.MixedContent is { } mixedContent)
            WriteMixedContent(writer, value, mixedContent, info, options, active, depth, rootInfo, defaultElementNamespace, refResolver);
        if (info.ExtensionData is { } extensionData && extensionData.WriteElements(writer, value, info, options, depth + 1, layoutContent))
            wroteChild = true;
        if (info.Wildcards is { HasElements: true } wildcards)
        {
            XmlWildcardElementBucket[] buckets = wildcards.ElementBuckets;
            for (int b = 0; b < buckets.Length; b++)
            {
                XmlWildcardElementBucket bucket = buckets[b];
                if (bucket.Get(value) is not { Count: > 0 } wildcardElements) continue;
                for (int e = 0; e < wildcardElements.Count; e++)
                {
                    var wildcard = StartWildcardElement(writer, wildcardElements[e], bucket, info, options, depth + 1, layoutContent);
                    wildcard.WriteContent(writer);
                    writer.WriteEndElement();
                    wroteChild = true;
                }
            }
        }
        info.OnSerialized?.Invoke(value);
    }

    private static void WritePolymorphicDiscriminator(
        CoreXmlWriter writer,
        XmlSerializerOptions options,
        string discriminator,
        string derivedNamespace,
        string elementNamespace,
        XmlSerializerNamespaces? optionsNs = null,
        XmlSerializerNamespaces? overrideNs = null,
        List<KeyValuePair<string, string>>? instanceNs = null)
    {
        if (!options.UseXsiTypeDiscriminator)
        {
            WriteDiscriminator(writer, options, discriminator);
            return;
        }

        if (derivedNamespace.Length > 0)
        {
            string? prefix = writer.LookupPrefix(derivedNamespace);
            if (prefix is not null)
            {
                if (prefix.Length == 0)
                    WriteDiscriminator(writer, options, discriminator);
                else
                    writer.WriteAttributeString("xsi", "type", Xsi, string.Concat(prefix, ":", discriminator));
                return;
            }

            if (!string.Equals(derivedNamespace, elementNamespace, StringComparison.Ordinal))
            {
                string allocated = AllocateDiscriminatorPrefix(optionsNs, overrideNs, instanceNs);
                writer.WriteAttributeString("xmlns", allocated, Xmlns, derivedNamespace);
                writer.WriteAttributeString("xsi", "type", Xsi, string.Concat(allocated, ":", discriminator));
                return;
            }
        }

        WriteDiscriminator(writer, options, discriminator);
    }

    private static string AllocateDiscriminatorPrefix(
        XmlSerializerNamespaces? optionsNs,
        XmlSerializerNamespaces? overrideNs,
        List<KeyValuePair<string, string>>? instanceNs)
    {
        for (int i = 1; ; i++)
        {
            string candidate = i == 1 ? "d2p1" : string.Create(CultureInfo.InvariantCulture, $"d2p{i}");
            if (!IsPrefixHoisted(candidate, optionsNs, overrideNs, instanceNs))
                return candidate;
        }
    }

    private static bool IsPrefixHoisted(
        string prefix,
        XmlSerializerNamespaces? optionsNs,
        XmlSerializerNamespaces? overrideNs,
        List<KeyValuePair<string, string>>? instanceNs)
    {
        if (optionsNs is not null && optionsNs.TryGetNamespace(prefix, out _)) return true;
        if (overrideNs is not null && overrideNs.TryGetNamespace(prefix, out _)) return true;
        if (instanceNs is not null)
        {
            for (int i = 0; i < instanceNs.Count; i++)
            {
                if (string.Equals(instanceNs[i].Key, prefix, StringComparison.Ordinal))
                    return true;
            }
        }
        return false;
    }

    private static void WriteScalarElementContent(CoreXmlWriter writer, object value, Type actualType, XmlSerializerOptions options)
    {
        if (value is string s)
        {
            if (s.Length > 0) writer.WriteString(s);
            return;
        }
        if (Scalar.IsQualifiedName(actualType))
        {
            WriteQualifiedNameElementContent(writer, value, actualType, options);
            return;
        }
        if (value is byte[] bytes)
        {
            if (!TryWriteXopBinary(writer, bytes, options) && bytes.Length > 0)
                writer.WriteBase64(bytes, 0, bytes.Length);
            return;
        }
        if (value is ReadOnlyMemory<byte> rom)
        {
            if (!TryWriteXopBinary(writer, rom, options))
                WriteBase64Memory(writer, rom);
            return;
        }
        if (value is Memory<byte> mem)
        {
            if (!TryWriteXopBinary(writer, mem, options))
                WriteBase64Memory(writer, mem);
            return;
        }
        if (value is ArraySegment<byte> seg)
        {
            if (seg.Count > 0)
                writer.WriteBase64(seg.Array!, seg.Offset, seg.Count);
            return;
        }
        if (writer is Internal.Writer.CoreUtf8XmlWriter feWriter)
        {
            StackBuffer64<byte> bufStorage = default;
            Span<byte> buf = bufStorage.AsSpan();
            if (Scalar.TryFormatAsciiUtf8(value, actualType, buf, out int written))
            {
                if (written > 0) feWriter.WriteValidatedAscii(buf[..written]);
                return;
            }
        }
        string scalarText = Scalar.Format(value, actualType);
        if (scalarText.Length > 0) writer.WriteString(scalarText);
    }

    private static bool IsExactArrayOrList(object value)
    {
        Type t = value.GetType();
        return t.IsArray || (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(List<>));
    }

    private static bool TryWriteScalarCollectionFast(
        CoreXmlWriter writer,
        string itemName,
        string itemNs,
        object collection,
        Type itemType,
        XmlSerializerOptions options,
        int itemDepth,
        bool layoutContent,
        bool hasRefResolver)
    {
        if (options.FrozenNamespaces is not null || options.FindConverter(itemType) is not null)
            return false;

        string ns = itemNs;
        Type collectionType = collection.GetType();
        if (collectionType == typeof(int[]))
        {
            ReadOnlySpan<int> span = ((int[])collection).AsSpan();
            if (span.IsEmpty) return false;
            VerifySelectedEditionName(itemName, options);
            WriteSpanInt32(writer, itemName, ns, span, options, itemDepth, layoutContent);
            return true;
        }
        if (collectionType == typeof(List<int>))
        {
            ReadOnlySpan<int> span = CollectionsMarshal.AsSpan((List<int>)collection);
            if (span.IsEmpty) return false;
            VerifySelectedEditionName(itemName, options);
            WriteSpanInt32(writer, itemName, ns, span, options, itemDepth, layoutContent);
            return true;
        }
        if (collectionType == typeof(long[]))
        {
            ReadOnlySpan<long> span = ((long[])collection).AsSpan();
            if (span.IsEmpty) return false;
            VerifySelectedEditionName(itemName, options);
            WriteSpanInt64(writer, itemName, ns, span, options, itemDepth, layoutContent);
            return true;
        }
        if (collectionType == typeof(List<long>))
        {
            ReadOnlySpan<long> span = CollectionsMarshal.AsSpan((List<long>)collection);
            if (span.IsEmpty) return false;
            VerifySelectedEditionName(itemName, options);
            WriteSpanInt64(writer, itemName, ns, span, options, itemDepth, layoutContent);
            return true;
        }
        if (collectionType == typeof(bool[]))
        {
            ReadOnlySpan<bool> span = ((bool[])collection).AsSpan();
            if (span.IsEmpty) return false;
            VerifySelectedEditionName(itemName, options);
            WriteSpanBool(writer, itemName, ns, span, options, itemDepth, layoutContent);
            return true;
        }
        if (collectionType == typeof(List<bool>))
        {
            ReadOnlySpan<bool> span = CollectionsMarshal.AsSpan((List<bool>)collection);
            if (span.IsEmpty) return false;
            VerifySelectedEditionName(itemName, options);
            WriteSpanBool(writer, itemName, ns, span, options, itemDepth, layoutContent);
            return true;
        }
        if (collectionType == typeof(double[]))
        {
            ReadOnlySpan<double> span = ((double[])collection).AsSpan();
            if (span.IsEmpty) return false;
            VerifySelectedEditionName(itemName, options);
            WriteSpanDouble(writer, itemName, ns, span, options, itemDepth, layoutContent);
            return true;
        }
        if (collectionType == typeof(List<double>))
        {
            ReadOnlySpan<double> span = CollectionsMarshal.AsSpan((List<double>)collection);
            if (span.IsEmpty) return false;
            VerifySelectedEditionName(itemName, options);
            WriteSpanDouble(writer, itemName, ns, span, options, itemDepth, layoutContent);
            return true;
        }
        if (collectionType == typeof(string[]) && !hasRefResolver)
        {
            ReadOnlySpan<string?> span = ((string?[])collection).AsSpan();
            if (span.IsEmpty) return false;
            VerifySelectedEditionName(itemName, options);
            WriteSpanString(writer, itemName, ns, span, options, itemDepth, layoutContent);
            return true;
        }
        if (collectionType == typeof(List<string>) && !hasRefResolver)
        {
            ReadOnlySpan<string?> span = CollectionsMarshal.AsSpan((List<string?>)collection);
            if (span.IsEmpty) return false;
            VerifySelectedEditionName(itemName, options);
            WriteSpanString(writer, itemName, ns, span, options, itemDepth, layoutContent);
            return true;
        }
        return false;
    }

    private static void WriteSpanInt32(CoreXmlWriter writer, string name, string ns, ReadOnlySpan<int> span, XmlSerializerOptions options, int itemDepth, bool layoutContent)
    {
        if (span.IsEmpty) return;
        if (itemDepth >= options.MaxDepth) ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
        var feWriter = writer as Internal.Writer.CoreUtf8XmlWriter;
        StackBuffer16<byte> bufStorage = default;
        Span<byte> buf = bufStorage.AsSpan();
        for (int i = 0; i < span.Length; i++)
        {
            if (layoutContent) WriteLayout(writer, itemDepth, options);
            writer.WriteStartElement(name, ns);
            if (feWriter is not null && System.Buffers.Text.Utf8Formatter.TryFormat(span[i], buf, out int written))
                feWriter.WriteValidatedAscii(buf[..written]);
            else
                writer.WriteValue(span[i]);
            writer.WriteEndElement();
        }
    }

    private static void WriteSpanInt64(CoreXmlWriter writer, string name, string ns, ReadOnlySpan<long> span, XmlSerializerOptions options, int itemDepth, bool layoutContent)
    {
        if (span.IsEmpty) return;
        if (itemDepth >= options.MaxDepth) ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
        var feWriter = writer as Internal.Writer.CoreUtf8XmlWriter;
        StackBuffer32<byte> bufStorage = default;
        Span<byte> buf = bufStorage.AsSpan(24);
        for (int i = 0; i < span.Length; i++)
        {
            if (layoutContent) WriteLayout(writer, itemDepth, options);
            writer.WriteStartElement(name, ns);
            if (feWriter is not null && System.Buffers.Text.Utf8Formatter.TryFormat(span[i], buf, out int written))
                feWriter.WriteValidatedAscii(buf[..written]);
            else
                writer.WriteValue(span[i]);
            writer.WriteEndElement();
        }
    }

    private static void WriteSpanBool(CoreXmlWriter writer, string name, string ns, ReadOnlySpan<bool> span, XmlSerializerOptions options, int itemDepth, bool layoutContent)
    {
        if (span.IsEmpty) return;
        if (itemDepth >= options.MaxDepth) ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
        var feWriter = writer as Internal.Writer.CoreUtf8XmlWriter;
        for (int i = 0; i < span.Length; i++)
        {
            if (layoutContent) WriteLayout(writer, itemDepth, options);
            writer.WriteStartElement(name, ns);
            if (feWriter is not null)
                feWriter.WriteValidatedAscii(span[i] ? "true"u8 : "false"u8);
            else
                writer.WriteValue(span[i]);
            writer.WriteEndElement();
        }
    }

    private static void WriteSpanDouble(CoreXmlWriter writer, string name, string ns, ReadOnlySpan<double> span, XmlSerializerOptions options, int itemDepth, bool layoutContent)
    {
        if (span.IsEmpty) return;
        if (itemDepth >= options.MaxDepth) ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
        var feWriter = writer as Internal.Writer.CoreUtf8XmlWriter;
        StackBuffer64<byte> bufStorage = default;
        Span<byte> buf = bufStorage.AsSpan(40);
        for (int i = 0; i < span.Length; i++)
        {
            if (layoutContent) WriteLayout(writer, itemDepth, options);
            writer.WriteStartElement(name, ns);
            double d = span[i];
            if (feWriter is not null)
            {
                if (double.IsNegativeInfinity(d)) feWriter.WriteValidatedAscii("-INF"u8);
                else if (double.IsPositiveInfinity(d)) feWriter.WriteValidatedAscii("INF"u8);
                else if (d == 0 && double.IsNegative(d)) feWriter.WriteValidatedAscii("-0"u8);
                else if (d.TryFormat(buf, out int written, "R", NumberFormatInfo.InvariantInfo))
                    feWriter.WriteValidatedAscii(buf[..written]);
                else
                    writer.WriteString(Scalar.Format(d, typeof(double)));
            }
            else
            {
                writer.WriteString(Scalar.Format(d, typeof(double)));
            }
            writer.WriteEndElement();
        }
    }

    private static void WriteSpanString(CoreXmlWriter writer, string name, string ns, ReadOnlySpan<string?> span, XmlSerializerOptions options, int itemDepth, bool layoutContent)
    {
        if (span.IsEmpty) return;
        if (itemDepth >= options.MaxDepth) ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
        for (int i = 0; i < span.Length; i++)
        {
            if (layoutContent) WriteLayout(writer, itemDepth, options);
            writer.WriteStartElement(name, ns);
            string? s = span[i];
            if (s is null) writer.WriteAttributeString("xsi", "nil", Xsi, "true");
            else if (s.Length > 0) writer.WriteString(s);
            writer.WriteEndElement();
        }
    }

    internal static void WriteBase64Memory(CoreXmlWriter writer, ReadOnlyMemory<byte> memory)
    {
        if (memory.IsEmpty) return;
        if (MemoryMarshal.TryGetArray(memory, out ArraySegment<byte> seg) && seg.Array is not null)
        {
            writer.WriteBase64(seg.Array, seg.Offset, seg.Count);
            return;
        }
        const int ChunkSize = 12288; // Multiple of 3 for padding-free chunked Base64 encoding.
        byte[] chunk = ArrayPool<byte>.Shared.Rent(Math.Min(memory.Length, ChunkSize));
        try
        {
            ReadOnlySpan<byte> remaining = memory.Span;
            while (!remaining.IsEmpty)
            {
                int take = Math.Min(remaining.Length, ChunkSize);
                remaining[..take].CopyTo(chunk);
                writer.WriteBase64(chunk, 0, take);
                remaining = remaining[take..];
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunk, clearArray: true);
        }
        GC.KeepAlive(memory);
    }

    private static string PrepareDictionaryEntryKey(string rawKey, int depth, XmlSerializerOptions options,
        XmlNamingPolicy? keyPolicy, HashSet<string>? keys)
    {
        if (depth + 1 >= options.MaxDepth) ThrowHelper.ThrowXmlProcessingException("XML depth limit exceeded.");
        if (keyPolicy is null) return rawKey;
        ArgumentNullException.ThrowIfNull(rawKey);
        string converted = keyPolicy.ConvertName(rawKey) ?? throw new InvalidOperationException("The dictionary key naming policy returned null.");
        if (!keys!.Add(converted)) ThrowHelper.ThrowXmlProcessingException($"Dictionary key naming policy produced duplicate key '{converted}'.");
        return converted;
    }

    private static void WriteDictionaryEntry(CoreXmlWriter writer, object rawKey, Type keyType, object? entryValue, Type valueType,
        XmlSerializerOptions options, HashSet<object>? active, int depth, XmlTypeInfo? rootInfo, bool layoutContent,
        XmlNamingPolicy? keyPolicy, HashSet<string>? keys, string? defaultElementNamespace = null, XmlReferenceResolver? refResolver = null)
    {
        if (depth + 1 >= options.MaxDepth) ThrowHelper.ThrowXmlProcessingException("XML depth limit exceeded.");
        if (keyType == typeof(string) && keyPolicy is null)
        {
            if (layoutContent) WriteLayout(writer, depth + 1, options);
            writer.WriteStartElement("Entry", "");
            writer.WriteAttributeString("key", (string)rawKey);
        }
        else if (Scalar.IsQualifiedName(keyType))
        {
            if (layoutContent) WriteLayout(writer, depth + 1, options);
            writer.WriteStartElement("Entry", "");
            int keyPrefixIndex = 0;
            WriteQualifiedNameAttribute(writer, null, "key", null, rawKey, keyType, options, ref keyPrefixIndex, options.FrozenNamespaces);
        }
        else
        {
            string attrKey;
            if (keyType == typeof(string))
            {
                string? key = (string)rawKey;
#pragma warning disable MA0015 // Dictionary key contract pins ParamName == "key".
                ArgumentNullException.ThrowIfNull(key);
#pragma warning restore MA0015
                key = keyPolicy!.ConvertName(key) ?? throw new InvalidOperationException("The dictionary key naming policy returned null.");
                if (!keys!.Add(key)) ThrowHelper.ThrowXmlProcessingException($"Dictionary key naming policy produced duplicate key '{key}'.");
                attrKey = key;
            }
            else
            {
                attrKey = Scalar.Format(rawKey, keyType);
            }
            if (layoutContent) WriteLayout(writer, depth + 1, options);
            writer.WriteStartElement("Entry", "");
            writer.WriteAttributeString("key", attrKey);
        }
        WriteElementCore(writer, "Value", "", entryValue, valueType, options, active, depth + 2, rootInfo, layoutContent, defaultElementNamespace: defaultElementNamespace, refResolver: refResolver);
        if (layoutContent) WriteLayout(writer, depth + 1, options);
        writer.WriteEndElement();
    }

    private static void WriteMixedContent(
        CoreXmlWriter writer,
        object owner,
        XmlMixedContentInfo mixedContent,
        XmlTypeInfo ownerInfo,
        XmlSerializerOptions options,
        HashSet<object>? active,
        int depth,
        XmlTypeInfo? rootInfo,
        string? defaultElementNamespace,
        XmlReferenceResolver? refResolver)
    {
        object? raw = mixedContent.Get(owner);
        if (raw is null) return;

        if (mixedContent.Kind == XmlMixedContentKind.NodeList)
        {
            if (raw is not IEnumerable<Nodes.XmlNode> nodes)
            {
                ThrowHelper.ThrowValueNotAssignable(mixedContent.MemberType);
                return;
            }
            foreach (Nodes.XmlNode? node in nodes)
            {
                if (node is null)
                    ThrowHelper.ThrowInvalidOperationException($"Mixed-content node list on '{ownerInfo.Type}' cannot contain null XmlNode entries.");
                if (node is Nodes.XmlElementNode elemNode)
                {
                    Nodes.XmlElementNode started = elemNode.WriteStart(writer, elemNode.LocalName, elemNode.NamespaceUri, depth + 1, options);
                    started.WriteContent(writer);
                    writer.WriteEndElement();
                }
                else
                {
                    node.WriteTo(writer);
                }
            }
            return;
        }

        if (raw is not IEnumerable items)
        {
            ThrowHelper.ThrowValueNotAssignable(mixedContent.MemberType);
            return;
        }

        foreach (object? item in items)
        {
            if (item is null)
                ThrowHelper.ThrowInvalidOperationException($"Mixed-content sequence on '{ownerInfo.Type}' cannot contain null entries.");
            if (item is string textValue)
            {
                writer.WriteString(textValue);
                continue;
            }
            if (mixedContent.AllowsAnyElement && item is Nodes.XmlElementNode anyNode)
            {
                Nodes.XmlElementNode started = anyNode.WriteStart(writer, anyNode.LocalName, anyNode.NamespaceUri, depth + 1, options);
                started.WriteContent(writer);
                writer.WriteEndElement();
                continue;
            }
            if (!mixedContent.TryMatchWrite(item.GetType(), out XmlChoiceBranch? branch))
                ThrowHelper.ThrowNotSupportedException($"Mixed-content value of runtime type '{item.GetType()}' is not declared on '{ownerInfo.Type}'.");
            string branchNs = branch!.NamespaceUri.Length == 0 && defaultElementNamespace is not null ? defaultElementNamespace : branch.NamespaceUri;
            WriteElementCore(writer, branch.Name, branchNs, item, branch.Type, options, active, depth + 1, rootInfo,
                layoutBefore: false, defaultElementNamespace: defaultElementNamespace, refResolver: refResolver);
        }
    }

    internal static void WriteLayoutForExtension(CoreXmlWriter writer, int depth, XmlSerializerOptions options) =>
        WriteLayout(writer, depth, options);

    internal static void WriteLayoutForSlot(CoreXmlWriter writer, int depth, XmlSerializerOptions options) =>
        WriteLayout(writer, depth, options);

    internal static void VerifySelectedEditionNameForSlot(string name, XmlSerializerOptions options) =>
        VerifySelectedEditionName(name, options);

    private static string NormalizeAttributeText(string name, string ns, string text)
    {
        // Avoid the platform's allocating trim and value-bearing error for xml:space.
        if (!string.Equals(name, "space", StringComparison.Ordinal) || !string.Equals(ns, "http://www.w3.org/XML/1998/namespace", StringComparison.Ordinal)) return text;
        var token = text.AsSpan().Trim(" \t\r\n");
        if (token is "default") return "default";
        if (token is "preserve") return "preserve";
        ThrowHelper.ThrowArgumentException("xml:space must be 'default' or 'preserve'.");
        return string.Empty;
    }

    private static void WriteLayout(CoreXmlWriter writer, int depth, XmlSerializerOptions options)
    {
        // Consult the effective parent scope, after its attributes and before opening a child.
        var layout = GetLayout(writer.XmlSpace, depth, options);
        if (layout is not null) writer.WriteLayoutWhitespace(layout);
    }

    private static readonly string[] s_lfSpace2Layouts = CreateLayoutCache("\n", ' ', 2, 17);
    private static readonly string[] s_crlfSpace2Layouts = CreateLayoutCache("\r\n", ' ', 2, 17);

    private static string[] CreateLayoutCache(string newLine, char indentChar, int indentSize, int count)
    {
        var arr = new string[count];
        arr[0] = newLine;
        for (int d = 1; d < count; d++)
            arr[d] = newLine + new string(indentChar, d * indentSize);
        return arr;
    }

    private static string? GetLayout(CoreXmlSpace xmlSpace, int depth, XmlSerializerOptions options)
    {
        if (xmlSpace == CoreXmlSpace.Preserve) return null;
        if ((uint)depth >= (uint)options.MaxDepth) ThrowHelper.ThrowXmlProcessingException("XML depth limit exceeded.");
        if (depth == 0 || options.IndentSize == 0) return options.NewLine;
        if (depth < 17 && options.IndentSize == 2 && options.IndentCharacter == ' ')
        {
            if (string.Equals(options.NewLine, "\n", StringComparison.Ordinal)) return s_lfSpace2Layouts[depth];
            if (string.Equals(options.NewLine, "\r\n", StringComparison.Ordinal)) return s_crlfSpace2Layouts[depth];
        }
        // Setters validate XML S and MaxDepth <= 1024: at most 2 + 127 * 1023 UTF16 units.
        // Only internally constructed XML S is raw; Entitize must not escape the layout's CRLF.
        return string.Create(checked(options.NewLine.Length + depth * options.IndentSize),
            (options.NewLine, options.IndentCharacter), static (span, settings) =>
            {
                settings.NewLine.AsSpan().CopyTo(span);
                span[settings.NewLine.Length..].Fill(settings.IndentCharacter);
            });
    }

    private static bool ShouldWriteMember(XmlPropertyInfo property, object target, object? member, XmlSerializerOptions options)
    {
        if (property.ShouldSerialize?.Invoke(target, member) == false)
        {
            if (property.IsRequired) ThrowHelper.ThrowXmlProcessingException($"Required member '{property.Name}' cannot be suppressed by ShouldSerialize.");
            return false;
        }
        var condition = property.IgnoreCondition ?? options.DefaultIgnoreCondition;
        if (!property.IsRequired && condition == XmlIgnoreCondition.WhenWriting) return false;
        if (!property.IsRequired && property.Kind is XmlMemberKind.Element or XmlMemberKind.Attribute &&
            condition is XmlIgnoreCondition.WhenWritingDefault or XmlIgnoreCondition.WhenWritingNull)
        {
            bool canBeNull = !property.PropertyType.IsValueType || Nullable.GetUnderlyingType(property.PropertyType) is not null;
            if (condition == XmlIgnoreCondition.WhenWritingDefault && property.HasDefaultValue)
            {
                if (member is null)
                {
                    if (property.DefaultValue is null) return false;
                }
                else if (property.DefaultValueTest!(member))
                {
                    return false;
                }
            }
            else
            {
                if (member is null && canBeNull) return false;
                if (member is not null && !canBeNull && condition == XmlIgnoreCondition.WhenWritingDefault &&
                    IsDefaultMemberValue(property, member, options)) return false;
            }
        }
        if (member is null && options.RespectNullableAnnotations && !property.IsGetNullable &&
            (property.IsRequired || property.Kind == XmlMemberKind.Text || property.Kind == XmlMemberKind.Element && (property.IgnoreCondition is not null || !options.IgnoreNullValues)))
            ThrowHelper.ThrowXmlProcessingException($"Member '{property.Name}' does not allow a null getter result.");
        return true;
    }

    private static bool IsDefaultMemberValue(XmlPropertyInfo property, object member, XmlSerializerOptions options)
    {
        if (property.DefaultValueTest is { } test) return test(member);
        if (!Scalar.IsSupported(property.PropertyType) && (property.Converter ?? options.FindConverter(property.PropertyType, rootInfo: null)) is { } converter)
        {
            if (!property.PropertyType.IsInstanceOfType(member)) ThrowHelper.ThrowValueNotAssignable(property.PropertyType);
            return converter.IsDefaultValue(member);
        }
        return Scalar.IsDefault(member, property.PropertyType);
    }

    [ThreadStatic]
    private static ConverterWriteContext s_converterWriteContext;

    [StructLayout(LayoutKind.Auto)]
    private readonly struct ConverterWriteContext(HashSet<object>? active, int depth, XmlReferenceResolver? refResolver)
    {
        public readonly HashSet<object>? Active = active;
        public readonly int Depth = depth;
        public readonly XmlReferenceResolver? RefResolver = refResolver;
    }

    internal static void WriteWithConverterContext(XmlConverter converter, CoreXmlWriter writer, object value, XmlSerializerOptions options, int depth)
    {
        ConverterWriteContext prevCtx = s_converterWriteContext;
        s_converterWriteContext = new ConverterWriteContext(prevCtx.Active, depth, prevCtx.RefResolver);
        try
        {
            converter.WriteCore(writer, value, options);
        }
        finally
        {
            s_converterWriteContext = prevCtx;
        }
    }

    internal static void WriteNestedElement(CoreXmlWriter writer, string name, string ns, object? value, Type type, XmlSerializerOptions options)
    {
        ConverterWriteContext ctx = s_converterWriteContext;
        WriteElementCore(writer, name, ns, value, type, options, active: ctx.Active, depth: ctx.Depth + 1, rootInfo: null, layoutBefore: false, refResolver: ctx.RefResolver);
    }
}
