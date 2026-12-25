using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;

namespace CoreXml;

public static partial class XmlSerializer
{
    internal const string ReferenceIdLocalName = "id";
    internal const string ReferenceRefLocalName = "ref";
    internal const string DefaultReferencePrefix = "z";

    internal static XmlReferenceResolver? CreateReferenceResolver(XmlSerializerOptions options)
    {
        if (!options.PreservesReferences)
            return null;
        XmlReferenceResolver? resolver = options.ReferenceHandler!.CreateResolver(options);
        if (resolver is null)
            ThrowHelper.ThrowInvalidOperationException("XmlReferenceHandler.CreateResolver() returned null.");
        return resolver;
    }

    internal static bool ShouldTrackReference(Type actualType, XmlTypeInfo? typeInfo, XmlSerializerOptions options)
    {
        if (actualType.IsValueType || Scalar.IsSupported(actualType))
            return false;
        if (options.ReferenceHandler is { TrackOnlyIsReferenceTypes: true })
        {
            if (typeInfo is not null && typeInfo.Type == actualType)
                return typeInfo.IsReference;
            if (options.GetCollection(actualType).ItemType is not null)
                return false;
            if (options.TryGetTypeInfoCore(actualType, out XmlTypeInfo? resolved))
                return resolved.IsReference;
            return false;
        }
        return true;
    }

    internal static string GetReferenceNamespace(XmlSerializerOptions options) =>
        options.ReferenceHandler?.ReferenceAttributeNamespace ?? XmlReferenceHandler.ReferenceNamespace;

    internal static string GetReferenceIdLocalName(XmlSerializerOptions options) =>
        options.ReferenceHandler?.IdAttributeLocalName ?? ReferenceIdLocalName;

    internal static string GetReferenceRefLocalName(XmlSerializerOptions options) =>
        options.ReferenceHandler?.RefAttributeLocalName ?? ReferenceRefLocalName;

    internal static bool IsReferenceAttribute(string localName, string namespaceUri, XmlSerializerOptions options)
    {
        if (!options.PreservesReferences)
            return false;
        string refNs = GetReferenceNamespace(options);
        if (!string.Equals(namespaceUri, refNs, StringComparison.Ordinal))
            return false;
        return string.Equals(localName, GetReferenceIdLocalName(options), StringComparison.Ordinal) ||
               string.Equals(localName, GetReferenceRefLocalName(options), StringComparison.Ordinal);
    }

    internal static string GetValidatedReferenceId(XmlReferenceResolver resolver, object value, out bool alreadyExists)
    {
        string id = resolver.GetReference(value, out alreadyExists);
        if (string.IsNullOrWhiteSpace(id))
            ThrowHelper.ThrowXmlProcessingException("XmlReferenceResolver.GetReference returned an empty or whitespace reference id.");
        return id;
    }

    internal static void WriteReferenceAttribute(
        CoreXmlWriter writer,
        XmlSerializerOptions options,
        bool isRef,
        string value,
        XmlSerializerNamespaces? optionsNs = null,
        XmlSerializerNamespaces? overrideNs = null,
        List<KeyValuePair<string, string>>? instanceNs = null)
    {
        string refNs = GetReferenceNamespace(options);
        string localName = isRef ? GetReferenceRefLocalName(options) : GetReferenceIdLocalName(options);
        string? existingPrefix = writer.LookupPrefix(refNs);
        if (!string.IsNullOrEmpty(existingPrefix))
        {
            writer.WriteAttributeString(existingPrefix, localName, refNs, value);
            return;
        }

        string? prefix = IsDefaultReferencePrefixTaken(writer, refNs, optionsNs, overrideNs, instanceNs)
            ? null
            : DefaultReferencePrefix;
        writer.WriteAttributeString(prefix, localName, refNs, value);
    }

    private static bool IsDefaultReferencePrefixTaken(
        CoreXmlWriter writer,
        string refNs,
        XmlSerializerNamespaces? optionsNs,
        XmlSerializerNamespaces? overrideNs,
        List<KeyValuePair<string, string>>? instanceNs)
    {
        if (writer is Internal.Writer.CoreUtf8XmlWriter utf8Writer &&
            utf8Writer.TryLookupActiveNamespace(DefaultReferencePrefix, out string? activeNs) &&
            !string.Equals(activeNs, refNs, StringComparison.Ordinal))
            return true;
        if (overrideNs is not null && overrideNs.TryGetNamespace(DefaultReferencePrefix, out string? ovNs) &&
            !string.Equals(ovNs, refNs, StringComparison.Ordinal))
            return true;
        if (optionsNs is not null && optionsNs.TryGetNamespace(DefaultReferencePrefix, out string? optNs) &&
            !string.Equals(optNs, refNs, StringComparison.Ordinal))
            return true;
        if (instanceNs is not null)
        {
            for (int i = 0; i < instanceNs.Count; i++)
            {
                if (string.Equals(instanceNs[i].Key, DefaultReferencePrefix, StringComparison.Ordinal) &&
                    !string.Equals(instanceNs[i].Value, refNs, StringComparison.Ordinal))
                    return true;
            }
        }
        return false;
    }

    internal static bool TryReadReferenceAttributes(
        CoreXmlReader reader,
        XmlSerializerOptions options,
        out string? refId,
        out string? refTarget)
    {
        refId = null;
        refTarget = null;
        if (!options.PreservesReferences)
            return false;

        string refNs = GetReferenceNamespace(options);
        refId = reader.GetAttribute(GetReferenceIdLocalName(options), refNs);
        refTarget = reader.GetAttribute(GetReferenceRefLocalName(options), refNs);

        if (refId is not null && refTarget is not null)
            ThrowError(reader, "An XML element cannot specify both reference id and ref attributes.");
        if (refId is not null && string.IsNullOrWhiteSpace(refId))
            ThrowError(reader, "XML reference id attribute cannot be empty or whitespace.");
        if (refTarget is not null && string.IsNullOrWhiteSpace(refTarget))
            ThrowError(reader, "XML reference ref attribute cannot be empty or whitespace.");

        return refId is not null || refTarget is not null;
    }

    internal static object ResolveAndValidateReferenceElement(
        CoreXmlReader reader,
        string refTarget,
        Type expectedType,
        XmlSerializerOptions options,
        XmlTypeInfo? rootInfo,
        XmlReferenceResolver resolver,
        bool isCollectionOrDictionary)
    {
        // Reference element must have ONLY the z:ref attribute (plus xmlns declarations) and no content.
        if (reader.MoveToFirstAttribute())
        {
            do
            {
                if (string.Equals(reader.NamespaceURI, Xmlns, StringComparison.Ordinal)) continue;
                if (string.Equals(reader.LocalName, GetReferenceRefLocalName(options), StringComparison.Ordinal) &&
                    string.Equals(reader.NamespaceURI, GetReferenceNamespace(options), StringComparison.Ordinal))
                    continue;
                if (options.ReferenceHandler is { AllowNilWithRefAttribute: true } &&
                    string.Equals(reader.LocalName, "nil", StringComparison.Ordinal) &&
                    string.Equals(reader.NamespaceURI, Xsi, StringComparison.Ordinal) &&
                    Scalar.ParseBoolean(reader.Value))
                    continue;
                ThrowError(reader, $"XML reference element cannot carry additional attribute '{reader.Name}'.");
            }
            while (reader.MoveToNextAttribute());
            reader.MoveToElement();
        }

        // Consume empty element or whitespace/comment/PI-only element content.
        if (reader.IsEmptyElement)
        {
            reader.Read();
            ThrowIfReaderFailed(reader);
        }
        else
        {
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
                if (reader.NodeType == CoreXmlNodeType.Text && IsXmlWhitespaceOrEmpty(reader.Value))
                {
                    reader.Read();
                    ThrowIfReaderFailed(reader);
                    continue;
                }
                ThrowError(reader, "XML reference element cannot contain child elements or text content.");
            }
            reader.Read();
            ThrowIfReaderFailed(reader);
        }

        object? resolved;
        try
        {
            resolved = resolver.ResolveReference(refTarget);
        }
        catch (XmlProcessingException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw Error(reader, "Failed to resolve XML reference.", ex);
        }

        if (resolved is null)
            ThrowError(reader, "Unresolved XML reference id.");

        ValidateResolvedReferenceType(reader, resolved, expectedType, options, rootInfo, isCollectionOrDictionary);
        return resolved;
    }

    private static void ValidateResolvedReferenceType(
        CoreXmlReader reader,
        object resolved,
        Type expectedType,
        XmlSerializerOptions options,
        XmlTypeInfo? rootInfo,
        bool isCollectionOrDictionary)
    {
        Type actualExpected = Nullable.GetUnderlyingType(expectedType) ?? expectedType;
        Type runtimeType = resolved.GetType();

        if (!actualExpected.IsInstanceOfType(resolved))
            ThrowError(reader, $"Resolved XML reference type '{runtimeType}' is not assignable to '{actualExpected}'.");

        if (isCollectionOrDictionary)
            return;

        if (runtimeType == actualExpected)
            return;

        // Enforce strict polymorphic/union allowlist: an unregistered derived type serialized via a concrete
        // property must not smuggle into a polymorphic or concrete base slot via z:ref.
        XmlTypeInfo? expectedInfo = rootInfo is not null && (rootInfo.Type == expectedType || rootInfo.Type == actualExpected)
            ? rootInfo
            : options.TryGetTypeInfoCore(actualExpected, out XmlTypeInfo? resolvedInfo)
                ? resolvedInfo
                : null;

        if (expectedInfo is { IsUnion: true })
            return;

        if (options.UsesNestedDiscriminator && expectedInfo is not null && expectedInfo.PolymorphicBase is not null && expectedInfo.DerivedTypes is { Count: > 0 } derivedTypes)
        {
            foreach (XmlTypeInfo derived in derivedTypes.Values)
            {
                if (derived.Type == runtimeType)
                    return;
            }
        }

        ThrowError(reader, $"Resolved XML reference runtime type '{runtimeType}' is not allowlisted for '{actualExpected}'.");
    }

    internal static void AddReferenceChecked(CoreXmlReader reader, XmlReferenceResolver? resolver, string? refId, object instance)
    {
        if (resolver is null || refId is null)
            return;
        try
        {
            resolver.AddReference(refId, instance);
        }
        catch (XmlProcessingException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw Error(reader, "Failed to register XML reference.", ex);
        }
    }

    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Collection set classification checks standard generic set interfaces only when reference preservation is active.")]
    internal static bool TryClassifyHashedOrOrderedCollection(Type collectionType, out bool requiresComparison)
    {
        requiresComparison = false;
        for (Type? cur = collectionType; cur is not null && cur != typeof(object); cur = cur.BaseType)
        {
            if (cur.IsGenericType)
            {
                Type def = cur.GetGenericTypeDefinition();
                if (def == typeof(SortedSet<>) || def == typeof(ImmutableSortedSet<>))
                {
                    requiresComparison = true;
                    return true;
                }
                if (def == typeof(HashSet<>) || def == typeof(ImmutableHashSet<>))
                    return true;
            }
        }

        if (collectionType.IsInterface && collectionType.IsGenericType)
        {
            Type def = collectionType.GetGenericTypeDefinition();
            if (def == typeof(ISet<>) || def == typeof(IReadOnlySet<>) || def == typeof(IImmutableSet<>))
                return true;
        }

        foreach (Type iface in collectionType.GetInterfaces())
        {
            if (iface.IsGenericType)
            {
                Type idef = iface.GetGenericTypeDefinition();
                if (idef == typeof(ISet<>) || idef == typeof(IReadOnlySet<>) || idef == typeof(IImmutableSet<>))
                    return true;
            }
        }

        return false;
    }

    internal static bool TryClassifyHashedOrOrderedCollection(Type declaredType, Type builderType, out bool requiresComparison)
    {
        bool isDeclared = TryClassifyHashedOrOrderedCollection(declaredType, out bool reqDeclared);
        bool reqBuilder = false;
        bool isBuilder = builderType != declaredType && TryClassifyHashedOrOrderedCollection(builderType, out reqBuilder);
        requiresComparison = reqDeclared || reqBuilder;
        return isDeclared || isBuilder;
    }

    internal static bool IsOrderedDictionaryType(Type dictionaryType)
    {
        for (Type? cur = dictionaryType; cur is not null && cur != typeof(object); cur = cur.BaseType)
        {
            if (cur.IsGenericType)
            {
                Type def = cur.GetGenericTypeDefinition();
                if (def == typeof(SortedDictionary<,>) ||
                    def == typeof(SortedList<,>) ||
                    def == typeof(ImmutableSortedDictionary<,>))
                {
                    return true;
                }
            }
        }
        return false;
    }

    internal static void ValidateHashedOrOrderedKeyOrElement(
        CoreXmlReader reader,
        XmlReferenceResolver? resolver,
        object? candidate,
        bool requiresComparison,
        XmlSerializerOptions? options = null)
    {
        if (resolver is null || candidate is null)
            return;
        try
        {
            resolver.ValidateHashedOrOrderedKeyOrElement(candidate, requiresComparison, options);
        }
        catch (XmlProcessingException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw Error(reader, "Failed to validate hashed or ordered collection key or element.", ex);
        }
    }
}
