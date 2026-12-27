using System.Text;
using CoreXml;
using CoreXml.Serialization;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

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
        context.TrySerialize(typeof(T), value, out var bytes).ShouldBeTrue();
        return Encoding.UTF8.GetString(bytes!);
    }

    [Test]
    public void ContentFreeRoot_SelfCloses_WithReflectionParity()
    {
        // Case 1: a root that stages no body bytes self-closes '<R />' like stock and reflection.
        var model = new RootIgnoredAll();
        Generated(new RootIgnoredAllContext(), model).ShouldBe("<RootIgnoredAll />");
        Encoding.UTF8.GetBytes(Generated(new RootIgnoredAllContext(), model)).ShouldBe(Reflection(model));
    }

    [Test]
    public void AttributeRoot_WithEmptyText_CommitsClose_WithReflectionParity()
    {
        // Case 2: written empty text commits '<R attrs></R>'; the length check must not rewrite it.
        var model = new RootAttrTextEmpty();
        Generated(new RootAttrTextEmptyContext(), model).ShouldBe("<RootAttrTextEmpty A=\"x\"></RootAttrTextEmpty>");
        Encoding.UTF8.GetBytes(Generated(new RootAttrTextEmptyContext(), model)).ShouldBe(Reflection(model));
    }

    [Test]
    public void AttributeRoot_WithoutContent_StillSelfCloses()
    {
        // Regression guard: the pre-existing empty-body rewrite (P3OwnedByteCarrierTests pin) is untouched.
        var model = new RootAttrOnly();
        Generated(new RootAttrOnlyContext(), model).ShouldBe("<RootAttrOnly A=\"x\" />");
    }

    [Test]
    public void TextElementRoot_WithEmptyText_StillCommitsClose()
    {
        // Regression guard: '<R></R>' for written empty text (matching stock) is untouched.
        var model = new RootElemTextEmpty();
        Generated(new RootElemTextEmptyContext(), model).ShouldBe("<RootElemTextEmpty></RootElemTextEmpty>");
    }

    [Test]
    public void NullableValueTypeTextRoot_KeepsItsBranch()
    {
        // Regression guard: branch A (nullable value-type text) already matched reflection.
        Generated(new RootVtTextContext(), new RootVtText()).ShouldBe("<RootVtText />");
        Generated(new RootVtTextContext(), new RootVtText { N = 5 }).ShouldBe("<RootVtText>5</RootVtText>");
    }
}


public sealed class FastPathRootSpellingCoverageTests
{
    private static byte[] Reflection<T>(T value, XmlSerializerOptions? options = null) => S.SerializeToUtf8Bytes(value, options);

    private static string Generated<T>(XmlSerializerContext context, T value)
    {
        context.TrySerialize(typeof(T), value, out var bytes).ShouldBeTrue();
        return Encoding.UTF8.GetString(bytes!);
    }

    [Test]
    public void AttributeModel_WithNullableValueTypeText_MatchesReflection()
    {
        // Branch A intercepts nullable value-type text even on attribute models; both spellings must match reflection.
        var empty = new RootAttrVtText();
        Generated(new RootAttrVtTextContext(), empty).ShouldBe("<RootAttrVtText A=\"x\" />");
        Encoding.UTF8.GetBytes(Generated(new RootAttrVtTextContext(), empty)).ShouldBe(Reflection(empty));
        var val = new RootAttrVtText { N = 5 };
        Generated(new RootAttrVtTextContext(), val).ShouldBe("<RootAttrVtText A=\"x\">5</RootAttrVtText>");
        Encoding.UTF8.GetBytes(Generated(new RootAttrVtTextContext(), val)).ShouldBe(Reflection(val));
    }

    [Test]
    public void IgnoredTextMember_DoesNotBranch_AndSelfClosesEmpty()
    {
        // An always-ignored text member is not part of the serialized shape: the attribute model keeps the
        // __tagEnd empty-body rewrite and reflection agrees (the ignored member writes nothing).
        var model = new RootIgnoredText();
        Generated(new RootIgnoredTextContext(), model).ShouldBe("<RootIgnoredText A=\"x\" />");
        Encoding.UTF8.GetBytes(Generated(new RootIgnoredTextContext(), model)).ShouldBe(Reflection(model));
    }

    [Test]
    public void IndentedOptions_KeepParity_WithReflection()
    {
        // WriteIndented must not change the parity contract on either fixed shape (the fast path either
        // produces indented bytes like reflection or declines to it; equality holds in both cases).
        // Each context binds (freezes) its own options instance; reuse across contexts is unsupported.
        var ignored = new RootIgnoredAll();
        ReflectionVia(new RootIgnoredAllContext(Indented()), ignored).ShouldBe(Reflection(ignored, Indented()));

        var attrText = new RootAttrTextEmpty();
        ReflectionVia(new RootAttrTextEmptyContext(Indented()), attrText).ShouldBe(Reflection(attrText, Indented()));

        var vt = new RootAttrVtText { N = 5 };
        ReflectionVia(new RootAttrVtTextContext(Indented()), vt).ShouldBe(Reflection(vt, Indented()));
    }

    private static XmlSerializerOptions Indented() => new() { WriteIndented = true };

    private static byte[] ReflectionVia<T>(XmlSerializerContext context, T value)
    {
        context.TrySerialize(typeof(T), value, out var bytes).ShouldBeTrue();
        return bytes!;
    }
}
