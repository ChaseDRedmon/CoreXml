using System.Text.Xml.Serialization;

namespace System.Text.Xml.AspNetCore;

internal static class SystemTextXmlValidation
{
    internal static XmlSerializerContext? ResolveContext(SystemTextXmlOptions? options, XmlSerializerOptions serializerOptions)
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

    internal static bool IsValidRootType(Type type) =>
        type != typeof(void)
        && !type.IsByRef
        && !type.IsPointer
        && !type.IsByRefLike
        && !type.IsFunctionPointer
        && !type.ContainsGenericParameters;
}
