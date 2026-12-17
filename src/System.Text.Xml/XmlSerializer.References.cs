using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;

namespace System.Text.Xml;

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

    internal static bool ShouldTrackReference(Type actualType) =>
        !actualType.IsValueType && !Scalar.IsSupported(actualType);

    internal static string GetValidatedReferenceId(XmlReferenceResolver resolver, object value, out bool alreadyExists)
    {
        string id = resolver.GetReference(value, out alreadyExists);
        if (string.IsNullOrWhiteSpace(id))
            ThrowHelper.ThrowXmlProcessingException("XmlReferenceResolver.GetReference returned an empty or whitespace reference id.");
        return id;
    }

    internal static void WriteReferenceAttribute(
        CoreXmlWriter writer,
        string localName,
        string value,
        XmlSerializerNamespaces? optionsNs = null,
        XmlSerializerNamespaces? overrideNs = null,
        List<KeyValuePair<string, string>>? instanceNs = null)
    {
        string? existingPrefix = writer.LookupPrefix(XmlReferenceHandler.ReferenceNamespace);
        if (!string.IsNullOrEmpty(existingPrefix))
        {
            writer.WriteAttributeString(existingPrefix, localName, XmlReferenceHandler.ReferenceNamespace, value);
            return;
        }

        string? prefix = IsDefaultReferencePrefixTaken(writer, optionsNs, overrideNs, instanceNs)
            ? null
            : DefaultReferencePrefix;
        writer.WriteAttributeString(prefix, localName, XmlReferenceHandler.ReferenceNamespace, value);
    }

    private static bool IsDefaultReferencePrefixTaken(
        CoreXmlWriter writer,
        XmlSerializerNamespaces? optionsNs,
        XmlSerializerNamespaces? overrideNs,
        List<KeyValuePair<string, string>>? instanceNs)
    {
        if (writer is Internal.Writer.CoreUtf8XmlWriter utf8Writer &&
            utf8Writer.TryLookupActiveNamespace(DefaultReferencePrefix, out string? activeNs) &&
            !string.Equals(activeNs, XmlReferenceHandler.ReferenceNamespace, StringComparison.Ordinal))
            return true;
        if (overrideNs is not null && overrideNs.TryGetNamespace(DefaultReferencePrefix, out string? ovNs) &&
            !string.Equals(ovNs, XmlReferenceHandler.ReferenceNamespace, StringComparison.Ordinal))
            return true;
        if (optionsNs is not null && optionsNs.TryGetNamespace(DefaultReferencePrefix, out string? optNs) &&
            !string.Equals(optNs, XmlReferenceHandler.ReferenceNamespace, StringComparison.Ordinal))
            return true;
        if (instanceNs is not null)
        {
            for (int i = 0; i < instanceNs.Count; i++)
            {
                if (string.Equals(instanceNs[i].Key, DefaultReferencePrefix, StringComparison.Ordinal) &&
                    !string.Equals(instanceNs[i].Value, XmlReferenceHandler.ReferenceNamespace, StringComparison.Ordinal))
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

        refId = reader.GetAttribute(ReferenceIdLocalName, XmlReferenceHandler.ReferenceNamespace);
        refTarget = reader.GetAttribute(ReferenceRefLocalName, XmlReferenceHandler.ReferenceNamespace);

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
                if (string.Equals(reader.LocalName, ReferenceRefLocalName, StringComparison.Ordinal) &&
                    string.Equals(reader.NamespaceURI, XmlReferenceHandler.ReferenceNamespace, StringComparison.Ordinal))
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
            throw Error(reader, $"Failed to resolve XML reference '{refTarget}': {ex.Message}", ex);
        }

        if (resolved is null)
            ThrowError(reader, $"Unresolved XML reference id '{refTarget}'.");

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
            throw Error(reader, $"Failed to register XML reference '{refId}': {ex.Message}", ex);
        }
    }
}
