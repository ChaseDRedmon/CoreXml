using System.Security.Claims;
using System.Text.Xml.CoreWCF;
using System.Text.Xml.Healthcare.Contracts.Carequality;
using System.Text.Xml.Healthcare.Contracts.Tefca;
using System.Xml.Linq;
using CoreWCF;

namespace Xua;

[MessageContract(IsWrapped = false)]
public sealed class Query
{
    [MessageHeader(Name = "Security", Namespace = CarequalityNamespaces.Wsse)]
    public WsseSecurityHeader Security { get; set; } = null!;

    [MessageBodyMember(Name = "PRPA_IN201305UV02", Namespace = TefcaNamespaces.Hl7V3)]
    public Iti55PatientDiscoveryRequest Body { get; set; } = null!;
}

[MessageContract(IsWrapped = false)]
public sealed class Acknowledgement
{
    [MessageBodyMember(Name = "Receipt", Namespace = Names.Application)]
    public string Value { get; set; } = null!;
}

internal static class Names
{
    internal const string Application = "urn:example:xua";
    internal const string Read = Application + ":read";
    internal const string Reply = Application + ":received";
    internal const string Organization = "urn:oasis:names:tc:xspa:1.0:subject:organization";
    internal const string Role = "urn:oasis:names:tc:xacml:2.0:subject:role";
    internal const string Display = "urn:oasis:names:tc:xspa:1.0:subject:subject-id";
}

[ServiceContract(Namespace = Names.Application), XmlSerializerFormat]
public interface IStock
{
    [OperationContract(Action = Names.Read, ReplyAction = Names.Reply)]
    Acknowledgement Read(Query message);
}

[ServiceContract(Namespace = Names.Application), XmlSerializerFormat]
public interface IReflection
{
    [UseSystemTextXml]
    [OperationContract(Action = Names.Read, ReplyAction = Names.Reply)]
    Acknowledgement Read(Query message);
}

[ServiceContract(Namespace = Names.Application), XmlSerializerFormat]
public interface IGenerated
{
    [UseSystemTextXml(typeof(CarequalityXmlContext))]
    [OperationContract(Action = Names.Read, ReplyAction = Names.Reply)]
    Acknowledgement Read(Query message);
}

public sealed class Observations
{
    internal int Calls;
    internal string? Last;
}

public sealed class Service(IHttpContextAccessor accessor, Observations observed) : IStock, IReflection, IGenerated
{
    public Acknowledgement Read(Query message)
    {
        Interlocked.Increment(ref observed.Calls);
        var context = accessor.HttpContext ?? throw new InvalidOperationException("Missing HTTP context.");
        var verified = context.Features.Get<Verified>() ?? throw new InvalidOperationException("No validated token.");
        var principal = context.User;
        if (!ReferenceEquals(principal, verified.User) || principal.Identity?.IsAuthenticated != true ||
            !string.Equals(principal.FindFirstValue(ClaimTypes.NameIdentifier), "synthetic-47", StringComparison.Ordinal) ||
            !string.Equals(principal.FindFirstValue(Names.Display), "Zoë & 李", StringComparison.Ordinal) ||
            !principal.FindAll(Names.Organization).Select(c => c.Value).SequenceEqual(["North", "South", "West"], StringComparer.Ordinal) ||
            principal.Claims.Any(c => !string.Equals(c.Issuer, Receiver.Issuer, StringComparison.Ordinal)))
            throw new InvalidDataException("Unexpected validated claim projection.");
        XElement role = XElement.Parse(principal.FindAll(Names.Role).Single().Value);
        if (role.Name != XName.Get("Role", "urn:hl7-org:v3") ||
            !string.Equals((string?)role.Attribute("code"), "46255001", StringComparison.Ordinal) ||
            !string.Equals((string?)role.Attribute("codeSystem"), "2.16.840.1.113883.6.96", StringComparison.Ordinal))
            throw new InvalidDataException("Unexpected role claim.");

        // Diagnostic comparison only. The identity comes exclusively from the verifier.
        var assertion = message.Security.Assertion;
        if (!string.Equals(message.Body.Id?.Extension, "MSG-ITI55-REQ-0001", StringComparison.Ordinal) ||
            !string.Equals(assertion?.Id, verified.AssertionId, StringComparison.Ordinal) ||
            assertion?.AttributeStatements is not [var first, var second] ||
            first.Attributes is not [_, var organization, _, _] ||
            second.Attributes is not [var more, var coded] ||
            !string.Equals(organization.Name, Names.Organization, StringComparison.Ordinal) ||
            !string.Equals(more.Name, Names.Organization, StringComparison.Ordinal) ||
            organization.AttributeValues is not [{ StringValue: "North" }, { StringValue: "South" }] ||
            more.AttributeValues is not [{ StringValue: "West" }] ||
            coded.AttributeValues is not [{ Role.Code: "46255001" }])
            throw new InvalidDataException("The formatter changed the selected header or body.");

        observed.Last = verified.AssertionId;
        return new() { Value = verified.AssertionId };
    }
}
