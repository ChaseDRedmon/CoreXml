using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Numerics;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml;
using CoreXml.Internal.Platform;
using CoreXml.Serialization;

namespace CoreXml.Internal;

internal static partial class ReflectionFastWrite
{
    // -------------------------------------------------------------------------
    // JIT-Only DynamicMethod Compiled Body Writer (RuntimeFeature.IsDynamicCodeSupported)
    // -------------------------------------------------------------------------

    internal const int CompilationUncompiled = 0;
    internal const int CompilationInProgress = 1;
    internal const int CompilationCompleted = 2;

    private static readonly Lock s_compileLock = new();

    private static readonly MethodInfo s_getTypeMethod = typeof(object).GetMethod(nameof(object.GetType))!;
    private static readonly MethodInfo s_getTypeFromHandle = typeof(Type).GetMethod(nameof(Type.GetTypeFromHandle))!;
    private static readonly MethodInfo s_throwPoly = typeof(ReflectionFastWrite).GetMethod(nameof(ThrowPolymorphism), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeStringElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteStringElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeBoolElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteBoolElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeByteElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteByteElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeSByteElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteSByteElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeInt16Elem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteInt16ElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeUInt16Elem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteUInt16ElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeInt32Elem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteInt32ElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeUInt32Elem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteUInt32ElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeInt64Elem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteInt64ElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeUInt64Elem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteUInt64ElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeDoubleElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteDoubleElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeSingleElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteSingleElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeDecimalElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteDecimalElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeDateTimeElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteDateTimeElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeDateTimeOffsetElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteDateTimeOffsetElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeTimeSpanElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteTimeSpanElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeGuidElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteGuidElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeByteArrayElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteByteArrayElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeCharElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteCharElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeHalfElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteHalfElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeInt128Elem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteInt128ElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeUInt128Elem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteUInt128ElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeDateOnlyElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteDateOnlyElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeTimeOnlyElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteTimeOnlyElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeHexBinaryElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteHexBinaryElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeMemoryByteElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteMemoryByteElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeReadOnlyMemoryByteElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteReadOnlyMemoryByteElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeUriElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteUriElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeVersionElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteVersionElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeBigIntegerElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteBigIntegerElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeRuneElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteRuneElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeIPAddressElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteIPAddressElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeIPNetworkElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteIPNetworkElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeIPEndPointElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteIPEndPointElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeTimeZoneInfoElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteTimeZoneInfoElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeCultureInfoElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteCultureInfoElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeComplexElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteComplexElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeArraySegmentByteElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteArraySegmentByteElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeQualifiedNameElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteQualifiedNameElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeExpandedNameElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteExpandedNameElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeEnumElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteEnumElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeExtendedEnumElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteExtendedEnumElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeDataContractEnumElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteDataContractEnumElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeDcDateTimeOffsetElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteDataContractDateTimeOffsetElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeExtendedNumericElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteExtendedNumericElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeNullableScalarElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteNullableScalarElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeNullableDataContractEnumElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteNullableDataContractEnumElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeNullableDcDateTimeOffsetElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteNullableDataContractDateTimeOffsetElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeStringArrayElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteStringArrayElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeStringListElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteStringListElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeByteArrayArrayElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteByteArrayArrayElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeByteArrayListElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteByteArrayListElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeUriArrayElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteUriArrayElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeUriListElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteUriListElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeVersionArrayElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteVersionArrayElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeVersionListElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteVersionListElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeRefScalarArrayElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteRefScalarArrayElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeRefScalarListElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteRefScalarListElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeRefScalarSeqElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteRefScalarSequenceElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeRefScalarImmElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteRefScalarImmutableArrayElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeScalarArrayElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteScalarArrayElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeScalarListElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteScalarListElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeNullableScalarArrayElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteNullableScalarArrayElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeNullableScalarListElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteNullableScalarListElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeNestedElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteNestedElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeNestedStructElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteNestedStructElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeNestedNullableStructElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteNestedNullableStructElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeNestedListElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteNestedListElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeNestedArrayElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteNestedArrayElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeNestedStructListElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteNestedStructListElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeNestedStructArrayElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteNestedStructArrayElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeNestedStructImmElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteNestedStructImmutableArrayElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeNestedStructSeqElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteNestedStructSequenceElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeNestedNullableStructListElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteNestedNullableStructListElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeNestedNullableStructArrayElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteNestedNullableStructArrayElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeNestedNullableStructImmElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteNestedNullableStructImmutableArrayElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeNestedNullableStructSeqElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteNestedNullableStructSequenceElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeStructStringAttr = typeof(ReflectionFastWrite).GetMethod(nameof(WriteStructStringAttrHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeStructValueAttr = typeof(ReflectionFastWrite).GetMethod(nameof(WriteStructValueAttrHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeStructNullableValueAttr = typeof(ReflectionFastWrite).GetMethod(nameof(WriteStructNullableValueAttrHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeStructBoxedAttr = typeof(ReflectionFastWrite).GetMethod(nameof(WriteStructBoxedAttrHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeStructStringText = typeof(ReflectionFastWrite).GetMethod(nameof(WriteStructStringTextHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeStructValueText = typeof(ReflectionFastWrite).GetMethod(nameof(WriteStructValueTextHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeStructNullableValueText = typeof(ReflectionFastWrite).GetMethod(nameof(WriteStructNullableValueTextHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeStructBoxedText = typeof(ReflectionFastWrite).GetMethod(nameof(WriteStructBoxedTextHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeNonNullStructRootFromNullable = typeof(ReflectionFastWrite).GetMethod(nameof(WriteNonNullStructRootFromNullableHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeRootNilTag = typeof(ReflectionFastWrite).GetMethod(nameof(WriteRootNilTagHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeStringSeqElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteStringSequenceElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeStringImmElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteStringImmutableArrayElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeByteArraySeqElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteByteArraySequenceElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeByteArrayImmElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteByteArrayImmutableArrayElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeUriSeqElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteUriSequenceElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeUriImmElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteUriImmutableArrayElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeVersionSeqElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteVersionSequenceElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeVersionImmElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteVersionImmutableArrayElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeScalarSeqElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteScalarSequenceElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeScalarImmElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteScalarImmutableArrayElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeNullableScalarSeqElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteNullableScalarSequenceElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeNullableScalarImmElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteNullableScalarImmutableArrayElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeNestedSeqElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteNestedSequenceElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeNestedImmElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteNestedImmutableArrayElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeSingleCompiledElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteSingleElementFromCompiledHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_throwIfDisallowedNull = typeof(ReflectionFastWrite).GetMethod(nameof(ThrowIfDisallowedNullHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly FieldInfo s_literalsField = typeof(FastWritePlan).GetField(nameof(FastWritePlan.Literals), BindingFlags.NonPublic | BindingFlags.Instance)!;
    private static readonly FieldInfo s_elementsField = typeof(FastWritePlan).GetField(nameof(FastWritePlan.Elements), BindingFlags.NonPublic | BindingFlags.Instance)!;
    private static readonly FieldInfo s_childPlansField = typeof(FastWritePlan).GetField(nameof(FastWritePlan.ChildPlans), BindingFlags.NonPublic | BindingFlags.Instance)!;

    private static bool CanCompileBodyElements(FastWritePlan plan)
    {
        if (plan.Elements.Length == 0 || plan.IsCyclicGraph || plan.PolymorphicTable is not null ||
            plan.UnionTable is not null || plan.HasChoiceOrArrayItemRules) return false;
        if (plan.HasQNameAttributes && plan.HasNonEmptyChildElementNamespaces) return false;
        if (HasPolymorphicDeclinableCollisionRisk(plan)) return false;
        for (int i = 0; i < plan.Elements.Length; i++)
        {
            FastWriteProp p = plan.Elements[i];
            if (!p.IsCollectionNullable) return false;
            if (p.AutoProp?.GetMethod is null && p.ClrField is null) return false;
            if (p.Kind == FastPropKind.ScalarElement)
            {
                if (p.Scalar == FastScalarKind.None) return false;
                if (!p.IsNullableValueType &&
                    p.Scalar is not (FastScalarKind.Enum or FastScalarKind.ExtendedEnum or FastScalarKind.DataContractEnum or FastScalarKind.DataContractDateTimeOffset or FastScalarKind.ExtendedNumeric or FastScalarKind.XmlQualifiedName or FastScalarKind.XmlExpandedName) &&
                    GetCompiledScalarHelper(p.Scalar) is null)
                    return false;
            }
            else if (p.Kind is FastPropKind.ScalarArray or FastPropKind.ScalarList or FastPropKind.ScalarDictionary)
            {
                if (p.Scalar == FastScalarKind.None) return false;
            }
            else if (p.Kind is FastPropKind.NestedElement or FastPropKind.NestedList or FastPropKind.NestedArray or FastPropKind.NestedDictionary)
            {
                if (p.ChildPlan is null) return false;
            }
            else if (p.Kind == FastPropKind.CollectionDictionary)
            {
                if (p.ValueProp is null) return false;
            }
            else if (p.Kind == FastPropKind.LeafConverter)
            {
                if (p.LeafConverter is null) return false;
            }
            else
            {
                return false;
            }
        }
        return true;
    }

    [UnconditionalSuppressMessage("Trimming", "IL2060", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported; only closed internal write helpers are instantiated on JIT.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported; interpreted fallback handles AOT.")]
    private static void PrecompileChildWritePlanTree(FastWritePlan cp)
    {
        if (Volatile.Read(ref cp.CompilationState) == CompilationCompleted)
            return;

        if (cp.UnionTable is { } unionTable)
        {
            lock (s_compileLock)
            {
                if (cp.CompilationState != CompilationUncompiled)
                    return;

                int nextState = CompilationUncompiled;
                cp.CompilationState = CompilationInProgress;
                try
                {
                    PrecompileUnionChildPlans(unionTable);
                    nextState = CompilationCompleted;
                }
                finally
                {
                    Volatile.Write(ref cp.CompilationState, nextState);
                }
            }
            return;
        }
        if (cp.PolymorphicTable is { } table)
        {
            lock (s_compileLock)
            {
                if (cp.CompilationState != CompilationUncompiled)
                    return;

                int nextState = CompilationUncompiled;
                cp.CompilationState = CompilationInProgress;
                try
                {
                    if (table.BasePlan is { } bp && !bp.Type.IsValueType && Volatile.Read(ref bp.CompilationState) != CompilationCompleted)
                        TryEnsureCompiledWriter(bp);
                    FastPolymorphicWriteEntry[] entries = table.Entries;
                    for (int i = 0; i < entries.Length; i++)
                    {
                        FastWritePlan dp = entries[i].DerivedPlan;
                        if (!dp.Type.IsValueType && Volatile.Read(ref dp.CompilationState) != CompilationCompleted)
                            TryEnsureCompiledWriter(dp);
                    }
                    nextState = CompilationCompleted;
                }
                finally
                {
                    Volatile.Write(ref cp.CompilationState, nextState);
                }
            }
            return;
        }
        if (!cp.Type.IsValueType && Volatile.Read(ref cp.CompilationState) != CompilationCompleted)
            TryEnsureCompiledWriter(cp);
    }

    [UnconditionalSuppressMessage("Trimming", "IL2060", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported; only closed internal write helpers are instantiated on JIT.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported; interpreted fallback handles AOT.")]
    private static CompiledBodyWriter? TryEnsureCompiledWriter(FastWritePlan plan)
    {
        if (!RuntimeFeature.IsDynamicCodeSupported) return null;
        if (Volatile.Read(ref plan.CompilationState) == CompilationCompleted)
            return plan.CompiledBody;

        lock (s_compileLock)
        {
            if (plan.CompilationState != CompilationUncompiled)
                return plan.CompiledBody;

            int nextState = CompilationUncompiled;
            plan.CompilationState = CompilationInProgress;
            try
            {
                if (!CanCompileBodyElements(plan))
                {
                    nextState = CompilationCompleted;
                    return null;
                }

                // Pre-compile reference child plans so nested calls dispatch directly without re-checking.
                for (int i = 0; i < plan.ChildPlans.Length; i++)
                {
                    if (plan.ChildPlans[i] is { } cp)
                        PrecompileChildWritePlanTree(cp);
                }

                var dm = new DynamicMethod(
                    "StxFastWrite_" + plan.Type.Name,
                    typeof(void),
                    [typeof(FastWritePlan), typeof(object), typeof(FastUtf8Buffer).MakeByRefType(), typeof(string), typeof(int), typeof(XmlSerializerOptions), typeof(bool), typeof(bool)],
                    typeof(ReflectionFastWrite).Module,
                    skipVisibility: true);

                ILGenerator il = dm.GetILGenerator();
                LocalBuilder typedLocal = il.DeclareLocal(plan.Type);
                LocalBuilder literalsLocal = il.DeclareLocal(typeof(byte[][]));

                // Exact runtime type check: if (instance.GetType() != typeof(T)) ThrowPolymorphism();
                Label typeOk = il.DefineLabel();
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Callvirt, s_getTypeMethod);
                il.Emit(OpCodes.Ldtoken, plan.Type);
                il.Emit(OpCodes.Call, s_getTypeFromHandle);
                il.Emit(OpCodes.Beq_S, typeOk);
                il.Emit(OpCodes.Call, s_throwPoly);
                il.MarkLabel(typeOk);

                // var o = (T)instance;
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(plan.Type.IsValueType ? OpCodes.Unbox_Any : OpCodes.Castclass, plan.Type);
                il.Emit(OpCodes.Stloc, typedLocal);

                // byte[][] lits = plan.Literals;
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, s_literalsField);
                il.Emit(OpCodes.Stloc, literalsLocal);

                EmitBodyElementsIL(il, plan, typedLocal, ownerIsByRefArg1: false, literalsLocal);

                il.Emit(OpCodes.Ret);
                var compiled = dm.CreateDelegate<CompiledBodyWriter>();
                plan.CompiledBody = compiled;
                nextState = CompilationCompleted;
                return compiled;
            }
            finally
            {
                Volatile.Write(ref plan.CompilationState, nextState);
            }
        }
    }

    [UnconditionalSuppressMessage("Trimming", "IL2060", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported; only closed internal write helpers are instantiated on JIT.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported; interpreted fallback handles AOT.")]
    private static void EmitBodyElementsIL(ILGenerator il, FastWritePlan plan, LocalBuilder? typedLocal, bool ownerIsByRefArg1, LocalBuilder literalsLocal)
    {
        bool ownerIsValueType = plan.Type.IsValueType;
        for (int i = 0; i < plan.Elements.Length; i++)
        {
            FastWriteProp p = plan.Elements[i];
            if (p.IgnoreMode == FastMemberIgnoreMode.AlwaysOmit)
                continue;
            int litBase = p.LiteralBase;

            if (p.Kind is FastPropKind.LeafConverter or FastPropKind.CollectionDictionary || p.HasDefaultValue || p.DefaultValueTest is not null)
            {
                il.Emit(OpCodes.Ldarg_2); // ref sb
                EmitLoadPropMember(il, ownerIsValueType, typedLocal, ownerIsByRefArg1, p);
                if (p.MemberType.IsValueType)
                    il.Emit(OpCodes.Box, p.MemberType);
                il.Emit(OpCodes.Ldarg_0); // plan
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, s_elementsField);
                il.Emit(OpCodes.Ldc_I4, i);
                il.Emit(OpCodes.Ldelem_Ref);
                il.Emit(OpCodes.Ldarg_3); // parentNs
                il.Emit(OpCodes.Ldarg, 4); // depth
                il.Emit(OpCodes.Ldarg, 5); // options
                il.Emit(OpCodes.Ldarg, 6); // optIgnoreNull
                il.Emit(OpCodes.Ldarg, 7); // optIgnoreDefault
                il.Emit(OpCodes.Call, s_writeSingleCompiledElem);
                continue;
            }

            if (p.Kind == FastPropKind.ScalarElement)
            {
                LocalBuilder? checkedMemberLocal = EmitNullableAnnotationGuardIfNeeded(il, ownerIsValueType, typedLocal, ownerIsByRefArg1, p, i);
                if (ReflectionFastCommon.IsQualifiedNameScalar(p.Scalar))
                {
                    il.Emit(OpCodes.Ldarg_2); // ref sb
                    EmitLoadCheckedOrPropMember(il, ownerIsValueType, typedLocal, ownerIsByRefArg1, p, checkedMemberLocal);
                    il.Emit(OpCodes.Ldarg_0); // plan
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldfld, s_elementsField);
                    il.Emit(OpCodes.Ldc_I4, i);
                    il.Emit(OpCodes.Ldelem_Ref);
                    il.Emit(OpCodes.Ldarg_3); // parentNs
                    il.Emit(OpCodes.Ldarg, 5); // options
                    EmitEffectiveIgnoreNull(il, p.IgnoreMode, optIgnoreNullArg: 6);
                    il.Emit(OpCodes.Call, p.Scalar == FastScalarKind.XmlQualifiedName ? s_writeQualifiedNameElem : s_writeExpandedNameElem);
                }
                else if (p.Scalar == FastScalarKind.DataContractDateTimeOffset)
                {
                    string elemDefaultNs = p.HasPrefix ? plan.BodyDefaultNamespace : p.NamespaceUri;
                    il.Emit(OpCodes.Ldarg_2); // ref sb
                    EmitLoadCheckedOrPropMember(il, ownerIsValueType, typedLocal, ownerIsByRefArg1, p, checkedMemberLocal);
                    EmitLoadLiteral(il, literalsLocal, litBase);     // OpenTag / OpenWithNsTag
                    EmitLoadLiteral(il, literalsLocal, litBase + 1); // CloseTag
                    if (p.IsNullableValueType)
                    {
                        EmitLoadLiteral(il, literalsLocal, litBase + 3); // NilTag / NilWithNsTag
                        il.Emit(OpCodes.Ldstr, elemDefaultNs);
                        EmitEffectiveIgnoreNull(il, p.IgnoreMode, optIgnoreNullArg: 6);
                        il.Emit(OpCodes.Call, s_writeNullableDcDateTimeOffsetElem);
                    }
                    else
                    {
                        il.Emit(OpCodes.Ldstr, elemDefaultNs);
                        EmitEffectiveIgnoreDefault(il, p.IgnoreMode, optIgnoreDefaultArg: 7);
                        il.Emit(OpCodes.Call, s_writeDcDateTimeOffsetElem);
                    }
                }
                else if (p.IsNullableValueType)
                {
                    MethodInfo helper = (p.Scalar == FastScalarKind.DataContractEnum
                        ? s_writeNullableDataContractEnumElem
                        : s_writeNullableScalarElem).MakeGenericMethod(p.ActualType);
                    il.Emit(OpCodes.Ldarg_2); // ref sb
                    EmitLoadCheckedOrPropMember(il, ownerIsValueType, typedLocal, ownerIsByRefArg1, p, checkedMemberLocal);
                    EmitLoadLiteral(il, literalsLocal, litBase);     // OpenTag / OpenWithNsTag
                    EmitLoadLiteral(il, literalsLocal, litBase + 1); // CloseTag
                    EmitLoadLiteral(il, literalsLocal, litBase + 2); // EmptyTag / EmptyWithNsTag
                    EmitLoadLiteral(il, literalsLocal, litBase + 3); // NilTag / NilWithNsTag
                    EmitEffectiveIgnoreNull(il, p.IgnoreMode, optIgnoreNullArg: 6);
                    il.Emit(OpCodes.Call, helper);
                }
                else
                {
                    MethodInfo helper = p.Scalar switch
                    {
                        FastScalarKind.Enum => s_writeEnumElem.MakeGenericMethod(p.ActualType),
                        FastScalarKind.ExtendedEnum => s_writeExtendedEnumElem.MakeGenericMethod(p.ActualType),
                        FastScalarKind.DataContractEnum => s_writeDataContractEnumElem.MakeGenericMethod(p.ActualType),
                        FastScalarKind.ExtendedNumeric => s_writeExtendedNumericElem.MakeGenericMethod(p.ActualType),
                        _ => GetCompiledScalarHelper(p.Scalar)!
                    };
                    il.Emit(OpCodes.Ldarg_2); // ref sb
                    EmitLoadCheckedOrPropMember(il, ownerIsValueType, typedLocal, ownerIsByRefArg1, p, checkedMemberLocal);
                    EmitLoadLiteral(il, literalsLocal, litBase);     // OpenTag / OpenWithNsTag
                    EmitLoadLiteral(il, literalsLocal, litBase + 1); // CloseTag
                    if (ReflectionFastCommon.IsReferenceScalar(p.Scalar))
                    {
                        EmitLoadLiteral(il, literalsLocal, litBase + 2); // EmptyTag / EmptyWithNsTag
                        EmitLoadLiteral(il, literalsLocal, litBase + 3); // NilTag / NilWithNsTag
                        EmitEffectiveIgnoreNull(il, p.IgnoreMode, optIgnoreNullArg: 6);
                    }
                    else if (p.Scalar is FastScalarKind.XmlHexBinary or FastScalarKind.MemoryByte or FastScalarKind.ReadOnlyMemoryByte
                        or FastScalarKind.ArraySegmentByte or FastScalarKind.ExtendedEnum or FastScalarKind.DataContractEnum)
                    {
                        EmitLoadLiteral(il, literalsLocal, litBase + 2); // EmptyTag / EmptyWithNsTag
                        EmitEffectiveIgnoreDefault(il, p.IgnoreMode, optIgnoreDefaultArg: 7);
                    }
                    else
                    {
                        EmitEffectiveIgnoreDefault(il, p.IgnoreMode, optIgnoreDefaultArg: 7);
                    }
                    il.Emit(OpCodes.Call, helper);
                }
            }
            else if (p.Kind is FastPropKind.ScalarArray or FastPropKind.ScalarList)
            {
                LocalBuilder? checkedMemberLocal = EmitNullableAnnotationGuardIfNeeded(il, ownerIsValueType, typedLocal, ownerIsByRefArg1, p, i);
                bool isImm = p.CollectionKind == FastCollectionKind.ImmutableArray;
                bool isSeq = p.CollectionKind is FastCollectionKind.ListInterface or FastCollectionKind.ObjectModelCollection
                    or FastCollectionKind.HashSet or FastCollectionKind.ReadOnlyCollection or FastCollectionKind.FrozenSet;
                MethodInfo helper;
                if (p.Scalar == FastScalarKind.String)
                {
                    helper = p.Kind == FastPropKind.ScalarArray ? s_writeStringArrayElem : isImm ? s_writeStringImmElem : isSeq ? s_writeStringSeqElem : s_writeStringListElem;
                }
                else if (p.Scalar == FastScalarKind.ByteArray)
                {
                    helper = p.Kind == FastPropKind.ScalarArray ? s_writeByteArrayArrayElem : isImm ? s_writeByteArrayImmElem : isSeq ? s_writeByteArraySeqElem : s_writeByteArrayListElem;
                }
                else if (p.Scalar == FastScalarKind.Uri)
                {
                    helper = p.Kind == FastPropKind.ScalarArray ? s_writeUriArrayElem : isImm ? s_writeUriImmElem : isSeq ? s_writeUriSeqElem : s_writeUriListElem;
                }
                else if (p.Scalar == FastScalarKind.Version)
                {
                    helper = p.Kind == FastPropKind.ScalarArray ? s_writeVersionArrayElem : isImm ? s_writeVersionImmElem : isSeq ? s_writeVersionSeqElem : s_writeVersionListElem;
                }
                else if (ReflectionFastCommon.IsReferenceScalar(p.Scalar))
                {
                    helper = (p.Kind == FastPropKind.ScalarArray
                        ? s_writeRefScalarArrayElem
                        : isImm ? s_writeRefScalarImmElem : isSeq ? s_writeRefScalarSeqElem : s_writeRefScalarListElem)
                        .MakeGenericMethod(p.ItemType);
                    il.Emit(OpCodes.Ldarg_2); // ref sb
                    EmitLoadCheckedOrPropMember(il, ownerIsValueType, typedLocal, ownerIsByRefArg1, p, checkedMemberLocal);
                    il.Emit(OpCodes.Ldarg_0); // plan
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldfld, s_elementsField);
                    il.Emit(OpCodes.Ldc_I4, i);
                    il.Emit(OpCodes.Ldelem_Ref);
                    il.Emit(OpCodes.Ldarg_3); // parentNs
                    il.Emit(OpCodes.Ldarg, 5); // options
                    EmitEffectiveIgnoreNull(il, p.IgnoreMode, optIgnoreNullArg: 6);
                    il.Emit(OpCodes.Call, helper);
                    continue;
                }
                else
                {
                    Type elemType = p.ItemType;
                    if (p.IsNullableValueType)
                    {
                        Type underlying = Nullable.GetUnderlyingType(elemType)!;
                        helper = (p.Kind == FastPropKind.ScalarArray
                            ? s_writeNullableScalarArrayElem
                            : isImm ? s_writeNullableScalarImmElem : isSeq ? s_writeNullableScalarSeqElem : s_writeNullableScalarListElem)
                            .MakeGenericMethod(underlying);
                    }
                    else
                    {
                        helper = (p.Kind == FastPropKind.ScalarArray
                            ? s_writeScalarArrayElem
                            : isImm ? s_writeScalarImmElem : isSeq ? s_writeScalarSeqElem : s_writeScalarListElem)
                            .MakeGenericMethod(elemType);
                    }
                }
                il.Emit(OpCodes.Ldarg_2); // ref sb
                EmitLoadCheckedOrPropMember(il, ownerIsValueType, typedLocal, ownerIsByRefArg1, p, checkedMemberLocal);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, s_elementsField);
                il.Emit(OpCodes.Ldc_I4, i);
                il.Emit(OpCodes.Ldelem_Ref);
                il.Emit(OpCodes.Ldarg_3); // parentNs
                EmitEffectiveIgnoreNull(il, p.IgnoreMode, optIgnoreNullArg: 6);
                il.Emit(OpCodes.Call, helper);
            }
            else if (p.Kind == FastPropKind.NestedElement)
            {
                if (p.MemberType.IsValueType)
                {
                    LocalBuilder childValLocal = il.DeclareLocal(p.MemberType);
                    EmitLoadPropMember(il, ownerIsValueType, typedLocal, ownerIsByRefArg1, p);
                    il.Emit(OpCodes.Stloc, childValLocal);
                    MethodInfo structHelper = (p.IsNullableValueType ? s_writeNestedNullableStructElem : s_writeNestedStructElem)
                        .MakeGenericMethod(p.ChildPlan!.Type);
                    il.Emit(OpCodes.Ldarg_2); // ref sb
                    il.Emit(OpCodes.Ldloca, childValLocal); // in TChild / in TChild?
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldfld, s_elementsField);
                    il.Emit(OpCodes.Ldc_I4, i);
                    il.Emit(OpCodes.Ldelem_Ref);
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldfld, s_childPlansField);
                    il.Emit(OpCodes.Ldc_I4, i);
                    il.Emit(OpCodes.Ldelem_Ref);
                    il.Emit(OpCodes.Ldarg_3); // parentNs
                    il.Emit(OpCodes.Ldarg, 4); // depth
                    il.Emit(OpCodes.Ldarg, 5); // options
                    il.Emit(OpCodes.Ldarg, 6); // optIgnoreNull
                    il.Emit(OpCodes.Ldarg, 7); // optIgnoreDefault
                    il.Emit(OpCodes.Call, structHelper);
                }
                else
                {
                    il.Emit(OpCodes.Ldarg_2); // ref sb
                    EmitLoadPropMember(il, ownerIsValueType, typedLocal, ownerIsByRefArg1, p);
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldfld, s_elementsField);
                    il.Emit(OpCodes.Ldc_I4, i);
                    il.Emit(OpCodes.Ldelem_Ref);
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldfld, s_childPlansField);
                    il.Emit(OpCodes.Ldc_I4, i);
                    il.Emit(OpCodes.Ldelem_Ref);
                    il.Emit(OpCodes.Ldarg_3); // parentNs
                    il.Emit(OpCodes.Ldarg, 4); // depth
                    il.Emit(OpCodes.Ldarg, 5); // options
                    il.Emit(OpCodes.Ldarg, 6); // optIgnoreNull
                    il.Emit(OpCodes.Ldarg, 7); // optIgnoreDefault
                    il.Emit(OpCodes.Call, s_writeNestedElem);
                }
            }
            else if (p.Kind is FastPropKind.NestedList or FastPropKind.NestedArray)
            {
                bool isImm = p.CollectionKind == FastCollectionKind.ImmutableArray;
                bool isSeq = p.CollectionKind is FastCollectionKind.ListInterface or FastCollectionKind.ObjectModelCollection
                    or FastCollectionKind.HashSet or FastCollectionKind.ReadOnlyCollection or FastCollectionKind.FrozenSet;
                MethodInfo helperDef;
                if (p.ItemType.IsValueType)
                {
                    helperDef = p.IsNullableValueType
                        ? (p.Kind == FastPropKind.NestedArray
                            ? s_writeNestedNullableStructArrayElem
                            : isImm ? s_writeNestedNullableStructImmElem : isSeq ? s_writeNestedNullableStructSeqElem : s_writeNestedNullableStructListElem)
                        : (p.Kind == FastPropKind.NestedArray
                            ? s_writeNestedStructArrayElem
                            : isImm ? s_writeNestedStructImmElem : isSeq ? s_writeNestedStructSeqElem : s_writeNestedStructListElem);
                }
                else
                {
                    helperDef = p.Kind == FastPropKind.NestedArray
                        ? s_writeNestedArrayElem
                        : isImm ? s_writeNestedImmElem : isSeq ? s_writeNestedSeqElem : s_writeNestedListElem;
                }
                MethodInfo genericHelper = helperDef.MakeGenericMethod(p.ChildPlan!.Type);
                il.Emit(OpCodes.Ldarg_2); // ref sb
                EmitLoadPropMember(il, ownerIsValueType, typedLocal, ownerIsByRefArg1, p);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, s_elementsField);
                il.Emit(OpCodes.Ldc_I4, i);
                il.Emit(OpCodes.Ldelem_Ref);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, s_childPlansField);
                il.Emit(OpCodes.Ldc_I4, i);
                il.Emit(OpCodes.Ldelem_Ref);
                il.Emit(OpCodes.Ldarg_3); // parentNs
                il.Emit(OpCodes.Ldarg, 4); // depth
                il.Emit(OpCodes.Ldarg, 5); // options
                il.Emit(OpCodes.Ldarg, 6); // optIgnoreNull
                il.Emit(OpCodes.Ldarg, 7); // optIgnoreDefault
                il.Emit(OpCodes.Call, genericHelper);
            }
            else if (p.Kind == FastPropKind.ScalarDictionary)
            {
                if (ReflectionFastCommon.IsReferenceScalar(p.Scalar) &&
                    p.Scalar is not (FastScalarKind.String or FastScalarKind.ByteArray or FastScalarKind.Uri or FastScalarKind.Version))
                {
                    MethodInfo refHelper = s_writeRefScalarDictElem.MakeGenericMethod(p.ItemType);
                    il.Emit(OpCodes.Ldarg_2); // ref sb
                    EmitLoadPropMember(il, ownerIsValueType, typedLocal, ownerIsByRefArg1, p);
                    il.Emit(OpCodes.Ldarg_0); // plan
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldfld, s_elementsField);
                    il.Emit(OpCodes.Ldc_I4, i);
                    il.Emit(OpCodes.Ldelem_Ref);
                    il.Emit(OpCodes.Ldarg_3); // parentNs
                    il.Emit(OpCodes.Ldarg, 5); // options
                    il.Emit(OpCodes.Ldarg, 6); // optIgnoreNull
                    il.Emit(OpCodes.Ldarg, 7); // optIgnoreDefault
                    il.Emit(OpCodes.Call, refHelper);
                }
                else
                {
                    MethodInfo dictHelper;
                    if (p.Scalar == FastScalarKind.String) dictHelper = s_writeStringDictElem;
                    else if (p.Scalar == FastScalarKind.ByteArray) dictHelper = s_writeByteArrayDictElem;
                    else if (p.Scalar == FastScalarKind.Uri) dictHelper = s_writeUriDictElem;
                    else if (p.Scalar == FastScalarKind.Version) dictHelper = s_writeVersionDictElem;
                    else if (p.IsNullableValueType)
                        dictHelper = s_writeNullableScalarDictElem.MakeGenericMethod(Nullable.GetUnderlyingType(p.ItemType)!);
                    else
                        dictHelper = s_writeScalarDictElem.MakeGenericMethod(p.ItemType);

                    il.Emit(OpCodes.Ldarg_2); // ref sb
                    EmitLoadPropMember(il, ownerIsValueType, typedLocal, ownerIsByRefArg1, p);
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldfld, s_elementsField);
                    il.Emit(OpCodes.Ldc_I4, i);
                    il.Emit(OpCodes.Ldelem_Ref);
                    il.Emit(OpCodes.Ldarg_3); // parentNs
                    il.Emit(OpCodes.Ldarg, 5); // options
                    il.Emit(OpCodes.Ldarg, 6); // optIgnoreNull
                    il.Emit(OpCodes.Ldarg, 7); // optIgnoreDefault
                    il.Emit(OpCodes.Call, dictHelper);
                }
            }
            else if (p.Kind == FastPropKind.NestedDictionary)
            {
                MethodInfo nestedDictHelper = (p.ItemType.IsValueType
                    ? (p.IsNullableValueType ? s_writeNestedNullableStructDictElem : s_writeNestedStructDictElem)
                    : s_writeNestedDictElem).MakeGenericMethod(p.ChildPlan!.Type);
                il.Emit(OpCodes.Ldarg_2); // ref sb
                EmitLoadPropMember(il, ownerIsValueType, typedLocal, ownerIsByRefArg1, p);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, s_elementsField);
                il.Emit(OpCodes.Ldc_I4, i);
                il.Emit(OpCodes.Ldelem_Ref);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, s_childPlansField);
                il.Emit(OpCodes.Ldc_I4, i);
                il.Emit(OpCodes.Ldelem_Ref);
                il.Emit(OpCodes.Ldarg_3); // parentNs
                il.Emit(OpCodes.Ldarg, 4); // depth
                il.Emit(OpCodes.Ldarg, 5); // options
                il.Emit(OpCodes.Ldarg, 6); // optIgnoreNull
                il.Emit(OpCodes.Ldarg, 7); // optIgnoreDefault
                il.Emit(OpCodes.Call, nestedDictHelper);
            }
        }
    }

    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported via TryEnsureCompiledWriter; only accesses Nullable<T>.HasValue.")]
    [UnconditionalSuppressMessage("Trimming", "IL2080", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported via TryEnsureCompiledWriter; only accesses Nullable<T>.HasValue.")]
    private static LocalBuilder? EmitNullableAnnotationGuardIfNeeded(ILGenerator il, bool ownerIsValueType, LocalBuilder? typedLocal, bool ownerIsByRefArg1, FastWriteProp p, int propIndex)
    {
        if (p.IsGetNullable)
            return null;
        bool isNullableVal = p.Kind is FastPropKind.ScalarElement or FastPropKind.NestedElement && p.IsNullableValueType;
        if (p.MemberType.IsValueType && !isNullableVal)
            return null;

        LocalBuilder loc = il.DeclareLocal(p.MemberType);
        EmitLoadPropMember(il, ownerIsValueType, typedLocal, ownerIsByRefArg1, p);
        il.Emit(OpCodes.Stloc, loc);
        Label notNull = il.DefineLabel();
        if (isNullableVal)
        {
            il.Emit(OpCodes.Ldloca, loc);
            il.Emit(OpCodes.Call, p.MemberType.GetProperty("HasValue")!.GetMethod!);
        }
        else
        {
            il.Emit(OpCodes.Ldloc, loc);
        }
        il.Emit(OpCodes.Brtrue, notNull);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, s_elementsField);
        il.Emit(OpCodes.Ldc_I4, propIndex);
        il.Emit(OpCodes.Ldelem_Ref);
        il.Emit(OpCodes.Ldarg, 5); // options
        il.Emit(OpCodes.Ldarg, 6); // optIgnoreNull
        il.Emit(OpCodes.Ldarg, 7); // optIgnoreDefault
        il.Emit(OpCodes.Call, s_throwIfDisallowedNull);
        il.MarkLabel(notNull);
        return loc;
    }

    private static void EmitLoadCheckedOrPropMember(ILGenerator il, bool ownerIsValueType, LocalBuilder? typedLocal, bool ownerIsByRefArg1, FastWriteProp p, LocalBuilder? checkedMemberLocal)
    {
        if (checkedMemberLocal is not null)
            il.Emit(OpCodes.Ldloc, checkedMemberLocal);
        else
            EmitLoadPropMember(il, ownerIsValueType, typedLocal, ownerIsByRefArg1, p);
    }

    private static void WriteSingleElementFromCompiledHelper(
        ref FastUtf8Buffer sb, object? member, FastWritePlan plan, FastWriteProp p, string parentNs,
        int depth, XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault)
    {
        if (sb.Declined) return;
        var scope = new QNameWriteScope(
            plan.ActiveRootPrefixes,
            options.XmlEdition,
            xsiInScope: plan.XsiPrebound,
            historyCount: (plan.ActiveRootPrefixes?.History.Length ?? 1) + depth);
        WriteSingleElementInterpreted(p, owner: member!, member, ref sb, parentNs, depth, options, indented: false, ignoreNull, ignoreDefault, ref scope);
        if (scope.DeclinedCollision) sb.Declined = true;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowIfDisallowedNullHelper(
        FastWriteProp p, XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault)
    {
        if (options.RespectNullableAnnotations && p.EvaluateNullAction(options, ignoreNull, ignoreDefault) == NullWriteAction.ThrowNullable)
            ThrowHelper.ThrowXmlProcessingException($"Member '{p.Name}' does not allow a null getter result.");
    }

    private static void EmitLoadPropMember(ILGenerator il, bool ownerIsValueType, LocalBuilder? typedLocal, bool ownerIsByRefArg1, FastWriteProp p)
    {
        if (ownerIsValueType)
        {
            if (ownerIsByRefArg1)
                il.Emit(OpCodes.Ldarg_1);
            else
                il.Emit(OpCodes.Ldloca, typedLocal!);
            if (p.ClrField is not null)
                il.Emit(OpCodes.Ldfld, p.ClrField);
            else
                il.Emit(OpCodes.Call, p.AutoProp!.GetMethod!);
            return;
        }

        il.Emit(OpCodes.Ldloc, typedLocal!);
        if (p.ClrField is not null)
            il.Emit(OpCodes.Ldfld, p.ClrField);
        else
            il.Emit(OpCodes.Callvirt, p.AutoProp!.GetMethod!);
    }

    private static void EmitLoadPropMember(ILGenerator il, LocalBuilder typedLocal, FastWriteProp p) =>
        EmitLoadPropMember(il, ownerIsValueType: false, typedLocal, ownerIsByRefArg1: false, p);

    private static void EmitEffectiveIgnoreNull(ILGenerator il, FastMemberIgnoreMode mode, int optIgnoreNullArg)
    {
        switch (mode)
        {
            case FastMemberIgnoreMode.WhenWritingNull:
            case FastMemberIgnoreMode.WhenWritingDefault:
                il.Emit(OpCodes.Ldc_I4_1);
                break;
            case FastMemberIgnoreMode.NeverIgnore:
                il.Emit(OpCodes.Ldc_I4_0);
                break;
            default:
                il.Emit(OpCodes.Ldarg, optIgnoreNullArg);
                break;
        }
    }

    private static void EmitEffectiveIgnoreDefault(ILGenerator il, FastMemberIgnoreMode mode, int optIgnoreDefaultArg)
    {
        switch (mode)
        {
            case FastMemberIgnoreMode.WhenWritingDefault:
                il.Emit(OpCodes.Ldc_I4_1);
                break;
            case FastMemberIgnoreMode.NeverIgnore:
            case FastMemberIgnoreMode.WhenWritingNull:
                il.Emit(OpCodes.Ldc_I4_0);
                break;
            default:
                il.Emit(OpCodes.Ldarg, optIgnoreDefaultArg);
                break;
        }
    }

    private static void EmitLoadLiteral(ILGenerator il, LocalBuilder literalsLocal, int index)
    {
        il.Emit(OpCodes.Ldloc, literalsLocal);
        il.Emit(OpCodes.Ldc_I4, index);
        il.Emit(OpCodes.Ldelem_Ref);
    }

    private static MethodInfo? GetCompiledScalarHelper(FastScalarKind kind) => kind switch
    {
        FastScalarKind.String => s_writeStringElem,
        FastScalarKind.Boolean => s_writeBoolElem,
        FastScalarKind.Byte => s_writeByteElem,
        FastScalarKind.SByte => s_writeSByteElem,
        FastScalarKind.Int16 => s_writeInt16Elem,
        FastScalarKind.UInt16 => s_writeUInt16Elem,
        FastScalarKind.Int32 => s_writeInt32Elem,
        FastScalarKind.UInt32 => s_writeUInt32Elem,
        FastScalarKind.Int64 => s_writeInt64Elem,
        FastScalarKind.UInt64 => s_writeUInt64Elem,
        FastScalarKind.Double => s_writeDoubleElem,
        FastScalarKind.Single => s_writeSingleElem,
        FastScalarKind.Decimal => s_writeDecimalElem,
        FastScalarKind.DateTime => s_writeDateTimeElem,
        FastScalarKind.DateTimeOffset => s_writeDateTimeOffsetElem,
        FastScalarKind.TimeSpan => s_writeTimeSpanElem,
        FastScalarKind.Guid => s_writeGuidElem,
        FastScalarKind.ByteArray => s_writeByteArrayElem,
        FastScalarKind.Char => s_writeCharElem,
        FastScalarKind.Half => s_writeHalfElem,
        FastScalarKind.Int128 => s_writeInt128Elem,
        FastScalarKind.UInt128 => s_writeUInt128Elem,
        FastScalarKind.DateOnly => s_writeDateOnlyElem,
        FastScalarKind.TimeOnly => s_writeTimeOnlyElem,
        FastScalarKind.XmlHexBinary => s_writeHexBinaryElem,
        FastScalarKind.MemoryByte => s_writeMemoryByteElem,
        FastScalarKind.ReadOnlyMemoryByte => s_writeReadOnlyMemoryByteElem,
        FastScalarKind.Uri => s_writeUriElem,
        FastScalarKind.Version => s_writeVersionElem,
        FastScalarKind.BigInteger => s_writeBigIntegerElem,
        FastScalarKind.Rune => s_writeRuneElem,
        FastScalarKind.IPAddress => s_writeIPAddressElem,
        FastScalarKind.IPNetwork => s_writeIPNetworkElem,
        FastScalarKind.IPEndPoint => s_writeIPEndPointElem,
        FastScalarKind.TimeZoneInfo => s_writeTimeZoneInfoElem,
        FastScalarKind.CultureInfo => s_writeCultureInfoElem,
        FastScalarKind.Complex => s_writeComplexElem,
        FastScalarKind.ArraySegmentByte => s_writeArraySegmentByteElem,
        _ => null
    };

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowPolymorphism() =>
        XmlThrowHelper.ThrowPolymorphismNotSupported();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteStringElementHelper(ref FastUtf8Buffer sb, string? value, byte[] openTag, byte[] closeTag, byte[] emptyTag, byte[] nilTag, bool ignoreNull)
    {
        if (value is null)
        {
            if (!ignoreNull) sb.WriteBytes(nilTag);
            return;
        }
        if (value.Length == 0)
        {
            sb.WriteBytes(emptyTag);
            return;
        }
        sb.WriteBytes(openTag);
        FastXmlEscape.WriteValidatedText(ref sb, value);
        sb.WriteBytes(closeTag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteBoolElementHelper(ref FastUtf8Buffer sb, bool value, byte[] openTag, byte[] closeTag, bool ignoreDefault)
    {
        if (ignoreDefault && !value) return;
        sb.WriteBytes(openTag);
        sb.Write(value ? "true"u8 : "false"u8);
        sb.WriteBytes(closeTag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteByteElementHelper(ref FastUtf8Buffer sb, byte value, byte[] openTag, byte[] closeTag, bool ignoreDefault)
    {
        if (ignoreDefault && value == 0) return;
        sb.WriteBytes(openTag);
        sb.WriteFormat(value);
        sb.WriteBytes(closeTag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteSByteElementHelper(ref FastUtf8Buffer sb, sbyte value, byte[] openTag, byte[] closeTag, bool ignoreDefault)
    {
        if (ignoreDefault && value == 0) return;
        sb.WriteBytes(openTag);
        sb.WriteFormat(value);
        sb.WriteBytes(closeTag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteInt16ElementHelper(ref FastUtf8Buffer sb, short value, byte[] openTag, byte[] closeTag, bool ignoreDefault)
    {
        if (ignoreDefault && value == 0) return;
        sb.WriteBytes(openTag);
        sb.WriteFormat(value);
        sb.WriteBytes(closeTag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteUInt16ElementHelper(ref FastUtf8Buffer sb, ushort value, byte[] openTag, byte[] closeTag, bool ignoreDefault)
    {
        if (ignoreDefault && value == 0) return;
        sb.WriteBytes(openTag);
        sb.WriteFormat(value);
        sb.WriteBytes(closeTag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteInt32ElementHelper(ref FastUtf8Buffer sb, int value, byte[] openTag, byte[] closeTag, bool ignoreDefault)
    {
        if (ignoreDefault && value == 0) return;
        sb.WriteBytes(openTag);
        sb.WriteFormat(value);
        sb.WriteBytes(closeTag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteUInt32ElementHelper(ref FastUtf8Buffer sb, uint value, byte[] openTag, byte[] closeTag, bool ignoreDefault)
    {
        if (ignoreDefault && value == 0) return;
        sb.WriteBytes(openTag);
        sb.WriteFormat(value);
        sb.WriteBytes(closeTag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteInt64ElementHelper(ref FastUtf8Buffer sb, long value, byte[] openTag, byte[] closeTag, bool ignoreDefault)
    {
        if (ignoreDefault && value == 0) return;
        sb.WriteBytes(openTag);
        sb.WriteFormat(value);
        sb.WriteBytes(closeTag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteUInt64ElementHelper(ref FastUtf8Buffer sb, ulong value, byte[] openTag, byte[] closeTag, bool ignoreDefault)
    {
        if (ignoreDefault && value == 0) return;
        sb.WriteBytes(openTag);
        sb.WriteFormat(value);
        sb.WriteBytes(closeTag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteDoubleElementHelper(ref FastUtf8Buffer sb, double value, byte[] openTag, byte[] closeTag, bool ignoreDefault)
    {
        if (ignoreDefault && value == 0.0) return;
        sb.WriteBytes(openTag);
        sb.WriteFormat(value);
        sb.WriteBytes(closeTag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteSingleElementHelper(ref FastUtf8Buffer sb, float value, byte[] openTag, byte[] closeTag, bool ignoreDefault)
    {
        if (ignoreDefault && value == 0.0f) return;
        sb.WriteBytes(openTag);
        sb.WriteFormat(value);
        sb.WriteBytes(closeTag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteDecimalElementHelper(ref FastUtf8Buffer sb, decimal value, byte[] openTag, byte[] closeTag, bool ignoreDefault)
    {
        if (ignoreDefault && value == 0m) return;
        sb.WriteBytes(openTag);
        sb.WriteFormat(value);
        sb.WriteBytes(closeTag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteDateTimeElementHelper(ref FastUtf8Buffer sb, DateTime value, byte[] openTag, byte[] closeTag, bool ignoreDefault)
    {
        if (ignoreDefault && value == default) return;
        sb.WriteBytes(openTag);
        sb.WriteFormat(value);
        sb.WriteBytes(closeTag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteDateTimeOffsetElementHelper(ref FastUtf8Buffer sb, DateTimeOffset value, byte[] openTag, byte[] closeTag, bool ignoreDefault)
    {
        if (ignoreDefault && value == default) return;
        sb.WriteBytes(openTag);
        sb.WriteFormat(value);
        sb.WriteBytes(closeTag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteDataContractDateTimeOffsetElementHelper(
        ref FastUtf8Buffer sb, DateTimeOffset value, byte[] openTag, byte[] closeTag, string elemDefaultNs, bool ignoreDefault)
    {
        if (ignoreDefault && value == default) return;
        sb.WriteBytes(openTag);
        DataContractFastHelper.WriteDataContractDateTimeOffset(ref sb, value, elemDefaultNs, indented: false, options: null, depth: 0);
        sb.WriteBytes(closeTag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteNullableDataContractDateTimeOffsetElementHelper(
        ref FastUtf8Buffer sb, DateTimeOffset? value, byte[] openTag, byte[] closeTag, byte[] nilTag, string elemDefaultNs, bool ignoreNull)
    {
        if (!value.HasValue)
        {
            if (!ignoreNull) sb.WriteBytes(nilTag);
            return;
        }
        sb.WriteBytes(openTag);
        DataContractFastHelper.WriteDataContractDateTimeOffset(ref sb, value.Value, elemDefaultNs, indented: false, options: null, depth: 0);
        sb.WriteBytes(closeTag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteTimeSpanElementHelper(ref FastUtf8Buffer sb, TimeSpan value, byte[] openTag, byte[] closeTag, bool ignoreDefault)
    {
        if (ignoreDefault && value == TimeSpan.Zero) return;
        sb.WriteBytes(openTag);
        sb.WriteFormat(value);
        sb.WriteBytes(closeTag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteGuidElementHelper(ref FastUtf8Buffer sb, Guid value, byte[] openTag, byte[] closeTag, bool ignoreDefault)
    {
        if (ignoreDefault && value == Guid.Empty) return;
        sb.WriteBytes(openTag);
        sb.WriteFormat(value);
        sb.WriteBytes(closeTag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteCharElementHelper(ref FastUtf8Buffer sb, char value, byte[] openTag, byte[] closeTag, bool ignoreDefault)
    {
        if (ignoreDefault && value == '\0') return;
        sb.WriteBytes(openTag);
        sb.WriteFormat(value);
        sb.WriteBytes(closeTag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteHalfElementHelper(ref FastUtf8Buffer sb, Half value, byte[] openTag, byte[] closeTag, bool ignoreDefault)
    {
        if (ignoreDefault && value == default(Half)) return;
        sb.WriteBytes(openTag);
        sb.WriteFormat(value);
        sb.WriteBytes(closeTag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteInt128ElementHelper(ref FastUtf8Buffer sb, Int128 value, byte[] openTag, byte[] closeTag, bool ignoreDefault)
    {
        if (ignoreDefault && value == Int128.Zero) return;
        sb.WriteBytes(openTag);
        sb.WriteFormat(value);
        sb.WriteBytes(closeTag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteUInt128ElementHelper(ref FastUtf8Buffer sb, UInt128 value, byte[] openTag, byte[] closeTag, bool ignoreDefault)
    {
        if (ignoreDefault && value == UInt128.Zero) return;
        sb.WriteBytes(openTag);
        sb.WriteFormat(value);
        sb.WriteBytes(closeTag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteDateOnlyElementHelper(ref FastUtf8Buffer sb, DateOnly value, byte[] openTag, byte[] closeTag, bool ignoreDefault)
    {
        if (ignoreDefault && value == default) return;
        sb.WriteBytes(openTag);
        sb.WriteFormat(value);
        sb.WriteBytes(closeTag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteTimeOnlyElementHelper(ref FastUtf8Buffer sb, TimeOnly value, byte[] openTag, byte[] closeTag, bool ignoreDefault)
    {
        if (ignoreDefault && value == default) return;
        sb.WriteBytes(openTag);
        sb.WriteFormat(value);
        sb.WriteBytes(closeTag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteHexBinaryElementHelper(ref FastUtf8Buffer sb, XmlHexBinary value, byte[] openTag, byte[] closeTag, byte[] emptyTag, bool ignoreDefault)
    {
        if (value.Bytes.IsEmpty)
        {
            if (!ignoreDefault) sb.WriteBytes(emptyTag);
            return;
        }
        sb.WriteBytes(openTag);
        sb.WriteHex(value.Bytes);
        sb.WriteBytes(closeTag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteMemoryByteElementHelper(ref FastUtf8Buffer sb, Memory<byte> value, byte[] openTag, byte[] closeTag, byte[] emptyTag, bool ignoreDefault)
    {
        if (ignoreDefault && value.Equals(default)) return;
        if (value.IsEmpty)
        {
            sb.WriteBytes(emptyTag);
            return;
        }
        sb.WriteBytes(openTag);
        sb.WriteBase64((ReadOnlyMemory<byte>)value);
        sb.WriteBytes(closeTag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteReadOnlyMemoryByteElementHelper(ref FastUtf8Buffer sb, ReadOnlyMemory<byte> value, byte[] openTag, byte[] closeTag, byte[] emptyTag, bool ignoreDefault)
    {
        if (ignoreDefault && value.Equals(default)) return;
        if (value.IsEmpty)
        {
            sb.WriteBytes(emptyTag);
            return;
        }
        sb.WriteBytes(openTag);
        sb.WriteBase64(value);
        sb.WriteBytes(closeTag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteUriElementHelper(ref FastUtf8Buffer sb, Uri? value, byte[] openTag, byte[] closeTag, byte[] emptyTag, byte[] nilTag, bool ignoreNull)
    {
        if (value is null)
        {
            if (!ignoreNull) sb.WriteBytes(nilTag);
            return;
        }
        string s = value.OriginalString;
        if (s.Length == 0)
        {
            sb.WriteBytes(emptyTag);
            return;
        }
        sb.WriteBytes(openTag);
        FastXmlEscape.WriteValidatedText(ref sb, s);
        sb.WriteBytes(closeTag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteVersionElementHelper(ref FastUtf8Buffer sb, Version? value, byte[] openTag, byte[] closeTag, byte[] emptyTag, byte[] nilTag, bool ignoreNull)
    {
        _ = emptyTag;
        if (value is null)
        {
            if (!ignoreNull) sb.WriteBytes(nilTag);
            return;
        }
        sb.WriteBytes(openTag);
        sb.WriteFormat(value);
        sb.WriteBytes(closeTag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteBigIntegerElementHelper(ref FastUtf8Buffer sb, BigInteger value, byte[] openTag, byte[] closeTag, bool ignoreDefault)
    {
        if (ignoreDefault && value.IsZero) return;
        sb.WriteBytes(openTag);
        sb.WriteFormat(value);
        sb.WriteBytes(closeTag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteRuneElementHelper(ref FastUtf8Buffer sb, Rune value, byte[] openTag, byte[] closeTag, bool ignoreDefault)
    {
        if (ignoreDefault && value.Value == 0) return;
        sb.WriteBytes(openTag);
        sb.WriteFormat(value);
        sb.WriteBytes(closeTag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteIPAddressElementHelper(ref FastUtf8Buffer sb, IPAddress? value, byte[] openTag, byte[] closeTag, byte[] emptyTag, byte[] nilTag, bool ignoreNull)
    {
        _ = emptyTag;
        if (value is null)
        {
            if (!ignoreNull) sb.WriteBytes(nilTag);
            return;
        }
        sb.WriteBytes(openTag);
        sb.WriteFormat(value);
        sb.WriteBytes(closeTag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteIPNetworkElementHelper(ref FastUtf8Buffer sb, IPNetwork value, byte[] openTag, byte[] closeTag, bool ignoreDefault)
    {
        if (ignoreDefault && value.Equals(default)) return;
        sb.WriteBytes(openTag);
        sb.WriteFormat(value);
        sb.WriteBytes(closeTag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteIPEndPointElementHelper(ref FastUtf8Buffer sb, IPEndPoint? value, byte[] openTag, byte[] closeTag, byte[] emptyTag, byte[] nilTag, bool ignoreNull)
    {
        _ = emptyTag;
        if (value is null)
        {
            if (!ignoreNull) sb.WriteBytes(nilTag);
            return;
        }
        sb.WriteBytes(openTag);
        sb.WriteFormat(value);
        sb.WriteBytes(closeTag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteTimeZoneInfoElementHelper(ref FastUtf8Buffer sb, TimeZoneInfo? value, byte[] openTag, byte[] closeTag, byte[] emptyTag, byte[] nilTag, bool ignoreNull)
    {
        if (value is null)
        {
            if (!ignoreNull) sb.WriteBytes(nilTag);
            return;
        }
        if (value.Id.Length == 0)
        {
            sb.WriteBytes(emptyTag);
            return;
        }
        sb.WriteBytes(openTag);
        sb.WriteFormat(value);
        sb.WriteBytes(closeTag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteCultureInfoElementHelper(ref FastUtf8Buffer sb, CultureInfo? value, byte[] openTag, byte[] closeTag, byte[] emptyTag, byte[] nilTag, bool ignoreNull)
    {
        if (value is null)
        {
            if (!ignoreNull) sb.WriteBytes(nilTag);
            return;
        }
        if (value.Name.Length == 0)
        {
            sb.WriteBytes(emptyTag);
            return;
        }
        sb.WriteBytes(openTag);
        sb.WriteFormat(value);
        sb.WriteBytes(closeTag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteComplexElementHelper(ref FastUtf8Buffer sb, Complex value, byte[] openTag, byte[] closeTag, bool ignoreDefault)
    {
        if (ignoreDefault && value.Real == 0.0 && value.Imaginary == 0.0) return;
        sb.WriteBytes(openTag);
        sb.WriteFormat(value);
        sb.WriteBytes(closeTag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteArraySegmentByteElementHelper(ref FastUtf8Buffer sb, ArraySegment<byte> value, byte[] openTag, byte[] closeTag, byte[] emptyTag, bool ignoreDefault)
    {
        if (value.Count == 0)
        {
            if (ignoreDefault && value.Array is null) return;
            sb.WriteBytes(emptyTag);
            return;
        }
        sb.WriteBytes(openTag);
        sb.WriteBase64(value);
        sb.WriteBytes(closeTag);
    }

    private static void WriteQualifiedNameElementHelper(
        ref FastUtf8Buffer sb, XmlQualifiedName? value, FastWritePlan plan, FastWriteProp p, string parentNs, XmlSerializerOptions options, bool ignoreNull)
    {
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (value is null)
        {
            if (!ignoreNull) sb.WriteBytes(sameNs ? p.NilTag : p.NilWithNsTag);
            return;
        }
        var scope = new QNameWriteScope(plan.ActiveRootPrefixes, options.XmlEdition);
        string elemDefaultNs = p.HasPrefix ? parentNs : p.NamespaceUri;
        WriteQualifiedNameElementToBuffer(
            ref sb, value, p.OpenPrefix, p.NsDecl, p.CloseTag, p.EmptyTag, p.EmptyWithNsTag, sameNs, elemDefaultNs, ref scope);
    }

    private static void WriteExpandedNameElementHelper(
        ref FastUtf8Buffer sb, XmlExpandedName? value, FastWritePlan plan, FastWriteProp p, string parentNs, XmlSerializerOptions options, bool ignoreNull)
    {
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (value is null)
        {
            if (!ignoreNull) sb.WriteBytes(sameNs ? p.NilTag : p.NilWithNsTag);
            return;
        }
        var scope = new QNameWriteScope(plan.ActiveRootPrefixes, options.XmlEdition);
        string elemDefaultNs = p.HasPrefix ? parentNs : p.NamespaceUri;
        WriteQualifiedNameElementToBuffer(
            ref sb, value, p.OpenPrefix, p.NsDecl, p.CloseTag, p.EmptyTag, p.EmptyWithNsTag, sameNs, elemDefaultNs, ref scope);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteEnumElementHelper<T>(ref FastUtf8Buffer sb, T value, byte[] openTag, byte[] closeTag, bool ignoreDefault)
        where T : struct
    {
        if (ignoreDefault && EqualityComparer<T>.Default.Equals(value, default)) return;
        sb.WriteBytes(openTag);
        Scalar.WriteFastEnumUtf8(ref sb, value);
        sb.WriteBytes(closeTag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteExtendedEnumElementHelper<T>(ref FastUtf8Buffer sb, T value, byte[] openTag, byte[] closeTag, byte[] emptyTag, bool ignoreDefault)
        where T : struct
    {
        if (ignoreDefault && EqualityComparer<T>.Default.Equals(value, default)) return;
        int before = sb.Length;
        sb.WriteBytes(openTag);
        int bodyPos = sb.Length;
        Scalar.WriteAllEnumUtf8(ref sb, value);
        if (sb.Length > bodyPos) sb.WriteBytes(closeTag);
        else { sb.Length = before; sb.WriteBytes(emptyTag); }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteDataContractEnumElementHelper<T>(ref FastUtf8Buffer sb, T value, byte[] openTag, byte[] closeTag, byte[] emptyTag, bool ignoreDefault)
        where T : struct
    {
        if (ignoreDefault && DataContractFastEnum.IsDefault(value)) return;
        int before = sb.Length;
        sb.WriteBytes(openTag);
        int bodyPos = sb.Length;
        DataContractFastEnum.WriteUtf8(ref sb, value);
        if (sb.Length > bodyPos) sb.WriteBytes(closeTag);
        else { sb.Length = before; sb.WriteBytes(emptyTag); }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteExtendedNumericElementHelper<T>(ref FastUtf8Buffer sb, T value, byte[] openTag, byte[] closeTag, bool ignoreDefault)
        where T : struct
    {
        if (ignoreDefault && NumericCompat.IsDefaultValue(value)) return;
        sb.WriteBytes(openTag);
        NumericCompat.TryWriteUtf8(ref sb, value);
        sb.WriteBytes(closeTag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteNullableScalarElementHelper<T>(ref FastUtf8Buffer sb, T? value, byte[] openTag, byte[] closeTag, byte[] emptyTag, byte[] nilTag, bool ignoreNull)
        where T : struct
    {
        if (!value.HasValue)
        {
            if (!ignoreNull) sb.WriteBytes(nilTag);
            return;
        }
        int before = sb.Length;
        sb.WriteBytes(openTag);
        int bodyPos = sb.Length;
        WriteScalarValue(ref sb, value.Value);
        if (sb.Length > bodyPos) sb.WriteBytes(closeTag);
        else { sb.Length = before; sb.WriteBytes(emptyTag); }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteNullableDataContractEnumElementHelper<T>(ref FastUtf8Buffer sb, T? value, byte[] openTag, byte[] closeTag, byte[] emptyTag, byte[] nilTag, bool ignoreNull)
        where T : struct
    {
        if (!value.HasValue)
        {
            if (!ignoreNull) sb.WriteBytes(nilTag);
            return;
        }
        int before = sb.Length;
        sb.WriteBytes(openTag);
        int bodyPos = sb.Length;
        DataContractFastEnum.WriteUtf8(ref sb, value.Value);
        if (sb.Length > bodyPos) sb.WriteBytes(closeTag);
        else { sb.Length = before; sb.WriteBytes(emptyTag); }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteByteArrayElementHelper(ref FastUtf8Buffer sb, byte[]? value, byte[] openTag, byte[] closeTag, byte[] emptyTag, byte[] nilTag, bool ignoreNull)
    {
        if (value is null)
        {
            if (!ignoreNull) sb.WriteBytes(nilTag);
            return;
        }
        if (value.Length == 0)
        {
            sb.WriteBytes(emptyTag);
            return;
        }
        sb.WriteBytes(openTag);
        sb.WriteBase64(value);
        sb.WriteBytes(closeTag);
    }

    private static void WriteStringArrayElementHelper(ref FastUtf8Buffer sb, string?[]? array, FastWriteProp p, string parentNs, bool ignoreNull)
    {
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (array is null)
        {
            if (!p.IsUnwrapped && !ignoreNull) sb.WriteBytes(sameNs ? p.NilTag : p.NilWithNsTag);
            return;
        }
        if (array.Length == 0)
        {
            if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag);
            return;
        }
        WriteStringItemsSpan(ref sb, array.AsSpan(), p, parentNs, sameNs);
    }

    private static void WriteStringListElementHelper(ref FastUtf8Buffer sb, List<string?>? list, FastWriteProp p, string parentNs, bool ignoreNull)
    {
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (list is null)
        {
            if (!p.IsUnwrapped && !ignoreNull) sb.WriteBytes(sameNs ? p.NilTag : p.NilWithNsTag);
            return;
        }
        if (p.IsDerivedList(list))
        {
            var scope = default(QNameWriteScope);
            WriteCollectionProperty(p, list, ref sb, parentNs, 0, null, false, ignoreNull, false, ref scope);
            return;
        }
        ReadOnlySpan<string?> span = CollectionsMarshal.AsSpan(list);
        if (span.Length == 0)
        {
            if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag);
            return;
        }
        WriteStringItemsSpan(ref sb, span, p, parentNs, sameNs);
    }

    private static void WriteByteArrayArrayElementHelper(ref FastUtf8Buffer sb, byte[]?[]? array, FastWriteProp p, string parentNs, bool ignoreNull)
    {
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (array is null)
        {
            if (!p.IsUnwrapped && !ignoreNull) sb.WriteBytes(sameNs ? p.NilTag : p.NilWithNsTag);
            return;
        }
        if (array.Length == 0)
        {
            if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag);
            return;
        }
        WriteByteArrayItemsSpan(ref sb, array.AsSpan(), p, parentNs, sameNs);
    }

    private static void WriteByteArrayListElementHelper(ref FastUtf8Buffer sb, List<byte[]?>? list, FastWriteProp p, string parentNs, bool ignoreNull)
    {
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (list is null)
        {
            if (!p.IsUnwrapped && !ignoreNull) sb.WriteBytes(sameNs ? p.NilTag : p.NilWithNsTag);
            return;
        }
        if (p.IsDerivedList(list))
        {
            var scope = default(QNameWriteScope);
            WriteCollectionProperty(p, list, ref sb, parentNs, 0, null, false, ignoreNull, false, ref scope);
            return;
        }
        ReadOnlySpan<byte[]?> span = CollectionsMarshal.AsSpan(list);
        if (span.Length == 0)
        {
            if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag);
            return;
        }
        WriteByteArrayItemsSpan(ref sb, span, p, parentNs, sameNs);
    }

    private static void WriteByteArrayItemsSpan(ref FastUtf8Buffer sb, ReadOnlySpan<byte[]?> span, FastWriteProp p, string parentNs, bool sameNs)
    {
        if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
        string containerDefaultNs = p.IsUnwrapped ? parentNs : (p.HasPrefix ? parentNs : p.NamespaceUri);
        bool itemSameNs = p.IsUnwrapped ? sameNs : (p.ItemHasPrefix || string.Equals(p.ItemNamespace, containerDefaultNs, StringComparison.Ordinal));
        byte[] itemOpen = itemSameNs ? p.ItemOpenTag : p.ItemOpenWithNsTag;
        byte[] itemEmpty = itemSameNs ? p.ItemEmptyTag : p.ItemEmptyWithNsTag;
        byte[] itemNil = itemSameNs ? p.ItemNilTag : p.ItemNilWithNsTag;
        byte[] itemClose = p.ItemCloseTag;
        for (int i = 0; i < span.Length; i++)
        {
            byte[]? item = span[i];
            if (item is null) sb.WriteBytes(itemNil);
            else if (item.Length == 0) sb.WriteBytes(itemEmpty);
            else
            {
                sb.WriteBytes(itemOpen);
                sb.WriteBase64(item);
                sb.WriteBytes(itemClose);
            }
        }
        if (!p.IsUnwrapped) sb.WriteBytes(p.CloseTag);
    }

    private static void WriteScalarArrayElementHelper<T>(ref FastUtf8Buffer sb, T[]? array, FastWriteProp p, string parentNs, bool ignoreNull)
        where T : struct
    {
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (array is null)
        {
            if (!p.IsUnwrapped && !ignoreNull) sb.WriteBytes(sameNs ? p.NilTag : p.NilWithNsTag);
            return;
        }
        if (array.Length == 0)
        {
            if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag);
            return;
        }
        WriteScalarItemsSpan<T>(ref sb, array.AsSpan(), p, parentNs, sameNs);
    }

    private static void WriteScalarListElementHelper<T>(ref FastUtf8Buffer sb, List<T>? list, FastWriteProp p, string parentNs, bool ignoreNull)
        where T : struct
    {
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (list is null)
        {
            if (!p.IsUnwrapped && !ignoreNull) sb.WriteBytes(sameNs ? p.NilTag : p.NilWithNsTag);
            return;
        }
        if (p.IsDerivedList(list))
        {
            var scope = default(QNameWriteScope);
            WriteCollectionProperty(p, list, ref sb, parentNs, 0, null, false, ignoreNull, false, ref scope);
            return;
        }
        ReadOnlySpan<T> span = CollectionsMarshal.AsSpan(list);
        if (span.Length == 0)
        {
            if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag);
            return;
        }
        WriteScalarItemsSpan(ref sb, span, p, parentNs, sameNs);
    }

    private static void WriteUriArrayElementHelper(ref FastUtf8Buffer sb, Uri?[]? array, FastWriteProp p, string parentNs, bool ignoreNull)
    {
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (array is null)
        {
            if (!p.IsUnwrapped && !ignoreNull) sb.WriteBytes(sameNs ? p.NilTag : p.NilWithNsTag);
            return;
        }
        if (array.Length == 0)
        {
            if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag);
            return;
        }
        WriteUriItemsSpan(ref sb, array.AsSpan(), p, parentNs, sameNs);
    }

    private static void WriteUriListElementHelper(ref FastUtf8Buffer sb, List<Uri?>? list, FastWriteProp p, string parentNs, bool ignoreNull)
    {
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (list is null)
        {
            if (!p.IsUnwrapped && !ignoreNull) sb.WriteBytes(sameNs ? p.NilTag : p.NilWithNsTag);
            return;
        }
        if (p.IsDerivedList(list))
        {
            var scope = default(QNameWriteScope);
            WriteCollectionProperty(p, list, ref sb, parentNs, 0, null, false, ignoreNull, false, ref scope);
            return;
        }
        ReadOnlySpan<Uri?> span = CollectionsMarshal.AsSpan(list);
        if (span.Length == 0)
        {
            if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag);
            return;
        }
        WriteUriItemsSpan(ref sb, span, p, parentNs, sameNs);
    }

    private static void WriteUriItemsSpan(ref FastUtf8Buffer sb, ReadOnlySpan<Uri?> span, FastWriteProp p, string parentNs, bool sameNs)
    {
        if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
        string containerDefaultNs = p.IsUnwrapped ? parentNs : (p.HasPrefix ? parentNs : p.NamespaceUri);
        bool itemSameNs = p.IsUnwrapped ? sameNs : (p.ItemHasPrefix || string.Equals(p.ItemNamespace, containerDefaultNs, StringComparison.Ordinal));
        byte[] itemOpen = itemSameNs ? p.ItemOpenTag : p.ItemOpenWithNsTag;
        byte[] itemEmpty = itemSameNs ? p.ItemEmptyTag : p.ItemEmptyWithNsTag;
        byte[] itemNil = itemSameNs ? p.ItemNilTag : p.ItemNilWithNsTag;
        byte[] itemClose = p.ItemCloseTag;
        for (int i = 0; i < span.Length; i++)
        {
            Uri? item = span[i];
            if (item is null) sb.WriteBytes(itemNil);
            else if (item.OriginalString.Length == 0) sb.WriteBytes(itemEmpty);
            else
            {
                sb.WriteBytes(itemOpen);
                FastXmlEscape.WriteValidatedText(ref sb, item.OriginalString);
                sb.WriteBytes(itemClose);
            }
        }
        if (!p.IsUnwrapped) sb.WriteBytes(p.CloseTag);
    }

    private static void WriteVersionArrayElementHelper(ref FastUtf8Buffer sb, Version?[]? array, FastWriteProp p, string parentNs, bool ignoreNull)
    {
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (array is null)
        {
            if (!p.IsUnwrapped && !ignoreNull) sb.WriteBytes(sameNs ? p.NilTag : p.NilWithNsTag);
            return;
        }
        if (array.Length == 0)
        {
            if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag);
            return;
        }
        WriteVersionItemsSpan(ref sb, array.AsSpan(), p, parentNs, sameNs);
    }

    private static void WriteVersionListElementHelper(ref FastUtf8Buffer sb, List<Version?>? list, FastWriteProp p, string parentNs, bool ignoreNull)
    {
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (list is null)
        {
            if (!p.IsUnwrapped && !ignoreNull) sb.WriteBytes(sameNs ? p.NilTag : p.NilWithNsTag);
            return;
        }
        if (p.IsDerivedList(list))
        {
            var scope = default(QNameWriteScope);
            WriteCollectionProperty(p, list, ref sb, parentNs, 0, null, false, ignoreNull, false, ref scope);
            return;
        }
        ReadOnlySpan<Version?> span = CollectionsMarshal.AsSpan(list);
        if (span.Length == 0)
        {
            if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag);
            return;
        }
        WriteVersionItemsSpan(ref sb, span, p, parentNs, sameNs);
    }

    private static void WriteVersionItemsSpan(ref FastUtf8Buffer sb, ReadOnlySpan<Version?> span, FastWriteProp p, string parentNs, bool sameNs)
    {
        if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
        string containerDefaultNs = p.IsUnwrapped ? parentNs : (p.HasPrefix ? parentNs : p.NamespaceUri);
        bool itemSameNs = p.IsUnwrapped ? sameNs : (p.ItemHasPrefix || string.Equals(p.ItemNamespace, containerDefaultNs, StringComparison.Ordinal));
        byte[] itemOpen = itemSameNs ? p.ItemOpenTag : p.ItemOpenWithNsTag;
        byte[] itemNil = itemSameNs ? p.ItemNilTag : p.ItemNilWithNsTag;
        byte[] itemClose = p.ItemCloseTag;
        for (int i = 0; i < span.Length; i++)
        {
            Version? item = span[i];
            if (item is null) sb.WriteBytes(itemNil);
            else
            {
                sb.WriteBytes(itemOpen);
                sb.WriteFormat(item);
                sb.WriteBytes(itemClose);
            }
        }
        if (!p.IsUnwrapped) sb.WriteBytes(p.CloseTag);
    }

    private static void WriteScalarItemsSpan<T>(ref FastUtf8Buffer sb, ReadOnlySpan<T> span, FastWriteProp p, string parentNs, bool sameNs)
        where T : struct
    {
        if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
        string containerDefaultNs = p.IsUnwrapped ? parentNs : (p.HasPrefix ? parentNs : p.NamespaceUri);
        bool itemSameNs = p.IsUnwrapped ? sameNs : (p.ItemHasPrefix || string.Equals(p.ItemNamespace, containerDefaultNs, StringComparison.Ordinal));
        byte[] itemOpen = itemSameNs ? p.ItemOpenTag : p.ItemOpenWithNsTag;
        byte[] itemEmpty = itemSameNs ? p.ItemEmptyTag : p.ItemEmptyWithNsTag;
        byte[] itemClose = p.ItemCloseTag;
        if (p.Scalar == FastScalarKind.DataContractDateTimeOffset)
        {
            string itemDefaultNs = p.ItemHasPrefix ? containerDefaultNs : p.ItemNamespace;
            for (int i = 0; i < span.Length; i++)
            {
                sb.WriteBytes(itemOpen);
                DataContractFastHelper.WriteDataContractDateTimeOffset(ref sb, (DateTimeOffset)(object)span[i], itemDefaultNs, indented: false, options: null, depth: 0);
                sb.WriteBytes(itemClose);
            }
            if (!p.IsUnwrapped) sb.WriteBytes(p.CloseTag);
            return;
        }
        bool useDcEnum = p.Scalar == FastScalarKind.DataContractEnum;
        bool mayBeEmpty = ReflectionFastCommon.IsVariableLengthScalar(p.Scalar);
        for (int i = 0; i < span.Length; i++)
        {
            if (!mayBeEmpty)
            {
                sb.WriteBytes(itemOpen);
                WriteScalarValue(ref sb, span[i]);
                sb.WriteBytes(itemClose);
            }
            else
            {
                int before = sb.Length;
                sb.WriteBytes(itemOpen);
                int bodyPos = sb.Length;
                if (useDcEnum) DataContractFastEnum.WriteUtf8(ref sb, span[i]);
                else WriteScalarValue(ref sb, span[i]);
                if (sb.Length > bodyPos) sb.WriteBytes(itemClose);
                else { sb.Length = before; sb.WriteBytes(itemEmpty); }
            }
        }
        if (!p.IsUnwrapped) sb.WriteBytes(p.CloseTag);
    }

    private static void WriteNullableScalarArrayElementHelper<T>(ref FastUtf8Buffer sb, T?[]? array, FastWriteProp p, string parentNs, bool ignoreNull)
        where T : struct
    {
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (array is null)
        {
            if (!p.IsUnwrapped && !ignoreNull) sb.WriteBytes(sameNs ? p.NilTag : p.NilWithNsTag);
            return;
        }
        if (array.Length == 0)
        {
            if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag);
            return;
        }
        WriteNullableScalarItemsSpan<T>(ref sb, array.AsSpan(), p, parentNs, sameNs);
    }

    private static void WriteNullableScalarListElementHelper<T>(ref FastUtf8Buffer sb, List<T?>? list, FastWriteProp p, string parentNs, bool ignoreNull)
        where T : struct
    {
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (list is null)
        {
            if (!p.IsUnwrapped && !ignoreNull) sb.WriteBytes(sameNs ? p.NilTag : p.NilWithNsTag);
            return;
        }
        if (p.IsDerivedList(list))
        {
            var scope = default(QNameWriteScope);
            WriteCollectionProperty(p, list, ref sb, parentNs, 0, null, false, ignoreNull, false, ref scope);
            return;
        }
        ReadOnlySpan<T?> span = CollectionsMarshal.AsSpan(list);
        if (span.Length == 0)
        {
            if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag);
            return;
        }
        WriteNullableScalarItemsSpan(ref sb, span, p, parentNs, sameNs);
    }

    private static void WriteNullableScalarItemsSpan<T>(ref FastUtf8Buffer sb, ReadOnlySpan<T?> span, FastWriteProp p, string parentNs, bool sameNs)
        where T : struct
    {
        if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
        string containerDefaultNs = p.IsUnwrapped ? parentNs : (p.HasPrefix ? parentNs : p.NamespaceUri);
        bool itemSameNs = p.IsUnwrapped ? sameNs : (p.ItemHasPrefix || string.Equals(p.ItemNamespace, containerDefaultNs, StringComparison.Ordinal));
        byte[] itemOpen = itemSameNs ? p.ItemOpenTag : p.ItemOpenWithNsTag;
        byte[] itemEmpty = itemSameNs ? p.ItemEmptyTag : p.ItemEmptyWithNsTag;
        byte[] itemNil = itemSameNs ? p.ItemNilTag : p.ItemNilWithNsTag;
        byte[] itemClose = p.ItemCloseTag;
        if (p.Scalar == FastScalarKind.DataContractDateTimeOffset)
        {
            string itemDefaultNs = p.ItemHasPrefix ? containerDefaultNs : p.ItemNamespace;
            for (int i = 0; i < span.Length; i++)
            {
                T? item = span[i];
                if (!item.HasValue)
                {
                    sb.WriteBytes(itemNil);
                }
                else
                {
                    sb.WriteBytes(itemOpen);
                    DataContractFastHelper.WriteDataContractDateTimeOffset(ref sb, (DateTimeOffset)(object)item.Value, itemDefaultNs, indented: false, options: null, depth: 0);
                    sb.WriteBytes(itemClose);
                }
            }
            if (!p.IsUnwrapped) sb.WriteBytes(p.CloseTag);
            return;
        }
        bool useDcEnum = p.Scalar == FastScalarKind.DataContractEnum;
        bool mayBeEmpty = ReflectionFastCommon.IsVariableLengthScalar(p.Scalar);
        for (int i = 0; i < span.Length; i++)
        {
            T? item = span[i];
            if (!item.HasValue)
            {
                sb.WriteBytes(itemNil);
            }
            else if (!mayBeEmpty)
            {
                sb.WriteBytes(itemOpen);
                WriteScalarValue(ref sb, item.Value);
                sb.WriteBytes(itemClose);
            }
            else
            {
                int before = sb.Length;
                sb.WriteBytes(itemOpen);
                int bodyPos = sb.Length;
                if (useDcEnum) DataContractFastEnum.WriteUtf8(ref sb, item.Value);
                else WriteScalarValue(ref sb, item.Value);
                if (sb.Length > bodyPos) sb.WriteBytes(itemClose);
                else { sb.Length = before; sb.WriteBytes(itemEmpty); }
            }
        }
        if (!p.IsUnwrapped) sb.WriteBytes(p.CloseTag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteScalarValue<T>(ref FastUtf8Buffer sb, T value)
        where T : struct
    {
        if (typeof(T) == typeof(bool)) sb.Write((bool)(object)value ? "true"u8 : "false"u8);
        else if (typeof(T) == typeof(byte)) sb.WriteFormat((byte)(object)value);
        else if (typeof(T) == typeof(sbyte)) sb.WriteFormat((sbyte)(object)value);
        else if (typeof(T) == typeof(short)) sb.WriteFormat((short)(object)value);
        else if (typeof(T) == typeof(ushort)) sb.WriteFormat((ushort)(object)value);
        else if (typeof(T) == typeof(int)) sb.WriteFormat((int)(object)value);
        else if (typeof(T) == typeof(uint)) sb.WriteFormat((uint)(object)value);
        else if (typeof(T) == typeof(long)) sb.WriteFormat((long)(object)value);
        else if (typeof(T) == typeof(ulong)) sb.WriteFormat((ulong)(object)value);
        else if (typeof(T) == typeof(float)) sb.WriteFormat((float)(object)value);
        else if (typeof(T) == typeof(double)) sb.WriteFormat((double)(object)value);
        else if (typeof(T) == typeof(decimal)) sb.WriteFormat((decimal)(object)value);
        else if (typeof(T) == typeof(Guid)) sb.WriteFormat((Guid)(object)value);
        else if (typeof(T) == typeof(DateTime)) sb.WriteFormat((DateTime)(object)value);
        else if (typeof(T) == typeof(DateTimeOffset)) sb.WriteFormat((DateTimeOffset)(object)value);
        else if (typeof(T) == typeof(TimeSpan)) sb.WriteFormat((TimeSpan)(object)value);
        else if (typeof(T) == typeof(char)) sb.WriteFormat((char)(object)value);
        else if (typeof(T) == typeof(Half)) sb.WriteFormat((Half)(object)value);
        else if (typeof(T) == typeof(Int128)) sb.WriteFormat((Int128)(object)value);
        else if (typeof(T) == typeof(UInt128)) sb.WriteFormat((UInt128)(object)value);
        else if (typeof(T) == typeof(DateOnly)) sb.WriteFormat((DateOnly)(object)value);
        else if (typeof(T) == typeof(TimeOnly)) sb.WriteFormat((TimeOnly)(object)value);
        else if (typeof(T) == typeof(XmlHexBinary)) sb.WriteHex(((XmlHexBinary)(object)value).Bytes);
        else if (typeof(T) == typeof(Memory<byte>)) sb.WriteBase64((ReadOnlyMemory<byte>)(Memory<byte>)(object)value);
        else if (typeof(T) == typeof(ReadOnlyMemory<byte>)) sb.WriteBase64((ReadOnlyMemory<byte>)(object)value);
        else if (typeof(T) == typeof(BigInteger)) sb.WriteFormat((BigInteger)(object)value);
        else if (typeof(T) == typeof(Rune)) sb.WriteFormat((Rune)(object)value);
        else if (typeof(T) == typeof(IPNetwork)) sb.WriteFormat((IPNetwork)(object)value);
        else if (typeof(T) == typeof(Complex)) sb.WriteFormat((Complex)(object)value);
        else if (typeof(T) == typeof(ArraySegment<byte>)) sb.WriteBase64((ArraySegment<byte>)(object)value);
        else if (typeof(T).IsEnum) Scalar.WriteAllEnumUtf8(ref sb, value);
        else NumericCompat.TryWriteUtf8(ref sb, value);
    }

    private static void WriteRefScalarArrayElementHelper<T>(
        ref FastUtf8Buffer sb, T?[]? array, FastWritePlan? plan, FastWriteProp p, string parentNs, XmlSerializerOptions? options, bool ignoreNull)
        where T : class
    {
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (array is null)
        {
            if (!p.IsUnwrapped && !ignoreNull) sb.WriteBytes(sameNs ? p.NilTag : p.NilWithNsTag);
            return;
        }
        if (array.Length == 0)
        {
            if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag);
            return;
        }
        WriteRefScalarItemsSpan<T>(ref sb, array.AsSpan(), plan?.ActiveRootPrefixes, p, parentNs, sameNs, options);
    }

    private static void WriteRefScalarListElementHelper<T>(
        ref FastUtf8Buffer sb, List<T?>? list, FastWritePlan? plan, FastWriteProp p, string parentNs, XmlSerializerOptions? options, bool ignoreNull)
        where T : class
    {
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (list is null)
        {
            if (!p.IsUnwrapped && !ignoreNull) sb.WriteBytes(sameNs ? p.NilTag : p.NilWithNsTag);
            return;
        }
        if (p.IsDerivedList(list))
        {
            var scope = new QNameWriteScope(plan?.ActiveRootPrefixes, options?.XmlEdition ?? Xml10Edition.Fifth);
            WriteCollectionProperty(p, list, ref sb, parentNs, 0, options, false, ignoreNull, false, ref scope);
            return;
        }
        ReadOnlySpan<T?> span = CollectionsMarshal.AsSpan(list);
        if (span.Length == 0)
        {
            if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag);
            return;
        }
        WriteRefScalarItemsSpan(ref sb, span, plan?.ActiveRootPrefixes, p, parentNs, sameNs, options);
    }

    private static void WriteRefScalarImmutableArrayElementHelper<T>(
        ref FastUtf8Buffer sb, ImmutableArray<T?> imm, FastWritePlan? plan, FastWriteProp p, string parentNs, XmlSerializerOptions? options, bool ignoreNull)
        where T : class
    {
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (imm.IsDefault)
        {
            if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
            _ = ((System.Collections.IEnumerable)imm).GetEnumerator();
            return;
        }
        if (imm.IsEmpty)
        {
            if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag);
            return;
        }
        WriteRefScalarItemsSpan<T>(ref sb, imm.AsSpan(), plan?.ActiveRootPrefixes, p, parentNs, sameNs, options);
    }

    private static void WriteRefScalarSequenceElementHelper<T>(
        ref FastUtf8Buffer sb, IEnumerable<T?>? seq, FastWritePlan? plan, FastWriteProp p, string parentNs, XmlSerializerOptions? options, bool ignoreNull)
        where T : class
    {
        if (seq is T?[] arr) { WriteRefScalarArrayElementHelper(ref sb, arr, plan, p, parentNs, options, ignoreNull); return; }
        if (seq is List<T?> list && list.GetType() == typeof(List<T?>)) { WriteRefScalarListElementHelper(ref sb, list, plan, p, parentNs, options, ignoreNull); return; }
        if (seq is ImmutableArray<T?> imm) { WriteRefScalarImmutableArrayElementHelper(ref sb, imm, plan, p, parentNs, options, ignoreNull); return; }
        if (seq is FrozenSet<T?> fs && ReflectionFastCommon.IsGenuineBclFrozenSet(fs.GetType())) { WriteRefScalarImmutableArrayElementHelper(ref sb, fs.Items, plan, p, parentNs, options, ignoreNull); return; }
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (seq is null)
        {
            if (!p.IsUnwrapped && !ignoreNull) sb.WriteBytes(sameNs ? p.NilTag : p.NilWithNsTag);
            return;
        }
        var scope = new QNameWriteScope(plan?.ActiveRootPrefixes, options?.XmlEdition ?? Xml10Edition.Fifth);
        WriteCollectionProperty(p, seq, ref sb, parentNs, 0, options, false, ignoreNull, false, ref scope);
    }

    private static void WriteRefScalarItemsSpan<T>(
        ref FastUtf8Buffer sb, ReadOnlySpan<T?> span, PrefixBindingTable? rootPrefixes,
        FastWriteProp p, string parentNs, bool sameNs, XmlSerializerOptions? options)
        where T : class
    {
        if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
        string containerDefaultNs = p.IsUnwrapped ? parentNs : (p.HasPrefix ? parentNs : p.NamespaceUri);
        bool itemSameNs = p.IsUnwrapped ? sameNs : (p.ItemHasPrefix || string.Equals(p.ItemNamespace, containerDefaultNs, StringComparison.Ordinal));
        byte[] itemOpen = itemSameNs ? p.ItemOpenTag : p.ItemOpenWithNsTag;
        byte[] itemEmpty = itemSameNs ? p.ItemEmptyTag : p.ItemEmptyWithNsTag;
        byte[] itemNil = itemSameNs ? p.ItemNilTag : p.ItemNilWithNsTag;
        byte[] itemClose = p.ItemCloseTag;

        if (typeof(T) == typeof(XmlQualifiedName) || typeof(T) == typeof(XmlExpandedName))
        {
            string itemDefaultNs = p.ItemHasPrefix ? containerDefaultNs : p.ItemNamespace;
            var scope = new QNameWriteScope(rootPrefixes, options?.XmlEdition ?? Xml10Edition.Fifth);
            for (int i = 0; i < span.Length; i++)
            {
                T? item = span[i];
                if (item is null) sb.WriteBytes(itemNil);
                else WriteQualifiedNameElementToBuffer(
                    ref sb, item, p.ItemOpenPrefix, p.ItemNsDecl, itemClose, p.ItemEmptyTag, p.ItemEmptyWithNsTag, itemSameNs, itemDefaultNs, ref scope);
            }
        }
        else if (typeof(T) == typeof(IPAddress))
        {
            for (int i = 0; i < span.Length; i++)
            {
                T? item = span[i];
                if (item is null) sb.WriteBytes(itemNil);
                else { sb.WriteBytes(itemOpen); sb.WriteFormat((IPAddress)(object)item); sb.WriteBytes(itemClose); }
            }
        }
        else if (typeof(T) == typeof(IPEndPoint))
        {
            for (int i = 0; i < span.Length; i++)
            {
                T? item = span[i];
                if (item is null) sb.WriteBytes(itemNil);
                else { sb.WriteBytes(itemOpen); sb.WriteFormat((IPEndPoint)(object)item); sb.WriteBytes(itemClose); }
            }
        }
        else if (typeof(T) == typeof(TimeZoneInfo))
        {
            for (int i = 0; i < span.Length; i++)
            {
                T? item = span[i];
                if (item is null) sb.WriteBytes(itemNil);
                else
                {
                    var tz = (TimeZoneInfo)(object)item;
                    if (tz.Id.Length == 0) sb.WriteBytes(itemEmpty);
                    else { sb.WriteBytes(itemOpen); sb.WriteFormat(tz); sb.WriteBytes(itemClose); }
                }
            }
        }
        else if (typeof(T) == typeof(CultureInfo))
        {
            for (int i = 0; i < span.Length; i++)
            {
                T? item = span[i];
                if (item is null) sb.WriteBytes(itemNil);
                else
                {
                    var ci = (CultureInfo)(object)item;
                    if (ci.Name.Length == 0) sb.WriteBytes(itemEmpty);
                    else { sb.WriteBytes(itemOpen); sb.WriteFormat(ci); sb.WriteBytes(itemClose); }
                }
            }
        }
        if (!p.IsUnwrapped) sb.WriteBytes(p.CloseTag);
    }

    private static void WriteStringItemsSpan(ref FastUtf8Buffer sb, ReadOnlySpan<string?> span, FastWriteProp p, string parentNs, bool sameNs)
    {
        if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
        string containerDefaultNs = p.IsUnwrapped ? parentNs : (p.HasPrefix ? parentNs : p.NamespaceUri);
        bool itemSameNs = p.IsUnwrapped ? sameNs : (p.ItemHasPrefix || string.Equals(p.ItemNamespace, containerDefaultNs, StringComparison.Ordinal));
        byte[] itemOpen = itemSameNs ? p.ItemOpenTag : p.ItemOpenWithNsTag;
        byte[] itemEmpty = itemSameNs ? p.ItemEmptyTag : p.ItemEmptyWithNsTag;
        byte[] itemNil = itemSameNs ? p.ItemNilTag : p.ItemNilWithNsTag;
        byte[] itemClose = p.ItemCloseTag;
        for (int i = 0; i < span.Length; i++)
        {
            string? item = span[i];
            if (item is null) sb.WriteBytes(itemNil);
            else if (item.Length == 0) sb.WriteBytes(itemEmpty);
            else
            {
                sb.WriteBytes(itemOpen);
                FastXmlEscape.WriteValidatedText(ref sb, item);
                sb.WriteBytes(itemClose);
            }
        }
        if (!p.IsUnwrapped) sb.WriteBytes(p.CloseTag);
    }

    private static void WriteNestedElementHelper(ref FastUtf8Buffer sb, object? value, FastWriteProp p,
        FastWritePlan childPlan, string parentNs, int depth, XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault)
    {
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (value is null)
        {
            switch (p.EvaluateNullAction(options, ignoreNull, ignoreDefault))
            {
                case NullWriteAction.Omit:
                    return;
                case NullWriteAction.ThrowNullable:
                    ThrowHelper.ThrowXmlProcessingException($"Member '{p.Name}' does not allow a null getter result.");
                    return;
                case NullWriteAction.ThrowValueNull:
                    ThrowHelper.ThrowNullCannotRepresentInvalidOp(p.MemberType);
                    return;
                default:
                    sb.WriteBytes(sameNs ? p.NilTag : p.NilWithNsTag);
                    return;
            }
        }
        bool respectNullable = options.RespectNullableAnnotations;
        string childDefaultNs = p.HasPrefix ? parentNs : p.NamespaceUri;
        if (childPlan.PolymorphicTable is not null)
        {
            if (sb.Declined) return;
            var polyScope = new QNameWriteScope(
                childPlan.ActiveRootPrefixes,
                options.XmlEdition,
                xsiInScope: p.XsiPrebound,
                historyCount: (childPlan.ActiveRootPrefixes?.History.Length ?? 1) + depth);
            WritePolymorphicElementToBuffer(
                childPlan, value, p.OpenPrefix, [], p.NsDecl, p.CloseTag,
                p.NamespaceUri, childDefaultNs, includeNsDecl: !sameNs, isRoot: false,
                depth + 1, options, indented: false, ignoreNull, ignoreDefault, ref sb, ref polyScope);
            if (polyScope.DeclinedCollision) sb.Declined = true;
            return;
        }
        if (childPlan.UnionTable is not null)
        {
            if (sb.Declined) return;
            var unionScope = new QNameWriteScope(
                childPlan.ActiveRootPrefixes,
                options.XmlEdition,
                xsiInScope: p.XsiPrebound,
                historyCount: (childPlan.ActiveRootPrefixes?.History.Length ?? 1) + depth);
            WriteUnionElementToBuffer(
                childPlan, value, p.OpenPrefix, [], p.NsDecl, p.CloseTag,
                childDefaultNs, includeNsDecl: !sameNs, isRoot: false,
                depth + 1, options, indented: false, ignoreNull, ignoreDefault, ref sb, ref unionScope);
            if (unionScope.DeclinedCollision) sb.Declined = true;
            return;
        }
        CompiledBodyWriter? childCompiled = childPlan.CompiledBody;
        bool useCompiled = childCompiled is not null && string.Equals(childDefaultNs, childPlan.BodyDefaultNamespace, StringComparison.Ordinal);
        if (childPlan.HasAttributes)
        {
            if (sb.Declined) return;
            if (value.GetType() != childPlan.Type) ThrowPolymorphism();
            var childScope = new QNameWriteScope(childPlan.ActiveRootPrefixes, options.XmlEdition);
            int attrSynIdx = 0;
            sb.WriteBytes(p.OpenPrefix);
            WriteAttributes(childPlan, value, ref sb, childDefaultNs, ignoreDefault, respectNullable, ref childScope, ref attrSynIdx);
            if (childScope.DeclinedCollision) { sb.Declined = true; return; }
            if (childPlan.TextProp is { } childTp)
            {
                if (ReflectionFastCommon.IsQualifiedNameScalar(childTp.Scalar))
                {
                    if (WriteQualifiedNameTextPropOrSelfClose(childTp, value, p.NsDecl, !sameNs, childDefaultNs, ref sb, respectNullable, ref childScope, ref attrSynIdx))
                        sb.WriteBytes(p.CloseTag);
                    return;
                }
                if (!sameNs) sb.WriteBytes(p.NsDecl);
                if (WriteTextPropOrSelfClose(childTp, value, ref sb, respectNullable))
                    sb.WriteBytes(p.CloseTag);
                return;
            }
            if (!sameNs) sb.WriteBytes(p.NsDecl);
            if (childPlan.Elements.Length == 0)
            {
                sb.Write(" />"u8);
                return;
            }
            int tagEnd = sb.Length;
            sb.WriteByte((byte)'>');
            if (useCompiled && !childScope.HasSyntheticBindings)
                childCompiled!(childPlan, value, ref sb, childDefaultNs, depth + 1, options, ignoreNull, ignoreDefault);
            else
                WriteBodyInterpreted(childPlan, value, ref sb, childDefaultNs, depth + 1, options, indented: false, ignoreNull, ignoreDefault, ref childScope);
            if (childScope.DeclinedCollision || sb.Declined) { sb.Declined = true; return; }
            if (sb.Length > tagEnd + 1) sb.WriteBytes(p.CloseTag);
            else { sb.Length = tagEnd; sb.Write(" />"u8); }
            return;
        }
        if (childPlan.TextProp is { } childTpNoAttr)
        {
            if (value.GetType() != childPlan.Type) ThrowPolymorphism();
            sb.WriteBytes(p.OpenPrefix);
            if (ReflectionFastCommon.IsQualifiedNameScalar(childTpNoAttr.Scalar))
            {
                var childScope = new QNameWriteScope(childPlan.ActiveRootPrefixes, options.XmlEdition);
                int attrSynIdx = 0;
                if (WriteQualifiedNameTextPropOrSelfClose(childTpNoAttr, value, p.NsDecl, !sameNs, childDefaultNs, ref sb, respectNullable, ref childScope, ref attrSynIdx))
                    sb.WriteBytes(p.CloseTag);
                return;
            }
            if (!sameNs) sb.WriteBytes(p.NsDecl);
            if (WriteTextPropOrSelfClose(childTpNoAttr, value, ref sb, respectNullable))
                sb.WriteBytes(p.CloseTag);
            return;
        }
        sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
        int bodyStart = sb.Length;
        if (useCompiled)
        {
            childCompiled!(childPlan, value, ref sb, childDefaultNs, depth + 1, options, ignoreNull, ignoreDefault);
        }
        else
        {
            var childScope = new QNameWriteScope(childPlan.ActiveRootPrefixes, options.XmlEdition);
            WriteBodyInterpreted(childPlan, value, ref sb, childDefaultNs, depth + 1, options, indented: false, ignoreNull, ignoreDefault, ref childScope);
            if (childScope.DeclinedCollision || sb.Declined) { sb.Declined = true; return; }
        }
        if (sb.Declined) return;
        if (sb.Length > bodyStart) sb.WriteBytes(p.CloseTag);
        else { sb.Length = bodyStart - 1; sb.Write(" />"u8); }
    }

    private static void WriteNestedListElementHelper<TItem>(ref FastUtf8Buffer sb, List<TItem>? list, FastWriteProp p,
        FastWritePlan childPlan, string parentNs, int depth, XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault) where TItem : class
    {
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (list is null)
        {
            switch (p.EvaluateNullAction(options, ignoreNull, ignoreDefault))
            {
                case NullWriteAction.Omit:
                    return;
                case NullWriteAction.ThrowNullable:
                    ThrowHelper.ThrowXmlProcessingException($"Member '{p.Name}' does not allow a null getter result.");
                    return;
                case NullWriteAction.ThrowValueNull:
                    ThrowHelper.ThrowNullCannotRepresentInvalidOp(p.MemberType);
                    return;
                default:
                    sb.WriteBytes(sameNs ? p.NilTag : p.NilWithNsTag);
                    return;
            }
        }
        if (p.IsDerivedList(list))
        {
            if (sb.Declined) return;
            var scope = new QNameWriteScope(
                childPlan.ActiveRootPrefixes,
                options.XmlEdition,
                xsiInScope: p.XsiPrebound,
                historyCount: (childPlan.ActiveRootPrefixes?.History.Length ?? 1) + Math.Max(0, depth));
            WriteCollectionProperty(p, list, ref sb, parentNs, depth, options, false, ignoreNull, ignoreDefault, ref scope);
            if (scope.DeclinedCollision) sb.Declined = true;
            return;
        }
        ReadOnlySpan<TItem> span = CollectionsMarshal.AsSpan(list);
        if (span.Length == 0)
        {
            if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag);
            return;
        }
        WriteNestedItemsSpan(ref sb, span, p, childPlan, parentNs, sameNs, depth, options, ignoreNull, ignoreDefault);
    }

    private static void WriteNestedArrayElementHelper<TItem>(ref FastUtf8Buffer sb, TItem?[]? array, FastWriteProp p,
        FastWritePlan childPlan, string parentNs, int depth, XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault) where TItem : class
    {
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (array is null)
        {
            switch (p.EvaluateNullAction(options, ignoreNull, ignoreDefault))
            {
                case NullWriteAction.Omit:
                    return;
                case NullWriteAction.ThrowNullable:
                    ThrowHelper.ThrowXmlProcessingException($"Member '{p.Name}' does not allow a null getter result.");
                    return;
                case NullWriteAction.ThrowValueNull:
                    ThrowHelper.ThrowNullCannotRepresentInvalidOp(p.MemberType);
                    return;
                default:
                    sb.WriteBytes(sameNs ? p.NilTag : p.NilWithNsTag);
                    return;
            }
        }
        if (array.Length == 0)
        {
            if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag);
            return;
        }
        WriteNestedItemsSpan(ref sb, array.AsSpan(), p, childPlan, parentNs, sameNs, depth, options, ignoreNull, ignoreDefault);
    }

    private static void WriteNestedItemsSpan<TItem>(ref FastUtf8Buffer sb, ReadOnlySpan<TItem?> span, FastWriteProp p,
        FastWritePlan childPlan, string parentNs, bool sameNs, int depth, XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault) where TItem : class
    {
        if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
        string containerDefaultNs = p.IsUnwrapped ? parentNs : (p.HasPrefix ? parentNs : p.NamespaceUri);
        bool itemSameNs = p.IsUnwrapped ? sameNs : (p.ItemHasPrefix || string.Equals(p.ItemNamespace, containerDefaultNs, StringComparison.Ordinal));
        byte[] itemOpen = itemSameNs ? p.ItemOpenTag : p.ItemOpenWithNsTag;
        byte[] itemOpenPrefix = p.ItemOpenPrefix;
        byte[] itemClose = p.ItemCloseTag;
        byte[] itemNil = itemSameNs ? p.ItemNilTag : p.ItemNilWithNsTag;
        string itemDefaultNs = p.ItemHasPrefix ? containerDefaultNs : p.ItemNamespace;
        int itemDepth = p.IsUnwrapped ? depth + 1 : depth + 2;
        bool respectNullable = options.RespectNullableAnnotations;
        if (childPlan.PolymorphicTable is not null)
        {
            if (sb.Declined) return;
            int parentHistCount = (childPlan.ActiveRootPrefixes?.History.Length ?? 1) + Math.Max(0, itemDepth - 1);
            var polyScope = new QNameWriteScope(
                childPlan.ActiveRootPrefixes,
                options.XmlEdition,
                xsiInScope: p.XsiPrebound,
                historyCount: parentHistCount);
            for (int i = 0; i < span.Length; i++)
            {
                TItem? item = span[i];
                if (item is null) { sb.WriteBytes(itemNil); continue; }
                WritePolymorphicElementToBuffer(
                    childPlan, item, itemOpenPrefix, [], p.ItemNsDecl, itemClose,
                    p.ItemNamespace, itemDefaultNs, includeNsDecl: !itemSameNs, isRoot: false,
                    itemDepth, options, indented: false, ignoreNull, ignoreDefault, ref sb, ref polyScope);
                if (polyScope.DeclinedCollision || sb.Declined) { sb.Declined = true; return; }
            }
            if (!p.IsUnwrapped) sb.WriteBytes(p.CloseTag);
            return;
        }
        if (childPlan.UnionTable is not null)
        {
            if (sb.Declined) return;
            int parentHistCount = (childPlan.ActiveRootPrefixes?.History.Length ?? 1) + Math.Max(0, itemDepth - 1);
            var unionScope = new QNameWriteScope(
                childPlan.ActiveRootPrefixes,
                options.XmlEdition,
                xsiInScope: p.XsiPrebound,
                historyCount: parentHistCount);
            for (int i = 0; i < span.Length; i++)
            {
                TItem? item = span[i];
                if (item is null) { sb.WriteBytes(itemNil); continue; }
                WriteUnionElementToBuffer(
                    childPlan, item, itemOpenPrefix, [], p.ItemNsDecl, itemClose,
                    itemDefaultNs, includeNsDecl: !itemSameNs, isRoot: false,
                    itemDepth, options, indented: false, ignoreNull, ignoreDefault, ref sb, ref unionScope);
                if (unionScope.DeclinedCollision || sb.Declined) { sb.Declined = true; return; }
            }
            if (!p.IsUnwrapped) sb.WriteBytes(p.CloseTag);
            return;
        }
        CompiledBodyWriter? childCompiled = childPlan.CompiledBody;
        bool useCompiled = childCompiled is not null && string.Equals(itemDefaultNs, childPlan.BodyDefaultNamespace, StringComparison.Ordinal);

        if (childPlan.HasAttributes)
        {
            FastWriteAttr? itemTextProp = childPlan.TextProp;
            bool hasElements = childPlan.Elements.Length > 0;
            for (int i = 0; i < span.Length; i++)
            {
                TItem? item = span[i];
                if (item is null) { sb.WriteBytes(itemNil); continue; }
                if (item.GetType() != childPlan.Type) ThrowPolymorphism();
                var itemScope = new QNameWriteScope(childPlan.ActiveRootPrefixes, options.XmlEdition);
                int attrSynIdx = 0;
                sb.WriteBytes(itemOpenPrefix);
                WriteAttributes(childPlan, item, ref sb, itemDefaultNs, ignoreDefault, respectNullable, ref itemScope, ref attrSynIdx);
                if (itemScope.DeclinedCollision) { sb.Declined = true; return; }
                if (itemTextProp is not null)
                {
                    if (ReflectionFastCommon.IsQualifiedNameScalar(itemTextProp.Scalar))
                    {
                        if (WriteQualifiedNameTextPropOrSelfClose(itemTextProp, item, p.ItemNsDecl, !itemSameNs, itemDefaultNs, ref sb, respectNullable, ref itemScope, ref attrSynIdx))
                            sb.WriteBytes(itemClose);
                        continue;
                    }
                    if (!itemSameNs) sb.WriteBytes(p.ItemNsDecl);
                    if (WriteTextPropOrSelfClose(itemTextProp, item, ref sb, respectNullable))
                        sb.WriteBytes(itemClose);
                    continue;
                }
                if (!itemSameNs) sb.WriteBytes(p.ItemNsDecl);
                if (!hasElements)
                {
                    sb.Write(" />"u8);
                    continue;
                }
                int tagEnd = sb.Length;
                sb.WriteByte((byte)'>');
                if (useCompiled && !itemScope.HasSyntheticBindings) childCompiled!(childPlan, item, ref sb, itemDefaultNs, itemDepth, options, ignoreNull, ignoreDefault);
                else WriteBodyInterpreted(childPlan, item, ref sb, itemDefaultNs, itemDepth, options, indented: false, ignoreNull, ignoreDefault, ref itemScope);
                if (itemScope.DeclinedCollision || sb.Declined) { sb.Declined = true; return; }
                if (sb.Length > tagEnd + 1) sb.WriteBytes(itemClose);
                else { sb.Length = tagEnd; sb.Write(" />"u8); }
            }
        }
        else if (childPlan.TextProp is { } itemTpNoAttr)
        {
            bool isQNameText = ReflectionFastCommon.IsQualifiedNameScalar(itemTpNoAttr.Scalar);
            for (int i = 0; i < span.Length; i++)
            {
                TItem? item = span[i];
                if (item is null) { sb.WriteBytes(itemNil); continue; }
                if (item.GetType() != childPlan.Type) ThrowPolymorphism();
                sb.WriteBytes(itemOpenPrefix);
                if (isQNameText)
                {
                    var itemScope = new QNameWriteScope(childPlan.ActiveRootPrefixes, options.XmlEdition);
                    int attrSynIdx = 0;
                    if (WriteQualifiedNameTextPropOrSelfClose(itemTpNoAttr, item, p.ItemNsDecl, !itemSameNs, itemDefaultNs, ref sb, respectNullable, ref itemScope, ref attrSynIdx))
                        sb.WriteBytes(itemClose);
                }
                else
                {
                    if (!itemSameNs) sb.WriteBytes(p.ItemNsDecl);
                    if (WriteTextPropOrSelfClose(itemTpNoAttr, item, ref sb, respectNullable))
                        sb.WriteBytes(itemClose);
                }
            }
        }
        else if (useCompiled)
        {
            for (int i = 0; i < span.Length; i++)
            {
                TItem? item = span[i];
                if (item is null) { sb.WriteBytes(itemNil); continue; }
                sb.WriteBytes(itemOpen);
                int bodyStart = sb.Length;
                childCompiled!(childPlan, item, ref sb, itemDefaultNs, itemDepth, options, ignoreNull, ignoreDefault);
                if (sb.Length > bodyStart) sb.WriteBytes(itemClose);
                else { sb.Length = bodyStart - 1; sb.Write(" />"u8); }
            }
        }
        else
        {
            var itemScope = new QNameWriteScope(childPlan.ActiveRootPrefixes, options.XmlEdition);
            for (int i = 0; i < span.Length; i++)
            {
                TItem? item = span[i];
                if (item is null) { sb.WriteBytes(itemNil); continue; }
                sb.WriteBytes(itemOpen);
                int bodyStart = sb.Length;
                WriteBodyInterpreted(childPlan, item, ref sb, itemDefaultNs, itemDepth, options, indented: false, ignoreNull, ignoreDefault, ref itemScope);
                if (sb.Length > bodyStart) sb.WriteBytes(itemClose);
                else { sb.Length = bodyStart - 1; sb.Write(" />"u8); }
            }
        }
        if (!p.IsUnwrapped) sb.WriteBytes(p.CloseTag);
    }

    private static void WriteStringImmutableArrayElementHelper(ref FastUtf8Buffer sb, ImmutableArray<string?> imm, FastWriteProp p, string parentNs, bool ignoreNull)
    {
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (imm.IsDefault)
        {
            if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
            _ = ((System.Collections.IEnumerable)imm).GetEnumerator();
            return;
        }
        if (imm.IsEmpty)
        {
            if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag);
            return;
        }
        WriteStringItemsSpan(ref sb, imm.AsSpan(), p, parentNs, sameNs);
    }

    private static void WriteStringSequenceElementHelper(ref FastUtf8Buffer sb, IEnumerable<string?>? seq, FastWriteProp p, string parentNs, bool ignoreNull)
    {
        if (seq is string?[] arr) { WriteStringArrayElementHelper(ref sb, arr, p, parentNs, ignoreNull); return; }
        if (seq is List<string?> list && list.GetType() == typeof(List<string?>)) { WriteStringListElementHelper(ref sb, list, p, parentNs, ignoreNull); return; }
        if (seq is FrozenSet<string?> fs && ReflectionFastCommon.IsGenuineBclFrozenSet(fs.GetType())) { WriteStringImmutableArrayElementHelper(ref sb, fs.Items, p, parentNs, ignoreNull); return; }
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (seq is null)
        {
            if (!p.IsUnwrapped && !ignoreNull) sb.WriteBytes(sameNs ? p.NilTag : p.NilWithNsTag);
            return;
        }
        var seqScope = default(QNameWriteScope);
        WriteCollectionProperty(p, seq, ref sb, parentNs, 0, null, false, ignoreNull, false, ref seqScope);
    }

    private static void WriteByteArrayImmutableArrayElementHelper(ref FastUtf8Buffer sb, ImmutableArray<byte[]?> imm, FastWriteProp p, string parentNs, bool ignoreNull)
    {
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (imm.IsDefault)
        {
            if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
            _ = ((System.Collections.IEnumerable)imm).GetEnumerator();
            return;
        }
        if (imm.IsEmpty)
        {
            if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag);
            return;
        }
        WriteByteArrayItemsSpan(ref sb, imm.AsSpan(), p, parentNs, sameNs);
    }

    private static void WriteByteArraySequenceElementHelper(ref FastUtf8Buffer sb, IEnumerable<byte[]?>? seq, FastWriteProp p, string parentNs, bool ignoreNull)
    {
        if (seq is byte[]?[] arr) { WriteByteArrayArrayElementHelper(ref sb, arr, p, parentNs, ignoreNull); return; }
        if (seq is List<byte[]?> list && list.GetType() == typeof(List<byte[]?>)) { WriteByteArrayListElementHelper(ref sb, list, p, parentNs, ignoreNull); return; }
        if (seq is FrozenSet<byte[]?> fs && ReflectionFastCommon.IsGenuineBclFrozenSet(fs.GetType())) { WriteByteArrayImmutableArrayElementHelper(ref sb, fs.Items, p, parentNs, ignoreNull); return; }
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (seq is null)
        {
            if (!p.IsUnwrapped && !ignoreNull) sb.WriteBytes(sameNs ? p.NilTag : p.NilWithNsTag);
            return;
        }
        var seqScope = default(QNameWriteScope);
        WriteCollectionProperty(p, seq, ref sb, parentNs, 0, null, false, ignoreNull, false, ref seqScope);
    }

    private static void WriteUriImmutableArrayElementHelper(ref FastUtf8Buffer sb, ImmutableArray<Uri?> imm, FastWriteProp p, string parentNs, bool ignoreNull)
    {
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (imm.IsDefault)
        {
            if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
            _ = ((System.Collections.IEnumerable)imm).GetEnumerator();
            return;
        }
        if (imm.IsEmpty)
        {
            if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag);
            return;
        }
        WriteUriItemsSpan(ref sb, imm.AsSpan(), p, parentNs, sameNs);
    }

    private static void WriteUriSequenceElementHelper(ref FastUtf8Buffer sb, IEnumerable<Uri?>? seq, FastWriteProp p, string parentNs, bool ignoreNull)
    {
        if (seq is Uri?[] arr) { WriteUriArrayElementHelper(ref sb, arr, p, parentNs, ignoreNull); return; }
        if (seq is List<Uri?> list && list.GetType() == typeof(List<Uri?>)) { WriteUriListElementHelper(ref sb, list, p, parentNs, ignoreNull); return; }
        if (seq is FrozenSet<Uri?> fs && ReflectionFastCommon.IsGenuineBclFrozenSet(fs.GetType())) { WriteUriImmutableArrayElementHelper(ref sb, fs.Items, p, parentNs, ignoreNull); return; }
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (seq is null)
        {
            if (!p.IsUnwrapped && !ignoreNull) sb.WriteBytes(sameNs ? p.NilTag : p.NilWithNsTag);
            return;
        }
        var seqScope = default(QNameWriteScope);
        WriteCollectionProperty(p, seq, ref sb, parentNs, 0, null, false, ignoreNull, false, ref seqScope);
    }

    private static void WriteVersionImmutableArrayElementHelper(ref FastUtf8Buffer sb, ImmutableArray<Version?> imm, FastWriteProp p, string parentNs, bool ignoreNull)
    {
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (imm.IsDefault)
        {
            if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
            _ = ((System.Collections.IEnumerable)imm).GetEnumerator();
            return;
        }
        if (imm.IsEmpty)
        {
            if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag);
            return;
        }
        WriteVersionItemsSpan(ref sb, imm.AsSpan(), p, parentNs, sameNs);
    }

    private static void WriteVersionSequenceElementHelper(ref FastUtf8Buffer sb, IEnumerable<Version?>? seq, FastWriteProp p, string parentNs, bool ignoreNull)
    {
        if (seq is Version?[] arr) { WriteVersionArrayElementHelper(ref sb, arr, p, parentNs, ignoreNull); return; }
        if (seq is List<Version?> list && list.GetType() == typeof(List<Version?>)) { WriteVersionListElementHelper(ref sb, list, p, parentNs, ignoreNull); return; }
        if (seq is FrozenSet<Version?> fs && ReflectionFastCommon.IsGenuineBclFrozenSet(fs.GetType())) { WriteVersionImmutableArrayElementHelper(ref sb, fs.Items, p, parentNs, ignoreNull); return; }
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (seq is null)
        {
            if (!p.IsUnwrapped && !ignoreNull) sb.WriteBytes(sameNs ? p.NilTag : p.NilWithNsTag);
            return;
        }
        var seqScope = default(QNameWriteScope);
        WriteCollectionProperty(p, seq, ref sb, parentNs, 0, null, false, ignoreNull, false, ref seqScope);
    }

    private static void WriteScalarImmutableArrayElementHelper<T>(ref FastUtf8Buffer sb, ImmutableArray<T> imm, FastWriteProp p, string parentNs, bool ignoreNull)
        where T : struct
    {
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (imm.IsDefault)
        {
            if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
            _ = ((System.Collections.IEnumerable)imm).GetEnumerator();
            return;
        }
        if (imm.IsEmpty)
        {
            if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag);
            return;
        }
        WriteScalarItemsSpan<T>(ref sb, imm.AsSpan(), p, parentNs, sameNs);
    }

    private static void WriteScalarSequenceElementHelper<T>(ref FastUtf8Buffer sb, IEnumerable<T>? seq, FastWriteProp p, string parentNs, bool ignoreNull)
        where T : struct
    {
        if (seq is T[] arr) { WriteScalarArrayElementHelper(ref sb, arr, p, parentNs, ignoreNull); return; }
        if (seq is List<T> list && list.GetType() == typeof(List<T>)) { WriteScalarListElementHelper(ref sb, list, p, parentNs, ignoreNull); return; }
        if (seq is ImmutableArray<T> imm) { WriteScalarImmutableArrayElementHelper(ref sb, imm, p, parentNs, ignoreNull); return; }
        if (seq is FrozenSet<T> fs && ReflectionFastCommon.IsGenuineBclFrozenSet(fs.GetType())) { WriteScalarImmutableArrayElementHelper(ref sb, fs.Items, p, parentNs, ignoreNull); return; }
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (seq is null)
        {
            if (!p.IsUnwrapped && !ignoreNull) sb.WriteBytes(sameNs ? p.NilTag : p.NilWithNsTag);
            return;
        }
        string containerDefaultNs = p.IsUnwrapped ? parentNs : (p.HasPrefix ? parentNs : p.NamespaceUri);
        bool itemSameNs = p.IsUnwrapped ? sameNs : (p.ItemHasPrefix || string.Equals(p.ItemNamespace, containerDefaultNs, StringComparison.Ordinal));
        byte[] itemOpen = itemSameNs ? p.ItemOpenTag : p.ItemOpenWithNsTag;
        byte[] itemEmpty = itemSameNs ? p.ItemEmptyTag : p.ItemEmptyWithNsTag;
        byte[] itemClose = p.ItemCloseTag;
        bool useDcEnum = p.Scalar == FastScalarKind.DataContractEnum;
        bool useDcDto = p.Scalar == FastScalarKind.DataContractDateTimeOffset;
        string itemDefaultNs = useDcDto ? (p.ItemHasPrefix ? containerDefaultNs : p.ItemNamespace) : string.Empty;
        bool mayBeEmpty = ReflectionFastCommon.IsVariableLengthScalar(p.Scalar);

        if (seq is HashSet<T> hs && hs.GetType() == typeof(HashSet<T>))
        {
            if (hs.Count == 0)
            {
                if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag);
                return;
            }
            if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
            foreach (T item in hs)
                WriteSingleScalarSeqItem(ref sb, item, itemOpen, itemEmpty, itemClose, useDcEnum, useDcDto, itemDefaultNs, mayBeEmpty);
            if (!p.IsUnwrapped) sb.WriteBytes(p.CloseTag);
            return;
        }

        bool any = false;
        foreach (T item in seq)
        {
            if (!any && !p.IsUnwrapped) sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
            any = true;
            WriteSingleScalarSeqItem(ref sb, item, itemOpen, itemEmpty, itemClose, useDcEnum, useDcDto, itemDefaultNs, mayBeEmpty);
        }
        if (!p.IsUnwrapped)
            sb.WriteBytes(any ? p.CloseTag : sameNs ? p.EmptyTag : p.EmptyWithNsTag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteSingleScalarSeqItem<T>(
        ref FastUtf8Buffer sb, T item, byte[] itemOpen, byte[] itemEmpty, byte[] itemClose,
        bool useDcEnum, bool useDcDto, string itemDefaultNs, bool mayBeEmpty)
        where T : struct
    {
        if (useDcDto)
        {
            sb.WriteBytes(itemOpen);
            DataContractFastHelper.WriteDataContractDateTimeOffset(ref sb, (DateTimeOffset)(object)item, itemDefaultNs, indented: false, options: null, depth: 0);
            sb.WriteBytes(itemClose);
        }
        else if (!mayBeEmpty)
        {
            sb.WriteBytes(itemOpen);
            WriteScalarValue(ref sb, item);
            sb.WriteBytes(itemClose);
        }
        else
        {
            int before = sb.Length;
            sb.WriteBytes(itemOpen);
            int bodyPos = sb.Length;
            if (useDcEnum) DataContractFastEnum.WriteUtf8(ref sb, item);
            else WriteScalarValue(ref sb, item);
            if (sb.Length > bodyPos) sb.WriteBytes(itemClose);
            else { sb.Length = before; sb.WriteBytes(itemEmpty); }
        }
    }

    private static void WriteNullableScalarImmutableArrayElementHelper<T>(ref FastUtf8Buffer sb, ImmutableArray<T?> imm, FastWriteProp p, string parentNs, bool ignoreNull)
        where T : struct
    {
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (imm.IsDefault)
        {
            if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
            _ = ((System.Collections.IEnumerable)imm).GetEnumerator();
            return;
        }
        if (imm.IsEmpty)
        {
            if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag);
            return;
        }
        WriteNullableScalarItemsSpan<T>(ref sb, imm.AsSpan(), p, parentNs, sameNs);
    }

    private static void WriteNullableScalarSequenceElementHelper<T>(ref FastUtf8Buffer sb, IEnumerable<T?>? seq, FastWriteProp p, string parentNs, bool ignoreNull)
        where T : struct
    {
        if (seq is T?[] arr) { WriteNullableScalarArrayElementHelper(ref sb, arr, p, parentNs, ignoreNull); return; }
        if (seq is List<T?> list && list.GetType() == typeof(List<T?>)) { WriteNullableScalarListElementHelper(ref sb, list, p, parentNs, ignoreNull); return; }
        if (seq is ImmutableArray<T?> imm) { WriteNullableScalarImmutableArrayElementHelper(ref sb, imm, p, parentNs, ignoreNull); return; }
        if (seq is FrozenSet<T?> fs && ReflectionFastCommon.IsGenuineBclFrozenSet(fs.GetType())) { WriteNullableScalarImmutableArrayElementHelper(ref sb, fs.Items, p, parentNs, ignoreNull); return; }
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (seq is null)
        {
            if (!p.IsUnwrapped && !ignoreNull) sb.WriteBytes(sameNs ? p.NilTag : p.NilWithNsTag);
            return;
        }
        var seqScope = default(QNameWriteScope);
        WriteCollectionProperty(p, seq, ref sb, parentNs, 0, null, false, ignoreNull, false, ref seqScope);
    }

    private static void WriteNestedImmutableArrayElementHelper<TItem>(ref FastUtf8Buffer sb, ImmutableArray<TItem?> imm, FastWriteProp p,
        FastWritePlan childPlan, string parentNs, int depth, XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault) where TItem : class
    {
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (imm.IsDefault)
        {
            if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
            _ = ((System.Collections.IEnumerable)imm).GetEnumerator();
            return;
        }
        if (imm.IsEmpty)
        {
            if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag);
            return;
        }
        WriteNestedItemsSpan(ref sb, imm.AsSpan(), p, childPlan, parentNs, sameNs, depth, options, ignoreNull, ignoreDefault);
    }

    private static void WriteNestedSequenceElementHelper<TItem>(ref FastUtf8Buffer sb, IEnumerable<TItem?>? seq, FastWriteProp p,
        FastWritePlan childPlan, string parentNs, int depth, XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault) where TItem : class
    {
        if (seq is TItem?[] arr) { WriteNestedArrayElementHelper(ref sb, arr, p, childPlan, parentNs, depth, options, ignoreNull, ignoreDefault); return; }
        if (seq is List<TItem?> list && list.GetType() == typeof(List<TItem?>))
        {
            if (list.Count == 0)
            {
                bool sameNsEmpty = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
                if (!p.IsUnwrapped) sb.WriteBytes(sameNsEmpty ? p.EmptyTag : p.EmptyWithNsTag);
                return;
            }
            bool sameNsList = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
            WriteNestedItemsSpan(ref sb, CollectionsMarshal.AsSpan(list), p, childPlan, parentNs, sameNsList, depth, options, ignoreNull, ignoreDefault);
            return;
        }
        if (seq is ImmutableArray<TItem?> imm) { WriteNestedImmutableArrayElementHelper(ref sb, imm, p, childPlan, parentNs, depth, options, ignoreNull, ignoreDefault); return; }
        if (seq is FrozenSet<TItem?> fs && ReflectionFastCommon.IsGenuineBclFrozenSet(fs.GetType())) { WriteNestedImmutableArrayElementHelper(ref sb, fs.Items, p, childPlan, parentNs, depth, options, ignoreNull, ignoreDefault); return; }
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (seq is null)
        {
            switch (p.EvaluateNullAction(options, ignoreNull, ignoreDefault))
            {
                case NullWriteAction.Omit:
                    return;
                case NullWriteAction.ThrowNullable:
                    ThrowHelper.ThrowXmlProcessingException($"Member '{p.Name}' does not allow a null getter result.");
                    return;
                case NullWriteAction.ThrowValueNull:
                    ThrowHelper.ThrowNullCannotRepresentInvalidOp(p.MemberType);
                    return;
                default:
                    sb.WriteBytes(sameNs ? p.NilTag : p.NilWithNsTag);
                    return;
            }
        }
        var nestedSeqScope = new QNameWriteScope(
            childPlan.ActiveRootPrefixes,
            options.XmlEdition,
            xsiInScope: p.XsiPrebound,
            historyCount: (childPlan.ActiveRootPrefixes?.History.Length ?? 1) + Math.Max(0, depth));
        WriteCollectionProperty(p, seq, ref sb, parentNs, depth, options, false, ignoreNull, ignoreDefault, ref nestedSeqScope);
    }

    // -------------------------------------------------------------------------
    // Zero-Boxing JIT Compiled Struct Writers (Root, Nested, Collections, Attrs, Text)
    // -------------------------------------------------------------------------

    private static bool TryWriteRootTyped<T>(FastWritePlan plan, in T value, bool isNullable, XmlSerializerOptions options, ref FastUtf8Buffer sb)
    {
        if (RuntimeFeature.IsDynamicCodeSupported &&
            !options.WriteIndented &&
            !(plan.HasQNameAttributes && plan.HasNonEmptyChildElementNamespaces) &&
            (!options.IgnoreNullValues || plan.AllAutoProperties))
        {
            if (!isNullable)
            {
                CompiledTypedRootWriter<T>? rootWriter = (CompiledTypedRootWriter<T>?)plan.CompiledStructRoot;
                if (rootWriter is null && Volatile.Read(ref plan.StructCompilationState) != CompilationCompleted)
                {
                    TryEnsureCompiledStructWriters<T>(plan);
                    rootWriter = (CompiledTypedRootWriter<T>?)plan.CompiledStructRoot;
                }
                if (rootWriter is not null)
                    return rootWriter(plan, in value, options, ref sb);
            }
            else
            {
                CompiledTypedRootWriter<T>? nullableRootWriter = (CompiledTypedRootWriter<T>?)plan.CompiledNullableStructRoot;
                if (nullableRootWriter is null && Volatile.Read(ref plan.NullableStructCompilationState) != CompilationCompleted)
                {
                    TryEnsureCompiledNullableStructRootWriter<T>(plan);
                    nullableRootWriter = (CompiledTypedRootWriter<T>?)plan.CompiledNullableStructRoot;
                }
                if (nullableRootWriter is not null)
                    return nullableRootWriter(plan, in value, options, ref sb);
            }
        }

        object? boxed = value;
        if (boxed is null)
        {
            sb.WriteBytes(plan.RootNilTag);
            return true;
        }
        return TryWriteRoot(plan, boxed, options, ref sb);
    }

    private static bool WriteNonNullStructRootFromNullableHelper<TStruct>(
        FastWritePlan plan, in TStruct value, XmlSerializerOptions options, ref FastUtf8Buffer sb)
        where TStruct : struct
    {
        CompiledTypedRootWriter<TStruct>? rootWriter = (CompiledTypedRootWriter<TStruct>?)plan.CompiledStructRoot;
        if (rootWriter is null && Volatile.Read(ref plan.StructCompilationState) != CompilationCompleted)
        {
            TryEnsureCompiledStructWriters<TStruct>(plan);
            rootWriter = (CompiledTypedRootWriter<TStruct>?)plan.CompiledStructRoot;
        }
        if (rootWriter is not null)
            return rootWriter(plan, in value, options, ref sb);
        return TryWriteRoot(plan, value, options, ref sb);
    }

    private static void WriteRootNilTagHelper(FastWritePlan plan, ref FastUtf8Buffer sb) =>
        sb.WriteBytes(plan.RootNilTag);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void EnsureCompiledStructWritersForChild<TStruct>(FastWritePlan childPlan)
        where TStruct : struct
    {
        if (RuntimeFeature.IsDynamicCodeSupported && Volatile.Read(ref childPlan.StructCompilationState) != CompilationCompleted)
            TryEnsureCompiledStructWriters<TStruct>(childPlan);
    }

    [UnconditionalSuppressMessage("Trimming", "IL2060", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported; only closed internal write helpers are instantiated on JIT.")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported; Nullable<T>.HasValue and GetValueOrDefault are always preserved.")]
    [UnconditionalSuppressMessage("Trimming", "IL2090", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported; Nullable<T>.HasValue and GetValueOrDefault are always preserved.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported; interpreted fallback handles AOT.")]
    private static void TryEnsureCompiledNullableStructRootWriter<TNullable>(FastWritePlan plan)
    {
        if (!RuntimeFeature.IsDynamicCodeSupported) return;
        Type? underlying = Nullable.GetUnderlyingType(typeof(TNullable));
        if (underlying is null || underlying != plan.Type)
            return;
        if (Volatile.Read(ref plan.NullableStructCompilationState) == CompilationCompleted)
            return;

        lock (s_compileLock)
        {
            if (plan.NullableStructCompilationState != CompilationUncompiled)
                return;

            int nextState = CompilationUncompiled;
            plan.NullableStructCompilationState = CompilationInProgress;
            try
            {
                MethodInfo hasValueGetter = typeof(TNullable).GetProperty("HasValue")!.GetMethod!;
                MethodInfo getValueOrDefault = typeof(TNullable).GetMethod("GetValueOrDefault", Type.EmptyTypes)!;
                MethodInfo writeInner = s_writeNonNullStructRootFromNullable.MakeGenericMethod(underlying);

                var dm = new DynamicMethod(
                    "StxFastNullableStructRoot_" + underlying.Name,
                    typeof(bool),
                    [typeof(FastWritePlan), typeof(TNullable).MakeByRefType(), typeof(XmlSerializerOptions), typeof(FastUtf8Buffer).MakeByRefType()],
                    typeof(ReflectionFastWrite).Module,
                    skipVisibility: true);

                ILGenerator il = dm.GetILGenerator();
                LocalBuilder innerLocal = il.DeclareLocal(underlying);
                Label hasValueLabel = il.DefineLabel();

                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Call, hasValueGetter);
                il.Emit(OpCodes.Brtrue_S, hasValueLabel);

                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldarg_3);
                il.Emit(OpCodes.Call, s_writeRootNilTag);
                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Ret);

                il.MarkLabel(hasValueLabel);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Call, getValueOrDefault);
                il.Emit(OpCodes.Stloc, innerLocal);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldloca, innerLocal);
                il.Emit(OpCodes.Ldarg_2);
                il.Emit(OpCodes.Ldarg_3);
                il.Emit(OpCodes.Call, writeInner);
                il.Emit(OpCodes.Ret);

                plan.CompiledNullableStructRoot = dm.CreateDelegate<CompiledTypedRootWriter<TNullable>>();
                nextState = CompilationCompleted;
            }
            finally
            {
                Volatile.Write(ref plan.NullableStructCompilationState, nextState);
            }
        }
    }

    [UnconditionalSuppressMessage("Trimming", "IL2060", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported; only closed internal write helpers are instantiated on JIT.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported; interpreted fallback handles AOT.")]
    private static void TryEnsureCompiledStructWriters<TStruct>(FastWritePlan plan)
    {
        if (!RuntimeFeature.IsDynamicCodeSupported) return;
        if (typeof(TStruct) != plan.Type) return;
        if (plan.UnionTable is not null)
        {
            _ = TryEnsureCompiledStructUnionWriter<TStruct>(plan);
            return;
        }
        if (Volatile.Read(ref plan.StructCompilationState) == CompilationCompleted)
            return;

        lock (s_compileLock)
        {
            if (plan.StructCompilationState != CompilationUncompiled)
                return;

            int nextState = CompilationUncompiled;
            plan.StructCompilationState = CompilationInProgress;
            try
            {
                CompileStructWritersCore<TStruct>(plan);
                nextState = CompilationCompleted;
            }
            finally
            {
                Volatile.Write(ref plan.StructCompilationState, nextState);
            }
        }
    }

    [UnconditionalSuppressMessage("Trimming", "IL2060", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported; only closed internal write helpers are instantiated on JIT.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported; interpreted fallback handles AOT.")]
    private static void CompileStructWritersCore<TStruct>(FastWritePlan plan)
    {
        if (plan.HasQNameAttributes && plan.HasNonEmptyChildElementNamespaces)
            return;

        CompiledTypedAttrWriter<TStruct>? attrWriter = null;
        if (plan.HasAttributes)
        {
            attrWriter = TryCompileStructAttributesWriter<TStruct>(plan);
            if (attrWriter is null) return;
            plan.CompiledStructAttrs = attrWriter;
        }

        CompiledTypedTextWriter<TStruct>? textWriter = null;
        if (plan.TextProp is not null)
        {
            textWriter = TryCompileStructTextWriter<TStruct>(plan);
            if (textWriter is null) return;
            plan.CompiledStructText = textWriter;
        }

        CompiledTypedBodyWriter<TStruct>? bodyWriter = null;
        if (plan.Elements.Length > 0)
        {
            if (!CanCompileBodyElements(plan)) return;

            for (int i = 0; i < plan.ChildPlans.Length; i++)
            {
                if (plan.ChildPlans[i] is { } cp)
                    PrecompileChildWritePlanTree(cp);
            }

            var dm = new DynamicMethod(
                "StxFastStructWrite_" + plan.Type.Name,
                typeof(void),
                [typeof(FastWritePlan), typeof(TStruct).MakeByRefType(), typeof(FastUtf8Buffer).MakeByRefType(), typeof(string), typeof(int), typeof(XmlSerializerOptions), typeof(bool), typeof(bool)],
                typeof(ReflectionFastWrite).Module,
                skipVisibility: true);

            ILGenerator il = dm.GetILGenerator();
            LocalBuilder literalsLocal = il.DeclareLocal(typeof(byte[][]));
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, s_literalsField);
            il.Emit(OpCodes.Stloc, literalsLocal);

            EmitBodyElementsIL(il, plan, typedLocal: null, ownerIsByRefArg1: true, literalsLocal);

            il.Emit(OpCodes.Ret);
            bodyWriter = dm.CreateDelegate<CompiledTypedBodyWriter<TStruct>>();
            plan.CompiledStructBody = bodyWriter;
        }

        plan.CompiledStructRoot = CreateTypedStructRootWriter(attrWriter, textWriter, bodyWriter);
    }

    private static CompiledTypedRootWriter<TStruct> CreateTypedStructRootWriter<TStruct>(
        CompiledTypedAttrWriter<TStruct>? attrWriter,
        CompiledTypedTextWriter<TStruct>? textWriter,
        CompiledTypedBodyWriter<TStruct>? bodyWriter)
    {
        if (attrWriter is null && textWriter is null && bodyWriter is null)
        {
            return static (FastWritePlan p, in TStruct _, XmlSerializerOptions _, ref FastUtf8Buffer sb) =>
            {
                sb.WriteBytes(p.RootSelfCloseTag);
                return true;
            };
        }

        if (attrWriter is null && textWriter is null)
        {
            return (FastWritePlan p, in TStruct value, XmlSerializerOptions options, ref FastUtf8Buffer sb) =>
            {
                bool ignoreNull = options.IgnoreNullValues || options.DefaultIgnoreCondition != XmlIgnoreCondition.Never;
                bool ignoreDefault = options.DefaultIgnoreCondition == XmlIgnoreCondition.WhenWritingDefault;
                sb.WriteBytes(p.RootOpenTag);
                int bodyStart = sb.Length;
                bodyWriter!(p, in value, ref sb, p.BodyDefaultNamespace, 0, options, ignoreNull, ignoreDefault);
                if (sb.Declined) return false;
                if (sb.Length > bodyStart) sb.WriteBytes(p.RootCloseTag);
                else { sb.Length = bodyStart - 1; sb.Write(" />"u8); }
                return true;
            };
        }

        return (FastWritePlan p, in TStruct value, XmlSerializerOptions options, ref FastUtf8Buffer sb) =>
        {
            bool ignoreNull = options.IgnoreNullValues || options.DefaultIgnoreCondition != XmlIgnoreCondition.Never;
            bool ignoreDefault = options.DefaultIgnoreCondition == XmlIgnoreCondition.WhenWritingDefault;
            bool respectNullable = options.RespectNullableAnnotations;
            var scope = new QNameWriteScope(p.ActiveRootPrefixes, options.XmlEdition);
            int attrSynIdx = 0;

            sb.WriteBytes(p.RootOpenPrefix);
            if (p.RootHoistedNsPrefix.Length != 0) sb.WriteBytes(p.RootHoistedNsPrefix);
            if (attrWriter is not null)
            {
                attrWriter(p, in value, ref sb, p.BodyDefaultNamespace, ignoreDefault, respectNullable, ref scope, ref attrSynIdx);
                if (scope.DeclinedCollision) return false;
            }
            if (textWriter is not null)
            {
                if (textWriter(p, in value, p.RootNsSuffix, p.RootNsSuffix.Length != 0, p.BodyDefaultNamespace, ref sb, respectNullable, ref scope, ref attrSynIdx))
                    sb.WriteBytes(p.RootCloseTag);
                return true;
            }
            if (p.RootNsSuffix.Length != 0) sb.WriteBytes(p.RootNsSuffix);
            if (bodyWriter is null)
            {
                sb.Write(" />"u8);
                return true;
            }
            int tagEnd = sb.Length;
            sb.WriteByte((byte)'>');
            if (!scope.HasSyntheticBindings)
                bodyWriter(p, in value, ref sb, p.BodyDefaultNamespace, 0, options, ignoreNull, ignoreDefault);
            else
                WriteBodyInterpreted(p, value!, ref sb, p.BodyDefaultNamespace, 0, options, indented: false, ignoreNull, ignoreDefault, ref scope);
            if (scope.DeclinedCollision || sb.Declined) return false;
            if (sb.Length > tagEnd + 1) sb.WriteBytes(p.RootCloseTag);
            else { sb.Length = tagEnd; sb.Write(" />"u8); }
            return true;
        };
    }

    [UnconditionalSuppressMessage("Trimming", "IL2060", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported via TryEnsureCompiledStructWriters.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported via TryEnsureCompiledStructWriters.")]
    private static CompiledTypedAttrWriter<TStruct>? TryCompileStructAttributesWriter<TStruct>(FastWritePlan plan)
    {
        FastWriteAttr[] attrs = plan.Attributes;
        for (int i = 0; i < attrs.Length; i++)
        {
            if (attrs[i].IgnoreMode != FastMemberIgnoreMode.AlwaysOmit &&
                attrs[i].AutoProp?.GetMethod is null && attrs[i].ClrField is null)
                return null;
        }

        var dm = new DynamicMethod(
            "StxFastStructAttrs_" + plan.Type.Name,
            typeof(void),
            [
                typeof(FastWritePlan),
                typeof(TStruct).MakeByRefType(),
                typeof(FastUtf8Buffer).MakeByRefType(),
                typeof(string),
                typeof(bool),
                typeof(bool),
                typeof(QNameWriteScope).MakeByRefType(),
                typeof(int).MakeByRefType()
            ],
            typeof(ReflectionFastWrite).Module,
            skipVisibility: true);

        ILGenerator il = dm.GetILGenerator();
        for (int i = 0; i < attrs.Length; i++)
        {
            FastWriteAttr a = attrs[i];
            if (a.IgnoreMode == FastMemberIgnoreMode.AlwaysOmit)
                continue;

            bool needsBoxed = a.HasDefaultValue || a.DefaultValueTest is not null ||
                ReflectionFastCommon.IsQualifiedNameScalar(a.Scalar) ||
                (ReflectionFastCommon.IsReferenceScalar(a.Scalar) && a.Scalar != FastScalarKind.String);

            if (needsBoxed)
            {
                il.Emit(OpCodes.Ldarg_0); // plan
                il.Emit(OpCodes.Ldc_I4, i);
                EmitLoadAttrMemberOnStruct(il, a);
                if (a.PropertyType.IsValueType)
                    il.Emit(OpCodes.Box, a.PropertyType);
                il.Emit(OpCodes.Ldarg_2); // ref sb
                il.Emit(OpCodes.Ldarg_3); // elemDefaultNs
                il.Emit(OpCodes.Ldarg, 4); // ignoreDefault
                il.Emit(OpCodes.Ldarg, 5); // respectNullable
                il.Emit(OpCodes.Ldarg, 6); // ref scope
                il.Emit(OpCodes.Ldarg, 7); // ref attrSynIdx
                il.Emit(OpCodes.Call, s_writeStructBoxedAttr);
            }
            else if (a.Scalar == FastScalarKind.String)
            {
                il.Emit(OpCodes.Ldarg_0); // plan
                il.Emit(OpCodes.Ldc_I4, i);
                EmitLoadAttrMemberOnStruct(il, a);
                il.Emit(OpCodes.Ldarg_2); // ref sb
                il.Emit(OpCodes.Ldarg, 5); // respectNullable
                il.Emit(OpCodes.Call, s_writeStructStringAttr);
            }
            else if (a.IsNullableValueType)
            {
                il.Emit(OpCodes.Ldarg_0); // plan
                il.Emit(OpCodes.Ldc_I4, i);
                EmitLoadAttrMemberOnStruct(il, a);
                il.Emit(OpCodes.Ldarg_2); // ref sb
                il.Emit(OpCodes.Ldarg, 5); // respectNullable
                il.Emit(OpCodes.Call, s_writeStructNullableValueAttr.MakeGenericMethod(a.ActualType));
            }
            else
            {
                il.Emit(OpCodes.Ldarg_0); // plan
                il.Emit(OpCodes.Ldc_I4, i);
                EmitLoadAttrMemberOnStruct(il, a);
                il.Emit(OpCodes.Ldarg_2); // ref sb
                il.Emit(OpCodes.Ldarg, 4); // ignoreDefault
                il.Emit(OpCodes.Call, s_writeStructValueAttr.MakeGenericMethod(a.ActualType));
            }
        }

        il.Emit(OpCodes.Ret);
        return dm.CreateDelegate<CompiledTypedAttrWriter<TStruct>>();
    }

    [UnconditionalSuppressMessage("Trimming", "IL2060", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported via TryEnsureCompiledStructWriters.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported via TryEnsureCompiledStructWriters.")]
    private static CompiledTypedTextWriter<TStruct>? TryCompileStructTextWriter<TStruct>(FastWritePlan plan)
    {
        FastWriteAttr tp = plan.TextProp!;
        if (tp.IgnoreMode != FastMemberIgnoreMode.AlwaysOmit &&
            tp.AutoProp?.GetMethod is null && tp.ClrField is null)
            return null;

        var dm = new DynamicMethod(
            "StxFastStructText_" + plan.Type.Name,
            typeof(bool),
            [
                typeof(FastWritePlan),
                typeof(TStruct).MakeByRefType(),
                typeof(byte[]),
                typeof(bool),
                typeof(string),
                typeof(FastUtf8Buffer).MakeByRefType(),
                typeof(bool),
                typeof(QNameWriteScope).MakeByRefType(),
                typeof(int).MakeByRefType()
            ],
            typeof(ReflectionFastWrite).Module,
            skipVisibility: true);

        ILGenerator il = dm.GetILGenerator();
        if (tp.IgnoreMode == FastMemberIgnoreMode.AlwaysOmit)
        {
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldnull);
            il.Emit(OpCodes.Ldarg_2); // nsSuffix
            il.Emit(OpCodes.Ldarg_3); // includeNsSuffix
            il.Emit(OpCodes.Ldarg, 4); // elemDefaultNs
            il.Emit(OpCodes.Ldarg, 5); // ref sb
            il.Emit(OpCodes.Ldarg, 6); // respectNullable
            il.Emit(OpCodes.Ldarg, 7); // ref scope
            il.Emit(OpCodes.Ldarg, 8); // ref attrSynIdx
            il.Emit(OpCodes.Call, s_writeStructBoxedText);
            il.Emit(OpCodes.Ret);
            return dm.CreateDelegate<CompiledTypedTextWriter<TStruct>>();
        }

        if (tp.Scalar == FastScalarKind.String)
        {
            il.Emit(OpCodes.Ldarg_0);
            EmitLoadAttrMemberOnStruct(il, tp);
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Ldarg_3);
            il.Emit(OpCodes.Ldarg, 5);
            il.Emit(OpCodes.Ldarg, 6);
            il.Emit(OpCodes.Call, s_writeStructStringText);
        }
        else if (!ReflectionFastCommon.IsQualifiedNameScalar(tp.Scalar) && tp.PropertyType.IsValueType)
        {
            il.Emit(OpCodes.Ldarg_0);
            EmitLoadAttrMemberOnStruct(il, tp);
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Ldarg_3);
            il.Emit(OpCodes.Ldarg, 5);
            if (tp.IsNullableValueType)
            {
                il.Emit(OpCodes.Ldarg, 6);
                il.Emit(OpCodes.Call, s_writeStructNullableValueText.MakeGenericMethod(tp.ActualType));
            }
            else
            {
                il.Emit(OpCodes.Call, s_writeStructValueText.MakeGenericMethod(tp.ActualType));
            }
        }
        else
        {
            il.Emit(OpCodes.Ldarg_0);
            EmitLoadAttrMemberOnStruct(il, tp);
            if (tp.PropertyType.IsValueType)
                il.Emit(OpCodes.Box, tp.PropertyType);
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Ldarg_3);
            il.Emit(OpCodes.Ldarg, 4);
            il.Emit(OpCodes.Ldarg, 5);
            il.Emit(OpCodes.Ldarg, 6);
            il.Emit(OpCodes.Ldarg, 7);
            il.Emit(OpCodes.Ldarg, 8);
            il.Emit(OpCodes.Call, s_writeStructBoxedText);
        }

        il.Emit(OpCodes.Ret);
        return dm.CreateDelegate<CompiledTypedTextWriter<TStruct>>();
    }

    private static void EmitLoadAttrMemberOnStruct(ILGenerator il, FastWriteAttr a)
    {
        il.Emit(OpCodes.Ldarg_1); // in TStruct
        if (a.ClrField is not null)
            il.Emit(OpCodes.Ldfld, a.ClrField);
        else
            il.Emit(OpCodes.Call, a.AutoProp!.GetMethod!);
    }

    private static void WriteStructStringAttrHelper(FastWritePlan plan, int attrIndex, string? value, ref FastUtf8Buffer sb, bool respectNullable)
    {
        FastWriteAttr a = plan.Attributes[attrIndex];
        if (value is null)
        {
            if (a.IsRequired)
            {
                if (respectNullable && !a.IsGetNullable)
                    ThrowHelper.ThrowXmlProcessingException($"Member '{a.Name}' does not allow a null getter result.");
                ThrowHelper.ThrowXmlProcessingException($"Required attribute '{a.Name}' is null.");
            }
            return;
        }
        sb.WriteBytes(a.Prefix);
        if (value.Length != 0)
            FastXmlEscape.WriteValidatedAttribute(ref sb, value);
        sb.WriteByte((byte)'"');
    }

    private static void WriteStructValueAttrHelper<TAttr>(FastWritePlan plan, int attrIndex, TAttr value, ref FastUtf8Buffer sb, bool optIgnoreDefault)
        where TAttr : struct
    {
        FastWriteAttr a = plan.Attributes[attrIndex];
        if (a.EffectiveIgnoreDefault(optIgnoreDefault) && IsDefaultUnboxedValue(value))
            return;
        sb.WriteBytes(a.Prefix);
        WriteUnboxedAttributeOrTextValue(ref sb, value, isAttribute: true);
        sb.WriteByte((byte)'"');
    }

    private static void WriteStructNullableValueAttrHelper<TAttr>(FastWritePlan plan, int attrIndex, TAttr? value, ref FastUtf8Buffer sb, bool respectNullable)
        where TAttr : struct
    {
        FastWriteAttr a = plan.Attributes[attrIndex];
        if (!value.HasValue)
        {
            if (a.IsRequired)
            {
                if (respectNullable && !a.IsGetNullable)
                    ThrowHelper.ThrowXmlProcessingException($"Member '{a.Name}' does not allow a null getter result.");
                ThrowHelper.ThrowXmlProcessingException($"Required attribute '{a.Name}' is null.");
            }
            return;
        }
        sb.WriteBytes(a.Prefix);
        WriteUnboxedAttributeOrTextValue(ref sb, value.Value, isAttribute: true);
        sb.WriteByte((byte)'"');
    }

    private static void WriteStructBoxedAttrHelper(
        FastWritePlan plan, int attrIndex, object? val, ref FastUtf8Buffer sb, string elemDefaultNs,
        bool optIgnoreDefault, bool respectNullable, ref QNameWriteScope scope, ref int attrSynIdx)
    {
        FastWriteAttr a = plan.Attributes[attrIndex];
        if (val is null)
        {
            if (a.IsRequired)
            {
                if (respectNullable && !a.IsGetNullable)
                    ThrowHelper.ThrowXmlProcessingException($"Member '{a.Name}' does not allow a null getter result.");
                ThrowHelper.ThrowXmlProcessingException($"Required attribute '{a.Name}' is null.");
            }
            return;
        }
        if (a.EffectiveIgnoreDefault(optIgnoreDefault))
        {
            if (a.HasDefaultValue)
            {
                if (a.DefaultValueTest!(val)) return;
            }
            else if (!a.IsNullableValueType && a.PropertyType.IsValueType)
            {
                if (a.DefaultValueTest is not null ? a.DefaultValueTest(val) : IsDefaultScalar(a.Scalar, val))
                    return;
            }
        }
        if (ReflectionFastCommon.IsQualifiedNameScalar(a.Scalar))
        {
            UnpackQualifiedName(val, out string localName, out string ns, out bool isEmpty);
            if (isEmpty)
            {
                sb.WriteBytes(a.Prefix);
                sb.WriteByte((byte)'"');
                return;
            }
            FastUtf8Buffer.ValidateQualifiedNameForWrite(localName, ns, scope.Edition);
            string? pfx = scope.TryLookupPrefix(ns, elemDefaultNs);
            if (pfx is null)
            {
                if (plan.HasNonEmptyChildElementNamespaces && plan.Elements.Length > 0)
                {
                    scope.DeclinedCollision = true;
                    sb.Declined = true;
                    return;
                }
                pfx = scope.AllocateSyntheticPrefix(ref attrSynIdx);
                sb.Write(" xmlns:"u8);
                sb.WriteUtf8Name(pfx);
                sb.Write("=\""u8);
                FastXmlEscape.WriteAttribute(ref sb, ns);
                sb.WriteByte((byte)'"');
                scope.PushSyntheticBinding(pfx, ns);
            }
            sb.WriteBytes(a.Prefix);
            if (pfx.Length != 0)
            {
                sb.WriteUtf8Name(pfx);
                sb.WriteByte((byte)':');
            }
            sb.WriteUtf8Name(localName);
            sb.WriteByte((byte)'"');
            return;
        }
        sb.WriteBytes(a.Prefix);
        WriteScalarValue(a.Scalar, val, ref sb, isAttribute: true);
        sb.WriteByte((byte)'"');
    }

    private static bool WriteStructStringTextHelper(
        FastWritePlan plan, string? value, byte[] nsSuffix, bool includeNsSuffix, ref FastUtf8Buffer sb, bool respectNullable)
    {
        FastWriteAttr tp = plan.TextProp!;
        if (includeNsSuffix) sb.WriteBytes(nsSuffix);
        if (value is null)
        {
            if (respectNullable && !tp.IsGetNullable)
                ThrowHelper.ThrowXmlProcessingException($"Member '{tp.Name}' does not allow a null getter result.");
            XmlThrowHelper.ThrowNullTextMember(tp.Name);
        }
        sb.WriteByte((byte)'>');
        if (value.Length != 0)
            FastXmlEscape.WriteValidatedText(ref sb, value);
        return true;
    }

    private static bool WriteStructValueTextHelper<TVal>(
        FastWritePlan _, TVal value, byte[] nsSuffix, bool includeNsSuffix, ref FastUtf8Buffer sb)
        where TVal : struct
    {
        if (includeNsSuffix) sb.WriteBytes(nsSuffix);
        sb.WriteByte((byte)'>');
        WriteUnboxedAttributeOrTextValue(ref sb, value, isAttribute: false);
        return true;
    }

    private static bool WriteStructNullableValueTextHelper<TVal>(
        FastWritePlan plan, TVal? value, byte[] nsSuffix, bool includeNsSuffix, ref FastUtf8Buffer sb, bool respectNullable)
        where TVal : struct
    {
        FastWriteAttr tp = plan.TextProp!;
        if (includeNsSuffix) sb.WriteBytes(nsSuffix);
        if (!value.HasValue)
        {
            if (respectNullable && !tp.IsGetNullable)
                ThrowHelper.ThrowXmlProcessingException($"Member '{tp.Name}' does not allow a null getter result.");
            if (!tp.IsRequired)
            {
                sb.Write(" />"u8);
                return false;
            }
            XmlThrowHelper.ThrowNullTextMember(tp.Name);
        }
        sb.WriteByte((byte)'>');
        int bodyPos = sb.Length;
        WriteUnboxedAttributeOrTextValue(ref sb, value.Value, isAttribute: false);
        if (sb.Length == bodyPos)
            ThrowHelper.ThrowXmlProcessingException($"Empty nullable text '{tp.Name}' would read as null; use an element member.");
        return true;
    }

    private static bool WriteStructBoxedTextHelper(
        FastWritePlan plan, object? val, byte[] nsSuffix, bool includeNsSuffix, string elemDefaultNs,
        ref FastUtf8Buffer sb, bool respectNullable, ref QNameWriteScope scope, ref int attrSynIdx)
    {
        FastWriteAttr tp = plan.TextProp!;
        if (tp.IgnoreMode == FastMemberIgnoreMode.AlwaysOmit)
        {
            if (includeNsSuffix) sb.WriteBytes(nsSuffix);
            sb.Write(" />"u8);
            return false;
        }
        if (ReflectionFastCommon.IsQualifiedNameScalar(tp.Scalar))
        {
            if (val is null)
            {
                if (respectNullable && !tp.IsGetNullable)
                    ThrowHelper.ThrowXmlProcessingException($"Member '{tp.Name}' does not allow a null getter result.");
                XmlThrowHelper.ThrowNullTextMember(tp.Name);
            }
            UnpackQualifiedName(val, out string localName, out string ns, out bool isEmpty);
            if (isEmpty)
            {
                if (includeNsSuffix) sb.WriteBytes(nsSuffix);
                sb.WriteByte((byte)'>');
                return true;
            }
            FastUtf8Buffer.ValidateQualifiedNameForWrite(localName, ns, scope.Edition);
            string? pfx = scope.TryLookupPrefix(ns, elemDefaultNs);
            if (pfx is null)
            {
                pfx = scope.AllocateSyntheticPrefix(ref attrSynIdx);
                sb.Write(" xmlns:"u8);
                sb.WriteUtf8Name(pfx);
                sb.Write("=\""u8);
                FastXmlEscape.WriteAttribute(ref sb, ns);
                sb.WriteByte((byte)'"');
                scope.PushSyntheticBinding(pfx, ns);
            }
            if (includeNsSuffix) sb.WriteBytes(nsSuffix);
            sb.WriteByte((byte)'>');
            if (pfx.Length != 0)
            {
                sb.WriteUtf8Name(pfx);
                sb.WriteByte((byte)':');
            }
            sb.WriteUtf8Name(localName);
            return true;
        }
        if (includeNsSuffix) sb.WriteBytes(nsSuffix);
        if (val is null)
        {
            if (respectNullable && !tp.IsGetNullable)
                ThrowHelper.ThrowXmlProcessingException($"Member '{tp.Name}' does not allow a null getter result.");
            if (tp.IsNullableValueType && !tp.IsRequired)
            {
                sb.Write(" />"u8);
                return false;
            }
            XmlThrowHelper.ThrowNullTextMember(tp.Name);
        }
        sb.WriteByte((byte)'>');
        int bodyPos = sb.Length;
        WriteScalarValue(tp.Scalar, val, ref sb);
        if (sb.Length == bodyPos && tp.IsNullableValueType)
            ThrowHelper.ThrowXmlProcessingException($"Empty nullable text '{tp.Name}' would read as null; use an element member.");
        return true;
    }

    private static void WriteNestedStructElementHelper<TChild>(
        ref FastUtf8Buffer sb, in TChild value, FastWriteProp p,
        FastWritePlan childPlan, string parentNs, int depth, XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault)
        where TChild : struct
    {
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        string childDefaultNs = p.HasPrefix ? parentNs : p.NamespaceUri;
        EnsureCompiledStructWritersForChild<TChild>(childPlan);
        WriteNestedStructElementCore(
            ref sb, in value, childPlan,
            sameNs ? p.OpenTag : p.OpenWithNsTag,
            p.OpenPrefix, p.NsDecl, p.CloseTag,
            sameNs ? p.EmptyTag : p.EmptyWithNsTag,
            sameNs, childDefaultNs, depth + 1, options, ignoreNull, ignoreDefault, p.XsiPrebound, p.NamespaceUri);
    }

    private static void WriteNestedNullableStructElementHelper<TChild>(
        ref FastUtf8Buffer sb, in TChild? value, FastWriteProp p,
        FastWritePlan childPlan, string parentNs, int depth, XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault)
        where TChild : struct
    {
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (!value.HasValue)
        {
            switch (p.EvaluateNullAction(options, ignoreNull, ignoreDefault))
            {
                case NullWriteAction.Omit:
                    return;
                case NullWriteAction.ThrowNullable:
                    ThrowHelper.ThrowXmlProcessingException($"Member '{p.Name}' does not allow a null getter result.");
                    return;
                case NullWriteAction.ThrowValueNull:
                    ThrowHelper.ThrowNullCannotRepresentInvalidOp(p.MemberType);
                    return;
                default:
                    sb.WriteBytes(sameNs ? p.NilTag : p.NilWithNsTag);
                    return;
            }
        }
        TChild inner = value.GetValueOrDefault();
        string childDefaultNs = p.HasPrefix ? parentNs : p.NamespaceUri;
        EnsureCompiledStructWritersForChild<TChild>(childPlan);
        WriteNestedStructElementCore(
            ref sb, in inner, childPlan,
            sameNs ? p.OpenTag : p.OpenWithNsTag,
            p.OpenPrefix, p.NsDecl, p.CloseTag,
            sameNs ? p.EmptyTag : p.EmptyWithNsTag,
            sameNs, childDefaultNs, depth + 1, options, ignoreNull, ignoreDefault, p.XsiPrebound, p.NamespaceUri);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteNestedStructElementCore<TChild>(
        ref FastUtf8Buffer sb, in TChild value, FastWritePlan childPlan,
        byte[] openTag, byte[] openPrefix, byte[] nsDecl, byte[] closeTag, byte[] emptyTag,
        bool sameNs, string childDefaultNs, int depth, XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault,
        bool xsiPrebound = false, string? elemNs = null)
        where TChild : struct
    {
        if (childPlan.UnionTable is not null)
        {
            if (sb.Declined) return;
            var unionScope = new QNameWriteScope(
                childPlan.ActiveRootPrefixes,
                options.XmlEdition,
                xsiInScope: xsiPrebound,
                historyCount: (childPlan.ActiveRootPrefixes?.History.Length ?? 1) + Math.Max(0, depth - 1));
            WriteUnionElementToBuffer(
                childPlan, value, openPrefix, [], nsDecl, closeTag,
                childDefaultNs, includeNsDecl: !sameNs, isRoot: false,
                depth, options, indented: false, ignoreNull, ignoreDefault, ref sb, ref unionScope);
            if (unionScope.DeclinedCollision) sb.Declined = true;
            return;
        }
        if (!childPlan.HasAttributes && childPlan.TextProp is null && childPlan.Elements.Length == 0)
        {
            sb.WriteBytes(emptyTag);
            return;
        }

        CompiledTypedBodyWriter<TChild>? bodyWriter = (CompiledTypedBodyWriter<TChild>?)childPlan.CompiledStructBody;
        bool useCompiledBody = bodyWriter is not null && string.Equals(childDefaultNs, childPlan.BodyDefaultNamespace, StringComparison.Ordinal);

        if (!childPlan.HasAttributes && childPlan.TextProp is null && useCompiledBody)
        {
            sb.WriteBytes(openTag);
            int bodyStart = sb.Length;
            bodyWriter!(childPlan, in value, ref sb, childDefaultNs, depth, options, ignoreNull, ignoreDefault);
            if (sb.Length > bodyStart) sb.WriteBytes(closeTag);
            else { sb.Length = bodyStart - 1; sb.Write(" />"u8); }
            return;
        }

        WriteNestedStructElementSlow(
            ref sb, in value, childPlan, bodyWriter, useCompiledBody,
            openTag, openPrefix, nsDecl, closeTag, sameNs, childDefaultNs, depth, options, ignoreNull, ignoreDefault);
    }

    private static void WriteNestedStructElementSlow<TChild>(
        ref FastUtf8Buffer sb, in TChild value, FastWritePlan childPlan,
        CompiledTypedBodyWriter<TChild>? bodyWriter, bool useCompiledBody,
        byte[] openTag, byte[] openPrefix, byte[] nsDecl, byte[] closeTag,
        bool sameNs, string childDefaultNs, int depth, XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault)
        where TChild : struct
    {
        bool respectNullable = options.RespectNullableAnnotations;
        if (childPlan.HasAttributes)
        {
            var childScope = new QNameWriteScope(childPlan.ActiveRootPrefixes, options.XmlEdition);
            int attrSynIdx = 0;
            sb.WriteBytes(openPrefix);
            CompiledTypedAttrWriter<TChild>? attrWriter = (CompiledTypedAttrWriter<TChild>?)childPlan.CompiledStructAttrs;
            object? boxed = null;
            if (attrWriter is not null)
                attrWriter(childPlan, in value, ref sb, childDefaultNs, ignoreDefault, respectNullable, ref childScope, ref attrSynIdx);
            else
                WriteAttributes(childPlan, boxed = value, ref sb, childDefaultNs, ignoreDefault, respectNullable, ref childScope, ref attrSynIdx);
            if (childScope.DeclinedCollision) { sb.Declined = true; return; }
            if (childPlan.TextProp is { } childTp)
            {
                CompiledTypedTextWriter<TChild>? textWriter = (CompiledTypedTextWriter<TChild>?)childPlan.CompiledStructText;
                if (textWriter is not null)
                {
                    if (textWriter(childPlan, in value, nsDecl, !sameNs, childDefaultNs, ref sb, respectNullable, ref childScope, ref attrSynIdx))
                        sb.WriteBytes(closeTag);
                    return;
                }
                boxed ??= value;
                if (ReflectionFastCommon.IsQualifiedNameScalar(childTp.Scalar))
                {
                    if (WriteQualifiedNameTextPropOrSelfClose(childTp, boxed, nsDecl, !sameNs, childDefaultNs, ref sb, respectNullable, ref childScope, ref attrSynIdx))
                        sb.WriteBytes(closeTag);
                    return;
                }
                if (!sameNs) sb.WriteBytes(nsDecl);
                if (WriteTextPropOrSelfClose(childTp, boxed, ref sb, respectNullable))
                    sb.WriteBytes(closeTag);
                return;
            }
            if (!sameNs) sb.WriteBytes(nsDecl);
            if (childPlan.Elements.Length == 0)
            {
                sb.Write(" />"u8);
                return;
            }
            int tagEnd = sb.Length;
            sb.WriteByte((byte)'>');
            if (useCompiledBody && !childScope.HasSyntheticBindings)
                bodyWriter!(childPlan, in value, ref sb, childDefaultNs, depth, options, ignoreNull, ignoreDefault);
            else
                WriteBodyInterpreted(childPlan, boxed ?? value, ref sb, childDefaultNs, depth, options, indented: false, ignoreNull, ignoreDefault, ref childScope);
            if (childScope.DeclinedCollision || sb.Declined) { sb.Declined = true; return; }
            if (sb.Length > tagEnd + 1) sb.WriteBytes(closeTag);
            else { sb.Length = tagEnd; sb.Write(" />"u8); }
            return;
        }

        if (childPlan.TextProp is { } childTpNoAttr)
        {
            sb.WriteBytes(openPrefix);
            CompiledTypedTextWriter<TChild>? textWriter = (CompiledTypedTextWriter<TChild>?)childPlan.CompiledStructText;
            var childScope = new QNameWriteScope(childPlan.ActiveRootPrefixes, options.XmlEdition);
            int attrSynIdx = 0;
            if (textWriter is not null)
            {
                if (textWriter(childPlan, in value, nsDecl, !sameNs, childDefaultNs, ref sb, respectNullable, ref childScope, ref attrSynIdx))
                    sb.WriteBytes(closeTag);
                return;
            }
            object boxedText = value;
            if (ReflectionFastCommon.IsQualifiedNameScalar(childTpNoAttr.Scalar))
            {
                if (WriteQualifiedNameTextPropOrSelfClose(childTpNoAttr, boxedText, nsDecl, !sameNs, childDefaultNs, ref sb, respectNullable, ref childScope, ref attrSynIdx))
                    sb.WriteBytes(closeTag);
                return;
            }
            if (!sameNs) sb.WriteBytes(nsDecl);
            if (WriteTextPropOrSelfClose(childTpNoAttr, boxedText, ref sb, respectNullable))
                sb.WriteBytes(closeTag);
            return;
        }

        sb.WriteBytes(openTag);
        int fallbackBodyStart = sb.Length;
        var fallbackScope = new QNameWriteScope(childPlan.ActiveRootPrefixes, options.XmlEdition);
        WriteBodyInterpreted(childPlan, value, ref sb, childDefaultNs, depth, options, indented: false, ignoreNull, ignoreDefault, ref fallbackScope);
        if (sb.Length > fallbackBodyStart) sb.WriteBytes(closeTag);
        else { sb.Length = fallbackBodyStart - 1; sb.Write(" />"u8); }
    }

    private static void WriteNestedStructArrayElementHelper<TItem>(ref FastUtf8Buffer sb, TItem[]? array, FastWriteProp p,
        FastWritePlan childPlan, string parentNs, int depth, XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault)
        where TItem : struct
    {
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (array is null)
        {
            HandleNullCollectionWrite(ref sb, p, sameNs, options, ignoreNull, ignoreDefault);
            return;
        }
        if (array.Length == 0)
        {
            if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag);
            return;
        }
        WriteNestedStructItemsSpan(ref sb, array.AsSpan(), p, childPlan, parentNs, sameNs, depth, options, ignoreNull, ignoreDefault);
    }

    private static void WriteNestedStructListElementHelper<TItem>(ref FastUtf8Buffer sb, List<TItem>? list, FastWriteProp p,
        FastWritePlan childPlan, string parentNs, int depth, XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault)
        where TItem : struct
    {
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (list is null)
        {
            HandleNullCollectionWrite(ref sb, p, sameNs, options, ignoreNull, ignoreDefault);
            return;
        }
        if (p.IsDerivedList(list))
        {
            if (sb.Declined) return;
            var scope = new QNameWriteScope(
                childPlan.ActiveRootPrefixes,
                options.XmlEdition,
                xsiInScope: p.XsiPrebound,
                historyCount: (childPlan.ActiveRootPrefixes?.History.Length ?? 1) + Math.Max(0, depth));
            WriteCollectionProperty(p, list, ref sb, parentNs, depth, options, false, ignoreNull, ignoreDefault, ref scope);
            if (scope.DeclinedCollision) sb.Declined = true;
            return;
        }
        int count = list.Count;
        if (count == 0)
        {
            if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag);
            return;
        }
        EnsureCompiledStructWritersForChild<TItem>(childPlan);
        if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
        string containerDefaultNs = p.IsUnwrapped ? parentNs : (p.HasPrefix ? parentNs : p.NamespaceUri);
        bool itemSameNs = p.IsUnwrapped ? sameNs : (p.ItemHasPrefix || string.Equals(p.ItemNamespace, containerDefaultNs, StringComparison.Ordinal));
        byte[] itemOpen = itemSameNs ? p.ItemOpenTag : p.ItemOpenWithNsTag;
        byte[] itemEmpty = itemSameNs ? p.ItemEmptyTag : p.ItemEmptyWithNsTag;
        string itemDefaultNs = p.ItemHasPrefix ? containerDefaultNs : p.ItemNamespace;
        int itemDepth = p.IsUnwrapped ? depth + 1 : depth + 2;
        for (int i = 0; i < count; i++)
        {
            TItem item = list[i];
            WriteNestedStructElementCore(ref sb, in item, childPlan, itemOpen, p.ItemOpenPrefix, p.ItemNsDecl, p.ItemCloseTag, itemEmpty, itemSameNs, itemDefaultNs, itemDepth, options, ignoreNull, ignoreDefault, p.XsiPrebound, p.ItemNamespace);
        }
        if (!p.IsUnwrapped) sb.WriteBytes(p.CloseTag);
    }

    private static void WriteNestedStructImmutableArrayElementHelper<TItem>(ref FastUtf8Buffer sb, ImmutableArray<TItem> imm, FastWriteProp p,
        FastWritePlan childPlan, string parentNs, int depth, XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault)
        where TItem : struct
    {
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (imm.IsDefault)
        {
            if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
            _ = ((System.Collections.IEnumerable)imm).GetEnumerator();
            return;
        }
        if (imm.IsEmpty)
        {
            if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag);
            return;
        }
        WriteNestedStructItemsSpan(ref sb, imm.AsSpan(), p, childPlan, parentNs, sameNs, depth, options, ignoreNull, ignoreDefault);
    }

    private static void WriteNestedStructSequenceElementHelper<TItem>(ref FastUtf8Buffer sb, IEnumerable<TItem>? seq, FastWriteProp p,
        FastWritePlan childPlan, string parentNs, int depth, XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault)
        where TItem : struct
    {
        if (seq is TItem[] arr) { WriteNestedStructArrayElementHelper(ref sb, arr, p, childPlan, parentNs, depth, options, ignoreNull, ignoreDefault); return; }
        if (seq is List<TItem> list && list.GetType() == typeof(List<TItem>)) { WriteNestedStructListElementHelper(ref sb, list, p, childPlan, parentNs, depth, options, ignoreNull, ignoreDefault); return; }
        if (seq is ImmutableArray<TItem> imm) { WriteNestedStructImmutableArrayElementHelper(ref sb, imm, p, childPlan, parentNs, depth, options, ignoreNull, ignoreDefault); return; }
        if (seq is FrozenSet<TItem> fs && ReflectionFastCommon.IsGenuineBclFrozenSet(fs.GetType())) { WriteNestedStructImmutableArrayElementHelper(ref sb, fs.Items, p, childPlan, parentNs, depth, options, ignoreNull, ignoreDefault); return; }
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (seq is null)
        {
            HandleNullCollectionWrite(ref sb, p, sameNs, options, ignoreNull, ignoreDefault);
            return;
        }
        if (seq is HashSet<TItem> hs && hs.GetType() == typeof(HashSet<TItem>))
        {
            if (hs.Count == 0)
            {
                if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag);
                return;
            }
            EnsureCompiledStructWritersForChild<TItem>(childPlan);
            if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
            string containerDefaultNs = p.IsUnwrapped ? parentNs : (p.HasPrefix ? parentNs : p.NamespaceUri);
            bool itemSameNs = p.IsUnwrapped ? sameNs : (p.ItemHasPrefix || string.Equals(p.ItemNamespace, containerDefaultNs, StringComparison.Ordinal));
            byte[] itemOpen = itemSameNs ? p.ItemOpenTag : p.ItemOpenWithNsTag;
            byte[] itemEmpty = itemSameNs ? p.ItemEmptyTag : p.ItemEmptyWithNsTag;
            string itemDefaultNs = p.ItemHasPrefix ? containerDefaultNs : p.ItemNamespace;
            int itemDepth = p.IsUnwrapped ? depth + 1 : depth + 2;
            foreach (TItem item in hs)
                WriteNestedStructElementCore(ref sb, in item, childPlan, itemOpen, p.ItemOpenPrefix, p.ItemNsDecl, p.ItemCloseTag, itemEmpty, itemSameNs, itemDefaultNs, itemDepth, options, ignoreNull, ignoreDefault, p.XsiPrebound, p.ItemNamespace);
            if (!p.IsUnwrapped) sb.WriteBytes(p.CloseTag);
            return;
        }
        var nestedSeqScope = new QNameWriteScope(childPlan.ActiveRootPrefixes, options.XmlEdition);
        WriteCollectionProperty(p, seq, ref sb, parentNs, depth, options, false, ignoreNull, ignoreDefault, ref nestedSeqScope);
    }

    private static void WriteNestedStructItemsSpan<TItem>(ref FastUtf8Buffer sb, ReadOnlySpan<TItem> span, FastWriteProp p,
        FastWritePlan childPlan, string parentNs, bool sameNs, int depth, XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault)
        where TItem : struct
    {
        EnsureCompiledStructWritersForChild<TItem>(childPlan);
        if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
        string containerDefaultNs = p.IsUnwrapped ? parentNs : (p.HasPrefix ? parentNs : p.NamespaceUri);
        bool itemSameNs = p.IsUnwrapped ? sameNs : (p.ItemHasPrefix || string.Equals(p.ItemNamespace, containerDefaultNs, StringComparison.Ordinal));
        byte[] itemOpen = itemSameNs ? p.ItemOpenTag : p.ItemOpenWithNsTag;
        byte[] itemEmpty = itemSameNs ? p.ItemEmptyTag : p.ItemEmptyWithNsTag;
        string itemDefaultNs = p.ItemHasPrefix ? containerDefaultNs : p.ItemNamespace;
        int itemDepth = p.IsUnwrapped ? depth + 1 : depth + 2;
        for (int i = 0; i < span.Length; i++)
            WriteNestedStructElementCore(ref sb, in span[i], childPlan, itemOpen, p.ItemOpenPrefix, p.ItemNsDecl, p.ItemCloseTag, itemEmpty, itemSameNs, itemDefaultNs, itemDepth, options, ignoreNull, ignoreDefault, p.XsiPrebound, p.ItemNamespace);
        if (!p.IsUnwrapped) sb.WriteBytes(p.CloseTag);
    }

    private static void WriteNestedNullableStructArrayElementHelper<TItem>(ref FastUtf8Buffer sb, TItem?[]? array, FastWriteProp p,
        FastWritePlan childPlan, string parentNs, int depth, XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault)
        where TItem : struct
    {
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (array is null)
        {
            HandleNullCollectionWrite(ref sb, p, sameNs, options, ignoreNull, ignoreDefault);
            return;
        }
        if (array.Length == 0)
        {
            if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag);
            return;
        }
        WriteNestedNullableStructItemsSpan(ref sb, array.AsSpan(), p, childPlan, parentNs, sameNs, depth, options, ignoreNull, ignoreDefault);
    }

    private static void WriteNestedNullableStructListElementHelper<TItem>(ref FastUtf8Buffer sb, List<TItem?>? list, FastWriteProp p,
        FastWritePlan childPlan, string parentNs, int depth, XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault)
        where TItem : struct
    {
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (list is null)
        {
            HandleNullCollectionWrite(ref sb, p, sameNs, options, ignoreNull, ignoreDefault);
            return;
        }
        if (p.IsDerivedList(list))
        {
            if (sb.Declined) return;
            var scope = new QNameWriteScope(
                childPlan.ActiveRootPrefixes,
                options.XmlEdition,
                xsiInScope: p.XsiPrebound,
                historyCount: (childPlan.ActiveRootPrefixes?.History.Length ?? 1) + Math.Max(0, depth));
            WriteCollectionProperty(p, list, ref sb, parentNs, depth, options, false, ignoreNull, ignoreDefault, ref scope);
            if (scope.DeclinedCollision) sb.Declined = true;
            return;
        }
        int count = list.Count;
        if (count == 0)
        {
            if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag);
            return;
        }
        EnsureCompiledStructWritersForChild<TItem>(childPlan);
        if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
        string containerDefaultNs = p.IsUnwrapped ? parentNs : (p.HasPrefix ? parentNs : p.NamespaceUri);
        bool itemSameNs = p.IsUnwrapped ? sameNs : (p.ItemHasPrefix || string.Equals(p.ItemNamespace, containerDefaultNs, StringComparison.Ordinal));
        byte[] itemOpen = itemSameNs ? p.ItemOpenTag : p.ItemOpenWithNsTag;
        byte[] itemEmpty = itemSameNs ? p.ItemEmptyTag : p.ItemEmptyWithNsTag;
        byte[] itemNil = itemSameNs ? p.ItemNilTag : p.ItemNilWithNsTag;
        string itemDefaultNs = p.ItemHasPrefix ? containerDefaultNs : p.ItemNamespace;
        int itemDepth = p.IsUnwrapped ? depth + 1 : depth + 2;
        for (int i = 0; i < count; i++)
        {
            TItem? item = list[i];
            if (!item.HasValue)
            {
                sb.WriteBytes(itemNil);
            }
            else
            {
                TItem inner = item.GetValueOrDefault();
                WriteNestedStructElementCore(ref sb, in inner, childPlan, itemOpen, p.ItemOpenPrefix, p.ItemNsDecl, p.ItemCloseTag, itemEmpty, itemSameNs, itemDefaultNs, itemDepth, options, ignoreNull, ignoreDefault, p.XsiPrebound, p.ItemNamespace);
            }
        }
        if (!p.IsUnwrapped) sb.WriteBytes(p.CloseTag);
    }

    private static void WriteNestedNullableStructImmutableArrayElementHelper<TItem>(ref FastUtf8Buffer sb, ImmutableArray<TItem?> imm, FastWriteProp p,
        FastWritePlan childPlan, string parentNs, int depth, XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault)
        where TItem : struct
    {
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (imm.IsDefault)
        {
            if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
            _ = ((System.Collections.IEnumerable)imm).GetEnumerator();
            return;
        }
        if (imm.IsEmpty)
        {
            if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag);
            return;
        }
        WriteNestedNullableStructItemsSpan(ref sb, imm.AsSpan(), p, childPlan, parentNs, sameNs, depth, options, ignoreNull, ignoreDefault);
    }

    private static void WriteNestedNullableStructSequenceElementHelper<TItem>(ref FastUtf8Buffer sb, IEnumerable<TItem?>? seq, FastWriteProp p,
        FastWritePlan childPlan, string parentNs, int depth, XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault)
        where TItem : struct
    {
        if (seq is TItem?[] arr) { WriteNestedNullableStructArrayElementHelper(ref sb, arr, p, childPlan, parentNs, depth, options, ignoreNull, ignoreDefault); return; }
        if (seq is List<TItem?> list && list.GetType() == typeof(List<TItem?>)) { WriteNestedNullableStructListElementHelper(ref sb, list, p, childPlan, parentNs, depth, options, ignoreNull, ignoreDefault); return; }
        if (seq is ImmutableArray<TItem?> imm) { WriteNestedNullableStructImmutableArrayElementHelper(ref sb, imm, p, childPlan, parentNs, depth, options, ignoreNull, ignoreDefault); return; }
        if (seq is FrozenSet<TItem?> fs && ReflectionFastCommon.IsGenuineBclFrozenSet(fs.GetType())) { WriteNestedNullableStructImmutableArrayElementHelper(ref sb, fs.Items, p, childPlan, parentNs, depth, options, ignoreNull, ignoreDefault); return; }
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (seq is null)
        {
            HandleNullCollectionWrite(ref sb, p, sameNs, options, ignoreNull, ignoreDefault);
            return;
        }
        if (seq is HashSet<TItem?> hs && hs.GetType() == typeof(HashSet<TItem?>))
        {
            if (hs.Count == 0)
            {
                if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag);
                return;
            }
            EnsureCompiledStructWritersForChild<TItem>(childPlan);
            if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
            string containerDefaultNs = p.IsUnwrapped ? parentNs : (p.HasPrefix ? parentNs : p.NamespaceUri);
            bool itemSameNs = p.IsUnwrapped ? sameNs : (p.ItemHasPrefix || string.Equals(p.ItemNamespace, containerDefaultNs, StringComparison.Ordinal));
            byte[] itemOpen = itemSameNs ? p.ItemOpenTag : p.ItemOpenWithNsTag;
            byte[] itemEmpty = itemSameNs ? p.ItemEmptyTag : p.ItemEmptyWithNsTag;
            byte[] itemNil = itemSameNs ? p.ItemNilTag : p.ItemNilWithNsTag;
            string itemDefaultNs = p.ItemHasPrefix ? containerDefaultNs : p.ItemNamespace;
            int itemDepth = p.IsUnwrapped ? depth + 1 : depth + 2;
            foreach (TItem? item in hs)
            {
                if (!item.HasValue) sb.WriteBytes(itemNil);
                else
                {
                    TItem inner = item.GetValueOrDefault();
                    WriteNestedStructElementCore(ref sb, in inner, childPlan, itemOpen, p.ItemOpenPrefix, p.ItemNsDecl, p.ItemCloseTag, itemEmpty, itemSameNs, itemDefaultNs, itemDepth, options, ignoreNull, ignoreDefault, p.XsiPrebound, p.ItemNamespace);
                }
            }
            if (!p.IsUnwrapped) sb.WriteBytes(p.CloseTag);
            return;
        }
        var nestedSeqScope = new QNameWriteScope(childPlan.ActiveRootPrefixes, options.XmlEdition);
        WriteCollectionProperty(p, seq, ref sb, parentNs, depth, options, false, ignoreNull, ignoreDefault, ref nestedSeqScope);
    }

    private static void WriteNestedNullableStructItemsSpan<TItem>(ref FastUtf8Buffer sb, ReadOnlySpan<TItem?> span, FastWriteProp p,
        FastWritePlan childPlan, string parentNs, bool sameNs, int depth, XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault)
        where TItem : struct
    {
        EnsureCompiledStructWritersForChild<TItem>(childPlan);
        if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
        string containerDefaultNs = p.IsUnwrapped ? parentNs : (p.HasPrefix ? parentNs : p.NamespaceUri);
        bool itemSameNs = p.IsUnwrapped ? sameNs : (p.ItemHasPrefix || string.Equals(p.ItemNamespace, containerDefaultNs, StringComparison.Ordinal));
        byte[] itemOpen = itemSameNs ? p.ItemOpenTag : p.ItemOpenWithNsTag;
        byte[] itemEmpty = itemSameNs ? p.ItemEmptyTag : p.ItemEmptyWithNsTag;
        byte[] itemNil = itemSameNs ? p.ItemNilTag : p.ItemNilWithNsTag;
        string itemDefaultNs = p.ItemHasPrefix ? containerDefaultNs : p.ItemNamespace;
        int itemDepth = p.IsUnwrapped ? depth + 1 : depth + 2;
        for (int i = 0; i < span.Length; i++)
        {
            TItem? item = span[i];
            if (!item.HasValue)
            {
                sb.WriteBytes(itemNil);
            }
            else
            {
                TItem inner = item.GetValueOrDefault();
                WriteNestedStructElementCore(ref sb, in inner, childPlan, itemOpen, p.ItemOpenPrefix, p.ItemNsDecl, p.ItemCloseTag, itemEmpty, itemSameNs, itemDefaultNs, itemDepth, options, ignoreNull, ignoreDefault, p.XsiPrebound, p.ItemNamespace);
            }
        }
        if (!p.IsUnwrapped) sb.WriteBytes(p.CloseTag);
    }

    private static void HandleNullCollectionWrite(
        ref FastUtf8Buffer sb, FastWriteProp p, bool sameNs, XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault)
    {
        switch (p.EvaluateNullAction(options, ignoreNull, ignoreDefault))
        {
            case NullWriteAction.Omit:
                return;
            case NullWriteAction.ThrowNullable:
                ThrowHelper.ThrowXmlProcessingException($"Member '{p.Name}' does not allow a null getter result.");
                return;
            case NullWriteAction.ThrowValueNull:
                ThrowHelper.ThrowNullCannotRepresentInvalidOp(p.MemberType);
                return;
            default:
                sb.WriteBytes(sameNs ? p.NilTag : p.NilWithNsTag);
                return;
        }
    }
}
