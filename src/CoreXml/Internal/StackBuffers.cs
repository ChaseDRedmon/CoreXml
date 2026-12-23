// AsSpan() and the ref-returning indexer expose mutable views over _storage and cannot be marked readonly.
#pragma warning disable MA0102

using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace CoreXml.Internal;

/// <summary>Stack-only 4-element inline buffer replacing <c>stackalloc</c>.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public ref struct StackBuffer4<T>
{
    [InlineArray(4)]
    private struct Storage
    {
        private T _element0;
    }

    private Storage _storage;

    [UnscopedRef]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Span<T> AsSpan() => _storage;

    [UnscopedRef]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Span<T> AsSpan(int length) => ((Span<T>)_storage).Slice(0, length);

    [UnscopedRef]
    public ref T this[int index]
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => ref _storage[index];
    }
}

/// <summary>Stack-only 8-element inline buffer replacing <c>stackalloc</c>.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public ref struct StackBuffer8<T>
{
    [InlineArray(8)]
    private struct Storage
    {
        private T _element0;
    }

    private Storage _storage;

    [UnscopedRef]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Span<T> AsSpan() => _storage;

    [UnscopedRef]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Span<T> AsSpan(int length) => ((Span<T>)_storage).Slice(0, length);

    [UnscopedRef]
    public ref T this[int index]
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => ref _storage[index];
    }
}

/// <summary>Stack-only 16-element inline buffer replacing <c>stackalloc</c>.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public ref struct StackBuffer16<T>
{
    [InlineArray(16)]
    private struct Storage
    {
        private T _element0;
    }

    private Storage _storage;

    [UnscopedRef]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Span<T> AsSpan() => _storage;

    [UnscopedRef]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Span<T> AsSpan(int length) => ((Span<T>)_storage).Slice(0, length);

    [UnscopedRef]
    public ref T this[int index]
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => ref _storage[index];
    }
}

/// <summary>Stack-only 32-element inline buffer replacing <c>stackalloc</c>.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public ref struct StackBuffer32<T>
{
    [InlineArray(32)]
    private struct Storage
    {
        private T _element0;
    }

    private Storage _storage;

    [UnscopedRef]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Span<T> AsSpan() => _storage;

    [UnscopedRef]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Span<T> AsSpan(int length) => ((Span<T>)_storage).Slice(0, length);

    [UnscopedRef]
    public ref T this[int index]
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => ref _storage[index];
    }
}

/// <summary>Stack-only 64-element inline buffer replacing <c>stackalloc</c>.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public ref struct StackBuffer64<T>
{
    [InlineArray(64)]
    private struct Storage
    {
        private T _element0;
    }

    private Storage _storage;

    [UnscopedRef]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Span<T> AsSpan() => _storage;

    [UnscopedRef]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Span<T> AsSpan(int length) => ((Span<T>)_storage).Slice(0, length);

    [UnscopedRef]
    public ref T this[int index]
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => ref _storage[index];
    }
}

/// <summary>Stack-only 128-element inline buffer replacing <c>stackalloc</c>.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public ref struct StackBuffer128<T>
{
    [InlineArray(128)]
    private struct Storage
    {
        private T _element0;
    }

    private Storage _storage;

    [UnscopedRef]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Span<T> AsSpan() => _storage;

    [UnscopedRef]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Span<T> AsSpan(int length) => ((Span<T>)_storage).Slice(0, length);

    [UnscopedRef]
    public ref T this[int index]
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => ref _storage[index];
    }
}

/// <summary>Stack-only 256-element inline buffer replacing <c>stackalloc</c>.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public ref struct StackBuffer256<T>
{
    [InlineArray(256)]
    private struct Storage
    {
        private T _element0;
    }

    private Storage _storage;

    [UnscopedRef]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Span<T> AsSpan() => _storage;

    [UnscopedRef]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Span<T> AsSpan(int length) => ((Span<T>)_storage).Slice(0, length);

    [UnscopedRef]
    public ref T this[int index]
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => ref _storage[index];
    }
}

/// <summary>Stack-only 512-element inline buffer replacing <c>stackalloc</c>.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public ref struct StackBuffer512<T>
{
    [InlineArray(512)]
    private struct Storage
    {
        private T _element0;
    }

    private Storage _storage;

    [UnscopedRef]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Span<T> AsSpan() => _storage;

    [UnscopedRef]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Span<T> AsSpan(int length) => ((Span<T>)_storage).Slice(0, length);

    [UnscopedRef]
    public ref T this[int index]
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => ref _storage[index];
    }
}

/// <summary>Stack-only 1024-element inline buffer replacing <c>stackalloc</c>.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public ref struct StackBuffer1024<T>
{
    [InlineArray(1024)]
    private struct Storage
    {
        private T _element0;
    }

    private Storage _storage;

    [UnscopedRef]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Span<T> AsSpan() => _storage;

    [UnscopedRef]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Span<T> AsSpan(int length) => ((Span<T>)_storage).Slice(0, length);

    [UnscopedRef]
    public ref T this[int index]
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => ref _storage[index];
    }
}

/// <summary>Stack-only 2048-element inline buffer replacing <c>stackalloc</c>.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public ref struct StackBuffer2048<T>
{
    [InlineArray(2048)]
    private struct Storage
    {
        private T _element0;
    }

    private Storage _storage;

    [UnscopedRef]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Span<T> AsSpan() => _storage;

    [UnscopedRef]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Span<T> AsSpan(int length) => ((Span<T>)_storage).Slice(0, length);

    [UnscopedRef]
    public ref T this[int index]
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => ref _storage[index];
    }
}

/// <summary>Stack-only 4096-element inline buffer replacing <c>stackalloc</c>.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public ref struct StackBuffer4096<T>
{
    [InlineArray(4096)]
    private struct Storage
    {
        private T _element0;
    }

    private Storage _storage;

    [UnscopedRef]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Span<T> AsSpan() => _storage;

    [UnscopedRef]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Span<T> AsSpan(int length) => ((Span<T>)_storage).Slice(0, length);

    [UnscopedRef]
    public ref T this[int index]
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => ref _storage[index];
    }
}
