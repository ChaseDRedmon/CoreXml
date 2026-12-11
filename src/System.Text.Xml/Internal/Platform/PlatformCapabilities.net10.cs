using System.Runtime.CompilerServices;

namespace System.Text.Xml.Internal.Platform;

internal static partial class PlatformCapabilities
{
    internal static partial bool IsNet11OrGreater
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static partial string GetTargetFrameworkProfile() => "net10.0";
}
