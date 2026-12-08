// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Xml;
using System.Text.Xml;
using System.Text.Xml.Serialization.Metadata;

namespace System.Text.Xml.CoreWCF
{
    // Adapter that bridges the CoreWCF XML serializer pipeline to System.Text.Xml.
    // It serializes the body and header of the XMLSerializer message format with the
    // STX serializer, while stock CoreWCF keeps WSDL export, message layout, faults,
    // bindings and security.
    //
    // Body: the root element is the operation name in the contract namespace; each
    // body part is serialized as a child and inherits that namespace.
    // Header: the caller writes the <root> element; each header is serialized as a
    // child carrying its own namespace.
    //
    // Root element names are controlled through the public XmlTypeInfo resolver
    // (WithAddedModifier) because the public System.Text.Xml surface has no
    // RootElementName/RootElementNamespace options.
    internal sealed class StxXmlSerializer
    {
        private readonly string _rootName;
        private readonly string _rootNamespace;
        private readonly bool _hasReturnValue;
        private readonly PartInfo[] _bodyParts;
        private readonly PartInfo[] _headerParts;
        private readonly bool _isTypedMessage;

        internal sealed class PartInfo
        {
            public string Name { get; }
            public Type Type { get; }
            public int Index { get; }
            public string SerializeNamespace { get; }
            public string DeserializeNamespace { get; }

            public PartInfo(string name, Type type, int index, string serializeNamespace, string deserializeNamespace)
            {
                Name = name;
                Type = type;
                Index = index;
                SerializeNamespace = serializeNamespace;
                DeserializeNamespace = deserializeNamespace;
            }
        }

        public StxXmlSerializer(
            string rootName,
            string rootNamespace,
            bool hasReturnValue,
            PartInfo[] bodyParts,
            PartInfo[] headerParts,
            bool isTypedMessage)
        {
            _rootName = rootName;
            _rootNamespace = rootNamespace;
            _hasReturnValue = hasReturnValue;
            _bodyParts = bodyParts ?? Array.Empty<PartInfo>();
            _headerParts = headerParts ?? Array.Empty<PartInfo>();
            _isTypedMessage = isTypedMessage;
        }

        public void SerializeBody(XmlDictionaryWriter writer, object returnValue, object[] parameters)
        {
            if (writer == null) throw new ArgumentNullException(nameof(writer));
            if (parameters == null) throw new ArgumentNullException(nameof(parameters));

            // The wrapper is written only when the message declares one (WrapperName).
            if (_rootName != null)
            {
                writer.WriteStartElement(_rootName, _rootNamespace);
            }
            // For a typed message (message contract) the return value is the container and
            // the body parts are its members; CoreWCF passes the member values in
            // parameters, so the return value is not written as a part.
            bool hasReturnValue = _hasReturnValue && !_isTypedMessage;
            int index = hasReturnValue ? 1 : 0;
            if (hasReturnValue)
            {
                WritePart(writer, returnValue, _bodyParts[0]);
            }
            for (int i = index; i < _bodyParts.Length; i++)
            {
                WritePart(writer, parameters[_bodyParts[i].Index], _bodyParts[i]);
            }
            if (_rootName != null)
            {
                writer.WriteEndElement();
            }
        }

        public object DeserializeBody(XmlDictionaryReader reader, object[] parameters)
        {
            if (reader == null) throw new ArgumentNullException(nameof(reader));
            if (parameters == null) throw new ArgumentNullException(nameof(parameters));

            // The reader is positioned on the body root element (the wrapper) when the
            // message declares one. Verify the wrapper and advance into it.
            if (_rootName != null)
            {
                if (!reader.IsStartElement(_rootName, _rootNamespace))
                {
                    throw new XmlException($"Expected body root element '{_rootName}' in namespace '{_rootNamespace}' but found element '{reader.LocalName}' in namespace '{reader.NamespaceURI}'.");
                }
                if (reader.IsEmptyElement)
                {
                    // An empty wrapper still consumes its element so the caller is
                    // positioned past it, matching the stock serializer's contract.
                    reader.Read();
                    return null;
                }
                reader.Read();
            }

            object[] results = new object[_bodyParts.Length];
            for (int i = 0; i < _bodyParts.Length; i++)
            {
                PartInfo part = _bodyParts[i];
                if (!reader.IsStartElement())
                {
                    results[i] = null;
                    continue;
                }
                // Content-based matching: the element must match the part's name and
                // namespace before it is deserialized as that part.
                if (!reader.IsStartElement(part.Name, part.DeserializeNamespace))
                {
                    throw new XmlException($"Expected body part '{part.Name}' in namespace '{part.DeserializeNamespace}' but found element '{reader.LocalName}' in namespace '{reader.NamespaceURI}'.");
                }
                results[i] = DeserializePart(ReadElementToString(reader), part);
            }

            object returnValue = null;
            bool hasReturnValue = _hasReturnValue && !_isTypedMessage;
            int index = hasReturnValue ? 1 : 0;
            if (hasReturnValue)
            {
                returnValue = results[0];
            }
            for (int i = index; i < _bodyParts.Length; i++)
            {
                parameters[_bodyParts[i].Index] = results[i];
            }
            return returnValue;
        }

        public void SerializeHeaders(XmlDictionaryWriter writer, object[] headerValues)
        {
            if (writer == null) throw new ArgumentNullException(nameof(writer));
            if (headerValues == null) throw new ArgumentNullException(nameof(headerValues));

            for (int i = 0; i < _headerParts.Length; i++)
            {
                writer.WriteRaw(SerializePart(headerValues[i], _headerParts[i]));
            }
        }

        public object[] DeserializeHeaders(XmlDictionaryReader reader)
        {
            if (reader == null) throw new ArgumentNullException(nameof(reader));

            object[] results = new object[_headerParts.Length];
            if (!reader.IsEmptyElement)
            {
                reader.Read();
                for (int i = 0; i < _headerParts.Length; i++)
                {
                    results[i] = DeserializePart(ReadElementToString(reader), _headerParts[i]);
                }
            }
            return results;
        }

        private static void WritePart(XmlDictionaryWriter writer, object value, PartInfo part)
        {
            writer.WriteRaw(SerializePart(value, part));
        }

        // Caches frozen options per part (type, name, namespace) so the reflection contract
        // resolution and property reconstruction are not repeated on every message.
        private static readonly ConcurrentDictionary<(Type, string, string), XmlSerializerOptions> _optionsCache = new();

        // WCF emits object members in the contract namespace, but the reflection metadata
        // leaves members with an empty namespace. Rebuild the metadata with the contract
        // namespace for members that did not declare one explicitly, and use the given root
        // name for the top-level type. The rebuild must preserve every other capability of
        // the resolved definition (lifecycle callbacks, unmapped-member policy, creator
        // plans), so it forwards them through the fullest public constructor each shape
        // supports; creator argument members are re-bound to the rebuilt instances because
        // the constructors validate against exact member identity.
        internal static XmlSerializerOptions CreatePartOptions(string rootName, Type rootType, string namespaceUri)
        {
            var resolver = XmlTypeInfoResolver.WithAddedModifier(ReflectionXmlTypeInfoResolver.Instance, info =>
            {
                var properties = info.Properties.Select(p =>
                    new XmlPropertyInfo(
                        p.Name, p.PropertyType, p.Get, p.Set, p.Kind,
                        p.NamespaceUri.Length == 0 ? namespaceUri : p.NamespaceUri,
                        p.IsRequired, p.Order, p.ShouldSerialize,
                        p.IsGetNullable, p.IsSetNullable, p.IgnoreCondition, p.ObjectCreationHandling))
                    .ToList();

                // Map each original member instance to its rebuilt counterpart so creator
                // plans keep their exact-member identity across the rebuild.
                var rebound = new Dictionary<XmlPropertyInfo, XmlPropertyInfo>();
                for (int i = 0; i < info.Properties.Count; i++)
                {
                    rebound[info.Properties[i]] = properties[i];
                }

                bool isRoot = info.Type == rootType;
                string outRootName = isRoot ? rootName : info.RootName.Name;
                string outNamespace = isRoot ? namespaceUri : info.RootName.Namespace;

                if (info.CreateObjectWithArgs != null)
                {
                    var constructorParameters = info.ConstructorParameters.Select(p => rebound[p]).ToArray();
                    var defaults = info.ConstructorParameterDefaults.ToArray();
                    if (info.RequiredConstructorParameters.Count > 0)
                    {
                        return new XmlTypeInfo(info.Type, outRootName, null, properties, outNamespace,
                            info.OnSerializing, info.OnSerialized, info.OnDeserializing, info.OnDeserialized, info.UnmappedMemberHandling,
                            info.CreateObjectWithArgs, constructorParameters, defaults,
                            info.RequiredConstructorParameters.Select(p => rebound[p]).ToArray());
                    }
                    return new XmlTypeInfo(info.Type, outRootName, null, properties, outNamespace,
                        info.OnSerializing, info.OnSerialized, info.OnDeserializing, info.OnDeserialized, info.UnmappedMemberHandling,
                        info.CreateObjectWithArgs, constructorParameters, defaults);
                }

                return new XmlTypeInfo(info.Type, outRootName, info.CreateObject, properties, outNamespace,
                    info.OnSerializing, info.OnSerialized, info.OnDeserializing, info.OnDeserialized, info.UnmappedMemberHandling);
            });

            return new XmlSerializerOptions { TypeInfoResolver = resolver };
        }

        private static string SerializePart(object value, PartInfo part)
        {
            if (IsScalarType(part.Type))
            {
                return SerializeScalar(value, part.Name, part.SerializeNamespace);
            }
            var options = _optionsCache.GetOrAdd((part.Type, part.Name, part.SerializeNamespace),
                key => CreatePartOptions(key.Item2, key.Item1, key.Item3));
            return XmlSerializer.Serialize(value, part.Type, options);
        }

        private static object DeserializePart(string xml, PartInfo part)
        {
            // xsi:nil unbinds to null before any type-specific conversion (body and
            // header parts share this path).
            if (IsNilXml(xml))
            {
                return NilValue(part.Type);
            }
            if (IsScalarType(part.Type))
            {
                return ConvertScalar(ReadElementText(xml), part.Type);
            }
            var options = _optionsCache.GetOrAdd((part.Type, part.Name, part.DeserializeNamespace),
                key => CreatePartOptions(key.Item2, key.Item1, key.Item3));
            return XmlSerializer.Deserialize(xml, part.Type, options);
        }

        // Scalar body/header parts are serialized with the WCF part name as the root
        // element. The System.Text.Xml serializer uses the type name for scalar roots
        // (and cannot be overridden through the public API), so the scalar element is
        // written directly. The text content is produced by STX (BCL-compatible) for
        // serialization and parsed with XmlConvert for deserialization.
        //
        // This is the single shared scalar path used for both body parts and headers. It
        // covers the built-in scalar types plus enums (wire form: member name) and char
        // (wire form: decimal code point). Since the BCL code-point char change, STX and
        // BCL XmlSerializer agree on every type listed here, including char; the stock
        // oracle pins live in tests/System.Text.Xml.CoreWCF.Tests/ScalarWireTests.cs.
        internal static bool IsScalarType(Type type)
        {
            Type t = Nullable.GetUnderlyingType(type) ?? type;
            return t == typeof(string) || t == typeof(bool) || t == typeof(int) || t == typeof(long)
                || t == typeof(short) || t == typeof(ushort) || t == typeof(byte) || t == typeof(sbyte)
                || t == typeof(uint) || t == typeof(ulong)
                || t == typeof(double) || t == typeof(float)
                || t == typeof(decimal) || t == typeof(Guid) || t == typeof(DateTime) || t == typeof(TimeSpan)
                || t == typeof(char) || t.IsEnum;
        }

        private static string SerializeScalar(object value, string name, string namespaceUri)
        {
            var sw = new StringWriter();
            using (var w = XmlWriter.Create(sw, new XmlWriterSettings { OmitXmlDeclaration = true }))
            {
                w.WriteStartElement(name, namespaceUri);
                if (value == null)
                {
                    // Stock wire form for a null scalar: xsi:nil with no content.
                    w.WriteAttributeString("nil", XsiNamespace, "true");
                }
                else
                {
                    w.WriteString(GetScalarText(value));
                }
                w.WriteEndElement();
                w.Flush();
            }
            return sw.ToString();
        }

        private static string GetScalarText(object value)
        {
            string xml = XmlSerializer.Serialize(value, value.GetType(), (XmlSerializerOptions)null);
            var doc = new XmlDocument();
            doc.Load(new StringReader(xml));
            return doc.DocumentElement.InnerText ?? string.Empty;
        }

        internal static object ConvertScalar(string text, Type type)
        {
            Type t = Nullable.GetUnderlyingType(type) ?? type;
            if (t == typeof(string)) return text;
            if (t == typeof(bool)) return XmlConvert.ToBoolean(text);
            if (t == typeof(int)) return XmlConvert.ToInt32(text);
            if (t == typeof(long)) return XmlConvert.ToInt64(text);
            if (t == typeof(short)) return XmlConvert.ToInt16(text);
            if (t == typeof(ushort)) return XmlConvert.ToUInt16(text);
            if (t == typeof(byte)) return XmlConvert.ToByte(text);
            if (t == typeof(sbyte)) return XmlConvert.ToSByte(text);
            if (t == typeof(uint)) return XmlConvert.ToUInt32(text);
            if (t == typeof(ulong)) return XmlConvert.ToUInt64(text);
            if (t == typeof(double)) return XmlConvert.ToDouble(text);
            if (t == typeof(float)) return XmlConvert.ToSingle(text);
            if (t == typeof(decimal)) return XmlConvert.ToDecimal(text);
            if (t == typeof(Guid)) return XmlConvert.ToGuid(text);
            // RoundtripKind preserves the wire form's offset and kind exactly as the BCL
            // XmlSerializer does (pinned by StockOraclePins.DateTimeReadsMatchRoundtripKind);
            // Utc mode previously rewrote offset-bearing values.
            if (t == typeof(DateTime)) return XmlConvert.ToDateTime(text, XmlDateTimeSerializationMode.RoundtripKind);
            if (t == typeof(TimeSpan)) return XmlConvert.ToTimeSpan(text);
            if (t == typeof(char))
            {
                // Wire form is the decimal code point (BCL-compatible). Stock accepts
                // whitespace-padded values (oracle recording), so trim before parsing.
                uint codePoint = XmlConvert.ToUInt32(text.Trim());
                if (codePoint > 0xFFFF)
                {
                    throw new FormatException($"The character code point {codePoint} is outside the Unicode range.");
                }
                return (char)codePoint;
            }
            if (t.IsEnum)
            {
                // Stock parses enum values as exact, case-sensitive member names only;
                // numeric text ("7"), other case variants and comma-separated combinations
                // are rejected (stock oracle recording). Enum.Parse would wrongly accept
                // numbers and comma lists, so match the member names directly and parse
                // only the verified match.
                // ponytail: Enum.GetNames allocates per read; add a per-type cache if enum
                // parts ever show up in a hot path.
                foreach (string name in Enum.GetNames(t))
                {
                    if (string.Equals(name, text, StringComparison.Ordinal))
                    {
                        return Enum.Parse(t, name, ignoreCase: false);
                    }
                }
                throw new InvalidOperationException($"Value '{text}' is not a valid {t.Name}.");
            }
            throw new NotSupportedException($"Unsupported scalar type: {t.FullName}.");
        }

        private const string XsiNamespace = "http://www.w3.org/2001/XMLSchema-instance";

        // xsi:nil detection shared by body parts and headers so the null semantics are
        // defined once. Stock behavior (recorded against BCL XmlSerializer): nil unbinds
        // to null for reference types and Nullable<T>; a non-nullable value type cannot
        // represent null and fails like the stock formatter does.
        internal static bool IsNilXml(string xml)
        {
            var doc = new XmlDocument();
            doc.Load(new StringReader(xml));
            // XML Schema boolean lexical forms: "true" and "1" (whitespace-padded variants
            // included) mark the element nil and stock unbinds both spellings to null.
            // Anything else - including "false"/"0" - is ordinary content, not nil.
            string value = doc.DocumentElement?.GetAttribute("nil", XsiNamespace)?.Trim();
            return value == "true" || value == "1";
        }

        internal static object NilValue(Type type)
        {
            if (type.IsValueType && Nullable.GetUnderlyingType(type) is null)
            {
                throw new InvalidOperationException($"The element is marked xsi:nil but '{type.FullName}' cannot represent null.");
            }
            return null;
        }

        private static string ReadElementText(string xml)
        {
            var doc = new XmlDocument();
            doc.Load(new StringReader(xml));
            return doc.DocumentElement.InnerText ?? string.Empty;
        }

        // Reads the element the reader is positioned on, producing its XML text
        // with the namespace preserved, then advances the reader past the element.
        internal static string ReadElementToString(XmlDictionaryReader reader)
        {
            var sw = new StringWriter();
            using (var writer = XmlWriter.Create(sw, new XmlWriterSettings { OmitXmlDeclaration = true }))
            {
                WriteElement(reader, writer);
                writer.Flush();
            }
            reader.Read();
            return sw.ToString();
        }

        private static void WriteElement(XmlDictionaryReader reader, XmlWriter writer)
        {
            bool isEmpty = reader.IsEmptyElement;
            writer.WriteStartElement(reader.LocalName, reader.NamespaceURI);
            while (reader.MoveToNextAttribute())
            {
                // Preserve the attribute's namespace (a prefix-only copy would lose it).
                writer.WriteAttributeString(reader.LocalName, reader.NamespaceURI, reader.Value);
            }
            if (isEmpty)
            {
                writer.WriteEndElement();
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
                            writer.WriteAttributeString(reader.LocalName, reader.NamespaceURI, reader.Value);
                        }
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
                else
                {
                    reader.Read();
                }
            }
            writer.WriteEndElement();
        }
    }
}
