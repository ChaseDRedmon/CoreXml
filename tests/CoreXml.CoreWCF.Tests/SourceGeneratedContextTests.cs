// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Buffers;
using System.IO;
using System.Linq;
using System.Net;
using System.ServiceModel;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml;
using global::CoreWCF.Configuration;
using global::CoreWCF.Description;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.CoreWCF.Tests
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
            [UseCoreXml(typeof(CoreWcfTestXmlContext))]
            [global::CoreWCF.OperationContract]
            SimpleComplex EchoSimple(SimpleComplex value);

            [UseCoreXml(SerializerContextType = typeof(CoreWcfTestXmlContext))]
            [global::CoreWCF.OperationContract]
            NestedComplex EchoNested(NestedComplex value);

            [UseCoreXml(typeof(CoreWcfTestXmlContext))]
            [global::CoreWCF.OperationContract]
            AllPrimitives EchoAllPrimitives(AllPrimitives value);

            [UseCoreXml(typeof(CoreWcfTestXmlContext))]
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

        [Test]
        public void SourceGeneratedContext_SimpleComplex_RoundTripsOverSoap()
        {
            var result = _client.EchoSimple(new SimpleComplex { A = 77, B = "gen-<soap>&\"ok\"" });
            result.ShouldNotBeNull();
            result.A.ShouldBe(77);
            result.B.ShouldBe("gen-<soap>&\"ok\"");
        }

        [Test]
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
            result.ShouldNotBeNull();
            result.Inner.ShouldNotBeNull();
            result.Inner.A.ShouldBe(9);
            result.Inner.B.ShouldBe("child");
            result.Label.ShouldBe("outer");
            result.Count.ShouldBe(42);
            result.Ratio.ShouldBe(3.5);
        }

        [Test]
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
            got.ShouldNotBeNull();
            got.Byte.ShouldBe(sent.Byte);
            got.Short.ShouldBe(sent.Short);
            got.Int.ShouldBe(sent.Int);
            got.Long.ShouldBe(sent.Long);
            got.Float.ShouldBe(sent.Float);
            got.Double.ShouldBe(sent.Double);
            got.Decimal.ShouldBe(sent.Decimal);
            got.String.ShouldBe(sent.String);
            got.Bool.ShouldBe(sent.Bool);
            got.DateTime.ShouldBe(sent.DateTime);
            got.TimeSpan.ShouldBe(sent.TimeSpan);
        }

        [Test]
        public void SourceGeneratedContext_ComplexHeaderAndBody_RoundTripsOverSoap()
        {
            var req = new Client.GenHeaderRequest
            {
                Body = new SimpleComplex { A = 5, B = "body-val" },
                Auth = new GenWcfHeaderPayload { Token = "tok-123", ScopeId = 99 }
            };
            var resp = _client.EchoWithComplexHeader(req);
            resp.ShouldNotBeNull();
            resp.Body.ShouldNotBeNull();
            resp.AuthReply.ShouldNotBeNull();
            resp.Body.A.ShouldBe(5);
            resp.Body.B.ShouldBe("body-val");
            resp.AuthReply.Token.ShouldBe("tok-123");
            resp.AuthReply.ScopeId.ShouldBe(99);
        }

        [Test]
        public void SourceGeneratedContext_NilComplexPart_RoundTripsAsNull()
        {
            // Explicit xsi:nil round-trips as null through the source-generated body serializer.
            var part = new CoreXmlWcfSerializer.PartInfo("EchoSimpleResult", typeof(SimpleComplex), 0, "http://tempuri.org/", "http://tempuri.org/");
            var serializer = new CoreXmlWcfSerializer("EchoSimpleResponse", "http://tempuri.org/", hasReturnValue: true, [part], Array.Empty<CoreXmlWcfSerializer.PartInfo>(), isTypedMessage: false, CoreWcfTestXmlContext.Default);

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
            xml.ShouldContain(":nil=\"true\"",Case.Sensitive);

            using var reader = XmlDictionaryReader.CreateTextReader(wire, XmlDictionaryReaderQuotas.Max);
            reader.MoveToContent();
            serializer.DeserializeBody(reader, Array.Empty<object>()).ShouldBeNull();
        }

        [Test]
        public void SourceGeneratedContext_DispatchesDirectlyToTrySerializeAndTryDeserialize()
        {
            var spy = new SpySerializerContext(CoreWcfTestXmlContext.Default);
            var part = new CoreXmlWcfSerializer.PartInfo("EchoSimpleResult", typeof(SimpleComplex), 0, "http://tempuri.org/", "http://tempuri.org/");
            var serializer = new CoreXmlWcfSerializer("EchoSimpleResponse", "http://tempuri.org/", hasReturnValue: true, [part], Array.Empty<CoreXmlWcfSerializer.PartInfo>(), isTypedMessage: false, spy);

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

            spy.TrySerializeCoreWriterCalls.ShouldBe(1);

            using (var reader = XmlDictionaryReader.CreateTextReader(wire, XmlDictionaryReaderQuotas.Max))
            {
                reader.MoveToContent();
                var round = (SimpleComplex)serializer.DeserializeBody(reader, Array.Empty<object>());
                round.ShouldNotBeNull();
                round.A.ShouldBe(123);
                round.B.ShouldBe("direct");
            }

            spy.TryDeserializeCoreReaderCalls.ShouldBe(1);
        }

        [Test]
        public void DirectFastMode_RejectsUnqualifiedChildElementInContractNamespace()
        {
            // Element <B xmlns=""> must NOT match property B in contract namespace "http://tempuri.org/".
            string soapXml = "<EchoSimple xmlns=\"http://tempuri.org/\"><value><A>42</A><B xmlns=\"\">wrong-ns</B></value></EchoSimple>";
            var part = new CoreXmlWcfSerializer.PartInfo("value", typeof(SimpleComplex), 0, "http://tempuri.org/", "http://tempuri.org/");
            var serializer = new CoreXmlWcfSerializer("EchoSimple", "http://tempuri.org/", hasReturnValue: false, [part], Array.Empty<CoreXmlWcfSerializer.PartInfo>(), isTypedMessage: false, CoreWcfTestXmlContext.Default);

            object[] parameters = new object[1];
            using var reader = XmlDictionaryReader.CreateTextReader(Encoding.UTF8.GetBytes(soapXml), XmlDictionaryReaderQuotas.Max);
            reader.MoveToContent();
            serializer.DeserializeBody(reader, parameters);

            var result = parameters[0].ShouldBeOfType<SimpleComplex>();
            result.A.ShouldBe(42);
            result.B.ShouldBeNull();
        }

        [Test]
        public void UseSystemTextXmlAttribute_ValidatesAndResolvesSerializerContextTypes()
        {
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => new UseCoreXmlAttribute(null));

            var notAContext = new UseCoreXmlAttribute(typeof(string));
            Assert.Throws<InvalidOperationException>(() => notAContext.ResolveSerializerContext());

            var abstractContext = new UseCoreXmlAttribute(typeof(AbstractTestContext));
            Assert.Throws<InvalidOperationException>(() => abstractContext.ResolveSerializerContext());

            var noCtorContext = new UseCoreXmlAttribute(typeof(NoDefaultOrCtorContext));
            Assert.Throws<InvalidOperationException>(() => noCtorContext.ResolveSerializerContext());

            var openGenericContext = new UseCoreXmlAttribute(typeof(OpenGenericTestContext<>));
            Assert.Throws<InvalidOperationException>(() => openGenericContext.ResolveSerializerContext());

            var writeOnlyDefault = new UseCoreXmlAttribute(typeof(WriteOnlyDefaultContext));
            writeOnlyDefault.ResolveSerializerContext().ShouldBeOfType<WriteOnlyDefaultContext>();

            var defaultPropAttr = new UseCoreXmlAttribute(typeof(CoreWcfTestXmlContext));
            defaultPropAttr.ResolveSerializerContext().ShouldBeSameAs(CoreWcfTestXmlContext.Default);

            var ctorOnlyAttr = new UseCoreXmlAttribute(typeof(CtorOnlyContext));
            ctorOnlyAttr.ResolveSerializerContext().ShouldBeOfType<CtorOnlyContext>();
        }

        [Test]
        public void RawTextAndBinaryBridges_HandlePrefixedOuterScope_LiteralXmlnsText_AndLargePayloads()
        {
            // 1. Prefixed outer element (<ns0:Wrap xmlns:ns0="http://tempuri.org/">) must establish default xmlns on part
            var part = new CoreXmlWcfSerializer.PartInfo("value", typeof(SimpleComplex), 0, "http://tempuri.org/", "http://tempuri.org/");
            var bareSerializer = new CoreXmlWcfSerializer(rootName: null, "http://tempuri.org/", hasReturnValue: false, [part], Array.Empty<CoreXmlWcfSerializer.PartInfo>(), isTypedMessage: false, CoreWcfTestXmlContext.Default);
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
            prefixedXml.ShouldContain("<ns0:value><ns0:A>77</ns0:A>",Case.Sensitive);
            using (var reader = XmlDictionaryReader.CreateTextReader(prefixedWire, XmlDictionaryReaderQuotas.Max))
            {
                reader.ReadStartElement("Wrap", "http://tempuri.org/");
                object[] outParams = new object[1];
                bareSerializer.DeserializeBody(reader, outParams);
                var decoded = outParams[0].ShouldBeOfType<SimpleComplex>();
                decoded.A.ShouldBe(77);
                decoded.B.ShouldBe("val <&> Ω😀");
            }

            // 2. Literal "xmlns=" in text under EmptyToContractNamespace safely falls back and round-trips
            var wrappedSerializer = new CoreXmlWcfSerializer("EchoSimple", "http://tempuri.org/", hasReturnValue: false, [part], Array.Empty<CoreXmlWcfSerializer.PartInfo>(), isTypedMessage: false, CoreWcfTestXmlContext.Default);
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
                var decoded = outParams[0].ShouldBeOfType<SimpleComplex>();
                decoded.A.ShouldBe(88);
                decoded.B.ShouldBe("text xmlns=foo & \"bar\" Ω😀");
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

            var listPart = new CoreXmlWcfSerializer.PartInfo("items", typeof(List<SimpleComplex>), 0, "http://tempuri.org/", "http://tempuri.org/");
            var listSerializer = new CoreXmlWcfSerializer("EchoItems", "http://tempuri.org/", hasReturnValue: false, [listPart], Array.Empty<CoreXmlWcfSerializer.PartInfo>(), isTypedMessage: false);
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
                    (wire.Length > 1024 * 1024).ShouldBeTrue($"Expected >1 MiB wire payload, got {wire.Length}");
                }

                using var reader = binary
                    ? XmlDictionaryReader.CreateBinaryReader(wire, XmlDictionaryReaderQuotas.Max)
                    : XmlDictionaryReader.CreateTextReader(wire, XmlDictionaryReaderQuotas.Max);
                reader.MoveToContent();
                object[] outParams = new object[1];
                listSerializer.DeserializeBody(reader, outParams);
                var decoded = outParams[0].ShouldBeOfType<List<SimpleComplex>>();
                decoded.Count.ShouldBe(9_000);
                decoded[0].A.ShouldBe(items[0].A);
                decoded[0].B.ShouldBe(items[0].B);
                decoded[8_999].A.ShouldBe(items[8_999].A);
                decoded[8_999].B.ShouldBe(items[8_999].B);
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
            c14nXml.ShouldContain("<EchoSimple xmlns=\"http://tempuri.org/\"><value><A>19</A><B></B></value></EchoSimple>",Case.Sensitive);

            // 5. ReadValueChunk surrogate-pair carry across 4096-char boundary (XmlReader.Create -> CanReadValueChunk == true)
            string surrogateText = new string('s', 4095) + "😀" + new string('t', 4100) + "<&>\r\n";
            string surrogateXml = "<EchoSimple xmlns=\"http://tempuri.org/\"><value><A>55</A><B>"
                + System.Security.SecurityElement.Escape(surrogateText)
                + "</B></value></EchoSimple>";
            using (var sr = new StringReader(surrogateXml))
            using (var xr = XmlReader.Create(sr))
            using (var dr = XmlDictionaryReader.CreateDictionaryReader(xr))
            {
                dr.CanReadValueChunk.ShouldBeTrue();
                dr.MoveToContent();
                object[] outParams = new object[1];
                wrappedSerializer.DeserializeBody(dr, outParams);
                var decoded = outParams[0].ShouldBeOfType<SimpleComplex>();
                decoded.A.ShouldBe(55);
                decoded.B.ShouldBe(surrogateText.Replace("\r\n", "\n", StringComparison.Ordinal));
            }

            // 6. ExactNamespaceMatch with rootNameOverride != NativeRootName (non-empty, empty root, and attributed root)
            var exactPart = new CoreXmlWcfSerializer.PartInfo("payload", typeof(ExactNsAttributedModel), 0, "http://tempuri.org/", "http://tempuri.org/");
            var exactSerializer = new CoreXmlWcfSerializer("Op", "http://tempuri.org/", hasReturnValue: false, [exactPart], Array.Empty<CoreXmlWcfSerializer.PartInfo>(), isTypedMessage: false);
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
                var decoded = outParams[0].ShouldBeOfType<ExactNsAttributedModel>();
                decoded.Tag.ShouldBe("a>b&c");
                decoded.Name.ShouldBe("hello");
            }
            // Empty root (<payload tag="x" />) round-trip through WriteNode with rootNameOverride
            string emptyExactXml = "<Op xmlns=\"http://tempuri.org/\"><payload tag=\"empty-root\" /></Op>";
            using (var reader = XmlDictionaryReader.CreateTextReader(Encoding.UTF8.GetBytes(emptyExactXml), XmlDictionaryReaderQuotas.Max))
            {
                reader.MoveToContent();
                object[] outParams = new object[1];
                exactSerializer.DeserializeBody(reader, outParams);
                var decoded = outParams[0].ShouldBeOfType<ExactNsAttributedModel>();
                decoded.Tag.ShouldBe("empty-root");
                decoded.Name.ShouldBeNull();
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
