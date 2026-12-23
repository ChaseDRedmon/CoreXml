using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using System.Text;

namespace CoreXml.Internal;

internal static class DataContractFastEnum
{
    private static readonly SearchValues<byte> s_xmlSafeAscii = SearchValues.Create(
        " !#$%()*+,-./0123456789:;=?@ABCDEFGHIJKLMNOPQRSTUVWXYZ[\\]^_`abcdefghijklmnopqrstuvwxyz{|}~"u8);

    private static readonly ConcurrentDictionary<Type, Contract> s_contracts = new();

    internal static Contract GetContract(Type enumType) =>
        s_contracts.GetOrAdd(enumType, static t => new Contract(t));

    internal static bool IsEligible(Type enumType)
    {
        if (!enumType.IsEnum) return false;
        try
        {
            _ = GetContract(enumType);
            return true;
        }
        catch
        {
            return false;
        }
    }

    internal static bool IsDefault<T>(T value) where T : struct =>
        ToUInt64(value, Cache<T>.UnderlyingCode) == 0;

    internal static bool IsDefaultBoxed(Type enumType, object value) =>
        BoxedToUInt64(value, Type.GetTypeCode(enumType)) == 0;

    internal static void WriteUtf8<T>(ref FastUtf8Buffer sb, T value, bool isAttribute = false) where T : struct
    {
        Contract contract = Cache<T>.Instance;
        ulong raw = ToUInt64(value, Cache<T>.UnderlyingCode);
        if (contract.TryWriteBits(ref sb, raw, isAttribute))
            return;
        ThrowInvalidWrite(contract, value.ToString() ?? string.Empty);
    }

    internal static void WriteBoxedUtf8(ref FastUtf8Buffer sb, Type enumType, object value, bool isAttribute = false)
    {
        Contract contract = GetContract(enumType);
        ulong raw = BoxedToUInt64(value, contract.UnderlyingCode);
        if (contract.TryWriteBits(ref sb, raw, isAttribute))
            return;
        ThrowInvalidWrite(contract, value.ToString() ?? string.Empty);
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowInvalidWrite(Contract contract, string displayValue)
    {
        if (!contract.IsFlags)
            throw new XmlProcessingException($"Enum value '{displayValue}' is not a valid DataContract enum member of '{contract.EnumType}'.");
        throw new XmlProcessingException($"Flags enum value '{displayValue}' cannot be represented using DataContract enum members of '{contract.EnumType}'.");
    }

    internal static bool TryParseUtf8<T>(ReadOnlySpan<byte> rawUtf8, out T value) where T : struct
    {
        Contract contract = Cache<T>.Instance;
        if (!contract.TryParseBitsUtf8(rawUtf8, out ulong bits))
        {
            value = default;
            return false;
        }
        value = FromUInt64<T>(bits, Cache<T>.UnderlyingCode);
        return true;
    }

    internal static bool TryParseBoxedUtf8(ReadOnlySpan<byte> rawUtf8, Type enumType, [NotNullWhen(true)] out object? value)
    {
        Contract contract = GetContract(enumType);
        if (!contract.TryParseBitsUtf8(rawUtf8, out ulong bits))
        {
            value = null;
            return false;
        }
        value = contract.BoxBits(bits);
        return true;
    }

    internal static bool TryParseText<T>(string text, out T value) where T : struct
    {
        Contract contract = Cache<T>.Instance;
        if (!contract.TryParseBitsText(text, out ulong bits))
        {
            value = default;
            return false;
        }
        value = FromUInt64<T>(bits, Cache<T>.UnderlyingCode);
        return true;
    }

    internal static bool TryParseBoxedText(string text, Type enumType, [NotNullWhen(true)] out object? value)
    {
        Contract contract = GetContract(enumType);
        if (!contract.TryParseBitsText(text, out ulong bits))
        {
            value = null;
            return false;
        }
        value = contract.BoxBits(bits);
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong ToUInt64<T>(T value, TypeCode code) where T : struct => code switch
    {
        TypeCode.SByte => unchecked((ulong)(long)Unsafe.As<T, sbyte>(ref value)),
        TypeCode.Int16 => unchecked((ulong)(long)Unsafe.As<T, short>(ref value)),
        TypeCode.Int32 => unchecked((ulong)(long)Unsafe.As<T, int>(ref value)),
        TypeCode.Int64 => unchecked((ulong)Unsafe.As<T, long>(ref value)),
        TypeCode.Byte => Unsafe.As<T, byte>(ref value),
        TypeCode.UInt16 => Unsafe.As<T, ushort>(ref value),
        TypeCode.UInt32 => Unsafe.As<T, uint>(ref value),
        TypeCode.UInt64 => Unsafe.As<T, ulong>(ref value),
        _ => Convert.ToUInt64(value, CultureInfo.InvariantCulture)
    };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static T FromUInt64<T>(ulong bits, TypeCode code) where T : struct
    {
        switch (code)
        {
            case TypeCode.SByte: { sbyte v = unchecked((sbyte)(long)bits); return Unsafe.As<sbyte, T>(ref v); }
            case TypeCode.Int16: { short v = unchecked((short)(long)bits); return Unsafe.As<short, T>(ref v); }
            case TypeCode.Int32: { int v = unchecked((int)(long)bits); return Unsafe.As<int, T>(ref v); }
            case TypeCode.Int64: { long v = unchecked((long)bits); return Unsafe.As<long, T>(ref v); }
            case TypeCode.Byte: { byte v = (byte)bits; return Unsafe.As<byte, T>(ref v); }
            case TypeCode.UInt16: { ushort v = (ushort)bits; return Unsafe.As<ushort, T>(ref v); }
            case TypeCode.UInt32: { uint v = (uint)bits; return Unsafe.As<uint, T>(ref v); }
            case TypeCode.UInt64: { ulong v = bits; return Unsafe.As<ulong, T>(ref v); }
            default: return (T)Enum.ToObject(typeof(T), bits);
        }
    }

    private static ulong BoxedToUInt64(object value, TypeCode code) => code switch
    {
        TypeCode.SByte => unchecked((ulong)(long)(sbyte)value),
        TypeCode.Int16 => unchecked((ulong)(long)(short)value),
        TypeCode.Int32 => unchecked((ulong)(long)(int)value),
        TypeCode.Int64 => unchecked((ulong)(long)value),
        TypeCode.Byte => (byte)value,
        TypeCode.UInt16 => (ushort)value,
        TypeCode.UInt32 => (uint)value,
        TypeCode.UInt64 => (ulong)value,
        _ => Convert.ToUInt64(value, CultureInfo.InvariantCulture)
    };

    private static class Cache<T> where T : struct
    {
        internal static readonly Contract Instance = GetContract(typeof(T));
        internal static readonly TypeCode UnderlyingCode = Type.GetTypeCode(typeof(T));
    }

    internal sealed class Contract
    {
        internal readonly Type EnumType;
        internal readonly TypeCode UnderlyingCode;
        internal readonly bool IsFlags;
        internal readonly ulong[] RawBits;
        internal readonly string[] WireNames;
        internal readonly byte[][] WireUtf8;
        internal readonly byte[]?[] SafeAsciiUtf8;
        internal readonly object[] BoxedValues;
        internal readonly object ZeroBox;
        internal readonly int MaxFormattedUtf8Bytes;
        private readonly Dictionary<ulong, int> _bitsToIndex;
        private readonly Dictionary<string, ulong> _nameToBits;
        private readonly Dictionary<string, ulong>.AlternateLookup<ReadOnlySpan<char>> _spanLookup;

        [UnconditionalSuppressMessage("Trimming", "IL2070",
            Justification = "DataContract reflection fast paths run under reflection-enabled contracts where enum fields are preserved.")]
        internal Contract(Type enumType)
        {
            EnumType = enumType;
            UnderlyingCode = Type.GetTypeCode(enumType);
            bool isDataContract = enumType.IsDefined(typeof(DataContractAttribute), inherit: false);
            IsFlags = enumType.IsDefined(typeof(FlagsAttribute), inherit: false);

            var rawBits = new List<ulong>(16);
            var wireNames = new List<string>(16);
            var wireUtf8 = new List<byte[]>(16);
            var safeAscii = new List<byte[]?>(16);
            var boxedValues = new List<object>(16);
            _bitsToIndex = new Dictionary<ulong, int>();
            _nameToBits = new Dictionary<string, ulong>(StringComparer.Ordinal);

            foreach (FieldInfo field in enumType.GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                if (!field.IsLiteral) continue;
                EnumMemberAttribute? attr = field.GetCustomAttribute<EnumMemberAttribute>(inherit: false);
                if (isDataContract && attr is null)
                    continue;

                string wireName = attr?.IsValueSetExplicitly == true && attr.Value is not null
                    ? attr.Value
                    : field.Name;
                object boxed = field.GetValue(null)!;
                ulong bits = BoxedToUInt64(boxed, UnderlyingCode);
                byte[] utf8 = Encoding.UTF8.GetBytes(wireName);

                int idx = rawBits.Count;
                rawBits.Add(bits);
                wireNames.Add(wireName);
                wireUtf8.Add(utf8);
                safeAscii.Add(!utf8.AsSpan().ContainsAnyExcept(s_xmlSafeAscii) ? utf8 : null);
                boxedValues.Add(boxed);

                _bitsToIndex.TryAdd(bits, idx);
                _nameToBits.TryAdd(wireName, bits);
            }

            RawBits = rawBits.ToArray();
            WireNames = wireNames.ToArray();
            WireUtf8 = wireUtf8.ToArray();
            SafeAsciiUtf8 = safeAscii.ToArray();
            BoxedValues = boxedValues.ToArray();
            ZeroBox = BoxBitsCore(enumType, UnderlyingCode, 0);
            _spanLookup = _nameToBits.GetAlternateLookup<ReadOnlySpan<char>>();

            long maxBytes = 0;
            for (int i = 0; i < WireNames.Length; i++)
            {
                long memberBound = SafeAsciiUtf8[i] is { } s ? s.Length : (long)WireNames[i].Length * 6;
                if (IsFlags)
                    maxBytes += memberBound + 1;
                else if (memberBound > maxBytes)
                    maxBytes = memberBound;
            }
            MaxFormattedUtf8Bytes = (int)Math.Min(maxBytes, int.MaxValue / 2);
        }

        internal object BoxBits(ulong bits)
        {
            if (_bitsToIndex.TryGetValue(bits, out int idx))
                return BoxedValues[idx];
            if (bits == 0)
                return ZeroBox;
            return BoxBitsCore(EnumType, UnderlyingCode, bits);
        }

        private static object BoxBitsCore(Type enumType, TypeCode code, ulong bits) => code switch
        {
            TypeCode.SByte => Enum.ToObject(enumType, unchecked((sbyte)(long)bits)),
            TypeCode.Int16 => Enum.ToObject(enumType, unchecked((short)(long)bits)),
            TypeCode.Int32 => Enum.ToObject(enumType, unchecked((int)(long)bits)),
            TypeCode.Int64 => Enum.ToObject(enumType, unchecked((long)bits)),
            TypeCode.Byte => Enum.ToObject(enumType, (byte)bits),
            TypeCode.UInt16 => Enum.ToObject(enumType, (ushort)bits),
            TypeCode.UInt32 => Enum.ToObject(enumType, (uint)bits),
            TypeCode.UInt64 => Enum.ToObject(enumType, bits),
            _ => Enum.ToObject(enumType, bits)
        };

        internal bool TryWriteBits(ref FastUtf8Buffer sb, ulong raw, bool isAttribute)
        {
            if (_bitsToIndex.TryGetValue(raw, out int exactIdx))
            {
                WriteMember(ref sb, exactIdx, isAttribute);
                return true;
            }

            if (!IsFlags)
                return false;

            if (raw == 0)
                return true;

            return TryWriteFlagsBits(ref sb, raw, isAttribute);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private bool TryWriteFlagsBits(ref FastUtf8Buffer sb, ulong raw, bool isAttribute)
        {
            StackBuffer64<int> stackStorage = default;
            Span<int> stackIndices = stackStorage.AsSpan();
            int[]? rented = null;
            Span<int> indices = RawBits.Length <= 64
                ? stackIndices
                : (rented = ArrayPool<int>.Shared.Rent(RawBits.Length));
            try
            {
                ulong remaining = raw;
                int count = 0;
                for (int i = RawBits.Length - 1; i >= 0; i--)
                {
                    ulong bits = RawBits[i];
                    if (bits != 0 && (remaining & bits) == bits)
                    {
                        indices[count++] = i;
                        remaining &= ~bits;
                        if (remaining == 0) break;
                    }
                }

                if (remaining != 0)
                    return false;

                for (int j = count - 1; j >= 0; j--)
                {
                    if (j < count - 1)
                        sb.WriteByte((byte)' ');
                    WriteMember(ref sb, indices[j], isAttribute);
                }
                return true;
            }
            finally
            {
                if (rented is not null)
                    ArrayPool<int>.Shared.Return(rented);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void WriteMember(ref FastUtf8Buffer sb, int index, bool isAttribute)
        {
            if (SafeAsciiUtf8[index] is { } ascii)
            {
                sb.WriteBytes(ascii);
                return;
            }
            if (isAttribute)
                FastXmlEscape.WriteValidatedAttribute(ref sb, WireNames[index]);
            else
                FastXmlEscape.WriteValidatedText(ref sb, WireNames[index]);
        }

        internal bool TryParseBitsUtf8(ReadOnlySpan<byte> rawUtf8, out ulong bits)
        {
            // Fast ASCII path; fall back to UTF-16 decode when non-ASCII bytes are present (e.g. NBSP whitespace or Unicode wire names).
            if (!Ascii.IsValid(rawUtf8))
            {
                if (!Utf8XmlPrimitives.TryDecodeXmlUtf8(rawUtf8, out string decoded))
                {
                    bits = 0;
                    return false;
                }
                return TryParseBitsText(decoded, out bits);
            }
            if (!Utf8XmlPrimitives.HasNoForbiddenXmlBytes(rawUtf8))
            {
                bits = 0;
                return false;
            }

            ReadOnlySpan<byte> trimmed = Utf8XmlPrimitives.TrimXmlSpace(rawUtf8);
            if (trimmed.IsEmpty)
            {
                bits = 0;
                return IsFlags;
            }

            if (!IsFlags)
            {
                for (int i = 0; i < WireUtf8.Length; i++)
                {
                    if (trimmed.SequenceEqual(WireUtf8[i]))
                    {
                        bits = RawBits[i];
                        return true;
                    }
                }
                bits = 0;
                return false;
            }

            ulong combined = 0;
            int pos = 0;
            while (pos < trimmed.Length)
            {
                while (pos < trimmed.Length && Utf8XmlPrimitives.IsXmlSpace(trimmed[pos])) pos++;
                if (pos >= trimmed.Length) break;
                int start = pos;
                while (pos < trimmed.Length && !Utf8XmlPrimitives.IsXmlSpace(trimmed[pos])) pos++;
                ReadOnlySpan<byte> token = trimmed.Slice(start, pos - start);
                bool found = false;
                for (int i = 0; i < WireUtf8.Length; i++)
                {
                    if (token.SequenceEqual(WireUtf8[i]))
                    {
                        combined |= RawBits[i];
                        found = true;
                        break;
                    }
                }
                if (!found)
                {
                    bits = 0;
                    return false;
                }
            }
            bits = combined;
            return true;
        }

        internal bool TryParseBitsText(string text, out ulong bits)
        {
            ReadOnlySpan<char> trimmed = text.AsSpan().Trim();
            if (trimmed.IsEmpty)
            {
                bits = 0;
                return IsFlags;
            }

            if (!IsFlags)
                return _spanLookup.TryGetValue(trimmed, out bits);

            ulong combined = 0;
            int pos = 0;
            while (pos < trimmed.Length)
            {
                while (pos < trimmed.Length && char.IsWhiteSpace(trimmed[pos])) pos++;
                if (pos >= trimmed.Length) break;
                int start = pos;
                while (pos < trimmed.Length && !char.IsWhiteSpace(trimmed[pos])) pos++;
                if (!_spanLookup.TryGetValue(trimmed.Slice(start, pos - start), out ulong tokenBits))
                {
                    bits = 0;
                    return false;
                }
                combined |= tokenBits;
            }
            bits = combined;
            return true;
        }
    }
}
