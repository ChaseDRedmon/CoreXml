using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;

namespace CoreXml.Internal;

internal static partial class ReflectionFastRead
{
    // -------------------------------------------------------------------------
    // JIT-Only DynamicMethod Compiled Object Reader
    // -------------------------------------------------------------------------

    private static readonly MethodInfo s_nextTag = typeof(FastXmlReader).GetMethod(nameof(FastXmlReader.NextTag))!;
    private static readonly MethodInfo s_getIsSelfClosing = typeof(FastXmlReader).GetProperty(nameof(FastXmlReader.IsSelfClosing))!.GetMethod!;
    private static readonly MethodInfo s_getStructuralError = typeof(FastXmlReader).GetProperty(nameof(FastXmlReader.StructuralError))!.GetMethod!;
    private static readonly MethodInfo s_tryResolveElementTag = typeof(FastXmlReader).GetMethod(nameof(FastXmlReader.TryResolveElementTag), BindingFlags.NonPublic | BindingFlags.Instance)!;
    private static readonly MethodInfo s_trySkipElement = typeof(FastXmlReader).GetMethod(nameof(FastXmlReader.TrySkipElement))!;
    private static readonly MethodInfo s_spanSeqEqual = typeof(ReflectionFastRead).GetMethod(nameof(SpanEqualsBytes), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_spanIsEmpty = typeof(ReadOnlySpan<byte>).GetProperty(nameof(ReadOnlySpan<byte>.IsEmpty))!.GetMethod!;
    private static readonly MethodInfo s_nsEquals = typeof(ReflectionFastRead).GetMethod(nameof(NamespaceEquals), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readAttrsHelper = typeof(ReflectionFastRead).GetMethod(nameof(ReadAttributesHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readTextPropHelper = typeof(ReflectionFastRead).GetMethod(nameof(ReadTextPropFromPlanHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readStringElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadStringElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readBoolElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadBoolElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readByteElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadByteElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readSByteElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadSByteElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readInt16Elem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadInt16Elem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readUInt16Elem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadUInt16Elem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readInt32Elem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadInt32Elem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readUInt32Elem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadUInt32Elem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readInt64Elem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadInt64Elem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readUInt64Elem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadUInt64Elem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readDoubleElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadDoubleElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readSingleElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadSingleElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readDecimalElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadDecimalElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readDateTimeElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadDateTimeElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readDateTimeOffsetElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadDateTimeOffsetElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readTimeSpanElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadTimeSpanElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readGuidElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadGuidElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readByteArrayElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadByteArrayElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readEnumElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadEnumElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readNullableScalarElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadNullableScalarElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readStringArrayElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadStringArrayElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readStringListElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadStringListElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readByteArrayArrayElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadByteArrayArrayElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readByteArrayListElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadByteArrayListElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readScalarArrayElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadScalarArrayElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readScalarListElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadScalarListElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readNullableScalarArrayElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadNullableScalarArrayElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readNullableScalarListElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadNullableScalarListElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readNestedElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadNestedElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readNestedListElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadNestedListElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readNestedArrayElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadNestedArrayElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readUnwrappedStringItem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadUnwrappedStringItem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readUnwrappedByteArrayItem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadUnwrappedByteArrayItem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readUnwrappedScalarItem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadUnwrappedScalarItem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readUnwrappedNullableScalarItem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadUnwrappedNullableScalarItem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readUnwrappedNestedItem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadUnwrappedNestedItem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly FieldInfo s_elementNamesField = typeof(FastReadPlan).GetField(nameof(FastReadPlan.ElementNames), BindingFlags.NonPublic | BindingFlags.Instance)!;
    private static readonly FieldInfo s_elementsField = typeof(FastReadPlan).GetField(nameof(FastReadPlan.Elements), BindingFlags.NonPublic | BindingFlags.Instance)!;
    private static readonly FieldInfo s_childPlansField = typeof(FastReadPlan).GetField(nameof(FastReadPlan.ChildPlans), BindingFlags.NonPublic | BindingFlags.Instance)!;

    [UnconditionalSuppressMessage("Trimming", "IL2060", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported; only closed internal helpers are instantiated on JIT.")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported; List<T>.ToArray is preserved on JIT.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported; interpreted fallback handles AOT.")]
    private static CompiledObjectReader? TryEnsureCompiledReader(FastReadPlan plan)
    {
        if (!RuntimeFeature.IsDynamicCodeSupported) return null;
        if (Interlocked.CompareExchange(ref plan.CompilationState, 1, 0) != 0)
            return plan.CompiledReader;

        for (int i = 0; i < plan.Elements.Length; i++)
        {
            FastReadProp p = plan.Elements[i];
            if (p.AutoProp.SetMethod is null) return null;
            if (p.Kind == FastPropKind.ScalarElement)
            {
                if (p.Scalar == FastScalarKind.None) return null;
                if (!p.IsNullableValueType && p.Scalar != FastScalarKind.Enum && GetCompiledScalarReader(p.Scalar) is null) return null;
            }
            else if (p.Kind is FastPropKind.ScalarArray or FastPropKind.ScalarList)
            {
                if (p.Scalar == FastScalarKind.None) return null;
            }
            else if (p.Kind is not (FastPropKind.NestedElement or FastPropKind.NestedList or FastPropKind.NestedArray))
            {
                return null;
            }
        }

        // Pre-compile child plans so nested calls dispatch directly.
        for (int i = 0; i < plan.ChildPlans.Length; i++)
        {
            if (plan.ChildPlans[i] is { } cp && Volatile.Read(ref cp.CompilationState) == 0)
                TryEnsureCompiledReader(cp);
        }

        var dm = new DynamicMethod(
            "StxFastRead_" + plan.Type.Name,
            typeof(bool),
            [typeof(FastReadPlan), typeof(FastXmlReader).MakeByRefType(), typeof(object).MakeByRefType()],
            typeof(ReflectionFastRead).Module,
            skipVisibility: true);

        ILGenerator il = dm.GetILGenerator();
        LocalBuilder objLocal = il.DeclareLocal(plan.Type);
        LocalBuilder seenLocal = il.DeclareLocal(typeof(ulong));
        LocalBuilder tagLocal = il.DeclareLocal(typeof(ReadOnlySpan<byte>));
        LocalBuilder localNameLocal = il.DeclareLocal(typeof(ReadOnlySpan<byte>));
        LocalBuilder elemNsLocal = il.DeclareLocal(typeof(string));
        LocalBuilder namesLocal = il.DeclareLocal(typeof(byte[][]));

        Label failLabel = il.DefineLabel();
        Label loopHead = il.DefineLabel();
        Label loopClosed = il.DefineLabel();
        Label loopDone = il.DefineLabel();

        // result = null;
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Ldnull);
        il.Emit(OpCodes.Stind_Ref);

        // var obj = new T();
        il.Emit(OpCodes.Newobj, plan.Ctor);
        il.Emit(OpCodes.Stloc, objLocal);

        // ulong seen = 0;
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Conv_I8);
        il.Emit(OpCodes.Stloc, seenLocal);

        // Attributes if present on plan
        if (plan.HasAttributes)
        {
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldloc, objLocal);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldloca, seenLocal);
            il.Emit(OpCodes.Call, s_readAttrsHelper);
            il.Emit(OpCodes.Brfalse, failLabel);
        }

        if (plan.TextProp is not null)
        {
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldloc, objLocal);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldloca, seenLocal);
            il.Emit(OpCodes.Call, s_readTextPropHelper);
            il.Emit(OpCodes.Brfalse, failLabel);
            il.Emit(OpCodes.Br, loopDone);
        }
        else
        {
            LocalBuilder?[]? unwrappedLocals = plan.HasUnwrappedCollections ? new LocalBuilder?[plan.Elements.Length] : null;
            if (unwrappedLocals is not null)
            {
                for (int i = 0; i < plan.Elements.Length; i++)
                {
                    FastReadProp p = plan.Elements[i];
                    if (!p.IsUnwrapped) continue;
                    Type listType = p.Kind is FastPropKind.ScalarArray or FastPropKind.ScalarList
                        ? typeof(List<>).MakeGenericType(p.ItemType)
                        : typeof(List<>).MakeGenericType(p.ChildPlan!.Type);
                    unwrappedLocals[i] = il.DeclareLocal(listType);
                }
            }

            // if (r.IsSelfClosing) goto loopDone;
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Call, s_getIsSelfClosing);
            il.Emit(OpCodes.Brtrue, loopDone);

            // byte[][] names = plan.ElementNames;
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, s_elementNamesField);
            il.Emit(OpCodes.Stloc, namesLocal);

            // while (r.NextTag(out tagName))
            il.MarkLabel(loopHead);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldloca, tagLocal);
            il.Emit(OpCodes.Call, s_nextTag);
            il.Emit(OpCodes.Brfalse, loopClosed);

            // if (!r.TryResolveElementTag(tagLocal, out localNameLocal, out elemNsLocal)) goto failLabel;
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldloc, tagLocal);
            il.Emit(OpCodes.Ldloca, localNameLocal);
            il.Emit(OpCodes.Ldloca, elemNsLocal);
            il.Emit(OpCodes.Call, s_tryResolveElementTag);
            il.Emit(OpCodes.Brfalse, failLabel);

            // Linear match across plan.Elements (fast for typical DTO member counts; zero allocations).
            for (int i = 0; i < plan.Elements.Length; i++)
            {
                FastReadProp p = plan.Elements[i];
                Label nextProp = il.DefineLabel();

                // if (!SpanEqualsBytes(localNameLocal, namesLocal[i])) goto nextProp;
                il.Emit(OpCodes.Ldloc, localNameLocal);
                il.Emit(OpCodes.Ldloc, namesLocal);
                il.Emit(OpCodes.Ldc_I4, i);
                il.Emit(OpCodes.Ldelem_Ref);
                il.Emit(OpCodes.Call, s_spanSeqEqual);
                il.Emit(OpCodes.Brfalse, nextProp);

                // if (!NamespaceEquals(elemNsLocal, p.NamespaceUri)) goto nextProp;
                il.Emit(OpCodes.Ldloc, elemNsLocal);
                il.Emit(OpCodes.Ldstr, p.NamespaceUri);
                il.Emit(OpCodes.Call, s_nsEquals);
                il.Emit(OpCodes.Brfalse, nextProp);

                ulong bit = 1UL << p.PropIndex;
                if (!p.IsUnwrapped)
                {
                    // Duplicate check: if ((seen & (1UL << p.PropIndex)) != 0) goto failLabel;
                    il.Emit(OpCodes.Ldloc, seenLocal);
                    il.Emit(OpCodes.Ldc_I8, unchecked((long)bit));
                    il.Emit(OpCodes.And);
                    il.Emit(OpCodes.Brtrue, failLabel);
                }

                // seen |= bit;
                il.Emit(OpCodes.Ldloc, seenLocal);
                il.Emit(OpCodes.Ldc_I8, unchecked((long)bit));
                il.Emit(OpCodes.Or);
                il.Emit(OpCodes.Stloc, seenLocal);

                MethodInfo setter = p.AutoProp.SetMethod!;
                if (p.IsUnwrapped)
                {
                    LocalBuilder listLocal = unwrappedLocals![i]!;
                    if (p.Kind is FastPropKind.ScalarArray or FastPropKind.ScalarList)
                    {
                        MethodInfo helper;
                        if (p.Scalar == FastScalarKind.String)
                        {
                            helper = s_readUnwrappedStringItem;
                        }
                        else if (p.Scalar == FastScalarKind.ByteArray)
                        {
                            helper = s_readUnwrappedByteArrayItem;
                        }
                        else if (p.IsNullableValueType)
                        {
                            Type underlying = Nullable.GetUnderlyingType(p.ItemType)!;
                            helper = s_readUnwrappedNullableScalarItem.MakeGenericMethod(underlying);
                        }
                        else
                        {
                            helper = s_readUnwrappedScalarItem.MakeGenericMethod(p.ItemType);
                        }
                        il.Emit(OpCodes.Ldarg_1);
                        il.Emit(OpCodes.Ldloca, listLocal);
                        il.Emit(OpCodes.Call, helper);
                        il.Emit(OpCodes.Brfalse, failLabel);
                    }
                    else
                    {
                        Type itemType = p.ChildPlan!.Type;
                        MethodInfo genericHelper = s_readUnwrappedNestedItem.MakeGenericMethod(itemType);
                        il.Emit(OpCodes.Ldarg_0);
                        il.Emit(OpCodes.Ldfld, s_childPlansField);
                        il.Emit(OpCodes.Ldc_I4, i);
                        il.Emit(OpCodes.Ldelem_Ref);
                        il.Emit(OpCodes.Ldarg_1);
                        il.Emit(OpCodes.Ldloca, listLocal);
                        il.Emit(OpCodes.Call, genericHelper);
                        il.Emit(OpCodes.Brfalse, failLabel);
                    }
                }
                else if (p.Kind == FastPropKind.ScalarElement)
                {
                    LocalBuilder valLocal = il.DeclareLocal(p.AutoProp.PropertyType);
                    MethodInfo helper = p.IsNullableValueType
                        ? s_readNullableScalarElem.MakeGenericMethod(p.ActualType)
                        : p.Scalar == FastScalarKind.Enum
                            ? s_readEnumElem.MakeGenericMethod(p.ActualType)
                            : GetCompiledScalarReader(p.Scalar)!;
                    il.Emit(OpCodes.Ldarg_1);
                    il.Emit(OpCodes.Ldloca, valLocal);
                    il.Emit(OpCodes.Call, helper);
                    il.Emit(OpCodes.Brfalse, failLabel);
                    il.Emit(OpCodes.Ldloc, objLocal);
                    il.Emit(OpCodes.Ldloc, valLocal);
                    il.Emit(OpCodes.Callvirt, setter);
                }
                else if (p.Kind == FastPropKind.ScalarArray)
                {
                    Type arrType = p.ItemType.MakeArrayType();
                    LocalBuilder arrLocal = il.DeclareLocal(arrType);
                    MethodInfo helper;
                    if (p.Scalar == FastScalarKind.String)
                        helper = s_readStringArrayElem;
                    else if (p.Scalar == FastScalarKind.ByteArray)
                        helper = s_readByteArrayArrayElem;
                    else if (p.IsNullableValueType)
                        helper = s_readNullableScalarArrayElem.MakeGenericMethod(Nullable.GetUnderlyingType(p.ItemType)!);
                    else
                        helper = s_readScalarArrayElem.MakeGenericMethod(p.ItemType);
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldfld, s_elementsField);
                    il.Emit(OpCodes.Ldc_I4, i);
                    il.Emit(OpCodes.Ldelem_Ref);
                    il.Emit(OpCodes.Ldarg_1);
                    il.Emit(OpCodes.Ldloca, arrLocal);
                    il.Emit(OpCodes.Call, helper);
                    il.Emit(OpCodes.Brfalse, failLabel);
                    il.Emit(OpCodes.Ldloc, objLocal);
                    il.Emit(OpCodes.Ldloc, arrLocal);
                    il.Emit(OpCodes.Callvirt, setter);
                }
                else if (p.Kind == FastPropKind.ScalarList)
                {
                    Type listType = typeof(List<>).MakeGenericType(p.ItemType);
                    LocalBuilder listLocal = il.DeclareLocal(listType);
                    MethodInfo helper;
                    if (p.Scalar == FastScalarKind.String)
                        helper = s_readStringListElem;
                    else if (p.Scalar == FastScalarKind.ByteArray)
                        helper = s_readByteArrayListElem;
                    else if (p.IsNullableValueType)
                        helper = s_readNullableScalarListElem.MakeGenericMethod(Nullable.GetUnderlyingType(p.ItemType)!);
                    else
                        helper = s_readScalarListElem.MakeGenericMethod(p.ItemType);
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldfld, s_elementsField);
                    il.Emit(OpCodes.Ldc_I4, i);
                    il.Emit(OpCodes.Ldelem_Ref);
                    il.Emit(OpCodes.Ldarg_1);
                    il.Emit(OpCodes.Ldloca, listLocal);
                    il.Emit(OpCodes.Call, helper);
                    il.Emit(OpCodes.Brfalse, failLabel);
                    il.Emit(OpCodes.Ldloc, objLocal);
                    il.Emit(OpCodes.Ldloc, listLocal);
                    il.Emit(OpCodes.Callvirt, setter);
                }
                else if (p.Kind == FastPropKind.NestedElement)
                {
                    Type childType = p.ChildPlan!.Type;
                    LocalBuilder childLocal = il.DeclareLocal(childType);
                    MethodInfo genericHelper = s_readNestedElem.MakeGenericMethod(childType);
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldfld, s_childPlansField);
                    il.Emit(OpCodes.Ldc_I4, i);
                    il.Emit(OpCodes.Ldelem_Ref);
                    il.Emit(OpCodes.Ldarg_1);
                    il.Emit(OpCodes.Ldloca, childLocal);
                    il.Emit(OpCodes.Call, genericHelper);
                    il.Emit(OpCodes.Brfalse, failLabel);
                    il.Emit(OpCodes.Ldloc, objLocal);
                    il.Emit(OpCodes.Ldloc, childLocal);
                    il.Emit(OpCodes.Callvirt, setter);
                }
                else if (p.Kind == FastPropKind.NestedList)
                {
                    Type itemType = p.ChildPlan!.Type;
                    Type listType = typeof(List<>).MakeGenericType(itemType);
                    LocalBuilder listLocal = il.DeclareLocal(listType);
                    MethodInfo genericHelper = s_readNestedListElem.MakeGenericMethod(itemType);
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldfld, s_elementsField);
                    il.Emit(OpCodes.Ldc_I4, i);
                    il.Emit(OpCodes.Ldelem_Ref);
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldfld, s_childPlansField);
                    il.Emit(OpCodes.Ldc_I4, i);
                    il.Emit(OpCodes.Ldelem_Ref);
                    il.Emit(OpCodes.Ldarg_1);
                    il.Emit(OpCodes.Ldloca, listLocal);
                    il.Emit(OpCodes.Call, genericHelper);
                    il.Emit(OpCodes.Brfalse, failLabel);
                    il.Emit(OpCodes.Ldloc, objLocal);
                    il.Emit(OpCodes.Ldloc, listLocal);
                    il.Emit(OpCodes.Callvirt, setter);
                }
                else // NestedArray
                {
                    Type itemType = p.ChildPlan!.Type;
                    LocalBuilder arrLocal = il.DeclareLocal(itemType.MakeArrayType());
                    MethodInfo genericHelper = s_readNestedArrayElem.MakeGenericMethod(itemType);
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldfld, s_elementsField);
                    il.Emit(OpCodes.Ldc_I4, i);
                    il.Emit(OpCodes.Ldelem_Ref);
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldfld, s_childPlansField);
                    il.Emit(OpCodes.Ldc_I4, i);
                    il.Emit(OpCodes.Ldelem_Ref);
                    il.Emit(OpCodes.Ldarg_1);
                    il.Emit(OpCodes.Ldloca, arrLocal);
                    il.Emit(OpCodes.Call, genericHelper);
                    il.Emit(OpCodes.Brfalse, failLabel);
                    il.Emit(OpCodes.Ldloc, objLocal);
                    il.Emit(OpCodes.Ldloc, arrLocal);
                    il.Emit(OpCodes.Callvirt, setter);
                }

                il.Emit(OpCodes.Br, loopHead);
                il.MarkLabel(nextProp);
            }

            // Unknown child element -> TrySkipElement(tagLocal)
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldloc, tagLocal);
            il.Emit(OpCodes.Call, s_trySkipElement);
            il.Emit(OpCodes.Brfalse, failLabel);
            il.Emit(OpCodes.Br, loopHead);

            // loopClosed: NextTag returned false; tagLocal must be non-empty (matching close tag, not EOF/text).
            il.MarkLabel(loopClosed);
            il.Emit(OpCodes.Ldloca, tagLocal);
            il.Emit(OpCodes.Call, s_spanIsEmpty);
            il.Emit(OpCodes.Brtrue, failLabel);

            if (unwrappedLocals is not null)
            {
                for (int i = 0; i < unwrappedLocals.Length; i++)
                {
                    LocalBuilder? listLocal = unwrappedLocals[i];
                    if (listLocal is null) continue;
                    FastReadProp p = plan.Elements[i];
                    Label skipAssign = il.DefineLabel();
                    il.Emit(OpCodes.Ldloc, listLocal);
                    il.Emit(OpCodes.Brfalse, skipAssign);
                    il.Emit(OpCodes.Ldloc, objLocal);
                    il.Emit(OpCodes.Ldloc, listLocal);
                    if (p.Kind is FastPropKind.ScalarArray or FastPropKind.NestedArray)
                    {
                        MethodInfo toArray = listLocal.LocalType.GetMethod("ToArray", Type.EmptyTypes)!;
                        il.Emit(OpCodes.Callvirt, toArray);
                    }
                    il.Emit(OpCodes.Callvirt, p.AutoProp.SetMethod!);
                    il.MarkLabel(skipAssign);
                }
            }
        }

        // loopDone:
        il.MarkLabel(loopDone);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Call, s_getStructuralError);
        il.Emit(OpCodes.Brtrue, failLabel);

        if (plan.RequiredMask != 0)
        {
            il.Emit(OpCodes.Ldloc, seenLocal);
            il.Emit(OpCodes.Ldc_I8, unchecked((long)plan.RequiredMask));
            il.Emit(OpCodes.And);
            il.Emit(OpCodes.Ldc_I8, unchecked((long)plan.RequiredMask));
            il.Emit(OpCodes.Bne_Un, failLabel);
        }

        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Ldloc, objLocal);
        il.Emit(OpCodes.Stind_Ref);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Ret);

        il.MarkLabel(failLabel);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ret);

        var compiled = dm.CreateDelegate<CompiledObjectReader>();
        plan.CompiledReader = compiled;
        return compiled;
    }

    private static MethodInfo? GetCompiledScalarReader(FastScalarKind kind) => kind switch
    {
        FastScalarKind.String => s_readStringElem,
        FastScalarKind.Boolean => s_readBoolElem,
        FastScalarKind.Byte => s_readByteElem,
        FastScalarKind.SByte => s_readSByteElem,
        FastScalarKind.Int16 => s_readInt16Elem,
        FastScalarKind.UInt16 => s_readUInt16Elem,
        FastScalarKind.Int32 => s_readInt32Elem,
        FastScalarKind.UInt32 => s_readUInt32Elem,
        FastScalarKind.Int64 => s_readInt64Elem,
        FastScalarKind.UInt64 => s_readUInt64Elem,
        FastScalarKind.Double => s_readDoubleElem,
        FastScalarKind.Single => s_readSingleElem,
        FastScalarKind.Decimal => s_readDecimalElem,
        FastScalarKind.DateTime => s_readDateTimeElem,
        FastScalarKind.DateTimeOffset => s_readDateTimeOffsetElem,
        FastScalarKind.TimeSpan => s_readTimeSpanElem,
        FastScalarKind.Guid => s_readGuidElem,
        FastScalarKind.ByteArray => s_readByteArrayElem,
        _ => null
    };

    // -------------------------------------------------------------------------
    // Typed Element & Collection Helpers (Called by Compiled & Interpreted Paths)
    // -------------------------------------------------------------------------

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool SpanEqualsBytes(ReadOnlySpan<byte> span, byte[] expected) =>
        span.SequenceEqual(expected);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool NamespaceEquals(string? readerNs, string expectedNs) =>
        expectedNs.Length == 0 ? readerNs is null : string.Equals(readerNs, expectedNs, StringComparison.Ordinal);

    private static bool ReadAttributesHelper(FastReadPlan plan, object obj, ref FastXmlReader r, ref ulong seenMask)
    {
        if (!r.HasAttributes) return true;
        FastReadAttr[] attrs = plan.Attributes;
        for (int i = 0; i < attrs.Length; i++)
        {
            FastReadAttr a = attrs[i];
            string? raw = r.ReadAttribute(a.Name);
            if (r.StructuralError) return false;
            if (raw is null) continue;
            if (!TryParseScalarText(a.Scalar, a.ActualType, raw, out object? parsed)) return false;
            a.Setter(obj, parsed);
            seenMask |= 1UL << a.PropIndex;
        }
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadStringElem(ref FastXmlReader r, out string? value)
    {
        if (r.HasAttributes && r.IsNilElement())
        {
            value = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError) { value = null; return false; }
        if (r.IsSelfClosing) { value = ""; return true; }
        value = r.ReadText();
        return !r.StructuralError;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadByteArrayElem(ref FastXmlReader r, out byte[]? value)
    {
        if (r.HasAttributes && r.IsNilElement())
        {
            value = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError) { value = null; return false; }
        if (r.IsSelfClosing) { value = Array.Empty<byte>(); return true; }
        if (r.TryReadBase64(out byte[] bytes))
        {
            value = bytes;
            return true;
        }
        value = null;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadBoolElem(ref FastXmlReader r, out bool value)
    {
        if (r.IsSelfClosing || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = false;
            return false;
        }
        return r.TryReadBoolean(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadByteElem(ref FastXmlReader r, out byte value)
    {
        if (r.IsSelfClosing || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = 0;
            return false;
        }
        return r.TryReadByte(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadSByteElem(ref FastXmlReader r, out sbyte value)
    {
        if (r.IsSelfClosing || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = 0;
            return false;
        }
        return r.TryReadSByte(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadInt16Elem(ref FastXmlReader r, out short value)
    {
        if (r.IsSelfClosing || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = 0;
            return false;
        }
        return r.TryReadInt16(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadUInt16Elem(ref FastXmlReader r, out ushort value)
    {
        if (r.IsSelfClosing || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = 0;
            return false;
        }
        return r.TryReadUInt16(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadInt32Elem(ref FastXmlReader r, out int value)
    {
        if (r.IsSelfClosing || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = 0;
            return false;
        }
        return r.TryReadInt32(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadUInt32Elem(ref FastXmlReader r, out uint value)
    {
        if (r.IsSelfClosing || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = 0;
            return false;
        }
        return r.TryReadUInt32(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadInt64Elem(ref FastXmlReader r, out long value)
    {
        if (r.IsSelfClosing || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = 0;
            return false;
        }
        return r.TryReadInt64(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadUInt64Elem(ref FastXmlReader r, out ulong value)
    {
        if (r.IsSelfClosing || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = 0;
            return false;
        }
        return r.TryReadUInt64(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadDoubleElem(ref FastXmlReader r, out double value)
    {
        if (r.IsSelfClosing || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = 0;
            return false;
        }
        return r.TryReadDouble(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadSingleElem(ref FastXmlReader r, out float value)
    {
        if (r.IsSelfClosing || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = 0;
            return false;
        }
        return r.TryReadFloat(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadDecimalElem(ref FastXmlReader r, out decimal value)
    {
        if (r.IsSelfClosing || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = 0;
            return false;
        }
        return r.TryReadDecimal(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadDateTimeElem(ref FastXmlReader r, out DateTime value)
    {
        if (r.IsSelfClosing || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = default;
            return false;
        }
        return r.TryReadDateTime(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadDateTimeOffsetElem(ref FastXmlReader r, out DateTimeOffset value)
    {
        if (r.IsSelfClosing || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = default;
            return false;
        }
        return r.TryReadDateTimeOffset(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadTimeSpanElem(ref FastXmlReader r, out TimeSpan value)
    {
        if (r.IsSelfClosing || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = default;
            return false;
        }
        return r.TryReadTimeSpan(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadGuidElem(ref FastXmlReader r, out Guid value)
    {
        if (r.IsSelfClosing || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = default;
            return false;
        }
        return r.TryReadGuid(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadEnumElem<T>(ref FastXmlReader r, out T value)
        where T : struct
    {
        if (r.IsSelfClosing || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = default;
            return false;
        }
        return r.TryReadEnum(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadNullableScalarElem<T>(ref FastXmlReader r, out T? value)
        where T : struct
    {
        if (r.HasAttributes && r.IsNilElement())
        {
            value = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError || !TryReadScalarValue(ref r, out T inner))
        {
            value = null;
            return false;
        }
        value = inner;
        return true;
    }

    private static bool TryReadStringArrayElem(FastReadProp p, ref FastXmlReader r, out string?[]? result)
    {
        if (r.HasAttributes && r.IsNilElement())
        {
            result = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError) { result = null; return false; }
        if (r.IsSelfClosing) { result = Array.Empty<string?>(); return true; }

        var buf = new PendingBuffer<string?>();
        try
        {
            byte[] itemName = p.ItemNameUtf8;
            string itemNs = p.ItemNamespace;
            while (true)
            {
                if (!r.NextTag(out ReadOnlySpan<byte> tag))
                {
                    if (tag.Length == 0 || r.StructuralError) { result = null; return false; }
                    break;
                }
                if (!r.TryResolveElementTag(tag, out ReadOnlySpan<byte> localName, out string? elemNs)) { result = null; return false; }
                if (!localName.SequenceEqual(itemName) || !NamespaceEquals(elemNs, itemNs))
                {
                    if (!r.TrySkipElement(tag)) { result = null; return false; }
                    continue;
                }
                if (!TryReadStringElem(ref r, out string? s)) { result = null; return false; }
                buf.AddSlot() = s;
            }
            result = buf.Count == 0 ? Array.Empty<string?>() : buf.Span.ToArray();
            return true;
        }
        finally
        {
            buf.Dispose();
        }
    }

    private static bool TryReadNestedElem<TChild>(FastReadPlan childPlan, ref FastXmlReader r, out TChild? result)
        where TChild : class
    {
        if (r.HasAttributes && r.IsNilElement())
        {
            result = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError) { result = null; return false; }
        if (!ReadObjectDispatch(childPlan, ref r, out object? obj))
        {
            result = null;
            return false;
        }
        result = (TChild?)obj;
        return true;
    }

    private static bool TryReadNestedListElem<TItem>(FastReadProp p, FastReadPlan childPlan, ref FastXmlReader r, out List<TItem>? result)
        where TItem : class
    {
        if (r.HasAttributes && r.IsNilElement())
        {
            result = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError) { result = null; return false; }
        var list = new List<TItem>();
        if (r.IsSelfClosing) { result = list; return true; }

        byte[] itemName = p.ItemNameUtf8;
        string itemNs = p.ItemNamespace;
        CompiledObjectReader? compiled = childPlan.CompiledReader;
        if (compiled is null && Volatile.Read(ref childPlan.CompilationState) == 0 && RuntimeFeature.IsDynamicCodeSupported && Interlocked.Increment(ref childPlan.HitCount) >= 2)
            compiled = TryEnsureCompiledReader(childPlan);

        while (true)
        {
            if (!r.NextTag(out ReadOnlySpan<byte> tag))
            {
                if (tag.Length == 0 || r.StructuralError) { result = null; return false; }
                break;
            }
            if (!r.TryResolveElementTag(tag, out ReadOnlySpan<byte> localName, out string? elemNs)) { result = null; return false; }
            if (!localName.SequenceEqual(itemName) || !NamespaceEquals(elemNs, itemNs))
            {
                if (!r.TrySkipElement(tag)) { result = null; return false; }
                continue;
            }
            if (r.HasAttributes && r.IsNilElement())
            {
                if (r.StructuralError || !r.TryConsumeNilElementBody()) { result = null; return false; }
                list.Add(null!);
                continue;
            }
            if (r.StructuralError) { result = null; return false; }
            object? itemObj;
            bool ok = compiled is not null
                ? compiled(childPlan, ref r, out itemObj)
                : ReadObjectInterpreted(childPlan, ref r, out itemObj);
            if (!ok) { result = null; return false; }
            list.Add((TItem)itemObj!);
        }
        result = list;
        return true;
    }

    private static bool ReadTextPropFromPlanHelper(FastReadPlan plan, object obj, ref FastXmlReader r, ref ulong seenMask) =>
        ReadTextPropHelper(plan.TextProp!, obj, ref r, ref seenMask);

    private static bool ReadTextPropHelper(FastReadAttr tp, object obj, ref FastXmlReader r, ref ulong seenMask)
    {
        if (tp.Scalar == FastScalarKind.ByteArray)
        {
            if (!r.TryReadBase64(out byte[] bytes)) return false;
            tp.Setter(obj, bytes);
            seenMask |= 1UL << tp.PropIndex;
            return true;
        }
        if (r.IsSelfClosing)
        {
            object? val = tp.IsNullableValueType ? null : tp.Scalar == FastScalarKind.String ? string.Empty : null;
            if (!tp.IsNullableValueType && tp.Scalar != FastScalarKind.String) return false;
            tp.Setter(obj, val);
            seenMask |= 1UL << tp.PropIndex;
            return true;
        }
        string raw = r.ReadText();
        if (r.StructuralError) return false;
        if (raw.Length == 0 && tp.IsNullableValueType)
        {
            tp.Setter(obj, null);
            seenMask |= 1UL << tp.PropIndex;
            return true;
        }
        if (!TryParseScalarText(tp.Scalar, tp.ActualType, raw, out object? parsed)) return false;
        tp.Setter(obj, parsed);
        seenMask |= 1UL << tp.PropIndex;
        return true;
    }

    private static bool TryReadStringListElem(FastReadProp p, ref FastXmlReader r, out List<string?>? result)
    {
        if (r.HasAttributes && r.IsNilElement())
        {
            result = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError) { result = null; return false; }
        var list = new List<string?>();
        if (r.IsSelfClosing) { result = list; return true; }

        byte[] itemName = p.ItemNameUtf8;
        string itemNs = p.ItemNamespace;
        while (true)
        {
            if (!r.NextTag(out ReadOnlySpan<byte> tag))
            {
                if (tag.Length == 0 || r.StructuralError) { result = null; return false; }
                break;
            }
            if (!r.TryResolveElementTag(tag, out ReadOnlySpan<byte> localName, out string? elemNs)) { result = null; return false; }
            if (!localName.SequenceEqual(itemName) || !NamespaceEquals(elemNs, itemNs))
            {
                if (!r.TrySkipElement(tag)) { result = null; return false; }
                continue;
            }
            if (!TryReadStringElem(ref r, out string? s)) { result = null; return false; }
            list.Add(s);
        }
        result = list;
        return true;
    }

    private static bool TryReadNestedArrayElem<TItem>(FastReadProp p, FastReadPlan childPlan, ref FastXmlReader r, out TItem[]? result)
        where TItem : class
    {
        if (!TryReadNestedListElem<TItem>(p, childPlan, ref r, out List<TItem>? list))
        {
            result = null;
            return false;
        }
        result = list is null ? null : list.Count == 0 ? [] : list.ToArray();
        return true;
    }

    private static bool TryReadUnwrappedStringItem(ref FastXmlReader r, ref List<string?>? list)
    {
        if (!TryReadStringElem(ref r, out string? s)) return false;
        (list ??= new List<string?>()).Add(s);
        return true;
    }

    private static bool TryReadUnwrappedByteArrayItem(ref FastXmlReader r, ref List<byte[]?>? list)
    {
        if (!TryReadByteArrayElem(ref r, out byte[]? b)) return false;
        (list ??= new List<byte[]?>()).Add(b);
        return true;
    }

    private static bool TryReadUnwrappedScalarItem<T>(ref FastXmlReader r, ref List<T>? list)
        where T : struct
    {
        if (!TryReadScalarValue(ref r, out T v)) return false;
        (list ??= new List<T>()).Add(v);
        return true;
    }

    private static bool TryReadUnwrappedNullableScalarItem<T>(ref FastXmlReader r, ref List<T?>? list)
        where T : struct
    {
        if (r.HasAttributes && r.IsNilElement())
        {
            if (r.StructuralError || !r.TryConsumeNilElementBody()) return false;
            (list ??= new List<T?>()).Add(null);
            return true;
        }
        if (r.StructuralError || !TryReadScalarValue(ref r, out T v)) return false;
        (list ??= new List<T?>()).Add(v);
        return true;
    }

    private static bool TryReadByteArrayArrayElem(FastReadProp p, ref FastXmlReader r, out byte[]?[]? result)
    {
        if (r.HasAttributes && r.IsNilElement())
        {
            result = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError) { result = null; return false; }
        if (r.IsSelfClosing) { result = Array.Empty<byte[]?>(); return true; }

        var buf = new PendingBuffer<byte[]?>();
        try
        {
            byte[] itemName = p.ItemNameUtf8;
            string itemNs = p.ItemNamespace;
            while (true)
            {
                if (!r.NextTag(out ReadOnlySpan<byte> tag))
                {
                    if (tag.Length == 0 || r.StructuralError) { result = null; return false; }
                    break;
                }
                if (!r.TryResolveElementTag(tag, out ReadOnlySpan<byte> localName, out string? elemNs)) { result = null; return false; }
                if (!localName.SequenceEqual(itemName) || !NamespaceEquals(elemNs, itemNs))
                {
                    if (!r.TrySkipElement(tag)) { result = null; return false; }
                    continue;
                }
                if (!TryReadByteArrayElem(ref r, out byte[]? b)) { result = null; return false; }
                buf.AddSlot() = b;
            }
            result = buf.Count == 0 ? Array.Empty<byte[]?>() : buf.Span.ToArray();
            return true;
        }
        finally
        {
            buf.Dispose();
        }
    }

    private static bool TryReadByteArrayListElem(FastReadProp p, ref FastXmlReader r, out List<byte[]?>? result)
    {
        if (r.HasAttributes && r.IsNilElement())
        {
            result = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError) { result = null; return false; }
        var list = new List<byte[]?>();
        if (r.IsSelfClosing) { result = list; return true; }

        byte[] itemName = p.ItemNameUtf8;
        string itemNs = p.ItemNamespace;
        while (true)
        {
            if (!r.NextTag(out ReadOnlySpan<byte> tag))
            {
                if (tag.Length == 0 || r.StructuralError) { result = null; return false; }
                break;
            }
            if (!r.TryResolveElementTag(tag, out ReadOnlySpan<byte> localName, out string? elemNs)) { result = null; return false; }
            if (!localName.SequenceEqual(itemName) || !NamespaceEquals(elemNs, itemNs))
            {
                if (!r.TrySkipElement(tag)) { result = null; return false; }
                continue;
            }
            if (!TryReadByteArrayElem(ref r, out byte[]? b)) { result = null; return false; }
            list.Add(b);
        }
        result = list;
        return true;
    }

    private static bool TryReadScalarArrayElem<T>(FastReadProp p, ref FastXmlReader r, out T[]? result)
        where T : struct
    {
        if (r.HasAttributes && r.IsNilElement())
        {
            result = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError) { result = null; return false; }
        if (r.IsSelfClosing) { result = Array.Empty<T>(); return true; }

        var buf = new PendingBuffer<T>();
        try
        {
            byte[] itemName = p.ItemNameUtf8;
            string itemNs = p.ItemNamespace;
            while (true)
            {
                if (!r.NextTag(out ReadOnlySpan<byte> tag))
                {
                    if (tag.Length == 0 || r.StructuralError) { result = null; return false; }
                    break;
                }
                if (!r.TryResolveElementTag(tag, out ReadOnlySpan<byte> localName, out string? elemNs)) { result = null; return false; }
                if (!localName.SequenceEqual(itemName) || !NamespaceEquals(elemNs, itemNs))
                {
                    if (!r.TrySkipElement(tag)) { result = null; return false; }
                    continue;
                }
                if (!TryReadScalarValue(ref r, out T item)) { result = null; return false; }
                buf.AddSlot() = item;
            }
            result = buf.Count == 0 ? Array.Empty<T>() : buf.Span.ToArray();
            return true;
        }
        finally
        {
            buf.Dispose();
        }
    }

    private static bool TryReadScalarListElem<T>(FastReadProp p, ref FastXmlReader r, out List<T>? result)
        where T : struct
    {
        if (r.HasAttributes && r.IsNilElement())
        {
            result = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError) { result = null; return false; }
        var list = new List<T>();
        if (r.IsSelfClosing) { result = list; return true; }

        byte[] itemName = p.ItemNameUtf8;
        string itemNs = p.ItemNamespace;
        while (true)
        {
            if (!r.NextTag(out ReadOnlySpan<byte> tag))
            {
                if (tag.Length == 0 || r.StructuralError) { result = null; return false; }
                break;
            }
            if (!r.TryResolveElementTag(tag, out ReadOnlySpan<byte> localName, out string? elemNs)) { result = null; return false; }
            if (!localName.SequenceEqual(itemName) || !NamespaceEquals(elemNs, itemNs))
            {
                if (!r.TrySkipElement(tag)) { result = null; return false; }
                continue;
            }
            if (!TryReadScalarValue(ref r, out T item)) { result = null; return false; }
            list.Add(item);
        }
        result = list;
        return true;
    }

    private static bool TryReadNullableScalarArrayElem<T>(FastReadProp p, ref FastXmlReader r, out T?[]? result)
        where T : struct
    {
        if (r.HasAttributes && r.IsNilElement())
        {
            result = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError) { result = null; return false; }
        if (r.IsSelfClosing) { result = Array.Empty<T?>(); return true; }

        var buf = new PendingBuffer<T?>();
        try
        {
            byte[] itemName = p.ItemNameUtf8;
            string itemNs = p.ItemNamespace;
            while (true)
            {
                if (!r.NextTag(out ReadOnlySpan<byte> tag))
                {
                    if (tag.Length == 0 || r.StructuralError) { result = null; return false; }
                    break;
                }
                if (!r.TryResolveElementTag(tag, out ReadOnlySpan<byte> localName, out string? elemNs)) { result = null; return false; }
                if (!localName.SequenceEqual(itemName) || !NamespaceEquals(elemNs, itemNs))
                {
                    if (!r.TrySkipElement(tag)) { result = null; return false; }
                    continue;
                }
                if (r.HasAttributes && r.IsNilElement())
                {
                    if (r.StructuralError || !r.TryConsumeNilElementBody()) { result = null; return false; }
                    buf.AddSlot() = null;
                    continue;
                }
                if (r.StructuralError || !TryReadScalarValue(ref r, out T item)) { result = null; return false; }
                buf.AddSlot() = item;
            }
            result = buf.Count == 0 ? Array.Empty<T?>() : buf.Span.ToArray();
            return true;
        }
        finally
        {
            buf.Dispose();
        }
    }

    private static bool TryReadNullableScalarListElem<T>(FastReadProp p, ref FastXmlReader r, out List<T?>? result)
        where T : struct
    {
        if (r.HasAttributes && r.IsNilElement())
        {
            result = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError) { result = null; return false; }
        var list = new List<T?>();
        if (r.IsSelfClosing) { result = list; return true; }

        byte[] itemName = p.ItemNameUtf8;
        string itemNs = p.ItemNamespace;
        while (true)
        {
            if (!r.NextTag(out ReadOnlySpan<byte> tag))
            {
                if (tag.Length == 0 || r.StructuralError) { result = null; return false; }
                break;
            }
            if (!r.TryResolveElementTag(tag, out ReadOnlySpan<byte> localName, out string? elemNs)) { result = null; return false; }
            if (!localName.SequenceEqual(itemName) || !NamespaceEquals(elemNs, itemNs))
            {
                if (!r.TrySkipElement(tag)) { result = null; return false; }
                continue;
            }
            if (r.HasAttributes && r.IsNilElement())
            {
                if (r.StructuralError || !r.TryConsumeNilElementBody()) { result = null; return false; }
                list.Add(null);
                continue;
            }
            if (r.StructuralError || !TryReadScalarValue(ref r, out T item)) { result = null; return false; }
            list.Add(item);
        }
        result = list;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadScalarValue<T>(ref FastXmlReader r, out T value)
        where T : struct
    {
        if (typeof(T) == typeof(bool)) { bool ok = TryReadBoolElem(ref r, out bool v); value = Unsafe.As<bool, T>(ref v); return ok; }
        if (typeof(T) == typeof(byte)) { bool ok = TryReadByteElem(ref r, out byte v); value = Unsafe.As<byte, T>(ref v); return ok; }
        if (typeof(T) == typeof(sbyte)) { bool ok = TryReadSByteElem(ref r, out sbyte v); value = Unsafe.As<sbyte, T>(ref v); return ok; }
        if (typeof(T) == typeof(short)) { bool ok = TryReadInt16Elem(ref r, out short v); value = Unsafe.As<short, T>(ref v); return ok; }
        if (typeof(T) == typeof(ushort)) { bool ok = TryReadUInt16Elem(ref r, out ushort v); value = Unsafe.As<ushort, T>(ref v); return ok; }
        if (typeof(T) == typeof(int)) { bool ok = TryReadInt32Elem(ref r, out int v); value = Unsafe.As<int, T>(ref v); return ok; }
        if (typeof(T) == typeof(uint)) { bool ok = TryReadUInt32Elem(ref r, out uint v); value = Unsafe.As<uint, T>(ref v); return ok; }
        if (typeof(T) == typeof(long)) { bool ok = TryReadInt64Elem(ref r, out long v); value = Unsafe.As<long, T>(ref v); return ok; }
        if (typeof(T) == typeof(ulong)) { bool ok = TryReadUInt64Elem(ref r, out ulong v); value = Unsafe.As<ulong, T>(ref v); return ok; }
        if (typeof(T) == typeof(double)) { bool ok = TryReadDoubleElem(ref r, out double v); value = Unsafe.As<double, T>(ref v); return ok; }
        if (typeof(T) == typeof(float)) { bool ok = TryReadSingleElem(ref r, out float v); value = Unsafe.As<float, T>(ref v); return ok; }
        if (typeof(T) == typeof(decimal)) { bool ok = TryReadDecimalElem(ref r, out decimal v); value = Unsafe.As<decimal, T>(ref v); return ok; }
        if (typeof(T) == typeof(DateTime)) { bool ok = TryReadDateTimeElem(ref r, out DateTime v); value = Unsafe.As<DateTime, T>(ref v); return ok; }
        if (typeof(T) == typeof(DateTimeOffset)) { bool ok = TryReadDateTimeOffsetElem(ref r, out DateTimeOffset v); value = Unsafe.As<DateTimeOffset, T>(ref v); return ok; }
        if (typeof(T) == typeof(TimeSpan)) { bool ok = TryReadTimeSpanElem(ref r, out TimeSpan v); value = Unsafe.As<TimeSpan, T>(ref v); return ok; }
        if (typeof(T) == typeof(Guid)) { bool ok = TryReadGuidElem(ref r, out Guid v); value = Unsafe.As<Guid, T>(ref v); return ok; }
        if (typeof(T).IsEnum) return TryReadEnumElem(ref r, out value);
        value = default;
        return false;
    }

    private static bool TryReadUnwrappedNestedItem<TItem>(FastReadPlan childPlan, ref FastXmlReader r, ref List<TItem>? list)
        where TItem : class
    {
        if (r.HasAttributes && r.IsNilElement())
        {
            if (r.StructuralError || !r.TryConsumeNilElementBody()) return false;
            (list ??= new List<TItem>()).Add(null!);
            return true;
        }
        if (r.StructuralError) return false;
        if (!ReadObjectDispatch(childPlan, ref r, out object? itemObj)) return false;
        (list ??= new List<TItem>()).Add((TItem)itemObj!);
        return true;
    }
}
