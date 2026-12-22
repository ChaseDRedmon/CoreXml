using System.Runtime.CompilerServices;

namespace CoreXml.Internal.Platform;

internal static partial class StreamCompat
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static partial bool IsDirectMemoryWriteStream(Stream stream) =>
        stream.GetType() == typeof(MemoryStream);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static partial bool IsDirectMemoryReadStream(Stream stream) =>
        stream.GetType() == typeof(MemoryStream);
}
