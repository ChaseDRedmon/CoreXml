// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
//
// System.Text.Xml.CoreWCF sample.
//
// Demonstrates using the adapter:
//   1. Opt-in: [UseSystemTextXml] on an operation method opts that operation into the
//      STX serializer for body and header serialization. (CoreWCF discovers operation
//      behaviors on the operation method, not the contract.) The attribute is the sole
//      opt-in; no service registration is required.
//   2. A request: a standard System.ServiceModel client calls EchoHeader, sending
//      APIKey in a header, and receives EchoKey in the response header.
//
// The server is CoreWCF (1.9.2) + this adapter; the client is the stock WCF client.

using System;
using System.Net;
using System.ServiceModel;
using System.Text.Xml.CoreWCF;
using global::CoreWCF.Configuration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;

namespace System.Text.Xml.CoreWCF.Sample
{
    // ---- Contract (server side: CoreWCF + adapter opt-in) ----
    [global::CoreWCF.ServiceContract(Namespace = "http://tempuri.org/")]
    [global::CoreWCF.XmlSerializerFormat]
    public interface IHeaderService
    {
        [UseSystemTextXml]
        [global::CoreWCF.OperationContract] HeaderResponse EchoHeader(HeaderRequest req);
    }

    [global::CoreWCF.MessageContract]
    public class HeaderRequest
    {
        [global::CoreWCF.MessageBodyMember] public string Text { get; set; }
        [global::CoreWCF.MessageHeader(Name = "DevKey", Namespace = "http://EchoNamespace.org/Echo")] public string APIKey { get; set; }
    }

    [global::CoreWCF.MessageContract]
    public class HeaderResponse
    {
        [global::CoreWCF.MessageBodyMember] public string Text { get; set; }
        [global::CoreWCF.MessageHeader(Name = "EchoKey", Namespace = "http://EchoNamespace.org/Echo")] public string EchoKey { get; set; }
    }

    public class StxHeaderService : IHeaderService
    {
        public HeaderResponse EchoHeader(HeaderRequest req) => new HeaderResponse { Text = req.Text, EchoKey = req.APIKey };
    }

    // ---- Contract (client side: standard System.ServiceModel) ----
    namespace Client
    {
        [System.ServiceModel.ServiceContract(Namespace = "http://tempuri.org/")]
        [System.ServiceModel.XmlSerializerFormat]
        public interface IHeaderService
        {
            [System.ServiceModel.OperationContract] HeaderResponse EchoHeader(HeaderRequest req);
        }

        [System.ServiceModel.MessageContract]
        public class HeaderRequest
        {
            [System.ServiceModel.MessageBodyMember] public string Text { get; set; }
            [System.ServiceModel.MessageHeader(Name = "DevKey", Namespace = "http://EchoNamespace.org/Echo")] public string APIKey { get; set; }
        }

        [System.ServiceModel.MessageContract]
        public class HeaderResponse
        {
            [System.ServiceModel.MessageBodyMember] public string Text { get; set; }
            [System.ServiceModel.MessageHeader(Name = "EchoKey", Namespace = "http://EchoNamespace.org/Echo")] public string EchoKey { get; set; }
        }
    }

    // ---- ASP.NET Core host wiring CoreWCF ----
    internal sealed class Startup
    {
        public static void ConfigureServices(IServiceCollection services)
        {
            services.AddServiceModelServices();
        }

        public static void Configure(IApplicationBuilder app)
        {
            app.UseServiceModel(builder =>
            {
                builder.AddService<StxHeaderService>();
                builder.AddServiceEndpoint<StxHeaderService, IHeaderService>(
                    new global::CoreWCF.BasicHttpBinding(), "/HeaderService/header.svc");
            });
        }
    }

    public static class Program
    {
        public static int Main()
        {
            var host = new WebHostBuilder()
                .UseKestrel(options => options.Listen(IPAddress.Loopback, 0))
                .UseStartup<Startup>()
                .Build();
            host.Start();

            try
            {
                var port = GetHttpPort(host);
                var factory = new ChannelFactory<Client.IHeaderService>(
                    new BasicHttpBinding(),
                    new EndpointAddress(new Uri($"http://localhost:{port}/HeaderService/header.svc")));
                factory.Open();
                var client = factory.CreateChannel();

                // One request: send APIKey in a header, receive EchoKey in the response header.
                var req = new Client.HeaderRequest { Text = "hello", APIKey = "secret" };
                var resp = client.EchoHeader(req);

                Console.WriteLine($"Text (body):    {resp.Text}");
                Console.WriteLine($"EchoKey (header): {resp.EchoKey}");

                var ok = string.Equals(resp.Text, "hello", StringComparison.Ordinal) && string.Equals(resp.EchoKey, "secret", StringComparison.Ordinal);
                Console.WriteLine(ok ? "PASS" : "FAIL");
                factory.Close();
                return ok ? 0 : 1;
            }
            finally
            {
                host.Dispose();
            }
        }

        private static int GetHttpPort(IWebHost webHost)
        {
            var uri = webHost.ServerFeatures.Get<IServerAddressesFeature>().Addresses
                .Select(a => new Uri(a))
                .FirstOrDefault(u => string.Equals(u.Scheme, "http", StringComparison.Ordinal));
            return uri?.Port ?? throw new NotSupportedException();
        }
    }
}
