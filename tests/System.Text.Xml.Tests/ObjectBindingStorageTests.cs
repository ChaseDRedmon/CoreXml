using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class ObjectBindingStorageTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(63)]
    [InlineData(64)]
    [InlineData(65)]
    [InlineData(129)]
    [InlineData(130)]
    public void Presence_is_independent_across_mask_boundaries(int count)
    {
        var members = Enumerable.Range(0, count).Select(i => new XmlPropertyInfo(
            $"M{i}", typeof(int), o => ((Wide)o).Values[i], (o, v) => ((Wide)o).Values[i] = (int)v!,
            isRequired: true)).ToArray();
        var info = new XmlTypeInfo<Wide>("R", () => new(), members);
        var options = new XmlSerializerOptions();
        string[] parts = Enumerable.Range(0, count).Select(i => $"<M{i}>{i + 1}</M{i}>").ToArray();
        var wire = "<R>" + string.Concat(parts.Reverse()) + "</R>";
        var item = XmlSerializer.Deserialize<Wide>(wire, options, info)!;
        Assert.Equal(Enumerable.Range(1, count), item.Values.Take(count));
        foreach (int i in new[] { 0, 63, 64, 127, 128, count - 1 }.Distinct().Where(i => i < count))
        {
            string missing = wire.Replace(parts[i], "", StringComparison.Ordinal);
            string duplicate = wire.Replace("</R>", parts[i] + "</R>", StringComparison.Ordinal);
            Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<Wide>(missing, options, info));
            Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<Wide>(duplicate, options, info));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Interleaved_unwrapped_members_finish_in_first_seen_order(bool generated)
    {
        const string wire = "<R><B>1</B><A>2</A><C>3</C><B>4</B><A>5</A><C>6</C><D>7</D></R>";
        var item = generated
            ? XmlSerializer.Deserialize<BindingOrderSample>(wire, BindingStorageContext.Default)!
            : XmlSerializer.Deserialize<BindingOrderSample>(wire)!;
        Assert.Equal(new[] { 1, 4 }, item.B);
        Assert.Equal(new[] { 2, 5 }, item.A);
        Assert.Equal(new[] { 3, 6 }, item.C);
        Assert.Equal(7, item.D);
        Assert.Equal("DBAC", item.Assignments);
    }

    private sealed class Wide
    {
        internal int[] Values { get; } = new int[130];
    }
}

[XmlRoot("R")]
public sealed class BindingOrderSample
{
    internal string Assignments { get; private set; } = "";

    [XmlElement("A", IsUnwrapped = true)]
    public int[]? A { get; set { Assignments += "A"; field = value; } }

    [XmlRequired, XmlElement("B", IsUnwrapped = true)]
    public List<int>? B { get; set { Assignments += "B"; field = value; } }

    [XmlElement("C", IsUnwrapped = true)]
    public List<int>? C { get; set { Assignments += "C"; field = value; } }

    [XmlElement("D")]
    public int D { get; set { Assignments += "D"; field = value; } }
}

[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(BindingOrderSample))]
public partial class BindingStorageContext : XmlSerializerContext;
