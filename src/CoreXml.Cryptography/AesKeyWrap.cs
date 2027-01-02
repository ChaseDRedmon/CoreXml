using System.Buffers;
using System.Buffers.Binary;
using System.Security.Cryptography;
using CoreXml.Internal;

namespace CoreXml.Cryptography;

/// <summary>
/// Internal RFC 3394 AES Key Wrap / Unwrap implementation over BCL <see cref="Aes"/> ECB.
/// Verifies the standard integrity check value (<c>0xA6A6A6A6A6A6A6A6</c>) in constant time
/// and zeroes all intermediate buffers on exit.
/// </summary>
internal static class AesKeyWrap
{
    private const int BlockBytes = 8;
    private const int CipherBlockBytes = 16;

    // RFC 3394 §2.2.3.1 default initial value (0xA6A6A6A6A6A6A6A6).
    private static ReadOnlySpan<byte> DefaultIv => [0xA6, 0xA6, 0xA6, 0xA6, 0xA6, 0xA6, 0xA6, 0xA6];

    internal static byte[] Wrap(ReadOnlySpan<byte> kek, ReadOnlySpan<byte> keyToWrap)
    {
        ValidateKek(kek);
        if (keyToWrap.Length < CipherBlockBytes || (keyToWrap.Length & 7) != 0)
            throw new ArgumentException("Plaintext key length must be a multiple of 8 bytes and at least 16 bytes.", nameof(keyToWrap));

        byte[] output = new byte[keyToWrap.Length + BlockBytes];
        WrapCore(kek, keyToWrap, output);
        return output;
    }

    internal static void WrapCore(ReadOnlySpan<byte> kek, ReadOnlySpan<byte> keyToWrap, Span<byte> destination)
    {
        ValidateKek(kek);
        if (keyToWrap.Length < CipherBlockBytes || (keyToWrap.Length & 7) != 0)
            throw new ArgumentException("Plaintext key length must be a multiple of 8 bytes and at least 16 bytes.", nameof(keyToWrap));
        if (destination.Length < keyToWrap.Length + BlockBytes)
            throw new ArgumentException("Destination buffer is too small for wrapped key output.", nameof(destination));

        int n = keyToWrap.Length / BlockBytes;
        StackBuffer8<byte> aStorage = default;
        Span<byte> a = aStorage.AsSpan(BlockBytes);
        StackBuffer16<byte> blockStorage = default;
        Span<byte> block = blockStorage.AsSpan(CipherBlockBytes);
        StackBuffer16<byte> outBlockStorage = default;
        Span<byte> outBlock = outBlockStorage.AsSpan(CipherBlockBytes);
        byte[]? rentedR = null;
        byte[]? kekCopy = null;
        Aes? aes = null;
        StackBuffer128<byte> rStorage = default;
        Span<byte> rWork = n * BlockBytes <= 128 ? rStorage.AsSpan(n * BlockBytes) : default;

        try
        {
            if (n * BlockBytes > 128)
            {
                rentedR = ArrayPool<byte>.Shared.Rent(n * BlockBytes);
                rWork = rentedR.AsSpan(0, n * BlockBytes);
            }
            kekCopy = kek.ToArray();
            aes = Aes.Create();
            aes.Key = kekCopy;

            DefaultIv.CopyTo(a);
            keyToWrap.CopyTo(rWork);

            for (int j = 0; j <= 5; j++)
            {
                for (int i = 1; i <= n; i++)
                {
                    int rOffset = (i - 1) * BlockBytes;
                    a.CopyTo(block);
                    rWork.Slice(rOffset, BlockBytes).CopyTo(block[BlockBytes..]);
                    aes.EncryptEcb(block, outBlock, PaddingMode.None);

                    ulong t = ((ulong)n * (ulong)j) + (ulong)i;
                    ulong aVal = BinaryPrimitives.ReadUInt64BigEndian(outBlock[..BlockBytes]) ^ t;
                    BinaryPrimitives.WriteUInt64BigEndian(a, aVal);
                    outBlock[BlockBytes..].CopyTo(rWork.Slice(rOffset, BlockBytes));
                }
            }

            a.CopyTo(destination);
            rWork.CopyTo(destination[BlockBytes..]);
        }
        finally
        {
            aes?.Dispose();
            if (kekCopy is not null)
                CryptographicOperations.ZeroMemory(kekCopy);
            CryptographicOperations.ZeroMemory(a);
            CryptographicOperations.ZeroMemory(block);
            CryptographicOperations.ZeroMemory(outBlock);
            if (rentedR is not null)
                ZeroingArrayPool.Return(rentedR);
            else if (!rWork.IsEmpty)
                CryptographicOperations.ZeroMemory(rWork);
        }
    }

    internal static bool TryUnwrap(ReadOnlySpan<byte> kek, ReadOnlySpan<byte> wrappedKey, Span<byte> destination, out int bytesWritten)
    {
        bytesWritten = 0;
        ValidateKek(kek);
        if (wrappedKey.Length < CipherBlockBytes + BlockBytes || (wrappedKey.Length & 7) != 0)
            return false;

        int plaintextLen = wrappedKey.Length - BlockBytes;
        if (destination.Length < plaintextLen)
            return false;

        int n = plaintextLen / BlockBytes;
        StackBuffer8<byte> aStorage = default;
        Span<byte> a = aStorage.AsSpan(BlockBytes);
        StackBuffer16<byte> blockStorage = default;
        Span<byte> block = blockStorage.AsSpan(CipherBlockBytes);
        StackBuffer16<byte> outBlockStorage = default;
        Span<byte> outBlock = outBlockStorage.AsSpan(CipherBlockBytes);
        byte[]? rentedR = null;
        byte[]? kekCopy = null;
        Aes? aes = null;
        StackBuffer128<byte> rStorage = default;
        Span<byte> rWork = plaintextLen <= 128 ? rStorage.AsSpan(plaintextLen) : default;

        try
        {
            if (plaintextLen > 128)
            {
                rentedR = ArrayPool<byte>.Shared.Rent(plaintextLen);
                rWork = rentedR.AsSpan(0, plaintextLen);
            }
            kekCopy = kek.ToArray();
            aes = Aes.Create();
            aes.Key = kekCopy;

            wrappedKey[..BlockBytes].CopyTo(a);
            wrappedKey[BlockBytes..].CopyTo(rWork);

            for (int j = 5; j >= 0; j--)
            {
                for (int i = n; i >= 1; i--)
                {
                    int rOffset = (i - 1) * BlockBytes;
                    ulong t = ((ulong)n * (ulong)j) + (ulong)i;
                    ulong aXorT = BinaryPrimitives.ReadUInt64BigEndian(a) ^ t;
                    BinaryPrimitives.WriteUInt64BigEndian(block[..BlockBytes], aXorT);
                    rWork.Slice(rOffset, BlockBytes).CopyTo(block[BlockBytes..]);

                    aes.DecryptEcb(block, outBlock, PaddingMode.None);
                    outBlock[..BlockBytes].CopyTo(a);
                    outBlock[BlockBytes..].CopyTo(rWork.Slice(rOffset, BlockBytes));
                }
            }

            if (!CryptographicOperations.FixedTimeEquals(a, DefaultIv))
            {
                CryptographicOperations.ZeroMemory(destination[..plaintextLen]);
                return false;
            }

            rWork.CopyTo(destination);
            bytesWritten = plaintextLen;
            return true;
        }
        finally
        {
            aes?.Dispose();
            if (kekCopy is not null)
                CryptographicOperations.ZeroMemory(kekCopy);
            CryptographicOperations.ZeroMemory(a);
            CryptographicOperations.ZeroMemory(block);
            CryptographicOperations.ZeroMemory(outBlock);
            if (rentedR is not null)
                ZeroingArrayPool.Return(rentedR);
            else if (!rWork.IsEmpty)
                CryptographicOperations.ZeroMemory(rWork);
        }
    }

    private static void ValidateKek(ReadOnlySpan<byte> kek)
    {
        if (kek.Length is not (16 or 24 or 32))
            throw new ArgumentException("AES Key Wrap KEK length must be 16, 24, or 32 bytes.", nameof(kek));
    }
}
