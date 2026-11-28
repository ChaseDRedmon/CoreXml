// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Xml;
using CoreWCF.Channels;

namespace System.Text.Xml.CoreWCF
{
    // A SOAP header carrying an XML element. Subclasses the public MessageHeader base
    // so it can be added to a CoreWCF Message through the public API.
    //
    // Note: the base MessageHeader hardcodes mustUnderstand/actor/relay to their
    // defaults, so this header only supports the default flag settings. Contracts with
    // non-default settings are rejected by StxXmlSerializerOperationBehavior.
    internal sealed class XmlElementHeader : MessageHeader
    {
        private readonly XmlElement _element;

        public XmlElementHeader(XmlElement element, bool mustUnderstand, string actor, bool relay)
        {
            _element = element;
        }

        public override string Name => _element.LocalName;

        public override string Namespace => _element.NamespaceURI;

        protected override void OnWriteHeaderContents(XmlDictionaryWriter writer, MessageVersion messageVersion)
        {
            foreach (XmlNode node in _element.ChildNodes)
            {
                if (node is XmlElement child)
                {
                    writer.WriteRaw(child.OuterXml);
                }
                else if (node is XmlNode textNode)
                {
                    writer.WriteString(textNode.Value);
                }
            }
        }
    }
}
