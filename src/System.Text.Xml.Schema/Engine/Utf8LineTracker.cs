namespace System.Text.Xml.Schema.Engine;

/// <summary>
/// Lazy SIMD-assisted UTF-8 line/column tracker advancing over streamed chunks via <see cref="AdvanceChunk"/>.
/// </summary>
internal sealed class Utf8LineTracker
{
    private int _line = 1;
    private int _column = 1;

    internal void AdvanceChunk(ReadOnlySpan<byte> chunk)
    {
        if (chunk.IsEmpty)
            return;

        ReadOnlySpan<byte> remaining = chunk;
        while (true)
        {
            int nl = remaining.IndexOf((byte)'\n');
            if (nl < 0)
            {
                _column += remaining.Length;
                break;
            }
            _line++;
            _column = 1;
            remaining = remaining[(nl + 1)..];
        }
    }

    internal (int Line, int Column) CurrentPosition => (_line, _column);
}
