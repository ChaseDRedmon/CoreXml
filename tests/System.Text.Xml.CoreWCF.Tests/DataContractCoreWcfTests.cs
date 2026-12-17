// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.Net;
using System.Runtime.Serialization;
using System.ServiceModel;
using System.Text.Xml.Serialization;
using global::CoreWCF.Configuration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace System.Text.Xml.CoreWCF.Tests
{
    [DataContract(Name = "DcStatus", Namespace = "urn:corewcf:dc")]
    public enum CoreWcfDcStatus
    {
        [EnumMember(Value = "open")]
        Open = 0,
        [EnumMember(Value = "closed")]
        Closed = 1
    }

    [DataContract(Namespace = "urn:corewcf:dc")]
    [KnownType(typeof(CoreWcfDcDerivedDetail))]
    public class CoreWcfDcBaseDetail
    {
        [DataMember(Order = 0)]
        public string Code { get; set; }
    }

    [DataContract(Name = "ExtendedDetail", Namespace = "urn:corewcf:dc:ext")]
    public sealed class CoreWcfDcDerivedDetail : CoreWcfDcBaseDetail
    {
        [DataMember(Order = 0)]
        public string Notes { get; set; }
    }

    [DataContract(Namespace = "urn:corewcf:dc")]
    public sealed class CoreWcfDcOrder
    {
        [DataMember(Order = 0, IsRequired = true)]
        public string OrderId { get; set; }

        [DataMember(Order = 1)]
        public CoreWcfDcStatus Status { get; set; }

        [DataMember(Order = 2)]
        public DateTimeOffset PlacedAt { get; set; }

        [DataMember(Order = 3)]
        public List<string> Items { get; set; }

        [DataMember(Order = 4)]
        public Dictionary<string, int> Quantities { get; set; }

        [DataMember(Order = 5)]
        public CoreWcfDcBaseDetail Detail { get; set; }
    }

    [DataContract(Namespace = "urn:corewcf:dc", IsReference = true)]
    public sealed class CoreWcfDcLinkedNode
    {
        [DataMember(Order = 0)]
        public string Name { get; set; }

        [DataMember(Order = 1)]
        public CoreWcfDcLinkedNode Next { get; set; }
    }

    [XmlSourceGenerationOptions(UseDataContractAttributes = true)]
    [XmlSerializable(typeof(CoreWcfDcOrder))]
    [XmlSerializable(typeof(CoreWcfDcLinkedNode))]
    public partial class CoreWcfDataContractContext : XmlSerializerContext;

    namespace DcServer
    {
        // Note: NO [XmlSerializerFormat] — standard WCF DataContract service!
        [global::CoreWCF.ServiceContract(Namespace = "http://dc.example.org/")]
        public interface IDataContractSoapService
        {
            [UseSystemTextXml]
            [global::CoreWCF.OperationContract]
            CoreWcfDcOrder EchoOrderReflection(CoreWcfDcOrder order);

            [UseSystemTextXml(typeof(CoreWcfDataContractContext))]
            [global::CoreWCF.OperationContract]
            CoreWcfDcOrder EchoOrderGenerated(CoreWcfDcOrder order);

            [UseSystemTextXml(PreserveObjectReferences = true)]
            [global::CoreWCF.OperationContract]
            CoreWcfDcLinkedNode EchoCycle(CoreWcfDcLinkedNode node);
        }

        public sealed class DataContractSoapService : IDataContractSoapService
        {
            public CoreWcfDcOrder EchoOrderReflection(CoreWcfDcOrder order) => order;
            public CoreWcfDcOrder EchoOrderGenerated(CoreWcfDcOrder order) => order;
            public CoreWcfDcLinkedNode EchoCycle(CoreWcfDcLinkedNode node) => node;
        }
    }

    namespace DcClient
    {
        // Stock WCF System.ServiceModel client using BCL DataContractSerializer!
        [System.ServiceModel.ServiceContract(Namespace = "http://dc.example.org/")]
        public interface IDataContractSoapService
        {
            [System.ServiceModel.OperationContract]
            CoreWcfDcOrder EchoOrderReflection(CoreWcfDcOrder order);

            [System.ServiceModel.OperationContract]
            CoreWcfDcOrder EchoOrderGenerated(CoreWcfDcOrder order);

            [System.ServiceModel.OperationContract]
            CoreWcfDcLinkedNode EchoCycle(CoreWcfDcLinkedNode node);
        }
    }

    public sealed class DataContractCoreWcfTests : IDisposable
    {
        private readonly IWebHost _host;
        private readonly string _baseAddress;

        public DataContractCoreWcfTests()
        {
            _host = new WebHostBuilder()
                .UseKestrel(options => options.Listen(IPAddress.Loopback, 0))
                .UseStartup<DataContractStartup>()
                .Build();
            _host.Start();
            _baseAddress = _host.ServerFeatures.Get<IServerAddressesFeature>().Addresses
                .First();
        }

        public void Dispose()
        {
            _host.Dispose();
        }

        [Theory]
        [InlineData(11)]
        [InlineData(12)]
        public void DataContract_operations_interoperate_with_stock_Wcf_DataContract_client(int soapVersion)
        {
            System.ServiceModel.Channels.Binding binding = soapVersion == 11
                ? new BasicHttpBinding()
                : new WSHttpBinding(SecurityMode.None);
            string path = soapVersion == 11 ? "/dc/soap11" : "/dc/soap12";

            using var factory = new ChannelFactory<DcClient.IDataContractSoapService>(
                binding,
                new EndpointAddress(_baseAddress + path));
            DcClient.IDataContractSoapService client = factory.CreateChannel();

            var order = new CoreWcfDcOrder
            {
                OrderId = "DC-1001",
                Status = CoreWcfDcStatus.Closed,
                PlacedAt = new DateTimeOffset(2026, 8, 20, 9, 45, 0, TimeSpan.FromHours(-5)),
                Items = ["widget", "gadget"],
                Quantities = new Dictionary<string, int>(StringComparer.Ordinal) { ["widget"] = 3, ["gadget"] = 5 },
                Detail = new CoreWcfDcDerivedDetail { Code = "EXT", Notes = "cross-ns-derived" }
            };

            CoreWcfDcOrder reflReply = client.EchoOrderReflection(order);
            Assert.Equal("DC-1001", reflReply.OrderId);
            Assert.Equal(CoreWcfDcStatus.Closed, reflReply.Status);
            Assert.Equal(order.PlacedAt, reflReply.PlacedAt);
            Assert.Equal(["widget", "gadget"], reflReply.Items);
            Assert.Equal(3, reflReply.Quantities["widget"]);
            Assert.Equal(5, reflReply.Quantities["gadget"]);
            var reflDerived = Assert.IsType<CoreWcfDcDerivedDetail>(reflReply.Detail);
            Assert.Equal("EXT", reflDerived.Code);
            Assert.Equal("cross-ns-derived", reflDerived.Notes);

            CoreWcfDcOrder genReply = client.EchoOrderGenerated(order);
            Assert.Equal("DC-1001", genReply.OrderId);
            Assert.Equal(CoreWcfDcStatus.Closed, genReply.Status);
            Assert.Equal(order.PlacedAt, genReply.PlacedAt);
            var genDerived = Assert.IsType<CoreWcfDcDerivedDetail>(genReply.Detail);
            Assert.Equal("cross-ns-derived", genDerived.Notes);

            var cycle = new CoreWcfDcLinkedNode { Name = "ring" };
            cycle.Next = cycle;
            CoreWcfDcLinkedNode cycleReply = client.EchoCycle(cycle);
            Assert.Equal("ring", cycleReply.Name);
            Assert.Same(cycleReply, cycleReply.Next);
        }

        private sealed class DataContractStartup
        {
            public void ConfigureServices(IServiceCollection services)
            {
                services.AddServiceModelServices();
            }

            public void Configure(IApplicationBuilder app)
            {
                app.UseServiceModel(builder =>
                {
                    builder.AddService<DcServer.DataContractSoapService>();
                    builder.AddServiceEndpoint<DcServer.DataContractSoapService, DcServer.IDataContractSoapService>(
                        new global::CoreWCF.BasicHttpBinding(), "/dc/soap11");
                    builder.AddServiceEndpoint<DcServer.DataContractSoapService, DcServer.IDataContractSoapService>(
                        new global::CoreWCF.WSHttpBinding(global::CoreWCF.SecurityMode.None), "/dc/soap12");
                });
            }
        }
    }
}
