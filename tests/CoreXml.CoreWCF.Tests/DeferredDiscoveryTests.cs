using CoreXml.Healthcare.Contracts.Tefca;
using System.Xml.Linq;
using CoreWCF.Configuration;
using Microsoft.Extensions.DependencyInjection;
using static CoreXml.CoreWCF.Tests.XcpdWire;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.CoreWCF.Tests;

public sealed class DeferredDiscoveryTests
{
    private const string QueryAction = "urn:hl7-org:v3:PRPA_IN201305UV02:Deferred:CrossGatewayPatientDiscovery";
    private const string ResultAction = "urn:hl7-org:v3:PRPA_IN201306UV02:Deferred:CrossGatewayPatientDiscovery";
    private const string AckAction = "urn:hl7-org:v3:MCCI_IN000002UV01";
    [TestCase("stock")]
    [TestCase("reflection")]
    [TestCase("generated")]
    public Task Reverse_delivery_requires_both_identifiers_and_releases_pending_state(string mode) =>
        WithGateways(mode, supported: true, async pair =>
        {
            var a = await pair.Send(1, "01-query-a");
            var b = await pair.Send(2, "02-query-b");
            Assert.That(b.MessageId, Is.Not.EqualTo(a.MessageId));
            Assert.That(b.QueryExtension, Is.Not.EqualTo(a.QueryExtension));
            pair.Responder.Queued.ShouldBe(2);
            pair.Initiator.Outstanding.ShouldBe(2);
            a.Completion.Task.IsCompleted.ShouldBeFalse();
            b.Completion.Task.IsCompleted.ShouldBeFalse();

            var (toB, responseB) = pair.Responder.Release(b.MessageId);
            toB.ShouldBe(pair.Initiator.Destination);
            await pair.Deliver(toB, responseB, a.MessageId, "03-wrong-parent", "AE");
            await pair.Deliver(toB, responseB, NewId(), "04-unknown-parent", "AE");
            a.Completion.Task.IsCompleted.ShouldBeFalse();
            b.Completion.Task.IsCompleted.ShouldBeFalse();
            pair.Initiator.Outstanding.ShouldBe(2);
            await pair.Deliver(toB, responseB, b.MessageId, "05-result-b", "AA");
            Match(await pair.Initiator.WaitAsync(b, TimeSpan.FromSeconds(5)), "0002");
            a.Completion.Task.IsCompleted.ShouldBeFalse();
            pair.Initiator.Outstanding.ShouldBe(1);
            pair.Responder.Queued.ShouldBe(1);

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
            a.Completion.Task.IsCompleted.ShouldBeFalse();
            pair.Initiator.Outstanding.ShouldBe(1);

            await pair.Deliver(toA, responseA, a.MessageId, "11-result-a", "AA");
            Match(await pair.Initiator.WaitAsync(a, TimeSpan.FromSeconds(5)), "0001");

            var expired = await pair.Send(1, "12-expire");
            await ShouldlyTestExtensions.ShouldThrowExactAsync<TimeoutException>(() => pair.Initiator.WaitAsync(expired, TimeSpan.Zero));
            expired.Completion.Task.IsCanceled.ShouldBeTrue();
            pair.Initiator.Outstanding.ShouldBe(0);
            var (toLate, late) = pair.Responder.Release(expired.MessageId);
            await pair.Deliver(toLate, late, expired.MessageId, "13-late", "AE");
            expired.Completion.Task.IsCanceled.ShouldBeTrue();
            pair.Initiator.Received.ShouldBe(10);
        });
    [TestCase("stock")]
    [TestCase("reflection")]
    [TestCase("generated")]
    public Task Unsupported_deferred_option_returns_application_error_without_a_callback(string mode) =>
        WithGateways(mode, supported: false, async pair =>
        {
            var pending = await pair.Send(1, "14-unsupported");
            pending.Completion.Task.IsCanceled.ShouldBeTrue();
            pair.Initiator.Received.ShouldBe(0);
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => pair.Responder.Release(pending.MessageId));
        });

    private static void Match(XcpdResponse result, string key)
    {
        var process = result.ControlActProcess;
        process.QueryAck.QueryId.Extension.ShouldBe("QRY-" + key);
        result.Id.Extension.ShouldBe("RSP-" + key);
        var patient = process.Subjects.ShouldHaveSingleItem().RegistrationEvent.Subject1.Patient;
        patient.Ids.ShouldHaveSingleItem().Extension.ShouldBe("MPI-" + key);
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
            body.Name.ShouldBe(Hl7 + "PRPA_IN201305UV02");
            ((string)body.Descendants(Hl7 + "responsePriorityCode").Single().Attribute("code")).ShouldBe("D");
            ((string)body.Element(Hl7 + "respondTo").Element(Hl7 + "telecom").Attribute("value")).ShouldBe(Initiator.Destination.AbsoluteUri);
            var ack = await PostAsync(Queries, "discover", QueryAction, AckAction,
                $"deferred-{Mode}-{step}", body, pending.MessageId);
            CheckAck(ack, query.Id, Supported ? "CA" : "AE");
            if (!Supported)
            {
                var detail = ack.Descendants(Hl7 + "acknowledgementDetail").ShouldHaveSingleItem();
                ((string)detail.Attribute("typeCode")).ShouldBe("E");
                ((string)detail.Element(Hl7 + "code").Attribute("code")).ShouldBe("NS250");
                detail.Element(Hl7 + "text").Value.ShouldBe("Unsupported processing mode");
                Initiator.Cancel(pending);
            }
            return pending;
        }

        internal async Task Deliver(Uri to, XcpdResponse result, string relatesTo, string step, string expected)
        {
            to.ShouldBe(Initiator.Destination);
            var body = Write(result, Mode);
            body.Name.ShouldBe(Hl7 + "PRPA_IN201306UV02");
            var ack = await PostAsync(Results, to.AbsoluteUri, ResultAction, AckAction,
                $"deferred-{Mode}-{step}", body, NewId(), relatesTo);
            CheckAck(ack, result.Id, expected);
        }

        private void CheckAck(XElement body, XcpdIdentifier target, string expected)
        {
            body.Name.ShouldBe(Hl7 + "MCCI_IN000002UV01");
            ((string)body.Element(Hl7 + "interactionId").Attribute("extension")).ShouldBe("MCCI_IN000002UV01");
            var ack = body.Elements(Hl7 + "acknowledgement").ShouldHaveSingleItem();
            ((string)ack.Element(Hl7 + "typeCode").Attribute("code")).ShouldBe(expected);
            var id = ack.Element(Hl7 + "targetMessage").Element(Hl7 + "id");
            ((string)id.Attribute("root")).ShouldBe(target.Root);
            ((string)id.Attribute("extension")).ShouldBe(target.Extension);
            Read<XcpdAccept>(body, Mode).Acknowledgement.TypeCode.Code.ShouldBe(expected);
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
        results.BaseAddress.ShouldNotBe(queries.BaseAddress);
        await run(new(mode, supported, owner, responder, queries, results));
        owner.Outstanding.ShouldBe(0);
        responder.Queued.ShouldBe(0);
    }
}
