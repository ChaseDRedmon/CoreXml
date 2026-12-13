using System.Text.Xml.Healthcare.Contracts.Tefca;
using System.Xml.Linq;
using CoreWCF.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static System.Text.Xml.CoreWCF.Tests.XcpdWire;

namespace System.Text.Xml.CoreWCF.Tests;

public sealed class DeferredDiscoveryTests
{
    private const string QueryAction = "urn:hl7-org:v3:PRPA_IN201305UV02:Deferred:CrossGatewayPatientDiscovery";
    private const string ResultAction = "urn:hl7-org:v3:PRPA_IN201306UV02:Deferred:CrossGatewayPatientDiscovery";
    private const string AckAction = "urn:hl7-org:v3:MCCI_IN000002UV01";

    [Theory]
    [InlineData("stock")]
    [InlineData("reflection")]
    [InlineData("generated")]
    public Task Reverse_delivery_requires_both_identifiers_and_releases_pending_state(string mode) =>
        WithGateways(mode, supported: true, async pair =>
        {
            var a = await pair.Send(1, "01-query-a");
            var b = await pair.Send(2, "02-query-b");
            Assert.NotEqual(a.MessageId, b.MessageId, StringComparer.Ordinal);
            Assert.NotEqual(a.QueryExtension, b.QueryExtension, StringComparer.Ordinal);
            Assert.Equal(2, pair.Responder.Queued);
            Assert.Equal(2, pair.Initiator.Outstanding);
            Assert.False(a.Completion.Task.IsCompleted);
            Assert.False(b.Completion.Task.IsCompleted);

            var (toB, responseB) = pair.Responder.Release(b.MessageId);
            Assert.Equal(pair.Initiator.Destination, toB);
            await pair.Deliver(toB, responseB, a.MessageId, "03-wrong-parent", "AE");
            await pair.Deliver(toB, responseB, NewId(), "04-unknown-parent", "AE");
            Assert.False(a.Completion.Task.IsCompleted);
            Assert.False(b.Completion.Task.IsCompleted);
            Assert.Equal(2, pair.Initiator.Outstanding);
            await pair.Deliver(toB, responseB, b.MessageId, "05-result-b", "AA");
            Match(await pair.Initiator.WaitAsync(b, TimeSpan.FromSeconds(5)), "0002");
            Assert.False(a.Completion.Task.IsCompleted);
            Assert.Equal(1, pair.Initiator.Outstanding);
            Assert.Equal(1, pair.Responder.Queued);

            await pair.Deliver(toB, responseB, b.MessageId, "06-duplicate-b", "AE");
            var (toA, responseA) = pair.Responder.Release(a.MessageId);
            var act = responseA.ControlActProcess;
            var actual = act.QueryAck.QueryId;
            act.QueryAck.QueryId = new() { Root = XcpdFixtures.Unserved, Extension = actual.Extension };
            await pair.Deliver(toA, responseA, a.MessageId, "07-wrong-root", "AE");
            act.QueryAck.QueryId = new() { Root = actual.Root, Extension = b.QueryExtension };
            await pair.Deliver(toA, responseA, a.MessageId, "08-wrong-query", "AE");
            act.QueryAck.QueryId = actual;
            act.QueryByParameter.QueryId = responseB.ControlActProcess.QueryByParameter.QueryId;
            await pair.Deliver(toA, responseA, a.MessageId, "09-wrong-echo", "AE");
            act.QueryByParameter.QueryId = actual;
            var target = responseA.Acknowledgement.TargetMessage.Id;
            responseA.Acknowledgement.TargetMessage.Id = responseB.Acknowledgement.TargetMessage.Id;
            await pair.Deliver(toA, responseA, a.MessageId, "10-wrong-target", "AE");
            responseA.Acknowledgement.TargetMessage.Id = target;
            Assert.False(a.Completion.Task.IsCompleted);
            Assert.Equal(1, pair.Initiator.Outstanding);

            await pair.Deliver(toA, responseA, a.MessageId, "11-result-a", "AA");
            Match(await pair.Initiator.WaitAsync(a, TimeSpan.FromSeconds(5)), "0001");

            var expired = await pair.Send(1, "12-expire");
            await Assert.ThrowsAsync<TimeoutException>(() => pair.Initiator.WaitAsync(expired, TimeSpan.Zero));
            Assert.True(expired.Completion.Task.IsCanceled);
            Assert.Equal(0, pair.Initiator.Outstanding);
            var (toLate, late) = pair.Responder.Release(expired.MessageId);
            await pair.Deliver(toLate, late, expired.MessageId, "13-late", "AE");
            Assert.True(expired.Completion.Task.IsCanceled);
            Assert.Equal(10, pair.Initiator.Received);
        });

    [Theory]
    [InlineData("stock")]
    [InlineData("reflection")]
    [InlineData("generated")]
    public Task Unsupported_deferred_option_returns_application_error_without_a_callback(string mode) =>
        WithGateways(mode, supported: false, async pair =>
        {
            var pending = await pair.Send(1, "14-unsupported");
            Assert.True(pending.Completion.Task.IsCanceled);
            Assert.Equal(0, pair.Initiator.Received);
            Assert.Throws<InvalidOperationException>(() => pair.Responder.Release(pending.MessageId));
        });

    private static void Match(XcpdResponse result, string key)
    {
        var process = result.ControlActProcess;
        Assert.Equal("QRY-" + key, process.QueryAck.QueryId.Extension);
        Assert.Equal("RSP-" + key, result.Id.Extension);
        var patient = Assert.Single(process.Subjects).RegistrationEvent.Subject1.Patient;
        Assert.Equal("MPI-" + key, Assert.Single(patient.Ids).Extension);
    }

    private static string NewId() => $"urn:uuid:{Guid.NewGuid():D}";

    internal sealed record Pair(string Mode, bool Supported, DeferredInitiator Initiator, DeferredResponder Responder,
        HttpClient Queries, HttpClient Results)
    {
        internal async Task<DeferredInitiator.Pending> Send(int seed, string step)
        {
            var query = XcpdDeferred.Query(seed, Initiator.Destination);
            var pending = Initiator.Track(NewId(), query);
            XElement body = Write(query, Mode);
            Assert.Equal(Hl7 + "PRPA_IN201305UV02", body.Name);
            Assert.Equal("D", (string)body.Descendants(Hl7 + "responsePriorityCode").Single().Attribute("code"));
            Assert.Equal(Initiator.Destination.AbsoluteUri,
                (string)body.Element(Hl7 + "respondTo").Element(Hl7 + "telecom").Attribute("value"));
            var ack = await PostAsync(Queries, "discover", QueryAction, AckAction,
                $"deferred-{Mode}-{step}", body, pending.MessageId);
            CheckAck(ack, query.Id, Supported ? "CA" : "AE");
            if (!Supported)
            {
                var detail = Assert.Single(ack.Descendants(Hl7 + "acknowledgementDetail"));
                Assert.Equal("E", (string)detail.Attribute("typeCode"));
                Assert.Equal("NS250", (string)detail.Element(Hl7 + "code").Attribute("code"));
                Assert.Equal("Unsupported processing mode", detail.Element(Hl7 + "text").Value);
                Initiator.Cancel(pending);
            }
            return pending;
        }

        internal async Task Deliver(Uri to, XcpdResponse result, string relatesTo, string step, string expected)
        {
            Assert.Equal(Initiator.Destination, to);
            var body = Write(result, Mode);
            Assert.Equal(Hl7 + "PRPA_IN201306UV02", body.Name);
            var ack = await PostAsync(Results, to.AbsoluteUri, ResultAction, AckAction,
                $"deferred-{Mode}-{step}", body, NewId(), relatesTo);
            CheckAck(ack, result.Id, expected);
        }

        private void CheckAck(XElement body, XcpdIdentifier target, string expected)
        {
            Assert.Equal(Hl7 + "MCCI_IN000002UV01", body.Name);
            Assert.Equal("MCCI_IN000002UV01", (string)body.Element(Hl7 + "interactionId").Attribute("extension"));
            var ack = Assert.Single(body.Elements(Hl7 + "acknowledgement"));
            Assert.Equal(expected, (string)ack.Element(Hl7 + "typeCode").Attribute("code"));
            var id = ack.Element(Hl7 + "targetMessage").Element(Hl7 + "id");
            Assert.Equal(target.Root, (string)id.Attribute("root"));
            Assert.Equal(target.Extension, (string)id.Attribute("extension"));
            Assert.Equal(expected, Read<XcpdAccept>(body, Mode).Acknowledgement.TypeCode.Code);
        }
    }

    internal static async Task WithGateways(string mode, bool supported, Func<Pair, Task> run)
    {
        var owner = new DeferredInitiator();
        using var callback = Start((builder, binding) =>
        {
            builder.AddService<DeferredInitiator>(s => s.DebugBehavior.IncludeExceptionDetailInFaults = true);
            switch (mode)
            {
                case "stock": builder.AddServiceEndpoint<DeferredInitiator, IReceiveStock>(binding, "/receive"); break;
                case "reflection": builder.AddServiceEndpoint<DeferredInitiator, IReceiveReflection>(binding, "/receive"); break;
                case "generated": builder.AddServiceEndpoint<DeferredInitiator, IReceiveGenerated>(binding, "/receive"); break;
                default: throw new ArgumentOutOfRangeException(nameof(mode));
            }
        }, services => services.AddSingleton(owner));
        using var results = XcpdWire.Client(callback);
        owner.Destination = new Uri(results.BaseAddress, "receive");
        var responder = new DeferredResponder(owner.Destination, supported);
        using var gateway = Start((builder, binding) =>
        {
            builder.AddService<DeferredResponder>(s => s.DebugBehavior.IncludeExceptionDetailInFaults = true);
            switch (mode)
            {
                case "stock": builder.AddServiceEndpoint<DeferredResponder, ISubmitStock>(binding, "/discover"); break;
                case "reflection": builder.AddServiceEndpoint<DeferredResponder, ISubmitReflection>(binding, "/discover"); break;
                case "generated": builder.AddServiceEndpoint<DeferredResponder, ISubmitGenerated>(binding, "/discover"); break;
                default: throw new ArgumentOutOfRangeException(nameof(mode));
            }
        }, services => services.AddSingleton(responder));
        using var queries = XcpdWire.Client(gateway);
        Assert.NotEqual(queries.BaseAddress, results.BaseAddress);
        await run(new(mode, supported, owner, responder, queries, results));
        Assert.Equal(0, owner.Outstanding);
        Assert.Equal(0, responder.Queued);
    }
}
