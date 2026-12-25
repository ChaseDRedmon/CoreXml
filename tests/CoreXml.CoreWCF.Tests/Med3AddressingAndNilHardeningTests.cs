#nullable enable

using System;
using System.IO;
using System.Text;
using System.Xml;
using global::CoreWCF;
using global::CoreWCF.Channels;
using Xunit;

namespace CoreXml.CoreWCF.Tests
{
    public sealed class Med3AddressingAndNilHardeningTests
    {
        public sealed class SamplePartDto
        {
            public string? Name { get; set; }
        }

        // -------------------------------------------------------------------
        // Issue #1312: WS-Addressing 1.0 duplicate singleton rejection
        // -------------------------------------------------------------------

        [Theory]
        [InlineData("""
            <wsa:EndpointReference xmlns:wsa="http://www.w3.org/2005/08/addressing">
              <wsa:Address>https://a.example.invalid</wsa:Address>
              <wsa:Address>https://b.example.invalid</wsa:Address>
            </wsa:EndpointReference>
            """)]
        [InlineData("""
            <wsa:EndpointReference xmlns:wsa="http://www.w3.org/2005/08/addressing">
              <wsa:Address>https://a.example.invalid</wsa:Address>
              <wsa:ReferenceParameters><p1 xmlns="urn:p">1</p1></wsa:ReferenceParameters>
              <wsa:ReferenceParameters><p2 xmlns="urn:p">2</p2></wsa:ReferenceParameters>
            </wsa:EndpointReference>
            """)]
        [InlineData("""
            <wsa:EndpointReference xmlns:wsa="http://www.w3.org/2005/08/addressing">
              <wsa:Address>https://a.example.invalid</wsa:Address>
              <wsa:Metadata><m1 xmlns="urn:m">1</m1></wsa:Metadata>
              <wsa:Metadata><m2 xmlns="urn:m">2</m2></wsa:Metadata>
            </wsa:EndpointReference>
            """)]
        public void Issue1312_WsAddressingEndpointReference_RejectsDuplicateSingletons(string xml)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(xml);
            using XmlDictionaryReader reader = XmlDictionaryReader.CreateTextReader(utf8, XmlDictionaryReaderQuotas.Max);
            Assert.Throws<FormatException>(() => WsAddressingEndpointReference.ReadFrom(reader));
        }

        [Fact]
        public void Issue1312_WsAddressingEndpointReference_AllowsSingleContainersWithMultipleChildren()
        {
            const string xml = """
                <wsa:EndpointReference xmlns:wsa="http://www.w3.org/2005/08/addressing">
                  <wsa:Address>https://a.example.invalid</wsa:Address>
                  <wsa:ReferenceParameters>
                    <p1 xmlns="urn:p">1</p1>
                    <p2 xmlns="urn:p">2</p2>
                  </wsa:ReferenceParameters>
                  <wsa:Metadata>
                    <m1 xmlns="urn:m">1</m1>
                    <m2 xmlns="urn:m">2</m2>
                  </wsa:Metadata>
                </wsa:EndpointReference>
                """;
            byte[] utf8 = Encoding.UTF8.GetBytes(xml);
            using XmlDictionaryReader reader = XmlDictionaryReader.CreateTextReader(utf8, XmlDictionaryReaderQuotas.Max);
            WsAddressingEndpointReference epr = WsAddressingEndpointReference.ReadFrom(reader);
            Assert.Equal("https://a.example.invalid", epr.Address);
            Assert.Equal(2, epr.ReferenceParameters.Count);
            Assert.Equal(2, epr.Metadata.Count);
        }

        [Theory]
        [InlineData(WsAddressing10.ToElementName)]
        [InlineData(WsAddressing10.ActionElementName)]
        [InlineData(WsAddressing10.MessageIdElementName)]
        [InlineData(WsAddressing10.ReplyToElementName)]
        [InlineData(WsAddressing10.FaultToElementName)]
        [InlineData(WsAddressing10.FromElementName)]
        public void Issue1312_ReadWsAddressingHeaders_RejectsDuplicateSingletonHeaders(string headerLocalName)
        {
            var headers = new MessageHeaders(MessageVersion.Soap12WSAddressing10);
            if (headerLocalName is WsAddressing10.ReplyToElementName or WsAddressing10.FaultToElementName or WsAddressing10.FromElementName)
            {
                headers.Add(new RawEprHeader(headerLocalName, "https://one.example.invalid"));
                headers.Add(new RawEprHeader(headerLocalName, "https://two.example.invalid"));
            }
            else
            {
                headers.Add(MessageHeader.CreateHeader(headerLocalName, WsAddressing10.Namespace, "urn:example:one"));
                headers.Add(MessageHeader.CreateHeader(headerLocalName, WsAddressing10.Namespace, "urn:example:two"));
            }

            MessageHeaderException ex = Assert.Throws<MessageHeaderException>(() => headers.ReadWsAddressingHeaders());
            Assert.True(ex.IsDuplicate);
            Assert.Equal(headerLocalName, ex.HeaderName);
            Assert.Equal(WsAddressing10.Namespace, ex.HeaderNamespace);
        }

        [Fact]
        public void Issue1312_ReadWsAddressingHeaders_AllowsMultipleRelatesToHeaders()
        {
            var headers = new MessageHeaders(MessageVersion.Soap12WSAddressing10);
            headers.Add(MessageHeader.CreateHeader(WsAddressing10.ActionElementName, WsAddressing10.Namespace, "urn:example:act"));
            headers.Add(MessageHeader.CreateHeader(WsAddressing10.RelatesToElementName, WsAddressing10.Namespace, "urn:uuid:11111111-1111-1111-1111-111111111111"));
            headers.Add(MessageHeader.CreateHeader(WsAddressing10.RelatesToElementName, WsAddressing10.Namespace, "urn:uuid:22222222-2222-2222-2222-222222222222"));

            WsAddressingHeaders parsed = headers.ReadWsAddressingHeaders();
            Assert.Equal("urn:example:act", parsed.Action);
            Assert.Equal(2, parsed.RelatesTo.Count);
        }

        private sealed class RawEprHeader(string localName, string address) : MessageHeader
        {
            public override string Name => localName;
            public override string Namespace => WsAddressing10.Namespace;

            protected override void OnWriteHeaderContents(XmlDictionaryWriter writer, MessageVersion messageVersion)
            {
                writer.WriteElementString("wsa", WsAddressing10.AddressElementName, WsAddressing10.Namespace, address);
            }
        }

        // -------------------------------------------------------------------
        // Issue #1313: Non-empty xsi:nil="true" rejection in CoreXml.CoreWCF
        // -------------------------------------------------------------------

        [Theory]
        [InlineData("""<part xmlns="urn:t" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xsi:nil="true"><child/></part>""")]
        [InlineData("""<part xmlns="urn:t" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xsi:nil="true">  <child/></part>""")]
        [InlineData("""<part xmlns="urn:t" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xsi:nil="true">unexpected text</part>""")]
        [InlineData("""<part xmlns="urn:t" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xsi:nil="true"><![CDATA[data]]></part>""")]
        [InlineData("""<part xmlns="urn:t" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xsi:nil="true"><![CDATA[   ]]></part>""")]
        [InlineData("""<part xmlns="urn:t" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xsi:nil="true"><![CDATA[]]></part>""")]
        [InlineData("""<part xmlns="urn:t" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xsi:nil="1"><Name>smuggled</Name></part>""")]
        public void Issue1313_DeserializePart_RejectsNonEmptyNilElement(string partXml)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(partXml);
            using XmlDictionaryReader reader = XmlDictionaryReader.CreateTextReader(utf8, XmlDictionaryReaderQuotas.Max);
            reader.MoveToContent();

            Assert.Throws<XmlException>(() =>
                CoreXmlWcfSerializer.DeserializePart(reader, typeof(SamplePartDto), "part", "urn:t", isRequest: true));
        }

        [Fact]
        public void Issue1313_DeserializePart_AcceptsEmptyAndWhitespaceCommentPiOnlyNilElements_AndAdvancesReader()
        {
            const string textReaderXml = """
                <op xmlns="urn:t" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
                  <p1 xsi:nil="true"/>
                  <p2 xsi:nil="true"></p2>
                  <p3 xsi:nil="true">  <!-- benign -->
                  </p3>
                  <p4><Name>after-nil</Name></p4>
                </op>
                """;

            byte[] utf8 = Encoding.UTF8.GetBytes(textReaderXml);
            using (XmlDictionaryReader reader = XmlDictionaryReader.CreateTextReader(utf8, XmlDictionaryReaderQuotas.Max))
            {
                reader.ReadStartElement("op", "urn:t");
                reader.MoveToContent();

                Assert.Null(CoreXmlWcfSerializer.DeserializePart(reader, typeof(string), "p1", "urn:t", isRequest: true));
                reader.MoveToContent();

                Assert.Null(CoreXmlWcfSerializer.DeserializePart(reader, typeof(int?), "p2", "urn:t", isRequest: true));
                reader.MoveToContent();

                Assert.Null(CoreXmlWcfSerializer.DeserializePart(reader, typeof(SamplePartDto), "p3", "urn:t", isRequest: true));
                reader.MoveToContent();

                object? p4 = CoreXmlWcfSerializer.DeserializePart(reader, typeof(SamplePartDto), "p4", "urn:t", isRequest: true);
                SamplePartDto dto = Assert.IsType<SamplePartDto>(p4);
                Assert.Equal("after-nil", dto.Name);
            }

            // Also verify ProcessingInstruction inside xsi:nil="true" when wrapped over an XmlReader that allows PIs.
            const string piXml = """
                <op xmlns="urn:t" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
                  <p1 xsi:nil="true">  <!-- c --> <?pi ok?> </p1>
                  <p2><Name>after-pi</Name></p2>
                </op>
                """;
            using var sr = new StringReader(piXml);
            using var xmlReader = XmlReader.Create(sr, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
            using XmlDictionaryReader dictReader = XmlDictionaryReader.CreateDictionaryReader(xmlReader);
            dictReader.ReadStartElement("op", "urn:t");
            dictReader.MoveToContent();

            Assert.Null(CoreXmlWcfSerializer.DeserializePart(dictReader, typeof(SamplePartDto), "p1", "urn:t", isRequest: true));
            dictReader.MoveToContent();

            object? p2 = CoreXmlWcfSerializer.DeserializePart(dictReader, typeof(SamplePartDto), "p2", "urn:t", isRequest: true);
            Assert.Equal("after-pi", Assert.IsType<SamplePartDto>(p2).Name);
        }

        [Fact]
        public void Issue1313_DeserializePart_EmptyNilIntoNonNullableValueType_PreservesSemantics()
        {
            byte[] utf8 = Encoding.UTF8.GetBytes("""<n xmlns="urn:t" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xsi:nil="true"/>""");

            using (XmlDictionaryReader r1 = XmlDictionaryReader.CreateTextReader(utf8, XmlDictionaryReaderQuotas.Max))
            {
                r1.MoveToContent();
                Assert.Throws<InvalidOperationException>(() =>
                    CoreXmlWcfSerializer.DeserializePart(r1, typeof(int), "n", "urn:t", isRequest: false));
            }

            using (XmlDictionaryReader r2 = XmlDictionaryReader.CreateTextReader(utf8, XmlDictionaryReaderQuotas.Max))
            {
                r2.MoveToContent();
                Assert.Throws<XmlException>(() =>
                    CoreXmlWcfSerializer.DeserializePart(r2, typeof(int), "n", "urn:t", isRequest: true));
            }
        }
    }
}
