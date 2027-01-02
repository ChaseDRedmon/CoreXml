using System.Buffers;
using System.Buffers.Binary;
using System.ComponentModel;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace CoreXml.Internal;

/// <summary>
/// Ephemeral AES-256-GCM encrypted temporary spill file providing private permissions,
/// <see cref="FileShare.None"/> exclusivity, random-access chunked decryption, immediate
/// cryptographic erasure (key zeroing) on disposal, and zero-overwrite before deletion.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class XmlEncryptedTempFile : IDisposable
{
    private const int TagBytes = 16;
    private const int ChunkPlaintextBytes = (64 * 1024) - TagBytes;
    private const int NonceBytes = 12;
    private const int NoncePrefixBytes = 8;
    private const int AadBytes = 8;
    private const int KeyBytes = 32;
    private const int ChunkRecordBytes = ChunkPlaintextBytes + TagBytes;

    private static readonly SearchValues<char> s_invalidFileNameChars = SearchValues.Create(Path.GetInvalidFileNameChars());

    private readonly Lock _stateLock = new();
    private readonly ArrayPool<byte> _pool;
    private readonly string _path;
    private readonly byte[] _key;
    private readonly byte[] _noncePrefix;
    private FileStream? _file;
    private AesGcm? _writeAes;
    private byte[]? _writeBuf;
    private int _writeBufCount;
    private int _committedChunks;
    private long _plaintextLength;
    private int _refCount;
    private bool _writeCompleted;
    private bool _completingWrite;
    private bool _faulted;
    private bool _ownerDisposed;

    /// <summary>Creates a new encrypted temporary spill file in <paramref name="stagingDirectory"/> (or <see cref="Path.GetTempPath"/>).</summary>
    public XmlEncryptedTempFile(string filePrefix, string? stagingDirectory = null)
        : this(filePrefix, stagingDirectory, ArrayPool<byte>.Shared)
    {
    }

    internal XmlEncryptedTempFile(string filePrefix, string? stagingDirectory, ArrayPool<byte> pool)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePrefix);
        ArgumentNullException.ThrowIfNull(pool);
        _pool = pool;
        if (filePrefix is "." or ".." ||
            filePrefix.AsSpan().ContainsAny(s_invalidFileNameChars) ||
            filePrefix.Contains('/', StringComparison.Ordinal) ||
            filePrefix.Contains('\\', StringComparison.Ordinal))
        {
            throw new ArgumentException("File prefix must be a valid filename segment without path separators.", nameof(filePrefix));
        }
        if (!AesGcm.IsSupported)
            throw new PlatformNotSupportedException("AES-GCM is required for encrypted temporary spill storage.");

        string dir;
        if (string.IsNullOrWhiteSpace(stagingDirectory))
        {
            dir = Path.GetTempPath();
        }
        else
        {
            XmlPathConfinementResult confined = XmlPathConfinement.CanonicalizeRoot(
                stagingDirectory,
                XmlSymlinkRootPolicy.ResolveCanonical,
                requireExists: false);
            if (!confined.IsValid)
            {
                if (confined.Status == XmlPathConfinementStatus.AccessDenied)
                    ThrowScrubbedAccessDenied();
                if (confined.Status == XmlPathConfinementStatus.IoError)
                    ThrowScrubbedIoFailure();
                throw new ArgumentException("Staging directory path failed confinement validation.", nameof(stagingDirectory));
            }

            dir = confined.CanonicalPath!;
            try
            {
                if (!OperatingSystem.IsWindows())
                    Directory.CreateDirectory(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                else
                    Directory.CreateDirectory(dir);
            }
            catch (UnauthorizedAccessException)
            {
                ThrowScrubbedAccessDenied();
            }
            catch (IOException)
            {
                ThrowScrubbedIoFailure();
            }
        }

        _path = Path.Combine(dir, $"{filePrefix}-{Guid.NewGuid():N}.tmp");
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.ReadWrite,
            Share = FileShare.None,
            BufferSize = 0,
            Options = FileOptions.Asynchronous | FileOptions.RandomAccess,
        };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

        _key = new byte[KeyBytes];
        _noncePrefix = new byte[NoncePrefixBytes];
        try
        {
            RandomNumberGenerator.Fill(_key);
            RandomNumberGenerator.Fill(_noncePrefix);
            _file = new FileStream(_path, options);
            _writeAes = new AesGcm(_key, TagBytes);
            _refCount = 1;
        }
        catch (UnauthorizedAccessException)
        {
            CryptographicOperations.ZeroMemory(_key);
            CryptographicOperations.ZeroMemory(_noncePrefix);
            _writeAes?.Dispose();
            _writeAes = null;
            if (_file is not null)
            {
                _file.Dispose();
                _file = null;
                TryDeleteFile(_path);
            }
            ThrowScrubbedAccessDenied();
        }
        catch (IOException)
        {
            CryptographicOperations.ZeroMemory(_key);
            CryptographicOperations.ZeroMemory(_noncePrefix);
            _writeAes?.Dispose();
            _writeAes = null;
            if (_file is not null)
            {
                _file.Dispose();
                _file = null;
                TryDeleteFile(_path);
            }
            ThrowScrubbedIoFailure();
        }
        catch
        {
            CryptographicOperations.ZeroMemory(_key);
            CryptographicOperations.ZeroMemory(_noncePrefix);
            _writeAes?.Dispose();
            _writeAes = null;
            if (_file is not null)
            {
                _file.Dispose();
                _file = null;
                TryDeleteFile(_path);
            }
            throw;
        }
    }

    /// <summary>Gets the total plaintext length written to this spill file.</summary>
    public long Length => Volatile.Read(ref _plaintextLength);

    /// <summary>Gets the full filesystem path of the encrypted temporary file.</summary>
    public string FilePath => _path;

    /// <summary>Appends plaintext bytes into the encrypted spill file.</summary>
    public void Write(ReadOnlySpan<byte> data)
    {
        EnsureWritable();
        if (data.IsEmpty)
            return;

        byte[] buf = _writeBuf ??= _pool.Rent(ChunkPlaintextBytes);
        while (!data.IsEmpty)
        {
            int available = ChunkPlaintextBytes - _writeBufCount;
            int toCopy = Math.Min(available, data.Length);
            data[..toCopy].CopyTo(buf.AsSpan(_writeBufCount, toCopy));
            _writeBufCount += toCopy;
            _plaintextLength += toCopy;
            data = data[toCopy..];

            if (_writeBufCount == ChunkPlaintextBytes)
                FlushWriteChunk(buf, ChunkPlaintextBytes);
        }
    }

    /// <summary>Asynchronously appends plaintext bytes into the encrypted spill file.</summary>
    public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
    {
        EnsureWritable();
        cancellationToken.ThrowIfCancellationRequested();
        if (data.IsEmpty)
            return ValueTask.CompletedTask;

        byte[] buf = _writeBuf ??= _pool.Rent(ChunkPlaintextBytes);
        if (data.Length < ChunkPlaintextBytes - _writeBufCount)
        {
            data.Span.CopyTo(buf.AsSpan(_writeBufCount, data.Length));
            _writeBufCount += data.Length;
            _plaintextLength += data.Length;
            return ValueTask.CompletedTask;
        }

        return WriteAsyncCore(data, buf, cancellationToken);
    }

    /// <summary>
    /// Asynchronously appends all bytes written to <paramref name="source"/> into the encrypted spill file
    /// without allocating an unzeroed intermediate copy.
    /// </summary>
    public ValueTask WriteFromAsync(XmlPooledBufferWriter source, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        EnsureWritable();
        cancellationToken.ThrowIfCancellationRequested();
        if (source.WrittenCount == 0)
            return ValueTask.CompletedTask;

        byte[] buf = _writeBuf ??= _pool.Rent(ChunkPlaintextBytes);
        IMemoryOwner<byte>? lease = null;
        try
        {
            lease = source.LeaseWrittenMemory();
            ReadOnlyMemory<byte> data = lease.Memory;
            if (data.Length < ChunkPlaintextBytes - _writeBufCount)
            {
                data.Span.CopyTo(buf.AsSpan(_writeBufCount, data.Length));
                _writeBufCount += data.Length;
                _plaintextLength += data.Length;
                return ValueTask.CompletedTask;
            }

            IMemoryOwner<byte> ownedLease = lease;
            lease = null;
            return WriteFromLeasedAsync(ownedLease, data, buf, cancellationToken);
        }
        finally
        {
            lease?.Dispose();
        }
    }

    private async ValueTask WriteFromLeasedAsync(IMemoryOwner<byte> lease, ReadOnlyMemory<byte> data, byte[] buf, CancellationToken cancellationToken)
    {
        try
        {
            await WriteAsyncCore(data, buf, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            lease.Dispose();
        }
    }

    private async ValueTask WriteAsyncCore(ReadOnlyMemory<byte> data, byte[] buf, CancellationToken cancellationToken)
    {
        while (!data.IsEmpty)
        {
            int available = ChunkPlaintextBytes - _writeBufCount;
            int toCopy = Math.Min(available, data.Length);
            data.Span[..toCopy].CopyTo(buf.AsSpan(_writeBufCount, toCopy));
            _writeBufCount += toCopy;
            _plaintextLength += toCopy;
            data = data[toCopy..];

            if (_writeBufCount == ChunkPlaintextBytes)
                await FlushWriteChunkAsync(buf, ChunkPlaintextBytes, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Encrypts and flushes any trailing buffered plaintext chunk and seals the file for reading.</summary>
    public void CompleteWriting()
    {
        using (_stateLock.EnterScope())
        {
            ObjectDisposedException.ThrowIf(_ownerDisposed || _refCount <= 0, this);
            if (_faulted)
                throw new InvalidOperationException("The encrypted temporary spill file is faulted after a prior write failure.");
            if (_completingWrite)
                throw new InvalidOperationException("Cannot complete writing while another CompleteWritingAsync call is in progress.");
            if (_writeCompleted)
                return;

            if (_writeBuf is not null && _writeBufCount > 0)
                FlushWriteChunk(_writeBuf, _writeBufCount);

            FinishWriteStateLocked();
        }
    }

    /// <summary>Asynchronously encrypts and flushes any trailing buffered plaintext chunk and seals the file for reading.</summary>
    public async ValueTask CompleteWritingAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        byte[]? bufToFlush = null;
        int countToFlush = 0;
        using (_stateLock.EnterScope())
        {
            ObjectDisposedException.ThrowIf(_ownerDisposed || _refCount <= 0, this);
            if (_faulted)
                throw new InvalidOperationException("The encrypted temporary spill file is faulted after a prior write failure.");
            if (_writeCompleted)
                return;
            if (_completingWrite)
                throw new InvalidOperationException("CompleteWritingAsync is already in progress.");
            if (_writeBuf is not null && _writeBufCount > 0)
            {
                bufToFlush = _writeBuf;
                countToFlush = _writeBufCount;
            }
            _completingWrite = true;
            _refCount++;
        }

        bool completed = false;
        try
        {
            if (bufToFlush is not null)
                await FlushWriteChunkAsync(bufToFlush, countToFlush, cancellationToken).ConfigureAwait(false);

            using (_stateLock.EnterScope())
            {
                _completingWrite = false;
                if (_ownerDisposed || _faulted)
                    return;
                if (!_writeCompleted)
                    FinishWriteStateLocked();
                completed = true;
            }
        }
        finally
        {
            if (!completed)
            {
                using (_stateLock.EnterScope())
                    _completingWrite = false;
            }
            ReleaseRef();
        }
    }

    private void FinishWriteStateLocked()
    {
        byte[]? writeBuf = _writeBuf;
        _writeBuf = null;
        _writeBufCount = 0;
        AesGcm? writeAes = _writeAes;
        _writeAes = null;
        _writeCompleted = true;
        try
        {
            if (writeBuf is not null)
                XmlZeroingArrayPool.Return(writeBuf, _pool);
        }
        finally
        {
            writeAes?.Dispose();
        }
    }

    /// <summary>Opens a seekable, read-only stream that decrypts chunks on demand and zeroes decrypted buffers on disposal.</summary>
    public Stream OpenReadStream()
    {
        AesGcm? readerAes = null;
        SafeFileHandle handle;
        long totalLength;

        using (_stateLock.EnterScope())
        {
            ObjectDisposedException.ThrowIf(_ownerDisposed || _refCount <= 0 || _file is null, this);
            if (_faulted)
                throw new InvalidOperationException("The encrypted temporary spill file is faulted after a prior write failure.");
            if (_completingWrite)
                throw new InvalidOperationException("Cannot open a read stream while CompleteWritingAsync is in progress.");
            if (!_writeCompleted)
            {
                if (_writeBuf is not null && _writeBufCount > 0)
                    FlushWriteChunk(_writeBuf, _writeBufCount);
                FinishWriteStateLocked();
            }

            totalLength = _plaintextLength;
            if (totalLength == 0)
                return new MemoryStream([], writable: false);

            _refCount++;
            try
            {
                handle = _file.SafeFileHandle;
                readerAes = new AesGcm(_key, TagBytes);
            }
            catch
            {
                readerAes?.Dispose();
                _refCount--;
                throw;
            }
        }

        try
        {
            return new EncryptedReadStream(this, handle, readerAes, totalLength);
        }
        catch
        {
            readerAes.Dispose();
            ReleaseRef();
            throw;
        }
    }

    /// <summary>Decrypts and returns the complete plaintext payload as a newly allocated byte array.</summary>
    public byte[] ToArray()
    {
        using Stream stream = OpenReadStream();
        long len = stream.Length;
        if (len > int.MaxValue)
            throw new InvalidOperationException("Spilled payload exceeds maximum array length.");
        if (len == 0)
            return [];

        byte[] result = new byte[(int)len];
        try
        {
            int offset = 0;
            while (offset < result.Length)
            {
                int read = stream.Read(result, offset, result.Length - offset);
                if (read == 0)
                    throw new EndOfStreamException("Unexpected end of encrypted temporary spill file.");
                offset += read;
            }
            return result;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(result);
            throw;
        }
    }

    /// <summary>Asynchronously decrypts and copies the complete plaintext payload to <paramref name="destination"/>.</summary>
    public async ValueTask CopyToAsync(Stream destination, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        using Stream stream = OpenReadStream();
        if (stream.Length == 0)
            return;

        byte[] buffer = _pool.Rent(ChunkPlaintextBytes);
        try
        {
            int read;
            while ((read = await stream.ReadAsync(buffer.AsMemory(0, ChunkPlaintextBytes), cancellationToken).ConfigureAwait(false)) > 0)
                await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            XmlZeroingArrayPool.Return(buffer, _pool);
        }
    }

    internal byte[] ReadRawCiphertextForTesting()
    {
        using (_stateLock.EnterScope())
        {
            ObjectDisposedException.ThrowIf(_ownerDisposed || _refCount <= 0 || _file is null, this);
            if (_faulted)
                throw new InvalidOperationException("The encrypted temporary spill file is faulted after a prior write failure.");
            if (_completingWrite)
                throw new InvalidOperationException("Cannot read raw ciphertext while CompleteWritingAsync is in progress.");
            if (!_writeCompleted)
            {
                if (_writeBuf is not null && _writeBufCount > 0)
                    FlushWriteChunk(_writeBuf, _writeBufCount);
                FinishWriteStateLocked();
            }

            long rawLen = _file.Length;
            byte[] raw = new byte[checked((int)rawLen)];
            int offset = 0;
            while (offset < raw.Length)
            {
                int n = RandomAccess.Read(_file.SafeFileHandle, raw.AsSpan(offset), offset);
                if (n == 0)
                    break;
                offset += n;
            }
            return raw;
        }
    }

    internal void WriteRawCiphertextForTesting(ReadOnlySpan<byte> raw)
    {
        using (_stateLock.EnterScope())
        {
            ObjectDisposedException.ThrowIf(_ownerDisposed || _refCount <= 0 || _file is null, this);
            if (_faulted)
                throw new InvalidOperationException("The encrypted temporary spill file is faulted after a prior write failure.");
            if (_completingWrite)
                throw new InvalidOperationException("Cannot overwrite raw ciphertext while CompleteWritingAsync is in progress.");
            if (!_writeCompleted)
            {
                if (_writeBuf is not null && _writeBufCount > 0)
                    FlushWriteChunk(_writeBuf, _writeBufCount);
                FinishWriteStateLocked();
            }

            _file.SetLength(raw.Length);
            if (!raw.IsEmpty)
                RandomAccess.Write(_file.SafeFileHandle, raw, 0);
            _file.Flush();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        bool shouldRelease;
        using (_stateLock.EnterScope())
        {
            if (_ownerDisposed)
                return;
            _ownerDisposed = true;
            shouldRelease = true;
        }

        if (shouldRelease)
            ReleaseRef();
    }

    private void ReleaseRef()
    {
        FileStream? fileToErase = null;
        byte[]? writeBufToReturn = null;
        AesGcm? writeAesToDispose = null;

        using (_stateLock.EnterScope())
        {
            if (_refCount <= 0)
                return;
            _refCount--;
            if (_refCount > 0)
                return;

            CryptographicOperations.ZeroMemory(_key);
            CryptographicOperations.ZeroMemory(_noncePrefix);
            writeAesToDispose = _writeAes;
            _writeAes = null;
            writeBufToReturn = _writeBuf;
            _writeBuf = null;
            _writeBufCount = 0;
            fileToErase = _file;
            _file = null;
        }

        try
        {
            writeAesToDispose?.Dispose();
        }
        finally
        {
            try
            {
                if (writeBufToReturn is not null)
                    XmlZeroingArrayPool.Return(writeBufToReturn, _pool);
            }
            finally
            {
                if (fileToErase is not null)
                {
                    try
                    {
                        OverwriteAndTruncate(fileToErase, _pool);
                    }
                    finally
                    {
                        try
                        {
                            fileToErase.Dispose();
                        }
                        finally
                        {
                            TryDeleteFile(_path);
                        }
                    }
                }
            }
        }
    }

    private void EnsureWritable()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _ownerDisposed) || Volatile.Read(ref _refCount) <= 0, this);
        if (Volatile.Read(ref _faulted))
            throw new InvalidOperationException("The encrypted temporary spill file is faulted after a prior write failure.");
        if (Volatile.Read(ref _completingWrite))
            throw new InvalidOperationException("Cannot write while CompleteWritingAsync is in progress.");
        if (_writeCompleted)
            throw new InvalidOperationException("Cannot write to an encrypted temporary spill file after writing has completed.");
    }

    private void FlushWriteChunk(byte[] plainBuf, int plainLen)
    {
        int chunkIndex = _committedChunks;
        int recordLen = plainLen + TagBytes;
        long offset = (long)chunkIndex * ChunkRecordBytes;
        byte[]? record = null;
        StackBuffer16<byte> nonceStorage = default;
        StackBuffer8<byte> aadStorage = default;
        Span<byte> nonce = nonceStorage.AsSpan(NonceBytes);
        Span<byte> aad = aadStorage.AsSpan(AadBytes);
        try
        {
            record = _pool.Rent(recordLen);
            BuildNonceAndAad(chunkIndex, plainLen, nonce, aad);
            _writeAes!.Encrypt(
                nonce,
                plainBuf.AsSpan(0, plainLen),
                record.AsSpan(0, plainLen),
                record.AsSpan(plainLen, TagBytes),
                aad);
            RandomAccess.Write(_file!.SafeFileHandle, record.AsSpan(0, recordLen), offset);
            _committedChunks = checked(chunkIndex + 1);
            _writeBufCount = 0;
        }
        catch (UnauthorizedAccessException)
        {
            Volatile.Write(ref _faulted, true);
            ThrowScrubbedAccessDenied();
        }
        catch (IOException)
        {
            Volatile.Write(ref _faulted, true);
            ThrowScrubbedIoFailure();
        }
        catch
        {
            Volatile.Write(ref _faulted, true);
            throw;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(nonce);
            CryptographicOperations.ZeroMemory(aad);
            CryptographicOperations.ZeroMemory(plainBuf.AsSpan(0, plainLen));
            if (record is not null)
                XmlZeroingArrayPool.Return(record, _pool);
        }
    }

    private async ValueTask FlushWriteChunkAsync(byte[] plainBuf, int plainLen, CancellationToken cancellationToken)
    {
        int chunkIndex = _committedChunks;
        int recordLen = plainLen + TagBytes;
        long offset = (long)chunkIndex * ChunkRecordBytes;
        byte[]? record = null;
        try
        {
            record = _pool.Rent(recordLen);
            EncryptChunkIntoRecord(chunkIndex, plainBuf, plainLen, record);
            await RandomAccess.WriteAsync(_file!.SafeFileHandle, record.AsMemory(0, recordLen), offset, cancellationToken).ConfigureAwait(false);
            _committedChunks = checked(chunkIndex + 1);
            _writeBufCount = 0;
        }
        catch (UnauthorizedAccessException)
        {
            Volatile.Write(ref _faulted, true);
            ThrowScrubbedAccessDenied();
        }
        catch (IOException)
        {
            Volatile.Write(ref _faulted, true);
            ThrowScrubbedIoFailure();
        }
        catch
        {
            Volatile.Write(ref _faulted, true);
            throw;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plainBuf.AsSpan(0, plainLen));
            if (record is not null)
                XmlZeroingArrayPool.Return(record, _pool);
        }
    }

    private void EncryptChunkIntoRecord(int chunkIndex, byte[] plainBuf, int plainLen, byte[] record)
    {
        StackBuffer16<byte> nonceStorage = default;
        StackBuffer8<byte> aadStorage = default;
        Span<byte> nonce = nonceStorage.AsSpan(NonceBytes);
        Span<byte> aad = aadStorage.AsSpan(AadBytes);
        try
        {
            BuildNonceAndAad(chunkIndex, plainLen, nonce, aad);
            _writeAes!.Encrypt(
                nonce,
                plainBuf.AsSpan(0, plainLen),
                record.AsSpan(0, plainLen),
                record.AsSpan(plainLen, TagBytes),
                aad);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(nonce);
            CryptographicOperations.ZeroMemory(aad);
        }
    }

    private void BuildNonceAndAad(int chunkIndex, int plainLen, Span<byte> nonce, Span<byte> aad)
    {
        _noncePrefix.CopyTo(nonce[..NoncePrefixBytes]);
        BinaryPrimitives.WriteInt32LittleEndian(nonce[NoncePrefixBytes..], chunkIndex);
        BinaryPrimitives.WriteInt32LittleEndian(aad[..4], chunkIndex);
        BinaryPrimitives.WriteInt32LittleEndian(aad[4..], plainLen);
    }

    private static void OverwriteAndTruncate(FileStream fs, ArrayPool<byte> pool)
    {
        try
        {
            long remaining = fs.Length;
            if (remaining > 0)
            {
                int rentSize = (int)Math.Min(remaining, ChunkPlaintextBytes);
                byte[] zeroBuf = pool.Rent(rentSize);
                try
                {
                    int clearLen = (int)Math.Min(remaining, zeroBuf.Length);
                    zeroBuf.AsSpan(0, clearLen).Clear();
                    long pos = 0;
                    while (remaining > 0)
                    {
                        int chunk = (int)Math.Min(remaining, zeroBuf.Length);
                        RandomAccess.Write(fs.SafeFileHandle, zeroBuf.AsSpan(0, chunk), pos);
                        pos += chunk;
                        remaining -= chunk;
                    }
                    fs.Flush();
                }
                finally
                {
                    XmlZeroingArrayPool.Return(zeroBuf, pool);
                }
            }
            fs.SetLength(0);
        }
        catch (IOException)
        {
            // Best-effort overwrite before delete; ephemeral key has already been zeroed.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort overwrite before delete; ephemeral key has already been zeroed.
        }
    }

    [System.Diagnostics.CodeAnalysis.DoesNotReturn]
    private static void ThrowScrubbedAccessDenied() =>
        throw new UnauthorizedAccessException("Access to encrypted temporary spill storage was denied.");

    [System.Diagnostics.CodeAnalysis.DoesNotReturn]
    private static void ThrowScrubbedIoFailure() =>
        throw new IOException("Encrypted temporary spill storage I/O operation failed.");

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException)
        {
            // Best-effort cleanup of temp spill file on dispose.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup of temp spill file on dispose.
        }
    }

    private sealed class EncryptedReadStream(
        XmlEncryptedTempFile owner,
        SafeFileHandle handle,
        AesGcm aes,
        long totalLength) : Stream
    {
        private AesGcm? _aes = aes;
        private byte[]? _plainChunk;
        private int _cachedChunkIndex = -1;
        private int _cachedPlainLength;
        private long _position;
        private int _disposed;

        public override bool CanRead => Volatile.Read(ref _disposed) == 0;
        public override bool CanSeek => Volatile.Read(ref _disposed) == 0;
        public override bool CanWrite => false;
        public override long Length => totalLength;

        public override long Position
        {
            get
            {
                ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
                return _position;
            }
            set
            {
                ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
                if (value < 0 || value > totalLength)
                    throw new ArgumentOutOfRangeException(nameof(value));
                _position = value;
            }
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            ValidateBufferArguments(buffer, offset, count);
            return Read(buffer.AsSpan(offset, count));
        }

        public override int Read(Span<byte> buffer)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            long remaining = totalLength - _position;
            if (remaining <= 0 || buffer.IsEmpty)
                return 0;

            int totalRead = 0;
            while (!buffer.IsEmpty && _position < totalLength)
            {
                int chunkIndex = (int)(_position / ChunkPlaintextBytes);
                int inChunkOffset = (int)(_position % ChunkPlaintextBytes);
                if (_cachedChunkIndex != chunkIndex)
                    LoadChunk(chunkIndex);

                int available = _cachedPlainLength - inChunkOffset;
                int toCopy = Math.Min(available, buffer.Length);
                _plainChunk.AsSpan(inChunkOffset, toCopy).CopyTo(buffer[..toCopy]);
                buffer = buffer[toCopy..];
                _position += toCopy;
                totalRead += toCopy;
            }
            return totalRead;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            ValidateBufferArguments(buffer, offset, count);
            return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            cancellationToken.ThrowIfCancellationRequested();
            if (totalLength - _position <= 0 || buffer.IsEmpty)
                return ValueTask.FromResult(0);

            int chunkIndex = (int)(_position / ChunkPlaintextBytes);
            int inChunkOffset = (int)(_position % ChunkPlaintextBytes);
            if (_cachedChunkIndex == chunkIndex)
            {
                int available = _cachedPlainLength - inChunkOffset;
                int toCopy = Math.Min(available, buffer.Length);
                _plainChunk.AsSpan(inChunkOffset, toCopy).CopyTo(buffer.Span[..toCopy]);
                _position += toCopy;
                return ValueTask.FromResult(toCopy);
            }

            return ReadAsyncSlow(buffer, cancellationToken);
        }

        private async ValueTask<int> ReadAsyncSlow(Memory<byte> buffer, CancellationToken cancellationToken)
        {
            int totalRead = 0;
            while (!buffer.IsEmpty && _position < totalLength)
            {
                int chunkIndex = (int)(_position / ChunkPlaintextBytes);
                int inChunkOffset = (int)(_position % ChunkPlaintextBytes);
                if (_cachedChunkIndex != chunkIndex)
                    await LoadChunkAsync(chunkIndex, cancellationToken).ConfigureAwait(false);

                int available = _cachedPlainLength - inChunkOffset;
                int toCopy = Math.Min(available, buffer.Length);
                _plainChunk.AsSpan(inChunkOffset, toCopy).CopyTo(buffer.Span[..toCopy]);
                buffer = buffer[toCopy..];
                _position += toCopy;
                totalRead += toCopy;
            }
            return totalRead;
        }

        private void LoadChunk(int chunkIndex)
        {
            long chunkStart = (long)chunkIndex * ChunkPlaintextBytes;
            int expectedPlainLen = (int)Math.Min(ChunkPlaintextBytes, totalLength - chunkStart);
            int expectedRecordLen = expectedPlainLen + TagBytes;
            long fileOffset = (long)chunkIndex * ChunkRecordBytes;

            byte[] plainBuf = _plainChunk ??= owner._pool.Rent(ChunkPlaintextBytes);
            if (_cachedPlainLength > 0)
                CryptographicOperations.ZeroMemory(plainBuf.AsSpan(0, _cachedPlainLength));
            _cachedChunkIndex = -1;
            _cachedPlainLength = 0;

            byte[] record = owner._pool.Rent(expectedRecordLen);
            try
            {
                int readTotal = 0;
                while (readTotal < expectedRecordLen)
                {
                    int n = RandomAccess.Read(handle, record.AsSpan(readTotal, expectedRecordLen - readTotal), fileOffset + readTotal);
                    if (n == 0)
                        throw new EndOfStreamException("Unexpected end of encrypted temporary spill file.");
                    readTotal += n;
                }

                DecryptRecord(chunkIndex, expectedPlainLen, record, plainBuf);
                _cachedChunkIndex = chunkIndex;
                _cachedPlainLength = expectedPlainLen;
            }
            catch (EndOfStreamException)
            {
                throw;
            }
            catch (UnauthorizedAccessException)
            {
                ThrowScrubbedAccessDenied();
            }
            catch (IOException)
            {
                ThrowScrubbedIoFailure();
            }
            finally
            {
                XmlZeroingArrayPool.Return(record, owner._pool);
            }
        }

        private async ValueTask LoadChunkAsync(int chunkIndex, CancellationToken cancellationToken)
        {
            long chunkStart = (long)chunkIndex * ChunkPlaintextBytes;
            int expectedPlainLen = (int)Math.Min(ChunkPlaintextBytes, totalLength - chunkStart);
            int expectedRecordLen = expectedPlainLen + TagBytes;
            long fileOffset = (long)chunkIndex * ChunkRecordBytes;

            byte[] plainBuf = _plainChunk ??= owner._pool.Rent(ChunkPlaintextBytes);
            if (_cachedPlainLength > 0)
                CryptographicOperations.ZeroMemory(plainBuf.AsSpan(0, _cachedPlainLength));
            _cachedChunkIndex = -1;
            _cachedPlainLength = 0;

            byte[] record = owner._pool.Rent(expectedRecordLen);
            try
            {
                int readTotal = 0;
                while (readTotal < expectedRecordLen)
                {
                    int n = await RandomAccess.ReadAsync(handle, record.AsMemory(readTotal, expectedRecordLen - readTotal), fileOffset + readTotal, cancellationToken).ConfigureAwait(false);
                    if (n == 0)
                        throw new EndOfStreamException("Unexpected end of encrypted temporary spill file.");
                    readTotal += n;
                }

                DecryptRecord(chunkIndex, expectedPlainLen, record, plainBuf);
                _cachedChunkIndex = chunkIndex;
                _cachedPlainLength = expectedPlainLen;
            }
            catch (EndOfStreamException)
            {
                throw;
            }
            catch (UnauthorizedAccessException)
            {
                ThrowScrubbedAccessDenied();
            }
            catch (IOException)
            {
                ThrowScrubbedIoFailure();
            }
            finally
            {
                XmlZeroingArrayPool.Return(record, owner._pool);
            }
        }

        private void DecryptRecord(int chunkIndex, int expectedPlainLen, byte[] record, byte[] plainBuf)
        {
            StackBuffer16<byte> nonceStorage = default;
            StackBuffer8<byte> aadStorage = default;
            Span<byte> nonce = nonceStorage.AsSpan(NonceBytes);
            Span<byte> aad = aadStorage.AsSpan(AadBytes);
            try
            {
                owner.BuildNonceAndAad(chunkIndex, expectedPlainLen, nonce, aad);
                _aes!.Decrypt(
                    nonce,
                    record.AsSpan(0, expectedPlainLen),
                    record.AsSpan(expectedPlainLen, TagBytes),
                    plainBuf.AsSpan(0, expectedPlainLen),
                    aad);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(nonce);
                CryptographicOperations.ZeroMemory(aad);
            }
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            long target = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => _position + offset,
                SeekOrigin.End => totalLength + offset,
                _ => throw new ArgumentOutOfRangeException(nameof(origin)),
            };
            if (target < 0 || target > totalLength)
                throw new ArgumentOutOfRangeException(nameof(offset));
            _position = target;
            return _position;
        }

        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                AesGcm? currentAes = _aes;
                _aes = null;
                byte[]? plainChunk = _plainChunk;
                _plainChunk = null;
                _cachedPlainLength = 0;
                _cachedChunkIndex = -1;
                try
                {
                    currentAes?.Dispose();
                }
                finally
                {
                    try
                    {
                        if (plainChunk is not null)
                            XmlZeroingArrayPool.Return(plainChunk, owner._pool);
                    }
                    finally
                    {
                        owner.ReleaseRef();
                    }
                }
            }
            base.Dispose(disposing);
        }
    }
}
