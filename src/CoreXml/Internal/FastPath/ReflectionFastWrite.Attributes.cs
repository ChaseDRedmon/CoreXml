using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using CoreXml.Serialization.Metadata;

namespace CoreXml.Internal;

internal static partial class ReflectionFastWrite
{
    internal delegate void AttributeWriter(object instance, byte[] prefix, ref FastUtf8Buffer output, bool ignoreDefault);

    // The ordinary metadata delegate returns object. For a direct value-type attribute
    // bind the same accessor once, so repeated primitive wrappers need no boxes.
    [RequiresDynamicCode("Binds a closed getter for a known non-nullable value type.")]
    [RequiresUnreferencedCode("Reads the direct property getter from XML metadata.")]
    private static AttributeWriter? TryCreateAttributeWriter(Type owner, XmlPropertyInfo member, PropertyInfo? autoProperty)
    {
        MethodInfo? getter = autoProperty?.GetMethod;
        if (member.ClrProperty is null)
        {
            // A handwritten context may compute a value or multicast delegates. Only
            // recognize the exact cast / callvirt / box / ret sequence for generated code.
            MethodInfo method = member.Get.Method;
            if (method.DeclaringType is null || method.IsStatic != (member.Get.Target is null) ||
                !method.DeclaringType.IsDefined(typeof(CompilerGeneratedAttribute), false) ||
                member.Get.GetInvocationList().Length != 1)
                return null;

            getter = TryExtractDirectAutoGetter(method, owner, member.PropertyType, valueAttribute: true);
        }

        if (getter is not { IsPublic: true, IsStatic: false, DeclaringType: { } declaring } ||
            !getter.IsDefined(typeof(CompilerGeneratedAttribute), false) || getter.ReturnType != member.PropertyType ||
            !declaring.IsClass || !declaring.IsAssignableFrom(owner) || getter.IsVirtual && !getter.IsFinal)
            return null;

        var bind = typeof(ReflectionFastWrite)
            .GetMethod(nameof(BindAttributeWriter), BindingFlags.Static | BindingFlags.NonPublic)!
            .MakeGenericMethod(declaring, member.PropertyType)
            .CreateDelegate<Func<MethodInfo, AttributeWriter>>();
        return bind(getter);
    }

    private static AttributeWriter BindAttributeWriter<TOwner, T>(MethodInfo method)
        where TOwner : class where T : struct
    {
        var read = method.CreateDelegate<Func<TOwner, T>>();
        return (object instance, byte[] prefix, ref FastUtf8Buffer output, bool ignoreDefault) =>
        {
            T value = read((TOwner)instance);
            if (ignoreDefault && EqualityComparer<T>.Default.Equals(value, default)) return;

            output.WriteBytes(prefix);
            // T is a closed value type here. The JIT folds the type checks and
            // eliminates each box/unbox pair, retaining the regular wire formatter.
            if (typeof(T) == typeof(bool)) output.Write((bool)(object)value ? "true"u8 : "false"u8);
            else if (typeof(T) == typeof(byte)) output.WriteFormat((byte)(object)value);
            else if (typeof(T) == typeof(sbyte)) output.WriteFormat((sbyte)(object)value);
            else if (typeof(T) == typeof(short)) output.WriteFormat((short)(object)value);
            else if (typeof(T) == typeof(ushort)) output.WriteFormat((ushort)(object)value);
            else if (typeof(T) == typeof(int)) output.WriteFormat((int)(object)value);
            else if (typeof(T) == typeof(uint)) output.WriteFormat((uint)(object)value);
            else if (typeof(T) == typeof(long)) output.WriteFormat((long)(object)value);
            else if (typeof(T) == typeof(ulong)) output.WriteFormat((ulong)(object)value);
            else if (typeof(T) == typeof(float)) output.WriteFormat((float)(object)value);
            else if (typeof(T) == typeof(double)) output.WriteFormat((double)(object)value);
            else if (typeof(T) == typeof(decimal)) output.WriteFormat((decimal)(object)value);
            else if (typeof(T) == typeof(Guid)) output.WriteFormat((Guid)(object)value);
            else if (typeof(T) == typeof(DateTime)) output.WriteFormat((DateTime)(object)value);
            else if (typeof(T) == typeof(DateTimeOffset)) output.WriteFormat((DateTimeOffset)(object)value);
            else if (typeof(T) == typeof(TimeSpan)) output.WriteFormat((TimeSpan)(object)value);
            else if (typeof(T).IsEnum) Scalar.WriteFastEnumUtf8(ref output, value);
            else throw new InvalidOperationException("Unsupported XML attribute scalar.");
            output.WriteByte((byte)'"');
        };
    }
}
