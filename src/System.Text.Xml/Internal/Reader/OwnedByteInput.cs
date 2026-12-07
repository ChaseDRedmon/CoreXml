namespace System.Text.Xml.Internal.Reader;

// Only the contiguous serializer overloads create this private copy. Borrowed streams
// never supply a capacity hint, even when seekable or backed by a byte array.
internal sealed class OwnedByteInput : MemoryStream
{
    internal OwnedByteInput(ReadOnlySpan<byte> input) : base(input.ToArray(), writable: false)
        => BufferSize = Math.Clamp(input.Length, 4, 4096);

    // The byte bridge needs four bytes for signature selection; the character buffer
    // keeps its existing capacity and refill request policy.
    internal int BufferSize { get; }
}
