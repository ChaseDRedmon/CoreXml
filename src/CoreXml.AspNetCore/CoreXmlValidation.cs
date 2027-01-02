using CoreXml.Serialization;

namespace CoreXml.AspNetCore;

internal static class CoreXmlValidation
{
    internal static XmlSerializerContext? ResolveContext(CoreXmlOptions? options, XmlSerializerOptions serializerOptions)
    {
        if (options?.SerializerContext is { } explicitContext)
        {
            return explicitContext;
        }

        if (serializerOptions.TypeInfoResolver is XmlSerializerContext implicitContext
            && ReferenceEquals(serializerOptions, implicitContext.Options))
        {
            return implicitContext;
        }

        return null;
    }

    internal static bool IsValidRootType(Type type) => XmlSerializerOptions.IsValidRootType(type);
}
