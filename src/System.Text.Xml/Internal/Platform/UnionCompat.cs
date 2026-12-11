namespace System.Text.Xml.Internal.Platform;

/// <summary>
/// Target-framework-specific C# 15 union runtime detection and <c>IUnion</c> deconstruction
/// routed via file-suffixed partials (<c>*.net10.cs</c> / <c>*.net11.cs</c>).
/// </summary>
internal static partial class UnionCompat
{
    internal static partial bool IsCSharpUnionType(Type type);

    internal static partial bool ImplementsIUnion(Type type);

    internal static partial bool TryDeconstructIUnion(object unionValue, out object? caseValue);
}
