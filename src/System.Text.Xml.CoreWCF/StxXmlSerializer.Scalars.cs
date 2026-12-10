// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Xml;

namespace System.Text.Xml.CoreWCF
{
    internal sealed partial class StxXmlSerializer
    {
        // Scalar body/header parts are serialized with the WCF part name as the root
        // element. This covers every type in STX's Scalar.IsSupported set plus [Flags]
        // enum space-separated combinations and char decimal code points.
        internal static bool IsScalarType(Type type)
        {
            Type t = Nullable.GetUnderlyingType(type) ?? type;
            return t.IsEnum || t == typeof(string) || t == typeof(char) || t == typeof(bool)
                || t == typeof(byte) || t == typeof(sbyte) || t == typeof(short) || t == typeof(ushort)
                || t == typeof(int) || t == typeof(uint) || t == typeof(long) || t == typeof(ulong)
                || t == typeof(Int128) || t == typeof(UInt128)
                || t == typeof(float) || t == typeof(double) || t == typeof(decimal) || t == typeof(Half)
                || t == typeof(DateTime) || t == typeof(DateTimeOffset) || t == typeof(TimeSpan)
                || t == typeof(Guid) || t == typeof(byte[]) || t == typeof(Uri)
                || t == typeof(Memory<byte>) || t == typeof(ReadOnlyMemory<byte>)
                || t == typeof(DateOnly) || t == typeof(TimeOnly) || t == typeof(Version);
        }

        internal static bool IsCollectionType(Type type)
        {
            Type t = Nullable.GetUnderlyingType(type) ?? type;
            return !IsScalarType(t) && typeof(IEnumerable).IsAssignableFrom(t);
        }

        [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2067", Justification = "Value types always have an implicit default value; CoreWCF operations are reflection-based.")]
        internal static object DefaultValue(Type type)
        {
            if (type.IsValueType && Nullable.GetUnderlyingType(type) is null)
            {
                return Activator.CreateInstance(type);
            }
            return null;
        }

        internal static string FormatScalar(object value, Type type)
        {
            Type t = Nullable.GetUnderlyingType(type) ?? type;
            if (t.IsEnum) return FormatEnum(t, value);
            string result = value switch
            {
                string v => v,
                char v => ((int)v).ToString(CultureInfo.InvariantCulture),
                bool v => v ? "true" : "false",
                byte v => v.ToString(CultureInfo.InvariantCulture),
                sbyte v => v.ToString(CultureInfo.InvariantCulture),
                short v => v.ToString(CultureInfo.InvariantCulture),
                ushort v => v.ToString(CultureInfo.InvariantCulture),
                int v => v.ToString(CultureInfo.InvariantCulture),
                uint v => v.ToString(CultureInfo.InvariantCulture),
                long v => v.ToString(CultureInfo.InvariantCulture),
                ulong v => v.ToString(CultureInfo.InvariantCulture),
                Int128 v => v.ToString(CultureInfo.InvariantCulture),
                UInt128 v => v.ToString(CultureInfo.InvariantCulture),
                float v => FormatSingle(v),
                double v => FormatDouble(v),
                decimal v => v.ToString(NumberFormatInfo.InvariantInfo),
                Half v => FormatSingle((float)v),
                DateTime v => FormatDateTime(v),
                DateTimeOffset v => FormatDateTimeOffset(v),
                TimeSpan v => XmlConvert.ToString(v),
                Guid v => v.ToString(),
                byte[] v => Convert.ToBase64String(v),
                Memory<byte> v => Convert.ToBase64String(v.Span),
                ReadOnlyMemory<byte> v => Convert.ToBase64String(v.Span),
                Uri v => v.OriginalString,
                DateOnly v => v.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                TimeOnly v => v.ToString("HH:mm:ss.fffffff", CultureInfo.InvariantCulture),
                Version v => v.ToString(),
                _ => FormatUnsupported(t)
            };
            GC.KeepAlive(value);
            return result;
        }

        [System.Diagnostics.CodeAnalysis.DoesNotReturn]
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static string FormatUnsupported(Type type)
        {
            CoreWcfThrowHelper.ThrowUnsupportedScalar(type);
            return string.Empty;
        }

        internal static object ConvertScalar(string text, Type type)
        {
            Type t = Nullable.GetUnderlyingType(type) ?? type;
            if (t == typeof(string)) return text;
            if (t == typeof(bool)) return ParseBoolean(text);
            if (t == typeof(char)) return (char)ushort.Parse(text, UnsignedStyle, NumberFormatInfo.InvariantInfo);
            if (t == typeof(byte)) return byte.Parse(text, UnsignedStyle, NumberFormatInfo.InvariantInfo);
            if (t == typeof(sbyte)) return sbyte.Parse(text, NumberStyles.Integer, NumberFormatInfo.InvariantInfo);
            if (t == typeof(short)) return short.Parse(text, NumberStyles.Integer, NumberFormatInfo.InvariantInfo);
            if (t == typeof(ushort)) return ushort.Parse(text, UnsignedStyle, NumberFormatInfo.InvariantInfo);
            if (t == typeof(int)) return int.Parse(text, NumberStyles.Integer, NumberFormatInfo.InvariantInfo);
            if (t == typeof(uint)) return uint.Parse(text, UnsignedStyle, NumberFormatInfo.InvariantInfo);
            if (t == typeof(long)) return long.Parse(text, NumberStyles.Integer, NumberFormatInfo.InvariantInfo);
            if (t == typeof(ulong)) return ulong.Parse(text, UnsignedStyle, NumberFormatInfo.InvariantInfo);
            if (t == typeof(Int128)) return Int128.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture);
            if (t == typeof(UInt128)) return UInt128.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture);
            if (t == typeof(Half))
            {
                float value = ParseSingle(text);
                return float.IsFinite(value) ? Half.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture) : (Half)value;
            }
            if (t == typeof(float)) return ParseSingle(text);
            if (t == typeof(double)) return ParseDouble(text);
            if (t == typeof(decimal)) return decimal.Parse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite, NumberFormatInfo.InvariantInfo);
            // RoundtripKind preserves the wire form's offset and kind exactly as the BCL
            // XmlSerializer does (pinned by StockOraclePins.DateTimeReadsMatchRoundtripKind).
            if (t == typeof(DateTime)) return XmlConvert.ToDateTime(text, XmlDateTimeSerializationMode.RoundtripKind);
            if (t == typeof(DateTimeOffset)) return XmlConvert.ToDateTimeOffset(text);
            if (t == typeof(TimeSpan)) return XmlConvert.ToTimeSpan(text);
            if (t == typeof(Guid)) return XmlConvert.ToGuid(text);
            if (t == typeof(byte[])) return Convert.FromBase64String(text);
            if (t == typeof(Memory<byte>)) return new Memory<byte>(Convert.FromBase64String(text));
            if (t == typeof(ReadOnlyMemory<byte>)) return new ReadOnlyMemory<byte>(Convert.FromBase64String(text));
            if (t == typeof(Uri)) return new Uri(text, UriKind.RelativeOrAbsolute);
            if (t == typeof(Version)) return Version.Parse(text);
            if (t == typeof(DateOnly)) return DateOnly.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (t == typeof(TimeOnly)) return TimeOnly.ParseExact(text, s_timeOnlyFormats, CultureInfo.InvariantCulture);
            if (t.IsEnum) return ParseEnum(text, t);
            CoreWcfThrowHelper.ThrowUnsupportedScalar(t);
            return null!;
        }

        private static string FormatSingle(float value) => float.IsNegativeInfinity(value) ? "-INF"
            : float.IsPositiveInfinity(value) ? "INF"
            : value == 0 && float.IsNegative(value) ? "-0"
            : value.ToString("R", NumberFormatInfo.InvariantInfo);

        private static string FormatDouble(double value) => double.IsNegativeInfinity(value) ? "-INF"
            : double.IsPositiveInfinity(value) ? "INF"
            : value == 0 && double.IsNegative(value) ? "-0"
            : value.ToString("R", NumberFormatInfo.InvariantInfo);

        private static float ParseSingle(string text)
        {
            ArgumentNullException.ThrowIfNull(text);
            ReadOnlySpan<char> value = text.AsSpan().Trim(" \t\r\n");
            if (value is "-INF") return float.NegativeInfinity;
            if (value is "INF") return float.PositiveInfinity;
            float result = float.Parse(value, FloatingStyle, NumberFormatInfo.InvariantInfo);
            return result == 0 && value.Length > 0 && value[0] == '-' ? -0f : result;
        }

        private static double ParseDouble(string text)
        {
            ArgumentNullException.ThrowIfNull(text);
            ReadOnlySpan<char> value = text.AsSpan().Trim(" \t\r\n");
            if (value is "-INF") return double.NegativeInfinity;
            if (value is "INF") return double.PositiveInfinity;
            double result = double.Parse(value, FloatingStyle | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite, NumberFormatInfo.InvariantInfo);
            return result == 0 && value.Length > 0 && value[0] == '-' ? -0d : result;
        }

        private static bool ParseBoolean(string text)
        {
            ReadOnlySpan<char> trimmed = text.AsSpan().Trim(" \t\r\n");
            if (trimmed is "true" or "1") return true;
            if (trimmed is "false" or "0") return false;
            CoreWcfThrowHelper.ThrowInvalidBoolean(text);
            return false;
        }

        private static string FormatDateTime(DateTime value)
        {
            string timestamp = value.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture);
            return value.Kind switch
            {
                DateTimeKind.Utc => timestamp + "Z",
                DateTimeKind.Local => timestamp + FormatOffset(TimeZoneInfo.Local.GetUtcOffset(value)),
                _ => timestamp
            };
        }

        private static string FormatDateTimeOffset(DateTimeOffset value) =>
            value.DateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture)
            + (value.Offset == TimeSpan.Zero ? "Z" : FormatOffset(value.Offset));

        private static string FormatOffset(TimeSpan offset)
        {
            string sign = offset < TimeSpan.Zero ? "-" : "+";
            offset = offset.Duration();
            return sign + offset.Hours.ToString("D2", CultureInfo.InvariantCulture) + ":"
                + offset.Minutes.ToString("D2", CultureInfo.InvariantCulture);
        }

        private static string FormatEnum(Type enumType, object value)
        {
            EnumContract contract = _enumContracts.GetOrAdd(enumType, static t => new EnumContract(t));
            if (contract.OversizedMessage != null) CoreWcfThrowHelper.ThrowOverflow(contract.OversizedMessage);
            long bits = Convert.ToInt64(value, CultureInfo.InvariantCulture);
            string[] names = contract.Names;
            long[] values = contract.Values;
            for (int i = 0; i < names.Length; i++)
            {
                if (values[i] == bits) return names[i];
            }
            if (!contract.IsFlags)
            {
                CoreWcfThrowHelper.ThrowInvalidOperation($"Instance validation error: '{value}' is not a valid value for {contract.WriteDisplay}.");
            }

            var parts = new List<string>();
            long covered = 0;
            for (int i = 0; i < names.Length; i++)
            {
                long bit = values[i];
                if (bit != 0 && (bits & bit) == bit)
                {
                    parts.Add(names[i]);
                    covered |= bit;
                }
            }
            if (covered != bits)
            {
                CoreWcfThrowHelper.ThrowInvalidOperation($"Instance validation error: '{value}' is not a valid value for {contract.WriteDisplay}.");
            }
            return string.Join(' ', parts);
        }

        private static object ParseEnum(string text, Type enumType)
        {
            ArgumentNullException.ThrowIfNull(text);
            EnumContract contract = _enumContracts.GetOrAdd(enumType, static t => new EnumContract(t));
            if (contract.OversizedMessage != null) CoreWcfThrowHelper.ThrowOverflow(contract.OversizedMessage);
            string[] names = contract.Names;
            long[] values = contract.Values;
            if (!contract.IsFlags)
            {
                for (int i = 0; i < names.Length; i++)
                {
                    if (string.Equals(text, names[i], StringComparison.Ordinal))
                    {
                        return Enum.ToObject(enumType, values[i]);
                    }
                }
                CoreWcfThrowHelper.ThrowInvalidOperation($"Instance validation error: '{text}' is not a valid value for {enumType.Name}.");
                return null!;
            }

            long result = 0;
            foreach (string token in text.Split((char[])null, StringSplitOptions.RemoveEmptyEntries))
            {
                int match = -1;
                for (int i = 0; i < names.Length; i++)
                {
                    if (string.Equals(token, names[i], StringComparison.Ordinal))
                    {
                        match = i;
                        break;
                    }
                }
                if (match < 0)
                {
                    CoreWcfThrowHelper.ThrowInvalidOperation($"Instance validation error: '{token}' is not a valid value for global::{contract.WriteDisplay}.");
                }
                result |= values[match];
            }
            return Enum.ToObject(enumType, result);
        }

        private sealed class EnumContract
        {
            public string[] Names { get; }
            public long[] Values { get; }
            public bool IsFlags { get; }
            public string WriteDisplay { get; }
            public string OversizedMessage { get; }

            [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "CoreWCF enum serialization inspects public literal fields; source-generated contexts root PublicFields via DynamicDependency.")]
            public EnumContract(Type enumType)
            {
                var names = new List<string>();
                var values = new List<long>(16);
                string oversized = null;
                foreach (FieldInfo field in enumType.GetFields(BindingFlags.Public | BindingFlags.Static))
                {
                    if (!field.IsLiteral) continue;
                    names.Add(field.Name);
                    try
                    {
                        values.Add(Convert.ToInt64(field.GetRawConstantValue(), CultureInfo.InvariantCulture));
                    }
                    catch (OverflowException ex)
                    {
                        oversized ??= ex.Message;
                        values.Add(0);
                    }
                }
                Names = names.ToArray();
                Values = values.ToArray();
                IsFlags = Attribute.IsDefined(enumType, typeof(FlagsAttribute), inherit: false);
                WriteDisplay = (enumType.FullName ?? enumType.Name).Replace('+', '.');
                OversizedMessage = oversized;
            }
        }

        // xsi:nil detection shared by body parts and headers so the null semantics are
        // defined once. Stock behavior (recorded against BCL XmlSerializer): nil unbinds
        // to null for reference types and Nullable<T>; a non-nullable value type cannot
        // represent null and fails like the stock formatter does.
        internal static bool IsNilElement(XmlDictionaryReader reader)
        {
            string value = reader.GetAttribute("nil", XsiNamespace);
            if (value == null)
            {
                return false;
            }
            ReadOnlySpan<char> trimmed = value.AsSpan().Trim();
            return trimmed is "true" or "1";
        }

        internal static object NilValue(Type type)
        {
            if (type.IsValueType && Nullable.GetUnderlyingType(type) is null)
            {
                throw new InvalidOperationException($"The element is marked xsi:nil but '{type.FullName}' cannot represent null.");
            }
            return null;
        }

        // Reads the element the reader is positioned on, producing its XML text
        // with the namespace preserved, then advances the reader past the element.
        internal static string ReadElementToString(XmlDictionaryReader reader)
        {
            using var sw = new StringWriter();
            using (var writer = XmlWriter.Create(sw, new XmlWriterSettings { OmitXmlDeclaration = true, NewLineHandling = NewLineHandling.Entitize }))
            {
                WriteElement(reader, writer);
                writer.Flush();
            }
            reader.Read();
            return sw.ToString();
        }

        internal static void WriteElement(XmlDictionaryReader reader, XmlWriter writer)
        {
            writer.WriteStartElement(reader.LocalName, reader.NamespaceURI);
            WriteElementContents(reader, writer);
            writer.WriteEndElement();
        }

        internal static void WriteElementContents(XmlDictionaryReader reader, XmlWriter writer)
        {
            bool isEmpty = reader.IsEmptyElement;
            while (reader.MoveToNextAttribute())
            {
                if (string.Equals(reader.NamespaceURI, XmlnsNamespace, StringComparison.Ordinal))
                {
                    continue;
                }
                // Preserve the attribute's namespace (a prefix-only copy would lose it).
                writer.WriteAttributeString(reader.LocalName, reader.NamespaceURI, reader.Value);
            }
            reader.MoveToElement();
            if (isEmpty)
            {
                return;
            }
            reader.Read();
            while (reader.NodeType != XmlNodeType.EndElement && reader.NodeType != XmlNodeType.None)
            {
                if (reader.NodeType == XmlNodeType.Element)
                {
                    if (reader.IsEmptyElement)
                    {
                        writer.WriteStartElement(reader.LocalName, reader.NamespaceURI);
                        while (reader.MoveToNextAttribute())
                        {
                            if (string.Equals(reader.NamespaceURI, XmlnsNamespace, StringComparison.Ordinal))
                            {
                                continue;
                            }
                            writer.WriteAttributeString(reader.LocalName, reader.NamespaceURI, reader.Value);
                        }
                        reader.MoveToElement();
                        writer.WriteEndElement();
                        reader.Read();
                    }
                    else
                    {
                        WriteElement(reader, writer);
                        reader.Read();
                    }
                }
                else if (reader.NodeType == XmlNodeType.Text || reader.NodeType == XmlNodeType.CDATA
                    || reader.NodeType == XmlNodeType.Whitespace || reader.NodeType == XmlNodeType.SignificantWhitespace)
                {
                    // Text, CDATA, and whitespace (including xml:space="preserve") must all be
                    // preserved so that a whitespace-only or whitespace-padded string value is
                    // not silently truncated by the copy.
                    writer.WriteString(reader.Value);
                    reader.Read();
                }
                else if (reader.NodeType == XmlNodeType.Comment)
                {
                    writer.WriteComment(reader.Value);
                    reader.Read();
                }
                else if (reader.NodeType == XmlNodeType.ProcessingInstruction)
                {
                    writer.WriteProcessingInstruction(reader.Name, reader.Value);
                    reader.Read();
                }
                else
                {
                    reader.Read();
                }
            }
        }
    }
}
