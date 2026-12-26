using CoreWCF;
using CoreWCF.Channels;
using CoreWCF.Description;
using System.Text;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.CoreWCF.Tests;

[ServiceContract, XmlSerializerFormat(Style = OperationFormatStyle.Rpc)]
public interface IRpcLayout
{
    [OperationContract]
    string Echo(string value);

    [OperationContract, XmlSerializerFormat(Style = OperationFormatStyle.Document)]
    string Document(string value);
}

[NonParallelizable]
public sealed class SoapLayoutTests
{
    [Test]
    public void Rpc_is_declined_at_validation_and_method_format_takes_priority()
    {
        var behavior = new UseCoreXmlAttribute();
        var operation = Description(typeof(IRpcLayout));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => behavior.Validate(operation)).Message.ShouldContain("RPC",Case.Sensitive);
        operation.SyncMethod = typeof(IRpcLayout).GetMethod(nameof(IRpcLayout.Document));
        behavior.Validate(operation);
    }
    [TestCase(typeof(Message))]
    [TestCase(typeof(MemoryStream))]
    public void Non_serializable_parts_never_replace_the_stock_formatter(Type type)
    {
        var behavior = new UseCoreXmlAttribute();
        var operation = Description();
        var body = operation.Messages[0].Body;
        body.Parts.Add(new MessagePartDescription("part", SoapLayoutHost.Ns) { Type = type });
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => behavior.Validate(operation));
        body.Parts.Clear();
        var reply = new MessageDescription(SoapLayoutHost.Reply, MessageDirection.Output);
        reply.Body.ReturnValue = new MessagePartDescription("result", SoapLayoutHost.Ns) { Type = type };
        operation.Messages.Add(reply);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => behavior.Validate(operation));
    }

    [Test]
    public void One_stream_per_direction_stays_with_CoreWcf_but_mixed_streams_are_declined()
    {
        var behavior = new UseCoreXmlAttribute();
        var operation = Description();
        var input = operation.Messages[0];
        input.Body.WrapperName = "Upload";
        input.Body.Parts.Add(new MessagePartDescription("data", SoapLayoutHost.Ns) { Type = typeof(Stream) });
        var reply = new MessageDescription(SoapLayoutHost.Reply, MessageDirection.Output);
        reply.Body.WrapperName = "Receipt";
        reply.Body.ReturnValue = new MessagePartDescription("result", SoapLayoutHost.Ns) { Type = typeof(Stream) };
        operation.Messages.Add(reply);
        behavior.Validate(operation);
        var extra = new MessagePartDescription("code", SoapLayoutHost.Ns) { Type = typeof(int), Index = 1 };
        input.Body.Parts.Add(extra);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => behavior.Validate(operation)).Message.ShouldContain("Stream",Case.Sensitive);
        input.Body.Parts.Remove(extra);
        reply.Body.Parts.Add(extra);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => behavior.Validate(operation)).Message.ShouldContain("Stream",Case.Sensitive);
        reply.Body.Parts.Clear();
        input.Headers.Add(new MessageHeaderDescription("data", SoapLayoutHost.Ns) { Type = typeof(Stream) });
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => behavior.Validate(operation));
    }

    [Test]
    public void Bare_and_wrapped_body_cardinality_excludes_the_void_container()
    {
        var behavior = new UseCoreXmlAttribute();
        var operation = Description();
        var body = operation.Messages[0].Body;
        body.ReturnValue = new MessagePartDescription("result", SoapLayoutHost.Ns) { Type = typeof(void) };
        behavior.Validate(operation);
        body.Parts.Add(new MessagePartDescription("id", SoapLayoutHost.Ns) { Type = typeof(int) });
        behavior.Validate(operation);
        body.Parts.Add(new MessagePartDescription("value", SoapLayoutHost.Ns) { Type = typeof(string), Index = 1 });
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => behavior.Validate(operation)).Message.ShouldContain("unwrapped",Case.Sensitive);
        body.WrapperName = "Wrapper";
        behavior.Validate(operation);
    }

    private static OperationDescription Description(Type contractType = null)
    {
        var contract = new ContractDescription("Layout", SoapLayoutHost.Ns)
        {
            ContractType = contractType ?? typeof(IReflectionLayout)
        };
        var operation = new OperationDescription("Exchange", contract);
        operation.Messages.Add(new MessageDescription(SoapLayoutHost.Call, MessageDirection.Input));
        return operation;
    }

    [Test]
    public async Task None_is_rejected_when_the_dispatch_binding_becomes_available()
    {
        await using var app = SoapLayoutHost.Create(MessageVersion.None, Encoding.UTF8);
        var error = await TestRecord.ExceptionAsync(() => app.StartAsync());
        error.ShouldNotBeNull();
        var rejection = error.GetBaseException().ShouldBeOfType<NotSupportedException>();
        rejection.Message.ShouldContain("MessageVersion.None",Case.Sensitive);
    }

    public static IEnumerable<object[]> Bindings()
    {
        foreach (int soap in new[] { 11, 12 })
        foreach (int addressing in new[] { 0, 10, 2004 })
        foreach (int charset in new[] { 65001, 1200, 1201 })
            yield return [soap, addressing, charset];
    }
    [TestCaseSource(nameof(Bindings))]
    public async Task Kestrel_exchanges_text_envelopes_with_the_selected_addressing_and_byte_order(int soap, int addressing, int charset)
    {
        UseCoreXmlAttribute.ClearConfiguredOperations();
        var version = SoapLayoutHost.Version(soap, addressing);
        var encoding = SoapLayoutHost.Codec(charset);
        await using var app = SoapLayoutHost.Create(version, encoding);
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        foreach (string mode in SoapLayoutHost.Modes)
        {
            using var request = SoapLayoutHost.Request(new Uri(client.BaseAddress, mode), version, encoding, out string id);
            using var response = await client.SendAsync(request);
            byte[] reply = await response.Content.ReadAsByteArrayAsync();
            SoapLayoutHost.Verify(response, reply, version, encoding, id);
        }
        var attached = UseCoreXmlAttribute.ConfiguredOperations
            .Where(d => string.Equals(d.Action, SoapLayoutHost.Call, StringComparison.Ordinal) &&
                Equals(d.Parent.ChannelDispatcher.MessageVersion, version) &&
                d.Parent.EndpointDispatcher.EndpointAddress.Uri.Port == client.BaseAddress.Port).ToArray();
        attached.Length.ShouldBe(2);
        CoreXml.TestSupport.ShouldlyTestExtensions.ShouldAllMatch(attached, d => d.Formatter.ShouldBeOfType<CoreXmlOperationFormatter>());
        await app.StopAsync();
    }
}
