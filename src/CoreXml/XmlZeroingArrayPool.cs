using System.Buffers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace CoreXml;

/// <summary>
/// Centralized helper that zeroes pooled <see cref="byte"/> and <see cref="char"/> arrays with
/// <see cref="CryptographicOperations.ZeroMemory"/> before returning them to an
/// <see cref="ArrayPool{T}"/> with <c>clearArray: false</c>.
/// </summary>
/// <remarks>
/// Clearing before <see cref="ArrayPool{T}.Return"/> defeats dead-store elimination guarantees,
/// ensures oversized arrays above a pool's maximum bucket size are still wiped before being dropped,
/// and avoids redundant double-clearing when callers also guard sensitive buffers.
/// </remarks>
public static class XmlZeroingArrayPool
{
    /// <summary>
    /// Zeroes <paramref name="array"/> with <see cref="CryptographicOperations.ZeroMemory"/> and
    /// returns it to <see cref="ArrayPool{T}.Shared"/>.
    /// </summary>
    /// <param name="array">The pooled byte array to zero and return.</param>
    public static void Return(byte[] array) => Return(array, ArrayPool<byte>.Shared);

    /// <summary>
    /// Zeroes <paramref name="array"/> with <see cref="CryptographicOperations.ZeroMemory"/> and
    /// returns it to <paramref name="pool"/>.
    /// </summary>
    /// <param name="array">The pooled byte array to zero and return.</param>
    /// <param name="pool">The pool to which <paramref name="array"/> is returned.</param>
    public static void Return(byte[] array, ArrayPool<byte> pool)
    {
        ArgumentNullException.ThrowIfNull(array);
        ArgumentNullException.ThrowIfNull(pool);
        if (array.Length > 0)
            CryptographicOperations.ZeroMemory(array);
        pool.Return(array, clearArray: false);
    }

    /// <summary>
    /// Zeroes <paramref name="array"/> with <see cref="CryptographicOperations.ZeroMemory"/> and
    /// returns it to <see cref="ArrayPool{T}.Shared"/>.
    /// </summary>
    /// <param name="array">The pooled character array to zero and return.</param>
    public static void Return(char[] array) => Return(array, ArrayPool<char>.Shared);

    /// <summary>
    /// Zeroes <paramref name="array"/> with <see cref="CryptographicOperations.ZeroMemory"/> and
    /// returns it to <paramref name="pool"/>.
    /// </summary>
    /// <param name="array">The pooled character array to zero and return.</param>
    /// <param name="pool">The pool to which <paramref name="array"/> is returned.</param>
    public static void Return(char[] array, ArrayPool<char> pool)
    {
        ArgumentNullException.ThrowIfNull(array);
        ArgumentNullException.ThrowIfNull(pool);
        if (array.Length > 0)
            CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(array.AsSpan()));
        pool.Return(array, clearArray: false);
    }

    internal static void Return(byte[] array, bool zeroBuffersOnDispose) =>
        Return(array, ArrayPool<byte>.Shared, zeroBuffersOnDispose);

    internal static void Return(byte[] array, ArrayPool<byte> pool, bool zeroBuffersOnDispose)
    {
        ArgumentNullException.ThrowIfNull(array);
        ArgumentNullException.ThrowIfNull(pool);
        if (zeroBuffersOnDispose && array.Length > 0)
            CryptographicOperations.ZeroMemory(array);
        pool.Return(array, clearArray: false);
    }
}
