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

        int lastNl = chunk.LastIndexOf((byte)'\n');
        if (lastNl < 0)
        {
            _column += chunk.Length;
            return;
        }

        _line += chunk[..(lastNl + 1)].Count((byte)'\n');
        _column = chunk.Length - lastNl;
    }

    internal (int Line, int Column) CurrentPosition => (_line, _column);
}
