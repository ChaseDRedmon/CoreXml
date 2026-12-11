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
    private static readonly char[] XmlWhitespace = [' ', '\t', '\n', '\r'];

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
        if (destinationType == typeof(byte))
            return (byte)InRange((int)Scalar.Parse(value, typeof(int)), byte.MinValue, byte.MaxValue, "Byte");
        if (destinationType == typeof(sbyte))
            return (sbyte)InRange((int)Scalar.Parse(value, typeof(int)), sbyte.MinValue, sbyte.MaxValue, "SByte");
        if (destinationType == typeof(short))
            return (short)InRange((int)Scalar.Parse(value, typeof(int)), short.MinValue, short.MaxValue, "Int16");
        if (destinationType == typeof(ushort))
            return (ushort)InRange((int)Scalar.Parse(value, typeof(int)), ushort.MinValue, ushort.MaxValue, "UInt16");
        if (destinationType == typeof(uint))
            return (uint)InRange((long)Scalar.Parse(value, typeof(long)), uint.MinValue, uint.MaxValue, "UInt32");
        if (destinationType == typeof(ulong))
        {
            decimal number = (decimal)Scalar.Parse(value, typeof(decimal));
            if (number < ulong.MinValue || number > ulong.MaxValue)
                ThrowOverflow(number.ToString(NumberFormatInfo.InvariantInfo), "UInt64");
            return (ulong)number;
        }

        // A closed reader whitelist: Scalar also admits serializer-only types, which must not leak here.
        // Calendar parsing supplies AllXsd forms and duration parsing supplies the full duration kind.
        if (destinationType == typeof(bool) || destinationType == typeof(int) || destinationType == typeof(long)
            || destinationType == typeof(float) || destinationType == typeof(double) || destinationType == typeof(decimal)
            || destinationType == typeof(DateTime) || destinationType == typeof(DateTimeOffset))
            return Scalar.Parse(value, destinationType);

        if (destinationType == typeof(IEnumerable) || destinationType == typeof(ICollection) || destinationType == typeof(IList))
            return new List<string>(value.Split(XmlWhitespace, StringSplitOptions.RemoveEmptyEntries));

        if (destinationType.IsArray)
        {
            // The pinned converter selects by element type, not rank: even a rectangular
            // destination produces a vector. byte[] above remains a single Base64 value.
            Type? itemType = destinationType.GetElementType();
            if (itemType == typeof(object)) return ToArray<object>(value);
            if (itemType == typeof(string))
            {
                // Split already produces the correct vector. Keep empty results independently owned.
                string[] tokens = value.Split(XmlWhitespace, StringSplitOptions.RemoveEmptyEntries);
                return tokens.Length == 0 ? new string[tokens.Length] : tokens;
            }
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

    private static T[] ToArray<T>(string value)
    {
        string[] tokens = value.Split(XmlWhitespace, StringSplitOptions.RemoveEmptyEntries);
        T[] result = new T[tokens.Length];
        for (int i = 0; i < tokens.Length; i++)
            result[i] = (T)ChangeType(tokens[i], typeof(T));
        return result;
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
            value = value.Trim(XmlWhitespace);
            if (value.Length == 0 || value.Contains("##", StringComparison.Ordinal))
                ThrowBadUri(value);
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
