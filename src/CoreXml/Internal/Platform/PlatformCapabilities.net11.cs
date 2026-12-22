using System.Runtime.CompilerServices;

namespace CoreXml.Internal.Platform;

internal static partial class PlatformCapabilities
{
    internal static partial bool IsNet11OrGreater
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static partial string GetTargetFrameworkProfile() => "net11.0";
}
