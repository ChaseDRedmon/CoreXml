// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Net;
using System.Net.Http.Headers;
using System.Text.Xml.Healthcare.Contracts.Carequality;
using System.Text.Xml.Healthcare.Contracts.Tefca;
using System.Xml;
using CoreWCF;
using CoreWCF.Channels;
using CoreWCF.Configuration;
using CoreWCF.Dispatcher;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace System.Text.Xml.CoreWCF.Tests;

[MessageContract(IsWrapped = false)]
public sealed class TefcaXuaQuery
{
    [MessageHeader(Name = "Security", Namespace = CarequalityNamespaces.Wsse)]
    public WsseSecurityHeader Security { get; set; }

    [MessageBodyMember(Name = "PRPA_IN201305UV02", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdRequest Request { get; set; }
}

[ServiceContract(Namespace = TefcaNamespaces.Hl7V3), XmlSerializerFormat]
public interface IXuaStock
{
    [OperationContract(Action = TefcaNamespaces.Iti55Action, ReplyAction = TefcaNamespaces.Iti55ReplyAction)]
    XcpdResultMessage Discover(TefcaXuaQuery query);
}

[ServiceContract(Namespace = TefcaNamespaces.Hl7V3), XmlSerializerFormat]
public interface IXuaReflection
{
    [UseSystemTextXml]
    [OperationContract(Action = TefcaNamespaces.Iti55Action, ReplyAction = TefcaNamespaces.Iti55ReplyAction)]
    XcpdResultMessage Discover(TefcaXuaQuery query);
}

[ServiceContract(Namespace = TefcaNamespaces.Hl7V3), XmlSerializerFormat]
public interface IXuaGenerated
{
    [UseSystemTextXml(typeof(TefcaXmlContext))]
    [OperationContract(Action = TefcaNamespaces.Iti55Action, ReplyAction = TefcaNamespaces.Iti55ReplyAction)]
    XcpdResultMessage Discover(TefcaXuaQuery query);
}

// Test-only loopback. Record the deserialized claims without authorizing them.
public sealed class TefcaXuaService : IXuaStock, IXuaReflection, IXuaGenerated
{
    private TefcaXuaQuery _last;
    private int _calls;
    internal TefcaXuaQuery Last => Volatile.Read(ref _last);
    internal int Calls => Volatile.Read(ref _calls);

    public XcpdResultMessage Discover(TefcaXuaQuery query)
    {
        Volatile.Write(ref _last, query);
        Interlocked.Increment(ref _calls);
        var result = XcpdFixtures.Response(query.Request, XcpdOutcome.Match);
        result.CreationTime.Value = "20261201120001+0000";
        return new() { Response = result };
    }
}

internal sealed class TefcaXuaHost
{
    internal readonly TefcaXuaService Service = new();
    private ServiceHostBase _model;

    internal IWebHost Open(string mode) => XcpdWire.Start((builder, binding) =>
    {
        builder.AddService<TefcaXuaService>();
        switch (mode)
        {
            case "stock": builder.AddServiceEndpoint<TefcaXuaService, IXuaStock>(binding, "/discover"); break;
            case "reflection": builder.AddServiceEndpoint<TefcaXuaService, IXuaReflection>(binding, "/discover"); break;
            case "generated": builder.AddServiceEndpoint<TefcaXuaService, IXuaGenerated>(binding, "/discover"); break;
            default: throw new ArgumentException(mode, nameof(mode));
        }
        builder.ConfigureServiceHostBase<TefcaXuaService>(model => _model = model);
    }, services => services.AddSingleton(Service));

    internal static TefcaXuaQuery Query(string purpose, bool holder)
    {
        XcpdRequest request = XcpdFixtures.Request();
        request.CreationTime.Value = "20261201120000+0000";
        return new() { Request = request, Security = TefcaXuaFixtures.Create(request, purpose, holder) };
    }

    internal byte[] Envelope(HttpClient client, string mode, TefcaXuaQuery query, string id)
    {
        var dispatch = _model.ChannelDispatchers.OfType<ChannelDispatcher>()
            .SelectMany(d => d.Endpoints).SelectMany(e => e.DispatchRuntime.Operations)
            .Single(op => string.Equals(op.Action, TefcaNamespaces.Iti55Action, StringComparison.Ordinal));
        var formatter = (OperationFormatter)dispatch.Formatter;
        if (!string.Equals(formatter.GetType().Name, mode is "stock" ? "XmlSerializerOperationFormatter" :
            "StxOperationFormatter", StringComparison.Ordinal)) throw new InvalidDataException("Wrong formatter.");

        using var message = formatter.SerializeRequest(MessageVersion.Soap12WSAddressing10, [query]);
        message.Headers.MessageId = new UniqueId(id);
        message.Headers.To = new Uri(client.BaseAddress, "/discover");
        message.Headers.ReplyTo = new EndpointAddress("http://www.w3.org/2005/08/addressing/anonymous");
        using var bytes = new MemoryStream();
        using (var writer = XmlDictionaryWriter.CreateTextWriter(bytes, Encoding.UTF8, ownsStream: false))
            message.WriteMessage(writer);
        return bytes.ToArray();
    }

    internal static async Task<byte[]> Send(HttpClient client, byte[] bytes)
    {
        using var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/soap+xml") { CharSet = "utf-8" };
        content.Headers.ContentType.Parameters.Add(new NameValueHeaderValue("action", $"\"{TefcaNamespaces.Iti55Action}\""));
        using var response = await client.PostAsync("/discover", content);
        var reply = await response.Content.ReadAsByteArrayAsync();
        if (response.StatusCode != HttpStatusCode.OK ||
            !string.Equals(response.Content.Headers.ContentType?.MediaType, "application/soap+xml", StringComparison.Ordinal))
            throw new InvalidDataException($"Synthetic fixture rejected ({response.StatusCode}) {Encoding.UTF8.GetString(reply)}");
        return reply;
    }
}
