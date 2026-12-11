namespace System.Text.Xml.Internal.Platform;

internal static partial class ClosedHierarchyCompat
{
    internal static partial bool TryGetClosedDerivedTypes(Type type, out Type[]? derivedTypes)
    {
        derivedTypes = null;
        return false;
    }
}
