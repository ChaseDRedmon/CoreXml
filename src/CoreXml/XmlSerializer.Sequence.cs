using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using CoreXml.Internal;
using CoreXml.Serialization;

namespace CoreXml;

public static partial class XmlSerializer
{
    private const int SequenceFastReadCoalesceMaxBytes = 64 * 1024;

    /// <summary>
    /// Deserializes a UTF-8 byte sequence into <typeparamref name="T"/> using the selected byte-reader profile.
    /// Single-segment sequences dispatch zero-copy directly onto the UTF-8 span fast path; small multi-segment
    /// sequences coalesce into a bounded stack or pooled buffer before falling back to streaming reads.
    /// </summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static T? Deserialize<T>(ReadOnlySequence<byte> utf8Xml, XmlSerializerOptions? options = null) =>
        (T?)Deserialize(utf8Xml, typeof(T), options);

    /// <summary>
    /// Deserializes a UTF-8 byte sequence into <paramref name="returnType"/> using the selected byte-reader profile.
    /// </summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static object? Deserialize(ReadOnlySequence<byte> utf8Xml, Type returnType, XmlSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(returnType);
        _ = ValidateRootType(returnType);
        options = Prepare(options);
        return DeserializeSequenceCore(utf8Xml, returnType, default, options, context: null);
    }

    /// <summary>
    /// Deserializes a UTF-8 byte sequence into <typeparamref name="T"/> using the context's metadata and options.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    public static T? Deserialize<T>(ReadOnlySequence<byte> utf8Xml, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return (T?)DeserializeSequenceCore(utf8Xml, typeof(T), default, context.Options, context);
    }

    /// <summary>
    /// Deserializes a UTF-8 byte sequence into <paramref name="returnType"/> using the context's metadata and options.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    public static object? Deserialize(ReadOnlySequence<byte> utf8Xml, Type returnType, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(returnType);
        ArgumentNullException.ThrowIfNull(context);
        _ = ValidateRootType(returnType);
        return DeserializeSequenceCore(utf8Xml, returnType, default, context.Options, context);
    }

    /// <summary>
    /// Deserializes a UTF-8 byte sequence into <typeparamref name="T"/> using per-call root and inherited-namespace overrides.
    /// </summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static T? Deserialize<T>(ReadOnlySequence<byte> utf8Xml, XmlRootOverride rootOverride, XmlSerializerOptions? options = null) =>
        (T?)Deserialize(utf8Xml, typeof(T), rootOverride, options);

    /// <summary>
    /// Deserializes a UTF-8 byte sequence into <paramref name="returnType"/> using per-call root and inherited-namespace overrides.
    /// </summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static object? Deserialize(ReadOnlySequence<byte> utf8Xml, Type returnType, XmlRootOverride rootOverride, XmlSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(returnType);
        _ = ValidateRootType(returnType);
        options = Prepare(options);
        ValidateRootOverride(rootOverride, options, allowOmitRootElement: false);
        return DeserializeSequenceCore(utf8Xml, returnType, rootOverride, options, context: null);
    }

    /// <summary>
    /// Deserializes a UTF-8 byte sequence into <typeparamref name="T"/> using the context's metadata and per-call
    /// root and inherited-namespace overrides.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    public static T? Deserialize<T>(ReadOnlySequence<byte> utf8Xml, XmlRootOverride rootOverride, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        ValidateRootOverride(rootOverride, context.Options, allowOmitRootElement: false);
        return (T?)DeserializeSequenceCore(utf8Xml, typeof(T), rootOverride, context.Options, context);
    }

    /// <summary>
    /// Deserializes a UTF-8 byte sequence into <paramref name="returnType"/> using the context's metadata and per-call
    /// root and inherited-namespace overrides.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    public static object? Deserialize(ReadOnlySequence<byte> utf8Xml, Type returnType, XmlRootOverride rootOverride, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(returnType);
        ArgumentNullException.ThrowIfNull(context);
        _ = ValidateRootType(returnType);
        ValidateRootOverride(rootOverride, context.Options, allowOmitRootElement: false);
        return DeserializeSequenceCore(utf8Xml, returnType, rootOverride, context.Options, context);
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static object? DeserializeSequenceCore(
        in ReadOnlySequence<byte> utf8Xml,
        Type returnType,
        XmlRootOverride rootOverride,
        XmlSerializerOptions options,
        XmlSerializerContext? context)
    {
        long totalLength = utf8Xml.Length;
        if (utf8Xml.IsSingleSegment)
        {
            if (totalLength <= SequenceFastReadCoalesceMaxBytes && totalLength <= options.MaxCharactersInDocument)
            {
                return DeserializeSpanWithOptionalContextAndOverride(utf8Xml.FirstSpan, returnType, rootOverride, options, context);
            }
            if (totalLength <= options.MaxCharactersInDocument)
            {
                ReadOnlySpan<byte> span = utf8Xml.FirstSpan;
                if (rootOverride.IsDefault)
                {
                    if (context is not null && context.TryDeserializeFast(returnType, span, out object? ctxFast))
                        return ctxFast;
                    if (Internal.ReflectionFastRead.TryDeserializeSpan(span, returnType, options, rootInfo: null, out object? refFast))
                        return refFast;
                }
                else if (Internal.ReflectionFastRead.TryDeserializeSpanWithRootOverride(span, returnType, rootOverride, options, out object? overrideFast))
                {
                    return overrideFast;
                }
            }
        }
        else if (totalLength <= SequenceFastReadCoalesceMaxBytes && totalLength <= options.MaxCharactersInDocument)
        {
            int len = (int)totalLength;
            if (len <= 2048)
                return DeserializeShortMultiSegmentSequence(in utf8Xml, len, returnType, rootOverride, options, context);

            byte[] rented = ArrayPool<byte>.Shared.Rent(len);
            try
            {
                utf8Xml.CopyTo(rented);
                return DeserializeSpanWithOptionalContextAndOverride(rented.AsSpan(0, len), returnType, rootOverride, options, context);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(rented.AsSpan(0, len));
                ArrayPool<byte>.Shared.Return(rented, clearArray: true);
            }
        }

        using var seqStream = new ReadOnlySequenceStream(utf8Xml);
        using CoreXmlReader reader = options.CreateReader(seqStream);
        if (options.TypeInfoResolver is XmlSerializerContext ctx &&
            Internal.RootOverrideFastPath.IsOptionsCompatible(options, ctx) &&
            TryDeserializeWithContextFastPath(reader, returnType, rootOverride, options, ctx, out object? contextFastValue))
        {
            return contextFastValue;
        }
        return ReadRootCore(reader, returnType, options, rootInfo: null, rootOverride: rootOverride);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static object? DeserializeShortMultiSegmentSequence(
        in ReadOnlySequence<byte> utf8Xml,
        int len,
        Type returnType,
        XmlRootOverride rootOverride,
        XmlSerializerOptions options,
        XmlSerializerContext? context)
    {
        StackBuffer2048<byte> storage = default;
        Span<byte> stackBuf = storage.AsSpan(len);
        utf8Xml.CopyTo(stackBuf);
        return DeserializeSpanWithOptionalContextAndOverride(stackBuf, returnType, rootOverride, options, context);
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static object? DeserializeSpanWithOptionalContextAndOverride(
        ReadOnlySpan<byte> span,
        Type returnType,
        XmlRootOverride rootOverride,
        XmlSerializerOptions options,
        XmlSerializerContext? context)
    {
        if (rootOverride.IsDefault)
        {
            if (context is not null)
                return Deserialize(span, returnType, context);
            return Deserialize(span, returnType, options);
        }
        return Deserialize(span, returnType, rootOverride, options);
    }

    private sealed class ReadOnlySequenceStream : Stream
    {
        private ReadOnlySequence<byte> _remaining;
        private readonly long _length;
        private long _position;

        public ReadOnlySequenceStream(ReadOnlySequence<byte> sequence)
        {
            _remaining = sequence;
            _length = sequence.Length;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _length;
        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            ValidateBufferArguments(buffer, offset, count);
            return Read(buffer.AsSpan(offset, count));
        }

        public override int Read(Span<byte> buffer)
        {
            if (buffer.IsEmpty || _remaining.IsEmpty)
                return 0;

            int total = 0;
            while (!buffer.IsEmpty && !_remaining.IsEmpty)
            {
                ReadOnlySpan<byte> seg = _remaining.FirstSpan;
                if (seg.IsEmpty)
                {
                    if (_remaining.IsSingleSegment) break;
                    SequencePosition pos = _remaining.Start;
                    _remaining.TryGet(ref pos, out _, advance: true);
                    _remaining = _remaining.Slice(pos);
                    continue;
                }
                int toCopy = Math.Min(seg.Length, buffer.Length);
                seg.Slice(0, toCopy).CopyTo(buffer);
                buffer = buffer.Slice(toCopy);
                _remaining = _remaining.Slice(toCopy);
                total += toCopy;
            }
            _position += total;
            return total;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
