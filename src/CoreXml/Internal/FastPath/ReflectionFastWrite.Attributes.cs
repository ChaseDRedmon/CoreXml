using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using CoreXml.Internal.Platform;
using CoreXml.Serialization.Metadata;

namespace CoreXml.Internal;

internal static partial class ReflectionFastWrite
{
    internal delegate void AttributeWriter(object instance, byte[] prefix, ref FastUtf8Buffer output, bool ignoreDefault);

    // The ordinary metadata delegate returns object. For a direct value-type attribute
    // bind the same accessor once, so repeated primitive wrappers need no boxes.
    [RequiresDynamicCode("Binds a closed getter for a known non-nullable value type.")]
    [RequiresUnreferencedCode("Reads the direct property getter from XML metadata.")]
    private static AttributeWriter? TryCreateAttributeWriter(Type owner, XmlPropertyInfo member, PropertyInfo? autoProperty, bool useDataContractEnums)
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
            .CreateDelegate<Func<MethodInfo, bool, AttributeWriter>>();
        return bind(getter, useDataContractEnums);
    }

    private static AttributeWriter BindAttributeWriter<TOwner, T>(MethodInfo method, bool useDataContractEnums)
        where TOwner : class where T : struct
    {
        var read = method.CreateDelegate<Func<TOwner, T>>();
        return (object instance, byte[] prefix, ref FastUtf8Buffer output, bool ignoreDefault) =>
        {
            T value = read((TOwner)instance);
            if (ignoreDefault)
            {
                bool isDef = typeof(T).IsEnum && useDataContractEnums
                    ? DataContractFastEnum.IsDefault(value)
                    : typeof(T) == typeof(Half)
                        ? (Half)(object)value == default(Half)
                        : NumericCompat.IsExtendedNumeric(typeof(T))
                            ? NumericCompat.IsDefaultValue(value)
                            : EqualityComparer<T>.Default.Equals(value, default);
                if (isDef) return;
            }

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
            else if (typeof(T) == typeof(char)) output.WriteFormat((char)(object)value);
            else if (typeof(T) == typeof(Half)) output.WriteFormat((Half)(object)value);
            else if (typeof(T) == typeof(Int128)) output.WriteFormat((Int128)(object)value);
            else if (typeof(T) == typeof(UInt128)) output.WriteFormat((UInt128)(object)value);
            else if (typeof(T) == typeof(DateOnly)) output.WriteFormat((DateOnly)(object)value);
            else if (typeof(T) == typeof(TimeOnly)) output.WriteFormat((TimeOnly)(object)value);
            else if (typeof(T) == typeof(XmlHexBinary)) output.WriteHex(((XmlHexBinary)(object)value).Bytes);
            else if (typeof(T) == typeof(Memory<byte>)) output.WriteBase64((ReadOnlyMemory<byte>)(Memory<byte>)(object)value);
            else if (typeof(T) == typeof(ReadOnlyMemory<byte>)) output.WriteBase64((ReadOnlyMemory<byte>)(object)value);
            else if (typeof(T).IsEnum)
            {
                if (useDataContractEnums)
                    DataContractFastEnum.WriteUtf8(ref output, value, isAttribute: true);
                else
                    Scalar.WriteAllEnumUtf8(ref output, value, isAttribute: true);
            }
            else if (!NumericCompat.TryWriteUtf8(ref output, value))
            {
                throw new InvalidOperationException("Unsupported XML attribute scalar.");
            }
            output.WriteByte((byte)'"');
        };
    }
}
