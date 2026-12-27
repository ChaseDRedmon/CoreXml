using System.Text;
using CoreXml;
using CoreXml.Serialization;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

public class StringTextModel
{
    [XmlText] public string Text { get; set; } = string.Empty;
}

public class NullableStringTextModel
{
    [XmlText] public string? Text { get; set; }
}

public class IntTextModel
{
    [XmlText] public int Value { get; set; }
}

public class NullableIntTextModel
{
    [XmlText] public int? Value { get; set; }
}

public class TextWithAttrModel
{
    [XmlAttribute("Id")] public string Id { get; set; } = string.Empty;
    [XmlText] public string Text { get; set; } = string.Empty;
}

public class NestedTextChild
{
    [XmlText] public int? Value { get; set; }
}

public class NestedTextParent
{
    [XmlElement("Child")] public NestedTextChild Child { get; set; } = new();
}

[XmlSerializable(typeof(StringTextModel))]
[XmlSerializable(typeof(NullableStringTextModel))]
[XmlSerializable(typeof(IntTextModel))]
[XmlSerializable(typeof(NullableIntTextModel))]
[XmlSerializable(typeof(TextWithAttrModel))]
[XmlSerializable(typeof(NestedTextChild))]
[XmlSerializable(typeof(NestedTextParent))]
public partial class TextContext : XmlSerializerContext;

public sealed class FastPathTextTests
{
    private static readonly XmlSerializerOptions Options = new();
    private static readonly TextContext Context = new();

    [Test]
    public void StringTextSerialize_IsByteIdenticalToReflection()
    {
        var m = new StringTextModel { Text = "hello & <world> >" };
        S.SerializeToUtf8Bytes(m, Context).ShouldBe(S.SerializeToUtf8Bytes(m, Options));
    }

    [Test]
    public void NullableStringTextSerialize_IsByteIdenticalToReflection()
    {
        var m = new NullableStringTextModel { Text = "some text" };
        S.SerializeToUtf8Bytes(m, Context).ShouldBe(S.SerializeToUtf8Bytes(m, Options));
    }

    [Test]
    public void IntTextSerialize_IsByteIdenticalToReflection()
    {
        var m = new IntTextModel { Value = 42 };
        S.SerializeToUtf8Bytes(m, Context).ShouldBe(S.SerializeToUtf8Bytes(m, Options));
    }

    [Test]
    public void NullableIntTextSerialize_IsByteIdenticalToReflection()
    {
        var m = new NullableIntTextModel { Value = 7 };
        S.SerializeToUtf8Bytes(m, Context).ShouldBe(S.SerializeToUtf8Bytes(m, Options));
    }

    [Test]
    public void NullableIntTextNullSerialize_IsByteIdenticalToReflection()
    {
        var m = new NullableIntTextModel { Value = null };
        S.SerializeToUtf8Bytes(m, Context).ShouldBe(S.SerializeToUtf8Bytes(m, Options));
    }

    [Test]
    public void TextWithAttrSerialize_IsByteIdenticalToReflection()
    {
        var m = new TextWithAttrModel { Id = "a&b", Text = "text <here>" };
        S.SerializeToUtf8Bytes(m, Context).ShouldBe(S.SerializeToUtf8Bytes(m, Options));
    }

    [Test]
    public void StringTextDeserialize_MatchesReflection()
    {
        var m = new StringTextModel { Text = "hello & <world>" };
        var xml = S.SerializeToUtf8Bytes(m, Options);
        var fast = S.Deserialize<StringTextModel>(xml, Context)!;
        var reflection = S.Deserialize<StringTextModel>(new MemoryStream(xml), Options)!;
        fast.Text.ShouldBe(reflection.Text);
    }

    [Test]
    public void IntTextDeserialize_MatchesReflection()
    {
        var m = new IntTextModel { Value = 123 };
        var xml = S.SerializeToUtf8Bytes(m, Options);
        var fast = S.Deserialize<IntTextModel>(xml, Context)!;
        var reflection = S.Deserialize<IntTextModel>(new MemoryStream(xml), Options)!;
        fast.Value.ShouldBe(reflection.Value);
    }

    [Test]
    public void NullableIntTextDeserialize_MatchesReflection()
    {
        var m = new NullableIntTextModel { Value = null };
        var xml = S.SerializeToUtf8Bytes(m, Options);
        var fast = S.Deserialize<NullableIntTextModel>(xml, Context)!;
        var reflection = S.Deserialize<NullableIntTextModel>(new MemoryStream(xml), Options)!;
        fast.Value.ShouldBe(reflection.Value);
    }

    [Test]
    public void StringTextRoundTrip_PreservesValue()
    {
        var m = new StringTextModel { Text = "a & b <c> >" };
        var back = S.Deserialize<StringTextModel>(S.SerializeToUtf8Bytes(m, Context), Context)!;
        back.Text.ShouldBe(m.Text);
    }

    [Test]
    public void NullableStringTextRoundTrip_PreservesValue()
    {
        var m = new NullableStringTextModel { Text = "round trip" };
        var back = S.Deserialize<NullableStringTextModel>(S.SerializeToUtf8Bytes(m, Context), Context)!;
        back.Text.ShouldBe(m.Text);
    }

    [Test]
    public void StringTextDeserialize_RawCrlf_MatchesReflection()
    {
        var bytes = Encoding.UTF8.GetBytes("<StringTextModel>a\r\nb</StringTextModel>");
        var fast = S.Deserialize<StringTextModel>(bytes, Context)!;
        var reflection = S.Deserialize<StringTextModel>(new MemoryStream(bytes), Options)!;
        fast.Text.ShouldBe(reflection.Text);
    }

    [Test]
    public void StringTextDeserialize_RawLoneCr_MatchesReflection()
    {
        var bytes = Encoding.UTF8.GetBytes("<StringTextModel>a\rb</StringTextModel>");
        var fast = S.Deserialize<StringTextModel>(bytes, Context)!;
        var reflection = S.Deserialize<StringTextModel>(new MemoryStream(bytes), Options)!;
        fast.Text.ShouldBe(reflection.Text);
    }

    [Test]
    public void DispatchAssertions_SupportedModelsUseFastPath_IncludingNullableValueTypes()
    {
        // Supported scalar text models are handled by the generated fast path.
        Context.TrySerialize(typeof(StringTextModel), new StringTextModel { Text = "x" }, out var sb).ShouldBeTrue();
        Context.TryDeserialize(typeof(StringTextModel), sb!, out _).ShouldBeTrue();
        Context.TrySerialize(typeof(IntTextModel), new IntTextModel { Value = 1 }, out var ib).ShouldBeTrue();
        Context.TryDeserialize(typeof(IntTextModel), ib!, out _).ShouldBeTrue();

        // Nullable value-type text models are handled by the fast path now that #293 is present:
        // a null value self-closes the element, matching the reflection writer.
        Context.TrySerialize(typeof(NullableIntTextModel), new NullableIntTextModel { Value = 1 }, out var nb).ShouldBeTrue();
        Context.TryDeserialize(typeof(NullableIntTextModel), nb!, out _).ShouldBeTrue();
    }

    [Test]
    public void NestedTextNonNullSerialize_IsByteIdenticalToReflection()
    {
        var m = new NestedTextParent { Child = new NestedTextChild { Value = 5 } };
        S.SerializeToUtf8Bytes(m, Context).ShouldBe(S.SerializeToUtf8Bytes(m, Options));
    }

    [Test]
    public void NestedTextNullSerialize_IsByteIdenticalToReflection()
    {
        // A null nullable value-type text member writes no content, so the nested element must self-close.
        var m = new NestedTextParent { Child = new NestedTextChild { Value = null } };
        S.SerializeToUtf8Bytes(m, Context).ShouldBe(S.SerializeToUtf8Bytes(m, Options));
    }

    [Test]
    public void NestedTextNullDeserialize_MatchesReflection()
    {
        var m = new NestedTextParent { Child = new NestedTextChild { Value = null } };
        var xml = S.SerializeToUtf8Bytes(m, Options);
        var fast = S.Deserialize<NestedTextParent>(xml, Context)!;
        var reflection = S.Deserialize<NestedTextParent>(new MemoryStream(xml), Options)!;
        fast.Child.Value.ShouldBe(reflection.Child.Value);
    }
}
