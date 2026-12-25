// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.Serialization;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml;
using CoreWCF;
using CoreWCF.Channels;
using CoreWCF.Description;
using CoreWCF.Dispatcher;

namespace CoreXml.CoreWCF
{
    /// <summary>
    /// <see cref="XmlObjectSerializer"/> adapter backed by <see cref="CoreXml"/> for serializing
    /// and deserializing typed SOAP 1.1 <c>&lt;detail&gt;</c> and SOAP 1.2 <c>&lt;Detail&gt;</c> fault payloads.
    /// </summary>
    public sealed class CoreXmlObjectSerializer : XmlObjectSerializer
    {
        private const string TrimMessage = "SOAP fault detail serialization may require unreferenced types unless an XmlSerializerContext is supplied.";
        private const string AotMessage = "SOAP fault detail serialization may require dynamic code unless an XmlSerializerContext is supplied.";

        private readonly Type _detailType;
        private readonly string _rootName;
        private readonly string _rootNamespace;
        private readonly CoreXmlWcfSerializer.PartInfo _partInfo;
        private readonly XmlSerializerContext? _serializerContext;
        private readonly bool _useDataContract;
        private readonly XmlSerializerOptions? _serializerOptions;

        /// <summary>Gets the CLR type serialized by this fault detail serializer.</summary>
        public Type DetailType => _detailType;

        /// <summary>Gets the root element local name written and expected for the fault detail.</summary>
        public string RootName => _rootName;

        /// <summary>Gets the root element XML namespace URI written and expected for the fault detail.</summary>
        public string RootNamespace => _rootNamespace;

        /// <summary>
        /// Initializes a new <see cref="CoreXmlObjectSerializer"/> for <paramref name="detailType"/>.
        /// </summary>
        [RequiresUnreferencedCode(TrimMessage)]
        [RequiresDynamicCode(AotMessage)]
        public CoreXmlObjectSerializer(
            Type detailType,
            string? rootName = null,
            string? rootNamespace = null,
            XmlSerializerContext? serializerContext = null,
            bool useDataContract = false,
            XmlSerializerOptions? serializerOptions = null)
        {
            ArgumentNullException.ThrowIfNull(detailType);
            if (serializerOptions is not null && (serializerOptions.AllowDtd || serializerOptions.ExternalDtdResolver is not null))
            {
                throw new NotSupportedException("DTD processing and external DTD resolvers are prohibited for SOAP fault serialization.");
            }
            _detailType = detailType;
            _serializerContext = serializerContext;
            _useDataContract = useDataContract;
            _serializerOptions = serializerOptions ?? CreateDefaultOptions(useDataContract, serializerContext);
            (_rootName, _rootNamespace) = ResolveRootNameAndNamespace(
                detailType, rootName, rootNamespace, useDataContract, serializerContext, _serializerOptions);
            _partInfo = new CoreXmlWcfSerializer.PartInfo(_rootName, detailType, 0, _rootNamespace, _rootNamespace);
        }

        /// <inheritdoc/>
        [RequiresUnreferencedCode(TrimMessage)]
        [RequiresDynamicCode(AotMessage)]
        public override bool IsStartObject(XmlDictionaryReader reader)
        {
            ArgumentNullException.ThrowIfNull(reader);
            reader.MoveToContent();
            return reader.NodeType == XmlNodeType.Element
                && string.Equals(reader.LocalName, _rootName, StringComparison.Ordinal)
                && string.Equals(reader.NamespaceURI ?? string.Empty, _rootNamespace, StringComparison.Ordinal);
        }

        /// <inheritdoc/>
        [RequiresUnreferencedCode(TrimMessage)]
        [RequiresDynamicCode(AotMessage)]
        public override void WriteObject(XmlDictionaryWriter writer, object? graph)
        {
            ArgumentNullException.ThrowIfNull(writer);
            CoreXmlWcfSerializer.WritePart(
                writer,
                graph,
                _partInfo,
                _serializerContext,
                contentsOnly: false,
                _useDataContract,
                _serializerOptions);
        }

        /// <inheritdoc/>
        [RequiresUnreferencedCode(TrimMessage)]
        [RequiresDynamicCode(AotMessage)]
        public override void WriteStartObject(XmlDictionaryWriter writer, object? graph)
        {
            ArgumentNullException.ThrowIfNull(writer);
            writer.WriteStartElement(_rootName, _rootNamespace);
        }

        /// <inheritdoc/>
        [RequiresUnreferencedCode(TrimMessage)]
        [RequiresDynamicCode(AotMessage)]
        public override void WriteObjectContent(XmlDictionaryWriter writer, object? graph)
        {
            ArgumentNullException.ThrowIfNull(writer);
            if (graph == null)
            {
                writer.WriteAttributeString("i", "nil", CoreXmlWcfSerializer.XsiNamespace, "true");
                return;
            }

            CoreXmlWcfSerializer.WritePart(
                writer,
                graph,
                _partInfo,
                _serializerContext,
                contentsOnly: true,
                _useDataContract,
                _serializerOptions);
        }

        /// <inheritdoc/>
        [RequiresUnreferencedCode(TrimMessage)]
        [RequiresDynamicCode(AotMessage)]
        public override void WriteEndObject(XmlDictionaryWriter writer)
        {
            ArgumentNullException.ThrowIfNull(writer);
            writer.WriteEndElement();
        }

        /// <inheritdoc/>
        [RequiresUnreferencedCode(TrimMessage)]
        [RequiresDynamicCode(AotMessage)]
        public override object? ReadObject(XmlDictionaryReader reader, bool verifyObjectName)
        {
            ArgumentNullException.ThrowIfNull(reader);
            reader.MoveToContent();
            if (verifyObjectName && !IsStartObject(reader))
            {
                throw new SerializationException(
                    $"Expected fault detail element '{{{_rootNamespace}}}{_rootName}' but found '{{{reader.NamespaceURI}}}{reader.LocalName}'.");
            }

            string effectiveName = verifyObjectName ? _rootName : reader.LocalName;
            string effectiveNs = verifyObjectName ? _rootNamespace : (reader.NamespaceURI ?? string.Empty);
            return CoreXmlWcfSerializer.DeserializePart(
                reader,
                _detailType,
                effectiveName,
                effectiveNs,
                _serializerContext,
                isRequest: false,
                _useDataContract,
                _serializerOptions);
        }

        [RequiresUnreferencedCode(TrimMessage)]
        [RequiresDynamicCode(AotMessage)]
        private static XmlSerializerOptions? CreateDefaultOptions(bool useDataContract, XmlSerializerContext? serializerContext)
        {
            if (useDataContract && serializerContext == null)
            {
                XmlSerializerOptions opts = DataContractXmlTypeInfoResolver.CreateOptions();
                opts.MakeReadOnly();
                return opts;
            }
            return null;
        }

        [RequiresUnreferencedCode(TrimMessage)]
        [RequiresDynamicCode(AotMessage)]
        private static (string Name, string Namespace) ResolveRootNameAndNamespace(
            Type detailType,
            string? explicitName,
            string? explicitNamespace,
            bool useDataContract,
            XmlSerializerContext? serializerContext,
            XmlSerializerOptions? serializerOptions)
        {
            string? name = explicitName;
            string? ns = explicitNamespace;

            if (string.IsNullOrEmpty(name) || ns == null)
            {
                // When reflecting without an XmlSerializerContext or DataContract resolver, check BCL
                // [System.Xml.Serialization.XmlRoot] first because ReflectionXmlTypeInfoResolver only
                // inspects CoreXml.Serialization attributes.
                if (!useDataContract && serializerContext == null)
                {
                    System.Xml.Serialization.XmlRootAttribute? bclRoot = detailType.GetCustomAttribute<System.Xml.Serialization.XmlRootAttribute>();
                    if (bclRoot != null)
                    {
                        if (string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(bclRoot.ElementName))
                        {
                            name = bclRoot.ElementName;
                        }
                        if (ns == null && bclRoot.Namespace != null)
                        {
                            ns = bclRoot.Namespace;
                        }
                    }
                }

                if (string.IsNullOrEmpty(name) || ns == null)
                {
                    XmlTypeInfo? typeInfo = TryResolveTypeInfo(detailType, serializerContext, serializerOptions);
                    if (typeInfo != null)
                    {
                        if (string.IsNullOrEmpty(name))
                        {
                            name = typeInfo.RootName.Name;
                        }
                        if (ns == null)
                        {
                            ns = typeInfo.RootName.Namespace;
                        }
                    }
                }
            }

            if (string.IsNullOrEmpty(name))
            {
                name = detailType.Name;
            }
            if (ns == null)
            {
                ns = useDataContract
                    ? (string.IsNullOrEmpty(detailType.Namespace)
                        ? "http://schemas.datacontract.org/2004/07/"
                        : "http://schemas.datacontract.org/2004/07/" + detailType.Namespace)
                    : string.Empty;
            }

            return (name, ns ?? string.Empty);
        }

        [RequiresUnreferencedCode(TrimMessage)]
        [RequiresDynamicCode(AotMessage)]
        private static XmlTypeInfo? TryResolveTypeInfo(
            Type detailType,
            XmlSerializerContext? serializerContext,
            XmlSerializerOptions? serializerOptions)
        {
            try
            {
                if (serializerOptions != null)
                {
                    return serializerOptions.TryGetTypeInfo(detailType, out XmlTypeInfo? info) ? info : null;
                }
                if (serializerContext != null)
                {
                    return serializerContext.GetTypeInfo(detailType);
                }
                return CoreXmlWcfSerializer.DefaultPartOptions.TryGetTypeInfo(detailType, out XmlTypeInfo? defaultInfo)
                    ? defaultInfo
                    : null;
            }
            catch (NotSupportedException)
            {
                return null;
            }
        }
    }

    /// <summary>
    /// Helper API for creating and reading typed SOAP 1.1 <c>&lt;detail&gt;</c> and SOAP 1.2 <c>&lt;Detail&gt;</c>
    /// fault messages using <see cref="CoreXml"/>.
    /// </summary>
    public static class CoreXmlSoapFaultSerializer
    {
        private const string TrimMessage = "SOAP fault detail serialization may require unreferenced types unless an XmlSerializerContext is supplied.";
        private const string AotMessage = "SOAP fault detail serialization may require dynamic code unless an XmlSerializerContext is supplied.";

        /// <summary>
        /// Creates a CoreWCF <see cref="Message"/> containing a typed SOAP 1.1 or SOAP 1.2 fault serialized via <see cref="CoreXml"/>.
        /// </summary>
        [RequiresUnreferencedCode(TrimMessage)]
        [RequiresDynamicCode(AotMessage)]
        public static Message CreateFaultMessage<TDetail>(
            MessageVersion version,
            TDetail detail,
            string reason,
            FaultCode? code = null,
            string? action = null,
            string? detailName = null,
            string? detailNamespace = null,
            XmlSerializerContext? serializerContext = null,
            bool useDataContract = false,
            XmlSerializerOptions? serializerOptions = null)
        {
            ArgumentNullException.ThrowIfNull(version);
            ArgumentException.ThrowIfNullOrWhiteSpace(reason);

            FaultCode effectiveCode = code ?? FaultCode.CreateSenderFaultCode(null);
            var faultReason = new FaultReason(reason);
            var serializer = new CoreXmlObjectSerializer(
                typeof(TDetail),
                detailName,
                detailNamespace,
                serializerContext,
                useDataContract,
                serializerOptions);
            MessageFault messageFault = MessageFault.CreateFault(effectiveCode, faultReason, detail, serializer, actor: string.Empty, node: string.Empty);
            string? effectiveAction = action ?? (version.Addressing == AddressingVersion.None ? null : WsAddressing10.FaultActionUri);
            return Message.CreateMessage(version, messageFault, effectiveAction);
        }

        /// <summary>
        /// Attempts to deserialize a typed SOAP 1.1 <c>&lt;detail&gt;</c> or SOAP 1.2 <c>&lt;Detail&gt;</c>
        /// payload from <paramref name="fault"/> using <see cref="CoreXml"/>.
        /// </summary>
        [RequiresUnreferencedCode(TrimMessage)]
        [RequiresDynamicCode(AotMessage)]
        public static bool TryReadFaultDetail<TDetail>(
            MessageFault fault,
            [MaybeNullWhen(false)] out TDetail detail,
            string? detailName = null,
            string? detailNamespace = null,
            XmlSerializerContext? serializerContext = null,
            bool useDataContract = false,
            XmlSerializerOptions? serializerOptions = null)
        {
            ArgumentNullException.ThrowIfNull(fault);
            if (!fault.HasDetail)
            {
                detail = default;
                return false;
            }

            var serializer = new CoreXmlObjectSerializer(
                typeof(TDetail),
                detailName,
                detailNamespace,
                serializerContext,
                useDataContract,
                serializerOptions);

            using XmlDictionaryReader reader = fault.GetReaderAtDetailContents();
            reader.MoveToContent();
            if (!serializer.IsStartObject(reader))
            {
                detail = default;
                return false;
            }

            detail = (TDetail)serializer.ReadObject(reader, verifyObjectName: true)!;
            return true;
        }
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "CoreWCF dispatch fault formatting is invoked from the CoreWCF runtime pipeline (not AOT-compatible).")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "CoreWCF dispatch fault formatting is invoked from the CoreWCF runtime pipeline (not AOT-compatible).")]
    internal sealed class CoreXmlDispatchFaultFormatter : IDispatchFaultFormatter
    {
        private readonly IDispatchFaultFormatter? _innerFormatter;
        private readonly Dictionary<Type, (FaultDescription Description, CoreXmlObjectSerializer Serializer)> _faultSerializers;
        private readonly XmlSerializerContext? _serializerContext;
        private readonly bool _isDataContract;
        private readonly XmlSerializerOptions? _dataContractOptions;

        public CoreXmlDispatchFaultFormatter(
            OperationDescription operation,
            IDispatchFaultFormatter? innerFormatter,
            XmlSerializerContext? serializerContext,
            bool isDataContract,
            XmlSerializerOptions? dataContractOptions)
        {
            ArgumentNullException.ThrowIfNull(operation);
            _innerFormatter = innerFormatter;
            _serializerContext = serializerContext;
            _isDataContract = isDataContract;
            _dataContractOptions = dataContractOptions;
            _faultSerializers = new Dictionary<Type, (FaultDescription, CoreXmlObjectSerializer)>();

            if (operation.Faults != null)
            {
                Dictionary<Type, FaultContractAttribute> declaredAttrs = CollectFaultContractAttributes(operation);
                foreach (FaultDescription fault in operation.Faults)
                {
                    if (fault?.DetailType != null && !_faultSerializers.ContainsKey(fault.DetailType))
                    {
                        declaredAttrs.TryGetValue(fault.DetailType, out FaultContractAttribute? attr);
                        string? explicitName = !string.IsNullOrEmpty(attr?.Name) ? attr.Name : null;
                        string? explicitNamespace = attr?.Namespace;
                        var serializer = new CoreXmlObjectSerializer(
                            fault.DetailType,
                            explicitName,
                            explicitNamespace,
                            serializerContext,
                            isDataContract,
                            dataContractOptions);
                        _faultSerializers.Add(fault.DetailType, (fault, serializer));
                    }
                }
            }
        }

        private static Dictionary<Type, FaultContractAttribute> CollectFaultContractAttributes(OperationDescription operation)
        {
            var map = new Dictionary<Type, FaultContractAttribute>();
            MethodInfo?[] methods = [operation.SyncMethod, operation.TaskMethod, operation.BeginMethod, operation.EndMethod];
            for (int i = 0; i < methods.Length; i++)
            {
                MethodInfo? method = methods[i];
                if (method == null)
                {
                    continue;
                }
                foreach (FaultContractAttribute attr in method.GetCustomAttributes<FaultContractAttribute>(inherit: true))
                {
                    if (attr?.DetailType != null && !map.ContainsKey(attr.DetailType))
                    {
                        map.Add(attr.DetailType, attr);
                    }
                }
            }
            return map;
        }

        [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "FaultException<T>.Detail is a well-known public property on FaultException<T>.")]
        public MessageFault Serialize(FaultException faultException, out string action)
        {
            ArgumentNullException.ThrowIfNull(faultException);

            Type faultType = faultException.GetType();
            if (faultType.IsGenericType && faultType.GetGenericTypeDefinition() == typeof(FaultException<>))
            {
                Type detailType = faultType.GetGenericArguments()[0];
                if (_faultSerializers.TryGetValue(detailType, out var entry))
                {
                    object? detailValue = faultType.GetProperty("Detail", BindingFlags.Public | BindingFlags.Instance)?.GetValue(faultException);
                    action = !string.IsNullOrEmpty(faultException.Action)
                        ? faultException.Action
                        : entry.Description.Action;
                    return MessageFault.CreateFault(faultException.Code, faultException.Reason, detailValue, entry.Serializer, actor: string.Empty, node: string.Empty);
                }

                // Undeclared typed FaultException<T>: still format with STX when FormatFaults is explicitly enabled.
                object? undeclaredDetail = faultType.GetProperty("Detail", BindingFlags.Public | BindingFlags.Instance)?.GetValue(faultException);
                var fallbackSerializer = new CoreXmlObjectSerializer(
                    detailType,
                    rootName: null,
                    rootNamespace: null,
                    _serializerContext,
                    _isDataContract,
                    _dataContractOptions);
                action = faultException.Action;
                return MessageFault.CreateFault(faultException.Code, faultException.Reason, undeclaredDetail, fallbackSerializer, actor: string.Empty, node: string.Empty);
            }

            if (_innerFormatter != null)
            {
                return _innerFormatter.Serialize(faultException, out action);
            }

            action = faultException.Action;
            return faultException.CreateMessageFault();
        }
    }
}
