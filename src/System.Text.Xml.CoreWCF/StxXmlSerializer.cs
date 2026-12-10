// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Buffers;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Xml;
using CoreWCF.Channels;
using System.Text.Xml;
using System.Text.Xml.Serialization;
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
    // (WithAddedModifier) or explicit collection XmlTypeInfo because the public
    // System.Text.Xml surface resolves scalar/collection root names before TypeInfoResolver.
    internal sealed class StxXmlSerializer
    {
        internal const string XsiNamespace = "http://www.w3.org/2001/XMLSchema-instance";
        internal const string XmlnsNamespace = "http://www.w3.org/2000/xmlns/";
        private const string XmlNamespace = "http://www.w3.org/XML/1998/namespace";
        private const string UnqualifiedMismatchNamespace = "urn:stx-corewcf:unqualified-mismatch";
        private const int MaxRetainedBufferCapacity = 64 * 1024;
        private const NumberStyles FloatingStyle = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent;
        private const NumberStyles UnsignedStyle = NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite;

        private static readonly string[] s_timeOnlyFormats = ["HH:mm:ss", "HH:mm:ss.FFFFFFF"];
        private static readonly XmlSerializerOptions s_plainReflectionOptions = CreatePlainReflectionOptions();
        private static readonly Utf8XmlReaderOptions s_tokenReaderOptions = new()
        {
            MaxDepth = 256,
            MaxNameLength = 65536,
            MaxAttributes = 256
        };

        [ThreadStatic]
        private static ArrayBufferWriter<byte> t_buffer;

        private readonly string _rootName;
        private readonly string _rootNamespace;
        private readonly bool _hasReturnValue;
        private readonly PartInfo[] _bodyParts;
        private readonly PartInfo[] _headerParts;
        private readonly bool _isTypedMessage;
        private readonly XmlSerializerContext _serializerContext;

        private enum PartFastMode : byte
        {
            RebuildOptions = 0,
            ExactNamespaceMatch = 1,
            EmptyToContractNamespace = 2
        }

        private sealed class PartFastPlan
        {
            public PartFastMode Mode { get; }
            public string NativeRootName { get; }
            public XmlSerializerOptions RebuildOptions { get; }

            public PartFastPlan(PartFastMode mode, string nativeRootName, XmlSerializerOptions rebuildOptions)
            {
                Mode = mode;
                NativeRootName = nativeRootName;
                RebuildOptions = rebuildOptions;
            }
        }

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
            bool isTypedMessage,
            XmlSerializerContext serializerContext = null)
        {
            _rootName = rootName;
            _rootNamespace = rootNamespace;
            _hasReturnValue = hasReturnValue;
            _bodyParts = bodyParts ?? Array.Empty<PartInfo>();
            _headerParts = headerParts ?? Array.Empty<PartInfo>();
            _isTypedMessage = isTypedMessage;
            _serializerContext = serializerContext;
        }

        public void SerializeBody(XmlDictionaryWriter writer, object returnValue, object[] parameters)
        {
            ArgumentNullException.ThrowIfNull(writer);
            ArgumentNullException.ThrowIfNull(parameters);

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
                WritePart(writer, returnValue, _bodyParts[0], _serializerContext);
            }
            for (int i = index; i < _bodyParts.Length; i++)
            {
                WritePart(writer, parameters[_bodyParts[i].Index], _bodyParts[i], _serializerContext);
            }
            if (_rootName != null)
            {
                writer.WriteEndElement();
            }
        }

        public object DeserializeBody(XmlDictionaryReader reader, object[] parameters)
        {
            ArgumentNullException.ThrowIfNull(reader);
            ArgumentNullException.ThrowIfNull(parameters);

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
                    // positioned past it, and initializes omitted value-type parts to default(T).
                    reader.Read();
                    return InitializeOmittedBodyResults(parameters);
                }
                reader.Read();
            }

            object[] results = new object[_bodyParts.Length];
            for (int i = 0; i < _bodyParts.Length; i++)
            {
                PartInfo part = _bodyParts[i];
                // Omitted optional/null parts leave the reader at a later part's element
                // or the wrapper's end element; keep the reader untouched and assign default(T).
                if (!reader.IsStartElement(part.Name, part.DeserializeNamespace))
                {
                    results[i] = DefaultValue(part.Type);
                    continue;
                }
                results[i] = DeserializePart(reader, part, _serializerContext);
            }

            if (_rootName != null)
            {
                if (reader.MoveToContent() != XmlNodeType.EndElement)
                {
                    throw new XmlException($"Expected body root end element '{_rootName}' in namespace '{_rootNamespace}' but found {reader.NodeType} '{reader.LocalName}' in namespace '{reader.NamespaceURI}'.");
                }
                reader.ReadEndElement();
            }
            else if (_bodyParts.Length > 0 && reader.IsStartElement())
            {
                throw new XmlException($"Unexpected body element '{reader.LocalName}' in namespace '{reader.NamespaceURI}'.");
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

        private object InitializeOmittedBodyResults(object[] parameters)
        {
            bool hasReturnValue = _hasReturnValue && !_isTypedMessage;
            int index = hasReturnValue ? 1 : 0;
            for (int i = index; i < _bodyParts.Length; i++)
            {
                parameters[_bodyParts[i].Index] = DefaultValue(_bodyParts[i].Type);
            }
            return hasReturnValue ? DefaultValue(_bodyParts[0].Type) : null;
        }

        public void SerializeHeaders(XmlDictionaryWriter writer, object[] headerValues)
        {
            ArgumentNullException.ThrowIfNull(writer);
            ArgumentNullException.ThrowIfNull(headerValues);

            for (int i = 0; i < _headerParts.Length; i++)
            {
                WritePart(writer, headerValues[i], _headerParts[i], _serializerContext);
            }
        }

        internal MessageHeader[] CreateMessageHeaders(object[] headerValues)
        {
            ArgumentNullException.ThrowIfNull(headerValues);

            var headers = new MessageHeader[_headerParts.Length];
            for (int i = 0; i < _headerParts.Length; i++)
            {
                headers[i] = new StxPartMessageHeader(_headerParts[i], headerValues[i], _serializerContext);
            }
            return headers;
        }

        public object[] DeserializeHeaders(XmlDictionaryReader reader)
        {
            ArgumentNullException.ThrowIfNull(reader);

            object[] results = new object[_headerParts.Length];
            if (reader.IsEmptyElement)
            {
                for (int i = 0; i < _headerParts.Length; i++)
                {
                    results[i] = DefaultValue(_headerParts[i].Type);
                }
                reader.Read();
                return results;
            }

            reader.Read();
            for (int i = 0; i < _headerParts.Length; i++)
            {
                PartInfo part = _headerParts[i];
                if (!reader.IsStartElement(part.Name, part.DeserializeNamespace))
                {
                    results[i] = DefaultValue(part.Type);
                    continue;
                }
                results[i] = DeserializePart(reader, part, _serializerContext);
            }
            if (reader.MoveToContent() == XmlNodeType.EndElement)
            {
                reader.ReadEndElement();
            }
            return results;
        }

        private static void WritePart(XmlDictionaryWriter writer, object value, PartInfo part, XmlSerializerContext serializerContext)
        {
            if (IsScalarType(part.Type))
            {
                writer.WriteStartElement(part.Name, part.SerializeNamespace);
                if (value == null)
                {
                    if (part.Type.IsValueType && Nullable.GetUnderlyingType(part.Type) is null)
                    {
                        throw new InvalidOperationException($"Null cannot represent '{part.Type}'.");
                    }
                    // Stock wire form for a null scalar: xsi:nil with no content.
                    writer.WriteAttributeString("nil", XsiNamespace, "true");
                }
                else
                {
                    string text = FormatScalar(value, part.Type);
                    if (text.Length > 0)
                    {
                        writer.WriteString(text);
                    }
                }
                writer.WriteEndElement();
                return;
            }

            if (value == null)
            {
                if (part.Type.IsValueType && Nullable.GetUnderlyingType(part.Type) is null)
                {
                    throw new InvalidOperationException($"Null cannot represent '{part.Type}'.");
                }
                writer.WriteStartElement(part.Name, part.SerializeNamespace);
                writer.WriteAttributeString("nil", XsiNamespace, "true");
                writer.WriteEndElement();
                return;
            }

            WriteNonScalarPart(writer, value, part, serializerContext, contentsOnly: false);
        }

        private static void WriteNonScalarPart(XmlDictionaryWriter writer, object value, PartInfo part, XmlSerializerContext serializerContext, bool contentsOnly)
        {
            if (IsCollectionType(part.Type))
            {
                byte[] collectionUtf8 = SerializeNonScalarPartToUtf8Bytes(value, part, serializerContext);
                WriteUtf8XmlToDictionaryWriter(collectionUtf8, writer, rootNameOverride: null, rootNamespaceOverride: null, defaultEmptyElementNamespace: null, contentsOnly);
                return;
            }

            PartFastPlan plan = GetPartFastPlan(part.Type, part.Name, part.SerializeNamespace, serializerContext);
            if (plan.Mode != PartFastMode.RebuildOptions)
            {
                string promoteNs = plan.Mode == PartFastMode.EmptyToContractNamespace ? part.SerializeNamespace : null;
                if (serializerContext is not null)
                {
                    ArrayBufferWriter<byte> buffer = RentBuffer();
                    try
                    {
                        if (serializerContext.TrySerialize(part.Type, value, buffer))
                        {
                            WriteUtf8XmlToDictionaryWriter(buffer.WrittenSpan, writer, part.Name, part.SerializeNamespace, promoteNs, contentsOnly);
                            return;
                        }
                    }
                    finally
                    {
                        ReturnBuffer(buffer);
                    }

                    byte[] ctxUtf8 = XmlSerializer.SerializeToUtf8Bytes(value, part.Type, serializerContext);
                    WriteUtf8XmlToDictionaryWriter(ctxUtf8, writer, part.Name, part.SerializeNamespace, promoteNs, contentsOnly);
                    return;
                }

                byte[] fastUtf8 = XmlSerializer.SerializeToUtf8Bytes(value, part.Type, s_plainReflectionOptions);
                WriteUtf8XmlToDictionaryWriter(fastUtf8, writer, part.Name, part.SerializeNamespace, promoteNs, contentsOnly);
                return;
            }

            byte[] utf8 = XmlSerializer.SerializeToUtf8Bytes(value, part.Type, plan.RebuildOptions);
            WriteUtf8XmlToDictionaryWriter(utf8, writer, rootNameOverride: null, rootNamespaceOverride: null, defaultEmptyElementNamespace: null, contentsOnly);
        }

        internal static byte[] SerializeNonScalarPartToUtf8Bytes(object value, PartInfo part, XmlSerializerContext serializerContext = null)
        {
            if (IsCollectionType(part.Type))
            {
                var typeInfo = GetCollectionTypeInfo(part.Name, part.Type, part.SerializeNamespace);
                var collectionOptions = serializerContext is not null
                    ? GetContextCollectionOptions(serializerContext)
                    : s_collectionPartOptions;
                return XmlSerializer.SerializeToUtf8Bytes(value, collectionOptions, typeInfo);
            }
            var options = GetPartOptions(part.Name, part.Type, part.SerializeNamespace, serializerContext);
            return XmlSerializer.SerializeToUtf8Bytes(value, part.Type, options);
        }

        // Caches frozen options per part (type, name, namespace, context) so contract
        // resolution and property reconstruction are not repeated on every message.
        private static readonly XmlSerializerOptions s_collectionPartOptions = CreateCollectionPartOptions();
        private static readonly ConcurrentDictionary<XmlSerializerContext, XmlSerializerOptions> _contextCollectionOptionsCache = new();
        private static readonly ConcurrentDictionary<(Type, string, string, XmlSerializerContext), XmlSerializerOptions> _optionsCache = new();
        private static readonly ConcurrentDictionary<(Type, string, string, XmlSerializerContext), PartFastPlan> _fastPlanCache = new();
        private static readonly ConcurrentDictionary<(Type, string, string), XmlTypeInfo> _collectionTypeInfoCache = new();
        private static readonly ConcurrentDictionary<Type, EnumContract> _enumContracts = new();

        private static XmlSerializerOptions CreatePlainReflectionOptions()
        {
            var options = new XmlSerializerOptions();
            options.MakeReadOnly(populateMissingResolver: true);
            return options;
        }

        private static XmlSerializerOptions CreateCollectionPartOptions()
        {
            var options = new XmlSerializerOptions { UseXsiTypeDiscriminator = true };
            options.MakeReadOnly(populateMissingResolver: true);
            return options;
        }

        private static XmlSerializerOptions GetContextCollectionOptions(XmlSerializerContext context)
        {
            return _contextCollectionOptionsCache.GetOrAdd(context, static ctx =>
            {
                var options = new XmlSerializerOptions { TypeInfoResolver = ctx, UseXsiTypeDiscriminator = true };
                options.MakeReadOnly();
                return options;
            });
        }

        private static PartFastPlan GetPartFastPlan(Type rootType, string rootName, string namespaceUri, XmlSerializerContext serializerContext)
        {
            return _fastPlanCache.GetOrAdd((rootType, rootName, namespaceUri ?? string.Empty, serializerContext),
                static key => BuildPartFastPlan(key.Item1, key.Item2, key.Item3, key.Item4));
        }

        private static PartFastPlan BuildPartFastPlan(Type rootType, string rootName, string namespaceUri, XmlSerializerContext serializerContext)
        {
            IXmlTypeInfoResolver baseResolver = (IXmlTypeInfoResolver)serializerContext ?? ReflectionXmlTypeInfoResolver.Instance;
            XmlTypeInfo rootInfo;
            try
            {
                rootInfo = baseResolver.GetTypeInfo(rootType);
            }
            catch
            {
                return new PartFastPlan(PartFastMode.RebuildOptions, rootName, GetPartOptions(rootName, rootType, namespaceUri, serializerContext));
            }

            if (rootInfo is null || !rootType.IsClass || rootType == typeof(object) || rootType.IsAbstract)
            {
                return new PartFastPlan(PartFastMode.RebuildOptions, rootName, GetPartOptions(rootName, rootType, namespaceUri, serializerContext));
            }

            string targetNs = namespaceUri ?? string.Empty;
            string nativeRootNs = rootInfo.RootName.Namespace ?? string.Empty;
            PartFastMode candidateMode;
            if (string.Equals(nativeRootNs, targetNs, StringComparison.Ordinal))
            {
                candidateMode = PartFastMode.ExactNamespaceMatch;
            }
            else if (nativeRootNs.Length == 0)
            {
                candidateMode = PartFastMode.EmptyToContractNamespace;
            }
            else
            {
                return new PartFastPlan(PartFastMode.RebuildOptions, rootName, GetPartOptions(rootName, rootType, targetNs, serializerContext));
            }

            string expectedMemberNs = candidateMode == PartFastMode.ExactNamespaceMatch ? targetNs : string.Empty;
            var visiting = new HashSet<Type>();
            if (!IsGraphEligibleForDirectFastMode(rootInfo, baseResolver, expectedMemberNs, targetNs, candidateMode, visiting))
            {
                return new PartFastPlan(PartFastMode.RebuildOptions, rootName, GetPartOptions(rootName, rootType, targetNs, serializerContext));
            }

            return new PartFastPlan(candidateMode, rootInfo.RootName.Name, null);
        }

        private static bool IsGraphEligibleForDirectFastMode(
            XmlTypeInfo info,
            IXmlTypeInfoResolver baseResolver,
            string expectedMemberNs,
            string contractNs,
            PartFastMode mode,
            HashSet<Type> visiting)
        {
            if (info is null || (info.DerivedTypes is { Count: > 0 }))
            {
                return false;
            }

            if (!visiting.Add(info.Type))
            {
                return true;
            }

            foreach (XmlPropertyInfo p in info.Properties)
            {
                if (p.Kind == XmlMemberKind.Element)
                {
                    if (!string.Equals(p.NamespaceUri, expectedMemberNs, StringComparison.Ordinal))
                    {
                        return false;
                    }
                }

                Type memberType = Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType;
                if (IsScalarType(memberType))
                {
                    continue;
                }

                if (memberType == typeof(object) || memberType.IsAbstract || memberType.IsInterface)
                {
                    return false;
                }

                if (IsCollectionType(memberType))
                {
                    if (mode == PartFastMode.EmptyToContractNamespace && contractNs.Length != 0)
                    {
                        return false;
                    }

                    Type itemType = TryGetCollectionElementType(memberType);
                    if (itemType is null)
                    {
                        return false;
                    }

                    Type actualItem = Nullable.GetUnderlyingType(itemType) ?? itemType;
                    if (!IsScalarType(actualItem))
                    {
                        if (actualItem == typeof(object) || actualItem.IsAbstract || actualItem.IsInterface || IsCollectionType(actualItem))
                        {
                            return false;
                        }

                        XmlTypeInfo itemInfo;
                        try
                        {
                            itemInfo = baseResolver.GetTypeInfo(actualItem);
                        }
                        catch
                        {
                            return false;
                        }

                        if (!IsGraphEligibleForDirectFastMode(itemInfo, baseResolver, expectedMemberNs, contractNs, mode, visiting))
                        {
                            return false;
                        }
                    }
                    continue;
                }

                XmlTypeInfo childInfo;
                try
                {
                    childInfo = baseResolver.GetTypeInfo(memberType);
                }
                catch
                {
                    return false;
                }

                if (!IsGraphEligibleForDirectFastMode(childInfo, baseResolver, expectedMemberNs, contractNs, mode, visiting))
                {
                    return false;
                }
            }

            return true;
        }

        private static Type TryGetCollectionElementType(Type collectionType)
        {
            if (collectionType.IsArray)
            {
                return collectionType.GetArrayRank() == 1 ? collectionType.GetElementType() : null;
            }

            if (collectionType.IsGenericType)
            {
                Type def = collectionType.GetGenericTypeDefinition();
                if (def == typeof(List<>) || def == typeof(IList<>) || def == typeof(ICollection<>) || def == typeof(IEnumerable<>))
                {
                    return collectionType.GetGenericArguments()[0];
                }
            }

            return null;
        }

        internal static XmlSerializerOptions GetPartOptions(string rootName, Type rootType, string namespaceUri, XmlSerializerContext serializerContext = null)
        {
            return _optionsCache.GetOrAdd((rootType, rootName, namespaceUri ?? string.Empty, serializerContext),
                static key => CreatePartOptions(key.Item2, key.Item1, key.Item3, key.Item4));
        }

        internal static XmlTypeInfo GetCollectionTypeInfo(string rootName, Type rootType, string namespaceUri)
        {
            return _collectionTypeInfoCache.GetOrAdd((rootType, rootName, namespaceUri),
                static key => new XmlTypeInfo(key.Item1, key.Item2, null, Array.Empty<XmlPropertyInfo>(), key.Item3));
        }

        // WCF emits object element members in the contract namespace, but the reflection metadata
        // leaves members with an empty namespace. Rebuild the metadata with the contract
        // namespace for element members that did not declare one explicitly (leaving unqualified
        // [XmlAttribute] and [XmlText] members in the empty namespace), and use the given root
        // name for the top-level type. The rebuild must preserve every other capability of
        // the resolved definition (lifecycle callbacks, unmapped-member policy, creator
        // plans), so it forwards them through the fullest public constructor each shape
        // supports; creator argument members are re-bound to the rebuilt instances because
        // the constructors validate against exact member identity.
        internal static XmlSerializerOptions CreatePartOptions(string rootName, Type rootType, string namespaceUri, XmlSerializerContext serializerContext = null)
        {
            IXmlTypeInfoResolver baseResolver = (IXmlTypeInfoResolver)serializerContext ?? ReflectionXmlTypeInfoResolver.Instance;
            var resolver = XmlTypeInfoResolver.WithAddedModifier(baseResolver, info =>
            {
                bool isRoot = info.Type == rootType;
                return RebuildTypeInfo(info, isRoot ? rootName : info.RootName.Name, isRoot ? namespaceUri : info.RootName.Namespace, namespaceUri);
            });

            var options = new XmlSerializerOptions { TypeInfoResolver = resolver, UseXsiTypeDiscriminator = true };
            options.MakeReadOnly();
            return options;
        }

        private static XmlTypeInfo RebuildTypeInfo(XmlTypeInfo info, string outRootName, string outNamespace, string memberNamespace)
        {
            var properties = info.Properties.Select(p =>
            {
                var rebuilt = new XmlPropertyInfo(
                    p.Name, p.PropertyType, p.Get, p.Set, p.Kind,
                    p.Kind == XmlMemberKind.Element && p.NamespaceUri.Length == 0 ? memberNamespace : p.NamespaceUri,
                    p.IsRequired, p.Order, p.ShouldSerialize,
                    p.IsGetNullable, p.IsSetNullable, p.IgnoreCondition, p.ObjectCreationHandling);
                if (p.CollectionItemName is not null || p.CollectionItemNamespace is not null)
                {
                    rebuilt = rebuilt.WithCollectionItem(p.CollectionItemName, p.CollectionItemNamespace);
                }
                return rebuilt;
            }).ToList();

            // Map each original member instance to its rebuilt counterpart so creator
            // plans keep their exact-member identity across the rebuild.
            var rebound = new Dictionary<XmlPropertyInfo, XmlPropertyInfo>();
            for (int i = 0; i < info.Properties.Count; i++)
            {
                rebound[info.Properties[i]] = properties[i];
            }

            XmlTypeInfo rebuiltBase;
            if (info.CreateObjectWithArgs != null)
            {
                var constructorParameters = info.ConstructorParameters.Select(p => rebound[p]).ToArray();
                var defaults = info.ConstructorParameterDefaults.ToArray();
                if (info.RequiredConstructorParameters.Count > 0)
                {
                    rebuiltBase = new XmlTypeInfo(info.Type, outRootName, null, properties, outNamespace,
                        info.OnSerializing, info.OnSerialized, info.OnDeserializing, info.OnDeserialized, info.UnmappedMemberHandling,
                        info.CreateObjectWithArgs, constructorParameters, defaults,
                        info.RequiredConstructorParameters.Select(p => rebound[p]).ToArray());
                }
                else
                {
                    rebuiltBase = new XmlTypeInfo(info.Type, outRootName, null, properties, outNamespace,
                        info.OnSerializing, info.OnSerialized, info.OnDeserializing, info.OnDeserialized, info.UnmappedMemberHandling,
                        info.CreateObjectWithArgs, constructorParameters, defaults);
                }
            }
            else
            {
                rebuiltBase = new XmlTypeInfo(info.Type, outRootName, info.CreateObject, properties, outNamespace,
                    info.OnSerializing, info.OnSerialized, info.OnDeserializing, info.OnDeserialized, info.UnmappedMemberHandling);
            }

            if (info.DerivedTypes is { Count: > 0 } derived)
            {
                var rebuiltDerived = derived.Select(kvp => new KeyValuePair<string, XmlTypeInfo>(
                    kvp.Key,
                    RebuildTypeInfo(kvp.Value, kvp.Value.RootName.Name, kvp.Value.RootName.Namespace, memberNamespace))).ToArray();
                return rebuiltBase.WithDerivedTypes(rebuiltDerived);
            }

            return rebuiltBase;
        }

        private static object DeserializePart(XmlDictionaryReader reader, PartInfo part, XmlSerializerContext serializerContext)
        {
            return DeserializePart(reader, part.Type, part.Name, part.DeserializeNamespace, serializerContext);
        }

        internal static object DeserializePart(XmlDictionaryReader reader, Type type, string name, string deserializeNamespace, XmlSerializerContext serializerContext = null)
        {
            if (reader.NodeType == XmlNodeType.None)
            {
                reader.MoveToContent();
            }

            // xsi:nil unbinds to null before any type-specific conversion (body and
            // header parts share this path).
            if (IsNilElement(reader))
            {
                object nilValue = NilValue(type);
                reader.Skip();
                return nilValue;
            }

            if (IsScalarType(type))
            {
                return ConvertScalar(reader.ReadElementContentAsString(), type);
            }

            if (IsCollectionType(type))
            {
                ArrayBufferWriter<byte> colBuf = RentBuffer();
                try
                {
                    CopyReaderElementToUtf8Buffer(reader, colBuf, rootNameOverride: null, stripContractNamespace: null);
                    reader.Read();
                    var typeInfo = GetCollectionTypeInfo(name, type, deserializeNamespace);
                    var collectionOptions = serializerContext is not null
                        ? GetContextCollectionOptions(serializerContext)
                        : s_collectionPartOptions;
                    return XmlSerializer.Deserialize(colBuf.WrittenSpan, collectionOptions, typeInfo);
                }
                finally
                {
                    ReturnBuffer(colBuf);
                }
            }

            PartFastPlan plan = GetPartFastPlan(type, name, deserializeNamespace, serializerContext);
            ArrayBufferWriter<byte> buffer = RentBuffer();
            try
            {
                if (plan.Mode != PartFastMode.RebuildOptions)
                {
                    string stripNs = plan.Mode == PartFastMode.EmptyToContractNamespace ? (deserializeNamespace ?? string.Empty) : null;
                    CopyReaderElementToUtf8Buffer(reader, buffer, plan.NativeRootName, stripNs);
                    reader.Read();
                    if (serializerContext is not null)
                    {
                        if (serializerContext.TryDeserialize(type, buffer.WrittenSpan, out object fastResult))
                        {
                            return fastResult;
                        }
                        return XmlSerializer.Deserialize(buffer.WrittenSpan, type, serializerContext);
                    }
                    return XmlSerializer.Deserialize(buffer.WrittenSpan, type, s_plainReflectionOptions);
                }

                CopyReaderElementToUtf8Buffer(reader, buffer, rootNameOverride: null, stripContractNamespace: null);
                reader.Read();
                return XmlSerializer.Deserialize(buffer.WrittenSpan, type, plan.RebuildOptions);
            }
            finally
            {
                ReturnBuffer(buffer);
            }
        }

        private static ArrayBufferWriter<byte> RentBuffer()
        {
            ArrayBufferWriter<byte> buf = t_buffer;
            if (buf is not null)
            {
                t_buffer = null;
                buf.ResetWrittenCount();
                return buf;
            }
            return new ArrayBufferWriter<byte>(4096);
        }

        private static void ReturnBuffer(ArrayBufferWriter<byte> buf)
        {
            if (buf.Capacity <= MaxRetainedBufferCapacity)
            {
                buf.ResetWrittenCount();
                t_buffer = buf;
            }
        }

        private static void CopyReaderElementToUtf8Buffer(
            XmlDictionaryReader reader,
            ArrayBufferWriter<byte> destination,
            string rootNameOverride,
            string stripContractNamespace)
        {
            var utf8Writer = new Utf8XmlWriter(
                destination,
                maxDepth: 256,
                maxNameLength: 65536,
                maxAttributes: 256,
                maxDocumentBytes: long.MaxValue,
                namespaceMode: true,
                lexicalMode: true);
            CopyElementToUtf8Writer(reader, utf8Writer, depth: 0, parentDefaultNs: string.Empty, rootNameOverride, stripContractNamespace);
            utf8Writer.Complete();
        }

        private static void CopyElementToUtf8Writer(
            XmlDictionaryReader reader,
            Utf8XmlWriter writer,
            int depth,
            string parentDefaultNs,
            string rootNameOverride,
            string stripContractNamespace)
        {
            string rawNs = reader.NamespaceURI ?? string.Empty;
            string effectiveNs;
            if (stripContractNamespace is not null)
            {
                if (string.Equals(rawNs, stripContractNamespace, StringComparison.Ordinal))
                {
                    effectiveNs = string.Empty;
                }
                else if (rawNs.Length == 0 && stripContractNamespace.Length != 0)
                {
                    effectiveNs = UnqualifiedMismatchNamespace;
                }
                else
                {
                    effectiveNs = rawNs;
                }
            }
            else
            {
                effectiveNs = rawNs;
            }

            string localName = (depth == 0 && rootNameOverride is not null) ? rootNameOverride : reader.LocalName;
            writer.StartElement(localName);
            if (!string.Equals(effectiveNs, parentDefaultNs, StringComparison.Ordinal))
            {
                writer.Attribute("xmlns", effectiveNs);
            }

            bool isEmpty = reader.IsEmptyElement;
            bool declaredXsi = false;
            List<(string Prefix, string Uri)> extraNs = null;
            int prefixSeq = 0;

            while (reader.MoveToNextAttribute())
            {
                string attrNs = reader.NamespaceURI ?? string.Empty;
                if (string.Equals(attrNs, XmlnsNamespace, StringComparison.Ordinal))
                {
                    continue;
                }

                if (attrNs.Length == 0)
                {
                    writer.Attribute(reader.LocalName, reader.Value);
                }
                else if (string.Equals(attrNs, XmlNamespace, StringComparison.Ordinal))
                {
                    writer.Attribute("xml:" + reader.LocalName, reader.Value);
                }
                else if (string.Equals(attrNs, XsiNamespace, StringComparison.Ordinal))
                {
                    if (!declaredXsi)
                    {
                        writer.Attribute("xmlns:xsi", XsiNamespace);
                        declaredXsi = true;
                    }
                    writer.Attribute("xsi:" + reader.LocalName, reader.Value);
                }
                else
                {
                    string prefix = null;
                    if (extraNs is not null)
                    {
                        for (int i = 0; i < extraNs.Count; i++)
                        {
                            if (string.Equals(extraNs[i].Uri, attrNs, StringComparison.Ordinal))
                            {
                                prefix = extraNs[i].Prefix;
                                break;
                            }
                        }
                    }

                    if (prefix is null)
                    {
                        prefix = "p" + (++prefixSeq).ToString(CultureInfo.InvariantCulture);
                        extraNs ??= new List<(string, string)>(2);
                        extraNs.Add((prefix, attrNs));
                        writer.Attribute("xmlns:" + prefix, attrNs);
                    }
                    writer.Attribute(prefix + ":" + reader.LocalName, reader.Value);
                }
            }

            reader.MoveToElement();
            if (!isEmpty)
            {
                reader.Read();
                while (reader.NodeType != XmlNodeType.EndElement && reader.NodeType != XmlNodeType.None)
                {
                    if (reader.NodeType == XmlNodeType.Element)
                    {
                        CopyElementToUtf8Writer(reader, writer, depth + 1, effectiveNs, rootNameOverride: null, stripContractNamespace);
                        reader.Read();
                    }
                    else if (reader.NodeType == XmlNodeType.Text || reader.NodeType == XmlNodeType.CDATA
                        || reader.NodeType == XmlNodeType.Whitespace || reader.NodeType == XmlNodeType.SignificantWhitespace)
                    {
                        writer.Text(reader.Value);
                        reader.Read();
                    }
                    else if (reader.NodeType == XmlNodeType.Comment)
                    {
                        writer.Comment(reader.Value);
                        reader.Read();
                    }
                    else if (reader.NodeType == XmlNodeType.ProcessingInstruction)
                    {
                        writer.ProcessingInstruction(reader.Name, reader.Value);
                        reader.Read();
                    }
                    else
                    {
                        reader.Read();
                    }
                }
            }

            writer.EndElement();
        }

        private static void WriteUtf8XmlToDictionaryWriter(
            ReadOnlySpan<byte> utf8,
            XmlDictionaryWriter writer,
            string rootNameOverride,
            string rootNamespaceOverride,
            string defaultEmptyElementNamespace,
            bool contentsOnly)
        {
            var reader = new Utf8XmlTokenReader(utf8, isFinalBlock: true, new Utf8XmlReaderState(s_tokenReaderOptions));
            var nsBindings = new List<(int Depth, string Prefix, string Uri)>(4);
            List<(string Prefix, string LocalName, string Value)> pendingAttrs = null;

            bool hasPendingStart = false;
            string pendingPrefix = null;
            string pendingLocalName = null;
            int pendingDepth = 0;

            void FlushPendingStart()
            {
                if (!hasPendingStart)
                {
                    return;
                }
                hasPendingStart = false;

                string elemNs = ResolveNamespace(nsBindings, pendingPrefix, isAttribute: false);
                if (elemNs.Length == 0 && defaultEmptyElementNamespace is not null)
                {
                    elemNs = defaultEmptyElementNamespace;
                }

                if (pendingDepth == 0)
                {
                    if (!contentsOnly)
                    {
                        writer.WriteStartElement(rootNameOverride ?? pendingLocalName, rootNamespaceOverride ?? elemNs);
                    }
                }
                else
                {
                    writer.WriteStartElement(pendingLocalName, elemNs);
                }

                if (pendingAttrs is { Count: > 0 })
                {
                    for (int i = 0; i < pendingAttrs.Count; i++)
                    {
                        var attr = pendingAttrs[i];
                        string attrNs = attr.Prefix.Length == 0 ? string.Empty : ResolveNamespace(nsBindings, attr.Prefix, isAttribute: true);
                        if (string.Equals(attrNs, XmlNamespace, StringComparison.Ordinal))
                        {
                            writer.WriteAttributeString("xml", attr.LocalName, null, attr.Value);
                        }
                        else
                        {
                            writer.WriteAttributeString(attr.LocalName, attrNs, attr.Value);
                        }
                    }
                    pendingAttrs.Clear();
                }
            }

            while (reader.Read())
            {
                switch (reader.TokenType)
                {
                    case XmlTokenType.StartElement:
                        FlushPendingStart();
                        hasPendingStart = true;
                        pendingDepth = reader.CurrentDepth - 1;
                        pendingPrefix = reader.PrefixSpan.IsEmpty ? string.Empty : reader.GetPrefix();
                        pendingLocalName = reader.GetLocalName();
                        break;

                    case XmlTokenType.Attribute:
                        if (reader.PrefixSpan.IsEmpty && reader.LocalNameEquals("xmlns"u8))
                        {
                            nsBindings.Add((pendingDepth, string.Empty, reader.GetString()));
                        }
                        else if (reader.PrefixEquals("xmlns"u8))
                        {
                            nsBindings.Add((pendingDepth, reader.GetLocalName(), reader.GetString()));
                        }
                        else
                        {
                            pendingAttrs ??= new List<(string, string, string)>(4);
                            pendingAttrs.Add((
                                reader.PrefixSpan.IsEmpty ? string.Empty : reader.GetPrefix(),
                                reader.GetLocalName(),
                                reader.GetString()));
                        }
                        break;

                    case XmlTokenType.Text:
                    case XmlTokenType.Whitespace:
                    case XmlTokenType.CData:
                        FlushPendingStart();
                        writer.WriteString(reader.GetString());
                        break;

                    case XmlTokenType.Comment:
                        FlushPendingStart();
                        writer.WriteComment(reader.GetString());
                        break;

                    case XmlTokenType.ProcessingInstruction:
                        FlushPendingStart();
                        writer.WriteProcessingInstruction(reader.GetName(), reader.GetString());
                        break;

                    case XmlTokenType.EndElement:
                        FlushPendingStart();
                        int endDepth = reader.CurrentDepth;
                        for (int i = nsBindings.Count - 1; i >= 0; i--)
                        {
                            if (nsBindings[i].Depth >= endDepth)
                            {
                                nsBindings.RemoveAt(i);
                            }
                            else
                            {
                                break;
                            }
                        }
                        if (!(contentsOnly && endDepth == 0))
                        {
                            writer.WriteEndElement();
                        }
                        break;
                }
            }
        }

        private static string ResolveNamespace(List<(int Depth, string Prefix, string Uri)> bindings, string prefix, bool isAttribute)
        {
            if (prefix.Length == 0 && isAttribute)
            {
                return string.Empty;
            }
            if (string.Equals(prefix, "xml", StringComparison.Ordinal))
            {
                return XmlNamespace;
            }
            for (int i = bindings.Count - 1; i >= 0; i--)
            {
                if (string.Equals(bindings[i].Prefix, prefix, StringComparison.Ordinal))
                {
                    return bindings[i].Uri;
                }
            }
            return string.Empty;
        }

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
                _ => throw new NotSupportedException($"Unsupported scalar type: {t.FullName}.")
            };
            GC.KeepAlive(value);
            return result;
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
            throw new NotSupportedException($"Unsupported scalar type: {t.FullName}.");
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

        private static bool ParseBoolean(string text) => text.AsSpan().Trim(" \t\r\n") switch
        {
            "true" or "1" => true,
            "false" or "0" => false,
            _ => throw new FormatException($"The string '{text}' is not a valid Boolean value.")
        };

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
            if (contract.OversizedMessage != null) throw new OverflowException(contract.OversizedMessage);
            long bits = Convert.ToInt64(value, CultureInfo.InvariantCulture);
            string[] names = contract.Names;
            long[] values = contract.Values;
            for (int i = 0; i < names.Length; i++)
            {
                if (values[i] == bits) return names[i];
            }
            if (!contract.IsFlags)
            {
                throw new InvalidOperationException($"Instance validation error: '{value}' is not a valid value for {contract.WriteDisplay}.");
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
                throw new InvalidOperationException($"Instance validation error: '{value}' is not a valid value for {contract.WriteDisplay}.");
            }
            return string.Join(' ', parts);
        }

        private static object ParseEnum(string text, Type enumType)
        {
            ArgumentNullException.ThrowIfNull(text);
            EnumContract contract = _enumContracts.GetOrAdd(enumType, static t => new EnumContract(t));
            if (contract.OversizedMessage != null) throw new OverflowException(contract.OversizedMessage);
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
                throw new InvalidOperationException($"Instance validation error: '{text}' is not a valid value for {enumType.Name}.");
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
                    throw new InvalidOperationException($"Instance validation error: '{token}' is not a valid value for global::{contract.WriteDisplay}.");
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

        private sealed class StxPartMessageHeader : MessageHeader
        {
            private readonly PartInfo _part;
            private readonly object _value;
            private readonly byte[] _utf8Element;
            private readonly string _promoteEmptyNs;

            public StxPartMessageHeader(PartInfo part, object value, XmlSerializerContext serializerContext)
            {
                _part = part;
                _value = value;
                if (value == null)
                {
                    if (part.Type.IsValueType && Nullable.GetUnderlyingType(part.Type) is null)
                    {
                        throw new InvalidOperationException($"Null cannot represent '{part.Type}'.");
                    }
                }
                else if (!IsScalarType(part.Type))
                {
                    if (!IsCollectionType(part.Type))
                    {
                        PartFastPlan plan = GetPartFastPlan(part.Type, part.Name, part.SerializeNamespace, serializerContext);
                        if (plan.Mode != PartFastMode.RebuildOptions)
                        {
                            _promoteEmptyNs = plan.Mode == PartFastMode.EmptyToContractNamespace ? part.SerializeNamespace : null;
                            _utf8Element = serializerContext is not null
                                ? XmlSerializer.SerializeToUtf8Bytes(value, part.Type, serializerContext)
                                : XmlSerializer.SerializeToUtf8Bytes(value, part.Type, s_plainReflectionOptions);
                            return;
                        }
                    }
                    _utf8Element = SerializeNonScalarPartToUtf8Bytes(value, part, serializerContext);
                }
            }

            public override string Name => _part.Name;

            public override string Namespace => _part.SerializeNamespace;

            protected override void OnWriteHeaderContents(XmlDictionaryWriter writer, MessageVersion messageVersion)
            {
                if (_value == null)
                {
                    writer.WriteAttributeString("nil", XsiNamespace, "true");
                    return;
                }
                if (IsScalarType(_part.Type))
                {
                    string text = FormatScalar(_value, _part.Type);
                    if (text.Length > 0)
                    {
                        writer.WriteString(text);
                    }
                    return;
                }
                WriteUtf8XmlToDictionaryWriter(_utf8Element, writer, rootNameOverride: null, rootNamespaceOverride: null, defaultEmptyElementNamespace: _promoteEmptyNs, contentsOnly: true);
            }
        }
    }
}
