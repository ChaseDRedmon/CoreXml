// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Globalization;
using System.Xml;
using CoreWCF;
using CoreWCF.Channels;

namespace CoreXml.CoreWCF
{
    /// <summary>
    /// W3C WS-Addressing 1.0 Core constants and namespace URIs.
    /// </summary>
    public static class WsAddressing10
    {
        /// <summary>The W3C WS-Addressing 1.0 Core XML namespace (<c>http://www.w3.org/2005/08/addressing</c>).</summary>
        public const string Namespace = "http://www.w3.org/2005/08/addressing";

        /// <summary>The standard WS-Addressing 1.0 anonymous endpoint URI.</summary>
        public const string AnonymousUri = "http://www.w3.org/2005/08/addressing/anonymous";

        /// <summary>The standard WS-Addressing 1.0 none endpoint URI (suppresses replies or faults).</summary>
        public const string NoneUri = "http://www.w3.org/2005/08/addressing/none";

        /// <summary>The default WS-Addressing 1.0 <c>RelatesTo/@RelationshipType</c> URI for replies.</summary>
        public const string ReplyRelationshipUri = "http://www.w3.org/2005/08/addressing/reply";

        /// <summary>The standard WS-Addressing 1.0 default fault action URI.</summary>
        public const string FaultActionUri = "http://www.w3.org/2005/08/addressing/fault";

        /// <summary>The standard WS-Addressing 1.0 SOAP fault action URI.</summary>
        public const string SoapFaultActionUri = "http://www.w3.org/2005/08/addressing/soap/fault";

        /// <summary>The <c>Action</c> header local name.</summary>
        public const string ActionElementName = "Action";

        /// <summary>The <c>To</c> header local name.</summary>
        public const string ToElementName = "To";

        /// <summary>The <c>MessageID</c> header local name.</summary>
        public const string MessageIdElementName = "MessageID";

        /// <summary>The <c>RelatesTo</c> header local name.</summary>
        public const string RelatesToElementName = "RelatesTo";

        /// <summary>The <c>ReplyTo</c> header local name.</summary>
        public const string ReplyToElementName = "ReplyTo";

        /// <summary>The <c>FaultTo</c> header local name.</summary>
        public const string FaultToElementName = "FaultTo";

        /// <summary>The <c>From</c> header local name.</summary>
        public const string FromElementName = "From";

        /// <summary>The <c>EndpointReference</c> element local name.</summary>
        public const string EndpointReferenceElementName = "EndpointReference";

        /// <summary>The <c>Address</c> element local name.</summary>
        public const string AddressElementName = "Address";

        /// <summary>The <c>ReferenceParameters</c> element local name.</summary>
        public const string ReferenceParametersElementName = "ReferenceParameters";

        /// <summary>The <c>Metadata</c> element local name.</summary>
        public const string MetadataElementName = "Metadata";

        /// <summary>The <c>RelationshipType</c> attribute local name on <c>wsa:RelatesTo</c>.</summary>
        public const string RelationshipTypeAttributeName = "RelationshipType";

        /// <summary>The <c>IsReferenceParameter</c> attribute local name stamped on SOAP reference-parameter headers.</summary>
        public const string IsReferenceParameterAttributeName = "IsReferenceParameter";
    }

    /// <summary>
    /// Represents a WS-Addressing 1.0 <c>wsa:EndpointReference</c> (used by <c>ReplyTo</c>, <c>FaultTo</c>,
    /// <c>From</c>, and WS-Trust <c>wsp:AppliesTo</c>).
    /// </summary>
    public sealed class WsAddressingEndpointReference
    {
        private static readonly XmlElement[] s_emptyElements = [];

        /// <summary>Gets the well-known anonymous endpoint reference.</summary>
        public static WsAddressingEndpointReference Anonymous { get; } = new WsAddressingEndpointReference(WsAddressing10.AnonymousUri);

        /// <summary>Gets the well-known none endpoint reference.</summary>
        public static WsAddressingEndpointReference None { get; } = new WsAddressingEndpointReference(WsAddressing10.NoneUri);

        /// <summary>Gets the <c>wsa:Address</c> URI.</summary>
        public string Address { get; }

        /// <summary>Gets the optional <c>wsa:ReferenceParameters</c> XML elements.</summary>
        public IReadOnlyList<XmlElement> ReferenceParameters { get; }

        /// <summary>Gets the optional <c>wsa:Metadata</c> XML elements.</summary>
        public IReadOnlyList<XmlElement> Metadata { get; }

        /// <summary>Gets whether <see cref="Address"/> equals <see cref="WsAddressing10.AnonymousUri"/>.</summary>
        public bool IsAnonymous => string.Equals(Address, WsAddressing10.AnonymousUri, StringComparison.Ordinal);

        /// <summary>Gets whether <see cref="Address"/> equals <see cref="WsAddressing10.NoneUri"/>.</summary>
        public bool IsNone => string.Equals(Address, WsAddressing10.NoneUri, StringComparison.Ordinal);

        /// <summary>Initializes a new <see cref="WsAddressingEndpointReference"/>.</summary>
        public WsAddressingEndpointReference(
            string address,
            IEnumerable<XmlElement>? referenceParameters = null,
            IEnumerable<XmlElement>? metadata = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(address);
            Address = address.Trim();
            ReferenceParameters = CloneElements(referenceParameters);
            Metadata = CloneElements(metadata);
        }

        /// <summary>Creates a standalone <see cref="XmlElement"/> suitable for <see cref="ReferenceParameters"/>.</summary>
        public static XmlElement CreateReferenceParameter(string localName, string? namespaceUri, string? innerText)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(localName);
            var doc = new XmlDocument { XmlResolver = null };
            XmlElement element = doc.CreateElement(localName, namespaceUri ?? string.Empty);
            if (innerText != null)
            {
                element.InnerText = innerText;
            }
            return element;
        }

        /// <summary>Writes this endpoint reference element (including <c>Address</c>, <c>ReferenceParameters</c>, and <c>Metadata</c>) to <paramref name="writer"/>.</summary>
        public void WriteTo(XmlDictionaryWriter writer, string localName = WsAddressing10.EndpointReferenceElementName, string? namespaceUri = WsAddressing10.Namespace)
        {
            ArgumentNullException.ThrowIfNull(writer);
            ArgumentException.ThrowIfNullOrWhiteSpace(localName);
            writer.WriteStartElement("wsa", localName, namespaceUri ?? WsAddressing10.Namespace);
            WriteContentsTo(writer);
            writer.WriteEndElement();
        }

        /// <summary>Writes this endpoint reference element (including <c>Address</c>, <c>ReferenceParameters</c>, and <c>Metadata</c>) directly to <paramref name="writer"/> without intermediate buffering.</summary>
        public void WriteTo(Utf8XmlWriter writer, string localName = WsAddressing10.EndpointReferenceElementName, string? namespaceUri = WsAddressing10.Namespace)
        {
            ArgumentNullException.ThrowIfNull(writer);
            ArgumentException.ThrowIfNullOrWhiteSpace(localName);
            string effectiveNs = namespaceUri ?? WsAddressing10.Namespace;
            bool isWsaNamespace = string.Equals(effectiveNs, WsAddressing10.Namespace, StringComparison.Ordinal);
            bool hasDefaultNamespace = false;
            if (isWsaNamespace)
            {
                writer.StartElement("wsa:" + localName);
                writer.Attribute("xmlns:wsa", WsAddressing10.Namespace);
            }
            else if (effectiveNs.Length > 0)
            {
                writer.StartElement(localName);
                writer.Attribute("xmlns", effectiveNs);
                writer.Attribute("xmlns:wsa", WsAddressing10.Namespace);
                hasDefaultNamespace = true;
            }
            else
            {
                writer.StartElement(localName);
                writer.Attribute("xmlns:wsa", WsAddressing10.Namespace);
            }

            WriteContentsToCore(writer, wsaDeclared: true, hasDefaultNamespace);
            writer.EndElement();
        }

        /// <summary>Writes the inner children of this endpoint reference (<c>wsa:Address</c>, optional <c>wsa:ReferenceParameters</c>, optional <c>wsa:Metadata</c>).</summary>
        public void WriteContentsTo(XmlDictionaryWriter writer)
        {
            ArgumentNullException.ThrowIfNull(writer);
            writer.WriteElementString("wsa", WsAddressing10.AddressElementName, WsAddressing10.Namespace, Address);

            if (ReferenceParameters.Count > 0)
            {
                writer.WriteStartElement("wsa", WsAddressing10.ReferenceParametersElementName, WsAddressing10.Namespace);
                for (int i = 0; i < ReferenceParameters.Count; i++)
                {
                    ReferenceParameters[i].WriteTo(writer);
                }
                writer.WriteEndElement();
            }

            if (Metadata.Count > 0)
            {
                writer.WriteStartElement("wsa", WsAddressing10.MetadataElementName, WsAddressing10.Namespace);
                for (int i = 0; i < Metadata.Count; i++)
                {
                    Metadata[i].WriteTo(writer);
                }
                writer.WriteEndElement();
            }
        }

        /// <summary>Writes the inner children of this endpoint reference (<c>wsa:Address</c>, optional <c>wsa:ReferenceParameters</c>, optional <c>wsa:Metadata</c>) directly to <paramref name="writer"/>.</summary>
        public void WriteContentsTo(Utf8XmlWriter writer)
        {
            ArgumentNullException.ThrowIfNull(writer);
            WriteContentsToCore(writer, wsaDeclared: false, hasDefaultNamespace: false);
        }

        private void WriteContentsToCore(Utf8XmlWriter writer, bool wsaDeclared, bool hasDefaultNamespace)
        {
            writer.StartElement("wsa:" + WsAddressing10.AddressElementName);
            if (!wsaDeclared)
            {
                writer.Attribute("xmlns:wsa", WsAddressing10.Namespace);
            }
            writer.Text(Address);
            writer.EndElement();

            if (ReferenceParameters.Count > 0)
            {
                writer.StartElement("wsa:" + WsAddressing10.ReferenceParametersElementName);
                if (!wsaDeclared)
                {
                    writer.Attribute("xmlns:wsa", WsAddressing10.Namespace);
                }
                for (int i = 0; i < ReferenceParameters.Count; i++)
                {
                    WriteDomElementTo(writer, ReferenceParameters[i], hasDefaultNamespace);
                }
                writer.EndElement();
            }

            if (Metadata.Count > 0)
            {
                writer.StartElement("wsa:" + WsAddressing10.MetadataElementName);
                if (!wsaDeclared)
                {
                    writer.Attribute("xmlns:wsa", WsAddressing10.Namespace);
                }
                for (int i = 0; i < Metadata.Count; i++)
                {
                    WriteDomElementTo(writer, Metadata[i], hasDefaultNamespace);
                }
                writer.EndElement();
            }
        }

        private static void WriteDomElementTo(Utf8XmlWriter writer, XmlElement element, bool parentHasDefaultNamespace)
        {
            writer.StartElement(element.Name);

            HashSet<string>? emittedDecls = null;
            HashSet<string>? usedPrefixes = null;
            Dictionary<string, string>? uriToPrefix = null;
            bool childHasDefaultNamespace = parentHasDefaultNamespace;

            if (!string.IsNullOrEmpty(element.Prefix))
            {
                (usedPrefixes ??= [with(StringComparer.Ordinal)]).Add(element.Prefix);
            }

            if (element.HasAttributes)
            {
                XmlAttributeCollection attrs = element.Attributes;
                for (int i = 0; i < attrs.Count; i++)
                {
                    XmlAttribute attr = attrs[i];
                    if (string.Equals(attr.Name, "xmlns", StringComparison.Ordinal))
                    {
                        (emittedDecls ??= [with(StringComparer.Ordinal)]).Add("xmlns");
                        childHasDefaultNamespace = !string.IsNullOrEmpty(attr.Value);
                        writer.Attribute(attr.Name, attr.Value);
                    }
                    else if (string.Equals(attr.Prefix, "xmlns", StringComparison.Ordinal))
                    {
                        (emittedDecls ??= [with(StringComparer.Ordinal)]).Add(attr.Name);
                        (usedPrefixes ??= [with(StringComparer.Ordinal)]).Add(attr.LocalName);
                        if (!string.IsNullOrEmpty(attr.Value))
                        {
                            (uriToPrefix ??= [with(StringComparer.Ordinal)]).TryAdd(attr.Value, attr.LocalName);
                        }
                        writer.Attribute(attr.Name, attr.Value);
                    }
                    else if (!string.IsNullOrEmpty(attr.Prefix))
                    {
                        (usedPrefixes ??= [with(StringComparer.Ordinal)]).Add(attr.Prefix);
                    }
                }
            }

            string ownDeclName = string.IsNullOrEmpty(element.Prefix) ? "xmlns" : "xmlns:" + element.Prefix;
            if (emittedDecls == null || !emittedDecls.Contains(ownDeclName))
            {
                if (!string.IsNullOrEmpty(element.NamespaceURI))
                {
                    writer.Attribute(ownDeclName, element.NamespaceURI);
                    (emittedDecls ??= [with(StringComparer.Ordinal)]).Add(ownDeclName);
                    if (string.IsNullOrEmpty(element.Prefix))
                    {
                        childHasDefaultNamespace = true;
                    }
                    else
                    {
                        (uriToPrefix ??= [with(StringComparer.Ordinal)]).TryAdd(element.NamespaceURI, element.Prefix);
                    }
                }
                else if (string.IsNullOrEmpty(element.Prefix) && parentHasDefaultNamespace)
                {
                    writer.Attribute("xmlns", string.Empty);
                    (emittedDecls ??= [with(StringComparer.Ordinal)]).Add("xmlns");
                    childHasDefaultNamespace = false;
                }
            }

            if (element.HasAttributes)
            {
                int syntheticCounter = 1;
                XmlAttributeCollection attrs = element.Attributes;
                for (int i = 0; i < attrs.Count; i++)
                {
                    XmlAttribute attr = attrs[i];
                    if (string.Equals(attr.Name, "xmlns", StringComparison.Ordinal) ||
                        string.Equals(attr.Prefix, "xmlns", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (string.IsNullOrEmpty(attr.Prefix))
                    {
                        if (!string.IsNullOrEmpty(attr.NamespaceURI))
                        {
                            if (uriToPrefix == null || !uriToPrefix.TryGetValue(attr.NamespaceURI, out string? prefix))
                            {
                                usedPrefixes ??= [with(StringComparer.Ordinal)];
                                do
                                {
                                    prefix = "p" + syntheticCounter.ToString(CultureInfo.InvariantCulture);
                                    syntheticCounter++;
                                }
                                while (!usedPrefixes.Add(prefix));

                                string declName = "xmlns:" + prefix;
                                writer.Attribute(declName, attr.NamespaceURI);
                                (emittedDecls ??= [with(StringComparer.Ordinal)]).Add(declName);
                                (uriToPrefix ??= [with(StringComparer.Ordinal)])[attr.NamespaceURI] = prefix;
                            }

                            writer.Attribute(prefix + ":" + attr.LocalName, attr.Value);
                        }
                        else
                        {
                            writer.Attribute(attr.Name, attr.Value);
                        }
                    }
                    else
                    {
                        if (!string.Equals(attr.Prefix, "xml", StringComparison.Ordinal) &&
                            !string.IsNullOrEmpty(attr.NamespaceURI))
                        {
                            string attrDeclName = "xmlns:" + attr.Prefix;
                            if (emittedDecls == null || !emittedDecls.Contains(attrDeclName))
                            {
                                writer.Attribute(attrDeclName, attr.NamespaceURI);
                                (emittedDecls ??= [with(StringComparer.Ordinal)]).Add(attrDeclName);
                                (uriToPrefix ??= [with(StringComparer.Ordinal)]).TryAdd(attr.NamespaceURI, attr.Prefix);
                            }
                        }

                        writer.Attribute(attr.Name, attr.Value);
                    }
                }
            }

            for (XmlNode? child = element.FirstChild; child != null; child = child.NextSibling)
            {
                switch (child.NodeType)
                {
                    case XmlNodeType.Element:
                        WriteDomElementTo(writer, (XmlElement)child, childHasDefaultNamespace);
                        break;
                    case XmlNodeType.Text:
                    case XmlNodeType.Whitespace:
                    case XmlNodeType.SignificantWhitespace:
                        writer.Text(child.Value ?? string.Empty);
                        break;
                    case XmlNodeType.CDATA:
                        writer.CData(child.Value ?? string.Empty);
                        break;
                    case XmlNodeType.Comment:
                        writer.Comment(child.Value ?? string.Empty);
                        break;
                    case XmlNodeType.ProcessingInstruction:
                        writer.ProcessingInstruction(child.Name, child.Value ?? string.Empty);
                        break;
                }
            }

            writer.EndElement();
        }

        /// <summary>Reads a WS-Addressing 1.0 endpoint reference element from <paramref name="reader"/>.</summary>
        public static WsAddressingEndpointReference ReadFrom(XmlDictionaryReader reader)
        {
            ArgumentNullException.ThrowIfNull(reader);
            reader.MoveToContent();
            if (reader.NodeType != XmlNodeType.Element)
            {
                throw new FormatException("Expected a WS-Addressing 1.0 endpoint reference element.");
            }

            bool isEmpty = reader.IsEmptyElement;
            reader.ReadStartElement();
            if (isEmpty)
            {
                throw new FormatException("WS-Addressing 1.0 endpoint reference is missing required wsa:Address.");
            }

            string? address = null;
            bool seenAddress = false;
            List<XmlElement>? refParams = null;
            List<XmlElement>? metadata = null;
            var ownerDoc = new XmlDocument { XmlResolver = null };

            while (reader.NodeType != XmlNodeType.EndElement && !reader.EOF)
            {
                if (reader.NodeType != XmlNodeType.Element)
                {
                    reader.Read();
                    continue;
                }

                if (string.Equals(reader.NamespaceURI, WsAddressing10.Namespace, StringComparison.Ordinal))
                {
                    if (string.Equals(reader.LocalName, WsAddressing10.AddressElementName, StringComparison.Ordinal))
                    {
                        if (seenAddress)
                        {
                            throw new FormatException("WS-Addressing 1.0 endpoint reference contains duplicate wsa:Address (InvalidAddressingHeader / InvalidCardinality).");
                        }
                        seenAddress = true;
                        address = reader.ReadElementContentAsString().Trim();
                        continue;
                    }
                    if (string.Equals(reader.LocalName, WsAddressing10.ReferenceParametersElementName, StringComparison.Ordinal))
                    {
                        if (refParams != null)
                        {
                            throw new FormatException("WS-Addressing 1.0 endpoint reference contains duplicate wsa:ReferenceParameters (InvalidAddressingHeader / InvalidCardinality).");
                        }
                        refParams = [];
                        ReadChildElements(reader, ownerDoc, refParams);
                        continue;
                    }
                    if (string.Equals(reader.LocalName, WsAddressing10.MetadataElementName, StringComparison.Ordinal))
                    {
                        if (metadata != null)
                        {
                            throw new FormatException("WS-Addressing 1.0 endpoint reference contains duplicate wsa:Metadata (InvalidAddressingHeader / InvalidCardinality).");
                        }
                        metadata = [];
                        ReadChildElements(reader, ownerDoc, metadata);
                        continue;
                    }
                }

                reader.Skip();
            }

            if (reader.NodeType == XmlNodeType.EndElement)
            {
                reader.ReadEndElement();
            }

            if (string.IsNullOrWhiteSpace(address))
            {
                throw new FormatException("WS-Addressing 1.0 endpoint reference is missing required wsa:Address.");
            }

            return new WsAddressingEndpointReference(address, refParams, metadata);
        }

        private static void ReadChildElements(XmlDictionaryReader reader, XmlDocument ownerDoc, List<XmlElement> target)
        {
            bool isEmpty = reader.IsEmptyElement;
            reader.ReadStartElement();
            if (isEmpty)
            {
                return;
            }

            while (reader.NodeType != XmlNodeType.EndElement && !reader.EOF)
            {
                if (reader.NodeType == XmlNodeType.Element)
                {
                    XmlNode? node = ownerDoc.ReadNode(reader);
                    if (node is XmlElement elem)
                    {
                        target.Add(elem);
                    }
                }
                else
                {
                    reader.Read();
                }
            }

            if (reader.NodeType == XmlNodeType.EndElement)
            {
                reader.ReadEndElement();
            }
        }

        private static IReadOnlyList<XmlElement> CloneElements(IEnumerable<XmlElement>? elements)
        {
            if (elements == null)
            {
                return s_emptyElements;
            }

            var list = new List<XmlElement>();
            var doc = new XmlDocument { XmlResolver = null };
            foreach (XmlElement element in elements)
            {
                if (element == null)
                {
                    throw new ArgumentException("Element collection cannot contain null entries.", nameof(elements));
                }
                list.Add((XmlElement)doc.ImportNode(element, deep: true));
            }
            return list.Count == 0 ? s_emptyElements : list.AsReadOnly();
        }
    }

    /// <summary>
    /// Represents a WS-Addressing 1.0 <c>wsa:RelatesTo</c> correlation header.
    /// </summary>
    public sealed class WsAddressingRelatesTo
    {
        /// <summary>Gets the related message URI.</summary>
        public string Uri { get; }

        /// <summary>Gets the relationship type URI (defaults to <see cref="WsAddressing10.ReplyRelationshipUri"/>).</summary>
        public string RelationshipType { get; }

        /// <summary>Initializes a new <see cref="WsAddressingRelatesTo"/> value.</summary>
        public WsAddressingRelatesTo(string uri, string? relationshipType = WsAddressing10.ReplyRelationshipUri)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(uri);
            Uri = uri.Trim();
            RelationshipType = string.IsNullOrWhiteSpace(relationshipType)
                ? WsAddressing10.ReplyRelationshipUri
                : relationshipType.Trim();
        }
    }

    /// <summary>
    /// Mutable model of WS-Addressing 1.0 Message Addressing Properties (MAPs) and reference parameters
    /// supporting synchronous replies, faults, and asynchronous / deferred callbacks.
    /// </summary>
    public sealed class WsAddressingHeaders
    {
        /// <summary>Gets or sets the <c>wsa:Action</c> URI.</summary>
        public string? Action { get; set; }

        /// <summary>Gets or sets the <c>wsa:To</c> URI.</summary>
        public string? To { get; set; }

        /// <summary>Gets or sets the <c>wsa:MessageID</c> URI.</summary>
        public string? MessageId { get; set; }

        /// <summary>Gets the list of <c>wsa:RelatesTo</c> correlation headers.</summary>
        public IList<WsAddressingRelatesTo> RelatesTo { get; } = [];

        /// <summary>Gets or sets the <c>wsa:ReplyTo</c> endpoint reference.</summary>
        public WsAddressingEndpointReference? ReplyTo { get; set; }

        /// <summary>Gets or sets the <c>wsa:FaultTo</c> endpoint reference.</summary>
        public WsAddressingEndpointReference? FaultTo { get; set; }

        /// <summary>Gets or sets the <c>wsa:From</c> endpoint reference.</summary>
        public WsAddressingEndpointReference? From { get; set; }

        /// <summary>
        /// Gets the SOAP reference parameter headers carrying <c>wsa:IsReferenceParameter="true"</c>
        /// (populated from inbound messages or propagated to outbound replies/callbacks).
        /// </summary>
        public IList<XmlElement> ReferenceParameters { get; } = [];

        /// <summary>Validates required WS-Addressing 1.0 message addressing properties.</summary>
        public void Validate(bool requireAction = true, bool requireMessageId = false, bool requireTo = false)
        {
            if (requireAction && string.IsNullOrWhiteSpace(Action))
            {
                throw new InvalidOperationException("WS-Addressing 1.0 header 'wsa:Action' is required.");
            }
            if (requireMessageId && string.IsNullOrWhiteSpace(MessageId))
            {
                throw new InvalidOperationException("WS-Addressing 1.0 header 'wsa:MessageID' is required.");
            }
            if (requireTo && string.IsNullOrWhiteSpace(To))
            {
                throw new InvalidOperationException("WS-Addressing 1.0 header 'wsa:To' is required.");
            }
            if (!string.IsNullOrWhiteSpace(Action) && !Uri.IsWellFormedUriString(Action, UriKind.Absolute))
            {
                throw new FormatException("WS-Addressing 1.0 'wsa:Action' must be an absolute URI.");
            }
            if (!string.IsNullOrWhiteSpace(To) && !Uri.IsWellFormedUriString(To, UriKind.Absolute))
            {
                throw new FormatException("WS-Addressing 1.0 'wsa:To' must be an absolute URI.");
            }
            if (!string.IsNullOrWhiteSpace(MessageId) && !Uri.IsWellFormedUriString(MessageId, UriKind.Absolute))
            {
                throw new FormatException("WS-Addressing 1.0 'wsa:MessageID' must be an absolute URI.");
            }
        }

        /// <summary>
        /// Creates WS-Addressing 1.0 reply headers from this inbound request according to W3C WS-Addressing 1.0 Core §3.4,
        /// propagating <c>MessageID</c> into <c>RelatesTo</c> and <c>ReplyTo/ReferenceParameters</c> into reference parameter headers.
        /// </summary>
        public WsAddressingHeaders CreateReplyHeaders(string replyAction, string? replyMessageId = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(replyAction);
            WsAddressingEndpointReference target = ReplyTo ?? WsAddressingEndpointReference.Anonymous;
            return CreateResponseHeadersCore(target, replyAction, replyMessageId);
        }

        /// <summary>
        /// Creates WS-Addressing 1.0 fault headers from this inbound request, routing to <c>FaultTo</c> when present,
        /// otherwise <c>ReplyTo</c>, otherwise <see cref="WsAddressingEndpointReference.Anonymous"/>.
        /// </summary>
        public WsAddressingHeaders CreateFaultHeaders(string? faultAction = null, string? faultMessageId = null)
        {
            string effectiveAction = string.IsNullOrWhiteSpace(faultAction)
                ? WsAddressing10.FaultActionUri
                : faultAction;
            WsAddressingEndpointReference target = FaultTo ?? ReplyTo ?? WsAddressingEndpointReference.Anonymous;
            return CreateResponseHeadersCore(target, effectiveAction, faultMessageId);
        }

        /// <summary>
        /// Creates WS-Addressing 1.0 headers for an asynchronous / deferred callback directed at a non-anonymous <c>ReplyTo</c> EPR,
        /// propagating <c>MessageID</c> into <c>RelatesTo</c> and copying all <c>ReplyTo/ReferenceParameters</c>.
        /// </summary>
        public WsAddressingHeaders CreateDeferredCallbackHeaders(string callbackAction, string? callbackMessageId = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(callbackAction);
            if (ReplyTo == null || ReplyTo.IsAnonymous || ReplyTo.IsNone)
            {
                throw new InvalidOperationException("A deferred WS-Addressing 1.0 callback requires a non-anonymous, non-none ReplyTo endpoint reference.");
            }
            return CreateResponseHeadersCore(ReplyTo, callbackAction, callbackMessageId);
        }

        private WsAddressingHeaders CreateResponseHeadersCore(
            WsAddressingEndpointReference target,
            string action,
            string? messageId)
        {
            var result = new WsAddressingHeaders
            {
                Action = action.Trim(),
                To = target.Address,
                MessageId = string.IsNullOrWhiteSpace(messageId)
                    ? $"urn:uuid:{Guid.NewGuid():D}"
                    : messageId.Trim(),
            };

            if (!string.IsNullOrWhiteSpace(MessageId))
            {
                result.RelatesTo.Add(new WsAddressingRelatesTo(MessageId, WsAddressing10.ReplyRelationshipUri));
            }

            var doc = new XmlDocument { XmlResolver = null };
            for (int i = 0; i < target.ReferenceParameters.Count; i++)
            {
                result.ReferenceParameters.Add((XmlElement)doc.ImportNode(target.ReferenceParameters[i], deep: true));
            }

            return result;
        }
    }

    /// <summary>
    /// Extensions for reading and applying WS-Addressing 1.0 headers on CoreWCF <see cref="MessageHeaders"/>.
    /// </summary>
    public static class WsAddressingCoreWcfExtensions
    {
        /// <summary>
        /// Reads WS-Addressing 1.0 headers (including <c>ReplyTo</c>, <c>FaultTo</c>, <c>From</c>, <c>RelatesTo</c>,
        /// and headers marked with <c>wsa:IsReferenceParameter="true"</c>) from CoreWCF <paramref name="headers"/>.
        /// </summary>
        public static WsAddressingHeaders ReadWsAddressingHeaders(this MessageHeaders headers)
        {
            ArgumentNullException.ThrowIfNull(headers);

            var result = new WsAddressingHeaders();
            var ownerDoc = new XmlDocument { XmlResolver = null };
            bool seenAction = false;
            bool seenTo = false;
            bool seenMessageId = false;
            bool seenReplyTo = false;
            bool seenFaultTo = false;
            bool seenFrom = false;

            for (int i = 0; i < headers.Count; i++)
            {
                MessageHeaderInfo info = headers[i];
                if (string.Equals(info.Namespace, WsAddressing10.Namespace, StringComparison.Ordinal))
                {
                    using XmlDictionaryReader reader = headers.GetReaderAtHeader(i);
                    reader.MoveToContent();
                    switch (info.Name)
                    {
                        case WsAddressing10.ActionElementName:
                            if (seenAction)
                            {
                                throw CreateDuplicateAddressingHeaderException(info.Name);
                            }
                            seenAction = true;
                            result.Action = reader.ReadElementContentAsString().Trim();
                            break;
                        case WsAddressing10.ToElementName:
                            if (seenTo)
                            {
                                throw CreateDuplicateAddressingHeaderException(info.Name);
                            }
                            seenTo = true;
                            result.To = reader.ReadElementContentAsString().Trim();
                            break;
                        case WsAddressing10.MessageIdElementName:
                            if (seenMessageId)
                            {
                                throw CreateDuplicateAddressingHeaderException(info.Name);
                            }
                            seenMessageId = true;
                            result.MessageId = reader.ReadElementContentAsString().Trim();
                            break;
                        case WsAddressing10.RelatesToElementName:
                            string? relType = reader.GetAttribute(WsAddressing10.RelationshipTypeAttributeName);
                            string relUri = reader.ReadElementContentAsString().Trim();
                            if (!string.IsNullOrEmpty(relUri))
                            {
                                result.RelatesTo.Add(new WsAddressingRelatesTo(relUri, relType));
                            }
                            break;
                        case WsAddressing10.ReplyToElementName:
                            if (seenReplyTo)
                            {
                                throw CreateDuplicateAddressingHeaderException(info.Name);
                            }
                            seenReplyTo = true;
                            result.ReplyTo = WsAddressingEndpointReference.ReadFrom(reader);
                            break;
                        case WsAddressing10.FaultToElementName:
                            if (seenFaultTo)
                            {
                                throw CreateDuplicateAddressingHeaderException(info.Name);
                            }
                            seenFaultTo = true;
                            result.FaultTo = WsAddressingEndpointReference.ReadFrom(reader);
                            break;
                        case WsAddressing10.FromElementName:
                            if (seenFrom)
                            {
                                throw CreateDuplicateAddressingHeaderException(info.Name);
                            }
                            seenFrom = true;
                            result.From = WsAddressingEndpointReference.ReadFrom(reader);
                            break;
                    }
                    continue;
                }

                using (XmlDictionaryReader reader = headers.GetReaderAtHeader(i))
                {
                    reader.MoveToContent();
                    string? isRefParam = reader.GetAttribute(WsAddressing10.IsReferenceParameterAttributeName, WsAddressing10.Namespace);
                    if (string.Equals(isRefParam, "true", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(isRefParam, "1", StringComparison.Ordinal))
                    {
                        XmlNode? node = ownerDoc.ReadNode(reader);
                        if (node is XmlElement elem)
                        {
                            result.ReferenceParameters.Add(elem);
                        }
                    }
                }
            }

            // Fall back to CoreWCF's dedicated addressing properties when not surfaced in the indexed list.
            if (string.IsNullOrEmpty(result.Action) && !string.IsNullOrEmpty(headers.Action))
            {
                result.Action = headers.Action;
            }
            if (string.IsNullOrEmpty(result.To) && headers.To != null)
            {
                result.To = headers.To.AbsoluteUri;
            }
            if (string.IsNullOrEmpty(result.MessageId) && headers.MessageId != null)
            {
                result.MessageId = headers.MessageId.ToString();
            }
            if (result.RelatesTo.Count == 0 && headers.RelatesTo != null)
            {
                result.RelatesTo.Add(new WsAddressingRelatesTo(headers.RelatesTo.ToString(), WsAddressing10.ReplyRelationshipUri));
            }
            if (result.ReplyTo == null && headers.ReplyTo != null)
            {
                result.ReplyTo = FromEndpointAddress(headers.ReplyTo);
            }
            if (result.FaultTo == null && headers.FaultTo != null)
            {
                result.FaultTo = FromEndpointAddress(headers.FaultTo);
            }
            if (result.From == null && headers.From != null)
            {
                result.From = FromEndpointAddress(headers.From);
            }

            return result;
        }

        /// <summary>
        /// Applies WS-Addressing 1.0 headers (including <c>ReplyTo</c>, <c>FaultTo</c>, <c>From</c>, <c>RelatesTo</c>,
        /// and <c>wsa:IsReferenceParameter="true"</c> headers) onto CoreWCF <paramref name="headers"/>.
        /// </summary>
        public static void ApplyWsAddressingHeaders(this MessageHeaders headers, WsAddressingHeaders addressing)
        {
            ArgumentNullException.ThrowIfNull(headers);
            ArgumentNullException.ThrowIfNull(addressing);

            // Pre-validate and materialize all values and headers before mutating caller's MessageHeaders.
            string? action = !string.IsNullOrWhiteSpace(addressing.Action) ? addressing.Action : null;
            Uri? toUri = !string.IsNullOrWhiteSpace(addressing.To) ? new Uri(addressing.To, UriKind.Absolute) : null;
            UniqueId? messageId = !string.IsNullOrWhiteSpace(addressing.MessageId) ? new UniqueId(addressing.MessageId) : null;

            UniqueId? primaryRelatesTo = null;
            List<MessageHeader>? stagedHeaders = null;
            for (int i = 0; i < addressing.RelatesTo.Count; i++)
            {
                WsAddressingRelatesTo rel = addressing.RelatesTo[i];
                if (primaryRelatesTo is null &&
                    string.Equals(rel.RelationshipType, WsAddressing10.ReplyRelationshipUri, StringComparison.Ordinal))
                {
                    primaryRelatesTo = new UniqueId(rel.Uri);
                }
                else
                {
                    stagedHeaders ??= [];
                    stagedHeaders.Add(new WsAddressingRelatesToMessageHeader(rel));
                }
            }

            WsAddressingEprMessageHeader? replyToHeader = addressing.ReplyTo != null
                ? new WsAddressingEprMessageHeader(WsAddressing10.ReplyToElementName, addressing.ReplyTo)
                : null;
            WsAddressingEprMessageHeader? faultToHeader = addressing.FaultTo != null
                ? new WsAddressingEprMessageHeader(WsAddressing10.FaultToElementName, addressing.FaultTo)
                : null;
            WsAddressingEprMessageHeader? fromHeader = addressing.From != null
                ? new WsAddressingEprMessageHeader(WsAddressing10.FromElementName, addressing.From)
                : null;

            for (int i = 0; i < addressing.ReferenceParameters.Count; i++)
            {
                XmlElement param = addressing.ReferenceParameters[i];
                if (param != null)
                {
                    stagedHeaders ??= [];
                    stagedHeaders.Add(new WsAddressingReferenceParameterHeader(param));
                }
            }

            // All inputs validated cleanly; commit mutations now.
            if (action is not null)
                headers.Action = action;
            if (toUri is not null)
                headers.To = toUri;
            if (messageId is not null)
                headers.MessageId = messageId;
            if (primaryRelatesTo is not null)
                headers.RelatesTo = primaryRelatesTo;

            if (replyToHeader is not null)
            {
                RemoveWsaHeader(headers, WsAddressing10.ReplyToElementName);
                headers.Add(replyToHeader);
            }
            if (faultToHeader is not null)
            {
                RemoveWsaHeader(headers, WsAddressing10.FaultToElementName);
                headers.Add(faultToHeader);
            }
            if (fromHeader is not null)
            {
                RemoveWsaHeader(headers, WsAddressing10.FromElementName);
                headers.Add(fromHeader);
            }

            if (stagedHeaders is not null)
            {
                for (int i = 0; i < stagedHeaders.Count; i++)
                    headers.Add(stagedHeaders[i]);
            }
        }

        private static MessageHeaderException CreateDuplicateAddressingHeaderException(string headerLocalName) =>
            new(
                $"Duplicate WS-Addressing 1.0 header 'wsa:{headerLocalName}' (InvalidAddressingHeader / InvalidCardinality).",
                headerLocalName,
                WsAddressing10.Namespace,
                isDuplicate: true);

        private static void RemoveWsaHeader(MessageHeaders headers, string localName)
        {
            headers.RemoveAll(localName, WsAddressing10.Namespace);
        }

        private static WsAddressingEndpointReference FromEndpointAddress(EndpointAddress address)
        {
            if (address.Uri == null)
            {
                return WsAddressingEndpointReference.Anonymous;
            }
            return new WsAddressingEndpointReference(address.Uri.AbsoluteUri);
        }

        private sealed class WsAddressingEprMessageHeader : MessageHeader
        {
            private readonly WsAddressingEndpointReference _epr;

            public WsAddressingEprMessageHeader(string name, WsAddressingEndpointReference epr)
            {
                Name = name;
                _epr = epr;
            }

            public override string Name { get; }
            public override string Namespace => WsAddressing10.Namespace;

            protected override void OnWriteHeaderContents(XmlDictionaryWriter writer, MessageVersion messageVersion)
            {
                _epr.WriteContentsTo(writer);
            }
        }

        private sealed class WsAddressingRelatesToMessageHeader : MessageHeader
        {
            private readonly WsAddressingRelatesTo _relatesTo;

            public WsAddressingRelatesToMessageHeader(WsAddressingRelatesTo relatesTo)
            {
                _relatesTo = relatesTo;
            }

            public override string Name => WsAddressing10.RelatesToElementName;
            public override string Namespace => WsAddressing10.Namespace;

            protected override void OnWriteStartHeader(XmlDictionaryWriter writer, MessageVersion messageVersion)
            {
                writer.WriteStartElement("wsa", Name, Namespace);
                if (!string.Equals(_relatesTo.RelationshipType, WsAddressing10.ReplyRelationshipUri, StringComparison.Ordinal))
                {
                    writer.WriteAttributeString(WsAddressing10.RelationshipTypeAttributeName, _relatesTo.RelationshipType);
                }
                WriteHeaderAttributes(writer, messageVersion);
            }

            protected override void OnWriteHeaderContents(XmlDictionaryWriter writer, MessageVersion messageVersion)
            {
                writer.WriteString(_relatesTo.Uri);
            }
        }

        private sealed class WsAddressingReferenceParameterHeader : MessageHeader
        {
            private readonly XmlElement _element;

            public WsAddressingReferenceParameterHeader(XmlElement element)
            {
                _element = element;
            }

            public override string Name => _element.LocalName;
            public override string Namespace => _element.NamespaceURI ?? string.Empty;

            protected override void OnWriteStartHeader(XmlDictionaryWriter writer, MessageVersion messageVersion)
            {
                writer.WriteStartElement(_element.Prefix, _element.LocalName, _element.NamespaceURI);
                writer.WriteAttributeString("wsa", WsAddressing10.IsReferenceParameterAttributeName, WsAddressing10.Namespace, "true");
                foreach (XmlAttribute attr in _element.Attributes)
                {
                    if (string.Equals(attr.NamespaceURI, WsAddressing10.Namespace, StringComparison.Ordinal) &&
                        string.Equals(attr.LocalName, WsAddressing10.IsReferenceParameterAttributeName, StringComparison.Ordinal))
                    {
                        continue;
                    }
                    if (string.Equals(attr.Name, "xmlns", StringComparison.Ordinal) ||
                        string.Equals(attr.Prefix, "xmlns", StringComparison.Ordinal))
                    {
                        continue;
                    }
                    writer.WriteAttributeString(attr.Prefix, attr.LocalName, attr.NamespaceURI, attr.Value);
                }
                WriteHeaderAttributes(writer, messageVersion);
            }

            protected override void OnWriteHeaderContents(XmlDictionaryWriter writer, MessageVersion messageVersion)
            {
                foreach (XmlNode child in _element.ChildNodes)
                {
                    child.WriteTo(writer);
                }
            }
        }
    }
}
