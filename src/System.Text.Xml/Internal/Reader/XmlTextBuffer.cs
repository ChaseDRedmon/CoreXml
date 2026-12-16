using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.Intrinsics;

namespace System.Text.Xml.Internal.Reader;

/// <summary>Operation-local storage for a large physical XML text node.</summary>
// Keep a single mutable local per operation. Copying it would duplicate
// ownership of its rented blocks. The string.Create callback borrows them synchronously.
internal struct XmlTextBuffer : IDisposable
{
    // A short spill should not require a full input buffer. Larger nodes
    // grow by whole blocks capped at 64 KiB of character storage each.
    private const int SmallBlock = 1024;
    private const int FirstBlock = 4096;
    private const int MaxBlock = 32768;
    private List<char[]>? _full;
    private char[]? _current;
    private int _used;
    private int _length;

    internal readonly bool IsEmpty => _length == 0;

    // Match the capacity after a default builder's first append, without
    // allocating both the initial 16-character array and a continuation.
    // Larger runs go straight to pages, so they need only the small scratch.
    internal static StringBuilder Start(int count) =>
        count is > 16 and <= SmallBlock ? new StringBuilder(Math.Max(count, 32)) : new StringBuilder();

    // Without SIMD, high text used to reach the spill threshold one scalar
    // at a time. Keep that small scratch when batching those scalars so a
    // partial run does not determine the reader's retained array size.
    internal static StringBuilder StartText(ReadOnlySpan<char> run)
    {
        if (!Vector128.IsHardwareAccelerated && !Vector64.IsHardwareAccelerated &&
            run.Length is > 32 and <= SmallBlock && run[0] >= '\uD800')
            return new StringBuilder(32);

        return Start(run.Length);
    }

    // Use all the space we own. Keep tiny continuations in the builder,
    // but avoid doubling a full scratch for a split scalar or a short refill.
    // Clearing a multi-chunk builder can itself allocate.
    internal readonly bool NeedsBlock(StringBuilder scratch, int count) =>
        count > scratch.Capacity - scratch.Length &&
        (_current is not null || count > 32 - scratch.Length);

    internal void AppendRun(StringBuilder? scratch, ReadOnlySpan<char> run)
    {
        if (scratch is null) return;
        if (NeedsBlock(scratch, run.Length)) Append(scratch, run);
        else scratch.Append(run);
    }

    // Drain characters appended by the lexer and individual normalized
    // characters before adding the next run of physical text.
    internal void Append(StringBuilder scratch, ReadOnlySpan<char> run)
    {
        if (_current is null && run.Length <= SmallBlock - scratch.Length)
            _current = ArrayPool<char>.Shared.Rent(SmallBlock);
        if (scratch.Length != 0)
        {
            foreach (var chunk in scratch.GetChunks()) Append(chunk.Span);
            scratch.Clear();
        }
        Append(run);
    }

    private void Append(ReadOnlySpan<char> value)
    {
        _length = checked(_length + value.Length);
        while (!value.IsEmpty)
        {
            if (_current is null || _used == _current.Length) AddBlock();
            int count = Math.Min(value.Length, _current.Length - _used);
            value[..count].CopyTo(_current.AsSpan(_used));
            _used += count;
            value = value[count..];
        }
    }

    [MemberNotNull(nameof(_current))]
    private void AddBlock()
    {
        int size = FirstBlock;
        if (_current is not null)
        {
            size = Math.Clamp(_current.Length * 2, FirstBlock, MaxBlock);
            (_full ??= []).Add(_current);
            _current = null; // Ownership moved before the next rent can fail.
        }
        _current = ArrayPool<char>.Shared.Rent(size);
        _used = 0;
    }

    // A witnessed final run is valid until the next refill. Copy it straight
    // into the result instead of growing the scratch or renting a last page.
    private readonly ref struct TextParts(List<char[]>? full, ReadOnlySpan<char> current,
        StringBuilder tail, ReadOnlySpan<char> last)
    {
        internal readonly List<char[]>? Full = full;
        internal readonly ReadOnlySpan<char> Current = current;
        internal readonly StringBuilder Tail = tail;
        internal readonly ReadOnlySpan<char> Last = last;
    }

    internal readonly string Finish(StringBuilder tail, ReadOnlySpan<char> last = default)
    {
        if (IsEmpty && last.IsEmpty) return tail.ToString();
        return string.Create(checked(_length + tail.Length + last.Length),
            new TextParts(_full, _current.AsSpan(0, _used), tail, last), static (destination, parts) =>
            {
                if (parts.Full is not null)
                {
                    foreach (char[] block in parts.Full)
                    {
                        block.CopyTo(destination);
                        destination = destination[block.Length..];
                    }
                }
                parts.Current.CopyTo(destination);
                destination = destination[parts.Current.Length..];
                parts.Tail.CopyTo(0, destination, parts.Tail.Length);
                parts.Last.CopyTo(destination[parts.Tail.Length..]);
            });
    }

    public void Dispose()
    {
        if (_current is not null) ArrayPool<char>.Shared.Return(_current, clearArray: true);
        if (_full is not null)
        {
            foreach (char[] block in _full)
                ArrayPool<char>.Shared.Return(block, clearArray: true);
        }
        this = default;
    }
}
