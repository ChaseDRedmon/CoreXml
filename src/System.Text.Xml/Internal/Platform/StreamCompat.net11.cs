using System.Runtime.CompilerServices;

namespace System.Text.Xml.Internal.Platform;

internal static partial class StreamCompat
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static partial bool IsDirectMemoryWriteStream(Stream stream)
    {
        Type streamType = stream.GetType();
        return streamType == typeof(MemoryStream) || streamType == typeof(WritableMemoryStream);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static partial bool IsDirectMemoryReadStream(Stream stream)
    {
        Type streamType = stream.GetType();
        return streamType == typeof(MemoryStream) ||
               streamType == typeof(ReadOnlyMemoryStream) ||
               streamType == typeof(WritableMemoryStream);
    }
}
