using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml.Linq;
using Xunit;
using Graph = System.Text.Xml.XmlReferenceSerializer;
using Ordinary = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests.ReferenceGraphs;

public sealed class Link
{
    [ThreadStatic] internal static int Created;
    [ThreadStatic] internal static int Assigned;
    private Link? _next;
    public Link() => Created++;
    public Link? Next { get => _next; set { Assigned++; _next = value; } }
    public override bool Equals(object? obj) => obj is Link;
    public override int GetHashCode() => 0;
}

public sealed class Pair
{
    public Link? Left { get; set; }
    public Link? Right { get; set; }
}

[XmlRoot("snapshot", Namespace = "urn:root")]
public sealed class Snapshot
{
    [XmlElement("name", Namespace = "urn:member")] public string? Label { get; set; }
    public int Level { get; set; }
    public bool Active { get; set; }
    public Link? Tail { get; set; }
}

public sealed class Plain { public int Value { get; set; } }
public sealed class InitOnly { public int Value { get; init; } }
public sealed class Unregistered { public int Value { get; set; } }
public sealed class Tree { public Tree? Left { get; set; } public Tree? Right { get; set; } }
public sealed class Collision
{
    [XmlAttribute("id", Namespace = "urn:system-text-xml:references:v1")] public int Member { get; set; }
}

public sealed class Probe
{
    [ThreadStatic] internal static int Calls;
    public Probe() => Calls++;
    public Collision? Nested { get { Calls++; return null; } set => Calls++; }
}

[XmlDerivedType(typeof(Child), "child")]
public class Parent { public string? Title { get; set; } }
public sealed class Child : Parent;
public class Declared { public int Value { get; set; } }
public sealed class Actual : Declared;
public sealed class Callbacks : IXmlOnSerializing { public void OnSerializing() => throw new InvalidOperationException(); }
public sealed class Sequence { public List<Link>? Items { get; set; } }
public sealed class UnsupportedScalar { public decimal Price { get; set; } }

[XmlSerializable(typeof(Link))]
[XmlSerializable(typeof(Pair))]
[XmlSerializable(typeof(Snapshot))]
[XmlSerializable(typeof(Plain))]
[XmlSerializable(typeof(InitOnly))]
[XmlSerializable(typeof(Tree))]
[XmlSerializable(typeof(Collision))]
[XmlSerializable(typeof(Probe))]
public partial class GraphContext : XmlSerializerContext;

[XmlSourceGenerationOptions(PreserveInitOnlyPropertyDefaults = true)]
[XmlSerializable(typeof(InitOnly))]
public partial class PreservingContext : XmlSerializerContext;

// Forward the actual generated root, deliberately withholding a reachable contract.
internal sealed class MissingLinkContext : XmlSerializerContext
{
    private readonly GraphContext _generated = new();
    public override XmlTypeInfo? GetTypeInfo(Type type) => type == typeof(Link) ? null : _generated.GetTypeInfo(type);
}

public sealed class ReferenceGraphTests
{
    private const string Namespace = "urn:system-text-xml:references:v1";
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private const string Bindings = " xmlns:g='" + Namespace + "' xmlns:i='" + Xsi + "'";
    private const string Start = "<Link" + Bindings + " g:id='1'>";
    private const string Cycle = Start + "<Next g:ref='1'/></Link>";

    private static void Reject<T>(string xml) where T : class
    {
        byte[] bytes = Encoding.UTF8.GetBytes(xml);
        Assert.Throws<XmlProcessingException>(() => Graph.Deserialize<T>(bytes));
        Assert.Throws<XmlProcessingException>(() => Graph.Deserialize<T>(bytes, new GraphContext()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Shared_self_cycle_is_materialized_once_with_both_metadata_sources(bool generated)
    {
        var link = new Link();
        link.Next = link;
        var pair = new Pair { Left = link, Right = link };
        var context = new GraphContext();
        var xml = generated ? Graph.SerializeToUtf8Bytes(pair, context) : Graph.SerializeToUtf8Bytes(pair);
        Assert.Equal(Graph.SerializeToUtf8Bytes(pair), Graph.SerializeToUtf8Bytes(pair, context));
        var root = XElement.Parse(Encoding.UTF8.GetString(xml));
        XNamespace r = Namespace;
        Assert.Equal("1", root.Attribute(r + "id")!.Value);
        Assert.Equal("2", root.Element("Left")!.Attribute(r + "id")!.Value);
        Assert.Equal("2", root.Element("Left")!.Element("Next")!.Attribute(r + "ref")!.Value);
        Assert.Equal("2", root.Element("Right")!.Attribute(r + "ref")!.Value);
        Link.Created = Link.Assigned = 0;
        Pair result = generated ? Graph.Deserialize<Pair>(xml, context) : Graph.Deserialize<Pair>(xml);
        Assert.NotNull(result.Left);
        Assert.Same(result.Left, result.Right);
        Assert.Same(result.Left, result.Left.Next);
        Assert.Equal((1, 1), (Link.Created, Link.Assigned));
    }

    [Fact]
    public void Distinct_value_equal_instances_and_mutual_cycle_keep_reference_identity()
    {
        var a = new Link();
        var b = new Link { Next = a };
        a.Next = b;
        var context = new GraphContext();
        var xml = Graph.SerializeToUtf8Bytes(new Pair { Left = a, Right = b }, context);
        Link.Created = Link.Assigned = 0;
        var result = Graph.Deserialize<Pair>(xml);
        Assert.NotNull(result.Left);
        Assert.NotNull(result.Right);
        Assert.NotSame(result.Left, result.Right);
        Assert.Same(result.Right, result.Left.Next);
        Assert.Same(result.Left, result.Right.Next);
        Assert.Equal((2, 2), (Link.Created, Link.Assigned));
    }

    [Fact]
    public void Alternate_prefix_paired_empty_ref_and_per_call_isolation()
    {
        byte[] bytes = Encoding.UTF8.GetBytes("<Link xmlns:other='" + Namespace +
            "' other:id='4096'><Next xmlns:other='urn:shadow' xmlns:alias='" + Namespace +
            "' alias:ref='4096'></Next></Link>");
        var context = new GraphContext();
        var first = Graph.Deserialize<Link>(bytes, context);
        var second = Graph.Deserialize<Link>(bytes, context);
        Assert.Same(first, first.Next);
        Assert.Same(second, second.Next);
        Assert.NotSame(first, second);
        byte[] output = Graph.SerializeToUtf8Bytes(first, context);
        Assert.Equal(output, Graph.SerializeToUtf8Bytes(first, context));
        Assert.Equal("1", XElement.Parse(Encoding.UTF8.GetString(output)).Attribute(XName.Get("id", Namespace))!.Value);
        Assert.Throws<XmlProcessingException>(() =>
            Graph.Deserialize<Link>(Encoding.UTF8.GetBytes("<Link" + Bindings + " g:ref='4096'/>"), context));
        Assert.Same(first, first.Next);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("A & <B>\r\n中")]
    public void Namespaced_mappings_scalar_values_and_nil_round_trip(string? label)
    {
        var model = new Snapshot { Label = label, Level = -123, Active = true };
        var context = new GraphContext();
        byte[] bytes = Graph.SerializeToUtf8Bytes(model);
        Assert.Equal(bytes, Graph.SerializeToUtf8Bytes(model, context));
        var root = XElement.Parse(Encoding.UTF8.GetString(bytes));
        Assert.Equal(XName.Get("snapshot", "urn:root"), root.Name);
        Assert.NotNull(root.Element(XName.Get("name", "urn:member")));
        Assert.Equal("true", root.Element("Tail")!.Attribute(XName.Get("nil", Xsi))!.Value);
        foreach (Snapshot copy in new[] { Graph.Deserialize<Snapshot>(bytes), Graph.Deserialize<Snapshot>(bytes, context) })
        {
            Assert.Equal(label, copy.Label);
            Assert.Equal(-123, copy.Level);
            Assert.True(copy.Active);
            Assert.Null(copy.Tail);
        }
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("+1")]
    [InlineData("01")]
    [InlineData(" 1")]
    [InlineData("1 ")]
    [InlineData("١")]
    [InlineData("")]
    [InlineData("4097")]
    [InlineData("123456789123456789")]
    public void Noncanonical_or_out_of_range_ids_are_rejected(string id)
    {
        Reject<Link>("<Link" + Bindings + " g:id='" + id + "'><Next i:nil='true'/></Link>");
        Reject<Link>(Start + "<Next g:ref='" + id + "'/></Link>");
    }

    [Theory]
    [InlineData("<Next g:id='1'><Next i:nil='1'/></Next>")]
    [InlineData("<Next g:ref='2'/>")]
    [InlineData("<Next g:ref='1' g:id='2'/>")]
    [InlineData("<Next g:ref='1' i:nil='true'/>")]
    [InlineData("<Next g:id='2' i:nil='true'/>")]
    [InlineData("<Next g:ref='1' i:nil='false'/>")]
    [InlineData("<Next i:nil='false'/>")]
    [InlineData("<Next i:nil='1'>text</Next>")]
    [InlineData("<Next g:ref='1'> </Next>")]
    [InlineData("<Next g:ref='1'><Next/></Next>")]
    [InlineData("<Next other='x' g:ref='1'/>")]
    [InlineData("<Next ref='1'/>")]
    [InlineData("<Next xmlns:g='urn:wrong' g:ref='1'/>")]
    [InlineData("<Next g:other='1'/>")]
    [InlineData("<Next/>")]
    [InlineData("<Other i:nil='1'/>")]
    [InlineData("<Next i:nil='1'/><Next i:nil='1'/>")]
    [InlineData("text<Next i:nil='1'/>")]
    [InlineData("")]
    public void Rejects_malformed_definitions_without_running_constructors_or_setters(string content)
    {
        Link.Created = Link.Assigned = 0;
        Reject<Link>(Start + content + "</Link>");
        Assert.Equal((0, 0), (Link.Created, Link.Assigned));
    }

    [Fact]
    public void Whole_document_validation_rejects_forward_incompatible_and_ambiguous_links()
    {
        Link.Created = Link.Assigned = 0;
        const string start = "<Pair" + Bindings + " g:id='1'>";
        Reject<Pair>(start + "<Left g:ref='2'/><Right g:id='2'><Next i:nil='true'/></Right></Pair>");
        Reject<Pair>(start + "<Left g:ref='1'/><Right i:nil='1'/></Pair>");
        Reject<Link>("<Link" + Bindings + " i:nil='true'/>");
        Reject<Link>("<Link" + Bindings + " g:ref='1'/>");
        Reject<Link>("<wrong" + Bindings + " g:id='1'><Next i:nil='1'/></wrong>");
        Reject<Link>(Cycle + "<Link/>");
        Reject<Link>("<!DOCTYPE Link>" + Cycle);
        Assert.Equal((0, 0), (Link.Created, Link.Assigned));
        Assert.Null(Graph.Deserialize<Link>(Encoding.UTF8.GetBytes(Start + "<Next i:nil='1'></Next></Link>")).Next);
    }

    [Theory]
    [InlineData("<Value g:id='2'>4</Value>")]
    [InlineData("<Value g:ref='1'/>")]
    [InlineData("<Value i:nil='1'/>")]
    [InlineData("<Value>1234567891234</Value>")]
    [InlineData("<Value>x</Value>")]
    [InlineData("<Value><other/></Value>")]
    public void Scalar_members_reject_references_nil_or_invalid_values(string content) =>
        Reject<Plain>("<Plain" + Bindings + " g:id='1'>" + content + "</Plain>");

    [Fact]
    public void Preflight_rejects_nested_collisions_before_touching_the_model_even_on_null_edges()
    {
        var probe = new Probe();
        var context = new GraphContext();
        Probe.Calls = 0;
        Assert.Throws<NotSupportedException>(() => Graph.SerializeToUtf8Bytes(probe));
        Assert.Throws<NotSupportedException>(() => Graph.SerializeToUtf8Bytes(probe, context));
        Assert.Throws<NotSupportedException>(() => Graph.Deserialize<Probe>("<Probe/>"u8));
        Assert.Throws<NotSupportedException>(() => Graph.Deserialize<Probe>("<Probe/>"u8, context));
        Assert.Equal(0, Probe.Calls);
    }

    [Fact]
    public void Context_rejects_missing_reachable_metadata_even_when_both_edges_are_null()
    {
        var pair = new Pair();
        var context = new MissingLinkContext();
        Assert.NotNull(context.GetTypeInfo(typeof(Pair)));
        Assert.Null(context.GetTypeInfo(typeof(Link)));
        byte[] bytes = Graph.SerializeToUtf8Bytes(pair, new GraphContext());
        Assert.Null(Graph.Deserialize<Pair>(bytes).Left);
        Assert.Throws<NotSupportedException>(() => Graph.SerializeToUtf8Bytes(pair, context));
        Assert.Throws<NotSupportedException>(() => Graph.Deserialize<Pair>(bytes, context));
    }

    [Fact]
    public void Constructor_bound_init_and_explicit_preservation_options_are_outside_the_profile()
    {
        var model = new InitOnly { Value = 42 };
        byte[] xml = Encoding.UTF8.GetBytes("<InitOnly" + Bindings + " g:id='1'><Value>42</Value></InitOnly>");
        var generated = new GraphContext();
        Assert.NotNull(generated.GetTypeInfo(typeof(InitOnly))!.CreateObjectWithArgs);
        Assert.NotNull(XmlSerializerOptions.Default.GetTypeInfo(typeof(InitOnly)).CreateObjectWithArgs);
        Assert.Throws<NotSupportedException>(() => Graph.SerializeToUtf8Bytes(model));
        Assert.Throws<NotSupportedException>(() => Graph.Deserialize<InitOnly>(xml));
        Assert.Throws<NotSupportedException>(() => Graph.SerializeToUtf8Bytes(model, generated));
        Assert.Throws<NotSupportedException>(() => Graph.Deserialize<InitOnly>(xml, generated));
        var explicitOptions = new XmlSerializerOptions { PreserveInitOnlyPropertyDefaults = true };
        var preserving = new PreservingContext();
        Assert.True(preserving.Options.PreserveInitOnlyPropertyDefaults);
        Assert.Throws<NotSupportedException>(() => Graph.SerializeToUtf8Bytes(model, explicitOptions));
        Assert.Throws<NotSupportedException>(() => Graph.Deserialize<InitOnly>(xml, explicitOptions));
        Assert.Throws<NotSupportedException>(() => Graph.SerializeToUtf8Bytes(model, preserving));
        Assert.Throws<NotSupportedException>(() => Graph.Deserialize<InitOnly>(xml, preserving));
    }

    [Fact]
    public void Unsupported_contracts_do_not_fall_back_to_ordinary_serialization()
    {
        var context = new GraphContext();
        Assert.Throws<NotSupportedException>(() => Graph.SerializeToUtf8Bytes(new Unregistered(), context));
        Assert.Throws<NotSupportedException>(() => Graph.Deserialize<Unregistered>("<Unregistered/>"u8, context));
        Assert.Throws<NotSupportedException>(() => Graph.SerializeToUtf8Bytes(new Callbacks()));
        Assert.Throws<NotSupportedException>(() => Graph.SerializeToUtf8Bytes(new Parent()));
        Assert.Throws<NotSupportedException>(() => Graph.SerializeToUtf8Bytes<Declared>(new Actual()));
        Assert.Throws<NotSupportedException>(() => Graph.SerializeToUtf8Bytes(new Sequence()));
        Assert.Throws<NotSupportedException>(() => Graph.SerializeToUtf8Bytes(Array.Empty<Link>()));
        Assert.Throws<NotSupportedException>(() => Graph.SerializeToUtf8Bytes(new UnsupportedScalar()));
        Assert.Throws<ArgumentNullException>(() => Graph.SerializeToUtf8Bytes<Link>(null!));
    }

    [Fact]
    public void Existing_routes_and_options_do_not_implicitly_enable_reference_metadata()
    {
        var plain = new Plain { Value = 3 };
        var context = new GraphContext();
        Assert.Equal("<Plain><Value>3</Value></Plain>"u8.ToArray(), Ordinary.SerializeToUtf8Bytes(plain));
        Assert.Equal(Ordinary.SerializeToUtf8Bytes(plain), Ordinary.SerializeToUtf8Bytes(plain, context));
        var link = new Link();
        link.Next = link;
        Assert.Throws<XmlProcessingException>(() => Ordinary.SerializeToUtf8Bytes(link));
        var ignore = new XmlSerializerOptions { IgnoreReferenceCycles = true };
        var ordinary = XElement.Parse(Encoding.UTF8.GetString(Ordinary.SerializeToUtf8Bytes(link, ignore)));
        Assert.Equal("true", ordinary.Element("Next")!.Attribute(XName.Get("nil", Xsi))!.Value);
        foreach (var options in new[]
        {
            ignore, new XmlSerializerOptions { AllowDtd = true }, new XmlSerializerOptions { IgnoreNullValues = true },
            new XmlSerializerOptions { TypeDiscriminatorAttribute = new("id", Namespace) },
            new XmlSerializerOptions { UseXsiTypeDiscriminator = true },
            new XmlSerializerOptions { WriteIndented = true }, new XmlSerializerOptions { PropertyNameCaseInsensitive = true }
        })
        {
            Assert.Throws<NotSupportedException>(() => Graph.SerializeToUtf8Bytes(link, options));
            Assert.Throws<NotSupportedException>(() => Graph.Deserialize<Link>(Encoding.UTF8.GetBytes(Cycle), options));
        }
        Assert.Equal(Ordinary.SerializeToUtf8Bytes(plain), Ordinary.SerializeToUtf8Bytes(plain, context));
    }

    [Fact]
    public void Configured_depth_and_character_limits_are_not_bypassed_by_links()
    {
        var link = new Link();
        link.Next = link;
        foreach (var options in new[]
        {
            new XmlSerializerOptions { MaxDepth = 1 }, new XmlSerializerOptions { MaxCharactersInDocument = 12 }
        })
        {
            Assert.Throws<XmlProcessingException>(() => Graph.SerializeToUtf8Bytes(link, options));
            Assert.Throws<XmlProcessingException>(() => Graph.Deserialize<Link>(Encoding.UTF8.GetBytes(Cycle), options));
            Assert.True(options.IsReadOnly);
        }
        var single = new XmlSerializerOptions { MaxDepth = 2 };
        var copy = Graph.Deserialize<Link>(Graph.SerializeToUtf8Bytes(link, single), single);
        Assert.Same(copy, copy.Next);
    }

    [Fact]
    public void Hard_depth_and_byte_caps_apply_even_with_larger_xml_limits()
    {
        var options = new XmlSerializerOptions { MaxDepth = 128, MaxCharactersInDocument = 32 * 1024 * 1024 };
        var chain = new Link();
        for (int i = 0; i < 63; i++) chain = new Link { Next = chain };
        Assert.Throws<XmlProcessingException>(() => Graph.SerializeToUtf8Bytes(chain, options));
        var tooDeep = new StringBuilder(Start);
        for (int i = 2; i <= 64; i++) tooDeep.Append("<Next g:id='").Append(i).Append("'>");
        tooDeep.Append("<Next g:ref='1'/>");
        for (int i = 2; i <= 64; i++) tooDeep.Append("</Next>");
        tooDeep.Append("</Link>");
        Assert.Throws<XmlProcessingException>(() => Graph.Deserialize<Link>(Encoding.UTF8.GetBytes(tooDeep.ToString()), options));
        Assert.Contains("16 MiB", Assert.Throws<XmlProcessingException>(() =>
            Graph.Deserialize<Link>(new byte[16 * 1024 * 1024 + 1], options)).Message, StringComparison.Ordinal);
        var large = new Snapshot { Label = new string('<', 4 * 1024 * 1024) };
        Assert.Contains("16 MiB", Assert.Throws<XmlProcessingException>(() =>
            Graph.SerializeToUtf8Bytes(large, options)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Identity_budget_counts_unique_objects_not_nulls_or_edges()
    {
        static Tree? Make(int n) => n == 0 ? null : new Tree { Left = Make(n / 2), Right = Make((n - 1) / 2) };
        static int Count(Tree? tree) => tree is null ? 0 : 1 + Count(tree.Left) + Count(tree.Right);
        var context = new GraphContext();
        Tree full = Make(4096)!;
        byte[] bytes = Graph.SerializeToUtf8Bytes(full, context);
        Assert.Equal(4096, Count(Graph.Deserialize<Tree>(bytes, context)));
        Assert.Throws<XmlProcessingException>(() => Graph.SerializeToUtf8Bytes(Make(4097)!, context));
    }
}
