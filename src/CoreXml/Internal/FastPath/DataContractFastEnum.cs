using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using System.Text;
using System.Text.Unicode;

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
        ThrowInvalidWrite(contract);
    }

    internal static void WriteBoxedUtf8(ref FastUtf8Buffer sb, Type enumType, object value, bool isAttribute = false)
    {
        Contract contract = GetContract(enumType);
        ulong raw = BoxedToUInt64(value, contract.UnderlyingCode);
        if (contract.TryWriteBits(ref sb, raw, isAttribute))
            return;
        ThrowInvalidWrite(contract);
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowInvalidWrite(Contract contract)
    {
        if (!contract.IsFlags)
            throw new XmlProcessingException($"Enum value is not a valid DataContract enum member of '{contract.EnumType}'.");
        throw new XmlProcessingException($"Flags enum value cannot be represented using DataContract enum members of '{contract.EnumType}'.");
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
        TypeCode.SByte => unchecked((ulong)(long)(sbyte)(object)value),
        TypeCode.Int16 => unchecked((ulong)(long)(short)(object)value),
        TypeCode.Int32 => unchecked((ulong)(long)(int)(object)value),
        TypeCode.Int64 => unchecked((ulong)(long)(object)value),
        TypeCode.Byte => (byte)(object)value,
        TypeCode.UInt16 => (ushort)(object)value,
        TypeCode.UInt32 => (uint)(object)value,
        TypeCode.UInt64 => (ulong)(object)value,
        _ => Convert.ToUInt64(value, CultureInfo.InvariantCulture)
    };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static T FromUInt64<T>(ulong bits, TypeCode code) where T : struct => code switch
    {
        TypeCode.SByte => (T)(object)unchecked((sbyte)(long)bits),
        TypeCode.Int16 => (T)(object)unchecked((short)(long)bits),
        TypeCode.Int32 => (T)(object)unchecked((int)(long)bits),
        TypeCode.Int64 => (T)(object)unchecked((long)bits),
        TypeCode.Byte => (T)(object)unchecked((byte)bits),
        TypeCode.UInt16 => (T)(object)unchecked((ushort)bits),
        TypeCode.UInt32 => (T)(object)unchecked((uint)bits),
        TypeCode.UInt64 => (T)(object)bits,
        _ => (T)Enum.ToObject(typeof(T), bits)
    };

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
        private readonly FrozenDictionary<ulong, int> _bitsToIndex;
        private readonly FrozenDictionary<string, ulong> _nameToBits;
        private readonly FrozenDictionary<string, ulong>.AlternateLookup<ReadOnlySpan<char>> _spanLookup;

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
            var bitsToIndex = new Dictionary<ulong, int>();
            var nameToBits = new Dictionary<string, ulong>(StringComparer.Ordinal);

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

                bitsToIndex.TryAdd(bits, idx);
                nameToBits.TryAdd(wireName, bits);
            }

            RawBits = [.. rawBits];
            WireNames = [.. wireNames];
            WireUtf8 = [.. wireUtf8];
            SafeAsciiUtf8 = [.. safeAscii];
            BoxedValues = [.. boxedValues];
            ZeroBox = BoxBitsCore(enumType, UnderlyingCode, 0);
            _bitsToIndex = bitsToIndex.ToFrozenDictionary();
            _nameToBits = nameToBits.ToFrozenDictionary(StringComparer.Ordinal);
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
                    ArrayPool<int>.Shared.Return(rented, clearArray: true);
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
                return TryLookupSingleTokenUtf8(trimmed, out bits);

            ulong combined = 0;
            int pos = 0;
            while (pos < trimmed.Length)
            {
                while (pos < trimmed.Length && Utf8XmlPrimitives.IsXmlSpace(trimmed[pos])) pos++;
                if (pos >= trimmed.Length) break;
                int start = pos;
                while (pos < trimmed.Length && !Utf8XmlPrimitives.IsXmlSpace(trimmed[pos])) pos++;
                ReadOnlySpan<byte> token = trimmed[start..pos];
                if (!TryLookupSingleTokenUtf8(token, out ulong tokenBits))
                {
                    bits = 0;
                    return false;
                }
                combined |= tokenBits;
            }
            bits = combined;
            return true;
        }

        private bool TryLookupSingleTokenUtf8(ReadOnlySpan<byte> token, out ulong bits)
        {
            if (WireUtf8.Length > 8 && token.Length <= 128)
            {
                StackBuffer128<char> charStorage = default;
                Span<char> charBuf = charStorage.AsSpan(128);
                if (Utf8.ToUtf16(token, charBuf, out _, out int charsWritten, replaceInvalidSequences: false) == OperationStatus.Done)
                {
                    return _spanLookup.TryGetValue(charBuf[..charsWritten], out bits);
                }
                bits = 0;
                return false;
            }

            for (int i = 0; i < WireUtf8.Length; i++)
            {
                if (token.SequenceEqual(WireUtf8[i]))
                {
                    bits = RawBits[i];
                    return true;
                }
            }
            bits = 0;
            return false;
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
                if (!_spanLookup.TryGetValue(trimmed[start..pos], out ulong tokenBits))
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
