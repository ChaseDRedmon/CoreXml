// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
//
// Round-trip interop tests for the standalone System.Text.Xml.CoreWCF adapter.
//
// Configuration (the endpoint that uses STX is the server):
//   - Server: official CoreWCF 1.9.2 + this adapter, opted in via [UseSystemTextXml].
//   - Client: standard System.ServiceModel NuGet client (BCL XmlSerializer).
//
// This is the "standard client -> adapter (STX) server" direction. The reverse
// configuration (adapter client -> stock server) is NOT exercised in this suite.
// Each test makes one call through the STX-serialized server and asserts the value
// matches what was sent.
using System;
using System.Net;
using System.ServiceModel;
using global::CoreWCF.Configuration;
using global::CoreWCF.Description;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace System.Text.Xml.CoreWCF.Tests
{
    public class SystemTextXmlCoreWcfInteropTests : IDisposable
    {
        private readonly IWebHost _host;
        private readonly ChannelFactory<Client.ITypeService> _bodyFactory;
        private readonly Client.ITypeService _bodyClient;
        private readonly ChannelFactory<Client.IHeaderService> _headerFactory;
        private readonly Client.IHeaderService _headerClient;

        public SystemTextXmlCoreWcfInteropTests()
        {
            _host = StartHost();
            _bodyFactory = CreateFactory<Client.ITypeService>($"/BasicWcfService/basichttp.svc");
            _bodyClient = _bodyFactory.CreateChannel();
            _headerFactory = CreateFactory<Client.IHeaderService>($"/HeaderService/header.svc");
            _headerClient = _headerFactory.CreateChannel();
        }

        public void Dispose()
        {
            _bodyFactory.Close();
            _headerFactory.Close();
            _host.Dispose();
        }

        // ---- Body round-trips: standard client -> adapter (STX) server ----
        [Fact] public void ByteRoundTrip()      => Assert.Equal((byte)7, _bodyClient.GetByte((byte)7));
        [Fact] public void ShortRoundTrip()     => Assert.Equal((short)321, _bodyClient.GetShort((short)321));
        [Fact] public void IntRoundTrip()       => Assert.Equal(42, _bodyClient.GetInt(42));
        [Fact] public void LongRoundTrip()      => Assert.Equal(1234567890L, _bodyClient.GetLong(1234567890L));
        [Fact] public void FloatRoundTrip()     => Assert.Equal(1.5f, _bodyClient.GetFloat(1.5f));
        [Fact] public void DoubleRoundTrip()    => Assert.Equal(2.75, _bodyClient.GetDouble(2.75));
        [Fact] public void DecimalRoundTrip()   => Assert.Equal(new decimal(3.14159), _bodyClient.GetDecimal(new decimal(3.14159)));
        [Fact] public void StringRoundTrip()    => Assert.Equal("hello world", _bodyClient.GetString("hello world"));
        [Fact] public void BoolRoundTrip()      => Assert.True(_bodyClient.GetBool(true));
        [Fact] public void DateTimeRoundTrip()  => Assert.Equal(new DateTime(2024, 1, 15, 10, 30, 0, DateTimeKind.Utc), _bodyClient.GetDateTime(new DateTime(2024, 1, 15, 10, 30, 0, DateTimeKind.Utc)));
        [Fact] public void TimeSpanRoundTrip()  => Assert.Equal(new TimeSpan(1, 2, 3, 4, 5, 6), _bodyClient.GetTimeSpan(new TimeSpan(1, 2, 3, 4, 5, 6)));

        [Fact] public void SimpleComplexRoundTrip()
        {
            var result = _bodyClient.GetSimple(new SimpleComplex { A = 3, B = "hi" });
            Assert.Equal(3, result.A);
            Assert.Equal("hi", result.B);
        }

        [Fact] public void AllPrimitivesRoundTrip()
        {
            var expected = BuildAllPrimitives();
            var result = _bodyClient.GetAllPrimitives(expected);
            Assert.Equal(expected.Byte, result.Byte);
            Assert.Equal(expected.Short, result.Short);
            Assert.Equal(expected.Int, result.Int);
            Assert.Equal(expected.Long, result.Long);
            Assert.Equal(expected.Float, result.Float);
            Assert.Equal(expected.Double, result.Double);
            Assert.Equal(expected.Decimal, result.Decimal);
            Assert.Equal(expected.String, result.String);
            Assert.Equal(expected.Bool, result.Bool);
            Assert.Equal(expected.DateTime, result.DateTime);
            Assert.Equal(expected.TimeSpan, result.TimeSpan);
        }

        [Fact] public void NestedComplexRoundTrip()
        {
            var expected = new NestedComplex { Inner = new SimpleComplex { A = 3, B = "hi" }, Label = "nested", Count = 7, Ratio = 1.25 };
            var result = _bodyClient.GetNested(expected);
            Assert.Equal(expected.Inner.A, result.Inner.A);
            Assert.Equal(expected.Inner.B, result.Inner.B);
            Assert.Equal(expected.Label, result.Label);
            Assert.Equal(expected.Count, result.Count);
            Assert.Equal(expected.Ratio, result.Ratio);
        }

        [Fact] public void CombinedParamsRoundTrip()
        {
            Assert.Equal("3hi5", _bodyClient.GetCombined(new SimpleComplex { A = 3, B = "hi" }, 5));
        }

        // ---- Header round-trip: standard client -> adapter (STX) server ----
        // Regression test for reading received headers via headers.GetReaderAtHeader(i)
        // (the received header is a MessageHeaderInfo, not a MessageHeader).
        [Fact] public void HeaderRoundTrip_EchoKey()
        {
            var req = new Client.HeaderRequest { Text = "hello", APIKey = "secret" };
            var resp = _headerClient.EchoHeader(req);
            Assert.Equal("hello", resp.Text);
            Assert.Equal("secret", resp.EchoKey);
        }

        // ---- Unsupported settings: the adapter reports them, it does not silently drop ----
        [Fact] public void UnsupportedHeaderSettingIsRejected()
        {
            // A header with a non-default MustUnderstand setting is not supported by the
            // adapter. Applying the behavior must throw NotSupportedException rather than
            // silently dropping the setting.
            var behavior = new UseSystemTextXmlAttribute();
            var operationDescription = BuildOperationWithMustUnderstandHeader();
            Assert.Throws<NotSupportedException>(() => behavior.Validate(operationDescription));
        }

        // ---- Adapter activity: proves CoreWCF discovers and applies the adapter ----
        // The adapter is an IOperationBehavior discovered on the operation method. A service
        // whose header has a non-default MustUnderstand setting is rejected by the adapter's
        // Validate at host start. If the adapter were not active, the stock formatter would
        // process the header and no exception would be thrown. This is the only test in this
        // suite that proves the adapter is actually applied by CoreWCF.
        [Fact] public void AdapterIsAppliedByCoreWcf()
        {
            var host = new WebHostBuilder()
                .UseKestrel(options => options.Listen(IPAddress.Loopback, 0))
                .UseStartup<BadHeaderStartup>()
                .Build();
            try
            {
                Assert.Throws<NotSupportedException>(() => host.Start());
            }
            finally
            {
                host.Dispose();
            }
        }

        private static AllPrimitives BuildAllPrimitives()
        {
            return new AllPrimitives
            {
                Byte = 200, Short = 321, Int = 42, Long = 1234567890L, Float = 1.5f, Double = 2.75,
                Decimal = new decimal(3.14159), String = "hello world", Bool = true,
                DateTime = new DateTime(2024, 1, 15, 10, 30, 0, DateTimeKind.Utc), TimeSpan = new TimeSpan(1, 2, 3, 4, 5, 6)
            };
        }

        // Builds an OperationDescription whose request message carries a header with a
        // non-default MustUnderstand setting. The adapter must reject it (NotSupportedException)
        // instead of silently dropping the setting.
        private static OperationDescription BuildOperationWithMustUnderstandHeader()
        {
            var contract = new ContractDescription("IHeaderService", "http://tempuri.org/");
            contract.ContractType = typeof(Server.IHeaderService);

            var operationDescription = new OperationDescription("EchoHeader", contract);
            var message = new MessageDescription("http://tempuri.org/EchoHeader", MessageDirection.Input);
            message.Headers.Add(new MessageHeaderDescription("DevKey", "http://EchoNamespace.org/Echo")
            {
                MustUnderstand = true
            });
            operationDescription.Messages.Add(message);
            return operationDescription;
        }

        private ChannelFactory<T> CreateFactory<T>(string path) where T : class
        {
            var binding = new BasicHttpBinding();
            var factory = new ChannelFactory<T>(binding, new EndpointAddress(new Uri($"http://localhost:{GetHttpPort(_host)}{path}")));
            factory.Open();
            return factory;
        }

        // Mirrors UnitTests.Common's GetHttpPort (not referenced here - it is multi-TFM
        // and not buildable on this branch).
        private static int GetHttpPort(IWebHost webHost)
        {
            var uri = webHost.ServerFeatures.Get<IServerAddressesFeature>().Addresses
                .Select(a => new Uri(a))
                .FirstOrDefault(u => u.Scheme == "http");
            return uri?.Port ?? throw new NotSupportedException();
        }

        private static IWebHost StartHost()
        {
            var host = new WebHostBuilder()
                .UseKestrel(options => options.Listen(IPAddress.Loopback, 0))
                .UseStartup<Startup>()
                .Build();
            host.Start();
            return host;
        }
    }
}

namespace System.Text.Xml.CoreWCF.Tests
{
    // ASP.NET Core host wiring the CoreWCF service model. The adapter is opted in on the
    // server interfaces via [UseSystemTextXml].
    internal class Startup
    {
        public void ConfigureServices(IServiceCollection services)
        {
            services.AddServiceModelServices();
            services.AddSystemTextXmlCoreWcf();
        }

        public void Configure(IApplicationBuilder app)
        {
            app.UseServiceModel(builder =>
            {
                builder.AddService<Server.StxTypeService>();
                builder.AddServiceEndpoint<Server.StxTypeService, Server.ITypeService>(
                    new global::CoreWCF.BasicHttpBinding(), "/BasicWcfService/basichttp.svc");
                builder.AddService<Server.StxHeaderService>();
                builder.AddServiceEndpoint<Server.StxHeaderService, Server.IHeaderService>(
                    new global::CoreWCF.BasicHttpBinding(), "/HeaderService/header.svc");
            });
        }
    }

    // Host for the AdapterIsAppliedByCoreWcf test. Registers a service with a non-default
    // header setting; the adapter (if active) rejects it at host start.
    internal class BadHeaderStartup
    {
        public void ConfigureServices(IServiceCollection services)
        {
            services.AddServiceModelServices();
            services.AddSystemTextXmlCoreWcf();
        }

        public void Configure(IApplicationBuilder app)
        {
            app.UseServiceModel(builder =>
            {
                builder.AddService<Server.StxBadHeaderService>();
                builder.AddServiceEndpoint<Server.StxBadHeaderService, Server.IBadHeaderService>(
                    new global::CoreWCF.BasicHttpBinding(), "/BadService/bad.svc");
            });
        }
    }
}
