using CoreWCF;
using System.Text.Xml.CoreWCF;

namespace Literal;

[ServiceContract(Name = "Dispatch", Namespace = Names.Service), XmlSerializerFormat(SupportFaults = true)]
public interface IStock
{
    [OperationContract(Action = Names.Service + "/Submit", ReplyAction = Names.Service + "/SubmitResponse")]
    [FaultContract(typeof(Problem), Name = "Problem", Namespace = Names.Error, Action = Names.Service + "/Problem")]
    Confirmation Submit(Submission request);

    [OperationContract(Action = Names.Service + "/Review", ReplyAction = Names.Service + "/Reviewed")]
    BareResponse Review(BareRequest request);
}

[ServiceContract(Name = "Dispatch", Namespace = Names.Service), XmlSerializerFormat(SupportFaults = true)]
public interface IReflection
{
    [UseSystemTextXml]
    [OperationContract(Action = Names.Service + "/Submit", ReplyAction = Names.Service + "/SubmitResponse")]
    [FaultContract(typeof(Problem), Name = "Problem", Namespace = Names.Error, Action = Names.Service + "/Problem")]
    Confirmation Submit(Submission request);

    [UseSystemTextXml]
    [OperationContract(Action = Names.Service + "/Review", ReplyAction = Names.Service + "/Reviewed")]
    BareResponse Review(BareRequest request);
}

[ServiceContract(Name = "Dispatch", Namespace = Names.Service), XmlSerializerFormat(SupportFaults = true)]
public interface IGenerated
{
    [UseSystemTextXml(typeof(ExportContext))]
    [OperationContract(Action = Names.Service + "/Submit", ReplyAction = Names.Service + "/SubmitResponse")]
    [FaultContract(typeof(Problem), Name = "Problem", Namespace = Names.Error, Action = Names.Service + "/Problem")]
    Confirmation Submit(Submission request);

    [UseSystemTextXml(typeof(ExportContext))]
    [OperationContract(Action = Names.Service + "/Review", ReplyAction = Names.Service + "/Reviewed")]
    BareResponse Review(BareRequest request);
}

[ServiceBehavior(Name = "Delivery", Namespace = Names.Service)]
public sealed class DispatchService : IStock, IReflection, IGenerated
{
    // The harness issues one request at a time in each isolated host process.
    private static int _invocations;
    internal static int Invocations => Volatile.Read(ref _invocations);

    public Confirmation Submit(Submission request)
    {
        Interlocked.Increment(ref _invocations);
        if (request.Ticket.Number < 0)
            throw new FaultException<Problem>(new Problem { Code = "BAD_NUMBER" },
                new FaultReason("Invalid number"), new FaultCode("Client"), Names.Service + "/Problem");
        return new() { Receipt = Check(request.Ticket) };
    }

    public BareResponse Review(BareRequest request)
    {
        Interlocked.Increment(ref _invocations);
        return new() { Item = Check(request.Item) };
    }

    private static Ticket Check(Ticket ticket)
    {
        if (ticket is not { Number: 17, Optional: null, Nillable: null, Empty: "" } ||
            (ticket.Item is not null && ticket.Item is not Counted { Count: 3, Name: "P & Q" }))
            throw new InvalidOperationException("Unexpected ticket");
        return ticket;
    }
}
