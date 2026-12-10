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

            Assert.Equal(1, spy.TrySerializeBufferCalls);

            using (var reader = XmlDictionaryReader.CreateTextReader(wire, XmlDictionaryReaderQuotas.Max))
            {
                reader.MoveToContent();
                var round = (SimpleComplex)serializer.DeserializeBody(reader, Array.Empty<object>());
                Assert.NotNull(round);
                Assert.Equal(123, round.A);
                Assert.Equal("direct", round.B);
            }

            Assert.Equal(1, spy.TryDeserializeCalls);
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

        private sealed class SpySerializerContext : XmlSerializerContext
        {
            private readonly XmlSerializerContext _inner;
            public int TrySerializeBufferCalls { get; private set; }
            public int TryDeserializeCalls { get; private set; }

            public SpySerializerContext(XmlSerializerContext inner) => _inner = inner;

            public override XmlTypeInfo GetTypeInfo(Type type) => _inner.GetTypeInfo(type);

            public override bool TrySerialize(Type type, object value, IBufferWriter<byte> destination)
            {
                TrySerializeBufferCalls++;
                return _inner.TrySerialize(type, value, destination);
            }

            public override bool TryDeserialize(Type type, ReadOnlySpan<byte> xml, out object value)
            {
                TryDeserializeCalls++;
                return _inner.TryDeserialize(type, xml, out value);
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
