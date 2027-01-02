// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Net;
using System.Security.Cryptography;
using System.Text;
using CoreXml.Mtom;
using CoreXml.Serialization;
using System.Xml;
using global::CoreWCF.Channels;
using global::CoreWCF.Configuration;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.CoreWCF.Tests
{
    [XmlRoot("Document", Namespace = "urn:ihe:iti:xds-b:2007")]
    public sealed class XdsMtomDocument
    {
        [XmlAttribute("id")]
        public string Id { get; set; }

        [XmlText]
        public Stream Content { get; set; }
    }

    [XmlRoot("ProvideAndRegisterDocumentSetRequest", Namespace = "urn:ihe:iti:xds-b:2007")]
    public sealed class XdsMtomProvideRequest
    {
        public string SubmissionSetId { get; set; }
        public XdsMtomDocument Document { get; set; }
    }

    [XmlRoot("RetrieveDocumentSetResponse", Namespace = "urn:ihe:iti:xds-b:2007")]
    public sealed class XdsMtomRetrieveResponse
    {
        public string Status { get; set; }
        public string Sha256Hex { get; set; }
        public long ByteLength { get; set; }
        public XdsMtomDocument Document { get; set; }
    }

    [XmlSerializable(typeof(XdsMtomProvideRequest))]
    [XmlSerializable(typeof(XdsMtomRetrieveResponse))]
    [XmlSerializable(typeof(XdsMtomDocument))]
    public partial class CoreWcfMtomXmlContext : XmlSerializerContext;

    [global::CoreWCF.ServiceContract(Namespace = "urn:ihe:iti:xds-b:2007")]
    [global::CoreWCF.XmlSerializerFormat]
    public interface IXdsMtomService
    {
        [UseCoreXml]
        [global::CoreWCF.OperationContract(
            Action = "urn:ihe:iti:2007:ProvideAndRegisterDocumentSet-b",
            ReplyAction = "urn:ihe:iti:2007:ProvideAndRegisterDocumentSet-bResponse")]
        XdsMtomRetrieveResponse ProvideAndEchoReflection(XdsMtomProvideRequest request);

        [UseCoreXml(typeof(CoreWcfMtomXmlContext))]
        [global::CoreWCF.OperationContract(
            Action = "urn:ihe:iti:2007:ProvideAndRegisterDocumentSet-b-Gen",
            ReplyAction = "urn:ihe:iti:2007:ProvideAndRegisterDocumentSet-b-GenResponse")]
        XdsMtomRetrieveResponse ProvideAndEchoGenerated(XdsMtomProvideRequest request);
    }

    [global::CoreWCF.ServiceBehavior(IncludeExceptionDetailInFaults = true)]
    public sealed class XdsMtomService : IXdsMtomService
    {
        public XdsMtomRetrieveResponse ProvideAndEchoReflection(XdsMtomProvideRequest request) => Process(request);
        public XdsMtomRetrieveResponse ProvideAndEchoGenerated(XdsMtomProvideRequest request) => Process(request);

        private static XdsMtomRetrieveResponse Process(XdsMtomProvideRequest request)
        {
            using Stream incoming = request.Document.Content;
            using var ms = new MemoryStream();
            incoming.CopyTo(ms);
            byte[] bytes = ms.ToArray();
            string hashHex = Convert.ToHexString(SHA256.HashData(bytes));
            return new XdsMtomRetrieveResponse
            {
                Status = "urn:oasis:names:tc:ebxml-regrep:ResponseStatusType:Success",
                Sha256Hex = hashHex,
                ByteLength = bytes.LongLength,
                Document = new XdsMtomDocument
                {
                    Id = request.Document.Id,
                    Content = new MemoryStream(bytes, writable: false)
                }
            };
        }
    }

    [NonParallelizable]
    public sealed class MtomCoreWcfTests : IDisposable
    {
        private readonly IWebHost _host;
        private readonly string _baseAddress;

        public MtomCoreWcfTests()
        {
            _host = new WebHostBuilder()
                .UseKestrel(options =>
                {
                    options.Listen(IPAddress.Loopback, 0);
                    options.Limits.MaxRequestBodySize = 64 * 1024 * 1024;
                    // CoreWCF 1.9.2 wraps TransferMode.Streamed responses in BufferedStream and calls
                    // synchronous Close() -> HttpResponseStream.Flush() in HttpOutput.CloseAsync().
                    options.AllowSynchronousIO = true;
                })
                .ConfigureLogging(logging => logging.ClearProviders())
                .ConfigureServices(services => services.AddServiceModelServices())
                .Configure(app => app.UseServiceModel(builder =>
                {
                    builder.AddService<XdsMtomService>();
                    var mtom12 = new CoreXmlMtomMessageEncodingBindingElement(MessageVersion.Soap12WSAddressing10, Encoding.UTF8)
                    {
                        MtomThresholdBytes = 256,
                        Limits = new XmlXopLimits
                        {
                            MaxInMemoryPartBytes = 256 * 1024,
                            MaxPartBytes = 32 * 1024 * 1024,
                            MaxTotalAttachmentBytes = 64 * 1024 * 1024
                        }
                    };
                    var http12 = new HttpTransportBindingElement
                    {
                        TransferMode = global::CoreWCF.TransferMode.Streamed,
                        MaxReceivedMessageSize = 64 * 1024 * 1024
                    };
                    builder.AddServiceEndpoint<XdsMtomService, IXdsMtomService>(
                        new CustomBinding(mtom12, http12), "/xds/mtom12");
                }))
                .Build();
            _host.Start();
            _baseAddress = _host.ServerFeatures.Get<IServerAddressesFeature>().Addresses.Single();
        }

        public void Dispose() => _host.Dispose();
        [TestCase("urn:ihe:iti:2007:ProvideAndRegisterDocumentSet-b","ProvideAndEchoReflection",10 * 1024 * 1024 + 99)]
        [TestCase("urn:ihe:iti:2007:ProvideAndRegisterDocumentSet-b-Gen","ProvideAndEchoGenerated",2 * 1024 * 1024 + 37)]
        public async Task CoreWcf_Soap12_MTOM_streams_multi_megabyte_Xds_document_without_base64_bloat(
            string action,
            string operationElement,
            int payloadSize)
        {
            byte[] payload = new byte[payloadSize];
            for (int i = 0; i < payload.Length; i++)
                payload[i] = unchecked((byte)((i * 17 + 5) & 0xFF));
            string expectedHash = Convert.ToHexString(SHA256.HashData(payload));

            // Build streaming MTOM SOAP 1.2 request envelope using XmlMtomPackageWriter
            using var reqWire = new MemoryStream();
            string reqContentType;
            using (var pkg = new XmlMtomPackageWriter(reqWire, startInfo: "application/soap+xml", leaveOpen: true))
            {
                string cid = pkg.RegisterAttachment(new MemoryStream(payload, writable: false), "application/octet-stream");
                string soapXml =
                    "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
                    "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:a=\"http://www.w3.org/2005/08/addressing\">" +
                    "<s:Header>" +
                    $"<a:Action s:mustUnderstand=\"1\">{action}</a:Action>" +
                    $"<a:To s:mustUnderstand=\"1\">{_baseAddress}/xds/mtom12</a:To>" +
                    "</s:Header>" +
                    "<s:Body>" +
                    $"<{operationElement} xmlns=\"urn:ihe:iti:xds-b:2007\">" +
                    "<request>" +
                    "<SubmissionSetId>SUB-MTOM-1</SubmissionSetId>" +
                    "<Document id=\"urn:uuid:doc-large\">\n  " +
                    $"<xop:Include xmlns:xop=\"http://www.w3.org/2004/08/xop/include\" href=\"cid:{cid}\" />\n" +
                    "</Document>" +
                    "</request>" +
                    $"</{operationElement}>" +
                    "</s:Body></s:Envelope>";

                using (Stream root = pkg.OpenRootXmlStream())
                {
                    byte[] soapBytes = Encoding.UTF8.GetBytes(soapXml);
                    root.Write(soapBytes, 0, soapBytes.Length);
                }
                pkg.Complete();
                reqContentType = pkg.ContentTypeHeader;
            }

            using var client = new HttpClient { BaseAddress = new Uri(_baseAddress), Timeout = TimeSpan.FromSeconds(60) };
            using var content = new ByteArrayContent(reqWire.ToArray());
            content.Headers.TryAddWithoutValidation("Content-Type", reqContentType);
            using var requestMsg = new HttpRequestMessage(HttpMethod.Post, "/xds/mtom12") { Content = content };
            requestMsg.Headers.TryAddWithoutValidation("MIME-Version", "1.0");

            using HttpResponseMessage response = await client.SendAsync(requestMsg);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                string errBody = await response.Content.ReadAsStringAsync();
                int idx = errBody.IndexOf("<s:Fault>", StringComparison.Ordinal);
                NUnit.Framework.Assert.Fail($"Expected 200 OK, got {(int)response.StatusCode}: {(idx >= 0 ? errBody[idx..] : errBody)}");
            }

            string respCt = response.Content.Headers.ContentType!.ToString();
            XmlMtomPackageReader.IsMtomContentType(respCt).ShouldBeTrue($"Expected MTOM multipart/related response, got '{respCt}'");

            using Stream respStream = await response.Content.ReadAsStreamAsync();
            using XmlMtomPackageReader respPkg = await XmlMtomPackageReader.ReadAsync(
                respStream,
                respCt,
                new XmlXopLimits { MaxInMemoryPartBytes = 256 * 1024, MaxPartBytes = 32 * 1024 * 1024 });

            string respRootXml = Encoding.UTF8.GetString(respPkg.RootXmlBytes.Span);
            respRootXml.ShouldContain("<xop:Include",Case.Sensitive);
            respRootXml.ShouldContain(expectedHash,Case.Sensitive);

            string attCid = respPkg.AttachmentContentIds.ShouldHaveSingleItem();
            respPkg.Resolver.TryOpenAttachment(attCid, out Stream echoedStream).ShouldBeTrue();
            using (echoedStream)
            {
                byte[] echoedHash = await SHA256.HashDataAsync(echoedStream);
                Convert.ToHexString(echoedHash).ShouldBe(expectedHash);
            }
        }

        [Test]
        public void MtomEncoder_WriteMessage_EnforcesMaxMessageSize_AndEmitsRfc2392CidHref()
        {
            var bindingElement = new CoreXmlMtomMessageEncodingBindingElement
            {
                MessageVersion = MessageVersion.Soap12WSAddressing10,
                MtomThresholdBytes = 64,
            };
            MessageEncoder encoder = bindingElement.CreateMessageEncoderFactory().Encoder;
            var bufferManager = BufferManager.CreateBufferManager(1024 * 1024, 512 * 1024);

            // 1. Oversized sync WriteMessage fails closed with QuotaExceededException via BoundedWriteStream.
            byte[] largePayload = new byte[4096];
            Array.Fill(largePayload, (byte)0x5A);
            using Message bigMsg = Message.CreateMessage(
                MessageVersion.Soap12WSAddressing10,
                "urn:test",
                new RawBinaryBodyWriter(largePayload));

            ShouldlyTestExtensions.ShouldThrowExact<global::CoreWCF.QuotaExceededException>(() =>
                encoder.WriteMessage(bigMsg, maxMessageSize: 512, bufferManager, messageOffset: 0));

            // 2. Normal sync WriteMessage + ReadMessage round-trip uses RFC 2392 cid: href (unencoded '@').
            byte[] smallPayload = new byte[256];
            Array.Fill(smallPayload, (byte)0xAB);
            using Message okMsg = Message.CreateMessage(
                MessageVersion.Soap12WSAddressing10,
                "urn:test",
                new RawBinaryBodyWriter(smallPayload));

            ArraySegment<byte> wire = encoder.WriteMessage(okMsg, maxMessageSize: 64 * 1024, bufferManager, messageOffset: 0);
            string wireText = Encoding.UTF8.GetString(wire.Array!, wire.Offset, wire.Count);
            wireText.ShouldContain("href=\"cid:",Case.Sensitive);
            wireText.ShouldContain("@corexml\"",Case.Sensitive);
            wireText.ShouldNotContain("%40corexml",Case.Sensitive);

            using Message parsed = encoder.ReadMessage(wire, bufferManager, encoder.ContentType);
            parsed.ShouldNotBeNull();

            // 3. MaxRootXmlBytes overflow (< maxMessageSize) propagates XmlProcessingException instead of mislabeling as maxMessageSize.
            var tightRootBinding = new CoreXmlMtomMessageEncodingBindingElement
            {
                MessageVersion = MessageVersion.Soap12WSAddressing10,
                MtomThresholdBytes = 64,
                Limits = new XmlXopLimits { MaxRootXmlBytes = 64 },
            };
            MessageEncoder tightRootEncoder = tightRootBinding.CreateMessageEncoderFactory().Encoder;
            using Message rootMsg = Message.CreateMessage(
                MessageVersion.Soap12WSAddressing10,
                "urn:test",
                new RawBinaryBodyWriter(smallPayload));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
                tightRootEncoder.WriteMessage(rootMsg, maxMessageSize: 64 * 1024, bufferManager, messageOffset: 0));
        }

        [Test]
        public async Task ReadMessageAsync_NonMtomPayloadExceedingMaxRootXmlBytes_ThrowsQuotaExceeded()
        {
            var binding = new CoreXmlMtomMessageEncodingBindingElement(MessageVersion.Soap12WSAddressing10, Encoding.UTF8)
            {
                Limits = new XmlXopLimits { MaxRootXmlBytes = 128 },
            };
            MessageEncoder encoder = binding.CreateMessageEncoderFactory().Encoder;

            byte[] oversized = Encoding.UTF8.GetBytes(
                "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\"><s:Body>" +
                new string('x', 512) +
                "</s:Body></s:Envelope>");

            using var seekable = new MemoryStream(oversized, writable: false);
            await ShouldlyTestExtensions.ShouldThrowExactAsync<global::CoreWCF.QuotaExceededException>(() =>
                encoder.ReadMessageAsync(seekable, maxSizeOfHeaders: 4096, contentType: "application/soap+xml; charset=utf-8"));

            using var nonSeekable = new NonSeekableReadStream(oversized);
            await ShouldlyTestExtensions.ShouldThrowExactAsync<global::CoreWCF.QuotaExceededException>(() =>
                encoder.ReadMessageAsync(nonSeekable, maxSizeOfHeaders: 4096, contentType: "application/soap+xml; charset=utf-8"));
        }

        [Test]
        public async Task MtomEncoder_UsesFreshCsprngBoundaryPerMessage_AndProtectsAgainstBoundaryInjection()
        {
            var bindingElement = new CoreXmlMtomMessageEncodingBindingElement
            {
                MessageVersion = MessageVersion.Soap12WSAddressing10,
                MtomThresholdBytes = 32,
            };
            MessageEncoder encoder = bindingElement.CreateMessageEncoderFactory().Encoder;
            var bufferManager = BufferManager.CreateBufferManager(1024 * 1024, 512 * 1024);

            byte[] payload1 = new byte[128];
            Array.Fill(payload1, (byte)0x33);

            string ct1 = encoder.ContentType;
            using var ms1 = new MemoryStream();
            using (Message msg1 = Message.CreateMessage(MessageVersion.Soap12WSAddressing10, "urn:test", new RawBinaryBodyWriter(payload1)))
                await encoder.WriteMessageAsync(msg1, ms1);

            string ct2 = encoder.ContentType;
            string boundary1 = ExtractBoundary(ct1);
            string boundary2 = ExtractBoundary(ct2);
            Assert.That(boundary2, Is.Not.EqualTo(boundary1));

            // Attempt to inject boundary1 into payload2: must still round-trip cleanly as a single part under boundary2!
            byte[] payload2 = Encoding.UTF8.GetBytes($"x\r\n--{boundary1}\r\nContent-ID: <evil@x>\r\n\r\nFORGED\r\n--{boundary1}--\r\n--{boundary2}--\r\n");
            using var ms2 = new MemoryStream();
            using (Message msg2 = Message.CreateMessage(MessageVersion.Soap12WSAddressing10, "urn:test", new RawBinaryBodyWriter(payload2)))
                await encoder.WriteMessageAsync(msg2, ms2);

            ms1.Position = 0;
            using (XmlMtomPackageReader r1 = XmlMtomPackageReader.Read(ms1, ct1))
            {
                r1.AttachmentContentIds.ShouldHaveSingleItem();
            }

            ms2.Position = 0;
            using (XmlMtomPackageReader r2 = XmlMtomPackageReader.Read(ms2, ct2))
            {
                string cid = r2.AttachmentContentIds.ShouldHaveSingleItem();
                r2.Resolver.TryOpenAttachment(cid, out Stream s).ShouldBeTrue();
                using (s)
                using (var decoded = new MemoryStream())
                {
                    await s.CopyToAsync(decoded);
                    decoded.ToArray().ShouldBe(payload2);
                }
            }

            // Verify sync WriteMessage produces distinct boundaries across sequential calls too.
            using Message syncMsg1 = Message.CreateMessage(MessageVersion.Soap12WSAddressing10, "urn:test", new RawBinaryBodyWriter(payload1));
            using Message syncMsg2 = Message.CreateMessage(MessageVersion.Soap12WSAddressing10, "urn:test", new RawBinaryBodyWriter(payload1));
            ArraySegment<byte> wire1 = encoder.WriteMessage(syncMsg1, 64 * 1024, bufferManager, 0);
            string syncCt1 = encoder.ContentType;
            ArraySegment<byte> wire2 = encoder.WriteMessage(syncMsg2, 64 * 1024, bufferManager, 0);
            string syncCt2 = encoder.ContentType;
            Assert.That(ExtractBoundary(syncCt2), Is.Not.EqualTo(ExtractBoundary(syncCt1)));
            using Message parsed1 = encoder.ReadMessage(wire1, bufferManager, syncCt1);
            using Message parsed2 = encoder.ReadMessage(wire2, bufferManager, syncCt2);
            parsed1.ShouldNotBeNull();
            parsed2.ShouldNotBeNull();
        }

        [Test]
        public async Task CoreWcf_Soap12_MTOM_HttpResponsesUseFreshBoundariesAcrossRequests()
        {
            byte[] payload = new byte[1024];
            Array.Fill(payload, (byte)0x55);
            string expectedHash = Convert.ToHexString(SHA256.HashData(payload));
            using var client = new HttpClient { BaseAddress = new Uri(_baseAddress), Timeout = TimeSpan.FromSeconds(30) };

            async Task<string> SendAndReadBoundaryAsync()
            {
                using var reqWire = new MemoryStream();
                string reqCt;
                using (var pkg = new XmlMtomPackageWriter(reqWire, startInfo: "application/soap+xml", leaveOpen: true))
                {
                    string cid = pkg.RegisterAttachment(payload, "application/octet-stream");
                    string soapXml =
                        "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
                        "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:a=\"http://www.w3.org/2005/08/addressing\">" +
                        "<s:Header><a:Action s:mustUnderstand=\"1\">urn:ihe:iti:2007:ProvideAndRegisterDocumentSet-b</a:Action>" +
                        $"<a:To s:mustUnderstand=\"1\">{_baseAddress}/xds/mtom12</a:To></s:Header>" +
                        "<s:Body><ProvideAndEchoReflection xmlns=\"urn:ihe:iti:xds-b:2007\"><request>" +
                        "<SubmissionSetId>SUB-BOUNDARY</SubmissionSetId>" +
                        $"<Document id=\"urn:uuid:doc-b\"><xop:Include xmlns:xop=\"http://www.w3.org/2004/08/xop/include\" href=\"cid:{cid}\"/></Document>" +
                        "</request></ProvideAndEchoReflection></s:Body></s:Envelope>";
                    using (Stream root = pkg.OpenRootXmlStream())
                    {
                        byte[] soapBytes = Encoding.UTF8.GetBytes(soapXml);
                        root.Write(soapBytes, 0, soapBytes.Length);
                    }
                    pkg.Complete();
                    reqCt = pkg.ContentTypeHeader;
                }

                using var content = new ByteArrayContent(reqWire.ToArray());
                content.Headers.TryAddWithoutValidation("Content-Type", reqCt);
                using HttpResponseMessage resp = await client.PostAsync("/xds/mtom12", content);
                resp.StatusCode.ShouldBe(HttpStatusCode.OK);
                string respCt = resp.Content.Headers.ContentType!.ToString();
                byte[] respBytes = await resp.Content.ReadAsByteArrayAsync();
                using var respStream = new MemoryStream(respBytes, writable: false);
                using XmlMtomPackageReader respPkg = await XmlMtomPackageReader.ReadAsync(respStream, respCt);
                Encoding.UTF8.GetString(respPkg.RootXmlBytes.Span).ShouldContain(expectedHash,Case.Sensitive);
                return ExtractBoundary(respCt);
            }

            string b1 = await SendAndReadBoundaryAsync();
            string b2 = await SendAndReadBoundaryAsync();
            Assert.That(b2, Is.Not.EqualTo(b1));
        }

        private static string ExtractBoundary(string contentType)
        {
            const string key = "boundary=\"";
            int start = contentType.IndexOf(key, StringComparison.OrdinalIgnoreCase);
            (start >= 0).ShouldBeTrue($"Missing boundary in '{contentType}'");
            start += key.Length;
            int end = contentType.IndexOf('"', start);
            (end > start).ShouldBeTrue($"Unterminated boundary in '{contentType}'");
            return contentType[start..end];
        }

        private sealed class NonSeekableReadStream(byte[] data) : Stream
        {
            private int _pos;
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count)
            {
                int n = Math.Min(count, data.Length - _pos);
                Buffer.BlockCopy(data, _pos, buffer, offset, n);
                _pos += n;
                return n;
            }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }

        private sealed class RawBinaryBodyWriter(byte[] data) : BodyWriter(isBuffered: true)
        {
            protected override void OnWriteBodyContents(XmlDictionaryWriter writer)
            {
                writer.WriteStartElement("Payload", "urn:test");
                writer.WriteBase64(data, 0, data.Length);
                writer.WriteEndElement();
            }
        }
    }
}
