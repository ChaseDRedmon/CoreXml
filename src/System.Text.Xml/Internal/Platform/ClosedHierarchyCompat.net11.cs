using System.Reflection;
using System.Runtime.CompilerServices;

namespace System.Text.Xml.Internal.Platform;

internal static partial class ClosedHierarchyCompat
{
    internal static partial bool TryGetClosedDerivedTypes(Type type, out Type[]? derivedTypes)
    {
        derivedTypes = null;
        Type target = type.IsGenericType ? type.GetGenericTypeDefinition() : type;
        IList<CustomAttributeData> attrs = CustomAttributeData.GetCustomAttributes(target);
        for (int i = 0; i < attrs.Count; i++)
        {
            CustomAttributeData cad = attrs[i];
            if (cad.AttributeType != typeof(IsClosedTypeAttribute))
                continue;

            derivedTypes = ExtractDerivedTypes(cad);
            return true;
        }

        return false;
    }

    private static Type[]? ExtractDerivedTypes(CustomAttributeData attributeData)
    {
        foreach (CustomAttributeNamedArgument arg in attributeData.NamedArguments)
        {
            if (!string.Equals(arg.MemberName, nameof(IsClosedTypeAttribute.DerivedTypes), StringComparison.Ordinal))
                continue;

            object? val = arg.TypedValue.Value;
            if (val is Type[] typeArray)
            {
                for (int i = 0; i < typeArray.Length; i++)
                {
                    if (typeArray[i] is null)
                        return null;
                }
                return typeArray;
            }

            if (val is IList<CustomAttributeTypedArgument> list)
            {
                var result = new Type[list.Count];
                for (int i = 0; i < list.Count; i++)
                {
                    if (list[i].Value is not Type t)
                        return null;
                    result[i] = t;
                }
                return result;
            }

            return null;
        }

        return Type.EmptyTypes;
    }
}
