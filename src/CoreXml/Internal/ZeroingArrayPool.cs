using System.Buffers;
using System.ComponentModel;

namespace CoreXml.Internal;

/// <summary>
/// Compatibility forwarding shim for <see cref="XmlZeroingArrayPool"/> that zeroes pooled
/// <see cref="byte"/> and <see cref="char"/> arrays with
/// <see cref="System.Security.Cryptography.CryptographicOperations.ZeroMemory"/> before returning
/// them to an <see cref="ArrayPool{T}"/>.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class ZeroingArrayPool
{
    /// <summary>
    /// Zeroes <paramref name="array"/> with <see cref="System.Security.Cryptography.CryptographicOperations.ZeroMemory"/> and
    /// returns it to <see cref="ArrayPool{T}.Shared"/>.
    /// </summary>
    public static void Return(byte[] array) => XmlZeroingArrayPool.Return(array);

    /// <summary>
    /// Zeroes <paramref name="array"/> with <see cref="System.Security.Cryptography.CryptographicOperations.ZeroMemory"/> and
    /// returns it to <paramref name="pool"/>.
    /// </summary>
    public static void Return(byte[] array, ArrayPool<byte> pool) => XmlZeroingArrayPool.Return(array, pool);

    /// <summary>
    /// Zeroes <paramref name="array"/> with <see cref="System.Security.Cryptography.CryptographicOperations.ZeroMemory"/> and
    /// returns it to <see cref="ArrayPool{T}.Shared"/>.
    /// </summary>
    public static void Return(char[] array) => XmlZeroingArrayPool.Return(array);

    /// <summary>
    /// Zeroes <paramref name="array"/> with <see cref="System.Security.Cryptography.CryptographicOperations.ZeroMemory"/> and
    /// returns it to <paramref name="pool"/>.
    /// </summary>
    public static void Return(char[] array, ArrayPool<char> pool) => XmlZeroingArrayPool.Return(array, pool);

    internal static void Return(byte[] array, bool zeroBuffersOnDispose) =>
        XmlZeroingArrayPool.Return(array, zeroBuffersOnDispose);

    internal static void Return(byte[] array, ArrayPool<byte> pool, bool zeroBuffersOnDispose) =>
        XmlZeroingArrayPool.Return(array, pool, zeroBuffersOnDispose);
}
