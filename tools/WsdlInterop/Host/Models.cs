using CoreWCF;
using System.Text.Xml.Serialization;
using Stock = System.Xml.Serialization;

namespace Literal;

internal static class Names
{
    public const string Service = "urn:example:dispatch";
    public const string Data = "urn:example:records";
    public const string Error = "urn:example:problem";
}

[MessageContract(IsWrapped = true, WrapperName = "Submit", WrapperNamespace = Names.Service)]
public sealed class Submission
{
    [MessageBodyMember(Name = "ticket", Namespace = Names.Service, Order = 0)]
    public Ticket Ticket { get; set; } = null!;
}

[MessageContract(IsWrapped = true, WrapperName = "SubmitResponse", WrapperNamespace = Names.Service)]
public sealed class Confirmation
{
    [MessageBodyMember(Name = "receipt", Namespace = Names.Service, Order = 0)]
    public Ticket Receipt { get; set; } = null!;
}

[MessageContract(IsWrapped = false)]
public sealed class BareRequest
{
    [MessageBodyMember(Name = "Review", Namespace = Names.Data)]
    public Ticket Item { get; set; } = null!;
}

[MessageContract(IsWrapped = false)]
public sealed class BareResponse
{
    [MessageBodyMember(Name = "Reviewed", Namespace = Names.Data)]
    public Ticket Item { get; set; } = null!;
}

[Stock.XmlType(Namespace = Names.Data)]
[XmlRoot("Ticket", Namespace = Names.Data)]
public sealed class Ticket
{
    [Stock.XmlElement("number", Namespace = Names.Data, Order = 0)]
    [XmlElement("number", Namespace = Names.Data)]
    public int Number { get; set; }

    [Stock.XmlElement("optional", Namespace = Names.Data, Order = 1)]
    [XmlElement("optional", Namespace = Names.Data)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    public string? Optional { get; set; }

    [Stock.XmlElement("nillable", Namespace = Names.Data, Order = 2, IsNullable = true)]
    [XmlElement("nillable", Namespace = Names.Data)]
    public string? Nillable { get; set; }

    [Stock.XmlElement("empty", Namespace = Names.Data, Order = 3)]
    [XmlElement("empty", Namespace = Names.Data)]
    public string? Empty { get; set; }

    [Stock.XmlElement("item", Namespace = Names.Data, Order = 4)]
    [XmlElement("item", Namespace = Names.Data)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]
    public BaseItem? Item { get; set; }
}

[Stock.XmlType(Namespace = Names.Data), Stock.XmlInclude(typeof(Counted))]
[XmlRoot("BaseItem", Namespace = Names.Data), XmlInclude(typeof(Counted))]
public abstract class BaseItem
{
    [Stock.XmlElement("name", Namespace = Names.Data, Order = 0)]
    [XmlElement("name", Namespace = Names.Data), XmlPropertyOrder(0)]
    public string Name { get; set; } = "";
}

[Stock.XmlType(Namespace = Names.Data)]
[XmlRoot("Counted", Namespace = Names.Data)]
public sealed class Counted : BaseItem
{
    [Stock.XmlElement("count", Namespace = Names.Data, Order = 1)]
    [XmlElement("count", Namespace = Names.Data), XmlPropertyOrder(1)]
    public int Count { get; set; }
}

[Stock.XmlType(Namespace = Names.Error), Stock.XmlRoot("Problem", Namespace = Names.Error)]
public sealed class Problem
{
    [Stock.XmlElement("code", Namespace = Names.Error)]
    public string Code { get; set; } = "";
}

[XmlSerializable(typeof(Ticket))]
[XmlSerializable(typeof(BaseItem))]
[XmlSerializable(typeof(Counted))]
public sealed partial class ExportContext : XmlSerializerContext;
