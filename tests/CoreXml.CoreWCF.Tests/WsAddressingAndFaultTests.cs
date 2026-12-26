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
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.CoreWCF.Tests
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
            [UseCoreXml(FormatFaults = true)]
            [OperationContract(Action = "urn:example:faultsvc/ThrowDc", ReplyAction = "urn:example:faultsvc/ThrowDcReply")]
            [FaultContract(typeof(ClinicalFaultDetail), Action = "urn:example:faultsvc/ClinicalFault", Name = "ClinicalFaultDetail", Namespace = "urn:example:faults")]
            string ThrowDc(string input);
        }

        [ServiceContract(Namespace = "urn:example:faultsvc"), XmlSerializerFormat]
        public interface IFaultXmlService
        {
            [UseCoreXml(FormatFaults = true)]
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
        [Test]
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

            deferred.To.ShouldBe("https://initiator.example.invalid/callback");
            deferred.Action.ShouldBe("urn:ihe:iti:2007:CrossGatewayQueryResponse");
            deferred.RelatesTo.ShouldHaveSingleItem();
            deferred.RelatesTo[0].Uri.ShouldBe(inbound.MessageId);
            deferred.RelatesTo[0].RelationshipType.ShouldBe(WsAddressing10.ReplyRelationshipUri);
            deferred.ReferenceParameters.Count.ShouldBe(2);
            deferred.ReferenceParameters[0].InnerText.ShouldBe("org-42");
            deferred.ReferenceParameters[1].InnerText.ShouldBe("corr-99");

            WsAddressingHeaders fault = inbound.CreateFaultHeaders();
            fault.To.ShouldBe("https://initiator.example.invalid/fault-sink");
            fault.Action.ShouldBe(WsAddressing10.FaultActionUri);
            fault.ReferenceParameters.ShouldHaveSingleItem();
            fault.ReferenceParameters[0].InnerText.ShouldBe("dead-letter");

            // Anonymous ReplyTo cannot produce a deferred callback.
            var syncReq = new WsAddressingHeaders
            {
                Action = "urn:example:sync",
                ReplyTo = WsAddressingEndpointReference.Anonymous,
            };
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => syncReq.CreateDeferredCallbackHeaders("urn:example:reply"));
        }

        [Test]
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
            wireXml.ShouldContain("IsReferenceParameter=\"true\"",Case.Sensitive);
            wireXml.ShouldContain("home-1.2.3",Case.Sensitive);
            wireXml.ShouldContain("https://sender.example.invalid/reply",Case.Sensitive);
            wireXml.ShouldContain("https://sender.example.invalid/fault",Case.Sensitive);

            // Re-read into a fresh CoreWCF Message and verify ReadWsAddressingHeaders round-trip.
            ms.Position = 0;
            using XmlDictionaryReader reader = XmlDictionaryReader.CreateTextReader(ms, XmlDictionaryReaderQuotas.Max);
            using Message received = Message.CreateMessage(reader, int.MaxValue, MessageVersion.Soap12WSAddressing10);

            WsAddressingHeaders parsed = received.Headers.ReadWsAddressingHeaders();
            parsed.Action.ShouldBe(outbound.Action);
            parsed.To.ShouldBe(outbound.To);
            parsed.MessageId.ShouldBe(outbound.MessageId);
            parsed.RelatesTo.ShouldHaveSingleItem();
            parsed.RelatesTo[0].Uri.ShouldBe("urn:uuid:12345678-1234-1234-1234-1234567890ab");
            parsed.ReplyTo.ShouldNotBeNull();
            parsed.ReplyTo.Address.ShouldBe("https://sender.example.invalid/reply");
            parsed.ReplyTo.ReferenceParameters.ShouldHaveSingleItem();
            parsed.ReplyTo.ReferenceParameters[0].InnerText.ShouldBe("home-1.2.3");
            parsed.FaultTo.ShouldNotBeNull();
            parsed.FaultTo.Address.ShouldBe("https://sender.example.invalid/fault");
            parsed.From.ShouldNotBeNull();
            parsed.From.Address.ShouldBe("https://sender.example.invalid/from");
            parsed.ReferenceParameters.ShouldHaveSingleItem();
            parsed.ReferenceParameters[0].LocalName.ShouldBe("PatientAffinity");
            parsed.ReferenceParameters[0].InnerText.ShouldBe("home-1.2.3");
        }
        [TestCase(true)]
        [TestCase(false)]
        public void StxSoapFaultSerializer_RoundTripsSoap11AndSoap12TypedFaultDetail(bool soap12)
        {
            MessageVersion version = soap12 ? MessageVersion.Soap12WSAddressing10 : MessageVersion.Soap11;
            var detail = new ClinicalFaultDetail { ErrorCode = "E_TIMEOUT", Message = "Downstream timed out", RetryAfterSeconds = 15 };

            using Message faultMsg = CoreXmlSoapFaultSerializer.CreateFaultMessage(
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
            wireXml.ShouldContain(soap12 ? "Detail>" : "<detail",Case.Sensitive);
            wireXml.ShouldContain("E_TIMEOUT",Case.Sensitive);

            ms.Position = 0;
            using XmlDictionaryReader reader = XmlDictionaryReader.CreateTextReader(ms, XmlDictionaryReaderQuotas.Max);
            using Message received = Message.CreateMessage(reader, int.MaxValue, version);
            received.IsFault.ShouldBeTrue();

            MessageFault messageFault = MessageFault.CreateFault(received, int.MaxValue);
            CoreXmlSoapFaultSerializer.TryReadFaultDetail(messageFault, out ClinicalFaultDetail roundTripped, useDataContract: true).ShouldBeTrue();
            roundTripped.ErrorCode.ShouldBe("E_TIMEOUT");
            roundTripped.Message.ShouldBe("Downstream timed out");
            roundTripped.RetryAfterSeconds.ShouldBe(15);
        }

        [Test]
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
            resp11.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
            string body11 = await resp11.Content.ReadAsStringAsync();
            body11.ShouldContain("<detail",Case.Sensitive);
            body11.ShouldContain("E_PATIENT_LOCKED",Case.Sensitive);
            body11.ShouldContain("Record locked: pat-99",Case.Sensitive);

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
            resp12.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
            string body12 = await resp12.Content.ReadAsStringAsync();
            body12.ShouldContain("<Detail",Case.Sensitive);
            body12.ShouldContain("X_INVALID_QUERY",Case.Sensitive);
            body12.ShouldContain("Bad filter: bad-code",Case.Sensitive);
        }

        [Test]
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
            reader.LocalName.ShouldBe("CustomEndpoint");
            reader.NamespaceURI.ShouldBe("urn:example:custom");

            WsAddressingEndpointReference parsed = WsAddressingEndpointReference.ReadFrom(reader);
            parsed.Address.ShouldBe("https://service.example.invalid/endpoint");
            parsed.ReferenceParameters.ShouldHaveSingleItem();
            parsed.ReferenceParameters[0].LocalName.ShouldBe("Tenant");
            parsed.ReferenceParameters[0].NamespaceURI.ShouldBe("urn:example:routing");
            parsed.ReferenceParameters[0].GetAttribute("tier", "urn:example:attr").ShouldBe("gold");
            XmlElement parsedChild = parsed.ReferenceParameters[0].FirstChild.ShouldBeOfType<XmlElement>();
            parsedChild.LocalName.ShouldBe("Region");
            parsedChild.NamespaceURI.ShouldBe(string.Empty);
            parsedChild.InnerText.ShouldBe("us-east");
            parsed.Metadata.ShouldHaveSingleItem();
            parsed.Metadata[0].LocalName.ShouldBe("Policy");
            parsed.Metadata[0].NamespaceURI.ShouldBe("urn:example:meta");
            parsed.Metadata[0].InnerText.ShouldBe("strict");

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
            parsedContents.Address.ShouldBe("https://service.example.invalid/endpoint");
            parsedContents.ReferenceParameters.ShouldHaveSingleItem();
            parsedContents.ReferenceParameters[0].GetAttribute("tier", "urn:example:attr").ShouldBe("gold");
            parsedContents.Metadata.ShouldHaveSingleItem();
            parsedContents.Metadata[0].InnerText.ShouldBe("strict");
        }
    }
}
