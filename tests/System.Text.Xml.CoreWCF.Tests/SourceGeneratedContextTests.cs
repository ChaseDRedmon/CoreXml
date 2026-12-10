// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Buffers;
using System.IO;
using System.Linq;
using System.Net;
using System.ServiceModel;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using global::CoreWCF.Configuration;
using global::CoreWCF.Description;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace System.Text.Xml.CoreWCF.Tests
{
    public class GenWcfHeaderPayload
    {
        public string Token { get; set; }
        public int ScopeId { get; set; }
    }

    [XmlSerializable(typeof(SimpleComplex))]
    [XmlSerializable(typeof(AllPrimitives))]
    [XmlSerializable(typeof(NestedComplex))]
    [XmlSerializable(typeof(GenWcfHeaderPayload))]
    public partial class CoreWcfTestXmlContext : XmlSerializerContext
    {
    }

    namespace Server
    {
        [global::CoreWCF.MessageContract]
        public class GenHeaderRequest
        {
            [global::CoreWCF.MessageBodyMember] public SimpleComplex Body { get; set; }
            [global::CoreWCF.MessageHeader(Name = "Auth", Namespace = "http://gen.example.org/hdr")] public GenWcfHeaderPayload Auth { get; set; }
        }

        [global::CoreWCF.MessageContract]
        public class GenHeaderResponse
        {
            [global::CoreWCF.MessageBodyMember] public SimpleComplex Body { get; set; }
            [global::CoreWCF.MessageHeader(Name = "AuthReply", Namespace = "http://gen.example.org/hdr")] public GenWcfHeaderPayload AuthReply { get; set; }
        }

        [global::CoreWCF.ServiceContract(Namespace = "http://tempuri.org/")]
        [global::CoreWCF.XmlSerializerFormat]
        public interface ISourceGenService
        {
            [UseSystemTextXml(typeof(CoreWcfTestXmlContext))]
            [global::CoreWCF.OperationContract]
            SimpleComplex EchoSimple(SimpleComplex value);

            [UseSystemTextXml(SerializerContextType = typeof(CoreWcfTestXmlContext))]
            [global::CoreWCF.OperationContract]
            NestedComplex EchoNested(NestedComplex value);

            [UseSystemTextXml(typeof(CoreWcfTestXmlContext))]
            [global::CoreWCF.OperationContract]
            AllPrimitives EchoAllPrimitives(AllPrimitives value);

            [UseSystemTextXml(typeof(CoreWcfTestXmlContext))]
            [global::CoreWCF.OperationContract]
            GenHeaderResponse EchoWithComplexHeader(GenHeaderRequest request);
        }

        public class SourceGenService : ISourceGenService
        {
            public SimpleComplex EchoSimple(SimpleComplex value) => value;
            public NestedComplex EchoNested(NestedComplex value) => value;
            public AllPrimitives EchoAllPrimitives(AllPrimitives value) => value;
            public GenHeaderResponse EchoWithComplexHeader(GenHeaderRequest request) =>
                new GenHeaderResponse { Body = request.Body, AuthReply = request.Auth };
        }
    }

    namespace Client
    {
        [System.ServiceModel.MessageContract]
        public class GenHeaderRequest
        {
            [System.ServiceModel.MessageBodyMember] public SimpleComplex Body { get; set; }
            [System.ServiceModel.MessageHeader(Name = "Auth", Namespace = "http://gen.example.org/hdr")] public GenWcfHeaderPayload Auth { get; set; }
        }

        [System.ServiceModel.MessageContract]
        public class GenHeaderResponse
        {
            [System.ServiceModel.MessageBodyMember] public SimpleComplex Body { get; set; }
            [System.ServiceModel.MessageHeader(Name = "AuthReply", Namespace = "http://gen.example.org/hdr")] public GenWcfHeaderPayload AuthReply { get; set; }
        }

        [System.ServiceModel.ServiceContract(Namespace = "http://tempuri.org/")]
        [System.ServiceModel.XmlSerializerFormat]
        public interface ISourceGenService
        {
            [System.ServiceModel.OperationContract]
            SimpleComplex EchoSimple(SimpleComplex value);

            [System.ServiceModel.OperationContract]
            NestedComplex EchoNested(NestedComplex value);

            [System.ServiceModel.OperationContract]
            AllPrimitives EchoAllPrimitives(AllPrimitives value);

            [System.ServiceModel.OperationContract]
            GenHeaderResponse EchoWithComplexHeader(GenHeaderRequest request);
        }
    }

    public sealed class SourceGeneratedContextTests : IDisposable
    {
        private readonly IWebHost _host;
        private readonly ChannelFactory<Client.ISourceGenService> _factory;
        private readonly Client.ISourceGenService _client;

        public SourceGeneratedContextTests()
        {
            _host = new WebHostBuilder()
                .UseKestrel(options => options.Listen(IPAddress.Loopback, 0))
                .UseStartup<SourceGenStartup>()
                .Build();
            _host.Start();

            string baseAddress = _host.ServerFeatures.Get<IServerAddressesFeature>().Addresses.First();
            _factory = new ChannelFactory<Client.ISourceGenService>(
                new BasicHttpBinding(),
                new EndpointAddress(baseAddress + "/SourceGenService/gen.svc"));
            _client = _factory.CreateChannel();
        }

        public void Dispose()
        {
            _factory.Close();
            _host.Dispose();
            GC.SuppressFinalize(this);
        }

        [Fact]
        public void SourceGeneratedContext_SimpleComplex_RoundTripsOverSoap()
        {
            var result = _client.EchoSimple(new SimpleComplex { A = 77, B = "gen-<soap>&\"ok\"" });
            Assert.NotNull(result);
            Assert.Equal(77, result.A);
            Assert.Equal("gen-<soap>&\"ok\"", result.B);
        }

        [Fact]
        public void SourceGeneratedContext_NestedComplex_RoundTripsOverSoap()
        {
            var sent = new NestedComplex
            {
                Inner = new SimpleComplex { A = 9, B = "child" },
                Label = "outer",
                Count = 42,
                Ratio = 3.5
            };
            var result = _client.EchoNested(sent);
            Assert.NotNull(result);
            Assert.NotNull(result.Inner);
            Assert.Equal(9, result.Inner.A);
            Assert.Equal("child", result.Inner.B);
            Assert.Equal("outer", result.Label);
            Assert.Equal(42, result.Count);
            Assert.Equal(3.5, result.Ratio);
        }

        [Fact]
        public void SourceGeneratedContext_AllPrimitives_RoundTripsOverSoap()
        {
            var sent = new AllPrimitives
            {
                Byte = 12,
                Short = -345,
                Int = 67890,
                Long = 9876543210L,
                Float = 1.25f,
                Double = 2.5,
                Decimal = 19.95m,
                String = "hello",
                Bool = true,
                DateTime = new DateTime(2026, 6, 15, 8, 30, 0, DateTimeKind.Utc),
                TimeSpan = TimeSpan.FromMinutes(15)
            };
            var got = _client.EchoAllPrimitives(sent);
            Assert.NotNull(got);
            Assert.Equal(sent.Byte, got.Byte);
            Assert.Equal(sent.Short, got.Short);
            Assert.Equal(sent.Int, got.Int);
            Assert.Equal(sent.Long, got.Long);
            Assert.Equal(sent.Float, got.Float);
            Assert.Equal(sent.Double, got.Double);
            Assert.Equal(sent.Decimal, got.Decimal);
            Assert.Equal(sent.String, got.String);
            Assert.Equal(sent.Bool, got.Bool);
            Assert.Equal(sent.DateTime, got.DateTime);
            Assert.Equal(sent.TimeSpan, got.TimeSpan);
        }

        [Fact]
        public void SourceGeneratedContext_ComplexHeaderAndBody_RoundTripsOverSoap()
        {
            var req = new Client.GenHeaderRequest
            {
                Body = new SimpleComplex { A = 5, B = "body-val" },
                Auth = new GenWcfHeaderPayload { Token = "tok-123", ScopeId = 99 }
            };
            var resp = _client.EchoWithComplexHeader(req);
            Assert.NotNull(resp);
            Assert.NotNull(resp.Body);
            Assert.NotNull(resp.AuthReply);
            Assert.Equal(5, resp.Body.A);
            Assert.Equal("body-val", resp.Body.B);
            Assert.Equal("tok-123", resp.AuthReply.Token);
            Assert.Equal(99, resp.AuthReply.ScopeId);
        }

        [Fact]
        public void SourceGeneratedContext_NilComplexPart_RoundTripsAsNull()
        {
            // Explicit xsi:nil round-trips as null through the source-generated body serializer.
            var part = new StxXmlSerializer.PartInfo("EchoSimpleResult", typeof(SimpleComplex), 0, "http://tempuri.org/", "http://tempuri.org/");
            var serializer = new StxXmlSerializer("EchoSimpleResponse", "http://tempuri.org/", hasReturnValue: true, [part], Array.Empty<StxXmlSerializer.PartInfo>(), isTypedMessage: false, CoreWcfTestXmlContext.Default);

            byte[] wire;
            using (var ms = new MemoryStream())
            {
                using (var writer = XmlDictionaryWriter.CreateTextWriter(ms, Encoding.UTF8, ownsStream: false))
                {
                    serializer.SerializeBody(writer, null, Array.Empty<object>());
                    writer.Flush();
                }
                wire = ms.ToArray();
            }

            string xml = Encoding.UTF8.GetString(wire);
            Assert.Contains(":nil=\"true\"", xml);

            using var reader = XmlDictionaryReader.CreateTextReader(wire, XmlDictionaryReaderQuotas.Max);
            reader.MoveToContent();
            Assert.Null(serializer.DeserializeBody(reader, Array.Empty<object>()));
        }

        [Fact]
        public void SourceGeneratedContext_DispatchesDirectlyToTrySerializeAndTryDeserialize()
        {
            var spy = new SpySerializerContext(CoreWcfTestXmlContext.Default);
            var part = new StxXmlSerializer.PartInfo("EchoSimpleResult", typeof(SimpleComplex), 0, "http://tempuri.org/", "http://tempuri.org/");
            var serializer = new StxXmlSerializer("EchoSimpleResponse", "http://tempuri.org/", hasReturnValue: true, [part], Array.Empty<StxXmlSerializer.PartInfo>(), isTypedMessage: false, spy);

            byte[] wire;
            using (var ms = new MemoryStream())
            {
                using (var writer = XmlDictionaryWriter.CreateTextWriter(ms, Encoding.UTF8, ownsStream: false))
                {
                    serializer.SerializeBody(writer, new SimpleComplex { A = 123, B = "direct" }, Array.Empty<object>());
                    writer.Flush();
                }
                wire = ms.ToArray();
            }

            Assert.Equal(1, spy.TrySerializeCoreWriterCalls);

            using (var reader = XmlDictionaryReader.CreateTextReader(wire, XmlDictionaryReaderQuotas.Max))
            {
                reader.MoveToContent();
                var round = (SimpleComplex)serializer.DeserializeBody(reader, Array.Empty<object>());
                Assert.NotNull(round);
                Assert.Equal(123, round.A);
                Assert.Equal("direct", round.B);
            }

            Assert.Equal(1, spy.TryDeserializeCoreReaderCalls);
        }

        [Fact]
        public void DirectFastMode_RejectsUnqualifiedChildElementInContractNamespace()
        {
            // Element <B xmlns=""> must NOT match property B in contract namespace "http://tempuri.org/".
            string soapXml = "<EchoSimple xmlns=\"http://tempuri.org/\"><value><A>42</A><B xmlns=\"\">wrong-ns</B></value></EchoSimple>";
            var part = new StxXmlSerializer.PartInfo("value", typeof(SimpleComplex), 0, "http://tempuri.org/", "http://tempuri.org/");
            var serializer = new StxXmlSerializer("EchoSimple", "http://tempuri.org/", hasReturnValue: false, [part], Array.Empty<StxXmlSerializer.PartInfo>(), isTypedMessage: false, CoreWcfTestXmlContext.Default);

            object[] parameters = new object[1];
            using var reader = XmlDictionaryReader.CreateTextReader(Encoding.UTF8.GetBytes(soapXml), XmlDictionaryReaderQuotas.Max);
            reader.MoveToContent();
            serializer.DeserializeBody(reader, parameters);

            var result = Assert.IsType<SimpleComplex>(parameters[0]);
            Assert.Equal(42, result.A);
            Assert.Null(result.B);
        }

        [Fact]
        public void UseSystemTextXmlAttribute_ValidatesAndResolvesSerializerContextTypes()
        {
            Assert.Throws<ArgumentNullException>(() => new UseSystemTextXmlAttribute(null));

            var notAContext = new UseSystemTextXmlAttribute(typeof(string));
            Assert.Throws<InvalidOperationException>(() => notAContext.ResolveSerializerContext());

            var abstractContext = new UseSystemTextXmlAttribute(typeof(AbstractTestContext));
            Assert.Throws<InvalidOperationException>(() => abstractContext.ResolveSerializerContext());

            var noCtorContext = new UseSystemTextXmlAttribute(typeof(NoDefaultOrCtorContext));
            Assert.Throws<InvalidOperationException>(() => noCtorContext.ResolveSerializerContext());

            var openGenericContext = new UseSystemTextXmlAttribute(typeof(OpenGenericTestContext<>));
            Assert.Throws<InvalidOperationException>(() => openGenericContext.ResolveSerializerContext());

            var writeOnlyDefault = new UseSystemTextXmlAttribute(typeof(WriteOnlyDefaultContext));
            Assert.IsType<WriteOnlyDefaultContext>(writeOnlyDefault.ResolveSerializerContext());

            var defaultPropAttr = new UseSystemTextXmlAttribute(typeof(CoreWcfTestXmlContext));
            Assert.Same(CoreWcfTestXmlContext.Default, defaultPropAttr.ResolveSerializerContext());

            var ctorOnlyAttr = new UseSystemTextXmlAttribute(typeof(CtorOnlyContext));
            Assert.IsType<CtorOnlyContext>(ctorOnlyAttr.ResolveSerializerContext());
        }

        [Fact]
        public void RawTextAndBinaryBridges_HandlePrefixedOuterScope_LiteralXmlnsText_AndLargePayloads()
        {
            // 1. Prefixed outer element (<ns0:Wrap xmlns:ns0="http://tempuri.org/">) must establish default xmlns on part
            var part = new StxXmlSerializer.PartInfo("value", typeof(SimpleComplex), 0, "http://tempuri.org/", "http://tempuri.org/");
            var bareSerializer = new StxXmlSerializer(rootName: null, "http://tempuri.org/", hasReturnValue: false, [part], Array.Empty<StxXmlSerializer.PartInfo>(), isTypedMessage: false, CoreWcfTestXmlContext.Default);
            var prefixedInput = new SimpleComplex { A = 77, B = "val <&> Ω😀" };

            byte[] prefixedWire;
            using (var ms = new MemoryStream())
            {
                using (var writer = XmlDictionaryWriter.CreateTextWriter(ms, Encoding.UTF8, ownsStream: false))
                {
                    writer.WriteStartElement("ns0", "Wrap", "http://tempuri.org/");
                    bareSerializer.SerializeBody(writer, null, [prefixedInput]);
                    writer.WriteEndElement();
                    writer.Flush();
                }
                prefixedWire = ms.ToArray();
            }

            string prefixedXml = Encoding.UTF8.GetString(prefixedWire);
            Assert.Contains("<ns0:value><ns0:A>77</ns0:A>", prefixedXml, StringComparison.Ordinal);
            using (var reader = XmlDictionaryReader.CreateTextReader(prefixedWire, XmlDictionaryReaderQuotas.Max))
            {
                reader.ReadStartElement("Wrap", "http://tempuri.org/");
                object[] outParams = new object[1];
                bareSerializer.DeserializeBody(reader, outParams);
                var decoded = Assert.IsType<SimpleComplex>(outParams[0]);
                Assert.Equal(77, decoded.A);
                Assert.Equal("val <&> Ω😀", decoded.B);
            }

            // 2. Literal "xmlns=" in text under EmptyToContractNamespace safely falls back and round-trips
            var wrappedSerializer = new StxXmlSerializer("EchoSimple", "http://tempuri.org/", hasReturnValue: false, [part], Array.Empty<StxXmlSerializer.PartInfo>(), isTypedMessage: false, CoreWcfTestXmlContext.Default);
            var literalXmlnsInput = new SimpleComplex { A = 88, B = "text xmlns=foo & \"bar\" Ω😀" };
            foreach (bool binary in new[] { false, true })
            {
                byte[] wire;
                using (var ms = new MemoryStream())
                {
                    using var writer = binary
                        ? XmlDictionaryWriter.CreateBinaryWriter(ms, null, null, ownsStream: false)
                        : XmlDictionaryWriter.CreateTextWriter(ms, Encoding.UTF8, ownsStream: false);
                    wrappedSerializer.SerializeBody(writer, null, [literalXmlnsInput]);
                    writer.Flush();
                    wire = ms.ToArray();
                }

                using var reader = binary
                    ? XmlDictionaryReader.CreateBinaryReader(wire, XmlDictionaryReaderQuotas.Max)
                    : XmlDictionaryReader.CreateTextReader(wire, XmlDictionaryReaderQuotas.Max);
                reader.MoveToContent();
                object[] outParams = new object[1];
                wrappedSerializer.DeserializeBody(reader, outParams);
                var decoded = Assert.IsType<SimpleComplex>(outParams[0]);
                Assert.Equal(88, decoded.A);
                Assert.Equal("text xmlns=foo & \"bar\" Ω😀", decoded.B);
            }

            // 3. Large (>1.1 MiB) collection payload round-trips across large-pool buckets, 16 KiB raw chunks, and binary writer
            var items = new List<SimpleComplex>(9_000);
            for (int i = 0; i < 9_000; i++)
            {
                items.Add(new SimpleComplex
                {
                    A = i,
                    B = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"item-{i:D5} component & assembly Ω😀 payload-padding-to-cross-1mb-pool-threshold")
                });
            }

            var listPart = new StxXmlSerializer.PartInfo("items", typeof(List<SimpleComplex>), 0, "http://tempuri.org/", "http://tempuri.org/");
            var listSerializer = new StxXmlSerializer("EchoItems", "http://tempuri.org/", hasReturnValue: false, [listPart], Array.Empty<StxXmlSerializer.PartInfo>(), isTypedMessage: false);
            foreach (bool binary in new[] { false, true })
            {
                byte[] wire;
                using (var ms = new MemoryStream())
                {
                    using var writer = binary
                        ? XmlDictionaryWriter.CreateBinaryWriter(ms, null, null, ownsStream: false)
                        : XmlDictionaryWriter.CreateTextWriter(ms, Encoding.UTF8, ownsStream: false);
                    listSerializer.SerializeBody(writer, null, [items]);
                    writer.Flush();
                    wire = ms.ToArray();
                }

                if (!binary)
                {
                    Assert.True(wire.Length > 1024 * 1024, $"Expected >1 MiB wire payload, got {wire.Length}");
                }

                using var reader = binary
                    ? XmlDictionaryReader.CreateBinaryReader(wire, XmlDictionaryReaderQuotas.Max)
                    : XmlDictionaryReader.CreateTextReader(wire, XmlDictionaryReaderQuotas.Max);
                reader.MoveToContent();
                object[] outParams = new object[1];
                listSerializer.DeserializeBody(reader, outParams);
                var decoded = Assert.IsType<List<SimpleComplex>>(outParams[0]);
                Assert.Equal(9_000, decoded.Count);
                Assert.Equal(items[0].A, decoded[0].A);
                Assert.Equal(items[0].B, decoded[0].B);
                Assert.Equal(items[8_999].A, decoded[8_999].A);
                Assert.Equal(items[8_999].B, decoded[8_999].B);
            }

            // 4. Active StartCanonicalization (WS-Security signing) on XmlUTF8TextWriter must produce exact C14N output
            var c14nInput = new SimpleComplex { A = 19, B = "" };
            byte[] c14nBytes;
            using (var wireMs = new MemoryStream())
            using (var canonMs = new MemoryStream())
            {
                using (var writer = XmlDictionaryWriter.CreateTextWriter(wireMs, Encoding.UTF8, ownsStream: false))
                {
                    writer.WriteStartElement("Envelope", "http://schemas.xmlsoap.org/soap/envelope/");
                    writer.StartCanonicalization(canonMs, includeComments: false, inclusivePrefixes: null);
                    wrappedSerializer.SerializeBody(writer, null, [c14nInput]);
                    writer.EndCanonicalization();
                    writer.WriteEndElement();
                    writer.Flush();
                }
                c14nBytes = canonMs.ToArray();
            }

            string c14nXml = Encoding.UTF8.GetString(c14nBytes);
            // Exclusive C14N expands self-closing <B /> to <B></B> and never escapes raw tags
            Assert.Contains("<EchoSimple xmlns=\"http://tempuri.org/\"><value><A>19</A><B></B></value></EchoSimple>", c14nXml, StringComparison.Ordinal);

            // 5. ReadValueChunk surrogate-pair carry across 4096-char boundary (XmlReader.Create -> CanReadValueChunk == true)
            string surrogateText = new string('s', 4095) + "😀" + new string('t', 4100) + "<&>\r\n";
            string surrogateXml = "<EchoSimple xmlns=\"http://tempuri.org/\"><value><A>55</A><B>"
                + System.Security.SecurityElement.Escape(surrogateText)
                + "</B></value></EchoSimple>";
            using (var sr = new StringReader(surrogateXml))
            using (var xr = XmlReader.Create(sr))
            using (var dr = XmlDictionaryReader.CreateDictionaryReader(xr))
            {
                Assert.True(dr.CanReadValueChunk);
                dr.MoveToContent();
                object[] outParams = new object[1];
                wrappedSerializer.DeserializeBody(dr, outParams);
                var decoded = Assert.IsType<SimpleComplex>(outParams[0]);
                Assert.Equal(55, decoded.A);
                Assert.Equal(surrogateText.Replace("\r\n", "\n", StringComparison.Ordinal), decoded.B);
            }

            // 6. ExactNamespaceMatch with rootNameOverride != NativeRootName (non-empty, empty root, and attributed root)
            var exactPart = new StxXmlSerializer.PartInfo("payload", typeof(ExactNsAttributedModel), 0, "http://tempuri.org/", "http://tempuri.org/");
            var exactSerializer = new StxXmlSerializer("Op", "http://tempuri.org/", hasReturnValue: false, [exactPart], Array.Empty<StxXmlSerializer.PartInfo>(), isTypedMessage: false);
            var attributedInput = new ExactNsAttributedModel { Tag = "a>b&c", Name = "hello" };
            byte[] exactWire;
            using (var ms = new MemoryStream())
            {
                using (var writer = XmlDictionaryWriter.CreateTextWriter(ms, Encoding.UTF8, ownsStream: false))
                {
                    exactSerializer.SerializeBody(writer, null, [attributedInput]);
                    writer.Flush();
                }
                exactWire = ms.ToArray();
            }
            using (var reader = XmlDictionaryReader.CreateTextReader(exactWire, XmlDictionaryReaderQuotas.Max))
            {
                reader.MoveToContent();
                object[] outParams = new object[1];
                exactSerializer.DeserializeBody(reader, outParams);
                var decoded = Assert.IsType<ExactNsAttributedModel>(outParams[0]);
                Assert.Equal("a>b&c", decoded.Tag);
                Assert.Equal("hello", decoded.Name);
            }
            // Empty root (<payload tag="x" />) round-trip through WriteNode with rootNameOverride
            string emptyExactXml = "<Op xmlns=\"http://tempuri.org/\"><payload tag=\"empty-root\" /></Op>";
            using (var reader = XmlDictionaryReader.CreateTextReader(Encoding.UTF8.GetBytes(emptyExactXml), XmlDictionaryReaderQuotas.Max))
            {
                reader.MoveToContent();
                object[] outParams = new object[1];
                exactSerializer.DeserializeBody(reader, outParams);
                var decoded = Assert.IsType<ExactNsAttributedModel>(outParams[0]);
                Assert.Equal("empty-root", decoded.Tag);
                Assert.Null(decoded.Name);
            }
        }

        [XmlRoot("NativeExactRoot", Namespace = "http://tempuri.org/")]
        public sealed class ExactNsAttributedModel
        {
            [XmlAttribute("tag")]
            public string Tag { get; set; }

            [XmlElement("Name", Namespace = "http://tempuri.org/")]
            public string Name { get; set; }
        }

        private sealed class SpySerializerContext : XmlSerializerContext
        {
            private readonly XmlSerializerContext _inner;
            public int TrySerializeCoreWriterCalls { get; private set; }
            public int TryDeserializeCoreReaderCalls { get; private set; }

            public SpySerializerContext(XmlSerializerContext inner) => _inner = inner;

            public override XmlTypeInfo GetTypeInfo(Type type) => _inner.GetTypeInfo(type);

            public override bool TrySerialize(Type type, object value, CoreXmlWriter writer)
            {
                TrySerializeCoreWriterCalls++;
                return _inner.TrySerialize(type, value, writer);
            }

            public override bool TryDeserialize(Type type, CoreXmlReader reader, out object value)
            {
                TryDeserializeCoreReaderCalls++;
                return _inner.TryDeserialize(type, reader, out value);
            }
        }

        private abstract class AbstractTestContext : XmlSerializerContext
        {
        }

        private sealed class NoDefaultOrCtorContext : XmlSerializerContext
        {
            public NoDefaultOrCtorContext(int unused) { _ = unused; }
            public override XmlTypeInfo GetTypeInfo(Type type) => null;
        }

        private sealed class CtorOnlyContext : XmlSerializerContext
        {
            public CtorOnlyContext() { }
            public override XmlTypeInfo GetTypeInfo(Type type) => null;
        }

        private sealed class OpenGenericTestContext<T> : XmlSerializerContext
        {
            public override XmlTypeInfo GetTypeInfo(Type type) => null;
        }

        private sealed class WriteOnlyDefaultContext : XmlSerializerContext
        {
            public static WriteOnlyDefaultContext Default { set { _ = value; } }
            public WriteOnlyDefaultContext() { }
            public override XmlTypeInfo GetTypeInfo(Type type) => null;
        }

        private sealed class SourceGenStartup
        {
            public static void ConfigureServices(IServiceCollection services)
            {
                services.AddServiceModelServices();
            }

            public static void Configure(IApplicationBuilder app)
            {
                app.UseServiceModel(builder =>
                {
                    builder.AddService<Server.SourceGenService>();
                    builder.AddServiceEndpoint<Server.SourceGenService, Server.ISourceGenService>(
                        new global::CoreWCF.BasicHttpBinding(),
                        "/SourceGenService/gen.svc");
                });
            }
        }
    }
}
