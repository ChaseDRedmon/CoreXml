using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml.Linq;
using Xunit;
using BclXmlElement = System.Xml.Serialization.XmlElementAttribute;
using BclXmlAttribute = System.Xml.Serialization.XmlAttributeAttribute;
using BclXmlRoot = System.Xml.Serialization.XmlRootAttribute;
using BclSerializer = System.Xml.Serialization.XmlSerializer;
using StxSerializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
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
        Assert.Equal(reflXml, Encoding.UTF8.GetString(reflBytes));
        Assert.True(XNode.DeepEquals(bclDoc.Root, XDocument.Parse(reflXml).Root), $"Reflection XML mismatch:\n{reflXml}");

        // 2. Source-gen Default (fast path) + Metadata
        string sgXml = StxSerializer.Serialize(sample, defaultCtx);
        byte[] sgBytes = StxSerializer.SerializeToUtf8Bytes(sample, defaultCtx);
        string metaXml = StxSerializer.Serialize(sample, metaCtx);
        Assert.Equal(sgXml, Encoding.UTF8.GetString(sgBytes));
        Assert.True(XNode.DeepEquals(bclDoc.Root, XDocument.Parse(sgXml).Root), $"SourceGen Default XML mismatch:\n{sgXml}");
        Assert.True(XNode.DeepEquals(bclDoc.Root, XDocument.Parse(metaXml).Root), $"SourceGen Metadata XML mismatch:\n{metaXml}");

        // 3. Async PipeWriter / Stream write
        var pipe = new Pipe();
        await StxSerializer.SerializeAsync(pipe.Writer, sample, options);
        await pipe.Writer.CompleteAsync();
        using var pipeOut = new MemoryStream();
        await pipe.Reader.CopyToAsync(pipeOut);
        string pipeXml = Encoding.UTF8.GetString(pipeOut.ToArray());
        Assert.True(XNode.DeepEquals(bclDoc.Root, XDocument.Parse(pipeXml).Root), $"PipeWriter XML mismatch:\n{pipeXml}");

        // 4. Deserialize across string, UTF-8 span, Stream, PipeReader (chunked), Reflection, SourceGen Default, SourceGen Metadata, AND native BCL output
        void AssertEqual(UnwrappedEbXmlQuery? actual)
        {
            Assert.NotNull(actual);
            Assert.Equal(sample.Id, actual.Id);
            Assert.Equal(2, actual.Slots.Count);
            Assert.Equal("$XDSDocumentEntryPatientId", actual.Slots[0].Name);
            Assert.Equal(sample.Slots[0].Values, actual.Slots[0].Values, StringComparer.Ordinal);
            Assert.Equal("$XDSDocumentEntryStatus", actual.Slots[1].Name);
            Assert.Equal(sample.Slots[1].Values, actual.Slots[1].Values, StringComparer.Ordinal);
            Assert.Equal(sample.Tags, actual.Tags, StringComparer.Ordinal);
            Assert.Equal(sample.Codes, actual.Codes);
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

    [Fact]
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
            Assert.NotNull(m);
            Assert.Equal("mix", m.Code);
            Assert.NotNull(m.Items);
            Assert.Equal(["a", "b", "c"], m.Items.Select(x => x.Value).ToArray(), StringComparer.Ordinal);
            Assert.Equal(["first", "second"], m.Labels, StringComparer.Ordinal);
        }

        Verify(StxSerializer.Deserialize<UnwrappedNoNsModel>(xml));
        Verify(StxSerializer.Deserialize<UnwrappedNoNsModel>(utf8.AsSpan()));
        Verify(StxSerializer.Deserialize<UnwrappedNoNsModel>(utf8.AsSpan(), UnwrappedDefaultContext.Default));
        Verify(StxSerializer.Deserialize<UnwrappedNoNsModel>(xml, UnwrappedMetadataContext.Default));
        using var ms = new MemoryStream(utf8);
        Verify(await StxSerializer.DeserializeAsync<UnwrappedNoNsModel>(ms));
    }

    [Fact]
    public async Task Empty_and_null_unwrapped_collections_are_omitted_and_parent_self_closes()
    {
        var emptyModel = new UnwrappedNoNsModel { Code = "empty", Items = [], Labels = null };
        const string expected = "<FlatUnwrapped code=\"empty\" />";

        Assert.Equal(expected, StxSerializer.Serialize(emptyModel));
        Assert.Equal(expected, StxSerializer.Serialize(emptyModel, UnwrappedDefaultContext.Default));
        Assert.Equal(expected, StxSerializer.Serialize(emptyModel, UnwrappedMetadataContext.Default));

        var pipe = new Pipe();
        await StxSerializer.SerializeAsync(pipe.Writer, emptyModel);
        await pipe.Writer.CompleteAsync();
        using var ms = new MemoryStream();
        await pipe.Reader.CopyToAsync(ms);
        Assert.Equal(expected, Encoding.UTF8.GetString(ms.ToArray()));

        // Omitted elements leave constructor defaults intact on read
        var roundTripped = StxSerializer.Deserialize<UnwrappedNoNsModel>(expected);
        Assert.NotNull(roundTripped);
        Assert.Equal("empty", roundTripped.Code);
        Assert.Null(roundTripped.Items);
        Assert.Null(roundTripped.Labels);
    }

    [Fact]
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
        Assert.Equal(xml, sgXml);
        byte[] utf8 = Encoding.UTF8.GetBytes(xml);

        void Verify(UnwrappedNullableItemsModel? actual)
        {
            Assert.NotNull(actual);
            Assert.Equal(["one", null, "", "two"], actual.Strings, StringComparer.Ordinal);
            Assert.Equal([1, null, 3], actual.Numbers);
            Assert.Equal(3, actual.Leaves.Count);
            Assert.Equal("x", actual.Leaves[0]!.Value);
            Assert.Null(actual.Leaves[1]);
            Assert.Equal("y", actual.Leaves[2]!.Value);
        }

        Verify(StxSerializer.Deserialize<UnwrappedNullableItemsModel>(xml));
        Verify(StxSerializer.Deserialize<UnwrappedNullableItemsModel>(utf8.AsSpan()));
        Verify(StxSerializer.Deserialize<UnwrappedNullableItemsModel>(utf8.AsSpan(), UnwrappedDefaultContext.Default));
        using var ms = new MemoryStream(utf8);
        Verify(await StxSerializer.DeserializeAsync<UnwrappedNullableItemsModel>(ms));
    }

    [Fact]
    public async Task Unwrapped_collection_validation_required_whenReading_and_cycle_guards()
    {
        // Conflicting [XmlArrayItem] + IsUnwrapped
        Assert.Throws<InvalidOperationException>(() => StxSerializer.Serialize(new ConflictingArrayItemUnwrappedModel()));

        // Non-collection / scalar / byte[] / dictionary
        Assert.Throws<NotSupportedException>(() => StxSerializer.Serialize(new InvalidScalarUnwrappedModel()));
        Assert.Throws<NotSupportedException>(() => StxSerializer.Serialize(new InvalidStringUnwrappedModel()));
        Assert.Throws<NotSupportedException>(() => StxSerializer.Serialize(new InvalidBytesUnwrappedModel()));
        Assert.Throws<NotSupportedException>(() => StxSerializer.Serialize(new InvalidDictionaryUnwrappedModel()));

        // Manual XmlPropertyInfo mutual exclusion & dictionary rejection (sync & async)
        var baseListProp = new XmlPropertyInfo("Item", typeof(List<string>), static _ => null, static (_, _) => { }, XmlMemberKind.Element);
        Assert.Throws<NotSupportedException>(() => { _ = baseListProp.WithCollectionItem("Entry").WithUnwrappedCollection(); });
        Assert.Throws<NotSupportedException>(() => { _ = baseListProp.WithUnwrappedCollection().WithCollectionItem("Entry"); });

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
        Assert.Throws<NotSupportedException>(() => { _ = StxSerializer.Serialize(dictModel, manualOptions); });
        Assert.Throws<NotSupportedException>(() => { _ = StxSerializer.Deserialize<InvalidDictionaryUnwrappedModel>("<DictWrap><Map>1</Map></DictWrap>", manualOptions); });
        using (var ms = new MemoryStream())
            await Assert.ThrowsAsync<NotSupportedException>(() => StxSerializer.SerializeAsync(ms, dictModel, manualOptions));
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes("<DictWrap><Map>1</Map></DictWrap>")))
            await Assert.ThrowsAsync<NotSupportedException>(() => StxSerializer.DeserializeAsync<InvalidDictionaryUnwrappedModel>(ms, manualOptions).AsTask());

        // Required unwrapped collection: null on write & missing on read throw across Reflection, SourceGen Default, and SourceGen Metadata
        Assert.Throws<XmlProcessingException>(() => StxSerializer.Serialize(new RequiredUnwrappedModel { Entries = null }));
        Assert.Throws<XmlProcessingException>(() => StxSerializer.Serialize(new RequiredUnwrappedModel { Entries = null }, UnwrappedDefaultContext.Default));
        Assert.Throws<XmlProcessingException>(() => StxSerializer.Serialize(new RequiredUnwrappedModel { Entries = null }, UnwrappedMetadataContext.Default));
        Assert.Throws<XmlProcessingException>(() => StxSerializer.Deserialize<RequiredUnwrappedModel>("<RequiredUnwrapped />"));
        Assert.Throws<XmlProcessingException>(() => StxSerializer.Deserialize<RequiredUnwrappedModel>("<RequiredUnwrapped />", UnwrappedDefaultContext.Default));
        Assert.Throws<XmlProcessingException>(() => StxSerializer.Deserialize<RequiredUnwrappedModel>("<RequiredUnwrapped />", UnwrappedMetadataContext.Default));
        var okReq = StxSerializer.Deserialize<RequiredUnwrappedModel>("<RequiredUnwrapped><Entry>ok</Entry></RequiredUnwrapped>");
        Assert.Equal(["ok"], okReq!.Entries, StringComparer.Ordinal);
        var okReqSg = StxSerializer.Deserialize<RequiredUnwrappedModel>("<RequiredUnwrapped><Entry>ok</Entry></RequiredUnwrapped>", UnwrappedDefaultContext.Default);
        Assert.Equal(["ok"], okReqSg!.Entries, StringComparer.Ordinal);

        // WhenReading skips repeated unwrapped siblings without mutating initial list
        var wr = StxSerializer.Deserialize<WhenReadingUnwrappedModel>("<WhenReadingUnwrapped><Skip>a</Skip><Skip>b</Skip><Keep>yes</Keep></WhenReadingUnwrapped>");
        Assert.Equal(["initial"], wr!.Skipped, StringComparer.Ordinal);
        Assert.Equal("yes", wr.Keep);

        // Reference cycle detection (default throws; IgnoreReferenceCycles = true emits xsi:nil without throwing)
        var root = new CycleUnwrappedModel();
        root.Children.Add(root);
        Assert.Throws<XmlProcessingException>(() => StxSerializer.Serialize(root));
        var ignoreCycleOptions = new XmlSerializerOptions { IgnoreReferenceCycles = true };
        string cycleXml = StxSerializer.Serialize(root, ignoreCycleOptions);
        Assert.Contains("xsi:nil=\"true\"", cycleXml, StringComparison.Ordinal);
        using (var cycleMs = new MemoryStream())
        {
            await StxSerializer.SerializeAsync(cycleMs, root, ignoreCycleOptions);
            Assert.Equal(cycleXml, Encoding.UTF8.GetString(cycleMs.ToArray()));
        }
    }

    [Fact]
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
        Assert.True(System.Text.Xml.Internal.ReflectionFastWrite.TrySerializeToBytes(query, typeof(UnwrappedEbXmlQuery), new XmlSerializerOptions(), null, out byte[]? reflQueryBytes));
        Assert.NotNull(reflQueryBytes);
        Assert.True(System.Text.Xml.Internal.ReflectionFastRead.TryDeserializeSpan(reflQueryBytes, typeof(UnwrappedEbXmlQuery), new XmlSerializerOptions(), null, out object? reflQueryObj));
        var reflQuery = Assert.IsType<UnwrappedEbXmlQuery>(reflQueryObj);
        Assert.Equal(2, reflQuery.Slots.Count);
        Assert.Equal(query.Tags, reflQuery.Tags, StringComparer.Ordinal);
        Assert.Equal(query.Codes, reflQuery.Codes);

        // Source-gen Default fast write & fast read
        Assert.True(UnwrappedDefaultContext.Default.TrySerialize(typeof(UnwrappedEbXmlQuery), query, out byte[]? sgQueryBytes));
        Assert.NotNull(sgQueryBytes);
        Assert.True(UnwrappedDefaultContext.Default.TryDeserialize(typeof(UnwrappedEbXmlQuery), sgQueryBytes, out object? sgQueryObj));
        var sgQuery = Assert.IsType<UnwrappedEbXmlQuery>(sgQueryObj);
        Assert.Equal(2, sgQuery.Slots.Count);
        Assert.Equal(query.Slots[1].Values, sgQuery.Slots[1].Values, StringComparer.Ordinal);

        Assert.True(UnwrappedDefaultContext.Default.TrySerialize(typeof(UnwrappedNoNsModel), noNs, out byte[]? sgNoNsBytes));
        Assert.NotNull(sgNoNsBytes);
        Assert.True(UnwrappedDefaultContext.Default.TryDeserialize(typeof(UnwrappedNoNsModel), sgNoNsBytes, out object? sgNoNsObj));
        var sgNoNs = Assert.IsType<UnwrappedNoNsModel>(sgNoNsObj);
        Assert.Equal(["v1", "v2"], sgNoNs.Items!.Select(x => x.Value).ToArray(), StringComparer.Ordinal);
        Assert.Equal(["l1", "l2"], sgNoNs.Labels, StringComparer.Ordinal);
    }

    private sealed class SingleTypeResolver(XmlTypeInfo info) : IXmlTypeInfoResolver
    {
        public XmlTypeInfo? GetTypeInfo(Type type) =>
            type == info.Type ? info : null;
    }
}
