using System.Collections.Concurrent;
using System.Text.Xml.Healthcare.Contracts.Tefca;
using CoreWCF;
using CoreWCF.Channels;

namespace System.Text.Xml.CoreWCF.Tests;

[MessageContract(IsWrapped = false)]
public sealed class DeferredAcceptMessage
{
    [MessageBodyMember(Name = "MCCI_IN000002UV01", Namespace = TefcaNamespaces.Hl7V3)]
    public XcpdAccept Value { get; set; }
}

[ServiceContract(Namespace = TefcaNamespaces.Hl7V3)]
[XmlSerializerFormat]
public interface ISubmitStock
{
    [OperationContract(Action = TefcaNamespaces.Iti55DeferredRequest, ReplyAction = TefcaNamespaces.Iti55Accept)]
    DeferredAcceptMessage Submit(XcpdQueryMessage message);
}

[ServiceContract(Namespace = TefcaNamespaces.Hl7V3)]
[XmlSerializerFormat]
public interface ISubmitReflection
{
    [UseSystemTextXml]
    [OperationContract(Action = TefcaNamespaces.Iti55DeferredRequest, ReplyAction = TefcaNamespaces.Iti55Accept)]
    DeferredAcceptMessage Submit(XcpdQueryMessage message);
}

[ServiceContract(Namespace = TefcaNamespaces.Hl7V3)]
[XmlSerializerFormat]
public interface ISubmitGenerated
{
    [UseSystemTextXml(typeof(TefcaXmlContext))]
    [OperationContract(Action = TefcaNamespaces.Iti55DeferredRequest, ReplyAction = TefcaNamespaces.Iti55Accept)]
    DeferredAcceptMessage Submit(XcpdQueryMessage message);
}

[ServiceContract(Namespace = TefcaNamespaces.Hl7V3)]
[XmlSerializerFormat]
public interface IReceiveStock
{
    [OperationContract(Action = TefcaNamespaces.Iti55DeferredResponse, ReplyAction = TefcaNamespaces.Iti55Accept)]
    DeferredAcceptMessage Receive(XcpdResultMessage message);
}

[ServiceContract(Namespace = TefcaNamespaces.Hl7V3)]
[XmlSerializerFormat]
public interface IReceiveReflection
{
    [UseSystemTextXml]
    [OperationContract(Action = TefcaNamespaces.Iti55DeferredResponse, ReplyAction = TefcaNamespaces.Iti55Accept)]
    DeferredAcceptMessage Receive(XcpdResultMessage message);
}

[ServiceContract(Namespace = TefcaNamespaces.Hl7V3)]
[XmlSerializerFormat]
public interface IReceiveGenerated
{
    [UseSystemTextXml(typeof(TefcaXmlContext))]
    [OperationContract(Action = TefcaNamespaces.Iti55DeferredResponse, ReplyAction = TefcaNamespaces.Iti55Accept)]
    DeferredAcceptMessage Receive(XcpdResultMessage message);
}
// The responder has no background sender. Release() is the barrier controlled
// by the test, which submits a separate request to the designated callback.
[ServiceBehavior(InstanceContextMode = InstanceContextMode.Single)]
public sealed class DeferredResponder(Uri callback, bool supported) : ISubmitStock, ISubmitReflection, ISubmitGenerated
{
    private readonly ConcurrentDictionary<string, XcpdRequest> _queued = new(StringComparer.Ordinal);

    internal int Queued => _queued.Count;

    public DeferredAcceptMessage Submit(XcpdQueryMessage message)
    {
        MessageHeaders headers = OperationContext.Current.IncomingMessageHeaders;
        var request = message.Request;
        if (headers.Action is not TefcaNamespaces.Iti55DeferredRequest ||
            request.ControlActProcess.QueryByParameter.ResponsePriorityCode.Code is not "D" ||
            request.RespondTo?.TypeCode is not "RSP" ||
            !string.Equals(request.RespondTo.Telecom.Value, callback.AbsoluteUri, StringComparison.Ordinal))
            throw new InvalidOperationException("Unexpected deferred destination or priority.");

        if (supported && !_queued.TryAdd(headers.MessageId.ToString(), request))
            throw new InvalidOperationException("Duplicate test submission.");
        return new() { Value = XcpdDeferred.AcknowledgeQuery(request.Id, supported) };
    }

    internal (Uri Destination, XcpdResponse Result) Release(string messageId)
    {
        if (!_queued.TryRemove(messageId, out var query)) throw new InvalidOperationException("No queued query.");
        var destination = new Uri(query.RespondTo.Telecom.Value, UriKind.Absolute);
        if (!destination.Equals(callback)) throw new InvalidOperationException("Untrusted callback.");
        var seed = query.ControlActProcess.QueryByParameter.QueryId.Extension switch
        {
            "QRY-0001" => 1,
            "QRY-0002" => 2,
            _ => throw new InvalidOperationException("Unexpected query."),
        };
        return (destination, XcpdFixtures.Response(query, XcpdOutcome.Match, seed));
    }
}

[ServiceBehavior(InstanceContextMode = InstanceContextMode.Single)]
public sealed class DeferredInitiator : IReceiveStock, IReceiveReflection, IReceiveGenerated
{
    internal sealed record Pending(string MessageId, string QueryRoot, string QueryExtension, string TargetRoot, string TargetExtension)
    {
        internal TaskCompletionSource<XcpdResponse> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly ConcurrentDictionary<string, Pending> _pending = new(StringComparer.Ordinal);

    internal int Outstanding => _pending.Count;
    internal int Received { get; private set; }
    internal Uri Destination { get; set; }

    internal Pending Track(string messageId, XcpdRequest query)
    {
        var id = query.ControlActProcess.QueryByParameter.QueryId;
        var pending = new Pending(messageId, id.Root, id.Extension, query.Id.Root, query.Id.Extension);
        if (!_pending.TryAdd(messageId, pending)) throw new InvalidOperationException("Duplicate test message ID.");
        return pending;
    }

    internal void Cancel(Pending pending)
    {
        if (_pending.TryRemove(new(pending.MessageId, pending))) pending.Completion.TrySetCanceled();
    }

    internal async Task<XcpdResponse> WaitAsync(Pending pending, TimeSpan timeout)
    {
        try { return await pending.Completion.Task.WaitAsync(timeout); }
        finally { Cancel(pending); }
    }

    public DeferredAcceptMessage Receive(XcpdResultMessage message)
    {
        Received++;
        MessageHeaders headers = OperationContext.Current.IncomingMessageHeaders;
        var result = message.Response;
        var query = result.ControlActProcess.QueryAck.QueryId;
        var echo = result.ControlActProcess.QueryByParameter.QueryId;
        var target = result.Acknowledgement.TargetMessage.Id;
        bool accepted = headers.Action is TefcaNamespaces.Iti55DeferredResponse &&
            headers.To == Destination && headers.MessageId is not null &&
            headers.RelatesTo?.ToString() is { } parent && _pending.TryGetValue(parent, out var owner) &&
            Same(query, owner.QueryRoot, owner.QueryExtension) && Same(echo, owner.QueryRoot, owner.QueryExtension) &&
            Same(target, owner.TargetRoot, owner.TargetExtension) && _pending.TryRemove(new(parent, owner)) &&
            owner.Completion.TrySetResult(result);
        return new() { Value = XcpdDeferred.AcknowledgeResult(result.Id, accepted) };
    }

    private static bool Same(XcpdIdentifier actual, string root, string extension) =>
        string.Equals(actual?.Root, root, StringComparison.Ordinal) &&
        string.Equals(actual?.Extension, extension, StringComparison.Ordinal);
}
