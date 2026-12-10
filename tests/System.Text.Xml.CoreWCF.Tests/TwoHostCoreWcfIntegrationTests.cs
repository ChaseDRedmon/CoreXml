// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System;
using System.Globalization;
using System.Linq;
using System.Net;
using System.ServiceModel;
using System.Text.Xml.Serialization;
using System.Threading.Tasks;
using global::CoreWCF.Configuration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;
using NativeXmlAttribute = System.Xml.Serialization.XmlAttributeAttribute;
using NativeXmlElement = System.Xml.Serialization.XmlElementAttribute;
using NativeXmlRoot = System.Xml.Serialization.XmlRootAttribute;

namespace System.Text.Xml.CoreWCF.Tests
{
    [XmlRoot("SoapTransferPacket", Namespace = "http://tempuri.org/")]
    [NativeXmlRoot("SoapTransferPacket", Namespace = "http://tempuri.org/")]
    public sealed class SoapTransferPacket
    {
        [XmlAttribute("id")]
        [NativeXmlAttribute("id")]
        public string Id { get; set; } = string.Empty;

        [XmlElement("HopCount", Namespace = "http://tempuri.org/")]
        [NativeXmlElement("HopCount", Namespace = "http://tempuri.org/")]
        public int HopCount { get; set; }

        [XmlElement("Payload", Namespace = "http://tempuri.org/")]
        [NativeXmlElement("Payload", Namespace = "http://tempuri.org/")]
        public string Payload { get; set; } = string.Empty;

        [XmlElement("Amount", Namespace = "http://tempuri.org/")]
        [NativeXmlElement("Amount", Namespace = "http://tempuri.org/")]
        public decimal Amount { get; set; }

        [XmlElement("Trail", Namespace = "http://tempuri.org/")]
        [NativeXmlElement("Trail", Namespace = "http://tempuri.org/")]
        public string Trail { get; set; } = string.Empty;
    }

    [XmlSerializable(typeof(SoapTransferPacket))]
    public sealed partial class TwoHostSoapXmlContext : XmlSerializerContext;

    namespace TwoHostServer
    {
        [global::CoreWCF.ServiceContract(Namespace = "http://tempuri.org/", Name = "ITwoHostSoapBackend")]
        [global::CoreWCF.XmlSerializerFormat]
        public interface IBackendReflectionService
        {
            [UseSystemTextXml]
            [global::CoreWCF.OperationContract]
            SoapTransferPacket Process(SoapTransferPacket packet);
        }

        [global::CoreWCF.ServiceContract(Namespace = "http://tempuri.org/", Name = "ITwoHostSoapBackend")]
        [global::CoreWCF.XmlSerializerFormat]
        public interface IBackendSourceGenService
        {
            [UseSystemTextXml(typeof(TwoHostSoapXmlContext))]
            [global::CoreWCF.OperationContract]
            SoapTransferPacket Process(SoapTransferPacket packet);
        }

        public sealed class BackendReflectionService : IBackendReflectionService
        {
            public SoapTransferPacket Process(SoapTransferPacket packet) => BackendLogic.Apply(packet);
        }

        public sealed class BackendSourceGenService : IBackendSourceGenService
        {
            public SoapTransferPacket Process(SoapTransferPacket packet) => BackendLogic.Apply(packet);
        }

        internal static class BackendLogic
        {
            public static SoapTransferPacket Apply(SoapTransferPacket packet)
            {
                packet.HopCount += 1;
                packet.Amount += 10.25m;
                packet.Trail += "->backend";
                return packet;
            }
        }

        [global::CoreWCF.ServiceContract(Namespace = "http://tempuri.org/", Name = "ITwoHostSoapGateway")]
        [global::CoreWCF.XmlSerializerFormat]
        public interface IGatewayReflectionService
        {
            [UseSystemTextXml]
            [global::CoreWCF.OperationContract]
            SoapTransferPacket Relay(SoapTransferPacket packet);
        }

        [global::CoreWCF.ServiceContract(Namespace = "http://tempuri.org/", Name = "ITwoHostSoapGateway")]
        [global::CoreWCF.XmlSerializerFormat]
        public interface IGatewaySourceGenService
        {
            [UseSystemTextXml(typeof(TwoHostSoapXmlContext))]
            [global::CoreWCF.OperationContract]
            SoapTransferPacket Relay(SoapTransferPacket packet);
        }

        public sealed class GatewayBackendTarget(string backendEndpointUrl)
        {
            public string BackendEndpointUrl { get; } = backendEndpointUrl;
        }

        [global::CoreWCF.ServiceBehavior(InstanceContextMode = global::CoreWCF.InstanceContextMode.PerCall)]
        public sealed class GatewayReflectionService(GatewayBackendTarget target) : IGatewayReflectionService
        {
            public SoapTransferPacket Relay(SoapTransferPacket packet) =>
                GatewayRelayHelper.Relay(target.BackendEndpointUrl, packet);
        }

        [global::CoreWCF.ServiceBehavior(InstanceContextMode = global::CoreWCF.InstanceContextMode.PerCall)]
        public sealed class GatewaySourceGenService(GatewayBackendTarget target) : IGatewaySourceGenService
        {
            public SoapTransferPacket Relay(SoapTransferPacket packet) =>
                GatewayRelayHelper.Relay(target.BackendEndpointUrl, packet);
        }

        internal static class GatewayRelayHelper
        {
            public static SoapTransferPacket Relay(string backendEndpointUrl, SoapTransferPacket packet)
            {
                packet.HopCount += 1;
                packet.Trail += "->gateway-in";

                var binding = new BasicHttpBinding(BasicHttpSecurityMode.None)
                {
                    MaxReceivedMessageSize = 16 * 1024 * 1024,
                };
                var factory = new ChannelFactory<TwoHostClient.IBackendClient>(binding, new EndpointAddress(backendEndpointUrl));
                try
                {
                    TwoHostClient.IBackendClient proxy = factory.CreateChannel();
                    try
                    {
                        SoapTransferPacket reply = proxy.Process(packet);
                        reply.HopCount += 1;
                        reply.Trail += "->gateway-out";
                        return reply;
                    }
                    finally
                    {
                        CloseClientObject((ICommunicationObject)proxy);
                    }
                }
                finally
                {
                    CloseClientObject(factory);
                }
            }

            internal static void CloseClientObject(ICommunicationObject communicationObject)
            {
                if (communicationObject.State == CommunicationState.Faulted)
                {
                    communicationObject.Abort();
                    return;
                }

                try
                {
                    communicationObject.Close();
                }
                catch
                {
                    communicationObject.Abort();
                }
            }
        }
    }

    namespace TwoHostClient
    {
        [ServiceContract(Namespace = "http://tempuri.org/", Name = "ITwoHostSoapBackend")]
        [XmlSerializerFormat]
        public interface IBackendClient
        {
            [OperationContract]
            SoapTransferPacket Process(SoapTransferPacket packet);
        }

        [ServiceContract(Namespace = "http://tempuri.org/", Name = "ITwoHostSoapGateway")]
        [XmlSerializerFormat]
        public interface IGatewayClient
        {
            [OperationContract]
            SoapTransferPacket Relay(SoapTransferPacket packet);
        }
    }

    /// <summary>
    /// Two-application in-process CoreWCF SOAP integration tests verifying end-to-end XML
    /// serialization/deserialization between two independent Kestrel/CoreWCF hosts over real HTTP/SOAP.
    /// </summary>
    public sealed class TwoHostCoreWcfIntegrationTests
    {
        [Theory]
        [InlineData(false, false)]
        [InlineData(true, true)]
        [InlineData(true, false)]
        [InlineData(false, true)]
        public async Task Two_corewcf_hosts_pipe_soap_xml_back_and_forth_with_full_round_trip_fidelity(
            bool gatewaySourceGen, bool backendSourceGen)
        {
            await using WebApplication backendApp = await StartBackendHostAsync(backendSourceGen);
            string backendUrl = GetBaseUrl(backendApp) + "/backend.svc";

            await using WebApplication gatewayApp = await StartGatewayHostAsync(gatewaySourceGen, backendUrl);
            string gatewayUrl = GetBaseUrl(gatewayApp) + "/gateway.svc";

            var input = new SoapTransferPacket
            {
                Id = string.Create(CultureInfo.InvariantCulture, $"SOAP-{(gatewaySourceGen ? "G" : "R")}-{(backendSourceGen ? "G" : "R")}"),
                HopCount = 0,
                Payload = "SOAP & XML <Interop> \"Café\" 日本語 🚀",
                Amount = 125.50m,
                Trail = "client",
            };

            var binding = new BasicHttpBinding(BasicHttpSecurityMode.None)
            {
                MaxReceivedMessageSize = 16 * 1024 * 1024,
            };
            var factory = new ChannelFactory<TwoHostClient.IGatewayClient>(binding, new EndpointAddress(gatewayUrl));
            SoapTransferPacket result;
            try
            {
                TwoHostClient.IGatewayClient proxy = factory.CreateChannel();
                try
                {
                    result = proxy.Relay(input);
                }
                finally
                {
                    TwoHostServer.GatewayRelayHelper.CloseClientObject((ICommunicationObject)proxy);
                }
            }
            finally
            {
                TwoHostServer.GatewayRelayHelper.CloseClientObject(factory);
            }

            Assert.NotNull(result);
            Assert.Equal(input.Id, result.Id);
            Assert.Equal(3, result.HopCount);
            Assert.Equal(input.Payload, result.Payload);
            Assert.Equal(135.75m, result.Amount);
            Assert.Equal("client->gateway-in->backend->gateway-out", result.Trail);
        }

        private static async Task<WebApplication> StartBackendHostAsync(bool useSourceGen)
        {
            WebApplicationBuilder builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseKestrel(options =>
            {
                options.AllowSynchronousIO = false;
                options.Listen(IPAddress.Loopback, 0);
            });
            builder.Services.AddServiceModelServices();

            WebApplication app = builder.Build();
            var binding = new global::CoreWCF.BasicHttpBinding(global::CoreWCF.Channels.BasicHttpSecurityMode.None)
            {
                MaxReceivedMessageSize = 16 * 1024 * 1024,
            };
            app.UseServiceModel(sm =>
            {
                if (useSourceGen)
                {
                    sm.AddService<TwoHostServer.BackendSourceGenService>();
                    sm.AddServiceEndpoint<TwoHostServer.BackendSourceGenService, TwoHostServer.IBackendSourceGenService>(binding, "/backend.svc");
                }
                else
                {
                    sm.AddService<TwoHostServer.BackendReflectionService>();
                    sm.AddServiceEndpoint<TwoHostServer.BackendReflectionService, TwoHostServer.IBackendReflectionService>(binding, "/backend.svc");
                }
            });

            await app.StartAsync();
            return app;
        }

        private static async Task<WebApplication> StartGatewayHostAsync(bool useSourceGen, string backendUrl)
        {
            WebApplicationBuilder builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseKestrel(options =>
            {
                options.AllowSynchronousIO = false;
                options.Listen(IPAddress.Loopback, 0);
            });
            builder.Services.AddSingleton(new TwoHostServer.GatewayBackendTarget(backendUrl));
            builder.Services.AddTransient<TwoHostServer.GatewayReflectionService>();
            builder.Services.AddTransient<TwoHostServer.GatewaySourceGenService>();
            builder.Services.AddServiceModelServices();

            WebApplication app = builder.Build();
            var binding = new global::CoreWCF.BasicHttpBinding(global::CoreWCF.Channels.BasicHttpSecurityMode.None)
            {
                MaxReceivedMessageSize = 16 * 1024 * 1024,
            };
            app.UseServiceModel(sm =>
            {
                if (useSourceGen)
                {
                    sm.AddService<TwoHostServer.GatewaySourceGenService>();
                    sm.AddServiceEndpoint<TwoHostServer.GatewaySourceGenService, TwoHostServer.IGatewaySourceGenService>(binding, "/gateway.svc");
                }
                else
                {
                    sm.AddService<TwoHostServer.GatewayReflectionService>();
                    sm.AddServiceEndpoint<TwoHostServer.GatewayReflectionService, TwoHostServer.IGatewayReflectionService>(binding, "/gateway.svc");
                }
            });

            await app.StartAsync();
            return app;
        }

        private static string GetBaseUrl(WebApplication app)
        {
            IServerAddressesFeature feature = app.Services.GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()!;
            return feature.Addresses.First();
        }
    }
}
