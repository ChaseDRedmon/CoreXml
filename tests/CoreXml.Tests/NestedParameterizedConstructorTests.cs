using System.Collections.Immutable;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.IO.Pipelines;
using System.Text;
using CoreXml.Nodes;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using Xunit;
using S = CoreXml.XmlSerializer;

namespace CoreXml.Tests;

public sealed class NestedParameterizedConstructorTests
{
    private static async Task<T> RoundTripAllTransportsAsync<T>(T value, XmlSerializerOptions? options = null)
    {
        string xml = S.Serialize(value, options);
        T fromString = S.Deserialize<T>(xml, options)!;
        T fromCharSpan = S.Deserialize<T>(xml.AsSpan(), options)!;
        byte[] utf8 = S.SerializeToUtf8Bytes(value, options);
        T fromUtf8Span = S.Deserialize<T>(utf8.AsSpan(), options)!;

        using var syncStream = new MemoryStream(utf8, writable: false);
        T fromSyncStream = S.Deserialize<T>(syncStream, options)!;

        using var reader = (options ?? XmlSerializerOptions.Default).CreateReader(new StringReader(xml));
        T fromCoreReader = S.Deserialize<T>(reader, options)!;

        // Non-MemoryStream forces the async streaming PipeReader path (XmlSerializer.AsyncStreamRead.Frames.cs).
        await using var chunkedStream = new ChunkedReadStream(utf8, chunkSize: 13);
        T fromAsyncStream = (await S.DeserializeAsync<T>(chunkedStream, options))!;

        var pipe = new Pipe();
        await pipe.Writer.WriteAsync(utf8);
        await pipe.Writer.CompleteAsync();
        T fromPipe = (await S.DeserializeAsync<T>(pipe.Reader, options))!;
        await pipe.Reader.CompleteAsync();

        string canonical = S.Serialize(fromString, options);
        Assert.Equal(canonical, S.Serialize(fromCharSpan, options));
        Assert.Equal(canonical, S.Serialize(fromUtf8Span, options));
        Assert.Equal(canonical, S.Serialize(fromSyncStream, options));
        Assert.Equal(canonical, S.Serialize(fromCoreReader, options));
        Assert.Equal(canonical, S.Serialize(fromAsyncStream, options));
        Assert.Equal(canonical, S.Serialize(fromPipe, options));
        return fromPipe;
    }

    [Fact]
    public async Task Deeply_nested_positional_records_and_collections_round_trip_across_sync_and_async_transports()
    {
        var order = new NpcOrder(
            Id: 42,
            Buyer: new NpcCustomer("C-100", "Alice", new NpcAddress("123 Main St", "Seattle", new NpcGeo(47.6062, -122.3321))),
            Lines:
            [
                new NpcOrderLine("SKU-1", 2, 19.99m, ["fragile", "gift"]),
                new NpcOrderLine("SKU-2", 5, 4.50m, [])
            ],
            Backordered:
            [
                new NpcOrderLine("SKU-9", 1, 99.00m, ["delayed"])
            ],
            ByCode: new Dictionary<string, NpcOrderLine>(StringComparer.Ordinal)
            {
                ["primary"] = new NpcOrderLine("SKU-1", 2, 19.99m, ["fragile"]),
                ["spare"] = new NpcOrderLine("SKU-3", 1, 7.25m, ["bulk"])
            },
            Tags: [new NpcTag("vip"), new NpcTag("express")],
            Flags: ImmutableArray.Create(10, 20, 30))
        {
            Note = "leave at door",
            Priority = 3
        };

        var roundTripped = await RoundTripAllTransportsAsync(order);

        Assert.Equal(42, roundTripped.Id);
        Assert.Equal("C-100", roundTripped.Buyer.Code);
        Assert.Equal("Alice", roundTripped.Buyer.Name);
        Assert.Equal("Seattle", roundTripped.Buyer.Address.City);
        Assert.Equal(47.6062, roundTripped.Buyer.Address.Geo.Lat);
        Assert.Equal(-122.3321, roundTripped.Buyer.Address.Geo.Lon);
        Assert.Equal(2, roundTripped.Lines.Count);
        Assert.Equal("SKU-1", roundTripped.Lines[0].Sku);
        Assert.Equal(["fragile", "gift"], roundTripped.Lines[0].Labels);
        Assert.Equal("SKU-2", roundTripped.Lines[1].Sku);
        Assert.Empty(roundTripped.Lines[1].Labels);
        Assert.Single(roundTripped.Backordered);
        Assert.Equal("SKU-9", roundTripped.Backordered[0].Sku);
        Assert.Equal(2, roundTripped.ByCode.Count);
        Assert.Equal(7.25m, roundTripped.ByCode["spare"].UnitPrice);
        Assert.Contains(new NpcTag("vip"), roundTripped.Tags);
        Assert.Contains(new NpcTag("express"), roundTripped.Tags);
        Assert.Equal([10, 20, 30], roundTripped.Flags.ToArray());
        Assert.Equal("leave at door", roundTripped.Note);
        Assert.Equal(3, roundTripped.Priority);
    }

    [Fact]
    public async Task Root_collections_arrays_sets_and_dictionaries_of_positional_records_round_trip()
    {
        List<NpcOrderLine> list =
        [
            new("A", 1, 1.50m, ["x"]),
            new("B", 3, 2.25m, ["y", "z"])
        ];
        var rtList = await RoundTripAllTransportsAsync(list);
        Assert.Equal(2, rtList.Count);
        Assert.Equal("B", rtList[1].Sku);
        Assert.Equal(["y", "z"], rtList[1].Labels);

        NpcOrderLine[] array = [.. list];
        var rtArray = await RoundTripAllTransportsAsync(array);
        Assert.Equal(2, rtArray.Length);
        Assert.Equal("A", rtArray[0].Sku);

        IReadOnlyList<NpcTag> roList = [new("one"), new("two")];
        var rtRoList = await RoundTripAllTransportsAsync(roList);
        Assert.Equal([new NpcTag("one"), new NpcTag("two")], rtRoList);

        HashSet<NpcTag> set = [new("alpha"), new("beta")];
        var rtSet = await RoundTripAllTransportsAsync(set);
        Assert.Equal(2, rtSet.Count);
        Assert.Contains(new NpcTag("alpha"), rtSet);

        Dictionary<string, NpcAddress> dict = new(StringComparer.Ordinal)
        {
            ["home"] = new("10 Oak", "Denver", new(39.7392, -104.9903)),
            ["work"] = new("20 Pine", "Austin", new(30.2672, -97.7431))
        };
        var rtDict = await RoundTripAllTransportsAsync(dict);
        Assert.Equal("Austin", rtDict["work"].City);
        Assert.Equal(39.7392, rtDict["home"].Geo.Lat);
    }

    [Fact]
    public async Task Unwrapped_and_custom_array_item_collections_on_nested_parameterized_records_round_trip()
    {
        var invoice = new NpcUnwrappedInvoice(
            Number: "INV-9",
            Lines:
            [
                new NpcUnwrappedLine("L1", [new NpcTag("t1"), new NpcTag("t2")]),
                new NpcUnwrappedLine("L2", [new NpcTag("t3")])
            ],
            CatalogItems:
            [
                new NpcTag("cat-a"),
                new NpcTag("cat-b")
            ]);

        var rt = await RoundTripAllTransportsAsync(invoice);
        Assert.Equal("INV-9", rt.Number);
        Assert.Equal(2, rt.Lines.Count);
        Assert.Equal([new NpcTag("t1"), new NpcTag("t2")], rt.Lines[0].Tags);
        Assert.Equal([new NpcTag("t3")], rt.Lines[1].Tags);
        Assert.Equal([new NpcTag("cat-a"), new NpcTag("cat-b")], rt.CatalogItems);
    }

    [Fact]
    public async Task Nested_types_closed_generics_generic_inheritance_and_marked_constructors_round_trip()
    {
        var nested = new NpcOuterHost.NestedRecord(
            7,
            new NpcOuterHost.InnerHost.DeepRecord("deep-leaf", [1, 2, 3]));
        var rtNested = await RoundTripAllTransportsAsync(nested);
        Assert.Equal(7, rtNested.Id);
        Assert.Equal("deep-leaf", rtNested.Leaf.Label);
        Assert.Equal([1, 2, 3], rtNested.Leaf.Scores);

        var genericEnvelope = new NpcEnvelope<NpcOrderLine>(
            "env-1",
            new NpcOrderLine("GEN-1", 4, 12.00m, ["gen"]),
            [new NpcOrderLine("GEN-2", 1, 3.00m, [])]);
        var rtGeneric = await RoundTripAllTransportsAsync(genericEnvelope);
        Assert.Equal("env-1", rtGeneric.CorrelationId);
        Assert.Equal("GEN-1", rtGeneric.Payload.Sku);
        Assert.Single(rtGeneric.History);
        Assert.Equal("GEN-2", rtGeneric.History[0].Sku);

        var nestedGeneric = new NpcEnvelope<NpcEnvelope<NpcTag>>(
            "outer",
            new NpcEnvelope<NpcTag>("inner", new NpcTag("core"), [new NpcTag("prev")]),
            []);
        var rtNestedGeneric = await RoundTripAllTransportsAsync(nestedGeneric);
        Assert.Equal("inner", rtNestedGeneric.Payload.CorrelationId);
        Assert.Equal("core", rtNestedGeneric.Payload.Payload.Name);

        var derivedGeneric = new NpcDerivedGenericEntity(88, new NpcTag("derived"), "extra");
        var rtDerived = await RoundTripAllTransportsAsync(derivedGeneric);
        Assert.Equal(88, rtDerived.Id);
        Assert.Equal("derived", rtDerived.Tag.Name);
        Assert.Equal("extra", rtDerived.Note);

        var marked = NpcMarkedParent.Create(
            new NpcMarkedChild("chosen", [4, 5]));
        var rtMarked = await RoundTripAllTransportsAsync(marked);
        Assert.Equal("chosen", rtMarked.Child.Label);
        Assert.Equal([4, 5], rtMarked.Child.Numbers);
    }

    [Fact]
    public async Task Ordinary_class_parent_with_parameterized_children_and_parameterized_parent_with_ordinary_children_round_trip()
    {
        var mixed = new NpcOrdinaryHost
        {
            Title = "host",
            Primary = new NpcParamWithOrdinaryChild(
                "param-mid",
                new NpcOrdinaryLeaf { Code = "L-1", Count = 9 },
                [new NpcOrdinaryLeaf { Code = "L-2", Count = 10 }])
        };

        var rt = await RoundTripAllTransportsAsync(mixed);
        Assert.Equal("host", rt.Title);
        Assert.NotNull(rt.Primary);
        Assert.Equal("param-mid", rt.Primary.Name);
        Assert.Equal("L-1", rt.Primary.Lead.Code);
        Assert.Equal(9, rt.Primary.Lead.Count);
        Assert.Single(rt.Primary.Backup);
        Assert.Equal("L-2", rt.Primary.Backup[0].Code);
    }

    [Fact]
    public async Task Defaults_DefaultValue_PreserveInitOnly_Required_Nullable_and_assignmentOrder_work_on_nested_parameterized_models()
    {
        // 1. Optional ctor defaults + [DefaultValue] + ApplyDefaultValuesOnRead on nested child.
        const string emptyChildXml = "<NpcDefaultsHost><Child /></NpcDefaultsHost>";
        var defaultOpts = new XmlSerializerOptions { ApplyDefaultValuesOnRead = true };
        var defaultsHost = S.Deserialize<NpcDefaultsHost>(emptyChildXml, defaultOpts)!;
        Assert.NotNull(defaultsHost.Child);
        Assert.Equal(77, defaultsHost.Child.Code);
        Assert.Equal("attr-default", defaultsHost.Child.Label);
        Assert.Null(defaultsHost.Child.OptionalTag);
        Assert.True(defaultsHost.Child.Flags.IsDefault);
        Assert.Equal("unbound-default", defaultsHost.Child.UnboundNote);

        // 2. PreserveInitOnlyPropertyDefaults = false vs true on nested record with init collection/object properties + C# required.
        const string initXml = "<NpcInitHost><Child><Id>11</Id></Child></NpcInitHost>";
        var legacyInit = S.Deserialize<NpcInitHost>(initXml)!;
        Assert.Equal(11, legacyInit.Child.Id);
        Assert.Null(legacyInit.Child.SeededTags);
        Assert.Equal("kept-set", legacyInit.Child.MutableNote);

        var preserveOpts = new XmlSerializerOptions { PreserveInitOnlyPropertyDefaults = true };
        var preservedInit = S.Deserialize<NpcInitHost>(initXml, preserveOpts)!;
        Assert.Equal(11, preservedInit.Child.Id);
        Assert.Equal([new NpcTag("seed")], preservedInit.Child.SeededTags);
        Assert.Equal("kept-set", preservedInit.Child.MutableNote);

        // C# required child object & collection on nested record with PreserveInitOnlyPropertyDefaults = true.
        Assert.Throws<XmlProcessingException>(() =>
            S.Deserialize<NpcCSharpRequiredHost>("<NpcCSharpRequiredHost><Child><Id>1</Id></Child></NpcCSharpRequiredHost>", preserveOpts));
        var csharpReq = S.Deserialize<NpcCSharpRequiredHost>(
            "<NpcCSharpRequiredHost><Child><Id>1</Id><Tag><Name>ok</Name></Tag><Items><Item>5</Item></Items></Child></NpcCSharpRequiredHost>",
            preserveOpts)!;
        Assert.Equal("ok", csharpReq.Child.Tag.Name);
        Assert.Equal([5], csharpReq.Child.Items);

        // [SetsRequiredMembers] with required non-scalar properties under default PreserveInitOnlyPropertyDefaults = false.
        var setsReq = S.Deserialize<NpcSetsRequiredHost>(
            "<NpcSetsRequiredHost><Child><Id>2</Id><Tag><Name>req</Name></Tag><Numbers><Item>8</Item></Numbers></Child></NpcSetsRequiredHost>")!;
        Assert.Equal(2, setsReq.Child.Id);
        Assert.Equal("req", setsReq.Child.Tag.Name);
        Assert.Equal([8], setsReq.Child.Numbers);

        // 3. RespectRequiredConstructorParameters & [XmlRequired] on nested record fail before parent/child creation.
        int beforeParent = NpcTrackedHost.Created;
        int beforeChild = NpcTrackedChild.Created;
        var reqCtorOpts = new XmlSerializerOptions { RespectRequiredConstructorParameters = true };
        Assert.Throws<XmlProcessingException>(() =>
            S.Deserialize<NpcTrackedHost>("<NpcTrackedHost><Child><Name>only-name</Name></Child></NpcTrackedHost>", reqCtorOpts));
        Assert.Equal(beforeParent, NpcTrackedHost.Created);
        Assert.Equal(beforeChild, NpcTrackedChild.Created);

        // Same check on async PipeReader path.
        var pipe = new Pipe();
        await pipe.Writer.WriteAsync("<NpcTrackedHost><Child><Name>only-name</Name></Child></NpcTrackedHost>"u8.ToArray());
        await pipe.Writer.CompleteAsync();
        await Assert.ThrowsAsync<XmlProcessingException>(async () =>
            await S.DeserializeAsync<NpcTrackedHost>(pipe.Reader, reqCtorOpts));
        await pipe.Reader.CompleteAsync();
        Assert.Equal(beforeParent, NpcTrackedHost.Created);
        Assert.Equal(beforeChild, NpcTrackedChild.Created);

        // 4. RespectNullableAnnotations rejects xsi:nil on non-nullable nested object ctor parameter.
        var nullableOpts = new XmlSerializerOptions { RespectNullableAnnotations = true };
        Assert.Throws<XmlProcessingException>(() =>
            S.Deserialize<NpcTrackedHost>(
                "<NpcTrackedHost><Child xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/></NpcTrackedHost>",
                nullableOpts));
        Assert.Throws<XmlProcessingException>(() =>
            S.Deserialize<NpcTrackedHost>(
                "<NpcTrackedHost><Child><Name>n</Name><Tag xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/></Child></NpcTrackedHost>",
                nullableOpts));
        Assert.Equal(beforeParent, NpcTrackedHost.Created);
        Assert.Equal(beforeChild, NpcTrackedChild.Created);

        // 5. Unbound mutable properties run in XML encounter order after ctor + OnDeserializing and before OnDeserialized.
        const string orderXml = "<NpcLifecycleHost><Child><Id>5</Id><Second><Name>s2</Name></Second><First>f1</First></Child></NpcLifecycleHost>";
        var lifecycleHost = S.Deserialize<NpcLifecycleHost>(orderXml)!;
        Assert.Equal(new[] { "ctor:5", "before", "Second:s2", "First:f1", "after" }, lifecycleHost.Child.Trace, StringComparer.Ordinal);

        await using var ms = new ChunkedReadStream(Encoding.UTF8.GetBytes(orderXml), chunkSize: 11);
        var asyncLifecycleHost = (await S.DeserializeAsync<NpcLifecycleHost>(ms))!;
        Assert.Equal(new[] { "ctor:5", "before", "Second:s2", "First:f1", "after" }, asyncLifecycleHost.Child.Trace, StringComparer.Ordinal);
    }

    [Fact]
    public async Task MaxDepth_duplicate_members_and_UnmappedMemberHandling_Disallow_are_enforced_on_nested_parameterized_models()
    {
        // 1. MaxDepth enforced across nested parameterized records (sync and async).
        var tree = new NpcTreeNode("root", new NpcTreeNode("L1", new NpcTreeNode("L2", new NpcTreeNode("L3"))));
        string treeXml = S.Serialize(tree);
        var shallowOpts = new XmlSerializerOptions { MaxDepth = 3 };
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<NpcTreeNode>(treeXml, shallowOpts));

        await using var chunkedTree = new ChunkedReadStream(Encoding.UTF8.GetBytes(treeXml), chunkSize: 9);
        await Assert.ThrowsAsync<XmlProcessingException>(async () =>
            await S.DeserializeAsync<NpcTreeNode>(chunkedTree, shallowOpts));

        // Exact depth fits.
        var exactTree = S.Deserialize<NpcTreeNode>(treeXml, new XmlSerializerOptions { MaxDepth = 6 })!;
        Assert.Equal("L3", exactTree.Left!.Left!.Left!.Name);

        // 2. Duplicate nested member detection fails before constructors run.
        int beforeParent = NpcTrackedHost.Created;
        int beforeChild = NpcTrackedChild.Created;
        const string dupXml = "<NpcTrackedHost><Child><Name>a</Name><Tag><Name>t1</Name></Tag><Tag><Name>t2</Name></Tag></Child></NpcTrackedHost>";
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<NpcTrackedHost>(dupXml));
        await using var chunkedDup = new ChunkedReadStream(Encoding.UTF8.GetBytes(dupXml), chunkSize: 7);
        await Assert.ThrowsAsync<XmlProcessingException>(async () => await S.DeserializeAsync<NpcTrackedHost>(chunkedDup));
        Assert.Equal(beforeParent, NpcTrackedHost.Created);
        Assert.Equal(beforeChild, NpcTrackedChild.Created);

        // 3. UnmappedMemberHandling.Disallow (both global option and attribute on nested record) fails before constructors run.
        const string unmappedXml = "<NpcTrackedHost><Child><Name>a</Name><Tag><Name>t1</Name></Tag><Unknown>x</Unknown></Child></NpcTrackedHost>";
        var disallowOpts = new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<NpcTrackedHost>(unmappedXml, disallowOpts));
        await using var chunkedUnmapped = new ChunkedReadStream(Encoding.UTF8.GetBytes(unmappedXml), chunkSize: 7);
        await Assert.ThrowsAsync<XmlProcessingException>(async () => await S.DeserializeAsync<NpcTrackedHost>(chunkedUnmapped, disallowOpts));
        Assert.Equal(beforeParent, NpcTrackedHost.Created);
        Assert.Equal(beforeChild, NpcTrackedChild.Created);

        const string strictChildXml = "<NpcStrictChildHost><Child><Name>ok</Name><Extra>nope</Extra></Child></NpcStrictChildHost>";
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<NpcStrictChildHost>(strictChildXml));
        await using var chunkedStrict = new ChunkedReadStream(Encoding.UTF8.GetBytes(strictChildXml), chunkSize: 7);
        await Assert.ThrowsAsync<XmlProcessingException>(async () => await S.DeserializeAsync<NpcStrictChildHost>(chunkedStrict));
    }

    [Fact]
    public async Task Self_referential_and_mutually_recursive_parameterized_records_handle_acyclic_trees_and_nil_termination()
    {
        var tree = new NpcTreeNode(
            "root",
            new NpcTreeNode("left", null, new NpcTreeNode("left-right")),
            new NpcTreeNode("right"));
        var rtTree = await RoundTripAllTransportsAsync(tree);
        Assert.Equal("root", rtTree.Name);
        Assert.Equal("left-right", rtTree.Left!.Right!.Name);
        Assert.Null(rtTree.Left.Left);
        Assert.Equal("right", rtTree.Right!.Name);

        // Mutual recursion: A -> B -> A -> null.
        var mutual = new NpcMutualA("a1", new NpcMutualB("b1", new NpcMutualA("a2", null)));
        var rtMutual = await RoundTripAllTransportsAsync(mutual);
        Assert.Equal("a2", rtMutual.B!.A!.Name);
        Assert.Null(rtMutual.B.A.B);

        // Self-referential collection tree.
        var org = new NpcOrgUnit("HQ", [new NpcOrgUnit("Eng", [new NpcOrgUnit("Core", [])]), new NpcOrgUnit("Ops", [])]);
        var rtOrg = await RoundTripAllTransportsAsync(org);
        Assert.Equal("Core", rtOrg.Children[0].Children[0].Name);
        Assert.Empty(rtOrg.Children[1].Children);

        // Required self-referential cycle: cannot be satisfied without xsi:nil (and fails under RespectNullableAnnotations).
        Assert.Throws<XmlProcessingException>(() =>
            S.Deserialize<NpcRequiredSelf>("<NpcRequiredSelf><Name>leaf</Name></NpcRequiredSelf>"));
        const string nilTerminated = "<NpcRequiredSelf><Name>root</Name><Next><Name>leaf</Name><Next xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/></Next></NpcRequiredSelf>";
        var nilTree = S.Deserialize<NpcRequiredSelf>(nilTerminated)!;
        Assert.Equal("leaf", nilTree.Next.Name);
        Assert.Null(nilTree.Next.Next);
        Assert.Throws<XmlProcessingException>(() =>
            S.Deserialize<NpcRequiredSelf>(nilTerminated, new XmlSerializerOptions { RespectNullableAnnotations = true }));
    }

    [Fact]
    public void ReferencePreservation_supports_DAG_and_parent_backref_but_rejects_self_cycles_and_duplicate_ids_cleanly()
    {
        var opts = new XmlSerializerOptions { ReferenceHandler = XmlReferenceHandler.Preserve };
        const string refNs = XmlReferenceHandler.ReferenceNamespace;

        // 1. Shared DAG of nested positional records preserves reference identity.
        var sharedCustomer = new NpcCustomer("C-1", "Shared", new NpcAddress("1 Way", "NYC", new NpcGeo(40.7, -74.0)));
        var pair = new NpcCustomerPair(sharedCustomer, sharedCustomer);
        string dagXml = S.Serialize(pair, opts);
        Assert.Contains("z:ref=\"2\"", dagXml, StringComparison.Ordinal);

        var rtPair = S.Deserialize<NpcCustomerPair>(dagXml, opts)!;
        Assert.Same(rtPair.Billing, rtPair.Shipping);
        Assert.Equal("Shared", rtPair.Billing.Name);

        // 2. Parameterless parent referenced by a nested parameterized child works cleanly.
        var owner = new NpcMutableOwner { Name = "Owner" };
        owner.Child = new NpcBackrefChild("RefChild", owner);
        string backrefXml = S.Serialize(owner, opts);
        var rtOwner = S.Deserialize<NpcMutableOwner>(backrefXml, opts)!;
        Assert.NotNull(rtOwner.Child);
        Assert.Same(rtOwner, rtOwner.Child.Owner);

        // 3. Direct self-cycle into a parameterized record fails cleanly (cannot register z:id before ctor returns).
        string selfCycleXml = $"<NpcTreeNode xmlns:z=\"{refNs}\" z:id=\"1\"><Name>loop</Name><Left z:ref=\"1\" /></NpcTreeNode>";
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<NpcTreeNode>(selfCycleXml, opts));

        // 4. Duplicate z:id between parameterized parent and nested child fails cleanly.
        string dupIdXml = $"<NpcTreeNode xmlns:z=\"{refNs}\" z:id=\"1\"><Name>p</Name><Left z:id=\"1\"><Name>c</Name></Left></NpcTreeNode>";
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<NpcTreeNode>(dupIdXml, opts));
    }

    [Fact]
    public async Task Parameterized_record_with_polymorphic_and_custom_converter_properties_round_trips()
    {
        var polyOpts = new XmlSerializerOptions { UseXsiTypeDiscriminator = true };
        var canvas = new NpcCanvasRecord(
            "Main",
            new NpcCircleShape { Radius = 5 },
            [new NpcCircleShape { Radius = 2 }, new NpcRectShape { Width = 3, Height = 4 }]);
        var rtCanvas = await RoundTripAllTransportsAsync(canvas, polyOpts);
        Assert.Equal("Main", rtCanvas.Title);
        Assert.Equal(5, Assert.IsType<NpcCircleShape>(rtCanvas.Primary).Radius);
        Assert.Equal(2, rtCanvas.Shapes.Count);
        Assert.Equal(4, Assert.IsType<NpcRectShape>(rtCanvas.Shapes[1]).Height);

        // Custom converter struct property inside a nested positional record.
        var convOpts = new XmlSerializerOptions();
        convOpts.Converters.Add(new NpcCustomTokenConverter());
        var tokenHost = new NpcTokenHost(new NpcTokenRecord("tok", new NpcCustomToken(99)));
        string tokenXml = S.Serialize(tokenHost, convOpts);
        var rtToken = S.Deserialize<NpcTokenHost>(tokenXml, convOpts)!;
        Assert.Equal("tok", rtToken.Entry.Name);
        Assert.Equal(99, rtToken.Entry.Token.Value);
    }

    [Fact]
    public void Strict_rejections_remain_enforced_for_invalid_parameterized_contracts()
    {
        // Open generic rejected in both reflection resolver and XmlTypeInfo.
        Assert.Throws<NotSupportedException>(() => ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(NpcEnvelope<>)));
        var dummyProp = new XmlPropertyInfo("Id", typeof(int), _ => 0, null);
        Assert.Throws<NotSupportedException>(() =>
            new XmlTypeInfo(typeof(NpcEnvelope<>), "env", null, [dummyProp], "", null, null, null, null, null, _ => new object(), [dummyProp], [0]));

        // Non-visible nested positional record rejected.
        Assert.Throws<NotSupportedException>(() => ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(PrivateNestedRecord)));
        Assert.Throws<NotSupportedException>(() =>
            new XmlTypeInfo(typeof(PrivateNestedRecord), "priv", null, [dummyProp], "", null, null, null, null, null, _ => new object(), [dummyProp], [0]));

        // ParamArray, ambiguous constructors without [XmlConstructor], unbound parameter without matching property, IAsyncEnumerable, choice, extension data, namespace declarations, wildcards, mixed content, Populate.
        foreach (Type bad in new[]
        {
            typeof(NpcParamArrayRecord),
            typeof(NpcAmbiguousCtors),
            typeof(NpcUnboundParam),
            typeof(NpcUnboundOptionalParam),
            typeof(NpcAsyncEnumRecord),
            typeof(NpcChoiceRecord),
            typeof(NpcExtensionDataRecord),
            typeof(NpcNamespaceDeclRecord),
            typeof(NpcMixedContentRecord),
            typeof(NpcPopulateRecord)
        })
        {
            Assert.Throws<NotSupportedException>(() => S.Deserialize("<" + bad.Name + "/>", bad));
        }
        Assert.Throws<InvalidOperationException>(() => S.Deserialize<NpcWildcardRecord>("<NpcWildcardRecord/>"));

        // Marked [XmlConstructor] on unsupported overflow/choice/async-enum contracts fails at GetTypeInfo immediately.
        foreach (Type markedBad in new[]
        {
            typeof(NpcMarkedAsyncEnum),
            typeof(NpcMarkedChoice),
            typeof(NpcMarkedExtensionData),
            typeof(NpcMarkedNamespaceDecl),
            typeof(NpcMarkedWildcard),
            typeof(NpcMarkedMixedContent),
            typeof(NpcMarkedPopulate)
        })
        {
            Assert.Throws<NotSupportedException>(() => ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(markedBad));
        }

        // Direct XmlTypeInfo.WithExtensionData / WithMixedContent reject parameterized contracts; manual WithNamespaceDeclarations fails closed on read.
        var tagInfo = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(NpcTag))!;
        Assert.Throws<NotSupportedException>(() => tagInfo.WithExtensionData(typeof(Dictionary<string, string?>), _ => null, (_, _) => { }));
        Assert.Throws<NotSupportedException>(() => tagInfo.WithMixedContent(XmlMixedContentInfo.CreateNodeList(typeof(List<XmlNode>), _ => null, (_, _) => { })));
        var badNsInfo = tagInfo.WithNamespaceDeclarations(typeof(XmlSerializerNamespaces), _ => null, (_, _) => { });
        Assert.Throws<NotSupportedException>(() => S.Deserialize("<NpcTag><Name>x</Name></NpcTag>", new XmlSerializerOptions(), badNsInfo));
    }

    private sealed record PrivateNestedRecord(int Id);

    private sealed class ChunkedReadStream(byte[] data, int chunkSize) : Stream
    {
        private int _offset;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            int n = Math.Min(Math.Min(count, chunkSize), data.Length - _offset);
            if (n <= 0) return 0;
            Array.Copy(data, _offset, buffer, offset, n);
            _offset += n;
            return n;
        }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int n = Math.Min(Math.Min(buffer.Length, chunkSize), data.Length - _offset);
            if (n <= 0) return ValueTask.FromResult(0);
            data.AsSpan(_offset, n).CopyTo(buffer.Span);
            _offset += n;
            return ValueTask.FromResult(n);
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

public sealed record NpcGeo(double Lat, double Lon);
public sealed record NpcAddress(string Street, string City, NpcGeo Geo);
public sealed record NpcCustomer([property: XmlAttribute("code")] string Code, string Name, NpcAddress Address);
public sealed record NpcTag(string Name);
public sealed record NpcOrderLine(string Sku, int Quantity, decimal UnitPrice, List<string> Labels);

public sealed record NpcOrder(
    [property: XmlAttribute("id")] int Id,
    NpcCustomer Buyer,
    List<NpcOrderLine> Lines,
    NpcOrderLine[] Backordered,
    Dictionary<string, NpcOrderLine> ByCode,
    HashSet<NpcTag> Tags,
    ImmutableArray<int> Flags)
{
    public string? Note { get; set; }
    public int Priority { get; init; }
}

public sealed record NpcUnwrappedLine(
    [property: XmlAttribute("code")] string Code,
    [property: XmlElement("Tag", IsUnwrapped = true)] List<NpcTag> Tags);

public sealed record NpcUnwrappedInvoice(
    [property: XmlAttribute("number")] string Number,
    [property: XmlElement("Line", IsUnwrapped = true)] List<NpcUnwrappedLine> Lines,
    [property: XmlArray("Catalog"), XmlArrayItem("Entry")] List<NpcTag> CatalogItems);

public static class NpcOuterHost
{
    public static class InnerHost
    {
        public sealed record DeepRecord(string Label, int[] Scores);
    }

    public sealed record NestedRecord(int Id, InnerHost.DeepRecord Leaf);
}

public sealed record NpcEnvelope<T>(string CorrelationId, T Payload, List<T> History);

public abstract record NpcGenericEntityBase<TId>(TId Id, NpcTag Tag);
public sealed record NpcDerivedGenericEntity(int Id, NpcTag Tag, string Note) : NpcGenericEntityBase<int>(Id, Tag);

public sealed class NpcMarkedChild
{
    public NpcMarkedChild() => throw new InvalidOperationException("Unselected parameterless constructor.");
    [XmlConstructor]
    public NpcMarkedChild(string label, List<int> numbers) { Label = label; Numbers = numbers; }
    public string Label { get; }
    public List<int> Numbers { get; }
}

public sealed class NpcMarkedParent
{
    public NpcMarkedParent() => throw new InvalidOperationException("Unselected parameterless constructor.");
    [XmlConstructor]
    private NpcMarkedParent(NpcMarkedChild child) => Child = child;
    public static NpcMarkedParent Create(NpcMarkedChild child) => new(child);
    public NpcMarkedChild Child { get; }
}

public sealed class NpcOrdinaryLeaf
{
    public string Code { get; set; } = "";
    public int Count { get; set; }
}

public sealed record NpcParamWithOrdinaryChild(string Name, NpcOrdinaryLeaf Lead, List<NpcOrdinaryLeaf> Backup);

public sealed class NpcOrdinaryHost
{
    public string Title { get; set; } = "";
    public NpcParamWithOrdinaryChild? Primary { get; set; }
}

public sealed record NpcDefaultsChild(
    int Code = 77,
    [property: DefaultValue("attr-default")] string? Label = null,
    NpcTag? OptionalTag = null,
    ImmutableArray<int> Flags = default)
{
    [DefaultValue("unbound-default")]
    public string? UnboundNote { get; set; }
}

public sealed record NpcDefaultsHost(NpcDefaultsChild? Child);

public sealed record NpcInitChild(int Id)
{
    public List<NpcTag>? SeededTags { get; init; } = [new NpcTag("seed")];
    public string MutableNote { get; set; } = "kept-set";
}

public sealed record NpcInitHost(NpcInitChild Child);

public sealed record NpcCSharpRequiredChild(int Id)
{
    public required NpcTag Tag { get; init; }
    public required List<int> Items { get; init; }
}

public sealed record NpcCSharpRequiredHost(NpcCSharpRequiredChild Child);

public sealed class NpcSetsRequiredChild
{
    [SetsRequiredMembers]
    public NpcSetsRequiredChild(int id)
    {
        Id = id;
        Tag = new NpcTag("ctor");
        Numbers = [];
    }

    public int Id { get; }
    public required NpcTag Tag { get; init; }
    public required List<int> Numbers { get; set; }
}

public sealed record NpcSetsRequiredHost(NpcSetsRequiredChild Child);

public sealed class NpcTrackedChild
{
    public static int Created;
    public NpcTrackedChild(string name, NpcTag tag)
    {
        Interlocked.Increment(ref Created);
        Name = name;
        Tag = tag;
    }

    public string Name { get; }
    public NpcTag Tag { get; }
}

public sealed class NpcTrackedHost
{
    public static int Created;
    public NpcTrackedHost(NpcTrackedChild child)
    {
        Interlocked.Increment(ref Created);
        Child = child;
    }

    public NpcTrackedChild Child { get; }
}

public sealed class NpcLifecycleChild : IXmlOnDeserializing, IXmlOnDeserialized
{
    private string? _first;
    private NpcTag? _second;

    public NpcLifecycleChild(int id)
    {
        Id = id;
        Trace.Add("ctor:" + id);
    }

    public int Id { get; }
    public string? First { get => _first; set { _first = value; Trace.Add("First:" + value); } }
    public NpcTag? Second { get => _second; set { _second = value; Trace.Add("Second:" + value?.Name); } }
    [XmlIgnore] public List<string> Trace { get; } = [];
    public void OnDeserializing() => Trace.Add("before");
    public void OnDeserialized() => Trace.Add("after");
}

public sealed record NpcLifecycleHost(NpcLifecycleChild Child);

public sealed record NpcTreeNode(string Name, NpcTreeNode? Left = null, NpcTreeNode? Right = null);
public sealed record NpcMutualA(string Name, NpcMutualB? B);
public sealed record NpcMutualB(string Name, NpcMutualA? A);
public sealed record NpcOrgUnit(string Name, List<NpcOrgUnit> Children);
public sealed record NpcRequiredSelf(string Name, [property: XmlRequired] NpcRequiredSelf Next);

[XmlUnmappedMemberHandling(XmlUnmappedMemberHandling.Disallow)]
public sealed record NpcStrictChild(string Name);
public sealed record NpcStrictChildHost(NpcStrictChild Child);

public sealed record NpcCustomerPair(NpcCustomer Billing, NpcCustomer Shipping);
public sealed class NpcMutableOwner { public string Name { get; set; } = ""; public NpcBackrefChild? Child { get; set; } }
public sealed record NpcBackrefChild(string Label, NpcMutableOwner Owner);

[XmlDerivedType(typeof(NpcCircleShape), "circle")]
[XmlDerivedType(typeof(NpcRectShape), "rect")]
public abstract class NpcShapeBase;
public sealed class NpcCircleShape : NpcShapeBase { public int Radius { get; set; } }
public sealed class NpcRectShape : NpcShapeBase { public int Width { get; set; } public int Height { get; set; } }
public sealed record NpcCanvasRecord(string Title, NpcShapeBase Primary, List<NpcShapeBase> Shapes);

public readonly record struct NpcCustomToken(int Value);
public sealed class NpcCustomTokenConverter : XmlConverter<NpcCustomToken>
{
    public override NpcCustomToken Read(CoreXmlReader reader, XmlSerializerOptions options)
        => new(int.Parse(reader.ReadElementContentAsString(), System.Globalization.CultureInfo.InvariantCulture));
    public override void Write(CoreXmlWriter writer, NpcCustomToken value, XmlSerializerOptions options)
        => writer.WriteString(value.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
}
public sealed record NpcTokenRecord(string Name, NpcCustomToken Token);
public sealed record NpcTokenHost(NpcTokenRecord Entry);

public sealed class NpcParamArrayRecord
{
    public NpcParamArrayRecord(params int[] values) => Values = values;
    public int[] Values { get; }
}
public sealed class NpcAmbiguousCtors
{
    public NpcAmbiguousCtors(int id) => Id = id;
    public NpcAmbiguousCtors(int id, string name) { Id = id; Name = name; }
    public int Id { get; }
    public string? Name { get; }
}
public sealed class NpcUnboundParam(int missing) { public int Id { get; } = missing; }
public sealed class NpcUnboundOptionalParam(int missing = 1) { public int Id { get; } = missing; }
public sealed record NpcAsyncEnumRecord(int Id, IAsyncEnumerable<int> Stream);
public sealed class NpcChoiceRecord(object value)
{
    [XmlElement("IntVal", typeof(int))]
    [XmlElement("StrVal", typeof(string))]
    public object Value { get; } = value;
}
public sealed class NpcExtensionDataRecord(int id)
{
    public int Id { get; } = id;
    [XmlExtensionData] public Dictionary<string, string?>? Extra { get; set; }
}
public sealed class NpcNamespaceDeclRecord(int id)
{
    public int Id { get; } = id;
    [XmlNamespaceDeclarations] public XmlSerializerNamespaces? Namespaces { get; set; }
}
public sealed class NpcWildcardRecord(int id)
{
    public int Id { get; } = id;
    [XmlAnyElement] public List<XmlElementNode>? Extras { get; set; }
}
public sealed class NpcMixedContentRecord(int id)
{
    [XmlAttribute("id")] public int Id { get; } = id;
    [XmlText]
    public List<XmlNode>? Nodes { get; set; }
}
public sealed class NpcPopulateRecord(int id)
{
    public int Id { get; } = id;
    [XmlObjectCreationHandling(XmlObjectCreationHandling.Populate)]
    public List<int> Items { get; } = [];
}

public sealed class NpcMarkedAsyncEnum
{
    [XmlConstructor] public NpcMarkedAsyncEnum(int id, IAsyncEnumerable<int> stream) { Id = id; Stream = stream; }
    public int Id { get; }
    public IAsyncEnumerable<int> Stream { get; }
}
public sealed class NpcMarkedChoice
{
    [XmlConstructor] public NpcMarkedChoice(object value) => Value = value;
    [XmlElement("IntVal", typeof(int))]
    [XmlElement("StrVal", typeof(string))]
    public object Value { get; }
}
public sealed class NpcMarkedExtensionData
{
    [XmlConstructor] public NpcMarkedExtensionData(int id) => Id = id;
    public int Id { get; }
    [XmlExtensionData] public Dictionary<string, string?>? Extra { get; set; }
}
public sealed class NpcMarkedNamespaceDecl
{
    [XmlConstructor] public NpcMarkedNamespaceDecl(int id) => Id = id;
    public int Id { get; }
    [XmlNamespaceDeclarations] public XmlSerializerNamespaces? Namespaces { get; set; }
}
public sealed class NpcMarkedWildcard
{
    [XmlConstructor] public NpcMarkedWildcard(int id) => Id = id;
    public int Id { get; }
    [XmlAnyElement] public List<XmlElementNode>? Extras { get; set; }
}
public sealed class NpcMarkedMixedContent
{
    [XmlConstructor] public NpcMarkedMixedContent(int id) => Id = id;
    [XmlAttribute("id")] public int Id { get; }
    [XmlText]
    public List<XmlNode>? Nodes { get; set; }
}
public sealed class NpcMarkedPopulate
{
    [XmlConstructor] public NpcMarkedPopulate(int id) => Id = id;
    public int Id { get; }
    [XmlObjectCreationHandling(XmlObjectCreationHandling.Populate)]
    public List<int> Items { get; } = [];
}
