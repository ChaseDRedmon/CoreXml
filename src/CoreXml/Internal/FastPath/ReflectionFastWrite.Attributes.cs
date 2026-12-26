using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Numerics;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Text;
using CoreXml.Internal.Platform;

namespace CoreXml.Internal;

internal static partial class ReflectionFastWrite
{
    internal delegate void AttributeWriter(object instance, byte[] prefix, ref FastUtf8Buffer output, bool ignoreDefault);
    internal delegate bool TextContentWriter(object instance, ref FastUtf8Buffer output);

    [RequiresDynamicCode("Binds a closed getter for a known attribute scalar type.")]
    [RequiresUnreferencedCode("Reads the direct property getter or field from XML metadata.")]
    private static AttributeWriter? TryCreateAttributeWriter(
        Type owner,
        PropertyInfo? autoProperty,
        FieldInfo? clrField,
        Type memberType,
        Type actualType,
        bool isNullableValueType,
        FastMemberIgnoreMode ignoreMode)
    {
        if (!owner.IsClass || (autoProperty?.GetMethod is null && clrField is null))
            return null;

        if (ignoreMode == FastMemberIgnoreMode.AlwaysOmit)
            return static (object _, byte[] _, ref FastUtf8Buffer _, bool _) => { };

        if (memberType == typeof(string))
        {
            var bindStr = typeof(ReflectionFastWrite)
                .GetMethod(nameof(BindStringAttributeWriter), BindingFlags.Static | BindingFlags.NonPublic)!
                .MakeGenericMethod(owner)
                .CreateDelegate<Func<PropertyInfo?, FieldInfo?, AttributeWriter>>();
            return bindStr(autoProperty, clrField);
        }

        if (isNullableValueType)
        {
            var bindNullable = typeof(ReflectionFastWrite)
                .GetMethod(nameof(BindNullableAttributeWriter), BindingFlags.Static | BindingFlags.NonPublic)!
                .MakeGenericMethod(owner, actualType)
                .CreateDelegate<Func<PropertyInfo?, FieldInfo?, AttributeWriter>>();
            return bindNullable(autoProperty, clrField);
        }

        if (memberType.IsValueType)
        {
            var bindVal = typeof(ReflectionFastWrite)
                .GetMethod(nameof(BindValueAttributeWriter), BindingFlags.Static | BindingFlags.NonPublic)!
                .MakeGenericMethod(owner, memberType)
                .CreateDelegate<Func<PropertyInfo?, FieldInfo?, FastMemberIgnoreMode, AttributeWriter>>();
            return bindVal(autoProperty, clrField, ignoreMode);
        }

        return null;
    }

    [RequiresDynamicCode("Binds a closed getter for a known XML text scalar type.")]
    [RequiresUnreferencedCode("Reads the direct property getter or field from XML metadata.")]
    private static TextContentWriter? TryCreateTextWriter(
        Type owner,
        PropertyInfo? autoProperty,
        FieldInfo? clrField,
        Type memberType,
        Type actualType,
        bool isNullableValueType,
        string name,
        bool isRequired,
        FastMemberIgnoreMode ignoreMode)
    {
        if (!owner.IsClass || (autoProperty?.GetMethod is null && clrField is null))
            return null;

        if (ignoreMode == FastMemberIgnoreMode.AlwaysOmit)
        {
            return static (object _, ref FastUtf8Buffer output) =>
            {
                output.Write(" />"u8);
                return false;
            };
        }

        if (memberType == typeof(string))
        {
            var bindStr = typeof(ReflectionFastWrite)
                .GetMethod(nameof(BindStringTextWriter), BindingFlags.Static | BindingFlags.NonPublic)!
                .MakeGenericMethod(owner)
                .CreateDelegate<Func<PropertyInfo?, FieldInfo?, string, TextContentWriter>>();
            return bindStr(autoProperty, clrField, name);
        }

        if (isNullableValueType)
        {
            var bindNullable = typeof(ReflectionFastWrite)
                .GetMethod(nameof(BindNullableTextWriter), BindingFlags.Static | BindingFlags.NonPublic)!
                .MakeGenericMethod(owner, actualType)
                .CreateDelegate<Func<PropertyInfo?, FieldInfo?, string, bool, TextContentWriter>>();
            return bindNullable(autoProperty, clrField, name, isRequired);
        }

        if (memberType.IsValueType)
        {
            var bindVal = typeof(ReflectionFastWrite)
                .GetMethod(nameof(BindValueTextWriter), BindingFlags.Static | BindingFlags.NonPublic)!
                .MakeGenericMethod(owner, memberType)
                .CreateDelegate<Func<PropertyInfo?, FieldInfo?, TextContentWriter>>();
            return bindVal(autoProperty, clrField);
        }

        return null;
    }

    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported at BuildPlan callsite; interpreted GetAttributeValue/WriteTextPropOrSelfClose handles AOT.")]
    private static Func<TOwner, T> CreateDirectMemberReader<TOwner, T>(PropertyInfo? autoProp, FieldInfo? clrField)
        where TOwner : class
    {
        if (autoProp?.GetMethod is { IsPublic: true, DeclaringType: { } dt } gm && dt == typeof(TOwner))
            return gm.CreateDelegate<Func<TOwner, T>>();

        var dm = new DynamicMethod(
            "StxDirectRead_" + (clrField?.Name ?? autoProp!.Name),
            typeof(T),
            [typeof(TOwner)],
            typeof(ReflectionFastWrite).Module,
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        if (clrField is not null)
            il.Emit(OpCodes.Ldfld, clrField);
        else
            il.Emit(OpCodes.Callvirt, autoProp!.GetMethod!);
        il.Emit(OpCodes.Ret);
        return dm.CreateDelegate<Func<TOwner, T>>();
    }

    private static AttributeWriter BindStringAttributeWriter<TOwner>(PropertyInfo? autoProp, FieldInfo? clrField)
        where TOwner : class
    {
        Func<TOwner, string?> read = CreateDirectMemberReader<TOwner, string?>(autoProp, clrField);
        return (object instance, byte[] prefix, ref FastUtf8Buffer output, bool _) =>
        {
            string? s = read((TOwner)instance);
            if (s is null) return;
            output.WriteBytes(prefix);
            if (s.Length != 0)
                FastXmlEscape.WriteValidatedAttribute(ref output, s);
            output.WriteByte((byte)'"');
        };
    }

    private static AttributeWriter BindNullableAttributeWriter<TOwner, T>(PropertyInfo? autoProp, FieldInfo? clrField)
        where TOwner : class where T : struct
    {
        Func<TOwner, T?> read = CreateDirectMemberReader<TOwner, T?>(autoProp, clrField);
        return (object instance, byte[] prefix, ref FastUtf8Buffer output, bool _) =>
        {
            T? nullable = read((TOwner)instance);
            if (!nullable.HasValue) return;
            output.WriteBytes(prefix);
            WriteUnboxedAttributeOrTextValue(ref output, nullable.Value, isAttribute: true);
            output.WriteByte((byte)'"');
        };
    }

    private static AttributeWriter BindValueAttributeWriter<TOwner, T>(PropertyInfo? autoProp, FieldInfo? clrField, FastMemberIgnoreMode ignoreMode)
        where TOwner : class where T : struct
    {
        Func<TOwner, T> read = CreateDirectMemberReader<TOwner, T>(autoProp, clrField);
        return (object instance, byte[] prefix, ref FastUtf8Buffer output, bool optIgnoreDefault) =>
        {
            T value = read((TOwner)instance);
            bool effIgnoreDefault = ignoreMode switch
            {
                FastMemberIgnoreMode.WhenWritingDefault => true,
                FastMemberIgnoreMode.InheritOptions => optIgnoreDefault,
                _ => false,
            };
            if (effIgnoreDefault && IsDefaultUnboxedValue(value))
                return;

            output.WriteBytes(prefix);
            WriteUnboxedAttributeOrTextValue(ref output, value, isAttribute: true);
            output.WriteByte((byte)'"');
        };
    }

    private static TextContentWriter BindStringTextWriter<TOwner>(PropertyInfo? autoProp, FieldInfo? clrField, string name)
        where TOwner : class
    {
        Func<TOwner, string?> read = CreateDirectMemberReader<TOwner, string?>(autoProp, clrField);
        return (object instance, ref FastUtf8Buffer output) =>
        {
            string? s = read((TOwner)instance);
            if (s is null)
                XmlThrowHelper.ThrowNullTextMember(name);
            output.WriteByte((byte)'>');
            if (s.Length != 0)
                FastXmlEscape.WriteValidatedText(ref output, s);
            return true;
        };
    }

    private static TextContentWriter BindValueTextWriter<TOwner, T>(PropertyInfo? autoProp, FieldInfo? clrField)
        where TOwner : class where T : struct
    {
        Func<TOwner, T> read = CreateDirectMemberReader<TOwner, T>(autoProp, clrField);
        return (object instance, ref FastUtf8Buffer output) =>
        {
            T value = read((TOwner)instance);
            output.WriteByte((byte)'>');
            WriteUnboxedAttributeOrTextValue(ref output, value, isAttribute: false);
            return true;
        };
    }

    private static TextContentWriter BindNullableTextWriter<TOwner, T>(PropertyInfo? autoProp, FieldInfo? clrField, string name, bool isRequired)
        where TOwner : class where T : struct
    {
        Func<TOwner, T?> read = CreateDirectMemberReader<TOwner, T?>(autoProp, clrField);
        return (object instance, ref FastUtf8Buffer output) =>
        {
            T? nullable = read((TOwner)instance);
            if (!nullable.HasValue)
            {
                if (isRequired)
                    XmlThrowHelper.ThrowNullTextMember(name);
                output.Write(" />"u8);
                return false;
            }
            output.WriteByte((byte)'>');
            int bodyPos = output.Length;
            WriteUnboxedAttributeOrTextValue(ref output, nullable.Value, isAttribute: false);
            if (output.Length == bodyPos)
                ThrowHelper.ThrowXmlProcessingException($"Empty nullable text '{name}' would read as null; use an element member.");
            return true;
        };
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsDefaultUnboxedValue<T>(T value) where T : struct
    {
        if (typeof(T) == typeof(Half))
            return (Half)(object)value == default(Half);
        if (typeof(T) == typeof(BigInteger))
            return ((BigInteger)(object)value).IsZero;
        if (typeof(T) == typeof(Rune))
            return ((Rune)(object)value).Value == 0;
        if (typeof(T) == typeof(IPNetwork))
            return ((IPNetwork)(object)value).Equals(default);
        if (typeof(T) == typeof(Complex))
        {
            Complex cx = (Complex)(object)value;
            return cx.Real == 0.0 && cx.Imaginary == 0.0;
        }
        if (typeof(T) == typeof(ArraySegment<byte>))
            return ((ArraySegment<byte>)(object)value).Array is null;
        if (NumericCompat.IsExtendedNumeric(typeof(T)))
            return NumericCompat.IsDefaultValue(value);
        return EqualityComparer<T>.Default.Equals(value, default);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteUnboxedAttributeOrTextValue<T>(ref FastUtf8Buffer output, T value, bool isAttribute)
        where T : struct
    {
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
        else if (typeof(T) == typeof(BigInteger)) output.WriteFormat((BigInteger)(object)value);
        else if (typeof(T) == typeof(Rune)) output.WriteFormat((Rune)(object)value, isAttribute);
        else if (typeof(T) == typeof(IPNetwork)) output.WriteFormat((IPNetwork)(object)value);
        else if (typeof(T) == typeof(Complex)) output.WriteFormat((Complex)(object)value);
        else if (typeof(T) == typeof(ArraySegment<byte>)) output.WriteBase64((ArraySegment<byte>)(object)value);
        else if (typeof(T).IsEnum) Scalar.WriteAllEnumUtf8(ref output, value, isAttribute);
        else if (!NumericCompat.TryWriteUtf8(ref output, value))
            throw new InvalidOperationException("Unsupported XML attribute or text scalar.");
    }
}
