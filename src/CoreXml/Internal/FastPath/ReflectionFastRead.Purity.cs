using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using CoreXml.Serialization.Metadata;

namespace CoreXml.Internal;

internal static partial class ReflectionFastRead
{
    // -------------------------------------------------------------------------
    // Runtime Purity Verification (Single-Execution Invariant)
    // -------------------------------------------------------------------------

    [RequiresUnreferencedCode("Runtime IL purity inspection requires unreferenced metadata.")]
    private static bool IsDirectConstructorDelegate(Func<object> del, ConstructorInfo expectedCtor)
    {
        // ReflectionXmlTypeInfoResolver owns its own internal Activator/NewExpression factory.
        Type? decl = del.Method.DeclaringType;
        if (decl is not null && decl.Assembly == typeof(ReflectionFastRead).Assembly)
            return true;
        // For generated contexts (e.g. MetadataContext), verify the delegate IL is strictly `static () => new T()`
        // so a hand-written XmlSerializerContext custom factory with side effects can never be bypassed or double-run.
        if (del.Target is not null) return false;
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
        return i + 1 == il.Length && il[i] == 0x2A; // ret
    }

    [RequiresUnreferencedCode("Runtime IL purity inspection requires unreferenced metadata.")]
    private static PropertyInfo? ResolvePureAutoSetter(Type ownerType, XmlPropertyInfo p)
    {
        if (p.ClrProperty is { SetMethod: { } sm } direct)
        {
            return sm.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false) ? direct : null;
        }
        // For source-generated MetadataContext (no ClrProperty), extract the exact target setter MethodInfo
        // directly from the static delegate's IL (`static (o, v) => ((T)o).Prop = (P)v!`) so hand-written
        // XmlSerializerContext custom lambdas and [XmlIgnore]/shadowed properties can never be bypassed.
        if (p.Set is null || p.Set.Target is not null) return null;
        MethodInfo? calledSetter = TryExtractDirectAutoSetter(p.Set.Method, ownerType, p.PropertyType);
        if (calledSetter is null || !calledSetter.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false))
            return null;
        foreach (PropertyInfo candidate in ownerType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (candidate.SetMethod == calledSetter)
                return candidate;
        }
        return null;
    }

    [RequiresUnreferencedCode("Runtime IL purity inspection requires unreferenced metadata.")]
    private static MethodInfo? TryExtractDirectAutoSetter(MethodInfo delMethod, Type ownerType, Type propType)
    {
        byte[]? il = delMethod.GetMethodBody()?.GetILAsByteArray();
        if (il is null || il.Length < 12) return null;
        Module module = delMethod.Module;
        int i = 0;
        while (i < il.Length && il[i] == 0x00) i++; // nop
        if (i >= il.Length || il[i++] != 0x02) return null; // ldarg.0
        if (i + 5 > il.Length || il[i++] != 0x74) return null; // castclass T
        int castToken = BitConverter.ToInt32(il, i); i += 4;
        try { if (module.ResolveType(castToken) != ownerType) return null; }
        catch { return null; }
        if (i >= il.Length || il[i++] != 0x03) return null; // ldarg.1
        // Expect unbox.any (0xA5) for value types or castclass (0x74) for reference types (omitted only if propType == typeof(object))
        if (i < il.Length && (il[i] == 0xA5 || il[i] == 0x74))
        {
            if (i + 5 > il.Length) return null;
            i++;
            int valToken = BitConverter.ToInt32(il, i); i += 4;
            try { if (module.ResolveType(valToken) != propType) return null; }
            catch { return null; }
        }
        else if (propType != typeof(object))
        {
            return null;
        }
        if (i + 5 > il.Length || (il[i] != 0x6F && il[i] != 0x28)) return null; // callvirt or call
        i++;
        int callToken = BitConverter.ToInt32(il, i); i += 4;
        MethodBase? target;
        try { target = module.ResolveMethod(callToken); }
        catch { return null; }
        if (target is not MethodInfo setter || setter.IsStatic || setter.ReturnType != typeof(void))
            return null;
        ParameterInfo[] pars = setter.GetParameters();
        if (pars.Length != 1 || pars[0].ParameterType != propType || setter.DeclaringType is null || !setter.DeclaringType.IsAssignableFrom(ownerType))
            return null;
        while (i < il.Length && il[i] == 0x00) i++; // nop
        if (i + 1 != il.Length || il[i] != 0x2A) return null; // ret
        return setter;
    }

    /// <summary>
    /// Verifies that <paramref name="ctor"/> contains only side-effect-free field/auto-property initialization
    /// (no arbitrary calls, static writes, branches, or throws) so discarding a partially-read instance on
    /// fallback never violates the single-execution invariant.
    /// </summary>
    [RequiresUnreferencedCode("Runtime IL purity inspection requires unreferenced metadata.")]
    private static bool IsPureConstructor(ConstructorInfo ctor, HashSet<Type> ctorVisiting)
    {
        Type? ownerType = ctor.DeclaringType;
        if (ownerType is null || !ctorVisiting.Add(ownerType)) return false;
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
                        if (dt is null || (dt != typeof(string) && !IsPureValueOrScalarType(dt)))
                            return false;
                        break;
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
                            if (baseOrStructCtor.DeclaringType == ownerType.BaseType && baseOrStructCtor.GetParameters().Length == 0 &&
                                IsPureConstructor(baseOrStructCtor, ctorVisiting))
                                break;
                            return false;
                        }
                        if (target.DeclaringType == typeof(Array) && string.Equals(target.Name, nameof(Array.Empty), StringComparison.Ordinal))
                            break;
                        if (target.DeclaringType is { IsGenericType: true } gdt &&
                            (gdt.GetGenericTypeDefinition() == typeof(Memory<>) || gdt.GetGenericTypeDefinition() == typeof(ReadOnlyMemory<>)) &&
                            string.Equals(target.Name, "get_Empty", StringComparison.Ordinal))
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
                        if (dt.IsGenericType && dt.GetGenericTypeDefinition() == typeof(List<>)) break;
                        if (IsPureValueOrScalarType(dt) || dt == typeof(Version)) break;
                        if (dt.IsClass && targetCtor.GetParameters().Length == 0 && IsPureConstructor(targetCtor, ctorVisiting))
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
            ctorVisiting.Remove(ownerType);
        }
    }

    private static bool IsPureValueOrScalarType(Type dt)
    {
        if (dt.IsGenericType)
        {
            Type gtd = dt.GetGenericTypeDefinition();
            return gtd == typeof(Memory<>) || gtd == typeof(ReadOnlyMemory<>) || gtd == typeof(Nullable<>);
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
