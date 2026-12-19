using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.PreservedReflectionCollections;

internal static class Program
{
    private static int Main(string[] args)
    {
        try
        {
            Require(args.Length == 2 && args[0] is "jit" or "aot" && args[1] is
                "reflection-new" or "reflection-instance" or "reflection-interface-new" or
                "reflection-interface-instance" or "reflection-composed-new" or "reflection-composed-instance",
                "Expected: jit|aot reflection-new|reflection-instance|reflection-interface-new|reflection-interface-instance|reflection-composed-new|reflection-composed-instance");
            Require(string.Equals(Environment.Version.ToString(), "10.0.16", StringComparison.Ordinal), "Expected runtime 10.0.16");
            Require(RuntimeFeature.IsDynamicCodeSupported == string.Equals(args[0], "jit", StringComparison.Ordinal), "Unexpected dynamic-code runtime mode");
            PreserveDeclaredGraph();
            Console.WriteLine($"RUNTIME {Environment.Version} {args[0]}");
            Reflection(args[1]);
            Console.WriteLine($"PASS {args[1]}");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    // Caller-owned preservation for this declared graph, not a recursive preservation guarantee.
    [DynamicDependency(DynamicallyAccessedMemberTypes.All, typeof(SmokeEnvelope))]
    [DynamicDependency(DynamicallyAccessedMemberTypes.All, typeof(SmokeLeaf))]
    [DynamicDependency(DynamicallyAccessedMemberTypes.All, typeof(List<SmokeLeaf>))]
    [DynamicDependency(DynamicallyAccessedMemberTypes.All, typeof(Dictionary<string, SmokeLeaf>))]
    [DynamicDependency(DynamicallyAccessedMemberTypes.All, typeof(SmokeLeaf[]))]
    private static void PreserveDeclaredGraph() { }

    private static void Reflection(string mode)
    {
        var resolver = mode.EndsWith("-new", StringComparison.Ordinal)
            ? new ReflectionXmlTypeInfoResolver() : ReflectionXmlTypeInfoResolver.Instance;
        IXmlTypeInfoResolver dispatch = resolver;
        if (mode.Contains("-composed-", StringComparison.Ordinal))
            dispatch = XmlTypeInfoResolver.Combine(resolver).WithAddedModifier(static info => info);
        Contract(mode is "reflection-new" or "reflection-instance"
            ? resolver.GetTypeInfo(typeof(SmokeEnvelope)) : dispatch.GetTypeInfo(typeof(SmokeEnvelope)),
            typeof(SmokeEnvelope), "wire", ("Items", typeof(List<SmokeLeaf>)),
            ("Map", typeof(Dictionary<string, SmokeLeaf>)), ("Array", typeof(SmokeLeaf[])), ("Value", typeof(int)));
        Contract(dispatch.GetTypeInfo(typeof(SmokeLeaf)), typeof(SmokeLeaf), "SmokeLeaf", ("Value", typeof(int)));
        RoundTrip(dispatch);
    }

    private static void Contract(XmlTypeInfo? info, Type type, string root, params (string Name, Type Type)[] members)
    {
        Require(info is not null && info.Type == type && string.Equals(info.RootName.Name, root, StringComparison.Ordinal) && string.Equals(info.RootName.Namespace, "", StringComparison.Ordinal),
            "Reflection root metadata mismatch: " + type);
        Require(info!.Properties.Select(p => (p.Name, p.PropertyType, p.Kind, p.NamespaceUri, p.IsRequired, p.Order, p.Set is not null))
            .SequenceEqual(members.Select(p => (p.Name, p.Type, XmlMemberKind.Element, "", false, 0, true))),
            "Reflection member metadata mismatch: " + type);
        Require(info.CreateObject is not null && info.CreateObject().GetType() == type,
            "Reflection constructor metadata mismatch: " + type);
    }

    private static void RoundTrip(IXmlTypeInfoResolver resolver)
    {
        var options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        var value = new SmokeEnvelope
        {
            Items = [new() { Value = 11 }, new() { Value = 12 }],
            Map = new Dictionary<string, SmokeLeaf>(StringComparer.Ordinal) { ["key"] = new() { Value = 13 } },
            Array = [new() { Value = 14 }],
            Value = 15
        };
        const string expected = "<wire><Items><Item><Value>11</Value></Item><Item><Value>12</Value></Item></Items>" +
            "<Map><Entry key=\"key\"><Value><Value>13</Value></Value></Entry></Map>" +
            "<Array><Item><Value>14</Value></Item></Array><Value>15</Value></wire>";
        Require(string.Equals(Serializer.Serialize(value, options), expected, StringComparison.Ordinal), "Serialized wire mismatch");
        var copy = Serializer.Deserialize<SmokeEnvelope>(expected, options);
        Require(copy is not null, "Null deserialized root");
        Require(copy!.Items.Count == 2 && copy.Items[0].Value == 11 && copy.Items[1].Value == 12, "List mismatch");
        Require(copy.Map.Count == 1 && copy.Map["key"].Value == 13, "Dictionary mismatch");
        Require(copy.Array.Length == 1 && copy.Array[0].Value == 14 && copy.Value == 15, "Array/scalar mismatch");
        Require(string.Equals(Serializer.Serialize(copy, options), expected, StringComparison.Ordinal), "Rewritten wire mismatch");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}

[XmlRoot("wire")]
public sealed class SmokeEnvelope
{
    public List<SmokeLeaf> Items { get; set; } = [];
    public Dictionary<string, SmokeLeaf> Map { get; set; } = new(StringComparer.Ordinal);
    public SmokeLeaf[] Array { get; set; } = [];
    public int Value { get; set; }
}

public sealed class SmokeLeaf { public int Value { get; set; } }
