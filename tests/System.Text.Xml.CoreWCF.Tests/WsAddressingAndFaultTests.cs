// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.Serialization;
using System.Text;
using System.Xml;
using System.Xml.Serialization;
using global::CoreWCF;
using global::CoreWCF.Channels;
using global::CoreWCF.Configuration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace System.Text.Xml.CoreWCF.Tests
{
    [DataContract(Name = "ClinicalFaultDetail", Namespace = "urn:example:faults")]
    public sealed class ClinicalFaultDetail
    {
        [DataMember(Order = 0)]
        public string ErrorCode { get; set; }

        [DataMember(Order = 1)]
        public string Message { get; set; }

        [DataMember(Order = 2)]
        public int RetryAfterSeconds { get; set; }
    }

    [XmlRoot("XmlFaultDetail", Namespace = "urn:example:xmlfaults")]
    public sealed class XmlClinicalFaultDetail
    {
        [XmlElement("Code")]
        public string Code { get; set; }

        [XmlElement("Detail")]
        public string Detail { get; set; }
    }

    namespace FaultServer
    {
        [ServiceContract(Namespace = "urn:example:faultsvc")]
        public interface IFaultDcService
        {
            [UseSystemTextXml(FormatFaults = true)]
            [OperationContract(Action = "urn:example:faultsvc/ThrowDc", ReplyAction = "urn:example:faultsvc/ThrowDcReply")]
            [FaultContract(typeof(ClinicalFaultDetail), Action = "urn:example:faultsvc/ClinicalFault", Name = "ClinicalFaultDetail", Namespace = "urn:example:faults")]
            string ThrowDc(string input);
        }

        [ServiceContract(Namespace = "urn:example:faultsvc"), XmlSerializerFormat]
        public interface IFaultXmlService
        {
            [UseSystemTextXml(FormatFaults = true)]
            [OperationContract(Action = "urn:example:faultsvc/ThrowXml", ReplyAction = "urn:example:faultsvc/ThrowXmlReply")]
            [FaultContract(typeof(XmlClinicalFaultDetail), Action = "urn:example:faultsvc/XmlFault", Name = "XmlFaultDetail", Namespace = "urn:example:xmlfaults")]
            string ThrowXml(string input);
        }

        public sealed class FaultServiceImpl : IFaultDcService, IFaultXmlService
        {
            public string ThrowDc(string input)
            {
                throw new FaultException<ClinicalFaultDetail>(
                    new ClinicalFaultDetail { ErrorCode = "E_PATIENT_LOCKED", Message = "Record locked: " + input, RetryAfterSeconds = 30 },
                    new FaultReason("Patient record is locked."),
                    FaultCode.CreateSenderFaultCode("Locked", "urn:example:faults"),
                    "urn:example:faultsvc/ClinicalFault");
            }

            public string ThrowXml(string input)
            {
                throw new FaultException<XmlClinicalFaultDetail>(
                    new XmlClinicalFaultDetail { Code = "X_INVALID_QUERY", Detail = "Bad filter: " + input },
                    new FaultReason("Invalid clinical query."),
                    FaultCode.CreateSenderFaultCode("InvalidQuery", "urn:example:xmlfaults"),
                    "urn:example:faultsvc/XmlFault");
            }
        }
    }

    public sealed class WsAddressingAndFaultTests
    {
        [Fact]
        public void WsAddressingHeaders_ReplyFaultAndDeferredCallback_PropagateRelatesToAndReferenceParameters()
        {
            XmlElement tenantParam = WsAddressingEndpointReference.CreateReferenceParameter("TenantId", "urn:example:routing", "org-42");
            XmlElement corrParam = WsAddressingEndpointReference.CreateReferenceParameter("CorrelationToken", "urn:example:routing", "corr-99");
            XmlElement faultParam = WsAddressingEndpointReference.CreateReferenceParameter("EscalationQueue", "urn:example:routing", "dead-letter");

            var inbound = new WsAddressingHeaders
            {
                Action = "urn:ihe:iti:2007:CrossGatewayQuery",
                To = "https://responder.example.invalid/xcpd",
                MessageId = "urn:uuid:11111111-2222-3333-4444-555555555555",
                ReplyTo = new WsAddressingEndpointReference(
                    "https://initiator.example.invalid/callback",
                    [tenantParam, corrParam]),
                FaultTo = new WsAddressingEndpointReference(
                    "https://initiator.example.invalid/fault-sink",
                    [faultParam]),
                From = new WsAddressingEndpointReference("https://initiator.example.invalid/gateway"),
            };
            inbound.Validate(requireAction: true, requireMessageId: true, requireTo: true);

            WsAddressingHeaders deferred = inbound.CreateDeferredCallbackHeaders(
                "urn:ihe:iti:2007:CrossGatewayQueryResponse",
                "urn:uuid:aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");

            Assert.Equal("https://initiator.example.invalid/callback", deferred.To);
            Assert.Equal("urn:ihe:iti:2007:CrossGatewayQueryResponse", deferred.Action);
            Assert.Single(deferred.RelatesTo);
            Assert.Equal(inbound.MessageId, deferred.RelatesTo[0].Uri);
            Assert.Equal(WsAddressing10.ReplyRelationshipUri, deferred.RelatesTo[0].RelationshipType);
            Assert.Equal(2, deferred.ReferenceParameters.Count);
            Assert.Equal("org-42", deferred.ReferenceParameters[0].InnerText);
            Assert.Equal("corr-99", deferred.ReferenceParameters[1].InnerText);

            WsAddressingHeaders fault = inbound.CreateFaultHeaders();
            Assert.Equal("https://initiator.example.invalid/fault-sink", fault.To);
            Assert.Equal(WsAddressing10.FaultActionUri, fault.Action);
            Assert.Single(fault.ReferenceParameters);
            Assert.Equal("dead-letter", fault.ReferenceParameters[0].InnerText);

            // Anonymous ReplyTo cannot produce a deferred callback.
            var syncReq = new WsAddressingHeaders
            {
                Action = "urn:example:sync",
                ReplyTo = WsAddressingEndpointReference.Anonymous,
            };
            Assert.Throws<InvalidOperationException>(() => syncReq.CreateDeferredCallbackHeaders("urn:example:reply"));
        }

        [Fact]
        public void WsAddressingCoreWcfExtensions_RoundTripsEprsAndIsReferenceParameterThroughMessage()
        {
            XmlElement refParam = WsAddressingEndpointReference.CreateReferenceParameter("PatientAffinity", "urn:example:ihe", "home-1.2.3");
            var outbound = new WsAddressingHeaders
            {
                Action = "urn:example:async-callback",
                To = "https://callback.example.invalid/receiver",
                MessageId = "urn:uuid:77777777-8888-9999-aaaa-bbbbbbbbbbbb",
                ReplyTo = new WsAddressingEndpointReference("https://sender.example.invalid/reply", [refParam]),
                FaultTo = new WsAddressingEndpointReference("https://sender.example.invalid/fault"),
                From = new WsAddressingEndpointReference("https://sender.example.invalid/from"),
            };
            outbound.RelatesTo.Add(new WsAddressingRelatesTo("urn:uuid:12345678-1234-1234-1234-1234567890ab"));
            outbound.ReferenceParameters.Add(refParam);

            using Message msg = Message.CreateMessage(MessageVersion.Soap12WSAddressing10, outbound.Action);
            msg.Headers.ApplyWsAddressingHeaders(outbound);

            // Write full SOAP 1.2 message to XML and inspect wsa:IsReferenceParameter="true" on wire.
            using var ms = new MemoryStream();
            using (XmlDictionaryWriter writer = XmlDictionaryWriter.CreateTextWriter(ms, Encoding.UTF8, ownsStream: false))
            {
                msg.WriteMessage(writer);
                writer.Flush();
            }

            string wireXml = Encoding.UTF8.GetString(ms.ToArray());
            Assert.Contains("IsReferenceParameter=\"true\"", wireXml, StringComparison.Ordinal);
            Assert.Contains("home-1.2.3", wireXml, StringComparison.Ordinal);
            Assert.Contains("https://sender.example.invalid/reply", wireXml, StringComparison.Ordinal);
            Assert.Contains("https://sender.example.invalid/fault", wireXml, StringComparison.Ordinal);

            // Re-read into a fresh CoreWCF Message and verify ReadWsAddressingHeaders round-trip.
            ms.Position = 0;
            using XmlDictionaryReader reader = XmlDictionaryReader.CreateTextReader(ms, XmlDictionaryReaderQuotas.Max);
            using Message received = Message.CreateMessage(reader, int.MaxValue, MessageVersion.Soap12WSAddressing10);

            WsAddressingHeaders parsed = received.Headers.ReadWsAddressingHeaders();
            Assert.Equal(outbound.Action, parsed.Action);
            Assert.Equal(outbound.To, parsed.To);
            Assert.Equal(outbound.MessageId, parsed.MessageId);
            Assert.Single(parsed.RelatesTo);
            Assert.Equal("urn:uuid:12345678-1234-1234-1234-1234567890ab", parsed.RelatesTo[0].Uri);
            Assert.NotNull(parsed.ReplyTo);
            Assert.Equal("https://sender.example.invalid/reply", parsed.ReplyTo.Address);
            Assert.Single(parsed.ReplyTo.ReferenceParameters);
            Assert.Equal("home-1.2.3", parsed.ReplyTo.ReferenceParameters[0].InnerText);
            Assert.NotNull(parsed.FaultTo);
            Assert.Equal("https://sender.example.invalid/fault", parsed.FaultTo.Address);
            Assert.NotNull(parsed.From);
            Assert.Equal("https://sender.example.invalid/from", parsed.From.Address);
            Assert.Single(parsed.ReferenceParameters);
            Assert.Equal("PatientAffinity", parsed.ReferenceParameters[0].LocalName);
            Assert.Equal("home-1.2.3", parsed.ReferenceParameters[0].InnerText);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void StxSoapFaultSerializer_RoundTripsSoap11AndSoap12TypedFaultDetail(bool soap12)
        {
            MessageVersion version = soap12 ? MessageVersion.Soap12WSAddressing10 : MessageVersion.Soap11;
            var detail = new ClinicalFaultDetail { ErrorCode = "E_TIMEOUT", Message = "Downstream timed out", RetryAfterSeconds = 15 };

            using Message faultMsg = StxSoapFaultSerializer.CreateFaultMessage(
                version,
                detail,
                "Downstream unavailable",
                FaultCode.CreateReceiverFaultCode("Timeout", "urn:example:faults"),
                action: "urn:example:faults/Timeout",
                useDataContract: true);

            using var ms = new MemoryStream();
            using (XmlDictionaryWriter writer = XmlDictionaryWriter.CreateTextWriter(ms, Encoding.UTF8, ownsStream: false))
            {
                faultMsg.WriteMessage(writer);
                writer.Flush();
            }

            string wireXml = Encoding.UTF8.GetString(ms.ToArray());
            Assert.Contains(soap12 ? "Detail>" : "<detail", wireXml, StringComparison.Ordinal);
            Assert.Contains("E_TIMEOUT", wireXml, StringComparison.Ordinal);

            ms.Position = 0;
            using XmlDictionaryReader reader = XmlDictionaryReader.CreateTextReader(ms, XmlDictionaryReaderQuotas.Max);
            using Message received = Message.CreateMessage(reader, int.MaxValue, version);
            Assert.True(received.IsFault);

            MessageFault messageFault = MessageFault.CreateFault(received, int.MaxValue);
            Assert.True(StxSoapFaultSerializer.TryReadFaultDetail(messageFault, out ClinicalFaultDetail roundTripped, useDataContract: true));
            Assert.Equal("E_TIMEOUT", roundTripped.ErrorCode);
            Assert.Equal("Downstream timed out", roundTripped.Message);
            Assert.Equal(15, roundTripped.RetryAfterSeconds);
        }

        [Fact]
        public async System.Threading.Tasks.Task CoreWcfHost_UseSystemTextXmlFormatFaults_EmitsTypedSoap11AndSoap12FaultsOverKestrel()
        {
            WebApplicationBuilder builder = WebApplication.CreateBuilder();
            builder.WebHost.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
            builder.Services.AddServiceModelServices();
            builder.Services.AddSingleton<FaultServer.FaultServiceImpl>();

            await using WebApplication app = builder.Build();
            app.UseServiceModel(serviceBuilder =>
            {
                serviceBuilder.AddService<FaultServer.FaultServiceImpl>();
                serviceBuilder.AddServiceEndpoint<FaultServer.FaultServiceImpl, FaultServer.IFaultDcService>(
                    new BasicHttpBinding(BasicHttpSecurityMode.None), "/dc-soap11");
                serviceBuilder.AddServiceEndpoint<FaultServer.FaultServiceImpl, FaultServer.IFaultXmlService>(
                    new WSHttpBinding(SecurityMode.None), "/xml-soap12");
            });

            await app.StartAsync();
            string baseAddress;
            using (var e = app.Services.GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>()
                .Features.Get<IServerAddressesFeature>()!.Addresses.GetEnumerator())
            {
                baseAddress = e.MoveNext() ? e.Current : throw new InvalidOperationException("No server address.");
            }

            using var http = new HttpClient();

            // 1. SOAP 1.1 DataContract fault with FormatFaults = true -> <detail><ClinicalFaultDetail ...>
            string soap11Req = """
                <s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/">
                  <s:Body>
                    <ThrowDc xmlns="urn:example:faultsvc"><input>pat-99</input></ThrowDc>
                  </s:Body>
                </s:Envelope>
                """;
            using var req11 = new HttpRequestMessage(HttpMethod.Post, baseAddress + "/dc-soap11")
            {
                Content = new StringContent(soap11Req, Encoding.UTF8, "text/xml")
            };
            req11.Headers.Add("SOAPAction", "\"urn:example:faultsvc/ThrowDc\"");
            using HttpResponseMessage resp11 = await http.SendAsync(req11);
            Assert.Equal(HttpStatusCode.InternalServerError, resp11.StatusCode);
            string body11 = await resp11.Content.ReadAsStringAsync();
            Assert.Contains("<detail", body11, StringComparison.Ordinal);
            Assert.Contains("E_PATIENT_LOCKED", body11, StringComparison.Ordinal);
            Assert.Contains("Record locked: pat-99", body11, StringComparison.Ordinal);

            // 2. SOAP 1.2 XmlSerializer fault with FormatFaults = true -> <Detail><XmlFaultDetail ...>
            string soap12Req = $"""
                <s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope" xmlns:a="http://www.w3.org/2005/08/addressing">
                  <s:Header>
                    <a:Action s:mustUnderstand="1">urn:example:faultsvc/ThrowXml</a:Action>
                    <a:To s:mustUnderstand="1">{baseAddress}/xml-soap12</a:To>
                  </s:Header>
                  <s:Body>
                    <ThrowXml xmlns="urn:example:faultsvc"><input>bad-code</input></ThrowXml>
                  </s:Body>
                </s:Envelope>
                """;
            using var req12 = new HttpRequestMessage(HttpMethod.Post, baseAddress + "/xml-soap12")
            {
                Content = new StringContent(soap12Req, Encoding.UTF8, "application/soap+xml")
            };
            using HttpResponseMessage resp12 = await http.SendAsync(req12);
            Assert.Equal(HttpStatusCode.InternalServerError, resp12.StatusCode);
            string body12 = await resp12.Content.ReadAsStringAsync();
            Assert.Contains("<Detail", body12, StringComparison.Ordinal);
            Assert.Contains("X_INVALID_QUERY", body12, StringComparison.Ordinal);
            Assert.Contains("Bad filter: bad-code", body12, StringComparison.Ordinal);
        }

        [Fact]
        public void WsAddressingEndpointReference_WriteToUtf8XmlWriter_RoundTripsComplexRefParamsMetadataAndCustomNamespace()
        {
            var doc = new XmlDocument { XmlResolver = null };
            XmlElement refParam = doc.CreateElement("r", "Tenant", "urn:example:routing");
            refParam.SetAttribute("tier", "urn:example:attr", "gold");
            XmlElement unqualifiedChild = doc.CreateElement("Region");
            unqualifiedChild.InnerText = "us-east";
            refParam.AppendChild(unqualifiedChild);

            XmlElement meta = doc.CreateElement("Policy", "urn:example:meta");
            meta.InnerText = "strict";

            var epr = new WsAddressingEndpointReference(
                "https://service.example.invalid/endpoint",
                [refParam],
                [meta]);

            var buffer = new System.Buffers.ArrayBufferWriter<byte>(512);
            using (var writer = new Utf8XmlWriter(buffer, maxDepth: 32, maxNameLength: 256, maxAttributes: 32, maxDocumentBytes: 64 * 1024, namespaceMode: true, lexicalMode: true))
            {
                epr.WriteTo(writer, "CustomEndpoint", "urn:example:custom");
                writer.Complete();
            }

            using XmlDictionaryReader reader = XmlDictionaryReader.CreateTextReader(
                buffer.WrittenSpan.ToArray(),
                0,
                buffer.WrittenCount,
                Encoding.UTF8,
                XmlDictionaryReaderQuotas.Max,
                onClose: null);
            reader.MoveToContent();
            Assert.Equal("CustomEndpoint", reader.LocalName);
            Assert.Equal("urn:example:custom", reader.NamespaceURI);

            WsAddressingEndpointReference parsed = WsAddressingEndpointReference.ReadFrom(reader);
            Assert.Equal("https://service.example.invalid/endpoint", parsed.Address);
            Assert.Single(parsed.ReferenceParameters);
            Assert.Equal("Tenant", parsed.ReferenceParameters[0].LocalName);
            Assert.Equal("urn:example:routing", parsed.ReferenceParameters[0].NamespaceURI);
            Assert.Equal("gold", parsed.ReferenceParameters[0].GetAttribute("tier", "urn:example:attr"));
            XmlElement parsedChild = Assert.IsType<XmlElement>(parsed.ReferenceParameters[0].FirstChild);
            Assert.Equal("Region", parsedChild.LocalName);
            Assert.Equal(string.Empty, parsedChild.NamespaceURI);
            Assert.Equal("us-east", parsedChild.InnerText);
            Assert.Single(parsed.Metadata);
            Assert.Equal("Policy", parsed.Metadata[0].LocalName);
            Assert.Equal("urn:example:meta", parsed.Metadata[0].NamespaceURI);
            Assert.Equal("strict", parsed.Metadata[0].InnerText);

            // Also verify WriteContentsTo(Utf8XmlWriter) inside a caller-opened element.
            var contentsBuf = new System.Buffers.ArrayBufferWriter<byte>(512);
            using (var writer = new Utf8XmlWriter(contentsBuf, maxDepth: 32, maxNameLength: 256, maxAttributes: 32, maxDocumentBytes: 64 * 1024, namespaceMode: true, lexicalMode: true))
            {
                writer.StartElement("Wrapper");
                epr.WriteContentsTo(writer);
                writer.EndElement();
                writer.Complete();
            }

            using XmlDictionaryReader contentsReader = XmlDictionaryReader.CreateTextReader(
                contentsBuf.WrittenSpan.ToArray(),
                0,
                contentsBuf.WrittenCount,
                Encoding.UTF8,
                XmlDictionaryReaderQuotas.Max,
                onClose: null);
            WsAddressingEndpointReference parsedContents = WsAddressingEndpointReference.ReadFrom(contentsReader);
            Assert.Equal("https://service.example.invalid/endpoint", parsedContents.Address);
            Assert.Single(parsedContents.ReferenceParameters);
            Assert.Equal("gold", parsedContents.ReferenceParameters[0].GetAttribute("tier", "urn:example:attr"));
            Assert.Single(parsedContents.Metadata);
            Assert.Equal("strict", parsedContents.Metadata[0].InnerText);
        }
    }
}
