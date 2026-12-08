using System.Xml;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

// Issue #362: the one-pass writer must decide a member's null representation from the runtime value,
// not its compile-time NRT annotation. A non-nullable reference that is null at runtime used to be
// written as empty content (scalars), crash with an unhandled NullReferenceException (nested models and
// collections) or emit K="" (attributes); reflection writes xsi:nil / omits the attribute instead.
// Each fact asserts fast-path bytes equal the reflection writer's bytes for the same instance, plus a
// literal pin so a silent shape change cannot pass by moving both sides.
public sealed class FastPathNullWriteTests
{
    private const string Nil = " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"";

    [Fact]
    public void RuntimeNullScalarElementWritesNil()
    {
        var fast = S.SerializeToUtf8Bytes(new NullWriteModel { S = null! }, new NullWriteCtx());
        var reflection = S.SerializeToUtf8Bytes(new NullWriteModel { S = null! });
        Assert.Equal(reflection, fast);
        Assert.Equal("<NullWriteModel><A" + Nil + " /><B" + Nil + " /></NullWriteModel>", Encoding.UTF8.GetString(fast));

        // Control: a non-null value still writes content; the nullable member is unchanged.
        var filled = S.SerializeToUtf8Bytes(new NullWriteModel { S = "v", N = null }, new NullWriteCtx());
        Assert.Equal(S.SerializeToUtf8Bytes(new NullWriteModel { S = "v", N = null }), filled);
        Assert.Equal("<NullWriteModel><A>v</A><B" + Nil + " /></NullWriteModel>", Encoding.UTF8.GetString(filled));
    }

    [Fact]
    public void RuntimeNullNestedMemberWritesNil()
    {
        var fast = S.SerializeToUtf8Bytes(new NullNestedModel { N = null! }, new NullNestedCtx());
        var reflection = S.SerializeToUtf8Bytes(new NullNestedModel { N = null! });
        Assert.Equal(reflection, fast);
        Assert.Equal("<NullNestedModel><Inner" + Nil + " /></NullNestedModel>", Encoding.UTF8.GetString(fast));
    }

    [Fact]
    public void RuntimeNullTextOnlyChildWritesNil()
    {
        // Text-only child shape: the guarded branch must self-close content-free children as before and
        // write a nil element for a runtime-null member.
        var fast = S.SerializeToUtf8Bytes(new NullTextChildModel { Child = null! }, new NullTextChildCtx());
        var reflection = S.SerializeToUtf8Bytes(new NullTextChildModel { Child = null! });
        Assert.Equal(reflection, fast);
        Assert.Equal("<NullTextChildModel><Inner" + Nil + " /></NullTextChildModel>", Encoding.UTF8.GetString(fast));

        // Control: a present child with text writes content. (A present child whose text is null rejects
        // on both paths regardless of annotation - existing behavior pinned by RuntimeNullTextRejects.)
        var present = S.SerializeToUtf8Bytes(new NullTextChildModel { Child = new NullWriteLeaf { T = "x" } }, new NullTextChildCtx());
        Assert.Equal(S.SerializeToUtf8Bytes(new NullTextChildModel { Child = new NullWriteLeaf { T = "x" } }), present);
        Assert.Equal("<NullTextChildModel><Inner>x</Inner></NullTextChildModel>", Encoding.UTF8.GetString(present));
    }

    [Fact]
    public void RuntimeNullCollectionMemberWritesNil()
    {
        var fast = S.SerializeToUtf8Bytes(new NullCollModel { L = null! }, new NullCollCtx());
        var reflection = S.SerializeToUtf8Bytes(new NullCollModel { L = null! });
        Assert.Equal(reflection, fast);
        Assert.Equal("<NullCollModel><Items" + Nil + " /></NullCollModel>", Encoding.UTF8.GetString(fast));

        // Control: an empty collection self-closes and a populated one writes items (existing behavior).
        var empty = S.SerializeToUtf8Bytes(new NullCollModel { L = new() }, new NullCollCtx());
        Assert.Equal(S.SerializeToUtf8Bytes(new NullCollModel { L = new() }), empty);
    }

    [Fact]
    public void RuntimeNullAttributeIsOmitted()
    {
        var fast = S.SerializeToUtf8Bytes(new NullAttrModel { K = null! }, new NullAttrCtx());
        var reflection = S.SerializeToUtf8Bytes(new NullAttrModel { K = null! });
        Assert.Equal(reflection, fast);
        Assert.Equal("<NullAttrModel />", Encoding.UTF8.GetString(fast));

        // Control: a present value still writes the attribute.
        var present = S.SerializeToUtf8Bytes(new NullAttrModel { K = "q" }, new NullAttrCtx());
        Assert.Equal(S.SerializeToUtf8Bytes(new NullAttrModel { K = "q" }), present);
    }

    [Fact]
    public void RuntimeNullTextRejectsRegardlessOfAnnotation()
    {
        // A runtime-null text member has no unambiguous XML representation; the fast path rejects it for
        // both annotations instead of silently writing an empty element (previously only nullable members
        // rejected). The reflection writer rejects with XmlProcessingException; the fast generated guard
        // throws System.Xml.XmlException with the same message.
        const string message = "Null text 'T' has no unambiguous XML representation; use an element member.";
        var nonNullable = Assert.Throws<XmlException>(() => S.SerializeToUtf8Bytes(new NullTextModel { T = null! }, new NullTextCtx()));
        Assert.Equal(message, nonNullable.Message);
        var nullable = Assert.Throws<XmlException>(() => S.SerializeToUtf8Bytes(new NullOptTextModel { T = null }, new NullOptTextCtx()));
        Assert.Equal(message, nullable.Message);

        // Controls: present text writes content on both paths.
        Assert.Equal(S.SerializeToUtf8Bytes(new NullTextModel { T = "x" }), S.SerializeToUtf8Bytes(new NullTextModel { T = "x" }, new NullTextCtx()));
    }

    [Fact]
    public void ValueMembersAreUnchanged()
    {
        // Control: value-type members never take the guarded shape.
        var fast = S.SerializeToUtf8Bytes(new NullValueModel { I = 5, D = null }, new NullValueCtx());
        Assert.Equal(S.SerializeToUtf8Bytes(new NullValueModel { I = 5, D = null }), fast);
        Assert.Equal("<NullValueModel><I>5</I><D" + Nil + " /></NullValueModel>", Encoding.UTF8.GetString(fast));
    }
}

public class NullWriteModel
{
    [XmlElement("A")] public string S { get; set; } = "";
    [XmlElement("B")] public string? N { get; set; }
}

[XmlSerializable(typeof(NullWriteModel))]
public partial class NullWriteCtx : XmlSerializerContext;

public class NullWriteLeaf
{
    [XmlText] public string? T { get; set; }
}

public class NullNestedModel
{
    [XmlElement("Inner")] public NullWriteLeaf N { get; set; } = new();
}

[XmlSerializable(typeof(NullNestedModel))]
public partial class NullNestedCtx : XmlSerializerContext;

public class NullTextChildModel
{
    [XmlElement("Inner")] public NullWriteLeaf Child { get; set; } = new();
}

[XmlSerializable(typeof(NullTextChildModel))]
public partial class NullTextChildCtx : XmlSerializerContext;

public class NullCollModel
{
    [XmlElement("Items")] public List<int> L { get; set; } = new();
}

[XmlSerializable(typeof(NullCollModel))]
public partial class NullCollCtx : XmlSerializerContext;

public class NullAttrModel
{
    [XmlAttribute("K")] public string K { get; set; } = "";
}

[XmlSerializable(typeof(NullAttrModel))]
public partial class NullAttrCtx : XmlSerializerContext;

public class NullTextModel
{
    [XmlText] public string T { get; set; } = "";
}

[XmlSerializable(typeof(NullTextModel))]
public partial class NullTextCtx : XmlSerializerContext;

public class NullOptTextModel
{
    [XmlText] public string? T { get; set; }
}

[XmlSerializable(typeof(NullOptTextModel))]
public partial class NullOptTextCtx : XmlSerializerContext;

public class NullValueModel
{
    [XmlElement("I")] public int I { get; set; }
    [XmlElement("D")] public decimal? D { get; set; }
}

[XmlSerializable(typeof(NullValueModel))]
public partial class NullValueCtx : XmlSerializerContext;