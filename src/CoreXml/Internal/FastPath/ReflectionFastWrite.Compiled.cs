using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace CoreXml.Internal;

internal static partial class ReflectionFastWrite
{
    // -------------------------------------------------------------------------
    // JIT-Only DynamicMethod Compiled Body Writer (RuntimeFeature.IsDynamicCodeSupported)
    // -------------------------------------------------------------------------

    private static readonly MethodInfo s_getTypeMethod = typeof(object).GetMethod(nameof(object.GetType))!;
    private static readonly MethodInfo s_getTypeFromHandle = typeof(Type).GetMethod(nameof(Type.GetTypeFromHandle))!;
    private static readonly MethodInfo s_throwPoly = typeof(ReflectionFastWrite).GetMethod(nameof(ThrowPolymorphism), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeBytes = typeof(FastUtf8Buffer).GetMethod(nameof(FastUtf8Buffer.WriteBytes), BindingFlags.NonPublic | BindingFlags.Instance)!;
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
    private static readonly MethodInfo s_writeEnumElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteEnumElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeNullableScalarElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteNullableScalarElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeStringArrayElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteStringArrayElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeStringListElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteStringListElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeByteArrayArrayElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteByteArrayArrayElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeByteArrayListElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteByteArrayListElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeScalarArrayElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteScalarArrayElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeScalarListElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteScalarListElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeNullableScalarArrayElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteNullableScalarArrayElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeNullableScalarListElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteNullableScalarListElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeNestedElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteNestedElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeNestedListElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteNestedListElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeNestedArrayElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteNestedArrayElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly FieldInfo s_literalsField = typeof(FastWritePlan).GetField(nameof(FastWritePlan.Literals), BindingFlags.NonPublic | BindingFlags.Instance)!;
    private static readonly FieldInfo s_elementsField = typeof(FastWritePlan).GetField(nameof(FastWritePlan.Elements), BindingFlags.NonPublic | BindingFlags.Instance)!;
    private static readonly FieldInfo s_childPlansField = typeof(FastWritePlan).GetField(nameof(FastWritePlan.ChildPlans), BindingFlags.NonPublic | BindingFlags.Instance)!;

    [UnconditionalSuppressMessage("Trimming", "IL2060", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported; only closed internal write helpers are instantiated on JIT.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported; interpreted fallback handles AOT.")]
    private static CompiledBodyWriter? TryEnsureCompiledWriter(FastWritePlan plan)
    {
        if (!RuntimeFeature.IsDynamicCodeSupported) return null;
        if (Interlocked.CompareExchange(ref plan.CompilationState, 1, 0) != 0)
            return plan.CompiledBody;

        // Only compile when all elements are auto-properties of fast-supported shapes (including mixed namespaces, nullable value types, and eligible enums).
        if (plan.Elements.Length == 0 || plan.HasTextProp) return null;
        for (int i = 0; i < plan.Elements.Length; i++)
        {
            FastWriteProp p = plan.Elements[i];
            if (p.AutoProp?.GetMethod is null) return null;
            if (p.Kind == FastPropKind.ScalarElement)
            {
                if (p.Scalar == FastScalarKind.None) return null;
                if (!p.IsNullableValueType && p.Scalar != FastScalarKind.Enum && GetCompiledScalarHelper(p.Scalar) is null) return null;
            }
            else if (p.Kind is FastPropKind.ScalarArray or FastPropKind.ScalarList)
            {
                if (p.Scalar == FastScalarKind.None) return null;
            }
            else if (p.Kind == FastPropKind.NestedElement)
            {
                if (p.ChildPlan is null) return null;
            }
            else if (p.Kind is FastPropKind.NestedList or FastPropKind.NestedArray)
            {
                if (p.ChildPlan is null) return null;
            }
            else
            {
                return null;
            }
        }

        // Pre-compile child plans so nested calls dispatch directly without re-checking.
        for (int i = 0; i < plan.ChildPlans.Length; i++)
        {
            if (plan.ChildPlans[i] is { } cp && Volatile.Read(ref cp.CompilationState) == 0)
                TryEnsureCompiledWriter(cp);
        }

        var dm = new DynamicMethod(
            "StxFastWrite_" + plan.Type.Name,
            typeof(void),
            [typeof(FastWritePlan), typeof(object), typeof(FastUtf8Buffer).MakeByRefType(), typeof(string), typeof(bool), typeof(bool)],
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
        il.Emit(OpCodes.Castclass, plan.Type);
        il.Emit(OpCodes.Stloc, typedLocal);

        // byte[][] lits = plan.Literals;
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, s_literalsField);
        il.Emit(OpCodes.Stloc, literalsLocal);

        for (int i = 0; i < plan.Elements.Length; i++)
        {
            FastWriteProp p = plan.Elements[i];
            MethodInfo getter = p.AutoProp!.GetMethod!;
            int litBase = p.LiteralBase;

            if (p.Kind == FastPropKind.ScalarElement)
            {
                if (p.IsNullableValueType)
                {
                    MethodInfo helper = s_writeNullableScalarElem.MakeGenericMethod(p.ActualType);
                    il.Emit(OpCodes.Ldarg_2); // ref sb
                    il.Emit(OpCodes.Ldloc, typedLocal);
                    il.Emit(OpCodes.Callvirt, getter);
                    EmitLoadLiteral(il, literalsLocal, litBase);     // OpenTag / OpenWithNsTag
                    EmitLoadLiteral(il, literalsLocal, litBase + 1); // CloseTag
                    EmitLoadLiteral(il, literalsLocal, litBase + 3); // NilTag / NilWithNsTag
                    il.Emit(OpCodes.Ldarg, 4); // ignoreNull
                    il.Emit(OpCodes.Call, helper);
                }
                else
                {
                    MethodInfo helper = p.Scalar == FastScalarKind.Enum
                        ? s_writeEnumElem.MakeGenericMethod(p.ActualType)
                        : GetCompiledScalarHelper(p.Scalar)!;
                    il.Emit(OpCodes.Ldarg_2); // ref sb
                    il.Emit(OpCodes.Ldloc, typedLocal);
                    il.Emit(OpCodes.Callvirt, getter);
                    EmitLoadLiteral(il, literalsLocal, litBase);     // OpenTag / OpenWithNsTag
                    EmitLoadLiteral(il, literalsLocal, litBase + 1); // CloseTag
                    if (p.Scalar is FastScalarKind.String or FastScalarKind.ByteArray)
                    {
                        EmitLoadLiteral(il, literalsLocal, litBase + 2); // EmptyTag / EmptyWithNsTag
                        EmitLoadLiteral(il, literalsLocal, litBase + 3); // NilTag / NilWithNsTag
                        il.Emit(OpCodes.Ldarg, 4); // ignoreNull
                    }
                    else
                    {
                        il.Emit(OpCodes.Ldarg, 5); // ignoreDefault
                    }
                    il.Emit(OpCodes.Call, helper);
                }
            }
            else if (p.Kind is FastPropKind.ScalarArray or FastPropKind.ScalarList)
            {
                MethodInfo helper;
                if (p.Scalar == FastScalarKind.String)
                {
                    helper = p.Kind == FastPropKind.ScalarArray ? s_writeStringArrayElem : s_writeStringListElem;
                }
                else if (p.Scalar == FastScalarKind.ByteArray)
                {
                    helper = p.Kind == FastPropKind.ScalarArray ? s_writeByteArrayArrayElem : s_writeByteArrayListElem;
                }
                else
                {
                    Type elemType = p.Kind == FastPropKind.ScalarArray
                        ? p.MemberType.GetElementType()!
                        : p.MemberType.GetGenericArguments()[0];
                    if (p.IsNullableValueType)
                    {
                        Type underlying = Nullable.GetUnderlyingType(elemType)!;
                        helper = (p.Kind == FastPropKind.ScalarArray ? s_writeNullableScalarArrayElem : s_writeNullableScalarListElem)
                            .MakeGenericMethod(underlying);
                    }
                    else
                    {
                        helper = (p.Kind == FastPropKind.ScalarArray ? s_writeScalarArrayElem : s_writeScalarListElem)
                            .MakeGenericMethod(elemType);
                    }
                }
                il.Emit(OpCodes.Ldarg_2); // ref sb
                il.Emit(OpCodes.Ldloc, typedLocal);
                il.Emit(OpCodes.Callvirt, getter);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, s_elementsField);
                il.Emit(OpCodes.Ldc_I4, i);
                il.Emit(OpCodes.Ldelem_Ref);
                il.Emit(OpCodes.Ldarg_3); // parentNs
                il.Emit(OpCodes.Ldarg, 4); // ignoreNull
                il.Emit(OpCodes.Call, helper);
            }
            else if (p.Kind == FastPropKind.NestedElement)
            {
                il.Emit(OpCodes.Ldarg_2); // ref sb
                il.Emit(OpCodes.Ldloc, typedLocal);
                il.Emit(OpCodes.Callvirt, getter);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, s_elementsField);
                il.Emit(OpCodes.Ldc_I4, i);
                il.Emit(OpCodes.Ldelem_Ref);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, s_childPlansField);
                il.Emit(OpCodes.Ldc_I4, i);
                il.Emit(OpCodes.Ldelem_Ref);
                il.Emit(OpCodes.Ldarg_3); // parentNs
                il.Emit(OpCodes.Ldarg, 4); // ignoreNull
                il.Emit(OpCodes.Ldarg, 5); // ignoreDefault
                il.Emit(OpCodes.Call, s_writeNestedElem);
            }
            else if (p.Kind is FastPropKind.NestedList or FastPropKind.NestedArray)
            {
                MethodInfo genericHelper = (p.Kind == FastPropKind.NestedList ? s_writeNestedListElem : s_writeNestedArrayElem)
                    .MakeGenericMethod(p.ChildPlan!.Type);
                il.Emit(OpCodes.Ldarg_2); // ref sb
                il.Emit(OpCodes.Ldloc, typedLocal);
                il.Emit(OpCodes.Callvirt, getter);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, s_elementsField);
                il.Emit(OpCodes.Ldc_I4, i);
                il.Emit(OpCodes.Ldelem_Ref);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, s_childPlansField);
                il.Emit(OpCodes.Ldc_I4, i);
                il.Emit(OpCodes.Ldelem_Ref);
                il.Emit(OpCodes.Ldarg_3); // parentNs
                il.Emit(OpCodes.Ldarg, 4); // ignoreNull
                il.Emit(OpCodes.Ldarg, 5); // ignoreDefault
                il.Emit(OpCodes.Call, genericHelper);
            }
        }

        il.Emit(OpCodes.Ret);
        var compiled = dm.CreateDelegate<CompiledBodyWriter>();
        plan.CompiledBody = compiled;
        return compiled;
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
    private static void WriteEnumElementHelper<T>(ref FastUtf8Buffer sb, T value, byte[] openTag, byte[] closeTag, bool ignoreDefault)
        where T : struct
    {
        if (ignoreDefault && EqualityComparer<T>.Default.Equals(value, default)) return;
        sb.WriteBytes(openTag);
        Scalar.WriteFastEnumUtf8(ref sb, value);
        sb.WriteBytes(closeTag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteNullableScalarElementHelper<T>(ref FastUtf8Buffer sb, T? value, byte[] openTag, byte[] closeTag, byte[] nilTag, bool ignoreNull)
        where T : struct
    {
        if (!value.HasValue)
        {
            if (!ignoreNull) sb.WriteBytes(nilTag);
            return;
        }
        sb.WriteBytes(openTag);
        WriteScalarValue(ref sb, value.Value);
        sb.WriteBytes(closeTag);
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
            WriteCollectionProperty(p, list, ref sb, parentNs, 0, null, false, ignoreNull, false);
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
            WriteCollectionProperty(p, list, ref sb, parentNs, 0, null, false, ignoreNull, false);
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
            WriteCollectionProperty(p, list, ref sb, parentNs, 0, null, false, ignoreNull, false);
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

    private static void WriteScalarItemsSpan<T>(ref FastUtf8Buffer sb, ReadOnlySpan<T> span, FastWriteProp p, string parentNs, bool sameNs)
        where T : struct
    {
        if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
        string containerDefaultNs = p.IsUnwrapped ? parentNs : (p.HasPrefix ? parentNs : p.NamespaceUri);
        bool itemSameNs = p.IsUnwrapped ? sameNs : (p.ItemHasPrefix || string.Equals(p.ItemNamespace, containerDefaultNs, StringComparison.Ordinal));
        byte[] itemOpen = itemSameNs ? p.ItemOpenTag : p.ItemOpenWithNsTag;
        byte[] itemClose = p.ItemCloseTag;
        for (int i = 0; i < span.Length; i++)
        {
            sb.WriteBytes(itemOpen);
            WriteScalarValue(ref sb, span[i]);
            sb.WriteBytes(itemClose);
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
            WriteCollectionProperty(p, list, ref sb, parentNs, 0, null, false, ignoreNull, false);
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
        byte[] itemNil = itemSameNs ? p.ItemNilTag : p.ItemNilWithNsTag;
        byte[] itemClose = p.ItemCloseTag;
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
                WriteScalarValue(ref sb, item.Value);
                sb.WriteBytes(itemClose);
            }
        }
        if (!p.IsUnwrapped) sb.WriteBytes(p.CloseTag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteScalarValue<T>(ref FastUtf8Buffer sb, T value)
        where T : struct
    {
        if (typeof(T) == typeof(bool)) sb.Write(Unsafe.As<T, bool>(ref value) ? "true"u8 : "false"u8);
        else if (typeof(T) == typeof(byte)) sb.WriteFormat(Unsafe.As<T, byte>(ref value));
        else if (typeof(T) == typeof(sbyte)) sb.WriteFormat(Unsafe.As<T, sbyte>(ref value));
        else if (typeof(T) == typeof(short)) sb.WriteFormat(Unsafe.As<T, short>(ref value));
        else if (typeof(T) == typeof(ushort)) sb.WriteFormat(Unsafe.As<T, ushort>(ref value));
        else if (typeof(T) == typeof(int)) sb.WriteFormat(Unsafe.As<T, int>(ref value));
        else if (typeof(T) == typeof(uint)) sb.WriteFormat(Unsafe.As<T, uint>(ref value));
        else if (typeof(T) == typeof(long)) sb.WriteFormat(Unsafe.As<T, long>(ref value));
        else if (typeof(T) == typeof(ulong)) sb.WriteFormat(Unsafe.As<T, ulong>(ref value));
        else if (typeof(T) == typeof(float)) sb.WriteFormat(Unsafe.As<T, float>(ref value));
        else if (typeof(T) == typeof(double)) sb.WriteFormat(Unsafe.As<T, double>(ref value));
        else if (typeof(T) == typeof(decimal)) sb.WriteFormat(Unsafe.As<T, decimal>(ref value));
        else if (typeof(T) == typeof(Guid)) sb.WriteFormat(Unsafe.As<T, Guid>(ref value));
        else if (typeof(T) == typeof(DateTime)) sb.WriteFormat(Unsafe.As<T, DateTime>(ref value));
        else if (typeof(T) == typeof(DateTimeOffset)) sb.WriteFormat(Unsafe.As<T, DateTimeOffset>(ref value));
        else if (typeof(T) == typeof(TimeSpan)) sb.WriteFormat(Unsafe.As<T, TimeSpan>(ref value));
        else if (typeof(T).IsEnum) Scalar.WriteFastEnumUtf8(ref sb, value);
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
        FastWritePlan childPlan, string parentNs, bool ignoreNull, bool ignoreDefault)
    {
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (value is null)
        {
            if (!ignoreNull) sb.WriteBytes(sameNs ? p.NilTag : p.NilWithNsTag);
            return;
        }
        string childDefaultNs = p.HasPrefix ? parentNs : p.NamespaceUri;
        CompiledBodyWriter? childCompiled = childPlan.CompiledBody;
        bool useCompiled = childCompiled is not null && string.Equals(childDefaultNs, childPlan.BodyDefaultNamespace, StringComparison.Ordinal);
        if (childPlan.HasAttributes)
        {
            if (value.GetType() != childPlan.Type) ThrowPolymorphism();
            sb.WriteBytes(p.OpenPrefix);
            WriteAttributes(childPlan, value, ref sb, ignoreDefault);
            if (!sameNs) sb.WriteBytes(p.NsDecl);
            if (childPlan.Elements.Length == 0)
            {
                sb.Write(" />"u8);
                return;
            }
            int tagEnd = sb.Length;
            sb.WriteByte((byte)'>');
            if (useCompiled)
                childCompiled!(childPlan, value, ref sb, childDefaultNs, ignoreNull, ignoreDefault);
            else
                WriteBodyInterpreted(childPlan, value, ref sb, childDefaultNs, 0, options: null, indented: false, ignoreNull, ignoreDefault);
            if (sb.Length > tagEnd + 1) sb.WriteBytes(p.CloseTag);
            else { sb.Length = tagEnd; sb.Write(" />"u8); }
            return;
        }
        sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
        int bodyStart = sb.Length;
        if (useCompiled)
        {
            childCompiled!(childPlan, value, ref sb, childDefaultNs, ignoreNull, ignoreDefault);
        }
        else
        {
            WriteBodyInterpreted(childPlan, value, ref sb, childDefaultNs, 0, options: null, indented: false, ignoreNull, ignoreDefault);
        }
        if (sb.Length > bodyStart) sb.WriteBytes(p.CloseTag);
        else { sb.Length = bodyStart - 1; sb.Write(" />"u8); }
    }

    private static void WriteNestedListElementHelper<TItem>(ref FastUtf8Buffer sb, List<TItem>? list, FastWriteProp p,
        FastWritePlan childPlan, string parentNs, bool ignoreNull, bool ignoreDefault) where TItem : class
    {
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (list is null)
        {
            if (!p.IsUnwrapped && !ignoreNull) sb.WriteBytes(sameNs ? p.NilTag : p.NilWithNsTag);
            return;
        }
        if (p.IsDerivedList(list))
        {
            WriteCollectionProperty(p, list, ref sb, parentNs, 0, null, false, ignoreNull, ignoreDefault);
            return;
        }
        ReadOnlySpan<TItem> span = CollectionsMarshal.AsSpan(list);
        if (span.Length == 0)
        {
            if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag);
            return;
        }
        WriteNestedItemsSpan(ref sb, span, p, childPlan, parentNs, sameNs, ignoreNull, ignoreDefault);
    }

    private static void WriteNestedArrayElementHelper<TItem>(ref FastUtf8Buffer sb, TItem?[]? array, FastWriteProp p,
        FastWritePlan childPlan, string parentNs, bool ignoreNull, bool ignoreDefault) where TItem : class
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
        WriteNestedItemsSpan(ref sb, array.AsSpan(), p, childPlan, parentNs, sameNs, ignoreNull, ignoreDefault);
    }

    private static void WriteNestedItemsSpan<TItem>(ref FastUtf8Buffer sb, ReadOnlySpan<TItem?> span, FastWriteProp p,
        FastWritePlan childPlan, string parentNs, bool sameNs, bool ignoreNull, bool ignoreDefault) where TItem : class
    {
        if (!p.IsUnwrapped) sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
        string containerDefaultNs = p.IsUnwrapped ? parentNs : (p.HasPrefix ? parentNs : p.NamespaceUri);
        bool itemSameNs = p.IsUnwrapped ? sameNs : (p.ItemHasPrefix || string.Equals(p.ItemNamespace, containerDefaultNs, StringComparison.Ordinal));
        byte[] itemOpen = itemSameNs ? p.ItemOpenTag : p.ItemOpenWithNsTag;
        byte[] itemOpenPrefix = p.ItemOpenPrefix;
        byte[] itemClose = p.ItemCloseTag;
        byte[] itemNil = itemSameNs ? p.ItemNilTag : p.ItemNilWithNsTag;
        string itemDefaultNs = p.ItemHasPrefix ? containerDefaultNs : p.ItemNamespace;
        CompiledBodyWriter? childCompiled = childPlan.CompiledBody;
        bool useCompiled = childCompiled is not null && string.Equals(itemDefaultNs, childPlan.BodyDefaultNamespace, StringComparison.Ordinal);

        if (childPlan.HasAttributes)
        {
            bool hasElements = childPlan.Elements.Length > 0;
            for (int i = 0; i < span.Length; i++)
            {
                TItem? item = span[i];
                if (item is null) { sb.WriteBytes(itemNil); continue; }
                if (item.GetType() != childPlan.Type) ThrowPolymorphism();
                sb.WriteBytes(itemOpenPrefix);
                WriteAttributes(childPlan, item, ref sb, ignoreDefault);
                if (!itemSameNs) sb.WriteBytes(p.ItemNsDecl);
                if (!hasElements)
                {
                    sb.Write(" />"u8);
                    continue;
                }
                int tagEnd = sb.Length;
                sb.WriteByte((byte)'>');
                if (useCompiled) childCompiled!(childPlan, item, ref sb, itemDefaultNs, ignoreNull, ignoreDefault);
                else WriteBodyInterpreted(childPlan, item, ref sb, itemDefaultNs, 0, options: null, indented: false, ignoreNull, ignoreDefault);
                if (sb.Length > tagEnd + 1) sb.WriteBytes(itemClose);
                else { sb.Length = tagEnd; sb.Write(" />"u8); }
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
                childCompiled!(childPlan, item, ref sb, itemDefaultNs, ignoreNull, ignoreDefault);
                if (sb.Length > bodyStart) sb.WriteBytes(itemClose);
                else { sb.Length = bodyStart - 1; sb.Write(" />"u8); }
            }
        }
        else
        {
            for (int i = 0; i < span.Length; i++)
            {
                TItem? item = span[i];
                if (item is null) { sb.WriteBytes(itemNil); continue; }
                sb.WriteBytes(itemOpen);
                int bodyStart = sb.Length;
                WriteBodyInterpreted(childPlan, item, ref sb, itemDefaultNs, 0, options: null, indented: false, ignoreNull, ignoreDefault);
                if (sb.Length > bodyStart) sb.WriteBytes(itemClose);
                else { sb.Length = bodyStart - 1; sb.Write(" />"u8); }
            }
        }
        if (!p.IsUnwrapped) sb.WriteBytes(p.CloseTag);
    }
}
