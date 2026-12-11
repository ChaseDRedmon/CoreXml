using System.Runtime.CompilerServices;

namespace System.Text.Xml.Internal.Platform;

internal static partial class UnionCompat
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static partial bool IsCSharpUnionType(Type type)
    {
        _ = type;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static partial bool ImplementsIUnion(Type type)
    {
        _ = type;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static partial bool TryDeconstructIUnion(object unionValue, out object? caseValue)
    {
        _ = unionValue;
        caseValue = null;
        return false;
    }
}
