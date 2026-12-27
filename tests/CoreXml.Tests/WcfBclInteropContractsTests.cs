using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Reflection;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml;
using System.Xml.Linq;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed partial class WcfBclInteropContractsTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";

    // ---- #254: [XmlArrayItem] & UseCollectionPropertyNameAsItemName ----

    public sealed class ArrayItemModel
    {
        [XmlArrayItem("Num")]
        public List<int> Numbers { get; set; } = [];

        [XmlElement("Tags", Namespace = "urn:outer")]
        [XmlArrayItem("Tag", Namespace = "urn:inner")]
        public string?[]? Labels { get; set; }

        [XmlArrayItem(Namespace = "urn:only-ns")]
        public List<string> OnlyNs { get; set; } = [];

        public Dictionary<string, int> Map { get; set; } = new(StringComparer.Ordinal);
    }

    [Test]
    public void XmlArrayItem_customizes_non_dictionary_collection_items_under_default_options()
    {
        var model = new ArrayItemModel
        {
            Numbers = [1, 2, 3],
            Labels = ["a", null, "b"],
            OnlyNs = ["x"],
            Map = new Dictionary<string, int>(StringComparer.Ordinal) { ["k"] = 9 }
        };

        string xml = S.Serialize(model);
        var doc = XDocument.Parse(xml);
        NUnit.Framework.Assert.That(doc.Root!.Element("Numbers")!.Elements("Num").Select(e => e.Value), Is.EqualTo(new[] { "1", "2", "3" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        doc.Root.Element("Numbers")!.Elements("Item").ShouldBeEmpty();
        var tags = doc.Root.Element(XName.Get("Tags", "urn:outer"))!;
        tags.Elements(XName.Get("Tag", "urn:inner")).Count().ShouldBe(3);
        (tags.Elements(XName.Get("Tag", "urn:inner")).ElementAt(1).Attribute(XName.Get("nil", Xsi))?.Value).ShouldBe("true");
        doc.Root.Element("OnlyNs")!.Element(XName.Get("Item", "urn:only-ns"))!.Value.ShouldBe("x");
        doc.Root.Element("Map")!.Element("Entry")!.Element("Value")!.Value.ShouldBe("9");

        var copy = S.Deserialize<ArrayItemModel>(xml)!;
        copy.Numbers.ShouldBe(new[] { 1, 2, 3 });
        copy.Labels.ShouldBe(new string?[] { "a", null, "b" });
        NUnit.Framework.Assert.That(copy.OnlyNs, Is.EqualTo(new[] { "x" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        copy.Map["k"].ShouldBe(9);
    }

    public sealed class RepeatedNameCollectionModel
    {
        [XmlElement("ItemRow", Namespace = "http://tempuri.org/")]
        public List<string> ItemRow { get; set; } = [];

        [XmlElement("Custom", Namespace = "http://tempuri.org/")]
        [XmlArrayItem("CustomItem")]
        public int[]? Values { get; set; }

        public Dictionary<string, int> Counts { get; set; } = new(StringComparer.Ordinal);
    }

    [Test]
    public void UseCollectionPropertyNameAsItemName_repeats_property_name_and_namespace_without_breaking_dictionaries()
    {
        var options = new XmlSerializerOptions { UseCollectionPropertyNameAsItemName = true };
        var model = new RepeatedNameCollectionModel
        {
            ItemRow = ["one", "two"],
            Values = [10, 20],
            Counts = new Dictionary<string, int>(StringComparer.Ordinal) { ["a"] = 1 }
        };

        string xml = S.Serialize(model, options);
        XNamespace ns = "http://tempuri.org/";
        var doc = XDocument.Parse(xml);
        var outerRow = doc.Root!.Element(ns + "ItemRow")!;
        NUnit.Framework.Assert.That(outerRow.Elements(ns + "ItemRow").Select(e => e.Value), Is.EqualTo(new[] { "one", "two" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        xml.ShouldContain("<ItemRow xmlns=\"http://tempuri.org/\"><ItemRow>one</ItemRow><ItemRow>two</ItemRow></ItemRow>",Shouldly.Case.Sensitive);

        var outerValues = doc.Root.Element(ns + "Custom")!;
        NUnit.Framework.Assert.That(outerValues.Elements(ns + "CustomItem").Select(e => e.Value), Is.EqualTo(new[] { "10", "20" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        doc.Root.Element("Counts")!.Element("Entry")!.Element("Value")!.Value.ShouldBe("1");

        var copy = S.Deserialize<RepeatedNameCollectionModel>(xml, options)!;
        NUnit.Framework.Assert.That(copy.ItemRow, Is.EqualTo(new[] { "one", "two" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        copy.Values.ShouldBe(new[] { 10, 20 });
        copy.Counts["a"].ShouldBe(1);
    }

    public sealed class PopulateArrayItemModel
    {
        [XmlArrayItem("Row")]
        [XmlObjectCreationHandling(XmlObjectCreationHandling.Populate)]
        public List<int> Items { get; } = [100];
    }

    [Test]
    public void XmlArrayItem_works_with_populate_collection_handling()
    {
        var copy = S.Deserialize<PopulateArrayItemModel>("<PopulateArrayItemModel><Items><Row>200</Row><Row>300</Row></Items></PopulateArrayItemModel>")!;
        copy.Items.ShouldBe(new[] { 100, 200, 300 });
    }

    public sealed class ConflictingArrayItemAttrModel
    {
        [XmlAttribute("a")]
        [XmlArrayItem("x")]
        public int Bad { get; set; }
    }

    public sealed class EmptyArrayItemNameModel
    {
        [XmlArrayItem("")]
        public List<int> Items { get; set; } = [];
    }

    [Test]
    public void XmlPropertyInfo_WithCollectionItem_preserves_immutability_and_validates_inputs()
    {
        typeof(XmlPropertyInfo).GetProperties().ShouldAllMatch(p => p.CanWrite.ShouldBeFalse());
        typeof(XmlPropertyInfo).GetConstructors().Select(c => c.GetParameters().Length).Order().ShouldBe(new[] { 7, 8, 9, 11, 12, 13 });

        var baseProp = new XmlPropertyInfo("Items", typeof(List<int>), o => ((ArrayItemModel)o).Numbers, null);
        baseProp.CollectionItemName.ShouldBeNull();
        baseProp.CollectionItemNamespace.ShouldBeNull();

        var withItem = baseProp.WithCollectionItem("Entry", "urn:ns");
        baseProp.CollectionItemName.ShouldBeNull();
        withItem.CollectionItemName.ShouldBe("Entry");
        withItem.CollectionItemNamespace.ShouldBe("urn:ns");

        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => baseProp.WithCollectionItem(""));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => baseProp.WithCollectionItem("bad:name"));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => baseProp.WithCollectionItem("ok", "http://www.w3.org/2000/xmlns/"));

        var attrProp = new XmlPropertyInfo("Id", typeof(int), _ => 0, null, XmlMemberKind.Attribute);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => attrProp.WithCollectionItem("x"));

        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(ConflictingArrayItemAttrModel)));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(EmptyArrayItemNameModel)));
    }

    // ---- #255: [XmlInclude] & UseXsiTypeDiscriminator ----

    [XmlInclude(typeof(InterpDog))]
    [XmlInclude(typeof(InterpCat))]
    public abstract class InterpAnimal
    {
        public string Name { get; set; } = "";
    }

    public sealed class InterpDog : InterpAnimal
    {
        public string Breed { get; set; } = "";
    }

    public sealed class InterpCat : InterpAnimal
    {
        public int Lives { get; set; }
    }

    public sealed class UnregisteredBunny : InterpAnimal;

    [XmlInclude(typeof(InterpCar))]
    public class InterpVehicle
    {
        public int Wheels { get; set; }
    }

    public sealed class InterpCar : InterpVehicle
    {
        public bool Electric { get; set; }
    }

    public sealed class ZooContainer
    {
        public InterpAnimal? Featured { get; set; }
        public InterpVehicle? Transport { get; set; }

        [XmlArrayItem("Critter")]
        public List<InterpAnimal?> Critters { get; set; } = [];

        public InterpAnimal[]? ArrayPets { get; set; }
    }

    [Test]
    public void XmlInclude_and_UseXsiTypeDiscriminator_round_trip_roots_members_and_collections()
    {
        var options = new XmlSerializerOptions { UseXsiTypeDiscriminator = true };

        // Polymorphic abstract root
        InterpAnimal rootDog = new InterpDog { Name = "Rex", Breed = "Lab" };
        string rootXml = S.Serialize(rootDog, options);
        var rootElem = XElement.Parse(rootXml);
        (rootElem.Attribute(XName.Get("type", Xsi))?.Value).ShouldBe("InterpDog");
        var roundRoot = S.Deserialize<InterpAnimal>(rootXml, options).ShouldBeOfType<InterpDog>();
        roundRoot.Name.ShouldBe("Rex");
        roundRoot.Breed.ShouldBe("Lab");

        // Prefixed xsi:type="tns:InterpDog" is also accepted
        const string prefixedXml = "<InterpAnimal xmlns:tns=\"urn:app\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:type=\"tns:InterpDog\"><Name>Rex</Name><Breed>Pug</Breed></InterpAnimal>";
        var prefixedDog = S.Deserialize<InterpAnimal>(prefixedXml, options).ShouldBeOfType<InterpDog>();
        prefixedDog.Breed.ShouldBe("Pug");

        // Concrete base instance omits xsi:type on write and reads both omitted and explicit base xsi:type
        InterpVehicle baseVehicle = new InterpVehicle { Wheels = 2 };
        string baseXml = S.Serialize(baseVehicle, options);
        XElement.Parse(baseXml).Attribute(XName.Get("type", Xsi)).ShouldBeNull();
        S.Deserialize<InterpVehicle>(baseXml, options)!.Wheels.ShouldBe(2);
        S.Deserialize<InterpVehicle>("<InterpVehicle xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:type=\"InterpVehicle\"><Wheels>2</Wheels></InterpVehicle>", options)!.Wheels.ShouldBe(2);

        // Polymorphic member + collections + null items
        var zoo = new ZooContainer
        {
            Featured = new InterpCat { Name = "Whiskers", Lives = 9 },
            Transport = new InterpCar { Wheels = 4, Electric = true },
            Critters = [new InterpDog { Name = "Spot", Breed = "Dalmatian" }, null, new InterpCat { Name = "Mittens", Lives = 7 }],
            ArrayPets = [new InterpCat { Name = "Tom", Lives = 5 }]
        };
        string zooXml = S.Serialize(zoo, options);
        var zooDoc = XDocument.Parse(zooXml);
        (zooDoc.Root!.Element("Featured")!.Attribute(XName.Get("type", Xsi))?.Value).ShouldBe("InterpCat");
        (zooDoc.Root.Element("Transport")!.Attribute(XName.Get("type", Xsi))?.Value).ShouldBe("InterpCar");
        var critters = zooDoc.Root.Element("Critters")!.Elements("Critter").ToArray();
        critters.Length.ShouldBe(3);
        (critters[0].Attribute(XName.Get("type", Xsi))?.Value).ShouldBe("InterpDog");
        (critters[1].Attribute(XName.Get("nil", Xsi))?.Value).ShouldBe("true");
        (critters[2].Attribute(XName.Get("type", Xsi))?.Value).ShouldBe("InterpCat");

        var zooCopy = S.Deserialize<ZooContainer>(zooXml, options)!;
        var featured = zooCopy.Featured.ShouldBeOfType<InterpCat>();
        featured.Name.ShouldBe("Whiskers");
        featured.Lives.ShouldBe(9);
        var transport = zooCopy.Transport.ShouldBeOfType<InterpCar>();
        transport.Electric.ShouldBeTrue();
        zooCopy.Critters.Count.ShouldBe(3);
        zooCopy.Critters[0].ShouldBeOfType<InterpDog>();
        zooCopy.Critters[1].ShouldBeNull();
        zooCopy.Critters[2].ShouldBeOfType<InterpCat>();
        (zooCopy.ArrayPets!).ShouldHaveSingleItem().ShouldBeOfType<InterpCat>();
    }

    [Test]
    public void XmlInclude_preserves_existing_defaults_and_rejects_invalid_discriminators()
    {
        // Under default options (UseXsiTypeDiscriminator = false), root uses STX polymorphism namespace and nested rejects
        InterpAnimal rootDog = new InterpDog { Name = "Rex", Breed = "Lab" };
        string stxXml = S.Serialize(rootDog);
        stxXml.ShouldContain("urn:system-text-xml:polymorphism:v1",Shouldly.Case.Sensitive);
        S.Deserialize<InterpAnimal>(stxXml).ShouldBeOfType<InterpDog>();
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize(new ZooContainer { Featured = rootDog }));

        var xsiOptions = new XmlSerializerOptions { UseXsiTypeDiscriminator = true };
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize<InterpAnimal>(new UnregisteredBunny(), xsiOptions));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize(new ZooContainer { Featured = new UnregisteredBunny() }, xsiOptions));

        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<InterpAnimal>("<InterpAnimal xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:type=\"Unknown\" />", xsiOptions));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<InterpAnimal>("<InterpAnimal xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:type=\"\" />", xsiOptions));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<InterpAnimal>("<InterpAnimal />", xsiOptions));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<InterpAnimal>("<InterpAnimal xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:type=\"InterpDog\" xsi:nil=\"true\" />", xsiOptions));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<ZooContainer>("<ZooContainer><Featured xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:type=\"Unknown\" /></ZooContainer>", xsiOptions));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<ZooContainer>("<ZooContainer><Featured /></ZooContainer>", xsiOptions));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<ZooContainer>("<ZooContainer><Featured xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:type=\"missing:InterpDog\" /></ZooContainer>", xsiOptions));
    }

    // ---- #256: Null/nil handling alignment ----

    public sealed class OptionalNullableModel
    {
        public string? Name { get; set; }
        public int? Count { get; set; }
        public InterpCar? Car { get; set; }
        public List<int>? Items { get; set; }
    }

    [Test]
    public void IgnoreNullValues_and_WhenWritingNull_omit_null_elements_and_round_trip_to_null()
    {
        var model = new OptionalNullableModel { Name = null, Count = null, Car = null, Items = null };

        // Default preserves xsi:nil
        string defaultXml = S.Serialize(model);
        defaultXml.ShouldContain("xsi:nil=\"true\"",Shouldly.Case.Sensitive);

        foreach (var options in new[]
        {
            new XmlSerializerOptions { IgnoreNullValues = true },
            new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull }
        })
        {
            string omittedXml = S.Serialize(model, options);
            omittedXml.ShouldNotContain("nil",Shouldly.Case.Sensitive);
            omittedXml.ShouldNotContain("<Name",Shouldly.Case.Sensitive);
            omittedXml.ShouldNotContain("<Count",Shouldly.Case.Sensitive);

            var copy = S.Deserialize<OptionalNullableModel>(omittedXml, options)!;
            copy.Name.ShouldBeNull();
            copy.Count.ShouldBeNull();
            copy.Car.ShouldBeNull();
            copy.Items.ShouldBeNull();

            // Explicit xsi:nil still reads as null
            var fromNil = S.Deserialize<OptionalNullableModel>(defaultXml, options)!;
            fromNil.Name.ShouldBeNull();
            fromNil.Count.ShouldBeNull();
            fromNil.Car.ShouldBeNull();
            fromNil.Items.ShouldBeNull();
        }
    }

    // ---- #257: Suppress redundant xmlns when matching enclosing namespace ----

    [XmlRoot("GetIntResponse", Namespace = "http://tempuri.org/")]
    public sealed class GetIntResponseModel
    {
        [XmlElement("GetIntResult", Namespace = "http://tempuri.org/")]
        public int GetIntResult { get; set; }

        [XmlElement("Child", Namespace = "http://tempuri.org/")]
        public SameNsChild? Child { get; set; }
    }

    [XmlRoot("GetIntResult", Namespace = "http://tempuri.org/")]
    public sealed class SameNsChild
    {
        [XmlElement("Leaf", Namespace = "http://tempuri.org/")]
        public string Leaf { get; set; } = "";
    }

    [Test]
    public void CoreXmlWriter_and_serializer_suppress_redundant_xmlns_for_matching_enclosing_namespace()
    {
        var options = new XmlSerializerOptions();
        using var sw = new StringWriter();
        using (var writer = options.CreateCandidateWriter(sw))
        {
            writer.WriteStartElement("GetIntResponse", "http://tempuri.org/");
            S.Serialize(writer, new SameNsChild { Leaf = "ok" }, options);
            writer.WriteEndElement();
        }
        sw.ToString().ShouldBe("<GetIntResponse xmlns=\"http://tempuri.org/\"><GetIntResult><Leaf>ok</Leaf></GetIntResult></GetIntResponse>");

        string full = S.Serialize(new GetIntResponseModel { GetIntResult = 5, Child = new SameNsChild { Leaf = "v" } }, options);
        full.ShouldBe("<GetIntResponse xmlns=\"http://tempuri.org/\"><GetIntResult>5</GetIntResult><Child><Leaf>v</Leaf></Child></GetIntResponse>");
        var round = S.Deserialize<GetIntResponseModel>(full, options)!;
        round.GetIntResult.ShouldBe(5);
        round.Child!.Leaf.ShouldBe("v");
    }

    // ---- #258: CoreXmlWriter & CoreXmlReader overloads ----



    [Test]
    public void All_twelve_CoreXmlWriter_and_CoreXmlReader_overloads_round_trip_without_disposing_caller_streams()
    {
        var context = new InteropWireContext();
        var options = new XmlSerializerOptions();
        var info = context.GetTypeInfo(typeof(InteropWireModel))!;
        var typedInfo = (XmlTypeInfo<InteropWireModel>)info;
        var value = new InteropWireModel { Id = 42, Label = "hello" };

        for (int route = 0; route < 6; route++)
        {
            using var sw = new StringWriter();
            var writer = new TrackingCoreXmlWriter(options.CreateCandidateWriter(sw));
            switch (route)
            {
                case 0: S.Serialize(writer, value, options); break;
                case 1: S.Serialize(writer, value, typeof(InteropWireModel), options); break;
                case 2: S.Serialize(writer, value, context); break;
                case 3: S.Serialize(writer, value, typeof(InteropWireModel), context); break;
                case 4: S.Serialize(writer, value, options, typedInfo); break;
                case 5: S.Serialize(writer, value, options, info); break;
            }
            writer.Disposed.ShouldBeFalse();
            writer.Closed.ShouldBeFalse();
            writer.Dispose();

            string xml = sw.ToString();
            using var sr = new StringReader(xml);
            using var innerReader = options.CreateReader(sr);
            var reader = new TrackingCoreXmlReader(innerReader);

            InteropWireModel? result = route switch
            {
                0 => S.Deserialize<InteropWireModel>(reader, options),
                1 => (InteropWireModel?)S.Deserialize(reader, typeof(InteropWireModel), options),
                2 => S.Deserialize<InteropWireModel>(reader, context),
                3 => (InteropWireModel?)S.Deserialize(reader, typeof(InteropWireModel), context),
                4 => S.Deserialize<InteropWireModel>(reader, options, typedInfo),
                _ => (InteropWireModel?)S.Deserialize(reader, options, info),
            };
            reader.Disposed.ShouldBeFalse();
            reader.Closed.ShouldBeFalse();
            result.ShouldNotBeNull();
            result!.Id.ShouldBe(42);
            result.Label.ShouldBe("hello");
        }
    }

    [Test]
    public void CoreXmlWriter_and_CoreXmlReader_support_nested_element_streaming_and_depth_trailing_rules()
    {
        var options = new XmlSerializerOptions();
        using var sw = new StringWriter();
        using (var writer = options.CreateCandidateWriter(sw))
        {
            writer.WriteStartElement("Envelope", "urn:env");
            S.Serialize(writer, new InteropWireModel { Id = 1, Label = "first" }, options);
            S.Serialize(writer, new InteropCtorRecord(2, "second"), options);
            writer.WriteEndElement();
        }

        string xml = sw.ToString();
        using var sr = new StringReader(xml);
        using var reader = options.CreateReader(sr);
        reader.MoveToContent().ShouldBe(CoreXmlNodeType.Element);
        reader.LocalName.ShouldBe("Envelope");
        reader.ReadStartElement("Envelope", "urn:env");
        reader.Depth.ShouldBe(1);

        var first = S.Deserialize<InteropWireModel>(reader, options)!;
        first.Id.ShouldBe(1);
        first.Label.ShouldBe("first");

        var second = S.Deserialize<InteropCtorRecord>(reader, options)!;
        second.Id.ShouldBe(2);
        second.Label.ShouldBe("second");

        reader.MoveToContent().ShouldBe(CoreXmlNodeType.EndElement);
        reader.ReadEndElement();
        reader.MoveToContent().ShouldBe(CoreXmlNodeType.None);

        // Depth == 0 still rejects trailing content after root
        using var trailingSr = new StringReader("<InteropWireModel><Id>1</Id></InteropWireModel><Extra/>");
        using var trailingReader = options.CreateReader(trailingSr);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<InteropWireModel>(trailingReader, options));

        // Arbitrary CoreXmlReader subclass in Error / Closed states fails cleanly
        using var errorReader = new TrackingCoreXmlReader(options.CreateReader(new StringReader("<InteropWireModel/>")), forceError: true);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<InteropWireModel>(errorReader, options));

        var closedReader = options.CreateReader(new StringReader("<InteropWireModel/>"));
        closedReader.Close();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Deserialize<InteropWireModel>(new TrackingCoreXmlReader(closedReader), options));
    }

    [Test]
    public void CoreXmlWriter_and_CoreXmlReader_accept_XmlByteReader_and_validate_null_arguments()
    {
        var options = new XmlSerializerOptions();
        byte[] utf8 = "<InteropWireModel><Id>7</Id><Label>bytes</Label></InteropWireModel>"u8.ToArray();
        using var byteReader = new CoreXml.Internal.Reader.XmlByteReader(utf8, options, normalizeParserFailures: true);
        var model = S.Deserialize<InteropWireModel>(byteReader, options)!;
        model.Id.ShouldBe(7);
        model.Label.ShouldBe("bytes");

        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => S.Serialize<InteropWireModel>((CoreXmlWriter)null!, new InteropWireModel())).ParamName.ShouldBe("writer");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => S.Deserialize<InteropWireModel>((CoreXmlReader)null!)).ParamName.ShouldBe("reader");
    }

    public sealed class BinaryElementAndTextModel
    {
        public byte[]? ElemBytes { get; set; }
        public Memory<byte> ElemMem { get; set; }
        public ReadOnlyMemory<byte> ElemRom { get; set; }
        public BinaryTextDoc? TextDoc { get; set; }
        public BinaryTextDoc? EmptyTextDoc { get; set; }
        public byte[]? EmptyElemBytes { get; set; }
    }

    public sealed class BinaryTextDoc
    {
        [XmlAttribute("id")]
        public string Id { get; set; } = string.Empty;

        [XmlText]
        public byte[] Data { get; set; } = [];
    }

    [Test]
    public void CoreXmlWriter_and_CoreXmlReader_stream_Base64_directly_for_elements_and_XmlText_and_flat_scopes_handle_deep_and_wide_namespaces()
    {
        var options = new XmlSerializerOptions();
        options.MakeReadOnly();

        // 1. WriteBase64 is invoked directly for byte[], Memory<byte>, ReadOnlyMemory<byte>, and [XmlText] byte[]
        //    without materializing a huge WriteString; empty element stays self-closed while empty [XmlText] commits "".
        byte[] payload = new byte[20_000];
        for (int i = 0; i < payload.Length; i++) payload[i] = (byte)(i * 31 + 7);
        var model = new BinaryElementAndTextModel
        {
            ElemBytes = payload,
            ElemMem = new Memory<byte>(payload, 10, 5_000),
            ElemRom = new ReadOnlyMemory<byte>(payload, 100, 4_096),
            TextDoc = new BinaryTextDoc { Id = "doc-1", Data = payload },
            EmptyTextDoc = new BinaryTextDoc { Id = "empty", Data = [] },
            EmptyElemBytes = [],
        };

        var buf = new System.Buffers.ArrayBufferWriter<byte>();
        using var innerWriter = CoreXml.Internal.Writer.CoreUtf8XmlWriter.Create(buf, options);
        using var trackingWriter = new TrackingCoreXmlWriter(innerWriter);
        S.Serialize(trackingWriter, model, options);
        trackingWriter.Flush();

        trackingWriter.WriteBase64Calls.ShouldBe(4);
        trackingWriter.StringsWritten.Any(s => s.Length > 64).ShouldBeFalse();

        string xml = Encoding.UTF8.GetString(buf.WrittenSpan);
        xml.ShouldContain("<EmptyElemBytes />",Shouldly.Case.Sensitive);
        xml.ShouldContain("<EmptyTextDoc id=\"empty\"></EmptyTextDoc>",Shouldly.Case.Sensitive);

        // 2. CanReadBinaryContent=true CoreXmlReader dispatches directly to ReadElementContentAsBase64 & ReadContentAsBase64
        using var xmlReader = System.Xml.XmlDictionaryReader.CreateTextReader(buf.WrittenSpan.ToArray(), System.Xml.XmlDictionaryReaderQuotas.Max);
        using var binaryCoreReader = new BinaryCapableXmlReaderAdapter(xmlReader);
        var decoded = S.Deserialize<BinaryElementAndTextModel>(binaryCoreReader, options)!;

        binaryCoreReader.ReadElementBase64Calls.ShouldBe(4);
        (binaryCoreReader.ReadContentBase64Calls >= 1).ShouldBeTrue();
        decoded.ElemBytes.ShouldBe(payload);
        decoded.ElemMem.ToArray().ShouldBe(payload.AsSpan(10, 5_000).ToArray());
        decoded.ElemRom.ToArray().ShouldBe(payload.AsSpan(100, 4_096).ToArray());
        decoded.TextDoc!.Id.ShouldBe("doc-1");
        decoded.TextDoc.Data.ShouldBe(payload);
        decoded.EmptyTextDoc!.Id.ShouldBe("empty");
        decoded.EmptyTextDoc.Data.ShouldBeEmpty();
        (decoded.EmptyElemBytes!).ShouldBeEmpty();

        // 3. CoreUtf8XmlWriter flat scope stack handles deep nested namespaces (>10 levels) and wide tags (>10 xmlns bindings)
        var nsBuf = new System.Buffers.ArrayBufferWriter<byte>();
        using (var w = CoreXml.Internal.Writer.CoreUtf8XmlWriter.Create(nsBuf, options))
        {
            w.WriteStartElement("Root", "urn:ns:0");
            for (int p = 0; p < 12; p++)
            {
                w.WriteAttributeString("xmlns", $"p{p}", "http://www.w3.org/2000/xmlns/", $"urn:wide:{p}");
            }
            w.LookupPrefix("urn:wide:9").ShouldBe("p9");
            for (int d = 1; d <= 12; d++)
            {
                w.WriteStartElement($"L{d}", $"urn:ns:{d % 3}");
            }
            w.LookupPrefix("urn:wide:11").ShouldBe("p11");
            for (int d = 1; d <= 12; d++)
            {
                w.WriteEndElement();
            }
            w.WriteEndElement();
            w.Flush();
        }
        string nsXml = Encoding.UTF8.GetString(nsBuf.WrittenSpan);
        nsXml.ShouldContain("xmlns:p11=\"urn:wide:11\"",Shouldly.Case.Sensitive);
        nsXml.ShouldContain("<L12 xmlns=\"urn:ns:0\" />",Shouldly.Case.Sensitive);

        // 4. Source-generated XmlSerializerContext TrySerialize(CoreXmlWriter) & TryDeserialize(CoreXmlReader) direct hooks
        var wireModel = new InteropWireModel { Id = 42, Label = "direct-sg-core" };
        var sgBuf = new System.Buffers.ArrayBufferWriter<byte>();
        using (var sgWriter = CoreXml.Internal.Writer.CoreUtf8XmlWriter.Create(sgBuf, InteropWireContext.Default.Options))
        {
            (InteropWireContext.Default.TrySerialize(typeof(InteropWireModel), wireModel, sgWriter)).ShouldBeTrue();
            sgWriter.Flush();
        }
        using (var sgReader = new CoreXml.Internal.Reader.XmlByteReader(sgBuf.WrittenSpan.ToArray(), InteropWireContext.Default.Options, normalizeParserFailures: true))
        {
            sgReader.MoveToContent().ShouldBe(CoreXmlNodeType.Element);
            (InteropWireContext.Default.TryDeserialize(typeof(InteropWireModel), sgReader, out object? sgObj)).ShouldBeTrue();
            var sgDecoded = sgObj.ShouldBeOfType<InteropWireModel>();
            sgDecoded.Id.ShouldBe(42);
            sgDecoded.Label.ShouldBe("direct-sg-core");
        }
        // Public XmlSerializer.Serialize/Deserialize(CoreXmlWriter/CoreXmlReader, XmlSerializerContext) round-trip + trailing content rejection
        var sgBuf2 = new System.Buffers.ArrayBufferWriter<byte>();
        using (var sgWriter2 = CoreXml.Internal.Writer.CoreUtf8XmlWriter.Create(sgBuf2, InteropWireContext.Default.Options))
        {
            S.Serialize(sgWriter2, wireModel, InteropWireContext.Default);
            sgWriter2.Flush();
        }
        using (var sgReader2 = new CoreXml.Internal.Reader.XmlByteReader(sgBuf2.WrittenSpan.ToArray(), InteropWireContext.Default.Options, normalizeParserFailures: true))
        {
            var decoded2 = S.Deserialize<InteropWireModel>(sgReader2, InteropWireContext.Default)!;
            decoded2.Id.ShouldBe(42);
            decoded2.Label.ShouldBe("direct-sg-core");
        }
        using (var trailingSgReader = InteropWireContext.Default.Options.CreateReader(new StringReader("<InteropWireModel><Id>1</Id></InteropWireModel><Extra/>")))
        {
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<InteropWireModel>(trailingSgReader, InteropWireContext.Default));
        }

        // 5. CoreXmlReader & CoreXmlWriter contract parity regressions:
        //    (a) Unmapped attributes (xml:lang, custom) on scalar, nil, and wrapped collection elements are skipped under Skip
        const string unmappedAttrXml = "<InteropCollectionModel><Numbers count=\"2\"><Item xml:lang=\"en\">10</Item><UnknownChild>x</UnknownChild><Item>20</Item></Numbers></InteropCollectionModel>";
        foreach (bool useSg in new[] { false, true })
        {
            using var r = options.CreateReader(new StringReader(unmappedAttrXml));
            var col = useSg
                ? S.Deserialize<InteropCollectionModel>(r, InteropWireContext.Default)!
                : S.Deserialize<InteropCollectionModel>(r, options)!;
            col.Numbers.ShouldBe([10, 20]);
        }

        const string unmappedScalarAttrXml = "<InteropWireModel><Id xml:lang=\"en\" custom=\"1\">9</Id><Label xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:nil=\"true\" custom=\"2\" /></InteropWireModel>";
        foreach (bool useSg in new[] { false, true })
        {
            using var r = options.CreateReader(new StringReader(unmappedScalarAttrXml));
            var m = useSg
                ? S.Deserialize<InteropWireModel>(r, InteropWireContext.Default)!
                : S.Deserialize<InteropWireModel>(r, options)!;
            m.Id.ShouldBe(9);
            m.Label.ShouldBeNull();
        }

        //    (b) Custom XmlSerializerOptions with TypeInfoResolver = ctx must NOT be shadowed by ctx.Options
        var customIndented = new XmlSerializerOptions { TypeInfoResolver = InteropWireContext.Default, WriteIndented = true };
        customIndented.MakeReadOnly();
        var indentedBuf = new System.Buffers.ArrayBufferWriter<byte>();
        using (var w = CoreXml.Internal.Writer.CoreUtf8XmlWriter.Create(indentedBuf, customIndented))
        {
            S.Serialize(w, wireModel, customIndented);
            w.Flush();
        }
        Encoding.UTF8.GetString(indentedBuf.WrittenSpan).ShouldContain("\n  <Id>",Shouldly.Case.Sensitive);

        var customDisallow = new XmlSerializerOptions { TypeInfoResolver = InteropWireContext.Default, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        using (var rDisallow = customDisallow.CreateReader(new StringReader("<InteropWireModel><Id>1</Id><Extra>bad</Extra></InteropWireModel>")))
        {
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<InteropWireModel>(rDisallow, customDisallow));
        }

        //    (c) xsi:nil="true" on non-nullable value type throws XmlProcessingException (not InvalidOperationException)
        const string nilIntXml = "<InteropWireModel><Id xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:nil=\"true\" /></InteropWireModel>";
        foreach (bool useSg in new[] { false, true })
        {
            using var r = options.CreateReader(new StringReader(nilIntXml));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => _ = useSg
                ? S.Deserialize<InteropWireModel>(r, InteropWireContext.Default)
                : S.Deserialize<InteropWireModel>(r, options));
        }

        //    (d) SourceGen CoreXmlWriter & CoreXmlReader honor [XmlPropertyOrder], [XmlRequired], and [XmlIgnore(Condition = Never)]
        var defaultIgnoreCtx = new InteropOrderedRequiredContext(new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault });
        var orderedObj = new InteropOrderedRequiredModel { Second = 2, First = 0, AttrB = "b", AttrA = "a", OptZero = 0 };
        var ordBuf = new System.Buffers.ArrayBufferWriter<byte>();
        using (var w = CoreXml.Internal.Writer.CoreUtf8XmlWriter.Create(ordBuf, defaultIgnoreCtx.Options))
        {
            defaultIgnoreCtx.TrySerialize(typeof(InteropOrderedRequiredModel), orderedObj, w).ShouldBeTrue();
            w.Flush();
        }
        string ordXml = Encoding.UTF8.GetString(ordBuf.WrittenSpan);
        (ordXml.IndexOf("attrA=\"a\"", StringComparison.Ordinal) < ordXml.IndexOf("attrB=\"b\"", StringComparison.Ordinal)).ShouldBeTrue();
        (ordXml.IndexOf("<First>0</First>", StringComparison.Ordinal) < ordXml.IndexOf("<Second>2</Second>", StringComparison.Ordinal)).ShouldBeTrue();
        ordXml.ShouldNotContain("<OptZero>",Shouldly.Case.Sensitive);

        // Required attribute null throws XmlProcessingException on CoreXmlWriter
        var nullReqAttrBuf = new System.Buffers.ArrayBufferWriter<byte>();
        using (var w = CoreXml.Internal.Writer.CoreUtf8XmlWriter.Create(nullReqAttrBuf, defaultIgnoreCtx.Options))
        {
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
                defaultIgnoreCtx.TrySerialize(typeof(InteropOrderedRequiredModel), new InteropOrderedRequiredModel { AttrA = null! }, w));
        }

        // Missing required member throws XmlProcessingException on CoreXmlReader
        using (var rMissing = defaultIgnoreCtx.Options.CreateReader(new StringReader("<InteropOrderedRequiredModel attrB=\"b\"><Second>2</Second></InteropOrderedRequiredModel>")))
        {
            rMissing.MoveToContent().ShouldBe(CoreXmlNodeType.Element);
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => defaultIgnoreCtx.TryDeserialize(typeof(InteropOrderedRequiredModel), rMissing, out _));
        }
        using (var rEmpty = defaultIgnoreCtx.Options.CreateReader(new StringReader("<InteropOrderedRequiredModel />")))
        {
            rEmpty.MoveToContent().ShouldBe(CoreXmlNodeType.Element);
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => defaultIgnoreCtx.TryDeserialize(typeof(InteropOrderedRequiredModel), rEmpty, out _));
        }
    }

    private sealed class TrackingCoreXmlWriter(CoreXmlWriter inner) : CoreXmlWriter
    {
        public bool Closed { get; private set; }
        public bool Disposed { get; private set; }
        public int WriteBase64Calls { get; private set; }
        public List<string> StringsWritten { get; } = [];

        public override CoreXmlWriterSettings? Settings => inner.Settings;
        public override CoreXmlWriteState WriteState => inner.WriteState;
        public override CoreXmlSpace XmlSpace => inner.XmlSpace;
        public override string? XmlLang => inner.XmlLang;
        public override void WriteStartDocument() => inner.WriteStartDocument();
        public override void WriteStartDocument(bool standalone) => inner.WriteStartDocument(standalone);
        public override void WriteEndDocument() => inner.WriteEndDocument();
        public override void WriteDocType(string name, string? pubid, string? sysid, string? subset) => inner.WriteDocType(name, pubid, sysid, subset);
        public override void WriteStartElement(string? prefix, string localName, string? ns) => inner.WriteStartElement(prefix, localName, ns);
        public override void WriteEndElement() => inner.WriteEndElement();
        public override void WriteFullEndElement() => inner.WriteFullEndElement();
        public override void WriteStartAttribute(string? prefix, string localName, string? ns) => inner.WriteStartAttribute(prefix, localName, ns);
        public override void WriteEndAttribute() => inner.WriteEndAttribute();
        public override void WriteCData(string? text) => inner.WriteCData(text);
        public override void WriteComment(string? text) => inner.WriteComment(text);
        public override void WriteProcessingInstruction(string name, string? text) => inner.WriteProcessingInstruction(name, text);
        public override void WriteEntityRef(string name) => inner.WriteEntityRef(name);
        public override void WriteCharEntity(char ch) => inner.WriteCharEntity(ch);
        public override void WriteWhitespace(string? ws) => inner.WriteWhitespace(ws);
        public override void WriteString(string? text) { if (text is not null) StringsWritten.Add(text); inner.WriteString(text); }
        public override void WriteSurrogateCharEntity(char lowChar, char highChar) => inner.WriteSurrogateCharEntity(lowChar, highChar);
        public override void WriteChars(char[] buffer, int index, int count) => inner.WriteChars(buffer, index, count);
        public override void WriteRaw(char[] buffer, int index, int count) => inner.WriteRaw(buffer, index, count);
        public override void WriteRaw(string data) => inner.WriteRaw(data);
        public override void WriteBase64(byte[] buffer, int index, int count) { WriteBase64Calls++; inner.WriteBase64(buffer, index, count); }
        public override void WriteBinHex(byte[] buffer, int index, int count) => inner.WriteBinHex(buffer, index, count);
        public override void WriteNmToken(string name) => inner.WriteNmToken(name);
        public override void WriteName(string name) => inner.WriteName(name);
        public override void WriteQualifiedName(string localName, string? ns) => inner.WriteQualifiedName(localName, ns);
        public override void Flush() => inner.Flush();
        public override string? LookupPrefix(string ns) => inner.LookupPrefix(ns);
        public override void Close() { Closed = true; inner.Close(); }
        protected override void Dispose(bool disposing) { Disposed = true; base.Dispose(disposing); }
    }

    private sealed class TrackingCoreXmlReader(CoreXmlReader inner, bool forceError = false) : CoreXmlReader
    {
        public bool Closed { get; private set; }
        public bool Disposed { get; private set; }

        public override CoreXmlNodeType NodeType => inner.NodeType;
        public override string Name => inner.Name;
        public override string LocalName => inner.LocalName;
        public override string Prefix => inner.Prefix;
        public override string NamespaceURI => inner.NamespaceURI;
        public override string Value => inner.Value;
        public override string BaseURI => inner.BaseURI;
        public override int Depth => inner.Depth;
        public override int AttributeCount => inner.AttributeCount;
        public override bool HasValue => inner.HasValue;
        public override bool IsEmptyElement => inner.IsEmptyElement;
        public override bool IsDefault => inner.IsDefault;
        public override char QuoteChar => inner.QuoteChar;
        public override string XmlLang => inner.XmlLang;
        public override CoreXmlSpace XmlSpace => inner.XmlSpace;
        public override bool EOF => inner.EOF;
        public override CoreXmlReadState ReadState => forceError ? CoreXmlReadState.Error : inner.ReadState;
        public override CoreXmlNameTable NameTable => inner.NameTable;
        public override string? GetAttribute(string name) => inner.GetAttribute(name);
        public override string? GetAttribute(string name, string? namespaceURI) => inner.GetAttribute(name, namespaceURI);
        public override string GetAttribute(int i) => inner.GetAttribute(i);
        public override bool MoveToAttribute(string name) => inner.MoveToAttribute(name);
        public override bool MoveToAttribute(string name, string? ns) => inner.MoveToAttribute(name, ns);
        public override void MoveToAttribute(int i) => inner.MoveToAttribute(i);
        public override bool MoveToFirstAttribute() => inner.MoveToFirstAttribute();
        public override bool MoveToNextAttribute() => inner.MoveToNextAttribute();
        public override bool MoveToElement() => inner.MoveToElement();
        public override bool ReadAttributeValue() => inner.ReadAttributeValue();
        public override bool Read() => inner.Read();
        public override Task<bool> ReadAsync() => inner.ReadAsync();
        public override void Close() { Closed = true; inner.Close(); }
        public override string? LookupNamespace(string prefix) => inner.LookupNamespace(prefix);
        public override string? LookupPrefix(string namespaceName) => inner.LookupPrefix(namespaceName);
        public override IDictionary<string, string> GetNamespacesInScope(CoreXmlNamespaceScope scope) => inner.GetNamespacesInScope(scope);
        protected override void Dispose(bool disposing) { Disposed = true; base.Dispose(disposing); }
    }

    private class BinaryCapableXmlReaderAdapter(System.Xml.XmlReader inner) : CoreXmlReader
    {
        private readonly CoreXmlNameTable _nameTable = new CoreXml.Internal.Reader.ReaderAtomTable();
        public int ReadElementBase64Calls { get; private set; }
        public int ReadContentBase64Calls { get; private set; }

        public override bool CanReadBinaryContent => inner.CanReadBinaryContent;
        public override int ReadElementContentAsBase64(byte[] buffer, int index, int count)
        {
            int n = inner.ReadElementContentAsBase64(buffer, index, count);
            if (n == 0) ReadElementBase64Calls++;
            return n;
        }
        public override int ReadContentAsBase64(byte[] buffer, int index, int count)
        {
            int n = inner.ReadContentAsBase64(buffer, index, count);
            if (n == 0) ReadContentBase64Calls++;
            return n;
        }

        public override CoreXmlNodeType NodeType => (CoreXmlNodeType)(int)inner.NodeType;
        public override string Name => inner.Name;
        public override string LocalName => inner.LocalName;
        public override string Prefix => inner.Prefix;
        public override string NamespaceURI => inner.NamespaceURI;
        public override string Value => inner.Value;
        public override string BaseURI => inner.BaseURI;
        public override int Depth => inner.Depth;
        public override int AttributeCount => inner.AttributeCount;
        public override bool HasValue => inner.HasValue;
        public override bool IsEmptyElement => inner.IsEmptyElement;
        public override bool IsDefault => inner.IsDefault;
        public override char QuoteChar => inner.QuoteChar;
        public override string XmlLang => inner.XmlLang;
        public override CoreXmlSpace XmlSpace => (CoreXmlSpace)(int)inner.XmlSpace;
        public override bool EOF => inner.EOF;
        public override CoreXmlReadState ReadState => (CoreXmlReadState)(int)inner.ReadState;
        public override CoreXmlNameTable NameTable => _nameTable;
        public override string? GetAttribute(string name) => inner.GetAttribute(name);
        public override string? GetAttribute(string name, string? namespaceURI) => inner.GetAttribute(name, namespaceURI);
        public override string GetAttribute(int i) => inner.GetAttribute(i);
        public override bool MoveToAttribute(string name) => inner.MoveToAttribute(name);
        public override bool MoveToAttribute(string name, string? ns) => inner.MoveToAttribute(name, ns);
        public override void MoveToAttribute(int i) => inner.MoveToAttribute(i);
        public override bool MoveToFirstAttribute() => inner.MoveToFirstAttribute();
        public override bool MoveToNextAttribute() => inner.MoveToNextAttribute();
        public override bool MoveToElement() => inner.MoveToElement();
        public override bool ReadAttributeValue() => inner.ReadAttributeValue();
        public override bool Read() => inner.Read();
        public override Task<bool> ReadAsync() => inner.ReadAsync();
        public override void Close() => inner.Close();
        public override string? LookupNamespace(string prefix) => inner.LookupNamespace(prefix);
        public override string? LookupPrefix(string namespaceName) => (inner as System.Xml.IXmlNamespaceResolver)?.LookupPrefix(namespaceName);
        public override IDictionary<string, string> GetNamespacesInScope(CoreXmlNamespaceScope scope) =>
            (inner as System.Xml.IXmlNamespaceResolver)?.GetNamespacesInScope((System.Xml.XmlNamespaceScope)(int)scope) ?? new Dictionary<string, string>(StringComparer.Ordinal);
    }

    // ---- Challenger probes & regressions (#254-#258) ----

    public sealed class MultiCollectionArrayItemModel
    {
        [XmlArrayItem("QItem")]
        public ConcurrentQueue<string?> Queue { get; set; } = new();

        [XmlArrayItem("IItem")]
        public ImmutableArray<string?> Imm { get; set; } = ImmutableArray<string?>.Empty;

        [XmlArrayItem("AItem")]
        public int[] Arr { get; set; } = [];

        [XmlArrayItem("LItem")]
        public List<string?> List { get; set; } = [];

        [XmlArrayItem("NItem")]
        public List<int>? NullList { get; set; }
    }

    [Test]
    public void XmlArrayItem_supports_ConcurrentQueue_ImmutableArray_arrays_and_preserves_null_items_under_WhenWritingNull()
    {
        var model = new MultiCollectionArrayItemModel
        {
            Queue = new ConcurrentQueue<string?>(new[] { "q1", null, "q2" }),
            Imm = ImmutableArray.Create<string?>("i1", null, "i2"),
            Arr = [10, 20],
            List = ["l1", null],
            NullList = null
        };

        foreach (var options in new[]
        {
            new XmlSerializerOptions { IgnoreNullValues = true },
            new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull }
        })
        {
            string xml = S.Serialize(model, options);
            var doc = XDocument.Parse(xml);
            doc.Root!.Element("NullList").ShouldBeNull();
            (doc.Root.Element("Queue")!.Elements("QItem").ElementAt(1).Attribute(XName.Get("nil", Xsi))?.Value).ShouldBe("true");
            (doc.Root.Element("Imm")!.Elements("IItem").ElementAt(1).Attribute(XName.Get("nil", Xsi))?.Value).ShouldBe("true");
            NUnit.Framework.Assert.That(doc.Root.Element("Arr")!.Elements("AItem").Select(e => e.Value), Is.EqualTo(new[] { "10", "20" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            (doc.Root.Element("List")!.Elements("LItem").ElementAt(1).Attribute(XName.Get("nil", Xsi))?.Value).ShouldBe("true");

            var copy = S.Deserialize<MultiCollectionArrayItemModel>(xml, options)!;
            copy.Queue.ToArray().ShouldBe(new string?[] { "q1", null, "q2" });
            NUnit.Framework.Assert.That(copy.Imm, Is.EqualTo(new string?[] { "i1", null, "i2" }).Using((System.Collections.Generic.IEqualityComparer<string?>)StringComparer.Ordinal));
            copy.Arr.ShouldBe(new[] { 10, 20 });
            NUnit.Framework.Assert.That(copy.List, Is.EqualTo(new string?[] { "l1", null }).Using((System.Collections.Generic.IEqualityComparer<string?>)StringComparer.Ordinal));
            copy.NullList.ShouldBeNull();
        }
    }

    public sealed class UnbindNamespaceCollectionModel
    {
        [XmlElement("Inherited", Namespace = "urn:outer")]
        public List<int> Inherited { get; set; } = [];

        [XmlElement("Unbound", Namespace = "urn:outer")]
        [XmlArrayItem("UnboundItem", Namespace = "")]
        public List<int> Unbound { get; set; } = [];

        [XmlElement("OnlyNs", Namespace = "urn:outer")]
        [XmlArrayItem(Namespace = "urn:inner")]
        public List<int> OnlyNs { get; set; } = [];
    }

    [Test]
    public void UseCollectionPropertyNameAsItemName_handles_explicit_empty_namespace_unbind_and_namespace_override()
    {
        var options = new XmlSerializerOptions { UseCollectionPropertyNameAsItemName = true };
        var model = new UnbindNamespaceCollectionModel
        {
            Inherited = [1, 2],
            Unbound = [3, 4],
            OnlyNs = [5]
        };

        string xml = S.Serialize(model, options);
        var doc = XDocument.Parse(xml);
        NUnit.Framework.Assert.That(doc.Root!.Element(XName.Get("Inherited", "urn:outer"))!.Elements(XName.Get("Inherited", "urn:outer")).Select(e => e.Value), Is.EqualTo(new[] { "1", "2" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        NUnit.Framework.Assert.That(doc.Root.Element(XName.Get("Unbound", "urn:outer"))!.Elements(XName.Get("UnboundItem", "")).Select(e => e.Value), Is.EqualTo(new[] { "3", "4" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        xml.ShouldContain("<UnboundItem xmlns=\"\">3</UnboundItem>",Shouldly.Case.Sensitive);
        NUnit.Framework.Assert.That(doc.Root.Element(XName.Get("OnlyNs", "urn:outer"))!.Elements(XName.Get("OnlyNs", "urn:inner")).Select(e => e.Value), Is.EqualTo(new[] { "5" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));

        var copy = S.Deserialize<UnbindNamespaceCollectionModel>(xml, options)!;
        copy.Inherited.ShouldBe(new[] { 1, 2 });
        copy.Unbound.ShouldBe(new[] { 3, 4 });
        copy.OnlyNs.ShouldBe(new[] { 5 });
    }

    public sealed class PopulateNamespaceCollectionModel
    {
        [XmlElement("Items", Namespace = "urn:outer")]
        [XmlObjectCreationHandling(XmlObjectCreationHandling.Populate)]
        public List<int> Items { get; } = [10];

        [XmlElement("Named", Namespace = "urn:outer")]
        [XmlArrayItem("Row", Namespace = "urn:row")]
        [XmlObjectCreationHandling(XmlObjectCreationHandling.Populate)]
        public List<int> Named { get; } = [1];
    }

    [Test]
    public void Populate_combines_with_UseCollectionPropertyNameAsItemName_and_XmlArrayItem_namespace()
    {
        var options = new XmlSerializerOptions { UseCollectionPropertyNameAsItemName = true };
        const string xml = "<PopulateNamespaceCollectionModel><Items xmlns=\"urn:outer\"><Items>20</Items></Items><Named xmlns=\"urn:outer\"><Row xmlns=\"urn:row\">30</Row></Named></PopulateNamespaceCollectionModel>";
        var copy = S.Deserialize<PopulateNamespaceCollectionModel>(xml, options)!;
        copy.Items.ShouldBe(new[] { 10, 20 });
        copy.Named.ShouldBe(new[] { 1, 30 });
    }

    public sealed class PlainCollectionHost
    {
        public List<int> Items { get; set; } = [];
    }

    [Test]
    public void XmlEdition_Fourth_rejects_fifth_edition_only_CollectionItemName_on_serialize_and_deserialize()
    {
        var prop = new XmlPropertyInfo("Items", typeof(List<int>), o => ((PlainCollectionHost)o).Items, (o, v) => ((PlainCollectionHost)o).Items = (List<int>)v!)
            .WithCollectionItem("\U00010000");
        var typeInfo = new XmlTypeInfo(typeof(PlainCollectionHost), "PlainCollectionHost", () => new PlainCollectionHost(), [prop]);

        var fifth = new XmlSerializerOptions { XmlEdition = Xml10Edition.Fifth };
        string xml = S.Serialize(new PlainCollectionHost { Items = [7] }, fifth, typeInfo);
        ((PlainCollectionHost)S.Deserialize(xml, fifth, typeInfo)!).Items.ShouldBe(new[] { 7 });

        var fourth = new XmlSerializerOptions { XmlEdition = Xml10Edition.Fourth };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(new PlainCollectionHost { Items = [7] }, fourth, typeInfo));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(xml, fourth, typeInfo));
    }

    [Test]
    public void WithAddedModifier_WithCollectionItem_overrides_reflection_item_name()
    {
        var resolver = XmlTypeInfoResolver.WithAddedModifier(ReflectionXmlTypeInfoResolver.Instance, info =>
        {
            if (info.Type != typeof(PlainCollectionHost)) return info;
            var modifiedProps = info.Properties.Select(p => string.Equals(p.Name, "Items", StringComparison.Ordinal) ? p.WithCollectionItem("ModifiedItem", "urn:mod") : p).ToArray();
            return new XmlTypeInfo(info.Type, info.RootName.Name, info.CreateObject, modifiedProps, info.RootName.Namespace);
        });
        var options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        string xml = S.Serialize(new PlainCollectionHost { Items = [3, 4] }, options);
        xml.ShouldContain("<ModifiedItem xmlns=\"urn:mod\">3</ModifiedItem>",Shouldly.Case.Sensitive);
        var copy = S.Deserialize<PlainCollectionHost>(xml, options)!;
        copy.Items.ShouldBe(new[] { 3, 4 });
    }

    [Test]
    public void XmlSerializerContext_TrySerialize_and_TryDeserialize_honor_UseCollectionPropertyNameAsItemName()
    {
        var ctx = new InteropWireContext(new XmlSerializerOptions { UseCollectionPropertyNameAsItemName = true });
        var model = new InteropCollectionModel { Numbers = [1, 2] };

        using var sw = new StringWriter();
        using (var writer = ctx.Options.CreateCandidateWriter(sw))
        {
            S.Serialize(writer, model, ctx);
        }
        string writerXml = sw.ToString();
        string bytesXml = Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(model, ctx));
        bytesXml.ShouldBe(writerXml);

        byte[] itemBytes = "<InteropCollectionModel><Numbers><Item>1</Item><Item>2</Item></Numbers></InteropCollectionModel>"u8.ToArray();
        using var sr = new StringReader(Encoding.UTF8.GetString(itemBytes));
        using var reader = ctx.Options.CreateReader(sr);
        var fromReader = S.Deserialize<InteropCollectionModel>(reader, ctx)!;
        var fromBytes = S.Deserialize<InteropCollectionModel>(itemBytes, ctx)!;
        fromBytes.Numbers.ShouldBe(fromReader.Numbers);
    }

    [XmlInclude(typeof(SelfIncludeInvalid))]
    public sealed class SelfIncludeInvalid;

    public sealed class UnrelatedTarget;

    [XmlInclude(typeof(UnrelatedTarget))]
    public sealed class NonDerivedIncludeInvalid;

    public sealed class DupIncludeChild : DupIncludeInvalid;

    [XmlInclude(typeof(DupIncludeChild))]
    [XmlInclude(typeof(DupIncludeChild))]
    public class DupIncludeInvalid;

    [XmlRoot("SharedToken")]
    public sealed class DupTokenChildA : DupTokenIncludeInvalid;

    [XmlRoot("SharedToken")]
    public sealed class DupTokenChildB : DupTokenIncludeInvalid;

    [XmlInclude(typeof(DupTokenChildA))]
    [XmlInclude(typeof(DupTokenChildB))]
    public class DupTokenIncludeInvalid;

    [XmlInclude(null!)]
    public class NullIncludeInvalid;

    [XmlInclude(typeof(AbstractMidWithoutIncludes))]
    public abstract class AbstractRootWithAbstractOnlyInclude;

    public abstract class AbstractMidWithoutIncludes : AbstractRootWithAbstractOnlyInclude;

    [Test]
    public void XmlInclude_rejects_self_non_derived_duplicate_type_duplicate_token_null_and_empty_abstract_chain()
    {
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(SelfIncludeInvalid)));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(NonDerivedIncludeInvalid)));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(DupIncludeInvalid)));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(DupTokenIncludeInvalid)));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(NullIncludeInvalid)));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(AbstractRootWithAbstractOnlyInclude)));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlTypeInfo(typeof(InterpVehicle), "InterpVehicle", () => new InterpVehicle(), [])
            .WithDerivedTypes([new("Unrelated", new XmlTypeInfo(typeof(UnrelatedTarget), "UnrelatedTarget", () => new UnrelatedTarget(), []))]));
    }

    [XmlInclude(typeof(MultiLevelChild))]
    public class MultiLevelBase { public int A { get; set; } }

    [XmlInclude(typeof(MultiLevelGrandChild))]
    public class MultiLevelChild : MultiLevelBase { public int B { get; set; } }

    public sealed class MultiLevelGrandChild : MultiLevelChild { public int C { get; set; } }

    [Test]
    public void Multi_level_XmlInclude_hierarchy_round_trips_base_child_and_grandchild()
    {
        var options = new XmlSerializerOptions { UseXsiTypeDiscriminator = true };

        MultiLevelBase asBase = new MultiLevelBase { A = 1 };
        MultiLevelBase asChild = new MultiLevelChild { A = 2, B = 3 };
        MultiLevelBase asGrand = new MultiLevelGrandChild { A = 4, B = 5, C = 6 };

        var rBase = S.Deserialize<MultiLevelBase>(S.Serialize(asBase, options), options)!;
        rBase.GetType().ShouldBe(typeof(MultiLevelBase));
        rBase.A.ShouldBe(1);

        var rChild = S.Deserialize<MultiLevelBase>(S.Serialize(asChild, options), options).ShouldBeOfType<MultiLevelChild>();
        rChild.A.ShouldBe(2);
        rChild.B.ShouldBe(3);

        var rGrand = S.Deserialize<MultiLevelBase>(S.Serialize(asGrand, options), options).ShouldBeOfType<MultiLevelGrandChild>();
        rGrand.A.ShouldBe(4);
        rGrand.B.ShouldBe(5);
        rGrand.C.ShouldBe(6);
    }

    public class ManualPolyBase { public int X { get; set; } }
    public sealed class ManualPolySub : ManualPolyBase { public int Y { get; set; } }
    public sealed class ManualPolyHolder { public ManualPolyBase? Item { get; set; } }

    private sealed class DictionaryTypeInfoResolver(Dictionary<Type, XmlTypeInfo> map) : IXmlTypeInfoResolver
    {
        public XmlTypeInfo? GetTypeInfo(Type type) => map.GetValueOrDefault(type);
    }

    [Test]
    public void Manual_WithDerivedTypes_supports_UseXsiTypeDiscriminator_true_and_preserves_false_rejection_for_nested()
    {
        var baseInfo = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(ManualPolyBase))!;
        var subInfo = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(ManualPolySub))!;
        var polyBase = baseInfo.WithDerivedTypes([new("ManualPolySub", subInfo)]);
        var holderInfo = new XmlTypeInfo(typeof(ManualPolyHolder), "ManualPolyHolder", () => new ManualPolyHolder(),
            [new XmlPropertyInfo("Item", typeof(ManualPolyBase), o => ((ManualPolyHolder)o).Item, (o, v) => ((ManualPolyHolder)o).Item = (ManualPolyBase?)v)]);

        var resolver = new DictionaryTypeInfoResolver(new Dictionary<Type, XmlTypeInfo>
        {
            [typeof(ManualPolyBase)] = polyBase,
            [typeof(ManualPolySub)] = subInfo,
            [typeof(ManualPolyHolder)] = holderInfo
        });

        var falseOpts = new XmlSerializerOptions { TypeInfoResolver = resolver, UseXsiTypeDiscriminator = false };
        string rootStx = S.Serialize<ManualPolyBase>(new ManualPolySub { X = 1, Y = 2 }, falseOpts);
        rootStx.ShouldContain("urn:system-text-xml:polymorphism:v1",Shouldly.Case.Sensitive);
        S.Deserialize<ManualPolyBase>(rootStx, falseOpts).ShouldBeOfType<ManualPolySub>();
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize(new ManualPolyHolder { Item = new ManualPolySub { X = 1, Y = 2 } }, falseOpts));

        var trueOpts = new XmlSerializerOptions { TypeInfoResolver = resolver, UseXsiTypeDiscriminator = true };
        string nestedXsi = S.Serialize(new ManualPolyHolder { Item = new ManualPolySub { X = 10, Y = 20 } }, trueOpts);
        nestedXsi.ShouldContain("xsi:type=\"ManualPolySub\"",Shouldly.Case.Sensitive);
        var back = S.Deserialize<ManualPolyHolder>(nestedXsi, trueOpts)!;
        var sub = back.Item.ShouldBeOfType<ManualPolySub>();
        sub.X.ShouldBe(10);
        sub.Y.ShouldBe(20);
    }

    public sealed class PolySpecialCollectionContainer
    {
        public ConcurrentQueue<InterpAnimal?> Queue { get; set; } = new();
        public ImmutableArray<InterpAnimal?> Imm { get; set; } = ImmutableArray<InterpAnimal?>.Empty;
        public List<InterpVehicle?> Vehicles { get; set; } = [];
    }

    [Test]
    public void Polymorphic_ConcurrentQueue_ImmutableArray_and_concrete_base_collections_round_trip()
    {
        var options = new XmlSerializerOptions { UseXsiTypeDiscriminator = true };
        var container = new PolySpecialCollectionContainer
        {
            Queue = new ConcurrentQueue<InterpAnimal?>(new InterpAnimal?[] { new InterpDog { Name = "D", Breed = "B" }, null, new InterpCat { Name = "C", Lives = 8 } }),
            Imm = ImmutableArray.Create<InterpAnimal?>(new InterpCat { Name = "M", Lives = 4 }, null, new InterpDog { Name = "R", Breed = "P" }),
            Vehicles = [new InterpVehicle { Wheels = 2 }, null, new InterpCar { Wheels = 4, Electric = true }]
        };

        string xml = S.Serialize(container, options);
        var copy = S.Deserialize<PolySpecialCollectionContainer>(xml, options)!;

        var q = copy.Queue.ToArray();
        q.Length.ShouldBe(3);
        q[0].ShouldBeOfType<InterpDog>();
        q[1].ShouldBeNull();
        q[2].ShouldBeOfType<InterpCat>();

        copy.Imm.Length.ShouldBe(3);
        copy.Imm[0].ShouldBeOfType<InterpCat>();
        copy.Imm[1].ShouldBeNull();
        copy.Imm[2].ShouldBeOfType<InterpDog>();

        copy.Vehicles.Count.ShouldBe(3);
        copy.Vehicles[0]!.GetType().ShouldBe(typeof(InterpVehicle));
        copy.Vehicles[0]!.Wheels.ShouldBe(2);
        copy.Vehicles[1].ShouldBeNull();
        copy.Vehicles[2].ShouldBeOfType<InterpCar>().Electric.ShouldBeTrue();
    }

    [Test]
    public void Non_polymorphic_element_with_UseXsiTypeDiscriminator_accepts_own_type_and_rejects_invalid_or_unknown()
    {
        var options = new XmlSerializerOptions { UseXsiTypeDiscriminator = true };
        var matched = S.Deserialize<InteropWireModel>("<InteropWireModel xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:type=\"InteropWireModel\"><Id>5</Id><Label>ok</Label></InteropWireModel>", options)!;
        matched.Id.ShouldBe(5);
        matched.Label.ShouldBe("ok");

        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<InteropWireModel>("<InteropWireModel xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:type=\"WrongType\" />", options));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<InteropWireModel>("<InteropWireModel xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:type=\"\" />", options));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<InteropWireModel>("<InteropWireModel xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:type=\"123bad\" />", options));
    }

    [XmlInclude(typeof(CaseInsensitiveConflictDerived))]
    public abstract class CaseInsensitiveConflictBase;

    public sealed class CaseInsensitiveConflictDerived : CaseInsensitiveConflictBase
    {
        [XmlAttribute("Type", Namespace = Xsi)]
        public string? TypeAttr { get; set; }
    }

    [XmlInclude(typeof(ExactConflictDerived))]
    public abstract class ExactConflictBase;

    public sealed class ExactConflictDerived : ExactConflictBase
    {
        [XmlAttribute("type", Namespace = Xsi)]
        public string? TypeAttr { get; set; }
    }

    [Test]
    public void XsiType_discriminator_rejects_exact_and_case_insensitive_mapped_xsi_type_attribute_conflicts()
    {
        var exactOpts = new XmlSerializerOptions { UseXsiTypeDiscriminator = true };
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => S.Serialize<ExactConflictBase>(new ExactConflictDerived { TypeAttr = "x" }, exactOpts));

        var ciOpts = new XmlSerializerOptions { UseXsiTypeDiscriminator = true, PropertyNameCaseInsensitive = true };
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Serialize<CaseInsensitiveConflictBase>(new CaseInsensitiveConflictDerived { TypeAttr = "x" }, ciOpts));
    }

    [XmlInclude(typeof(PolyCycleNode))]
    public abstract class PolyCycleNodeBase { public string? Name { get; set; } }

    public sealed class PolyCycleNode : PolyCycleNodeBase { public PolyCycleNodeBase? Next { get; set; } }

    public sealed class PolyCycleContainer { public PolyCycleNodeBase? Head { get; set; } }

    [Test]
    public void Polymorphic_cycle_with_UseXsiTypeDiscriminator_and_IgnoreReferenceCycles_round_trips_without_nil_type_conflict()
    {
        var options = new XmlSerializerOptions { UseXsiTypeDiscriminator = true, IgnoreReferenceCycles = true };
        var node = new PolyCycleNode { Name = "root" };
        node.Next = node;
        var container = new PolyCycleContainer { Head = node };

        string xml = S.Serialize(container, options);
        var copy = S.Deserialize<PolyCycleContainer>(xml, options)!;
        var head = copy.Head.ShouldBeOfType<PolyCycleNode>();
        head.Name.ShouldBe("root");
        head.Next.ShouldBeNull();
    }

    public sealed class RequiredAndDefaultModel
    {
        [XmlRequired]
        public string? RequiredNullable { get; set; }

        public string? WithDefault { get; set; } = "default-value";

        public string? WithoutDefault { get; set; }
    }

    public sealed class RequiredNullableAttrModel
    {
        [XmlRequired]
        [XmlAttribute("req")]
        public string? ReqAttr { get; set; }
    }

    public sealed class RequiredNonNullableAnnotationsModel
    {
        [XmlRequired]
        public string NonNull { get; set; } = "";
    }

    [Test]
    public void IgnoreNullValues_preserves_required_nullable_members_rejects_missing_and_preserves_defaults_on_omitted_elements()
    {
        var options = new XmlSerializerOptions { IgnoreNullValues = true };
        var model = new RequiredAndDefaultModel { RequiredNullable = null, WithDefault = null, WithoutDefault = null };

        string xml = S.Serialize(model, options);
        xml.ShouldContain("<RequiredNullable xsi:nil=\"true\"",Shouldly.Case.Sensitive);
        xml.ShouldNotContain("<WithDefault",Shouldly.Case.Sensitive);
        xml.ShouldNotContain("<WithoutDefault",Shouldly.Case.Sensitive);

        // Omitted optional elements preserve CLR initializer defaults; explicit xsi:nil restores null.
        var fromOmitted = S.Deserialize<RequiredAndDefaultModel>(xml, options)!;
        fromOmitted.RequiredNullable.ShouldBeNull();
        fromOmitted.WithDefault.ShouldBe("default-value");
        fromOmitted.WithoutDefault.ShouldBeNull();

        string defaultXml = S.Serialize(model);
        var fromNil = S.Deserialize<RequiredAndDefaultModel>(defaultXml, options)!;
        fromNil.WithDefault.ShouldBeNull();

        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<RequiredAndDefaultModel>("<RequiredAndDefaultModel />", options));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(new RequiredNullableAttrModel { ReqAttr = null }, options));

        var strictNullableOpts = new XmlSerializerOptions { IgnoreNullValues = true, RespectNullableAnnotations = true };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(new RequiredNonNullableAnnotationsModel { NonNull = null! }, strictNullableOpts));
    }

    [Test]
    public void CoreXmlWriter_inherits_default_namespace_reuses_prefix_and_resets_empty_namespace()
    {
        var options = new XmlSerializerOptions();

        // Default namespace inheritance + empty namespace reset (xmlns="")
        using var sw1 = new StringWriter();
        using (var writer = options.CreateCandidateWriter(sw1))
        {
            writer.WriteStartElement("Outer", "http://tempuri.org/");
            S.Serialize(writer, new SameNsChild { Leaf = "inherited" }, options);
            S.Serialize(writer, new InteropWireModel { Id = 9, Label = "reset" }, options);
            writer.WriteEndElement();
        }
        sw1.ToString().ShouldBe(            "<Outer xmlns=\"http://tempuri.org/\"><GetIntResult><Leaf>inherited</Leaf></GetIntResult><InteropWireModel xmlns=\"\"><Id>9</Id><Label>reset</Label></InteropWireModel></Outer>");

        // Prefixed parent namespace reuse without redundant xmlns
        using var sw2 = new StringWriter();
        using (var writer = options.CreateCandidateWriter(sw2))
        {
            writer.WriteStartElement("p", "Outer", "http://tempuri.org/");
            S.Serialize(writer, new SameNsChild { Leaf = "prefixed" }, options);
            writer.WriteEndElement();
        }
        sw2.ToString().ShouldBe(            "<p:Outer xmlns:p=\"http://tempuri.org/\"><p:GetIntResult><p:Leaf>prefixed</p:Leaf></p:GetIntResult></p:Outer>");
    }

    [Test]
    public void CoreXmlWriter_and_CoreXmlReader_support_fragment_roots_indented_siblings_positioned_depth0_trailing_and_quotas()
    {
        var options = new XmlSerializerOptions();

        // Sequential root writes into a fragment-capable custom CoreXmlWriter at Depth == 0
        using var fragSw = new StringWriter();
        using (var xw = XmlWriter.Create(fragSw, new XmlWriterSettings { OmitXmlDeclaration = true, ConformanceLevel = ConformanceLevel.Fragment }))
        {
            var cw = new XmlWriterAdapter(xw);
            S.Serialize(cw, new InteropWireModel { Id = 1, Label = "a" }, options);
            S.Serialize(cw, new InteropWireModel { Id = 2, Label = "b" }, options);
            cw.Closed.ShouldBeFalse();
            cw.Disposed.ShouldBeFalse();
            cw.Flush();
        }
        fragSw.ToString().ShouldBe("<InteropWireModel><Id>1</Id><Label>a</Label></InteropWireModel><InteropWireModel><Id>2</Id><Label>b</Label></InteropWireModel>");

        // Indented sequential siblings at Depth > 0
        const string indentedEnvelope = "<Envelope xmlns=\"urn:env\">\n  <InteropWireModel xmlns=\"\"><Id>1</Id><Label>x</Label></InteropWireModel>\n  <InteropCtorRecord xmlns=\"\"><Id>2</Id><Label>y</Label></InteropCtorRecord>\n</Envelope>";
        using (var sr = new StringReader(indentedEnvelope))
        using (var reader = options.CreateReader(sr))
        {
            reader.ReadStartElement("Envelope", "urn:env");
            var m1 = S.Deserialize<InteropWireModel>(reader, options)!;
            var m2 = S.Deserialize<InteropCtorRecord>(reader, options)!;
            m1.Id.ShouldBe(1);
            m2.Id.ShouldBe(2);
            reader.ReadEndElement();
        }

        // Depth == 0 already positioned at root element still rejects trailing content
        using (var sr = new StringReader("<InteropWireModel><Id>1</Id></InteropWireModel><Extra/>"))
        using (var reader = options.CreateReader(sr))
        {
            reader.MoveToContent().ShouldBe(CoreXmlNodeType.Element);
            reader.Depth.ShouldBe(0);
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<InteropWireModel>(reader, options));
        }

        // DepthLimitedXmlReader MaxCharactersInDocument and MaxDepth wrap as XmlProcessingException
        var maxCharOpts = new XmlSerializerOptions { MaxCharactersInDocument = 8200 };
        using (var sr = new StringReader("<InteropWireModel><Label>" + new string('a', 9000) + "</Label></InteropWireModel>"))
        using (var reader = maxCharOpts.CreateReader(sr))
        {
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<InteropWireModel>(reader, maxCharOpts));
        }

        var maxDepthOpts = new XmlSerializerOptions { MaxDepth = 1 };
        using (var sr = new StringReader("<InteropWireModel><Id>1</Id></InteropWireModel>"))
        using (var reader = maxDepthOpts.CreateReader(sr))
        {
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<InteropWireModel>(reader, maxDepthOpts));
        }
    }

    [Test]
    public void CoreXmlWriter_and_CoreXmlReader_context_overloads_match_TrySerialize_and_TryDeserialize()
    {
        var context = new InteropWireContext();
        var model = new InteropWireModel { Id = 77, Label = "equiv" };

        byte[] fastBytes = S.SerializeToUtf8Bytes(model, context);
        using var ms = new MemoryStream();
        using (var writer = context.Options.CreateCandidateWriter(ms))
        {
            S.Serialize(writer, model, context);
        }
        Encoding.UTF8.GetString(ms.ToArray()).ShouldBe(Encoding.UTF8.GetString(fastBytes));

        var fromBytes = S.Deserialize<InteropWireModel>(fastBytes, context)!;
        using var sr = new StringReader(Encoding.UTF8.GetString(fastBytes));
        using var reader = context.Options.CreateReader(sr);
        var fromReader = S.Deserialize<InteropWireModel>(reader, context)!;
        fromReader.Id.ShouldBe(fromBytes.Id);
        fromReader.Label.ShouldBe(fromBytes.Label);
    }

    [Test]
    public async Task CoreXmlReader_mid_stream_ReadState_Error_fails_without_hanging()
    {
        var options = new XmlSerializerOptions();
        using var inner = options.CreateReader(new StringReader("<InteropWireModel><Id>1</Id></InteropWireModel>"));
        var faulty = new MidStreamErrorCoreXmlReader(inner, failAfterReads: 1);

        Exception? observed = null;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { S.Deserialize<InteropWireModel>(faulty, options); }
            catch (Exception ex) { observed = ex; }
            finally { done.TrySetResult(); }
        })
        {
            IsBackground = true,
            Name = nameof(CoreXmlReader_mid_stream_ReadState_Error_fails_without_hanging),
        };
        thread.Start();

        using var delayCts = new CancellationTokenSource();
        var completed = await Task.WhenAny(done.Task, Task.Delay(TimeSpan.FromSeconds(15), delayCts.Token));
        await delayCts.CancelAsync();
        faulty.AbortLoop();
        await done.Task;
        thread.Join();
        completed.ShouldBeSameAs(done.Task);
        observed.ShouldBeOfType<XmlProcessingException>();
    }

    [Test]
    public void XmlSerializerContext_UseXsiTypeDiscriminator_rejects_unknown_discriminator_on_attributed_model_and_falls_back_for_WithDerivedTypes()
    {
        var attrCtx = new InteropWireAttrContext(new XmlSerializerOptions { UseXsiTypeDiscriminator = true });
        string wrongXml = """<AttrWireBase xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" Code="a" xsi:type="WrongType"><Id>1</Id></AttrWireBase>""";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<AttrWireBase>(wrongXml, attrCtx));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<AttrWireBase>(Encoding.UTF8.GetBytes(wrongXml).AsSpan(), attrCtx));

        var polyCtx = new InteropWirePolyOverrideContext(new XmlSerializerOptions { UseXsiTypeDiscriminator = true });
        var host = new AttrWireHost { Item = new AttrWireDerived { Code = "k", Id = 42, Extra = "ok" } };
        byte[] bytes = S.SerializeToUtf8Bytes(host, polyCtx);
        string xml = Encoding.UTF8.GetString(bytes);
        xml.ShouldContain("xsi:type=\"AttrWireDerived\"",Shouldly.Case.Sensitive);
        var round = S.Deserialize<AttrWireHost>(bytes.AsSpan(), polyCtx)!;
        var derived = round.Item.ShouldBeOfType<AttrWireDerived>();
        derived.Code.ShouldBe("k");
        derived.Id.ShouldBe(42);
        derived.Extra.ShouldBe("ok");
    }

    private sealed class MidStreamErrorCoreXmlReader(CoreXmlReader inner, int failAfterReads) : CoreXmlReader
    {
        private int _reads;
        private bool _errored;
        private volatile bool _aborted;
        public void AbortLoop() => _aborted = true;
        public override CoreXmlNodeType NodeType => _errored ? CoreXmlNodeType.None : inner.NodeType;
        public override string Name => _errored ? string.Empty : inner.Name;
        public override string LocalName => _errored ? string.Empty : inner.LocalName;
        public override string Prefix => _errored ? string.Empty : inner.Prefix;
        public override string NamespaceURI => _errored ? string.Empty : inner.NamespaceURI;
        public override string Value => _errored ? string.Empty : inner.Value;
        public override string BaseURI => inner.BaseURI;
        public override int Depth => _errored ? 0 : inner.Depth;
        public override int AttributeCount => _errored ? 0 : inner.AttributeCount;
        public override bool HasValue => !_errored && inner.HasValue;
        public override bool IsEmptyElement => !_errored && inner.IsEmptyElement;
        public override bool IsDefault => !_errored && inner.IsDefault;
        public override char QuoteChar => inner.QuoteChar;
        public override string XmlLang => inner.XmlLang;
        public override CoreXmlSpace XmlSpace => inner.XmlSpace;
        public override bool EOF => !_errored && inner.EOF;
        public override CoreXmlReadState ReadState => _errored ? CoreXmlReadState.Error : inner.ReadState;
        public override CoreXmlNameTable NameTable => inner.NameTable;
        public override string? GetAttribute(string name) => _errored ? null : inner.GetAttribute(name);
        public override string? GetAttribute(string name, string? namespaceURI) => _errored ? null : inner.GetAttribute(name, namespaceURI);
        public override string GetAttribute(int i) => inner.GetAttribute(i);
        public override bool MoveToAttribute(string name) => !_errored && inner.MoveToAttribute(name);
        public override bool MoveToAttribute(string name, string? ns) => !_errored && inner.MoveToAttribute(name, ns);
        public override void MoveToAttribute(int i) => inner.MoveToAttribute(i);
        public override bool MoveToFirstAttribute() => !_errored && inner.MoveToFirstAttribute();
        public override bool MoveToNextAttribute() => !_errored && inner.MoveToNextAttribute();
        public override bool MoveToElement() => !_errored && inner.MoveToElement();
        public override bool ReadAttributeValue() => !_errored && inner.ReadAttributeValue();
        public override bool Read()
        {
            if (_aborted) throw new OperationCanceledException("Test aborted infinite loop.");
            if (_errored) return false;
            _reads++;
            if (_reads > failAfterReads) { _errored = true; return false; }
            return inner.Read();
        }
        public override Task<bool> ReadAsync() => Task.FromResult(Read());
        public override void Close() => inner.Close();
        public override string? LookupNamespace(string prefix) => inner.LookupNamespace(prefix);
        public override string? LookupPrefix(string namespaceName) => inner.LookupPrefix(namespaceName);
        public override IDictionary<string, string> GetNamespacesInScope(CoreXmlNamespaceScope scope) => inner.GetNamespacesInScope(scope);
    }

    private sealed class XmlWriterAdapter(XmlWriter inner) : CoreXmlWriter
    {
        public bool Closed { get; private set; }
        public bool Disposed { get; private set; }
        public override CoreXmlWriteState WriteState => (CoreXmlWriteState)(int)inner.WriteState;
        public override void WriteStartDocument() => inner.WriteStartDocument();
        public override void WriteStartDocument(bool standalone) => inner.WriteStartDocument(standalone);
        public override void WriteEndDocument() => inner.WriteEndDocument();
        public override void WriteDocType(string name, string? pubid, string? sysid, string? subset) => inner.WriteDocType(name, pubid, sysid, subset);
        public override void WriteStartElement(string? prefix, string localName, string? ns) => inner.WriteStartElement(prefix, localName, ns);
        public override void WriteEndElement() => inner.WriteEndElement();
        public override void WriteFullEndElement() => inner.WriteFullEndElement();
        public override void WriteStartAttribute(string? prefix, string localName, string? ns) => inner.WriteStartAttribute(prefix, localName, ns);
        public override void WriteEndAttribute() => inner.WriteEndAttribute();
        public override void WriteCData(string? text) => inner.WriteCData(text);
        public override void WriteComment(string? text) => inner.WriteComment(text);
        public override void WriteProcessingInstruction(string name, string? text) => inner.WriteProcessingInstruction(name, text);
        public override void WriteEntityRef(string name) => inner.WriteEntityRef(name);
        public override void WriteCharEntity(char ch) => inner.WriteCharEntity(ch);
        public override void WriteWhitespace(string? ws) => inner.WriteWhitespace(ws);
        public override void WriteString(string? text) => inner.WriteString(text);
        public override void WriteSurrogateCharEntity(char lowChar, char highChar) => inner.WriteSurrogateCharEntity(lowChar, highChar);
        public override void WriteChars(char[] buffer, int index, int count) => inner.WriteChars(buffer, index, count);
        public override void WriteRaw(char[] buffer, int index, int count) => inner.WriteRaw(buffer, index, count);
        public override void WriteRaw(string data) => inner.WriteRaw(data);
        public override void WriteBase64(byte[] buffer, int index, int count) => inner.WriteBase64(buffer, index, count);
        public override void WriteBinHex(byte[] buffer, int index, int count) => inner.WriteBinHex(buffer, index, count);
        public override void WriteNmToken(string name) => inner.WriteNmToken(name);
        public override void WriteName(string name) => inner.WriteName(name);
        public override void WriteQualifiedName(string localName, string? ns) => inner.WriteQualifiedName(localName, ns);
        public override void Flush() => inner.Flush();
        public override string? LookupPrefix(string ns) => inner.LookupPrefix(ns);
        public override void Close() { Closed = true; inner.Close(); }
        protected override void Dispose(bool disposing) { Disposed = true; if (disposing) inner.Dispose(); base.Dispose(disposing); }
    }
}


public sealed class InteropWireModel
{
    public int Id { get; set; }
    public string? Label { get; set; }
}

public sealed class InteropCollectionModel
{
    public List<int> Numbers { get; set; } = [];
}

public sealed record InteropCtorRecord(int Id, string Label);

[XmlSerializable(typeof(InteropWireModel))]
[XmlSerializable(typeof(InteropCollectionModel))]
[XmlSerializable(typeof(InteropCtorRecord))]
public partial class InteropWireContext : XmlSerializerContext;

public class AttrWireBase
{
    [XmlAttribute("Code")] public string? Code { get; set; }
    public int Id { get; set; }
}

public sealed class AttrWireDerived : AttrWireBase
{
    public string? Extra { get; set; }
}

public sealed class AttrWireHost
{
    public AttrWireBase? Item { get; set; }
}

[XmlSerializable(typeof(AttrWireBase))]
[XmlSerializable(typeof(AttrWireDerived))]
[XmlSerializable(typeof(AttrWireHost))]
public partial class InteropWireAttrContext : XmlSerializerContext;

public sealed class InteropWirePolyOverrideContext(XmlSerializerOptions? options) : InteropWireAttrContext(options)
{
    public override global::CoreXml.Serialization.Metadata.XmlTypeInfo? GetTypeInfo(Type type)
    {
        var info = base.GetTypeInfo(type);
        if (type == typeof(AttrWireBase) && info is global::CoreXml.Serialization.Metadata.XmlTypeInfo<AttrWireBase> typed)
            return typed.WithDerivedTypes([new KeyValuePair<string, global::CoreXml.Serialization.Metadata.XmlTypeInfo>(nameof(AttrWireDerived), base.GetTypeInfo(typeof(AttrWireDerived))!)]);
        return info;
    }
}

public sealed class InteropOrderedRequiredModel
{
    [XmlAttribute("attrB")]
    [XmlPropertyOrder(2)]
    public string? AttrB { get; set; }

    [XmlAttribute("attrA")]
    [XmlPropertyOrder(1)]
    [XmlRequired]
    public string AttrA { get; set; } = string.Empty;

    [XmlPropertyOrder(2)]
    public int Second { get; set; }

    [XmlPropertyOrder(1)]
    [XmlIgnore(Condition = XmlIgnoreCondition.Never)]
    public int First { get; set; }

    [XmlPropertyOrder(3)]
    public int OptZero { get; set; }
}

[XmlSerializable(typeof(InteropOrderedRequiredModel))]
public partial class InteropOrderedRequiredContext : XmlSerializerContext;
