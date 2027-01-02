using System.Buffers;
using CoreXml.Internal;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

[TestFixture]
public sealed class XmlZeroingArrayPoolTests
{
    [Test]
    public void Return_ByteArray_ZeroesFullBufferBeforePoolReturnWithClearArrayFalse()
    {
        var pool = new TrackingBytePool();
        byte[] rented = pool.Rent(256);
        rented.AsSpan().Fill(0xA5);

        XmlZeroingArrayPool.Return(rented, pool);

        pool.LastClearArray.ShouldBe(false);
        pool.LastWasZeroedOnEntry.ShouldBe(true);
        rented.AsSpan().IndexOfAnyExcept((byte)0).ShouldBe(-1);
    }

    [Test]
    public void Return_CharArray_ZeroesFullBufferBeforePoolReturnWithClearArrayFalse()
    {
        var pool = new TrackingCharPool();
        char[] rented = pool.Rent(256);
        rented.AsSpan().Fill('Z');

        XmlZeroingArrayPool.Return(rented, pool);

        pool.LastClearArray.ShouldBe(false);
        pool.LastWasZeroedOnEntry.ShouldBe(true);
        rented.AsSpan().IndexOfAnyExcept('\0').ShouldBe(-1);
    }

    [Test]
    public void Return_OversizedByteAndCharArrays_StillZeroedWhenDroppedByPool()
    {
        ArrayPool<byte> smallBytePool = ArrayPool<byte>.Create(maxArrayLength: 512, maxArraysPerBucket: 2);
        byte[] oversizedBytes = smallBytePool.Rent(2048);
        oversizedBytes.AsSpan().Fill(0x5C);

        XmlZeroingArrayPool.Return(oversizedBytes, smallBytePool);
        oversizedBytes.AsSpan().IndexOfAnyExcept((byte)0).ShouldBe(-1);

        ArrayPool<char> smallCharPool = ArrayPool<char>.Create(maxArrayLength: 512, maxArraysPerBucket: 2);
        char[] oversizedChars = smallCharPool.Rent(2048);
        oversizedChars.AsSpan().Fill('Q');

        XmlZeroingArrayPool.Return(oversizedChars, smallCharPool);
        oversizedChars.AsSpan().IndexOfAnyExcept('\0').ShouldBe(-1);
    }

    [Test]
    public void Return_SharedPoolAndEmptyAndNullArguments_BehaveAsContracted()
    {
        Should.Throw<ArgumentNullException>(() => XmlZeroingArrayPool.Return((byte[])null!));
        Should.Throw<ArgumentNullException>(() => XmlZeroingArrayPool.Return((byte[])null!, ArrayPool<byte>.Shared));
        Should.Throw<ArgumentNullException>(() => XmlZeroingArrayPool.Return((byte[])[1], null!));

        Should.Throw<ArgumentNullException>(() => XmlZeroingArrayPool.Return((char[])null!));
        Should.Throw<ArgumentNullException>(() => XmlZeroingArrayPool.Return((char[])null!, ArrayPool<char>.Shared));
        Should.Throw<ArgumentNullException>(() => XmlZeroingArrayPool.Return((char[])['x'], null!));

        XmlZeroingArrayPool.Return(Array.Empty<byte>());
        XmlZeroingArrayPool.Return(Array.Empty<byte>(), ArrayPool<byte>.Shared);
        XmlZeroingArrayPool.Return(Array.Empty<char>());
        XmlZeroingArrayPool.Return(Array.Empty<char>(), ArrayPool<char>.Shared);

        byte[] sharedBytes = ArrayPool<byte>.Shared.Rent(64);
        sharedBytes.AsSpan().Fill(0x33);
        XmlZeroingArrayPool.Return(sharedBytes);
        sharedBytes.AsSpan().IndexOfAnyExcept((byte)0).ShouldBe(-1);

        char[] sharedChars = ArrayPool<char>.Shared.Rent(64);
        sharedChars.AsSpan().Fill('K');
        XmlZeroingArrayPool.Return(sharedChars);
        sharedChars.AsSpan().IndexOfAnyExcept('\0').ShouldBe(-1);
    }

    [Test]
    public void LegacyInternalZeroingArrayPool_ForwardsToXmlZeroingArrayPool()
    {
        var bytePool = new TrackingBytePool();
        byte[] bytes = bytePool.Rent(128);
        bytes.AsSpan().Fill(0x7E);
        ZeroingArrayPool.Return(bytes, bytePool);
        bytePool.LastClearArray.ShouldBe(false);
        bytePool.LastWasZeroedOnEntry.ShouldBe(true);

        var charPool = new TrackingCharPool();
        char[] chars = charPool.Rent(128);
        chars.AsSpan().Fill('M');
        ZeroingArrayPool.Return(chars, charPool);
        charPool.LastClearArray.ShouldBe(false);
        charPool.LastWasZeroedOnEntry.ShouldBe(true);
    }

    private sealed class TrackingBytePool : ArrayPool<byte>
    {
        public bool? LastClearArray { get; private set; }
        public bool? LastWasZeroedOnEntry { get; private set; }

        public override byte[] Rent(int minimumLength) => new byte[minimumLength];

        public override void Return(byte[] array, bool clearArray = false)
        {
            LastClearArray = clearArray;
            LastWasZeroedOnEntry = array.AsSpan().IndexOfAnyExcept((byte)0) == -1;
        }
    }

    private sealed class TrackingCharPool : ArrayPool<char>
    {
        public bool? LastClearArray { get; private set; }
        public bool? LastWasZeroedOnEntry { get; private set; }

        public override char[] Rent(int minimumLength) => new char[minimumLength];

        public override void Return(char[] array, bool clearArray = false)
        {
            LastClearArray = clearArray;
            LastWasZeroedOnEntry = array.AsSpan().IndexOfAnyExcept('\0') == -1;
        }
    }
}
