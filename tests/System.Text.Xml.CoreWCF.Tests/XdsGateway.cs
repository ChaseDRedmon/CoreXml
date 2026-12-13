// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Globalization;
using System.Net;
using System.Text.Xml.Healthcare.Contracts.Tefca;
using CoreWCF;
using CoreWCF.Channels;
using CoreWCF.Configuration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using static System.Text.Xml.Healthcare.Contracts.Tefca.XdsMetadataFixtures;

namespace System.Text.Xml.CoreWCF.Tests;

// Single-client synthetic receiver. Each test owns its service instance and ephemeral port.
[ServiceBehavior(InstanceContextMode = InstanceContextMode.Single)]
public sealed class XdsGateway : INativeTefcaSoap12Service, IStxReflectionTefcaSoap12Service, IStxSourceGenTefcaSoap12Service
{
    private int _calls;

    internal int Calls => Volatile.Read(ref _calls);
    internal string DeliveryCode { get; set; }
    internal Iti38AdhocQueryRequest LastQuery { get; private set; }
    internal Iti39RetrieveDocumentSetRequest LastRetrieve { get; private set; }
    internal Iti80SoapRequestMessage LastDelivery { get; private set; }

    public Iti55SoapResponseMessage Iti55(Iti55SoapRequestMessage request) =>
        new TefcaSoap12ServiceImpl().Iti55(request);

    public Iti38SoapResponseMessage Iti38(Iti38SoapRequestMessage request)
    {
        LastQuery = request.Request;
        Interlocked.Increment(ref _calls);
        return new() { Response = QueryResult() };
    }

    public Iti39SoapResponseMessage Iti39(Iti39SoapRequestMessage request)
    {
        LastRetrieve = request.Request;
        Interlocked.Increment(ref _calls);
        return new() { Response = RetrievalResult() };
    }

    public Iti80SoapResponseMessage Iti80(Iti80SoapRequestMessage request)
    {
        LastDelivery = request;
        Interlocked.Increment(ref _calls);
        var submit = request.Request.SubmitObjectsRequest;
        string slot = Value(submit.RequestSlotList.Slots, "homeCommunityId");
        if (!string.Equals(request.HomeCommunityBlock.HomeCommunityId, slot, StringComparison.Ordinal) ||
            !string.Equals(slot, TefcaSyntheticFixtures.SyntheticResponderCommunityOid, StringComparison.Ordinal))
            throw new InvalidDataException("Inconsistent synthetic destination.");
        var documents = request.Request.Documents;
        var entries = submit.RegistryObjectList.ExtrinsicObjects;
        if (entries.Count != documents.Count) throw new InvalidDataException("Unmatched document.");
        foreach (var entry in entries)
        {
            byte[] bytes = documents.Single(d => string.Equals(d.Id, entry.Id, StringComparison.Ordinal)).Content;
            if (!string.Equals(Value(entry.Slots, "hash"), DocumentHash(bytes), StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(Value(entry.Slots, "size"), bytes.Length.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal))
                return new() { Response = DeliveryResult("XDSRepositoryMetadataError") };
        }
        return new() { Response = DeliveryResult(DeliveryCode) };
    }

    internal static string Value(List<EbXmlSlot> slots, string name) =>
        slots.Single(s => string.Equals(s.Name, name, StringComparison.Ordinal)).ValueList.Values.Single();

    internal IWebHost Open(string mode)
    {
        const int limit = 4 * 1024 * 1024;
        var host = new WebHostBuilder()
            .UseKestrel(options => options.Listen(IPAddress.Loopback, 0))
            .ConfigureLogging(services => services.ClearProviders())
            .ConfigureServices(services =>
            {
                services.AddServiceModelServices();
                services.AddSingleton(this);
            })
            .Configure(app => app.UseServiceModel(builder =>
            {
                builder.AddService<XdsGateway>();
                AddEndpoint("/query", new TextMessageEncodingBindingElement(MessageVersion.Soap12WSAddressing10, Encoding.UTF8));
                var mtom = new MtomMessageEncodingBindingElement(MessageVersion.Soap12WSAddressing10, Encoding.UTF8)
                {
                    MaxBufferSize = limit,
                };
                mtom.ReaderQuotas.MaxArrayLength = limit;
                mtom.ReaderQuotas.MaxStringContentLength = limit;
                AddEndpoint("/documents", mtom);

                void AddEndpoint(string route, MessageEncodingBindingElement encoder)
                {
                    var binding = new CustomBinding(encoder,
                        new HttpTransportBindingElement { MaxReceivedMessageSize = limit, MaxBufferSize = limit });
                    switch (mode)
                    {
                        case "stock": builder.AddServiceEndpoint<XdsGateway, INativeTefcaSoap12Service>(binding, route); break;
                        case "reflection": builder.AddServiceEndpoint<XdsGateway, IStxReflectionTefcaSoap12Service>(binding, route); break;
                        case "generated": builder.AddServiceEndpoint<XdsGateway, IStxSourceGenTefcaSoap12Service>(binding, route); break;
                        default: throw new ArgumentOutOfRangeException(nameof(mode));
                    }
                }
            })).Build();
        host.Start();
        return host;
    }

    internal static HttpClient Connect(IWebHost host) => new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
    {
        BaseAddress = new Uri(host.ServerFeatures.Get<IServerAddressesFeature>().Addresses.Single()),
        Timeout = TimeSpan.FromSeconds(30),
    };
}
