using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace System.Text.Xml.Experimental.Tokens;

/// <summary>
/// Experimental asynchronous pull adapter for <see cref="CandidateUtf8XmlTokenReader"/>.
/// Borrows a readable stream at its current position; never seeks, closes or disposes it.
/// Each instance owns one fixed input buffer of 1..65536 bytes. Reads eagerly request that
/// entire buffer, but stop as soon as a nonempty token batch is available. The parser's
/// limits bound retained grammar and output independently of this input buffer.
/// This is not a Core API, replacement backend or conformance claim.
/// </summary>
public sealed class CandidateUtf8XmlStreamReader : IDisposable
{
    private readonly Stream stream;
    private readonly byte[] buffer;
    private readonly CandidateUtf8XmlTokenReader parser;
    private int operating;
    private bool disposed, faulted, eof;

    public CandidateUtf8XmlStreamReader(Stream stream, int bufferSize = 4096,
        CandidateUtf8XmlTokenReader.Limits? limits = null,
        bool namespaceAware = false, bool lexicalMode = false)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (bufferSize < 1 || bufferSize > 65536)
            throw new ArgumentOutOfRangeException(nameof(bufferSize));
        this.stream = stream;
        buffer = new byte[bufferSize];
        parser = new CandidateUtf8XmlTokenReader(limits, namespaceAware, lexicalMode);
        // CanRead is virtual user code: validation is part of the protected operation.
        Enter();
        try
        {
            if (!stream.CanRead) throw new ArgumentException("Stream must be readable.", nameof(stream));
        }
        finally { Exit(); }
    }

    /// <summary>
    /// Returns the next nonempty owned token batch, or null after successful final EOF.
    /// Zero bytes from the stream means EOF, not a retry. Final tokens are returned before
    /// null; subsequent calls return null without reading or feeding the sealed parser.
    /// Earlier batches remain provisional until successful EOF validation.
    /// Overlapping or reentrant operations (including disposal) reject without changing state.
    /// Disposed/faulted state is checked before cancellation. Pre-cancellation does not
    /// touch the stream or parser. Any admitted read failure, including pre-cancellation,
    /// permanently faults this adapter.
    /// Cancellation never abandons an outstanding read: its completion is awaited before
    /// state is released, even for a non-cooperative stream. A read fault or invalid returned
    /// count takes precedence over cancellation; after a successful valid read cancellation
    /// is checked before feeding bytes or publishing tokens. No rollback is promised.
    /// A canceled token is honored even on an otherwise idempotent EOF call.
    /// </summary>
    public async ValueTask<CandidateUtf8XmlTokenReader.Token[]?> ReadAsync(
        CancellationToken cancellationToken = default)
    {
        Enter();
        try
        {
            if (disposed) throw new ObjectDisposedException(nameof(CandidateUtf8XmlStreamReader));
            if (faulted) throw new InvalidOperationException("Reader is faulted.");
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (eof) return null;
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int count = await stream.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
                    if ((uint)count > (uint)buffer.Length)
                        throw new IOException("Stream returned an invalid byte count.");
                    cancellationToken.ThrowIfCancellationRequested();
                    bool finalBlock = count == 0;
                    var tokens = parser.Feed(buffer.AsSpan(0, count), finalBlock, out int consumed);
                    if (consumed != count)
                        throw new InvalidOperationException("Parser did not consume the input batch.");
                    cancellationToken.ThrowIfCancellationRequested();
                    if (finalBlock) eof = true;
                    if (tokens.Length != 0) return tokens;
                    if (finalBlock) return null;
                }
            }
            catch { faulted = true; throw; }
        }
        finally { Exit(); }
    }

    /// <summary>
    /// Idempotently marks this adapter disposed without disposing the borrowed stream.
    /// Rejects while any read or disposal is in progress; does not cancel or abandon it.
    /// </summary>
    public void Dispose()
    {
        Enter();
        try { disposed = true; }
        finally { Exit(); }
    }

    private void Enter()
    {
        if (Interlocked.CompareExchange(ref operating, 1, 0) != 0)
            throw new InvalidOperationException("Reader operation already in progress.");
    }

    private void Exit() => Volatile.Write(ref operating, 0);
}
