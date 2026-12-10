// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Buffers;
using System.IO;
using System.Text;
using System.Threading;

namespace System.Text.Xml.CoreWCF
{
    internal sealed partial class StxXmlSerializer
    {
        private static MemoryStream RentStream()
        {
            if (s_streamPool.TryDequeue(out MemoryStream stream))
            {
                Interlocked.Decrement(ref s_streamPoolCount);
                stream.Position = 0;
                stream.SetLength(0);
                return stream;
            }
            return new MemoryStream(4096);
        }

        private static void ReturnStream(MemoryStream stream)
        {
            if (stream.Capacity <= MaxRetainedStreamCapacity)
            {
                if (Interlocked.Increment(ref s_streamPoolCount) <= MaxPooledHelpers)
                {
                    stream.Position = 0;
                    stream.SetLength(0);
                    s_streamPool.Enqueue(stream);
                    return;
                }
                Interlocked.Decrement(ref s_streamPoolCount);
            }
        }

        private sealed class PooledBufferStream : Stream
        {
            private readonly PooledByteBufferWriter _target;

            public PooledBufferStream(PooledByteBufferWriter target) => _target = target;

            public override bool CanRead => false;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => _target.Write(buffer.AsSpan(offset, count));
            public override void Write(ReadOnlySpan<byte> buffer) => _target.Write(buffer);
            public override void WriteByte(byte value) => _target.WriteByte(value);
        }

        private static ReadOnlySpan<byte> GetWrittenSpan(MemoryStream stream)
        {
            if (stream.TryGetBuffer(out ArraySegment<byte> segment))
            {
                return segment.AsSpan();
            }
            return stream.ToArray();
        }

        private sealed class PooledByteBufferWriter : IBufferWriter<byte>, IDisposable
        {
            private byte[] _buffer;
            private int _written;

            public PooledByteBufferWriter(int initialCapacity)
            {
                _buffer = RentBytes(initialCapacity);
                _written = 0;
            }

            private static byte[] RentBytes(int minLength) =>
                (minLength > LargePoolThreshold ? s_largeBufferPool : ArrayPool<byte>.Shared).Rent(minLength);

            private static void ReturnBytes(byte[] buf) =>
                (buf.Length > LargePoolThreshold ? s_largeBufferPool : ArrayPool<byte>.Shared).Return(buf);

            public ReadOnlySpan<byte> WrittenSpan => _buffer.AsSpan(0, _written);

            public void Advance(int count)
            {
                ArgumentOutOfRangeException.ThrowIfNegative(count);
                if (count > _buffer.Length - _written)
                {
                    throw new InvalidOperationException("Cannot advance past the end of the pooled buffer.");
                }
                _written += count;
            }

            public Memory<byte> GetMemory(int sizeHint = 0)
            {
                EnsureCapacity(sizeHint);
                return _buffer.AsMemory(_written);
            }

            public Span<byte> GetSpan(int sizeHint = 0)
            {
                EnsureCapacity(sizeHint);
                return _buffer.AsSpan(_written);
            }

            public void WriteByte(byte value)
            {
                if (_written >= _buffer.Length)
                {
                    Grow(1);
                }
                _buffer[_written++] = value;
            }

            public void Write(ReadOnlySpan<byte> data)
            {
                if (data.Length > _buffer.Length - _written)
                {
                    Grow(data.Length);
                }
                data.CopyTo(_buffer.AsSpan(_written));
                _written += data.Length;
            }

            private void EnsureCapacity(int sizeHint)
            {
                int needed = sizeHint > 0 ? sizeHint : 1;
                if (needed > _buffer.Length - _written)
                {
                    Grow(needed);
                }
            }

            private void Grow(int additional)
            {
                long required = (long)_written + additional;
                if (required > Array.MaxLength)
                {
                    throw new InvalidOperationException("Pooled XML buffer capacity exceeded.");
                }
                int next = (int)Math.Min(Math.Max((long)_buffer.Length * 2, required), Array.MaxLength);
                byte[] rented = RentBytes(next);
                _buffer.AsSpan(0, _written).CopyTo(rented);
                ReturnBytes(_buffer);
                _buffer = rented;
            }

            public void Dispose()
            {
                byte[] buf = _buffer;
                _buffer = null;
                _written = 0;
                if (buf is not null)
                {
                    ReturnBytes(buf);
                }
            }
        }

        private struct StringToUtf8Cache
        {
            private const int MaxEntries = 32;
            private readonly string[] _keys;
            private readonly byte[][] _values;
            private int _count;

            public StringToUtf8Cache(string[] keys, byte[][] values)
            {
                _keys = keys;
                _values = values;
                _count = 0;
            }

            public byte[] GetOrAdd(string name)
            {
                for (int i = 0; i < _count; i++)
                {
                    if (ReferenceEquals(_keys[i], name))
                    {
                        return _values[i];
                    }
                }
                byte[] utf8 = Encoding.UTF8.GetBytes(name);
                if (_count < MaxEntries)
                {
                    _keys[_count] = name;
                    _values[_count] = utf8;
                    _count++;
                }
                return utf8;
            }
        }

        private struct Utf8ToStringCache
        {
            private const int MaxEntries = 32;
            private readonly byte[][] _keys;
            private readonly string[] _values;
            private int _count;

            public Utf8ToStringCache(byte[][] keys, string[] values)
            {
                _keys = keys;
                _values = values;
                _count = 0;
            }

            public string GetOrAdd(ReadOnlySpan<byte> utf8)
            {
                for (int i = 0; i < _count; i++)
                {
                    if (utf8.SequenceEqual(_keys[i]))
                    {
                        return _values[i];
                    }
                }
                string decoded = Encoding.UTF8.GetString(utf8);
                if (_count < MaxEntries)
                {
                    _keys[_count] = utf8.ToArray();
                    _values[_count] = decoded;
                    _count++;
                }
                return decoded;
            }
        }
    }
}
