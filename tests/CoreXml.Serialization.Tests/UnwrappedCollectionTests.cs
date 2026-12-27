using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml.Linq;
using BclXmlElement = System.Xml.Serialization.XmlElementAttribute;
using BclXmlAttribute = System.Xml.Serialization.XmlAttributeAttribute;
using BclXmlRoot = System.Xml.Serialization.XmlRootAttribute;
using BclSerializer = System.Xml.Serialization.XmlSerializer;
using StxSerializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

[BclXmlRoot("Query", Namespace = "urn:stx:test:query")]
[XmlRoot("Query", Namespace = "urn:stx:test:query")]
public sealed class UnwrappedEbXmlQuery
{
    [BclXmlAttribute("id")]
    [XmlAttribute("id")]
    public string Id { get; set; } = "";

    [BclXmlElement("Slot", Namespace = "urn:stx:test:rim")]
    [XmlElement("Slot", Namespace = "urn:stx:test:rim", IsUnwrapped = true)]
    public List<UnwrappedRimSlot> Slots { get; set; } = [];

    [BclXmlElement("Tag", Namespace = "urn:stx:test:query")]
    [XmlElement("Tag", Namespace = "urn:stx:test:query", IsUnwrapped = true)]
    public string[] Tags { get; set; } = [];

    [BclXmlElement("Code", Namespace = "urn:stx:test:query")]
    [XmlElement("Code", Namespace = "urn:stx:test:query", IsUnwrapped = true)]
    public List<int> Codes { get; set; } = [];
}

public sealed class UnwrappedRimSlot
{
    [BclXmlAttribute("name")]
    [XmlAttribute("name")]
    public string Name { get; set; } = "";

    [BclXmlElement("Value", Namespace = "urn:stx:test:rim")]
    [XmlElement("Value", Namespace = "urn:stx:test:rim", IsUnwrapped = true)]
    public List<string> Values { get; set; } = [];
}

[XmlRoot("FlatUnwrapped")]
[BclXmlRoot("FlatUnwrapped")]
public sealed class UnwrappedNoNsModel
{
    [BclXmlAttribute("code")]
    [XmlAttribute("code")]
    public string Code { get; set; } = "";

    [BclXmlElement("Item")]
    [XmlElement("Item", IsUnwrapped = true)]
    public List<UnwrappedLeaf>? Items { get; set; }

    [BclXmlElement("Label")]
    [XmlElement("Label", IsUnwrapped = true)]
    public string[]? Labels { get; set; }
}

public sealed class UnwrappedLeaf
{
    [BclXmlAttribute("value")]
    [XmlAttribute("value")]
    public string Value { get; set; } = "";
}

[XmlRoot("NullableItems")]
public sealed class UnwrappedNullableItemsModel
{
    [XmlElement("S", IsUnwrapped = true)]
    public List<string?> Strings { get; set; } = [];

    [XmlElement("N", IsUnwrapped = true)]
    public List<int?> Numbers { get; set; } = [];

    [XmlElement("Leaf", IsUnwrapped = true)]
    public List<UnwrappedLeaf?> Leaves { get; set; } = [];
}

[XmlRoot("RequiredUnwrapped")]
public sealed class RequiredUnwrappedModel
{
    [XmlElement("Entry", IsUnwrapped = true)]
    [XmlRequired]
    public List<string>? Entries { get; set; }
}

[XmlRoot("WhenReadingUnwrapped")]
public sealed class WhenReadingUnwrappedModel
{
    [XmlElement("Skip", IsUnwrapped = true)]
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenReading)]
    public List<string> Skipped { get; set; } = ["initial"];

    [XmlElement("Keep")]
    public string Keep { get; set; } = "";
}

public sealed class ConflictingArrayItemUnwrappedModel
{
    [XmlElement("Slot", IsUnwrapped = true)]
    [XmlArrayItem("Item")]
    public List<string> Slots { get; set; } = [];
}

public sealed class InvalidScalarUnwrappedModel
{
    [XmlElement("Count", IsUnwrapped = true)]
    public int Count { get; set; }
}

public sealed class InvalidStringUnwrappedModel
{
    [XmlElement("Text", IsUnwrapped = true)]
    public string Text { get; set; } = "";
}

public sealed class InvalidBytesUnwrappedModel
{
    [XmlElement("Data", IsUnwrapped = true)]
    public byte[] Data { get; set; } = [];
}

public sealed class InvalidDictionaryUnwrappedModel
{
    [XmlElement("Map", IsUnwrapped = true)]
    public Dictionary<string, int> Map { get; set; } = new(StringComparer.Ordinal);
}

[XmlRoot("CycleUnwrapped")]
public sealed class CycleUnwrappedModel
{
    [XmlElement("Child", IsUnwrapped = true)]
    public List<CycleUnwrappedModel> Children { get; set; } = [];
}

[XmlSerializable(typeof(UnwrappedEbXmlQuery))]
[XmlSerializable(typeof(UnwrappedNoNsModel))]
[XmlSerializable(typeof(UnwrappedNullableItemsModel))]
[XmlSerializable(typeof(RequiredUnwrappedModel))]
public sealed partial class UnwrappedDefaultContext : XmlSerializerContext;

[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(UnwrappedEbXmlQuery))]
[XmlSerializable(typeof(UnwrappedNoNsModel))]
[XmlSerializable(typeof(RequiredUnwrappedModel))]
public sealed partial class UnwrappedMetadataContext : XmlSerializerContext;

public sealed class UnwrappedCollectionTests
{
    private static UnwrappedEbXmlQuery CreateSampleQuery() => new()
    {
        Id = "urn:uuid:11111111-2222-3333-4444-555555555555",
        Slots =
        [
            new() { Name = "$XDSDocumentEntryPatientId", Values = ["'SYNTH-001^^^&2.16.840.1.113883.3.99999&ISO'"] },
            new() { Name = "$XDSDocumentEntryStatus", Values = ["('urn:oasis:names:tc:ebxml-regrep:StatusType:Approved')", "('urn:oasis:names:tc:ebxml-regrep:StatusType:Deprecated')"] },
        ],
        Tags = ["tefca", "iti-38"],
        Codes = [10, 20, 30],
    };
    [TestCase(false)]
    [TestCase(true)]
    public async Task Unwrapped_collections_match_native_BCL_across_all_tiers(bool indented)
    {
        var sample = CreateSampleQuery();
        var options = new XmlSerializerOptions { WriteIndented = indented };
        var defaultCtx = new UnwrappedDefaultContext(new XmlSerializerOptions { WriteIndented = indented });
        var metaCtx = new UnwrappedMetadataContext(new XmlSerializerOptions { WriteIndented = indented });

        // Native BCL oracle
        var bcl = new BclSerializer(typeof(UnwrappedEbXmlQuery));
        using var bclSw = new StringWriter();
        bcl.Serialize(bclSw, sample);
        var bclDoc = XDocument.Parse(bclSw.ToString());
        // Strip auto-generated xsi/xsd namespaces from BCL root for structural comparison
        foreach (var attr in bclDoc.Root!.Attributes().Where(a => a.IsNamespaceDeclaration &&
            (string.Equals(a.Value, "http://www.w3.org/2001/XMLSchema-instance", StringComparison.Ordinal) ||
             string.Equals(a.Value, "http://www.w3.org/2001/XMLSchema", StringComparison.Ordinal))).ToArray())
            attr.Remove();

        // 1. Reflection sync string + UTF-8 bytes + Stream
        string reflXml = StxSerializer.Serialize(sample, options);
        byte[] reflBytes = StxSerializer.SerializeToUtf8Bytes(sample, options);
        Encoding.UTF8.GetString(reflBytes).ShouldBe(reflXml);
        XNode.DeepEquals(bclDoc.Root, XDocument.Parse(reflXml).Root).ShouldBeTrue($"Reflection XML mismatch:\n{reflXml}");

        // 2. Source-gen Default (fast path) + Metadata
        string sgXml = StxSerializer.Serialize(sample, defaultCtx);
        byte[] sgBytes = StxSerializer.SerializeToUtf8Bytes(sample, defaultCtx);
        string metaXml = StxSerializer.Serialize(sample, metaCtx);
        Encoding.UTF8.GetString(sgBytes).ShouldBe(sgXml);
        XNode.DeepEquals(bclDoc.Root, XDocument.Parse(sgXml).Root).ShouldBeTrue($"SourceGen Default XML mismatch:\n{sgXml}");
        XNode.DeepEquals(bclDoc.Root, XDocument.Parse(metaXml).Root).ShouldBeTrue($"SourceGen Metadata XML mismatch:\n{metaXml}");

        // 3. Async PipeWriter / Stream write
        var pipe = new Pipe();
        await StxSerializer.SerializeAsync(pipe.Writer, sample, options);
        await pipe.Writer.CompleteAsync();
        using var pipeOut = new MemoryStream();
        await pipe.Reader.CopyToAsync(pipeOut);
        string pipeXml = Encoding.UTF8.GetString(pipeOut.ToArray());
        XNode.DeepEquals(bclDoc.Root, XDocument.Parse(pipeXml).Root).ShouldBeTrue($"PipeWriter XML mismatch:\n{pipeXml}");

        // 4. Deserialize across string, UTF-8 span, Stream, PipeReader (chunked), Reflection, SourceGen Default, SourceGen Metadata, AND native BCL output
        void AssertEqual(UnwrappedEbXmlQuery? actual)
        {
            actual.ShouldNotBeNull();
            actual.Id.ShouldBe(sample.Id);
            actual.Slots.Count.ShouldBe(2);
            actual.Slots[0].Name.ShouldBe("$XDSDocumentEntryPatientId");
            NUnit.Framework.Assert.That(actual.Slots[0].Values, Is.EqualTo(sample.Slots[0].Values).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            actual.Slots[1].Name.ShouldBe("$XDSDocumentEntryStatus");
            NUnit.Framework.Assert.That(actual.Slots[1].Values, Is.EqualTo(sample.Slots[1].Values).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            NUnit.Framework.Assert.That(actual.Tags, Is.EqualTo(sample.Tags).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            actual.Codes.ShouldBe(sample.Codes);
        }

        AssertEqual(StxSerializer.Deserialize<UnwrappedEbXmlQuery>(reflXml, options));
        AssertEqual(StxSerializer.Deserialize<UnwrappedEbXmlQuery>(reflBytes.AsSpan(), options));
        AssertEqual(StxSerializer.Deserialize<UnwrappedEbXmlQuery>(sgBytes.AsSpan(), defaultCtx));
        AssertEqual(StxSerializer.Deserialize<UnwrappedEbXmlQuery>(metaXml, metaCtx));
        AssertEqual(StxSerializer.Deserialize<UnwrappedEbXmlQuery>(bclSw.ToString(), options));

        // Chunked PipeReader async deserialization (7-byte chunks)
        var readPipe = new Pipe();
        var writerTask = Task.Run(async () =>
        {
            for (int offset = 0; offset < reflBytes.Length; offset += 7)
            {
                int len = Math.Min(7, reflBytes.Length - offset);
                await readPipe.Writer.WriteAsync(reflBytes.AsMemory(offset, len));
            }
            await readPipe.Writer.CompleteAsync();
        });
        var streamed = await StxSerializer.DeserializeAsync<UnwrappedEbXmlQuery>(readPipe.Reader, options);
        await writerTask;
        AssertEqual(streamed);

        // Native BCL can read STX-produced XML too
        using var stxSr = new StringReader(sgXml);
        AssertEqual((UnwrappedEbXmlQuery?)bcl.Deserialize(stxSr));
    }

    [Test]
    public async Task Interleaved_unwrapped_siblings_accumulate_into_separate_collections()
    {
        const string xml = """
            <FlatUnwrapped code="mix">
              <Item value="a" />
              <Label>first</Label>
              <Item value="b" />
              <Label>second</Label>
              <Item value="c" />
            </FlatUnwrapped>
            """;
        byte[] utf8 = Encoding.UTF8.GetBytes(xml);

        void Verify(UnwrappedNoNsModel? m)
        {
            m.ShouldNotBeNull();
            m.Code.ShouldBe("mix");
            m.Items.ShouldNotBeNull();
            NUnit.Framework.Assert.That(m.Items.Select(x => x.Value).ToArray(), Is.EqualTo(["a", "b", "c"]).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            NUnit.Framework.Assert.That(m.Labels, Is.EqualTo(["first", "second"]).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        }

        Verify(StxSerializer.Deserialize<UnwrappedNoNsModel>(xml));
        Verify(StxSerializer.Deserialize<UnwrappedNoNsModel>(utf8.AsSpan()));
        Verify(StxSerializer.Deserialize<UnwrappedNoNsModel>(utf8.AsSpan(), UnwrappedDefaultContext.Default));
        Verify(StxSerializer.Deserialize<UnwrappedNoNsModel>(xml, UnwrappedMetadataContext.Default));
        using var ms = new MemoryStream(utf8);
        Verify(await StxSerializer.DeserializeAsync<UnwrappedNoNsModel>(ms));
    }

    [Test]
    public async Task Empty_and_null_unwrapped_collections_are_omitted_and_parent_self_closes()
    {
        var emptyModel = new UnwrappedNoNsModel { Code = "empty", Items = [], Labels = null };
        const string expected = "<FlatUnwrapped code=\"empty\" />";

        StxSerializer.Serialize(emptyModel).ShouldBe(expected);
        StxSerializer.Serialize(emptyModel, UnwrappedDefaultContext.Default).ShouldBe(expected);
        StxSerializer.Serialize(emptyModel, UnwrappedMetadataContext.Default).ShouldBe(expected);

        var pipe = new Pipe();
        await StxSerializer.SerializeAsync(pipe.Writer, emptyModel);
        await pipe.Writer.CompleteAsync();
        using var ms = new MemoryStream();
        await pipe.Reader.CopyToAsync(ms);
        Encoding.UTF8.GetString(ms.ToArray()).ShouldBe(expected);

        // Omitted elements leave constructor defaults intact on read
        var roundTripped = StxSerializer.Deserialize<UnwrappedNoNsModel>(expected);
        roundTripped.ShouldNotBeNull();
        roundTripped.Code.ShouldBe("empty");
        roundTripped.Items.ShouldBeNull();
        roundTripped.Labels.ShouldBeNull();
    }

    [Test]
    public async Task Unwrapped_nullable_and_nil_items_round_trip_cleanly()
    {
        var model = new UnwrappedNullableItemsModel
        {
            Strings = ["one", null, "", "two"],
            Numbers = [1, null, 3],
            Leaves = [new() { Value = "x" }, null, new() { Value = "y" }],
        };

        string xml = StxSerializer.Serialize(model);
        string sgXml = StxSerializer.Serialize(model, UnwrappedDefaultContext.Default);
        sgXml.ShouldBe(xml);
        byte[] utf8 = Encoding.UTF8.GetBytes(xml);

        void Verify(UnwrappedNullableItemsModel? actual)
        {
            actual.ShouldNotBeNull();
            NUnit.Framework.Assert.That(actual.Strings, Is.EqualTo(["one", null, "", "two"]).Using((System.Collections.Generic.IEqualityComparer<string?>)StringComparer.Ordinal));
            actual.Numbers.ShouldBe([1, null, 3]);
            actual.Leaves.Count.ShouldBe(3);
            actual.Leaves[0]!.Value.ShouldBe("x");
            actual.Leaves[1].ShouldBeNull();
            actual.Leaves[2]!.Value.ShouldBe("y");
        }

        Verify(StxSerializer.Deserialize<UnwrappedNullableItemsModel>(xml));
        Verify(StxSerializer.Deserialize<UnwrappedNullableItemsModel>(utf8.AsSpan()));
        Verify(StxSerializer.Deserialize<UnwrappedNullableItemsModel>(utf8.AsSpan(), UnwrappedDefaultContext.Default));
        using var ms = new MemoryStream(utf8);
        Verify(await StxSerializer.DeserializeAsync<UnwrappedNullableItemsModel>(ms));
    }

    [Test]
    public async Task Unwrapped_collection_validation_required_whenReading_and_cycle_guards()
    {
        // Conflicting [XmlArrayItem] + IsUnwrapped
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => StxSerializer.Serialize(new ConflictingArrayItemUnwrappedModel()));

        // Non-collection / scalar / byte[] / dictionary
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => StxSerializer.Serialize(new InvalidScalarUnwrappedModel()));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => StxSerializer.Serialize(new InvalidStringUnwrappedModel()));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => StxSerializer.Serialize(new InvalidBytesUnwrappedModel()));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => StxSerializer.Serialize(new InvalidDictionaryUnwrappedModel()));

        // Manual XmlPropertyInfo mutual exclusion & dictionary rejection (sync & async)
        var baseListProp = new XmlPropertyInfo("Item", typeof(List<string>), static _ => null, static (_, _) => { }, XmlMemberKind.Element);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => { _ = baseListProp.WithCollectionItem("Entry").WithUnwrappedCollection(); });
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => { _ = baseListProp.WithUnwrappedCollection().WithCollectionItem("Entry"); });

        var manualDictProp = new XmlPropertyInfo(
            "Map",
            typeof(Dictionary<string, int>),
            static o => ((InvalidDictionaryUnwrappedModel)o).Map,
            static (o, v) => ((InvalidDictionaryUnwrappedModel)o).Map = (Dictionary<string, int>)v!,
            XmlMemberKind.Element).WithUnwrappedCollection();
        var manualDictType = new XmlTypeInfo(
            typeof(InvalidDictionaryUnwrappedModel),
            "DictWrap",
            static () => new InvalidDictionaryUnwrappedModel(),
            [manualDictProp]);
        var manualOptions = new XmlSerializerOptions
        {
            TypeInfoResolver = new SingleTypeResolver(manualDictType),
        };
        var dictModel = new InvalidDictionaryUnwrappedModel { Map = new Dictionary<string, int>(StringComparer.Ordinal) { ["a"] = 1 } };
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => { _ = StxSerializer.Serialize(dictModel, manualOptions); });
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => { _ = StxSerializer.Deserialize<InvalidDictionaryUnwrappedModel>("<DictWrap><Map>1</Map></DictWrap>", manualOptions); });
        using (var ms = new MemoryStream())
            await ShouldlyTestExtensions.ShouldThrowExactAsync<NotSupportedException>(() => StxSerializer.SerializeAsync(ms, dictModel, manualOptions));
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes("<DictWrap><Map>1</Map></DictWrap>")))
            await ShouldlyTestExtensions.ShouldThrowExactAsync<NotSupportedException>(() => StxSerializer.DeserializeAsync<InvalidDictionaryUnwrappedModel>(ms, manualOptions).AsTask());

        // Required unwrapped collection: null on write & missing on read throw across Reflection, SourceGen Default, and SourceGen Metadata
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => StxSerializer.Serialize(new RequiredUnwrappedModel { Entries = null }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => StxSerializer.Serialize(new RequiredUnwrappedModel { Entries = null }, UnwrappedDefaultContext.Default));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => StxSerializer.Serialize(new RequiredUnwrappedModel { Entries = null }, UnwrappedMetadataContext.Default));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => StxSerializer.Deserialize<RequiredUnwrappedModel>("<RequiredUnwrapped />"));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => StxSerializer.Deserialize<RequiredUnwrappedModel>("<RequiredUnwrapped />", UnwrappedDefaultContext.Default));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => StxSerializer.Deserialize<RequiredUnwrappedModel>("<RequiredUnwrapped />", UnwrappedMetadataContext.Default));
        var okReq = StxSerializer.Deserialize<RequiredUnwrappedModel>("<RequiredUnwrapped><Entry>ok</Entry></RequiredUnwrapped>");
        NUnit.Framework.Assert.That(okReq!.Entries, Is.EqualTo(["ok"]).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        var okReqSg = StxSerializer.Deserialize<RequiredUnwrappedModel>("<RequiredUnwrapped><Entry>ok</Entry></RequiredUnwrapped>", UnwrappedDefaultContext.Default);
        NUnit.Framework.Assert.That(okReqSg!.Entries, Is.EqualTo(["ok"]).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));

        // WhenReading skips repeated unwrapped siblings without mutating initial list
        var wr = StxSerializer.Deserialize<WhenReadingUnwrappedModel>("<WhenReadingUnwrapped><Skip>a</Skip><Skip>b</Skip><Keep>yes</Keep></WhenReadingUnwrapped>");
        NUnit.Framework.Assert.That(wr!.Skipped, Is.EqualTo(["initial"]).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        wr.Keep.ShouldBe("yes");

        // Reference cycle detection (default throws; IgnoreReferenceCycles = true emits xsi:nil without throwing)
        var root = new CycleUnwrappedModel();
        root.Children.Add(root);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => StxSerializer.Serialize(root));
        var ignoreCycleOptions = new XmlSerializerOptions { IgnoreReferenceCycles = true };
        string cycleXml = StxSerializer.Serialize(root, ignoreCycleOptions);
        cycleXml.ShouldContain("xsi:nil=\"true\"",Shouldly.Case.Sensitive);
        using (var cycleMs = new MemoryStream())
        {
            await StxSerializer.SerializeAsync(cycleMs, root, ignoreCycleOptions);
            Encoding.UTF8.GetString(cycleMs.ToArray()).ShouldBe(cycleXml);
        }
    }

    [Test]
    public void Unwrapped_collections_hit_source_gen_and_reflection_fast_paths_directly()
    {
        var query = CreateSampleQuery();
        var noNs = new UnwrappedNoNsModel
        {
            Code = "fast",
            Items = [new() { Value = "v1" }, new() { Value = "v2" }],
            Labels = ["l1", "l2"],
        };

        // Reflection fast write & fast read
        CoreXml.Internal.ReflectionFastWrite.TrySerializeToBytes(query, typeof(UnwrappedEbXmlQuery), new XmlSerializerOptions(), null, out byte[]? reflQueryBytes).ShouldBeTrue();
        reflQueryBytes.ShouldNotBeNull();
        CoreXml.Internal.ReflectionFastRead.TryDeserializeSpan(reflQueryBytes, typeof(UnwrappedEbXmlQuery), new XmlSerializerOptions(), null, out object? reflQueryObj).ShouldBeTrue();
        var reflQuery = reflQueryObj.ShouldBeOfType<UnwrappedEbXmlQuery>();
        reflQuery.Slots.Count.ShouldBe(2);
        NUnit.Framework.Assert.That(reflQuery.Tags, Is.EqualTo(query.Tags).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        reflQuery.Codes.ShouldBe(query.Codes);

        // Source-gen Default fast write & fast read
        (UnwrappedDefaultContext.Default.TrySerialize(typeof(UnwrappedEbXmlQuery), query, out byte[]? sgQueryBytes)).ShouldBeTrue();
        sgQueryBytes.ShouldNotBeNull();
        (UnwrappedDefaultContext.Default.TryDeserialize(typeof(UnwrappedEbXmlQuery), sgQueryBytes, out object? sgQueryObj)).ShouldBeTrue();
        var sgQuery = sgQueryObj.ShouldBeOfType<UnwrappedEbXmlQuery>();
        sgQuery.Slots.Count.ShouldBe(2);
        NUnit.Framework.Assert.That(sgQuery.Slots[1].Values, Is.EqualTo(query.Slots[1].Values).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));

        (UnwrappedDefaultContext.Default.TrySerialize(typeof(UnwrappedNoNsModel), noNs, out byte[]? sgNoNsBytes)).ShouldBeTrue();
        sgNoNsBytes.ShouldNotBeNull();
        (UnwrappedDefaultContext.Default.TryDeserialize(typeof(UnwrappedNoNsModel), sgNoNsBytes, out object? sgNoNsObj)).ShouldBeTrue();
        var sgNoNs = sgNoNsObj.ShouldBeOfType<UnwrappedNoNsModel>();
        NUnit.Framework.Assert.That(sgNoNs.Items!.Select(x => x.Value).ToArray(), Is.EqualTo(["v1", "v2"]).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        NUnit.Framework.Assert.That(sgNoNs.Labels, Is.EqualTo(["l1", "l2"]).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
    }

    private sealed class SingleTypeResolver(XmlTypeInfo info) : IXmlTypeInfoResolver
    {
        public XmlTypeInfo? GetTypeInfo(Type type) =>
            type == info.Type ? info : null;
    }
}
