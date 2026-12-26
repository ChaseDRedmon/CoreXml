using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Xml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;

namespace CoreXml.Internal;

internal static partial class ReflectionFastRead
{
    // -------------------------------------------------------------------------
    // Runtime Purity Verification (Single-Execution Invariant)
    // -------------------------------------------------------------------------

    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported via BuildPlan.")]
    private static bool IsStatelessCompilerLambdaTarget(object? target)
    {
        if (target is null) return true;
        Type t = target.GetType();
        return t.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false) &&
               t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Length == 0;
    }

    private static bool IsDataContractResolverFactory(Delegate del)
    {
        for (Type? cur = del.Method.DeclaringType; cur is not null; cur = cur.DeclaringType)
        {
            if (cur == typeof(DataContractXmlTypeInfoResolver))
                return true;
        }
        return false;
    }

    [RequiresUnreferencedCode("Runtime IL purity inspection requires unreferenced metadata.")]
    private static bool IsDirectConstructorDelegate(Delegate del, ConstructorInfo? expectedCtor, Type ownerType)
    {
        // ReflectionXmlTypeInfoResolver and DataContractXmlTypeInfoResolver own internal ConstructorInvoker factories.
        Type? decl = del.Method.DeclaringType;
        if (decl is not null && decl.Assembly == typeof(ReflectionFastRead).Assembly &&
            decl != typeof(XmlTypeInfo<>) && decl.DeclaringType?.IsGenericType != true)
        {
            return true;
        }
        if (expectedCtor is null) return false;
        // For generated contexts (e.g. MetadataContext), verify the delegate IL is strictly `static () => new T()`
        // (including Roslyn's cached stateless display-class singleton target `<>c.<>9`) so a hand-written
        // XmlSerializerContext custom factory with side effects can never be bypassed or double-run.
        if (!IsStatelessCompilerLambdaTarget(del.Target)) return false;
        byte[]? il = del.Method.GetMethodBody()?.GetILAsByteArray();
        if (il is null || il.Length < 6) return false;
        int i = 0;
        while (i < il.Length && il[i] == 0x00) i++; // nop
        if (i + 5 > il.Length || il[i++] != 0x73) return false; // newobj
        int token = BitConverter.ToInt32(il, i); i += 4;
        try
        {
            if (del.Method.Module.ResolveMethod(token) != expectedCtor) return false;
        }
        catch
        {
            return false;
        }
        while (i < il.Length && il[i] == 0x00) i++; // nop
        if (ownerType.IsValueType && i + 5 <= il.Length && il[i] == 0x8C) // box T
        {
            i++;
            int boxToken = BitConverter.ToInt32(il, i); i += 4;
            try
            {
                if (del.Method.Module.ResolveType(boxToken) != ownerType) return false;
            }
            catch
            {
                return false;
            }
            while (i < il.Length && il[i] == 0x00) i++; // nop
        }
        return i + 1 == il.Length && il[i] == 0x2A; // ret
    }

    [RequiresUnreferencedCode("Runtime IL purity inspection requires unreferenced metadata.")]
    private static bool IsPureAutoPropertySetterOnOwner(Type ownerType, MethodInfo setter)
    {
        if (!setter.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false))
            return false;
        if (!setter.IsVirtual || setter.IsFinal || (ownerType.IsSealed && setter.DeclaringType == ownerType))
            return true;

        // Guard against a derived class overriding a virtual auto-property with a custom setter.
        MethodInfo baseDef = setter.GetBaseDefinition();
        for (Type? cur = ownerType; cur is not null && cur != typeof(object); cur = cur.BaseType)
        {
            foreach (MethodInfo m in cur.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                if (m.GetBaseDefinition() == baseDef)
                    return m.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false);
            }
        }
        return false;
    }

    [RequiresUnreferencedCode("Runtime IL purity inspection requires unreferenced metadata.")]
    private static bool TryResolvePureMemberTarget(
        Type ownerType,
        XmlPropertyInfo p,
        out PropertyInfo? autoProp,
        out FieldInfo? clrField)
    {
        autoProp = null;
        clrField = null;

        if (p.ClrField is { IsStatic: false, IsLiteral: false, IsInitOnly: false } directField &&
            directField.DeclaringType is { } fieldDecl &&
            (fieldDecl.IsValueType ? fieldDecl == ownerType : fieldDecl.IsAssignableFrom(ownerType)))
        {
            clrField = directField;
            return true;
        }

        if (p.ClrProperty is { SetMethod: { } sm } directProp)
        {
            if (!IsPureAutoPropertySetterOnOwner(ownerType, sm))
                return false;
            autoProp = directProp;
            return true;
        }

        // For source-generated MetadataContext (no ClrProperty/ClrField), extract the exact target setter MethodInfo
        // or FieldInfo directly from the static delegate's IL (`static (o, v) => ((T)o).Member = (P)v!`).
        if (p.Set is null || !IsStatelessCompilerLambdaTarget(p.Set.Target))
            return false;

        if (TryExtractDirectSetterOrField(p.Set.Method, ownerType, p.PropertyType, out MethodInfo? calledSetter, out FieldInfo? extractedField))
        {
            if (extractedField is not null)
            {
                clrField = extractedField;
                return true;
            }
            if (calledSetter is not null && IsPureAutoPropertySetterOnOwner(ownerType, calledSetter))
            {
                PropertyInfo? found = FindPropertyBySetter(ownerType, calledSetter);
                if (found is not null)
                {
                    autoProp = found;
                    return true;
                }
            }
        }
        return false;
    }

    [RequiresUnreferencedCode("Runtime IL purity inspection requires unreferenced metadata.")]
    private static PropertyInfo? FindPropertyBySetter(Type ownerType, MethodInfo setter)
    {
        for (Type? cur = ownerType; cur is not null && cur != typeof(object); cur = cur.BaseType)
        {
            foreach (PropertyInfo candidate in cur.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                if (candidate.SetMethod == setter)
                    return candidate;
            }
        }
        return null;
    }

    [RequiresUnreferencedCode("Runtime IL purity inspection requires unreferenced metadata.")]
    private static bool TryExtractDirectSetterOrField(
        MethodInfo delMethod,
        Type ownerType,
        Type memberType,
        out MethodInfo? setter,
        out FieldInfo? field)
    {
        setter = null;
        field = null;
        byte[]? il = delMethod.GetMethodBody()?.GetILAsByteArray();
        if (il is null || il.Length < 12) return false;
        Module module = delMethod.Module;
        int i = 0;
        while (i < il.Length && il[i] == 0x00) i++; // nop

        // Static lambdas cached on Roslyn's `<>c` display class are instance methods (shifting args by 1).
        byte objArgOp = !delMethod.IsStatic ? (byte)0x03 : (byte)0x02;
        byte valArgOp = !delMethod.IsStatic ? (byte)0x04 : (byte)0x03;

        if (i >= il.Length || il[i++] != objArgOp) return false;
        if (i + 5 > il.Length || il[i++] != 0x74) return false; // castclass TDeclaring
        int castToken = BitConverter.ToInt32(il, i); i += 4;
        Type? receiverType;
        try { receiverType = module.ResolveType(castToken); }
        catch { return false; }
        if (receiverType is null || receiverType.IsValueType || !receiverType.IsAssignableFrom(ownerType))
            return false;

        if (i >= il.Length || il[i++] != valArgOp) return false;
        // Expect unbox.any (0xA5) for value types or castclass (0x74) for reference types (omitted only if memberType == typeof(object))
        if (i < il.Length && (il[i] == 0xA5 || il[i] == 0x74))
        {
            if (i + 5 > il.Length) return false;
            i++;
            int valToken = BitConverter.ToInt32(il, i); i += 4;
            try { if (module.ResolveType(valToken) != memberType) return false; }
            catch { return false; }
        }
        else if (memberType != typeof(object))
        {
            return false;
        }

        if (i + 5 > il.Length) return false;
        byte storeOp = il[i++];
        int memberToken = BitConverter.ToInt32(il, i); i += 4;

        if (storeOp == 0x6F || storeOp == 0x28) // callvirt or call
        {
            MethodBase? target;
            try { target = module.ResolveMethod(memberToken); }
            catch { return false; }
            if (target is not MethodInfo m || m.IsStatic || m.ReturnType != typeof(void))
                return false;
            ParameterInfo[] pars = m.GetParameters();
            if (pars.Length != 1 || pars[0].ParameterType != memberType || m.DeclaringType is null || !m.DeclaringType.IsAssignableFrom(ownerType))
                return false;
            while (i < il.Length && il[i] == 0x00) i++;
            if (i + 1 != il.Length || il[i] != 0x2A) return false;
            setter = m;
            return true;
        }

        if (storeOp == 0x7D) // stfld
        {
            FieldInfo? f;
            try { f = module.ResolveField(memberToken); }
            catch { return false; }
            if (f is null || f.IsStatic || f.IsInitOnly || f.IsLiteral ||
                f.FieldType != memberType || f.DeclaringType is null ||
                f.DeclaringType.IsValueType || !f.DeclaringType.IsAssignableFrom(ownerType))
            {
                return false;
            }
            while (i < il.Length && il[i] == 0x00) i++;
            if (i + 1 != il.Length || il[i] != 0x2A) return false;
            field = f;
            return true;
        }

        return false;
    }

    [RequiresUnreferencedCode("Runtime IL purity inspection requires unreferenced metadata.")]
    private static bool TryResolvePureParameterizedCreator(
        XmlTypeInfo info,
        out ConstructorInfo? ctor,
        out bool isImplicitStructDefault,
        out int ctorParamCount,
        [NotNullWhen(true)] out PropertyInfo[]? initializers)
    {
        ctor = null;
        isImplicitStructDefault = false;
        ctorParamCount = 0;
        initializers = null;

        Type ownerType = info.Type;
        if (info.CreateObjectWithArgs is not { } creatorDel || info.ConstructorParameterIndices is not { } paramIndices)
            return false;

        if (info.ClrParameterizedCtor is { } directCtor)
        {
            ParameterInfo[] ctorParams = directCtor.GetParameters();
            PropertyInfo[] directInits = info.ClrInitializerProperties ?? [];
            if (ctorParams.Length + directInits.Length != paramIndices.Length)
                return false;
            for (int p = 0; p < ctorParams.Length; p++)
            {
                if (ctorParams[p].ParameterType.IsByRef || ctorParams[p].ParameterType != info.PropertyArray[paramIndices[p]].PropertyType)
                    return false;
            }
            if (!IsPureConstructor(directCtor, new HashSet<MethodBase>(), allowParameters: true))
                return false;
            for (int k = 0; k < directInits.Length; k++)
            {
                MethodInfo? sm = directInits[k].SetMethod;
                if (sm is null || !IsPureAutoPropertySetterOnOwner(ownerType, sm))
                    return false;
            }
            ctor = directCtor;
            ctorParamCount = ctorParams.Length;
            initializers = directInits;
            return true;
        }

        // ReflectionXmlTypeInfoResolver special struct creators (ValueTuple<...> and implicit-default init-only structs)
        // leave ClrParameterizedCtor null while owning the closure delegate inside the CoreXml assembly.
        Type? creatorDecl = creatorDel.Method.DeclaringType;
        bool isCoreXmlCreator = creatorDecl is not null &&
            creatorDecl.Assembly == typeof(ReflectionFastRead).Assembly &&
            creatorDecl != typeof(XmlTypeInfo<>) &&
            creatorDecl.DeclaringType?.IsGenericType != true;

        if (isCoreXmlCreator && ReflectionFastCommon.IsGenericValueTupleType(ownerType))
        {
            ConstructorInfo[] vtCtors = ownerType.GetConstructors(BindingFlags.Public | BindingFlags.Instance);
            if (vtCtors.Length == 1)
            {
                ConstructorInfo vtCtor = vtCtors[0];
                ParameterInfo[] vtParams = vtCtor.GetParameters();
                if (vtParams.Length == paramIndices.Length)
                {
                    bool allMatch = true;
                    for (int p = 0; p < vtParams.Length; p++)
                    {
                        if (vtParams[p].ParameterType.IsByRef || vtParams[p].ParameterType != info.PropertyArray[paramIndices[p]].PropertyType)
                        {
                            allMatch = false;
                            break;
                        }
                    }
                    // 1..7-arity ValueTuple ctors are pure field assignments; 8-arity ValueTuple<T1..T7, TRest>
                    // checks `rest is IValueTupleInternal`, which is guaranteed true when TRest is a ValueTuple struct.
                    bool vtPure = allMatch && (vtParams.Length == 8
                        ? (vtParams[7].ParameterType == typeof(ValueTuple) || ReflectionFastCommon.IsGenericValueTupleType(vtParams[7].ParameterType))
                        : IsPureConstructor(vtCtor, new HashSet<MethodBase>(), allowParameters: true));
                    if (vtPure)
                    {
                        ctor = vtCtor;
                        ctorParamCount = vtParams.Length;
                        initializers = Array.Empty<PropertyInfo>();
                        return true;
                    }
                }
            }
            return false;
        }

        if (isCoreXmlCreator && ownerType.IsValueType && info.RequiredConstructorParameterIndices.Length == 0 &&
            ownerType.GetConstructors(BindingFlags.Public | BindingFlags.Instance).Length == 0 &&
            ownerType.GetConstructor(BindingFlags.NonPublic | BindingFlags.Instance, binder: null, Type.EmptyTypes, modifiers: null) is null)
        {
            bool hasXmlCtorAttr = false;
            foreach (ConstructorInfo candidate in ownerType.GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                if (candidate.IsDefined(typeof(XmlConstructorAttribute), inherit: false))
                {
                    hasXmlCtorAttr = true;
                    break;
                }
            }
            if (!hasXmlCtorAttr)
            {
                var structInits = new PropertyInfo[paramIndices.Length];
                bool allPureInits = true;
                for (int k = 0; k < paramIndices.Length; k++)
                {
                    XmlPropertyInfo propInfo = info.PropertyArray[paramIndices[k]];
                    if (propInfo.ClrProperty is not { SetMethod: { } sm } clrProp ||
                        !IsPureAutoPropertySetterOnOwner(ownerType, sm))
                    {
                        allPureInits = false;
                        break;
                    }
                    structInits[k] = clrProp;
                }
                if (allPureInits)
                {
                    ctor = null;
                    isImplicitStructDefault = true;
                    ctorParamCount = 0;
                    initializers = structInits;
                    return true;
                }
            }
            return false;
        }

        // Source-generated MetadataContext: `static __args => new T((P0)__args[0]!, ...) { Init = (Pi)__args[k]! }`
        Delegate rawCreator = info.UnwrappedCreateObjectWithArgs ?? creatorDel;
        if (!IsStatelessCompilerLambdaTarget(rawCreator.Target))
            return false;
        MethodInfo delMethod = rawCreator.Method;
        byte[]? il = delMethod.GetMethodBody()?.GetILAsByteArray();
        if (il is null || il.Length < 6) return false;
        Module module = delMethod.Module;

        byte argsArgOp = !delMethod.IsStatic ? (byte)0x03 : (byte)0x02;
        int i = 0;
        while (i < il.Length && il[i] == 0x00) i++;

        int parsedCtorArgs = 0;
        while (parsedCtorArgs < paramIndices.Length && i < il.Length && il[i] == argsArgOp)
        {
            Type expectedType = info.PropertyArray[paramIndices[parsedCtorArgs]].PropertyType;
            if (!TryConsumeArrayElementLoad(il, ref i, module, argsArgOp, parsedCtorArgs, expectedType))
                return false;
            parsedCtorArgs++;
            while (i < il.Length && il[i] == 0x00) i++;
        }

        if (i + 5 > il.Length || il[i++] != 0x73) // newobj
            return false;
        int ctorToken = BitConverter.ToInt32(il, i); i += 4;
        MethodBase? resolvedCtorBase;
        try { resolvedCtorBase = module.ResolveMethod(ctorToken); }
        catch { return false; }
        if (resolvedCtorBase is not ConstructorInfo resolvedCtor || resolvedCtor.DeclaringType != ownerType)
            return false;
        ParameterInfo[] resolvedParams = resolvedCtor.GetParameters();
        if (resolvedParams.Length != parsedCtorArgs)
            return false;
        for (int p = 0; p < resolvedParams.Length; p++)
        {
            if (resolvedParams[p].ParameterType.IsByRef || resolvedParams[p].ParameterType != info.PropertyArray[paramIndices[p]].PropertyType)
                return false;
        }
        if (!IsPureConstructor(resolvedCtor, new HashSet<MethodBase>(), allowParameters: true))
            return false;

        int initCount = paramIndices.Length - parsedCtorArgs;
        var parsedInits = initCount == 0 ? Array.Empty<PropertyInfo>() : new PropertyInfo[initCount];
        for (int k = 0; k < initCount; k++)
        {
            while (i < il.Length && il[i] == 0x00) i++;
            if (i >= il.Length || il[i++] != 0x25) // dup
                return false;
            int slotIndex = parsedCtorArgs + k;
            Type expectedType = info.PropertyArray[paramIndices[slotIndex]].PropertyType;
            if (!TryConsumeArrayElementLoad(il, ref i, module, argsArgOp, slotIndex, expectedType))
                return false;
            if (i + 5 > il.Length || (il[i] != 0x6F && il[i] != 0x28)) // callvirt or call
                return false;
            i++;
            int setToken = BitConverter.ToInt32(il, i); i += 4;
            MethodBase? setBase;
            try { setBase = module.ResolveMethod(setToken); }
            catch { return false; }
            if (setBase is not MethodInfo setMethod || setMethod.IsStatic || setMethod.ReturnType != typeof(void))
                return false;
            ParameterInfo[] setPars = setMethod.GetParameters();
            if (setPars.Length != 1 || setPars[0].ParameterType != expectedType ||
                setMethod.DeclaringType is null || !setMethod.DeclaringType.IsAssignableFrom(ownerType) ||
                !IsPureAutoPropertySetterOnOwner(ownerType, setMethod))
            {
                return false;
            }
            PropertyInfo? prop = FindPropertyBySetter(ownerType, setMethod);
            if (prop is null) return false;
            parsedInits[k] = prop;
        }

        while (i < il.Length && il[i] == 0x00) i++;
        // Roslyn may store & reload a temp local around object initializer (`stloc.0; ldloc.0; ret`).
        if (i + 2 <= il.Length && il[i] == 0x0A && il[i + 1] == 0x06)
            i += 2;
        while (i < il.Length && il[i] == 0x00) i++;
        if (i + 1 != il.Length || il[i] != 0x2A) // ret
            return false;

        ctor = resolvedCtor;
        ctorParamCount = parsedCtorArgs;
        initializers = parsedInits;
        return true;
    }

    [RequiresUnreferencedCode("Runtime IL purity inspection requires unreferenced metadata.")]
    private static bool TryConsumeArrayElementLoad(
        byte[] il,
        ref int i,
        Module module,
        byte argsArgOp,
        int expectedIndex,
        Type expectedType)
    {
        if (i >= il.Length || il[i++] != argsArgOp) return false;
        if (!TryConsumeInt32Constant(il, ref i, out int actualIndex) || actualIndex != expectedIndex)
            return false;
        if (i >= il.Length || il[i++] != 0x9A) // ldelem.ref
            return false;
        if (i < il.Length && (il[i] == 0xA5 || il[i] == 0x74)) // unbox.any or castclass
        {
            if (i + 5 > il.Length) return false;
            i++;
            int typeToken = BitConverter.ToInt32(il, i); i += 4;
            try { if (module.ResolveType(typeToken) != expectedType) return false; }
            catch { return false; }
        }
        else if (expectedType != typeof(object))
        {
            return false;
        }
        return true;
    }

    private static bool TryConsumeInt32Constant(byte[] il, ref int i, out int value)
    {
        value = 0;
        if (i >= il.Length) return false;
        byte op = il[i++];
        if (op is >= 0x16 and <= 0x1E) // ldc.i4.0 .. ldc.i4.8
        {
            value = op - 0x16;
            return true;
        }
        if (op == 0x1F) // ldc.i4.s
        {
            if (i >= il.Length) return false;
            value = (sbyte)il[i++];
            return true;
        }
        if (op == 0x20) // ldc.i4
        {
            if (i + 4 > il.Length) return false;
            value = BitConverter.ToInt32(il, i);
            i += 4;
            return true;
        }
        return false;
    }

    /// <summary>
    /// Verifies that <paramref name="ctor"/> contains only side-effect-free field/auto-property initialization
    /// (no arbitrary calls, static writes, branches, or throws) so discarding a partially-read instance on
    /// fallback never violates the single-execution invariant.
    /// </summary>
    [RequiresUnreferencedCode("Runtime IL purity inspection requires unreferenced metadata.")]
    private static bool IsPureConstructor(ConstructorInfo ctor, HashSet<MethodBase> ctorVisiting, bool allowParameters = false)
    {
        Type? ownerType = ctor.DeclaringType;
        if (ownerType is null || !ctorVisiting.Add(ctor)) return false;
        try
        {
            MethodBody? body = ctor.GetMethodBody();
            byte[]? il = body?.GetILAsByteArray();
            if (il is null || il.Length == 0) return false;
            Module module = ctor.Module;
            Type[] typeArgs = ownerType.IsGenericType ? ownerType.GetGenericArguments() : Type.EmptyTypes;

            int i = 0;
            while (i < il.Length)
            {
                byte op = il[i++];
                switch (op)
                {
                    case 0x00: // nop
                    case 0x02: // ldarg.0
                    case 0x06: // ldloc.0
                    case 0x07: // ldloc.1
                    case 0x08: // ldloc.2
                    case 0x09: // ldloc.3
                    case 0x0A: // stloc.0
                    case 0x0B: // stloc.1
                    case 0x0C: // stloc.2
                    case 0x0D: // stloc.3
                    case 0x14: // ldnull
                    case 0x15: // ldc.i4.m1
                    case 0x16: // ldc.i4.0
                    case 0x17: // ldc.i4.1
                    case 0x18: // ldc.i4.2
                    case 0x19: // ldc.i4.3
                    case 0x1A: // ldc.i4.4
                    case 0x1B: // ldc.i4.5
                    case 0x1C: // ldc.i4.6
                    case 0x1D: // ldc.i4.7
                    case 0x1E: // ldc.i4.8
                    case 0x25: // dup
                    case 0x26: // pop
                    case 0x2A: // ret
                    case 0x6A: // conv.i8
                    case 0x6B: // conv.r4
                    case 0x6C: // conv.r8
                    case 0x6E: // conv.u8
                    case 0x76: // conv.r.un
                        break;

                    case 0x03: // ldarg.1
                    case 0x04: // ldarg.2
                    case 0x05: // ldarg.3
                        if (!allowParameters) return false;
                        break;

                    case 0x0E: // ldarg.s
                        if (!allowParameters || i >= il.Length) return false;
                        i += 1;
                        break;

                    case 0x11: // ldloc.s
                    case 0x12: // ldloca.s
                    case 0x13: // stloc.s
                    case 0x1F: // ldc.i4.s
                        i += 1;
                        break;

                    case 0x20: // ldc.i4
                    case 0x22: // ldc.r4
                    case 0x72: // ldstr
                    case 0x8D: // newarr
                        i += 4;
                        break;

                    case 0x21: // ldc.i8
                    case 0x23: // ldc.r8
                        i += 8;
                        break;

                    case 0x7C: // ldflda
                    case 0x7D: // stfld
                    {
                        if (i + 4 > il.Length) return false;
                        int token = BitConverter.ToInt32(il, i);
                        i += 4;
                        FieldInfo? field = ResolveFieldSafe(module, token, typeArgs);
                        if (field is null || field.DeclaringType != ownerType) return false;
                        break;
                    }

                    case 0x7E: // ldsfld
                    {
                        if (i + 4 > il.Length) return false;
                        int token = BitConverter.ToInt32(il, i);
                        i += 4;
                        FieldInfo? field = ResolveFieldSafe(module, token, typeArgs);
                        if (field is null || !field.IsInitOnly) return false;
                        Type? dt = field.DeclaringType;
                        if (dt is null) return false;
                        if (dt == typeof(string) || dt == typeof(XmlQualifiedName) || dt == typeof(IPAddress) || IsPureValueOrScalarType(dt)) break;
                        if (dt.IsGenericType &&
                            (dt.GetGenericTypeDefinition() == typeof(ImmutableArray<>) ||
                             dt.GetGenericTypeDefinition() == typeof(ImmutableDictionary<,>)) &&
                            string.Equals(field.Name, "Empty", StringComparison.Ordinal))
                        {
                            break;
                        }
                        return false;
                    }

                    case 0x28: // call
                    {
                        if (i + 4 > il.Length) return false;
                        int token = BitConverter.ToInt32(il, i);
                        i += 4;
                        MethodBase? target = ResolveMethodSafe(module, token, typeArgs);
                        if (target is null) return false;
                        if (target is ConstructorInfo baseOrStructCtor)
                        {
                            if (baseOrStructCtor.DeclaringType == typeof(object)) break;
                            if (baseOrStructCtor.DeclaringType is { } cdt && IsPureValueOrScalarType(cdt)) break;
                            if (baseOrStructCtor.DeclaringType == ownerType.BaseType &&
                                (allowParameters || baseOrStructCtor.GetParameters().Length == 0) &&
                                IsPureConstructor(baseOrStructCtor, ctorVisiting, allowParameters))
                            {
                                break;
                            }
                            if ((baseOrStructCtor.DeclaringType == ownerType ||
                                 (baseOrStructCtor.DeclaringType is { IsValueType: true } nestedStructType && XmlTypeInfo.IsSupportedStructType(nestedStructType))) &&
                                IsPureConstructor(baseOrStructCtor, ctorVisiting, allowParameters: true))
                            {
                                break;
                            }
                            return false;
                        }
                        if (target is MethodInfo setterCandidate && !setterCandidate.IsStatic &&
                            setterCandidate.ReturnType == typeof(void) && setterCandidate.DeclaringType == ownerType &&
                            IsPureAutoPropertySetterOnOwner(ownerType, setterCandidate))
                        {
                            break;
                        }
                        if (target.DeclaringType == typeof(Array) && string.Equals(target.Name, nameof(Array.Empty), StringComparison.Ordinal))
                            break;
                        if (target.DeclaringType == typeof(System.Collections.Immutable.ImmutableArray) &&
                            string.Equals(target.Name, nameof(System.Collections.Immutable.ImmutableArray.Create), StringComparison.Ordinal) &&
                            target.GetParameters().Length == 0)
                        {
                            break;
                        }
                        if (target.DeclaringType == typeof(System.Runtime.InteropServices.ImmutableCollectionsMarshal) &&
                            string.Equals(target.Name, nameof(System.Runtime.InteropServices.ImmutableCollectionsMarshal.AsImmutableArray), StringComparison.Ordinal))
                        {
                            break;
                        }
                        if (target.DeclaringType is { IsGenericType: true } gdt &&
                            (gdt.GetGenericTypeDefinition() == typeof(Memory<>) ||
                             gdt.GetGenericTypeDefinition() == typeof(ReadOnlyMemory<>) ||
                             gdt.GetGenericTypeDefinition() == typeof(FrozenSet<>) ||
                             gdt.GetGenericTypeDefinition() == typeof(FrozenDictionary<,>) ||
                             gdt.GetGenericTypeDefinition() == typeof(ReadOnlyCollection<>)) &&
                            string.Equals(target.Name, "get_Empty", StringComparison.Ordinal))
                            break;
                        if (target.DeclaringType == typeof(StringComparer) &&
                            (string.Equals(target.Name, "get_Ordinal", StringComparison.Ordinal) ||
                             string.Equals(target.Name, "get_OrdinalIgnoreCase", StringComparison.Ordinal)))
                            break;
                        if ((target.DeclaringType == typeof(CultureInfo) && string.Equals(target.Name, "get_InvariantCulture", StringComparison.Ordinal)) ||
                            (target.DeclaringType == typeof(TimeZoneInfo) && string.Equals(target.Name, "get_Utc", StringComparison.Ordinal)) ||
                            (target.DeclaringType == typeof(BigInteger) && string.Equals(target.Name, "get_Zero", StringComparison.Ordinal)))
                            break;
                        return false;
                    }

                    case 0x73: // newobj
                    {
                        if (i + 4 > il.Length) return false;
                        int token = BitConverter.ToInt32(il, i);
                        i += 4;
                        MethodBase? target = ResolveMethodSafe(module, token, typeArgs);
                        if (target is not ConstructorInfo targetCtor) return false;
                        Type? dt = targetCtor.DeclaringType;
                        if (dt is null) return false;
                        if (dt.IsGenericType)
                        {
                            Type gDef = dt.GetGenericTypeDefinition();
                            if (gDef == typeof(List<>)) break;
                            if ((gDef == typeof(Collection<>) || gDef == typeof(HashSet<>)) &&
                                targetCtor.GetParameters().Length == 0)
                            {
                                break;
                            }
                            if (gDef == typeof(Dictionary<,>))
                            {
                                ParameterInfo[] dictCtorPars = targetCtor.GetParameters();
                                if (dictCtorPars.Length == 0 ||
                                    (dictCtorPars.Length == 1 && dictCtorPars[0].ParameterType == typeof(IEqualityComparer<string>)))
                                {
                                    break;
                                }
                            }
                        }
                        if (IsPureValueOrScalarType(dt) || dt == typeof(Version)) break;
                        if (dt.IsClass && targetCtor.GetParameters().Length == 0 && IsPureConstructor(targetCtor, ctorVisiting))
                            break;
                        if (dt.IsValueType && XmlTypeInfo.IsSupportedStructType(dt) && IsPureConstructor(targetCtor, ctorVisiting, allowParameters: true))
                            break;
                        return false;
                    }

                    case 0xFE: // two-byte prefix
                    {
                        if (i >= il.Length) return false;
                        byte op2 = il[i++];
                        if (op2 == 0x15) // initobj
                        {
                            i += 4;
                            break;
                        }
                        return false;
                    }

                    default:
                        return false;
                }
            }
            return i == il.Length;
        }
        finally
        {
            ctorVisiting.Remove(ctor);
        }
    }

    private static bool IsPureValueOrScalarType(Type dt)
    {
        if (dt.IsGenericType)
        {
            Type gtd = dt.GetGenericTypeDefinition();
            return gtd == typeof(Memory<>) || gtd == typeof(ReadOnlyMemory<>) || gtd == typeof(ArraySegment<>) || gtd == typeof(Nullable<>);
        }
        return dt == typeof(decimal) ||
               dt == typeof(DateTime) ||
               dt == typeof(DateTimeOffset) ||
               dt == typeof(DateOnly) ||
               dt == typeof(TimeOnly) ||
               dt == typeof(TimeSpan) ||
               dt == typeof(Guid) ||
               dt == typeof(XmlHexBinary) ||
               dt == typeof(Int128) ||
               dt == typeof(UInt128) ||
               dt == typeof(Half) ||
               dt == typeof(BigInteger) ||
               dt == typeof(Rune) ||
               dt == typeof(IPNetwork) ||
               dt == typeof(Complex) ||
               dt == typeof(XmlExpandedName) ||
               Platform.NumericCompat.IsExtendedNumeric(dt);
    }

    [RequiresUnreferencedCode("Runtime IL purity inspection requires unreferenced metadata.")]
    private static MethodBase? ResolveMethodSafe(Module module, int token, Type[] typeArgs)
    {
        try { return module.ResolveMethod(token, typeArgs, Type.EmptyTypes); }
        catch { return null; }
    }

    [RequiresUnreferencedCode("Runtime IL purity inspection requires unreferenced metadata.")]
    private static FieldInfo? ResolveFieldSafe(Module module, int token, Type[] typeArgs)
    {
        try { return module.ResolveField(token, typeArgs, Type.EmptyTypes); }
        catch { return null; }
    }
}
