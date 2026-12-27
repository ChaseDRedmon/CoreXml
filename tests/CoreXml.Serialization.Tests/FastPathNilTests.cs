using System.Collections.Generic;
using System.IO;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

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

// Two nullable string members, to test that a self-closing nil element's prefix declaration does not leak
// into subsequent siblings.
public class NilLeakModel
{
    [XmlElement("First")] public string? First { get; set; }
    [XmlElement("Second")] public string? Second { get; set; }
}

// A nullable string element that carries a non-model attribute whose value can contain nil-like text, to
// test that the reader never matches the nil attribute inside a quoted attribute value.
public class NilAttrModel
{
    [XmlElement("Value")] public string? Value { get; set; }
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
[XmlSerializable(typeof(NilLeakModel))]
[XmlSerializable(typeof(NilAttrModel))]
public partial class NilContext : XmlSerializerContext;

public sealed class FastPathNilTests
{
    private static readonly XmlSerializerOptions Options = new();
    private static readonly NilContext Context = new();

    [Test]
    public void ScalarNullSerialize_IsByteIdenticalToReflection()
    {
        var m = new NilScalarModel { Name = null, Count = null, Ratio = null, Label = "keep" };
        S.SerializeToUtf8Bytes(m, Context).ShouldBe(S.SerializeToUtf8Bytes(m, Options));
    }

    [Test]
    public void ScalarNullDeserialize_MatchesReflection()
    {
        var m = new NilScalarModel { Name = "n", Count = 3, Ratio = 1.5, Label = "l" };
        var xml = S.SerializeToUtf8Bytes(m, Options);
        var fast = S.Deserialize<NilScalarModel>(xml, Context)!;
        var reflection = S.Deserialize<NilScalarModel>(new MemoryStream(xml), Options)!;
        fast.Name.ShouldBe(reflection.Name);
        fast.Count.ShouldBe(reflection.Count);
        fast.Ratio.ShouldBe(reflection.Ratio);
        fast.Label.ShouldBe(reflection.Label);
    }

    [Test]
    public void ScalarNullDeserialize_MatchesReflection_AllNull()
    {
        var m = new NilScalarModel { Name = null, Count = null, Ratio = null, Label = "l" };
        var xml = S.SerializeToUtf8Bytes(m, Options);
        var fast = S.Deserialize<NilScalarModel>(xml, Context)!;
        var reflection = S.Deserialize<NilScalarModel>(new MemoryStream(xml), Options)!;
        fast.Name.ShouldBe(reflection.Name);
        fast.Count.ShouldBe(reflection.Count);
        fast.Ratio.ShouldBe(reflection.Ratio);
        fast.Label.ShouldBe(reflection.Label);
    }

    [Test]
    public void NestedNullSerialize_IsByteIdenticalToReflection()
    {
        var m = new NilNestedModel { Child = null, Name = null };
        S.SerializeToUtf8Bytes(m, Context).ShouldBe(S.SerializeToUtf8Bytes(m, Options));
        var m2 = new NilNestedModel { Child = new NilLeaf { Text = "t", Value = 2.0 }, Name = "x" };
        S.SerializeToUtf8Bytes(m2, Context).ShouldBe(S.SerializeToUtf8Bytes(m2, Options));
    }

    [Test]
    public void NestedNullDeserialize_MatchesReflection()
    {
        var m = new NilNestedModel { Child = null, Name = "x" };
        var xml = S.SerializeToUtf8Bytes(m, Options);
        var fast = S.Deserialize<NilNestedModel>(xml, Context)!;
        var reflection = S.Deserialize<NilNestedModel>(new MemoryStream(xml), Options)!;
        (fast.Child is null).ShouldBe(reflection.Child is null);
        fast.Name.ShouldBe(reflection.Name);
        if (reflection.Child is not null && fast.Child is not null)
        {
            fast.Child.Text.ShouldBe(reflection.Child.Text);
            fast.Child.Value.ShouldBe(reflection.Child.Value);
        }
    }

    [Test]
    public void CollectionNullDeserialize_MatchesReflection()
    {
        var m = new NilCollectionModel { Items = null, Name = null };
        var xml = S.SerializeToUtf8Bytes(m, Options);
        var fast = S.Deserialize<NilCollectionModel>(xml, Context)!;
        var reflection = S.Deserialize<NilCollectionModel>(new MemoryStream(xml), Options)!;
        (fast.Items is null).ShouldBe(reflection.Items is null);
        fast.Name.ShouldBe(reflection.Name);
    }

    [Test]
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
        (fast.Items?.Count).ShouldBe(reflection.Items?.Count);
        for (int i = 0; i < reflection.Items!.Count; i++)
        {
            fast.Items![i].Text.ShouldBe(reflection.Items[i].Text);
            fast.Items![i].Value.ShouldBe(reflection.Items[i].Value);
        }
    }

    [Test]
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
        S.SerializeToUtf8Bytes(m, Context).ShouldBe(S.SerializeToUtf8Bytes(m, Options));
    }

    [Test]
    public void DispatchAssertions_NilModelsUseFastPath()
    {
        var m = new NilScalarModel { Name = null, Count = null, Ratio = null, Label = "l" };
        Context.TrySerialize(typeof(NilScalarModel), m, out var b).ShouldBeTrue();
        Context.TryDeserialize(typeof(NilScalarModel), b!, out _).ShouldBeTrue();

        var c = new NilCollectionModel
        {
            Items = new List<NilLeaf> { new NilLeaf { Text = null, Value = null } },
            Name = null,
        };
        Context.TrySerialize(typeof(NilCollectionModel), c, out var cb).ShouldBeTrue();
        Context.TryDeserialize(typeof(NilCollectionModel), cb!, out _).ShouldBeTrue();

        var n = new NilNestedModel { Child = null, Name = null };
        Context.TrySerialize(typeof(NilNestedModel), n, out var nb).ShouldBeTrue();
        Context.TryDeserialize(typeof(NilNestedModel), nb!, out _).ShouldBeTrue();
    }

    [Test]
    public void NilDeserialize_InitializesObjectExactlyOnce()
    {
        var m = new NilInitModel { Value = null };
        var xml = S.SerializeToUtf8Bytes(m, Options);
        NilInitTracker.Ctor = 0;
        NilInitTracker.Set = 0;
        var fast = S.Deserialize<NilInitModel>(xml, Context)!;
        // The fast path handles the nil element, so no reflection fallback: the object is created exactly once
        // and its property is assigned exactly once.
        NilInitTracker.Ctor.ShouldBe(1);
        NilInitTracker.Set.ShouldBe(1);
        fast.Value.ShouldBeNull();
    }

    [Test]
    public void NonSelfClosingNilWithWhitespace_Deserialize_MatchesReflection()
    {
        // A nil element that is not self-closing (whitespace content) is not handled by the fast path; it falls
        // back to reflection, which accepts whitespace nil content and produces a null member. Both paths agree.
        var bytes = Encoding.UTF8.GetBytes(
            "<NilInitModel><Value xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\">   </Value></NilInitModel>");
        var fast = S.Deserialize<NilInitModel>(bytes, Context)!;
        var reflection = S.Deserialize<NilInitModel>(new MemoryStream(bytes), Options)!;
        fast.Value.ShouldBeNull();
        reflection.Value.ShouldBeNull();
    }

    [Test]
    public void NilWithCustomPrefixBoundToXsi_Deserialize_MatchesReflection()
    {
        // Nil recognition follows XML namespace semantics, not a literal \"xsi\" prefix: a custom prefix bound to
        // the xsi namespace must be recognized by both the fast path and the reflection reader.
        var bytes = Encoding.UTF8.GetBytes(
            "<NilInitModel xmlns:inst=\"http://www.w3.org/2001/XMLSchema-instance\"><Value inst:nil=\"true\"/></NilInitModel>");
        var fast = S.Deserialize<NilInitModel>(bytes, Context)!;
        var reflection = S.Deserialize<NilInitModel>(new MemoryStream(bytes), Options)!;
        fast.Value.ShouldBeNull();
        reflection.Value.ShouldBeNull();
        Context.TryDeserialize(typeof(NilInitModel), bytes, out _).ShouldBeTrue();
    }

    [Test]
    public void NilSelfClosingPrefixDoesNotLeakToSibling_MatchesReflection()
    {
        // The first element rebinds the prefix to the xsi namespace and is nil; the second inherits the prefix
        // (bound to a non-xsi namespace) from the root, so it must NOT be treated as nil. A self-closing scope that
        // is not popped would leak the first element's xsi binding into the second.
        var bytes = Encoding.UTF8.GetBytes(
            "<NilLeakModel xmlns:inst=\"urn:other\">" +
            "<First xmlns:inst=\"http://www.w3.org/2001/XMLSchema-instance\" inst:nil=\"true\"/>" +
            "<Second inst:nil=\"true\"/>" +
            "</NilLeakModel>");
        var fast = S.Deserialize<NilLeakModel>(bytes, Context)!;
        var reflection = S.Deserialize<NilLeakModel>(new MemoryStream(bytes), Options)!;
        fast.First.ShouldBeNull();
        fast.Second.ShouldBe(reflection.Second);
        fast.Second.ShouldNotBeNull(); // Second is not nil in either path.
    }

    [Test]
    public void NilLikeTextInAttributeValue_IsNotTreatedAsNil_MatchesReflection()
    {
        // A nil-like attribute value inside a quoted attribute must not be recognized as an xsi:nil marker. The
        // embedded "xsi:nil" is preceded by whitespace so the reader lands on it while scanning the value.
        CheckNilLikeAttributeValue("<Value note='prefix xsi:nil=\"true\"'/>");
        CheckNilLikeAttributeValue("<Value note= 'prefix xsi:nil=\"true\"'/>");

        void CheckNilLikeAttributeValue(string element)
        {
            var bytes = Encoding.UTF8.GetBytes("<NilAttrModel xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\">" +
                element +
                "</NilAttrModel>");
            var fast = S.Deserialize<NilAttrModel>(bytes, Context)!;
            var reflection = S.Deserialize<NilAttrModel>(new MemoryStream(bytes), Options)!;
            // The nil-like text is inside a quoted attribute value, so Value is not nil; both paths must agree.
            fast.Value.ShouldBe(reflection.Value);
            fast.Value.ShouldNotBeNull();
        }
    }

    [Test]
    public void SelfClosingNilWithGreaterThanInAttributeValue_MatchesReflection()
    {
        // A '>' inside an attribute value must not be mistaken for the end of the tag, so the element is still
        // recognized as self-closing and read through the fast path.
        var bytes = Encoding.UTF8.GetBytes(
            "<NilInitModel xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\">" +
            "<Value note=\"a>b\" xsi:nil=\"true\"/>" +
            "</NilInitModel>");
        var fast = S.Deserialize<NilInitModel>(bytes, Context)!;
        var reflection = S.Deserialize<NilInitModel>(new MemoryStream(bytes), Options)!;
        fast.Value.ShouldBeNull();
        reflection.Value.ShouldBeNull();
        // The element must be recognized as self-closing by the fast path, not merely fall back to reflection.
        Context.TryDeserialize(typeof(NilInitModel), bytes, out _).ShouldBeTrue();
    }
}
