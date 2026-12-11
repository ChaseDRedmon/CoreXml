namespace System.Text.Xml.Internal.Platform;

/// <summary>
/// Platform-isolated shim for C# 15 / .NET 11 closed type hierarchy metadata
/// (<c>System.Runtime.CompilerServices.IsClosedTypeAttribute</c>).
/// </summary>
internal static partial class ClosedHierarchyCompat
{
    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="type"/> (or its open generic definition)
    /// carries <c>System.Runtime.CompilerServices.IsClosedTypeAttribute</c> and extracts the
    /// compiler-declared direct derived types without instantiating any custom attributes.
    /// </summary>
    internal static partial bool TryGetClosedDerivedTypes(Type type, out Type[]? derivedTypes);
}
