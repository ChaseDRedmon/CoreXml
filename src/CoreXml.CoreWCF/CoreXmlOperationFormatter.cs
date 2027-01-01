// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Diagnostics;
using CoreXml.Serialization;
using System.Xml;
using CoreWCF;
using CoreWCF.Channels;
using CoreWCF.Description;
using CoreWCF.Dispatcher;

namespace CoreXml.CoreWCF
{
    // Operation formatter that serializes the body and header of the XMLSerializer
    // message format with CoreXml. It inherits the stock CoreWCF message
    // layout (envelope, body wrapping, stream handling) and only replaces the
    // body/header XML serialization.
    // The binding owns addressing, SOAP processing attributes and protocol faults.
    internal sealed class CoreXmlOperationFormatter : OperationFormatter
    {
        private readonly XmlSerializerContext? _serializerContext;
        private readonly bool _isDataContract;
        private readonly XmlSerializerOptions? _dataContractOptions;
        internal XmlSerializerOptions? DataContractOptions => _dataContractOptions;
        private readonly CoreXmlWcfSerializer _requestBodySerializer;
        private readonly CoreXmlWcfSerializer? _replyBodySerializer;
        private readonly CoreXmlWcfSerializer _requestHeaderSerializer;
        private readonly CoreXmlWcfSerializer? _replyHeaderSerializer;

        [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "CoreWCF operation dispatch is reflection-based; this package intentionally does not declare IsAotCompatible.")]
        [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "CoreWCF operation dispatch is reflection-based; this package intentionally does not declare IsAotCompatible.")]
        public CoreXmlOperationFormatter(
            OperationDescription description,
            bool isRpc,
            bool isEncoded,
            XmlSerializerContext? serializerContext = null,
            bool isDataContract = false,
            bool preserveObjectReferences = false)
            : base(description, isRpc, isEncoded)
        {
            _serializerContext = serializerContext;
            _isDataContract = isDataContract;
            if (isDataContract && serializerContext == null)
            {
                var dcOpts = new XmlDataContractOptions
                {
                    PreserveObjectReferences = preserveObjectReferences
                };
                if (description.KnownTypes != null)
                {
                    foreach (Type knownType in description.KnownTypes)
                    {
                        dcOpts.KnownTypes.Add(knownType);
                    }
                }
                XmlSerializerOptions opts = DataContractXmlTypeInfoResolver.CreateOptions(dcOpts);
                opts.MakeReadOnly();
                _dataContractOptions = opts;
            }
            else if (isDataContract && serializerContext != null && preserveObjectReferences)
            {
                _dataContractOptions = CoreXmlWcfSerializer.CreateContextPartOptionsWithReferenceHandler(
                    serializerContext,
                    XmlReferenceHandler.PreserveDataContract);
            }
            _requestBodySerializer = CreateBodySerializer(RequestDescription, serializerContext, isDataContract, _dataContractOptions);
            _requestHeaderSerializer = CreateHeaderSerializer(RequestDescription, OperationName, serializerContext, isDataContract, _dataContractOptions);
            _replyBodySerializer = null;
            _replyHeaderSerializer = null;
            if (ReplyDescription != null)
            {
                _replyBodySerializer = CreateBodySerializer(ReplyDescription, serializerContext, isDataContract, _dataContractOptions);
                _replyHeaderSerializer = CreateHeaderSerializer(ReplyDescription, OperationName, serializerContext, isDataContract, _dataContractOptions);
            }
        }

        protected override void SerializeBody(XmlDictionaryWriter writer, MessageVersion version, string action, MessageDescription messageDescription, object? returnValue, object?[] parameters, bool isRequest)
        {
            var serializer = isRequest ? _requestBodySerializer : _replyBodySerializer;
            using Activity? activity = CoreXmlCoreWcfTelemetry.StartSerializeBody();
            long startTimestamp = CoreXmlCoreWcfTelemetry.GetStartTimestamp(activity);
            try
            {
                serializer!.SerializeBody(writer, returnValue, parameters);
                CoreXmlCoreWcfTelemetry.Record(activity, startTimestamp, "serialize_body", isRequest, version, "success");
            }
            catch (Exception ex)
            {
                CoreXmlCoreWcfTelemetry.Record(
                    activity,
                    startTimestamp,
                    "serialize_body",
                    isRequest,
                    version,
                    "failure",
                    CoreXmlCoreWcfTelemetry.FailureKindTag(ex));
                throw;
            }
        }

        protected override object? DeserializeBody(XmlDictionaryReader reader, MessageVersion version, string action, MessageDescription messageDescription, object?[] parameters, bool isRequest)
        {
            var serializer = isRequest ? _requestBodySerializer : _replyBodySerializer;
            using Activity? activity = CoreXmlCoreWcfTelemetry.StartDeserializeBody();
            long startTimestamp = CoreXmlCoreWcfTelemetry.GetStartTimestamp(activity);
            try
            {
                object? result = serializer!.DeserializeBody(reader, parameters, isRequest);
                CoreXmlCoreWcfTelemetry.Record(activity, startTimestamp, "deserialize_body", isRequest, version, "success");
                return result;
            }
            catch (Exception ex) when (isRequest && IsInputFailure(ex))
            {
                CoreXmlCoreWcfTelemetry.Record(
                    activity,
                    startTimestamp,
                    "deserialize_body",
                    isRequest,
                    version,
                    "failure",
                    CoreXmlCoreWcfTelemetry.FailureKindTag(ex));
                throw RequestFault(version, ex);
            }
            catch (Exception ex)
            {
                CoreXmlCoreWcfTelemetry.Record(
                    activity,
                    startTimestamp,
                    "deserialize_body",
                    isRequest,
                    version,
                    "failure",
                    CoreXmlCoreWcfTelemetry.FailureKindTag(ex));
                throw;
            }
        }

        private static NetDispatcherFaultException RequestFault(MessageVersion version, Exception error)
        {
            // CoreWCF 1.9.2 writes a nested subcode as SOAP 1.1 faultcode.
            // Omit it there to emit Client. Keep values out of the wire reason.
            const string reason = "Invalid SOAP request content.";
            return Equals(version.Envelope, EnvelopeVersion.Soap11)
                ? new NetDispatcherFaultException(reason, FaultCode.CreateSenderFaultCode(null), error)
                : NetDispatcherFaultException.CreateDeserializationFailedFault(reason, error);
        }

        private static bool IsInputFailure(Exception ex) =>
            ex is XmlException or XmlProcessingException or OverflowException or FormatException
                or InvalidOperationException { InnerException: XmlProcessingException }
                or (ArgumentException and not ArgumentNullException);

        protected override void AddHeadersToMessage(Message message, MessageDescription messageDescription, object?[] parameters, bool isRequest)
        {
            var serializer = isRequest ? _requestHeaderSerializer : _replyHeaderSerializer;
            serializer?.AddMessageHeaders(message.Headers, parameters);
        }

        protected override void GetHeadersFromMessage(Message message, MessageDescription messageDescription, object?[] parameters, bool isRequest)
        {
            var serializer = isRequest ? _requestHeaderSerializer : _replyHeaderSerializer;
            if (serializer is null || serializer.HeaderParts.IsEmpty) return;

            MessageHeaders headers = message.Headers;
            var headerParts = serializer.HeaderParts;
            object?[] stagedValues = new object?[headerParts.Length];
            List<MessageHeaderInfo>? stagedUnderstood = null;

            for (int i = 0; i < headerParts.Length; i++)
            {
                CoreXmlWcfSerializer.PartInfo part = headerParts[i];
                int index = part.FindHeader(headers);
                if (index < 0)
                {
                    stagedValues[i] = CoreXmlWcfSerializer.DefaultValue(part.Type);
                    continue;
                }

                try
                {
                    using XmlDictionaryReader reader = headers.GetReaderAtHeader(index);
                    stagedValues[i] = CoreXmlWcfSerializer.DeserializePart(reader, part.Type, part.Name, part.DeserializeNamespace, _serializerContext, isRequest, _isDataContract, _dataContractOptions);
                }
                catch (Exception ex) when ((part.MustUnderstand || part.Relay || part.Actor.Length != 0) &&
                    (IsInputFailure(ex) || ex is InvalidOperationException))
                {
                    // The stock XML formatter surfaces malformed declared headers as
                    // communication failures for explicitly targeted headers.
                    throw new CommunicationException("Unable to deserialize a declared SOAP header.", ex);
                }
                catch (Exception ex) when (isRequest && IsInputFailure(ex))
                {
                    throw RequestFault(message.Version, ex);
                }

                MessageHeaderInfo selected = headers[index];
                if (!headers.IsUnderstood(index))
                {
                    stagedUnderstood ??= [];
                    if (!stagedUnderstood.Contains(selected))
                        stagedUnderstood.Add(selected);
                }
            }

            // Commit staged header values and UnderstoodHeaders atomically only after every declared header succeeds.
            for (int i = 0; i < headerParts.Length; i++)
                parameters[headerParts[i].Index] = stagedValues[i];

            if (stagedUnderstood is not null)
            {
                for (int i = 0; i < stagedUnderstood.Count; i++)
                    headers.UnderstoodHeaders.Add(stagedUnderstood[i]);
            }
        }

        // A header is an "unknown header collection" (a catch-all) when it is multiple
        // and typed as XmlElement, matching CoreWCF's internal IsUnknownHeaderCollection.
        private static bool IsUnknownHeaderCollection(MessageHeaderDescription header)
        {
            return header.Multiple && header.Type == typeof(XmlElement);
        }

        private static CoreXmlWcfSerializer CreateBodySerializer(MessageDescription message, XmlSerializerContext? serializerContext, bool isDataContract, XmlSerializerOptions? dataContractOptions)
        {
            MessagePartDescriptionCollection bodyParts = message.Body.Parts;
            MessagePartDescription? returnValue = message.Body.ReturnValue;
            bool hasReturnValue = returnValue != null;
            // A typed message (message contract) has a void return value; the return value
            // is the container and the body parts are its members, so it is not a part itself.
            bool isTypedMessage = hasReturnValue && returnValue!.Type == typeof(void);

            // Each body part carries its own namespace; the wrapper uses the message's
            // WrapperName/WrapperNamespace (both may be null, in which case the message
            // is not wrapped).
            var bodyPartInfos = new List<CoreXmlWcfSerializer.PartInfo>();
            if (hasReturnValue && !isTypedMessage)
            {
                bodyPartInfos.Add(new CoreXmlWcfSerializer.PartInfo(returnValue!.Name, returnValue.Type, returnValue.Index, returnValue.Namespace, returnValue.Namespace));
            }
            foreach (MessagePartDescription part in bodyParts)
            {
                bodyPartInfos.Add(new CoreXmlWcfSerializer.PartInfo(part.Name, part.Type, part.Index, part.Namespace, part.Namespace));
            }

            string? rootName = message.Body.WrapperName;
            string? rootNamespace = message.Body.WrapperNamespace;
            return new CoreXmlWcfSerializer(rootName, rootNamespace, hasReturnValue, [.. bodyPartInfos], [], isTypedMessage, serializerContext, isDataContract, dataContractOptions);
        }

        private static CoreXmlWcfSerializer CreateHeaderSerializer(MessageDescription message, string operationName, XmlSerializerContext? serializerContext, bool isDataContract, XmlSerializerOptions? dataContractOptions)
        {
            var headerPartInfos = new List<CoreXmlWcfSerializer.PartInfo>();
            foreach (MessageHeaderDescription header in message.Headers)
            {
                if (IsUnknownHeaderCollection(header))
                {
                    continue;
                }
                headerPartInfos.Add(new CoreXmlWcfSerializer.PartInfo(header.Name, header.Type, header.Index, header.Namespace, header.Namespace,
                    header.Actor, header.MustUnderstand, header.Relay));
            }
            return new CoreXmlWcfSerializer(operationName, string.Empty, false, [], [.. headerPartInfos], false, serializerContext, isDataContract, dataContractOptions);
        }
    }
}
