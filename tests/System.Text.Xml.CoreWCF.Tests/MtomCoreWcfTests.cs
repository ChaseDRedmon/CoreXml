// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Xml.Mtom;
using System.Text.Xml.Serialization;
using System.Threading.Tasks;
using System.Xml;
using global::CoreWCF.Channels;
using global::CoreWCF.Configuration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace System.Text.Xml.CoreWCF.Tests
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
        [UseSystemTextXml]
        [global::CoreWCF.OperationContract(
            Action = "urn:ihe:iti:2007:ProvideAndRegisterDocumentSet-b",
            ReplyAction = "urn:ihe:iti:2007:ProvideAndRegisterDocumentSet-bResponse")]
        XdsMtomRetrieveResponse ProvideAndEchoReflection(XdsMtomProvideRequest request);

        [UseSystemTextXml(typeof(CoreWcfMtomXmlContext))]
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
                })
                .ConfigureLogging(logging => logging.ClearProviders())
                .ConfigureServices(services => services.AddServiceModelServices())
                .Configure(app => app.UseServiceModel(builder =>
                {
                    builder.AddService<XdsMtomService>();
                    var mtom12 = new StxMtomMessageEncodingBindingElement(MessageVersion.Soap12WSAddressing10, Encoding.UTF8)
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

        [Theory]
        [InlineData("urn:ihe:iti:2007:ProvideAndRegisterDocumentSet-b", "ProvideAndEchoReflection", 10 * 1024 * 1024 + 99)]
        [InlineData("urn:ihe:iti:2007:ProvideAndRegisterDocumentSet-b-Gen", "ProvideAndEchoGenerated", 2 * 1024 * 1024 + 37)]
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
                Assert.Fail($"Expected 200 OK, got {(int)response.StatusCode}: {(idx >= 0 ? errBody[idx..] : errBody)}");
            }

            string respCt = response.Content.Headers.ContentType!.ToString();
            Assert.True(XmlMtomPackageReader.IsMtomContentType(respCt), $"Expected MTOM multipart/related response, got '{respCt}'");

            using Stream respStream = await response.Content.ReadAsStreamAsync();
            using XmlMtomPackageReader respPkg = await XmlMtomPackageReader.ReadAsync(
                respStream,
                respCt,
                new XmlXopLimits { MaxInMemoryPartBytes = 256 * 1024, MaxPartBytes = 32 * 1024 * 1024 });

            string respRootXml = Encoding.UTF8.GetString(respPkg.RootXmlBytes.Span);
            Assert.Contains("<xop:Include", respRootXml, StringComparison.Ordinal);
            Assert.Contains(expectedHash, respRootXml, StringComparison.Ordinal);

            string attCid = Assert.Single(respPkg.AttachmentContentIds);
            Assert.True(respPkg.Resolver.TryOpenAttachment(attCid, out Stream echoedStream));
            using (echoedStream)
            {
                byte[] echoedHash = await SHA256.HashDataAsync(echoedStream);
                Assert.Equal(expectedHash, Convert.ToHexString(echoedHash));
            }
        }

        [Fact]
        public void MtomEncoder_WriteMessage_EnforcesMaxMessageSize_AndEmitsRfc2392CidHref()
        {
            var bindingElement = new StxMtomMessageEncodingBindingElement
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

            Assert.Throws<global::CoreWCF.QuotaExceededException>(() =>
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
            Assert.Contains("href=\"cid:", wireText, StringComparison.Ordinal);
            Assert.Contains("@system.text.xml\"", wireText, StringComparison.Ordinal);
            Assert.DoesNotContain("%40system.text.xml", wireText, StringComparison.Ordinal);

            using Message parsed = encoder.ReadMessage(wire, bufferManager, encoder.ContentType);
            Assert.NotNull(parsed);

            // 3. MaxRootXmlBytes overflow (< maxMessageSize) propagates XmlProcessingException instead of mislabeling as maxMessageSize.
            var tightRootBinding = new StxMtomMessageEncodingBindingElement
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
            Assert.Throws<XmlProcessingException>(() =>
                tightRootEncoder.WriteMessage(rootMsg, maxMessageSize: 64 * 1024, bufferManager, messageOffset: 0));
        }

        [Fact]
        public async Task ReadMessageAsync_NonMtomPayloadExceedingMaxRootXmlBytes_ThrowsQuotaExceeded()
        {
            var binding = new StxMtomMessageEncodingBindingElement(MessageVersion.Soap12WSAddressing10, Encoding.UTF8)
            {
                Limits = new XmlXopLimits { MaxRootXmlBytes = 128 },
            };
            MessageEncoder encoder = binding.CreateMessageEncoderFactory().Encoder;

            byte[] oversized = Encoding.UTF8.GetBytes(
                "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\"><s:Body>" +
                new string('x', 512) +
                "</s:Body></s:Envelope>");

            using var seekable = new MemoryStream(oversized, writable: false);
            await Assert.ThrowsAsync<global::CoreWCF.QuotaExceededException>(() =>
                encoder.ReadMessageAsync(seekable, maxSizeOfHeaders: 4096, contentType: "application/soap+xml; charset=utf-8"));

            using var nonSeekable = new NonSeekableReadStream(oversized);
            await Assert.ThrowsAsync<global::CoreWCF.QuotaExceededException>(() =>
                encoder.ReadMessageAsync(nonSeekable, maxSizeOfHeaders: 4096, contentType: "application/soap+xml; charset=utf-8"));
        }

        [Fact]
        public async Task MtomEncoder_UsesFreshCsprngBoundaryPerMessage_AndProtectsAgainstBoundaryInjection()
        {
            var bindingElement = new StxMtomMessageEncodingBindingElement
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
            Assert.NotEqual(boundary1, boundary2, StringComparer.Ordinal);

            // Attempt to inject boundary1 into payload2: must still round-trip cleanly as a single part under boundary2!
            byte[] payload2 = Encoding.UTF8.GetBytes($"x\r\n--{boundary1}\r\nContent-ID: <evil@x>\r\n\r\nFORGED\r\n--{boundary1}--\r\n--{boundary2}--\r\n");
            using var ms2 = new MemoryStream();
            using (Message msg2 = Message.CreateMessage(MessageVersion.Soap12WSAddressing10, "urn:test", new RawBinaryBodyWriter(payload2)))
                await encoder.WriteMessageAsync(msg2, ms2);

            ms1.Position = 0;
            using (XmlMtomPackageReader r1 = XmlMtomPackageReader.Read(ms1, ct1))
            {
                Assert.Single(r1.AttachmentContentIds);
            }

            ms2.Position = 0;
            using (XmlMtomPackageReader r2 = XmlMtomPackageReader.Read(ms2, ct2))
            {
                string cid = Assert.Single(r2.AttachmentContentIds);
                Assert.True(r2.Resolver.TryOpenAttachment(cid, out Stream s));
                using (s)
                using (var decoded = new MemoryStream())
                {
                    await s.CopyToAsync(decoded);
                    Assert.Equal(payload2, decoded.ToArray());
                }
            }

            // Verify sync WriteMessage produces distinct boundaries across sequential calls too.
            using Message syncMsg1 = Message.CreateMessage(MessageVersion.Soap12WSAddressing10, "urn:test", new RawBinaryBodyWriter(payload1));
            using Message syncMsg2 = Message.CreateMessage(MessageVersion.Soap12WSAddressing10, "urn:test", new RawBinaryBodyWriter(payload1));
            ArraySegment<byte> wire1 = encoder.WriteMessage(syncMsg1, 64 * 1024, bufferManager, 0);
            string syncCt1 = encoder.ContentType;
            ArraySegment<byte> wire2 = encoder.WriteMessage(syncMsg2, 64 * 1024, bufferManager, 0);
            string syncCt2 = encoder.ContentType;
            Assert.NotEqual(ExtractBoundary(syncCt1), ExtractBoundary(syncCt2), StringComparer.Ordinal);
            using Message parsed1 = encoder.ReadMessage(wire1, bufferManager, syncCt1);
            using Message parsed2 = encoder.ReadMessage(wire2, bufferManager, syncCt2);
            Assert.NotNull(parsed1);
            Assert.NotNull(parsed2);
        }

        [Fact]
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
                Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
                string respCt = resp.Content.Headers.ContentType!.ToString();
                using Stream respStream = await resp.Content.ReadAsStreamAsync();
                using XmlMtomPackageReader respPkg = await XmlMtomPackageReader.ReadAsync(respStream, respCt);
                Assert.Contains(expectedHash, Encoding.UTF8.GetString(respPkg.RootXmlBytes.Span), StringComparison.Ordinal);
                return ExtractBoundary(respCt);
            }

            string b1 = await SendAndReadBoundaryAsync();
            string b2 = await SendAndReadBoundaryAsync();
            Assert.NotEqual(b1, b2, StringComparer.Ordinal);
        }

        private static string ExtractBoundary(string contentType)
        {
            const string key = "boundary=\"";
            int start = contentType.IndexOf(key, StringComparison.OrdinalIgnoreCase);
            Assert.True(start >= 0, $"Missing boundary in '{contentType}'");
            start += key.Length;
            int end = contentType.IndexOf('"', start);
            Assert.True(end > start, $"Unterminated boundary in '{contentType}'");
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
