// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Xml;
using CoreWCF.Channels;

namespace System.Text.Xml.CoreWCF
{
    // A SOAP header carrying an XML element. Subclasses the public MessageHeader base
    // so it can be added to a CoreWCF Message through the public API.
    internal sealed class XmlElementHeader : MessageHeader
    {
        private const string XmlnsNamespace = "http://www.w3.org/2000/xmlns/";
        private readonly XmlElement _element;

        public XmlElementHeader(XmlElement element, bool mustUnderstand, string actor, bool relay)
        {
            _element = element;
            MustUnderstand = mustUnderstand;
            Actor = actor ?? string.Empty;
            Relay = relay;
        }

        public override bool MustUnderstand { get; }

        public override string Actor { get; }

        public override bool Relay { get; }

        public override string Name => _element.LocalName;

        public override string Namespace => _element.NamespaceURI;

        protected override void OnWriteHeaderContents(XmlDictionaryWriter writer, MessageVersion messageVersion)
        {
            // Copy the header element's own attributes before its content so markers such
            // as xsi:nil (a null value) and namespaced attributes survive the re-emit.
            // Namespace declarations are synthesized automatically by the writer and must
            // not be copied verbatim via WriteAttributeString.
            foreach (XmlAttribute attribute in _element.Attributes)
            {
                if (string.Equals(attribute.NamespaceURI, XmlnsNamespace, StringComparison.Ordinal))
                {
                    continue;
                }
                writer.WriteAttributeString(attribute.LocalName, attribute.NamespaceURI, attribute.Value);
            }
            foreach (XmlNode node in _element.ChildNodes)
            {
                node.WriteTo(writer);
            }
        }
    }
}
