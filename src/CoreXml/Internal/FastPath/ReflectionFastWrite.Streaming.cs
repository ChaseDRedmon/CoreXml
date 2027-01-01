using System.Buffers;
using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.CompilerServices;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Text;

namespace CoreXml.Internal;

internal static partial class ReflectionFastWrite
{
    // -------------------------------------------------------------------------
    // Chunked Streaming UTF-8 Fast Writer (#475): PipeWriter & Stream (>16 KiB)
    // -------------------------------------------------------------------------

    private const int StreamingStringChunkChars = 4096;
    private const int StreamingBase64ChunkBytes = 3072; // Exact multiple of 3 -> 4096 UTF-8 Base64 bytes per chunk.
    private static readonly byte[] s_defaultItemOpenTag = "<Item>"u8.ToArray();
    private static readonly byte[] s_defaultItemOpenPrefix = "<Item"u8.ToArray();
    private static readonly byte[] s_defaultItemCloseTag = "</Item>"u8.ToArray();
    private static readonly byte[] s_defaultItemEmptyTag = "<Item />"u8.ToArray();
    private static readonly byte[] s_defaultItemNilTag = Encoding.UTF8.GetBytes("<Item xsi:nil=\"true\" xmlns:xsi=\"" + XsiNamespace + "\" />");
    private static readonly byte[] s_defaultItemNilWithEmptyNsTag = Encoding.UTF8.GetBytes("<Item xsi:nil=\"true\" xmlns:xsi=\"" + XsiNamespace + "\" xmlns=\"\" />");
    private static readonly byte[] s_emptyNsDecl = " xmlns=\"\""u8.ToArray();

    internal readonly struct StreamingCollectionPlan
    {
        internal readonly bool IsArray;
        internal readonly bool IsEnumerableOnly;
        internal readonly FastScalarKind Scalar;
        internal readonly FastWritePlan? ChildPlan;
        internal readonly FastWriteProp? DictionaryProp;
        internal readonly Type? ItemType;
        internal readonly string RootName;
        internal readonly string RootNamespace;

        internal StreamingCollectionPlan(bool isArray, FastScalarKind scalar, FastWritePlan? childPlan, string rootName, string rootNamespace, bool isEnumerableOnly = false, Type? itemType = null, FastWriteProp? dictionaryProp = null)
        {
            IsArray = isArray;
            IsEnumerableOnly = isEnumerableOnly;
            Scalar = scalar;
            ChildPlan = childPlan;
            DictionaryProp = dictionaryProp;
            ItemType = itemType;
            RootName = rootName;
            RootNamespace = rootNamespace;
        }
    }

    private sealed class StreamingStage : IDisposable
    {
        internal byte[] Buffer;
        internal int Pos;
        internal readonly int FlushThreshold;
        internal readonly XmlSerializer.StreamingBufferSink Sink;

        internal StreamingStage(XmlSerializer.StreamingBufferSink sink, int flushThreshold)
        {
            Sink = sink;
            FlushThreshold = flushThreshold;
            Buffer = ArrayPool<byte>.Shared.Rent(Math.Clamp(flushThreshold, 4096, 65536));
        }

        internal bool ShouldFlush => Pos >= FlushThreshold || Sink.ShouldFlush;
        internal Span<byte> RemainingSpan => Buffer.AsSpan(Pos);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void WriteBytes(byte[] bytes)
        {
            EnsureCapacity(bytes.Length);
            bytes.AsSpan().CopyTo(Buffer.AsSpan(Pos));
            Pos += bytes.Length;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void WriteSpan(ReadOnlySpan<byte> bytes)
        {
            EnsureCapacity(bytes.Length);
            bytes.CopyTo(Buffer.AsSpan(Pos));
            Pos += bytes.Length;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void WriteByte(byte value)
        {
            EnsureCapacity(1);
            Buffer[Pos++] = value;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void EnsureCapacity(int additional)
        {
            long required = (long)Pos + additional;
            if (required <= Buffer.Length) return;
            GrowBuffer(required);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void GrowBuffer(long required)
        {
            if (required > Array.MaxLength)
                ThrowHelper.ThrowInvalidOperationException("Streaming XML buffer capacity exceeded.");
            long doubled = (long)Buffer.Length * 2;
            int next = (int)Math.Min(Math.Max(doubled, required), Array.MaxLength);
            byte[] rented = ArrayPool<byte>.Shared.Rent(next);
            byte[] old = Buffer;
            old.AsSpan(0, Pos).CopyTo(rented);
            Buffer = rented;
            ZeroingArrayPool.Return(old);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void CommitFrom(ref FastUtf8Buffer sb)
        {
            if (!sb.HasGrown)
            {
                Pos += sb.Length;
                return;
            }
            CommitGrown(ref sb);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void CommitGrown(ref FastUtf8Buffer sb)
        {
            ReadOnlySpan<byte> written = sb.WrittenSpan;
            EnsureCapacity(written.Length);
            written.CopyTo(Buffer.AsSpan(Pos));
            Pos += written.Length;
        }

        internal ValueTask FlushIfThresholdAsync(CancellationToken cancellationToken)
        {
            if (Pos >= FlushThreshold)
            {
                int count = Pos;
                Pos = 0;
                return Sink.WriteAndFlushChunkAsync(Buffer.AsMemory(0, count), cancellationToken);
            }
            if (Sink.ShouldFlush)
            {
                return Sink.FlushThresholdAsync(cancellationToken);
            }
            return default;
        }

        internal ValueTask FlushFinalAsync(CancellationToken cancellationToken)
        {
            if (Pos > 0)
            {
                int count = Pos;
                Pos = 0;
                return Sink.WriteAndFlushFinalAsync(Buffer.AsMemory(0, count), cancellationToken);
            }
            return Sink.FlushFinalAsync(cancellationToken);
        }

        public void Dispose()
        {
            byte[] buf = Buffer;
            Buffer = [];
            Pos = 0;
            if (buf.Length > 0)
                ZeroingArrayPool.Return(buf);
            Sink.Dispose();
        }
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    internal static bool TryGetStreamingCollectionPlan(
        object? value, Type type, string rootName, string rootNs,
        XmlSerializerOptions options, XmlTypeInfo? rootInfo, out StreamingCollectionPlan plan)
    {
        plan = default;
        if (value is null ||
            !type.IsInstanceOfType(value) ||
            !ReflectionFastCommon.CanUseFastWriteOptions(options, allowDataContractModes: false, rejectNamespacePrefixes: true, out bool hasDataContractDateTimeOffsetConverter, out bool hasDataContractEnumConverter, out bool hasCustomConverters))
            return false;

        if (rootInfo is not null && (rootInfo.PolymorphicBase is not null || rootInfo.IsUnion || rootInfo.SerializeHandler is not null || rootInfo.Converter is not null))
            return false;
        if (options.FindConverter(type, rootInfo) is not null)
            return false;

        if (!ReflectionFastCommon.IsSafeName(rootName, out bool valid4e) || !ReflectionFastCommon.IsSafeNamespace(rootNs))
            return false;
        if (options.XmlEdition == Xml10Edition.Fourth && !valid4e)
            return false;

        if (ReflectionFastCommon.TryClassifyDictionaryType(type, out FastCollectionKind dictKind, out Type dictValType))
        {
            if (!ReflectionFastCommon.IsGenuineFastRuntimeDictionary(value))
                return false;
            FastRootWriteEntry? dictRoot = BuildRootDictionaryWriteEntry(type, dictKind, dictValType, options, rootInfo, useDcEnums: false, useDcDto: false, out _);
            if (dictRoot is null || dictRoot.HasTextProp || dictRoot.HasRequiredAttributesWithCustomGetter ||
                options.MaxDepth < (dictRoot.IsCyclicGraph ? 1 : dictRoot.RequiredMaxDepth))
                return false;
            if (dictRoot.HasDiscriminatorCaseInsensitiveCollision && options.PropertyNameCaseInsensitive)
                return false;
            if (HasPolymorphicDeclinableCollisionRisk(dictRoot.Prop))
                return false;
            if (!string.Equals(dictRoot.Prop.Name, rootName, StringComparison.Ordinal) ||
                !string.Equals(dictRoot.Prop.NamespaceUri, rootNs, StringComparison.Ordinal))
            {
                return false;
            }
            if (options.XmlEdition == Xml10Edition.Fourth && !dictRoot.ValidForFourthEdition)
                return false;
            if ((dictRoot.HasImmutableArray || dictRoot.HasNonNullableStructProperty) && options.DefaultIgnoreCondition == XmlIgnoreCondition.WhenWritingDefault)
                return false;
            plan = new StreamingCollectionPlan(isArray: false, FastScalarKind.None, childPlan: null, rootName, rootNs, dictionaryProp: dictRoot.Prop);
            return true;
        }

        bool isArray = false;
        bool isEnumerableOnly = false;
        Type elemType;
        if (type.IsSZArray)
        {
            if (type == typeof(byte[])) return false;
            isArray = true;
            elemType = type.GetElementType()!;
        }
        else if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>) && value.GetType() == type)
        {
            elemType = type.GetGenericArguments()[0];
        }
        else if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(System.Collections.Frozen.FrozenSet<>) &&
                 ReflectionFastCommon.IsGenuineBclFrozenSet(value.GetType()))
        {
            isEnumerableOnly = true;
            elemType = type.GetGenericArguments()[0];
        }
        else if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(System.Collections.ObjectModel.ReadOnlyCollection<>) &&
                 value.GetType() == type)
        {
            isEnumerableOnly = true;
            elemType = type.GetGenericArguments()[0];
        }
        else
        {
            return false;
        }

        if (!ReflectionFastCommon.TryFindNonFastElementConverter(elemType, options, out bool hasElemConverter) || hasElemConverter)
            return false;

        Type actualItem = Nullable.GetUnderlyingType(elemType) ?? elemType;
        FastScalarKind scalar = ReflectionFastCommon.GetScalarKind(actualItem);
        if (scalar != FastScalarKind.None)
        {
            if (options.MaxDepth < 2) return false;
            plan = new StreamingCollectionPlan(isArray, scalar, null, rootName, rootNs, isEnumerableOnly, elemType);
            return true;
        }

        if (Scalar.IsSupported(elemType) || Scalar.IsSupported(actualItem))
            return false;

        bool allowNested = ReflectionFastCommon.AllowsNestedFastResolution(rootInfo, options, allowDataContractResolver: false);
        if (!allowNested || !ReflectionFastCommon.IsEligibleNestedObjectOrPolymorphicType(actualItem, options))
            return false;

        XmlTypeInfo? childInfo = ReflectionFastCommon.TryResolveChildTypeInfoNoSideEffects(actualItem, options);
        if (childInfo is null) return false;
        FastWritePlan? cp = (hasCustomConverters || options.UseCollectionPropertyNameAsItemName || options.UsesNestedDiscriminator || options.InferClosedTypePolymorphism || options.UnionClassifiers.Count > 0 || childInfo.IsUnion)
            ? BuildPlanEntry(childInfo, options, allowNested: true, prefixes: null, bodyDefaultNs: string.Empty, isDocumentRoot: false, useDataContractEnums: false, useDataContractDateTimeOffset: false, optionsScoped: true)
            : GetOrBuildPlan(childInfo, options, allowNested: true, session: null, isDocumentRoot: false);
        if (cp is null || cp.HasTextProp || (cp.HasRequiredAttributes && !cp.AllAutoProperties) || (cp.HasQNameAttributes && cp.HasNonEmptyChildElementNamespaces)) return false;
        if (HasPolymorphicDeclinableCollisionRisk(cp)) return false;
        if (!ReflectionFastCommon.CanUseFastWritePlan(cp, options, allowNested: true, hasDataContractDateTimeOffsetConverter, hasDataContractEnumConverter, extraDepth: 1))
            return false;

        plan = new StreamingCollectionPlan(isArray, FastScalarKind.None, cp, rootName, rootNs, isEnumerableOnly, elemType);
        return true;
    }

    internal static async Task WriteStreamingRootAsync(
        FastWritePlan plan, object value, XmlSerializerOptions options,
        XmlSerializer.StreamingBufferSink sink, CancellationToken cancellationToken)
    {
        if (plan.PolymorphicTable is not null)
        {
            await WritePolymorphicStreamingRootAsync(plan, value, options, sink, cancellationToken).ConfigureAwait(false);
            return;
        }
        if (plan.UnionTable is not null)
        {
            await WriteUnionStreamingRootAsync(plan, value, options, sink, cancellationToken).ConfigureAwait(false);
            return;
        }

        bool ignoreNull = options.IgnoreNullValues || options.DefaultIgnoreCondition != XmlIgnoreCondition.Never;
        bool ignoreDefault = options.DefaultIgnoreCondition == XmlIgnoreCondition.WhenWritingDefault;
        bool indented = options.WriteIndented;

        using var stage = new StreamingStage(sink, options.DefaultBufferSize);
        var scope = new QNameWriteScope(
            plan.ActiveRootPrefixes,
            options.XmlEdition,
            xsiInScope: plan.XsiPrebound,
            historyCount: plan.ActiveRootPrefixes?.History.Length ?? 1);
        if (plan.HasAttributes)
        {
            WriteStartPrefixWithAttributesToStage(stage, plan, value, plan.RootOpenPrefix, plan.RootHoistedNsPrefix, plan.RootNsSuffix, includeNs: plan.RootNsSuffix.Length != 0, plan.BodyDefaultNamespace, ignoreDefault, options.RespectNullableAnnotations, ref scope);
        }
        else
        {
            stage.WriteBytes(plan.RootOpenPrefix);
            if (plan.RootHoistedNsPrefix.Length != 0) stage.WriteBytes(plan.RootHoistedNsPrefix);
            if (plan.RootNsSuffix.Length != 0) stage.WriteBytes(plan.RootNsSuffix);
        }

        bool wrote = await WriteBodyStreamingAsync(
            stage, plan, value, plan.BodyDefaultNamespace, depth: 0, options, indented, ignoreNull, ignoreDefault, scope, cancellationToken).ConfigureAwait(false);
        if (stage.Sink.IsCompleted) return;
        cancellationToken.ThrowIfCancellationRequested();

        if (wrote)
        {
            if (indented) WriteLayoutToStage(stage, options, depth: 0);
            stage.WriteBytes(plan.RootCloseTag);
        }
        else
        {
            stage.WriteSpan(" />"u8);
        }

        await stage.FlushFinalAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
    }

    internal static async Task WriteStreamingCollectionAsync(
        StreamingCollectionPlan col, object value, XmlSerializerOptions options,
        XmlSerializer.StreamingBufferSink sink, CancellationToken cancellationToken)
    {
        bool ignoreNull = options.IgnoreNullValues || options.DefaultIgnoreCondition != XmlIgnoreCondition.Never;
        bool ignoreDefault = options.DefaultIgnoreCondition == XmlIgnoreCondition.WhenWritingDefault;
        bool indented = options.WriteIndented;
        bool itemSameNs = col.RootNamespace.Length == 0;

        using var stage = new StreamingStage(sink, options.DefaultBufferSize);
        var scope = new QNameWriteScope(rootPrefixes: null, options.XmlEdition);

        if (col.DictionaryProp is { } dictProp)
        {
            await WriteDictionaryStreamingAsync(
                stage, dictProp, value, parentNs: string.Empty, depth: -1,
                options, indented, ignoreNull, ignoreDefault, scope, cancellationToken).ConfigureAwait(false);
            if (stage.Sink.IsCompleted) return;
            cancellationToken.ThrowIfCancellationRequested();
            await stage.FlushFinalAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return;
        }

        if (col.IsEnumerableOnly)
        {
            object?[]? slot = null;
            foreach (object? item in (IEnumerable)value)
            {
                if (stage.Sink.IsCompleted) return;
                cancellationToken.ThrowIfCancellationRequested();
                ValidateListItem(col.ItemType!, item);
                if (slot is null)
                {
                    WriteUtf8RootOpenPrefix(stage, col.RootName, col.RootNamespace);
                    stage.WriteByte((byte)'>');
                    slot = new object?[1];
                }
                slot[0] = item;
                if (col.Scalar != FastScalarKind.None)
                {
                    await WriteScalarItemsStreamingAsync(
                        stage, isArray: true, slot, 1, col.Scalar,
                        s_defaultItemOpenTag, s_defaultItemOpenPrefix, s_emptyNsDecl, s_defaultItemCloseTag,
                        s_defaultItemEmptyTag, s_defaultItemNilTag, s_defaultItemNilWithEmptyNsTag,
                        itemSameNs, itemDefaultNs: string.Empty, itemDepth: 1, options, indented, scope, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await WriteNestedItemsStreamingAsync(
                        stage, isArray: true, slot, 1, col.ChildPlan!,
                        s_defaultItemOpenPrefix, s_emptyNsDecl, s_defaultItemCloseTag,
                        s_defaultItemNilTag, s_defaultItemNilWithEmptyNsTag,
                        itemNamespace: "", itemDefaultNs: "", itemSameNs, itemXsiPrebound: false, itemDepth: 1, options, indented, ignoreNull, ignoreDefault, scope, cancellationToken).ConfigureAwait(false);
                }
                if (stage.Sink.IsCompleted) return;
            }

            if (stage.Sink.IsCompleted) return;
            cancellationToken.ThrowIfCancellationRequested();
            if (slot is null)
            {
                WriteUtf8RootOpenPrefix(stage, col.RootName, col.RootNamespace);
                stage.WriteSpan(" />"u8);
            }
            else
            {
                if (indented) WriteLayoutToStage(stage, options, depth: 0);
                stage.WriteSpan("</"u8);
                WriteUtf8StringToStage(stage, col.RootName);
                stage.WriteByte((byte)'>');
            }
            await stage.FlushFinalAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return;
        }

        int count = col.IsArray ? ((Array)value).Length : ((IList)value).Count;
        if (count == 0)
        {
            WriteUtf8RootOpenPrefix(stage, col.RootName, col.RootNamespace);
            stage.WriteSpan(" />"u8);
            await stage.FlushFinalAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return;
        }

        WriteUtf8RootOpenPrefix(stage, col.RootName, col.RootNamespace);
        stage.WriteByte((byte)'>');

        if (col.Scalar != FastScalarKind.None)
        {
            await WriteScalarItemsStreamingAsync(
                stage, col.IsArray, value, count, col.Scalar,
                s_defaultItemOpenTag, s_defaultItemOpenPrefix, s_emptyNsDecl, s_defaultItemCloseTag,
                s_defaultItemEmptyTag, s_defaultItemNilTag, s_defaultItemNilWithEmptyNsTag,
                itemSameNs, itemDefaultNs: string.Empty, itemDepth: 1, options, indented, scope, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await WriteNestedItemsStreamingAsync(
                stage, col.IsArray, value, count, col.ChildPlan!,
                s_defaultItemOpenPrefix, s_emptyNsDecl, s_defaultItemCloseTag,
                s_defaultItemNilTag, s_defaultItemNilWithEmptyNsTag,
                itemNamespace: "", itemDefaultNs: "", itemSameNs, itemXsiPrebound: false, itemDepth: 1, options, indented, ignoreNull, ignoreDefault, scope, cancellationToken).ConfigureAwait(false);
        }

        if (stage.Sink.IsCompleted) return;
        cancellationToken.ThrowIfCancellationRequested();

        if (indented) WriteLayoutToStage(stage, options, depth: 0);
        stage.WriteSpan("</"u8);
        WriteUtf8StringToStage(stage, col.RootName);
        stage.WriteByte((byte)'>');

        await stage.FlushFinalAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
    }

    private static async ValueTask<bool> WriteBodyStreamingAsync(
        StreamingStage stage, FastWritePlan plan, object value, string parentNs,
        int depth, XmlSerializerOptions options, bool indented, bool ignoreNull, bool ignoreDefault,
        QNameWriteScope scope, CancellationToken cancellationToken)
    {
        if (value.GetType() != plan.Type)
            XmlThrowHelper.ThrowPolymorphismNotSupported();

        bool trackCycle = plan.IsCyclicGraph && !plan.Type.IsValueType && plan.HasNonScalarMembers;
        if (trackCycle)
            scope.PushActiveCycleRef(value);

        try
        {
            bool wrote = false;
            FastWriteProp[] elems = plan.Elements;
            for (int i = 0; i < elems.Length; i++)
            {
                if (stage.Sink.IsCompleted) return wrote;
                cancellationToken.ThrowIfCancellationRequested();

                FastWriteProp p = elems[i];
                object? member = p.Getter(value);
                wrote = await WriteSingleElementStreamingAsync(
                    stage, p, value, member, parentNs, depth, options, indented, ignoreNull, ignoreDefault, wrote, scope, cancellationToken).ConfigureAwait(false);
            }

            return wrote;
        }
        finally
        {
            if (trackCycle)
                scope.PopActiveCycleRef();
        }
    }

    private static async ValueTask<bool> WriteSingleElementStreamingAsync(
        StreamingStage stage, FastWriteProp p, object owner, object? member, string parentNs,
        int depth, XmlSerializerOptions options, bool indented, bool ignoreNull, bool ignoreDefault,
        bool wrote, QNameWriteScope scope, CancellationToken cancellationToken)
    {
        if (p.Kind is FastPropKind.ChoiceElement or FastPropKind.ChoiceCollection)
        {
            return await WriteChoicePropertyStreamingAsync(
                stage, p, owner, member, parentNs, depth, options, indented, ignoreNull, ignoreDefault, wrote, scope, cancellationToken).ConfigureAwait(false);
        }
        if (p.IgnoreMode == FastMemberIgnoreMode.AlwaysOmit)
            return wrote;
        if (member is null)
        {
            switch (p.EvaluateNullAction(options, ignoreNull, ignoreDefault))
            {
                case NullWriteAction.Omit:
                    return wrote;
                case NullWriteAction.ThrowNullable:
                    ThrowHelper.ThrowXmlProcessingException($"Member '{p.Name}' does not allow a null getter result.");
                    return wrote;
                case NullWriteAction.ThrowValueNull:
                    ThrowHelper.ThrowNullCannotRepresentInvalidOp(p.MemberType);
                    return wrote;
                default:
                    if (depth + 1 >= options.MaxDepth)
                        ThrowHelper.ThrowXmlProcessingException(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
                    if (!wrote) { stage.WriteByte((byte)'>'); wrote = true; }
                    if (indented) WriteLayoutToStage(stage, options, depth + 1);
                    WriteNilTagToStage(stage, p, p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal), ref scope);
                    if (stage.ShouldFlush)
                    {
                        await stage.FlushIfThresholdAsync(cancellationToken).ConfigureAwait(false);
                    }
                    return wrote;
            }
        }

        string? dynPfx = scope.HasSyntheticBindings && !p.HasPrefix && p.NamespaceUri.Length != 0
            ? scope.TryLookupNonEmptyPrefix(p.NamespaceUri)
            : null;

        if (p.Kind == FastPropKind.LeafConverter)
        {
            if (p.ShouldOmitNonNull(member, ignoreDefault)) return wrote;
            if (!wrote) { stage.WriteByte((byte)'>'); wrote = true; }
            if (indented) WriteLayoutToStage(stage, options, depth + 1);
            WriteLeafConverterElementToStage(stage, p, member, parentNs, depth + 1, options);
            if (stage.ShouldFlush)
            {
                await stage.FlushIfThresholdAsync(cancellationToken).ConfigureAwait(false);
            }
            return wrote;
        }

        if (p.Kind == FastPropKind.ScalarElement)
        {
            if (!p.IsPureDirect && !p.ActualType.IsInstanceOfType(member))
            {
                ThrowHelper.ThrowValueNotAssignable(p.MemberType);
            }
            if (p.ShouldOmitNonNull(member, ignoreDefault)) return wrote;
            if (depth + 1 >= options.MaxDepth)
                ThrowHelper.ThrowXmlProcessingException(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
            if (!wrote) { stage.WriteByte((byte)'>'); wrote = true; }
            if (indented) WriteLayoutToStage(stage, options, depth + 1);
            bool sameNs = dynPfx is not null || p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
            if (p.Scalar is FastScalarKind.String or FastScalarKind.Uri)
            {
                string str = p.Scalar == FastScalarKind.String ? (string)member : ((Uri)member).OriginalString;
                if (str.Length == 0)
                {
                    byte[] effEmptyTag = dynPfx is not null ? Encoding.UTF8.GetBytes("<" + dynPfx + ":" + p.Name + " />") : p.EmptyTag;
                    stage.WriteBytes(sameNs ? effEmptyTag : p.EmptyWithNsTag);
                }
                else if (str.Length > StreamingStringChunkChars)
                {
                    byte[] effOpenTag = dynPfx is not null ? Encoding.UTF8.GetBytes("<" + dynPfx + ":" + p.Name + ">") : p.OpenTag;
                    byte[] effOpenPrefix = dynPfx is not null ? Encoding.UTF8.GetBytes("<" + dynPfx + ":" + p.Name) : p.OpenPrefix;
                    byte[] effCloseTag = dynPfx is not null ? Encoding.UTF8.GetBytes("</" + dynPfx + ":" + p.Name + ">") : p.CloseTag;
                    await WriteLargeStringElementAsync(
                        stage, effOpenTag, effOpenPrefix, p.NsDecl, effCloseTag, sameNs, str, cancellationToken).ConfigureAwait(false);
                    if (stage.Sink.IsCompleted) return wrote;
                }
                else if (dynPfx is not null)
                {
                    WriteDynamicPrefixedScalarElementToStage(stage, p, dynPfx, member, parentNs, depth + 1, options, indented, ref scope);
                }
                else
                {
                    WriteShortStringElementToStage(stage, p, sameNs, str);
                }
            }
            else if (p.Scalar is FastScalarKind.ByteArray or FastScalarKind.MemoryByte or FastScalarKind.ReadOnlyMemoryByte or FastScalarKind.ArraySegmentByte)
            {
                ReadOnlyMemory<byte> rom = p.Scalar == FastScalarKind.ByteArray
                    ? (byte[])member
                    : p.Scalar == FastScalarKind.MemoryByte
                        ? (Memory<byte>)member
                        : p.Scalar == FastScalarKind.ReadOnlyMemoryByte
                            ? (ReadOnlyMemory<byte>)member
                            : ((ArraySegment<byte>)member).AsMemory();
                if (rom.IsEmpty)
                {
                    byte[] effEmptyTag = dynPfx is not null ? Encoding.UTF8.GetBytes("<" + dynPfx + ":" + p.Name + " />") : p.EmptyTag;
                    stage.WriteBytes(sameNs ? effEmptyTag : p.EmptyWithNsTag);
                }
                else if (rom.Length > StreamingBase64ChunkBytes)
                {
                    byte[] effOpenTag = dynPfx is not null ? Encoding.UTF8.GetBytes("<" + dynPfx + ":" + p.Name + ">") : p.OpenTag;
                    byte[] effOpenPrefix = dynPfx is not null ? Encoding.UTF8.GetBytes("<" + dynPfx + ":" + p.Name) : p.OpenPrefix;
                    byte[] effCloseTag = dynPfx is not null ? Encoding.UTF8.GetBytes("</" + dynPfx + ":" + p.Name + ">") : p.CloseTag;
                    await WriteLargeBase64ElementAsync(
                        stage, effOpenTag, effOpenPrefix, p.NsDecl, effCloseTag, sameNs, rom, cancellationToken).ConfigureAwait(false);
                    if (stage.Sink.IsCompleted) return wrote;
                }
                else if (dynPfx is not null)
                {
                    WriteDynamicPrefixedScalarElementToStage(stage, p, dynPfx, member, parentNs, depth + 1, options, indented, ref scope);
                }
                else
                {
                    WriteScalarElementToStage(stage, p, sameNs, member, parentNs, depth + 1, options, indented, ref scope);
                }
            }
            else if (p.Scalar == FastScalarKind.BigInteger && ((BigInteger)member).GetBitLength() > 12_000)
            {
                byte[] effOpenTag = dynPfx is not null ? Encoding.UTF8.GetBytes("<" + dynPfx + ":" + p.Name + ">") : p.OpenTag;
                byte[] effOpenPrefix = dynPfx is not null ? Encoding.UTF8.GetBytes("<" + dynPfx + ":" + p.Name) : p.OpenPrefix;
                byte[] effCloseTag = dynPfx is not null ? Encoding.UTF8.GetBytes("</" + dynPfx + ":" + p.Name + ">") : p.CloseTag;
                string bigStr = ScalarExtended.FormatBigInteger((BigInteger)member);
                await WriteLargeStringElementAsync(
                    stage, effOpenTag, effOpenPrefix, p.NsDecl, effCloseTag, sameNs, bigStr, cancellationToken).ConfigureAwait(false);
                if (stage.Sink.IsCompleted) return wrote;
            }
            else if (dynPfx is not null)
            {
                WriteDynamicPrefixedScalarElementToStage(stage, p, dynPfx, member, parentNs, depth + 1, options, indented, ref scope);
            }
            else
            {
                WriteScalarElementToStage(stage, p, sameNs, member, parentNs, depth + 1, options, indented, ref scope);
            }
            if (stage.ShouldFlush)
            {
                await stage.FlushIfThresholdAsync(cancellationToken).ConfigureAwait(false);
            }
            return wrote;
        }

        if (p.Kind == FastPropKind.NestedElement)
        {
            if ((p.HasDefaultValue || p.DefaultValueTest is not null) && p.ShouldOmitNonNull(member, ignoreDefault)) return wrote;
            FastWritePlan child = p.ChildPlan!;
            if (!p.IsPureDirect && !child.Type.IsInstanceOfType(member))
                ThrowHelper.ThrowValueNotAssignable(p.MemberType, "value");
            bool sameNs = dynPfx is not null || p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
            string childDefaultNs = dynPfx is not null || p.HasPrefix ? parentNs : p.NamespaceUri;
            byte[] elemOpenPrefix = dynPfx is not null ? Encoding.UTF8.GetBytes("<" + dynPfx + ":" + p.Name) : p.OpenPrefix;
            byte[] elemCloseTag = dynPfx is not null ? Encoding.UTF8.GetBytes("</" + dynPfx + ":" + p.Name + ">") : p.CloseTag;
            if (child.PolymorphicTable is not null)
            {
                if (!wrote) { stage.WriteByte((byte)'>'); wrote = true; }
                if (indented) WriteLayoutToStage(stage, options, depth + 1);
                await WritePolymorphicElementStreamingAsync(
                    stage, child, member, elemOpenPrefix, [], p.NsDecl, elemCloseTag,
                    p.NamespaceUri, childDefaultNs, includeNsDecl: !sameNs, isRoot: false,
                    depth + 1, options, indented, ignoreNull, ignoreDefault, scope, cancellationToken).ConfigureAwait(false);
                if (stage.Sink.IsCompleted) return wrote;
                if (stage.ShouldFlush)
                {
                    await stage.FlushIfThresholdAsync(cancellationToken).ConfigureAwait(false);
                }
                return wrote;
            }
            if (child.UnionTable is not null)
            {
                if (!wrote) { stage.WriteByte((byte)'>'); wrote = true; }
                if (indented) WriteLayoutToStage(stage, options, depth + 1);
                await WriteUnionElementStreamingAsync(
                    stage, child, member, elemOpenPrefix, [], p.NsDecl, elemCloseTag,
                    childDefaultNs, includeNsDecl: !sameNs, isRoot: false,
                    depth + 1, options, indented, ignoreNull, ignoreDefault, scope, cancellationToken).ConfigureAwait(false);
                if (stage.Sink.IsCompleted) return wrote;
                if (stage.ShouldFlush)
                {
                    await stage.FlushIfThresholdAsync(cancellationToken).ConfigureAwait(false);
                }
                return wrote;
            }
            if (member.GetType() != child.Type)
                XmlThrowHelper.ThrowPolymorphismNotSupported();
            if (depth + 1 >= options.MaxDepth)
                ThrowHelper.ThrowXmlProcessingException(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
            if (!wrote) { stage.WriteByte((byte)'>'); wrote = true; }
            if (indented) WriteLayoutToStage(stage, options, depth + 1);
            if (CanWriteFlatSynchronously(child, member, ref scope))
            {
                WriteFlatNestedElementToStage(stage, child, member, elemOpenPrefix, p.NsDecl, elemCloseTag, childDefaultNs, sameNs, depth + 1, options, indented, ignoreNull, ignoreDefault, ref scope);
            }
            else
            {
                await WriteNestedElementStreamingAsync(
                    stage, child, member, elemOpenPrefix, p.NsDecl, elemCloseTag, childDefaultNs, sameNs,
                    depth + 1, options, indented, ignoreNull, ignoreDefault, scope, cancellationToken).ConfigureAwait(false);
                if (stage.Sink.IsCompleted) return wrote;
            }
            if (stage.ShouldFlush)
            {
                await stage.FlushIfThresholdAsync(cancellationToken).ConfigureAwait(false);
            }
            return wrote;
        }

        // Collections & Dictionaries
        if (p.HasDefaultValue && p.ShouldOmitNonNull(member, ignoreDefault)) return wrote;
        if (!p.IsPureDirect && !p.MemberType.IsInstanceOfType(member))
            ThrowHelper.ThrowValueNotAssignable(p.MemberType, "value");
        if (p.Kind == FastPropKind.ArrayItemRulesCollection)
        {
            if (!wrote) { stage.WriteByte((byte)'>'); wrote = true; }
            await WriteArrayItemRulesCollectionStreamingAsync(stage, p, member, parentNs, depth, options, indented, ignoreNull, ignoreDefault, scope, cancellationToken).ConfigureAwait(false);
        }
        else if (ReflectionFastCommon.IsDictionaryPropKind(p.Kind))
        {
            if (!wrote) { stage.WriteByte((byte)'>'); wrote = true; }
            await WriteDictionaryStreamingAsync(stage, p, member, parentNs, depth, options, indented, ignoreNull, ignoreDefault, scope, cancellationToken).ConfigureAwait(false);
        }
        else if (p.IsDerivedList(member))
        {
            wrote = await WriteDerivedListStreamingAsync(stage, p, (IEnumerable)member, parentNs, depth, options,
                indented, ignoreNull, ignoreDefault, wrote, scope, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            if (p.IsUnwrapped)
            {
                bool isArr = p.Kind is FastPropKind.ScalarArray or FastPropKind.NestedArray;
                int itemCount = isArr ? ((Array)member).Length : ((IList)member).Count;
                if (itemCount == 0) return wrote;
            }
            if (!wrote) { stage.WriteByte((byte)'>'); wrote = true; }
            await WriteCollectionStreamingAsync(stage, p, member, parentNs, depth, options, indented, ignoreNull, ignoreDefault, scope, cancellationToken).ConfigureAwait(false);
        }
        if (stage.Sink.IsCompleted) return wrote;
        if (stage.ShouldFlush)
        {
            await stage.FlushIfThresholdAsync(cancellationToken).ConfigureAwait(false);
        }
        return wrote;
    }

    private static async ValueTask WriteNestedElementStreamingAsync(
        StreamingStage stage, FastWritePlan child, object member,
        byte[] openPrefix, byte[] nsDecl, byte[] closeTag, string elemNs, bool sameNs,
        int depth, XmlSerializerOptions options, bool indented, bool ignoreNull, bool ignoreDefault,
        QNameWriteScope scope, CancellationToken cancellationToken)
    {
        if (depth >= options.MaxDepth)
            ThrowHelper.ThrowXmlProcessingException(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
        int savedSyn = scope.SyntheticCount;
        int savedHistory = scope.HistoryCount;
        scope.HistoryCount++;
        try
        {
            if (child.HasAttributes)
            {
                WriteStartPrefixWithAttributesToStage(stage, child, member, openPrefix, [], nsDecl, includeNs: !sameNs, elemNs, ignoreDefault, options.RespectNullableAnnotations, ref scope);
            }
            else
            {
                stage.WriteBytes(openPrefix);
                if (!sameNs) stage.WriteBytes(nsDecl);
            }

            bool childWrote = await WriteBodyStreamingAsync(
                stage, child, member, elemNs, depth, options, indented, ignoreNull, ignoreDefault, scope, cancellationToken).ConfigureAwait(false);
            if (stage.Sink.IsCompleted) return;
            if (childWrote)
            {
                if (indented) WriteLayoutToStage(stage, options, depth);
                stage.WriteBytes(closeTag);
            }
            else
            {
                stage.WriteSpan(" />"u8);
            }
        }
        finally
        {
            scope.RestoreSyntheticCount(savedSyn);
            scope.HistoryCount = savedHistory;
        }
    }

    private static async ValueTask WriteCollectionStreamingAsync(
        StreamingStage stage, FastWriteProp p, object collectionObj, string parentNs,
        int depth, XmlSerializerOptions options, bool indented, bool ignoreNull, bool ignoreDefault,
        QNameWriteScope scope, CancellationToken cancellationToken)
    {
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        string containerDefaultNs = p.IsUnwrapped ? parentNs : (p.HasPrefix ? parentNs : p.NamespaceUri);
        bool itemSameNs = p.IsUnwrapped ? sameNs : (p.ItemHasPrefix || string.Equals(p.ItemNamespace, containerDefaultNs, StringComparison.Ordinal));
        string itemDefaultNs = p.ItemHasPrefix ? containerDefaultNs : p.ItemNamespace;

        if (!p.IsUnwrapped && depth + 1 >= options.MaxDepth)
            ThrowHelper.ThrowXmlProcessingException(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));

        int savedHistory = scope.HistoryCount;
        if (!p.IsUnwrapped && depth >= 0)
            scope.HistoryCount++;

        try
        {
            bool isArray = p.Kind is FastPropKind.ScalarArray or FastPropKind.NestedArray;
            int count = isArray ? ((Array)collectionObj).Length : ((IList)collectionObj).Count;
            if (count == 0)
            {
                if (p.IsUnwrapped) return;
                if (indented) WriteLayoutToStage(stage, options, depth + 1);
                stage.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag);
                return;
            }

            WriteCollectionStart(stage, p, sameNs, depth, options, indented);
            await WriteCollectionItemsAsync(stage, p, isArray, collectionObj, count, itemSameNs, itemDefaultNs, depth,
                options, indented, ignoreNull, ignoreDefault, scope, cancellationToken).ConfigureAwait(false);

            if (stage.Sink.IsCompleted) return;
            if (!p.IsUnwrapped)
            {
                if (indented) WriteLayoutToStage(stage, options, depth + 1);
                stage.WriteBytes(p.CloseTag);
            }
        }
        finally
        {
            scope.HistoryCount = savedHistory;
        }
    }

    private static void WriteCollectionStart(StreamingStage stage, FastWriteProp p, bool sameNs, int depth,
        XmlSerializerOptions options, bool indented)
    {
        if (!p.IsUnwrapped)
        {
            if (indented) WriteLayoutToStage(stage, options, depth + 1);
            if (sameNs)
            {
                stage.WriteBytes(p.OpenTag);
            }
            else
            {
                stage.WriteBytes(p.OpenPrefix);
                stage.WriteBytes(p.NsDecl);
                stage.WriteByte((byte)'>');
            }
        }
    }

    private static ValueTask WriteCollectionItemsAsync(
        StreamingStage stage, FastWriteProp p, bool isArray, object collectionObj, int count,
        bool itemSameNs, string itemDefaultNs, int depth, XmlSerializerOptions options, bool indented, bool ignoreNull, bool ignoreDefault,
        QNameWriteScope scope, CancellationToken cancellationToken)
    {
        int itemDepth = p.IsUnwrapped ? depth + 1 : depth + 2;
        if (p.Kind is FastPropKind.ScalarArray or FastPropKind.ScalarList)
        {
            return WriteScalarItemsStreamingAsync(
                stage, isArray, collectionObj, count, p.Scalar,
                p.ItemOpenTag, p.ItemOpenPrefix, p.ItemNsDecl, p.ItemCloseTag,
                p.ItemEmptyTag, p.ItemNilTag, p.ItemNilWithNsTag,
                itemSameNs, itemDefaultNs, itemDepth, options, indented, scope, cancellationToken);
        }

        return WriteNestedItemsStreamingAsync(
            stage, isArray, collectionObj, count, p.ChildPlan!,
            p.ItemOpenPrefix, p.ItemNsDecl, p.ItemCloseTag,
            p.ItemNilTag, p.ItemNilWithNsTag,
            p.ItemNamespace, itemDefaultNs, itemSameNs, p.XsiPrebound, itemDepth, options, indented, ignoreNull, ignoreDefault, scope, cancellationToken);
    }

    private static async ValueTask<bool> WriteDerivedListStreamingAsync(
        StreamingStage stage, FastWriteProp p, IEnumerable items, string parentNs, int depth,
        XmlSerializerOptions options, bool indented, bool ignoreNull, bool ignoreDefault, bool wrote,
        QNameWriteScope scope, CancellationToken cancellationToken)
    {
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        string containerDefaultNs = p.IsUnwrapped ? parentNs : (p.HasPrefix ? parentNs : p.NamespaceUri);
        bool itemSameNs = p.IsUnwrapped ? sameNs : (p.ItemHasPrefix || string.Equals(p.ItemNamespace, containerDefaultNs, StringComparison.Ordinal));
        string itemDefaultNs = p.ItemHasPrefix ? containerDefaultNs : p.ItemNamespace;
        Type itemType = p.ItemType;
        int savedHistory = scope.HistoryCount;
        if (!p.IsUnwrapped && depth >= 0)
            scope.HistoryCount++;
        try
        {
            // One slot lets the normal item writers handle chunking and backpressure.
            // Never enumerate ahead of the current item or retry a side-effecting source.
            object?[]? slot = null;
            foreach (object? item in items)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ValidateListItem(itemType, item);
                if (slot is null)
                {
                    if (!wrote) { stage.WriteByte((byte)'>'); wrote = true; }
                    WriteCollectionStart(stage, p, sameNs, depth, options, indented);
                    slot = new object?[1];
                }
                slot[0] = item;
                await WriteCollectionItemsAsync(stage, p, true, slot, 1, itemSameNs, itemDefaultNs, depth,
                    options, indented, ignoreNull, ignoreDefault, scope, cancellationToken).ConfigureAwait(false);
                if (stage.Sink.IsCompleted) return wrote;
            }
            if (p.IsUnwrapped) return wrote;
            if (!wrote) stage.WriteByte((byte)'>');
            if (indented) WriteLayoutToStage(stage, options, depth + 1);
            stage.WriteBytes(slot is not null ? p.CloseTag : sameNs ? p.EmptyTag : p.EmptyWithNsTag);
            return true;
        }
        finally
        {
            scope.HistoryCount = savedHistory;
        }
    }

    private static async ValueTask WriteScalarItemsStreamingAsync(
        StreamingStage stage, bool isArray, object collectionObj, int count, FastScalarKind scalar,
        byte[] itemOpenTag, byte[] itemOpenPrefix, byte[] itemNsDecl, byte[] itemCloseTag,
        byte[] itemEmptyTag, byte[] itemNilTag, byte[] itemNilWithNsTag,
        bool itemSameNs, string itemDefaultNs, int itemDepth, XmlSerializerOptions options, bool indented,
        QNameWriteScope scope, CancellationToken cancellationToken)
    {
        int index = 0;
        Array? arr = isArray ? (Array)collectionObj : null;
        IList? list = isArray ? null : (IList)collectionObj;

        while (index < count)
        {
            if (stage.Sink.IsCompleted) return;
            cancellationToken.ThrowIfCancellationRequested();

            index = WriteScalarItemsBatch(
                stage, arr, list, index, count, scalar,
                itemOpenTag, itemOpenPrefix, itemNsDecl, itemCloseTag,
                itemEmptyTag, itemNilTag, itemNilWithNsTag,
                itemSameNs, itemDefaultNs, itemDepth, options, indented, ref scope);

            if (stage.ShouldFlush)
            {
                await stage.FlushIfThresholdAsync(cancellationToken).ConfigureAwait(false);
                if (stage.Sink.IsCompleted) return;
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (index < count && scalar is FastScalarKind.String or FastScalarKind.Uri)
            {
                object? nextItem = arr is not null ? arr.GetValue(index) : list![index];
                string? largeStr = nextItem is string s ? s : (nextItem as Uri)?.OriginalString;
                if (largeStr is not null && largeStr.Length > StreamingStringChunkChars)
                {
                    if (indented) WriteLayoutToStage(stage, options, itemDepth);
                    await WriteLargeStringElementAsync(
                        stage, itemOpenTag, itemOpenPrefix, itemNsDecl, itemCloseTag, itemSameNs, largeStr, cancellationToken).ConfigureAwait(false);
                    index++;
                    if (stage.Sink.IsCompleted) return;
                    if (stage.ShouldFlush)
                    {
                        await stage.FlushIfThresholdAsync(cancellationToken).ConfigureAwait(false);
                        if (stage.Sink.IsCompleted) return;
                    }
                }
            }
            else if (index < count && scalar is FastScalarKind.ByteArray or FastScalarKind.MemoryByte or FastScalarKind.ReadOnlyMemoryByte or FastScalarKind.ArraySegmentByte)
            {
                object? nextItem = arr is not null ? arr.GetValue(index) : list![index];
                ReadOnlyMemory<byte> largeBytes = nextItem is byte[] b ? b
                    : nextItem is Memory<byte> m ? m
                    : nextItem is ReadOnlyMemory<byte> rm ? rm
                    : nextItem is ArraySegment<byte> seg ? seg.AsMemory()
                    : default;
                if (largeBytes.Length > StreamingBase64ChunkBytes)
                {
                    if (indented) WriteLayoutToStage(stage, options, itemDepth);
                    await WriteLargeBase64ElementAsync(
                        stage, itemOpenTag, itemOpenPrefix, itemNsDecl, itemCloseTag, itemSameNs, largeBytes, cancellationToken).ConfigureAwait(false);
                    index++;
                    if (stage.Sink.IsCompleted) return;
                    if (stage.ShouldFlush)
                    {
                        await stage.FlushIfThresholdAsync(cancellationToken).ConfigureAwait(false);
                        if (stage.Sink.IsCompleted) return;
                    }
                }
            }
            else if (index < count && scalar == FastScalarKind.BigInteger)
            {
                object? nextItem = arr is not null ? arr.GetValue(index) : list![index];
                if (nextItem is BigInteger bi && bi.GetBitLength() > 12_000)
                {
                    if (indented) WriteLayoutToStage(stage, options, itemDepth);
                    await WriteLargeStringElementAsync(
                        stage, itemOpenTag, itemOpenPrefix, itemNsDecl, itemCloseTag, itemSameNs, ScalarExtended.FormatBigInteger(bi), cancellationToken).ConfigureAwait(false);
                    index++;
                    if (stage.Sink.IsCompleted) return;
                    if (stage.ShouldFlush)
                    {
                        await stage.FlushIfThresholdAsync(cancellationToken).ConfigureAwait(false);
                        if (stage.Sink.IsCompleted) return;
                    }
                }
            }
        }
    }

    private static int WriteScalarItemsBatch(
        StreamingStage stage, Array? arr, IList? list, int startIndex, int count, FastScalarKind scalar,
        byte[] itemOpenTag, byte[] itemOpenPrefix, byte[] itemNsDecl, byte[] itemCloseTag,
        byte[] itemEmptyTag, byte[] itemNilTag, byte[] itemNilWithNsTag,
        bool itemSameNs, string itemDefaultNs, int itemDepth, XmlSerializerOptions options, bool indented,
        ref QNameWriteScope scope)
    {
        int threshold = stage.FlushThreshold;
        int basePos = stage.Pos;
        var sb = new FastUtf8Buffer(stage.RemainingSpan);
        int i = startIndex;
        bool mayBeEmpty = ReflectionFastCommon.IsVariableLengthScalar(scalar);
        bool isQName = ReflectionFastCommon.IsQualifiedNameScalar(scalar);
        try
        {
            for (; i < count; i++)
            {
                object? item = arr is not null ? arr.GetValue(i) : list![i];
                if (scalar is FastScalarKind.String or FastScalarKind.Uri)
                {
                    string? strCheck = item is string sc ? sc : (item as Uri)?.OriginalString;
                    if (strCheck is not null && strCheck.Length > StreamingStringChunkChars)
                        break;
                }
                else if (scalar is FastScalarKind.ByteArray or FastScalarKind.MemoryByte or FastScalarKind.ReadOnlyMemoryByte or FastScalarKind.ArraySegmentByte)
                {
                    int byteLen = item is byte[] bc ? bc.Length
                        : item is Memory<byte> mc ? mc.Length
                        : item is ReadOnlyMemory<byte> rmc ? rmc.Length
                        : item is ArraySegment<byte> segc ? segc.Count : 0;
                    if (byteLen > StreamingBase64ChunkBytes)
                        break;
                }
                else if (scalar == FastScalarKind.BigInteger && item is BigInteger bic && bic.GetBitLength() > 12_000)
                {
                    break;
                }

                if (indented) AppendLayout(ref sb, options, itemDepth);
                if (item is null)
                {
                    sb.WriteBytes(itemSameNs ? itemNilTag : itemNilWithNsTag);
                }
                else if (isQName)
                {
                    UnpackQualifiedName(item, out string localName, out string ns, out bool isEmpty);
                    if (isEmpty)
                    {
                        if (itemSameNs) sb.WriteBytes(itemEmptyTag);
                        else { sb.WriteBytes(itemOpenPrefix); sb.WriteBytes(itemNsDecl); sb.Write(" />"u8); }
                    }
                    else
                    {
                        FastUtf8Buffer.ValidateQualifiedNameForWrite(localName, ns, scope.Edition);
                        string? pfx = scope.TryLookupPrefix(ns, itemDefaultNs);
                        string? synDecl = null;
                        if (pfx is null)
                        {
                            int synIdx = 0;
                            pfx = scope.AllocateSyntheticPrefix(ref synIdx);
                            synDecl = pfx;
                        }
                        sb.WriteBytes(itemOpenPrefix);
                        if (synDecl is not null)
                        {
                            sb.Write(" xmlns:"u8);
                            sb.WriteUtf8Name(synDecl);
                            sb.Write("=\""u8);
                            FastXmlEscape.WriteAttribute(ref sb, ns);
                            sb.WriteByte((byte)'"');
                        }
                        if (!itemSameNs) sb.WriteBytes(itemNsDecl);
                        sb.WriteByte((byte)'>');
                        if (pfx.Length != 0)
                        {
                            sb.WriteUtf8Name(pfx);
                            sb.WriteByte((byte)':');
                        }
                        sb.WriteUtf8Name(localName);
                        sb.WriteBytes(itemCloseTag);
                    }
                }
                else if (scalar == FastScalarKind.DataContractDateTimeOffset)
                {
                    if (itemSameNs) sb.WriteBytes(itemOpenTag);
                    else { sb.WriteBytes(itemOpenPrefix); sb.WriteBytes(itemNsDecl); sb.WriteByte((byte)'>'); }
                    DataContractFastHelper.WriteDataContractDateTimeOffset(ref sb, (DateTimeOffset)item, itemDefaultNs, indented, options, itemDepth);
                    sb.WriteBytes(itemCloseTag);
                }
                else if (!mayBeEmpty)
                {
                    if (itemSameNs) sb.WriteBytes(itemOpenTag);
                    else { sb.WriteBytes(itemOpenPrefix); sb.WriteBytes(itemNsDecl); sb.WriteByte((byte)'>'); }
                    WriteScalarValue(scalar, item, ref sb);
                    sb.WriteBytes(itemCloseTag);
                }
                else
                {
                    int before = sb.Length;
                    if (itemSameNs) sb.WriteBytes(itemOpenTag);
                    else { sb.WriteBytes(itemOpenPrefix); sb.WriteBytes(itemNsDecl); sb.WriteByte((byte)'>'); }
                    int bodyPos = sb.Length;
                    WriteScalarValue(scalar, item, ref sb);
                    if (sb.Length > bodyPos)
                    {
                        sb.WriteBytes(itemCloseTag);
                    }
                    else
                    {
                        sb.Length = before;
                        if (itemSameNs) sb.WriteBytes(itemEmptyTag);
                        else { sb.WriteBytes(itemOpenPrefix); sb.WriteBytes(itemNsDecl); sb.Write(" />"u8); }
                    }
                }

                if (basePos + sb.Length >= threshold)
                {
                    i++;
                    break;
                }
            }
            stage.CommitFrom(ref sb);
            return i;
        }
        finally
        {
            sb.Dispose();
        }
    }

    private static async ValueTask WriteNestedItemsStreamingAsync(
        StreamingStage stage, bool isArray, object collectionObj, int count, FastWritePlan child,
        byte[] itemOpenPrefix, byte[] itemNsDecl, byte[] itemCloseTag,
        byte[] itemNilTag, byte[] itemNilWithNsTag,
        string itemNamespace, string itemDefaultNs, bool itemSameNs, bool itemXsiPrebound, int itemDepth,
        XmlSerializerOptions options, bool indented, bool ignoreNull, bool ignoreDefault,
        QNameWriteScope scope, CancellationToken cancellationToken)
    {
        Array? arr = isArray ? (Array)collectionObj : null;
        IList? list = isArray ? null : (IList)collectionObj;

        if (child.PolymorphicTable is null && child.UnionTable is null && !child.IsCyclicGraph && !scope.XsiInScope &&
            !child.HasCollections && !child.HasNestedChildren && !child.HasLeafConverters && !child.HasChoiceOrArrayItemRules && (child.AllAutoProperties || child.StringElements.Length == 0))
        {
            int index = 0;
            while (index < count)
            {
                if (stage.Sink.IsCompleted) return;
                cancellationToken.ThrowIfCancellationRequested();

                index = WriteFlatNestedItemsBatch(
                    stage, arr, list, index, count, child,
                    itemOpenPrefix, itemNsDecl, itemCloseTag, itemNilTag, itemNilWithNsTag,
                    itemDefaultNs, itemSameNs, itemDepth, options, indented, ignoreNull, ignoreDefault, ref scope);

                if (stage.ShouldFlush)
                {
                    await stage.FlushIfThresholdAsync(cancellationToken).ConfigureAwait(false);
                    if (stage.Sink.IsCompleted) return;
                    cancellationToken.ThrowIfCancellationRequested();
                }

                if (index < count && child.StringElements.Length != 0)
                {
                    object? largeItem = arr is not null ? arr.GetValue(index) : list![index];
                    if (largeItem is not null && largeItem.GetType() == child.Type && HasLargeStringElement(child, largeItem))
                    {
                        if (indented) WriteLayoutToStage(stage, options, itemDepth);
                        await WriteNestedElementStreamingAsync(
                            stage, child, largeItem, itemOpenPrefix, itemNsDecl, itemCloseTag, itemDefaultNs, itemSameNs,
                            itemDepth, options, indented, ignoreNull, ignoreDefault, scope, cancellationToken).ConfigureAwait(false);
                        index++;
                        if (stage.Sink.IsCompleted) return;
                        if (stage.ShouldFlush)
                        {
                            await stage.FlushIfThresholdAsync(cancellationToken).ConfigureAwait(false);
                            if (stage.Sink.IsCompleted) return;
                        }
                    }
                }
            }
            return;
        }

        for (int i = 0; i < count; i++)
        {
            if (stage.Sink.IsCompleted) return;
            cancellationToken.ThrowIfCancellationRequested();

            if (indented) WriteLayoutToStage(stage, options, itemDepth);
            object? item = arr is not null ? arr.GetValue(i) : list![i];
            if (item is null)
            {
                if (itemDepth >= options.MaxDepth)
                    ThrowHelper.ThrowXmlProcessingException(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
                WriteRawNilTagToStage(stage, itemOpenPrefix, itemNsDecl, itemNilTag, itemNilWithNsTag, itemSameNs, scope.XsiInScope && !itemXsiPrebound);
            }
            else if (child.PolymorphicTable is not null)
            {
                await WritePolymorphicElementStreamingAsync(
                    stage, child, item, itemOpenPrefix, [], itemNsDecl, itemCloseTag,
                    itemNamespace, itemDefaultNs, includeNsDecl: !itemSameNs, isRoot: false,
                    itemDepth, options, indented, ignoreNull, ignoreDefault, scope, cancellationToken).ConfigureAwait(false);
                if (stage.Sink.IsCompleted) return;
            }
            else if (child.UnionTable is not null)
            {
                await WriteUnionElementStreamingAsync(
                    stage, child, item, itemOpenPrefix, [], itemNsDecl, itemCloseTag,
                    itemDefaultNs, includeNsDecl: !itemSameNs, isRoot: false,
                    itemDepth, options, indented, ignoreNull, ignoreDefault, scope, cancellationToken).ConfigureAwait(false);
                if (stage.Sink.IsCompleted) return;
            }
            else
            {
                if (item.GetType() != child.Type)
                    XmlThrowHelper.ThrowPolymorphismNotSupported();
                await WriteNestedElementStreamingAsync(
                    stage, child, item, itemOpenPrefix, itemNsDecl, itemCloseTag, itemDefaultNs, itemSameNs,
                    itemDepth, options, indented, ignoreNull, ignoreDefault, scope, cancellationToken).ConfigureAwait(false);
                if (stage.Sink.IsCompleted) return;
            }

            if (stage.ShouldFlush)
            {
                await stage.FlushIfThresholdAsync(cancellationToken).ConfigureAwait(false);
                if (stage.Sink.IsCompleted) return;
            }
        }
    }

    private static int WriteFlatNestedItemsBatch(
        StreamingStage stage, Array? arr, IList? list, int startIndex, int count, FastWritePlan child,
        byte[] itemOpenPrefix, byte[] itemNsDecl, byte[] itemCloseTag,
        byte[] itemNilTag, byte[] itemNilWithNsTag,
        string itemNamespace, bool itemSameNs, int itemDepth,
        XmlSerializerOptions options, bool indented, bool ignoreNull, bool ignoreDefault,
        ref QNameWriteScope scope)
    {
        int threshold = stage.FlushThreshold;
        int basePos = stage.Pos;
        var sb = new FastUtf8Buffer(stage.RemainingSpan);
        int i = startIndex;
        try
        {
            for (; i < count; i++)
            {
                object? item = arr is not null ? arr.GetValue(i) : list![i];
                if (item is not null && child.StringElements.Length != 0 && item.GetType() == child.Type && HasLargeStringElement(child, item))
                    break;

                if (indented) AppendLayout(ref sb, options, itemDepth);
                if (item is null)
                {
                    sb.WriteBytes(itemSameNs ? itemNilTag : itemNilWithNsTag);
                }
                else
                {
                    if (item.GetType() != child.Type)
                        XmlThrowHelper.ThrowPolymorphismNotSupported();
                    int savedSyn = scope.SyntheticCount;
                    int attrSynIdx = 0;
                    sb.WriteBytes(itemOpenPrefix);
                    if (child.HasAttributes) WriteAttributes(child, item, ref sb, itemNamespace, ignoreDefault, options.RespectNullableAnnotations, ref scope, ref attrSynIdx);
                    if (!itemSameNs) sb.WriteBytes(itemNsDecl);
                    int tagEnd = sb.Length;
                    sb.WriteByte((byte)'>');
                    WriteBodyDispatch(child, item, ref sb, itemNamespace, itemDepth, options, indented, ignoreNull, ignoreDefault, ref scope);
                    scope.RestoreSyntheticCount(savedSyn);
                    if (sb.Length > tagEnd + 1) sb.WriteBytes(itemCloseTag);
                    else { sb.Length = tagEnd; sb.Write(" />"u8); }
                }

                if (basePos + sb.Length >= threshold)
                {
                    i++;
                    break;
                }
            }
            stage.CommitFrom(ref sb);
            return i;
        }
        finally
        {
            sb.Dispose();
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool CanWriteFlatSynchronously(FastWritePlan child, object instance, ref QNameWriteScope scope)
    {
        if (child.PolymorphicTable is not null || child.UnionTable is not null || child.HasChoiceOrArrayItemRules || child.IsCyclicGraph || scope.XsiInScope || scope.HasSyntheticBindings) return false;
        if (child.HasCollections || child.HasNestedChildren || child.HasLeafConverters) return false;
        if (child.StringElements.Length == 0) return true;
        if (!child.AllAutoProperties) return false;
        return !HasLargeStringElement(child, instance);
    }

    private static void WriteNilTagToStage(StreamingStage stage, FastWriteProp p, bool sameNs, ref QNameWriteScope scope)
    {
        var sb = new FastUtf8Buffer(stage.RemainingSpan);
        try
        {
            WriteNilTagScoped(ref sb, p, sameNs, ref scope);
            stage.CommitFrom(ref sb);
        }
        finally
        {
            sb.Dispose();
        }
    }

    private static void WriteRawNilTagToStage(
        StreamingStage stage, byte[] openPrefix, byte[] nsDecl, byte[] nilTag, byte[] nilWithNsTag, bool sameNs, bool omitXmlnsXsi)
    {
        if (!omitXmlnsXsi)
        {
            stage.WriteBytes(sameNs ? nilTag : nilWithNsTag);
            return;
        }
        stage.WriteBytes(openPrefix);
        stage.WriteBytes(s_xsiNilAttr);
        if (!sameNs) stage.WriteBytes(nsDecl);
        stage.WriteSpan(" />"u8);
    }

    private static void WriteDynamicPrefixedScalarElementToStage(
        StreamingStage stage, FastWriteProp p, string dynPfx, object member,
        string parentNs, int depth, XmlSerializerOptions options, bool indented, ref QNameWriteScope scope)
    {
        var sb = new FastUtf8Buffer(stage.RemainingSpan);
        try
        {
            WriteDynamicPrefixedScalarElement(p, dynPfx, member, ref sb, ref scope, parentNs, depth, options, indented);
            stage.CommitFrom(ref sb);
        }
        finally
        {
            sb.Dispose();
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool HasLargeStringElement(FastWritePlan plan, object instance)
    {
        FastWriteProp[] stringElems = plan.StringElements;
        for (int i = 0; i < stringElems.Length; i++)
        {
            object? val = stringElems[i].Getter(instance);
            if ((val is string s && s.Length > StreamingStringChunkChars) ||
                (val is Uri u && u.OriginalString.Length > StreamingStringChunkChars) ||
                (val is byte[] b && b.Length > StreamingBase64ChunkBytes) ||
                (val is Memory<byte> m && m.Length > StreamingBase64ChunkBytes) ||
                (val is ReadOnlyMemory<byte> rm && rm.Length > StreamingBase64ChunkBytes) ||
                (val is ArraySegment<byte> seg && seg.Count > StreamingBase64ChunkBytes) ||
                (val is BigInteger bi && bi.GetBitLength() > 12_000) ||
                (val is XmlHexBinary hx && hx.Bytes.Length > StreamingBase64ChunkBytes))
                return true;
        }
        return false;
    }

    private static async ValueTask WriteLargeBase64ElementAsync(
        StreamingStage stage, byte[] openTag, byte[] openPrefix, byte[] nsDecl, byte[] closeTag,
        bool sameNs, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken)
    {
        if (sameNs)
        {
            stage.WriteBytes(openTag);
        }
        else
        {
            stage.WriteBytes(openPrefix);
            stage.WriteBytes(nsDecl);
            stage.WriteByte((byte)'>');
        }

        int offset = 0;
        while (offset < bytes.Length)
        {
            if (stage.Sink.IsCompleted) return;
            cancellationToken.ThrowIfCancellationRequested();
            int chunkCount = Math.Min(StreamingBase64ChunkBytes, bytes.Length - offset);
            WriteBase64ChunkToStage(stage, bytes.Span.Slice(offset, chunkCount));
            offset += chunkCount;
            if (stage.ShouldFlush)
            {
                await stage.FlushIfThresholdAsync(cancellationToken).ConfigureAwait(false);
                if (stage.Sink.IsCompleted) return;
            }
        }
        GC.KeepAlive(bytes);
        stage.WriteBytes(closeTag);
    }

    private static void WriteBase64ChunkToStage(StreamingStage stage, ReadOnlySpan<byte> chunk)
    {
        var sb = new FastUtf8Buffer(stage.RemainingSpan);
        try
        {
            sb.WriteBase64(chunk);
            stage.CommitFrom(ref sb);
        }
        finally
        {
            sb.Dispose();
        }
    }

    private static async ValueTask WriteLargeStringElementAsync(
        StreamingStage stage, byte[] openTag, byte[] openPrefix, byte[] nsDecl, byte[] closeTag,
        bool sameNs, string text, CancellationToken cancellationToken)
    {
        FastWriteValidation.Validate(text);
        if (sameNs)
        {
            stage.WriteBytes(openTag);
        }
        else
        {
            stage.WriteBytes(openPrefix);
            stage.WriteBytes(nsDecl);
            stage.WriteByte((byte)'>');
        }

        int offset = 0;
        while (offset < text.Length)
        {
            if (stage.Sink.IsCompleted) return;
            cancellationToken.ThrowIfCancellationRequested();
            int chunkCount = Math.Min(StreamingStringChunkChars, text.Length - offset);
            if (offset + chunkCount < text.Length && char.IsHighSurrogate(text[offset + chunkCount - 1]))
                chunkCount--;
            WriteEscapedChunkToStage(stage, text.AsSpan(offset, chunkCount));
            offset += chunkCount;
            if (stage.ShouldFlush)
            {
                await stage.FlushIfThresholdAsync(cancellationToken).ConfigureAwait(false);
                if (stage.Sink.IsCompleted) return;
            }
        }
        stage.WriteBytes(closeTag);
    }

    private static void WriteEscapedChunkToStage(StreamingStage stage, ReadOnlySpan<char> chunk)
    {
        var sb = new FastUtf8Buffer(stage.RemainingSpan);
        try
        {
            FastXmlEscape.WriteText(ref sb, chunk);
            stage.CommitFrom(ref sb);
        }
        finally
        {
            sb.Dispose();
        }
    }

    private static void WriteStartPrefixWithAttributesToStage(
        StreamingStage stage, FastWritePlan plan, object instance,
        byte[] openPrefix, byte[] hoistedNsPrefix, byte[] nsDecl, bool includeNs, string elemDefaultNs,
        bool ignoreDefault, bool respectNullable, ref QNameWriteScope scope)
    {
        var sb = new FastUtf8Buffer(stage.RemainingSpan);
        try
        {
            int attrSynIdx = 0;
            sb.WriteBytes(openPrefix);
            if (hoistedNsPrefix.Length != 0) sb.WriteBytes(hoistedNsPrefix);
            WriteAttributes(plan, instance, ref sb, elemDefaultNs, ignoreDefault, respectNullable, ref scope, ref attrSynIdx);
            if (includeNs) sb.WriteBytes(nsDecl);
            stage.CommitFrom(ref sb);
        }
        finally
        {
            sb.Dispose();
        }
    }

    private static void WriteLeafConverterElementToStage(
        StreamingStage stage, FastWriteProp p, object member, string parentNs, int depth, XmlSerializerOptions options)
    {
        var sb = new FastUtf8Buffer(stage.RemainingSpan);
        try
        {
            FastConverterBridge.WriteLeafWithConverter(
                ref sb, p.LeafConverter!, member, p.MemberType, p.Name, p.NamespaceUri, parentNs, depth, options);
            stage.CommitFrom(ref sb);
        }
        finally
        {
            sb.Dispose();
        }
    }

    private static void WriteShortStringElementToStage(StreamingStage stage, FastWriteProp p, bool sameNs, string str)
    {
        var sb = new FastUtf8Buffer(stage.RemainingSpan);
        try
        {
            WriteOpenTag(ref sb, p, sameNs);
            FastXmlEscape.WriteValidatedText(ref sb, str.AsSpan());
            sb.WriteBytes(p.CloseTag);
            stage.CommitFrom(ref sb);
        }
        finally
        {
            sb.Dispose();
        }
    }

    private static void WriteScalarElementToStage(
        StreamingStage stage, FastWriteProp p, bool sameNs, object member,
        string parentNs, int depth, XmlSerializerOptions options, bool indented, ref QNameWriteScope scope)
    {
        var sb = new FastUtf8Buffer(stage.RemainingSpan);
        try
        {
            if (p.Scalar == FastScalarKind.DataContractDateTimeOffset || ReflectionFastCommon.IsVariableLengthScalar(p.Scalar))
            {
                WriteScalarElementInterpreted(p, sameNs, member, ref sb, ref scope, parentNs, depth, options, indented);
            }
            else
            {
                WriteOpenTag(ref sb, p, sameNs);
                WriteScalarValue(p.Scalar, member, ref sb);
                sb.WriteBytes(p.CloseTag);
            }
            stage.CommitFrom(ref sb);
        }
        finally
        {
            sb.Dispose();
        }
    }

    private static void WriteFlatNestedElementToStage(
        StreamingStage stage, FastWritePlan child, object member,
        byte[] openPrefix, byte[] nsDecl, byte[] closeTag, string elemNs, bool sameNs,
        int depth, XmlSerializerOptions options, bool indented, bool ignoreNull, bool ignoreDefault,
        ref QNameWriteScope scope)
    {
        var sb = new FastUtf8Buffer(stage.RemainingSpan);
        try
        {
            int savedSyn = scope.SyntheticCount;
            int attrSynIdx = 0;
            sb.WriteBytes(openPrefix);
            if (child.HasAttributes) WriteAttributes(child, member, ref sb, elemNs, ignoreDefault, options.RespectNullableAnnotations, ref scope, ref attrSynIdx);
            if (!sameNs) sb.WriteBytes(nsDecl);
            int tagEnd = sb.Length;
            sb.WriteByte((byte)'>');
            WriteBodyDispatch(child, member, ref sb, elemNs, depth, options, indented, ignoreNull, ignoreDefault, ref scope);
            scope.RestoreSyntheticCount(savedSyn);
            if (sb.Length > tagEnd + 1) sb.WriteBytes(closeTag);
            else { sb.Length = tagEnd; sb.Write(" />"u8); }
            stage.CommitFrom(ref sb);
        }
        finally
        {
            sb.Dispose();
        }
    }

    private static void WriteLayoutToStage(StreamingStage stage, XmlSerializerOptions options, int depth)
    {
        var sb = new FastUtf8Buffer(stage.RemainingSpan);
        try
        {
            AppendLayout(ref sb, options, depth);
            stage.CommitFrom(ref sb);
        }
        finally
        {
            sb.Dispose();
        }
    }

    private static void WriteUtf8RootOpenPrefix(StreamingStage stage, string rootName, string rootNamespace)
    {
        stage.WriteByte((byte)'<');
        WriteUtf8StringToStage(stage, rootName);
        if (rootNamespace.Length != 0)
        {
            stage.WriteSpan(" xmlns=\""u8);
            WriteUtf8StringToStage(stage, EscapeAttr(rootNamespace));
            stage.WriteByte((byte)'"');
        }
    }

    private static void WriteUtf8StringToStage(StreamingStage stage, string text)
    {
        int byteCount = Encoding.UTF8.GetByteCount(text);
        stage.EnsureCapacity(byteCount);
        stage.Pos += Encoding.UTF8.GetBytes(text, stage.RemainingSpan);
    }
}
