using System.IO.Pipelines;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Internal;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml.Linq;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests.CustomPolymorphism;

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
        Assert.NotNull(copy);
        Assert.Equal("ordinary", copy.Kind);
        Assert.Equal(4, Assert.IsType<Circle>(copy.Featured).Radius);
        Assert.Equal("item", Assert.IsType<Circle>(copy.Items[0]).Label);
        Assert.Null(copy.Items[1]);
        Assert.Equal(6, Assert.IsType<Circle>(copy.Index["a"]).Radius);
        Assert.Equal("post", Assert.IsType<Delivery>(copy.Shipping).Method);
    }

    [Fact]
    public async Task Same_expanded_names_and_values_across_metadata_buffered_stream_and_pipe()
    {
        var options = Options();
        var context = new DrawingContext(new XmlSerializerOptions(options));
        Drawing model = Model();
        byte[] wire = S.SerializeToUtf8Bytes(model, options);
        Assert.Equal(wire, S.SerializeToUtf8Bytes(model, context));
        XElement root = XElement.Parse(Encoding.UTF8.GetString(wire));
        XName kind = XName.Get("kind", Ns);
        Assert.Equal("ordinary", root.Attribute(kind)?.Value);
        Assert.Equal("circle", root.Element("Featured")!.Attribute(kind)?.Value);
        Assert.Equal("circle", root.Element("Items")!.Elements().First().Attribute(kind)?.Value);
        Assert.Null(root.Element("Items")!.Elements().Last().Attribute(kind));
        Assert.Equal("circle", Assert.Single(root.Descendants("Value")).Attribute(kind)?.Value);
        Assert.Null(root.Element("Shipping")!.Attribute(kind));
        Assert.Empty(root.DescendantsAndSelf().Attributes(XName.Get("type", Xsi)));
        Assert.Empty(root.DescendantsAndSelf().Attributes(XName.Get("type", Stx)));
        Check(S.Deserialize<Drawing>(wire, options));
        Check(S.Deserialize<Drawing>(wire, context));

        foreach (bool generated in new[] { false, true })
        {
            using var stream = new MemoryStream();
            if (generated) await S.SerializeAsync(stream, model, context);
            else await S.SerializeAsync(stream, model, options);
            Assert.Equal(wire, stream.ToArray());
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

    [Theory]
    [InlineData("kind", "")]
    [InlineData("type", Stx)]
    [InlineData("kind", Ns)]
    public void Attribute_controls_both_root_and_nested_contracts(string local, string ns)
    {
        var options = new XmlSerializerOptions { TypeDiscriminatorAttribute = new(local, ns) };
        var context = new DrawingContext(new XmlSerializerOptions(options));
        Shape original = new Circle { Radius = 17 };
        string xml = S.Serialize(original, options);
        Assert.Equal(xml, S.Serialize(original, context));
        Assert.Equal("circle", XElement.Parse(xml).Attribute(XName.Get(local, ns))?.Value);
        Assert.Equal(17, Assert.IsType<Circle>(S.Deserialize<Shape>(xml, context)).Radius);
        string nested = S.Serialize(new Drawing { Featured = original, Shipping = new Express { Days = 2 } }, context);
        Assert.Equal("circle", XElement.Parse(nested).Element("Featured")!.Attribute(XName.Get(local, ns))?.Value);
        Assert.Equal(2, Assert.IsType<Express>(S.Deserialize<Drawing>(nested, options)!.Shipping).Days);
    }

    [Fact]
    public async Task Prefix_is_not_a_token_and_default_scope_does_not_change()
    {
        const string input = "<Drawing xmlns:p='urn:shape'><Featured p:kind='circle'><Radius>9</Radius></Featured></Drawing>";
        var options = Options();
        var context = new DrawingContext(new XmlSerializerOptions(options));
        Assert.Equal(9, Assert.IsType<Circle>(S.Deserialize<Drawing>(input, options)!.Featured).Radius);
        using var bytes = new MemoryStream(Encoding.UTF8.GetBytes(input));
        Assert.Equal(9, Assert.IsType<Circle>((await S.DeserializeAsync<Drawing>(bytes, context))!.Featured).Radius);
        Assert.Throws<NotSupportedException>(() => S.Serialize(Model()));
        Shape circle = new Circle();
        Assert.Equal("circle", XElement.Parse(S.Serialize(circle)).Attribute(XName.Get("type", Stx))?.Value);
    }

    [Theory]
    [InlineData("<Featured p:kind='unknown'/>")]
    [InlineData("<Featured p:kind='Circle'/>")]
    [InlineData("<Featured p:kind='p:circle'/>")]
    [InlineData("<Featured kind='circle'/>")]
    [InlineData("<Featured/>")]
    [InlineData("<Featured p:kind='circle' xsi:nil='true'/>")]
    [InlineData("<Featured xsi:type='circle' xsi:nil='true'/>")]
    [InlineData("<Featured p:kind='circle' xsi:type='circle'/>")]
    [InlineData("<Featured p:kind='circle' stx:type='unknown'/>")]
    [InlineData("<Items><Item p:kind='unknown'/></Items>")]
    [InlineData("<Index><Entry key='a'><Value p:kind='unknown'/></Entry></Index>")]
    [InlineData("<Shipping p:kind='unknown'/>")]
    [InlineData("<Shipping xsi:type='express'/>")]
    public async Task Rejects_unknown_missing_or_conflicting_tokens(string child)
    {
        var xml = $"<Drawing xmlns:p='{Ns}' xmlns:xsi='{Xsi}' xmlns:stx='{Stx}'>{child}</Drawing>";
        var options = Options();
        options.UnmappedMemberHandling = XmlUnmappedMemberHandling.Skip; // The discriminator itself must reject these inputs.
        var context = new DrawingContext(new XmlSerializerOptions(options));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<Drawing>(xml, options));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<Drawing>(xml, context));
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        await Assert.ThrowsAsync<XmlProcessingException>(() => S.DeserializeAsync<Drawing>(input, options).AsTask());
        input.Position = 0;
        var reader = PipeReader.Create(input, new StreamPipeReaderOptions(leaveOpen: true));
        try { await Assert.ThrowsAsync<XmlProcessingException>(() => S.DeserializeAsync<Drawing>(reader, context).AsTask()); }
        finally { await reader.CompleteAsync(); }
    }

    [Fact]
    public async Task Rejects_unregistered_runtime_types_collisions_and_excessive_depth()
    {
        var options = Options();
        var context = new DrawingContext(new XmlSerializerOptions(options));
        var bad = new Drawing { Featured = new Unregistered() };
        Assert.Throws<NotSupportedException>(() => S.Serialize(bad, options));
        Assert.Throws<NotSupportedException>(() => S.Serialize(bad, context));
        using var sink = new MemoryStream();
        await Assert.ThrowsAsync<NotSupportedException>(() => S.SerializeAsync(sink, bad, context));
        Clash collision = new ClashChild();
        Assert.Throws<ArgumentException>(() => S.Serialize(collision, options));
        Assert.Throws<ArgumentException>(() => S.Serialize(collision, context));
        var shallow = new XmlSerializerOptions(options) { MaxDepth = 1 };
        var shallowContext = new DrawingContext(new XmlSerializerOptions(shallow));
        byte[] wire = S.SerializeToUtf8Bytes(Model(), options);
        Assert.Throws<XmlProcessingException>(() => S.Serialize(Model(), shallow));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<Drawing>(wire, shallowContext));
        using var bytes = new MemoryStream(wire);
        await Assert.ThrowsAsync<XmlProcessingException>(() => S.DeserializeAsync<Drawing>(bytes, shallow).AsTask());
    }

    [Fact]
    public void Polymorphic_children_use_metadata_while_an_ordinary_sibling_keeps_both_fast_paths()
    {
        // Do not let Disallow, a dictionary, or an abstract member force this dispatch result.
        var options = new XmlSerializerOptions { TypeDiscriminatorAttribute = new("kind", Ns) };
        var context = new DrawingContext(new XmlSerializerOptions(options));
        var parcel = new Parcel { Shipping = new Express { Days = 2 } };
        byte[] wire = S.SerializeToUtf8Bytes(parcel, options);
        Assert.Equal("express", XElement.Parse(Encoding.UTF8.GetString(wire)).Element("Shipping")!.Attribute(XName.Get("kind", Ns))?.Value);
        Assert.False(context.TrySerialize(typeof(Parcel), parcel, out _));
        Assert.False(context.TryDeserialize(typeof(Parcel), wire, out _));
        Assert.False(ReflectionFastWrite.TrySerializeToBytes(parcel, typeof(Parcel), options, null, out _));
        Assert.False(ReflectionFastRead.TryDeserializeSpan(wire, typeof(Parcel), options, null, out _));
        Assert.False(ReflectionFastWrite.TryGetStreamingCollectionPlan(
            new Delivery[] { new Express() }, typeof(Delivery[]), "Parcels", "", options, null, out _));
        Assert.Equal(2, Assert.IsType<Express>(S.Deserialize<Parcel>(wire, context)!.Shipping).Days);
        Assert.Equal(2, Assert.IsType<Express>(S.Deserialize<Parcel>(wire, options)!.Shipping).Days);

        var plain = new Stamp { Code = 17 };
        Assert.True(context.TrySerialize(typeof(Stamp), plain, out var generated));
        Assert.True(context.TryDeserialize(typeof(Stamp), generated, out var parsed));
        Assert.Equal(17, Assert.IsType<Stamp>(parsed).Code);
        Assert.True(ReflectionFastWrite.TrySerializeToBytes(plain, typeof(Stamp), options, null, out var reflected));
        Assert.True(ReflectionFastRead.TryDeserializeSpan(reflected, typeof(Stamp), options, null, out var copy));
        Assert.Equal(17, Assert.IsType<Stamp>(copy).Code);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Default_discriminator_is_already_reserved_on_both_contracts(bool onBase)
    {
        var mapped = new XmlPropertyInfo("type", typeof(string), _ => "mapped", (_, _) => { }, XmlMemberKind.Attribute, Stx);
        var parent = new XmlTypeInfo(typeof(Delivery), "Delivery", () => new Delivery(), onBase ? [mapped] : []);
        var child = new XmlTypeInfo(typeof(Express), "Express", () => new Express(), onBase ? [] : [mapped]);
        Assert.Throws<ArgumentException>(() => parent.WithDerivedTypes([new("express", child)]));
    }

    [Fact]
    public void Options_are_validated_copied_and_frozen()
    {
        var options = Options();
        Assert.Throws<InvalidOperationException>(() => options.UseXsiTypeDiscriminator = true);
        Assert.Throws<ArgumentException>(() => options.TypeDiscriminatorAttribute = new("kind", Xsi));
        Assert.Throws<ArgumentException>(() => options.TypeDiscriminatorAttribute = new("xmlns"));
        Assert.Throws<ArgumentException>(() => options.TypeDiscriminatorAttribute = new("kind", "urn:a b"));
        Assert.Throws<XmlProcessingException>(() => options.TypeDiscriminatorAttribute = new("bad:name"));
        var copy = new XmlSerializerOptions(options);
        options.TypeDiscriminatorAttribute = null;
        options.UseXsiTypeDiscriminator = true;
        Assert.Throws<InvalidOperationException>(() => options.TypeDiscriminatorAttribute = new("kind"));
        Assert.Equal(new XmlExpandedName("kind", Ns), copy.TypeDiscriminatorAttribute);
        copy.MakeReadOnly();
        Assert.Throws<InvalidOperationException>(() => copy.TypeDiscriminatorAttribute = null);
    }
}
