using System.Buffers;
using CoreXml.Internal;
using CoreXml.Internal.Reader;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

[TestFixture]
public sealed class ZeroingArrayPoolTests
{
    [Test]
    public void Return_ZeroesStandardSharedArray()
    {
        var observingPool = new ObservingArrayPool();
        byte[] buf = observingPool.Rent(128);
        buf.AsSpan().Fill(0xA5);

        ZeroingArrayPool.Return(buf, observingPool);

        observingPool.LastClearArray.ShouldBe(false);
        observingPool.LastWasZeroedOnEntry.ShouldBe(true);
    }

    private sealed class ObservingArrayPool : ArrayPool<byte>
    {
        public bool? LastClearArray { get; private set; }
        public bool? LastWasZeroedOnEntry { get; private set; }

        public override byte[] Rent(int minimumLength) => ArrayPool<byte>.Shared.Rent(minimumLength);

        public override void Return(byte[] array, bool clearArray = false)
        {
            LastClearArray = clearArray;
            LastWasZeroedOnEntry = array.AsSpan().IndexOfAnyExcept((byte)0) == -1;
            ArrayPool<byte>.Shared.Return(array, clearArray: true);
        }
    }

    [Test]
    public void Return_ZeroesOversizedArrayDroppedByConfigurableArrayPool()
    {
        ArrayPool<byte> smallPool = ArrayPool<byte>.Create(maxArrayLength: 1024, maxArraysPerBucket: 2);
        byte[] control = smallPool.Rent(4096);
        control.AsSpan().Fill(0x55);
        smallPool.Return(control, clearArray: true);
        control[0].ShouldBe((byte)0x55);

        byte[] oversizedSmall = smallPool.Rent(4096);
        oversizedSmall.AsSpan().Fill(0x5A);
        ZeroingArrayPool.Return(oversizedSmall, smallPool);
        oversizedSmall.AsSpan().IndexOfAnyExcept((byte)0).ShouldBe(-1);

        const int sixteenMiB = 16 * 1024 * 1024;
        ArrayPool<byte> largePool = ArrayPool<byte>.Create(maxArrayLength: sixteenMiB, maxArraysPerBucket: 4);
        byte[] controlLarge = largePool.Rent(sixteenMiB + 1);
        controlLarge[0] = 0x41;
        controlLarge[sixteenMiB] = 0x5A;
        largePool.Return(controlLarge, clearArray: true);
        controlLarge[0].ShouldBe((byte)0x41);
        controlLarge[sixteenMiB].ShouldBe((byte)0x5A);

        byte[] oversizedLarge = largePool.Rent(sixteenMiB + 1);
        oversizedLarge.AsSpan().Fill(0x5A);
        ZeroingArrayPool.Return(oversizedLarge, largePool);
        oversizedLarge.AsSpan().IndexOfAnyExcept((byte)0).ShouldBe(-1);
    }

    [Test]
    public void Return_ZeroesWhenBucketOverflows()
    {
        ArrayPool<byte> pool = ArrayPool<byte>.Create(maxArrayLength: 1024, maxArraysPerBucket: 2);
        var buffers = new List<byte[]>(8);
        for (int i = 0; i < 8; i++)
        {
            byte[] buf = pool.Rent(1024);
            buf.AsSpan().Fill((byte)(0x10 + i));
            buffers.Add(buf);
        }

        foreach (byte[] buf in buffers)
        {
            ZeroingArrayPool.Return(buf, pool);
            buf.AsSpan().IndexOfAnyExcept((byte)0).ShouldBe(-1);
        }
    }

    [Test]
    public void Return_RespectsZeroBuffersOnDisposeFlag()
    {
        ArrayPool<byte> pool = ArrayPool<byte>.Create(maxArrayLength: 1024, maxArraysPerBucket: 2);

        byte[] cleared = pool.Rent(128);
        cleared.AsSpan().Fill(0x33);
        ZeroingArrayPool.Return(cleared, pool, zeroBuffersOnDispose: true);
        cleared.AsSpan().IndexOfAnyExcept((byte)0).ShouldBe(-1);

        byte[] uncleared = pool.Rent(128);
        uncleared.AsSpan().Fill(0x77);
        ZeroingArrayPool.Return(uncleared, pool, zeroBuffersOnDispose: false);
        uncleared[0].ShouldBe((byte)0x77);
    }

    [Test]
    public void Return_EmptyArrayAndNullArguments()
    {
        Should.Throw<ArgumentNullException>(() => ZeroingArrayPool.Return((byte[])null!));
        Should.Throw<ArgumentNullException>(() => ZeroingArrayPool.Return((byte[])null!, ArrayPool<byte>.Shared));
        Should.Throw<ArgumentNullException>(() => ZeroingArrayPool.Return((byte[])[1], null!));
        Should.Throw<ArgumentNullException>(() => ZeroingArrayPool.Return(null!, zeroBuffersOnDispose: true));
        Should.Throw<ArgumentNullException>(() => ZeroingArrayPool.Return(null!, ArrayPool<byte>.Shared, zeroBuffersOnDispose: true));
        Should.Throw<ArgumentNullException>(() => ZeroingArrayPool.Return([1], null!, zeroBuffersOnDispose: true));

        ZeroingArrayPool.Return(Array.Empty<byte>());
        ZeroingArrayPool.Return(Array.Empty<byte>(), ArrayPool<byte>.Shared);
        ZeroingArrayPool.Return([], zeroBuffersOnDispose: true);

        Should.Throw<ArgumentNullException>(() => ZeroingArrayPool.Return((char[])null!));
        Should.Throw<ArgumentNullException>(() => ZeroingArrayPool.Return((char[])null!, ArrayPool<char>.Shared));
        Should.Throw<ArgumentNullException>(() => ZeroingArrayPool.Return((char[])['a'], null!));

        ZeroingArrayPool.Return(Array.Empty<char>());
        ZeroingArrayPool.Return(Array.Empty<char>(), ArrayPool<char>.Shared);
    }

    [Test]
    public void Return_CharArray_ZeroesStandardAndOversizedArrays()
    {
        var observingPool = new ObservingCharArrayPool();
        char[] buf = observingPool.Rent(128);
        buf.AsSpan().Fill('S');

        ZeroingArrayPool.Return(buf, observingPool);

        observingPool.LastClearArray.ShouldBe(false);
        observingPool.LastWasZeroedOnEntry.ShouldBe(true);

        ArrayPool<char> smallPool = ArrayPool<char>.Create(maxArrayLength: 1024, maxArraysPerBucket: 2);
        char[] oversized = smallPool.Rent(4096);
        oversized.AsSpan().Fill('P');

        ZeroingArrayPool.Return(oversized, smallPool);

        oversized.AsSpan().IndexOfAnyExcept('\0').ShouldBe(-1);
    }

    private sealed class ObservingCharArrayPool : ArrayPool<char>
    {
        public bool? LastClearArray { get; private set; }
        public bool? LastWasZeroedOnEntry { get; private set; }

        public override char[] Rent(int minimumLength) => ArrayPool<char>.Shared.Rent(minimumLength);

        public override void Return(char[] array, bool clearArray = false)
        {
            LastClearArray = clearArray;
            LastWasZeroedOnEntry = array.AsSpan().IndexOfAnyExcept('\0') == -1;
            ArrayPool<char>.Shared.Return(array, clearArray: true);
        }
    }

    [Test]
    public void Utf16ParserInput_NonPooledBuffer_ZeroedOnDispose()
    {
        const string payload = "<root>secret-phi-utf16-payload</root>";
        using var capturingReader = new CapturingTextReader(payload);
        var parserInput = new Utf16ParserInput(capturingReader, bufferSize: 128);
        for (int i = 0; i < payload.Length; i++)
        {
            parserInput.Read().ShouldBe(payload[i]);
        }

        char[] captured = capturingReader.CapturedBuffer.ShouldNotBeNull();
        captured.AsSpan().IndexOf('s').ShouldBeGreaterThanOrEqualTo(0);

        parserInput.Dispose();

        captured.AsSpan().IndexOfAnyExcept('\0').ShouldBe(-1);
    }

    [Test]
    public void CoreXmlWriter_WriteNode_ChunkedValueReader_WritesExactContent()
    {
        string bigText = new string('A', 2500) + "secret-phi-chunk" + new string('Z', 2500);
        string xml = $"<root>{bigText}</root>";
        using var sr = new StringReader(xml);
        using CoreXmlReader reader = new XmlSerializerOptions().CreateReader(sr);
        reader.MoveToContent().ShouldBe(CoreXmlNodeType.Element);

        using var outBuf = new XmlPooledBufferWriter(256);
        using (Stream ws = outBuf.AsWriteStream())
        using (CoreXmlWriter writer = new XmlSerializerOptions().CreateCandidateWriter(ws))
        {
            writer.WriteNode(reader, defattr: true);
            writer.Flush();
        }

        System.Text.Encoding.UTF8.GetString(outBuf.WrittenSpan).ShouldBe(xml);
    }

    private sealed class CapturingTextReader(string data) : TextReader
    {
        private int _pos;

        public char[]? CapturedBuffer { get; private set; }

        public override int Read(char[] buffer, int index, int count)
        {
            CapturedBuffer = buffer;
            int remaining = data.Length - _pos;
            if (remaining <= 0)
                return 0;
            int toCopy = Math.Min(remaining, count);
            data.AsSpan(_pos, toCopy).CopyTo(buffer.AsSpan(index, toCopy));
            _pos += toCopy;
            return toCopy;
        }
    }

    // Functional growth/dispose smoke test past s_largePool's 16 MiB cap; full-buffer zeroing of >16 MiB
    // arrays dropped by ConfigurableArrayPool is asserted in Return_ZeroesOversizedArrayDroppedByConfigurableArrayPool.
    [Test]
    public void FastUtf8Buffer_ExceedingLargePool16MiB_WritesAndDisposesCleanly()
    {
        const int chunkSize = 1024 * 1024;
        byte[] chunk = new byte[chunkSize];
        chunk.AsSpan().Fill((byte)'x');

        byte[] initial = new byte[64];
        var buffer = new FastUtf8Buffer(initial, zeroInitialBufferOnDispose: true);
        try
        {
            for (int i = 0; i < 17; i++)
            {
                buffer.Write(chunk);
            }

            buffer.WrittenSpan.Length.ShouldBe(17 * chunkSize);
            buffer.WrittenSpan[0].ShouldBe((byte)'x');
            buffer.WrittenSpan[^1].ShouldBe((byte)'x');
        }
        finally
        {
            buffer.Dispose();
        }
    }

    [Test]
    public void XmlStreamTextReader_NonPooledBuffer_ZeroedOnDispose()
    {
        byte[] payload = "<root>secret-phi-payload</root>"u8.ToArray();
        using var capturingStream = new CapturingStream(payload);
        var reader = new XmlStreamTextReader(capturingStream);
        using var parserInput = new Utf16ParserInput(reader);
        reader.Attach(parserInput);
        parserInput.Read().ShouldBe('<');
        reader.CompleteEncoding(null);
        for (int i = 1; i < payload.Length; i++)
        {
            parserInput.Read().ShouldBe((char)payload[i]);
        }

        byte[] captured = capturingStream.CapturedBuffer.ShouldNotBeNull();
        captured.AsSpan().IndexOf((byte)'s').ShouldBeGreaterThanOrEqualTo(0);

        reader.Dispose();

        captured.AsSpan().IndexOfAnyExcept((byte)0).ShouldBe(-1);
    }

    private sealed class CapturingStream(byte[] data) : Stream
    {
        private int _pos;

        public byte[]? CapturedBuffer { get; private set; }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }

        public override int Read(byte[] buffer, int offset, int count)
        {
            CapturedBuffer = buffer;
            int remaining = data.Length - _pos;
            if (remaining <= 0)
                return 0;
            int toCopy = Math.Min(remaining, count);
            data.AsSpan(_pos, toCopy).CopyTo(buffer.AsSpan(offset, toCopy));
            _pos += toCopy;
            return toCopy;
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
