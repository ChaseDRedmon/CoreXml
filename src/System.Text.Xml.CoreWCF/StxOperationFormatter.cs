// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Xml;
using CoreWCF;
using CoreWCF.Channels;
using CoreWCF.Description;
using CoreWCF.Dispatcher;
using System.Text.Xml;

namespace System.Text.Xml.CoreWCF
{
    // Operation formatter that serializes the body and header of the XMLSerializer
    // message format with System.Text.Xml. It inherits the stock CoreWCF message
    // layout (envelope, body wrapping, RPC, stream handling) and only replaces the
    // body/header XML serialization.
    //
    // Headers are written with the STX serializer. Only headers with default
    // mustUnderstand/actor/relay settings are supported; unsupported settings are
    // rejected when the operation behavior is applied (see UseSystemTextXmlAttribute).
    internal sealed class StxOperationFormatter : OperationFormatter
    {
        private readonly StxXmlSerializer _requestBodySerializer;
        private readonly StxXmlSerializer _replyBodySerializer;
        private readonly StxXmlSerializer _requestHeaderSerializer;
        private readonly StxXmlSerializer _replyHeaderSerializer;

        public StxOperationFormatter(OperationDescription description, bool isRpc, bool isEncoded)
            : base(description, isRpc, isEncoded)
        {
            _requestBodySerializer = CreateBodySerializer(RequestDescription, OperationName);
            _requestHeaderSerializer = CreateHeaderSerializer(RequestDescription, OperationName);
            _replyBodySerializer = null;
            _replyHeaderSerializer = null;
            if (ReplyDescription != null)
            {
                _replyBodySerializer = CreateBodySerializer(ReplyDescription, OperationName);
                _replyHeaderSerializer = CreateHeaderSerializer(ReplyDescription, OperationName);
            }
        }

        protected override void SerializeBody(XmlDictionaryWriter writer, MessageVersion version, string action, MessageDescription messageDescription, object returnValue, object[] parameters, bool isRequest)
        {
            var serializer = isRequest ? _requestBodySerializer : _replyBodySerializer;
            serializer!.SerializeBody(writer, returnValue, parameters);
        }

        protected override object DeserializeBody(XmlDictionaryReader reader, MessageVersion version, string action, MessageDescription messageDescription, object[] parameters, bool isRequest)
        {
            var serializer = isRequest ? _requestBodySerializer : _replyBodySerializer;
            return serializer!.DeserializeBody(reader, parameters);
        }

        protected override void AddHeadersToMessage(Message message, MessageDescription messageDescription, object[] parameters, bool isRequest)
        {
            var serializer = isRequest ? _requestHeaderSerializer : _replyHeaderSerializer;
            if (serializer is null || messageDescription.Headers.Count == 0)
            {
                return;
            }

            int headerCount = 0;
            foreach (MessageHeaderDescription headerDescription in messageDescription.Headers)
            {
                if (!IsUnknownHeaderCollection(headerDescription))
                {
                    headerCount++;
                }
            }
            object[] headerValues = new object[headerCount];
            int headerIndex = 0;
            foreach (MessageHeaderDescription headerDescription in messageDescription.Headers)
            {
                if (!IsUnknownHeaderCollection(headerDescription))
                {
                    headerValues[headerIndex++] = parameters[headerDescription.Index];
                }
            }

            MemoryStream memoryStream = new MemoryStream();
            byte[] bytes;
            using (XmlDictionaryWriter bufferWriter = XmlDictionaryWriter.CreateTextWriter(memoryStream))
            {
                bufferWriter.WriteStartElement("root");
                serializer.SerializeHeaders(bufferWriter, headerValues);
                bufferWriter.WriteEndElement();
                bufferWriter.Flush();
                bytes = memoryStream.ToArray();
            }
            string xml = Encoding.UTF8.GetString(bytes);
            XmlDocument doc = new XmlDocument();
            doc.Load(new StringReader(xml));

            foreach (XmlElement element in doc.DocumentElement.ChildNodes)
            {
                message.Headers.Add(new XmlElementHeader(element, false, null, false));
            }
        }

        protected override void GetHeadersFromMessage(Message message, MessageDescription messageDescription, object[] parameters, bool isRequest)
        {
            if (messageDescription.Headers.Count == 0)
            {
                return;
            }

            MessageHeaders headers = message.Headers;
            foreach (MessageHeaderDescription headerDescription in messageDescription.Headers)
            {
                if (IsUnknownHeaderCollection(headerDescription))
                {
                    continue;
                }

                // The received header is a MessageHeaderInfo (its content was already
                // consumed by CoreWCF), so read the content through the header reader.
                int matchedIndex = -1;
                for (int i = 0; i < headers.Count; i++)
                {
                    MessageHeaderInfo info = headers[i];
                    if (info.Name == headerDescription.Name && info.Namespace == headerDescription.Namespace)
                    {
                        matchedIndex = i;
                        break;
                    }
                }

                if (matchedIndex < 0)
                {
                    continue;
                }

                XmlDictionaryReader readerAtHeader = headers.GetReaderAtHeader(matchedIndex);
                string xml = StxXmlSerializer.ReadElementToString(readerAtHeader);
                readerAtHeader.Dispose();
                object value = DeserializeHeader(xml, headerDescription);
                parameters[headerDescription.Index] = value;
            }
        }

        // A header is an "unknown header collection" (a catch-all) when it is multiple
        // and typed as XmlElement, matching CoreWCF's internal IsUnknownHeaderCollection.
        private static bool IsUnknownHeaderCollection(MessageHeaderDescription header)
        {
            return header.Multiple && header.Type == typeof(XmlElement);
        }

        private static object DeserializeHeader(string xml, MessageHeaderDescription headerDescription)
        {
            if (IsScalarType(headerDescription.Type))
            {
                XmlDocument doc = new XmlDocument();
                doc.Load(new StringReader(xml));
                return ConvertScalar(doc.DocumentElement!.InnerText ?? string.Empty, headerDescription.Type);
            }
            // Complex header: deserialize the full element (root name = header name) via STX.
            var options = StxXmlSerializer.CreatePartOptions(headerDescription.Name, headerDescription.Type, headerDescription.Namespace);
            return XmlSerializer.Deserialize(xml, headerDescription.Type, options);
        }

        private static bool IsScalarType(Type type)
        {
            Type t = Nullable.GetUnderlyingType(type) ?? type;
            // DateTime and other non-XmlConvert scalars are deserialized through STX below.
            return t == typeof(string) || t == typeof(bool) || t == typeof(int) || t == typeof(long)
                || t == typeof(short) || t == typeof(byte) || t == typeof(char)
                || t == typeof(double) || t == typeof(float) || t == typeof(decimal)
                || t == typeof(Guid);
        }

        private static object ConvertScalar(string text, Type type)
        {
            Type t = Nullable.GetUnderlyingType(type) ?? type;
            object value;
            if (t == typeof(string)) value = text;
            else if (t == typeof(bool)) value = XmlConvert.ToBoolean(text);
            else if (t == typeof(int)) value = XmlConvert.ToInt32(text);
            else if (t == typeof(long)) value = XmlConvert.ToInt64(text);
            else if (t == typeof(short)) value = XmlConvert.ToInt16(text);
            else if (t == typeof(byte)) value = XmlConvert.ToByte(text);
            else if (t == typeof(char)) value = text.Length == 1 ? text[0] : throw new FormatException($"A char requires one UTF-16 code unit.");
            else if (t == typeof(double)) value = XmlConvert.ToDouble(text);
            else if (t == typeof(float)) value = XmlConvert.ToSingle(text);
            else if (t == typeof(decimal)) value = XmlConvert.ToDecimal(text);
            else if (t == typeof(Guid)) value = XmlConvert.ToGuid(text);
            else throw new NotSupportedException($"Unsupported scalar header type: {t.FullName}.");
            return value;
        }

        private static StxXmlSerializer CreateBodySerializer(MessageDescription message, string operationName)
        {
            MessagePartDescriptionCollection bodyParts = message.Body.Parts;
            MessagePartDescription returnValue = message.Body.ReturnValue;
            bool hasReturnValue = returnValue != null;
            // A typed message (message contract) has a void return value; the return value
            // is the container and the body parts are its members, so it is not a part itself.
            bool isTypedMessage = hasReturnValue && returnValue!.Type == typeof(void);
            string rootNamespace = hasReturnValue ? returnValue!.Namespace : (bodyParts.Count > 0 ? bodyParts[0].Namespace : string.Empty);

            var bodyPartInfos = new List<StxXmlSerializer.PartInfo>();
            if (hasReturnValue && !isTypedMessage)
            {
                bodyPartInfos.Add(new StxXmlSerializer.PartInfo(returnValue!.Name, returnValue.Type, returnValue.Index, rootNamespace, rootNamespace));
            }
            foreach (MessagePartDescription part in bodyParts)
            {
                bodyPartInfos.Add(new StxXmlSerializer.PartInfo(part.Name, part.Type, part.Index, rootNamespace, rootNamespace));
            }

            string rootName = message.Body.WrapperName ?? operationName;
            return new StxXmlSerializer(rootName, rootNamespace, hasReturnValue, bodyPartInfos.ToArray(), Array.Empty<StxXmlSerializer.PartInfo>(), isTypedMessage);
        }

        private static StxXmlSerializer CreateHeaderSerializer(MessageDescription message, string operationName)
        {
            var headerPartInfos = new List<StxXmlSerializer.PartInfo>();
            foreach (MessageHeaderDescription header in message.Headers)
            {
                if (IsUnknownHeaderCollection(header))
                {
                    continue;
                }
                headerPartInfos.Add(new StxXmlSerializer.PartInfo(header.Name, header.Type, header.Index, header.Namespace, header.Namespace));
            }
            return new StxXmlSerializer(operationName, string.Empty, false, Array.Empty<StxXmlSerializer.PartInfo>(), headerPartInfos.ToArray(), false);
        }
    }
}
