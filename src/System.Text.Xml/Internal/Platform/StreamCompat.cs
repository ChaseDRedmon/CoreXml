namespace System.Text.Xml.Internal.Platform;

/// <summary>
/// Target-framework-specific in-memory <see cref="Stream"/> fast-path classification resolved via
/// file-suffixed partials (<c>*.net10.cs</c> / <c>*.net11.cs</c>).
/// </summary>
internal static partial class StreamCompat
{
    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="stream"/> is an exact BCL in-memory writable stream
    /// whose <c>Write(ReadOnlySpan&lt;byte&gt;)</c> is synchronous and atomic on capacity failure
    /// (<see cref="MemoryStream"/> on <c>net10.0</c>; <see cref="MemoryStream"/> and
    /// <c>WritableMemoryStream</c> on <c>net11.0+</c>).
    /// </summary>
    internal static partial bool IsDirectMemoryWriteStream(Stream stream);

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="stream"/> is an exact BCL seekable in-memory stream
    /// whose <c>Read(Span&lt;byte&gt;)</c> is synchronous and non-blocking
    /// (<see cref="MemoryStream"/> on <c>net10.0</c>; <see cref="MemoryStream"/>,
    /// <c>ReadOnlyMemoryStream</c>, and <c>WritableMemoryStream</c> on <c>net11.0+</c>).
    /// </summary>
    internal static partial bool IsDirectMemoryReadStream(Stream stream);
}
