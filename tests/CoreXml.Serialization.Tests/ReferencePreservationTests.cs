using System.Collections.Immutable;
using System.IO.Pipelines;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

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
    [TestCase(false)]
    [TestCase(true)]
    public async Task SelfAndMutualCycles_RoundTrip_SyncAndAsync_ReflectionAndSourceGen(bool useContext)
    {
        var a = new RefGraphNode { Name = "A" };
        var b = new RefGraphNode { Name = "B", Next = a };
        a.Next = b;
        a.Peer = a;

        var opts = CreateOptions(useContext);
        string xml = XmlSerializer.Serialize(a, opts);
        xml.ShouldContain(XmlReferenceHandler.ReferenceNamespace,Shouldly.Case.Sensitive);
        xml.ShouldContain("z:id=\"1\"",Shouldly.Case.Sensitive);
        xml.ShouldContain("z:ref=\"1\"",Shouldly.Case.Sensitive);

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
            root.ShouldNotBeNull();
            root.Name.ShouldBe("A");
            root.Peer.ShouldBeSameAs(root);
            root.Next.ShouldNotBeNull();
            root.Next.Name.ShouldBe("B");
            root.Next.Next.ShouldBeSameAs(root);
        }
    }
    [TestCase(false)]
    [TestCase(true)]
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
            actual.ShouldNotBeNull();
            actual.First.ShouldNotBeNull();
            actual.First.Name.ShouldBe("SharedLeaf");
            actual.Second.ShouldBeSameAs(actual.First);
            actual.Items.ShouldNotBeNull();
            actual.Items.Count.ShouldBe(2);
            actual.Items[0].ShouldBeSameAs(actual.First);
            actual.Items[1].ShouldBeSameAs(actual.First);
            actual.ArrayItems.ShouldNotBeNull();
            actual.ArrayItems.ShouldHaveSingleItem().ShouldBeSameAs(actual.First);
            actual.Lookup.ShouldNotBeNull();
            actual.Lookup["k1"].ShouldBeSameAs(actual.First);
            actual.Lookup["k2"].ShouldBeSameAs(actual.First);
        }
    }
    [TestCase(false)]
    [TestCase(true)]
    public void CyclicMutableCollection_PreservesCollectionReferenceIdentity(bool useContext)
    {
        var list = new List<CyclicListItem>();
        list.Add(new CyclicListItem { Tag = "one", Owner = list });
        var host = new CyclicListHost { Items = list };

        var opts = CreateOptions(useContext);
        string xml = XmlSerializer.Serialize(host, opts);
        var back = XmlSerializer.Deserialize<CyclicListHost>(xml, opts);

        (back?.Items).ShouldNotBeNull();
        var item = back.Items.ShouldHaveSingleItem();
        item.Tag.ShouldBe("one");
        item.Owner.ShouldBeSameAs(back.Items);
    }
    [TestCase(false,true)]
    [TestCase(true,true)]
    [TestCase(false,false)]
    [TestCase(true,false)]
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
        xml.ShouldContain("z:ref=\"2\"",Shouldly.Case.Sensitive);

        var syncBack = XmlSerializer.Deserialize<RefPolymorphicDrawing>(xml, opts);
        AssertDrawing(syncBack);

        await using var ms = new MemoryStream();
        await XmlSerializer.SerializeAsync(ms, drawing, opts);
        ms.Position = 0;
        var asyncBack = await XmlSerializer.DeserializeAsync<RefPolymorphicDrawing>(ms, opts);
        AssertDrawing(asyncBack);

        static void AssertDrawing(RefPolymorphicDrawing? d)
        {
            d.ShouldNotBeNull();
            var c = d.Primary.ShouldBeOfType<RefCircle>();
            c.Label.ShouldBe("C1");
            c.Radius.ShouldBe(7);
            d.Secondary.ShouldBeSameAs(c);
            d.AllShapes.ShouldNotBeNull();
            d.AllShapes.Count.ShouldBe(3);
            d.AllShapes[0].ShouldBeSameAs(c);
            var s = d.AllShapes[1].ShouldBeOfType<RefSquare>();
            s.Side.ShouldBe(4);
            d.AllShapes[2].ShouldBeSameAs(s);
        }
    }

    [Test]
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
        xml.ShouldContain("xmlns:z=\"urn:user:custom-z\"",Shouldly.Case.Sensitive);
        xml.ShouldContain("obj-2",Shouldly.Case.Sensitive);

        var back = XmlSerializer.Deserialize<RefDagContainer>(xml, opts);
        (back?.First).ShouldNotBeNull();
        back.Second.ShouldBeSameAs(back.First);

        // XmlReferenceHandler.IgnoreCycles writes back-edges as xsi:nil
        var cycle = new RefGraphNode { Name = "Loop" };
        cycle.Next = cycle;
        var ignoreOpts = new XmlSerializerOptions { ReferenceHandler = XmlReferenceHandler.IgnoreCycles };
        string ignoreXml = XmlSerializer.Serialize(cycle, ignoreOpts);
        ignoreXml.ShouldContain("xsi:nil=\"true\"",Shouldly.Case.Sensitive);
        ignoreXml.ShouldNotContain(XmlReferenceHandler.ReferenceNamespace,Shouldly.Case.Sensitive);

        // Mutual exclusion with IgnoreReferenceCycles
        var conflict = new XmlSerializerOptions { IgnoreReferenceCycles = true };
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => conflict.ReferenceHandler = XmlReferenceHandler.Preserve);
        var conflict2 = new XmlSerializerOptions { ReferenceHandler = XmlReferenceHandler.Preserve };
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => conflict2.IgnoreReferenceCycles = true);
    }

    [Test]
    public void SecurityAndQuotaEnforcement_RejectsAllMalformedOrAbusiveReferencePayloads()
    {
        var opts = new XmlSerializerOptions { ReferenceHandler = XmlReferenceHandler.Preserve };
        var polyOpts = new XmlSerializerOptions { ReferenceHandler = XmlReferenceHandler.Preserve, UseXsiTypeDiscriminator = true };
        const string refNs = XmlReferenceHandler.ReferenceNamespace;

        // 1. Both z:id and z:ref on same element
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<RefGraphNode>($"<GraphNode xmlns:z=\"{refNs}\" z:id=\"1\" z:ref=\"1\" />", opts));

        // 2. Empty or whitespace z:id / z:ref
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<RefGraphNode>($"<GraphNode xmlns:z=\"{refNs}\" z:id=\"   \" />", opts));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<RefGraphNode>($"<GraphNode xmlns:z=\"{refNs}\" z:ref=\"\" />", opts));

        // 3. xsi:nil combined with z:id or z:ref
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<RefGraphNode>($"<GraphNode xmlns:z=\"{refNs}\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:nil=\"true\" z:id=\"1\" />", opts));

        // 4. z:id on scalar or value type (ImmutableArray<int>)
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<RefGraphNode>($"<GraphNode xmlns:z=\"{refNs}\" z:id=\"1\"><Name z:id=\"2\">bad</Name></GraphNode>", opts));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<RefImmutableArrayContainer>($"<RefImmutableArrayContainer xmlns:z=\"{refNs}\" z:id=\"1\"><Values z:id=\"2\"><Item>1</Item></Values></RefImmutableArrayContainer>", opts));

        // 5. z:ref combined with extra attribute or discriminator
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<RefDagContainer>($"<DagContainer xmlns:z=\"{refNs}\" z:id=\"1\"><First z:id=\"2\"><Name>A</Name></First><Second z:ref=\"2\" extra=\"bad\" /></DagContainer>", opts));

        // 6. z:ref containing child elements or text
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<RefDagContainer>($"<DagContainer xmlns:z=\"{refNs}\" z:id=\"1\"><First z:id=\"2\"><Name>A</Name></First><Second z:ref=\"2\"><Name>evil</Name></Second></DagContainer>", opts));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<RefDagContainer>($"<DagContainer xmlns:z=\"{refNs}\" z:id=\"1\"><First z:id=\"2\"><Name>A</Name></First><Second z:ref=\"2\">evil</Second></DagContainer>", opts));

        // 7. Unresolved z:ref, forward ref, and root z:ref
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<RefGraphNode>($"<GraphNode xmlns:z=\"{refNs}\" z:ref=\"99\" />", opts));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<RefDagContainer>($"<DagContainer xmlns:z=\"{refNs}\" z:id=\"1\"><First z:ref=\"2\" /><Second z:id=\"2\"><Name>Late</Name></Second></DagContainer>", opts));

        // 8. Duplicate z:id
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<RefDagContainer>($"<DagContainer xmlns:z=\"{refNs}\" z:id=\"1\"><First z:id=\"1\"><Name>Dup</Name></First></DagContainer>", opts));

        // 9. Type mismatch on resolved z:ref
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<RefTypeMismatchEnvelope>($"<RefTypeMismatchEnvelope xmlns:z=\"{refNs}\" z:id=\"1\"><Node z:id=\"2\"><Name>N</Name></Node><Circle z:ref=\"2\" /></RefTypeMismatchEnvelope>", opts));

        // 10. Polymorphic allowlist smuggling via z:ref (unregistered subtype from concrete slot referenced in polymorphic base slot)
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<RefSmuggleEnvelope>(
                $"<RefSmuggleEnvelope xmlns:z=\"{refNs}\" z:id=\"1\"><Concrete z:id=\"2\"><Base>3</Base><Label>T</Label></Concrete><PolySlot z:ref=\"2\" /></RefSmuggleEnvelope>",
                polyOpts));

        // 11. MaxDepth enforcement on deep non-cyclic chain
        var shallowOpts = new XmlSerializerOptions { ReferenceHandler = XmlReferenceHandler.Preserve, MaxDepth = 3 };
        var deep = new RefGraphNode { Name = "0", Next = new RefGraphNode { Name = "1", Next = new RefGraphNode { Name = "2", Next = new RefGraphNode { Name = "3" } } } };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Serialize(deep, shallowOpts));
    }

    [Test]
    public void SourceGeneratedContext_DirectOverloads_HonorReferenceHandlerPreserve()
    {
        var ctx = new P18ReferenceContext(new XmlSerializerOptions { ReferenceHandler = XmlReferenceHandler.Preserve });
        var node = new RefGraphNode { Name = "DirectCtx" };
        node.Next = node;

        string xml = XmlSerializer.Serialize(node, ctx);
        xml.ShouldContain("z:ref=\"1\"",Shouldly.Case.Sensitive);

        var back = XmlSerializer.Deserialize<RefGraphNode>(xml, ctx);
        back.ShouldNotBeNull();
        back.Name.ShouldBe("DirectCtx");
        back.Next.ShouldBeSameAs(back);

        byte[] utf8 = XmlSerializer.SerializeToUtf8Bytes(node, ctx);
        var fromBytes = XmlSerializer.Deserialize<RefGraphNode>(utf8, ctx);
        fromBytes.ShouldNotBeNull();
        fromBytes.Next.ShouldBeSameAs(fromBytes);
    }
}
