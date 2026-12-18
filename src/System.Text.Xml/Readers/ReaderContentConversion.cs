// Conversion rules adapted from dotnet/runtime XmlValueConverter.cs and XmlConvert.cs.
// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See Internal/Reader/DOTNET-LICENSE.txt for the license text.

using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace System.Text.Xml;

internal static partial class ReaderContentConversion
{
    internal static object ChangeType(string value, Type destinationType)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(destinationType);

        if (destinationType == typeof(string) || destinationType == typeof(object)) return value;
        // Convert already accepts XML whitespace throughout a scalar Base64 value.
        if (destinationType == typeof(byte[])) return Convert.FromBase64String(value);
        if (destinationType == typeof(Uri)) return ToUri(value);
        if (destinationType == typeof(TimeSpan)) return ScalarDuration.ParseReaderDuration(value);

        // Untyped reader integers narrow only AFTER parsing the framework's wider signed type.
        // In particular, do not use the serializer's unsigned or narrow integer lexical routes.
        if (destinationType == typeof(byte)) return ConvertItem<byte>(value, value);
        if (destinationType == typeof(sbyte)) return ConvertItem<sbyte>(value, value);
        if (destinationType == typeof(short)) return ConvertItem<short>(value, value);
        if (destinationType == typeof(ushort)) return ConvertItem<ushort>(value, value);
        if (destinationType == typeof(uint)) return ConvertItem<uint>(value, value);
        if (destinationType == typeof(ulong)) return ConvertItem<ulong>(value, value);

        // A closed reader whitelist: Scalar also admits serializer-only types, which must not leak here.
        // Calendar parsing supplies AllXsd forms and duration parsing supplies the full duration kind.
        if (destinationType == typeof(bool) || destinationType == typeof(int) || destinationType == typeof(long)
            || destinationType == typeof(float) || destinationType == typeof(double) || destinationType == typeof(decimal)
            || destinationType == typeof(DateTime) || destinationType == typeof(DateTimeOffset))
            return Scalar.Parse(value, destinationType);

        if (destinationType == typeof(IEnumerable) || destinationType == typeof(ICollection) || destinationType == typeof(IList))
            return ToStringList(value);

        if (destinationType.IsArray)
        {
            // The pinned converter selects by element type, not rank: even a rectangular
            // destination produces a vector. byte[] above remains a single Base64 value.
            Type? itemType = destinationType.GetElementType();
            if (itemType == typeof(object)) return ToTextArray(value, objects: true);
            if (itemType == typeof(string)) return ToTextArray(value, objects: false);
            if (itemType == typeof(bool)) return ToArray<bool>(value);
            if (itemType == typeof(byte)) return ToArray<byte>(value);
            if (itemType == typeof(byte[])) return DecodeBase64List(value);
            if (itemType == typeof(sbyte)) return ToArray<sbyte>(value);
            if (itemType == typeof(short)) return ToArray<short>(value);
            if (itemType == typeof(ushort)) return ToArray<ushort>(value);
            if (itemType == typeof(int)) return ToArray<int>(value);
            if (itemType == typeof(uint)) return ToArray<uint>(value);
            if (itemType == typeof(long)) return ToArray<long>(value);
            if (itemType == typeof(ulong)) return ToArray<ulong>(value);
            if (itemType == typeof(float)) return ToArray<float>(value);
            if (itemType == typeof(double)) return ToArray<double>(value);
            if (itemType == typeof(decimal)) return ToArray<decimal>(value);
            if (itemType == typeof(DateTime)) return ToArray<DateTime>(value);
            if (itemType == typeof(DateTimeOffset)) return ToArray<DateTimeOffset>(value);
            if (itemType == typeof(TimeSpan)) return ToArray<TimeSpan>(value);
            if (itemType == typeof(Uri)) return ToArray<Uri>(value);
        }

        ThrowHelper.ThrowInvalidCastException($"Xml type 'List of xdt:untypedAtomic' does not support a conversion from Clr type 'String' to Clr type '{destinationType.Name}'.");
        return null!;
    }

    // XML S is exactly HT, LF, CR and space. Count first so each result has
    // its final capacity. The same tokenizer drives all subsequent conversions.
    internal static int CountListItems(ReadOnlySpan<char> text)
    {
        int count = 0;
        while (!NextListItem(ref text).IsEmpty) count++;
        return count;
    }

    internal static ReadOnlySpan<char> NextListItem(ref ReadOnlySpan<char> text)
    {
        if (!text.IsEmpty && text[0] <= ' ')
        {
            int start = text.IndexOfAnyExcept(Internal.Utf8XmlPrimitives.XmlWhitespaceChars);
            if (start < 0)
            {
                text = default;
                return default;
            }
            text = text[start..];
        }
        int end = text.IndexOfAny(Internal.Utf8XmlPrimitives.XmlWhitespaceChars);
        ReadOnlySpan<char> token = end < 0 ? text : text[..end];
        text = end < 0 ? default : text[(end + 1)..];
        return token;
    }

    // A single space between nonempty tokens permits counting in bulk.
    // Leave padded, repeated or mixed XML whitespace to the general tokenizer.
    private static int CountSingleSpacedItems(ReadOnlySpan<char> text)
    {
        if (text.IsEmpty) return 0;
        if (text[0] == ' ' || text[^1] == ' ' || text.ContainsAny('\t', '\n', '\r') ||
            text.Contains("  ", StringComparison.Ordinal))
            return -1;
        return text.Count(' ') + 1;
    }

    // Called only when the count guarantees another space.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static string TakeWord(ref ReadOnlySpan<char> text)
    {
        int end = text.IndexOf(' ');
        string word = new string(text[..end]);
        text = text[(end + 1)..];
        return word;
    }

    private static List<string> ToStringList(string value)
    {
        ReadOnlySpan<char> text = value;
        int count = CountSingleSpacedItems(text);
        if (count >= 0)
        {
            var words = new List<string>(count);
            for (int i = 1; i < count; i++) words.Add(TakeWord(ref text));
            if (count != 0) words.Add(count == 1 ? value : new string(text));
            return words;
        }

        count = CountListItems(text);
        var result = new List<string>(count);
        for (int i = 0; i < count; i++) result.Add(NextListItem(ref text).ToString());
        return result;
    }

    private static object[] ToTextArray(string value, bool objects)
    {
        ReadOnlySpan<char> text = value;
        int count = CountSingleSpacedItems(text);
        if (count < 0) return objects ? ToArray<object>(value) : ToArray<string>(value);

        // Keep the array type visible to the JIT at each store. A shared object[]
        // loop can require a covariance check on every string.
        if (!objects)
        {
            var strings = new string[count];
            for (int i = 0; i < count - 1; i++) strings[i] = TakeWord(ref text);
            if (count != 0) strings[^1] = count == 1 ? value : new string(text);
            return strings;
        }

        var result = new object[count];
        for (int i = 0; i < count - 1; i++) result[i] = TakeWord(ref text);
        if (count != 0) result[^1] = count == 1 ? value : new string(text);
        return result;
    }

    private static T[] ToArray<T>(string value)
    {
        // Even an empty result must be independently owned. In particular an
        // object[] must remain writable with values other than strings.
        T[] result = new T[CountListItems(value)];
        ReadOnlySpan<char> text = value;
        for (int i = 0; i < result.Length; i++)
            result[i] = ConvertItem<T>(NextListItem(ref text), value);
        return result;
    }

    private static T ConvertItem<T>(ReadOnlySpan<char> token, string original)
    {
        // Keep the reader's signed widening and range checks for narrow types.
        // Closed value-type instantiations can eliminate the box/unbox pair.
        if (typeof(T) == typeof(int)) return (T)(object)int.Parse(token, NumberStyles.Integer, NumberFormatInfo.InvariantInfo);
        if (typeof(T) == typeof(long)) return (T)(object)long.Parse(token, NumberStyles.Integer, NumberFormatInfo.InvariantInfo);
        if (typeof(T) == typeof(byte) || typeof(T) == typeof(sbyte) || typeof(T) == typeof(short) || typeof(T) == typeof(ushort))
        {
            int number = int.Parse(token, NumberStyles.Integer, NumberFormatInfo.InvariantInfo);
            if (typeof(T) == typeof(byte)) return (T)(object)(byte)InRange(number, byte.MinValue, byte.MaxValue, "Byte");
            if (typeof(T) == typeof(sbyte)) return (T)(object)(sbyte)InRange(number, sbyte.MinValue, sbyte.MaxValue, "SByte");
            if (typeof(T) == typeof(short)) return (T)(object)(short)InRange(number, short.MinValue, short.MaxValue, "Int16");
            return (T)(object)(ushort)InRange(number, ushort.MinValue, ushort.MaxValue, "UInt16");
        }
        if (typeof(T) == typeof(uint))
        {
            long number = long.Parse(token, NumberStyles.Integer, NumberFormatInfo.InvariantInfo);
            return (T)(object)(uint)InRange(number, uint.MinValue, uint.MaxValue, "UInt32");
        }
        if (typeof(T) == typeof(ulong))
        {
            decimal number = Scalar.ParseDecimalToken(token);
            if (number < ulong.MinValue || number > ulong.MaxValue)
                ThrowOverflow(number.ToString(NumberFormatInfo.InvariantInfo), "UInt64");
            return (T)(object)(ulong)number;
        }
        if (typeof(T) == typeof(decimal)) return (T)(object)Scalar.ParseDecimalToken(token);
        if (typeof(T) == typeof(bool)) return (T)(object)Scalar.ParseBooleanToken(token);
        if (typeof(T) == typeof(float)) return (T)(object)Scalar.ParseSingleToken(token);
        if (typeof(T) == typeof(double)) return (T)(object)Scalar.ParseDoubleToken(token);

        if (typeof(T) == typeof(TimeSpan)) return (T)(object)ScalarDuration.ParseReaderDuration(token);

        string text = token.Length == original.Length ? original : token.ToString();
        if (typeof(T) == typeof(string) || typeof(T) == typeof(object)) return (T)(object)text;
        return (T)ChangeType(text, typeof(T));
    }

    private static long InRange(long value, long minimum, long maximum, string typeName)
    {
        if (value < minimum || value > maximum)
            ThrowOverflow(value.ToString(NumberFormatInfo.InvariantInfo), typeName);
        return value;
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowOverflow(string value, string typeName) =>
        throw new OverflowException($"Value '{value}' was either too large or too small for {typeName}.");

    private static Uri ToUri(string value)
    {
        // Empty is valid; a nonempty input that becomes empty after XML-S trimming is not.
        if (value.Length != 0)
        {
            ReadOnlySpan<char> trimmed = value.AsSpan().Trim(" \t\n\r");
            if (trimmed.IsEmpty || trimmed.Contains("##", StringComparison.Ordinal))
                ThrowBadUri(trimmed.Length == value.Length ? value : trimmed.ToString());
            if (trimmed.Length != value.Length)
                value = trimmed.ToString();
        }
        if (!Uri.TryCreate(value, UriKind.RelativeOrAbsolute, out Uri? uri))
        {
            ThrowBadUri(value);
            return null!;
        }
        return uri;
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowBadUri(string value) =>
        throw new FormatException($"The string '{value}' is not a valid Uri value.");
}
