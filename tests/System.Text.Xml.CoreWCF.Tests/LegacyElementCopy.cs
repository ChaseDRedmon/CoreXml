// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.IO;
using System.Xml;

namespace System.Text.Xml.CoreWCF.Tests
{
    // Retain the historical namespace, whitespace and PI oracles only in
    // tests. SOAP dispatch has no element-copy fallback.
    internal static class LegacyElementCopy
    {
        private const string XmlnsNamespace = "http://www.w3.org/2000/xmlns/";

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
    }
}
