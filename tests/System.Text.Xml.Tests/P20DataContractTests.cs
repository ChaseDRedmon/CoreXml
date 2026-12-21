using System.Runtime.Serialization;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Xml;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;
using StxSerializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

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

    [Fact]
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
        Assert.DoesNotContain("UnmarkedIgnored", stxXml, StringComparison.Ordinal);
        Assert.DoesNotContain("OptionalCount", stxXml, StringComparison.Ordinal);

        // Verify base-first + (Order, Ordinal) ordering in emitted XML
        int idxBaseA = stxXml.IndexOf("BaseA", StringComparison.Ordinal);
        int idxBaseZ = stxXml.IndexOf("BaseZ", StringComparison.Ordinal);
        int idxAlpha = stxXml.IndexOf("Alpha", StringComparison.Ordinal);
        int idxPayload = stxXml.IndexOf("Payload", StringComparison.Ordinal);
        int idxSecret = stxXml.IndexOf("SecretField", StringComparison.Ordinal);
        Assert.True(idxBaseA > 0 && idxBaseA < idxBaseZ && idxBaseZ < idxAlpha && idxAlpha < idxPayload && idxPayload < idxSecret);

        // STX -> BCL
        DcDerivedItem bclRead = DeserializeWithBcl<DcDerivedItem>(stxXml);
        Assert.Equal(7, bclRead.BaseA);
        Assert.Equal("base-z", bclRead.BaseZ);
        Assert.Equal("a1", bclRead.Alpha);
        Assert.Equal(0, bclRead.OptionalCount);
        Assert.Equal("c1", bclRead.Code);
        Assert.Equal("top-secret", bclRead.Secret);

        // BCL -> STX
        string bclXml = SerializeWithBcl(item);
        DcDerivedItem stxRead = StxSerializer.Deserialize<DcDerivedItem>(bclXml, opts)!;
        Assert.Equal(7, stxRead.BaseA);
        Assert.Equal("base-z", stxRead.BaseZ);
        Assert.Equal("a1", stxRead.Alpha);
        Assert.Equal("c1", stxRead.Code);
        Assert.Equal("top-secret", stxRead.Secret);
    }

    [Fact]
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
        Assert.Contains("high-priority", stxXml, StringComparison.Ordinal);
        Assert.Contains("r x", stxXml, StringComparison.Ordinal);
        Assert.Contains("OffsetMinutes", stxXml, StringComparison.Ordinal);
        Assert.Contains("KeyValueOfstringint", stxXml, StringComparison.Ordinal);

        // STX -> BCL
        DcCompositeEnvelope fromStx = DeserializeWithBcl<DcCompositeEnvelope>(stxXml);
        Assert.Equal("ORD-42", fromStx.Id);
        Assert.Equal(DcPriority.High, fromStx.Priority);
        Assert.Equal(DcPermissions.Read | DcPermissions.Execute, fromStx.Permissions);
        Assert.Equal(env.CreatedAt, fromStx.CreatedAt);
        Assert.Equal(env.UpdatedAt, fromStx.UpdatedAt);
        Assert.Equal(["alpha", "beta"], fromStx.Tags);
        Assert.Equal(["t1", "t2"], fromStx.CustomTags);
        Assert.Equal(90, fromStx.Metrics!["cpu"]);
        Assert.Equal(100, fromStx.CustomScores!["alice"]);
        var derived = Assert.IsType<DcDerivedItem>(fromStx.Item);
        Assert.Equal("derived", derived.Code);
        Assert.Equal(5, derived.OptionalCount);
        Assert.Equal("s", derived.Secret);

        // BCL -> STX
        string bclXml = SerializeWithBcl(env);
        DcCompositeEnvelope fromBcl = StxSerializer.Deserialize<DcCompositeEnvelope>(bclXml, opts)!;
        Assert.Equal("ORD-42", fromBcl.Id);
        Assert.Equal(DcPriority.High, fromBcl.Priority);
        Assert.Equal(DcPermissions.Read | DcPermissions.Execute, fromBcl.Permissions);
        Assert.Equal(env.CreatedAt, fromBcl.CreatedAt);
        Assert.Equal(env.UpdatedAt, fromBcl.UpdatedAt);
        Assert.Equal(["alpha", "beta"], fromBcl.Tags);
        Assert.Equal(["t1", "t2"], fromBcl.CustomTags);
        Assert.Equal(64, fromBcl.Metrics!["mem"]);
        Assert.Equal(85, fromBcl.CustomScores!["bob"]);
        var derived2 = Assert.IsType<DcDerivedItem>(fromBcl.Item);
        Assert.Equal("derived", derived2.Code);
        Assert.Equal("s", derived2.Secret);
    }

    [Fact]
    public void KnownType_method_name_resolves_polymorphic_derived_type()
    {
        XmlSerializerOptions opts = DataContractXmlTypeInfoResolver.CreateOptions();
        DcMethodBaseItem value = new DcMethodKnownItem { BaseA = 9, BaseZ = "z", Score = 99.5 };
        string stxXml = StxSerializer.Serialize(value, opts);
        DcMethodBaseItem bclRead = DeserializeWithBcl<DcMethodBaseItem>(stxXml);
        var dyn = Assert.IsType<DcMethodKnownItem>(bclRead);
        Assert.Equal(99.5, dyn.Score);

        string bclXml = SerializeWithBcl(value);
        DcMethodBaseItem stxRead = StxSerializer.Deserialize<DcMethodBaseItem>(bclXml, opts)!;
        var dyn2 = Assert.IsType<DcMethodKnownItem>(stxRead);
        Assert.Equal(99.5, dyn2.Score);
    }

    [Fact]
    public void IsRequired_throws_when_missing_on_deserialization()
    {
        XmlSerializerOptions opts = DataContractXmlTypeInfoResolver.CreateOptions();
        const string missingId = "<DcCompositeEnvelope xmlns=\"urn:p20:dc\"><Priority>low-priority</Priority></DcCompositeEnvelope>";
        Assert.Throws<XmlProcessingException>(() => StxSerializer.Deserialize<DcCompositeEnvelope>(missingId, opts));
    }

    [Fact]
    public void EnumMember_rejects_unmarked_DataContract_enum_value()
    {
        XmlSerializerOptions opts = DataContractXmlTypeInfoResolver.CreateOptions();
        var env = new DcCompositeEnvelope { Id = "1", Priority = DcPriority.NotIncluded };
        Assert.Throws<XmlProcessingException>(() => StxSerializer.Serialize(env, opts));
    }

    [Fact]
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
        Assert.NotNull(parsed.ExtensionData);

        string reemitted = StxSerializer.Serialize(parsed, opts);
        Assert.Contains("<FutureField>preserved-42</FutureField>", reemitted, StringComparison.Ordinal);
        Assert.Contains("<FutureNested><Child>ok</Child></FutureNested>", reemitted, StringComparison.Ordinal);
    }

    [Fact]
    public void IsReference_and_PreserveObjectReferences_interoperate_with_Bcl_on_cycles_and_shared_graphs()
    {
        XmlSerializerOptions defaultOpts = DataContractXmlTypeInfoResolver.CreateOptions();
        var shared = new DcGraphNode { Label = "leaf" };
        var root = new DcGraphNode { Label = "root", Next = shared, Twin = shared };
        shared.Next = root; // cycle!

        string stxXml = StxSerializer.Serialize(root, defaultOpts);
        Assert.Contains("Id=\"i1\"", stxXml, StringComparison.Ordinal);
        Assert.Contains("Ref=\"i1\"", stxXml, StringComparison.Ordinal);

        // STX -> BCL
        DcGraphNode bclGraph = DeserializeWithBcl<DcGraphNode>(stxXml);
        Assert.Same(bclGraph.Next, bclGraph.Twin);
        Assert.Same(bclGraph, bclGraph.Next!.Next);

        // BCL -> STX
        string bclXml = SerializeWithBcl(root);
        DcGraphNode stxGraph = StxSerializer.Deserialize<DcGraphNode>(bclXml, defaultOpts)!;
        Assert.Same(stxGraph.Next, stxGraph.Twin);
        Assert.Same(stxGraph, stxGraph.Next!.Next);

        // Non-IsReference type emits no z:Id under default options
        var nonRef = new DcNonRefNode { Name = "plain" };
        string nonRefXml = StxSerializer.Serialize(nonRef, defaultOpts);
        Assert.DoesNotContain("Id=", nonRefXml, StringComparison.Ordinal);

        // PreserveObjectReferences = true preserves cycles even without [DataContract(IsReference = true)]
        XmlSerializerOptions preserveOpts = DataContractXmlTypeInfoResolver.CreateOptions(new XmlDataContractOptions { PreserveObjectReferences = true });
        nonRef.Peer = nonRef;
        string preservedXml = StxSerializer.Serialize(nonRef, preserveOpts);
        DcNonRefNode bclCycle = DeserializeWithBcl<DcNonRefNode>(preservedXml, preserveRefs: true);
        Assert.Same(bclCycle, bclCycle.Peer);
    }

    [Fact]
    public void Lifecycle_callbacks_plain_poco_and_no_paramless_ctor_work()
    {
        XmlSerializerOptions opts = DataContractXmlTypeInfoResolver.CreateOptions();

        var cb = new DcCallbackModel { Value = "hello" };
        string cbXml = StxSerializer.Serialize(cb, opts);
        Assert.Equal(["Serializing", "Serialized"], cb.Events);
        DcCallbackModel cbRead = StxSerializer.Deserialize<DcCallbackModel>(cbXml, opts)!;
        Assert.Equal("hello", cbRead.Value);
        Assert.Equal(["Deserializing", "Deserialized"], cbRead.Events);

        var poco = new DcPlainPoco { Zeta = "z", Alpha = 3, Ignored = "drop" };
        string pocoXml = StxSerializer.Serialize(poco, opts);
        Assert.DoesNotContain("Ignored", pocoXml, StringComparison.Ordinal);
        Assert.True(pocoXml.IndexOf("Alpha", StringComparison.Ordinal) < pocoXml.IndexOf("Zeta", StringComparison.Ordinal));
        DcPlainPoco bclPoco = DeserializeWithBcl<DcPlainPoco>(pocoXml);
        Assert.Equal(3, bclPoco.Alpha);
        Assert.Equal("z", bclPoco.Zeta);

        var noCtor = new DcNoParamlessCtor("k-9");
        string noCtorXml = StxSerializer.Serialize(noCtor, opts);
        DcNoParamlessCtor noCtorRead = StxSerializer.Deserialize<DcNoParamlessCtor>(noCtorXml, opts)!;
        Assert.Equal("k-9", noCtorRead.Key);
    }

    [Fact]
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
        Assert.Equal("GEN-1", bclParsed.Id);
        Assert.Equal(DcPriority.High, bclParsed.Priority);
        Assert.Equal(DcPermissions.Read | DcPermissions.Write, bclParsed.Permissions);
        Assert.Equal(env.CreatedAt, bclParsed.CreatedAt);
        var bclDerived = Assert.IsType<DcDerivedItem>(bclParsed.Item);
        Assert.Equal("gen-secret", bclDerived.Secret);

        string bclXml = SerializeWithBcl(env);
        DcCompositeEnvelope genParsed = StxSerializer.Deserialize<DcCompositeEnvelope>(bclXml, ctx)!;
        Assert.Equal("GEN-1", genParsed.Id);
        Assert.Equal("gen-secret", Assert.IsType<DcDerivedItem>(genParsed.Item).Secret);

        // Source-generated cycle preservation with [DataContract(IsReference = true)]
        var node = new DcGraphNode { Label = "gen-cycle" };
        node.Next = node;
        string nodeXml = StxSerializer.Serialize(node, ctx);
        DcGraphNode nodeRead = StxSerializer.Deserialize<DcGraphNode>(nodeXml, ctx)!;
        Assert.Same(nodeRead, nodeRead.Next);

        // Source-generated no-paramless-ctor
        var noCtor = new DcNoParamlessCtor("gen-k");
        string noCtorXml = StxSerializer.Serialize(noCtor, ctx);
        Assert.Equal("gen-k", StxSerializer.Deserialize<DcNoParamlessCtor>(noCtorXml, ctx)!.Key);
    }

    [Fact]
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

        Assert.Contains(XmlConvert.EncodeLocalName("Queue Stack/Model"), generatedXml, StringComparison.Ordinal);
        Assert.Contains(XmlConvert.EncodeLocalName("Work Queue"), generatedXml, StringComparison.Ordinal);
        Assert.Contains(XmlConvert.EncodeLocalName("Undo Stack"), generatedXml, StringComparison.Ordinal);
        Assert.Equal(reflectionXml, generatedXml);

        // Round-trip generated XML through both source-generated context and reflection DataContract resolver
        DcQueueStackModel genRoundTrip = StxSerializer.Deserialize<DcQueueStackModel>(generatedXml, genCtx)!;
        DcQueueStackModel reflectionRoundTrip = StxSerializer.Deserialize<DcQueueStackModel>(generatedXml, reflectionOpts)!;
        Assert.Equal(["first", "second", "third"], genRoundTrip.WorkQueue!.ToArray());
        Assert.Equal(reflectionRoundTrip.WorkQueue!.ToArray(), genRoundTrip.WorkQueue!.ToArray());
        // Stack<T> enumerates top-to-bottom and pushes in order on deserialization (identical across source-gen & reflection)
        Assert.Equal(reflectionRoundTrip.UndoStack!.ToArray(), genRoundTrip.UndoStack!.ToArray());
    }

    [Fact]
    public void L11_DataContract_SourceGen_Roots_Collection_Mutators_For_Aot()
    {
        const string source = """
            using System.Collections.Generic;
            using System.Runtime.Serialization;
            using System.Text.Xml.Serialization;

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
        IEnumerable<MetadataReference> refs = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Append(typeof(StxSerializer).Assembly.Location)
            .Distinct(StringComparer.Ordinal)
            .Select(p => MetadataReference.CreateFromFile(p));
        var compilation = CSharpCompilation.Create("DcAotTest", [tree], refs, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var generator = new System.Text.Xml.SourceGeneration.XmlSerializerGenerator();
        GeneratorDriver driver = CSharpGeneratorDriver.Create(generator).RunGenerators(compilation);
        GeneratorDriverRunResult result = driver.GetRunResult();
        Assert.Empty(result.Diagnostics);
        string generated = string.Join("\n", result.GeneratedTrees.Select(static t => t.ToString()));

        Assert.Contains("DynamicDependency(\"Add\", typeof(global::System.Collections.Generic.HashSet<string>))", generated, StringComparison.Ordinal);
        Assert.Contains("DynamicDependency(\"Enqueue\", typeof(global::System.Collections.Generic.Queue<string>))", generated, StringComparison.Ordinal);
        Assert.Contains("DynamicDependency(\"Push\", typeof(global::System.Collections.Generic.Stack<int>))", generated, StringComparison.Ordinal);
        Assert.Contains("new global::System.Collections.Generic.HashSet<string>().Add(default!);", generated, StringComparison.Ordinal);
        Assert.Contains("new global::System.Collections.Generic.Queue<string>().Enqueue(default!);", generated, StringComparison.Ordinal);
        Assert.Contains("new global::System.Collections.Generic.Stack<int>().Push(default!);", generated, StringComparison.Ordinal);
    }
}
