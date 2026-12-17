// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.IO;
using System.Text;
using System.Text.Xml.Serialization;
using System.Xml;
using Xunit;

namespace System.Text.Xml.CoreWCF.Tests
{
    [XmlRoot("ClinicalQuery", Namespace = "urn:hl7-org:v3")]
    public class SoapHoistedQuery
    {
        [XmlAttribute("typeCode")]
        public XmlQualifiedName TypeCode { get; set; }

        [XmlElement("code", Namespace = "urn:hl7-org:v3")]
        public XmlQualifiedName Code { get; set; }

        [XmlElement("rimId", Namespace = "urn:oasis:names:tc:ebxml-regrep:xsd:rim:3.0")]
        public string RimId { get; set; }
    }

    [XmlRoot("SecurityContext", Namespace = "urn:hl7-org:v3")]
    public class SoapHoistedHeader
    {
        [XmlNamespaceDeclarations]
        public XmlSerializerNamespaces Namespaces { get; set; }

        [XmlElement("role", Namespace = "urn:oasis:names:tc:ebxml-regrep:xsd:rim:3.0")]
        public XmlQualifiedName Role { get; set; }
    }

    [XmlRoot("MultiQName", Namespace = "urn:hl7-org:v3")]
    public class SoapMultiUnhoistedQName
    {
        [XmlAttribute("first")]
        public XmlQualifiedName First { get; set; }

        [XmlAttribute("second")]
        public XmlQualifiedName Second { get; set; }

        [XmlText]
        public XmlQualifiedName Body { get; set; }
    }

    [XmlSerializable(typeof(SoapHoistedQuery))]
    [XmlSerializable(typeof(SoapHoistedHeader))]
    [XmlSerializable(typeof(SoapMultiUnhoistedQName))]
    public partial class P18HoistedCoreWcfContext : XmlSerializerContext
    {
        public static P18HoistedCoreWcfContext CreateHoisted()
        {
            var options = new XmlSerializerOptions
            {
                Namespaces = new XmlSerializerNamespaces
                {
                    { "hl7", "urn:hl7-org:v3" },
                    { "rim", "urn:oasis:names:tc:ebxml-regrep:xsd:rim:3.0" }
                }
            };
            return new P18HoistedCoreWcfContext(options);
        }
    }

    public sealed class P18NamespaceHoistingTests
    {
        private const string Hl7Ns = "urn:hl7-org:v3";
        private const string RimNs = "urn:oasis:names:tc:ebxml-regrep:xsd:rim:3.0";

        [Fact]
        public void StxXmlSerializer_ContextOptionsNamespaces_HoistsPrefixesInSoapBodyAndHeader_AndRoundTripsQName()
        {
            P18HoistedCoreWcfContext context = P18HoistedCoreWcfContext.CreateHoisted();
            var query = new SoapHoistedQuery
            {
                TypeCode = new XmlQualifiedName("CD", Hl7Ns),
                Code = new XmlQualifiedName("QueryCode", Hl7Ns),
                RimId = "urn:uuid:1234"
            };

            // Simulate SOAP wrapper serialization through XmlDictionaryCoreXmlWriter (CoreWCF's exact path)
            // using GetContextPartOptions + XmlRootOverride.
            XmlSerializerOptions partOptions = StxXmlSerializer.GetContextPartOptions(context);
            Assert.NotNull(partOptions.Namespaces);
            Assert.True(partOptions.Namespaces.TryGetNamespace("hl7", out string hl7));
            Assert.Equal(Hl7Ns, hl7);
            Assert.True(partOptions.Namespaces.TryGetNamespace("rim", out string rim));
            Assert.Equal(RimNs, rim);

            var rootOverride = new XmlRootOverride(
                rootName: "ClinicalQuery",
                rootNamespace: Hl7Ns,
                defaultElementNamespace: Hl7Ns);

            using var ms = new MemoryStream();
            using (XmlDictionaryWriter dictWriter = XmlDictionaryWriter.CreateTextWriter(ms, Encoding.UTF8, ownsStream: false))
            {
                dictWriter.WriteStartElement("soap", "Envelope", "http://www.w3.org/2003/05/soap-envelope");
                dictWriter.WriteStartElement("soap", "Header", "http://www.w3.org/2003/05/soap-envelope");

                var header = new SoapHoistedHeader
                {
                    Namespaces = new XmlSerializerNamespaces { { "hl7", Hl7Ns }, { "rim", RimNs } },
                    Role = new XmlQualifiedName("Physician", RimNs)
                };
                var headerWriter = new XmlDictionaryCoreXmlWriter();
                headerWriter.Reset(dictWriter, null, null, null, contentsOnly: false);
                XmlSerializer.Serialize(headerWriter, header, new XmlRootOverride("SecurityContext", Hl7Ns, Hl7Ns), partOptions);
                headerWriter.Detach();

                dictWriter.WriteEndElement(); // soap:Header
                dictWriter.WriteStartElement("soap", "Body", "http://www.w3.org/2003/05/soap-envelope");

                var bodyWriter = new XmlDictionaryCoreXmlWriter();
                bodyWriter.Reset(dictWriter, null, null, null, contentsOnly: false);
                XmlSerializer.Serialize(bodyWriter, query, rootOverride, partOptions);
                bodyWriter.Detach();

                dictWriter.WriteEndElement(); // soap:Body
                dictWriter.WriteEndElement(); // soap:Envelope
                dictWriter.Flush();
            }

            string soapXml = Encoding.UTF8.GetString(ms.ToArray());
            Assert.Contains("<hl7:SecurityContext", soapXml, StringComparison.Ordinal);
            Assert.Contains("<rim:role>rim:Physician</rim:role>", soapXml, StringComparison.Ordinal);
            Assert.Contains("<hl7:ClinicalQuery", soapXml, StringComparison.Ordinal);
            Assert.Contains("typeCode=\"hl7:CD\"", soapXml, StringComparison.Ordinal);
            Assert.Contains("<hl7:code>hl7:QueryCode</hl7:code>", soapXml, StringComparison.Ordinal);
            Assert.Contains("<rim:rimId>urn:uuid:1234</rim:rimId>", soapXml, StringComparison.Ordinal);

            // Round-trip both header and body through XmlDictionaryCoreXmlReader.
            ms.Position = 0;
            using XmlDictionaryReader dictReader = XmlDictionaryReader.CreateTextReader(ms, XmlDictionaryReaderQuotas.Max);
            dictReader.MoveToContent();
            dictReader.ReadStartElement("Envelope", "http://www.w3.org/2003/05/soap-envelope");
            dictReader.ReadStartElement("Header", "http://www.w3.org/2003/05/soap-envelope");

            var headerReader = new XmlDictionaryCoreXmlReader();
            headerReader.Reset(dictReader, null, null, partOptions);
            var parsedHeader = XmlSerializer.Deserialize<SoapHoistedHeader>(headerReader, new XmlRootOverride("SecurityContext", Hl7Ns, Hl7Ns), partOptions);
            headerReader.Detach();
            Assert.NotNull(parsedHeader);
            Assert.Equal(new XmlQualifiedName("Physician", RimNs), parsedHeader.Role);
            Assert.NotNull(parsedHeader.Namespaces);
            Assert.True(parsedHeader.Namespaces.TryGetNamespace("rim", out string parsedRim));
            Assert.Equal(RimNs, parsedRim);

            dictReader.ReadEndElement(); // soap:Header
            dictReader.ReadStartElement("Body", "http://www.w3.org/2003/05/soap-envelope");

            var bodyReader = new XmlDictionaryCoreXmlReader();
            bodyReader.Reset(dictReader, null, null, partOptions);
            var parsedQuery = XmlSerializer.Deserialize<SoapHoistedQuery>(bodyReader, rootOverride, partOptions);
            bodyReader.Detach();
            Assert.NotNull(parsedQuery);
            Assert.Equal(new XmlQualifiedName("CD", Hl7Ns), parsedQuery.TypeCode);
            Assert.Equal(new XmlQualifiedName("QueryCode", Hl7Ns), parsedQuery.Code);
            Assert.Equal("urn:uuid:1234", parsedQuery.RimId);
        }

        [Fact]
        public void XmlDictionaryCoreXmlWriter_MultipleUnhoistedQNameAttributesAndText_DoNotCollidePrefixes()
        {
            var options = new XmlSerializerOptions
            {
                Namespaces = new XmlSerializerNamespaces { { "q1", "urn:preexisting:q1" } }
            };
            var payload = new SoapMultiUnhoistedQName
            {
                First = new XmlQualifiedName("A", "urn:unhoisted:first"),
                Second = new XmlQualifiedName("B", "urn:unhoisted:second"),
                Body = new XmlQualifiedName("C", "urn:unhoisted:third")
            };
            var rootOverride = new XmlRootOverride("MultiQName", Hl7Ns, Hl7Ns);

            using var ms = new MemoryStream();
            using (XmlDictionaryWriter dictWriter = XmlDictionaryWriter.CreateTextWriter(ms, Encoding.UTF8, ownsStream: false))
            {
                var coreWriter = new XmlDictionaryCoreXmlWriter();
                coreWriter.Reset(dictWriter, null, null, null, contentsOnly: false);
                XmlSerializer.Serialize(coreWriter, payload, rootOverride, options);
                coreWriter.Detach();
                dictWriter.Flush();
            }

            ms.Position = 0;
            using XmlDictionaryReader dictReader = XmlDictionaryReader.CreateTextReader(ms, XmlDictionaryReaderQuotas.Max);
            dictReader.MoveToContent();
            var coreReader = new XmlDictionaryCoreXmlReader();
            coreReader.Reset(dictReader, null, null, options);
            var roundTripped = XmlSerializer.Deserialize<SoapMultiUnhoistedQName>(coreReader, rootOverride, options);
            coreReader.Detach();

            Assert.NotNull(roundTripped);
            Assert.Equal(payload.First, roundTripped.First);
            Assert.Equal(payload.Second, roundTripped.Second);
            Assert.Equal(payload.Body, roundTripped.Body);
        }
    }
}
