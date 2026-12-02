using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

// Nullable scalar members mixed with a non-nullable member.
public class NilScalarModel
{
    [XmlElement("Name")] public string? Name { get; set; }
    [XmlElement("Count")] public int? Count { get; set; }
    [XmlElement("Ratio")] public double? Ratio { get; set; }
    [XmlElement("Label")] public string Label { get; set; } = "";
}

// A leaf with nullable scalar members (mirrors the #279 large-model leaf).
public class NilLeaf
{
    [XmlElement("Text")] public string? Text { get; set; }
    [XmlElement("Value")] public double? Value { get; set; }
}

// A nested object that can be null.
public class NilNestedModel
{
    [XmlElement("Child")] public NilLeaf? Child { get; set; }
    [XmlElement("Name")] public string? Name { get; set; }
}

// A nullable collection, plus a collection whose items carry nullable members.
public class NilCollectionModel
{
    [XmlElement("Items")] public List<NilLeaf>? Items { get; set; }
    [XmlElement("Name")] public string? Name { get; set; }
}

// Tracks object initialization and property assignment for the exactly-once check.
public static class NilInitTracker
{
    public static int Ctor;
    public static int Set;
}

public class NilInitModel
{
    private string? _value;
    public NilInitModel() => NilInitTracker.Ctor++;
    [XmlElement("Value")] public string? Value
    {
        get => _value;
        set
        {
            _value = value;
            NilInitTracker.Set++;
        }
    }
}

[XmlSerializable(typeof(NilScalarModel))]
[XmlSerializable(typeof(NilLeaf))]
[XmlSerializable(typeof(NilNestedModel))]
[XmlSerializable(typeof(NilCollectionModel))]
[XmlSerializable(typeof(NilInitModel))]
public partial class NilContext : XmlSerializerContext;

public sealed class FastPathNilTests
{
    private static readonly XmlSerializerOptions Options = new();
    private static readonly NilContext Context = new();

    [Fact]
    public void ScalarNullSerialize_IsByteIdenticalToReflection()
    {
        var m = new NilScalarModel { Name = null, Count = null, Ratio = null, Label = "keep" };
        Assert.Equal(S.SerializeToUtf8Bytes(m, Options), S.SerializeToUtf8Bytes(m, Context));
    }

    [Fact]
    public void ScalarNullDeserialize_MatchesReflection()
    {
        var m = new NilScalarModel { Name = "n", Count = 3, Ratio = 1.5, Label = "l" };
        var xml = S.SerializeToUtf8Bytes(m, Options);
        var fast = S.Deserialize<NilScalarModel>(xml, Context)!;
        var reflection = S.Deserialize<NilScalarModel>(new MemoryStream(xml), Options)!;
        Assert.Equal(reflection.Name, fast.Name);
        Assert.Equal(reflection.Count, fast.Count);
        Assert.Equal(reflection.Ratio, fast.Ratio);
        Assert.Equal(reflection.Label, fast.Label);
    }

    [Fact]
    public void ScalarNullDeserialize_MatchesReflection_AllNull()
    {
        var m = new NilScalarModel { Name = null, Count = null, Ratio = null, Label = "l" };
        var xml = S.SerializeToUtf8Bytes(m, Options);
        var fast = S.Deserialize<NilScalarModel>(xml, Context)!;
        var reflection = S.Deserialize<NilScalarModel>(new MemoryStream(xml), Options)!;
        Assert.Equal(reflection.Name, fast.Name);
        Assert.Equal(reflection.Count, fast.Count);
        Assert.Equal(reflection.Ratio, fast.Ratio);
        Assert.Equal(reflection.Label, fast.Label);
    }

    [Fact]
    public void NestedNullSerialize_IsByteIdenticalToReflection()
    {
        var m = new NilNestedModel { Child = null, Name = null };
        Assert.Equal(S.SerializeToUtf8Bytes(m, Options), S.SerializeToUtf8Bytes(m, Context));
        var m2 = new NilNestedModel { Child = new NilLeaf { Text = "t", Value = 2.0 }, Name = "x" };
        Assert.Equal(S.SerializeToUtf8Bytes(m2, Options), S.SerializeToUtf8Bytes(m2, Context));
    }

    [Fact]
    public void NestedNullDeserialize_MatchesReflection()
    {
        var m = new NilNestedModel { Child = null, Name = "x" };
        var xml = S.SerializeToUtf8Bytes(m, Options);
        var fast = S.Deserialize<NilNestedModel>(xml, Context)!;
        var reflection = S.Deserialize<NilNestedModel>(new MemoryStream(xml), Options)!;
        Assert.Equal(reflection.Child is null, fast.Child is null);
        Assert.Equal(reflection.Name, fast.Name);
        if (reflection.Child is not null && fast.Child is not null)
        {
            Assert.Equal(reflection.Child.Text, fast.Child.Text);
            Assert.Equal(reflection.Child.Value, fast.Child.Value);
        }
    }

    [Fact]
    public void CollectionNullDeserialize_MatchesReflection()
    {
        var m = new NilCollectionModel { Items = null, Name = null };
        var xml = S.SerializeToUtf8Bytes(m, Options);
        var fast = S.Deserialize<NilCollectionModel>(xml, Context)!;
        var reflection = S.Deserialize<NilCollectionModel>(new MemoryStream(xml), Options)!;
        Assert.Equal(reflection.Items is null, fast.Items is null);
        Assert.Equal(reflection.Name, fast.Name);
    }

    [Fact]
    public void CollectionWithNullableLeavesDeserialize_MatchesReflection()
    {
        // The #279 large-model case: a collection whose item type contains nullable members.
        var m = new NilCollectionModel
        {
            Items = new List<NilLeaf>
            {
                new NilLeaf { Text = null, Value = null },
                new NilLeaf { Text = "a", Value = 1.0 },
                new NilLeaf { Text = null, Value = 2.5 },
            },
            Name = "root",
        };
        var xml = S.SerializeToUtf8Bytes(m, Options);
        var fast = S.Deserialize<NilCollectionModel>(xml, Context)!;
        var reflection = S.Deserialize<NilCollectionModel>(new MemoryStream(xml), Options)!;
        Assert.Equal(reflection.Items?.Count, fast.Items?.Count);
        for (int i = 0; i < reflection.Items!.Count; i++)
        {
            Assert.Equal(reflection.Items[i].Text, fast.Items![i].Text);
            Assert.Equal(reflection.Items[i].Value, fast.Items![i].Value);
        }
    }

    [Fact]
    public void CollectionWithNullableLeavesSerialize_IsByteIdenticalToReflection()
    {
        var m = new NilCollectionModel
        {
            Items = new List<NilLeaf>
            {
                new NilLeaf { Text = null, Value = null },
                new NilLeaf { Text = "a", Value = 1.0 },
            },
            Name = null,
        };
        Assert.Equal(S.SerializeToUtf8Bytes(m, Options), S.SerializeToUtf8Bytes(m, Context));
    }

    [Fact]
    public void DispatchAssertions_NilModelsUseFastPath()
    {
        var m = new NilScalarModel { Name = null, Count = null, Ratio = null, Label = "l" };
        Assert.True(Context.TrySerialize(typeof(NilScalarModel), m, out var b));
        Assert.True(Context.TryDeserialize(typeof(NilScalarModel), b!, out _));

        var c = new NilCollectionModel
        {
            Items = new List<NilLeaf> { new NilLeaf { Text = null, Value = null } },
            Name = null,
        };
        Assert.True(Context.TrySerialize(typeof(NilCollectionModel), c, out var cb));
        Assert.True(Context.TryDeserialize(typeof(NilCollectionModel), cb!, out _));

        var n = new NilNestedModel { Child = null, Name = null };
        Assert.True(Context.TrySerialize(typeof(NilNestedModel), n, out var nb));
        Assert.True(Context.TryDeserialize(typeof(NilNestedModel), nb!, out _));
    }

    [Fact]
    public void NilDeserialize_InitializesObjectExactlyOnce()
    {
        var m = new NilInitModel { Value = null };
        var xml = S.SerializeToUtf8Bytes(m, Options);
        NilInitTracker.Ctor = 0;
        NilInitTracker.Set = 0;
        var fast = S.Deserialize<NilInitModel>(xml, Context)!;
        // The fast path handles the nil element, so no reflection fallback: the object is created exactly once
        // and its property is assigned exactly once.
        Assert.Equal(1, NilInitTracker.Ctor);
        Assert.Equal(1, NilInitTracker.Set);
        Assert.Null(fast.Value);
    }

    [Fact]
    public void NonSelfClosingNilWithWhitespace_Deserialize_MatchesReflection()
    {
        // A nil element that is not self-closing (whitespace content) is not handled by the fast path; it falls
        // back to reflection, which accepts whitespace nil content and produces a null member. Both paths agree.
        var bytes = Encoding.UTF8.GetBytes(
            "<NilInitModel><Value xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\">   </Value></NilInitModel>");
        var fast = S.Deserialize<NilInitModel>(bytes, Context)!;
        var reflection = S.Deserialize<NilInitModel>(new MemoryStream(bytes), Options)!;
        Assert.Null(fast.Value);
        Assert.Null(reflection.Value);
    }

    [Fact]
    public void NilWithCustomPrefixBoundToXsi_Deserialize_MatchesReflection()
    {
        // Nil recognition follows XML namespace semantics, not a literal \"xsi\" prefix: a custom prefix bound to
        // the xsi namespace must be recognized by both the fast path and the reflection reader.
        var bytes = Encoding.UTF8.GetBytes(
            "<NilInitModel xmlns:inst=\"http://www.w3.org/2001/XMLSchema-instance\"><Value inst:nil=\"true\"/></NilInitModel>");
        var fast = S.Deserialize<NilInitModel>(bytes, Context)!;
        var reflection = S.Deserialize<NilInitModel>(new MemoryStream(bytes), Options)!;
        Assert.Null(fast.Value);
        Assert.Null(reflection.Value);
        Assert.True(Context.TryDeserialize(typeof(NilInitModel), bytes, out _));
    }
}
