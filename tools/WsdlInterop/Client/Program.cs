using System.Reflection;
using System.ServiceModel;
using Wire;

if (args is not [string remote, string operation] || !Uri.TryCreate(remote, UriKind.Absolute, out var url)
    || url.Scheme != "http" || url.Host != "127.0.0.1" || url.AbsolutePath != "/delivery")
    throw new ArgumentException("Expected a loopback address and test case.");

const string FaultAction = "urn:example:dispatch/Problem";
var contract = typeof(Dispatch).GetMethod(nameof(Dispatch.SubmitAsync))!.GetCustomAttribute<FaultContractAttribute>();
if (contract is not { Name: "Problem", Namespace: "urn:example:problem", Action: FaultAction }
    || contract.DetailType != typeof(Problem))
    throw new InvalidOperationException("Unexpected generated fault metadata.");

var client = new DispatchClient(new BasicHttpBinding
{
    UseDefaultWebProxy = false,
    OpenTimeout = TimeSpan.FromSeconds(10),
    SendTimeout = TimeSpan.FromSeconds(15),
}, new EndpointAddress(url));
try
{
    bool derived = operation == "derived";
    Ticket value = new()
    {
        number = operation == "fault" ? -1 : 17, optional = null, nillable = null, empty = "",
        item = derived ? new Counted { name = "P & Q", count = 3 } : null,
    };
    Ticket received = operation switch
    {
        "wrapped" or "derived" or "fault" => (await client.SubmitAsync(new Submission(value))).receipt,
        "bare" => (await client.ReviewAsync(new BareRequest(value))).Reviewed,
        _ => throw new ArgumentException("Unknown test case."),
    };
    if (operation == "fault" || received is not { number: 17, optional: null, nillable: null, empty: "" } ||
        (derived ? received.item is not Counted { name: "P & Q", count: 3 } : received.item is not null))
        throw new InvalidDataException("Unexpected response.");
    Console.WriteLine(operation + " OK");
    await client.CloseAsync();
}
catch (FaultException<Problem> error) when (operation == "fault" && error.Detail.code == "BAD_NUMBER")
{
    if (!string.IsNullOrEmpty(error.Action) && error.Action != FaultAction)
        throw new InvalidOperationException("Unexpected received fault action.");
    Console.WriteLine($"fault OK BAD_NUMBER configured={contract.Action} received={error.Action ?? "(absent)"}");
}
finally
{
    client.Abort();
}
