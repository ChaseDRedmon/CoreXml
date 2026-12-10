// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Xml;
using CoreWCF.Channels;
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
    internal sealed partial class StxXmlSerializer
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
