// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Net;
using System.Net.Http.Headers;
using System.Runtime.Serialization;
using System.Text.Xml.Serialization;
using System.Xml;
using CoreWCF;
using CoreWCF.Channels;
using CoreWCF.Configuration;
using CoreWCF.Description;
using CoreWCF.Dispatcher;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Bcl = System.Xml.Serialization;

namespace System.Text.Xml.CoreWCF.Tests;

// Conflicting names make it possible to distinguish the three serializers on the wire.
[DataContract(Name = "DataProblem", Namespace = SoapBoundaryHost.Namespace)]
[Bcl.XmlType("XmlProblem", Namespace = SoapBoundaryHost.Namespace)]
[XmlRoot("AdapterProblem", Namespace = SoapBoundaryHost.Namespace)]
public sealed class BoundaryDetail
{
    [DataMember(Name = "DataCode")]
    [Bcl.XmlElement("XmlCode", Namespace = SoapBoundaryHost.Namespace)]
    [XmlElement("AdapterCode", Namespace = SoapBoundaryHost.Namespace)]
    public int Code { get; set; }
}

[MessageContract(WrapperName = "Packet", WrapperNamespace = SoapBoundaryHost.Namespace)]
public sealed class BoundaryHeader
{
    [MessageHeader(Namespace = SoapBoundaryHost.Namespace)]
    public string Ticket { get; set; }

    [MessageBodyMember(Namespace = SoapBoundaryHost.Namespace)]
    public int Id { get; set; }
}

[ServiceContract(Name = "Boundary", Namespace = SoapBoundaryHost.Namespace), XmlSerializerFormat]
public interface IStandardBoundary
{
    [OperationContract(Action = SoapBoundaryHost.Namespace + "/Echo")]
    string Echo(string text, int? count);

    [OperationContract(Action = SoapBoundaryHost.Namespace + "/Number")]
    int? Number(int? value);

    [OperationContract(Action = SoapBoundaryHost.Namespace + "/Header")]
    BoundaryHeader Header(BoundaryHeader request);

    [OperationContract(Action = SoapBoundaryHost.Namespace + "/Fail")]
    [FaultContract(typeof(BoundaryDetail), Name = "DataIssue", Namespace = SoapBoundaryHost.Namespace)]
    void Fail();

    [OperationContract(Action = SoapBoundaryHost.Namespace + "/FailXml")]
    [XmlSerializerFormat(SupportFaults = true)]
    [FaultContract(typeof(BoundaryDetail), Name = "XmlIssue", Namespace = SoapBoundaryHost.Namespace)]
    void FailXml();
}

[ServiceContract(Name = "Boundary", Namespace = SoapBoundaryHost.Namespace), XmlSerializerFormat]
public interface IAdapterBoundary
{
    [UseSystemTextXml]
    [OperationContract(Action = SoapBoundaryHost.Namespace + "/Echo")]
    string Echo(string text, int? count);

    [UseSystemTextXml]
    [OperationContract(Action = SoapBoundaryHost.Namespace + "/Number")]
    int? Number(int? value);

    [UseSystemTextXml]
    [OperationContract(Action = SoapBoundaryHost.Namespace + "/Header")]
    BoundaryHeader Header(BoundaryHeader request);

    [UseSystemTextXml]
    [OperationContract(Action = SoapBoundaryHost.Namespace + "/Fail")]
    [FaultContract(typeof(BoundaryDetail), Name = "DataIssue", Namespace = SoapBoundaryHost.Namespace)]
    void Fail();

    [UseSystemTextXml]
    [OperationContract(Action = SoapBoundaryHost.Namespace + "/FailXml")]
    [XmlSerializerFormat(SupportFaults = true)]
    [FaultContract(typeof(BoundaryDetail), Name = "XmlIssue", Namespace = SoapBoundaryHost.Namespace)]
    void FailXml();
}

public sealed class BoundaryService : IStandardBoundary, IAdapterBoundary
{
    private int _calls;
    internal int Calls => Volatile.Read(ref _calls);

    public string Echo(string text, int? count)
    {
        Interlocked.Increment(ref _calls);
        return text is null && count is null ? null : $"{text ?? "-"}|{count}";
    }

    public int? Number(int? value)
    {
        Interlocked.Increment(ref _calls);
        return value;
    }

    public BoundaryHeader Header(BoundaryHeader request)
    {
        Interlocked.Increment(ref _calls);
        return request;
    }

    public void Fail() => Reject(41);
    public void FailXml() => Reject(42);

    private void Reject(int code)
    {
        Interlocked.Increment(ref _calls);
        throw new FaultException<BoundaryDetail>(new BoundaryDetail { Code = code }, "Rejected");
    }
}

internal sealed class SoapBoundaryHost(int soap, bool adapter)
{
    internal const string Namespace = "urn:example:boundary";
    internal readonly BoundaryService Service = new();
    internal readonly MessageVersion Version = soap == 11 ? MessageVersion.Soap11 : MessageVersion.Soap12;
    private ServiceHostBase _host;

    internal WebApplication Create()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
        builder.Services.AddSingleton(Service);
        builder.Services.AddServiceModelServices().AddServiceModelMetadata();
        builder.Services.AddSingleton<IServiceBehavior, UseRequestHeadersForMetadataAddressBehavior>();
        var app = builder.Build();
        app.Services.GetRequiredService<ServiceMetadataBehavior>().HttpGetEnabled = true;
        ((IApplicationBuilder)app).UseServiceModel(services =>
        {
            var binding = new CustomBinding(new TextMessageEncodingBindingElement(Version, Encoding.UTF8),
                new HttpTransportBindingElement());
            services.AddService<BoundaryService>();
            if (adapter)
                services.AddServiceEndpoint<BoundaryService, IAdapterBoundary>(binding, "/boundary");
            else
                services.AddServiceEndpoint<BoundaryService, IStandardBoundary>(binding, "/boundary");
            services.ConfigureServiceHostBase<BoundaryService>(host => _host = host);
        });
        return app;
    }

    internal OperationFormatter Formatter(string operation)
    {
        var dispatch = _host.ChannelDispatchers.OfType<ChannelDispatcher>()
            .SelectMany(c => c.Endpoints).SelectMany(e => e.DispatchRuntime.Operations)
            .Single(o => string.Equals(o.Name, operation, StringComparison.Ordinal));
        var formatter = (OperationFormatter)dispatch.Formatter;
        if (adapter ? formatter is not StxOperationFormatter : !string.Equals(formatter.GetType().Name, "XmlSerializerOperationFormatter", StringComparison.Ordinal))
            throw new InvalidDataException(formatter.GetType().FullName);
        return formatter;
    }

    internal string Serialize(string operation, params object[] args)
    {
        using var message = Formatter(operation).SerializeRequest(Version, args);
        // Match CoreWCF HttpChannelHelpers.PrepareHttpSend. With no WS-Addressing
        // the HTTP header carries the action, never an XML addressing/none block.
        if (!Equals(Version.Addressing, AddressingVersion.None) ||
            !string.Equals(message.Headers.Action, Namespace + "/" + operation, StringComparison.Ordinal))
            throw new InvalidDataException("Unexpected addressing or action.");
        message.Headers.Action = null;
        message.Headers.To = null;
        using var memory = new MemoryStream();
        using (var writer = XmlDictionaryWriter.CreateTextWriter(memory, Encoding.UTF8, ownsStream: false))
            message.WriteMessage(writer);
        return Encoding.UTF8.GetString(memory.ToArray());
    }

    internal HttpRequestMessage Request(string operation, string parts) =>
        Post(operation, $"""
            <s:Envelope xmlns:s="{Version.Envelope.Namespace}" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
              <s:Body><{operation} xmlns="{Namespace}">{parts}</{operation}></s:Body>
            </s:Envelope>
            """);

    internal HttpRequestMessage Post(string operation, string xml)
    {
        bool soap11 = Equals(Version.Envelope, EnvelopeVersion.Soap11);
        var request = new HttpRequestMessage(HttpMethod.Post, "/boundary")
        {
            Content = new ByteArrayContent(Encoding.UTF8.GetBytes(xml))
        };
        string action = $"\"{Namespace}/{operation}\"";
        var type = new MediaTypeHeaderValue(soap11 ? "text/xml" : "application/soap+xml") { CharSet = "utf-8" };
        if (soap11) request.Headers.Add("SOAPAction", action);
        else type.Parameters.Add(new NameValueHeaderValue("action", action));
        request.Content.Headers.ContentType = type;
        return request;
    }
}
