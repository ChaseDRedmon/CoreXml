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

public class RootAttrVtText
{
    [XmlAttribute("A")] public string A { get; set; } = "x";
    [XmlText] public int? N { get; set; }
}

[XmlSerializable(typeof(RootAttrVtText))]
public partial class RootAttrVtTextContext : XmlSerializerContext;

public class RootIgnoredText
{
    [XmlAttribute("A")] public string A { get; set; } = "x";
    [XmlIgnore, XmlText] public string? T { get; set; } = "ignored";
}

[XmlSerializable(typeof(RootIgnoredText))]
public partial class RootIgnoredTextContext : XmlSerializerContext;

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


public sealed class FastPathRootSpellingCoverageTests
{
    private static byte[] Reflection<T>(T value, XmlSerializerOptions? options = null) => S.SerializeToUtf8Bytes(value, options);

    private static string Generated<T>(XmlSerializerContext context, T value)
    {
        Assert.True(context.TrySerialize(typeof(T), value, out var bytes));
        return Encoding.UTF8.GetString(bytes!);
    }

    [Fact]
    public void AttributeModel_WithNullableValueTypeText_MatchesReflection()
    {
        // Branch A intercepts nullable value-type text even on attribute models; both spellings must match reflection.
        var empty = new RootAttrVtText();
        Assert.Equal("<RootAttrVtText A=\"x\" />", Generated(new RootAttrVtTextContext(), empty));
        Assert.Equal(Reflection(empty), Encoding.UTF8.GetBytes(Generated(new RootAttrVtTextContext(), empty)));
        var val = new RootAttrVtText { N = 5 };
        Assert.Equal("<RootAttrVtText A=\"x\">5</RootAttrVtText>", Generated(new RootAttrVtTextContext(), val));
        Assert.Equal(Reflection(val), Encoding.UTF8.GetBytes(Generated(new RootAttrVtTextContext(), val)));
    }

    [Fact]
    public void IgnoredTextMember_DoesNotBranch_AndSelfClosesEmpty()
    {
        // An always-ignored text member is not part of the serialized shape: the attribute model keeps the
        // __tagEnd empty-body rewrite and reflection agrees (the ignored member writes nothing).
        var model = new RootIgnoredText();
        Assert.Equal("<RootIgnoredText A=\"x\" />", Generated(new RootIgnoredTextContext(), model));
        Assert.Equal(Reflection(model), Encoding.UTF8.GetBytes(Generated(new RootIgnoredTextContext(), model)));
    }

    [Fact]
    public void IndentedOptions_KeepParity_WithReflection()
    {
        // WriteIndented must not change the parity contract on either fixed shape (the fast path either
        // produces indented bytes like reflection or declines to it; equality holds in both cases).
        // Each context binds (freezes) its own options instance; reuse across contexts is unsupported.
        var ignored = new RootIgnoredAll();
        Assert.Equal(Reflection(ignored, Indented()), ReflectionVia(new RootIgnoredAllContext(Indented()), ignored));

        var attrText = new RootAttrTextEmpty();
        Assert.Equal(Reflection(attrText, Indented()), ReflectionVia(new RootAttrTextEmptyContext(Indented()), attrText));

        var vt = new RootAttrVtText { N = 5 };
        Assert.Equal(Reflection(vt, Indented()), ReflectionVia(new RootAttrVtTextContext(Indented()), vt));
    }

    private static XmlSerializerOptions Indented() => new() { WriteIndented = true };

    private static byte[] ReflectionVia<T>(XmlSerializerContext context, T value)
    {
        Assert.True(context.TrySerialize(typeof(T), value, out var bytes));
        return bytes!;
    }
}
