using System.Runtime.Serialization;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using System.Xml;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using StxSerializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

[DataContract(Name = "OrderPriority", Namespace = "urn:p20:dc")]
public enum DcPriority
{
    [EnumMember(Value = "low-priority")]
    Low = 0,
    [EnumMember(Value = "high-priority")]
    High = 1,
    NotIncluded = 2
}

[Flags]
[DataContract(Namespace = "urn:p20:dc")]
public enum DcPermissions
{
    [EnumMember] None = 0,
    [EnumMember(Value = "r")] Read = 1,
    [EnumMember(Value = "w")] Write = 2,
    [EnumMember(Value = "x")] Execute = 4
}

[DataContract(Namespace = "urn:p20:base")]
[KnownType(typeof(DcDerivedItem))]
public class DcBaseItem
{
    [DataMember(Order = 1)]
    public string? BaseZ { get; set; }

    [DataMember(Order = 0)]
    public int BaseA { get; set; }

    public string? UnmarkedIgnored { get; set; }
}

[DataContract(Namespace = "urn:p20:dynbase")]
[KnownType(nameof(GetDynamicKnownTypes))]
public class DcMethodBaseItem
{
    [DataMember(Order = 0)]
    public int BaseA { get; set; }

    [DataMember(Order = 1)]
    public string? BaseZ { get; set; }

    private static Type[] GetDynamicKnownTypes() => [typeof(DcMethodKnownItem)];
}

[DataContract(Name = "SpecialDerived", Namespace = "urn:p20:derived")]
public sealed class DcDerivedItem : DcBaseItem
{
    [DataMember(Name = "Payload", Order = 2)]
    public string? Code { get; set; }

    [DataMember(Order = 1, EmitDefaultValue = false)]
    public int OptionalCount { get; set; }

    [DataMember(Order = 0)]
    public string? Alpha { get; set; }

    [DataMember(Name = "SecretField", Order = 3)]
    private string? _secret;

    public string? Secret
    {
        get => _secret;
        set => _secret = value;
    }
}

[DataContract(Name = "DynamicItem", Namespace = "urn:p20:dyn")]
public sealed class DcMethodKnownItem : DcMethodBaseItem
{
    [DataMember]
    public double Score { get; set; }
}

[CollectionDataContract(Name = "TagCollection", ItemName = "Tag", Namespace = "urn:p20:dc")]
public sealed class DcTagList : List<string>;

[CollectionDataContract(Name = "ScoreBoard", ItemName = "Entry", KeyName = "Player", ValueName = "Points", Namespace = "urn:p20:dc")]
public sealed class DcScoreMap : Dictionary<string, int>;

[DataContract(Namespace = "urn:p20:dc")]
public sealed class DcCompositeEnvelope : IExtensibleDataObject
{
    public ExtensionDataObject? ExtensionData { get; set; }

    [DataMember(IsRequired = true, Order = 0)]
    public string? Id { get; set; }

    [DataMember(Order = 1)]
    public DcPriority Priority { get; set; }

    [DataMember(Order = 2)]
    public DcPermissions Permissions { get; set; }

    [DataMember(Order = 3)]
    public DateTimeOffset CreatedAt { get; set; }

    [DataMember(Order = 4)]
    public DateTimeOffset? UpdatedAt { get; set; }

    [DataMember(Order = 5)]
    public List<string>? Tags { get; set; }

    [DataMember(Order = 6)]
    public DcTagList? CustomTags { get; set; }

    [DataMember(Order = 7)]
    public Dictionary<string, int>? Metrics { get; set; }

    [DataMember(Order = 8)]
    public DcScoreMap? CustomScores { get; set; }

    [DataMember(Order = 9)]
    public DcBaseItem? Item { get; set; }
}

[DataContract(Namespace = "urn:p20:dc", IsReference = true)]
public sealed class DcGraphNode
{
    [DataMember(Order = 0)]
    public string? Label { get; set; }

    [DataMember(Order = 1)]
    public DcGraphNode? Next { get; set; }

    [DataMember(Order = 2)]
    public DcGraphNode? Twin { get; set; }
}

[DataContract(Namespace = "urn:p20:dc")]
public sealed class DcNonRefNode
{
    [DataMember]
    public string? Name { get; set; }

    [DataMember]
    public DcNonRefNode? Peer { get; set; }
}

[DataContract(Namespace = "urn:p20:dc")]
public sealed class DcCallbackModel
{
    public List<string> Events { get; } = [];

    [DataMember]
    public string? Value { get; set; }

    [OnSerializing]
    private void OnSerializing(StreamingContext context) => Events.Add("Serializing");

    [OnSerialized]
    private void OnSerialized(StreamingContext context) => Events.Add("Serialized");

    [OnDeserializing]
    private void OnDeserializing(StreamingContext context) => Events.Add("Deserializing");

    [OnDeserialized]
    private void OnDeserialized(StreamingContext context) => Events.Add("Deserialized");
}

public sealed class DcPlainPoco
{
    public string? Zeta { get; set; }
    public int Alpha { get; set; }

    [IgnoreDataMember]
    public string? Ignored { get; set; }
}

[DataContract(Namespace = "urn:p20:dc")]
public sealed class DcNoParamlessCtor
{
    public DcNoParamlessCtor(string key) => Key = key;

    [DataMember]
    public string? Key { get; private set; }
}

[DataContract(Name = "Queue Stack/Model", Namespace = "urn:p20:dc")]
public sealed class DcQueueStackModel
{
    [DataMember(Name = "Work Queue", Order = 0)]
    public Queue<string>? WorkQueue { get; set; }

    [DataMember(Name = "Undo Stack", Order = 1)]
    public Stack<int>? UndoStack { get; set; }
}

[XmlSourceGenerationOptions(UseDataContractAttributes = true)]
[XmlSerializable(typeof(DcDerivedItem))]
[XmlSerializable(typeof(DcCompositeEnvelope))]
[XmlSerializable(typeof(DcGraphNode))]
[XmlSerializable(typeof(DcCallbackModel))]
[XmlSerializable(typeof(DcPlainPoco))]
[XmlSerializable(typeof(DcNoParamlessCtor))]
[XmlSerializable(typeof(DcQueueStackModel))]
public partial class P20DataContractGenContext : XmlSerializerContext;

public sealed class P20DataContractTests
{
    private static string SerializeWithBcl<T>(T value, bool preserveRefs = false, Type[]? knownTypes = null)
    {
        var settings = new DataContractSerializerSettings
        {
            PreserveObjectReferences = preserveRefs,
            KnownTypes = knownTypes
        };
        var dcs = new DataContractSerializer(typeof(T), settings);
        using var ms = new MemoryStream();
        using (var xw = XmlWriter.Create(ms, new XmlWriterSettings { Encoding = new UTF8Encoding(false), OmitXmlDeclaration = true }))
        {
            dcs.WriteObject(xw, value);
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static T DeserializeWithBcl<T>(string xml, bool preserveRefs = false, Type[]? knownTypes = null)
    {
        var settings = new DataContractSerializerSettings
        {
            PreserveObjectReferences = preserveRefs,
            KnownTypes = knownTypes
        };
        var dcs = new DataContractSerializer(typeof(T), settings);
        using var sr = new StringReader(xml);
        using var xr = XmlReader.Create(sr);
        return (T)dcs.ReadObject(xr)!;
    }

    [Test]
    public void Reflection_and_Bcl_interoperate_on_hierarchy_ordering_private_members_and_EmitDefaultValue()
    {
        XmlSerializerOptions opts = DataContractXmlTypeInfoResolver.CreateOptions();
        var item = new DcDerivedItem
        {
            BaseA = 7,
            BaseZ = "base-z",
            UnmarkedIgnored = "should-not-appear",
            Alpha = "a1",
            OptionalCount = 0, // EmitDefaultValue = false -> omitted
            Code = "c1",
            Secret = "top-secret"
        };

        string stxXml = StxSerializer.Serialize(item, opts);
        stxXml.ShouldNotContain("UnmarkedIgnored",Shouldly.Case.Sensitive);
        stxXml.ShouldNotContain("OptionalCount",Shouldly.Case.Sensitive);

        // Verify base-first + (Order, Ordinal) ordering in emitted XML
        int idxBaseA = stxXml.IndexOf("BaseA", StringComparison.Ordinal);
        int idxBaseZ = stxXml.IndexOf("BaseZ", StringComparison.Ordinal);
        int idxAlpha = stxXml.IndexOf("Alpha", StringComparison.Ordinal);
        int idxPayload = stxXml.IndexOf("Payload", StringComparison.Ordinal);
        int idxSecret = stxXml.IndexOf("SecretField", StringComparison.Ordinal);
        (idxBaseA > 0 && idxBaseA < idxBaseZ && idxBaseZ < idxAlpha && idxAlpha < idxPayload && idxPayload < idxSecret).ShouldBeTrue();

        // STX -> BCL
        DcDerivedItem bclRead = DeserializeWithBcl<DcDerivedItem>(stxXml);
        bclRead.BaseA.ShouldBe(7);
        bclRead.BaseZ.ShouldBe("base-z");
        bclRead.Alpha.ShouldBe("a1");
        bclRead.OptionalCount.ShouldBe(0);
        bclRead.Code.ShouldBe("c1");
        bclRead.Secret.ShouldBe("top-secret");

        // BCL -> STX
        string bclXml = SerializeWithBcl(item);
        DcDerivedItem stxRead = StxSerializer.Deserialize<DcDerivedItem>(bclXml, opts)!;
        stxRead.BaseA.ShouldBe(7);
        stxRead.BaseZ.ShouldBe("base-z");
        stxRead.Alpha.ShouldBe("a1");
        stxRead.Code.ShouldBe("c1");
        stxRead.Secret.ShouldBe("top-secret");
    }

    [Test]
    public void Composite_envelope_interoperates_with_Bcl_across_enums_flags_DateTimeOffset_collections_dicts_and_KnownType()
    {
        XmlSerializerOptions opts = DataContractXmlTypeInfoResolver.CreateOptions();
        var env = new DcCompositeEnvelope
        {
            Id = "ORD-42",
            Priority = DcPriority.High,
            Permissions = DcPermissions.Read | DcPermissions.Execute,
            CreatedAt = new DateTimeOffset(2026, 6, 15, 14, 30, 0, TimeSpan.FromHours(-5)),
            UpdatedAt = new DateTimeOffset(2026, 6, 16, 8, 15, 30, TimeSpan.FromHours(2)),
            Tags = ["alpha", "beta"],
            CustomTags = ["t1", "t2"],
            Metrics = new Dictionary<string, int>(StringComparer.Ordinal) { ["cpu"] = 90, ["mem"] = 64 },
            CustomScores = new DcScoreMap { ["alice"] = 100, ["bob"] = 85 },
            Item = new DcDerivedItem { BaseA = 1, BaseZ = "bz", Alpha = "aa", OptionalCount = 5, Code = "derived", Secret = "s" }
        };

        string stxXml = StxSerializer.Serialize(env, opts);
        stxXml.ShouldContain("high-priority",Shouldly.Case.Sensitive);
        stxXml.ShouldContain("r x",Shouldly.Case.Sensitive);
        stxXml.ShouldContain("OffsetMinutes",Shouldly.Case.Sensitive);
        stxXml.ShouldContain("KeyValueOfstringint",Shouldly.Case.Sensitive);

        // STX -> BCL
        DcCompositeEnvelope fromStx = DeserializeWithBcl<DcCompositeEnvelope>(stxXml);
        fromStx.Id.ShouldBe("ORD-42");
        fromStx.Priority.ShouldBe(DcPriority.High);
        fromStx.Permissions.ShouldBe(DcPermissions.Read | DcPermissions.Execute);
        fromStx.CreatedAt.ShouldBe(env.CreatedAt);
        fromStx.UpdatedAt.ShouldBe(env.UpdatedAt);
        fromStx.Tags.ShouldBe(["alpha", "beta"]);
        fromStx.CustomTags.ShouldBe(["t1", "t2"]);
        fromStx.Metrics!["cpu"].ShouldBe(90);
        fromStx.CustomScores!["alice"].ShouldBe(100);
        var derived = fromStx.Item.ShouldBeOfType<DcDerivedItem>();
        derived.Code.ShouldBe("derived");
        derived.OptionalCount.ShouldBe(5);
        derived.Secret.ShouldBe("s");

        // BCL -> STX
        string bclXml = SerializeWithBcl(env);
        DcCompositeEnvelope fromBcl = StxSerializer.Deserialize<DcCompositeEnvelope>(bclXml, opts)!;
        fromBcl.Id.ShouldBe("ORD-42");
        fromBcl.Priority.ShouldBe(DcPriority.High);
        fromBcl.Permissions.ShouldBe(DcPermissions.Read | DcPermissions.Execute);
        fromBcl.CreatedAt.ShouldBe(env.CreatedAt);
        fromBcl.UpdatedAt.ShouldBe(env.UpdatedAt);
        fromBcl.Tags.ShouldBe(["alpha", "beta"]);
        fromBcl.CustomTags.ShouldBe(["t1", "t2"]);
        fromBcl.Metrics!["mem"].ShouldBe(64);
        fromBcl.CustomScores!["bob"].ShouldBe(85);
        var derived2 = fromBcl.Item.ShouldBeOfType<DcDerivedItem>();
        derived2.Code.ShouldBe("derived");
        derived2.Secret.ShouldBe("s");
    }

    [Test]
    public void KnownType_method_name_resolves_polymorphic_derived_type()
    {
        XmlSerializerOptions opts = DataContractXmlTypeInfoResolver.CreateOptions();
        DcMethodBaseItem value = new DcMethodKnownItem { BaseA = 9, BaseZ = "z", Score = 99.5 };
        string stxXml = StxSerializer.Serialize(value, opts);
        DcMethodBaseItem bclRead = DeserializeWithBcl<DcMethodBaseItem>(stxXml);
        var dyn = bclRead.ShouldBeOfType<DcMethodKnownItem>();
        dyn.Score.ShouldBe(99.5);

        string bclXml = SerializeWithBcl(value);
        DcMethodBaseItem stxRead = StxSerializer.Deserialize<DcMethodBaseItem>(bclXml, opts)!;
        var dyn2 = stxRead.ShouldBeOfType<DcMethodKnownItem>();
        dyn2.Score.ShouldBe(99.5);
    }

    [Test]
    public void IsRequired_throws_when_missing_on_deserialization()
    {
        XmlSerializerOptions opts = DataContractXmlTypeInfoResolver.CreateOptions();
        const string missingId = "<DcCompositeEnvelope xmlns=\"urn:p20:dc\"><Priority>low-priority</Priority></DcCompositeEnvelope>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => StxSerializer.Deserialize<DcCompositeEnvelope>(missingId, opts));
    }

    [Test]
    public void EnumMember_rejects_unmarked_DataContract_enum_value()
    {
        XmlSerializerOptions opts = DataContractXmlTypeInfoResolver.CreateOptions();
        var env = new DcCompositeEnvelope { Id = "1", Priority = DcPriority.NotIncluded };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => StxSerializer.Serialize(env, opts));
    }

    [Test]
    public void IExtensibleDataObject_round_trips_unknown_elements()
    {
        XmlSerializerOptions opts = DataContractXmlTypeInfoResolver.CreateOptions();
        const string v2Xml =
            "<DcCompositeEnvelope xmlns=\"urn:p20:dc\">" +
            "<Id>EXT-1</Id>" +
            "<Priority>low-priority</Priority>" +
            "<Permissions>r</Permissions>" +
            "<CreatedAt xmlns:a=\"http://schemas.datacontract.org/2004/07/System\"><a:DateTime>2026-01-01T00:00:00Z</a:DateTime><a:OffsetMinutes>0</a:OffsetMinutes></CreatedAt>" +
            "<FutureField>preserved-42</FutureField>" +
            "<FutureNested><Child>ok</Child></FutureNested>" +
            "</DcCompositeEnvelope>";

        DcCompositeEnvelope parsed = StxSerializer.Deserialize<DcCompositeEnvelope>(v2Xml, opts)!;
        parsed.ExtensionData.ShouldNotBeNull();

        string reemitted = StxSerializer.Serialize(parsed, opts);
        reemitted.ShouldContain("<FutureField>preserved-42</FutureField>",Shouldly.Case.Sensitive);
        reemitted.ShouldContain("<FutureNested><Child>ok</Child></FutureNested>",Shouldly.Case.Sensitive);
    }

    [Test]
    public void IsReference_and_PreserveObjectReferences_interoperate_with_Bcl_on_cycles_and_shared_graphs()
    {
        XmlSerializerOptions defaultOpts = DataContractXmlTypeInfoResolver.CreateOptions();
        var shared = new DcGraphNode { Label = "leaf" };
        var root = new DcGraphNode { Label = "root", Next = shared, Twin = shared };
        shared.Next = root; // cycle!

        string stxXml = StxSerializer.Serialize(root, defaultOpts);
        stxXml.ShouldContain("Id=\"i1\"",Shouldly.Case.Sensitive);
        stxXml.ShouldContain("Ref=\"i1\"",Shouldly.Case.Sensitive);

        // STX -> BCL
        DcGraphNode bclGraph = DeserializeWithBcl<DcGraphNode>(stxXml);
        bclGraph.Twin.ShouldBeSameAs(bclGraph.Next);
        bclGraph.Next!.Next.ShouldBeSameAs(bclGraph);

        // BCL -> STX
        string bclXml = SerializeWithBcl(root);
        DcGraphNode stxGraph = StxSerializer.Deserialize<DcGraphNode>(bclXml, defaultOpts)!;
        stxGraph.Twin.ShouldBeSameAs(stxGraph.Next);
        stxGraph.Next!.Next.ShouldBeSameAs(stxGraph);

        // Non-IsReference type emits no z:Id under default options
        var nonRef = new DcNonRefNode { Name = "plain" };
        string nonRefXml = StxSerializer.Serialize(nonRef, defaultOpts);
        nonRefXml.ShouldNotContain("Id=",Shouldly.Case.Sensitive);

        // PreserveObjectReferences = true preserves cycles even without [DataContract(IsReference = true)]
        XmlSerializerOptions preserveOpts = DataContractXmlTypeInfoResolver.CreateOptions(new XmlDataContractOptions { PreserveObjectReferences = true });
        nonRef.Peer = nonRef;
        string preservedXml = StxSerializer.Serialize(nonRef, preserveOpts);
        DcNonRefNode bclCycle = DeserializeWithBcl<DcNonRefNode>(preservedXml, preserveRefs: true);
        bclCycle.Peer.ShouldBeSameAs(bclCycle);
    }

    [Test]
    public void Lifecycle_callbacks_plain_poco_and_no_paramless_ctor_work()
    {
        XmlSerializerOptions opts = DataContractXmlTypeInfoResolver.CreateOptions();

        var cb = new DcCallbackModel { Value = "hello" };
        string cbXml = StxSerializer.Serialize(cb, opts);
        cb.Events.ShouldBe(["Serializing", "Serialized"]);
        DcCallbackModel cbRead = StxSerializer.Deserialize<DcCallbackModel>(cbXml, opts)!;
        cbRead.Value.ShouldBe("hello");
        cbRead.Events.ShouldBe(["Deserializing", "Deserialized"]);

        var poco = new DcPlainPoco { Zeta = "z", Alpha = 3, Ignored = "drop" };
        string pocoXml = StxSerializer.Serialize(poco, opts);
        pocoXml.ShouldNotContain("Ignored",Shouldly.Case.Sensitive);
        (pocoXml.IndexOf("Alpha", StringComparison.Ordinal) < pocoXml.IndexOf("Zeta", StringComparison.Ordinal)).ShouldBeTrue();
        DcPlainPoco bclPoco = DeserializeWithBcl<DcPlainPoco>(pocoXml);
        bclPoco.Alpha.ShouldBe(3);
        bclPoco.Zeta.ShouldBe("z");

        var noCtor = new DcNoParamlessCtor("k-9");
        string noCtorXml = StxSerializer.Serialize(noCtor, opts);
        DcNoParamlessCtor noCtorRead = StxSerializer.Deserialize<DcNoParamlessCtor>(noCtorXml, opts)!;
        noCtorRead.Key.ShouldBe("k-9");
    }

    [Test]
    public void Source_generated_DataContract_context_round_trips_and_matches_Bcl()
    {
        P20DataContractGenContext ctx = P20DataContractGenContext.Default;
        var env = new DcCompositeEnvelope
        {
            Id = "GEN-1",
            Priority = DcPriority.High,
            Permissions = DcPermissions.Read | DcPermissions.Write,
            CreatedAt = new DateTimeOffset(2026, 7, 1, 12, 0, 0, TimeSpan.FromHours(-4)),
            Tags = ["g1", "g2"],
            CustomTags = ["ct1"],
            Metrics = new Dictionary<string, int>(StringComparer.Ordinal) { ["k"] = 7 },
            CustomScores = new DcScoreMap { ["p1"] = 50 },
            Item = new DcDerivedItem { BaseA = 2, BaseZ = "b", Alpha = "a", Code = "c", Secret = "gen-secret" }
        };

        string genXml = StxSerializer.Serialize(env, ctx);
        DcCompositeEnvelope bclParsed = DeserializeWithBcl<DcCompositeEnvelope>(genXml);
        bclParsed.Id.ShouldBe("GEN-1");
        bclParsed.Priority.ShouldBe(DcPriority.High);
        bclParsed.Permissions.ShouldBe(DcPermissions.Read | DcPermissions.Write);
        bclParsed.CreatedAt.ShouldBe(env.CreatedAt);
        var bclDerived = bclParsed.Item.ShouldBeOfType<DcDerivedItem>();
        bclDerived.Secret.ShouldBe("gen-secret");

        string bclXml = SerializeWithBcl(env);
        DcCompositeEnvelope genParsed = StxSerializer.Deserialize<DcCompositeEnvelope>(bclXml, ctx)!;
        genParsed.Id.ShouldBe("GEN-1");
        genParsed.Item.ShouldBeOfType<DcDerivedItem>().Secret.ShouldBe("gen-secret");

        // Source-generated cycle preservation with [DataContract(IsReference = true)]
        var node = new DcGraphNode { Label = "gen-cycle" };
        node.Next = node;
        string nodeXml = StxSerializer.Serialize(node, ctx);
        DcGraphNode nodeRead = StxSerializer.Deserialize<DcGraphNode>(nodeXml, ctx)!;
        nodeRead.Next.ShouldBeSameAs(nodeRead);

        // Source-generated no-paramless-ctor
        var noCtor = new DcNoParamlessCtor("gen-k");
        string noCtorXml = StxSerializer.Serialize(noCtor, ctx);
        StxSerializer.Deserialize<DcNoParamlessCtor>(noCtorXml, ctx)!.Key.ShouldBe("gen-k");
    }

    [Test]
    public void Source_generated_DataContract_Queue_Stack_and_encoded_names_match_reflection_and_Bcl()
    {
        var model = new DcQueueStackModel
        {
            WorkQueue = new Queue<string>(["first", "second", "third"]),
            UndoStack = new Stack<int>([10, 20, 30]),
        };

        XmlSerializerOptions reflectionOpts = DataContractXmlTypeInfoResolver.CreateOptions();
        P20DataContractGenContext genCtx = P20DataContractGenContext.Default;

        string reflectionXml = StxSerializer.Serialize(model, reflectionOpts);
        string generatedXml = StxSerializer.Serialize(model, genCtx);

        generatedXml.ShouldContain(XmlConvert.EncodeLocalName("Queue Stack/Model"),Shouldly.Case.Sensitive);
        generatedXml.ShouldContain(XmlConvert.EncodeLocalName("Work Queue"),Shouldly.Case.Sensitive);
        generatedXml.ShouldContain(XmlConvert.EncodeLocalName("Undo Stack"),Shouldly.Case.Sensitive);
        generatedXml.ShouldBe(reflectionXml);

        // Round-trip generated XML through both source-generated context and reflection DataContract resolver
        DcQueueStackModel genRoundTrip = StxSerializer.Deserialize<DcQueueStackModel>(generatedXml, genCtx)!;
        DcQueueStackModel reflectionRoundTrip = StxSerializer.Deserialize<DcQueueStackModel>(generatedXml, reflectionOpts)!;
        genRoundTrip.WorkQueue!.ToArray().ShouldBe(["first", "second", "third"]);
        genRoundTrip.WorkQueue!.ToArray().ShouldBe(reflectionRoundTrip.WorkQueue!.ToArray());
        // Stack<T> enumerates top-to-bottom and pushes in order on deserialization (identical across source-gen & reflection)
        genRoundTrip.UndoStack!.ToArray().ShouldBe(reflectionRoundTrip.UndoStack!.ToArray());
    }

    [Test]
    public void L11_DataContract_SourceGen_Roots_Collection_Mutators_For_Aot()
    {
        const string source = """
            using System.Collections.Generic;
            using System.Runtime.Serialization;
            using CoreXml.Serialization;

            namespace DcAotTest;

            [DataContract(Namespace = "urn:dc:aot")]
            public sealed class Bag
            {
                [DataMember(Order = 0)] public HashSet<string>? Tags { get; set; }
                [DataMember(Order = 1)] public Queue<string>? Jobs { get; set; }
                [DataMember(Order = 2)] public Stack<int>? History { get; set; }
            }

            [XmlSourceGenerationOptions(UseDataContractAttributes = true)]
            [XmlSerializable(typeof(Bag))]
            public partial class BagContext : XmlSerializerContext;
            """;

        SyntaxTree tree = CSharpSyntaxTree.ParseText(source);
        IEnumerable<MetadataReference> refs = CoreXml.TestSupport.RoslynTestReferences.Full;
        var compilation = CSharpCompilation.Create("DcAotTest", [tree], refs, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var generator = new CoreXml.SourceGeneration.XmlSerializerGenerator();
        GeneratorDriver driver = CSharpGeneratorDriver.Create(generator).RunGenerators(compilation);
        GeneratorDriverRunResult result = driver.GetRunResult();
        result.Diagnostics.ShouldBeEmpty();
        string generated = string.Join("\n", result.GeneratedTrees.Select(static t => t.ToString()));

        generated.ShouldContain("DynamicDependency(\"Add\", typeof(global::System.Collections.Generic.HashSet<string>))",Shouldly.Case.Sensitive);
        generated.ShouldContain("DynamicDependency(\"Enqueue\", typeof(global::System.Collections.Generic.Queue<string>))",Shouldly.Case.Sensitive);
        generated.ShouldContain("DynamicDependency(\"Push\", typeof(global::System.Collections.Generic.Stack<int>))",Shouldly.Case.Sensitive);
        generated.ShouldContain("new global::System.Collections.Generic.HashSet<string>().Add(default!);",Shouldly.Case.Sensitive);
        generated.ShouldContain("new global::System.Collections.Generic.Queue<string>().Enqueue(default!);",Shouldly.Case.Sensitive);
        generated.ShouldContain("new global::System.Collections.Generic.Stack<int>().Push(default!);",Shouldly.Case.Sensitive);
    }
}
