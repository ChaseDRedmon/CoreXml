using System.Runtime.CompilerServices;

namespace System.Text.Xml.Internal.Platform;

internal static partial class UnionCompat
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static partial bool IsCSharpUnionType(Type type) =>
        type.IsDefined(typeof(UnionAttribute), inherit: false);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static partial bool ImplementsIUnion(Type type) =>
        typeof(IUnion).IsAssignableFrom(type);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static partial bool TryDeconstructIUnion(object unionValue, out object? caseValue)
    {
        if (unionValue is IUnion union)
        {
            caseValue = union.Value;
            return true;
        }

        caseValue = null;
        return false;
    }
}
