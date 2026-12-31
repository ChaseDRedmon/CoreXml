using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO.Pipelines;
using CoreXml.Internal;
using CoreXml.Internal.Reader;
using CoreXml.Internal.Writer;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Text;

namespace CoreXml;

public static partial class XmlSerializer
{
    internal static XmlExpandedName ResolveUnionCaseRootName(Type caseType, XmlSerializerOptions options)
    {
        Type actual = Nullable.GetUnderlyingType(caseType) ?? caseType;
        if (Scalar.IsSupported(actual) || options.FindConverter(caseType, rootInfo: null) is not null || options.GetCollection(actual).ItemType is not null)
        {
            string name = actual.Name;
            if (actual.IsArray) name = "Array";
            int tick = name.IndexOf('`', StringComparison.Ordinal);
            if (tick >= 0) name = name[..tick];
            return new XmlExpandedName(XmlNameCharacters.EncodeLocalName(name));
        }

        XmlTypeInfo info = options.GetTypeInfoCore(actual);
        return info.RootName;
    }

    private static bool IsPolymorphicUnionRuntime(Type actualType, XmlTypeInfo? rootInfo, XmlSerializerOptions options)
    {
        if (rootInfo is not null && rootInfo.Type == actualType && (rootInfo.PolymorphicBase ?? rootInfo).IsUnion)
            return true;
        if (options.TryGetCachedTypeInfo(actualType, out XmlTypeInfo? cached) && (cached.PolymorphicBase ?? cached).IsUnion)
            return true;
        if (actualType.IsClass && (Internal.Platform.UnionCompat.IsCSharpUnionType(actualType) || FSharpUnionSupport.IsFSharpUnion(actualType)))
            return true;
        return false;
    }

    private static bool TryResolveUnionInfoNoThrow(Type type, XmlSerializerOptions options, XmlTypeInfo? rootInfo, out XmlTypeInfo? unionInfo)
    {
        unionInfo = null;
        Type actual = Nullable.GetUnderlyingType(type) ?? type;
        if (actual == typeof(object) || Scalar.IsSupported(actual))
            return false;

        if (rootInfo is not null && (rootInfo.Type == type || rootInfo.Type == actual))
        {
            XmlTypeInfo info = rootInfo.PolymorphicBase ?? rootInfo;
            if (info.IsUnion)
            {
                unionInfo = info;
                return true;
            }
            return false;
        }

        if (options.TryGetCachedTypeInfo(actual, out XmlTypeInfo? cached))
        {
            XmlTypeInfo info = cached.PolymorphicBase ?? cached;
            if (info.IsUnion)
            {
                unionInfo = info;
                return true;
            }
            return false;
        }

        if (options.TypeInfoResolver is not null)
        {
            XmlTypeInfo? resolved = options.TypeInfoResolver.GetTypeInfo(actual);
            if (resolved is not null)
            {
                XmlTypeInfo info = resolved.PolymorphicBase ?? resolved;
                if (info.IsUnion)
                {
                    unionInfo = info;
                    return true;
                }
            }
            return false;
        }

        if (Internal.Platform.UnionCompat.IsCSharpUnionType(actual) || FSharpUnionSupport.IsFSharpUnion(actual))
        {
            try
            {
                XmlTypeInfo info = options.GetTypeInfoCore(actual);
                info = info.PolymorphicBase ?? info;
                if (info.IsUnion)
                {
                    unionInfo = info;
                    return true;
                }
            }
            catch (NotSupportedException)
            {
                // Let normal error handling report it.
            }
        }
        return false;
    }

    private static bool GraphContainsUnion(Type rootType, XmlTypeInfo? rootInfo, XmlSerializerOptions options, bool hasExplicitTypeInfo)
    {
        // PrepareStreamingRead resolves ordinary roots too. Only operation-local overrides
        // can supply a different graph for the same type and frozen options.
        if (!hasExplicitTypeInfo && options.GraphContainsUnionCache.TryGetValue(rootType, out bool cachedResult))
            return cachedResult;

        var visited = new HashSet<Type>();
        bool result = Visit(rootType, rootInfo);
        if (!hasExplicitTypeInfo)
            options.GraphContainsUnionCache.TryAdd(rootType, result);
        return result;

        bool Visit(Type t, XmlTypeInfo? explicitInfo)
        {
            Type actual = Nullable.GetUnderlyingType(t) ?? t;
            if (!visited.Add(actual))
                return false;
            if (actual == typeof(object) || Scalar.IsSupported(actual))
                return false;
            if (options.FindConverter(t, explicitInfo) is not null)
                return false;

            if (explicitInfo is not null && (explicitInfo.Type == t || explicitInfo.Type == actual) &&
                ((explicitInfo.PolymorphicBase ?? explicitInfo).IsUnion || (explicitInfo.PolymorphicBase ?? explicitInfo).ExtensionData is not null))
                return true;
            if (options.TryGetCachedTypeInfo(actual, out XmlTypeInfo? cached) &&
                ((cached.PolymorphicBase ?? cached).IsUnion || (cached.PolymorphicBase ?? cached).ExtensionData is not null))
                return true;
            if (Internal.Platform.UnionCompat.IsCSharpUnionType(actual) || FSharpUnionSupport.IsFSharpUnion(actual))
                return true;

            CollectionShape shape;
            try
            {
                shape = options.GetCollection(actual);
            }
            catch (NotSupportedException)
            {
                return false;
            }
            if (shape.ItemType is not null)
                return Visit(shape.ItemType, null);

            XmlTypeInfo? info = explicitInfo is not null && explicitInfo.Type == actual
                ? explicitInfo
                : cached;
            if (info is null)
            {
                if (options.TypeInfoResolver is not null)
                {
                    info = options.TypeInfoResolver.GetTypeInfo(actual);
                }
                else
                {
                    try
                    {
                        info = options.GetTypeInfoCore(actual);
                    }
                    catch (NotSupportedException)
                    {
                        return false;
                    }
                    catch (InvalidOperationException)
                    {
                        return false;
                    }
                }
            }
            if (info is null)
                return false;

            if (info.DerivedTypes is { Count: > 0 } derivedTypes)
            {
                foreach (XmlTypeInfo derived in derivedTypes.Values)
                {
                    if (Visit(derived.Type, derived))
                        return true;
                }
            }

            info = info.PolymorphicBase ?? info;
            if (info.IsUnion || info.ExtensionData is not null || info.HasChoiceProperties || info.HasMixedContent)
                return true;

            foreach (XmlPropertyInfo prop in info.PropertyArray)
            {
                if (prop.Kind == XmlMemberKind.Element && Visit(prop.AsyncReadShape?.ItemType ?? prop.PropertyType, null))
                    return true;
            }

            return false;
        }
    }

    // -------------------------------------------------------------------------
    // Synchronous Union Write
    // -------------------------------------------------------------------------

    private static void WriteUnionContent(
        CoreXmlWriter writer,
        object value,
        XmlTypeInfo unionInfo,
        XmlSerializerOptions options,
        HashSet<object>? active,
        int depth,
        ref bool layoutContent,
        ref bool wroteChild,
        string? defaultElementNamespace = null,
        XmlReferenceResolver? refResolver = null)
    {
        XmlUnionMetadata meta = unionInfo.UnionMetadata!;
        ResolvedUnionContract resolved = meta.Resolve(options);

        if (meta.FSharpPlan is { } fsPlan)
        {
            WriteFSharpUnionContent(writer, value, fsPlan, resolved, options, active, depth, ref layoutContent, ref wroteChild, defaultElementNamespace, refResolver);
            return;
        }

        (Type? caseType, object? caseValue) = meta.Deconstructor!(value);
        if (caseType is null)
        {
            // Default / no-case union value serializes as xsi:nil="true" (mirrors STJ 11 null).
            writer.WriteAttributeString("xsi", "nil", Xsi, "true");
            return;
        }

        if (!resolved.ByType.TryGetValue(caseType, out XmlUnionCaseInfo? caseInfo))
            ThrowHelper.ThrowNotSupportedException($"Union '{unionInfo.Type}' returned undeclared case type '{caseType}'.");

        if (caseValue is null)
        {
            if (!caseInfo.IsNullable)
                ThrowHelper.ThrowInvalidOperationException($"Null cannot represent non-nullable union case '{caseType}' on '{unionInfo.Type}'.");
            writer.WriteAttributeString("xsi", "nil", Xsi, "true");
            return;
        }

        if (resolved.Representation == XmlUnionRepresentation.Tagged)
        {
            layoutContent = options.WriteIndented;
            string caseNs = caseInfo.NamespaceUri.Length == 0 && defaultElementNamespace is not null ? defaultElementNamespace : caseInfo.NamespaceUri;
            WriteElementCore(writer, caseInfo.Name, caseNs, caseValue, caseInfo.CaseType,
                options, active, depth + 1, rootInfo: null, layoutBefore: layoutContent, defaultElementNamespace: defaultElementNamespace, refResolver: refResolver);
            wroteChild = true;
            return;
        }

        // DiscriminatorAttribute or Unwrapped: write case content directly inside the current union element.
        Type actualCaseType = Nullable.GetUnderlyingType(caseInfo.CaseType) ?? caseInfo.CaseType;
        if (resolved.Representation == XmlUnionRepresentation.DiscriminatorAttribute)
        {
            if (TryResolveUnionInfoNoThrow(actualCaseType, options, null, out XmlTypeInfo? nestedUnion) && nestedUnion is not null)
                ThrowHelper.ThrowNotSupportedException($"Nested union case '{actualCaseType}' inside '{unionInfo.Type}' is not supported with DiscriminatorAttribute representation; use Tagged representation.");

            if (resolved.UseXsiType)
                writer.WriteAttributeString("xsi", "type", Xsi, caseInfo.Name);
            else if (resolved.DiscriminatorNamespace.Length > 0)
                writer.WriteAttributeString(resolved.DiscriminatorAttributeName, resolved.DiscriminatorNamespace, caseInfo.Name);
            else
                writer.WriteAttributeString(resolved.DiscriminatorAttributeName, caseInfo.Name);
        }

        WriteDirectUnionCaseBody(writer, caseValue, caseInfo.CaseType, actualCaseType, options, active, depth, ref layoutContent, ref wroteChild, defaultElementNamespace, refResolver);
    }

    private static void WriteDirectUnionCaseBody(
        CoreXmlWriter writer,
        object caseValue,
        Type declaredCaseType,
        Type actualCaseType,
        XmlSerializerOptions options,
        HashSet<object>? active,
        int depth,
        ref bool layoutContent,
        ref bool wroteChild,
        string? defaultElementNamespace = null,
        XmlReferenceResolver? refResolver = null)
    {
        if (options.FindConverter(declaredCaseType, rootInfo: null) is { } converter)
        {
            if (converter is Nodes.XmlElementNodeConverter)
                ThrowHelper.ThrowNotSupportedException("A detached element cannot share a union wrapper. Map an element member on a case DTO.");
            var prevWriteCtx = s_converterWriteContext;
            s_converterWriteContext = new ConverterWriteContext(active, depth, refResolver);
            try
            {
                converter.WriteCore(writer, caseValue, options);
            }
            finally
            {
                s_converterWriteContext = prevWriteCtx;
            }
            return;
        }

        if (Scalar.IsSupported(actualCaseType))
        {
            WriteScalarElementContent(writer, caseValue, actualCaseType, options);
            return;
        }

        CollectionShape shape = options.GetCollection(actualCaseType);
        if (shape.ItemType is not null)
        {
            ThrowHelper.ThrowNotSupportedException(
                $"Collection union case '{declaredCaseType}' requires Tagged representation.");
        }

        XmlTypeInfo caseTypeInfo = ResolveTypeInfo(actualCaseType, options, rootInfo: null);
        if (caseTypeInfo.IsUnion)
            ThrowHelper.ThrowNotSupportedException($"Nested union case '{declaredCaseType}' requires Tagged representation.");

        WriteObjectMembers(writer, caseValue, caseTypeInfo, options, active, depth, ref layoutContent, ref wroteChild, defaultElementNamespace, refResolver);
    }

    private static void WriteObjectMembers(
        CoreXmlWriter writer,
        object value,
        XmlTypeInfo info,
        XmlSerializerOptions options,
        HashSet<object>? active,
        int depth,
        ref bool layoutContent,
        ref bool wroteChild,
        string? defaultElementNamespace = null,
        XmlReferenceResolver? refResolver = null)
    {
        bool addedToActive = false;
        if (!info.Type.IsValueType)
        {
            bool cycle = active is not null && active.Contains(value);
            if (cycle && !options.EffectiveIgnoreReferenceCycles)
                ThrowHelper.ThrowXmlProcessingException("A reference cycle was detected.");
            if (cycle)
            {
                writer.WriteAttributeString("xsi", "nil", Xsi, "true");
                return;
            }
            active ??= [with(ReferenceEqualityComparer.Instance)];
            addedToActive = active.Add(value);
        }

        try
        {
            WriteObjectBody(writer, value, info, options, active, depth, rootInfo: null,
                hasConverters: options.Converters.Count != 0, ref layoutContent, ref wroteChild, defaultElementNamespace, refResolver: refResolver);
        }
        finally
        {
            if (addedToActive) active!.Remove(value);
        }
    }

    private static void WriteFSharpUnionContent(
        CoreXmlWriter writer,
        object value,
        FSharpUnionPlan plan,
        ResolvedUnionContract resolved,
        XmlSerializerOptions options,
        HashSet<object>? active,
        int depth,
        ref bool layoutContent,
        ref bool wroteChild,
        string? defaultElementNamespace = null,
        XmlReferenceResolver? refResolver = null)
    {
        int tag = plan.ReadTag(value);
        if (!resolved.FSharpByTag!.TryGetValue(tag, out FSharpUnionCasePlan? casePlan))
            ThrowHelper.ThrowInvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"Unknown F# union tag {tag} on '{plan.UnionType}'."));

        object?[] fieldValues = casePlan.Fields.Length == 0 ? [] : casePlan.ReadFields(value);

        if (resolved.Representation == XmlUnionRepresentation.Tagged)
        {
            if (depth + 1 >= options.MaxDepth)
                ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
            layoutContent = options.WriteIndented;
            if (layoutContent) WriteLayout(writer, depth + 1, options);
            string caseNs = casePlan.NamespaceUri.Length == 0 && defaultElementNamespace is not null ? defaultElementNamespace : casePlan.NamespaceUri;
            writer.WriteStartElement(casePlan.XmlName, caseNs);
            bool caseWroteChild = false;
            WriteFSharpCaseFields(writer, casePlan, fieldValues, options, active, depth + 1, layoutContent, ref caseWroteChild, defaultElementNamespace, refResolver);
            if (layoutContent && caseWroteChild) WriteLayout(writer, depth + 1, options);
            writer.WriteEndElement();
            wroteChild = true;
            return;
        }

        // DiscriminatorAttribute
        if (resolved.UseXsiType)
            writer.WriteAttributeString("xsi", "type", Xsi, casePlan.XmlName);
        else if (resolved.DiscriminatorNamespace.Length > 0)
            writer.WriteAttributeString(resolved.DiscriminatorAttributeName, resolved.DiscriminatorNamespace, casePlan.XmlName);
        else
            writer.WriteAttributeString(resolved.DiscriminatorAttributeName, casePlan.XmlName);

        layoutContent = options.WriteIndented;
        WriteFSharpCaseFields(writer, casePlan, fieldValues, options, active, depth, layoutContent, ref wroteChild, defaultElementNamespace, refResolver);
    }

    private static void WriteFSharpCaseFields(
        CoreXmlWriter writer,
        FSharpUnionCasePlan casePlan,
        object?[] fieldValues,
        XmlSerializerOptions options,
        HashSet<object>? active,
        int parentDepth,
        bool layoutContent,
        ref bool wroteChild,
        string? defaultElementNamespace = null,
        XmlReferenceResolver? refResolver = null)
    {
        for (int i = 0; i < casePlan.Fields.Length; i++)
        {
            FSharpUnionFieldPlan field = casePlan.Fields[i];
            if (!field.IsAttribute) continue;
            object? val = fieldValues[i];
            if (val is null) continue;
            string formatted = Scalar.FormatDeclared(val, field.FieldType);
            if (field.NamespaceUri.Length > 0)
                writer.WriteAttributeString(field.XmlName, field.NamespaceUri, formatted);
            else
                writer.WriteAttributeString(field.XmlName, formatted);
        }

        for (int i = 0; i < casePlan.Fields.Length; i++)
        {
            FSharpUnionFieldPlan field = casePlan.Fields[i];
            if (field.IsAttribute) continue;
            object? val = fieldValues[i];
            if (val is null && options.IgnoreNullValues)
                continue;
            string fieldNs = field.NamespaceUri.Length == 0 && defaultElementNamespace is not null ? defaultElementNamespace : field.NamespaceUri;
            WriteElementCore(writer, field.XmlName, fieldNs, val, field.FieldType, options, active, parentDepth + 1,
                rootInfo: null, layoutBefore: layoutContent, defaultElementNamespace: defaultElementNamespace, refResolver: refResolver);
            wroteChild = true;
        }
    }

    // -------------------------------------------------------------------------
    // Synchronous Union Read
    // -------------------------------------------------------------------------

    private static object? ReadNilUnion(CoreXmlReader reader, Type declaredType, XmlTypeInfo unionInfo, XmlSerializerOptions options)
    {
        RejectAlternativeDiscriminator(reader, options);
        if (options.UsesNestedDiscriminator && reader.GetAttribute(GetDiscriminatorLocalName(options), GetDiscriminatorNamespace(options)) is not null)
            ThrowError(reader, "A nil element cannot carry a discriminator.");
        ValidateAttributes(reader, options, allowKey: false, allowNil: true);
        if (!ReadNilContentIsXmlWhitespace(reader))
            ThrowError(reader, "A nil element must not contain text.");

        // Nullable<TUnion> always deserializes xsi:nil="true" as null.
        if (Nullable.GetUnderlyingType(declaredType) is not null)
            return null;

        XmlUnionMetadata meta = unionInfo.UnionMetadata!;
        if (meta.IsFSharpUnion)
        {
            if (declaredType.IsValueType)
                ThrowError(reader, $"Null cannot represent '{declaredType}'.");
            return null;
        }

        ResolvedUnionContract resolved = meta.Resolve(options);
        if (resolved.FirstNullableCase is { } nullableCase)
            return meta.Constructor!(nullableCase.CaseType, null);

        if (meta.DefaultValueFactory is not null)
            return meta.DefaultValueFactory();

        return null;
    }

    private static object ReadUnion(CoreXmlReader reader, ref long? namespaceBudget, XmlTypeInfo unionInfo, XmlSerializerOptions options, string? defaultElementNamespace = null, XmlReferenceResolver? refResolver = null, string? refId = null, bool allowAsyncEnumerable = false, int currentDepth = 0)
    {
        if (currentDepth >= options.MaxDepth)
            ThrowDepthExceeded(reader, options.MaxDepth);
        XmlUnionMetadata meta = unionInfo.UnionMetadata!;
        ResolvedUnionContract resolved = meta.Resolve(options);

        object result;
        if (meta.FSharpPlan is { } fsPlan)
            result = ReadFSharpUnion(reader, ref namespaceBudget, fsPlan, resolved, options, defaultElementNamespace, refResolver, refId, allowAsyncEnumerable, currentDepth);
        else if (resolved.ActiveClassifier is not null)
            result = ReadUnionWithClassifier(reader, unionInfo, meta, resolved, options, defaultElementNamespace, refResolver, allowAsyncEnumerable, currentDepth);
        else if (resolved.Representation == XmlUnionRepresentation.DiscriminatorAttribute)
            result = ReadUnionWithDiscriminatorAttribute(reader, ref namespaceBudget, unionInfo, meta, resolved, options, defaultElementNamespace, refResolver, allowAsyncEnumerable, currentDepth);
        else
            result = ReadUnionTagged(reader, ref namespaceBudget, unionInfo, meta, resolved, options, defaultElementNamespace, refResolver, refId, allowAsyncEnumerable, currentDepth);

        if (!unionInfo.Type.IsValueType && refResolver is not null && refId is not null &&
            !(meta.FSharpPlan is null && resolved.ActiveClassifier is null && resolved.Representation == XmlUnionRepresentation.Tagged))
            AddReferenceChecked(reader, refResolver, refId, result);
        return result;
    }

    private static bool TryLookupUnionCase(
        Dictionary<(string, string), XmlUnionCaseInfo> byExpandedName,
        string localName,
        string namespaceUri,
        string? defaultElementNamespace,
        out XmlUnionCaseInfo? candidate)
    {
        if (!string.IsNullOrEmpty(defaultElementNamespace))
        {
            if (string.Equals(namespaceUri, defaultElementNamespace, StringComparison.Ordinal))
            {
                return byExpandedName.TryGetValue((localName, namespaceUri), out candidate) ||
                       byExpandedName.TryGetValue((localName, string.Empty), out candidate);
            }
            if (namespaceUri.Length == 0)
            {
                candidate = null;
                return false;
            }
        }
        return byExpandedName.TryGetValue((localName, namespaceUri), out candidate);
    }

    private static object ReadUnionTagged(
        CoreXmlReader reader,
        ref long? namespaceBudget,
        XmlTypeInfo unionInfo,
        XmlUnionMetadata meta,
        ResolvedUnionContract resolved,
        XmlSerializerOptions options,
        string? defaultElementNamespace = null,
        XmlReferenceResolver? refResolver = null,
        string? refId = null,
        bool allowAsyncEnumerable = false,
        int currentDepth = 0)
    {
        ValidateAttributes(reader, options, allowKey: false, allowNil: true, allowRefId: refResolver is not null && refId is not null);
        if (reader.IsEmptyElement)
        {
            reader.Read();
            ThrowIfReaderFailed(reader);
            ThrowError(reader, $"Union element '{unionInfo.RootName.Name}' is missing a case child element.");
        }

        reader.Read();
        ThrowIfReaderFailed(reader);

        XmlUnionCaseInfo? matchedCase = null;
        object? caseValue = null;
        while (reader.NodeType != CoreXmlNodeType.EndElement)
        {
            if (reader.NodeType is CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace or CoreXmlNodeType.Comment or CoreXmlNodeType.ProcessingInstruction)
            {
                reader.Read();
                ThrowIfReaderFailed(reader);
                continue;
            }

            if (reader.NodeType != CoreXmlNodeType.Element)
                ThrowError(reader, $"Unexpected content inside tagged union '{unionInfo.RootName.Name}'.");

            if (matchedCase is not null)
                ThrowError(reader, $"Tagged union '{unionInfo.RootName.Name}' must contain exactly one case child element.");

            if (!TryLookupUnionCase(resolved.ByExpandedName, reader.LocalName, reader.NamespaceURI, defaultElementNamespace, out XmlUnionCaseInfo? candidate))
                ThrowError(reader, $"Unknown union case element '{{{reader.NamespaceURI}}}{reader.LocalName}' for '{unionInfo.Type}'.");

            matchedCase = candidate;
            caseValue = ReadUnionCaseElement(reader, ref namespaceBudget, candidate!, options, defaultElementNamespace, refResolver, allowAsyncEnumerable, currentDepth + 1);
        }

        if (matchedCase is null)
            ThrowError(reader, $"Union element '{unionInfo.RootName.Name}' is missing a case child element.");

        reader.Read(); // consume union EndElement
        ThrowIfReaderFailed(reader);
        object constructed = meta.Constructor!(matchedCase!.CaseType, caseValue);
        if (!unionInfo.Type.IsValueType)
            AddReferenceChecked(reader, refResolver, refId, constructed);
        return constructed;
    }

    private static object? ReadUnionCaseElement(CoreXmlReader reader, ref long? namespaceBudget, XmlUnionCaseInfo caseInfo, XmlSerializerOptions options, string? defaultElementNamespace = null, XmlReferenceResolver? refResolver = null, bool allowAsyncEnumerable = false, int currentDepth = 0)
    {
        if (currentDepth >= options.MaxDepth)
            ThrowDepthExceeded(reader, options.MaxDepth);
        string? nil = reader.GetAttribute("nil", Xsi);
        if (nil is not null && Scalar.ParseBoolean(nil))
        {
            if (!caseInfo.IsNullable)
                ThrowError(reader, $"Null cannot represent non-nullable union case '{caseInfo.CaseType}'.");
            ValidateAttributes(reader, options, allowKey: false, allowNil: true);
            if (!ReadNilContentIsXmlWhitespace(reader))
                ThrowError(reader, "A nil element must not contain text.");
            return null;
        }

        return ReadElement(reader, ref namespaceBudget, caseInfo.CaseType, options, rootInfo: null, participatingRoot: false, isOperationRoot: true, defaultElementNamespace: defaultElementNamespace, refResolver: refResolver, allowAsyncEnumerable: allowAsyncEnumerable, currentDepth: currentDepth);
    }

    private static object ReadUnionWithDiscriminatorAttribute(
        CoreXmlReader reader,
        ref long? namespaceBudget,
        XmlTypeInfo unionInfo,
        XmlUnionMetadata meta,
        ResolvedUnionContract resolved,
        XmlSerializerOptions options,
        string? defaultElementNamespace = null,
        XmlReferenceResolver? refResolver = null,
        bool allowAsyncEnumerable = false,
        int currentDepth = 0)
    {
        string? token = resolved.DiscriminatorNamespace.Length > 0
            ? reader.GetAttribute(resolved.DiscriminatorAttributeName, resolved.DiscriminatorNamespace)
            : reader.GetAttribute(resolved.DiscriminatorAttributeName);

        if (string.IsNullOrEmpty(token))
            ThrowError(reader, $"Union '{unionInfo.Type}' requires discriminator attribute '{resolved.DiscriminatorAttributeName}'.");

        if (!resolved.ByToken.TryGetValue(token!, out XmlUnionCaseInfo? caseInfo))
            ThrowError(reader, $"Unknown union discriminator '{token}' for '{unionInfo.Type}'.");

        Type actualCaseType = Nullable.GetUnderlyingType(caseInfo!.CaseType) ?? caseInfo.CaseType;
        if (TryResolveUnionInfoNoThrow(actualCaseType, options, null, out XmlTypeInfo? nested) && nested is not null)
            ThrowHelper.ThrowNotSupportedException($"Nested union case '{actualCaseType}' inside '{unionInfo.Type}' is not supported with DiscriminatorAttribute representation.");

        object? caseValue = ReadDirectUnionCaseElement(reader, ref namespaceBudget, caseInfo.CaseType, actualCaseType, options,
            ignoredDiscriminatorName: resolved.DiscriminatorAttributeName,
            ignoredDiscriminatorNs: resolved.DiscriminatorNamespace,
            defaultElementNamespace: defaultElementNamespace,
            refResolver: refResolver,
            allowAsyncEnumerable: allowAsyncEnumerable,
            currentDepth: currentDepth);
        return meta.Constructor!(caseInfo.CaseType, caseValue);
    }

    private static object ReadUnionWithClassifier(
        CoreXmlReader reader,
        XmlTypeInfo unionInfo,
        XmlUnionMetadata meta,
        ResolvedUnionContract resolved,
        XmlSerializerOptions options,
        string? defaultElementNamespace = null,
        XmlReferenceResolver? refResolver = null,
        bool allowAsyncEnumerable = false,
        int currentDepth = 0)
    {
        // Classifier replay through ReadSubtree cannot supply bindings used
        // only by opaque QName values. Disable detached member capture for the
        // replay, including nested cases. Other union cases retain their policy.
        long? namespaceBudget = null;
        // Single-pass subtree capture + structural snapshot for classification, followed by clean replay.
        using var pooled = new XmlPooledBufferWriter(256);
        XmlUnionCandidateInfo candidate;
        using (Stream writeStream = pooled.AsWriteStream())
            candidate = CaptureSubtreeAndSnapshot(reader, writeStream, options, currentDepth);

        Type? selectedType = resolved.ActiveClassifier!(candidate, resolved.ClassifierContext);
        if (selectedType is null)
            ThrowError(reader, $"No union case matched incoming XML element '{{{candidate.NamespaceUri}}}{candidate.LocalName}' for '{unionInfo.Type}'.");

        if (!resolved.ByType.TryGetValue(selectedType!, out XmlUnionCaseInfo? caseInfo))
            ThrowError(reader, $"Classifier returned undeclared case type '{selectedType}' for union '{unionInfo.Type}'.");

        using Stream replayStream = pooled.AsReadStream();
        using CoreXmlReader replay = options.CreateSerializerReader(replayStream);
        replay.MoveToContent();
        ThrowIfReaderFailed(replay);

        object? caseValue;
        if (resolved.Representation == XmlUnionRepresentation.Tagged)
        {
            // Advance to the single child case element inside the captured union wrapper.
            if (replay.IsEmptyElement)
                ThrowError(replay, $"Union element '{unionInfo.RootName.Name}' is missing a case child element.");
            replay.Read();
            ThrowIfReaderFailed(replay);
            while (replay.NodeType is CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace or CoreXmlNodeType.Comment or CoreXmlNodeType.ProcessingInstruction)
            {
                replay.Read();
                ThrowIfReaderFailed(replay);
            }
            if (replay.NodeType != CoreXmlNodeType.Element)
                ThrowError(replay, $"Expected case child element inside union '{unionInfo.RootName.Name}'.");
            caseValue = ReadUnionCaseElement(replay, ref namespaceBudget, caseInfo!, options, defaultElementNamespace, refResolver, allowAsyncEnumerable, currentDepth + 1);
            while (replay.NodeType != CoreXmlNodeType.EndElement)
            {
                if (replay.NodeType is CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace or CoreXmlNodeType.Comment or CoreXmlNodeType.ProcessingInstruction)
                {
                    replay.Read();
                    ThrowIfReaderFailed(replay);
                    continue;
                }
                ThrowError(replay, $"Unexpected content after union case element inside '{unionInfo.RootName.Name}'.");
            }
            replay.Read(); // consume union EndElement
            ThrowIfReaderFailed(replay);
        }
        else
        {
            Type actualCaseType = Nullable.GetUnderlyingType(caseInfo!.CaseType) ?? caseInfo.CaseType;
            string? discName = resolved.Representation == XmlUnionRepresentation.DiscriminatorAttribute ? resolved.DiscriminatorAttributeName : null;
            string? discNs = resolved.Representation == XmlUnionRepresentation.DiscriminatorAttribute ? resolved.DiscriminatorNamespace : null;
            caseValue = ReadDirectUnionCaseElement(replay, ref namespaceBudget, caseInfo.CaseType, actualCaseType, options, discName, discNs, defaultElementNamespace, refResolver, allowAsyncEnumerable, currentDepth);
        }

        return meta.Constructor!(caseInfo!.CaseType, caseValue);
    }

    private static XmlUnionCandidateInfo CaptureSubtreeAndSnapshot(CoreXmlReader reader, Stream destination, XmlSerializerOptions options, int currentDepth)
    {
        string rootLocal = reader.LocalName;
        string rootNs = reader.NamespaceURI;
        var attrs = new List<XmlUnionAttributeInfo>();
        var children = new List<XmlUnionElementInfo>();
        string? firstText = null;
        StringBuilder? fragments = null;

        int remainingDepth = options.MaxDepth - currentDepth;
        if (remainingDepth <= 0)
            ThrowDepthExceeded(reader, options.MaxDepth);
        var copyOptions = new XmlSerializerOptions { XmlEdition = options.XmlEdition, XmlVersion = options.XmlVersion, MaxDepth = remainingDepth };
        copyOptions.MakeReadOnly();
        using (var writer = CoreUtf8XmlWriter.Create(destination, copyOptions))
        using (var subtree = new CoreXmlSubtreeReader(reader, remainingDepth))
        {
            if (options.IsXml11)
                writer.WriteStartDocument();
            int elemDepth = 0;
            while (subtree.Read())
            {
                ThrowIfReaderFailed(subtree);
                switch (subtree.NodeType)
                {
                    case CoreXmlNodeType.Element:
                        bool isEmpty = subtree.IsEmptyElement;
                        if (elemDepth == 1)
                            children.Add(new XmlUnionElementInfo(subtree.LocalName, subtree.NamespaceURI));

                        writer.WriteStartElement(subtree.Prefix, subtree.LocalName, subtree.NamespaceURI);
                        if (subtree.HasAttributes)
                        {
                            for (int i = 0; i < subtree.AttributeCount; i++)
                            {
                                subtree.MoveToAttribute(i);
                                if (elemDepth == 0)
                                    attrs.Add(new XmlUnionAttributeInfo(subtree.LocalName, subtree.NamespaceURI, subtree.Value));
                                if (string.Equals(subtree.NamespaceURI, Xmlns, StringComparison.Ordinal))
                                {
                                    if (string.Equals(subtree.LocalName, "xmlns", StringComparison.Ordinal) && subtree.Prefix.Length == 0)
                                        writer.WriteAttributeString(null, "xmlns", Xmlns, subtree.Value);
                                    else
                                        writer.WriteAttributeString("xmlns", subtree.LocalName, Xmlns, subtree.Value);
                                }
                                else
                                {
                                    writer.WriteAttributeString(subtree.Prefix, subtree.LocalName, subtree.NamespaceURI, subtree.Value);
                                }
                            }
                            subtree.MoveToElement();
                        }

                        if (isEmpty)
                            writer.WriteEndElement();
                        else
                            elemDepth++;
                        break;

                    case CoreXmlNodeType.EndElement:
                        elemDepth--;
                        writer.WriteEndElement();
                        break;

                    case CoreXmlNodeType.Text:
                    case CoreXmlNodeType.CDATA:
                        string val = subtree.Value;
                        if (elemDepth == 1 && !string.IsNullOrWhiteSpace(val))
                        {
                            // Most scalars have one text node. Copy only when a second fragment arrives.
                            if (firstText is null) firstText = val;
                            else (fragments ??= new StringBuilder(firstText)).Append(val);
                        }
                        if (subtree.NodeType == CoreXmlNodeType.CDATA)
                            writer.WriteCData(val);
                        else
                            writer.WriteString(val);
                        break;

                    case CoreXmlNodeType.Whitespace:
                    case CoreXmlNodeType.SignificantWhitespace:
                        writer.WriteString(subtree.Value);
                        break;

                    case CoreXmlNodeType.Comment:
                    case CoreXmlNodeType.ProcessingInstruction:
                        break;
                }
            }
            writer.Flush();
        }

        ThrowIfReaderFailed(reader);
        reader.Read(); // advance outer reader past EndElement / empty Element
        ThrowIfReaderFailed(reader);

        return new XmlUnionCandidateInfo(rootLocal, rootNs, attrs, children, firstText is not null, fragments?.ToString() ?? firstText);
    }

    private static object? ReadDirectUnionCaseElement(
        CoreXmlReader reader,
        ref long? namespaceBudget,
        Type declaredCaseType,
        Type actualCaseType,
        XmlSerializerOptions options,
        string? ignoredDiscriminatorName,
        string? ignoredDiscriminatorNs,
        string? defaultElementNamespace = null,
        XmlReferenceResolver? refResolver = null,
        bool allowAsyncEnumerable = false,
        int currentDepth = 0)
    {
        if (options.FindConverter(declaredCaseType, rootInfo: null) is { } converter)
        {
            ThrowIfReaderFailed(reader);
            if (converter is Nodes.XmlElementNodeConverter)
                ThrowHelper.ThrowNotSupportedException("A detached element cannot share a union wrapper. Map an element member on a case DTO.");
            object? result;
            var prevReadCtx = s_converterReadContext;
            s_converterReadContext = new ConverterReadContext(refResolver, namespaceBudget, currentDepth, active: true);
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
            }
            finally
            {
                s_converterReadContext = prevReadCtx;
            }
            ThrowIfReaderFailed(reader);
            reader.Read();
            ThrowIfReaderFailed(reader);
            return result;
        }

        if (Scalar.IsSupported(actualCaseType))
        {
            // Validate attributes, allowing the union's discriminator attribute.
            if (reader.HasAttributes)
            {
                for (int i = 0; i < reader.AttributeCount; i++)
                {
                    reader.MoveToAttribute(i);
                    if (string.Equals(reader.NamespaceURI, Xmlns, StringComparison.Ordinal) ||
                        string.Equals(reader.NamespaceURI, XmlNamespace, StringComparison.Ordinal))
                        continue;
                    if (string.Equals(reader.NamespaceURI, Xsi, StringComparison.Ordinal) &&
                        string.Equals(reader.LocalName, "nil", StringComparison.Ordinal))
                        continue;
                    if (options.PreservesReferences && string.Equals(reader.NamespaceURI, GetReferenceNamespace(options), StringComparison.Ordinal) &&
                        string.Equals(reader.LocalName, GetReferenceIdLocalName(options), StringComparison.Ordinal))
                        continue;
                    if (ignoredDiscriminatorName is not null &&
                        string.Equals(reader.LocalName, ignoredDiscriminatorName, StringComparison.Ordinal) &&
                        string.Equals(reader.NamespaceURI, ignoredDiscriminatorNs ?? string.Empty, StringComparison.Ordinal))
                        continue;
                    if (options.UnmappedMemberHandling == XmlUnmappedMemberHandling.Disallow)
                        ThrowError(reader, $"Unmapped attribute '{{{reader.NamespaceURI}}}{reader.LocalName}'.");
                }
                reader.MoveToElement();
            }

            string text = reader.ReadElementContentAsString();
            ThrowIfReaderFailed(reader);
            return Scalar.Parse(text, declaredCaseType);
        }

        // Object case: skip the union's own discriminator attribute even under UnmappedMemberHandling.Disallow.
        bool isStandardDisc = string.Equals(ignoredDiscriminatorName, "type", StringComparison.Ordinal) &&
            (string.Equals(ignoredDiscriminatorNs, XmlTypeInfo.DiscriminatorNamespace, StringComparison.Ordinal) ||
             (options.UseXsiTypeDiscriminator && string.Equals(ignoredDiscriminatorNs, Xsi, StringComparison.Ordinal)));

        return ReadObject(reader, ref namespaceBudget, actualCaseType, options, rootInfo: null, participatingRoot: isStandardDisc, isOperationRoot: true,
            ignoredAttributeName: ignoredDiscriminatorName, ignoredAttributeNs: ignoredDiscriminatorNs, defaultElementNamespace: defaultElementNamespace, refResolver: refResolver, allowAsyncEnumerable: allowAsyncEnumerable, currentDepth: currentDepth);
    }

    private static object ReadFSharpUnion(
        CoreXmlReader reader,
        ref long? namespaceBudget,
        FSharpUnionPlan plan,
        ResolvedUnionContract resolved,
        XmlSerializerOptions options,
        string? defaultElementNamespace = null,
        XmlReferenceResolver? refResolver = null,
        string? refId = null,
        bool allowAsyncEnumerable = false,
        int currentDepth = 0)
    {
        if (resolved.Representation == XmlUnionRepresentation.Tagged)
        {
            ValidateAttributes(reader, options, allowKey: false, allowNil: true, allowRefId: refResolver is not null && refId is not null);
            if (reader.IsEmptyElement)
            {
                reader.Read();
                ThrowIfReaderFailed(reader);
                ThrowError(reader, $"F# union element '{plan.UnionType.Name}' is missing a case child element.");
            }

            reader.Read();
            ThrowIfReaderFailed(reader);

            object? result = null;
            while (reader.NodeType != CoreXmlNodeType.EndElement)
            {
                if (reader.NodeType is CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace or CoreXmlNodeType.Comment or CoreXmlNodeType.ProcessingInstruction)
                {
                    reader.Read();
                    ThrowIfReaderFailed(reader);
                    continue;
                }

                if (reader.NodeType != CoreXmlNodeType.Element)
                    ThrowError(reader, $"Unexpected content inside F# union '{plan.UnionType.Name}'.");
                if (result is not null)
                    ThrowError(reader, $"F# union '{plan.UnionType.Name}' must contain exactly one case child element.");

                if (!resolved.FSharpByName!.TryGetValue(reader.LocalName, out FSharpUnionCasePlan? casePlan))
                {
                    ThrowError(reader, $"Unknown F# union case '{{{reader.NamespaceURI}}}{reader.LocalName}' for '{plan.UnionType}'.");
                }

                string expectedCaseNs = casePlan!.NamespaceUri.Length == 0 && defaultElementNamespace is not null ? defaultElementNamespace : casePlan.NamespaceUri;
                if (!string.Equals(reader.NamespaceURI, expectedCaseNs, StringComparison.Ordinal))
                {
                    ThrowError(reader, $"Unknown F# union case '{{{reader.NamespaceURI}}}{reader.LocalName}' for '{plan.UnionType}'.");
                }

                result = ReadFSharpCaseElement(reader, ref namespaceBudget, casePlan, options, ignoredDiscriminatorName: null, ignoredDiscriminatorNs: null, defaultElementNamespace, refResolver, allowAsyncEnumerable, currentDepth + 1);
            }

            if (result is null)
                ThrowError(reader, $"F# union element '{plan.UnionType.Name}' is missing a case child element.");

            reader.Read();
            ThrowIfReaderFailed(reader);
            return result!;
        }

        // DiscriminatorAttribute
        string? token = resolved.DiscriminatorNamespace.Length > 0
            ? reader.GetAttribute(resolved.DiscriminatorAttributeName, resolved.DiscriminatorNamespace)
            : reader.GetAttribute(resolved.DiscriminatorAttributeName);
        if (string.IsNullOrEmpty(token))
            ThrowError(reader, $"F# union '{plan.UnionType}' requires discriminator attribute '{resolved.DiscriminatorAttributeName}'.");
        if (!resolved.FSharpByName!.TryGetValue(token!, out FSharpUnionCasePlan? matchedCase))
            ThrowError(reader, $"Unknown F# union case discriminator '{token}' for '{plan.UnionType}'.");

        return ReadFSharpCaseElement(reader, ref namespaceBudget, matchedCase!, options,
            resolved.DiscriminatorAttributeName, resolved.DiscriminatorNamespace, defaultElementNamespace, refResolver, allowAsyncEnumerable, currentDepth);
    }

    private static object ReadFSharpCaseElement(
        CoreXmlReader reader,
        ref long? namespaceBudget,
        FSharpUnionCasePlan casePlan,
        XmlSerializerOptions options,
        string? ignoredDiscriminatorName,
        string? ignoredDiscriminatorNs,
        string? defaultElementNamespace = null,
        XmlReferenceResolver? refResolver = null,
        bool allowAsyncEnumerable = false,
        int currentDepth = 0)
    {
        if (currentDepth >= options.MaxDepth)
            ThrowDepthExceeded(reader, options.MaxDepth);
        object?[] fieldValues = casePlan.Fields.Length == 0 ? [] : new object?[casePlan.Fields.Length];
        var seenFields = new MemberPresence(casePlan.Fields.Length);
        StringComparison nameComp = options.PropertyNameCaseInsensitive ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        if (reader.HasAttributes)
        {
            for (int i = 0; i < reader.AttributeCount; i++)
            {
                reader.MoveToAttribute(i);
                if (string.Equals(reader.NamespaceURI, Xmlns, StringComparison.Ordinal) ||
                    string.Equals(reader.NamespaceURI, XmlNamespace, StringComparison.Ordinal))
                    continue;
                if (string.Equals(reader.NamespaceURI, Xsi, StringComparison.Ordinal) &&
                    string.Equals(reader.LocalName, "nil", StringComparison.Ordinal))
                {
                    if (Scalar.ParseBoolean(reader.Value))
                        ThrowError(reader, $"F# union case '{casePlan.ClrName}' cannot carry xsi:nil=\"true\"; apply xsi:nil to the union element.");
                    continue;
                }
                if (ignoredDiscriminatorName is not null &&
                    string.Equals(reader.LocalName, ignoredDiscriminatorName, StringComparison.Ordinal) &&
                    string.Equals(reader.NamespaceURI, ignoredDiscriminatorNs ?? string.Empty, StringComparison.Ordinal))
                    continue;
                if (options.PreservesReferences && string.Equals(reader.NamespaceURI, GetReferenceNamespace(options), StringComparison.Ordinal) &&
                    string.Equals(reader.LocalName, GetReferenceIdLocalName(options), StringComparison.Ordinal))
                    continue;

                int matchedIdx = -1;
                for (int f = 0; f < casePlan.Fields.Length; f++)
                {
                    FSharpUnionFieldPlan field = casePlan.Fields[f];
                    if (field.IsAttribute &&
                        string.Equals(reader.LocalName, field.XmlName, nameComp) &&
                        string.Equals(reader.NamespaceURI, field.NamespaceUri, StringComparison.Ordinal))
                    {
                        matchedIdx = f;
                        break;
                    }
                }

                if (matchedIdx >= 0)
                {
                    if (seenFields[matchedIdx])
                        ThrowError(reader, $"Duplicate field '{casePlan.Fields[matchedIdx].XmlName}' in F# union case '{casePlan.ClrName}'.");
                    seenFields.Mark(matchedIdx);
                    fieldValues[matchedIdx] = Scalar.Parse(reader.Value, casePlan.Fields[matchedIdx].FieldType);
                }
                else if (options.UnmappedMemberHandling == XmlUnmappedMemberHandling.Disallow)
                    ThrowError(reader, $"Unmapped attribute '{{{reader.NamespaceURI}}}{reader.LocalName}' on F# union case '{casePlan.ClrName}'.");
            }
            reader.MoveToElement();
        }

        if (reader.IsEmptyElement)
        {
            reader.Read();
            ThrowIfReaderFailed(reader);
            return casePlan.Construct(fieldValues);
        }

        reader.Read();
        ThrowIfReaderFailed(reader);
        while (reader.NodeType != CoreXmlNodeType.EndElement)
        {
            if (reader.NodeType is CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace or CoreXmlNodeType.Comment or CoreXmlNodeType.ProcessingInstruction)
            {
                reader.Read();
                ThrowIfReaderFailed(reader);
                continue;
            }

            if (reader.NodeType != CoreXmlNodeType.Element)
                ThrowError(reader, $"Unexpected content inside F# union case '{casePlan.ClrName}'.");

            int matchedIdx = -1;
            for (int f = 0; f < casePlan.Fields.Length; f++)
            {
                FSharpUnionFieldPlan field = casePlan.Fields[f];
                if (!field.IsAttribute &&
                    string.Equals(reader.LocalName, field.XmlName, nameComp))
                {
                    string expectedFieldNs = field.NamespaceUri.Length == 0 && defaultElementNamespace is not null ? defaultElementNamespace : field.NamespaceUri;
                    if (string.Equals(reader.NamespaceURI, expectedFieldNs, StringComparison.Ordinal))
                    {
                        matchedIdx = f;
                        break;
                    }
                }
            }

            if (matchedIdx >= 0)
            {
                if (seenFields[matchedIdx])
                    ThrowError(reader, $"Duplicate field '{casePlan.Fields[matchedIdx].XmlName}' in F# union case '{casePlan.ClrName}'.");
                seenFields.Mark(matchedIdx);
                fieldValues[matchedIdx] = ReadElement(reader, ref namespaceBudget, casePlan.Fields[matchedIdx].FieldType, options, rootInfo: null, isOperationRoot: true, defaultElementNamespace: defaultElementNamespace, refResolver: refResolver, allowAsyncEnumerable: allowAsyncEnumerable, currentDepth: currentDepth + 1);
            }
            else if (options.UnmappedMemberHandling == XmlUnmappedMemberHandling.Disallow)
            {
                ThrowError(reader, $"Unmapped element '{{{reader.NamespaceURI}}}{reader.LocalName}' on F# union case '{casePlan.ClrName}'.");
            }
            else
            {
                SkipBounded(reader, currentDepth + 1, options.MaxDepth);
            }
        }

        reader.Read(); // consume case EndElement
        ThrowIfReaderFailed(reader);
        return casePlan.Construct(fieldValues);
    }

    // -------------------------------------------------------------------------
    // Async Streaming Union Write & Bounded Async Union Read
    // -------------------------------------------------------------------------

    private static async ValueTask WriteUnionStreamingAsync(
        CoreUtf8XmlWriter writer,
        StreamingBufferSink sink,
        object value,
        XmlTypeInfo unionInfo,
        XmlSerializerOptions options,
        HashSet<object>? active,
        int depth,
        CancellationToken cancellationToken,
        XmlReferenceResolver? refResolver = null)
    {
        // Use synchronous buffer write into the current CoreUtf8XmlWriter + threshold flush,
        // preserving exact byte-for-byte parity with WriteUnionContent across Tagged,
        // DiscriminatorAttribute, Unwrapped, and F# discriminated unions.
        bool layoutContent = false;
        bool wroteChild = false;
        WriteUnionContent(writer, value, unionInfo, options, active, depth, ref layoutContent, ref wroteChild, refResolver: refResolver);
        if (layoutContent && wroteChild) WriteLayout(writer, depth, options);
        if (sink.ShouldFlush)
        {
            await sink.FlushThresholdAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static async ValueTask<object?> DeserializeUnionFromStreamAsync(
        Stream xml,
        Type returnType,
        XmlSerializerOptions options,
        XmlTypeInfo? rootInfo,
        bool hasExplicitTypeInfo,
        XmlSerializerContext? context,
        bool allowFastDataContractRead,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        long maxBytes = options.MaxCharactersInDocument >= int.MaxValue / 4
            ? int.MaxValue
            : options.MaxCharactersInDocument * 4L;
        using var pooled = new XmlPooledBufferWriter(Math.Clamp(options.DefaultBufferSize, 1024, 64 * 1024));
        byte[] rented = ArrayPool<byte>.Shared.Rent(Math.Clamp(options.DefaultBufferSize, 1024, 64 * 1024));
        try
        {
            long total = 0;
            while (true)
            {
                int read;
                try
                {
                    read = await xml.ReadAsync(rented.AsMemory(), cancellationToken).ConfigureAwait(false);
                }
                catch (DecoderFallbackException ex) when (xml is not XmlTranscodingReadStream { IsTransport: true })
                {
                    ThrowHelper.ThrowXmlProcessingException("Invalid or truncated XML byte sequence.", ex);
                    return null;
                }
                if (read == 0) break;
                total += read;
                if (total > maxBytes)
                    ThrowHelper.ThrowXmlProcessingException("XML document exceeds maximum character limit.");
                pooled.Write(rented.AsSpan(0, read));
            }
        }
        finally
        {
            ZeroingArrayPool.Return(rented);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (xml is XmlTranscodingReadStream)
        {
            // The union replay buffer contains UTF-8 from the transcoding decoder.
            using Stream transcodeReplay = pooled.AsReadStream();
            using var text = new StreamReader(transcodeReplay, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: false);
            using CoreXmlReader decoded = options.CreateSerializerReader(text);
            return ReadRootCore(decoded, returnType, options, rootInfo, allowAsyncEnumerable: true);
        }
        if (allowFastDataContractRead && !options.IsXml11 &&
            pooled.WrittenCount > 0 && pooled.WrittenCount <= options.MaxCharactersInDocument &&
            TryDeserializeContiguousUtf8Fast(pooled.WrittenSpan, returnType, options, rootInfo, hasExplicitTypeInfo, context, out object? fastValue))
        {
            return fastValue;
        }
        using Stream replayStream = pooled.AsReadStream();
        using var utf8 = xml is XmlUtf8TransportStream ? XmlUtf8TransportStream.Borrow(replayStream) : null;
        using CoreXmlReader reader = options.CreateSerializerReader((Stream?)utf8 ?? replayStream);
        return ReadRootCore(reader, returnType, options, rootInfo, allowAsyncEnumerable: true);
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static async ValueTask<object?> DeserializeUnionFromPipeAsync(
        PipeReader pipeReader,
        Type returnType,
        XmlSerializerOptions options,
        XmlTypeInfo? rootInfo,
        bool hasExplicitTypeInfo,
        XmlSerializerContext? context,
        bool utf8Transport,
        bool allowFastDataContractRead,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        long maxBytes = options.MaxCharactersInDocument >= int.MaxValue / 4
            ? int.MaxValue
            : options.MaxCharactersInDocument * 4L;

        ReadResult first = await pipeReader.ReadAsync(cancellationToken).ConfigureAwait(false);
        ReadOnlySequence<byte> firstBuffer = first.Buffer;
        if (first.IsCanceled)
        {
            pipeReader.AdvanceTo(firstBuffer.Start);
            ThrowHelper.ThrowOperationCanceledException(cancellationToken);
        }

        bool attemptedFastOnFirst = false;
        if (allowFastDataContractRead && !options.IsXml11 && first.IsCompleted && !firstBuffer.IsEmpty)
        {
            bool fastHandled;
            object? fastValue;
            try
            {
                fastHandled = TryDeserializeCompletedPipeBufferFast(
                    in firstBuffer, returnType, options, rootInfo, hasExplicitTypeInfo, context, out fastValue, out attemptedFastOnFirst);
            }
            catch
            {
                pipeReader.AdvanceTo(firstBuffer.Start);
                throw;
            }
            if (fastHandled)
            {
                pipeReader.AdvanceTo(firstBuffer.End);
                cancellationToken.ThrowIfCancellationRequested();
                return fastValue;
            }
        }

        using var pooled = new XmlPooledBufferWriter(4096);
        long total = 0;
        ReadResult current = first;
        while (true)
        {
            ReadOnlySequence<byte> buffer = current.Buffer;
            if (current.IsCanceled)
            {
                pipeReader.AdvanceTo(buffer.Start);
                ThrowHelper.ThrowOperationCanceledException(cancellationToken);
            }

            foreach (ReadOnlyMemory<byte> segment in buffer)
            {
                total += segment.Length;
                if (total > maxBytes)
                {
                    pipeReader.AdvanceTo(buffer.Start);
                    ThrowHelper.ThrowXmlProcessingException("XML document exceeds maximum character limit.");
                }
                pooled.Write(segment.Span);
            }

            pipeReader.AdvanceTo(buffer.End);
            if (current.IsCompleted)
                break;

            current = await pipeReader.ReadAsync(cancellationToken).ConfigureAwait(false);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (allowFastDataContractRead && !attemptedFastOnFirst && !options.IsXml11 &&
            pooled.WrittenCount > 0 && pooled.WrittenCount <= options.MaxCharactersInDocument &&
            TryDeserializeContiguousUtf8Fast(pooled.WrittenSpan, returnType, options, rootInfo, hasExplicitTypeInfo, context, out object? fastAfterDrain))
        {
            return fastAfterDrain;
        }
        using Stream replayStream = pooled.AsReadStream();
        using var utf8 = utf8Transport ? XmlUtf8TransportStream.Borrow(replayStream) : null;
        using CoreXmlReader reader = options.CreateSerializerReader((Stream?)utf8 ?? replayStream);
        return ReadRootCore(reader, returnType, options, rootInfo, allowAsyncEnumerable: true);
    }
}
