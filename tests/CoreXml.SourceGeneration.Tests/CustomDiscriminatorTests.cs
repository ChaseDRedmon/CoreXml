using System.IO.Pipelines;
using System.Runtime.InteropServices;
using System.Text;
using CoreXml;
using CoreXml.Internal;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml.Linq;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests.CustomPolymorphism;

[XmlPolymorphic]
[XmlDerivedType(typeof(Circle), "circle")]
public abstract class Shape
{
    public string Label { get; set; } = "";
}

public sealed class Circle : Shape { public int Radius { get; set; } }
public sealed class Unregistered : Shape;

[XmlDerivedType(typeof(Express), "express")]
public class Delivery { public string Method { get; set; } = ""; }
public sealed class Express : Delivery { public int Days { get; set; } }
public sealed class Parcel { public Delivery? Shipping { get; set; } }
public sealed class Stamp { public int Code { get; set; } }
public sealed class NoteBox { public string? Note { get; set; } }
[StructLayout(LayoutKind.Auto)]
public struct GridPoint { public int X { get; set; } public int Y { get; set; } }
public sealed class PinEnvelope { public GridPoint? Location { get; set; } }
[StructLayout(LayoutKind.Auto)]
public struct NullableUnionSample
{
    public static XmlTypeInfo<NullableUnionSample> CreateUnionTypeInfo() =>
        XmlTypeInfo.CreateUnion(
            "NullableUnionSample",
            [new XmlUnionCaseInfo(typeof(string), "Text")],
            static (_, _) => default(NullableUnionSample),
            static _ => (typeof(string), null));
}

public sealed class Drawing
{
    // The same expanded name on this non-polymorphic container is ordinary data.
    [XmlAttribute("kind", Namespace = "urn:shape")] public string Kind { get; set; } = "";
    public Shape? Featured { get; set; }
    public List<Shape?> Items { get; set; } = [];
    public Dictionary<string, Shape> Index { get; set; } = new(StringComparer.Ordinal);
    public Delivery? Shipping { get; set; }
}

[XmlDerivedType(typeof(ClashChild), "child")]
public abstract class Clash
{
    [XmlAttribute("kind", Namespace = "urn:shape")] public string Category { get; set; } = "";
}
public sealed class ClashChild : Clash;

[XmlSerializable(typeof(Drawing))]
[XmlSerializable(typeof(Shape))]
[XmlSerializable(typeof(Clash))]
[XmlSerializable(typeof(Parcel))]
[XmlSerializable(typeof(Stamp))]
public partial class DrawingContext : XmlSerializerContext;

[XmlSerializable(typeof(NoteBox))]
public partial class AuxiliaryFastContext : XmlSerializerContext;

public sealed class CustomDiscriminatorTests
{
    private const string Ns = "urn:shape";
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private const string Stx = "urn:system-text-xml:polymorphism:v1";
    private static XmlSerializerOptions Options() => new()
    {
        TypeDiscriminatorAttribute = new("kind", Ns),
        UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow
    };

    private static Drawing Model() => new()
    {
        Kind = "ordinary",
        Featured = new Circle { Label = "main", Radius = 4 },
        Items = [new Circle { Label = "item", Radius = 5 }, null],
        Index = new(StringComparer.Ordinal) { ["a"] = new Circle { Label = "index", Radius = 6 } },
        Shipping = new Delivery { Method = "post" }
    };

    private static void Check(Drawing? copy)
    {
        copy.ShouldNotBeNull();
        copy.Kind.ShouldBe("ordinary");
        copy.Featured.ShouldBeOfType<Circle>().Radius.ShouldBe(4);
        copy.Items[0].ShouldBeOfType<Circle>().Label.ShouldBe("item");
        copy.Items[1].ShouldBeNull();
        copy.Index["a"].ShouldBeOfType<Circle>().Radius.ShouldBe(6);
        copy.Shipping.ShouldBeOfType<Delivery>().Method.ShouldBe("post");
    }

    [Test]
    public async Task Same_expanded_names_and_values_across_metadata_buffered_stream_and_pipe()
    {
        var options = Options();
        var context = new DrawingContext(new XmlSerializerOptions(options));
        Drawing model = Model();
        byte[] wire = S.SerializeToUtf8Bytes(model, options);
        S.SerializeToUtf8Bytes(model, context).ShouldBe(wire);
        XElement root = XElement.Parse(Encoding.UTF8.GetString(wire));
        XName kind = XName.Get("kind", Ns);
        (root.Attribute(kind)?.Value).ShouldBe("ordinary");
        (root.Element("Featured")!.Attribute(kind)?.Value).ShouldBe("circle");
        (root.Element("Items")!.Elements().First().Attribute(kind)?.Value).ShouldBe("circle");
        root.Element("Items")!.Elements().Last().Attribute(kind).ShouldBeNull();
        (root.Descendants("Value").ShouldHaveSingleItem().Attribute(kind)?.Value).ShouldBe("circle");
        root.Element("Shipping")!.Attribute(kind).ShouldBeNull();
        root.DescendantsAndSelf().Attributes(XName.Get("type", Xsi)).ShouldBeEmpty();
        root.DescendantsAndSelf().Attributes(XName.Get("type", Stx)).ShouldBeEmpty();
        Check(S.Deserialize<Drawing>(wire, options));
        Check(S.Deserialize<Drawing>(wire, context));

        foreach (bool generated in new[] { false, true })
        {
            using var stream = new MemoryStream();
            if (generated) await S.SerializeAsync(stream, model, context);
            else await S.SerializeAsync(stream, model, options);
            stream.ToArray().ShouldBe(wire);
            stream.Position = 0;
            Check(generated ? await S.DeserializeAsync<Drawing>(stream, context) : await S.DeserializeAsync<Drawing>(stream, options));

            var pipe = new Pipe();
            if (generated) await S.SerializeAsync(pipe.Writer, model, context);
            else await S.SerializeAsync(pipe.Writer, model, options);
            await pipe.Writer.CompleteAsync();
            Check(generated ? await S.DeserializeAsync<Drawing>(pipe.Reader, options) : await S.DeserializeAsync<Drawing>(pipe.Reader, context));
            await pipe.Reader.CompleteAsync();
        }
    }
    [TestCase("kind","")]
    [TestCase("type",Stx)]
    [TestCase("kind",Ns)]
    public void Attribute_controls_both_root_and_nested_contracts(string local, string ns)
    {
        var options = new XmlSerializerOptions { TypeDiscriminatorAttribute = new(local, ns) };
        var context = new DrawingContext(new XmlSerializerOptions(options));
        Shape original = new Circle { Radius = 17 };
        string xml = S.Serialize(original, options);
        S.Serialize(original, context).ShouldBe(xml);
        (XElement.Parse(xml).Attribute(XName.Get(local, ns))?.Value).ShouldBe("circle");
        S.Deserialize<Shape>(xml, context).ShouldBeOfType<Circle>().Radius.ShouldBe(17);
        string nested = S.Serialize(new Drawing { Featured = original, Shipping = new Express { Days = 2 } }, context);
        (XElement.Parse(nested).Element("Featured")!.Attribute(XName.Get(local, ns))?.Value).ShouldBe("circle");
        S.Deserialize<Drawing>(nested, options)!.Shipping.ShouldBeOfType<Express>().Days.ShouldBe(2);
    }

    [Test]
    public async Task Prefix_is_not_a_token_and_default_scope_does_not_change()
    {
        const string input = "<Drawing xmlns:p='urn:shape'><Featured p:kind='circle'><Radius>9</Radius></Featured></Drawing>";
        var options = Options();
        var context = new DrawingContext(new XmlSerializerOptions(options));
        S.Deserialize<Drawing>(input, options)!.Featured.ShouldBeOfType<Circle>().Radius.ShouldBe(9);
        using var bytes = new MemoryStream(Encoding.UTF8.GetBytes(input));
        (await S.DeserializeAsync<Drawing>(bytes, context))!.Featured.ShouldBeOfType<Circle>().Radius.ShouldBe(9);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize(Model()));
        Shape circle = new Circle();
        (XElement.Parse(S.Serialize(circle)).Attribute(XName.Get("type", Stx))?.Value).ShouldBe("circle");
    }
    [TestCase("<Featured p:kind='unknown'/>")]
    [TestCase("<Featured p:kind='Circle'/>")]
    [TestCase("<Featured p:kind='p:circle'/>")]
    [TestCase("<Featured kind='circle'/>")]
    [TestCase("<Featured/>")]
    [TestCase("<Featured p:kind='circle' xsi:nil='true'/>")]
    [TestCase("<Featured xsi:type='circle' xsi:nil='true'/>")]
    [TestCase("<Featured p:kind='circle' xsi:type='circle'/>")]
    [TestCase("<Featured p:kind='circle' stx:type='unknown'/>")]
    [TestCase("<Items><Item p:kind='unknown'/></Items>")]
    [TestCase("<Index><Entry key='a'><Value p:kind='unknown'/></Entry></Index>")]
    [TestCase("<Shipping p:kind='unknown'/>")]
    [TestCase("<Shipping xsi:type='express'/>")]
    public async Task Rejects_unknown_missing_or_conflicting_tokens(string child)
    {
        var xml = $"<Drawing xmlns:p='{Ns}' xmlns:xsi='{Xsi}' xmlns:stx='{Stx}'>{child}</Drawing>";
        var options = Options();
        options.UnmappedMemberHandling = XmlUnmappedMemberHandling.Skip; // The discriminator itself must reject these inputs.
        var context = new DrawingContext(new XmlSerializerOptions(options));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<Drawing>(xml, options));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<Drawing>(xml, context));
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => S.DeserializeAsync<Drawing>(input, options).AsTask());
        input.Position = 0;
        var reader = PipeReader.Create(input, new StreamPipeReaderOptions(leaveOpen: true));
        try { await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => S.DeserializeAsync<Drawing>(reader, context).AsTask()); }
        finally { await reader.CompleteAsync(); }
    }

    [Test]
    public async Task Rejects_unregistered_runtime_types_collisions_and_excessive_depth()
    {
        var options = Options();
        var context = new DrawingContext(new XmlSerializerOptions(options));
        var bad = new Drawing { Featured = new Unregistered() };
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize(bad, options));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize(bad, context));
        using var sink = new MemoryStream();
        await ShouldlyTestExtensions.ShouldThrowExactAsync<NotSupportedException>(() => S.SerializeAsync(sink, bad, context));
        Clash collision = new ClashChild();
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => S.Serialize(collision, options));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => S.Serialize(collision, context));
        var shallow = new XmlSerializerOptions(options) { MaxDepth = 1 };
        var shallowContext = new DrawingContext(new XmlSerializerOptions(shallow));
        byte[] wire = S.SerializeToUtf8Bytes(Model(), options);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(Model(), shallow));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<Drawing>(wire, shallowContext));
        using var bytes = new MemoryStream(wire);
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => S.DeserializeAsync<Drawing>(bytes, shallow).AsTask());
    }

    [Test]
    public void Polymorphic_children_use_metadata_while_an_ordinary_sibling_keeps_both_fast_paths()
    {
        // Do not let Disallow, a dictionary, or an abstract member force this dispatch result.
        var options = new XmlSerializerOptions { TypeDiscriminatorAttribute = new("kind", Ns) };
        var context = new DrawingContext(new XmlSerializerOptions(options));
        var parcel = new Parcel { Shipping = new Express { Days = 2 } };
        byte[] wire = S.SerializeToUtf8Bytes(parcel, options);
        (XElement.Parse(Encoding.UTF8.GetString(wire)).Element("Shipping")!.Attribute(XName.Get("kind", Ns))?.Value).ShouldBe("express");
        context.TrySerialize(typeof(Parcel), parcel, out byte[]? generatedParcel).ShouldBeTrue();
        generatedParcel.ShouldBe(wire);
        context.TryDeserialize(typeof(Parcel), wire, out object? generatedParcelObj).ShouldBeTrue();
        generatedParcelObj.ShouldBeOfType<Parcel>().Shipping.ShouldBeOfType<Express>().Days.ShouldBe(2);
        ReflectionFastWrite.TrySerializeToBytes(parcel, typeof(Parcel), options, null, out byte[]? fastParcelBytes).ShouldBeTrue();
        fastParcelBytes.ShouldBe(wire);
        ReflectionFastRead.TryDeserializeSpan(wire, typeof(Parcel), options, null, out object? fastParcel).ShouldBeTrue();
        fastParcel.ShouldBeOfType<Parcel>().Shipping.ShouldBeOfType<Express>().Days.ShouldBe(2);
        ReflectionFastWrite.TryGetStreamingCollectionPlan(
            new Delivery[] { new Express() }, typeof(Delivery[]), "Parcels", "", options, null, out _).ShouldBeTrue();
        S.Deserialize<Parcel>(wire, context)!.Shipping.ShouldBeOfType<Express>().Days.ShouldBe(2);
        S.Deserialize<Parcel>(wire, options)!.Shipping.ShouldBeOfType<Express>().Days.ShouldBe(2);

        var plain = new Stamp { Code = 17 };
        context.TrySerialize(typeof(Stamp), plain, out var generated).ShouldBeTrue();
        context.TryDeserialize(typeof(Stamp), generated, out var parsed).ShouldBeTrue();
        parsed.ShouldBeOfType<Stamp>().Code.ShouldBe(17);
        ReflectionFastWrite.TrySerializeToBytes(plain, typeof(Stamp), options, null, out var reflected).ShouldBeTrue();
        ReflectionFastRead.TryDeserializeSpan(reflected, typeof(Stamp), options, null, out var copy).ShouldBeTrue();
        copy.ShouldBeOfType<Stamp>().Code.ShouldBe(17);
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Default_discriminator_is_already_reserved_on_both_contracts(bool onBase)
    {
        var mapped = new XmlPropertyInfo("type", typeof(string), _ => "mapped", (_, _) => { }, XmlMemberKind.Attribute, Stx);
        var parent = new XmlTypeInfo(typeof(Delivery), "Delivery", () => new Delivery(), onBase ? [mapped] : []);
        var child = new XmlTypeInfo(typeof(Express), "Express", () => new Express(), onBase ? [] : [mapped]);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => parent.WithDerivedTypes([new("express", child)]));
    }

    [Test]
    public void Options_are_validated_copied_and_frozen()
    {
        var options = Options();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => options.UseXsiTypeDiscriminator = true);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => options.TypeDiscriminatorAttribute = new("kind", Xsi));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => options.TypeDiscriminatorAttribute = new("xmlns"));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => options.TypeDiscriminatorAttribute = new("kind", "urn:a b"));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => options.TypeDiscriminatorAttribute = new("bad:name"));
        var copy = new XmlSerializerOptions(options);
        options.TypeDiscriminatorAttribute = null;
        options.UseXsiTypeDiscriminator = true;
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => options.TypeDiscriminatorAttribute = new("kind"));
        copy.TypeDiscriminatorAttribute.ShouldBe(new XmlExpandedName("kind", Ns));
        copy.MakeReadOnly();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => copy.TypeDiscriminatorAttribute = null);
    }
    [TestCase("<NoteBox xmlns:p='urn:shape' xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance'><Note xsi:nil='true' p:kind='circle'/></NoteBox>")]
    [TestCase("<NoteBox xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance'><Note xsi:nil='true' xsi:type='circle'/></NoteBox>")]
    [TestCase("<NoteBox xmlns:p='urn:shape' xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true' p:kind='circle'/>")]
    [TestCase("<NoteBox xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true' xsi:type='circle'/>")]
    public async Task Rejects_nil_discriminator_on_fast_path_models_under_skip(string xml)
    {
        var options = new XmlSerializerOptions
        {
            TypeDiscriminatorAttribute = new("kind", Ns),
            UnmappedMemberHandling = XmlUnmappedMemberHandling.Skip
        };
        var context = new AuxiliaryFastContext(new XmlSerializerOptions(options));
        byte[] utf8 = Encoding.UTF8.GetBytes(xml);

        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<NoteBox>(xml, options));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<NoteBox>(utf8, options));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<NoteBox>(utf8, context));
        using (var coreReader = options.CreateReader(new StringReader(xml)))
        {
            coreReader.MoveToContent();
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<NoteBox>(coreReader, context));
        }
        using var stream = new MemoryStream(utf8);
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => S.DeserializeAsync<NoteBox>(stream, options).AsTask());
        stream.Position = 0;
        var pipe = PipeReader.Create(stream, new StreamPipeReaderOptions(leaveOpen: true));
        try { await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => S.DeserializeAsync<NoteBox>(pipe, context).AsTask()); }
        finally { await pipe.CompleteAsync(); }
    }
    [TestCase("<String xmlns:p='urn:shape' xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true' p:kind='circle'/>")]
    [TestCase("<String xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true' xsi:type='circle'/>")]
    public async Task Rejects_nil_discriminator_on_async_scalar_stream_under_skip(string xml)
    {
        var options = new XmlSerializerOptions
        {
            TypeDiscriminatorAttribute = new("kind", Ns),
            UnmappedMemberHandling = XmlUnmappedMemberHandling.Skip
        };
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => S.DeserializeAsync<string>(stream, options).AsTask());
    }
    [TestCase("<NullableUnionSample xmlns:p='urn:shape' xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true' p:kind='circle'/>")]
    [TestCase("<NullableUnionSample xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true' xsi:type='circle'/>")]
    public void Rejects_nil_discriminator_on_union_under_skip(string xml)
    {
        var options = new XmlSerializerOptions
        {
            TypeDiscriminatorAttribute = new("kind", Ns),
            UnmappedMemberHandling = XmlUnmappedMemberHandling.Skip
        };
        var unionInfo = NullableUnionSample.CreateUnionTypeInfo();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(xml, options, unionInfo));
    }

    [Test]
    public async Task Nullable_struct_property_roundtrips_with_custom_discriminator_on_stream_and_pipe()
    {
        var gridInfo = new XmlTypeInfo(
            typeof(GridPoint),
            "GridPoint",
            static () => default(GridPoint),
            [
                new XmlPropertyInfo("X", typeof(int), static o => ((GridPoint)o).X, static (o, v) => { }, XmlMemberKind.Element),
                new XmlPropertyInfo("Y", typeof(int), static o => ((GridPoint)o).Y, static (o, v) => { }, XmlMemberKind.Element)
            ]);
        var envInfo = new XmlTypeInfo(
            typeof(PinEnvelope),
            "PinEnvelope",
            static () => new PinEnvelope(),
            [
                new XmlPropertyInfo("Location", typeof(GridPoint?), static o => ((PinEnvelope)o).Location, static (o, v) => ((PinEnvelope)o).Location = (GridPoint?)v, XmlMemberKind.Element)
            ]);
        var resolver = new ExplicitStructResolver(gridInfo, envInfo);
        var options = new XmlSerializerOptions
        {
            TypeDiscriminatorAttribute = new("kind", Ns),
            TypeInfoResolver = resolver
        };
        var value = new PinEnvelope { Location = new GridPoint { X = 3, Y = 7 } };
        byte[] wire = S.SerializeToUtf8Bytes(value, options);

        var syncCopy = S.Deserialize<PinEnvelope>(wire, options);
        (syncCopy?.Location).ShouldNotBeNull();

        using var stream = new MemoryStream(wire);
        var streamCopy = await S.DeserializeAsync<PinEnvelope>(stream, options);
        (streamCopy?.Location).ShouldNotBeNull();

        stream.Position = 0;
        var pipe = PipeReader.Create(stream, new StreamPipeReaderOptions(leaveOpen: true));
        try
        {
            var pipeCopy = await S.DeserializeAsync<PinEnvelope>(pipe, options);
            (pipeCopy?.Location).ShouldNotBeNull();
        }
        finally { await pipe.CompleteAsync(); }
    }

    private sealed class ExplicitStructResolver(XmlTypeInfo gridInfo, XmlTypeInfo envInfo) : IXmlTypeInfoResolver
    {
        public XmlTypeInfo? GetTypeInfo(Type type)
        {
            if (type == typeof(GridPoint)) return gridInfo;
            if (type == typeof(PinEnvelope)) return envInfo;
            return null;
        }
    }
}
