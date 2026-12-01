using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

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

    [Fact]
    public void StringTextSerialize_IsByteIdenticalToReflection()
    {
        var m = new StringTextModel { Text = "hello & <world> >" };
        Assert.Equal(S.SerializeToUtf8Bytes(m, Options), S.SerializeToUtf8Bytes(m, Context));
    }

    [Fact]
    public void NullableStringTextSerialize_IsByteIdenticalToReflection()
    {
        var m = new NullableStringTextModel { Text = "some text" };
        Assert.Equal(S.SerializeToUtf8Bytes(m, Options), S.SerializeToUtf8Bytes(m, Context));
    }

    [Fact]
    public void IntTextSerialize_IsByteIdenticalToReflection()
    {
        var m = new IntTextModel { Value = 42 };
        Assert.Equal(S.SerializeToUtf8Bytes(m, Options), S.SerializeToUtf8Bytes(m, Context));
    }

    [Fact]
    public void NullableIntTextSerialize_IsByteIdenticalToReflection()
    {
        var m = new NullableIntTextModel { Value = 7 };
        Assert.Equal(S.SerializeToUtf8Bytes(m, Options), S.SerializeToUtf8Bytes(m, Context));
    }

    [Fact]
    public void NullableIntTextNullSerialize_IsByteIdenticalToReflection()
    {
        var m = new NullableIntTextModel { Value = null };
        Assert.Equal(S.SerializeToUtf8Bytes(m, Options), S.SerializeToUtf8Bytes(m, Context));
    }

    [Fact]
    public void TextWithAttrSerialize_IsByteIdenticalToReflection()
    {
        var m = new TextWithAttrModel { Id = "a&b", Text = "text <here>" };
        Assert.Equal(S.SerializeToUtf8Bytes(m, Options), S.SerializeToUtf8Bytes(m, Context));
    }

    [Fact]
    public void StringTextDeserialize_MatchesReflection()
    {
        var m = new StringTextModel { Text = "hello & <world>" };
        var xml = S.SerializeToUtf8Bytes(m, Options);
        var fast = S.Deserialize<StringTextModel>(xml, Context)!;
        var reflection = S.Deserialize<StringTextModel>(new MemoryStream(xml), Options)!;
        Assert.Equal(reflection.Text, fast.Text);
    }

    [Fact]
    public void IntTextDeserialize_MatchesReflection()
    {
        var m = new IntTextModel { Value = 123 };
        var xml = S.SerializeToUtf8Bytes(m, Options);
        var fast = S.Deserialize<IntTextModel>(xml, Context)!;
        var reflection = S.Deserialize<IntTextModel>(new MemoryStream(xml), Options)!;
        Assert.Equal(reflection.Value, fast.Value);
    }

    [Fact]
    public void NullableIntTextDeserialize_MatchesReflection()
    {
        var m = new NullableIntTextModel { Value = null };
        var xml = S.SerializeToUtf8Bytes(m, Options);
        var fast = S.Deserialize<NullableIntTextModel>(xml, Context)!;
        var reflection = S.Deserialize<NullableIntTextModel>(new MemoryStream(xml), Options)!;
        Assert.Equal(reflection.Value, fast.Value);
    }

    [Fact]
    public void StringTextRoundTrip_PreservesValue()
    {
        var m = new StringTextModel { Text = "a & b <c> >" };
        var back = S.Deserialize<StringTextModel>(S.SerializeToUtf8Bytes(m, Context), Context)!;
        Assert.Equal(m.Text, back.Text);
    }

    [Fact]
    public void NullableStringTextRoundTrip_PreservesValue()
    {
        var m = new NullableStringTextModel { Text = "round trip" };
        var back = S.Deserialize<NullableStringTextModel>(S.SerializeToUtf8Bytes(m, Context), Context)!;
        Assert.Equal(m.Text, back.Text);
    }

    [Fact]
    public void StringTextDeserialize_RawCrlf_MatchesReflection()
    {
        var bytes = Encoding.UTF8.GetBytes("<StringTextModel>a\r\nb</StringTextModel>");
        var fast = S.Deserialize<StringTextModel>(bytes, Context)!;
        var reflection = S.Deserialize<StringTextModel>(new MemoryStream(bytes), Options)!;
        Assert.Equal(reflection.Text, fast.Text);
    }

    [Fact]
    public void StringTextDeserialize_RawLoneCr_MatchesReflection()
    {
        var bytes = Encoding.UTF8.GetBytes("<StringTextModel>a\rb</StringTextModel>");
        var fast = S.Deserialize<StringTextModel>(bytes, Context)!;
        var reflection = S.Deserialize<StringTextModel>(new MemoryStream(bytes), Options)!;
        Assert.Equal(reflection.Text, fast.Text);
    }

    [Fact]
    public void DispatchAssertions_SupportedModelsUseFastPath_NullableValueTypeModelsFallBack()
    {
        // Supported scalar text models are handled by the generated fast path.
        Assert.True(Context.TrySerialize(typeof(StringTextModel), new StringTextModel { Text = "x" }, out var sb));
        Assert.True(Context.TryDeserialize(typeof(StringTextModel), sb!, out _));
        Assert.True(Context.TrySerialize(typeof(IntTextModel), new IntTextModel { Value = 1 }, out var ib));
        Assert.True(Context.TryDeserialize(typeof(IntTextModel), ib!, out _));

        // Nullable value-type models are not supported in this PR (#293 is handled separately):
        // the fast path intentionally falls back to reflection rather than emit a wrong shape.
        Assert.False(Context.TrySerialize(typeof(NullableIntTextModel), new NullableIntTextModel { Value = 1 }, out _));
        Assert.False(Context.TryDeserialize(typeof(NullableIntTextModel), S.SerializeToUtf8Bytes(new NullableIntTextModel { Value = 1 }, Options), out _));
    }

    [Fact]
    public void NestedTextNonNullSerialize_IsByteIdenticalToReflection()
    {
        var m = new NestedTextParent { Child = new NestedTextChild { Value = 5 } };
        Assert.Equal(S.SerializeToUtf8Bytes(m, Options), S.SerializeToUtf8Bytes(m, Context));
    }

    [Fact]
    public void NestedTextNullSerialize_IsByteIdenticalToReflection()
    {
        // A null nullable value-type text member writes no content, so the nested element must self-close.
        var m = new NestedTextParent { Child = new NestedTextChild { Value = null } };
        Assert.Equal(S.SerializeToUtf8Bytes(m, Options), S.SerializeToUtf8Bytes(m, Context));
    }

    [Fact]
    public void NestedTextNullDeserialize_MatchesReflection()
    {
        var m = new NestedTextParent { Child = new NestedTextChild { Value = null } };
        var xml = S.SerializeToUtf8Bytes(m, Options);
        var fast = S.Deserialize<NestedTextParent>(xml, Context)!;
        var reflection = S.Deserialize<NestedTextParent>(new MemoryStream(xml), Options)!;
        Assert.Equal(reflection.Child.Value, fast.Child.Value);
    }
}
