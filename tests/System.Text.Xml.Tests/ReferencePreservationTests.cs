using System.Collections.Immutable;
using System.IO.Pipelines;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using Xunit;

namespace System.Text.Xml.Tests;

[XmlRoot("GraphNode")]
public sealed class RefGraphNode
{
    public string Name { get; set; } = string.Empty;
    public RefGraphNode? Next { get; set; }
    public RefGraphNode? Peer { get; set; }
}

[XmlRoot("DagContainer")]
public sealed class RefDagContainer
{
    public RefGraphNode? First { get; set; }
    public RefGraphNode? Second { get; set; }
    public List<RefGraphNode>? Items { get; set; }
    public RefGraphNode[]? ArrayItems { get; set; }
    public Dictionary<string, RefGraphNode>? Lookup { get; set; }
}

[XmlRoot("CyclicListHost")]
public sealed class CyclicListHost
{
    public List<CyclicListItem>? Items { get; set; }
}

public sealed class CyclicListItem
{
    public string Tag { get; set; } = string.Empty;
    public List<CyclicListItem>? Owner { get; set; }
}

[XmlPolymorphic]
[XmlDerivedType(typeof(RefCircle), "Circle")]
[XmlDerivedType(typeof(RefSquare), "Square")]
public abstract class RefShape
{
    public string Label { get; set; } = string.Empty;
}

public sealed class RefCircle : RefShape
{
    public int Radius { get; set; }
}

public sealed class RefSquare : RefShape
{
    public int Side { get; set; }
}

public sealed class RefUnregisteredTriangle : RefShape
{
    public int Base { get; set; }
}

[XmlRoot("Drawing")]
public sealed class RefPolymorphicDrawing
{
    public RefShape? Primary { get; set; }
    public RefShape? Secondary { get; set; }
    public List<RefShape>? AllShapes { get; set; }
}

public sealed class RefSmuggleEnvelope
{
    public RefUnregisteredTriangle? Concrete { get; set; }
    public RefShape? PolySlot { get; set; }
}

public sealed class RefTypeMismatchEnvelope
{
    public RefGraphNode? Node { get; set; }
    public RefCircle? Circle { get; set; }
}

public sealed class RefImmutableArrayContainer
{
    public ImmutableArray<int> Values { get; set; }
}

[XmlSerializable(typeof(RefGraphNode))]
[XmlSerializable(typeof(RefDagContainer))]
[XmlSerializable(typeof(CyclicListHost))]
[XmlSerializable(typeof(RefPolymorphicDrawing))]
public partial class P18ReferenceContext : XmlSerializerContext;

public sealed class CustomPrefixReferenceResolver : XmlReferenceResolver
{
    private readonly Dictionary<object, string> _toId = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, object> _toObj = new(StringComparer.Ordinal);
    private int _seq;

    public override void AddReference(string referenceId, object value) => _toObj.Add(referenceId, value);

    public override string GetReference(object value, out bool alreadyExists)
    {
        if (_toId.TryGetValue(value, out string? existing))
        {
            alreadyExists = true;
            return existing;
        }
        alreadyExists = false;
        string id = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"obj-{++_seq}");
        _toId.Add(value, id);
        return id;
    }

    public override object ResolveReference(string referenceId) => _toObj[referenceId];
}

public sealed class ReferencePreservationTests
{
    private static XmlSerializerOptions CreateOptions(bool useContext, bool useXsiType = false, XmlExpandedName? customDisc = null)
    {
        var opts = new XmlSerializerOptions
        {
            ReferenceHandler = XmlReferenceHandler.Preserve,
            UseXsiTypeDiscriminator = useXsiType,
            TypeDiscriminatorAttribute = customDisc
        };
        if (useContext) opts.TypeInfoResolver = P18ReferenceContext.Default;
        return opts;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SelfAndMutualCycles_RoundTrip_SyncAndAsync_ReflectionAndSourceGen(bool useContext)
    {
        var a = new RefGraphNode { Name = "A" };
        var b = new RefGraphNode { Name = "B", Next = a };
        a.Next = b;
        a.Peer = a;

        var opts = CreateOptions(useContext);
        string xml = XmlSerializer.Serialize(a, opts);
        Assert.Contains(XmlReferenceHandler.ReferenceNamespace, xml, StringComparison.Ordinal);
        Assert.Contains("z:id=\"1\"", xml, StringComparison.Ordinal);
        Assert.Contains("z:ref=\"1\"", xml, StringComparison.Ordinal);

        // Sync string round-trip
        var syncBack = XmlSerializer.Deserialize<RefGraphNode>(xml, opts);
        AssertCycleGraph(syncBack);

        // Sync UTF-8 bytes round-trip
        byte[] bytes = XmlSerializer.SerializeToUtf8Bytes(a, opts);
        var bytesBack = XmlSerializer.Deserialize<RefGraphNode>(bytes, opts);
        AssertCycleGraph(bytesBack);

        // Async Stream round-trip
        await using var ms = new MemoryStream();
        await XmlSerializer.SerializeAsync(ms, a, opts);
        ms.Position = 0;
        var streamBack = await XmlSerializer.DeserializeAsync<RefGraphNode>(ms, opts);
        AssertCycleGraph(streamBack);

        // Async PipeWriter -> PipeReader round-trip
        var pipe = new Pipe();
        await XmlSerializer.SerializeAsync(pipe.Writer, a, opts);
        await pipe.Writer.CompleteAsync();
        var pipeBack = await XmlSerializer.DeserializeAsync<RefGraphNode>(pipe.Reader, opts);
        AssertCycleGraph(pipeBack);

        static void AssertCycleGraph(RefGraphNode? root)
        {
            Assert.NotNull(root);
            Assert.Equal("A", root.Name);
            Assert.Same(root, root.Peer);
            Assert.NotNull(root.Next);
            Assert.Equal("B", root.Next.Name);
            Assert.Same(root, root.Next.Next);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SharedDagAcrossPropertiesCollectionsArraysAndDictionaries_PreservesIdentity(bool useContext)
    {
        var shared = new RefGraphNode { Name = "SharedLeaf" };
        var dag = new RefDagContainer
        {
            First = shared,
            Second = shared,
            Items = [shared, shared],
            ArrayItems = [shared],
            Lookup = new Dictionary<string, RefGraphNode>(StringComparer.Ordinal) { ["k1"] = shared, ["k2"] = shared }
        };

        var opts = CreateOptions(useContext);
        string xml = XmlSerializer.Serialize(dag, opts);

        var syncBack = XmlSerializer.Deserialize<RefDagContainer>(xml, opts);
        AssertDag(syncBack);

        await using var ms = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        var asyncBack = await XmlSerializer.DeserializeAsync<RefDagContainer>(ms, opts);
        AssertDag(asyncBack);

        static void AssertDag(RefDagContainer? actual)
        {
            Assert.NotNull(actual);
            Assert.NotNull(actual.First);
            Assert.Equal("SharedLeaf", actual.First.Name);
            Assert.Same(actual.First, actual.Second);
            Assert.NotNull(actual.Items);
            Assert.Equal(2, actual.Items.Count);
            Assert.Same(actual.First, actual.Items[0]);
            Assert.Same(actual.First, actual.Items[1]);
            Assert.NotNull(actual.ArrayItems);
            Assert.Same(actual.First, Assert.Single(actual.ArrayItems));
            Assert.NotNull(actual.Lookup);
            Assert.Same(actual.First, actual.Lookup["k1"]);
            Assert.Same(actual.First, actual.Lookup["k2"]);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CyclicMutableCollection_PreservesCollectionReferenceIdentity(bool useContext)
    {
        var list = new List<CyclicListItem>();
        list.Add(new CyclicListItem { Tag = "one", Owner = list });
        var host = new CyclicListHost { Items = list };

        var opts = CreateOptions(useContext);
        string xml = XmlSerializer.Serialize(host, opts);
        var back = XmlSerializer.Deserialize<CyclicListHost>(xml, opts);

        Assert.NotNull(back?.Items);
        var item = Assert.Single(back.Items);
        Assert.Equal("one", item.Tag);
        Assert.Same(back.Items, item.Owner);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    public async Task NestedPolymorphism_WithReferencePreserve_XsiTypeAndCustomDiscriminator(bool useContext, bool useXsiType)
    {
        var circle = new RefCircle { Label = "C1", Radius = 7 };
        var square = new RefSquare { Label = "S1", Side = 4 };
        var drawing = new RefPolymorphicDrawing
        {
            Primary = circle,
            Secondary = circle,
            AllShapes = [circle, square, square]
        };

        var opts = useXsiType
            ? CreateOptions(useContext, useXsiType: true)
            : CreateOptions(useContext, customDisc: new XmlExpandedName("kind"));

        string xml = XmlSerializer.Serialize(drawing, opts);
        // Back-reference suppresses redundant discriminator
        Assert.Contains("z:ref=\"2\"", xml, StringComparison.Ordinal);

        var syncBack = XmlSerializer.Deserialize<RefPolymorphicDrawing>(xml, opts);
        AssertDrawing(syncBack);

        await using var ms = new MemoryStream();
        await XmlSerializer.SerializeAsync(ms, drawing, opts);
        ms.Position = 0;
        var asyncBack = await XmlSerializer.DeserializeAsync<RefPolymorphicDrawing>(ms, opts);
        AssertDrawing(asyncBack);

        static void AssertDrawing(RefPolymorphicDrawing? d)
        {
            Assert.NotNull(d);
            var c = Assert.IsType<RefCircle>(d.Primary);
            Assert.Equal("C1", c.Label);
            Assert.Equal(7, c.Radius);
            Assert.Same(c, d.Secondary);
            Assert.NotNull(d.AllShapes);
            Assert.Equal(3, d.AllShapes.Count);
            Assert.Same(c, d.AllShapes[0]);
            var s = Assert.IsType<RefSquare>(d.AllShapes[1]);
            Assert.Equal(4, s.Side);
            Assert.Same(s, d.AllShapes[2]);
        }
    }

    [Fact]
    public void CustomReferenceHandler_AndPrefixCollisionAvoidance_AndIgnoreCyclesMode()
    {
        var shared = new RefGraphNode { Name = "Custom" };
        var dag = new RefDagContainer { First = shared, Second = shared };
        var ns = new XmlSerializerNamespaces();
        ns.Add("z", "urn:user:custom-z");

        var opts = new XmlSerializerOptions
        {
            ReferenceHandler = new XmlReferenceHandler<CustomPrefixReferenceResolver>(),
            Namespaces = ns
        };

        string xml = XmlSerializer.Serialize(dag, opts);
        Assert.Contains("xmlns:z=\"urn:user:custom-z\"", xml, StringComparison.Ordinal);
        Assert.Contains("obj-2", xml, StringComparison.Ordinal);

        var back = XmlSerializer.Deserialize<RefDagContainer>(xml, opts);
        Assert.NotNull(back?.First);
        Assert.Same(back.First, back.Second);

        // XmlReferenceHandler.IgnoreCycles writes back-edges as xsi:nil
        var cycle = new RefGraphNode { Name = "Loop" };
        cycle.Next = cycle;
        var ignoreOpts = new XmlSerializerOptions { ReferenceHandler = XmlReferenceHandler.IgnoreCycles };
        string ignoreXml = XmlSerializer.Serialize(cycle, ignoreOpts);
        Assert.Contains("xsi:nil=\"true\"", ignoreXml, StringComparison.Ordinal);
        Assert.DoesNotContain(XmlReferenceHandler.ReferenceNamespace, ignoreXml, StringComparison.Ordinal);

        // Mutual exclusion with IgnoreReferenceCycles
        var conflict = new XmlSerializerOptions { IgnoreReferenceCycles = true };
        Assert.Throws<InvalidOperationException>(() => conflict.ReferenceHandler = XmlReferenceHandler.Preserve);
        var conflict2 = new XmlSerializerOptions { ReferenceHandler = XmlReferenceHandler.Preserve };
        Assert.Throws<InvalidOperationException>(() => conflict2.IgnoreReferenceCycles = true);
    }

    [Fact]
    public void SecurityAndQuotaEnforcement_RejectsAllMalformedOrAbusiveReferencePayloads()
    {
        var opts = new XmlSerializerOptions { ReferenceHandler = XmlReferenceHandler.Preserve };
        var polyOpts = new XmlSerializerOptions { ReferenceHandler = XmlReferenceHandler.Preserve, UseXsiTypeDiscriminator = true };
        const string refNs = XmlReferenceHandler.ReferenceNamespace;

        // 1. Both z:id and z:ref on same element
        Assert.Throws<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<RefGraphNode>($"<GraphNode xmlns:z=\"{refNs}\" z:id=\"1\" z:ref=\"1\" />", opts));

        // 2. Empty or whitespace z:id / z:ref
        Assert.Throws<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<RefGraphNode>($"<GraphNode xmlns:z=\"{refNs}\" z:id=\"   \" />", opts));
        Assert.Throws<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<RefGraphNode>($"<GraphNode xmlns:z=\"{refNs}\" z:ref=\"\" />", opts));

        // 3. xsi:nil combined with z:id or z:ref
        Assert.Throws<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<RefGraphNode>($"<GraphNode xmlns:z=\"{refNs}\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:nil=\"true\" z:id=\"1\" />", opts));

        // 4. z:id on scalar or value type (ImmutableArray<int>)
        Assert.Throws<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<RefGraphNode>($"<GraphNode xmlns:z=\"{refNs}\" z:id=\"1\"><Name z:id=\"2\">bad</Name></GraphNode>", opts));
        Assert.Throws<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<RefImmutableArrayContainer>($"<RefImmutableArrayContainer xmlns:z=\"{refNs}\" z:id=\"1\"><Values z:id=\"2\"><Item>1</Item></Values></RefImmutableArrayContainer>", opts));

        // 5. z:ref combined with extra attribute or discriminator
        Assert.Throws<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<RefDagContainer>($"<DagContainer xmlns:z=\"{refNs}\" z:id=\"1\"><First z:id=\"2\"><Name>A</Name></First><Second z:ref=\"2\" extra=\"bad\" /></DagContainer>", opts));

        // 6. z:ref containing child elements or text
        Assert.Throws<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<RefDagContainer>($"<DagContainer xmlns:z=\"{refNs}\" z:id=\"1\"><First z:id=\"2\"><Name>A</Name></First><Second z:ref=\"2\"><Name>evil</Name></Second></DagContainer>", opts));
        Assert.Throws<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<RefDagContainer>($"<DagContainer xmlns:z=\"{refNs}\" z:id=\"1\"><First z:id=\"2\"><Name>A</Name></First><Second z:ref=\"2\">evil</Second></DagContainer>", opts));

        // 7. Unresolved z:ref, forward ref, and root z:ref
        Assert.Throws<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<RefGraphNode>($"<GraphNode xmlns:z=\"{refNs}\" z:ref=\"99\" />", opts));
        Assert.Throws<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<RefDagContainer>($"<DagContainer xmlns:z=\"{refNs}\" z:id=\"1\"><First z:ref=\"2\" /><Second z:id=\"2\"><Name>Late</Name></Second></DagContainer>", opts));

        // 8. Duplicate z:id
        Assert.Throws<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<RefDagContainer>($"<DagContainer xmlns:z=\"{refNs}\" z:id=\"1\"><First z:id=\"1\"><Name>Dup</Name></First></DagContainer>", opts));

        // 9. Type mismatch on resolved z:ref
        Assert.Throws<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<RefTypeMismatchEnvelope>($"<RefTypeMismatchEnvelope xmlns:z=\"{refNs}\" z:id=\"1\"><Node z:id=\"2\"><Name>N</Name></Node><Circle z:ref=\"2\" /></RefTypeMismatchEnvelope>", opts));

        // 10. Polymorphic allowlist smuggling via z:ref (unregistered subtype from concrete slot referenced in polymorphic base slot)
        Assert.Throws<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<RefSmuggleEnvelope>(
                $"<RefSmuggleEnvelope xmlns:z=\"{refNs}\" z:id=\"1\"><Concrete z:id=\"2\"><Base>3</Base><Label>T</Label></Concrete><PolySlot z:ref=\"2\" /></RefSmuggleEnvelope>",
                polyOpts));

        // 11. MaxDepth enforcement on deep non-cyclic chain
        var shallowOpts = new XmlSerializerOptions { ReferenceHandler = XmlReferenceHandler.Preserve, MaxDepth = 3 };
        var deep = new RefGraphNode { Name = "0", Next = new RefGraphNode { Name = "1", Next = new RefGraphNode { Name = "2", Next = new RefGraphNode { Name = "3" } } } };
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Serialize(deep, shallowOpts));
    }

    [Fact]
    public void SourceGeneratedContext_DirectOverloads_HonorReferenceHandlerPreserve()
    {
        var ctx = new P18ReferenceContext(new XmlSerializerOptions { ReferenceHandler = XmlReferenceHandler.Preserve });
        var node = new RefGraphNode { Name = "DirectCtx" };
        node.Next = node;

        string xml = XmlSerializer.Serialize(node, ctx);
        Assert.Contains("z:ref=\"1\"", xml, StringComparison.Ordinal);

        var back = XmlSerializer.Deserialize<RefGraphNode>(xml, ctx);
        Assert.NotNull(back);
        Assert.Equal("DirectCtx", back.Name);
        Assert.Same(back, back.Next);

        byte[] utf8 = XmlSerializer.SerializeToUtf8Bytes(node, ctx);
        var fromBytes = XmlSerializer.Deserialize<RefGraphNode>(utf8, ctx);
        Assert.NotNull(fromBytes);
        Assert.Same(fromBytes, fromBytes.Next);
    }
}
