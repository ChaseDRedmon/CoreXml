using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using Serializer = System.Text.Xml.XmlSerializer;

try
{
    Require(args.Length == 2 && args[0] is "jit" or "aot", "Expected jit|aot ROUTE.");
    Require(Environment.Version.ToString() == "10.0.8", "Expected runtime10.0.8.");
    Require(RuntimeFeature.IsDynamicCodeSupported == (args[0] == "jit"), "Unexpected dynamic-code mode.");
    PreserveGraph();
#if STX_PRESERVE_GRAPH
    Console.WriteLine($"RUNTIME {Environment.Version} {args[0]} preserved=true");
#else
    Console.WriteLine($"RUNTIME {Environment.Version} {args[0]} preserved=false");
#endif
    if (args[1] == "missing-contract")
    {
        var options = new XmlSerializerOptions { TypeInfoResolver = XmlTypeInfoResolver.Combine() };
        bool rejected = false;
        try { Serializer.Serialize(new Envelope(), options); }
        catch (NotSupportedException error) when (error.Message == $"No XML contract was supplied for '{typeof(Envelope)}'.") { rejected = true; }
        Require(rejected, "Configured resolver miss must not gain reflection fallback.");
    }
    else
    {
        Require(args[1] is "reflection-new" or "reflection-instance" or "reflection-interface-new" or
            "reflection-interface-instance" or "reflection-composed-new" or "reflection-composed-instance", "Unknown route.");
        var resolver = args[1].EndsWith("-new", StringComparison.Ordinal)
            ? new ReflectionXmlTypeInfoResolver() : ReflectionXmlTypeInfoResolver.Instance;
        IXmlTypeInfoResolver dispatch = args[1].Contains("-composed-", StringComparison.Ordinal)
            ? XmlTypeInfoResolver.Combine(resolver).WithAddedModifier(static info => info) : resolver;
        var info = args[1] is "reflection-new" or "reflection-instance"
            ? resolver.GetTypeInfo(typeof(Envelope)) : dispatch.GetTypeInfo(typeof(Envelope));
        Contract(info, typeof(Envelope), "wire", ("Items", typeof(List<Leaf>)), ("Map", typeof(Dictionary<string, Leaf>)),
            ("Array", typeof(Leaf[])), ("Value", typeof(int)));
        Contract(dispatch.GetTypeInfo(typeof(Leaf)), typeof(Leaf), "Leaf", ("Value", typeof(int)));
        var options = new XmlSerializerOptions { TypeInfoResolver = dispatch };
        var value = new Envelope { Items = [new() { Value = 21 }, new() { Value = 22 }],
            Map = new() { ["key"] = new() { Value = 23 } }, Array = [new() { Value = 24 }], Value = 25 };
        const string wire = "<wire><Items><Item><Value>21</Value></Item><Item><Value>22</Value></Item></Items>" +
            "<Map><Entry key=\"key\"><Value><Value>23</Value></Value></Entry></Map>" +
            "<Array><Item><Value>24</Value></Item></Array><Value>25</Value></wire>";
        Require(Serializer.Serialize(value, options) == wire, "Write mismatch.");
        var copy = Serializer.Deserialize<Envelope>(wire, options);
        Require(copy is not null && copy.Items.Count == 2 && copy.Items[0].Value == 21 && copy.Items[1].Value == 22 &&
            copy.Map.Count == 1 && copy.Map["key"].Value == 23 && copy.Array.Length == 1 && copy.Array[0].Value == 24 &&
            copy.Value == 25, "Read mismatch.");
        Require(Serializer.Serialize(copy, options) == wire, "Rewrite mismatch.");
    }
    Console.WriteLine("PASS " + args[1]);
    return 0;
}
catch (Exception error) { Console.Error.WriteLine(error); return 1; }

static void Contract(XmlTypeInfo? info, Type type, string root, params (string Name, Type Type)[] members)
{
    Require(info is not null && info.Type == type && info.RootName.Name == root && info.RootName.Namespace == "", "Root metadata mismatch.");
    Require(info!.Properties.Select(p => (p.Name, p.PropertyType, p.Kind, p.NamespaceUri, p.IsRequired, p.Order, p.Set is not null))
        .SequenceEqual(members.Select(p => (p.Name, p.Type, XmlMemberKind.Element, "", false, 0, true))),
        "Property metadata mismatch; actual [" + string.Join(",", info.Properties.Select(p => p.Name)) + "].");
    Require(info.CreateObject is not null && info.CreateObject().GetType() == type, "Factory mismatch.");
}

#if STX_PRESERVE_GRAPH
[DynamicDependency(DynamicallyAccessedMemberTypes.All, typeof(Envelope))]
[DynamicDependency(DynamicallyAccessedMemberTypes.All, typeof(Leaf))]
[DynamicDependency(DynamicallyAccessedMemberTypes.All, typeof(List<Leaf>))]
[DynamicDependency(DynamicallyAccessedMemberTypes.All, typeof(Dictionary<string, Leaf>))]
[DynamicDependency(DynamicallyAccessedMemberTypes.All, typeof(Leaf[]))]
#endif
static void PreserveGraph() { }
static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

[XmlRoot("wire")]
public sealed class Envelope
{
    public List<Leaf> Items { get; set; } = [];
    public Dictionary<string, Leaf> Map { get; set; } = [];
    public Leaf[] Array { get; set; } = [];
    public int Value { get; set; }
}
public sealed class Leaf { public int Value { get; set; } }
