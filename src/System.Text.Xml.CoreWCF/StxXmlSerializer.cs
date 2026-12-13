// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;
using System.Xml;
using CoreWCF;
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
        internal const string UnqualifiedMismatchNamespace = "urn:stx-corewcf:unqualified-mismatch";
        private const int MaxPooledHelpers = 32;
        private static readonly ConcurrentQueue<XmlDictionaryCoreXmlWriter> s_coreWriterPool = new();
        private static int s_coreWriterPoolCount;
        private static readonly ConcurrentQueue<XmlDictionaryCoreXmlReader> s_coreReaderPool = new();
        private static int s_coreReaderPoolCount;
        private const NumberStyles FloatingStyle = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent;
        private const NumberStyles UnsignedStyle = NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite;

        private static readonly string[] s_timeOnlyFormats = ["HH:mm:ss", "HH:mm:ss.FFFFFFF"];
        private static readonly XmlSerializerOptions s_plainReflectionOptions = CreatePlainReflectionOptions();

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

            private static readonly string[] s_default = [string.Empty];
            private const string UltimateReceiver = "http://www.w3.org/2003/05/soap-envelope/role/ultimateReceiver";
            private static readonly string[] s_ultimate = [string.Empty, UltimateReceiver];
            private static readonly string[] s_soap11Next = [EnvelopeVersion.Soap11.NextDestinationActorValue];
            private static readonly string[] s_soap12Next = [EnvelopeVersion.Soap12.NextDestinationActorValue];
            private readonly string[] _explicitActor;

            public string Actor => _explicitActor?[0] ?? string.Empty;
            public bool MustUnderstand { get; }
            public bool Relay { get; }

            public PartInfo(string name, Type type, int index, string serializeNamespace, string deserializeNamespace,
                string actor = null, bool mustUnderstand = false, bool relay = false)
            {
                Name = name;
                Type = type;
                Index = index;
                SerializeNamespace = serializeNamespace;
                DeserializeNamespace = deserializeNamespace;
                if (!string.IsNullOrEmpty(actor)) _explicitActor = [actor];
                MustUnderstand = mustUnderstand;
                Relay = relay;
            }

            internal int FindHeader(MessageHeaders headers)
            {
                // CoreWCF resolves a single slot per QName and actor, including duplicate
                // detection. An omitted SOAP 1.2 role means ultimateReceiver. A default
                // declaration can also receive next when no ultimate header is present.
                EnvelopeVersion version = headers.MessageVersion.Envelope;
                bool soap12 = version == EnvelopeVersion.Soap12;
                if (_explicitActor != null)
                {
                    return headers.FindHeader(Name, DeserializeNamespace,
                        soap12 && string.Equals(Actor, UltimateReceiver, StringComparison.Ordinal) ? s_ultimate : _explicitActor);
                }
                int index = headers.FindHeader(Name, DeserializeNamespace, soap12 ? s_ultimate : s_default);
                if (index >= 0 || version == EnvelopeVersion.None) return index;
                return headers.FindHeader(Name, DeserializeNamespace, soap12 ? s_soap12Next : s_soap11Next);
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

        public object DeserializeBody(XmlDictionaryReader reader, object[] parameters, bool isRequest = false)
        {
            ArgumentNullException.ThrowIfNull(reader);
            ArgumentNullException.ThrowIfNull(parameters);

            // The reader is positioned on the body root element (the wrapper) when the
            // message declares one. Verify the wrapper and advance into it.
            if (_rootName != null)
            {
                if (!reader.IsStartElement(_rootName, _rootNamespace))
                {
                    CoreWcfThrowHelper.ThrowXmlException($"Expected body root element '{_rootName}' in namespace '{_rootNamespace}' but found element '{reader.LocalName}' in namespace '{reader.NamespaceURI}'.");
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
                results[i] = DeserializePart(reader, part, _serializerContext, isRequest);
            }

            if (_rootName != null)
            {
                if (reader.MoveToContent() != XmlNodeType.EndElement)
                {
                    CoreWcfThrowHelper.ThrowXmlException($"Expected body root end element '{_rootName}' in namespace '{_rootNamespace}' but found {reader.NodeType} '{reader.LocalName}' in namespace '{reader.NamespaceURI}'.");
                }
                reader.ReadEndElement();
            }
            else if (_bodyParts.Length > 0 && reader.IsStartElement())
            {
                CoreWcfThrowHelper.ThrowXmlException($"Unexpected body element '{reader.LocalName}' in namespace '{reader.NamespaceURI}'.");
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

        internal ReadOnlySpan<PartInfo> HeaderParts => _headerParts;

        internal void AddMessageHeaders(MessageHeaders destination, object[] parameters)
        {
            foreach (PartInfo part in _headerParts)
            {
                destination.Add(new StxPartMessageHeader(part, parameters[part.Index], _serializerContext));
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

        private static void WriteScalarContent(XmlDictionaryWriter writer, object value, Type type)
        {
            Type declared = Nullable.GetUnderlyingType(type) ?? type;
            if (declared == typeof(byte[]) && value is byte[] bytes)
            {
                if (bytes.Length != 0) writer.WriteBase64(bytes, 0, bytes.Length);
            }
            else if (declared == typeof(Memory<byte>) && value is Memory<byte> memory)
            {
                WriteBinary(writer, memory);
            }
            else if (declared == typeof(ReadOnlyMemory<byte>) && value is ReadOnlyMemory<byte> readOnly)
            {
                WriteBinary(writer, readOnly);
            }
            else
            {
                string text = FormatScalar(value, type);
                if (text.Length != 0) writer.WriteString(text);
            }
            // A custom memory manager may own unmanaged storage behind the span.
            GC.KeepAlive(value);
        }

        private static void WriteBinary(XmlDictionaryWriter writer, ReadOnlyMemory<byte> memory)
        {
            if (memory.IsEmpty) return;
            if (MemoryMarshal.TryGetArray(memory, out ArraySegment<byte> segment))
            {
                writer.WriteBase64(segment.Array, segment.Offset, segment.Count);
                return;
            }

            // WriteBase64 needs an array. Keep intermediate blocks aligned to whole Base64 triples.
            const int BlockSize = 3 * 4096;
            byte[] buffer = ArrayPool<byte>.Shared.Rent(Math.Min(memory.Length, BlockSize));
            try
            {
                ReadOnlySpan<byte> remaining = memory.Span;
                while (!remaining.IsEmpty)
                {
                    int count = Math.Min(BlockSize, remaining.Length);
                    remaining[..count].CopyTo(buffer);
                    writer.WriteBase64(buffer, 0, count);
                    remaining = remaining[count..];
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
            }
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
                        CoreWcfThrowHelper.ThrowNullCannotRepresent(part.Type);
                    }
                    // Explicit nil is the adapter contract. Stock can omit reference parts.
                    writer.WriteAttributeString("nil", XsiNamespace, "true");
                }
                else
                {
                    WriteScalarContent(writer, value, part.Type);
                }
                writer.WriteEndElement();
                return;
            }

            if (value == null)
            {
                if (part.Type.IsValueType && Nullable.GetUnderlyingType(part.Type) is null)
                {
                    CoreWcfThrowHelper.ThrowNullCannotRepresent(part.Type);
                }
                writer.WriteStartElement(part.Name, part.SerializeNamespace);
                writer.WriteAttributeString("nil", XsiNamespace, "true");
                writer.WriteEndElement();
                return;
            }

            WriteNonScalarPart(writer, value, part, serializerContext, contentsOnly: false);
        }

        private static XmlDictionaryCoreXmlWriter RentCoreWriter(
            XmlDictionaryWriter inner,
            string rootNameOverride,
            string rootNamespaceOverride,
            string defaultEmptyElementNamespace,
            bool contentsOnly)
        {
            XmlDictionaryCoreXmlWriter coreWriter;
            if (s_coreWriterPool.TryDequeue(out coreWriter))
            {
                Interlocked.Decrement(ref s_coreWriterPoolCount);
            }
            else
            {
                coreWriter = new XmlDictionaryCoreXmlWriter();
            }
            coreWriter.Reset(inner, rootNameOverride, rootNamespaceOverride, defaultEmptyElementNamespace, contentsOnly);
            return coreWriter;
        }

        private static void ReturnCoreWriter(XmlDictionaryCoreXmlWriter coreWriter)
        {
            coreWriter.Detach();
            if (Interlocked.Increment(ref s_coreWriterPoolCount) <= MaxPooledHelpers)
            {
                s_coreWriterPool.Enqueue(coreWriter);
                return;
            }
            Interlocked.Decrement(ref s_coreWriterPoolCount);
        }

        private static XmlDictionaryCoreXmlReader RentCoreReader(
            XmlDictionaryReader inner,
            XmlSerializerContext context,
            string rootNameOverride,
            string stripContractNamespace)
        {
            XmlDictionaryCoreXmlReader coreReader;
            if (s_coreReaderPool.TryDequeue(out coreReader))
            {
                Interlocked.Decrement(ref s_coreReaderPoolCount);
            }
            else
            {
                coreReader = new XmlDictionaryCoreXmlReader();
            }
            try
            {
                coreReader.Reset(inner, rootNameOverride, stripContractNamespace, context?.Options);
                return coreReader;
            }
            catch
            {
                ReturnCoreReader(coreReader);
                throw;
            }
        }

        private static void ReturnCoreReader(XmlDictionaryCoreXmlReader coreReader)
        {
            coreReader.Detach();
            if (Interlocked.Increment(ref s_coreReaderPoolCount) <= MaxPooledHelpers)
            {
                s_coreReaderPool.Enqueue(coreReader);
                return;
            }
            Interlocked.Decrement(ref s_coreReaderPoolCount);
        }

        [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "CoreWCF operation dispatch is reflection-based; this package intentionally does not declare IsAotCompatible.")]
        [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "CoreWCF operation dispatch is reflection-based; this package intentionally does not declare IsAotCompatible.")]
        private static void WriteNonScalarPart(XmlDictionaryWriter writer, object value, PartInfo part, XmlSerializerContext serializerContext, bool contentsOnly)
        {
            if (IsCollectionType(part.Type))
            {
                var typeInfo = GetCollectionTypeInfo(part.Name, part.Type, part.SerializeNamespace);
                var collectionOptions = serializerContext is not null
                    ? GetContextCollectionOptions(serializerContext)
                    : s_collectionPartOptions;
                XmlDictionaryCoreXmlWriter colWriter = RentCoreWriter(writer, rootNameOverride: null, rootNamespaceOverride: null, defaultEmptyElementNamespace: null, contentsOnly);
                try
                {
                    XmlSerializer.Serialize(colWriter, value, collectionOptions, typeInfo);
                }
                finally
                {
                    ReturnCoreWriter(colWriter);
                }
                return;
            }

            PartFastPlan plan = GetPartFastPlan(part.Type, part.Name, part.SerializeNamespace, serializerContext);
            if (plan.Mode != PartFastMode.RebuildOptions)
            {
                string promoteNs = plan.Mode == PartFastMode.EmptyToContractNamespace ? part.SerializeNamespace : null;
                XmlDictionaryCoreXmlWriter fastWriter = RentCoreWriter(writer, part.Name, part.SerializeNamespace, promoteNs, contentsOnly);
                try
                {
                    if (serializerContext is not null)
                    {
                        if (!serializerContext.TrySerialize(part.Type, value, fastWriter))
                        {
                            XmlSerializer.Serialize(fastWriter, value, part.Type, serializerContext);
                        }
                    }
                    else
                    {
                        XmlSerializer.Serialize(fastWriter, value, part.Type, s_plainReflectionOptions);
                    }
                }
                finally
                {
                    ReturnCoreWriter(fastWriter);
                }
                return;
            }

            XmlDictionaryCoreXmlWriter rebuildWriter = RentCoreWriter(writer, rootNameOverride: null, rootNamespaceOverride: null, defaultEmptyElementNamespace: null, contentsOnly);
            try
            {
                XmlSerializer.Serialize(rebuildWriter, value, part.Type, plan.RebuildOptions);
            }
            finally
            {
                ReturnCoreWriter(rebuildWriter);
            }
        }

        // Caches frozen options per part (type, name, namespace, context) so contract
        // resolution and property reconstruction are not repeated on every message.
        private static readonly XmlSerializerOptions s_collectionPartOptions = CreateCollectionPartOptions();
        private static readonly ConcurrentDictionary<XmlSerializerContext, XmlSerializerOptions> _contextCollectionOptionsCache = new();
        private static readonly ConcurrentDictionary<(Type, string, string, XmlSerializerContext), XmlSerializerOptions> _optionsCache = new();
        private static readonly ConcurrentDictionary<(Type, string, string, XmlSerializerContext), PartFastPlan> _fastPlanCache = new();
        private static readonly ConcurrentDictionary<(Type, string, string), XmlTypeInfo> _collectionTypeInfoCache = new();
        private static readonly ConcurrentDictionary<Type, EnumContract> _enumContracts = new();

        [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "CoreWCF reflection fallback options; this package intentionally does not declare IsAotCompatible.")]
        [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "CoreWCF reflection fallback options; this package intentionally does not declare IsAotCompatible.")]
        private static XmlSerializerOptions CreatePlainReflectionOptions()
        {
            var options = new XmlSerializerOptions();
            options.MakeReadOnly(populateMissingResolver: true);
            return options;
        }

        [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "CoreWCF reflection collection options; this package intentionally does not declare IsAotCompatible.")]
        [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "CoreWCF reflection collection options; this package intentionally does not declare IsAotCompatible.")]
        private static XmlSerializerOptions CreateCollectionPartOptions()
        {
            var options = new XmlSerializerOptions { UseXsiTypeDiscriminator = true };
            options.MakeReadOnly(populateMissingResolver: true);
            return options;
        }

        private static void ApplyReadLimits(XmlSerializerOptions target, XmlSerializerContext context)
        {
            if (context is null) return;
            XmlSerializerOptions source = context.Options;
            target.MaxDepth = source.MaxDepth;
            target.MaxCharactersInDocument = source.MaxCharactersInDocument;
            target.MaxCharactersFromEntities = source.MaxCharactersFromEntities;
        }

        internal static XmlSerializerOptions GetContextCollectionOptions(XmlSerializerContext context)
        {
            return _contextCollectionOptionsCache.GetOrAdd(context, static ctx =>
            {
                var options = new XmlSerializerOptions { TypeInfoResolver = ctx, UseXsiTypeDiscriminator = true };
                ApplyReadLimits(options, ctx);
                options.MakeReadOnly();
                return options;
            });
        }

        private sealed class StxPartMessageHeader : MessageHeader
        {
            private readonly PartInfo _part;
            private readonly object _value;
            private readonly XmlSerializerContext _serializerContext;

            public StxPartMessageHeader(PartInfo part, object value, XmlSerializerContext serializerContext)
            {
                _part = part;
                _value = value;
                _serializerContext = serializerContext;
                if (value == null && part.Type.IsValueType && Nullable.GetUnderlyingType(part.Type) is null)
                {
                    CoreWcfThrowHelper.ThrowNullCannotRepresent(part.Type);
                }
            }

            public override string Name => _part.Name;

            public override string Namespace => _part.SerializeNamespace;
            public override string Actor => _part.Actor;
            public override bool MustUnderstand => _part.MustUnderstand;
            public override bool Relay => _part.Relay;

            protected override void OnWriteHeaderContents(XmlDictionaryWriter writer, MessageVersion messageVersion)
            {
                if (_value == null)
                {
                    writer.WriteAttributeString("nil", XsiNamespace, "true");
                    return;
                }
                if (IsScalarType(_part.Type))
                {
                    WriteScalarContent(writer, _value, _part.Type);
                    return;
                }
                WriteNonScalarPart(writer, _value, _part, _serializerContext, contentsOnly: true);
            }
        }
    }
}
