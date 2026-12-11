namespace System.Text.Xml.Internal.Platform;

/// <summary>
/// Compile-time target framework capability flags resolved via file-suffixed TFM partials
/// (<c>*.net10.cs</c> / <c>*.net11.cs</c>) so shared code stays free of <c>#if NET*</c>
/// preprocessor directives while preserving RyuJIT and NativeAOT constant folding without
/// triggering C# <c>CS0162</c> unreachable-code warnings on callers.
/// </summary>
internal static partial class PlatformCapabilities
{
    internal static partial bool IsNet11OrGreater { get; }

    internal static partial string GetTargetFrameworkProfile();
}
