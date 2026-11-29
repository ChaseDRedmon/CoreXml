using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace System.Text.Xml;

/// <summary>
/// Synchronous and asynchronous pull adapter for <see cref="Utf8XmlReader"/>.
/// Borrows a readable stream at its current position; never seeks, closes or disposes it.
/// Each instance owns one fixed input buffer of 1..65536 bytes. By default reads eagerly request that
/// entire buffer, but stop as soon as a nonempty token batch is available. The parser's
/// limits bound retained grammar and output independently of this input buffer.
/// This does not replace the serializer backend or establish XML conformance.
/// </summary>
public sealed class Utf8XmlStreamReader : IDisposable
{
    private readonly Stream stream;
    private readonly byte[] buffer;
    private readonly Utf8XmlReader parser;
    private readonly bool limitReadAheadToDocumentQuota;
    private int operating;
    private ulong completedReadBytes;
    private bool disposed, faulted, eof;

    /// <summary>
    /// The parser's cumulative physical bytes admitted by its document-byte quota before
    /// decoding; see <see cref="Utf8XmlReader.BytesProcessed"/>. Excludes transport read-ahead
    /// and bytes canceled before feeding. Observe only between settled operations, including
    /// after EOF, failure or disposal. Concurrent access is unsupported; this is not a live
    /// progress or stream-position counter. Disposal does not reset the value.
    /// </summary>
    public long BytesProcessed => parser.BytesProcessed;

    /// <summary>
    /// The parser's physical admitted-byte prefix observation; see
    /// <see cref="Utf8XmlReader.HasUtf8Preamble"/>. Excludes transport read-ahead,
    /// quota-refused bytes and bytes canceled before feeding. Observe only between settled
    /// operations, including after EOF, failure or disposal; concurrent access is unsupported.
    /// Disposal does not reset the value. This does not identify an encoding or validate XML.
    /// </summary>
    public bool? HasUtf8Preamble => parser.HasUtf8Preamble;

    /// <summary>
    /// Cumulative bytes returned by stream reads observed to complete successfully with a
    /// valid count. Atomic observation is supported during operations and after EOF, failure
    /// or disposal; the value never resets. Pending, throwing or canceled awaits and invalid
    /// counts contribute nothing. An entire valid return counts before post-read cancellation
    /// and parsing, even if either then fails. This is not stream position, upstream buffering,
    /// quota accounting or parser admission. Other concurrent access remains unsupported.
    /// </summary>
    public ulong CompletedReadBytes => Volatile.Read(ref completedReadBytes);

    /// <summary>Captures the XML 1.0 edition before any stream callback. In lexical mode
    /// Fifth admits VersionNum 1.[0-9]+; Fourth requires exactly 1.0.</summary>
    public Utf8XmlStreamReader(Stream stream, Xml10Edition edition, int bufferSize = 4096,
        Utf8XmlReader.Limits? limits = null, bool namespaceAware = false, bool lexicalMode = false,
        bool preserveDocumentWhitespace = false, bool limitReadAheadToDocumentQuota = false)
        : this(stream, bufferSize, limits, namespaceAware, lexicalMode, lexicalMode,
            preserveDocumentWhitespace, limitReadAheadToDocumentQuota, XmlEditionPolicy.IsFourth(edition)) { }

    public Utf8XmlStreamReader(Stream stream, int bufferSize = 4096,
        Utf8XmlReader.Limits? limits = null,
        bool namespaceAware = false, bool lexicalMode = false)
        : this(stream, bufferSize, limits, namespaceAware, lexicalMode, false) { }

    /// <summary>Allows XML 1.0 Fifth Edition VersionNum 1.[0-9]+ only with lexicalMode.
    /// Invalid switch combinations reject before any stream callback.</summary>
    public Utf8XmlStreamReader(Stream stream, int bufferSize, Utf8XmlReader.Limits? limits,
        bool namespaceAware, bool lexicalMode, bool allowXml10VersionNumbers)
        : this(stream, bufferSize, limits, namespaceAware, lexicalMode, allowXml10VersionNumbers, false) { }

    /// <summary>Optionally preserves normalized document whitespace tokens; requires lexicalMode.
    /// All arguments are required. Invalid switches reject before stream callbacks.</summary>
    public Utf8XmlStreamReader(Stream stream, int bufferSize, Utf8XmlReader.Limits? limits,
        bool namespaceAware, bool lexicalMode, bool allowXml10VersionNumbers, bool preserveDocumentWhitespace)
        : this(stream, bufferSize, limits, namespaceAware, lexicalMode, allowXml10VersionNumbers, preserveDocumentWhitespace, false) { }

    /// <summary>Optionally caps each stream request at the remaining document bytes plus
    /// one byte to distinguish EOF from a quota violation. Does not cap stream-internal buffering.</summary>
    public Utf8XmlStreamReader(Stream stream, int bufferSize, Utf8XmlReader.Limits? limits,
        bool namespaceAware, bool lexicalMode, bool allowXml10VersionNumbers,
        bool preserveDocumentWhitespace, bool limitReadAheadToDocumentQuota)
        : this(stream, bufferSize, limits, namespaceAware, lexicalMode, allowXml10VersionNumbers,
            preserveDocumentWhitespace, limitReadAheadToDocumentQuota, false) { }

    private Utf8XmlStreamReader(Stream stream, int bufferSize, Utf8XmlReader.Limits? limits,
        bool namespaceAware, bool lexicalMode, bool allowXml10VersionNumbers,
        bool preserveDocumentWhitespace, bool limitReadAheadToDocumentQuota, bool fourthEdition)
    {
        this.limitReadAheadToDocumentQuota = limitReadAheadToDocumentQuota;
        ArgumentNullException.ThrowIfNull(stream);
        if (bufferSize < 1 || bufferSize > 65536)
            throw new ArgumentOutOfRangeException(nameof(bufferSize));
        this.stream = stream;
        buffer = new byte[bufferSize];
        parser = new Utf8XmlReader(limits, namespaceAware, lexicalMode, allowXml10VersionNumbers, preserveDocumentWhitespace, fourthEdition);
        // CanRead is virtual user code: validation is part of the protected operation.
        Enter();
        try
        {
            if (!stream.CanRead) throw new ArgumentException("Stream must be readable.", nameof(stream));
        }
        finally { Exit(); }
    }

    /// <summary>
    /// Synchronously returns the next nonempty owned token batch, or null after successful
    /// final EOF, using Stream.Read directly without async blocking or cancellation.
    /// Empty batches continue reading; zero bytes validates final EOF. Final tokens precede
    /// null. Earlier batches remain provisional until successful EOF validation.
    /// May alternate with ReadAsync between settled operations. Overlaps (including disposal)
    /// reject without changing the active operation; admitted failures permanently fault
    /// the adapter. Never closes or disposes the borrowed stream.
    /// </summary>
    public Utf8XmlReader.Token[]? Read()
    {
        Enter();
        try
        {
            CheckState();
            try
            {
                if (eof) return null;
                while (true)
                {
                    int request = GetReadRequest();
                    int count = stream.Read(buffer, 0, request);
                    RecordRead(count, request);
                    var tokens = Feed(count);
                    if (count == 0) eof = true;
                    if (tokens.Length != 0) return tokens;
                    if (eof) return null;
                }
            }
            catch { faulted = true; throw; }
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
    public async ValueTask<Utf8XmlReader.Token[]?> ReadAsync(
        CancellationToken cancellationToken = default)
    {
        Enter();
        try
        {
            CheckState();
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (eof) return null;
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int request = GetReadRequest();
                    int count = await stream.ReadAsync(buffer.AsMemory(0, request), cancellationToken).ConfigureAwait(false);
                    RecordRead(count, request);
                    cancellationToken.ThrowIfCancellationRequested();
                    bool finalBlock = count == 0;
                    var tokens = Feed(count);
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

    private void CheckState()
    {
        if (disposed) throw new ObjectDisposedException(nameof(Utf8XmlStreamReader));
        if (faulted) throw new InvalidOperationException("Reader is faulted.");
    }

    private int GetReadRequest()
    {
        int request = buffer.Length;
        if (limitReadAheadToDocumentQuota && parser.RemainingDocumentBytes < request)
            request = (int)parser.RemainingDocumentBytes + 1;
        return request;
    }

    private void RecordRead(int count, int request)
    {
        // Signed comparisons also reject negative counts in checked builds.
        if (count < 0 || count > request)
            throw new IOException("Stream returned an invalid byte count.");
        // The operation gate provides the sole writer. All prior successful feeds
        // admit their entire reads; at most one further read of <=65536 bytes can
        // exceed the signed document quota before terminal failure, so ulong fits.
        if (count != 0)
            Volatile.Write(ref completedReadBytes, completedReadBytes + (ulong)count);
    }

    private Utf8XmlReader.Token[] Feed(int count)
    {
        var tokens = parser.Feed(buffer.AsSpan(0, count), count == 0, out int consumed);
        if (consumed != count)
            throw new InvalidOperationException("Parser did not consume the input batch.");
        return tokens;
    }

    private void Enter()
    {
        if (Interlocked.CompareExchange(ref operating, 1, 0) != 0)
            throw new InvalidOperationException("Reader operation already in progress.");
    }

    private void Exit() => Volatile.Write(ref operating, 0);
}
