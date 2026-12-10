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
using System.Text.Unicode;
using System.Threading;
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
        private const int MaxRetainedStreamCapacity = 2 * 1024 * 1024;
        private const int MaxPooledHelpers = 8;
        private const int LargePoolThreshold = 1024 * 1024;
        private const int MaxSizeHint = 4 * 1024 * 1024;
        private static readonly ArrayPool<byte> s_largeBufferPool = ArrayPool<byte>.Create(maxArrayLength: 16 * 1024 * 1024, maxArraysPerBucket: 8);
        private static readonly ConcurrentQueue<MemoryStream> s_streamPool = new();
        private static int s_streamPoolCount;
        private static readonly ConcurrentQueue<XmlDictionaryWriter> s_textWriterPool = new();
        private static int s_textWriterPoolCount;
        private const NumberStyles FloatingStyle = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent;
        private const NumberStyles UnsignedStyle = NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite;

        private static readonly string[] s_timeOnlyFormats = ["HH:mm:ss", "HH:mm:ss.FFFFFFF"];
        private static readonly SearchValues<char> s_textEscapables = SearchValues.Create("&<>\r");
        private static readonly SearchValues<char> s_attrEscapables = SearchValues.Create("&<>\r\"\n\t");
        private static readonly XmlSerializerOptions s_plainReflectionOptions = CreatePlainReflectionOptions();
        private static readonly Utf8XmlReaderOptions s_tokenReaderOptions = new()
        {
            MaxDepth = 256,
            MaxNameLength = 65536,
            MaxAttributes = 256
        };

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
            internal int WriteSizeHint;
            internal int ReadSizeHint;

            public PartFastPlan(PartFastMode mode, string nativeRootName, XmlSerializerOptions rebuildOptions)
            {
                Mode = mode;
                NativeRootName = nativeRootName;
                RebuildOptions = rebuildOptions;
                WriteSizeHint = 4096;
                ReadSizeHint = 4096;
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
                MemoryStream colStream = RentStream();
                try
                {
                    var typeInfo = GetCollectionTypeInfo(part.Name, part.Type, part.SerializeNamespace);
                    var collectionOptions = serializerContext is not null
                        ? GetContextCollectionOptions(serializerContext)
                        : s_collectionPartOptions;
                    XmlSerializer.Serialize(colStream, value, collectionOptions, typeInfo);
                    WriteUtf8XmlToDictionaryWriter(GetWrittenSpan(colStream), writer, rootNameOverride: null, rootNamespaceOverride: null, defaultEmptyElementNamespace: null, contentsOnly);
                }
                finally
                {
                    ReturnStream(colStream);
                }
                return;
            }

            PartFastPlan plan = GetPartFastPlan(part.Type, part.Name, part.SerializeNamespace, serializerContext);
            if (plan.Mode != PartFastMode.RebuildOptions)
            {
                string promoteNs = plan.Mode == PartFastMode.EmptyToContractNamespace ? part.SerializeNamespace : null;
                if (serializerContext is not null)
                {
                    int writeHint = Math.Clamp(Volatile.Read(ref plan.WriteSizeHint), 4096, MaxSizeHint);
                    using var buffer = new PooledByteBufferWriter(writeHint);
                    if (serializerContext.TrySerialize(part.Type, value, buffer))
                    {
                        ReadOnlySpan<byte> written = buffer.WrittenSpan;
                        if (written.Length > writeHint)
                        {
                            Volatile.Write(ref plan.WriteSizeHint, (int)Math.Min((long)written.Length + (written.Length >> 3), MaxSizeHint));
                        }
                        WriteUtf8XmlToDictionaryWriter(written, writer, part.Name, part.SerializeNamespace, promoteNs, contentsOnly);
                        return;
                    }

                    MemoryStream ctxStream = RentStream();
                    try
                    {
                        XmlSerializer.Serialize(ctxStream, value, part.Type, serializerContext);
                        WriteUtf8XmlToDictionaryWriter(GetWrittenSpan(ctxStream), writer, part.Name, part.SerializeNamespace, promoteNs, contentsOnly);
                    }
                    finally
                    {
                        ReturnStream(ctxStream);
                    }
                    return;
                }

                MemoryStream fastStream = RentStream();
                try
                {
                    XmlSerializer.Serialize(fastStream, value, part.Type, s_plainReflectionOptions);
                    WriteUtf8XmlToDictionaryWriter(GetWrittenSpan(fastStream), writer, part.Name, part.SerializeNamespace, promoteNs, contentsOnly);
                }
                finally
                {
                    ReturnStream(fastStream);
                }
                return;
            }

            MemoryStream rebuildStream = RentStream();
            try
            {
                XmlSerializer.Serialize(rebuildStream, value, part.Type, plan.RebuildOptions);
                WriteUtf8XmlToDictionaryWriter(GetWrittenSpan(rebuildStream), writer, rootNameOverride: null, rootNamespaceOverride: null, defaultEmptyElementNamespace: null, contentsOnly);
            }
            finally
            {
                ReturnStream(rebuildStream);
            }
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
                using var colBuf = new PooledByteBufferWriter(4096);
                CopyReaderElementViaDictionaryWriteNode(reader, colBuf, rootNameOverride: null);
                var typeInfo = GetCollectionTypeInfo(name, type, deserializeNamespace);
                var collectionOptions = serializerContext is not null
                    ? GetContextCollectionOptions(serializerContext)
                    : s_collectionPartOptions;
                return XmlSerializer.Deserialize(colBuf.WrittenSpan, collectionOptions, typeInfo);
            }

            PartFastPlan plan = GetPartFastPlan(type, name, deserializeNamespace, serializerContext);
            int readHint = Math.Clamp(Volatile.Read(ref plan.ReadSizeHint), 4096, MaxSizeHint);
            using var buffer = new PooledByteBufferWriter(readHint);
            if (plan.Mode == PartFastMode.EmptyToContractNamespace)
            {
                CopyReaderElementToUtf8Buffer(reader, buffer, plan.NativeRootName, deserializeNamespace ?? string.Empty);
                reader.Read();
                ReadOnlySpan<byte> utf8 = buffer.WrittenSpan;
                if (utf8.Length > readHint)
                {
                    Volatile.Write(ref plan.ReadSizeHint, (int)Math.Min((long)utf8.Length + (utf8.Length >> 3), MaxSizeHint));
                }
                if (serializerContext is not null)
                {
                    if (serializerContext.TryDeserialize(type, utf8, out object fastResult))
                    {
                        return fastResult;
                    }
                    return XmlSerializer.Deserialize(utf8, type, serializerContext);
                }
                return XmlSerializer.Deserialize(utf8, type, s_plainReflectionOptions);
            }

            if (plan.Mode == PartFastMode.ExactNamespaceMatch)
            {
                CopyReaderElementViaDictionaryWriteNode(reader, buffer, plan.NativeRootName);
                ReadOnlySpan<byte> utf8 = buffer.WrittenSpan;
                if (utf8.Length > readHint)
                {
                    Volatile.Write(ref plan.ReadSizeHint, (int)Math.Min((long)utf8.Length + (utf8.Length >> 3), MaxSizeHint));
                }
                if (serializerContext is not null)
                {
                    if (serializerContext.TryDeserialize(type, utf8, out object fastResult))
                    {
                        return fastResult;
                    }
                    return XmlSerializer.Deserialize(utf8, type, serializerContext);
                }
                return XmlSerializer.Deserialize(utf8, type, s_plainReflectionOptions);
            }

            CopyReaderElementViaDictionaryWriteNode(reader, buffer, rootNameOverride: null);
            ReadOnlySpan<byte> rebuildUtf8 = buffer.WrittenSpan;
            if (rebuildUtf8.Length > readHint)
            {
                Volatile.Write(ref plan.ReadSizeHint, (int)Math.Min((long)rebuildUtf8.Length + (rebuildUtf8.Length >> 3), MaxSizeHint));
            }
            return XmlSerializer.Deserialize(rebuildUtf8, type, plan.RebuildOptions);
        }

        private static XmlDictionaryWriter RentTextWriter(Stream stream)
        {
            if (s_textWriterPool.TryDequeue(out XmlDictionaryWriter writer))
            {
                Interlocked.Decrement(ref s_textWriterPoolCount);
                if (writer is IXmlTextWriterInitializer initializer)
                {
                    initializer.SetOutput(stream, Encoding.UTF8, ownsStream: false);
                    return writer;
                }
            }
            return XmlDictionaryWriter.CreateTextWriter(stream, Encoding.UTF8, ownsStream: false);
        }

        private static void ReturnTextWriter(XmlDictionaryWriter writer)
        {
            if (writer is IXmlTextWriterInitializer initializer)
            {
                initializer.SetOutput(Stream.Null, Encoding.UTF8, ownsStream: false);
                if (Interlocked.Increment(ref s_textWriterPoolCount) <= MaxPooledHelpers)
                {
                    s_textWriterPool.Enqueue(writer);
                    return;
                }
                Interlocked.Decrement(ref s_textWriterPoolCount);
            }
        }

        private static void CopyReaderElementViaDictionaryWriteNode(
            XmlDictionaryReader reader,
            PooledByteBufferWriter destination,
            string rootNameOverride)
        {
            using var stream = new PooledBufferStream(destination);
            XmlDictionaryWriter writer = RentTextWriter(stream);
            try
            {
                if (rootNameOverride is null)
                {
                    writer.WriteNode(reader, defattr: false);
                    writer.Flush();
                    return;
                }

                string rootNs = reader.NamespaceURI ?? string.Empty;
                bool isEmpty = reader.IsEmptyElement;
                writer.WriteStartElement(string.Empty, rootNameOverride, rootNs);
                if (reader.AttributeCount > 0)
                {
                    while (reader.MoveToNextAttribute())
                    {
                        string attrNs = reader.NamespaceURI ?? string.Empty;
                        if (string.Equals(attrNs, XmlnsNamespace, StringComparison.Ordinal))
                        {
                            continue;
                        }
                        if (string.Equals(attrNs, XmlNamespace, StringComparison.Ordinal))
                        {
                            writer.WriteAttributeString("xml", reader.LocalName, null, reader.Value);
                        }
                        else
                        {
                            writer.WriteAttributeString(reader.LocalName, attrNs, reader.Value);
                        }
                    }
                    reader.MoveToElement();
                }

                if (!isEmpty)
                {
                    reader.Read();
                    while (reader.NodeType != XmlNodeType.EndElement && reader.NodeType != XmlNodeType.None)
                    {
                        writer.WriteNode(reader, defattr: false);
                    }
                }

                writer.WriteEndElement();
                writer.Flush();
                reader.Read();
            }
            finally
            {
                ReturnTextWriter(writer);
            }
        }

        private static MemoryStream RentStream()
        {
            if (s_streamPool.TryDequeue(out MemoryStream stream))
            {
                Interlocked.Decrement(ref s_streamPoolCount);
                stream.Position = 0;
                stream.SetLength(0);
                return stream;
            }
            return new MemoryStream(4096);
        }

        private static void ReturnStream(MemoryStream stream)
        {
            if (stream.Capacity <= MaxRetainedStreamCapacity)
            {
                if (Interlocked.Increment(ref s_streamPoolCount) <= MaxPooledHelpers)
                {
                    stream.Position = 0;
                    stream.SetLength(0);
                    s_streamPool.Enqueue(stream);
                    return;
                }
                Interlocked.Decrement(ref s_streamPoolCount);
            }
        }

        private sealed class PooledBufferStream : Stream
        {
            private readonly PooledByteBufferWriter _target;

            public PooledBufferStream(PooledByteBufferWriter target) => _target = target;

            public override bool CanRead => false;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => _target.Write(buffer.AsSpan(offset, count));
            public override void Write(ReadOnlySpan<byte> buffer) => _target.Write(buffer);
            public override void WriteByte(byte value) => _target.WriteByte(value);
        }

        private static ReadOnlySpan<byte> GetWrittenSpan(MemoryStream stream)
        {
            if (stream.TryGetBuffer(out ArraySegment<byte> segment))
            {
                return segment.AsSpan();
            }
            return stream.ToArray();
        }

        private sealed class PooledByteBufferWriter : IBufferWriter<byte>, IDisposable
        {
            private byte[] _buffer;
            private int _written;

            public PooledByteBufferWriter(int initialCapacity)
            {
                _buffer = RentBytes(initialCapacity);
                _written = 0;
            }

            private static byte[] RentBytes(int minLength) =>
                (minLength > LargePoolThreshold ? s_largeBufferPool : ArrayPool<byte>.Shared).Rent(minLength);

            private static void ReturnBytes(byte[] buf) =>
                (buf.Length > LargePoolThreshold ? s_largeBufferPool : ArrayPool<byte>.Shared).Return(buf);

            public ReadOnlySpan<byte> WrittenSpan => _buffer.AsSpan(0, _written);

            public void Advance(int count)
            {
                ArgumentOutOfRangeException.ThrowIfNegative(count);
                if (count > _buffer.Length - _written)
                {
                    throw new InvalidOperationException("Cannot advance past the end of the pooled buffer.");
                }
                _written += count;
            }

            public Memory<byte> GetMemory(int sizeHint = 0)
            {
                EnsureCapacity(sizeHint);
                return _buffer.AsMemory(_written);
            }

            public Span<byte> GetSpan(int sizeHint = 0)
            {
                EnsureCapacity(sizeHint);
                return _buffer.AsSpan(_written);
            }

            public void WriteByte(byte value)
            {
                if (_written >= _buffer.Length)
                {
                    Grow(1);
                }
                _buffer[_written++] = value;
            }

            public void Write(ReadOnlySpan<byte> data)
            {
                if (data.Length > _buffer.Length - _written)
                {
                    Grow(data.Length);
                }
                data.CopyTo(_buffer.AsSpan(_written));
                _written += data.Length;
            }

            private void EnsureCapacity(int sizeHint)
            {
                int needed = sizeHint > 0 ? sizeHint : 1;
                if (needed > _buffer.Length - _written)
                {
                    Grow(needed);
                }
            }

            private void Grow(int additional)
            {
                long required = (long)_written + additional;
                if (required > Array.MaxLength)
                {
                    throw new InvalidOperationException("Pooled XML buffer capacity exceeded.");
                }
                int next = (int)Math.Min(Math.Max((long)_buffer.Length * 2, required), Array.MaxLength);
                byte[] rented = RentBytes(next);
                _buffer.AsSpan(0, _written).CopyTo(rented);
                ReturnBytes(_buffer);
                _buffer = rented;
            }

            public void Dispose()
            {
                byte[] buf = _buffer;
                _buffer = null;
                _written = 0;
                if (buf is not null)
                {
                    ReturnBytes(buf);
                }
            }
        }

        private struct StringToUtf8Cache
        {
            private const int MaxEntries = 32;
            private readonly string[] _keys;
            private readonly byte[][] _values;
            private int _count;

            public StringToUtf8Cache(string[] keys, byte[][] values)
            {
                _keys = keys;
                _values = values;
                _count = 0;
            }

            public byte[] GetOrAdd(string name)
            {
                for (int i = 0; i < _count; i++)
                {
                    if (ReferenceEquals(_keys[i], name))
                    {
                        return _values[i];
                    }
                }
                byte[] utf8 = Encoding.UTF8.GetBytes(name);
                if (_count < MaxEntries)
                {
                    _keys[_count] = name;
                    _values[_count] = utf8;
                    _count++;
                }
                return utf8;
            }
        }

        private struct Utf8ToStringCache
        {
            private const int MaxEntries = 32;
            private readonly byte[][] _keys;
            private readonly string[] _values;
            private int _count;

            public Utf8ToStringCache(byte[][] keys, string[] values)
            {
                _keys = keys;
                _values = values;
                _count = 0;
            }

            public string GetOrAdd(ReadOnlySpan<byte> utf8)
            {
                for (int i = 0; i < _count; i++)
                {
                    if (utf8.SequenceEqual(_keys[i]))
                    {
                        return _values[i];
                    }
                }
                string decoded = Encoding.UTF8.GetString(utf8);
                if (_count < MaxEntries)
                {
                    _keys[_count] = utf8.ToArray();
                    _values[_count] = decoded;
                    _count++;
                }
                return decoded;
            }
        }

        private static void CopyReaderElementToUtf8Buffer(
            XmlDictionaryReader reader,
            PooledByteBufferWriter destination,
            string rootNameOverride,
            string stripContractNamespace)
        {
            string[] nameKeys = ArrayPool<string>.Shared.Rent(32);
            byte[][] nameValues = ArrayPool<byte[]>.Shared.Rent(32);
            char[] charBuf = reader.CanReadValueChunk ? ArrayPool<char>.Shared.Rent(4096) : null;
            try
            {
                var nameCache = new StringToUtf8Cache(nameKeys, nameValues);
                CopyElementToFastBuffer(reader, destination, depth: 0, parentDefaultNs: string.Empty, rootNameOverride, stripContractNamespace, ref nameCache, charBuf);
            }
            finally
            {
                Array.Clear(nameKeys, 0, 32);
                Array.Clear(nameValues, 0, 32);
                ArrayPool<string>.Shared.Return(nameKeys);
                ArrayPool<byte[]>.Shared.Return(nameValues);
                if (charBuf is not null)
                {
                    ArrayPool<char>.Shared.Return(charBuf);
                }
            }
        }

        private static void CopyElementToFastBuffer(
            XmlDictionaryReader reader,
            PooledByteBufferWriter destination,
            int depth,
            string parentDefaultNs,
            string rootNameOverride,
            string stripContractNamespace,
            ref StringToUtf8Cache nameCache,
            char[] charBuf)
        {
            string rawNs = reader.NamespaceURI ?? string.Empty;
            string effectiveNs;
            if (stripContractNamespace is not null)
            {
                if (ReferenceEquals(rawNs, stripContractNamespace) || string.Equals(rawNs, stripContractNamespace, StringComparison.Ordinal))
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
            byte[] localNameUtf8 = nameCache.GetOrAdd(localName);
            destination.WriteByte((byte)'<');
            destination.Write(localNameUtf8);

            if (!ReferenceEquals(effectiveNs, parentDefaultNs) && !string.Equals(effectiveNs, parentDefaultNs, StringComparison.Ordinal))
            {
                destination.Write(" xmlns=\""u8);
                WriteEscapedAttributeUtf8(destination, effectiveNs.AsSpan());
                destination.WriteByte((byte)'"');
            }

            bool isEmpty = reader.IsEmptyElement;
            if (reader.AttributeCount > 0)
            {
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
                        destination.WriteByte((byte)' ');
                        destination.Write(nameCache.GetOrAdd(reader.LocalName));
                        destination.Write("=\""u8);
                        WriteEscapedAttributeUtf8(destination, reader.Value.AsSpan());
                        destination.WriteByte((byte)'"');
                    }
                    else if (string.Equals(attrNs, XmlNamespace, StringComparison.Ordinal))
                    {
                        destination.Write(" xml:"u8);
                        destination.Write(nameCache.GetOrAdd(reader.LocalName));
                        destination.Write("=\""u8);
                        WriteEscapedAttributeUtf8(destination, reader.Value.AsSpan());
                        destination.WriteByte((byte)'"');
                    }
                    else if (string.Equals(attrNs, XsiNamespace, StringComparison.Ordinal))
                    {
                        if (!declaredXsi)
                        {
                            destination.Write(" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\""u8);
                            declaredXsi = true;
                        }
                        destination.Write(" xsi:"u8);
                        destination.Write(nameCache.GetOrAdd(reader.LocalName));
                        destination.Write("=\""u8);
                        WriteEscapedAttributeUtf8(destination, reader.Value.AsSpan());
                        destination.WriteByte((byte)'"');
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
                            destination.Write(" xmlns:"u8);
                            WriteUnescapedUtf8(destination, prefix.AsSpan());
                            destination.Write("=\""u8);
                            WriteEscapedAttributeUtf8(destination, attrNs.AsSpan());
                            destination.WriteByte((byte)'"');
                        }
                        destination.WriteByte((byte)' ');
                        WriteUnescapedUtf8(destination, prefix.AsSpan());
                        destination.WriteByte((byte)':');
                        destination.Write(nameCache.GetOrAdd(reader.LocalName));
                        destination.Write("=\""u8);
                        WriteEscapedAttributeUtf8(destination, reader.Value.AsSpan());
                        destination.WriteByte((byte)'"');
                    }
                }

                reader.MoveToElement();
            }

            if (isEmpty)
            {
                destination.Write(" />"u8);
                return;
            }

            destination.WriteByte((byte)'>');
            reader.Read();
            XmlNodeType nodeType;
            while ((nodeType = reader.NodeType) != XmlNodeType.EndElement && nodeType != XmlNodeType.None)
            {
                if (nodeType == XmlNodeType.Element)
                {
                    CopyElementToFastBuffer(reader, destination, depth + 1, effectiveNs, rootNameOverride: null, stripContractNamespace, ref nameCache, charBuf);
                    reader.Read();
                }
                else if (nodeType == XmlNodeType.Text || nodeType == XmlNodeType.CDATA
                    || nodeType == XmlNodeType.Whitespace || nodeType == XmlNodeType.SignificantWhitespace)
                {
                    if (charBuf is not null)
                    {
                        CopyValueChunksToUtf8(reader, destination, charBuf);
                    }
                    else
                    {
                        WriteEscapedTextUtf8(destination, reader.Value.AsSpan());
                    }
                    reader.Read();
                }
                else if (nodeType == XmlNodeType.Comment)
                {
                    destination.Write("<!--"u8);
                    WriteUnescapedUtf8(destination, reader.Value.AsSpan());
                    destination.Write("-->"u8);
                    reader.Read();
                }
                else if (nodeType == XmlNodeType.ProcessingInstruction)
                {
                    destination.Write("<?"u8);
                    WriteUnescapedUtf8(destination, reader.Name.AsSpan());
                    string piVal = reader.Value;
                    if (!string.IsNullOrEmpty(piVal))
                    {
                        destination.WriteByte((byte)' ');
                        WriteUnescapedUtf8(destination, piVal.AsSpan());
                    }
                    destination.Write("?>"u8);
                    reader.Read();
                }
                else
                {
                    reader.Read();
                }
            }

            destination.Write("</"u8);
            destination.Write(localNameUtf8);
            destination.WriteByte((byte)'>');
        }

        private static void CopyValueChunksToUtf8(XmlDictionaryReader reader, PooledByteBufferWriter destination, char[] charBuf)
        {
            int pendingHigh = 0;
            while (true)
            {
                int read = reader.ReadValueChunk(charBuf, pendingHigh, charBuf.Length - pendingHigh);
                int total = pendingHigh + read;
                if (read == 0)
                {
                    if (pendingHigh > 0)
                    {
                        WriteEscapedTextUtf8(destination, charBuf.AsSpan(0, pendingHigh));
                    }
                    return;
                }
                if (char.IsHighSurrogate(charBuf[total - 1]))
                {
                    if (total > 1)
                    {
                        WriteEscapedTextUtf8(destination, charBuf.AsSpan(0, total - 1));
                    }
                    charBuf[0] = charBuf[total - 1];
                    pendingHigh = 1;
                }
                else
                {
                    WriteEscapedTextUtf8(destination, charBuf.AsSpan(0, total));
                    pendingHigh = 0;
                }
            }
        }

        private static void WriteUnescapedUtf8(PooledByteBufferWriter destination, ReadOnlySpan<char> span)
        {
            if (span.IsEmpty) return;
            Span<byte> dst = destination.GetSpan(checked(span.Length * 3));
            OperationStatus status = Utf8.FromUtf16(span, dst, out _, out int written, replaceInvalidSequences: false);
            if (status != OperationStatus.Done)
            {
                int byteCount = Encoding.UTF8.GetByteCount(span);
                dst = destination.GetSpan(byteCount);
                written = Encoding.UTF8.GetBytes(span, dst);
            }
            destination.Advance(written);
        }

        private static void WriteEscapedTextUtf8(PooledByteBufferWriter destination, ReadOnlySpan<char> span)
        {
            while (!span.IsEmpty)
            {
                int idx = span.IndexOfAny(s_textEscapables);
                if (idx < 0)
                {
                    WriteUnescapedUtf8(destination, span);
                    return;
                }
                if (idx > 0)
                {
                    WriteUnescapedUtf8(destination, span.Slice(0, idx));
                }
                destination.Write(span[idx] switch
                {
                    '&' => "&amp;"u8,
                    '<' => "&lt;"u8,
                    '>' => "&gt;"u8,
                    _ => "&#xD;"u8
                });
                span = span.Slice(idx + 1);
            }
        }

        private static void WriteEscapedAttributeUtf8(PooledByteBufferWriter destination, ReadOnlySpan<char> span)
        {
            while (!span.IsEmpty)
            {
                int idx = span.IndexOfAny(s_attrEscapables);
                if (idx < 0)
                {
                    WriteUnescapedUtf8(destination, span);
                    return;
                }
                if (idx > 0)
                {
                    WriteUnescapedUtf8(destination, span.Slice(0, idx));
                }
                destination.Write(span[idx] switch
                {
                    '&' => "&amp;"u8,
                    '<' => "&lt;"u8,
                    '>' => "&gt;"u8,
                    '\r' => "&#xD;"u8,
                    '"' => "&quot;"u8,
                    '\n' => "&#xA;"u8,
                    _ => "&#x9;"u8
                });
                span = span.Slice(idx + 1);
            }
        }

        private static bool IsRawTextWriter(XmlDictionaryWriter writer)
        {
            // Only take the raw-inner-XML shortcut on standard UTF-8 text dictionary writers
            // (XmlUTF8TextWriter from XmlDictionaryWriter.CreateTextWriter / CoreWCF TextMessageEncoder).
            // Binary writers, MTOM writers, and custom XmlDictionaryWriter subclasses stay on token replay.
            return string.Equals(writer.GetType().FullName, "System.Xml.XmlUTF8TextWriter", StringComparison.Ordinal);
        }

        private static bool TryWriteRawInnerXml(
            ReadOnlySpan<byte> utf8,
            XmlDictionaryWriter writer,
            string rootNameOverride,
            string rootNamespaceOverride,
            string defaultEmptyElementNamespace)
        {
            if (utf8.Length < 3 || utf8[0] != (byte)'<')
            {
                return false;
            }
            byte second = utf8[1];
            if (second == (byte)'?' || second == (byte)'!' || second == (byte)'/')
            {
                return false;
            }

            int nameEnd = 1;
            while (nameEnd < utf8.Length)
            {
                byte b = utf8[nameEnd];
                if (b == (byte)':' ) return false; // prefixed root: fall back to structured replay
                if (b == (byte)'>' || b == (byte)'/' || b == (byte)' ' || b == (byte)'\t' || b == (byte)'\r' || b == (byte)'\n')
                    break;
                nameEnd++;
            }
            if (nameEnd == 1 || nameEnd >= utf8.Length)
            {
                return false;
            }

            ReadOnlySpan<byte> rootNameBytes = utf8.Slice(1, nameEnd - 1);

            // Scan to the closing '>' of the root open tag, skipping quoted attribute values.
            int gt = -1;
            byte quote = 0;
            for (int i = nameEnd; i < utf8.Length; i++)
            {
                byte b = utf8[i];
                if (quote != 0)
                {
                    if (b == quote) quote = 0;
                }
                else if (b == (byte)'"' || b == (byte)'\'')
                {
                    quote = b;
                }
                else if (b == (byte)'>')
                {
                    gt = i;
                    break;
                }
            }
            if (gt < 0)
            {
                return false;
            }

            bool selfClosing = gt > nameEnd && utf8[gt - 1] == (byte)'/';
            ReadOnlySpan<byte> attrRegion = utf8.Slice(nameEnd, (selfClosing ? gt - 1 : gt) - nameEnd).Trim(" \t\r\n"u8);
            string rootXmlns = string.Empty;
            if (!attrRegion.IsEmpty)
            {
                // Admit at most a single unescaped default xmlns="..." attribute on the root element.
                if (attrRegion.Length < 8 || !attrRegion.StartsWith("xmlns=\""u8) || attrRegion[^1] != (byte)'"')
                {
                    return false;
                }
                ReadOnlySpan<byte> nsVal = attrRegion.Slice(7, attrRegion.Length - 8);
                if (nsVal.IndexOfAny((byte)'"', (byte)'&') >= 0)
                {
                    return false;
                }
                rootXmlns = nsVal.IsEmpty ? string.Empty : Encoding.UTF8.GetString(nsVal);
            }

            string outRootName = rootNameOverride ?? Encoding.UTF8.GetString(rootNameBytes);
            string outRootNs = rootNamespaceOverride
                ?? (rootXmlns.Length == 0 && defaultEmptyElementNamespace is not null ? defaultEmptyElementNamespace : rootXmlns);

            if (outRootNs.Length != 0 && !string.IsNullOrEmpty(writer.LookupPrefix(outRootNs)))
            {
                // XmlUTF8TextWriter reuses a non-empty ancestor prefix even when prefix=="" is passed,
                // which would leave raw unprefixed inner elements in the wrong default namespace.
                return false;
            }

            if (selfClosing)
            {
                if (gt + 1 != utf8.Length)
                {
                    return false;
                }
                writer.WriteStartElement(string.Empty, outRootName, outRootNs);
                writer.WriteEndElement();
                return true;
            }

            int closeLen = rootNameBytes.Length + 3;
            int closeStart = utf8.Length - closeLen;
            if (closeStart <= gt
                || utf8[closeStart] != (byte)'<'
                || utf8[closeStart + 1] != (byte)'/'
                || utf8[^1] != (byte)'>'
                || !utf8.Slice(closeStart + 2, rootNameBytes.Length).SequenceEqual(rootNameBytes))
            {
                return false;
            }

            ReadOnlySpan<byte> inner = utf8.Slice(gt + 1, closeStart - (gt + 1));
            if (defaultEmptyElementNamespace is not null)
            {
                if (rootXmlns.Length != 0
                    || !string.Equals(outRootNs, defaultEmptyElementNamespace, StringComparison.Ordinal)
                    || inner.IndexOf("xmlns="u8) >= 0)
                {
                    return false;
                }
            }
            else if (!string.Equals(outRootNs, rootXmlns, StringComparison.Ordinal))
            {
                return false;
            }

            // Require Element/Content state and probe WriteRaw before opening the element:
            // XmlBaseWriter throws NotSupportedException on WriteRaw when WS-Security canonicalization
            // (StartCanonicalization) is active. Fall back cleanly to structured token replay if so.
            if (writer.WriteState is not (WriteState.Element or WriteState.Content))
            {
                return false;
            }
            try
            {
                writer.WriteRaw(Array.Empty<char>(), 0, 0);
            }
            catch (NotSupportedException)
            {
                return false;
            }

            writer.WriteStartElement(string.Empty, outRootName, outRootNs);
            if (!inner.IsEmpty)
            {
                WriteRawUtf8Chunks(writer, inner);
            }
            writer.WriteEndElement();
            return true;
        }

        private static void WriteRawUtf8Chunks(XmlDictionaryWriter writer, ReadOnlySpan<byte> utf8)
        {
            char[] charBuf = ArrayPool<char>.Shared.Rent(16384);
            try
            {
                ReadOnlySpan<byte> remaining = utf8;
                while (!remaining.IsEmpty)
                {
                    OperationStatus status = Utf8.ToUtf16(remaining, charBuf, out int bytesRead, out int charsWritten, replaceInvalidSequences: false, isFinalBlock: true);
                    if (status is OperationStatus.InvalidData or OperationStatus.NeedMoreData)
                    {
                        throw new InvalidOperationException("Serialized UTF-8 XML contained invalid UTF-8 bytes.");
                    }
                    if (charsWritten > 0)
                    {
                        writer.WriteRaw(charBuf, 0, charsWritten);
                    }
                    remaining = remaining.Slice(bytesRead);
                }
            }
            finally
            {
                ArrayPool<char>.Shared.Return(charBuf);
            }
        }

        private static void WriteUtf8XmlToDictionaryWriter(
            ReadOnlySpan<byte> utf8,
            XmlDictionaryWriter writer,
            string rootNameOverride,
            string rootNamespaceOverride,
            string defaultEmptyElementNamespace,
            bool contentsOnly)
        {
            if (!contentsOnly && IsRawTextWriter(writer) &&
                TryWriteRawInnerXml(utf8, writer, rootNameOverride, rootNamespaceOverride, defaultEmptyElementNamespace))
            {
                return;
            }

            var reader = new Utf8XmlTokenReader(utf8, isFinalBlock: true, new Utf8XmlReaderState(s_tokenReaderOptions));
            var nsBindings = new List<(int Depth, string Prefix, string Uri)>(4);
            List<(string Prefix, string LocalName, string Value)> pendingAttrs = null;
            byte[][] nameKeys = ArrayPool<byte[]>.Shared.Rent(32);
            string[] nameValues = ArrayPool<string>.Shared.Rent(32);
            char[] textCharBuf = ArrayPool<char>.Shared.Rent(4096);
            var localNameCache = new Utf8ToStringCache(nameKeys, nameValues);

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

            try
            {
                while (reader.Read())
                {
                    switch (reader.TokenType)
                    {
                        case XmlTokenType.StartElement:
                            FlushPendingStart();
                            hasPendingStart = true;
                            pendingDepth = reader.CurrentDepth - 1;
                            pendingPrefix = reader.PrefixSpan.IsEmpty ? string.Empty : localNameCache.GetOrAdd(reader.PrefixSpan);
                            pendingLocalName = localNameCache.GetOrAdd(reader.LocalNameSpan);
                            break;

                        case XmlTokenType.Attribute:
                            if (reader.PrefixSpan.IsEmpty && reader.LocalNameEquals("xmlns"u8))
                            {
                                nsBindings.Add((pendingDepth, string.Empty, reader.GetString()));
                            }
                            else if (reader.PrefixEquals("xmlns"u8))
                            {
                                nsBindings.Add((pendingDepth, localNameCache.GetOrAdd(reader.LocalNameSpan), reader.GetString()));
                            }
                            else
                            {
                                pendingAttrs ??= new List<(string, string, string)>(4);
                                pendingAttrs.Add((
                                    reader.PrefixSpan.IsEmpty ? string.Empty : localNameCache.GetOrAdd(reader.PrefixSpan),
                                    localNameCache.GetOrAdd(reader.LocalNameSpan),
                                    reader.GetString()));
                            }
                            break;

                        case XmlTokenType.Text:
                        case XmlTokenType.Whitespace:
                        case XmlTokenType.CData:
                            FlushPendingStart();
                            if (reader.TokenType != XmlTokenType.CData && reader.ValueSpan.IndexOfAny((byte)'&', (byte)'\r') < 0)
                            {
                                WriteUtf8TextToWriter(writer, reader.ValueSpan, textCharBuf);
                            }
                            else
                            {
                                writer.WriteString(reader.GetString());
                            }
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
            finally
            {
                Array.Clear(nameKeys, 0, 32);
                Array.Clear(nameValues, 0, 32);
                ArrayPool<byte[]>.Shared.Return(nameKeys);
                ArrayPool<string>.Shared.Return(nameValues);
                ArrayPool<char>.Shared.Return(textCharBuf);
            }
        }

        private static void WriteUtf8TextToWriter(XmlDictionaryWriter writer, ReadOnlySpan<byte> utf8, char[] charBuf)
        {
            ReadOnlySpan<byte> remaining = utf8;
            while (!remaining.IsEmpty)
            {
                OperationStatus status = Utf8.ToUtf16(remaining, charBuf, out int bytesRead, out int charsWritten, replaceInvalidSequences: false, isFinalBlock: true);
                if (status is OperationStatus.InvalidData or OperationStatus.NeedMoreData)
                {
                    throw new InvalidOperationException("Serialized UTF-8 XML text contained invalid UTF-8 bytes.");
                }
                if (charsWritten > 0)
                {
                    writer.WriteChars(charBuf, 0, charsWritten);
                }
                remaining = remaining.Slice(bytesRead);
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
