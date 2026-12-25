using System.ComponentModel;

namespace CoreXml.Internal;

/// <summary>
/// Lazy SIMD-assisted UTF-8 line and column tracker advancing over streamed chunks via <see cref="AdvanceChunk"/>.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class Utf8LineTracker
{
    private int _line = 1;
    private int _column = 1;

    /// <summary>Advances the tracked line and column counts over <paramref name="chunk"/>.</summary>
    public void AdvanceChunk(ReadOnlySpan<byte> chunk)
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

    /// <summary>Gets the current 1-based line and column position.</summary>
    public (int Line, int Column) CurrentPosition => (_line, _column);
}
