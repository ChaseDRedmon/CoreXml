using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

// #372: the one-pass generated root write path matches the reflection writer's spelling for
// text-model roots and content-free roots (oracle: /var/tmp/stx-issue372-oracle01 run-1.log,
// stock BCL XmlSerializer on .NET 10.0.8).

public class RootIgnoredAll
{
    [XmlIgnore] public int X { get; set; } = 5;
}

[XmlSerializable(typeof(RootIgnoredAll))]
public partial class RootIgnoredAllContext : XmlSerializerContext;

public class RootAttrTextEmpty
{
    [XmlAttribute("A")] public string A { get; set; } = "x";
    [XmlText] public string T { get; set; } = "";
}

[XmlSerializable(typeof(RootAttrTextEmpty))]
public partial class RootAttrTextEmptyContext : XmlSerializerContext;

public class RootAttrOnly
{
    [XmlAttribute("A")] public string A { get; set; } = "x";
}

[XmlSerializable(typeof(RootAttrOnly))]
public partial class RootAttrOnlyContext : XmlSerializerContext;

public class RootElemTextEmpty
{
    [XmlText] public string? T { get; set; } = "";
}

[XmlSerializable(typeof(RootElemTextEmpty))]
public partial class RootElemTextEmptyContext : XmlSerializerContext;

public class RootVtText
{
    [XmlText] public int? N { get; set; }
}

[XmlSerializable(typeof(RootVtText))]
public partial class RootVtTextContext : XmlSerializerContext;

public sealed class FastPathRootSpellingTests
{
    private static byte[] Reflection<T>(T value) => S.SerializeToUtf8Bytes(value);

    private static string Generated<T>(XmlSerializerContext context, T value)
    {
        Assert.True(context.TrySerialize(typeof(T), value, out var bytes));
        return Encoding.UTF8.GetString(bytes!);
    }

    [Fact]
    public void ContentFreeRoot_SelfCloses_WithReflectionParity()
    {
        // Case 1: a root that stages no body bytes self-closes '<R />' like stock and reflection.
        var model = new RootIgnoredAll();
        Assert.Equal("<RootIgnoredAll />", Generated(new RootIgnoredAllContext(), model));
        Assert.Equal(Reflection(model), Encoding.UTF8.GetBytes(Generated(new RootIgnoredAllContext(), model)));
    }

    [Fact]
    public void AttributeRoot_WithEmptyText_CommitsClose_WithReflectionParity()
    {
        // Case 2: written empty text commits '<R attrs></R>'; the length check must not rewrite it.
        var model = new RootAttrTextEmpty();
        Assert.Equal("<RootAttrTextEmpty A=\"x\"></RootAttrTextEmpty>", Generated(new RootAttrTextEmptyContext(), model));
        Assert.Equal(Reflection(model), Encoding.UTF8.GetBytes(Generated(new RootAttrTextEmptyContext(), model)));
    }

    [Fact]
    public void AttributeRoot_WithoutContent_StillSelfCloses()
    {
        // Regression guard: the pre-existing empty-body rewrite (P3OwnedByteCarrierTests pin) is untouched.
        var model = new RootAttrOnly();
        Assert.Equal("<RootAttrOnly A=\"x\" />", Generated(new RootAttrOnlyContext(), model));
    }

    [Fact]
    public void TextElementRoot_WithEmptyText_StillCommitsClose()
    {
        // Regression guard: '<R></R>' for written empty text (matching stock) is untouched.
        var model = new RootElemTextEmpty();
        Assert.Equal("<RootElemTextEmpty></RootElemTextEmpty>", Generated(new RootElemTextEmptyContext(), model));
    }

    [Fact]
    public void NullableValueTypeTextRoot_KeepsItsBranch()
    {
        // Regression guard: branch A (nullable value-type text) already matched reflection.
        Assert.Equal("<RootVtText />", Generated(new RootVtTextContext(), new RootVtText()));
        Assert.Equal("<RootVtText>5</RootVtText>", Generated(new RootVtTextContext(), new RootVtText { N = 5 }));
    }
}
